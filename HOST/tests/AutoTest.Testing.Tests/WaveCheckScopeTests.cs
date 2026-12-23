using System.Collections.Immutable;
using System.Text.Json;
using AutoTest.Testing.Authoring;
using AutoTest.Contracts;
using Xunit;

namespace AutoTest.Testing.Tests;

/// <summary>The physical waveform is not faked; these tests verify the
/// authored TEST interval and per-signal tolerance contract only.</summary>
public sealed class WaveCheckScopeTests
{
    private static (TestDocument Doc, StepNode Start, StepNode Wait, StepNode Check)
        Scenario()
    {
        var start = StepNode.Create("Wait", "触发驻车")
            .WithProperty("milliseconds", "100");
        var wait = StepNode.Create("Wait", "等待驻车电流")
            .WithProperty("milliseconds", "1000");
        var tolerances = new Dictionary<string, double>
        {
            [Guid.NewGuid().ToString("D")] = 0.5,
            [Guid.NewGuid().ToString("D")] = 0.8
        };
        var check = StepNode.Create("WaveCheck", "驻车电流波形判定")
            .WithProperty("standardId", Guid.NewGuid().ToString("D"))
            .WithProperty("standardName", "左右电机电流")
            .WithProperty("startStepId", start.Id.ToString())
            .WithProperty("tolerances", JsonSerializer.Serialize(tolerances))
            .WithProperty("fixedOffsetMs", "100");
        var doc = TestDocument.Create("驻车")
            with { Phases = TestDocument.Create("temp").Phases };
        doc = doc with { Phases = doc.Phases.SetItem(TestPhase.Test,
            ImmutableArray.Create(start, wait, check)) };
        return (doc, start, wait, check);
    }

    [Theory]
    [InlineData("A", 0.05)]
    [InlineData("mA", 50d)]
    [InlineData("rpm", 0d)]
    [InlineData("", 0d)]
    public void NewStandardChannelHasEditableUnitAwareDefault(
        string unit, double expected)
    {
        Assert.Equal(expected, WaveCheckScope.DefaultAbsoluteTolerance(unit));
    }

    [Fact]
    public void OneJudgementCoversBothSignalsAndAnOrdinaryStepInterval()
    {
        var (doc, start, _, check) = Scenario();
        Assert.Empty(StepTreeValidator.ValidateTree(doc,
            StepDescriptorCatalog.Builtins()));
        var result = Assert.Single(WaveCheckScope.Bindings(doc));
        Assert.Equal(start.Id, result.Start);
        Assert.Equal(check.Id, result.Check.Id);
        Assert.Equal(2, result.Tolerances.Count);
        Assert.Equal(100, result.FixedTimeOffsetMs);
        Assert.Equal(10000, result.CaptureDurationMs);
        Assert.Equal(500, result.DurationToleranceMs);
        Assert.Equal(0, result.MaximumSampleGapMs);
        Assert.Single(WaveCheckScope.EligibleStarts(doc, check.Id),
            option => option.Id == start.Id);
    }

    [Fact]
    public void LegacyAlignmentSearchMustBeReviewedBeforeARealJudgement()
    {
        var (doc, _, _, check) = Scenario();
        var legacy = check with { Properties = check.Properties.Remove("fixedOffsetMs")
            .SetItem("shiftMs", "100") };
        doc = doc with { Phases = doc.Phases.SetItem(TestPhase.Test,
            doc.Get(TestPhase.Test).SetItem(2, legacy)) };
        Assert.Contains("固定时间偏移", Assert.Single(WaveCheckScope.Validate(doc)));
        var zero = legacy.WithProperty("shiftMs", "0");
        doc = doc with { Phases = doc.Phases.SetItem(TestPhase.Test,
            doc.Get(TestPhase.Test).SetItem(2, zero)) };
        Assert.Equal(0, Assert.Single(WaveCheckScope.Bindings(doc)).FixedTimeOffsetMs);
        var explicitOffset = legacy.WithProperty("fixedOffsetMs", "-25");
        doc = doc with { Phases = doc.Phases.SetItem(TestPhase.Test,
            doc.Get(TestPhase.Test).SetItem(2, explicitOffset)) };
        Assert.Equal(-25, Assert.Single(WaveCheckScope.Bindings(doc)).FixedTimeOffsetMs);
    }

