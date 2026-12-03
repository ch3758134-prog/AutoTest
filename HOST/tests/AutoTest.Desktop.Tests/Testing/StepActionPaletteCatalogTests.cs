using AutoTest.Desktop.Testing;
using Xunit;

namespace AutoTest.Desktop.Tests.Testing;

public sealed class StepActionPaletteCatalogTests
{
    [Fact]
    public void CompactPickerDerivesEveryActionFromCanonicalCatalog()
    {
        var actions = TestStepInspector.PaletteActions(caseOnly: false);
        var all = StepActionPaletteCatalog.Filter(actions, showAll: true, query: "");
        Assert.Equal(actions.Count, all.Length);
        Assert.Contains(all, x => x.Key == "can");
        Assert.Contains(all, x => x.Key == "key");
        Assert.Contains(all, x => x.Key == "ign");
        Assert.Contains(all, x => x.Key == "wave-stop");
        Assert.DoesNotContain(actions, x => x.Key is "flash" or "can-send");
        Assert.Equal(actions.Select(x => x.Key).Distinct().Count(), actions.Count);
    }

    [Fact]
    public void FrequentActionsAreOneClickAndSearchFindsAnyAction()
    {
        var actions = TestStepInspector.PaletteActions(caseOnly: false);
        var frequent = StepActionPaletteCatalog.Filter(actions, showAll: false, query: "");
        Assert.NotEmpty(frequent);
        Assert.All(frequent, x => Assert.True(x.IsFrequent || x.Key == "wave-stop"));
        Assert.Equal(new[] { "can", "key", "ign", "wait" },
            frequent.Take(4).Select(x => x.Key).ToArray());
        Assert.Contains(frequent, x => x.Key == "wave-stop");
        Assert.Contains(StepActionPaletteCatalog.Filter(actions, false, "波形"),
            x => x.Key == "wave-stop");
        Assert.Contains(StepActionPaletteCatalog.Filter(actions, false, "按键"),
            x => x.Key == "key");
    }

    [Fact]
    public void SwitchCasePickerCannotOfferUnrelatedAction()
    {
        var caseActions = TestStepInspector.PaletteActions(caseOnly: true);
        Assert.Single(caseActions);
        var choices = StepActionPaletteCatalog.Filter(caseActions, false, "");
        Assert.Single(choices);
        Assert.Equal("case", choices[0].Key);
    }
}
