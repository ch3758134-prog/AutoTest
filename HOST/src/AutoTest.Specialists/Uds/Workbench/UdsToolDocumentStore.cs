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
public sealed record UdsServiceDefinition(string Name, string RequestHex, string ExpectedHex)
{
    // Omitted in older documents. Field offsets refer to the complete response PDU.
    [System.Text.Json.Serialization.JsonIgnore(Condition =
        System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)]
    public List<UdsResponseField>? ResponseFields { get; init; }
}

public sealed record UdsResponseField(Guid Id, string Name, string Kind, int Offset,
    int Length, string ByteOrder, string Unit);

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
    public static byte[] Encode(UdsToolDocument document)
    {
        Validate(document);
        var bytes = JsonSerializer.SerializeToUtf8Bytes(document, JsonOptions);
        if (bytes.Length > MaxBytes) throw new InvalidDataException("UDS document exceeds 1 MiB.");
        return bytes;
    }
    public static UdsToolDocument Decode(byte[] bytes)
    {
        if (bytes.Length is < 1 or > MaxBytes) throw new InvalidDataException("UDS document size is invalid.");
        var document = JsonSerializer.Deserialize<UdsToolDocument>(bytes, JsonOptions)
            ?? throw new InvalidDataException("Empty UDS document.");
        Validate(document);
        return document;
    }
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
            _ = UdsOperationAnalysis.ExpectedNegative(service);
            UdsResponseFields.Validate(service.ResponseFields);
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
        var bytes = JsonSerializer.SerializeToUtf8Bytes(document, JsonOptions);
        if (bytes.Length > MaxBytes)
            throw new InvalidDataException("UDS document exceeds 1 MiB.");
        var absolute = Path.GetFullPath(path);
        var parent = Path.GetDirectoryName(absolute)
            ?? throw new InvalidDataException("UDS 文件位置无效。");
        Directory.CreateDirectory(parent);
        var newSha = Convert.ToHexString(
            System.Security.Cryptography.SHA256.HashData(bytes));
        // Without a fingerprint the caller has NOT opened an existing file.
        // A new/Save-As operation must never overwrite another UDS sequence.
        var creating = requireNew || expectedSha256 is null;
        async Task VerifyDestinationAsync(CancellationToken token)
        {
            if (creating)
            {
                if (File.Exists(absolute))
                    throw new IOException("UDS 目标文件已存在，请另选名称。");
                return;
            }
            if (!File.Exists(absolute))
                throw new IOException("原 UDS 文件已被删除，请重新打开。");
            await using var input = new FileStream(absolute, FileMode.Open,
                FileAccess.Read, FileShare.Read, 65536, FileOptions.Asynchronous);
            var sha = Convert.ToHexString(await
                System.Security.Cryptography.SHA256.HashDataAsync(input, token));
            if (!string.Equals(sha, expectedSha256, StringComparison.OrdinalIgnoreCase))
                throw new IOException("UDS 文件在编辑期间被其他操作修改，禁止覆盖。");
        }
        await VerifyDestinationAsync(ct).ConfigureAwait(false);
        if (!creating && string.Equals(newSha, expectedSha256,
                StringComparison.OrdinalIgnoreCase))
            return;

        var temp = absolute + "." + Guid.NewGuid().ToString("N") + ".tmp";
        var backup = absolute + "." + Guid.NewGuid().ToString("N") + ".bak";
        var replaced = false;
        var created = false;
        var committed = false;
        try
        {
            await using (var output = new FileStream(temp, FileMode.CreateNew,
                FileAccess.Write, FileShare.None, 65536,
                FileOptions.WriteThrough | FileOptions.Asynchronous))
            {
                await output.WriteAsync(bytes, ct).ConfigureAwait(false);
                await output.FlushAsync(ct).ConfigureAwait(false);
                output.Flush(flushToDisk: true);
            }
            ct.ThrowIfCancellationRequested();
            await VerifyDestinationAsync(ct).ConfigureAwait(false);
            if (creating)
            {
                File.Move(temp, absolute);
                created = true;
            }
            else
            {
                File.Replace(temp, absolute, backup);
                replaced = true;
            }
            // Verify the content actually stored, not a separate read from
            // which a newer SHA might accidentally be paired with old JSON.
            var loaded = await LoadSnapshotAsync(absolute, CancellationToken.None)
                .ConfigureAwait(false);
            if (!string.Equals(loaded.Sha256, newSha,
                    StringComparison.OrdinalIgnoreCase))
                throw new IOException("UDS 文件保存后的回读指纹不一致。");
            committed = true;
        }
        catch
        {
            // Never overwrite an external writer while trying to undo our own
            // uncommitted file. Leave a backup if ownership is uncertain.
            try
            {
                if ((replaced || created) && File.Exists(absolute))
                {
                    string actual;
                    await using (var current = new FileStream(absolute,
                        FileMode.Open, FileAccess.Read, FileShare.Read, 65536,
                        FileOptions.Asynchronous))
                        actual = Convert.ToHexString(await
                            System.Security.Cryptography.SHA256.HashDataAsync(
                                current, CancellationToken.None));
                    if (string.Equals(actual, newSha,
                            StringComparison.OrdinalIgnoreCase))
                    {
                        if (replaced && File.Exists(backup))
                            File.Replace(backup, absolute, null);
                        else if (created)
                            File.Delete(absolute);
                    }
                }
            }
            catch (Exception recoveryError) when (
                recoveryError is IOException or UnauthorizedAccessException or
                InvalidDataException)
            {
                // Preserve the original failed-save exception and any
                // recoverable old file rather than fabricating success.
            }
            throw;
        }
        finally
        {
            if (File.Exists(temp)) File.Delete(temp);
            if (committed && File.Exists(backup))
            {
                try { File.Delete(backup); }
                catch (IOException) { }
                catch (UnauthorizedAccessException) { }
            }
        }
    }
    public static async Task<UdsToolDocumentSnapshot> LoadSnapshotAsync(
        string path, CancellationToken ct = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(path);
        var bytes = await UdsFileReader.ReadAsync(path, MaxBytes, ct)
            .ConfigureAwait(false);
        var document = Decode(bytes);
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
