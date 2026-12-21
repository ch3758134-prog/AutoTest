using System.IO;
using System.IO.Compression;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Threading.Channels;
using AutoTest.Contracts;
using AutoTest.Core;
using AutoTest.Devices.Can;
using AutoTest.Projects.Project;
using AutoTest.Desktop.Projects;
using AutoTest.Records.Operator;
using AutoTest.Specialists.Wave;
using AutoTest.Specialists.Flash;

namespace AutoTest.Application.Production;

/// <summary>
/// One inspection, one continuous disk-backed CAN capture. It starts before the
/// first station operation and ends after cleanup, not at TEST-case boundaries.
/// TX rows mean MCU USB acknowledgement, NOT observed wire transmission.
/// </summary>
public sealed class ProductionInspectionCapture : IAsyncDisposable
{
    private readonly ICanObservationSource _hardware;
    // Queue immutable frame envelopes, not already-serialized JSON. The
    // MCU receive observer must never wait for JSON allocation or disk I/O;
    // the existing single writer owns serialization and durable row output.
    private readonly Channel<object> _queue = Channel.CreateBounded<object>(
        new BoundedChannelOptions(32768)
        {
            SingleReader = true,
            SingleWriter = false,
            FullMode = BoundedChannelFullMode.Wait
        });
    // Immutable CAN payloads are retained as received. Formatted hex and
    // JSON are strictly writer-side work; neither the USB receive callback
    // nor the WPF dispatcher ever allocates the full text representation.
    private sealed record CapturedRx(DateTimeOffset TimeUtc,
        CanFrame Frame, long LostFrames);
    private sealed record CapturedTxAck(DateTimeOffset TimeUtc,
        CanFrame Frame);
    private readonly Task _writer;
    private readonly string _rawPath;
    private readonly string _archivePath;
    private readonly string _recordRoot;
    private readonly Guid _inspectionId;
    private readonly DateTimeOffset _startedUtc;
    private readonly long _initialIngressDropped;
    private readonly long _initialSubscriptionDropped;
    private readonly long _initialMalformedIndications;
    private readonly object _captureGate = new();
    private long _dropped;
    private long _sourceLostFrames;
    private long _received;
    private long _dutReceived;
    private long _transmitAcknowledged;
    private int _closed;
    private long _closedDropped;
    private long _closedMalformedIndications;
    // This task is installed exactly once at close and pins the last
    // successfully flushed JSONL bytes before packaging can begin.
    private Task<string>? _sealedCanSha256;

    public string ArchivePath => _archivePath;
    // Monitored by the existing operator execution: a disk writer failure
    // must request a controlled STOP immediately, not remain latent until
    // the final ZIP is assembled after physical actions finish.
    public Task WriterCompletion => _writer;
    // MCU bridge drop counts are cumulative over the USB session, not over
    // this inspection. Subtract the counter captured at physical START.
    public long Dropped
    {
        get
        {
            lock (_captureGate)
                return _closed != 0 ? _closedDropped : ReadLiveDropped();
        }
    }

    public long MalformedIndications
    {
        get
        {
            lock (_captureGate)
                return _closed != 0
                    ? _closedMalformedIndications : ReadMalformedIndications();
        }
    }

    private long ReadMalformedIndications() =>
        Math.Max(0, _hardware.CanMalformedIndications - _initialMalformedIndications);

    private long ReadLiveDropped() => _dropped +
        Math.Max(_sourceLostFrames,
            Math.Max(0, _hardware.CanIngressDropped - _initialIngressDropped) +
            Math.Max(0, _hardware.CanSubscriptionDropped -
                _initialSubscriptionDropped)) +
        ReadMalformedIndications();
    public long Received => Interlocked.Read(ref _received);
    // A KEY-board observation is not evidence that the ECU CAN bus
    // actually returned a frame. Formal release requires DUT CAN itself.
    public long DutReceived => Interlocked.Read(ref _dutReceived);

    public ProductionInspectionCapture(ICanObservationSource hardware,
        DateTimeOffset startedUtc, Guid inspectionId, string archiveRoot)
    {
        _hardware = hardware;
        _initialIngressDropped = hardware.CanIngressDropped;
        _initialSubscriptionDropped = hardware.CanSubscriptionDropped;
        _initialMalformedIndications = hardware.CanMalformedIndications;
        _inspectionId = inspectionId;
        _startedUtc = startedUtc;
        // This is the exact storage root pinned before clamp/IGN/FLASH. Case
        // evidence is not in the authored ECU project any more.
        _recordRoot = Path.GetFullPath(archiveRoot);
        var folder = ProductionInspectionArchive.FolderFor(startedUtc, _recordRoot);
        Directory.CreateDirectory(folder);
        var stem = inspectionId.ToString("N");
        _rawPath = Path.Combine(folder, stem + ".can.jsonl");
        _archivePath = Path.Combine(folder, stem + ".zip");
        if (File.Exists(_rawPath) || File.Exists(_archivePath))
            throw new IOException("本次检测档案 ID 已存在，不允许覆盖。");
        // Reserve the target before subscribing to live hardware events.
        using (new FileStream(_rawPath, FileMode.CreateNew,
            FileAccess.Write, FileShare.None)) { }
        _writer = WriteAsync();
        _hardware.FrameObserved += OnFrame;
        _hardware.FrameTransmitAcknowledged += OnTransmitAcknowledged;
    }

