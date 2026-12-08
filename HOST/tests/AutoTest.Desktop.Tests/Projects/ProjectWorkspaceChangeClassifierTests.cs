using AutoTest.Desktop.Projects;
using AutoTest.Desktop.Hardware;
using AutoTest.Projects.Project;
using AutoTest.Projects.Resources;
using Xunit;

namespace AutoTest.Desktop.Tests.Projects;

public sealed class ProjectWorkspaceChangeClassifierTests
{
    private static OpenProjectContext Context(ProjectDefinition definition,
        string path = "C:/AutoTest/ecu.autotest") => new(definition, path, "manifest-hash");

    [Fact]
    public void SavingTestCaseUpdatesExistingTreeNodeWithoutRebuild()
    {
        var plan = AssetEntry.Create(ProjectResourceKinds.TestProject,
            "TEST", "TEST/order.json", new byte[] { 1 });
        var program = AssetEntry.Create("test-program",
            "Case 01", "TEST/case01.json", new byte[] { 2 });
        var definition = ProjectDefinition.Create("ECU");
        definition = definition with { Assets = definition.Assets.Add(plan).Add(program) };
        var edited = program with
        {
            Revision = program.Revision + 1,
            Sha256 = new string('b', 64)
        };
        var changed = definition with
        {
            Revision = definition.Revision + 1,
            Assets = definition.Assets.SetItem(1, edited)
        };
        var delta = ProjectWorkspaceChangeClassifier.Compare(
            Context(definition), Context(changed));
        Assert.False(delta.NeedsTreeRebuild);
        Assert.Contains(program.Id.Value, delta.ChangedAssetIds);
        var node = new ResourceTreeNode(program.Name, "", "", asset: program);
        node.UpdateAssetSnapshot(edited);
        Assert.Same(edited, node.Asset);
    }

    [Fact]
    public void EditingOrderedProjectChangesNavigationStructure()
    {
        var plan = AssetEntry.Create(ProjectResourceKinds.TestProject,
            "TEST", "TEST/order.json", new byte[] { 1 });
        var definition = ProjectDefinition.Create("ECU");
        definition = definition with { Assets = definition.Assets.Add(plan) };
        var updated = definition with
        {
            Assets = definition.Assets.SetItem(0,
                plan with { Revision = 2, Sha256 = new string('c', 64) })
        };
        var delta = ProjectWorkspaceChangeClassifier.Compare(
            Context(definition), Context(updated));
        Assert.True(delta.OrderedTestChanged);
        Assert.True(delta.NeedsTreeRebuild);
    }

    [Fact]
    public void CanMonitorDbcSignatureIgnoresTestEdits()
    {
        var dbc = AssetEntry.Create(ProjectResourceKinds.Dbc,
            "ECU.dbc", "DBC/ECU.dbc", new byte[] { 1 });
        var program = AssetEntry.Create("test-program",
            "CASE", "TEST/CASE.json", new byte[] { 2 });
        var definition = ProjectDefinition.Create("ECU");
        definition = definition with { Assets = definition.Assets.Add(dbc).Add(program) };
        var original = Context(definition);
        var changedTest = original with
        {
            Definition = definition with
            {
                Assets = definition.Assets.SetItem(1, program with
                {
                    Revision = 2, Sha256 = new string('a', 64)
                })
            }
        };
        Assert.Equal(EngineeringCanDecodeCatalog.Fingerprint(original),
            EngineeringCanDecodeCatalog.Fingerprint(changedTest));

        var changedDbc = original with
        {
            Definition = definition with
            {
                Assets = definition.Assets.SetItem(0, dbc with
                {
                    Revision = 2, Sha256 = new string('b', 64)
                })
            }
        };
        Assert.NotEqual(EngineeringCanDecodeCatalog.Fingerprint(original),
            EngineeringCanDecodeCatalog.Fingerprint(changedDbc));
    }

    [Fact]
    public void AutosaveOrMetadataEditDoesNotBecomeAProjectSwitch()
    {
        var original = ProjectDefinition.Create("HydEPB");
        var context = Context(original);
        Assert.False(ProjectWorkspaceChangeClassifier.IsProjectSwitch(
            context, Context(original.WithRevision())));
        Assert.False(ProjectWorkspaceChangeClassifier.IsProjectSwitch(
            context, Context(original with { Name = "HydEPB_绿通" })));
        Assert.True(ProjectWorkspaceChangeClassifier.IsProjectSwitch(null, context));
        Assert.True(ProjectWorkspaceChangeClassifier.IsProjectSwitch(context, null));
        Assert.True(ProjectWorkspaceChangeClassifier.IsProjectSwitch(
            context, Context(original, "C:/AutoTest/another.autotest")));
        Assert.True(ProjectWorkspaceChangeClassifier.IsProjectSwitch(
            context, Context(ProjectDefinition.Create("Other"))));
    }

    [Fact]
    public void SwitchingProjectRequiresTreeRebuild()
    {
        var definition = ProjectDefinition.Create("ECU");
        Assert.True(ProjectWorkspaceChangeClassifier.Compare(
            Context(definition), Context(definition, "C:/AutoTest/new.autotest")).NeedsTreeRebuild);
    }
}
