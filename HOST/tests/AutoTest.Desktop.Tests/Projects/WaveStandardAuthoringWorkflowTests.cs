using System.IO;
using System.Collections.Immutable;
using AutoTest.Contracts;
using AutoTest.Core;
using AutoTest.Desktop.Configuration;
using AutoTest.Desktop.Projects;
using AutoTest.Desktop.Testing;
using AutoTest.Specialists.Wave;
using AutoTest.Testing.Authoring;
using Xunit;

namespace AutoTest.Desktop.Tests.Projects;

public sealed class WaveStandardAuthoringWorkflowTests
{
    private const string WaveDbc = """
        VERSION ""

        NS_ :

        BS_:

        BU_: ECU

        BO_ 352 MotorData: 8 ECU
         SG_ MotorCurrent : 0|16@1+ (0.1,0) [0|6553.5] "A" ECU
        """;

    private static async Task<AutoTest.Projects.Resources.AssetEntry>
        CreateWaveDbcAsync(ProjectWorkspaceService workspace)
    {
        var path = Path.Combine(Path.GetTempPath(),
            "autotest-wave-dbc-" + Guid.NewGuid().ToString("N") + ".dbc");
        await File.WriteAllTextAsync(path, WaveDbc);
        try { return await workspace.ImportDbcAsync(path); }
        finally { File.Delete(path); }
    }

    private static WaveSeries RealStampedSignal(
        AutoTest.Projects.Resources.AssetEntry dbc, TimeSource source = TimeSource.HostArrival)
    {
        var quality = source == TimeSource.Replay
            ? TimeQuality.ReplayDerived : TimeQuality.HostArrivalOnly;
        var signal = new SignalRef(dbc.ToReference(),
            BusRole.DutCan, 0x160, "MotorCurrent", "A");
        var origin = new TimePoint(DateTimeOffset.UtcNow, 0, source, quality);
        var buffer = new WaveSampleBuffer(signal, origin, 32);
        for (var i = 1; i <= 8; i++)
            buffer.Append(new SignalObservation(signal, i, "A",
                new TimePoint(origin.Utc.AddMilliseconds(i * 100), i,
                    source, quality),
                EvidenceQuality.Derived, EvidenceRef.New(), false));
        return buffer.Snapshot();
    }

