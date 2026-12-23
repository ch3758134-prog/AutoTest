using AutoTest.Contracts;
using AutoTest.Core;

namespace AutoTest.Specialists.Wave;

public sealed record WaveComparisonDetails(Verdict Verdict, string Code, string Reason,
    double Coverage, double PassRatio, double ShiftSeconds, double Rmse,
    double MaximumAbsoluteError, double OutsideToleranceSeconds,
    int ReferenceSampleCount, int ActualSampleCount, int ComparedSampleCount);

/// <summary>Bounded reference-time alignment and interpolated tolerance comparison.</summary>
public static class WaveComparator
{
    private sealed record Evaluation(double Shift, int Compared, int Passed, double ErrorSquared,
        double MaxError, double OutsideDuration, double CoveredDuration, double Coverage,
        double WeightedTime = 0, double WeightedPass = 0)
    {
        public double Rmse => Compared == 0 ? double.PositiveInfinity :
            Math.Sqrt(ErrorSquared / (WeightedTime > 0 ? WeightedTime : Compared));
        public double PassRatio => Compared == 0 ? 0 :
            WeightedTime > 0 ? WeightedPass / WeightedTime : Passed / (double)Compared;
    }

    public static WaveComparisonDetails Compare(WaveSeries actual, WaveSeries reference,
        WaveComparisonConfig config, bool verifiedEquivalentDbc = false)
    {
        ArgumentNullException.ThrowIfNull(actual);
        ArgumentNullException.ThrowIfNull(reference);
        ArgumentNullException.ThrowIfNull(config);
        WaveComparisonDetails Reject(Verdict v, string code, string reason) =>
            new(v, code, reason, 0, 0, 0, 0, 0, 0, reference.Samples.Length,
                actual.Samples.Length, 0);
        if (config.ValidateThresholds() is { } error)
            return Reject(Verdict.Error, error, "Invalid comparison thresholds.");
        // Different DBC hashes may differ only in Chinese aliases/comments.
        // The authoring/run boundary must verify exact decoding equivalence
        // from the SHA-pinned historic DBC before setting this flag.
        var samePhysicalSignal = actual.Signal.Role == reference.Signal.Role &&
            actual.Signal.FrameId == reference.Signal.FrameId &&
            string.Equals(actual.Signal.SignalName, reference.Signal.SignalName,
                StringComparison.Ordinal) &&
            string.Equals(actual.Signal.Unit, reference.Signal.Unit,
                StringComparison.Ordinal);
        if (!samePhysicalSignal ||
            !verifiedEquivalentDbc &&
            (actual.Signal != reference.Signal ||
             !actual.SourceRevision.Matches(reference.SourceRevision)))
            return Reject(Verdict.Error, "SIGNAL_REVISION_MISMATCH",
                "DBC signal identity, scaling revision or physical unit differs.");
        if (config.RequireSynchronizedHardwareTime &&
            (actual.Origin.Source != TimeSource.DeviceSample ||
             actual.Origin.Quality != TimeQuality.SynchronizedHardware ||
             reference.Origin.Source != TimeSource.DeviceSample ||
             reference.Origin.Quality != TimeQuality.SynchronizedHardware))
            return Reject(Verdict.Inconclusive, "HARDWARE_TIME_REQUIRED",
                "Host arrival, replay and simulation clocks cannot certify high-precision timing.");
        var rq = WaveTimeQuality.ValidateForJudgement(reference);
        if (!rq.CanJudge) return Reject(Verdict.Inconclusive, "REFERENCE_" + rq.Code, rq.Reason);
        var aq = WaveTimeQuality.ValidateForJudgement(actual);
        if (!aq.CanJudge) return Reject(Verdict.Inconclusive, "ACTUAL_" + aq.Code, aq.Reason);
        // Comparable time coordinates must refer to the same clock domain.
        // Two individually well-formed waveforms from HostArrival and DeviceSample
        // cannot certify a measured transition delay between them.
        if (actual.Origin.Source != reference.Origin.Source ||
            actual.Origin.Quality != reference.Origin.Quality)
            return Reject(Verdict.Inconclusive, "CLOCK_DOMAIN_MISMATCH",
                "Reference and measured traces have incompatible timestamp origins; " +
                "capture and explicitly approve a reference from the matching clock domain.");
        if (reference.Samples.Length < 2 || actual.Samples.Length < 2)
            return Reject(Verdict.Inconclusive, "INSUFFICIENT_SAMPLES", "At least two points required.");

        // Zero-to-zero TEST waves have no extra idle interval. An actual
        // response that lasts substantially longer or shorter must not PASS
        // merely because the overlapping reference portion looks similar.
        if (config.MaximumDurationDifferenceSeconds is { } durationTolerance)
        {
            var actualDuration = (actual.Samples[^1].Sample.Time.Utc -
                actual.Samples[0].Sample.Time.Utc).TotalSeconds;
            var referenceDuration = (reference.Samples[^1].Sample.Time.Utc -
                reference.Samples[0].Sample.Time.Utc).TotalSeconds;
            if (Math.Abs(actualDuration - referenceDuration) >
                durationTolerance + 1e-12)
                return Reject(Verdict.Fail, "WAVE_DURATION_MISMATCH",
                    "Measured motor-current activity duration differs from reference.");
        }
        if (config.MaximumSampleGapSeconds is { } allowedGap)
        {
            // Explicit upper bound applies equally to reference and DUT.
            // Provide measured intervals so the engineer can distinguish
            // real gaps, host-arrival jitter and an unsuitable reference.
            static string Detail(string label, WaveQualityDescription stats,
                double permitted) =>
                label + "：采样中位间隔 " +
                (stats.MedianIntervalSeconds * 1000).ToString("F1",
                    System.Globalization.CultureInfo.InvariantCulture) +
                " ms，最大间隔 " +
                (stats.MaximumIntervalSeconds * 1000).ToString("F1",
                    System.Globalization.CultureInfo.InvariantCulture) +
                " ms，允许最大间隔 " +
                (permitted * 1000).ToString("F1",
                    System.Globalization.CultureInfo.InvariantCulture) + " ms。";
            if (rq.MaximumIntervalSeconds > allowedGap + 1e-9)
                return Reject(Verdict.Inconclusive, "REFERENCE_SAMPLING_GAP",
                    Detail("标准波形", rq, allowedGap) +
                    "标准采样存在较大间断，不能据此判定 ECU 合格。");
            if (aq.MaximumIntervalSeconds > allowedGap + 1e-9)
                return Reject(Verdict.Inconclusive, "ACTUAL_SAMPLING_GAP",
                    Detail("实测波形", aq, allowedGap) +
                    "请检查实际 CAN 发送周期、数据丢失和上位机接收时序。");
        }
        else if (rq.MaximumIntervalSeconds >
                     rq.MedianIntervalSeconds * config.MaximumGapFactor + 1e-9 ||
                 aq.MaximumIntervalSeconds >
                     rq.MedianIntervalSeconds * config.MaximumGapFactor + 1e-9)
            return Reject(Verdict.Inconclusive, "MISSING_SAMPLES",
                "A sampling interval exceeds the reference-based gap limit.");

        if (config.InterpolationMode == WaveInterpolationMode.StepHold &&
            (reference.Samples[^1].Sample.Value != reference.Samples[^2].Sample.Value ||
             actual.Samples[^1].Sample.Value != actual.Samples[^2].Sample.Value))
            return Reject(Verdict.Inconclusive, "UNCONFIRMED_TERMINAL_STATE",
                "A final discrete state transition has no subsequent observation interval.");

        var referenceTime = RelativeSeconds(reference);
        var actualTime = RelativeSeconds(actual);
        // Evaluate actual raw samples against the fixed reference time axis.
        if (config.FixedTimeOffsetSeconds is { } fixedOffset &&
            config.InterpolationMode == WaveInterpolationMode.Linear)
            return CompareFixedEnvelope(actual, reference, actualTime, referenceTime, fixedOffset, config);
        var best = SelectAlignment(reference, referenceTime, actual, actualTime, config);
        if (best is null || best.Coverage + 1e-12 < config.MinimumCoverage ||
            best.CoveredDuration + 1e-12 < config.MinimumCoveredDurationSeconds)
            return Reject(Verdict.Inconclusive, "INSUFFICIENT_COVERAGE",
                "Not enough reference points/time span are supported by real observed samples.");
        var pass = best.PassRatio + 1e-12 >= config.MinimumPassRatio &&
            best.OutsideDuration <= config.MaximumOutOfToleranceSeconds + 1e-12;
        var code = pass ? "PASS" : "WAVE_OUT_OF_TOLERANCE";
        return new(pass ? Verdict.Pass : Verdict.Fail, code,
            pass ? "Waveform is within the configured tolerance, coverage and duration limits."
                 : "Measured deviations exceed the value or duration limits.",
            best.Coverage, best.PassRatio, best.Shift, best.Rmse,
            best.MaxError, best.OutsideDuration, reference.Samples.Length,
            actual.Samples.Length, best.Compared);
    }

