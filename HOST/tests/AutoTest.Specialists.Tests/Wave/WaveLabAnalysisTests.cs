using System.Collections.Immutable;
using AutoTest.Contracts;
using AutoTest.Core;
using AutoTest.Specialists.Wave;
using Xunit;

namespace AutoTest.Specialists.Tests.Wave;

public sealed class WaveLabAnalysisTests
{
    private static readonly SignalRef Signal = new(
        new AssetRef(AssetId.New(), AssetRevision.Create(1),
            RevisionFingerprint.FromSha256(new string('a', 64))),
        BusRole.DutCan, 0x321, "MotorCurrent", "A");
    private static readonly DateTimeOffset Origin = new(2026, 11, 5, 6, 0, 0, TimeSpan.Zero);

    private static WaveSeries Series(double[] seconds, double[]? values = null,
        bool gap = false, TimeSource source = TimeSource.Replay)
    {
        var timeQuality = source switch
        {
            TimeSource.Replay => TimeQuality.ReplayDerived,
            TimeSource.HostArrival => TimeQuality.HostArrivalOnly,
            TimeSource.DeviceSample => TimeQuality.SynchronizedHardware,
            _ => TimeQuality.Simulated
        };
        var start = new TimePoint(Origin, 0, source, timeQuality);
        var buffer = new WaveSampleBuffer(Signal, start, Math.Max(16, seconds.Length + 1));
        for (var i = 0; i < seconds.Length; i++)
            buffer.Append(new SignalObservation(Signal, values?[i] ?? i, "A",
                new TimePoint(Origin.AddSeconds(seconds[i]), i + 1, source, timeQuality),
                EvidenceQuality.Derived, EvidenceRef.New(), gap && i == 2));
        return buffer.Snapshot();
    }

    [Fact]
    public void FixedEnvelopeUsesEveryActualSampleWithoutSearchingForAlignment()
    {
        var reference = Series([0, 1, 2, 3], [0, 0, 0, 0]);
        var actual = Series([0, .5, 1, 2, 3], [0, 7, 0, 0, 0]);
        var config = new WaveComparisonConfig(1, 0, 1, 1, 1, 3, 0, 0)
        {
            FixedTimeOffsetSeconds = 0,
            MaximumSampleGapSeconds = 1
        };
        var result = WaveComparator.Compare(actual, reference, config);
        Assert.Equal(Verdict.Fail, result.Verdict);
        Assert.Equal(7, result.MaximumAbsoluteError);
        Assert.Equal(5, result.ComparedSampleCount);
        Assert.Equal(0, result.ShiftSeconds);
    }

    [Fact]
    public void FixedEnvelopeHonorsOnlyTheDeclaredOffsetAndReferenceInterpolation()
    {
        var reference = Series([0, 1, 2], [0, 2, 4]);
        var actual = Series([1, 1.5, 2, 3], [0, 1, 2, 4]);
        var config = new WaveComparisonConfig(0, 0, 1, 1, 1, 3, 0, 0)
        {
            FixedTimeOffsetSeconds = 1,
            MaximumSampleGapSeconds = 1
        };
        Assert.Equal(Verdict.Pass, WaveComparator.Compare(actual, reference, config).Verdict);
        Assert.NotEqual(Verdict.Pass, WaveComparator.Compare(actual, reference,
            config with { FixedTimeOffsetSeconds = 0 }).Verdict);
    }

    [Fact]
    public void IntervalUsesRawKnotsAndTimeWeightedTrapezoids()
    {
        var series = Series([0, 1, 2, 3], [0, 8, 0, 0]);
        var result = WaveIntervalAnalysis.Calculate(series, .5, 2.5, 1);
        Assert.True(result.Available);
        Assert.Equal(2, result.DurationSeconds);
        Assert.Equal(0, result.Minimum);
        Assert.Equal(8, result.Maximum);
        Assert.Equal(8, result.PeakToPeak);
        Assert.Equal(7, result.Integral);
        Assert.Equal(3.5, result.TimeWeightedMean);
        Assert.Equal("A", result.Unit);
    }

