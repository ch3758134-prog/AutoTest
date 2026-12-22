using AutoTest.Core;
using AutoTest.Desktop.Testing;
using AutoTest.Testing.Authoring;
using AutoTest.Testing.Runtime;
using Xunit;

namespace AutoTest.Desktop.Tests.Testing;

public sealed class TestEditorInteractionStateTests
{
    [Fact]
    public void DeferredTestAutosaveNeverPersistsUnappliedStepProperties()
    {
        var source = File.ReadAllText(Path.Combine(AppContext.BaseDirectory,
            "WorkbenchContracts", "TestEditorViewModel.cs"));
        var start = source.IndexOf("_autosaveTimer.Tick += async", StringComparison.Ordinal);
        var end = source.IndexOf("_session = session;", start, StringComparison.Ordinal);
        Assert.True(start >= 0 && end > start);
        var tick = source[start..end];
        Assert.Contains("_autosaveTimer.Stop();", tick);
        Assert.Contains("HasNewStepDraft", tick);
        Assert.Contains("CanAutoPersist?.Invoke() == false", tick);
        Assert.Contains("if (IsDirty) _autosaveTimer.Start();", tick);
        Assert.Contains("if (IsDirty) await SaveAsync(silent: true);", tick);
        // Both the permission check and SaveAsync are inside the existing
        // async-void exception boundary instead of crashing WPF.
        Assert.True(tick.IndexOf("try", StringComparison.Ordinal) <
            tick.IndexOf("CanAutoPersist?.Invoke()", StringComparison.Ordinal));
        Assert.Contains("catch (Exception error)", tick);
    }

    [Fact]
    public void TestEditorDirtyCacheTracksImmutableUndoRedoAndSavedSnapshot()
    {
        var saved = TestDocument.Create("large TEST");
        var transaction = new StepEditTransaction(saved);
        Assert.Same(saved, transaction.Current);
        transaction.Insert(TestPhase.Test, null, null, 0,
            StepNode.Create("Wait"));
        var changed = transaction.Current;
        Assert.NotSame(saved, changed);
        Assert.NotEqual(TestDocumentCodec.Serialize(saved),
            TestDocumentCodec.Serialize(changed));
        transaction.Undo();
        Assert.Same(saved, transaction.Current);
        transaction.Redo();
        Assert.Same(changed, transaction.Current);

        // The WPF property reads the same immutable instances until a
        // genuine authoring edit/undo/save. This prevents repeated full
        // serialization on selection, scroll or command CanExecute.
        var source = File.ReadAllText(Path.Combine(AppContext.BaseDirectory,
            "WorkbenchContracts", "TestEditorViewModel.cs"));
        Assert.Contains("ReferenceEquals(saved, _dirtySavedInstance)", source);
        Assert.Contains("ReferenceEquals(current, _dirtyCurrentInstance)", source);
        Assert.Contains("_dirtySavedBytes = TestDocumentCodec.Serialize(saved)", source);
        Assert.Contains("ReferenceEquals(current, _serializedCurrentInstance)", source);
        Assert.Contains("var projectedDocument = SerializeCurrentDocument()", source);
        Assert.Contains("!string.Equals(SerializeCurrentDocument()", source);
    }

    [Fact]
    public void StableStepAndBranchIdentitySurviveTreeRebuild()
    {
        var phase = new StepTreeItem(StepTreeItemKind.Phase, TestPhase.Test, "测试");
        var step = StepNode.Create("If", "条件").WithSlot("then").WithSlot("else");
        var original = new StepTreeItem(StepTreeItemKind.Step, TestPhase.Test, "IF",
            phase, step, index: 0);
        phase.Children.Add(original);
        var then = new StepTreeItem(StepTreeItemKind.Slot, TestPhase.Test, "THEN",
            original, slot: "then");
        original.Children.Add(then);
        var key = StepSelectionKey.Of(then)!.Value;

        var recreatedPhase = new StepTreeItem(StepTreeItemKind.Phase, TestPhase.Test, "测试");
        var recreatedStep = new StepTreeItem(StepTreeItemKind.Step, TestPhase.Test, "IF",
            recreatedPhase, step, index: 0);
        recreatedPhase.Children.Add(recreatedStep);
        var recreatedThen = new StepTreeItem(StepTreeItemKind.Slot, TestPhase.Test, "THEN",
            recreatedStep, slot: "then");
        recreatedStep.Children.Add(recreatedThen);

        Assert.Same(recreatedThen, key.FindIn([recreatedPhase]));
    }