    private static WaveComparisonDetails CompareFixedEnvelope(WaveSeries actual,
        WaveSeries reference, double[] actualTime, double[] referenceTime,
        double offset, WaveComparisonConfig config)
    {
        var duration = referenceTime[^1] - referenceTime[0];
        var begin = Math.Max(referenceTime[0], actualTime[0] - offset);
        var end = Math.Min(referenceTime[^1], actualTime[^1] - offset);
        var covered = Math.Max(0, end - begin);
        var coverage = duration > 0 ? Math.Min(1, covered / duration) : 0;
        var compared = 0;
        var passed = 0;
        var maxError = 0d;
        var squared = 0d;
        for (var i = 0; i < actualTime.Length; i++)
        {
            var time = actualTime[i] - offset;
            if (time < referenceTime[0] - 1e-12 ||
                time > referenceTime[^1] + 1e-12 ||
                !Interpolate(referenceTime, reference, time, out var expected))
                continue;
            var error = Math.Abs(actual.Samples[i].Sample.Value - expected);
            var tolerance = config.AbsoluteTolerance + Math.Abs(expected) * config.RelativeTolerance;
            if (!double.IsFinite(error) || !double.IsFinite(tolerance))
                return new(Verdict.Inconclusive, "NUMERIC_OVERFLOW", "Comparison overflow.",
                    coverage, 0, offset, 0, 0, 0, reference.Samples.Length, actual.Samples.Length, compared);
            compared++;
            squared += error * error;
            maxError = Math.Max(maxError, error);
            if (error <= tolerance + 1e-12) passed++;
        }
        var ratio = compared == 0 ? 0 : passed / (double)compared;
        var rmse = compared == 0 ? 0 : Math.Sqrt(squared / compared);
        if (!double.IsFinite(rmse))
            return new(Verdict.Inconclusive, "NUMERIC_OVERFLOW", "Comparison overflow.",
                coverage, ratio, offset, 0, maxError, 0, reference.Samples.Length, actual.Samples.Length, compared);
        var outside = compared - passed;
        var incomplete = compared < 2 || coverage + 1e-12 < config.MinimumCoverage ||
            covered + 1e-12 < config.MinimumCoveredDurationSeconds;
        // Preserve a verified failure even when other evidence is incomplete.
        var verdict = outside > 0 ? Verdict.Fail : incomplete ? Verdict.Inconclusive : Verdict.Pass;
        var code = outside > 0 ? "WAVE_OUT_OF_TOLERANCE" :
            incomplete ? "INSUFFICIENT_COVERAGE" : "PASS";
        var reason = outside > 0 ? "An actual raw sample exceeds the fixed-axis envelope." :
            incomplete ? "Actual samples do not cover the required interval." : "All actual samples are within the envelope.";
        return new(verdict, code, reason, coverage, ratio, offset, rmse, maxError,
            0, reference.Samples.Length, actual.Samples.Length, compared);
    }