    [Fact]
    public void IntervalRejectsExtrapolationGapsAndInvalidLimits()
    {
        var series = Series([0, 1, 4, 5]);
        Assert.Equal("SAMPLING_GAP", WaveIntervalAnalysis.Calculate(series, .5, 4.5, 1).Code);
        Assert.Equal("INSUFFICIENT_COVERAGE", WaveIntervalAnalysis.Calculate(series, -1, 1, 4).Code);
        Assert.Equal("INVALID_INTERVAL", WaveIntervalAnalysis.Calculate(series, 1, 2, double.NaN).Code);
        Assert.False(WaveIntervalAnalysis.Calculate(Series([0, 1, 2, 3], gap: true), 0, 3, 2).Available);
        Assert.True(WaveIntervalAnalysis.Calculate(series, 0, 1, 1).Available);
    }

    [Fact]
    public void StandardCropRejectsAWindowThatOmitsOneRealCanLane()
    {
        var first = Series([0, .1, .2, .3], source: TimeSource.HostArrival);
        var later = Series([3, 3.1, 3.2, 3.3], source: TimeSource.HostArrival)
            with { Signal = first.Signal with { SignalName = "RightMotor" } };
        Assert.False(WaveCropAnalysis.HasSamplesInInterval([first, later], 0, .3));
        Assert.False(WaveCropAnalysis.HasSamplesInInterval([first, later], 3, 3.3));
        // Both lanes contain samples in the union, but never at the same time.
        Assert.False(WaveCropAnalysis.HasSamplesInInterval([first, later], 0, 3.3));
        Assert.Null(WaveCropAnalysis.CommonObservedRange([first, later]));
        Assert.Throws<InvalidDataException>(() =>
            WaveCropAnalysis.ForStandard([first, later], 0, .3));
        Assert.Throws<InvalidDataException>(() =>
            WaveCropAnalysis.ForStandard([first, later], 0, 3.3));
    }

    [Fact]
    public void StandardCropRequiresBothEndpointsWithinTheSharedObservedRange()
    {
        var first = Series([0, .1, .2, .3, .4]);
        var second = Series([.1, .2, .3, .4, .5]);
        // Both lanes use one monotonic clock; this lane starts one tick later.
        second = second with { Samples = second.Samples.Select(sample => sample with
        {
            Sample = sample.Sample with { Time = sample.Sample.Time with
                { MonotonicTicks = sample.Sample.Time.MonotonicTicks + 1 } }
        }).ToImmutableArray() };
        Assert.Equal((.1, .4), WaveCropAnalysis.CommonObservedRange([first, second]));
        Assert.False(WaveCropAnalysis.HasSamplesInInterval([first, second], 0, .4));
        Assert.False(WaveCropAnalysis.HasSamplesInInterval([first, second], .1, .5));
        Assert.True(WaveCropAnalysis.HasSamplesInInterval([first, second], .1, .4));
        Assert.Equal(2, WaveCropAnalysis.ForStandard([first, second], .1, .4).Length);
    }

    [Fact]
    public void StandardCropAcceptsNegativeRelativeTimeWhenRecordedSamplesExist()
    {
        var current = Series([-1, -.9, 0, .1], source: TimeSource.HostArrival);
        Assert.True(WaveCropAnalysis.HasSamplesInInterval([current], -1, -.9));
        Assert.False(WaveCropAnalysis.HasSamplesInInterval([current], -1, -1));
        Assert.False(WaveCropAnalysis.HasSamplesInInterval([current], double.NaN, .1));
    }

    [Fact]
    public void AutoCropFindsWholeThreeActionResponseWithOneSharedWindow()
    {
        var time = Enumerable.Range(0, 80).Select(i => i * 0.1).ToArray();
        var values = time.Select(t =>
            t >= 1 && t < 2 ? 5d :
            t >= 2.4 && t < 3.4 ? 3d :
            t >= 4 && t < 4.6 ? 6d : 0d).ToArray();
        var left = Series(time, values, source: TimeSource.HostArrival);
        var right = left with
        {
            Signal = left.Signal with { SignalName = "RightMotorCurrent" }
        };
        var actions = new[]
        {
            new WaveActionMarker(.8, 1.8, "K7,K10"),
            new WaveActionMarker(2.2, 3.2, "K12,K13"),
            new WaveActionMarker(3.9, 4.9, "K7,K10")
        };
        var result = WaveCropAnalysis.Suggest([left], actions);
        Assert.True(result.Reliable, result.Reason);
        Assert.True(result.StartSeconds <= 1.0);
        Assert.True(result.EndSeconds >= 4.6);
        Assert.True(result.EndSeconds < time[^1]);

        var cropped = WaveCropAnalysis.ForStandard([left, right],
            result.StartSeconds!.Value, result.EndSeconds!.Value);
        Assert.Equal(2, cropped.Length);
        Assert.True(cropped[0].Samples.Length < left.Samples.Length);
        Assert.Equal(cropped[0].Origin, cropped[1].Origin);
        Assert.Equal(80, left.Samples.Length); // immutable original evidence
        Assert.All(cropped, s => Assert.True(WaveTimeQuality.Describe(s).CanJudge));
        Assert.True(cropped[0].Samples.Length >= 2);
    }

