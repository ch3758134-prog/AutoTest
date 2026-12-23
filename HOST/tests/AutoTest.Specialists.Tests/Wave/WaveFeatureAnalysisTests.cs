using System.Collections.Immutable;
using AutoTest.Contracts;
using AutoTest.Core;
using AutoTest.Specialists.Wave;
using Xunit;

namespace AutoTest.Specialists.Tests.Wave;

public sealed class WaveFeatureAnalysisTests
{
    private static readonly SignalRef Motor = new(
        new AssetRef(AssetId.New(), AssetRevision.Create(1),
            RevisionFingerprint.FromSha256(new string('a', 64))),
        BusRole.DutCan, 0x321, "Mot_L_current", "A");
    private static readonly DateTimeOffset Epoch =
        new(2026, 12, 8, 2, 0, 0, TimeSpan.Zero);

    private static WaveSeries Series(Func<double, double> signal, bool gap = false)
    {
        var start = new TimePoint(Epoch, 0, TimeSource.HostArrival,
            TimeQuality.HostArrivalOnly);
        var buffer = new WaveSampleBuffer(Motor, start, 512);
        for (var i = 0; i < 240; i++)
        {
            var time = i * 0.025;
            buffer.Append(new SignalObservation(Motor, signal(time), "A",
                new TimePoint(Epoch.AddSeconds(time), i + 1,
                    TimeSource.HostArrival, TimeQuality.HostArrivalOnly),
                EvidenceQuality.Derived, EvidenceRef.New(), gap && i == 60));
        }
        return buffer.Snapshot();
    }
    private static WaveSeries Action() => Series(t =>
        t < 1 || t >= 4.5 ? 0 : 2 + 2 * (t - 1));

