using System.IO;
using AutoTest.Contracts;
using AutoTest.Testing.Authoring;

namespace AutoTest.Testing.Runtime;

public enum TestSignalStatus
{
    Valid, NoFrame, Stale, DecodeError, LostFrames, Disconnected, Timeout
}
public enum TestReadMode { Latest, Next }

/// <summary>Actual signal data, provenance and availability are separate from a test verdict.</summary>
public sealed record TestSignalResult(TestSignalStatus Status, SignalObservation? Observation,
    string Diagnostic)
{
    public bool HasUsableValue => Status == TestSignalStatus.Valid &&
        Observation?.Value is double number && double.IsFinite(number);

    // Optional REAL CAN/DBC evidence, attached by the physical signal decoder.
    // Keep it structured to avoid allocating large diagnostic strings per frame.
    // Never synthesize a frame in production from a decoded numeric value.
    public CanFrame? SourceFrame { get; init; }
    public string? DecoderDefinition { get; init; }
}

public interface ITestSignalPort
{
    Task<TestSignalResult> ReadAsync(TestTargetMapping target, TestReadMode mode,
        TimeSpan timeout, TimeSpan maxAge, CancellationToken ct);
    IAsyncEnumerable<TestSignalResult> ObserveAsync(TestTargetMapping target,
        CancellationToken ct);
}

/// <summary>
/// Optional history-aware read of REAL signal observations after a known
/// physical action started. The implementation must atomically subscribe to
/// future frames and replay only actual observations from this same run and
/// connection after the requested UTC boundary. No value may be synthesized.
/// Normal ObserveAsync remains future-only.
/// </summary>
public interface ITestCausalSignalPort : ITestSignalPort
{
    IAsyncEnumerable<TestSignalResult> ObserveAfterAsync(
        TestTargetMapping target, DateTimeOffset actionStartedUtc,
        CancellationToken ct);
}

/// <summary>
/// Replay only physical state transitions occurring AFTER a Write begins.
/// Constant pre-existing values must be confirmed by a NEW live frame instead
/// of being treated as an action response. Quality faults remain observable.
/// </summary>
public static class CausalSignalReplay
{
    public static IEnumerable<TestSignalResult> AfterAction(
        IEnumerable<TestSignalResult> observed,
        DateTimeOffset actionStartedUtc, DateTimeOffset oldestAllowedUtc)
    {
        double? precedingValue = null;
        foreach (var sample in observed)
        {
            if (sample.Observation is not { } signal)
                continue;
            if (signal.Time.Utc < actionStartedUtc)
            {
                if (sample.HasUsableValue)
                    precedingValue = signal.Value!.Value;
                continue;
            }
            if (signal.Time.Utc < oldestAllowedUtc)
                continue;
            if (!sample.HasUsableValue)
            {
                yield return sample;
                continue;
            }
            var current = signal.Value!.Value;
            if (precedingValue is null || precedingValue.Value != current)
                yield return sample;
            precedingValue = current;
        }
    }
}

/// <summary>Real operations must return a device fact, not a DUT pass/fail judgement.</summary>
public sealed record TestOperationResult(bool Acknowledged, bool StateKnown,
    string Code, string Diagnostic, DateTimeOffset At, string? Evidence = null);

public interface ITestActuationPort
{
    ValueTask<TestOperationResult> WriteAsync(TestTargetMapping target, string action,
        CancellationToken ct);
    // The real station reports asynchronous physical sender failures before
    // the next step. Default preserves source compatibility for pure adapters.
    ValueTask CheckHealthAsync(CancellationToken ct) => ValueTask.CompletedTask;
    // Real station implementations stop all active ECU CAN periodic senders.
    // Other adapters fail explicitly instead of pretending to stop hardware.
    ValueTask StopPeriodicAsync(CancellationToken ct) =>
        throw new NotSupportedException("当前台架不支持停止周期 CAN 发送。");
    // Unsupported physical adapters fail instead of reporting false success.
    ValueTask StopPeriodicFrameAsync(bool extended, uint canId, CancellationToken ct) =>
        throw new NotSupportedException("当前台架不支持停止指定周期 CAN 报文。");
    // Release this interpreter's temporary authorization and software
    // resources only. Never reset persistent CAN, KEY_SIM or IGN state.
    ValueTask CleanupAsync(CancellationToken ct);
}