    [Fact]
    public async Task RecordedStandardCreatesPinnedApprovedTestProfileAndPreservesRawReferences()
    {
        var root = Path.Combine(Path.GetTempPath(), "autotest-standard-" +
            Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(root);
        try
        {
            var project = new ProjectWorkspaceService();
            await project.CreateAsync("WaveECU", root);
            var dbc = await CreateWaveDbcAsync(project);
            var recorded = RealStampedSignal(dbc);
            var comparison = new WaveComparisonConfig(0.5, 0.01, 0.9,
                0.92, 0.05, 1.6, 0, 0);
            var published = await WaveStandardAuthoringService.SaveAndBindAsync(
                project, "MotorBrake", [recorded], comparison);

            Assert.Single(published.Standard.Channels);
            Assert.Single(published.TestProfiles);
            var references = new WaveReferenceCatalog(
                ProjectWavePaths.References(project.Current!.RootDirectory));
            var savedStandard = Assert.Single(references.ListStandards());
            Assert.Equal("MotorBrake", savedStandard.Name);
            var overview = await ProjectResourceOverviewReader.ReadAsync(
                project.Current!.Definition, project.Current.ManifestPath);
            Assert.Equal(1, overview.WaveStandardCount);
            Assert.Equal(1, overview.WaveRuleCount);
            Assert.Equal(1, overview.ExecutionCount);
            Assert.Equal(recorded.Origin.Utc,
                savedStandard.Channels[0].SourceCapturedUtc!.Value);
            // Approved profiles pin an immutable reference name and identity:
            // catalog rename must not bypass that reviewed project contract.
            await Assert.ThrowsAsync<InvalidDataException>(() =>
                WaveStandardManagementService.RenameAsync(
                    project, savedStandard, "未经批准的改名"));
            var mapping = Assert.Single(await TestTargetCatalog.LoadAsync(project),
                x => x.Mapping.Kind == TestTargetKind.WaveProfile);
            Assert.True(mapping.WaveSettings!.IsComparisonReviewCurrent);
            Assert.Equal("MotorBrake", mapping.WaveSettings.ReferenceName);
            var waveOnly = await TestTargetCatalog.LoadWaveProfilesAsync(project);
            Assert.Single(waveOnly);
            Assert.Equal(mapping.Mapping, waveOnly[0].Mapping);
            Assert.True(waveOnly[0].WaveSettings!.IsComparisonReviewCurrent);
            Assert.Equal(savedStandard.Channels[0].Reference.Asset.Id.Value,
                mapping.WaveSettings.ApprovedReferenceAssetId);
            Assert.Equal(dbc.Id.Value, mapping.WaveSettings.DbcAssetId);
            Assert.Equal(0.5, mapping.WaveSettings.Comparison.AbsoluteTolerance);
            Assert.True(File.Exists(Path.Combine(
                ProjectWavePaths.References(project.Current.RootDirectory),
                "index.json")));

            // Explicitly reapply changed criteria without recapturing the ECU
            // or creating a second reference group. The new profile revision
            // must again pin the same immutable asset and be approved.
            var updated = await WaveStandardAuthoringService.ApplyRulesAsync(
                project, published.Standard, comparison with { AbsoluteTolerance = 0.8 });
            Assert.Equal(published.TestProfiles, updated);
            var revised = Assert.Single(await TestTargetCatalog.LoadAsync(project),
                x => x.Mapping.Kind == TestTargetKind.WaveProfile);
            Assert.True(revised.WaveSettings!.IsComparisonReviewCurrent);
            Assert.Equal(0.8, revised.WaveSettings.Comparison.AbsoluteTolerance);
            Assert.Equal(mapping.WaveSettings.ApprovedReferenceAssetId,
                revised.WaveSettings.ApprovedReferenceAssetId);
            Assert.Single(references.ListStandards());
        }
        finally { Directory.Delete(root, recursive: true); }
    }

    [Fact]
    public async Task StandardRenameReplaceAndRemoveNeverRewriteOriginalReference()
    {
        var folder = Path.Combine(Path.GetTempPath(),
            "autotest-standard-manage-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(folder);
        try
        {
            var workspace = new ProjectWorkspaceService();
            await workspace.CreateAsync("Manage", folder);
            var dbc = await CreateWaveDbcAsync(workspace);
            var source = RealStampedSignal(dbc);
            var catalog = new WaveReferenceCatalog(
                ProjectWavePaths.References(workspace.Current!.RootDirectory));
            var first = catalog.SaveStandard("原标准", [source]);
            var summary = await ProjectResourceOverviewReader.ReadAsync(
                workspace.Current!.Definition, workspace.Current.ManifestPath);
            // A reference-only standard is real even without a wave-settings
            // entry in the .autotest asset list.
            Assert.Equal(1, summary.WaveStandardCount);
            Assert.Equal(0, summary.WaveRuleCount);
            var id = WaveReferenceCatalog.Identity(first);
            var originalRef = first.Channels[0].Reference;
            var initial = catalog.Load(originalRef).Series;

            var renamed = catalog.RenameStandard(id, "新名称");
            Assert.Equal(id, WaveReferenceCatalog.Identity(renamed));
            Assert.Equal(originalRef, renamed.Channels[0].Reference);
            Assert.Equal("新名称", Assert.Single(catalog.ListStandards()).Name);
            Assert.Equal(source.Origin.Utc,
                Assert.Single(catalog.ListStandards()).Channels[0].SourceCapturedUtc!.Value);
            Assert.Throws<InvalidDataException>(() =>
                catalog.RenameStandard(Guid.NewGuid(), "不存在"));

            var newCapture = RealStampedSignal(dbc);
            var replacement = catalog.ReplaceStandard(id, [newCapture]);
            Assert.Equal(id, WaveReferenceCatalog.Identity(replacement));
            Assert.NotEqual(originalRef, replacement.Channels[0].Reference);
            Assert.True(WaveEvidenceCodec.FingerprintSeries(initial).Matches(
                WaveEvidenceCodec.FingerprintSeries(catalog.Load(originalRef).Series)));
            Assert.Single(catalog.ListStandards());

            catalog.RemoveStandard(id);
            Assert.Empty(catalog.ListStandards());
            Assert.True(WaveEvidenceCodec.FingerprintSeries(initial).Matches(
                WaveEvidenceCodec.FingerprintSeries(catalog.Load(originalRef).Series)));
            Assert.True(WaveEvidenceCodec.FingerprintSeries(newCapture).Matches(
                WaveEvidenceCodec.FingerprintSeries(
                    catalog.Load(replacement.Channels[0].Reference).Series)));
        }
        finally { Directory.Delete(folder, recursive: true); }
    }

    [Fact]
    public async Task ReferencedStandardCannotBeRemovedOrReplacedAndRenameKeepsWaveCheckId()
    {
        var folder = Path.Combine(Path.GetTempPath(),
            "autotest-standard-references-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(folder);
        try
        {
            var workspace = new ProjectWorkspaceService();
            await workspace.CreateAsync("References", folder);
            var dbc = await CreateWaveDbcAsync(workspace);
            var original = RealStampedSignal(dbc);
            var group = await WaveStandardAuthoringService.SaveReferenceOnlyAsync(
                workspace, "原名", [original]);
            var key = WaveReferenceCatalog.Identity(group);
            var renamed = await WaveStandardManagementService.RenameAsync(
                workspace, group, "新名字");
            Assert.Equal(key, WaveReferenceCatalog.Identity(renamed));
            var caseAsset = workspace.Current!.Definition.Assets.Single(x =>
                x.Kind == ProjectWorkspaceService.TestProgramKind);
            var editing = await workspace.OpenTestEditorAsync(caseAsset.Id);
            var anchor = StepNode.Create("Wait", "开始采集")
                .WithProperty("milliseconds", "0");
            var check = StepDescriptorCatalog.Builtins()
                .CreateNodeForAction("wave-check")
                .WithProperty("standardId", key.ToString("D"))
                .WithProperty("startStepId", anchor.Id.ToString())
                .WithProperty("tolerances",
                    System.Text.Json.JsonSerializer.Serialize(
                        new Dictionary<Guid, double>
                        { [renamed.Channels[0].Reference.Asset.Id.Value] = 0.05 }));
            var test = editing.Document with
            {
                Phases = editing.Document.Phases.SetItem(TestPhase.Test,
                    editing.Document.Get(TestPhase.Test).Add(anchor).Add(check))
            };
            await workspace.SaveTestEditorAsync(editing, test);
            await Assert.ThrowsAsync<InvalidDataException>(() =>
                WaveStandardManagementService.RemoveAsync(workspace, renamed));
            await Assert.ThrowsAsync<InvalidDataException>(() =>
                WaveStandardManagementService.ReplaceAsync(workspace, renamed, [original]));
            Assert.Single(new WaveReferenceCatalog(ProjectWavePaths.References(
                workspace.Current!.RootDirectory)).ListStandards());
        }
        finally { Directory.Delete(folder, recursive: true); }
    }

    [Fact]
    public void WaveCompareStepHasNoFabricatedDefaultReferenceName()
    {
        var step = StepDescriptorCatalog.Builtins()
            .CreateNodeForType("WaveCompare", "");
        Assert.Equal("", step.Properties.GetValueOrDefault("reference", ""));
    }

    [Fact]
    public async Task ReplayOnlySourceMustNotBePublishedAsPhysicalTestStandard()
    {
        var root = Path.Combine(Path.GetTempPath(), "autotest-wave-quality-" +
            Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(root);
        try
        {
            var project = new ProjectWorkspaceService();
            await project.CreateAsync("ECU", root);
            var dbc = await CreateWaveDbcAsync(project);
            var comparison = new WaveComparisonConfig(0.5, 0, 0.95,
                0.95, 0.05, 1.6, 0, 0);
            await Assert.ThrowsAsync<InvalidDataException>(() =>
                WaveStandardAuthoringService.SaveAndBindAsync(project, "Replay",
                    [RealStampedSignal(dbc, TimeSource.Replay)], comparison));
            Assert.Empty(project.Current!.Definition.Assets.Where(x =>
                x.Kind == ProjectWorkspaceService.WaveSettingsKind));
        }
        finally { Directory.Delete(root, recursive: true); }
    }
    [Fact]
    public async Task WaveCheckProjectClosurePinsActualStandardBytesEvenIfGroupIsReplaced()
    {
        var folder = Path.Combine(Path.GetTempPath(),
            "autotest-wave-freeze-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(folder);
        try
        {
            var workspace = new ProjectWorkspaceService();
            await workspace.CreateAsync("FreezeWave", folder);
            var dbc = await CreateWaveDbcAsync(workspace);
            var signal = RealStampedSignal(dbc);
            var catalog = new WaveReferenceCatalog(
                ProjectWavePaths.References(workspace.Current!.RootDirectory));
            var standard = catalog.SaveStandard("电流标准", [signal]);
            var groupId = WaveReferenceCatalog.Identity(standard);
            var caseAsset = Assert.Single(workspace.Current.Definition.Assets,
                asset => asset.Kind == ProjectWorkspaceService.TestProgramKind);
            var editor = await workspace.OpenTestEditorAsync(caseAsset.Id);
            var anchor = StepNode.Create("Wait", "采集开始")
                .WithProperty("milliseconds", "10");
            var check = StepDescriptorCatalog.Builtins()
                .CreateNodeForAction("wave-check")
                .WithProperty("standardId", groupId.ToString("D"))
                .WithProperty("startStepId", anchor.Id.ToString())
                .WithProperty("tolerances",
                    System.Text.Json.JsonSerializer.Serialize(
                        new Dictionary<Guid, double>
                        { [standard.Channels[0].Reference.Asset.Id.Value] = 0.1 }));
            await workspace.SaveTestEditorAsync(editor, editor.Document with
            {
                Phases = editor.Document.Phases.SetItem(TestPhase.Test,
                    [anchor, check])
            });
            var initial = await AutomaticTestResourceContract.ResolveAsync(
                workspace.Current!);
            Assert.True(initial.CanExecute, string.Join("; ", initial.Issues));
            Assert.Equal(standard.Channels[0].Reference,
                Assert.Single(initial.RequiredWaveReferences));
            Assert.Contains(dbc.Id.Value, initial.RequiredAssetIds);

            // Deliberately bypass the UI's no-replace-while-referenced guard
            // to prove an external catalog substitution changes the selected
            // reference identity even when the authored TEST remains untouched.
            var replaced = catalog.ReplaceStandard(groupId, [RealStampedSignal(dbc)]);
            var refreshed = await AutomaticTestResourceContract.ResolveAsync(
                workspace.Current!);
            Assert.False(refreshed.CanExecute);
            Assert.Contains(refreshed.Issues, problem =>
                problem.Contains("通道") || problem.Contains("容差"));
            Assert.NotEqual(Assert.Single(initial.RequiredWaveReferences),
                Assert.Single(refreshed.RequiredWaveReferences));
            Assert.Equal(replaced.Channels[0].Reference,
                Assert.Single(refreshed.RequiredWaveReferences));
        }
        finally { Directory.Delete(folder, recursive: true); }
    }

    [Fact]
    public void ProjectScopeRejectsChangedOrDuplicatedWavePinsRegardlessOfOrder()
    {
        // Identity comparison is pure logic and needs no synthetic CAN frames,
        // simulated ECU response or USB transport.
        var compare = typeof(AutoTest.Desktop.Testing.RealTestWorkbenchService)
            .GetMethod("SamePinnedWaveReferences",
                System.Reflection.BindingFlags.NonPublic |
                System.Reflection.BindingFlags.Static);
        Assert.NotNull(compare);
        static ReferenceRef Pin(string sha) => new(new AssetRef(
            AssetId.New(), AssetRevision.Create(1),
            RevisionFingerprint.FromSha256(sha)));
        var first = Pin(new string('A', 64));
        var second = Pin(new string('B', 64));
        var changed = first with
        {
            Asset = first.Asset with
            {
                Fingerprint = RevisionFingerprint.FromSha256(new string('C', 64))
            }
        };
        bool Matches(ReferenceRef[] accepted, ReferenceRef[] actual) =>
            (bool)compare!.Invoke(null, [accepted, actual])!;

        Assert.True(Matches([first, second], [second, first]));
        Assert.False(Matches([first], [changed]));
        Assert.False(Matches([first, second], [first]));
        Assert.False(Matches([first, first], [first]));
    }

}