    [Fact]
    public void FeatureConfiguredStepUsesEditableRulesWithoutLegacyPointTolerance()
    {
        var (doc, _, _, check) = Scenario();
        var rules = WaveFeatureRules.Serialize(
        [
            WaveFeatureRules.New("Peak") with
            {
                Minimum = 9, Maximum = 14
            },
            WaveFeatureRules.New("MedianDifference") with
            {
                Minimum = 4, Maximum = 10
            }
        ]);
        var modified = check.WithProperty("featureRules", rules)
            .WithProperty("tolerances", "");
        doc = doc with { Phases = doc.Phases.SetItem(TestPhase.Test,
            doc.Get(TestPhase.Test).SetItem(2, modified)) };
        var binding = Assert.Single(WaveCheckScope.Bindings(doc));
        Assert.Empty(binding.Tolerances);
        Assert.Equal(2, WaveFeatureRules.Parse(binding.FeatureRulesJson).Count);
        Assert.Empty(WaveCheckScope.Validate(doc));
        var corrupt = modified.WithProperty("featureRules", "[{}]");
        doc = doc with { Phases = doc.Phases.SetItem(TestPhase.Test,
            doc.Get(TestPhase.Test).SetItem(2, corrupt)) };
        Assert.NotEmpty(WaveCheckScope.Validate(doc));
    }

    [Fact]
    public void RunningJudgementIncludesActualStimulusAndWaitNotOnlyTheLastNode()
    {
        var (doc, start, wait, check) = Scenario();
        var isolated = TestRunStepScope.ForSingleStep(doc, check.Id);
        Assert.Equal(new[] { start.Id, wait.Id, check.Id },
            isolated.Get(TestPhase.Test).Select(x => x.Id));
        Assert.Empty(isolated.Get(TestPhase.Prepare));
        Assert.Empty(isolated.Get(TestPhase.Cleanup));
    }

    [Fact]
    public void CaptureDurationIsEditedAndValidatedPerWaveCheck()
    {
        var (doc, _, _, check) = Scenario();
        var changed = check.WithProperty("captureDurationMs", "12000");
        doc = doc with { Phases = doc.Phases.SetItem(TestPhase.Test,
            doc.Get(TestPhase.Test).SetItem(2, changed)) };
        Assert.Equal(12000, Assert.Single(WaveCheckScope.Bindings(doc)).CaptureDurationMs);
        var withTolerance = changed.WithProperty("durationToleranceMs", "650");
        doc = doc with { Phases = doc.Phases.SetItem(TestPhase.Test,
            doc.Get(TestPhase.Test).SetItem(2, withTolerance)) };
        Assert.Equal(650, Assert.Single(WaveCheckScope.Bindings(doc)).DurationToleranceMs);
        var adjusted = changed.WithProperty("maximumSampleGapMs", "120");
        doc = doc with { Phases = doc.Phases.SetItem(TestPhase.Test,
            doc.Get(TestPhase.Test).SetItem(2, adjusted)) };
        Assert.Equal(120,
            Assert.Single(WaveCheckScope.Bindings(doc)).MaximumSampleGapMs);
        var invalidGap = changed.WithProperty("maximumSampleGapMs", "-1");
        doc = doc with { Phases = doc.Phases.SetItem(TestPhase.Test,
            doc.Get(TestPhase.Test).SetItem(2, invalidGap)) };
        Assert.NotEmpty(WaveCheckScope.Validate(doc));
        var invalid = changed.WithProperty("captureDurationMs", "0");
        doc = doc with { Phases = doc.Phases.SetItem(TestPhase.Test,
            doc.Get(TestPhase.Test).SetItem(2, invalid)) };
        Assert.NotEmpty(WaveCheckScope.Validate(doc));
        Assert.NotEmpty(StepTreeValidator.ValidateTree(doc,
            StepDescriptorCatalog.Builtins()));
    }

    [Fact]
    public void StartCannotReferToLaterStepOrUnrelatedBranch()
    {
        var (doc, _, _, check) = Scenario();
        var incorrect = check.WithProperty("startStepId", check.Id.ToString());
        var invalid = doc with { Phases = doc.Phases.SetItem(TestPhase.Test,
            doc.Get(TestPhase.Test).SetItem(2, incorrect)) };
        Assert.Contains(StepTreeValidator.ValidateTree(invalid,
            StepDescriptorCatalog.Builtins()), issue => issue.Contains("采集起点"));

        var outside = check.WithProperty("startStepId", Guid.NewGuid().ToString("D"));
        invalid = doc with { Phases = doc.Phases.SetItem(TestPhase.Test,
            doc.Get(TestPhase.Test).SetItem(2, outside)) };
        Assert.NotEmpty(WaveCheckScope.Validate(invalid));
    }

    [Fact]
    public void InvalidPerChannelToleranceCannotProduceValidPlan()
    {
        var (doc, _, _, check) = Scenario();
        var invalid = check.WithProperty("tolerances",
            "{\"badaaaaa-aaaa-aaaa-aaaa-aaaaaaaaaaaa\":-1}");
        doc = doc with { Phases = doc.Phases.SetItem(TestPhase.Test,
            doc.Get(TestPhase.Test).SetItem(2, invalid)) };
        Assert.NotEmpty(WaveCheckScope.Validate(doc));
    }
}
