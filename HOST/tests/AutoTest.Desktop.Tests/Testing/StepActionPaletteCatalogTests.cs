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
    public void SearchFiltersAllActionsWithoutCategories()
    {
        var actions = TestStepInspector.PaletteActions(false);
        Assert.Contains(StepActionPaletteCatalog.Filter(actions, true, "波形"),
            x => x.Key == "wave-check");
        Assert.Contains(StepActionPaletteCatalog.Filter(actions, true, "按键"),
            x => x.Key == "key");
    }

    [Fact]
    public void SwitchOnlyOffersContextualCase()
    {
        var displayed = StepActionPaletteCatalog.Filter(
            TestStepInspector.PaletteActions(true), true, "");
        Assert.Single(displayed);
        Assert.Equal("case", displayed[0].Key);
    }
}