    [Fact]
    public void MultiChannelCropKeepsBothSeparatedPhysicalMotorActionsInOneUtcWindow()
    {
        var seconds = Enumerable.Range(0, 120).Select(i => i * .05).ToArray();
        var left = Series(seconds, seconds.Select(t =>
            t >= 1 && t < 2 ? 4d : 0d).ToArray(),
            source: TimeSource.HostArrival);
        var right = Series(seconds, seconds.Select(t =>
            t >= 3 && t < 4 ? 5d : 0d).ToArray(),
            source: TimeSource.HostArrival) with
        {
            Signal = left.Signal with { SignalName = "RightMotorCurrent" }
        };
        var selected = WaveCropAnalysis.Suggest([left, right], []);
        Assert.True(selected.Reliable, selected.Reason);
        Assert.True(selected.StartSeconds!.Value <= 1);
        Assert.True(selected.EndSeconds!.Value >= 4);
        Assert.True(selected.EndSeconds.Value < seconds[^1]);

        var cropped = WaveCropAnalysis.ForStandard([left, right],
            selected.StartSeconds.Value, selected.EndSeconds.Value);
        Assert.Equal(2, cropped.Length);
        Assert.Equal(cropped[0].Origin, cropped[1].Origin);
        Assert.All(cropped, series =>
            Assert.True(WaveTimeQuality.Describe(series).CanJudge));
        Assert.True(cropped[0].Samples.Length < left.Samples.Length);
        Assert.True(cropped[1].Samples.Length < right.Samples.Length);
    }

    [Fact]
    public void MultiChannelCropNeverInventsReturnToZeroForUnfinishedMotor()
    {
        var seconds = Enumerable.Range(0, 120).Select(i => i * .05).ToArray();
        var left = Series(seconds, seconds.Select(t =>
            t >= 1 && t < 2 ? 4d : 0d).ToArray());
        var right = Series(seconds, seconds.Select(t =>
            t >= 3 ? 5d : 0d).ToArray()) with
        {
            Signal = left.Signal with { SignalName = "RightMotorCurrent" }
        };
        Assert.False(WaveCropAnalysis.Suggest([left, right], []).Reliable);
    }

    [Fact]
    public void TestAutoCropIgnoresLongIdleTimeAndAlignsIndependentResponses()
    {
        var seconds = Enumerable.Range(0, 120).Select(i => i * 0.1).ToArray();
        // Integer sample indices avoid false failures from floating-point
        // comparisons exactly at waveform transition boundaries.
        static double Current(int i) =>
            i >= 0 && i < 6 ? 3 :
            i >= 6 && i < 18 ? 5 :
            i >= 18 && i < 25 ? 2 : 0;
        var referenceRaw = Series(seconds,
            Enumerable.Range(0, seconds.Length).Select(i => Current(i - 10)).ToArray());
        var actualRaw = Series(seconds,
            Enumerable.Range(0, seconds.Length).Select(i => Current(i - 40)).ToArray());
        var reference = WaveCropAnalysis.SelectForTest(referenceRaw);
        var actual = WaveCropAnalysis.SelectForTest(actualRaw);
        Assert.True(reference.CanCompare, reference.Reason);
        Assert.True(actual.CanCompare, actual.Reason);
        Assert.True(actual.Section!.Samples.Length < actualRaw.Samples.Length);
        Assert.True(reference.Section!.Samples.Length < referenceRaw.Samples.Length);
        Assert.True(WaveCropAnalysis.IsCanonicalTestSection(actualRaw, actual.Section));
        var verdict = WaveComparator.Compare(actual.Section, reference.Section,
            new WaveComparisonConfig(0.01, 0, 0.95, 1, 0.1, 1.6, 0, 0));
        Assert.Equal(Verdict.Pass, verdict.Verdict);
        Assert.Equal(120, actualRaw.Samples.Length);
    }

