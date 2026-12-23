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
}

/// <summary>A bounded observation opened before a stimulus. Each reader starts
/// at this explicit origin; a lost or disconnected stream cannot yield old data.</summary>
public interface ITestSignalObservation : IDisposable
{
    TestTargetMapping Target { get; }
    IAsyncEnumerable<TestSignalResult> ReadAsync(CancellationToken ct);
}

public interface ITestSignalObservationPort
{
    ITestSignalObservation OpenObservation(TestTargetMapping target);
}

public interface ITestSignalPort
{
    Task<TestSignalResult> ReadAsync(TestTargetMapping target, TestReadMode mode,
        TimeSpan timeout, TimeSpan maxAge, CancellationToken ct);
    IAsyncEnumerable<TestSignalResult> ObserveAsync(TestTargetMapping target,
        CancellationToken ct);
}

/// <summary>Real operations must return a device fact, not a DUT pass/fail judgement.</summary>
public sealed record TestOperationResult(bool Acknowledged, bool StateKnown,
    string Code, string Diagnostic, DateTimeOffset At, string? Evidence = null)
{
    // Opaque identity of the actual configured periodic task, never a CAN ID.
    public Guid? PeriodicTaskId { get; init; }
}

/// <summary>Actual correlated protocol outcome. A functional verdict is a separate TEST step.</summary>
public sealed record TestUdsResult(bool ExpectedProtocolOutcome, string Outcome,
    string ResponseHex, IReadOnlyDictionary<string, string> Fields, string Detail,
    string? Evidence = null);

public interface ITestUdsPort
{
    Task<TestUdsResult> RequestAsync(TestTargetMapping target, CancellationToken ct);
}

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
    // A reference names one acknowledged configuration generation. A stale
    // reference must never stop a replacement using the same CAN identifier.
    ValueTask StopPeriodicTaskAsync(Guid taskId, CancellationToken ct) =>
        throw new NotSupportedException("当前台架不支持按任务引用停止周期 CAN。");
    // Release this interpreter's temporary authorization and software
    // resources only. Never reset persistent CAN, KEY_SIM or IGN state.
    ValueTask CleanupAsync(CancellationToken ct);
}