    // UTC deltas are used ONLY as checked elapsed-time coordinates. Opaque monotonic counters
    // are checked for ordering, never misinterpreted as microseconds or Stopwatch ticks.
    private static double[] RelativeSeconds(WaveSeries series) =>
        series.Samples.Select(s => (s.Sample.Time.Utc - series.Origin.Utc).TotalSeconds).ToArray();

    private static Evaluation? SelectAlignment(WaveSeries reference, double[] rt,
        WaveSeries actual, double[] at, WaveComparisonConfig config)
    {
        // A configured offset is a fact of the comparison contract. Never
        // optimize it against the measured signal to improve a verdict.
        if (config.FixedTimeOffsetSeconds is { } fixedOffset)
            return config.InterpolationMode == WaveInterpolationMode.StepHold
                ? EvaluateStepHold(reference, rt, actual, at, fixedOffset, config)
                : Evaluate(reference, rt, actual, at, fixedOffset, config);
        Evaluation? best = null;
        var limit = config.MaximumShiftSeconds;
        void Consider(double shift)
        {
            var candidate = config.InterpolationMode == WaveInterpolationMode.StepHold
                ? EvaluateStepHold(reference, rt, actual, at, shift, config)
                : Evaluate(reference, rt, actual, at, shift, config);
            if (candidate.Compared == 0 || candidate.Coverage + 1e-12 < config.MinimumCoverage ||
                candidate.CoveredDuration + 1e-12 < config.MinimumCoveredDurationSeconds) return;
            var score = candidate.Rmse + (1 - candidate.Coverage) * Math.Max(config.AbsoluteTolerance, 0.001);
            var oldScore = best is null ? double.PositiveInfinity :
                best.Rmse + (1 - best.Coverage) * Math.Max(config.AbsoluteTolerance, 0.001);
            if (best is null || score < oldScore - 1e-12 ||
                (Math.Abs(score - oldScore) <= 1e-12 &&
                 (candidate.Coverage > best.Coverage + 1e-12 ||
                  (Math.Abs(candidate.Coverage - best.Coverage) <= 1e-12 &&
                   Math.Abs(shift) < Math.Abs(best.Shift)))))
                best = candidate;
        }
        Consider(0);
        if (limit == 0) return best;

        // 同时检查首尾时间戳对应的精确偏移，避免网格遗漏有效对齐。
        var startShift = at[0] - rt[0];
        if (Math.Abs(startShift) <= limit + 1e-12)
            Consider(Math.Clamp(startShift, -limit, limit));

        var endShift = at[^1] - rt[^1];
        if (Math.Abs(endShift) <= limit + 1e-12)
            Consider(Math.Clamp(endShift, -limit, limit));

        // 保留原有固定网格搜索。
        for (var index = -32; index <= 32; index++)
            Consider(limit * index / 32);
        var halfWidth = limit / 32;
        for (var level = 0; level < 3 && best is not null; level++)
        {
            var center = best.Shift;
            for (var index = -8; index <= 8; index++)
                Consider(Math.Clamp(center + halfWidth * index / 8, -limit, limit));
            halfWidth /= 8;
        }
        return best;
    }

