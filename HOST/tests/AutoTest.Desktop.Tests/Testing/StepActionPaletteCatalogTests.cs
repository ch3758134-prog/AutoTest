using AutoTest.Desktop.Testing;
using Xunit;

namespace AutoTest.Desktop.Tests.Testing;

public sealed class StepActionPaletteCatalogTests
{
    [Fact]
    public void AllActionsAreImmediatelyVisibleWithCommonOperationsOnFirstRow()
    {
        var actions = TestStepInspector.PaletteActions(caseOnly: false);
        var displayed = StepActionPaletteCatalog.Filter(actions, true, "");
        Assert.Equal(actions.Count, displayed.Length);
        Assert.Equal(new[] { "can", "key", "ign", "wait" },
            displayed.Take(4).Select(x => x.Key).ToArray());
        Assert.Contains(displayed, x => x.Key == "wave-check");
        Assert.Contains(displayed, x => x.Key == "call-public-flow");
        Assert.DoesNotContain(displayed, x => x.Key == "case");
        Assert.Equal(actions.Select(x => x.Key).Distinct().Count(), actions.Count);
    }

    [Fact]
    public void CompactPickerDefaultsToFrequentStepsAndSearchesAll()
    {
        var actions = TestStepInspector.PaletteActions(caseOnly: false);
        var common = StepActionPaletteCatalog.Filter(actions, false, "");
        Assert.True(common.Length < actions.Count);
        Assert.Contains(common, action => action.Key == "can");
        Assert.Contains(common, action => action.Key == "key");
        Assert.Contains(common, action => action.Key == "wave-check");
        Assert.DoesNotContain(actions, action => action.Key == "wave-start");
        Assert.DoesNotContain(actions, action => action.Key == "wave-stop");
        Assert.DoesNotContain(actions, action => action.Key == "wave-compare");
        Assert.DoesNotContain(common, action => action.Key == "calculate");
        Assert.Contains(StepActionPaletteCatalog.Filter(actions, false, "计算变量"),
            action => action.Key == "calculate");
    }

    [Fact]
    public void CanonicalActionLabelsSeparateCanFromStationOperations()
    {
        var actions = TestStepInspector.PaletteActions(false);
        Assert.Equal("CAN 通信", actions.Single(x => x.Key == "can").Category);
        Assert.Equal("工位动作", actions.Single(x => x.Key == "key").Category);
        Assert.Equal("工位动作", actions.Single(x => x.Key == "ign").Category);
    }

    [Fact]
    public void SearchFiltersAllActionsWithoutCategories()
    {
        var actions = TestStepInspector.PaletteActions(false);
        Assert.Contains(StepActionPaletteCatalog.Filter(actions, true, "波形"),
            x => x.Key == "wave-check");
        Assert.Contains(StepActionPaletteCatalog.Filter(actions, true, "按键"),
            x => x.Key == "key");
    }

    [Theory]
    [InlineData("can", "Write", true)]
    [InlineData("key", "Write", true)]
    [InlineData("ign", "Write", true)]
    [InlineData("read", "Read", false)]
    [InlineData("stop-can", "CanStopPeriodic", false)]
    [InlineData("wait", "Wait", false)]
    public void DedicatedWriteEditorsDoNotExposeGenericParameters(
        string actionKey, string stepType, bool expected)
    {
        Assert.Equal(expected,
            StepUiCatalog.UsesDedicatedWriteEditor(actionKey, stepType));
    }

    [Fact]
    public void SwitchOnlyOffersContextualCase()
    {
        var displayed = StepActionPaletteCatalog.Filter(
            TestStepInspector.PaletteActions(true), true, "");
        Assert.Single(displayed);
        Assert.Equal("case", displayed[0].Key);
    }
    [Fact]
    public void CategoryRailKeepsEveryCanonicalStepDiscoverableExactlyOnce()
    {
        var actions = TestStepInspector.PaletteActions(caseOnly: false);
        var sections = StepActionPaletteCatalog.Sections(actions);
        Assert.Equal("常用步骤", sections[0].Title);
        Assert.Equal("全部步骤", sections[1].Title);
        Assert.Equal(actions.Count, sections[1].Count);
        Assert.Contains(sections, s => s.Title == "CAN 通信");
        Assert.Contains(sections, s => s.Title == "工位动作");
        Assert.Contains(sections, s => s.Title == "读取与观察");
        Assert.Contains(sections, s => s.Title == "信号与判定");
        Assert.Contains(sections, s => s.Title == "波形");
        Assert.Contains(sections, s => s.Title == "流程控制");

        var fromCategories = sections.Skip(2)
            .SelectMany(s => StepActionPaletteCatalog.ForSection(actions, s.Key, ""))
            .ToArray();
        Assert.Equal(actions.Count, fromCategories.Length);
        Assert.Equal(actions.Select(a => a.Key).Order(),
            fromCategories.Select(a => a.Key).Order());
        Assert.Contains(StepActionPaletteCatalog.ForSection(actions, "can", ""),
            a => a.Key == "can");
        Assert.DoesNotContain(StepActionPaletteCatalog.ForSection(actions, "can", ""),
            a => a.Key == "key");
        Assert.Contains(StepActionPaletteCatalog.ForSection(actions, "bench", ""),
            a => a.Key == "key");
    }

    [Fact]
    public void SearchReachesAllCategoriesAndCommonStartsWithFrequentlyUsedSteps()
    {
        var actions = TestStepInspector.PaletteActions(false);
        var common = StepActionPaletteCatalog.ForSection(actions, "common", "");
        Assert.InRange(common.Length, 1, 8);
        Assert.Equal("can", common[0].Key);
        Assert.Contains(common, a => a.Key == "key");
        Assert.Contains(common, a => a.Key == "wave-check");

        // Search must override the selected category; never hide an action
        // just because the operator was previously browsing CAN communication.
        Assert.Contains(StepActionPaletteCatalog.ForSection(actions, "can", "波形"),
            a => a.Key == "wave-check");
        Assert.Contains(StepActionPaletteCatalog.ForSection(actions, "bench", "CAN"),
            a => a.Key == "can");
        Assert.DoesNotContain(StepActionPaletteCatalog.ForSection(actions, "all", ""),
            a => a.Key == "wave-start");
    }

    [Fact]
    public void SwitchCasePickerContainsOnlyPermittedCaseAndKeepsItsNativeMeaning()
    {
        var caseActions = TestStepInspector.PaletteActions(true);
        var list = StepActionPaletteCatalog.ForSection(caseActions, "all", "");
        Assert.Single(list);
        Assert.Equal("case", list[0].Key);
        Assert.Equal("当前 SWITCH 的一个分支", list[0].PaletteHint);
    }

}