    [Theory]
    [InlineData(0)]
    [InlineData(8_388_609)]
    public void WaveStandardIndexRejectsInvalidDiskSizeWithoutDeletingEvidence(
        long size)
    {
        var root = Path.Combine(Path.GetTempPath(),
            "autotest-wave-index-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(root);
        try
        {
            var path = Path.Combine(root, "index.json");
            using (var file = File.Create(path))
                file.SetLength(size);
            var catalog = new WaveReferenceCatalog(root);
            Assert.Throws<InvalidDataException>(() => catalog.List());
            Assert.Equal(size, new FileInfo(path).Length);
        }
        finally { Directory.Delete(root, recursive: true); }
    }

    [Fact]
    public void TwoMotorCaptureCanLocateActiveCurrentEvenWhenOtherMotorRemainsAtZero()
    {
        var active = Action();
        var resting = Series(_ => 0);
        var suggestion = WaveCropAnalysis.Suggest([active, resting], []);
        Assert.True(suggestion.Reliable, suggestion.Reason);
        Assert.InRange(suggestion.StartSeconds!.Value, .5, 1.2);
        Assert.InRange(suggestion.EndSeconds!.Value, 4.3, 5.0);
        Assert.True(WaveCropAnalysis.HasSamplesInInterval(
            [active, resting], suggestion.StartSeconds.Value,
            suggestion.EndSeconds.Value));
        var twoChannels = WaveCropAnalysis.ForStandard(
            [active, resting], suggestion.StartSeconds.Value,
            suggestion.EndSeconds.Value);
        Assert.Equal(2, twoChannels.Length);
        Assert.All(twoChannels, wave => Assert.True(wave.Samples.Length > 2));
    }

    [Fact]
    public void SmallSameUnitZeroJitterDoesNotBlockRealOtherMotorCrop()
    {
        var active = Action();
        var quietNoise = Series(t => 0.007 * Math.Sin(t * 17));
        var proposed = WaveCropAnalysis.Suggest([active, quietNoise], []);
        Assert.True(proposed.Reliable, proposed.Reason);
        Assert.InRange(proposed.StartSeconds!.Value, .5, 1.2);
        Assert.InRange(proposed.EndSeconds!.Value, 4.3, 5.0);
    }

    [Fact]
    public void SmallButCompleteSecondMotorActionIsNotDiscardedAsJitter()
    {
        var dominant = Action();
        var smallAction = Series(t => t >= .45 && t < .85 ? .02 : 0);
        var proposed = WaveCropAnalysis.Suggest([dominant, smallAction], []);
        Assert.True(proposed.Reliable, proposed.Reason);
        // Even at far below 0.5% of the larger motor current, a complete
        // second action has actual departure and return boundaries.
        Assert.True(proposed.StartSeconds!.Value < .6,
            "The real smaller motor operation was clipped away.");
        Assert.True(proposed.EndSeconds!.Value > 4.3);
    }

    [Fact]
    public void SmallUnreturnedMotorCurrentCannotBeHiddenByLargeOtherMotor()
    {
        var dominant = Action();
        // The dominant motor reaches ~9 A; this unfinished 20 mA signal
        // remains below its 0.5% display-jitter allowance. A stable tail
        // is still physical uncertainty, never an automatic complete crop.
        var weakUnfinished = Series(t => t >= 2.5 ? .02 : 0);
        var suggestion = WaveCropAnalysis.Suggest(
            [dominant, weakUnfinished], []);
        Assert.False(suggestion.Reliable);
        Assert.Null(suggestion.StartSeconds);
        Assert.Null(suggestion.EndSeconds);
    }

    [Fact]
    public void SmallCurrentAlreadyActiveAtCaptureStartCannotBeHidden()
    {
        var dominant = Action();
        var weakStartedEarly = Series(t => t < .6 ? -.02 : 0);
        var suggestion = WaveCropAnalysis.Suggest(
            [dominant, weakStartedEarly], []);
        Assert.False(suggestion.Reliable);
    }

    [Fact]
    public void TwoMotorCaptureStillRejectsUnfinishedCompanionMotorAction()
    {
        var active = Action();
        var unfinished = Series(t => t >= 2.5 ? 3 : 0);
        var suggestion = WaveCropAnalysis.Suggest([active, unfinished], []);
        Assert.False(suggestion.Reliable);
        Assert.Null(suggestion.StartSeconds);
        Assert.Null(suggestion.EndSeconds);
    }

    [Fact]
    public void TwoMotorsWithNoCurrentMustNotInventAnAutomaticSelection()
    {
        var first = Series(_ => 0);
        var second = Series(_ => 0);
        var result = WaveCropAnalysis.Suggest([first, second], []);
        Assert.False(result.Reliable);
    }

    [Fact]
    public void StaggeredMotorActivityUsesFirstDepartureAndLastReturn()
    {
        var left = Series(t => t >= 1 && t < 2.5 ? 2 : 0);
        var right = Series(t => t >= 3 && t < 4.5 ? 2 : 0);
        var cut = WaveCropAnalysis.Suggest([left, right], []);
        Assert.True(cut.Reliable, cut.Reason);
        Assert.InRange(cut.StartSeconds!.Value, .5, 1.2);
        Assert.InRange(cut.EndSeconds!.Value, 4.3, 5.0);
    }

    [Fact]
    public void OneIsolatedCanSpikeCannotHideTheRealMotorCurrentAction()
    {
        var physical = Series(t =>
            t >= .1 && t < .125 ? 500 :
            t >= 1 && t < 4.5 ? 2 : 0);
        var selected = WaveCropAnalysis.SelectForTest(physical);
        Assert.True(selected.CanCompare, selected.Reason);
        Assert.False(selected.PhysicalFailure);
        Assert.Equal("READY", selected.Code);
        Assert.True(selected.Section!.Samples.Length > 20);
        // The actual action starts at 1s. The noisy single frame at 0.1s
        // must not become the beginning of the canonical test waveform.
        Assert.True((selected.Section.Samples[0].Sample.Time.Utc -
            physical.Origin.Utc).TotalSeconds > 0.5);
    }

    [Fact]
    public void OneLateCanSpikeWithoutReturnBaselineIsInconclusiveNotPhysicalFail()
    {
        var lastSampleNoise = Series(t =>
            t >= 5.975 ? 500 :
            t >= 1 && t < 5.95 ? 2 : 0);
        var result = WaveCropAnalysis.SelectForTest(lastSampleNoise);
        Assert.False(result.CanCompare);
        Assert.False(result.PhysicalFailure);
        Assert.Equal("INCOMPLETE_RETURN_BASELINE", result.Code);
    }

    [Fact]
    public void TwoFinalNonzeroSamplesCannotBeCutAwayAsACompletedMotorResponse()
    {
        // The last two CAN observations are again above the real 4% zero
        // threshold. They are not a three-frame activity run, but they also
        // are NOT proof that the actuator returned to zero.
        var captured = Series(t =>
            t >= 1 && t < 3 ? 2 :
            t >= 5.95 ? 2 : 0);
        var cropped = WaveCropAnalysis.SelectForTest(captured);
        Assert.False(cropped.CanCompare);
        Assert.False(cropped.PhysicalFailure);
        Assert.Equal("INCOMPLETE_RETURN_BASELINE", cropped.Code);
        Assert.False(WaveCropAnalysis.Suggest([captured], []).Reliable);
    }

    [Fact]
    public void NonzeroAtCaptureStartCannotPretendToBePreActionZeroBaseline()
    {
        var captured = Series(t =>
            t < .05 ? 2 :
            t >= 1 && t < 3 ? 2 : 0);
        var cropped = WaveCropAnalysis.SelectForTest(captured);
        Assert.False(cropped.CanCompare);
        Assert.False(cropped.PhysicalFailure);
        Assert.Equal("MISSING_PRE_ACTION_BASELINE", cropped.Code);
    }

    [Fact]
    public void MissingInitialZeroIsInconclusiveEvenWhenOnlyTwoCurrentSamplesExist()
    {
        var captured = Series(t => t < .05 ? 2 : 0);
        var selection = WaveCropAnalysis.SelectForTest(captured);
        Assert.False(selection.CanCompare);
        Assert.False(selection.PhysicalFailure);
        Assert.Equal("MISSING_PRE_ACTION_BASELINE", selection.Code);
    }

    [Fact]
    public void IsolatedNoiseWithoutSustainedCurrentStillCannotBecomePass()
    {
        var onlyNoise = Series(t => t >= .1 && t < .125 ? 500 : 0);
        var selected = WaveCropAnalysis.SelectForTest(onlyNoise);
        Assert.False(selected.CanCompare);
        Assert.True(selected.PhysicalFailure);
        Assert.Equal("NO_CURRENT_ACTIVITY", selected.Code);
    }

    [Fact]
    public void FeatureRulesAreComposedAndDoNotRequirePointwiseEquality()
    {
        var captured = Action();
        var cropped = WaveCropAnalysis.SelectForTest(captured);
        Assert.True(cropped.CanCompare, cropped.Reason);
        var rules = new[]
        {
            WaveFeatureRules.New("Peak") with { Minimum = 8, Maximum = 10 },
            WaveFeatureRules.New("MedianDifference") with
            {
                Minimum = 3, Maximum = 10,
                Window = "Percent", Start = 20, End = 35,
                OtherWindow = "Percent", OtherStart = 80, OtherEnd = 95
            },
            WaveFeatureRules.New("ActivityDuration") with
            {
                Minimum = 3000, Maximum = 4000, Threshold = 0.3
            },
            WaveFeatureRules.New("ReturnZero") with
            {
                Minimum = 20, Threshold = 0.3
            }
        };
        var encoded = WaveFeatureRules.Serialize(rules);
        var decoded = WaveFeatureRules.Parse(encoded);
        Assert.Equal(4, decoded.Count);
        var result = WaveFeatureAnalysis.Evaluate(cropped.Section!, cropped.Section,
            decoded);
        Assert.Equal(Verdict.Pass, result.Verdict);
        Assert.Equal(4, result.Findings.Count);
        Assert.All(result.Findings, row => Assert.NotNull(row.Measured));

        var failed = decoded.Select(x => x.Kind == "Peak"
            ? x with { Minimum = 0, Maximum = 4 } : x).ToArray();
        var failure = WaveFeatureAnalysis.Evaluate(cropped.Section!,
            cropped.Section, failed);
        Assert.Equal(Verdict.Fail, failure.Verdict);
        Assert.Contains(failure.Findings, x => x.Kind == "Peak" &&
            x.Verdict == Verdict.Fail);
    }

    [Fact]
    public void AlternativeFeatureGroupsAreExplicitAndNeverIgnoreAnInvalidGroup()
    {
        var actual = WaveCropAnalysis.SelectForTest(Action()).Section!;
        var rules = new[]
        {
            WaveFeatureRules.New("Peak") with
                { Group = 1, Minimum = 12, Maximum = 14 },
            WaveFeatureRules.New("Peak") with
                { Group = 2, Minimum = 8, Maximum = 10 },
            WaveFeatureRules.New("ActivityDuration") with
                { Group = 2, Minimum = 3000, Maximum = 4000 }
        };
        var onePasses = WaveFeatureAnalysis.Evaluate(actual, actual, rules);
        Assert.Equal(Verdict.Pass, onePasses.Verdict);
        Assert.Equal(2, onePasses.PassingGroup);
        Assert.Equal(1, onePasses.Findings.Count(x => x.Verdict == Verdict.Fail));
        var neither = rules.Select(rule => rule.Group == 2 &&
            rule.Kind == "Peak" ? rule with { Minimum = 0, Maximum = 5 } : rule).ToArray();
        Assert.Equal(Verdict.Fail,
            WaveFeatureAnalysis.Evaluate(actual, actual, neither).Verdict);
    }

    [Fact]
    public void ReferenceComparisonIsAnIndependentOptionalCriterion()
    {
        var actual = WaveCropAnalysis.SelectForTest(Action()).Section!;
        var onlyReference = new[]
        {
            WaveFeatureRules.New("Reference") with
            {
                AbsoluteTolerance = 0.05,
                MinimumPassRatio = .95,
                MaximumOutsideMs = 0,
                MaximumShiftMs = 100
            }
        };
        var result = WaveFeatureAnalysis.Evaluate(actual, actual, onlyReference);
        Assert.Equal(Verdict.Pass, result.Verdict);
        Assert.Equal("Reference", Assert.Single(result.Findings).Kind);
    }

    [Fact]
    public void LegacyReferenceSearchCannotProduceAPassingVerdict()
    {
        var actual = WaveCropAnalysis.SelectForTest(Action()).Section!;
        var oldRule = WaveFeatureRules.New("Reference") with { FixedTimeOffsetMs = null };
        var result = WaveFeatureAnalysis.Evaluate(actual, actual, [oldRule]);
        Assert.Equal(Verdict.Inconclusive, result.Verdict);
        Assert.Contains("固定时间偏移", Assert.Single(result.Findings).Reason);
    }

    [Theory]
    [InlineData("Peak")]
    [InlineData("MedianDifference")]
    [InlineData("ReturnZero")]
    [InlineData("Reference")]
    public void AllCriterionFamiliesHaveValidEditableDefaults(string name)
    {
        var original = WaveFeatureRules.New(name);
        var encoded = WaveFeatureRules.Serialize([original]);
        Assert.Equal(name, Assert.Single(WaveFeatureRules.Parse(encoded)).Kind);
    }

    [Fact]
    public void BadTimeSourceNeverBecomesFeaturePass()
    {
        var bad = Series(t => t < 1 || t >= 4.5 ? 0 : 4, gap: true);
        var result = WaveFeatureAnalysis.Evaluate(bad, bad,
            [WaveFeatureRules.New("Peak") with { Minimum = 2, Maximum = 6 }]);
        Assert.Equal(Verdict.Inconclusive, result.Verdict);
    }

    [Fact]
    public void FeatureEvidenceRoundTripsAndRejectsMadeUpOrEditedMeasurements()
    {
        var folder = Path.Combine(Path.GetTempPath(),
            "autotest-feature-evidence-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(folder);
        try
        {
            var store = new WaveEvidenceStore(folder);
            var references = new WaveReferenceRepository(Path.Combine(folder, "ref"));
            var raw = Action();
            var crop = WaveCropAnalysis.SelectForTest(raw);
            Assert.True(crop.CanCompare, crop.Reason);
            var selected = crop.Section!;
            var reference = references.SaveReference(AssetId.New(),
                AssetRevision.Create(1), "真实电流", selected);
            var rules = new[]
            {
                WaveFeatureRules.New("Peak") with { Minimum = 8, Maximum = 10 }
            };
            var verdict = WaveFeatureAnalysis.Evaluate(selected,
                reference.Series, rules);
            Assert.Equal(Verdict.Pass, verdict.Verdict);
            var run = RunId.New();
            var sourceId = EvidenceRef.New();
            store.Write(new WaveEvidenceDocument(sourceId, "Capture", raw,
                null, null, null, null, null, null, run, StepId.New(),
                DateTimeOffset.UtcNow));
            var ruleId = EvidenceRef.New();
            store.Write(new WaveEvidenceDocument(ruleId, "Features", selected,
                reference.Series, reference.Reference, reference.Name, sourceId,
                null, null, run, StepId.New(), DateTimeOffset.UtcNow)
            {
                FeatureRules = rules, FeatureEvaluation = verdict
            });
            var saved = store.Read(ruleId);
            Assert.Equal(Verdict.Pass, saved.FeatureEvaluation!.Verdict);
            Assert.True(store.Verify(ruleId));
            var doctored = verdict with { Code = "FEATURE_PASS_BUT_NOT_RECALCULATED" };
            var fakeId = EvidenceRef.New();
            store.Write(new WaveEvidenceDocument(fakeId, "Features", selected,
                reference.Series, reference.Reference, reference.Name, sourceId,
                null, null, run, StepId.New(), DateTimeOffset.UtcNow)
            {
                FeatureRules = rules, FeatureEvaluation = doctored
            });
            Assert.False(store.Verify(fakeId));
            var wrong = selected with
            {
                Samples = selected.Samples.Skip(10).Take(25).ToImmutableArray()
            };
            var tamperedId = EvidenceRef.New();
            var altered = WaveFeatureAnalysis.Evaluate(wrong, reference.Series, rules);
            store.Write(new WaveEvidenceDocument(tamperedId, "Features", wrong,
                reference.Series, reference.Reference, reference.Name, sourceId,
                null, null, run, StepId.New(), DateTimeOffset.UtcNow)
            {
                FeatureRules = rules, FeatureEvaluation = altered
            });
            Assert.False(store.Verify(tamperedId));
        }
        finally { Directory.Delete(folder, true); }
    }
}