    private void Append(object row, bool isReceived = false, long lostFrames = 0,
        bool isTransmitAcknowledgement = false, bool isDutReceived = false)
    {
        // Exactly one capture-close boundary. A frame either enters the
        // continuous disk queue AND its counters, or belongs after Close.
        // A race between TryWrite and _received++ must not fabricate a
        // different manifest count from the actual archived JSONL rows.
        lock (_captureGate)
        {
            if (_closed != 0) return;
            if (!_queue.Writer.TryWrite(row))
            {
                _dropped++;
                return;
            }
            if (isReceived)
            {
                _received++;
                if (isDutReceived) _dutReceived++;
                if (lostFrames > 0) _sourceLostFrames += lostFrames;
            }
            if (isTransmitAcknowledgement) _transmitAcknowledged++;
        }
    }

    private void OnFrame(CanObservation observation)
    {
        // MCU/bridge LostFrames can repeat the ingress/subscription counters.
        // Dropped reconciles the observed delta with those source counters.
        var frame = observation.Frame;
        Append(new CapturedRx(observation.Time.Utc, frame,
            observation.LostFrames), isReceived: true,
            lostFrames: observation.LostFrames,
            isDutReceived: frame.Role == BusRole.DutCan);
    }

    private void OnTransmitAcknowledged(CanFrame frame)
    {
        Append(new CapturedTxAck(DateTimeOffset.UtcNow, frame),
            isTransmitAcknowledgement: true);
    }

    private async Task WriteAsync()
    {
        await using var stream = new FileStream(_rawPath, FileMode.Append,
            FileAccess.Write, FileShare.Read, 65536, FileOptions.Asynchronous);
        await using var writer = new StreamWriter(stream, new UTF8Encoding(false));
        // Never capture the WPF SynchronizationContext: an inspection
        // constructs this task on the operator dispatcher. All CAN JSON
        // serialization and buffered disk writes must resume on worker
        // threads, not freeze the inspection screen at bus frame rate.
        await foreach (var row in _queue.Reader.ReadAllAsync()
            .ConfigureAwait(false))
        {
            // Render the original immutable CAN observation here, on the
            // single disk writer. Preserve the exact JSONL field names and
            // semantic DLC-byte payload used by the archive verifier.
            var serialized = row switch
            {
                CapturedRx rx => JsonSerializer.Serialize(new
                {
                    rx.TimeUtc,
                    Kind = "CAN_RX_OBSERVED",
                    Bus = rx.Frame.Role.ToString(),
                    rx.Frame.Id,
                    rx.Frame.ExtendedId,
                    rx.Frame.Dlc,
                    Data = Convert.ToHexString(rx.Frame.Data.AsSpan()),
                    rx.LostFrames
                }),
                CapturedTxAck tx => JsonSerializer.Serialize(new
                {
                    tx.TimeUtc,
                    Kind = "CAN_TX_USB_ACK_NOT_BUS_PROOF",
                    Bus = tx.Frame.Role.ToString(),
                    tx.Frame.Id,
                    tx.Frame.ExtendedId,
                    tx.Frame.Dlc,
                    Data = Convert.ToHexString(tx.Frame.Data.AsSpan())
                }),
                _ => throw new InvalidDataException(
                    "生产 CAN 采集遇到未知的写盘帧类型。")
            };
            await writer.WriteLineAsync(serialized).ConfigureAwait(false);
        }
        await writer.FlushAsync().ConfigureAwait(false);
        stream.Flush(flushToDisk: true);
    }

    public async Task CloseAsync()
    {
        Task<string> seal;
        lock (_captureGate)
        {
            if (_closed == 0)
            {
                // Freeze source deltas at the same boundary as the queued
                // CAN rows. Later station traffic is not this inspection.
                _closedDropped = ReadLiveDropped();
                _closedMalformedIndications = ReadMalformedIndications();
                _closed = 1;
                _hardware.FrameObserved -= OnFrame;
                _hardware.FrameTransmitAcknowledged -= OnTransmitAcknowledged;
                _queue.Writer.TryComplete();
            }
            // Multiple close callers await the SAME proof. No other task can
            // silently adopt altered JSONL after the first close.
            seal = _sealedCanSha256 ??= SealCanCaptureAsync();
        }
        _ = await seal.ConfigureAwait(false);
    }