    [Fact]
    public void BadCaptureCanNeverBecomeAValidAutomaticTestSection()
    {
        var seconds = Enumerable.Range(0, 100).Select(i => i * 0.1).ToArray();
        var flat = WaveCropAnalysis.SelectForTest(Series(seconds,
            new double[seconds.Length]));
        Assert.Null(flat.Section);
        Assert.True(flat.PhysicalFailure);
        Assert.Equal("NO_CURRENT_ACTIVITY", flat.Code);

        var neverReturns = WaveCropAnalysis.SelectForTest(Series(seconds,
            seconds.Select(t => t < 1 ? 0d : 3d).ToArray()));
        Assert.Null(neverReturns.Section);
        Assert.True(neverReturns.PhysicalFailure);
        Assert.Equal("CURRENT_NOT_RETURNED_ZERO", neverReturns.Code);

        var broken = WaveCropAnalysis.SelectForTest(Series(seconds,
            seconds.Select(t => t >= 2 && t < 4 ? 3d : 0d).ToArray(), gap: true));
        Assert.Null(broken.Section);
        Assert.False(broken.PhysicalFailure);

        var valid = Series(seconds,
            seconds.Select(t => t >= 2 && t < 4 ? 3d : 0d).ToArray());
        var selected = WaveCropAnalysis.SelectForTest(valid);
        Assert.True(selected.CanCompare, selected.Reason);
        var arbitrary = valid with
        {
            Samples = valid.Samples.Skip(30).Take(10).ToImmutableArray()
        };
        Assert.False(WaveCropAnalysis.IsCanonicalTestSection(valid, arbitrary));
    }

    [Fact]
    public void TestComparisonEvidenceRetainsFullCaptureAndVerifiesExactAutomaticCrop()
    {
        var root = Path.Combine(Path.GetTempPath(),
            "wave-test-evidence-" + Guid.NewGuid().ToString("N"));
        try
        {
            var time = Enumerable.Range(0, 110).Select(i => i * .1).ToArray();
            var raw = Series(time, time.Select(t =>
                t >= 2 && t < 3 ? 3d :
                t >= 3 && t < 4.5 ? 5d : 0d).ToArray());
            var selected = WaveCropAnalysis.SelectForTest(raw);
            Assert.True(selected.CanCompare, selected.Reason);
            var actual = selected.Section!;

            var store = new WaveEvidenceStore(Path.Combine(root, "evidence"));
            var references = new WaveReferenceRepository(
                Path.Combine(root, "references"));
            var standard = references.SaveReference(AssetId.New(),
                AssetRevision.Create(1), "电机电流", actual);
            var run = RunId.New();
            var captureId = EvidenceRef.New();
            var captureStep = StepId.New();
            var checkStep = StepId.New();
            store.Write(new WaveEvidenceDocument(captureId, "Capture", raw,
                null, null, null, null, null, null, run, captureStep,
                DateTimeOffset.UtcNow));

            var config = new WaveComparisonConfig(.01, 0, .95, 1, .1, 1.6, 0, 0);
            var result = WaveComparator.Compare(actual, standard.Series, config);
            Assert.Equal(Verdict.Pass, result.Verdict);
            var compareId = EvidenceRef.New();
            store.Write(new WaveEvidenceDocument(compareId, "Comparison", actual,
                standard.Series, standard.Reference, "电机电流", captureId,
                config, result, run, checkStep, DateTimeOffset.UtcNow));

            var reread = store.Read(compareId);
            Assert.Equal(Verdict.Pass, reread.Result!.Verdict);
            Assert.Equal(captureId, reread.CaptureEvidence);
            Assert.Equal(raw.Samples.Length, store.Read(captureId).Actual.Samples.Length);
            Assert.True(reread.Actual.Samples.Length < raw.Samples.Length);

            // A shortened curve unrelated to the algorithm must not pass the
            // evidence-to-capture link, even if its own comparison recomputes.
            var fake = raw with
            {
                Samples = raw.Samples.Skip(35).Take(12).ToImmutableArray()
            };
            var fakeId = EvidenceRef.New();
            var fakeResult = WaveComparator.Compare(fake, standard.Series, config);
            store.Write(new WaveEvidenceDocument(fakeId, "Comparison", fake,
                standard.Series, standard.Reference, "电机电流", captureId,
                config, fakeResult, run, checkStep, DateTimeOffset.UtcNow));
            Assert.Throws<InvalidDataException>(() => store.Read(fakeId));
        }
        finally
        {
            if (Directory.Exists(root)) Directory.Delete(root, true);
        }
    }

