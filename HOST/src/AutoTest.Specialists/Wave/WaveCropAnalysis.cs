using System.Collections.Immutable;
using AutoTest.Contracts;
using AutoTest.Core;

namespace AutoTest.Specialists.Wave;

/// <summary>
/// 实测波形建议截取。所有时间均相对同一次记录的最早 Origin.UTC；
/// 不改变原始证据、不推测 KEY 已物理释放、不产生 TEST 合格结论。
/// </summary>
public sealed record WaveActionMarker(double StartSeconds, double EndSeconds, string Label);
public sealed record WaveCropSuggestion(double? StartSeconds, double? EndSeconds,
    string Reason)
{
    public bool Reliable => StartSeconds.HasValue && EndSeconds.HasValue &&
        EndSeconds.Value > StartSeconds.Value;
}

/// <summary>
/// A fixed-duration TEST capture may contain idle time before and after the
/// actual ECU response. The section is valid only if zero-to-zero boundaries
/// can be identified from genuine decoded observations.
/// </summary>
public sealed record WaveTestSelection(WaveSeries? Section, bool PhysicalFailure,
    string Code, string Reason)
{
    public bool CanCompare => Section is not null;
}

public static class WaveCropAnalysis
{
    // A long multi-channel capture can contain millions of samples per
    // signal. The crop locator only needs a 3-point moving minimum: do not
    // allocate a second double[] for every selected waveform just to compute
    // its relative activity threshold.
    private static double SustainedPeak(WaveSeries signal)
    {
        var peak = 0d;
        var samples = signal.Samples;
        for (var i = 0; i + 2 < samples.Length; i++)
        {
            var a = Math.Abs(samples[i].Sample.Value);
            var b = Math.Abs(samples[i + 1].Sample.Value);
            var c = Math.Abs(samples[i + 2].Sample.Value);
            if (!double.IsFinite(a) || !double.IsFinite(b) ||
                !double.IsFinite(c))
                return double.NaN;
            peak = Math.Max(peak, Math.Min(a, Math.Min(b, c)));
        }
        return peak;
    }

    /// <summary>
    /// A low-amplitude companion may be quiet zero-point jitter, but a
    /// sustained same-polarity plateau at either capture boundary can also
    /// mean an unfinished small motor response. Do not hide that physical
    /// uncertainty merely because the other motor has a much larger peak.
    /// This protects the crop decision only; it makes no TEST verdict.
    /// </summary>
    private static bool HasStableCurrentAtEdge(WaveSeries signal, double noiseLimit)
    {
        var samples = signal.Samples;
        if (samples.Length < 6) return true;
        bool Plateau(int index)
        {
            var a = samples[index].Sample.Value;
            var b = samples[index + 1].Sample.Value;
            var c = samples[index + 2].Sample.Value;
            if (!double.IsFinite(a) || !double.IsFinite(b) ||
                !double.IsFinite(c)) return true;
            var strength = Math.Max(Math.Abs(a), Math.Max(Math.Abs(b), Math.Abs(c)));
            return strength > Math.Max(1e-8, noiseLimit * 0.15) &&
                Math.Sign(a) == Math.Sign(b) &&
                Math.Sign(b) == Math.Sign(c) &&
                Math.Min(Math.Abs(a), Math.Min(Math.Abs(b), Math.Abs(c))) >=
                    strength * 0.90;
        }
        return Plateau(0) || Plateau(samples.Length - 3);
    }