    /// <summary>
    /// Seal the actual capture and verify the evidence needed for a normal
    /// production result. An interrupted attempt may be archived without DUT
    /// traffic, but lost or malformed observations still remain explicit.
    /// </summary>
    public async Task CloseForProductionAsync(bool requireDutEvidence)
    {
        await CloseAsync().ConfigureAwait(false);
        if (Dropped > 0)
            throw new IOException("本台 CAN 证据不完整：" +
                (MalformedIndications > 0
                    ? "主控收到 " + MalformedIndications + " 条格式异常的 CAN 通知；"
                    : "") +
                "累计无效或丢失 " + Dropped +
                " 条接收证据；已保留原始记录，不允许放行。");
        if (requireDutEvidence && DutReceived == 0)
            throw new IOException(
                "本台连续 CAN 记录没有实际收到任何 ECU CAN 帧；" +
                "KEY CAN 或 USB 发送 ACK 不能替代 ECU 总线响应，" +
                "不允许提交正常生产结果。");
    }

    private async Task<string> SealCanCaptureAsync()
    {
        // The writer must finish its full durable flush before sealing.
        await _writer.ConfigureAwait(false);
        await using var input = new FileStream(_rawPath, FileMode.Open,
            FileAccess.Read, FileShare.Read, 65536,
            FileOptions.Asynchronous | FileOptions.SequentialScan);
        using var sha = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
        var buffer = new byte[65536];
        long rows = 0;
        long length = 0;
        byte last = 0;
        int read;
        while ((read = await input.ReadAsync(buffer.AsMemory()).ConfigureAwait(false)) != 0)
        {
            sha.AppendData(buffer, 0, read);
            for (var i = 0; i < read; i++)
                if (buffer[i] == (byte)'\n') rows++;
            length += read;
            last = buffer[read - 1];
        }
        var accepted = Interlocked.Read(ref _received) +
            Interlocked.Read(ref _transmitAcknowledged);
        if (rows != accepted || length > 0 && last != (byte)'\n')
            throw new IOException(
                "连续 CAN 原始记录与已接收/确认事件数不一致或末行不完整，禁止归档为正式检测。");
        return Convert.ToHexString(sha.GetHashAndReset());
    }

    /// <summary>
    /// Create a single independently inspectable ZIP after its JSON and HTML
    /// have been saved. Project standards come from the frozen ECU project;
    /// actual wave evidence and TEST records come from the pinned run output.
    /// Raw CAN remains on disk if packaging fails.
    /// </summary>
    /// <summary>
    /// Publish exactly one durable inspection terminal, after complete ZIP
    /// verification and a final cancellation boundary. This is file IO only;
    /// it does not acquire hardware permissions or alter station outputs.
    /// A failed or cancelled commit retains the original raw CAN capture.
    /// </summary>
    public async Task<string?> PackageAndCommitTerminalAsync(
        string terminalOutcome, string parentJson, string parentHtml,
        ProjectDefinition projectDefinition, string projectRoot, string manifestPath,
        string manifestSha256, IReadOnlyList<(Guid RunId, string ReportFile)> cases,
        IReadOnlyList<Guid> requiredAssetIds, string testFingerprint,
        string firmwareSha, string flashProfilePath, string flashProfileSha256,
        string waveEvidenceDirectory, CancellationToken ct = default)
    {
        if (string.IsNullOrWhiteSpace(terminalOutcome))
            throw new InvalidDataException("检测结果尚未确定，禁止提交正式归档。");
        ct.ThrowIfCancellationRequested();
        // A normal terminal must independently verify sealed ECU evidence,
        // even when a caller has already checked it during station closeout.
        if (terminalOutcome is "生产检测 PASS" or "生产检测 FAIL")
            await CloseForProductionAsync(requireDutEvidence: true)
                .ConfigureAwait(false);
        try
        {
            _ = await PackageAsync(parentJson, parentHtml,
                projectDefinition, projectRoot, manifestPath, manifestSha256,
                cases, requiredAssetIds, testFingerprint, firmwareSha,
                flashProfilePath, flashProfileSha256, waveEvidenceDirectory,
                ct).ConfigureAwait(false);
        }
        catch (Exception packageError) when (
            terminalOutcome is not ("生产检测 PASS" or "生产检测 FAIL") &&
            packageError is IOException or InvalidDataException or
                UnauthorizedAccessException or System.Text.Json.JsonException or
                ArgumentException or NotSupportedException)
        {
            // The station has already stopped and explicitly classified the
            // attempt as incomplete. If a project asset, flash profile or
            // archived case disappears during cleanup, do not lose even its
            // immutable parent receipt and HTML. The existing schema-1 marker
            // CERTIFIES AN INCOMPLETE ATTEMPT ONLY, never an ECU PASS/FAIL
            // and never a complete evidence ZIP. Preserve the raw CAN file.
            ct.ThrowIfCancellationRequested();
            ProductionInspectionArchive.CommitTerminal(_startedUtc,
                _inspectionId, terminalOutcome, _recordRoot,
                requireArchive: false, ct: ct);
            return "本台检测未完成；完整 ZIP 未能归档：" +
                packageError.Message +
                "。已保留父记录和原始 CAN；不可作为产品放行依据。";
        }
        // STOP raised while ZIP bytes were streaming cannot be converted to
        // PASS/FAIL by the later synchronous durable marker write.
        ct.ThrowIfCancellationRequested();
        ProductionInspectionArchive.CommitTerminal(_startedUtc,
            _inspectionId, terminalOutcome, _recordRoot,
            requireArchive: true, ct: ct);
        // Do not erase raw CAN evidence before the archive's terminal marker
        // has been durably created and independently verified.
        try
        {
            File.Delete(_rawPath);
            return null;
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException)
        {
            // The marker is already verified and immutable. A failed
            // post-commit deletion must never turn a certified PASS into an
            // incomplete parent receipt; retain raw CAN for later cleanup.
            return "归档已完成，但多余的原始 CAN 文件未能清理：" +
                error.Message;
        }
    }

