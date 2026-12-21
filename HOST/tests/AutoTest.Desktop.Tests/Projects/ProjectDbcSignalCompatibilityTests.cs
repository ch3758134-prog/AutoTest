using System.Collections.Immutable;
using System.Security.Cryptography;
using System.Text;
using AutoTest.Contracts;
using AutoTest.Core;
using AutoTest.Desktop.Projects;
using AutoTest.Projects.Dbc;
using AutoTest.Projects.Project;
using Xunit;

namespace AutoTest.Desktop.Tests.Projects;

public sealed class ProjectDbcSignalCompatibilityTests
{
    private const string Original = """
        VERSION ""

        NS_ :

        BS_:

        BU_: ECU Tester

        BO_ 291 MotorStatus: 8 ECU
         SG_ Mot_L_current : 0|16@1+ (0.1,0) [0|6553.5] "A" Tester
        """;

    [Fact]
    public async Task AliasOnlyDbcEditKeepsWaveReferenceCompatibleButScalingDoesNot()
    {
        var folder = Path.Combine(Path.GetTempPath(),
            "autotest-dbc-wave-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(folder);
        try
        {
            var input = Path.Combine(folder, "input.dbc");
            await File.WriteAllTextAsync(input, Original);
            var workspace = new ProjectWorkspaceService();
            var projectDirectory = Path.Combine(folder, "project");
            Directory.CreateDirectory(projectDirectory);
            await workspace.CreateAsync("ECU", projectDirectory);
            var asset = await workspace.ImportDbcAsync(input);
            var snapshot = workspace.Current!;
            var signal = new SignalRef(asset.ToReference(), BusRole.DutCan,
                291u, "Mot_L_current", "A");
            var initial = await ProjectDbcSignalCompatibility.VerifyAsync(
                snapshot, signal);
            Assert.False(initial.VerifiedHistoricalDbc);

            var path = ProjectPathPolicy.Normalize(snapshot.RootDirectory,
                asset.RelativePath);
            await ProjectResourceRevisionArchive.PreserveCurrentAsync(
                snapshot.RootDirectory, asset, path);
            async Task<OpenProjectContext> RevisionAsync(string source)
            {
                var bytes = Encoding.UTF8.GetBytes(source);
                await File.WriteAllBytesAsync(path, bytes);
                var hash = Convert.ToHexString(SHA256.HashData(bytes)).ToLowerInvariant();
                var current = asset with { Revision = asset.Revision + 1,
                    Sha256 = hash };
                return snapshot with { Definition = snapshot.Definition with
                { Assets = snapshot.Definition.Assets.Replace(asset, current) } };
            }

            var aliases = await RevisionAsync(Original +
                "\nCM_ SG_ 291 Mot_L_current \"左电机电流\";\n");
            var unchanged = await ProjectDbcSignalCompatibility.VerifyAsync(
                aliases, signal);
            Assert.True(unchanged.VerifiedHistoricalDbc);

            var modified = await RevisionAsync(Original.Replace(
                "(0.1,0)", "(0.5,0)"));
            await Assert.ThrowsAsync<InvalidDataException>(() =>
                ProjectDbcSignalCompatibility.VerifyAsync(modified, signal));

            var layoutChanged = await RevisionAsync(Original.Replace(
                "0|16@1+", "8|16@1+"));
            await Assert.ThrowsAsync<InvalidDataException>(() =>
                ProjectDbcSignalCompatibility.VerifyAsync(layoutChanged, signal));
        }
        finally
        {
            Directory.Delete(folder, recursive: true);
        }
    }

    [Fact]
    public void SemanticComparisonUsesDecoderFieldsNotDisplayAliases()
    {
        var original = DbcParserAdapter.Parse(Original).Messages.Single();
        var source = original.Signals.Single();
        var alias = DbcParserAdapter.Parse(Original.Replace(
            "MotorStatus", "电机状态")).Messages.Single();
        Assert.True(ProjectDbcSignalCompatibility.SameDecoderDefinition(
            original, source, alias, alias.Signals.Single()));
        var scaled = original with
        { Signals = ImmutableArray.Create(source with { Factor = 0.5 }) };
        Assert.False(ProjectDbcSignalCompatibility.SameDecoderDefinition(
            original, source, scaled, scaled.Signals.Single()));
    }
}