    /// <summary>
    /// Run the SAME automatic current-activity locator used when authoring
    /// the standard. Return a physical FAIL only when genuine, good-quality
    /// samples prove no sustained current or sustained current at window end.
    /// Incomplete boundaries and bad measurements are inconclusive, never PASS.
    /// </summary>
    public static WaveTestSelection SelectForTest(WaveSeries captured)
    {
        var quality = WaveTimeQuality.Describe(captured);
        if (!quality.CanJudge)
            return new(null, false, "CAPTURE_" + quality.Code,
                "电流采样质量不足：" + quality.Reason);
        if (captured.Samples.Length < 8)
            return new(null, false, "INSUFFICIENT_SAMPLES",
                "采集样本不足，无法识别电流活动的起止边界。");

        var suggestion = Suggest([captured], []);
        if (suggestion.Reliable)
        {
            var section = ForStandard([captured],
                suggestion.StartSeconds!.Value, suggestion.EndSeconds!.Value)[0];
            var sectionQuality = WaveTimeQuality.Describe(section);
            return sectionQuality.CanJudge
                ? new(section, false, "READY", "电流活动完整，已自动截取有效区间。")
                : new(null, false, "CROP_" + sectionQuality.Code,
                    "有效波形采样质量不足：" + sectionQuality.Reason);
        }

        var samples = captured.Samples;
        var peak = SustainedPeak(captured);
        if (!double.IsFinite(peak))
            return new(null, false, "INVALID_CURRENT_SAMPLES",
                "电流采样存在非有限数值，不能判定执行结果。");
        var threshold = Math.Max(1e-8, peak * 0.04);
        bool ActiveAt(int index) =>
            Math.Abs(samples[index].Sample.Value) > threshold;
        const int stableCount = 3;
        var stableActivity = false;
        for (var i = 0; i + stableCount <= samples.Length; i++)
        {
            if (!ActiveAt(i) || !ActiveAt(i + 1) || !ActiveAt(i + 2))
                continue;
            stableActivity = true;
            break;
        }
        // Missing pre-action zero is an acquisition boundary problem,
        // even when only one or two initial observations are nonzero. Do
        // not call it a proved physical no-current FAIL before this check.
        if (ActiveAt(0) || ActiveAt(1) || ActiveAt(2))
            return new(null, false, "MISSING_PRE_ACTION_BASELINE",
                "采集开始时电流已在变化；请将采集起点提前。");
        if (!stableActivity)
            return new(null, true, "NO_CURRENT_ACTIVITY",
                "采集时间内未发现持续的电机电流响应。");
        // A single late CAN outlier is not proof that the actuator never
        // returned to zero. Require sustained nonzero current at the end
        // before declaring a physical functional failure.
        if (ActiveAt(samples.Length - 3) &&
            ActiveAt(samples.Length - 2) && ActiveAt(samples.Length - 1))
            return new(null, true, "CURRENT_NOT_RETURNED_ZERO",
                "采集窗口结束时电机电流仍未回到零点。");
        return new(null, false, "INCOMPLETE_RETURN_BASELINE",
            "未取得足够的回零稳定采样；请延长采集时长。");
    }

    /// <summary>
    /// Evidence validation must accept only this exact, deterministically
    /// derived automatic cut of the immutable full capture. A hand-selected
    /// shorter curve must not silently become a TEST PASS.
    /// </summary>
    public static bool IsCanonicalTestSection(WaveSeries captured, WaveSeries section)
    {
        try
        {
            var selected = SelectForTest(captured);
            return selected.Section is not null &&
                WaveEvidenceCodec.FingerprintSeries(selected.Section).Matches(
                    WaveEvidenceCodec.FingerprintSeries(section));
        }
        catch (Exception error) when (error is ArgumentException or InvalidDataException)
        {
            return false;
        }
    }

