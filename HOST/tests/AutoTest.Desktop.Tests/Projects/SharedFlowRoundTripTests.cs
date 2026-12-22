using System.IO;
using AutoTest.Desktop.Projects;
using AutoTest.Desktop.Testing;
using AutoTest.Projects.Project;
using AutoTest.Testing.Authoring;
using AutoTest.Testing.Preparation;
using Xunit;

namespace AutoTest.Desktop.Tests.Projects;

/// <summary>Exercises the actual project files and compiler without a station session.</summary>
public sealed class SharedFlowRoundTripTests
{
    [Fact]
    public async Task SharedFlowCallsSurviveEditCopyReopenAndDebugSelection()
    {
        var root = Path.Combine(Path.GetTempPath(), "at-shared-flow-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(root);
        try
        {
            var workspace = new ProjectWorkspaceService();
            var project = await workspace.CreateAsync("隔离工程", root);
            var flowAsset = await workspace.CreatePublicFlowAsync("K");
            var flow = await workspace.OpenPublicFlowEditorAsync(flowAsset.Id);
            var judgement = StepNode.Create("Expect", "S")
                .WithProperty("left", "1").WithProperty("operator", "==")
                .WithProperty("right", "1");
            var loop = StepNode.Create("Loop", "两轮")
                .WithProperty("count", "2").WithSlot("body", judgement);
            var savedFlow = await workspace.SavePublicFlowEditorAsync(flow,
                flow.Document with { Body = [loop] });

            // Discarding a local immutable draft never changes the saved source.
            var cancelled = savedFlow.Document with
            {
                Body = [loop.WithProperty("count", "9")]
            };
            Assert.NotEqual(savedFlow.Document, cancelled);
            var caseAsset = Assert.Single(project.Definition.Assets,
                a => a.Kind == ProjectWorkspaceService.TestProgramKind);
            var caseEdit = await workspace.OpenTestEditorAsync(caseAsset.Id);
            var call = StepNode.Create("CallPublicFlow", "A")
                .WithProperty("flowAssetId", flowAsset.Id.Value.ToString("D"))
                .WithProperty("flowRevision", savedFlow.AssetRevision.ToString())
                .WithProperty("flowSha", savedFlow.FileHash);
            var tx = new StepEditTransaction(caseEdit.Document);
            tx.Insert(TestPhase.Test, null, null, 0, call);
            tx.Insert(TestPhase.Test, null, null, 1, call.CloneNewIds() with { Name = "B" });
            await workspace.SaveTestEditorAsync(caseEdit, tx.Current);

            var other = await workspace.CreateTestProgramAsync("复制目标");
            var otherEdit = await workspace.OpenTestEditorAsync(other.Id);
            var copy = TestStepClipboardSnapshot.Capture(project.Definition.Id.Value,
                tx.Current, call);
            Assert.True(copy.CanPasteInto(project.Definition.Id.Value));
            var pasted = new StepEditTransaction(otherEdit.Document);
            var pastedId = pasted.PasteSnapshot(TestPhase.Test, null, null, 0,
                copy.Tree, copy.RequiredMappings);
            Assert.NotEqual(call.Id, pastedId);
            pasted.Undo();
            Assert.Empty(pasted.Current.Get(TestPhase.Test));
            pasted.Redo();
            await workspace.SaveTestEditorAsync(otherEdit, pasted.Current);

            var ordered = Assert.Single(workspace.Current!.Definition.Assets,
                a => a.Kind == ProjectWorkspaceService.TestProjectKind);
            var order = await workspace.OpenTestProjectEditorAsync(ordered.Id);
            var a = new TestProjectEntry(Guid.NewGuid(), caseAsset.Id.Value, "A", Position: 0);
            var b = new TestProjectEntry(Guid.NewGuid(), caseAsset.Id.Value, "B", Position: 1);
            await workspace.SaveTestProjectEditorAsync(order, order.Document with { Packages = [a, b] });

            // Release the editor references and resolve again from the manifest and files.
            var reopened = new ProjectWorkspaceService();
            await reopened.OpenAsync(project.ManifestPath);
            var saved = await reopened.OpenPublicFlowEditorAsync(flowAsset.Id);
            Assert.Equal("2", Assert.Single(saved.Document.Body).Properties["count"]);
            var snapshot = await AutomaticTestResourceContract.ResolveAsync(reopened.Current!,
                requireProductionJudgement: true);
            Assert.True(snapshot.CanExecute, string.Join("; ", snapshot.Issues));
            Assert.Equal(new[] { a.ItemId, b.ItemId }, snapshot.Cases.Select(x => x.Entry.ItemId));
            Assert.Equal(snapshot.Cases[0].ContentSha256, snapshot.Cases[1].ContentSha256);
            var debugOnly = snapshot.Cases.Where(x => x.Entry.ItemId == b.ItemId).ToArray();
            Assert.Single(debugOnly);
            foreach (var invocation in snapshot.Cases)
            {
                var expanded = PublicFlowRuntimeExpander.Expand(reopened.Current!, invocation.Program);
                var calls = expanded.Get(TestPhase.Test);
                Assert.Equal(new[] { "A", "B" }, calls.Select(x => x.Name.Split(" · ")[0]));
                var loops = calls.Select(x => Assert.Single(x.Slots["body"])).ToArray();
                Assert.All(loops, x => Assert.Equal("2", x.Properties["count"]));
                Assert.NotEqual(loops[0].Id, loops[1].Id);
                Assert.NotEqual(Assert.Single(loops[0].Slots["body"]).Id,
                    Assert.Single(loops[1].Slots["body"]).Id);
                var plan = new PlanCompiler().Prepare(expanded);
                Assert.Empty(plan.Diagnostics);
                Assert.True(plan.ValidateFingerprint());
            }
            var afterDebug = await AutomaticTestResourceContract.ResolveAsync(reopened.Current!);
            Assert.Equal(new[] { a.ItemId, b.ItemId }, afterDebug.Cases.Select(x => x.Entry.ItemId));
        }
        finally { Directory.Delete(root, recursive: true); }
    }

    [Fact]
    public async Task ChangedFlowRequiresExplicitRebindingAndExternalEditsCannotBeOverwritten()
    {
        var root = Path.Combine(Path.GetTempPath(), "at-flow-conflict-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(root);
        try
        {
            var workspace = new ProjectWorkspaceService();
            var project = await workspace.CreateAsync("隔离工程", root);
            var asset = await workspace.CreatePublicFlowAsync("K");
            var opened = await workspace.OpenPublicFlowEditorAsync(asset.Id);
            var wait = StepNode.Create("Wait", "等待").WithProperty("milliseconds", "100");
            var first = await workspace.SavePublicFlowEditorAsync(opened,
                opened.Document with { Body = [wait] });
            var caseAsset = Assert.Single(project.Definition.Assets,
                a => a.Kind == ProjectWorkspaceService.TestProgramKind);
            var editor = await workspace.OpenTestEditorAsync(caseAsset.Id);
            var call = StepNode.Create("CallPublicFlow", "调用 K")
                .WithProperty("flowAssetId", asset.Id.Value.ToString("D"))
                .WithProperty("flowRevision", first.AssetRevision.ToString())
                .WithProperty("flowSha", first.FileHash);
            var tx = new StepEditTransaction(editor.Document);
            tx.Insert(TestPhase.Test, null, null, 0, call);
            await workspace.SaveTestEditorAsync(editor, tx.Current);

            var second = await workspace.SavePublicFlowEditorAsync(first,
                first.Document with { Body = [wait.WithProperty("milliseconds", "200")] });
            Assert.Throws<InvalidDataException>(() =>
                PublicFlowRuntimeExpander.Expand(workspace.Current!, tx.Current));
            tx.SetProperty(call.Id, "flowRevision", second.AssetRevision.ToString());
            tx.SetProperty(call.Id, "flowSha", second.FileHash);
            var expanded = PublicFlowRuntimeExpander.Expand(workspace.Current!, tx.Current);
            Assert.Equal("200", Assert.Single(Assert.Single(expanded.Get(TestPhase.Test))
                .Slots["body"]).Properties["milliseconds"]);
            tx.Undo();
            Assert.Throws<InvalidDataException>(() =>
                PublicFlowRuntimeExpander.Expand(workspace.Current!, tx.Current));

            // A separately modified resource must remain untouched on save failure.
            await File.AppendAllTextAsync(second.FilePath, "\n ");
            var originalBytes = await File.ReadAllBytesAsync(second.FilePath);
            var revision = workspace.Current!.Definition.Revision;
            var conflict = await Assert.ThrowsAsync<ProjectDataException>(() => workspace.SavePublicFlowEditorAsync(
                second, second.Document with { Body = [wait.WithProperty("milliseconds", "300")] }));
            Assert.Equal("FILE_CHANGED", conflict.Code);
            Assert.Equal(originalBytes, await File.ReadAllBytesAsync(second.FilePath));
            Assert.Equal(revision, workspace.Current!.Definition.Revision);
        }
        finally { Directory.Delete(root, recursive: true); }
    }
}
