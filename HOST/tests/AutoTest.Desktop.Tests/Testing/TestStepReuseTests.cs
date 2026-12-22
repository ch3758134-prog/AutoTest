using System.Collections.Immutable;
using System.IO;
using System.Xml.Linq;
using AutoTest.Contracts;
using AutoTest.Core;
using AutoTest.Desktop.Testing;
using AutoTest.Desktop.Projects;
using AutoTest.Testing.Preparation;
using AutoTest.Testing.Authoring;
using Xunit;

namespace AutoTest.Desktop.Tests.Testing;

/// <summary>
/// TEST reuse must be independent of open editor tabs and must never
/// silently replace a target case's physical resource mappings.
/// These are source/authoring tests, not real ECU execution tests.
/// </summary>
public sealed class TestStepReuseTests
{
    private static readonly Guid ProjectId = Guid.NewGuid();

    private static TestTargetMapping CanTarget(uint id) =>
        new("RAW-ECU-CAN", TestTargetKind.RawCan, default, 0, "",
            BusRole.DutCan, id);

    [Fact]
    public void CopyFromClosedCasePastesWholeSubtreeWithFreshIdsAndMappings()
    {
        var mapping = CanTarget(0x321);
        var child = StepNode.Create("Write", "发送测试报文")
            .WithProperty("target", mapping.Name);
        var original = StepNode.Create("Sequence", "准备通讯")
            .WithSlot("body", child);
        var source = TestDocument.Create("来源用例") with
        {
            Phases = TestDocument.Create("临时").Phases.SetItem(TestPhase.Test,
                ImmutableArray.Create(original)),
            Mappings = ImmutableArray.Create(mapping)
        };
        var copied = TestStepClipboardSnapshot.Capture(ProjectId, source, original);
        TestStepClipboard.Copy(copied);
        var target = new StepEditTransaction(TestDocument.Create("目标用例"));
        var pasted = target.PasteSnapshot(TestPhase.Test, null, null, 0,
            TestStepClipboard.Current!.Tree, TestStepClipboard.Current.RequiredMappings);
        var inserted = Assert.Single(target.Current.Get(TestPhase.Test));
        Assert.Equal(pasted, inserted.Id);
        Assert.NotEqual(original.Id, inserted.Id);
        Assert.NotEqual(child.Id, Assert.Single(inserted.Slots["body"]).Id);
        Assert.Equal("准备通讯", inserted.Name);
        Assert.Equal(mapping, Assert.Single(target.Current.Mappings));
        // Source document and copied snapshot remain intact. A second paste
        // produces a new independent step, without duplicate mapping entries.
        target.PasteSnapshot(TestPhase.Test, null, null, 1,
            copied.Tree, copied.RequiredMappings);
        Assert.Equal(2, target.Current.Get(TestPhase.Test).Length);
        Assert.NotEqual(target.Current.Get(TestPhase.Test)[0].Id,
            target.Current.Get(TestPhase.Test)[1].Id);
        Assert.Single(target.Current.Mappings);
        target.Undo();
        Assert.Single(target.Current.Get(TestPhase.Test));
        target.Redo();
        Assert.Equal(2, target.Current.Get(TestPhase.Test).Length);
        Assert.Single(source.Get(TestPhase.Test));
    }

    [Fact]
    public void CopiedWaveGroupRemapsItsOwnStartAnchorAndCaptureKey()
    {
        var start = StepNode.Create("WaveStart", "开始采样")
            .WithProperty("captureKey", "capture_original");
        var stop = StepNode.Create("WaveStop", "结束采样")
            .WithProperty("captureKey", "capture_original");
        var verdict = StepNode.Create("WaveCheck", "判定")
            .WithProperty("startStepId", start.Id.ToString());
        var bundle = StepNode.Create("Sequence", "波形测试")
            .WithSlot("body", start, stop, verdict);
        var target = new StepEditTransaction(TestDocument.Create("用例 B"));
        var id = target.PasteSnapshot(TestPhase.Test, null, null, 0, bundle, []);
        Assert.NotEqual(bundle.Id, id);
        var cloned = Assert.Single(target.Current.Get(TestPhase.Test));
        var children = cloned.Slots["body"];
        Assert.Equal(3, children.Length);
        Assert.NotEqual(start.Id, children[0].Id);
        Assert.Equal(children[0].Id.ToString(),
            children[2].Properties["startStepId"]);
        Assert.NotEqual("capture_original", children[0].Properties["captureKey"]);
        Assert.Equal(children[0].Properties["captureKey"],
            children[1].Properties["captureKey"]);
    }