    /// <summary>
    /// Find one motor-current activity: the first sustained departure from
    /// zero through the final return to zero. Intermediate returns do NOT
    /// split the wave. No guessed actuator duration or TEST verdict is used.
    /// If either boundary is unclear, the caller retains the full capture.
    /// </summary>
    public static WaveCropSuggestion Suggest(IReadOnlyList<WaveSeries> signals,
        IReadOnlyList<WaveActionMarker> markers)
    {
        if (signals is { Count: > 1 and <= 12 })
        {
            // Find each channel's genuine activity independently, then use
            // their earliest departure and latest return on a shared UTC axis.
            // The channels may respond at different moments; cropping them
            // independently would destroy the physical timing relationship.
            var sharedOriginUtc = signals.Min(s => s.Origin.Utc);
            // Use the actual unit recorded with every observation. A tiny
            // numeric value in mA cannot be compared to another channel in A.
            // Only the AUTO-CROP suggestion treats a proven minor jitter as
            // a quiet companion; TEST waveform verdicts remain independent.
            var firstWithSamples = signals.FirstOrDefault(s => s.Samples.Length > 0);
            var unit = firstWithSamples is null
                ? null : firstWithSamples.Samples[0].Sample.Unit;
            var sameUnits = unit is not null && signals.All(s =>
                s.Samples.Length > 0 && s.Samples.All(x =>
                    string.Equals(x.Sample.Unit, unit, StringComparison.Ordinal)));
            var biggestSustainedPeak = signals.Max(SustainedPeak);
            // Maximum 0.5% of the dominant motor's sustained response can
            // be ignored as baseline jitter when current units truly match.
            // A completed small action remains an ACTION regardless of size;
            // an incomplete larger response still rejects auto-cropping.
            var quietLimit = sameUnits && double.IsFinite(biggestSustainedPeak)
                ? Math.Max(1e-8, biggestSustainedPeak * 0.005)
                : 1e-8;
            var bounds = signals.Select(s =>
            {
                var suggestion = Suggest([s], markers);
                return (Series: s, Suggestion: suggestion,
                    Quiet: !suggestion.Reliable && s.Samples.Length >= 8 &&
                        WaveTimeQuality.Describe(s).CanJudge &&
                        !HasStableCurrentAtEdge(s, quietLimit) &&
                        s.Samples.All(x => double.IsFinite(x.Sample.Value) &&
                            Math.Abs(x.Sample.Value) <= quietLimit));
            }).ToArray();
            var active = bounds.Where(x => x.Suggestion.Reliable).ToArray();
            if (active.Length > 0 &&
                bounds.All(x => x.Suggestion.Reliable || x.Quiet))
            {
                var earliestStartSeconds = active.Min(x =>
                    x.Suggestion.StartSeconds!.Value +
                    (x.Series.Origin.Utc - sharedOriginUtc).TotalSeconds);
                var latestEndSeconds = active.Max(x =>
                    x.Suggestion.EndSeconds!.Value +
                    (x.Series.Origin.Utc - sharedOriginUtc).TotalSeconds);
                if (double.IsFinite(earliestStartSeconds) &&
                    double.IsFinite(latestEndSeconds) &&
                    latestEndSeconds > earliestStartSeconds)
                    return new(earliestStartSeconds, latestEndSeconds,
                        "已截取全部有效电流活动，从首次离零到最后回零的共同区间。");
            }
            // An active channel with an incomplete baseline is NOT a quiet
            // channel. Preserve raw samples rather than mislabel a physical
            // response as a complete wave or cut away its unfinished tail.
            return new(null, null, "部分信号未识别到完整活动，保留全范围供 A/B 调整。");
        }
        if (signals is not { Count: 1 } ||
            signals[0] is not { } signal ||
            signal.Samples.Length < 8 ||
            !WaveTimeQuality.Describe(signal).CanJudge)
            return new(null, null, "保留完整波形，可直接调整 A/B。");

        var samples = signal.Samples;
        var peak = SustainedPeak(signal);
        if (!double.IsFinite(peak) || peak <= 1e-8)
            return new(null, null, "保留完整波形，可直接调整 A/B。");

        // The current value is interpreted relative to physical zero, not
        // to the first reading (which may already be within an action).
        // 4% of sustained peak removes near-zero jitter. A single high
        // outlier cannot erase the real action by inflating the threshold.
        var threshold = Math.Max(1e-8, peak * 0.04);
        bool ActiveAt(int index) =>
            Math.Abs(samples[index].Sample.Value) > threshold;

        // Consecutive samples suppress isolated CAN noise. Keep all
        // intervening low/zero sections between the first and last runs.
        const int stableSamples = 3;
        int firstActive = -1;
        int lastActive = -1;
        for (var i = 0; i <= samples.Length - stableSamples; i++)
        {
            if (!ActiveAt(i) || !ActiveAt(i + 1) || !ActiveAt(i + 2))
                continue;
            if (firstActive < 0) firstActive = i;
            lastActive = i + stableSamples - 1;
        }

        // Auto-boundaries require actual zero-level samples both BEFORE the
        // departure and AFTER the final return. Otherwise use the full range.
        if (firstActive < stableSamples || lastActive < 0 ||
            samples.Length - lastActive - 1 < stableSamples ||
            ActiveAt(0) || ActiveAt(1) || ActiveAt(2) ||
            ActiveAt(samples.Length - 3) ||
            ActiveAt(samples.Length - 2) ||
            ActiveAt(samples.Length - 1))
            return new(null, null, "保留完整波形，可直接调整 A/B。");

        // The first sample after a sustained run need NOT be a genuine
        // return-to-zero: one or two nonzero tail frames can appear without
        // forming another three-sample run. Require a fresh stable zero
        // window and never crop away an unfinished end-of-capture response.
        var returnedIndex = lastActive + 1;
        while (returnedIndex + stableSamples <= samples.Length &&
            (ActiveAt(returnedIndex) || ActiveAt(returnedIndex + 1) ||
             ActiveAt(returnedIndex + 2)))
            returnedIndex++;
        if (returnedIndex + stableSamples > samples.Length)
            return new(null, null, "未取得完整连续回零采样，保留原始波形。");

        var origin = signal.Origin.Utc;
        var first = (samples[0].Sample.Time.Utc - origin).TotalSeconds;
        var last = (samples[^1].Sample.Time.Utc - origin).TotalSeconds;
        // A little physical baseline either side avoids cutting the edges.
        var sampleSpacing = (last - first) / Math.Max(1, samples.Length - 1);
        var padding = Math.Clamp(sampleSpacing * 2, 0.04, 0.20);
        var depart = (samples[firstActive].Sample.Time.Utc - origin).TotalSeconds;
        var returned = (samples[returnedIndex].Sample.Time.Utc - origin).TotalSeconds;
        var begin = Math.Max(first, depart - padding);
        var end = Math.Min(last, returned + padding);
        if (!double.IsFinite(begin) || !double.IsFinite(end) || end <= begin)
            return new(null, null, "保留完整波形，可直接调整 A/B。");

        return new(begin, end, "已截取电流离开零点至回到零点的完整区间。");
    }

