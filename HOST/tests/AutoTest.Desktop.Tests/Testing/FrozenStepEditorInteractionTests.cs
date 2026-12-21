using AutoTest.Desktop.Testing;
using AutoTest.Testing.Authoring;
using Xunit;

namespace AutoTest.Desktop.Tests.Testing;

public sealed class FrozenStepEditorInteractionTests
{
    [Fact]
    public void ChoosingStepTypeCreatesUndoableTransactionAndCancelReturnsDocumentToOriginal()
    {
        var original = TestDocument.Create("连续编辑");
        var editor = new StepEditTransaction(original);
        var phase = new StepTreeItem(StepTreeItemKind.Phase, TestPhase.Test, "测试");
        var target = StepInsertionTarget.Resolve(phase, StepInsertionMode.Append);
        var draft = StepUiCatalog.NewNode("Wait");
        target.ValidateNode(draft);
        editor.Insert(target.Phase, target.ParentId, target.Slot, target.Index, draft);
        Assert.Single(editor.Current.Get(TestPhase.Test));
        Assert.True(editor.CanUndo);

        var visual = new StepRowProjection(new StepTreeItem(StepTreeItemKind.Step,
            TestPhase.Test, "等待", phase, draft), 0, newDraft: true);
        Assert.True(visual.IsNewDraft);
        Assert.Equal("待完善", visual.State);
        Assert.Equal("500 ms", visual.Summary);

        editor.Undo(); // Cancel must undo insertion, not create a second Delete.
        Assert.Empty(editor.Current.Get(TestPhase.Test));
        Assert.True(editor.CanRedo);
        Assert.Equal(TestDocumentCodec.Serialize(original),
            TestDocumentCodec.Serialize(editor.Current));
        editor.Redo(); // The caller must still mark the restored node provisional.
        Assert.Equal(draft.Id, Assert.Single(editor.Current.Get(TestPhase.Test)).Id);
    }

    [Fact]
    public void VisibleTestTreeDistinguishesAnExecutableBreakpointFromSearch()
    {
        var step = StepNode.Create("Wait", "电机动作")
            .WithProperty("milliseconds", "50")
            .WithProperty("editor.breakpoint", "true");
        var test = new StepTreeItem(StepTreeItemKind.Step,
            TestPhase.Test, step.Name, step: step);
        Assert.True(test.HasEngineeringBreakpoint);
        Assert.StartsWith("◆ ", test.DisplayLabel);
        test.UpdateSearchMatch(true);
        Assert.StartsWith("◆ ● ", test.DisplayLabel);

        // Other phases have no engineering breakpoint execution path.
        var prepare = new StepTreeItem(StepTreeItemKind.Step,
            TestPhase.Prepare, step.Name, step: step);
        Assert.False(prepare.HasEngineeringBreakpoint);
        Assert.Equal("电机动作", prepare.DisplayLabel);
    }

    [Fact]
    public void SearchMarksMatchWithoutRemovingOtherSteps()
    {
        var phase = new StepTreeItem(StepTreeItemKind.Phase, TestPhase.Test, "测试");
        var first = StepNode.Create("Wait", "等待驻车").WithProperty("milliseconds", "500");
        var second = StepNode.Create("Read", "读取释放电流")
            .WithProperty("variable", "motorCurrent");
        var left = new StepRowProjection(new StepTreeItem(StepTreeItemKind.Step,
            TestPhase.Test, first.Name, phase, first), 0, search: "驻车");
        var right = new StepRowProjection(new StepTreeItem(StepTreeItemKind.Step,
            TestPhase.Test, second.Name, phase, second), 0, search: "驻车");
        Assert.True(left.IsSearchMatch);
        Assert.False(right.IsSearchMatch);
        Assert.Equal("500 ms", left.Summary);
    }

    [Fact]
    public void SwitchCasePickerOffersOnlyCaseAndOrdinaryPickerExcludesIt()
    {
        Assert.All(TestStepInspector.PaletteActions(true),
            option => Assert.Equal("Case", option.StepType));
        Assert.DoesNotContain(TestStepInspector.PaletteActions(false),
            option => option.StepType == "Case");
    }

    [Fact]
    public void InlineQuickEditIsOptInAndCanRestoreOriginalDraftWithoutMutation()
    {
        var phase = new StepTreeItem(StepTreeItemKind.Phase, TestPhase.Test, "测试");
        var wait = StepUiCatalog.NewNode("Wait");
        var row = new StepRowProjection(new StepTreeItem(StepTreeItemKind.Step,
            TestPhase.Test, wait.Name, phase, wait), 0);
        Assert.True(row.IsQuickEditable);
        Assert.True(row.ShowQuickSummary);
        Assert.False(row.ShowInlineEditor);
        row.IsInlineEditing = true;
        Assert.True(row.ShowInlineEditor);
        row.QuickValue = "invalid";
        row.CancelQuickEdit();
        Assert.Equal(row.OriginalQuickValue, row.QuickValue);
        Assert.True(row.ShowQuickSummary);
        Assert.False(row.ShowInlineEditor);
    }

