using System.Text.Json;
using AutoTest.Contracts;

namespace AutoTest.Specialists.Uds.Workbench;

// A document is a diagnostic resource, not a DBC resource. This is a local
// import/export boundary; PROJECT/INTEGRATION may store the same JSON as an asset.
/// <summary>
/// 上位机诊断传输设置。各项属于同一 ECU 连接配置，避免把传输参数重复写进每个请求。
/// 采用经典 CAN、ISO-TP Normal 寻址；未支持的模式不提供虚假选项。
/// </summary>
public sealed record UdsTransportSettings(
    int FrameTimeoutMs = 1000,
    byte ReceiveBlockSize = 8,
    byte ReceiveStMin = 0,
    byte FlowControlDlc = 8,
    bool PadRequestToEight = false,
    byte PaddingByte = 0,
    int S3ClientMs = 2000,
    int S3ServerMs = 5000,
    bool AutoTesterPresent = true,
    bool SuppressTesterPresentResponse = true)
{
    public void Validate()
    {
        if (FrameTimeoutMs is < 20 or > 30000 ||
            FlowControlDlc is not (3 or 8) ||
            S3ClientMs is < 100 or > 60000 ||
            S3ServerMs is < 100 or > 120000 ||
            S3ClientMs >= S3ServerMs)
            throw new InvalidDataException("ISO-TP 帧超时、FC DLC 或 S3 时序无效。");
        _ = IsoTpFrameCodec.DecodeStMin(ReceiveStMin);
    }

    /// <summary>
    /// Operator-facing STmin is either a decimal 0..127 millisecond value
    /// or the ISO-TP F1..F9 100..900 microsecond encoding. Never silently
    /// truncate or reinterpret reserved 80..F0 / FA..FF values as milliseconds.
    /// </summary>
    public static byte ParseReceiveStMin(string text)
    {
        var value = text?.Trim() ?? "";
        if (byte.TryParse(value, System.Globalization.NumberStyles.None,
                System.Globalization.CultureInfo.InvariantCulture,
                out var milliseconds) && milliseconds <= 0x7F)
            return milliseconds;
        if (value.StartsWith("0x", StringComparison.OrdinalIgnoreCase))
            value = value[2..];
        if (value.Length == 2 &&
            byte.TryParse(value,
                System.Globalization.NumberStyles.AllowHexSpecifier,
                System.Globalization.CultureInfo.InvariantCulture, out var raw) &&
            raw is >= 0xF1 and <= 0xF9)
            return raw;
        throw new InvalidDataException(
            "STmin 请填写 0～127 ms，或 F1～F9（100～900 µs）。");
    }

    public static string FormatReceiveStMin(byte raw)
    {
        _ = IsoTpFrameCodec.DecodeStMin(raw);
        return raw >= 0xF1
            ? raw.ToString("X2", System.Globalization.CultureInfo.InvariantCulture)
            : raw.ToString(System.Globalization.CultureInfo.InvariantCulture);
    }

    public IsoTpOptions ToIsoTpOptions() =>
        new(TimeSpan.FromMilliseconds(FrameTimeoutMs), ReceiveBlockSize, ReceiveStMin);
}

public sealed record UdsToolProfile(string Name, string EcuIdentity, uint TxId, uint RxId,
    int P2Ms, int P2StarMs, string Addressing = "Normal",
    UdsTransportSettings? Transport = null)
{
    [System.Text.Json.Serialization.JsonIgnore]
    public UdsTransportSettings EffectiveTransport => Transport ?? new UdsTransportSettings();
}
public sealed record UdsServiceDefinition(string Name, string RequestHex, string ExpectedHex);
public sealed record UdsToolDocument(int Schema, UdsToolProfile Profile,
    List<UdsServiceDefinition> Services);
/// <summary>
/// A validated UDS document and hash derived from the SAME disk read.
/// The editor uses this hash for external-change protection; a second read
/// could attach a newer hash to older parsed document contents.
/// </summary>
public sealed record UdsToolDocumentSnapshot(UdsToolDocument Document, string Sha256);
public sealed record UdsCanTraceRow(string Direction, string Hex);
public sealed record UdsToolExchange(string Source, string RequestHex, string ResponseHex,
    string Outcome, string Nrc, bool? ExpectedMatched, Guid CorrelationId,
    IReadOnlyList<UdsCanTraceRow> Frames, string ErrorCode);

public static class UdsHex
{
    public static byte[] Parse(string text)
    {
        if (string.IsNullOrWhiteSpace(text)) throw new FormatException("UDS PDU is empty.");
        string normalized = text.Replace("0x", "", StringComparison.OrdinalIgnoreCase)
            .Replace(" ", "").Replace("\t", "").Replace("\r", "")
            .Replace("\n", "").Replace(",", "").Replace("-", "");
        if (normalized.Length is < 2 or > 8190 || normalized.Length % 2 != 0 ||
            !normalized.All(Uri.IsHexDigit))
            throw new FormatException("UDS PDU must contain 1..4095 hexadecimal bytes.");
        return Convert.FromHexString(normalized);
    }
    public static string Format(IEnumerable<byte> bytes) => string.Join(" ", bytes.Select(b => b.ToString("X2")));
}