    /// <summary>
    /// Linear signals must be checked at BOTH reference and actual observation
    /// timestamps. Sampling only at reference knots can silently miss an
    /// observed short spike between them. Use shared knots and conservative
    /// interval exclusion if either endpoint exceeds the tolerance band.
    /// Display downsampling is never used here.
    /// </summary>
    private static Evaluation Evaluate(WaveSeries reference, double[] rt, WaveSeries actual,
        double[] at, double shift, WaveComparisonConfig config)
    {
        var begin = Math.Max(rt[0], at[0] - shift);
        var end = Math.Min(rt[^1], at[^1] - shift);
        var referenceDuration = rt[^1] - rt[0];
        if (end - begin <= 1e-12 || referenceDuration <= 0)
            return new Evaluation(shift, 0, 0, 0, 0, 0, 0, 0);

        var boundaries = MergeObservedKnots(rt, at, shift, begin, end);
        var count = 0;
        var passed = 0;
        var max = 0.0;
        var squaredSeconds = 0.0;
        var coveredSeconds = 0.0;
        var passingSeconds = 0.0;
        var outsideSeconds = 0.0;
        for (var i = 1; i < boundaries.Count; i++)
        {
            var from = boundaries[i - 1];
            var to = boundaries[i];
            var seconds = to - from;
            if (seconds <= 1e-12) continue;
            if (!Interpolate(rt, reference, from, out var refStart) ||
                !Interpolate(rt, reference, to, out var refEnd) ||
                !Interpolate(at, actual, from + shift, out var actStart) ||
                !Interpolate(at, actual, to + shift, out var actEnd))
                continue;
            var d0 = actStart - refStart;
            var d1 = actEnd - refEnd;
            var tol0 = config.AbsoluteTolerance +
                Math.Abs(refStart) * config.RelativeTolerance;
            var tol1 = config.AbsoluteTolerance +
                Math.Abs(refEnd) * config.RelativeTolerance;
            coveredSeconds += seconds;
            squaredSeconds += (d0 * d0 + d0 * d1 + d1 * d1) * seconds / 3;
            max = Math.Max(max, Math.Max(Math.Abs(d0), Math.Abs(d1)));
            count++;
            // Conservative: an observed spike at either end means the whole
            // interval needs explicit approval via duration/ratio limits;
            // never allow a sampled spike to become an invisible PASS.
            if (Math.Abs(d0) <= tol0 + 1e-12 &&
                Math.Abs(d1) <= tol1 + 1e-12)
            {
                passed++;
                passingSeconds += seconds;
            }
            else outsideSeconds += seconds;
        }
        return new Evaluation(shift, count, passed, squaredSeconds, max,
            outsideSeconds, coveredSeconds, coveredSeconds / referenceDuration,
            coveredSeconds, passingSeconds);
    }