    [Fact]
    public void IgnitionCanBeEditedDirectlyWithoutOpeningAnInspector()
    {
        var phase = new StepTreeItem(StepTreeItemKind.Phase, TestPhase.Test, "测试");
        var ign = StepNode.Create("Write", "打开 IGN")
            .WithProperty("target", "Station.IGN")
            .WithProperty("value", "ON");
        var mapping = new TestTargetMapping("Station.IGN", TestTargetKind.Ignition,
            default, 0, "");
        var row = new StepRowProjection(new StepTreeItem(StepTreeItemKind.Step,
            TestPhase.Test, ign.Name, phase, ign), 0, mappings: [mapping]);
        Assert.True(row.IsQuickEditable);
        Assert.True(row.IsIgnQuickEditable);
        Assert.Equal("ON", row.OriginalQuickValue);
        row.IsInlineEditing = true;
        Assert.True(row.ShowIgnInlineEditor);
        Assert.False(row.ShowQuickTextEditor);
        row.QuickValue = "OFF";
        row.CancelQuickEdit();
        Assert.Equal("ON", row.QuickValue);
    }

    [Fact]
    public void CanStepInspectorDoesNotUseHiddenStatefulTargetControls()
    {
        var path = Path.Combine(AppContext.BaseDirectory,
            "WorkbenchContracts", "TestStepInspector.xaml");
        var document = System.Xml.Linq.XDocument.Load(path);
        var named = document.Descendants()
            .Select(x => x.Attributes().FirstOrDefault(a =>
                a.Name.LocalName == "Name")?.Value)
            .Where(x => x is not null).ToArray();
        Assert.DoesNotContain("CanTargetPicker", named);
        Assert.DoesNotContain("CanTargetSearch", named);
        Assert.Single(named, name => name == "CanDbcPicker");
        Assert.Single(named, name => name == "TargetPicker");
    }

    [Fact]
    public void StepContextMenuUsesTheSameRealDebuggerCommandsAsToolbar()
    {
        var path = Path.Combine(AppContext.BaseDirectory,
            "WorkbenchContracts", "TestEditorView.xaml");
        var document = System.Xml.Linq.XDocument.Load(path);
        var tree = Assert.Single(document.Descendants(),
            x => x.Name.LocalName == "SfTreeGrid" &&
                (string?)x.Attributes().FirstOrDefault(a =>
                    a.Name.LocalName == "Name")?.Value == "ProfessionalStepsTree");
        var contextMenu = Assert.Single(tree.Descendants(),
            x => x.Name.LocalName == "ContextMenu");
        var commands = contextMenu.Descendants()
            .Where(x => x.Name.LocalName == "MenuItem")
            .Select(x => (string?)x.Attribute("Command")).ToArray();
        Assert.Contains("{Binding RunToStepCommand}", commands);
        Assert.Contains("{Binding RunSelectedStepCommand}", commands);
        Assert.Contains("{Binding ToggleBreakpointCommand}", commands);
        Assert.Contains("{Binding SkipDebugCommand}", commands);

        var toolbarCommands = document.Descendants()
            .Where(x => x.Name.LocalName == "Button")
            .Select(x => (string?)x.Attribute("Command")).ToArray();
        Assert.Contains("{Binding RunToStepCommand}", toolbarCommands);
        Assert.Contains("{Binding ContinueDebugCommand}", toolbarCommands);
        Assert.Contains("{Binding StepDebugCommand}", toolbarCommands);
        Assert.Contains("{Binding SkipDebugCommand}", toolbarCommands);
    }

    [Fact]
    public void PaletteOffersOneRawCanSendAndSeparateSignalWait()
    {
        var choices = TestStepInspector.PaletteActions(false);
        Assert.Single(choices, option => option.Key == "can");
        Assert.DoesNotContain(choices, option => option.Key == "can-send");
        Assert.Contains(choices, option => option.Key == "wait-signal");
        Assert.Contains(choices, option => option.Key == "key" && option.Title == "按键动作");
    }

    [Fact]
    public void IfStepShowsExactComparatorAndBranchesHaveDirectInsertionLabels()
    {
        var phase = new StepTreeItem(StepTreeItemKind.Phase, TestPhase.Test, "测试");
        var conditional = StepNode.Create("If", "判断驻车状态")
            .WithProperty("variable", "brakeState")
            .WithProperty("operator", ">=")
            .WithProperty("equals", "1")
            .WithSlot("then").WithSlot("else");
        var parent = new StepTreeItem(StepTreeItemKind.Step, TestPhase.Test,
            conditional.Name, phase, conditional);
        var row = new StepRowProjection(parent, 0);
        Assert.Contains("brakeState >= 1", row.Summary);
        var thenSlot = new StepTreeItem(StepTreeItemKind.Slot,
            TestPhase.Test, "THEN", parent, slot: "then");
        var elseSlot = new StepTreeItem(StepTreeItemKind.Slot,
            TestPhase.Test, "ELSE", parent, slot: "else");
        Assert.Contains("THEN", new StepRowProjection(thenSlot, 1).AddBranchButtonText);
        Assert.Contains("ELSE", new StepRowProjection(elseSlot, 1).AddBranchButtonText);
    }