    // Run summaries and case facts are structured evidence, not an unlimited
    // file import. Wave evidence uses the decoder's exact wire-size limit.
    private const int MaxStructuredReceiptBytes = 64 * 1024 * 1024;

    private static async Task<byte[]> ReadBoundedEvidenceAsync(
        string path, int maxBytes, CancellationToken ct)
    {
        await using var source = new FileStream(path, FileMode.Open,
            FileAccess.Read, FileShare.Read, 65536,
            FileOptions.Asynchronous | FileOptions.SequentialScan);
        if (source.Length is < 1 || source.Length > maxBytes)
            throw new InvalidDataException(
                "归档证据为空或超过该证据格式的大小上限：" + Path.GetFileName(path));
        using var bytes = new MemoryStream((int)source.Length);
        var chunk = new byte[65536];
        int read;
        while ((read = await source.ReadAsync(chunk, ct)) != 0)
        {
            if (bytes.Length + read > maxBytes)
                throw new InvalidDataException(
                    "归档期间证据文件超过大小上限：" + Path.GetFileName(path));
            await bytes.WriteAsync(chunk.AsMemory(0, read), ct);
        }
        return bytes.ToArray();
    }

    private async Task<string> PackageAsync(string parentJson, string parentHtml,
        ProjectDefinition projectDefinition, string projectRoot, string manifestPath,
        string manifestSha256, IReadOnlyList<(Guid RunId, string ReportFile)> cases,
        IReadOnlyList<Guid> requiredAssetIds, string testFingerprint, string firmwareSha, string flashProfilePath,
        string flashProfileSha256, string waveEvidenceDirectory,
        CancellationToken ct)
    {
        await CloseAsync();
        var sealedCanSha256 = await (_sealedCanSha256 ??
            throw new IOException("连续 CAN 日志没有完成关闭校验。"));
        var temp = _archivePath + "." + Guid.NewGuid().ToString("N") + ".tmp";
        var sourceRoot = Path.GetFullPath(projectRoot);
        var rootPrefix = Path.TrimEndingDirectorySeparator(sourceRoot) +
            Path.DirectorySeparatorChar;
        var fullManifestPath = Path.GetFullPath(manifestPath);
        var fullFlashProfilePath = Path.GetFullPath(flashProfilePath);
        var waveFolder = Path.GetFullPath(waveEvidenceDirectory);
        if (!fullManifestPath.StartsWith(rootPrefix, StringComparison.OrdinalIgnoreCase) ||
            !fullFlashProfilePath.StartsWith(rootPrefix, StringComparison.OrdinalIgnoreCase))
            throw new IOException("工程快照输入必须位于本次冻结的 ECU 工程目录内。");
        if (!string.Equals(waveFolder,
                InspectionOutputStorage.WaveEvidenceDirectory(_recordRoot),
                StringComparison.OrdinalIgnoreCase))
            throw new IOException("波形原始证据不属于本次检测的固定存储目录。");
        var files = new List<object>();
        // Preserve the original authored manifest, but certify only the
        // SHA-pinned subset required by this exact physical TEST.
        var usedProjectResources = projectDefinition.Assets
            .Where(asset => requiredAssetIds.Contains(asset.Id.Value))
            .OrderBy(asset => asset.Id.Value)
            .Select(asset => new
            {
                AssetId = asset.Id.Value,
                asset.Kind, asset.RelativePath, asset.Sha256
            }).ToArray();
        try
        {
            await using (var output = new FileStream(temp, FileMode.CreateNew,
                FileAccess.Write, FileShare.None, 65536,
                FileOptions.Asynchronous | FileOptions.WriteThrough))
            {
                using (var zip = new ZipArchive(output, ZipArchiveMode.Create, leaveOpen: true))
                {
                    async Task AddAsync(string source, string entryName,
                        string? expectedSha = null, long? maximumBytes = null)
                    {
                        if (!File.Exists(source))
                            throw new FileNotFoundException("检测证据不存在：" + entryName, source);
                        await using var input = File.OpenRead(source);
                        if (maximumBytes is { } initialMaximum &&
                            (input.Length < 1 || input.Length > initialMaximum))
                            throw new InvalidDataException(
                                "检测归档来源大小异常：" + entryName);
                        var entry = zip.CreateEntry(entryName.Replace('\\', '/'),
                            CompressionLevel.Optimal);
                        await using var target = entry.Open();
                        using var sha = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
                        var buffer = new byte[65536];
                        int read;
                        long size = 0;
                        while ((read = await input.ReadAsync(buffer, ct)) != 0)
                        {
                            if (maximumBytes is { } limit && size + read > limit)
                                throw new InvalidDataException(
                                    "归档期间来源文件超过大小上限：" + entryName);
                            await target.WriteAsync(buffer.AsMemory(0, read), ct);
                            sha.AppendData(buffer, 0, read);
                            size += read;
                        }
                        var hash = Convert.ToHexString(sha.GetHashAndReset());
                        if (expectedSha is not null &&
                            !string.Equals(hash, expectedSha, StringComparison.OrdinalIgnoreCase))
                            throw new IOException("工程快照资源 SHA256 不一致：" + entryName);
                        files.Add(new { Name = entryName, Bytes = size, Sha256 = hash });
                    }

                    // Use the runtime session's immutable pins as the
                    // authoritative list. It includes standards selected by
                    // TEST even if a failed judgement produced no comparison
                    // payload. The authored catalog may contain other drafts.
                    var pinnedReferences = new Dictionary<string, ReferenceRef>(
                        StringComparer.Ordinal);
                    await AddAsync(parentJson, "inspection.json",
                        maximumBytes: 8_000_000);
                    await AddAsync(parentHtml, "report.html",
                        maximumBytes: MaxStructuredReceiptBytes);
                    // The physical run sealed the actual JSONL on Close.
                    // ZIP streaming must reproduce EXACTLY that file, not
                    // any content written after the station was closed.
                    await AddAsync(_rawPath, "can/inspection.jsonl",
                        expectedSha: sealedCanSha256);
                    // The full session owns cross-case CAN and periodic
                    // sender transitions. Preserve it beside the child TEST
                    // facts whenever any real case was executed. A run stopped
                    // before TEST legitimately has no session to archive.
                    if (cases.Count > 0)
                    {
                        var projectRun = Path.Combine(_recordRoot, "test-records",
                            "project-runs", _inspectionId.ToString("N"));
                        var summaryPath = projectRun + ".json";
                        var sessionBytes = await ReadBoundedEvidenceAsync(
                            summaryPath, MaxStructuredReceiptBytes, ct);
                        var sessionSha = Convert.ToHexString(SHA256.HashData(sessionBytes));
                        using (var sessionFile = JsonDocument.Parse(sessionBytes))
                        {
                            var session = sessionFile.RootElement;
                            if (session.GetProperty("ProjectRunId").GetGuid() != _inspectionId ||
                                session.GetProperty("CompletedCases").GetInt32() != cases.Count ||
                                session.GetProperty("DutSerial").GetString() is not { Length: > 0 })
                                throw new InvalidDataException(
                                    "连续 TEST 会话汇总与本台检测记录不一致.");
                            var pinned = session.GetProperty("WaveReferences");
                            if (pinned.ValueKind != JsonValueKind.Array)
                                throw new InvalidDataException(
                                    "连续 TEST 缺少波形标准冻结清单。");
                            foreach (var item in pinned.EnumerateArray())
                            {
                                var assetId = item.GetProperty("AssetId").GetGuid();
                                var revision = item.GetProperty("Revision").GetInt32();
                                var sha = item.GetProperty("Sha256").GetString();
                                if (assetId == Guid.Empty || revision < 1 ||
                                    sha is not { Length: 64 } || !sha.All(Uri.IsHexDigit))
                                    throw new InvalidDataException(
                                        "连续 TEST 波形标准指纹无效。");
                                var name = "snapshot/wave-standards/assets/" +
                                    assetId.ToString("N") + "-r" + revision + ".wfm.json";
                                var reference = new ReferenceRef(new AssetRef(
                                    AssetId.Create(assetId), AssetRevision.Create(revision),
                                    RevisionFingerprint.FromSha256(sha)));
                                if (!pinnedReferences.TryAdd(name, reference))
                                    throw new InvalidDataException(
                                        "连续 TEST 波形标准清单存在重复项。");
                            }
                        }
                        await AddAsync(summaryPath, "project-run/summary.json",
                            sessionSha, MaxStructuredReceiptBytes);
                        await AddAsync(projectRun + ".timeline.json",
                            "project-run/can-timeline.json",
                            maximumBytes: MaxStructuredReceiptBytes);
                    }
                    await AddAsync(fullManifestPath, "snapshot/project.autotest",
                        manifestSha256,
                        ProjectPathPolicy.MaximumResourceBytes("manifest"));

                    // The project manifest may contain old, intentionally
                    // inactive TEST drafts. Requiring every historical asset
                    // here would reject a completed ECU after physical
                    // FLASH even when preflight correctly excluded that draft.
                    // Use the exact resource IDs resolved before station IO.
                    var requiredIds = requiredAssetIds.ToHashSet();
                    if (requiredIds.Count != requiredAssetIds.Count ||
                        cases.Count > 0 && requiredIds.Count == 0)
                        throw new InvalidDataException(
                            "已执行 TEST 的冻结资源清单为空或存在重复身份。");
                    // Preflight may fail before any TEST resource closure was
                    // resolved. A zero-case incomplete attempt still needs
                    // its raw station/CAN history, not a fabricated TEST
                    // resource or a second archive failure.
                    foreach (var asset in projectDefinition.Assets.Where(asset =>
                                 requiredIds.Remove(asset.Id.Value)))
                    {
                        var relative = asset.RelativePath.Replace('\\', '/');
                        var full = ProjectPathPolicy.Normalize(
                            sourceRoot, asset.RelativePath);
                        await AddAsync(full, "snapshot/assets/" + relative, asset.Sha256,
                            ProjectPathPolicy.MaximumResourceBytes(asset.Kind));
                    }
                    if (requiredIds.Count != 0)
                        throw new InvalidDataException(
                            "本次运行必需工程资源在归档时已不存在：" +
                            string.Join(", ", requiredIds));

                    // Freeze the exact programming profile and reference
                    // waveform catalog, rather than relying on future edits.
                    var profile = await NativeFlashProfileStore.LoadAsync(
                        sourceRoot, ct) ?? throw new InvalidDataException(
                            "检测归档缺少本次已冻结的烧录配置。");
                    if (!string.Equals(profile.FullPath, fullFlashProfilePath,
                            StringComparison.OrdinalIgnoreCase) ||
                        !string.Equals(profile.ProfileSha256, flashProfileSha256,
                            StringComparison.OrdinalIgnoreCase))
                        throw new InvalidDataException(
                            "烧录 Profile 在检测期间发生变化，不能归档为本次冻结的配置。");
                    await AddAsync(fullFlashProfilePath, "snapshot/flash-profile.json",
                        flashProfileSha256,
                        ProjectPathPolicy.MaximumResourceBytes("flash-settings"));
                    // Archive the exact firmware file loaded by the real
                    // flash profile, not just its name or a claimed job hash.
                    // The independent Seed/Key safety file is deliberately
                    // NOT included in this inspection archive.
                    var firmwarePath = NativeFlashProfileStore.InsideRoot(
                        sourceRoot, profile.Profile.FirmwareRelativePath!);
                    await AddAsync(firmwarePath,
                        "snapshot/firmware/" + Path.GetFileName(firmwarePath),
                        profile.Profile.FirmwareSha256,
                        ProjectPathPolicy.MaximumResourceBytes("firmware"));
                    var references = ProjectWavePaths.References(sourceRoot);
                    // The mutable catalog may also hold years of retired
                    // standards. Only the immutable standards that actual
                    // WAVE facts in this TEST used belong to its evidence ZIP.
                    var waveIds = new Dictionary<Guid, Guid>();
                    for (var index = 0; index < cases.Count; index++)
                    {
                        var item = cases[index];
                        var name = "cases/" + (index + 1).ToString("D2");
                        var report = Path.GetFullPath(item.ReportFile);
                        // The selected REPORT must not escape via a nested
                        // junction/symlink inside the record root. The same
                        // path policy already protects authored project files.
                        var safeReport = ProjectPathPolicy.Normalize(_recordRoot,
                            Path.GetRelativePath(_recordRoot, report));
                        await AddAsync(safeReport, name + "-report.html",
                            maximumBytes: MaxStructuredReceiptBytes);
                        var raw = Path.Combine(_recordRoot, "test-records",
                            item.RunId.ToString("N") + ".json");
                        // Read only this case's immutable step evidence refs.
                        // Never scan or accidentally import a different DUT's
                        // captured waveforms from the shared project folder.
                        var caseBytes = await ReadBoundedEvidenceAsync(
                            raw, MaxStructuredReceiptBytes, ct);
                        var caseSha = Convert.ToHexString(SHA256.HashData(caseBytes));
                        using var caseFacts = JsonDocument.Parse(caseBytes);
                        if (!caseFacts.RootElement.TryGetProperty("Facts", out var facts) ||
                            facts.ValueKind != JsonValueKind.Array)
                            throw new InvalidDataException("用例缺少真实步骤事实：" + name);
                        foreach (var fact in facts.EnumerateArray())
                        {
                            if (fact.ValueKind != JsonValueKind.Object ||
                                !fact.TryGetProperty("Type", out var kind) ||
                                kind.GetString() is not ("WaveStop" or "WaveAnalyze" or "WaveCompare" or "WaveCheck") ||
                                !fact.TryGetProperty("Evidence", out var value) ||
                                value.ValueKind != JsonValueKind.String)
                                continue;
                            foreach (var token in (value.GetString() ?? "").Split(',',
                                         StringSplitOptions.TrimEntries |
                                         StringSplitOptions.RemoveEmptyEntries))
                            {
                                if (!Guid.TryParse(token, out var evidenceId) ||
                                    evidenceId == Guid.Empty)
                                    throw new InvalidDataException(
                                        "用例波形证据包含非法引用：" + name);
                                if (!waveIds.TryAdd(evidenceId, item.RunId) &&
                                    waveIds[evidenceId] != item.RunId)
                                    throw new InvalidDataException(
                                        "多个用例不能共同声明同一波形证据：" + name);
                            }
                        }
                        // The ZIP entry must be byte-for-byte the same source
                        // that supplied inspected Facts, even if an external
                        // process edits the file while archiving this DUT.
                        await AddAsync(raw, name + "-steps-and-can.json",
                            caseSha, MaxStructuredReceiptBytes);
                    }

                    // Verified capture/comparison pairs from this run only.
                    foreach (var (waveId, owningCaseRunId) in waveIds)
                    {
                        var name = waveId.ToString("N") + ".wave.json";
                        var wavePath = Path.Combine(waveFolder, name);
                        var bytes = await ReadBoundedEvidenceAsync(
                            wavePath, WaveEvidenceCodec.MaxEvidenceBytes, ct);
                        var verified = WaveEvidenceCodec.Read(bytes);
                        if (!WaveEvidenceCodec.Verify(verified) ||
                            verified.Id.Value != waveId ||
                            verified.Run is not { } waveRun ||
                            waveRun.Value != owningCaseRunId)
                            throw new IOException("本次波形证据无效：" + name);
                        if (verified.ReferenceAsset is { } reference)
                        {
                            var filename = reference.Asset.Id.Value.ToString("N") +
                                "-r" + reference.Asset.Revision.Value + ".wfm.json";
                            var archiveName = "snapshot/wave-standards/assets/" + filename;
                            if (pinnedReferences.TryGetValue(archiveName, out var prior) &&
                                !string.Equals(prior.Asset.Fingerprint.Sha256,
                                    reference.Asset.Fingerprint.Sha256,
                                    StringComparison.OrdinalIgnoreCase))
                                throw new InvalidDataException(
                                    "同一波形标准版本存在相互冲突的来源指纹：" + filename);
                            if (!pinnedReferences.TryGetValue(archiveName, out var frozen) ||
                                frozen != reference)
                                throw new InvalidDataException(
                                    "实际波形证据使用的参考标准不属于本次冻结的 TEST：" +
                                    filename);
                        }
                        var sidecar = wavePath + ".sha256";
                        var sidecarBytes = await ReadBoundedEvidenceAsync(
                            sidecar, 256, ct);
                        var expectedSha = Encoding.UTF8.GetString(sidecarBytes).Trim();
                        if (expectedSha.Length != 64 || !expectedSha.All(Uri.IsHexDigit))
                            throw new InvalidDataException(
                                "波形证据校验指纹无效：" + name);
                        await AddAsync(wavePath, "waves/" + name,
                            expectedSha, WaveEvidenceCodec.MaxEvidenceBytes);
                        await AddAsync(sidecar, "waves/" + name + ".sha256",
                            Convert.ToHexString(SHA256.HashData(sidecarBytes)), 256);
                    }

                    var referenceStore = new WaveReferenceRepository(
                        Path.Combine(references, "assets"));
                    foreach (var (archiveName, reference) in pinnedReferences)
                    {
                        // LoadReference checks source file, sidecar SHA,
                        // immutable asset identity and reference waveform.
                        _ = referenceStore.LoadReference(reference);
                        var filename = Path.GetFileName(archiveName);
                        var full = ProjectPathPolicy.Normalize(sourceRoot,
                            Path.GetRelativePath(sourceRoot,
                                Path.Combine(references, "assets", filename)));
                        await AddAsync(full, archiveName,
                            reference.Asset.Fingerprint.Sha256,
                            ProjectPathPolicy.MaximumResourceBytes("wave"));
                        await AddAsync(full + ".sha256", archiveName + ".sha256",
                            maximumBytes: 256);
                    }

                    var manifest = zip.CreateEntry("archive-manifest.json",
                        CompressionLevel.Optimal);
                    await using var destination = manifest.Open();
                    await JsonSerializer.SerializeAsync(destination, new
                    {
                        Schema = "AutoTest.ProductionInspectionArchive/2",
                        InspectionId = _inspectionId,
                        DutProject = projectDefinition.Name,
                        TestFingerprint = testFingerprint,
                        ProjectManifestSha256 = manifestSha256,
                        ProjectResources = usedProjectResources,
                        FirmwareSha256 = firmwareSha,
                        CanReceived = Received,
                        CanTxUsbAcknowledged = Interlocked.Read(ref _transmitAcknowledged),
                        DroppedEvents = Dropped,
                        CanMalformedIndications = MalformedIndications,
                        TimestampNote = "Host arrival timestamps; TX USB ACK is not bus TX proof",
                        CaptureScope = "MCU observed ECU/KEY CAN frames excluding security-sensitive FLASH frames suppressed by the hardware monitor",
                        Files = files
                    }, cancellationToken: ct);
                }
                output.Flush(flushToDisk: true);
            }
            if (File.Exists(_archivePath))
                throw new IOException("检测档案已存在，不允许覆盖。");
            File.Move(temp, _archivePath);
            // The raw CAN file remains until the complete terminal marker
            // has been committed; an uncommitted ZIP is only draft evidence.
            return _archivePath;
        }
        finally
        {
            if (File.Exists(temp)) File.Delete(temp);
        }
    }