    [Fact]
    public void AutoCropDoesNotInventResponseOnFlatOrUnfinishedWave()
    {
        var times = Enumerable.Range(0, 60).Select(i => i * .1).ToArray();
        var flat = Series(times, times.Select(_ => 2d).ToArray());
        var flatDecision = WaveCropAnalysis.Suggest([flat], []);
        Assert.False(flatDecision.Reliable);

        var stillChanging = Series(times, times.Select(t => t * .8).ToArray());
        var unfinished = WaveCropAnalysis.Suggest([stillChanging],
            [new WaveActionMarker(1, 5.7, "持续动作")]);
        Assert.False(unfinished.Reliable);
    }

    [Fact]
    public void AutoCropWillNotInferStableCompletionFromOnlyOneActiveCanLane()
    {
        var times = Enumerable.Range(0, 75).Select(i => i * .1).ToArray();
        var values = times.Select(t => t >= 1 && t <= 4 ? 5d : 0d).ToArray();
        var full = Series(times, values);
        var stoppedEarly = full with
        {
            Signal = full.Signal with { SignalName = "OtherMotorCurrent" },
            Samples = full.Samples.Take(18).ToImmutableArray()
        };
        var decision = WaveCropAnalysis.Suggest([full, stoppedEarly],
            [new WaveActionMarker(.7, 4.2, "K7,K10")]);
        Assert.False(decision.Reliable);
        Assert.Equal(75, full.Samples.Length);
    }

    [Fact]
    public void AutoCropRejectsGapInsteadOfHidingBrokenEvidence()
    {
        var t = Enumerable.Range(0, 50).Select(i => i * .1).ToArray();
        var wave = Series(t, t.Select(x => x > 1 && x < 3 ? 4d : 0d).ToArray(),
            gap: true);
        Assert.False(WaveCropAnalysis.Suggest([wave], []).Reliable);
        Assert.Throws<InvalidDataException>(() =>
            WaveCropAnalysis.ForStandard([wave], 0.5, 4.5));
    }

    [Fact]
    public void CurrentCropKeepsAllPulsesIncludingIntermediateReturnsToZero()
    {
        var time = Enumerable.Range(0, 120).Select(i => i * .05).ToArray();
        var values = time.Select(t =>
            t >= .8 && t < 2.2 ? 4.0 :
            t >= 2.7 && t < 4.3 ? 6.0 : 0.0).ToArray();
        var wave = Series(time, values, source: TimeSource.HostArrival);
        var crop = WaveCropAnalysis.Suggest([wave], []);

        Assert.True(crop.Reliable, crop.Reason);
        Assert.True(crop.StartSeconds!.Value < .8);
        Assert.True(crop.EndSeconds!.Value > 4.3);
        Assert.True(crop.EndSeconds.Value < time[^1]);
    }

    [Fact]
    public void ZeroNoiseAndIsolatedSpikesDoNotExtendCurrentCrop()
    {
        var time = Enumerable.Range(0, 150).Select(i => i * .05).ToArray();
        var values = time.Select(t => t is >= 1 and < 4.5
            ? 5.0 + .1 * Math.Sin(t * 10)
            : .04 * Math.Sin(t * 35)).ToArray();
        // One transient sample should not extend the completed response.
        values[130] = 1.0;
        var wave = Series(time, values, source: TimeSource.HostArrival);
        var crop = WaveCropAnalysis.Suggest([wave], []);

        Assert.True(crop.Reliable, crop.Reason);
        Assert.InRange(crop.StartSeconds!.Value, .8, 1.0);
        Assert.InRange(crop.EndSeconds!.Value, 4.5, 4.8);
    }

    [Fact]
    public void MissingReturnToZeroHasNoAutomaticBoundary()
    {
        var time = Enumerable.Range(0, 100).Select(i => i * .05).ToArray();
        var values = time.Select(t => t < .7 ? 0.0 : 3.0).ToArray();
        var wave = Series(time, values, source: TimeSource.HostArrival);
        Assert.False(WaveCropAnalysis.Suggest([wave], []).Reliable);
    }

