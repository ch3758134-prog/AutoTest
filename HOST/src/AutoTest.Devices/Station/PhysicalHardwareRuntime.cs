namespace AutoTest.Devices.Station;

/// <summary>
/// Explicit process-level guard for UI review runs. Normal launches retain the
/// existing physical behavior. The opt-in switch is intentionally exact and
/// is checked at the device boundary as well as by each WPF host.
/// </summary>
public static class PhysicalHardwareRuntime
{
    public const string OfflineUiReviewArgument = "--offline-ui-review";

    public static bool IsCurrentProcessOfflineUiReview =>
        IsOfflineUiReview(Environment.GetCommandLineArgs());

    public static bool IsOfflineUiReview(IEnumerable<string> arguments)
    {
        ArgumentNullException.ThrowIfNull(arguments);
        return arguments.Any(argument => string.Equals(
            argument, OfflineUiReviewArgument, StringComparison.OrdinalIgnoreCase));
    }

    public static void RequirePhysicalAccess(string operation) =>
        RequirePhysicalAccess(operation, Environment.GetCommandLineArgs());

    public static void RequirePhysicalAccess(string operation,
        IEnumerable<string> arguments)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(operation);
        if (IsOfflineUiReview(arguments))
            throw new InvalidOperationException(
                "离线 UI 验收模式已禁用实体设备操作，未执行：" + operation + "。");
    }
}