    public async ValueTask DisposeAsync()
    {
        await CloseAsync();
    }
}

/// <summary>Result of publishing one production receipt and its evidence.</summary>
public sealed record ProductionPublicationResult(string HtmlReport, string? CleanupWarning);

/// <summary>
/// Publish the parent JSON, HTML and certified archive in order. The caller
/// supplies an immutable receipt snapshot. No UI or hardware work occurs here.
/// </summary>
public static class ProductionReceiptPublication
{
    public static async Task<ProductionPublicationResult> PublishAsync(
        ProductionInspectionCapture? capture, string root,
        RealOperatorRunReceipt pendingReceipt, string outcome,
        OpenProjectContext project, FrozenProductionPreparation frozen,
        IReadOnlyList<(Guid RunId, string ReportFile)> cases,
        IReadOnlyList<Guid> requiredAssetIds, Action onParentSaved,
        CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(pendingReceipt);
        ArgumentNullException.ThrowIfNull(project);
        ArgumentNullException.ThrowIfNull(frozen);
        ArgumentNullException.ThrowIfNull(onParentSaved);
        if (pendingReceipt.Mode != "PRODUCTION")
            throw new InvalidDataException("生产归档只能使用正式检测记录。");

        // Persist a non-terminal snapshot first. A crash or HTML failure
        // must never leave a certified PASS/FAIL without its complete evidence.
        OperatorReceiptWriter.SaveJson(root, pendingReceipt);
        onParentSaved();
        var finalReceipt = pendingReceipt with { Outcome = outcome };
        var html = OperatorReceiptWriter.SaveHtml(root, finalReceipt);
        OperatorReceiptWriter.SaveJson(root, finalReceipt);
        if (capture is null)
            throw new IOException("本台检测缺少完整归档采集器。");

        // STOP vetoes a normal terminal while an already interrupted attempt
        // can still publish its explicitly incomplete evidence.
        var archiveToken = outcome is "生产检测 PASS" or "生产检测 FAIL"
            ? ct : CancellationToken.None;
        var warning = await capture.PackageAndCommitTerminalAsync(
            outcome,
            Path.Combine(ProductionInspectionArchive.FolderFor(
                    pendingReceipt.StartedUtc, root),
                pendingReceipt.VerificationId.ToString("N") + ".json"),
            html, project.Definition, project.RootDirectory,
            project.ManifestPath, project.ManifestSha256, cases, requiredAssetIds,
            frozen.PreparationFingerprint, frozen.FirmwareSha256,
            NativeFlashProfileStore.FullProfilePath(project.RootDirectory),
            frozen.NativeProfileSha256,
            InspectionOutputStorage.WaveEvidenceDirectory(root),
            archiveToken).ConfigureAwait(false);
        return new(html, warning);
    }
}