    [Fact]
    public void ActualSamplesSlightlyBeforePlotOriginRemainOrderedAndCroppable()
    {
        var time = Enumerable.Range(0, 100).Select(i => -.01 + i * .05).ToArray();
        var values = time.Select(t => t >= .8 && t < 3.0 ? 3d : 0d).ToArray();
        var wave = Series(time, values, source: TimeSource.HostArrival);

        Assert.True(WaveTimeQuality.Describe(wave).CanJudge);
        var suggested = WaveCropAnalysis.Suggest([wave], []);
        Assert.True(suggested.Reliable);
        var standard = Assert.Single(WaveCropAnalysis.ForStandard([wave],
            suggested.StartSeconds!.Value, suggested.EndSeconds!.Value));
        Assert.True(WaveTimeQuality.Describe(standard).CanJudge);
    }

    [Fact]
    public void HistoricalOriginFlagDoesNotOverrideActualOrderedSamples()
    {
        var times = Enumerable.Range(0, 60).Select(i => -.01 + i * .05).ToArray();
        var values = times.Select(t => t >= .5 && t < 2.5 ? 4d : 0d).ToArray();
        var real = Series(times, values, source: TimeSource.HostArrival);
        // The previous recorder marked a capture as NonMonotonic merely
        // because its first sample preceded the plotting origin.
        var previouslyFlagged = real with { NonMonotonic = true };
        Assert.True(WaveTimeQuality.Describe(previouslyFlagged).CanJudge);
        var crop = WaveCropAnalysis.Suggest([previouslyFlagged], []);
        Assert.True(crop.Reliable);
        Assert.Single(WaveCropAnalysis.ForStandard([previouslyFlagged],
            crop.StartSeconds!.Value, crop.EndSeconds!.Value));
    }

    [Fact]
    public void Decimation_PreservesNarrowSpikeAndEndpoints()
    {
        var input = Enumerable.Range(0, 2000)
            .Select(x => new WaveChartPoint(x / 1000.0, x == 777 ? 50 : 1)).ToArray();
        var result = WaveChartAnalysis.InWindow(input, 0, 2, 80);
        Assert.True(result.Length <= 80);
        Assert.Equal(input[0], result[0]);
        Assert.Equal(input[^1], result[^1]);
        Assert.Contains(result, x => x.Value == 50);
        Assert.True(result.Zip(result.Skip(1)).All(x => x.First.Seconds < x.Second.Seconds));
    }

    [Fact]
    public void Decimation_DoesNotNormalizeOutOfOrderEvidence()
    {
        var points = new[] { new WaveChartPoint(0, 0), new WaveChartPoint(.2, 2),
            new WaveChartPoint(.1, 1) };
        Assert.Throws<InvalidDataException>(() => WaveChartAnalysis.InWindow(points, 0, 1, 20));
    }

    [Fact]
    public void CursorMeasurement_UsesRawSamplesNotDownsample()
    {
        var points = Enumerable.Range(0, 1000)
            .Select(i => new WaveChartPoint(i * .01, i == 512 ? 20 : 0)).ToArray();
        var measurement = WaveChartAnalysis.Measure(points, 4.5, 5.8)!;
        Assert.Equal(20, measurement.Maximum);
        Assert.Equal(0, measurement.Minimum);
        Assert.True(measurement.DeltaSeconds > 1);
        Assert.NotNull(WaveChartAnalysis.Nearest(points, 0));
        Assert.Null(WaveChartAnalysis.Nearest(Array.Empty<WaveChartPoint>(), 0));
    }

    [Fact]
    public void DisplayContinuity_DetectsSub200MsDropoutAt10MsCadence()
    {
        // This tests only presentation continuity, not source acquisition.
        var source = Enumerable.Range(0, 6)
            .Select(i => new WaveChartPoint(i * .01, i)).Concat([
                new WaveChartPoint(.16, 6), new WaveChartPoint(.17, 7)
            ]).ToArray();
        Assert.InRange(WaveDisplayContinuity.GapLimit(source), .059, .061);
        Assert.True(WaveDisplayContinuity.HasDiscontinuities(source));
        Assert.False(WaveDisplayContinuity.CanMeasure(source, .02, .17));
        Assert.True(WaveDisplayContinuity.CanMeasure(source, .0, .03));
    }