    [Fact]
    public void ThenAndElseHaveDifferentInsertionAndSelectionIdentities()
    {
        var phase = new StepTreeItem(StepTreeItemKind.Phase, TestPhase.Test, "测试");
        var parent = StepNode.Create("If", "条件").WithSlot("then").WithSlot("else");
        var conditional = new StepTreeItem(StepTreeItemKind.Step, TestPhase.Test,
            "IF", phase, parent, index: 0);
        phase.Children.Add(conditional);
        var then = new StepTreeItem(StepTreeItemKind.Slot, TestPhase.Test,
            "THEN", conditional, slot: "then");
        var otherwise = new StepTreeItem(StepTreeItemKind.Slot, TestPhase.Test,
            "ELSE", conditional, slot: "else");
        conditional.Children.Add(then);
        conditional.Children.Add(otherwise);

        var thenKey = StepSelectionKey.Of(then);
        var elseKey = StepSelectionKey.Of(otherwise);
        Assert.NotEqual(thenKey, elseKey);
        Assert.Same(then, thenKey!.Value.FindIn([phase]));
        Assert.Same(otherwise, elseKey!.Value.FindIn([phase]));

        var thenInsertion = StepInsertionTarget.Resolve(then, StepInsertionMode.Append);
        var elseInsertion = StepInsertionTarget.Resolve(otherwise, StepInsertionMode.Append);
        Assert.Equal(parent.Id, thenInsertion.ParentId);
        Assert.Equal(parent.Id, elseInsertion.ParentId);
        Assert.Equal("then", thenInsertion.Slot);
        Assert.Equal("else", elseInsertion.Slot);

        var state = new TestEditorInteractionState();
        Assert.True(state.TryNavigate(thenKey, () => true));
        Assert.False(state.TryNavigate(elseKey, () => false));
        Assert.Equal(thenKey, state.Selection);
    }

    [Fact]
    public void ValidationFailureDoesNotMoveSelection()
    {
        var state = new TestEditorInteractionState();
        var first = new StepSelectionKey(TestPhase.Prepare, StepTreeItemKind.Phase);
        var next = new StepSelectionKey(TestPhase.Test, StepTreeItemKind.Phase);
        Assert.True(state.TryNavigate(first, () => true));
        Assert.False(state.TryNavigate(next, () => false));
        Assert.Equal(first, state.Selection);
    }

    [Fact]
    public void OlderInspectorLoadCannotReplaceNewerChoice()
    {
        var state = new TestEditorInteractionState();
        var old = state.NextInspectorRequest();
        var current = state.NextInspectorRequest();
        Assert.False(state.IsCurrentInspectorRequest(old));
        Assert.True(state.IsCurrentInspectorRequest(current));
    }

    [Fact]
    public void CollapsedStateSurvivesProjectionRefresh()
    {
        var phase = new StepTreeItem(StepTreeItemKind.Phase, TestPhase.Test, "测试");
        var state = new TestEditorInteractionState();
        state.ToggleCollapsed(phase);
        Assert.True(state.IsCollapsed(new StepTreeItem(
            StepTreeItemKind.Phase, TestPhase.Test, "测试")));
    }
    [Fact]
    public void RealStepTransitionsUpdateTheSameEditorRowWithoutRebuildingTheList()
    {
        var phase = new StepTreeItem(StepTreeItemKind.Phase, TestPhase.Test, "测试");
        var source = StepNode.Create("Wait", "等待周期报文");
        var item = new StepTreeItem(StepTreeItemKind.Step, TestPhase.Test,
            source.Name, phase, source, index: 0);
        phase.Children.Add(item);
        var row = new StepRowProjection(item, depth: 0);
        var sameRow = row;

        Assert.Equal("未执行", row.State);
        row.MarkRunning();
        Assert.Same(sameRow, row);
        Assert.Equal("执行中", row.State);
        Assert.Equal("Running", row.StateTone);
        row.ApplyExecutionFact(new RealStepFact(source.Id, "Wait",
            RealStepStatus.Completed, "", "", "", DateTimeOffset.UtcNow));
        Assert.Same(sameRow, row);
        Assert.Equal("执行成功", row.State);
        Assert.Equal("Idle", row.StateTone);

        row.MarkRunning();
        row.ApplyExecutionFact(new RealStepFact(source.Id, "Wait",
            RealStepStatus.DeviceError, "", "", "CAN timeout", DateTimeOffset.UtcNow));
        Assert.Equal("设备错误", row.State);
        Assert.Equal("Error", row.StateTone);
        Assert.Equal("CAN timeout", row.StateDetail);
        Assert.True(row.HasRealExecutionError);
    }