    /// <summary>
    /// Finds the intersection of the channels' observed time ranges. The
    /// earliest origin defines A/B even when channel origins differ.
    /// </summary>
    public static (double Start, double End)? CommonObservedRange(
        IReadOnlyList<WaveSeries> signals)
    {
        if (signals is not { Count: > 0 } || signals.Any(s => s.Samples.Length < 2))
            return null;
        var origin = signals.Min(s => s.Origin.Utc);
        var start = signals.Max(s => (s.Samples[0].Sample.Time.Utc - origin).TotalSeconds);
        var end = signals.Min(s => (s.Samples[^1].Sample.Time.Utc - origin).TotalSeconds);
        return double.IsFinite(start) && double.IsFinite(end) && end > start
            ? (start, end) : null;
    }

    /// <summary>Checks common coverage and two actual observations per channel.
    /// Quality is checked separately when publishing the standard.</summary>
    public static bool HasSamplesInInterval(IReadOnlyList<WaveSeries> signals,
        double beginSeconds, double endSeconds)
    {
        if (signals is not { Count: > 0 } || !double.IsFinite(beginSeconds) ||
            !double.IsFinite(endSeconds) || endSeconds <= beginSeconds)
            return false;
        var common = CommonObservedRange(signals);
        if (common is null || beginSeconds < common.Value.Start - 1e-9 ||
            endSeconds > common.Value.End + 1e-9) return false;
        var origin = signals.Min(s => s.Origin.Utc);
        // The UI calls this during cursor drags. Ordered captures permit a
        // binary search without scanning every sample on each pointer event.
        // ForStandard independently validates full time ordering before save.
        return signals.All(series =>
        {
            var samples = series.Samples;
            int lo = 0, hi = samples.Length;
            while (lo < hi)
            {
                var mid = lo + (hi - lo) / 2;
                if ((samples[mid].Sample.Time.Utc - origin).TotalSeconds < beginSeconds)
                    lo = mid + 1;
                else hi = mid;
            }
            return lo + 1 < samples.Length &&
                (samples[lo + 1].Sample.Time.Utc - origin).TotalSeconds <= endSeconds;
        });
    }

    /// <summary>
    /// 用同一绝对 UTC 区间截取全部信号。保留原始来源、故障质量标记与样本证据；
    /// 新的共同 Origin 只用于标准波形的同步时间轴，不写回原始记录。
    /// </summary>
    public static WaveSeries[] ForStandard(IReadOnlyList<WaveSeries> signals,
        double beginSeconds, double endSeconds)
    {
        if (signals is null || signals.Count == 0 ||
            !double.IsFinite(beginSeconds) || !double.IsFinite(endSeconds) ||
            endSeconds <= beginSeconds)
            throw new InvalidDataException("截取光标范围无效。");
        if (signals.Any(s => !WaveTimeQuality.Describe(s).CanJudge) ||
            signals.Select(s => (s.Origin.Source, s.Origin.Quality)).Distinct().Count() != 1)
            throw new InvalidDataException("信号时间来源或质量不一致，不能形成统一标准波形。");
        if (!HasSamplesInInterval(signals, beginSeconds, endSeconds))
            throw new InvalidDataException("截取范围超出多路信号共同观测区间，或存在样本不足的信号。");

        var originUtc = signals.Min(s => s.Origin.Utc);
        var begin = originUtc.AddSeconds(beginSeconds);
        var end = originUtc.AddSeconds(endSeconds);
        var sections = signals.Select(s => s.Samples
            .Where(v => v.Sample.Time.Utc >= begin && v.Sample.Time.Utc <= end)
            .ToImmutableArray()).ToArray();
        if (sections.Any(s => s.Length < 2))
            throw new InvalidDataException("截取区间内存在样本不足的信号。");
        var sharedOrigin = sections.Select(s => s[0].Sample.Time)
            .OrderBy(t => t.Utc).First();
        if (sections.Any(s => s[0].Sample.Time.MonotonicTicks <
            sharedOrigin.MonotonicTicks))
            throw new InvalidDataException("多路信号的时钟不同步，不能裁剪成共同标准。");
        return signals.Select((source, i) => source with
        {
            Origin = sharedOrigin,
            Samples = sections[i],
            InputEvidence = sections[i].Select(v => v.SourceEvidence)
                .Distinct().ToImmutableArray()
        }).ToArray();
    }
}