    [Fact]
    public void DisplayCursorRejectsDuplicateOutOfOrderAndNonFiniteValues()
    {
        var duplicate = new[] { new WaveChartPoint(0, 0),
            new WaveChartPoint(.01, 1), new WaveChartPoint(.01, 2) };
        var reordered = new[] { new WaveChartPoint(0, 0),
            new WaveChartPoint(.02, 2), new WaveChartPoint(.01, 1) };
        var invalid = new[] { new WaveChartPoint(0, 0),
            new WaveChartPoint(.01, double.NaN), new WaveChartPoint(.02, 2) };
        foreach (var points in new[] { duplicate, reordered, invalid })
        {
            Assert.True(WaveDisplayContinuity.HasDiscontinuities(points));
            Assert.False(WaveDisplayContinuity.CanMeasure(points, 0, .02));
        }
    }

    [Fact]
    public void DisplayCursorAcceptsOrderedFiniteObservations()
    {
        var points = Enumerable.Range(0, 11)
            .Select(i => new WaveChartPoint(i * .01, i * .3)).ToArray();
        Assert.False(WaveDisplayContinuity.HasDiscontinuities(points));
        Assert.True(WaveDisplayContinuity.CanMeasure(points, .01, .09));
        Assert.False(WaveDisplayContinuity.CanMeasure(points, -.05, .09));
        Assert.False(WaveDisplayContinuity.CanMeasure(points, .02, .025));
        Assert.False(WaveDisplayContinuity.CanMeasure(points, .01, .01));
    }

    [Fact]
    public void SlowValidSamplingIsNotFlaggedAsMissing()
    {
        var samples = Enumerable.Range(0, 9)
            .Select(i => new WaveChartPoint(i * 5d, i)).ToArray();
        Assert.False(WaveDisplayContinuity.HasDiscontinuities(samples));
        Assert.True(WaveDisplayContinuity.CanMeasure(samples, 5, 35));
    }

    [Fact]
    public void HighPrecisionRejectsHostArrivalEvenWithIdenticalSamples()
    {
        var host = Series([0, .1, .2, .3], source: TimeSource.HostArrival);
        var reference = Series([0, .1, .2, .3]);
        var config = WaveComparisonConfig.FromContract(new CompareProfile(.1, 1)) with
        { RequireSynchronizedHardwareTime = true };
        var answer = WaveComparator.Compare(host, reference, config);
        Assert.Equal(Verdict.Inconclusive, answer.Verdict);
        Assert.Equal("HARDWARE_TIME_REQUIRED", answer.Code);
    }

    [Fact]
    public void HighPrecisionAcceptsSynchronizedHardwareWhenSamplesAndQualityAgree()
    {
        var actual = Series([0, .1, .2, .3], source: TimeSource.DeviceSample);
        var config = WaveComparisonConfig.FromContract(new CompareProfile(.1, 1)) with
        { RequireSynchronizedHardwareTime = true };
        Assert.Equal(Verdict.Pass, WaveComparator.Compare(actual, actual, config).Verdict);
    }

    [Fact]
    public void InvalidGapRemainsInconclusiveWithSameValues()
    {
        var actual = Series([0, .1, .2, .3], gap: true);
        var config = WaveComparisonConfig.FromContract(new CompareProfile(.1, 1));
        Assert.Equal("ACTUAL_SOURCE_GAP", WaveComparator.Compare(actual,
            Series([0, .1, .2, .3]), config).Code);
    }