public static class UdsToolDocumentStore
{
    private const int MaxBytes = 1024 * 1024;
    private static readonly JsonSerializerOptions JsonOptions = new() { WriteIndented = true };
    public static void Validate(UdsToolDocument document)
    {
        if (document.Schema != 1 || document.Profile is null || document.Services is null ||
            document.Services.Count > 200 || string.IsNullOrWhiteSpace(document.Profile.Name) ||
            string.IsNullOrWhiteSpace(document.Profile.EcuIdentity))
            throw new InvalidDataException("Invalid UDS service document schema/profile.");
        _ = ToEndpoint(document.Profile);
        if (document.Services.Count == 0)
            throw new InvalidDataException("诊断序列至少需要一条请求。");
        var catalog = new UdsServiceCatalog();
        var names = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var service in document.Services)
        {
            if (service is null || string.IsNullOrWhiteSpace(service.Name) ||
                !names.Add(service.Name)) throw new InvalidDataException("Invalid/duplicate service name.");
            var request = UdsHex.Parse(service.RequestHex);
            var descriptor = catalog.Resolve(request[0]);
            if (request.Length < descriptor.MinimumRequestLength)
                throw new InvalidDataException($"Request too short: {service.Name}");
            if (!string.IsNullOrWhiteSpace(service.ExpectedHex)) _ = UdsHex.Parse(service.ExpectedHex);
        }
    }
    public static UdsEndpointProfile ToEndpoint(UdsToolProfile profile)
    {
        if (profile.P2Ms is < 1 or > 60000 || profile.P2StarMs < profile.P2Ms ||
            profile.P2StarMs > 120000) throw new ArgumentOutOfRangeException(nameof(profile), "Invalid P2/P2* bounds.");
        profile.EffectiveTransport.Validate();
        var endpoint = new UdsEndpointProfile(BusRole.DutCan, profile.TxId, profile.RxId,
            TimeSpan.FromMilliseconds(profile.P2Ms), TimeSpan.FromMilliseconds(profile.P2StarMs),
            profile.Addressing);
        UdsEndpointProfileValidator.ValidateAddressing(endpoint);
        return endpoint;
    }
    public static async Task SaveAsync(string path, UdsToolDocument document,
        CancellationToken ct = default, string? expectedSha256 = null,
        bool requireNew = false)
    {
        Validate(document);
        ArgumentException.ThrowIfNullOrWhiteSpace(path);
        byte[] bytes = JsonSerializer.SerializeToUtf8Bytes(document, JsonOptions);
        if (bytes.Length > MaxBytes) throw new InvalidDataException("UDS document exceeds 1 MiB.");
        string absolute = Path.GetFullPath(path);
        string temp = absolute + "." + Guid.NewGuid().ToString("N") + ".tmp";
        async Task RequireDestinationUnchangedAsync()
        {
            if (requireNew)
            {
                if (File.Exists(absolute))
                    throw new IOException("UDS 目标文件在保存期间已被创建，请另选文件名。");
                return;
            }
            if (expectedSha256 is null) return; // Explicit standalone export caller.
            if (!File.Exists(absolute))
                throw new IOException("原 UDS 文件已被删除，禁止重新创建覆盖。");
            await using var input = File.OpenRead(absolute);
            var current = Convert.ToHexString(
                await System.Security.Cryptography.SHA256.HashDataAsync(input, ct));
            if (!string.Equals(current, expectedSha256,
                    StringComparison.OrdinalIgnoreCase))
                throw new IOException("UDS 文件在编辑期间已发生外部修改，请重新打开。");
        }
        try
        {
            await RequireDestinationUnchangedAsync().ConfigureAwait(false);
            await File.WriteAllBytesAsync(temp, bytes, ct).ConfigureAwait(false);
            ct.ThrowIfCancellationRequested();
            await RequireDestinationUnchangedAsync().ConfigureAwait(false);
            if (requireNew) File.Move(temp, absolute);
            else File.Move(temp, absolute, overwrite: true);
        }
        finally { if (File.Exists(temp)) File.Delete(temp); }
    }
    public static async Task<UdsToolDocumentSnapshot> LoadSnapshotAsync(
        string path, CancellationToken ct = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(path);
        var bytes = await UdsFileReader.ReadAsync(path, MaxBytes, ct)
            .ConfigureAwait(false);
        var document = JsonSerializer.Deserialize<UdsToolDocument>(bytes, JsonOptions)
            ?? throw new InvalidDataException("Empty UDS document.");
        Validate(document);
        return new UdsToolDocumentSnapshot(document,
            Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(bytes)));
    }

    public static async Task<UdsToolDocument> LoadAsync(
        string path, CancellationToken ct = default) =>
        (await LoadSnapshotAsync(path, ct).ConfigureAwait(false)).Document;
}


/// <summary>
/// Both the UDS script editor and offline replay read one bounded immutable
/// file image. No real ECU request or transport operation runs here.
/// </summary>
internal static class UdsFileReader
{
    internal static async Task<byte[]> ReadAsync(
        string path, int maximumBytes, CancellationToken ct)
    {
        await using var source = new FileStream(path, FileMode.Open,
            FileAccess.Read, FileShare.Read, 65536,
            FileOptions.Asynchronous | FileOptions.SequentialScan);
        if (source.Length is < 1 || source.Length > maximumBytes)
            throw new InvalidDataException(
                "诊断文件为空或超出最大允许大小：" + Path.GetFileName(path));
        var bytes = new byte[(int)source.Length];
        await source.ReadExactlyAsync(bytes.AsMemory(), ct);
        var extra = new byte[1];
        if (await source.ReadAsync(extra.AsMemory(), ct) != 0)
            throw new InvalidDataException(
                "诊断文件在读取期间发生变化：" + Path.GetFileName(path));
        return bytes;
    }
}