    [Fact]
    public void MappingConflictCannotAlterExistingTargetCase()
    {
        var copied = StepNode.Create("Write", "写入").WithProperty("target", "RAW-ECU-CAN");
        var target = new StepEditTransaction(TestDocument.Create("目标用例") with
        {
            Mappings = ImmutableArray.Create(CanTarget(0x123))
        });
        var before = target.Current;
        var error = Assert.Throws<InvalidOperationException>(() =>
            target.PasteSnapshot(TestPhase.Test, null, null, 0,
                copied, [CanTarget(0x321)]));
        Assert.Contains("不一致", error.Message);
        Assert.Same(before, target.Current);
        Assert.False(target.CanUndo);
    }

    [Fact]
    public void CrossProjectPasteRequiresExplicitResourceBinding()
    {
        var doc = TestDocument.Create("来源") with
        {
            Mappings = ImmutableArray.Create(CanTarget(0x123))
        };
        var raw = StepNode.Create("Write", "发送")
            .WithProperty("target", "RAW-ECU-CAN");
        var copy = TestStepClipboardSnapshot.Capture(ProjectId, doc, raw);
        Assert.True(copy.CanPasteInto(ProjectId));
        Assert.False(copy.CanPasteInto(Guid.NewGuid()));
        var flow = StepNode.Create("CallPublicFlow", "调用流程")
            .WithProperty("flowAssetId", Guid.NewGuid().ToString("D"));
        Assert.False(TestStepClipboardSnapshot.Capture(ProjectId, doc, flow)
            .CanPasteInto(Guid.NewGuid()));
        var wait = StepNode.Create("Wait", "等待")
            .WithProperty("milliseconds", "100");
        Assert.True(TestStepClipboardSnapshot.Capture(ProjectId, doc, wait)
            .CanPasteInto(Guid.NewGuid()));
    }