    /// <summary>
    /// Piecewise-constant state comparison over the union of REAL observed
    /// transition timestamps. Looking at reference sample instants alone
    /// can miss short DUT state glitches between those instants.
    /// </summary>
    private static Evaluation EvaluateStepHold(WaveSeries reference, double[] rt,
        WaveSeries actual, double[] at, double shift, WaveComparisonConfig config)
    {
        var begin = Math.Max(rt[0], at[0] - shift);
        var end = Math.Min(rt[^1], at[^1] - shift);
        var referenceDuration = rt[^1] - rt[0];
        if (end - begin <= 1e-12 || referenceDuration <= 0)
            return new Evaluation(shift, 0, 0, 0, 0, 0, 0, 0);

        var boundaries = MergeObservedKnots(rt, at, shift, begin, end);
        var count = 0;
        var passed = 0;
        var outside = 0.0;
        var passingSeconds = 0.0;
        var errorSeconds = 0.0;
        var max = 0.0;
        var duration = 0.0;
        for (var index = 1; index < boundaries.Count; index++)
        {
            var from = boundaries[index - 1];
            var to = boundaries[index];
            var seconds = to - from;
            if (seconds <= 1e-12) continue;
            var midpoint = from + seconds / 2;
            var referenceValue = HeldValue(rt, reference, midpoint);
            var actualValue = HeldValue(at, actual, midpoint + shift);
            var difference = Math.Abs(actualValue - referenceValue);
            var tolerance = config.AbsoluteTolerance +
                Math.Abs(referenceValue) * config.RelativeTolerance;
            duration += seconds;
            errorSeconds += difference * difference * seconds;
            max = Math.Max(max, difference);
            count++;
            if (difference <= tolerance + 1e-12)
            {
                passed++;
                passingSeconds += seconds;
            }
            else outside += seconds;
        }
        return new Evaluation(shift, count, passed, errorSeconds, max,
            outside, duration, duration / referenceDuration,
            duration, passingSeconds);
    }

    /// <summary>Merge the two already quality-checked monotonically ordered
    /// timestamp sequences in O(n+m), not a full sort per alignment candidate.
    /// Every knot originates in actual/reference observation evidence.</summary>
    private static List<double> MergeObservedKnots(double[] referenceTimes,
        double[] actualTimes, double shift, double begin, double end)
    {
        var knots = new List<double>(referenceTimes.Length + actualTimes.Length + 2)
        {
            begin
        };
        var i = 0;
        var j = 0;
        while (i < referenceTimes.Length && referenceTimes[i] <= begin + 1e-12) i++;
        while (j < actualTimes.Length && actualTimes[j] - shift <= begin + 1e-12) j++;
        var previous = begin;
        while (true)
        {
            var fromReference = i < referenceTimes.Length
                ? referenceTimes[i] : double.PositiveInfinity;
            var fromActual = j < actualTimes.Length
                ? actualTimes[j] - shift : double.PositiveInfinity;
            var next = Math.Min(fromReference, fromActual);
            if (next >= end - 1e-12) break;
            if (next > previous + 1e-12)
            {
                knots.Add(next);
                previous = next;
            }
            if (fromReference <= next + 1e-12) i++;
            if (fromActual <= next + 1e-12) j++;
        }
        knots.Add(end);
        return knots;
    }

    private static double HeldValue(double[] times, WaveSeries series, double at)
    {
        var index = Array.BinarySearch(times, at);
        if (index < 0) index = ~index - 1;
        index = Math.Clamp(index, 0, series.Samples.Length - 1);
        return series.Samples[index].Sample.Value;
    }

    private static bool Interpolate(double[] times, WaveSeries data, double at, out double value)
    {
        value = 0;
        if (at < times[0] - 1e-12 || at > times[^1] + 1e-12) return false;
        var index = Array.BinarySearch(times, at);
        if (index >= 0) { value = data.Samples[index].Sample.Value; return true; }
        var high = ~index;
        if (high == 0) { value = data.Samples[0].Sample.Value; return true; }
        if (high == times.Length) { value = data.Samples[^1].Sample.Value; return true; }
        var low = high - 1;
        var portion = (at - times[low]) / (times[high] - times[low]);
        value = data.Samples[low].Sample.Value +
            (data.Samples[high].Sample.Value - data.Samples[low].Sample.Value) * portion;
        return double.IsFinite(value);
    }
}
