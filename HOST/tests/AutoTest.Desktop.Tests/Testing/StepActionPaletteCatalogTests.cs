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
        Assert.Contains(displayed, x => x.Key == "wave-stop");
        Assert.Contains(displayed, x => x.Key == "call-public-flow");
        Assert.DoesNotContain(displayed, x => x.Key == "case");
        Assert.Equal(actions.Select(x => x.Key).Distinct().Count(), actions.Count);
    }

    [Fact]
    public void SearchFiltersAllActionsWithoutCategories()
    {
        var actions = TestStepInspector.PaletteActions(false);
        Assert.Contains(StepActionPaletteCatalog.Filter(actions, true, "波形"),
            x => x.Key == "wave-stop");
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