    [Fact]
    public void WaveRowSummaryDescribesOperationsRatherThanInternalCaptureKey()
    {
        var phase = new StepTreeItem(StepTreeItemKind.Phase, TestPhase.Test, "测试");
        var capture = StepNode.Create("WaveStart", "采集电流")
            .WithProperty("captureKey", "capture_ABC")
            .WithProperty("target", "MotorCurrent")
            .WithProperty("durationMs", "2000");
        var start = new StepRowProjection(new StepTreeItem(StepTreeItemKind.Step,
            TestPhase.Test, capture.Name, phase, capture), 0);
        Assert.Contains("采集 MotorCurrent", start.Summary);
        Assert.DoesNotContain("capture_ABC", start.Summary);

        var compare = StepNode.Create("WaveCompare", "判定电流")
            .WithProperty("captureKey", "capture_ABC")
            .WithProperty("profile", "电流标准");
        var row = new StepRowProjection(new StepTreeItem(StepTreeItemKind.Step,
            TestPhase.Test, compare.Name, phase, compare), 0,
            waveSourceLabel: "采集电流 → 停止采集");
        Assert.Contains("采集电流 → 停止采集", row.Summary);
        Assert.DoesNotContain("capture_ABC", row.Summary);
    }

    [Fact]
    public void CanSendStepSummaryShowsTargetPeriodAndStopCondition()
    {
        var phase = new StepTreeItem(StepTreeItemKind.Phase, TestPhase.Test, "测试");
        var can = StepNode.Create("Write", "车辆环境")
            .WithProperty("target", "DBC.VCU_1")
            .WithProperty("value", "Mode=1;State=2")
            .WithProperty("periodMs", "65")
            .WithProperty("durationMs", "5000");
        var row = new StepRowProjection(new StepTreeItem(StepTreeItemKind.Step,
            TestPhase.Test, can.Name, phase, can), 0);
        Assert.Contains("DBC.VCU_1", row.Summary);
        Assert.Contains("65 ms", row.Summary);
        Assert.Contains("5000 ms", row.Summary);
        var raw = can.WithProperty("value", "HEX:0102030405060708")
            .WithProperty("periodMs", "0").WithProperty("durationMs", "0");
        var rawRow = new StepRowProjection(new StepTreeItem(StepTreeItemKind.Step,
            TestPhase.Test, raw.Name, phase, raw), 0);
        Assert.Contains("DBC.VCU_1", rawRow.Summary);
        Assert.Contains("DATA ", rawRow.Summary);
    }

    [Fact]
    public void KnownStepsHaveConsistentTypedIconsWithoutFakeRunVerdicts()
    {
        var phase = new StepTreeItem(StepTreeItemKind.Phase, TestPhase.Test, "测试");
        StepRowProjection Row(string type) => new(
            new StepTreeItem(StepTreeItemKind.Step, TestPhase.Test, type,
                phase, StepUiCatalog.NewNode(type)), 0);
        Assert.Equal("Flow", Row("Loop").Category);
        Assert.Equal("Wave", Row("WaveAnalyze").Category);
        // UDS belongs in the separate diagnostic tool, not the TEST step palette.
        Assert.DoesNotContain(StepUiCatalog.Choices, x => x.Type == "UdsRequest");
        Assert.Throws<ArgumentException>(() => StepUiCatalog.NewNode("UdsRequest"));
    }
    [Fact]
    public void ChangingSearchUpdatesTheSameRealRowAndBreakpointMarker()
    {
        var phase = new StepTreeItem(StepTreeItemKind.Phase,
            TestPhase.Test, "测试");
        var step = StepNode.Create("Wait", "等待驻车")
            .WithProperty("milliseconds", "500")
            .WithProperty("editor.breakpoint", "true");
        var row = new StepRowProjection(new StepTreeItem(
            StepTreeItemKind.Step, TestPhase.Test, step.Name, phase, step), 0);
        row.IsInlineEditing = true;
        var actual = row;
        row.UpdateSearch("驻车");
        Assert.Same(actual, row);
        Assert.True(row.IsSearchMatch);
        Assert.Contains("◆ ●", row.Item.DisplayLabel);
        Assert.True(row.IsInlineEditing);
        row.UpdateSearch("释放");
        Assert.False(row.IsSearchMatch);
        Assert.Contains("◆", row.Item.DisplayLabel);
        Assert.DoesNotContain("●", row.Item.DisplayLabel);
        Assert.True(row.IsInlineEditing);
    }

}
