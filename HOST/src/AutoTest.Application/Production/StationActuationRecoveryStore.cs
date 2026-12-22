using System.IO;
using System.Security.Cryptography;
using System.Text.Json;

namespace AutoTest.Desktop.Projects;

/// <summary>
/// An UNKNOWN fixture must survive application crashes, USB reconnects and
/// changes of ECU project. No next DUT can silently inherit that station.
/// GPIO readback alone is NOT proof of pneumatic position: exceptional recovery
/// additionally requires explicit physical operator verification.
/// </summary>
public static class StationActuationRecoveryStore
{
    public sealed record PendingActuation(Guid AttemptId, string Dut,
        DateTimeOffset ArmedUtc, string Station, string Reason);
    private static readonly object Gate = new();

    private static string Root(string? overrideRoot = null) =>
        overrideRoot ?? StationDeviceConfigurationStore.Root;
    private static string PendingPath(string? overrideRoot = null) =>
        Path.Combine(Root(overrideRoot), "fixture-pending.json");

    public static PendingActuation? ReadPending(string? overrideRoot = null)
    {
        var root = Root(overrideRoot);
        // File.Exists returns false for access errors as well as absence.
        // A broken or inaccessible station directory must never be treated
        // as proof that the previous physical attempt was cleared.
        try
        {
            if ((File.GetAttributes(root) & FileAttributes.Directory) == 0)
                throw new IOException("工位状态目录被其他文件占用，禁止启动检测。");
        }
        catch (FileNotFoundException) { return null; }
        catch (DirectoryNotFoundException) { return null; }

        var path = PendingPath(overrideRoot);
        byte[] bytes;
        try { bytes = ReadEvidenceBytes(path); }
        catch (FileNotFoundException) { return null; }
        // A directory disappearing after it was checked is an error.
        // Propagate it instead of admitting the next attempt.
        // The durable UNKNOWN journal is bounded before deserialization.
        var pending = JsonSerializer.Deserialize<PendingActuation>(bytes);
        if (pending is null || pending.AttemptId == Guid.Empty ||
            string.IsNullOrWhiteSpace(pending.Dut))
            throw new InvalidDataException("工位夹具记录无效；需要现场恢复后才能检测下一台。");
        return pending;
    }

    public static void Begin(Guid attempt, string dut, string station,
        string reason, string? overrideRoot = null)
    {
        if (attempt == Guid.Empty || string.IsNullOrWhiteSpace(dut))
            throw new ArgumentException("工位动作缺少完整的本台 ECU 身份。");
        lock (Gate)
        {
            var pending = ReadPending(overrideRoot);
            if (pending is not null)
                throw new InvalidOperationException(
                    "上一台 ECU 工位仍为待核查：" + pending.Dut +
                    "。请先确认夹具已释放并在工位设备设置中恢复。");
            var state = new PendingActuation(attempt, dut, DateTimeOffset.UtcNow,
                station, reason);
            WriteOnce(PendingPath(overrideRoot),
                JsonSerializer.SerializeToUtf8Bytes(state));
        }
    }

    public static void CompleteNormalRelease(Guid attempt, string? overrideRoot = null)
    {
        lock (Gate)
        {
            var pending = ReadRequired(attempt, overrideRoot);
            PreserveRecoveryFact(pending, "NORMAL_RELEASE_GPIO_ACKED",
                "夹具 1 释放命令已得到 MCU GPIO 低电平回读；不是机械位置传感器。", overrideRoot);
            File.Delete(PendingPath(overrideRoot));
        }
    }

    /// <summary>
    /// Exceptional operator recovery requires a real fresh 0x19 GPIO readback
    /// and independently observed mechanical release, not a stale UI toggle.
    /// The caller supplies the completed confirmation, never a background job.
    /// </summary>
    public static void ConfirmManuallyRecovered(Guid attempt, byte clampGpio,
        bool physicalReleaseConfirmed, string? overrideRoot = null)
    {
        if (!physicalReleaseConfirmed || (clampGpio & 0x01) != 0)
            throw new InvalidOperationException(
                "夹具 1 未同时满足 MCU 低电平回读与实际机械松开确认，禁止解除工位异常。");
        lock (Gate)
        {
            var pending = ReadRequired(attempt, overrideRoot);
            PreserveRecoveryFact(pending, "MANUAL_RECOVERY_CONFIRMED",
                "操作员确认实际机械松开；主控 0x19 GPIO=0x" +
                clampGpio.ToString("X2"), overrideRoot);
            File.Delete(PendingPath(overrideRoot));
        }
    }

    private static PendingActuation ReadRequired(Guid attempt, string? root)
    {
        var pending = ReadPending(root)
            ?? throw new IOException("工位待恢复状态不存在；拒绝修改其他运行的设备事实。");
        if (pending.AttemptId != attempt)
            throw new IOException("工位恢复对象已改变，禁止解除别台 ECU 的夹具异常。");
        return pending;
    }

    private static void PreserveRecoveryFact(PendingActuation pending,
        string disposition, string detail, string? root)
    {
        var item = JsonSerializer.SerializeToUtf8Bytes(new
        {
            pending.AttemptId, pending.Dut, pending.ArmedUtc, pending.Station,
            pending.Reason, Disposition = disposition, Detail = detail,
            ConfirmedUtc = DateTimeOffset.UtcNow
        });
        WriteOnce(Path.Combine(Root(root), "fixture-clear-" +
            pending.AttemptId.ToString("N") + "-" +
            Guid.NewGuid().ToString("N") + ".json"), item);
    }

    private static byte[] ReadEvidenceBytes(string path)
    {
        // The physical recovery marker and its write-verification path share
        // the SAME on-disk bound. A modified external file must not cause
        // unbounded allocation during either STOP or station startup.
        using var input = new FileStream(path, FileMode.Open, FileAccess.Read,
            FileShare.Read, 8192, FileOptions.SequentialScan);
        if (input.Length is < 1 or > 8192)
            throw new InvalidDataException(
                "工位夹具物理状态日志损坏或超过大小限制，必须现场核查。");
        var bytes = new byte[(int)input.Length];
        input.ReadExactly(bytes);
        if (input.ReadByte() != -1)
            throw new InvalidDataException(
                "工位夹具状态日志读取期间变化，禁止自动恢复。");
        return bytes;
    }

    private static void WriteOnce(string path, byte[] bytes)
    {
        if (bytes.Length is < 1 or > 8192)
            throw new InvalidDataException("工位实体状态证据大小无效。");
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        var temp = path + "." + Guid.NewGuid().ToString("N") + ".tmp";
        try
        {
            using (var stream = new FileStream(temp, FileMode.CreateNew,
                FileAccess.Write, FileShare.None, 8192, FileOptions.WriteThrough))
            {
                stream.Write(bytes);
                stream.Flush(flushToDisk: true);
            }
            File.Move(temp, path);
            if (!SHA256.HashData(ReadEvidenceBytes(path)).AsSpan()
                    .SequenceEqual(SHA256.HashData(bytes)))
                throw new IOException("工位物理状态证据写后回读失败，禁止真实设备动作。");
        }
        finally { if (File.Exists(temp)) File.Delete(temp); }
    }
}