    [Fact]
    public void TestEditorShowsPASSOnlyForTrueAssertionSteps()
    {
        var phase = new StepTreeItem(StepTreeItemKind.Phase, TestPhase.Test, "测试");
        var source = StepNode.Create("Expect", "驻车信号判定");
        var item = new StepTreeItem(StepTreeItemKind.Step, TestPhase.Test,
            source.Name, phase, source, index: 0);
        var row = new StepRowProjection(item, depth: 0);
        row.MarkRunning();
        row.ApplyExecutionFact(new RealStepFact(source.Id, "Expect",
            RealStepStatus.Completed, "1", "1", "Expectation met", DateTimeOffset.UtcNow));
        Assert.Equal("判定通过", row.State);
        Assert.Equal("Done", row.StateTone);
    }

    [Fact]
    public void OrdinaryStepNavigationUsesStableRowLookupAndTargetedCommandNotifications()
    {
        var source = File.ReadAllText(Path.Combine(AppContext.BaseDirectory,
            "WorkbenchContracts", "TestEditorViewModel.cs"));
        Assert.Contains("_stepRowsByItem.TryGetValue(item, out var selected)", source);
        Assert.Contains("_stepRowsByItem.Clear();", source);
        Assert.Contains("_stepRowsByItem.Add(item, row);", source);
        Assert.Contains("_stepRowsById.TryGetValue(step, out var activeRows)", source);
        Assert.Contains("_stepRowsById.TryGetValue(fact.Step, out var finishedRows)", source);
        Assert.DoesNotContain("StepRows.Where(x => x.Item.Step?.Id == step)", source);
        Assert.DoesNotContain("StepRows.Where(x => x.Item.Step?.Id == fact.Step)", source);
        var from = source.IndexOf("private void UpdateInspector()", StringComparison.Ordinal);
        var to = source.IndexOf("private string DefaultTargetName(", from,
            StringComparison.Ordinal);
        Assert.True(from >= 0 && to > from);
        var selection = source[from..to];
        Assert.Contains("RefreshSelectionCommands();", selection);
        Assert.DoesNotContain("RefreshCommands();", selection);
        var all = source[source.IndexOf("private void RefreshCommands()",
            StringComparison.Ordinal)..];
        Assert.Contains("RefreshSelectionCommands();", all);
        Assert.Contains("SaveCommand?.RaiseCanExecuteChanged();", all);
    }

    [Fact]
    public void RunToTargetIsAcknowledgedByEngineEventBeforeDeferredUiPaint()
    {
        var source = File.ReadAllText(Path.Combine(AppContext.BaseDirectory,
            "WorkbenchContracts", "TestEditorViewModel.cs"));
        var handler = source.IndexOf("void OnEngineeringStepPaused(", StringComparison.Ordinal);
        var eventRecord = source.IndexOf(
            "System.Threading.Volatile.Write(ref reachedRunToTarget, true);",
            handler, StringComparison.Ordinal);
        var uiCallback = source.IndexOf("void ShowPaused()", handler,
            StringComparison.Ordinal);
        Assert.True(handler >= 0 && eventRecord > handler &&
            uiCallback > eventRecord,
            "Run-to reach is a physical executor fact, not deferred WPF selection state.");
        Assert.Contains("System.Threading.Volatile.Read(ref reachedRunToTarget)",
            source);
    }

    [Fact]
    public void TypingInTestSearchNeverRebuildsAnEditingDocument()
    {
        var source = File.ReadAllText(Path.Combine(AppContext.BaseDirectory,
            "WorkbenchContracts", "TestEditorViewModel.cs"));
        var setter = source.IndexOf("public string StepFind", StringComparison.Ordinal);
        var next = source.IndexOf("public int SearchMatchCount", setter,
            StringComparison.Ordinal);
        Assert.True(setter >= 0 && next > setter);
        var body = source[setter..next];
        Assert.Contains("row.UpdateSearch(_stepFind)", body);
        Assert.DoesNotContain("RefreshRows();", body);
        Assert.Contains("SearchMatchCount => StepRows.Count(row => row.IsSearchMatch)", source);
    }

    [Fact]
    public void TestEditorBuildsOneWaveBindingIndexPerTreeRefresh()
    {
        var source = File.ReadAllText(Path.Combine(AppContext.BaseDirectory,
            "WorkbenchContracts", "TestEditorViewModel.cs"));
        Assert.Contains("WaveCaptureBindingCatalog.Index(_transaction.Current)",
            source);
        Assert.Contains("waveChoices.TryGetValue(wave.Id, out var choices)", source);
        var refresh = source.IndexOf("private void RefreshRows()", StringComparison.Ordinal);
        var index = source.IndexOf("WaveCaptureBindingCatalog.Index(_transaction.Current)",
            refresh, StringComparison.Ordinal);
        var append = source.IndexOf("void Append(StepTreeItem item, int depth)", index,
            StringComparison.Ordinal);
        Assert.True(refresh >= 0 && index > refresh && append > index);
        Assert.DoesNotContain("WaveCaptureBindingCatalog.Before(", source[refresh..append]);
    }

}
