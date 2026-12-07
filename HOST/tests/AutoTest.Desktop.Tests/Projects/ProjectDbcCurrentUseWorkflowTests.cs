using AutoTest.Contracts;
using AutoTest.Core;
using AutoTest.Desktop.Projects;
using AutoTest.Projects.Project;
using AutoTest.Testing.Authoring;
using Xunit;

namespace AutoTest.Desktop.Tests.Projects;

/// <summary>
/// Real saved project resources. No fake hardware or simulated ECU response.
/// A TEST signal uses the current DBC definition without file revision adoption.
/// </summary>
public sealed class ProjectDbcCurrentUseWorkflowTests
{
    private const string Initial = """
        VERSION ""

        NS_ :

        BS_:

        BU_: ECU Tester

        BO_ 291 Status: 8 ECU
         SG_ Speed : 0|16@1+ (0.1,0) [0|6553.5] "km/h" Tester
         SG_ Temp : 16|8@1+ (1,0) [0|255] "C" Tester
        """;

    [Fact]
    public async Task DbcEditUpdatesActualSignalDefinitionWithoutTouchingTestStep()
    {
        var root = Path.Combine(Path.GetTempPath(),
            "at-current-dbc-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(root);
        try
        {
            var first = Path.Combine(root, "matrix.dbc");
            await File.WriteAllTextAsync(first, Initial);
            var workspace = new ProjectWorkspaceService();
            await workspace.CreateAsync("ECU", root);
            var dbc = await workspace.ImportDbcAsync(first);
            var test = await workspace.CreateTestProgramAsync("读取信号");
            var opened = await workspace.OpenTestEditorAsync(test.Id);
            var signal = new TestTargetMapping("Status.Speed",
                TestTargetKind.Signal, dbc.Id, dbc.Revision, dbc.Sha256,
                BusRole.DutCan, 291u, false, "Speed", "km/h")
                .ForCurrentProjectDbc();
            var step = StepNode.Create("Read", "读取车速")
                .WithProperty("target", signal.Name)
                .WithProperty("variable", "speed")
                .WithProperty("mode", "Next")
                .WithProperty("timeoutMs", "1000")
                .WithProperty("maxAgeMs", "500");
            var transaction = new StepEditTransaction(opened.Document);
            transaction.InsertWithMapping(TestPhase.Test, null, null, 0, step, signal);
            var saved = await workspace.SaveTestEditorAsync(opened, transaction.Current);
            var plan = await workspace.CreateTestProjectAsync("正式 TEST");
            var ordered = await workspace.OpenTestProjectEditorAsync(plan.Id);
            await workspace.SaveTestProjectEditorAsync(ordered,
                ordered.Document with
                {
                    Packages = [new TestProjectEntry(Guid.NewGuid(), test.Id.Value, "车速")]
                });

            var before = await AutomaticTestResourceContract.ResolveAsync(workspace.Current!);
            Assert.Empty(before.Issues);

            var editor = await workspace.OpenDbcEditorAsync(dbc.Id);
            var speed = editor.Document.Model.FindSignal(291, "Speed");
            editor.Document.UpdateSignal(291, "Speed",
                speed with { Factor = 0.25 });
            await workspace.SaveDbcEditorAsync(editor);

            var savedTest = await workspace.OpenTestEditorAsync(test.Id);
            Assert.Equal(saved.AssetRevision, savedTest.AssetRevision);
            Assert.Equal(signal, Assert.Single(savedTest.Document.Mappings));
            Assert.Equal(step.Id, Assert.Single(savedTest.Document.Get(TestPhase.Test)).Id);
            var after = await AutomaticTestResourceContract.ResolveAsync(workspace.Current!);
            Assert.Empty(after.Issues);
            Assert.Single(after.Cases);

            // An actual removed signal is an error, unlike a changed DBC SHA.
            var replacement = Path.Combine(root, "changed.dbc");
            await File.WriteAllTextAsync(replacement, Initial.Replace(
                "SG_ Speed", "SG_ Other"));
            await workspace.ImportDbcAsync(replacement);
            var noSpeed = await AutomaticTestResourceContract.ResolveAsync(workspace.Current!);
            Assert.Contains(noSpeed.Issues, issue => issue.Contains("没有信号"));
        }
        finally
        {
            Directory.Delete(root, recursive: true);
        }
    }
}
