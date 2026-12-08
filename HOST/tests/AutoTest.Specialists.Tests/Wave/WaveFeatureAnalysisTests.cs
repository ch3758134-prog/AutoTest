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
            ? x with { Maximum = 4 } : x).ToArray();
        var failure = WaveFeatureAnalysis.Evaluate(cropped.Section!,
            cropped.Section, failed);
        Assert.Equal(Verdict.Fail, failure.Verdict);
        Assert.Contains(failure.Findings, x => x.Kind == "Peak" &&
            x.Verdict == Verdict.Fail);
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