    [Fact]
    public async Task InsertedFlowExpandsIntoRealTestPlanAndKeepsIndependentCallIdentity()
    {
        var root = Path.Combine(Path.GetTempPath(),
            "autotest-flow-insert-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(root);
        try
        {
            var workspace = new ProjectWorkspaceService();
            await workspace.CreateAsync("共享动作工程", root);
            var asset = await workspace.CreatePublicFlowAsync("稳定等待");
            var opened = await workspace.OpenPublicFlowEditorAsync(asset.Id);
            var saved = await workspace.SavePublicFlowEditorAsync(opened,
                opened.Document with
                {
                    Body = [StepNode.Create("Wait", "同步等待")
                        .WithProperty("milliseconds", "150")]
                });
            var catalog = StepDescriptorCatalog.Builtins();
            var document = new StepEditTransaction(TestDocument.Create("用例 A"));
            for (var i = 0; i < 2; i++)
            {
                var call = catalog.CreateNodeForAction("call-public-flow")
                    .WithProperty("flowAssetId", asset.Id.Value.ToString("D"))
                    .WithProperty("flowRevision", saved.AssetRevision.ToString())
                    .WithProperty("flowSha", saved.FileHash);
                document.Insert(TestPhase.Test, null, null, i, call);
            }
            var materialized = PublicFlowRuntimeExpander.Expand(
                workspace.Current!, document.Current);
            Assert.Equal(2, materialized.Get(TestPhase.Test).Length);
            Assert.All(materialized.Get(TestPhase.Test),
                step => Assert.Equal("Sequence", step.Type));
            var first = Assert.Single(materialized.Get(TestPhase.Test)[0].Slots["body"]);
            var second = Assert.Single(materialized.Get(TestPhase.Test)[1].Slots["body"]);
            Assert.Equal("150", first.Properties["milliseconds"]);
            Assert.NotEqual(first.Id, second.Id);
            var plan = new PlanCompiler().Prepare(materialized, allowRealOperations: true);
            Assert.Empty(plan.Diagnostics);
        }
        finally
        {
            Directory.Delete(root, recursive: true);
        }
    }

    [Fact]
    public void PublicFlowCanBeInsertedDirectlyAndUsesPinnedResourceProperties()
    {
        var catalog = StepDescriptorCatalog.Builtins();
        var action = Assert.Single(catalog.Actions, a => a.Key == "call-public-flow");
        Assert.Equal("CallPublicFlow", action.StepType);
        var id = Guid.NewGuid();
        var node = catalog.CreateNodeForAction("call-public-flow")
            .WithProperty("flowAssetId", id.ToString("D"))
            .WithProperty("flowRevision", "3")
            .WithProperty("flowSha", new string('a', 64));
        var transaction = new StepEditTransaction(TestDocument.Create("复用流程"));
        transaction.Insert(TestPhase.Test, null, null, 0, node);
        Assert.Equal(id.ToString("D"),
            Assert.Single(transaction.Current.Get(TestPhase.Test))
                .Properties["flowAssetId"]);
        Assert.True(transaction.CanUndo);
        var view = XDocument.Load(Path.Combine(AppContext.BaseDirectory,
            "WorkbenchContracts", "TestEditorView.xaml"));
        Assert.Contains(view.Descendants(),
            x => (string?)x.Attribute("Command") == "{Binding InsertPublicFlowCommand}");
    }
    [Fact]
    public void MultiStepSelectionPastesInOrderWithSharedWaveReferencesAndOneUndo()
    {
        var start = StepNode.Create("WaveStart", "开始采集")
            .WithProperty("captureKey", "session_1");
        var stop = StepNode.Create("WaveStop", "停止采集")
            .WithProperty("captureKey", "session_1");
        var check = StepNode.Create("WaveCheck", "波形判定")
            .WithProperty("startStepId", start.Id.ToString())
            .WithProperty("captureKey", "session_1");
        var source = TestDocument.Create("来源") with
        {
            Phases = TestDocument.Create("临时").Phases.SetItem(TestPhase.Test,
                ImmutableArray.Create(start, stop, check))
        };
        var snapshot = TestStepClipboardSnapshot.Capture(ProjectId, source,
            new[] { start, stop, check });
        Assert.Equal(3, snapshot.Trees.Length);

        var target = new StepEditTransaction(TestDocument.Create("目标"));
        var ids = target.PasteSnapshots(TestPhase.Test, null, null, 0,
            snapshot.Trees, snapshot.RequiredMappings);
        Assert.Equal(3, ids.Length);
        var pasted = target.Current.Get(TestPhase.Test);
        Assert.Equal(new[] { "开始采集", "停止采集", "波形判定" },
            pasted.Select(x => x.Name));
        Assert.All(pasted, x => Assert.DoesNotContain(x.Id,
            new[] { start.Id, stop.Id, check.Id }));
        Assert.Equal(pasted[0].Id.ToString(), pasted[2].Properties["startStepId"]);
        Assert.Equal(pasted[0].Properties["captureKey"],
            pasted[1].Properties["captureKey"]);
        Assert.Equal(pasted[0].Properties["captureKey"],
            pasted[2].Properties["captureKey"]);
        Assert.NotEqual("session_1", pasted[0].Properties["captureKey"]);

        target.Undo();
        Assert.Empty(target.Current.Get(TestPhase.Test));
        Assert.False(target.CanUndo);
        target.Redo();
        Assert.Equal(3, target.Current.Get(TestPhase.Test).Length);
    }

    [Fact]
    public void MultiStepResourceConflictDoesNotPartiallyInsertOrChangeUndo()
    {
        var first = StepNode.Create("Write", "CAN A")
            .WithProperty("target", "RAW-ECU-CAN");
        var second = StepNode.Create("Wait", "等待")
            .WithProperty("milliseconds", "20");
        var target = new StepEditTransaction(TestDocument.Create("目标") with
        {
            Mappings = ImmutableArray.Create(CanTarget(0x123))
        });
        var prior = target.Current;
        Assert.Throws<InvalidOperationException>(() =>
            target.PasteSnapshots(TestPhase.Test, null, null, 0,
                [first, second], [CanTarget(0x321)]));
        Assert.Same(prior, target.Current);
        Assert.False(target.CanUndo);
    }

    [Fact]
    public void DeletingMultipleSiblingsIsOneUndoAndRejectsMixedParents()
    {
        var first = StepNode.Create("Wait", "A");
        var second = StepNode.Create("Wait", "B");
        var nested = StepNode.Create("Wait", "Nested");
        var group = StepNode.Create("Sequence", "Group").WithSlot("body", nested);
        var source = TestDocument.Create("批量") with
        {
            Phases = TestDocument.Create("临时").Phases.SetItem(TestPhase.Test,
                ImmutableArray.Create(first, second, group))
        };
        var edit = new StepEditTransaction(source);
        var prior = edit.Current;
        Assert.Throws<InvalidOperationException>(() =>
            edit.DeleteMany([first.Id, nested.Id]));
        Assert.Same(prior, edit.Current);
        Assert.False(edit.CanUndo);
        edit.DeleteMany([first.Id, second.Id]);
        Assert.Equal(group.Id, Assert.Single(edit.Current.Get(TestPhase.Test)).Id);
        edit.Undo();
        Assert.Equal(3, edit.Current.Get(TestPhase.Test).Length);
        Assert.False(edit.CanUndo);
    }

    [Fact]
    public void ProfessionalTestTreeIsTheSingleVisibleStepEditor()
    {
        var view = XDocument.Load(Path.Combine(AppContext.BaseDirectory,
            "WorkbenchContracts", "TestEditorView.xaml"));
        var tree = Assert.Single(view.Descendants(),
            x => (string?)x.Attribute(
                XName.Get("Name", "http://schemas.microsoft.com/winfx/2006/xaml")) ==
                "ProfessionalStepsTree");
        Assert.Equal("DataGrid", tree.Name.LocalName);
        Assert.Equal("Extended", (string?)tree.Attribute("SelectionMode"));
        Assert.Contains("VisibleStepRows", (string?)tree.Attribute("ItemsSource") ?? "");
        Assert.DoesNotContain(view.Descendants(),
            x => (string?)x.Attribute(
                XName.Get("Name", "http://schemas.microsoft.com/winfx/2006/xaml")) ==
                "StepsList");
        Assert.Contains(tree.Descendants(),
            x => x.Name.LocalName == "DataGridTemplateColumn");
    }

    [Fact]
    public void ExtractingContiguousStepsReplacesRangeWithOneCallAndIsUndoable()
    {
        var before = StepNode.Create("Wait", "开头");
        var a = StepNode.Create("Wait", "步骤 A");
        var b = StepNode.Create("Wait", "步骤 B");
        var after = StepNode.Create("Wait", "末尾");
        var source = TestDocument.Create("用例") with
        {
            Phases = TestDocument.Create("临时").Phases.SetItem(TestPhase.Test,
                ImmutableArray.Create(before, a, b, after))
        };
        var edit = new StepEditTransaction(source);
        var flowId = AssetId.New();
        var call = StepDescriptorCatalog.Builtins()
            .CreateNodeForAction("call-public-flow")
            .WithProperty("flowAssetId", flowId.ToString())
            .WithProperty("flowRevision", "2")
            .WithProperty("flowSha", new string('c', 64));
        edit.ReplaceSelectionWithCall([a.Id, b.Id], call);
        var rows = edit.Current.Get(TestPhase.Test);
        Assert.Equal(3, rows.Length);
        Assert.Equal(before.Id, rows[0].Id);
        Assert.Equal(call.Id, rows[1].Id);
        Assert.Equal(after.Id, rows[2].Id);
        edit.Undo();
        Assert.Equal(new[] { before.Id, a.Id, b.Id, after.Id },
            edit.Current.Get(TestPhase.Test).Select(x => x.Id));
        Assert.False(edit.CanUndo);
        edit.Redo();
        Assert.Equal(call.Id, edit.Current.Get(TestPhase.Test)[1].Id);
    }

    [Fact]
    public void ExtractingDisconnectedStepsIsRejectedWithoutChanges()
    {
        var a = StepNode.Create("Wait", "A");
        var b = StepNode.Create("Wait", "B");
        var c = StepNode.Create("Wait", "C");
        var source = TestDocument.Create("用例") with
        {
            Phases = TestDocument.Create("临时").Phases.SetItem(TestPhase.Test,
                ImmutableArray.Create(a, b, c))
        };
        var edit = new StepEditTransaction(source);
        var call = StepNode.Create("CallPublicFlow", "公共动作");
        var exception = Assert.Throws<InvalidOperationException>(() =>
            edit.ReplaceSelectionWithCall([a.Id, c.Id], call));
        Assert.Contains("连续", exception.Message);
        Assert.Same(source, edit.Current);
        Assert.False(edit.CanUndo);
    }


    [Fact]
    public void EngineeringWorkspaceKeepsVisibleClosableDocumentTabs()
    {
        var view = XDocument.Load(Path.Combine(AppContext.BaseDirectory,
            "WorkbenchContracts", "MainWindow.xaml"));
        var tabs = Assert.Single(view.Descendants(),
            x => (string?)x.Attribute(
                XName.Get("Name", "http://schemas.microsoft.com/winfx/2006/xaml")) ==
                "DocumentTabs");
        Assert.NotEqual("Collapsed", (string?)tabs.Attribute("Visibility"));
        Assert.Equal("{Binding OpenEditors}", (string?)tabs.Attribute("ItemsSource"));
        Assert.Contains(tabs.Descendants(),
            x => (string?)x.Attribute("Click") == "CloseEditorTab_Click");
    }

    [Fact]
    public void BatchReorderPreservesOrderAndCanUndoInOneOperation()
    {
        var a = StepNode.Create("Wait", "A");
        var b = StepNode.Create("Wait", "B");
        var c = StepNode.Create("Wait", "C");
        var d = StepNode.Create("Wait", "D");
        var e = StepNode.Create("Wait", "E");
        var source = TestDocument.Create("用例") with
        {
            Phases = TestDocument.Create("临时").Phases.SetItem(
                TestPhase.Test, ImmutableArray.Create(a, b, c, d, e))
        };
        var edit = new StepEditTransaction(source);
        edit.MoveSelection([b.Id, d.Id], -1);
        Assert.Equal(new[] { b.Id, a.Id, d.Id, c.Id, e.Id },
            edit.Current.Get(TestPhase.Test).Select(x => x.Id));
        edit.Undo();
        Assert.Equal(new[] { a.Id, b.Id, c.Id, d.Id, e.Id },
            edit.Current.Get(TestPhase.Test).Select(x => x.Id));
        Assert.False(edit.CanUndo);
        edit.MoveSelection([b.Id, c.Id], 1);
        Assert.Equal(new[] { a.Id, d.Id, b.Id, c.Id, e.Id },
            edit.Current.Get(TestPhase.Test).Select(x => x.Id));
    }

    [Fact]
    public void BatchReorderRejectsBoundaryAndMixedHierarchy()
    {
        var a = StepNode.Create("Wait", "A");
        var nested = StepNode.Create("Wait", "Nested");
        var group = StepNode.Create("Sequence", "Group").WithSlot("body", nested);
        var source = TestDocument.Create("用例") with
        {
            Phases = TestDocument.Create("临时").Phases.SetItem(
                TestPhase.Test, ImmutableArray.Create(a, group))
        };
        var edit = new StepEditTransaction(source);
        Assert.Throws<InvalidOperationException>(() => edit.MoveSelection([a.Id], -1));
        Assert.Throws<InvalidOperationException>(() =>
            edit.MoveSelection([a.Id, nested.Id], 1));
        Assert.Same(source, edit.Current);
        Assert.False(edit.CanUndo);
    }


    [Fact]
    public void NativeMultiDragReordersSelectedSiblingsAsOneUndoableTransaction()
    {
        var a = StepNode.Create("Wait", "A");
        var b = StepNode.Create("Wait", "B");
        var c = StepNode.Create("Wait", "C");
        var d = StepNode.Create("Wait", "D");
        var e = StepNode.Create("Wait", "E");
        var source = TestDocument.Create("拖动") with
        {
            Phases = TestDocument.Create("临时").Phases.SetItem(TestPhase.Test,
                ImmutableArray.Create(a, b, c, d, e))
        };
        var editor = new StepEditTransaction(source);
        editor.MoveSelectionRelative([b.Id, d.Id], e.Id, after: true);
        Assert.Equal(new[] { a.Id, c.Id, e.Id, b.Id, d.Id },
            editor.Current.Get(TestPhase.Test).Select(step => step.Id));
        editor.Undo();
        Assert.Equal(new[] { a.Id, b.Id, c.Id, d.Id, e.Id },
            editor.Current.Get(TestPhase.Test).Select(step => step.Id));
        Assert.False(editor.CanUndo);
        editor.Redo();
        Assert.Equal(new[] { a.Id, c.Id, e.Id, b.Id, d.Id },
            editor.Current.Get(TestPhase.Test).Select(step => step.Id));
    }

    [Fact]
    public void NativeMultiDragRejectsUnsafeTargetsWithoutPartialReordering()
    {
        var a = StepNode.Create("Wait", "A");
        var b = StepNode.Create("Wait", "B");
        var child = StepNode.Create("Wait", "child");
        var group = StepNode.Create("Sequence", "Group").WithSlot("body", child);
        var source = TestDocument.Create("拖动") with
        {
            Phases = TestDocument.Create("临时").Phases.SetItem(TestPhase.Test,
                ImmutableArray.Create(a, b, group))
        };
        var editor = new StepEditTransaction(source);
        Assert.Throws<InvalidOperationException>(() =>
            editor.MoveSelectionRelative([a.Id, child.Id], b.Id, after: true));
        Assert.Throws<InvalidOperationException>(() =>
            editor.MoveSelectionRelative([a.Id], a.Id, after: false));
        Assert.Throws<InvalidOperationException>(() =>
            editor.MoveSelectionRelative([b.Id], child.Id, after: false));
        Assert.Same(source, editor.Current);
        Assert.False(editor.CanUndo);
    }

}
