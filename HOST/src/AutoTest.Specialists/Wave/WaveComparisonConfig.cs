using AutoTest.Contracts;
using System.Text.Json.Serialization;

namespace AutoTest.Specialists.Wave;

/// <summary>Explicit comparison semantics. The DBC signal name or plot style
/// must never silently determine test judgement rules.</summary>
public enum WaveInterpolationMode
{
    Linear = 0,
    StepHold = 1
}

/// <summary>All percentages are fractions in [0,1]; time thresholds use seconds.</summary>
public sealed record WaveComparisonConfig(
    double AbsoluteTolerance,
    double RelativeTolerance,
    double MinimumCoverage,
    double MinimumPassRatio,
    double MaximumShiftSeconds,
    double MaximumGapFactor,
    double MaximumOutOfToleranceSeconds,
    double MinimumCoveredDurationSeconds)
{
    /// <summary>High-precision tests may only use a synchronized hardware clock, never host arrival.</summary>
    public bool RequireSynchronizedHardwareTime { get; init; }
    /// <summary>Older pinned wave settings remain Linear until explicitly revised.</summary>
    public WaveInterpolationMode InterpolationMode { get; init; } = WaveInterpolationMode.Linear;

    /// <summary>Optional bound for the difference in total zero-to-zero
    /// activity durations. Null preserves non-TEST comparison behavior.</summary>
    // When unset, omit this new optional criterion from serialized old WAVE
    // profiles. Their existing reviewed-criteria SHA must remain unchanged.
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public double? MaximumDurationDifferenceSeconds { get; init; }

    /// <summary>
    /// Explicit maximum interval between real samples in seconds. Null keeps
    /// earlier reviewed profile semantics. TEST computes its own interval
    /// from the approved physical reference, or an engineer-edited limit.
    /// </summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public double? MaximumSampleGapSeconds { get; init; }

    /// <summary>Explicit fixed offset: actual time = reference time + offset.
    /// Null retains the behavior of already reviewed legacy profiles.</summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public double? FixedTimeOffsetSeconds { get; init; }

    public static WaveComparisonConfig FromContract(CompareProfile profile) =>
        new(profile.Tolerance, 0, profile.MinimumCoverage, 1, 0.050, 1.6, 0, 0);

    public string? ValidateThresholds()
    {
        if (InterpolationMode is not (WaveInterpolationMode.Linear or WaveInterpolationMode.StepHold))
            return "INVALID_INTERPOLATION_MODE";
        if (!double.IsFinite(AbsoluteTolerance) || AbsoluteTolerance < 0) return "INVALID_ABSOLUTE_TOLERANCE";
        if (!double.IsFinite(RelativeTolerance) || RelativeTolerance < 0) return "INVALID_RELATIVE_TOLERANCE";
        if (!double.IsFinite(MinimumCoverage) || MinimumCoverage <= 0 || MinimumCoverage > 1)
            return "INVALID_COVERAGE";
        if (!double.IsFinite(MinimumPassRatio) || MinimumPassRatio <= 0 || MinimumPassRatio > 1)
            return "INVALID_PASS_RATIO";
        if (!double.IsFinite(MaximumShiftSeconds) || MaximumShiftSeconds < 0 || MaximumShiftSeconds > 10)
            return "INVALID_SHIFT";
        if (FixedTimeOffsetSeconds is { } offset &&
            (!double.IsFinite(offset) || Math.Abs(offset) > 10))
            return "INVALID_FIXED_OFFSET";
        if (!double.IsFinite(MaximumGapFactor) || MaximumGapFactor < 1 || MaximumGapFactor > 100)
            return "INVALID_GAP_FACTOR";
        if (MaximumDurationDifferenceSeconds is { } duration &&
            (!double.IsFinite(duration) || duration < 0 || duration > 600))
            return "INVALID_DURATION_TOLERANCE";
        if (MaximumSampleGapSeconds is { } maximumGap &&
            (!double.IsFinite(maximumGap) || maximumGap <= 0 || maximumGap > 10))
            return "INVALID_SAMPLE_GAP";
        if (!double.IsFinite(MaximumOutOfToleranceSeconds) ||
            MaximumOutOfToleranceSeconds < 0 || MaximumOutOfToleranceSeconds > 3600)
            return "INVALID_OUTSIDE_DURATION";
        if (!double.IsFinite(MinimumCoveredDurationSeconds) ||
            MinimumCoveredDurationSeconds < 0 || MinimumCoveredDurationSeconds > 3600)
            return "INVALID_COVERED_DURATION";
        return null;
    }
}
