using System.Collections.Immutable;
using System.IO;
using System.Windows.Media;
using AutoTest.Desktop.Projects;
using AutoTest.Desktop.Shell;
using AutoTest.Testing.Authoring;
using Xunit;

namespace AutoTest.Desktop.Tests.Shell;

/// <summary>
/// Operator screen must project the same expanded immutable steps used by
/// PlanCompiler. No separate visual fake case tree, guessed PASS or flash time.
/// These are source-level contract tests, not physical ECU verification.
/// </summary>
public sealed class ProductionOperatorViewContractTests
{
    [Theory]
    [InlineData("PASS", true)]
    [InlineData("FAIL", false)]
    [InlineData("当前扫码未检测", false)]
    [InlineData("记录失败", false)]
    public void VerdictColorDoesNotTreatRejectedScannerAsProductionPass(
        string verdict, bool passed)
    {
        var actual = new OperatorVerdictColorConverter().Convert(
            verdict, typeof(Brush), null!, System.Globalization.CultureInfo.InvariantCulture);
        if (passed) Assert.Same(Brushes.ForestGreen, actual);
        else Assert.NotSame(Brushes.ForestGreen, actual);
    }

    [Theory]
    [InlineData("功能判定失败", "失败")]
    [InlineData("数据不足 · 未得结论", "未判定")]
    [InlineData("动作完成 · 无功能判定", "动作完成（无判定）")]
    public void OperatorCaseStatusDoesNotPromoteNonPassIntoPass(string state, string expected)
    {
        var actual = new OperatorStateTextConverter().Convert(
            state, typeof(string), null!,
            System.Globalization.CultureInfo.InvariantCulture);
        Assert.Equal(expected, actual);
    }

    [Fact]
    public void ProductionViewPrioritizesCaseResultsOverLiveDebugTrace()
    {
        var path = Path.Combine(AppContext.BaseDirectory,
            "OperatorContracts", "AutomaticTestHomeView.xaml");
        var document = System.Xml.Linq.XDocument.Load(path);
        var content = document.ToString();
        Assert.Contains("检测项目", content);
        Assert.Contains("当前任务", content);
        Assert.Contains("ProductionTaskTitle", content);
        Assert.Contains("ProductionTaskDescription", content);
        Assert.Contains("HasProductionReport", content);
        Assert.Contains("ScanIssue", content);
        Assert.DoesNotContain("{Binding ProductionGuidance}", content);
        Assert.DoesNotContain("{Binding ProductionAlert}", content);
        Assert.DoesNotContain("执行事件", content);
        Assert.DoesNotContain("OperatorTrace", content);
        // The operator must see the existing physical FLASH transfer feedback.
        // There is no elapsed-time simulation or separate FLASH state machine.
        Assert.Contains("ShowProductionFlashProgress", content);
        Assert.Contains("ProductionFlashProgressValue", content);
        Assert.Contains("ProductionFlashProgressLabel", content);
        Assert.Contains("IsProductionFlashProgressIndeterminate", content);
        Assert.Contains("烧录进度", content);
    }

    [Fact]
    public void OrderedCaseVerdictIsOwnedByApplicationPhysicalSession()
    {
        var session = typeof(
            AutoTest.Desktop.Testing.RealTestWorkbenchService.ProjectExecutionSession);
        Assert.Equal(typeof(AutoTest.Application.Production.ProductionCaseProgress),
            session.GetProperty("CaseProgress")?.PropertyType);
        Assert.Equal(typeof(AutoTest.Application.Production.InspectionCaseAssessment),
            session.GetProperty("LastCaseAssessment")?.PropertyType);

        var run = File.ReadAllText(Path.Combine(AppContext.BaseDirectory,
            "OperatorContracts", "AutomaticTestHomeViewModel.Run.cs"));
        Assert.Contains("projectScope.CaseProgress", run);
        Assert.Contains("projectScope.ExecuteOrderedCasesAsync(", run);
        Assert.DoesNotContain("new ProductionTestCaseLedger(", run);
        Assert.DoesNotContain("InspectionRunFacts.AssessCase(", run);
        Assert.DoesNotContain("ledger.Record(", run);
        Assert.DoesNotContain("projectScope.ExecuteCaseAsync(", run);
        Assert.DoesNotContain("projectScope.CompleteCaseAssessments()", run);
    }

    [Fact]
    public void ProductionFlashProgressUsesExistingOperatorSignals()
    {
        var vm = typeof(AutomaticTestHomeViewModel);
        Assert.Equal(typeof(bool), vm.GetProperty("ShowProductionFlashProgress")?.PropertyType);
        Assert.Equal(typeof(bool),
            vm.GetProperty("IsProductionFlashProgressIndeterminate")?.PropertyType);
        Assert.Equal(typeof(double),
            vm.GetProperty("ProductionFlashProgressValue")?.PropertyType);
        Assert.Equal(typeof(string),
            vm.GetProperty("ProductionFlashProgressLabel")?.PropertyType);
    }

    [Fact]
    public async Task ProductionStepTreeShowsPinnedFlowChildrenNotOpaquePlaceholder()
    {
        var root = Path.Combine(Path.GetTempPath(),
            "autotest-operator-flow-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(root);
        try
        {
            var workspace = new ProjectWorkspaceService();
            await workspace.CreateAsync("EcuStation", root);
            var flow = await workspace.CreatePublicFlowAsync("共享动作");
            var flowSession = await workspace.OpenPublicFlowEditorAsync(flow.Id);
            var flowSaved = await workspace.SavePublicFlowEditorAsync(flowSession,
                flowSession.Document with
                {
                    Body = [StepNode.Create("Wait", "让 ECU 稳定")
                        .WithProperty("milliseconds", "150")]
                });
            var caseAsset = Assert.Single(workspace.Current!.Definition.Assets,
                x => x.Kind == ProjectWorkspaceService.TestProgramKind);
            var openedCase = await workspace.OpenTestEditorAsync(caseAsset.Id);
            var call = StepNode.Create("CallPublicFlow", "运行准备动作")
                .WithProperty("flowAssetId", flow.Id.Value.ToString("D"))
                .WithProperty("flowRevision", flowSaved.AssetRevision.ToString())
                .WithProperty("flowSha", flowSaved.FileHash);
            await workspace.SaveTestEditorAsync(openedCase,
                openedCase.Document with
                {
                    Phases = openedCase.Document.Phases.SetItem(TestPhase.Test, [call])
                });

            var operatorPlans = new AutomaticTestPlanService();
            await operatorPlans.RestoreAsync(workspace.Current);
            var ready = Assert.IsType<AutomaticTestPlan>(operatorPlans.Current);
            Assert.Empty(ready.ResourceIssues);
            var item = Assert.Single(ready.Cases);
            var expanded = Assert.Single(item.Children);
            Assert.Contains("共享动作", expanded.Name);
            var executedChild = Assert.Single(expanded.Children);
            Assert.Equal("〔子步骤〕 让 ECU 稳定", executedChild.Name);
            Assert.NotNull(executedChild.AuthoredStepId);
            Assert.NotEqual(call.Id, executedChild.AuthoredStepId);
            Assert.Equal("未执行", executedChild.State);
        }
        finally { Directory.Delete(root, recursive: true); }
    }
}
