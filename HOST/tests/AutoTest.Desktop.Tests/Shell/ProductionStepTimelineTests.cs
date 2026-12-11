using System.IO;
using System.Xml.Linq;
using AutoTest.Desktop.Shell;
using Xunit;

namespace AutoTest.Desktop.Tests.Shell;

public sealed class ProductionStepTimelineTests
{
    [Fact]
    public void CompletedCasesAndStepsRemainExpanded()
    {
        var idle = new AutomaticTestStep("01", "读取信号", "未执行", []);
        Assert.False(idle.IsExpanded);
        var completed = idle with { State = "已完成" };
        Assert.True(completed.IsExpanded);
        var flow = new AutomaticTestStep("02", "公共流程", "未执行", [completed]);
        Assert.True(flow.IsExpanded);
        var idleCase = new AutomaticTestCase("01", "检测", default)
        {
            Children = [idle]
        };
        Assert.False(idleCase.IsExpanded);
        var completedCase = idleCase with { State = "实测通过", Children = [flow] };
        Assert.True(completedCase.IsExpanded);
    }

    [Fact]
    public void LiveStepCompletionUsesIndexedOccurrencesRatherThanHistoryScan()
    {
        var path = Path.Combine(AppContext.BaseDirectory,
            "OperatorContracts", "AutomaticTestHomeViewModel.Run.cs");
        var source = File.ReadAllText(path);
        var from = source.IndexOf("private void CompleteProductionTimelineStep(",
            StringComparison.Ordinal);
        var until = source.IndexOf("private void FinishProductionTimelineCase(",
            from, StringComparison.Ordinal);
        Assert.True(from >= 0 && until > from);
        var completion = source[from..until];
        Assert.Contains("_pendingTimelineRows.TryGetValue", completion);
        Assert.Contains("pending.TryDequeue", completion);
        Assert.DoesNotContain("ProductionStepTimeline.Count - 1", completion);
    }

    [Fact]
    public void CompletedCaseCannotLeaveStartedRowsRunningWithoutFinalFacts()
    {
        var path = Path.Combine(AppContext.BaseDirectory,
            "OperatorContracts", "AutomaticTestHomeViewModel.Run.cs");
        var source = File.ReadAllText(path);
        var start = source.IndexOf("private void ReconcileProductionTimeline(",
            StringComparison.Ordinal);
        var end = source.IndexOf("private void AddOperatorEvent(", start,
            StringComparison.Ordinal);
        Assert.True(start >= 0 && end > start);
        var reconciliation = source[start..end];
        Assert.Contains("pending.TryDequeue", reconciliation);
        Assert.Contains("State = \"步骤结果未知\"", reconciliation);
        Assert.Contains("_pendingTimelineRows.Clear();", reconciliation);
    }

    [Fact]
    public void ProductionShowsScrollableLiveExecutionRows()
    {
        var path = Path.Combine(AppContext.BaseDirectory, "OperatorContracts",
            "AutomaticTestHomeView.xaml");
        var document = XDocument.Load(path);
        var timeline = Assert.Single(document.Descendants(),
            element => element.Name.LocalName == "ListBox" &&
                element.Attributes().Any(attribute =>
                    attribute.Name.LocalName == "Name" &&
                    attribute.Value == "ExecutionTimeline"));
        Assert.Contains("ProductionStepTimeline",
            (string?)timeline.Attribute("ItemsSource") ?? "");
        Assert.Contains(timeline.Attributes(), attribute =>
            attribute.Name.LocalName == "ScrollViewer.VerticalScrollBarVisibility" &&
            attribute.Value == "Auto");
        Assert.Contains(timeline.Attributes(), attribute =>
            attribute.Name.LocalName == "VirtualizingStackPanel.IsVirtualizing" &&
            attribute.Value == "True");
        Assert.Contains(timeline.Attributes(), attribute =>
            attribute.Name.LocalName == "VirtualizingStackPanel.VirtualizationMode" &&
            attribute.Value == "Recycling");
        Assert.Contains("跟随执行步骤", document.ToString());
        Assert.Contains("IsExpanded,Mode=OneWay", document.ToString());
        Assert.NotNull(typeof(AutomaticTestHomeViewModel)
            .GetProperty("ProductionStepTimeline"));
        var runSource = File.ReadAllText(Path.Combine(AppContext.BaseDirectory,
            "OperatorContracts", "AutomaticTestHomeViewModel.Run.cs"));
        Assert.DoesNotContain("ProductionStepTimeline.RemoveAt(", runSource);
        // Events can arrive on WPF's dispatcher after the next TEST case or
        // DUT has begun. Both callbacks reject stale run/case identity.
        Assert.Equal(2, runSource.Split(
            "if (!IsOperatorRunning || runId != _operatorRunId ||").Length - 1);
        Assert.Contains("!_operatorCaseAcceptsEvents", runSource);
        Assert.Contains("_operatorCaseAcceptsEvents = false;", runSource);
        Assert.Contains("var displayed = new Dictionary", runSource);
        Assert.DoesNotContain("ProductionStepTimeline.Count(row =>", runSource);
    }
}