    [Fact]
    public void MultiSignalStandardPersistsAsOneNamedStandardAndPreservesSources()
    {
        var root = Path.Combine(Path.GetTempPath(),
            "wave-standard-" + Guid.NewGuid().ToString("N"));
        try
        {
            var one = Series([0, .1, .2, .3]);
            var otherSignal = Signal with { SignalName = "MotorSpeed", Unit = "rpm" };
            var buffer = new WaveSampleBuffer(otherSignal,
                new TimePoint(Origin, 0, TimeSource.Replay, TimeQuality.ReplayDerived), 16);
            for (var i = 0; i < 4; i++)
            {
                var sample = new TimePoint(Origin.AddSeconds(i * .1), i + 1,
                    TimeSource.Replay, TimeQuality.ReplayDerived);
                buffer.Append(new SignalObservation(otherSignal, i * 100, "rpm",
                    sample, EvidenceQuality.Derived, EvidenceRef.New(), false));
            }
            var two = buffer.Snapshot();
            var catalog = new WaveReferenceCatalog(root);
            var standard = catalog.SaveStandard("静态驻车基准", [one, two]);
            Assert.Equal(2, standard.Channels.Count);
            Assert.Equal(2, catalog.List().Count);

            var reopened = new WaveReferenceCatalog(root);
            var group = Assert.Single(reopened.ListStandards());
            Assert.Equal("静态驻车基准", group.Name);
            Assert.Equal(2, group.Channels.Count);
            Assert.Contains(group.Channels, x => x.Signal.SignalName == "MotorSpeed");
            foreach (var channel in group.Channels)
                Assert.True(reopened.Load(channel.Reference).Series.Samples.Length > 0);

            // Conflicts and incomplete measurements cannot create another
            // visible standard, or alter the original source measurement.
            Assert.Throws<InvalidDataException>(() =>
                reopened.SaveStandard("静态驻车基准", [one]));
            Assert.Throws<InvalidDataException>(() =>
                reopened.SaveStandard("invalid-duplicate", [one, one]));
            Assert.Single(reopened.ListStandards());
            Assert.Equal(4, one.Samples.Length);

            // Historical independent per-channel references can share a
            // human name, but MUST NOT be forged into one multi-signal capture.
            reopened.Save("legacy-same-name", one);
            reopened.Save("legacy-same-name", two);
            var allGroups = reopened.ListStandards();
            Assert.Equal(3, allGroups.Count);
            Assert.Equal(2, allGroups.Count(x => x.Name == "legacy-same-name"));
            Assert.Equal(2, allGroups.Single(x =>
                x.Name == "静态驻车基准").Channels.Count);
        }
        finally { if (Directory.Exists(root)) Directory.Delete(root, true); }
    }

    [Fact]
    public void MultiSignalStandardRejectsDifferentClockAndUnrelatedObservationWindows()
    {
        var root = Path.Combine(Path.GetTempPath(),
            "wave-shared-window-" + Guid.NewGuid().ToString("N"));
        try
        {
            var one = Series([0, .1, .2, .3]);
            var otherSignal = Signal with { SignalName = "MotorSpeed", Unit = "rpm" };
            WaveSeries Other(TimeSource source, double startSeconds)
            {
                var quality = source == TimeSource.HostArrival
                    ? TimeQuality.HostArrivalOnly : TimeQuality.ReplayDerived;
                var origin = new TimePoint(Origin.AddSeconds(startSeconds), 0, source, quality);
                var buffer = new WaveSampleBuffer(otherSignal, origin, 16);
                for (var i = 0; i < 4; i++)
                    buffer.Append(new SignalObservation(otherSignal, i * 100, "rpm",
                        new TimePoint(origin.Utc.AddSeconds(i * .1), i + 1,
                            source, quality),
                        EvidenceQuality.Derived, EvidenceRef.New(), false));
                return buffer.Snapshot();
            }
            var catalog = new WaveReferenceCatalog(root);
            Assert.Throws<InvalidDataException>(() =>
                catalog.SaveStandard("mixed-clock", [one, Other(TimeSource.HostArrival, 0)]));
            Assert.Throws<InvalidDataException>(() =>
                catalog.SaveStandard("non-overlapping", [one, Other(TimeSource.Replay, 10)]));
            Assert.Throws<InvalidDataException>(() =>
                catalog.SaveStandard("one-point-overlap", [one, Other(TimeSource.Replay, .29)]));
            Assert.Empty(catalog.List());
        }
        finally { if (Directory.Exists(root)) Directory.Delete(root, true); }
    }

    [Fact]
    public void CatalogPersistsAndDetectsObsoleteDbcRevision()
    {
        var root = Path.Combine(Path.GetTempPath(), "wave-catalog-" + Guid.NewGuid().ToString("N"));
        try
        {
            var first = new WaveReferenceCatalog(root);
            var saved = first.Save("baseline", Series([0, .1, .2, .3]));
            var reopened = new WaveReferenceCatalog(root);
            Assert.Equal(saved.Reference, reopened.LatestFor(Signal)!.Reference);
            Assert.Single(reopened.List());
            var changed = Signal with { DbcAsset = Signal.DbcAsset with
            { Revision = AssetRevision.Create(2) } };
            Assert.Null(reopened.LatestFor(changed));
        }
        finally { if (Directory.Exists(root)) Directory.Delete(root, true); }
    }

}
