using System.IO;
using System.IO.Compression;
using System.Security.Cryptography;
using System.Text.Json;
namespace AutoTest.Records.Operator;

/// <summary>
/// A station-owned parent Inspection is ONE physical attempt, not a TEST case.
/// A terminal PASS/FAIL is never published merely because a report or JSON was
/// written. The final marker is committed LAST and binds BOTH verified bytes.
/// Missing markers (including power loss between writes) are not successful runs.
/// </summary>
public static class ProductionInspectionArchive
{
    public static string Root => InspectionRecordPaths.Root;

    public static string FolderFor(DateTimeOffset startedUtc, string? root = null) =>
        InspectionRecordPaths.FolderFor(startedUtc, root);

    private sealed record TerminalCommit(int SchemaVersion, Guid VerificationId,
        string Outcome, string ReceiptSha256, string HtmlSha256,
        string? ArchiveSha256 = null);

    public sealed record DaySummary(int Passed, int Failed, int Incomplete,
        int Active, int Corrupt)
    {
        public int Finished => Passed + Failed + Incomplete;
        public int DistinctDutCount { get; init; }
        public string Display => "今日不同 ECU " + DistinctDutCount + " 台 · 检测 " +
            Finished + " 次 · PASS " + Passed + " · FAIL " + Failed +
            (Incomplete == 0 ? "" : " · 未完成 " + Incomplete) +
            (Active == 0 ? "" : " · 检测中 " + Active) +
            (Corrupt == 0 ? "" : " · 记录异常 " + Corrupt);
    }

    private static string MarkerPath(string folder, Guid id) =>
        Path.Combine(folder, id.ToString("N") + ".committed.json");
    private static string ArchivePath(string folder, Guid id) =>
        Path.Combine(folder, id.ToString("N") + ".zip");
    private static string FileSha(string path)
    {
        using var stream = File.OpenRead(path);
        return Convert.ToHexString(SHA256.HashData(stream));
    }

    private static string Sha(byte[] bytes) =>
        Convert.ToHexString(SHA256.HashData(bytes));

    // The same bounded parent bytes are used for terminal publishing, daily
    // counts and history. FileInfo.Length followed by File.ReadAllBytes has
    // a replacement/growth race; never allocate arbitrarily on an active
    // station or treat a changing receipt as certified.
    private static byte[] ReadBoundedFile(
        string path, int minimumBytes, int maximumBytes)
    {
        using var input = new FileStream(path, FileMode.Open,
            FileAccess.Read, FileShare.Read, 65536,
            FileOptions.SequentialScan);
        if (input.Length < minimumBytes || input.Length > maximumBytes)
            throw new InvalidDataException(
                "检测记录为空或超过允许大小：" + Path.GetFileName(path));
        using var output = new MemoryStream((int)input.Length);
        var buffer = new byte[65536];
        int count;
        while ((count = input.Read(buffer, 0, buffer.Length)) > 0)
        {
            if (output.Length + count > maximumBytes)
                throw new InvalidDataException(
                    "检测记录读取期间大小已变化：" + Path.GetFileName(path));
            output.Write(buffer, 0, count);
        }
        if (output.Length < minimumBytes)
            throw new InvalidDataException(
                "检测记录读取期间内容截断：" + Path.GetFileName(path));
        return output.ToArray();
    }

    // An otherwise valid ZIP can contain enormous decompressed JSON or
    // checksum sidecars. Bound its advertised entry lengths before loading
    // documents or StreamReader buffers into workstation memory.
    private const long MaxStructuredArchiveEntryBytes = 64L * 1024 * 1024;

    // A ZIP entry's advertised Length comes from untrusted metadata.
    // Enforce the limit AGAIN while decompressing so a truncated or
    // inconsistent archive cannot allocate an unbounded JSON document.
    private static byte[] ReadArchiveEntryBounded(
        ZipArchiveEntry entry, long maximumBytes)
    {
        if (entry.Length is < 1 || entry.Length > maximumBytes)
            throw new InvalidDataException(
                "归档证据文件为空或超出大小上限：" + entry.FullName);
        using var source = entry.Open();
        using var output = new MemoryStream((int)entry.Length);
        var buffer = new byte[65536];
        int read;
        while ((read = source.Read(buffer, 0, buffer.Length)) != 0)
        {
            if (output.Length + read > maximumBytes)
                throw new InvalidDataException(
                    "归档证据解压期间超过大小上限：" + entry.FullName);
            output.Write(buffer, 0, read);
        }
        if (output.Length != entry.Length)
            throw new InvalidDataException(
                "归档证据实际长度与 ZIP 声明不一致：" + entry.FullName);
        return output.ToArray();
    }

    private static JsonDocument ReadArchiveJson(ZipArchiveEntry entry, int maxDepth)
    {
        var bytes = ReadArchiveEntryBounded(
            entry, MaxStructuredArchiveEntryBytes);
        return JsonDocument.Parse(bytes,
            new JsonDocumentOptions { MaxDepth = maxDepth });
    }

    private static string ReadArchiveShaSidecar(ZipArchiveEntry entry)
    {
        if (entry.Length is < 64 or > 256)
            throw new InvalidDataException(
                "归档 SHA256 旁证大小无效：" + entry.FullName);
        var digest = System.Text.Encoding.UTF8.GetString(
            ReadArchiveEntryBounded(entry, 256)).Trim();
        if (digest.Length != 64 || !digest.All(Uri.IsHexDigit))
            throw new InvalidDataException(
                "归档 SHA256 旁证格式无效：" + entry.FullName);
        return digest;
    }

    // Hash physical ZIP contents without materializing CAN or firmware.
    // The manifest's length is a claim; enforce it while decompressing and
    // reject truncated streams before a terminal marker is allowed.
    private static string HashArchiveEntryExact(
        ZipArchiveEntry entry, long expectedBytes)
    {
        if (expectedBytes < 0 || entry.Length != expectedBytes)
            throw new InvalidDataException(
                "归档证据声明长度不一致：" + entry.FullName);
        using var stream = entry.Open();
        using var hasher = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
        var buffer = new byte[65536];
        long total = 0;
        int size;
        while ((size = stream.Read(buffer, 0, buffer.Length)) != 0)
        {
            if (total > expectedBytes - size)
                throw new InvalidDataException(
                    "归档证据解压数据超过声明长度：" + entry.FullName);
            hasher.AppendData(buffer, 0, size);
            total += size;
        }
        if (total != expectedBytes)
            throw new InvalidDataException(
                "归档证据实际长度不足：" + entry.FullName);
        return Convert.ToHexString(hasher.GetHashAndReset());
    }

    // Inspect the actual ZIP manifest and content before certifying a DUT.
    // A correctly named ZIP alone is not proof of complete CAN/test evidence.
    private static void ValidateArchive(Stream input, Guid runId,
        byte[] parentJson, string parentHtmlSha256)
    {
        using var zip = new ZipArchive(input, ZipArchiveMode.Read, leaveOpen: true);
        var entries = new Dictionary<string, ZipArchiveEntry>(StringComparer.Ordinal);
        foreach (var entry in zip.Entries)
            if (!entries.TryAdd(entry.FullName, entry))
                throw new InvalidDataException("检测档案含重复文件：" + entry.FullName);

        if (!entries.TryGetValue("archive-manifest.json", out var manifest))
            throw new InvalidDataException("检测档案缺少证据清单。");
        using var document = ReadArchiveJson(manifest, 24);
        var root = document.RootElement;
        if (root.GetProperty("Schema").GetString() !=
                "AutoTest.ProductionInspectionArchive/2" ||
            root.GetProperty("InspectionId").GetGuid() != runId)
            throw new InvalidDataException("检测档案编号或格式与本次检测不一致。");
        // The live capture is bounded. A fully hashed archive can still be
        // incomplete when its subscriber dropped frames or saw no ECU traffic.
        // Formal PASS and functional FAIL require real continuous bus evidence.
        using var parentReceipt = JsonDocument.Parse(parentJson);
        var formalOutcome = parentReceipt.RootElement.GetProperty("Outcome").GetString()
            is "生产检测 PASS" or "生产检测 FAIL";
        if (formalOutcome &&
            (!root.TryGetProperty("CanReceived", out var received) ||
             received.GetInt64() <= 0 ||
             !root.TryGetProperty("DroppedEvents", out var dropped) ||
             dropped.GetInt64() != 0))
            throw new InvalidDataException(
                "正式检测的连续 CAN 采集为空或存在丢帧，禁止提交。");
        // The capture's malformed 0x41 notifications are part of its
        // incomplete receive evidence, although they never appear as valid
        // CAN_RX JSONL rows. Preserve the breakdown without changing the
        // immutable schema of older verified archives.
        if (root.TryGetProperty("CanMalformedIndications", out var malformedNode))
        {
            if (malformedNode.ValueKind != JsonValueKind.Number ||
                !malformedNode.TryGetInt64(out var malformed) || malformed < 0 ||
                !root.TryGetProperty("DroppedEvents", out var lossNode) ||
                !lossNode.TryGetInt64(out var lost) || lost < malformed)
                throw new InvalidDataException(
                    "检测归档的 CAN 格式异常数与不完整证据总数矛盾。");
        }
        var listed = root.GetProperty("Files");
        if (listed.ValueKind != JsonValueKind.Array)
            throw new InvalidDataException("检测档案证据清单无效。");
        var checkedFiles = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach (var file in listed.EnumerateArray())
        {
            var name = file.GetProperty("Name").GetString();
            var bytes = file.GetProperty("Bytes").GetInt64();
            var sha = file.GetProperty("Sha256").GetString();
            if (string.IsNullOrWhiteSpace(name) ||
                name == "archive-manifest.json" || bytes < 0 ||
                string.IsNullOrWhiteSpace(sha) ||
                !entries.TryGetValue(name, out var entry) ||
                checkedFiles.ContainsKey(name) || entry.Length != bytes)
                throw new InvalidDataException("检测档案证据项缺失或重复：" + name);
            var actualSha = HashArchiveEntryExact(entry, bytes);
            if (!string.Equals(actualSha, sha, StringComparison.OrdinalIgnoreCase))
                throw new InvalidDataException("检测档案证据校验失败：" + name);
            checkedFiles.Add(name, actualSha);
        }
        if (checkedFiles.Count != entries.Count - 1 ||
            !checkedFiles.TryGetValue("inspection.json", out var receiptSha) ||
            !string.Equals(receiptSha, Sha(parentJson), StringComparison.Ordinal) ||
            !checkedFiles.TryGetValue("report.html", out var reportSha) ||
            !string.Equals(reportSha, parentHtmlSha256, StringComparison.OrdinalIgnoreCase) ||
            !checkedFiles.ContainsKey("can/inspection.jsonl") ||
            !checkedFiles.ContainsKey("snapshot/project.autotest") ||
            !checkedFiles.ContainsKey("snapshot/flash-profile.json") ||
            !checkedFiles.Keys.Any(name =>
                name.StartsWith("snapshot/firmware/", StringComparison.Ordinal) &&
                name.Length > "snapshot/firmware/".Length))
            throw new InvalidDataException("检测档案缺少完整记录、CAN 或工程快照。");

        ValidateProjectResourceClosure(entries, checkedFiles, root, formalOutcome);
        ValidateFirmwareSnapshot(entries, checkedFiles, root);
        ValidateCanTrace(entries, root, formalOutcome);

        // The parent may list several CASE RunIds. A ZIP that contains only
        // a CAN stream and a project snapshot is not complete case evidence.
        // Verify every child document belongs to the exact parent invocation.
        using var receipt = JsonDocument.Parse(parentJson);
        var parent = receipt.RootElement;
        if (!parent.TryGetProperty("Cases", out var cases) ||
            cases.ValueKind != JsonValueKind.Array)
            throw new InvalidDataException("正式检测记录缺少用例列表。");
        var caseRuns = new HashSet<Guid>();
        var referencedWaves = new Dictionary<Guid, Guid>();
        var completedPass = false;
        var functionalFail = false;
        var inconclusiveCase = false;
        var sequence = 0;
        foreach (var child in cases.EnumerateArray())
        {
            sequence++;
            if (child.ValueKind != JsonValueKind.Object ||
                !child.TryGetProperty("RunId", out var run) ||
                !run.TryGetGuid(out var caseRunId) || caseRunId == Guid.Empty ||
                !caseRuns.Add(caseRunId) ||
                !child.TryGetProperty("Verdict", out var verdictNode) ||
                verdictNode.ValueKind != JsonValueKind.String)
                throw new InvalidDataException("检测用例身份或判定信息无效。");
            var verdict = verdictNode.GetString();
            completedPass |= verdict == "Passed";
            functionalFail |= verdict == "Failed";
            inconclusiveCase |= verdict is not
                ("Passed" or "Failed" or "CompletedNoAssertion");
            var prefix = "cases/" + sequence.ToString("D2");
            if (!checkedFiles.ContainsKey(prefix + "-report.html") ||
                !entries.TryGetValue(prefix + "-steps-and-can.json", out var rawCase) ||
                !checkedFiles.ContainsKey(prefix + "-steps-and-can.json"))
                throw new InvalidDataException("本次检测缺少用例原始记录：" + prefix);
            using var caseDocument = ReadArchiveJson(rawCase, 48);
            var caseRoot = caseDocument.RootElement;
            if (!caseRoot.TryGetProperty("RunId", out var storedRun) ||
                !storedRun.TryGetGuid(out var storedRunId) ||
                storedRunId != caseRunId ||
                !caseRoot.TryGetProperty("Verdict", out var executionVerdict) ||
                executionVerdict.ValueKind != JsonValueKind.String ||
                // Evidence may downgrade the raw verdict for an interrupted
                // attempt; every formally certified case must match it.
                ((formalOutcome || verdict == "Passed") &&
                    executionVerdict.GetString() != verdict) ||
                !caseRoot.TryGetProperty("Facts", out var actualFacts) ||
                actualFacts.ValueKind != JsonValueKind.Array)
                throw new InvalidDataException("用例原始事实与父检测身份不一致：" + prefix);
            // A signed list of filenames is not itself evidence that the
            // executor actually ran any physical TEST step.
            if (formalOutcome && actualFacts.GetArrayLength() == 0)
                throw new InvalidDataException("正式检测用例缺少实际步骤记录：" + prefix);
            // The evidence schema uses numeric TestPhase (Test=1) and
            // RealStepStatus (ConditionFalse=2). A formal functional FAIL
            // requires an actual failed TEST assertion, not a false branch.
            if (formalOutcome)
            {
                var assertionMismatch = actualFacts.EnumerateArray().Any(fact =>
                    fact.TryGetProperty("Type", out var type) &&
                    type.ValueKind == JsonValueKind.String &&
                    type.GetString() is ("AssertSignal" or "WaitUntil" or
                        "Expect" or "WaveCheck" or "WaveCompare") &&
                    fact.TryGetProperty("Status", out var status) &&
                    status.ValueKind == JsonValueKind.Number &&
                    status.GetInt32() == 2 &&
                    fact.TryGetProperty("Phase", out var phase) &&
                    phase.ValueKind == JsonValueKind.Number &&
                    phase.GetInt32() == 1);
                if (assertionMismatch != (verdict == "Failed"))
                    throw new InvalidDataException(
                        "原始 TEST 断言与用例功能判定矛盾：" + prefix);
                if (caseRoot.TryGetProperty("DroppedEvents", out var caseDrops) &&
                    (!caseDrops.TryGetInt64(out var lost) || lost != 0))
                    throw new InvalidDataException(
                        "正式检测的用例原始记录存在丢帧：" + prefix);
            }
            // Every real wave reference in any executed TEST fact must be
            // independently present inside this same certified archive.
            // The runtime packager already validates full WaveEvidenceCodec
            // semantics; the RECORD layer verifies packaged identity/closure.
            foreach (var fact in actualFacts.EnumerateArray())
            {
                if (!fact.TryGetProperty("Type", out var type) ||
                    type.GetString() is not
                        ("WaveStop" or "WaveAnalyze" or "WaveCompare" or "WaveCheck") ||
                    !fact.TryGetProperty("Evidence", out var value) ||
                    value.ValueKind != JsonValueKind.String)
                    continue;
                foreach (var token in (value.GetString() ?? "").Split(',',
                             StringSplitOptions.TrimEntries |
                             StringSplitOptions.RemoveEmptyEntries))
                {
                    if (!Guid.TryParse(token, out var waveId) ||
                        waveId == Guid.Empty)
                        throw new InvalidDataException(
                            "已归档的波形步骤包含无效证据编号：" + prefix);
                    if (!referencedWaves.TryAdd(waveId, caseRunId) &&
                        referencedWaves[waveId] != caseRunId)
                        throw new InvalidDataException(
                            "同一波形证据被不同 TEST 用例重复引用：" + prefix);
                }
            }
        }
        ValidateWaveFiles(entries, checkedFiles, referencedWaves);

        ValidateProjectTimeline(entries, checkedFiles, parent, cases,
            sequence, runId, formalOutcome);

        var officialOutcome = parent.GetProperty("Outcome").GetString();
        if (officialOutcome is "生产检测 PASS" or "生产检测 FAIL")
        {
            if (!parent.TryGetProperty("PlannedCases", out var planned) ||
                planned.ValueKind != JsonValueKind.Array ||
                planned.GetArrayLength() != sequence || sequence == 0 ||
                inconclusiveCase ||
                (officialOutcome == "生产检测 PASS" &&
                    (!completedPass || functionalFail)) ||
                (officialOutcome == "生产检测 FAIL" && !functionalFail))
                throw new InvalidDataException(
                    "正式检测 PASS/FAIL 与整组 TEST 用例及判定证据不一致。");
        }
    }



    private static void ValidateProjectResourceClosure(
        Dictionary<string, ZipArchiveEntry> entries,
        Dictionary<string, string> checkedFiles, JsonElement archiveManifest,
        bool formalOutcome)
    {
        // This archive stores only USED resources. The original ECU manifest
        // is preserved verbatim as provenance and may also mention inactive
        // editing drafts that are deliberately not part of this physical run.
        if (!archiveManifest.TryGetProperty("ProjectResources", out var closure))
            return; // Existing certified /2 archives may lack this field.
        if (closure.ValueKind != JsonValueKind.Array ||
            !archiveManifest.TryGetProperty("ProjectManifestSha256", out var hash) ||
            hash.ValueKind != JsonValueKind.String ||
            !checkedFiles.TryGetValue("snapshot/project.autotest", out var manifestSha) ||
            !string.Equals(hash.GetString(), manifestSha,
                StringComparison.OrdinalIgnoreCase) ||
            formalOutcome && closure.GetArrayLength() == 0)
            throw new InvalidDataException(
                "本次 TEST 工程索引与归档资源闭包不一致。");

        using var project = ReadArchiveJson(
            entries["snapshot/project.autotest"], 48);
        if (!project.RootElement.TryGetProperty("Assets", out var definitions) ||
            definitions.ValueKind != JsonValueKind.Array)
            throw new InvalidDataException(
                "正式工程快照不含可验证的资源索引。");
        var original = new Dictionary<Guid,
            (string Kind, string RelativePath, string Sha256)>();
        foreach (var asset in definitions.EnumerateArray())
        {
            if (!asset.TryGetProperty("Id", out var identity) ||
                !identity.TryGetGuid(out var id) || id == Guid.Empty ||
                !asset.TryGetProperty("Kind", out var kind) ||
                !asset.TryGetProperty("RelativePath", out var path) ||
                !asset.TryGetProperty("Sha256", out var sha) ||
                kind.GetString() is not { Length: > 0 } resourceKind ||
                path.GetString() is not { Length: > 0 } relative ||
                sha.GetString() is not { Length: 64 } digest ||
                !original.TryAdd(id, (resourceKind, relative, digest)))
                throw new InvalidDataException(
                    "工程快照资源索引包含无效或重复身份。");
        }

        var declared = new HashSet<string>(StringComparer.Ordinal);
        var declaredIds = new HashSet<Guid>();
        foreach (var item in closure.EnumerateArray())
        {
            if (!item.TryGetProperty("AssetId", out var identity) ||
                !identity.TryGetGuid(out var id) || id == Guid.Empty ||
                !declaredIds.Add(id) ||
                !item.TryGetProperty("Kind", out var kind) ||
                !item.TryGetProperty("RelativePath", out var path) ||
                !item.TryGetProperty("Sha256", out var sha) ||
                !original.TryGetValue(id, out var projectAsset) ||
                kind.GetString() != projectAsset.Kind ||
                path.GetString() != projectAsset.RelativePath ||
                !string.Equals(sha.GetString(), projectAsset.Sha256,
                    StringComparison.OrdinalIgnoreCase))
                throw new InvalidDataException(
                    "归档声明的运行资源不属于原始工程索引。");
            var relative = projectAsset.RelativePath.Replace('\\', '/');
            if (relative.StartsWith('/') ||
                relative.Split('/').Any(part => part is "" or "." or ".."))
                throw new InvalidDataException(
                    "正式工程快照包含不允许的资源路径。");
            var name = "snapshot/assets/" + relative;
            if (!declared.Add(name) ||
                !checkedFiles.TryGetValue(name, out var actualSha) ||
                !string.Equals(actualSha, projectAsset.Sha256,
                    StringComparison.OrdinalIgnoreCase))
                throw new InvalidDataException(
                    "运行资源缺少 SHA 匹配的原始文件：" + name);
        }
        if (checkedFiles.Keys.Any(name =>
                name.StartsWith("snapshot/assets/", StringComparison.Ordinal) &&
                !declared.Contains(name)))
            throw new InvalidDataException(
                "检测档案混入本次 TEST 未冻结的工程草稿文件。");
        // The executor and the ZIP writer are independent owners. Both must
        // describe the SAME frozen resource closure for this physical run,
        // not merely two internally consistent lists of different files.
        if (entries.TryGetValue("project-run/summary.json", out var sessionEntry))
        {
            using var session = ReadArchiveJson(sessionEntry, 48);
            if (!session.RootElement.TryGetProperty("ProjectResources",
                    out var runtimeAssets) ||
                runtimeAssets.ValueKind != JsonValueKind.Array ||
                runtimeAssets.GetArrayLength() != declaredIds.Count)
                throw new InvalidDataException(
                    "连续 TEST 记录的资源范围与正式档案不一致。");
            var runtimeIds = new HashSet<Guid>();
            foreach (var asset in runtimeAssets.EnumerateArray())
            {
                if (!asset.TryGetProperty("AssetId", out var identity) ||
                    !identity.TryGetGuid(out var id) ||
                    !runtimeIds.Add(id) || !declaredIds.Contains(id) ||
                    !original.TryGetValue(id, out var saved) ||
                    !asset.TryGetProperty("Kind", out var kind) ||
                    kind.GetString() != saved.Kind ||
                    !asset.TryGetProperty("RelativePath", out var path) ||
                    path.GetString() != saved.RelativePath ||
                    !asset.TryGetProperty("Sha256", out var sha) ||
                    !string.Equals(sha.GetString(), saved.Sha256,
                        StringComparison.OrdinalIgnoreCase))
                    throw new InvalidDataException(
                        "整组执行器与证据包声明了不同的 TEST 资源版本。");
            }
        }
    }

    private static void ValidateFirmwareSnapshot(
        Dictionary<string, ZipArchiveEntry> entries,
        Dictionary<string, string> checkedFiles, JsonElement archiveManifest)
    {
        var firmwareEntries = checkedFiles.Keys.Where(name =>
            name.StartsWith("snapshot/firmware/", StringComparison.Ordinal)).ToArray();
        if (firmwareEntries.Length != 1 ||
            !archiveManifest.TryGetProperty("FirmwareSha256", out var jobHash) ||
            jobHash.ValueKind != JsonValueKind.String ||
            !string.Equals(checkedFiles[firmwareEntries[0]], jobHash.GetString(),
                StringComparison.OrdinalIgnoreCase))
            throw new InvalidDataException(
                "烧录归档固件源文件与实际冻结 Job 的 SHA256 不一致。");

        using var profileDocument = ReadArchiveJson(
            entries["snapshot/flash-profile.json"], 32);
        var profile = profileDocument.RootElement;
        if (!profile.TryGetProperty("FirmwareSha256", out var pinnedHash) ||
            pinnedHash.ValueKind != JsonValueKind.String ||
            !string.Equals(pinnedHash.GetString(), jobHash.GetString(),
                StringComparison.OrdinalIgnoreCase) ||
            !profile.TryGetProperty("FirmwareRelativePath", out var sourcePath) ||
            sourcePath.ValueKind != JsonValueKind.String ||
            sourcePath.GetString() is not { Length: > 0 } relativePath ||
            !string.Equals(firmwareEntries[0],
                "snapshot/firmware/" + Path.GetFileName(
                    relativePath.Replace('\\', '/')),
                StringComparison.Ordinal))
            throw new InvalidDataException(
                "烧录配置引用的固件文件或 SHA256 与本次真实烧录快照不一致。");
    }

    private static void ValidateCanTrace(Dictionary<string, ZipArchiveEntry> entries,
        JsonElement root, bool formalOutcome)
    {
        // An authenticated count is not sufficient if the JSONL stream has
        // fewer actual CAN records. Count the exact rows that were archived,
        // distinguishing MCU RX observations from USB-only TX ACKs.
        if (!entries.TryGetValue("can/inspection.jsonl", out var rawCan))
            throw new InvalidDataException("检测档案缺少真实 CAN 原始记录。");
        long observedCan = 0, observedDutCan = 0, acknowledgedTx = 0;
        static JsonDocument ReadCanRow(string text)
        {
            try
            {
                return JsonDocument.Parse(text,
                    new JsonDocumentOptions { MaxDepth = 12 });
            }
            catch (JsonException error)
            {
                throw new InvalidDataException(
                    "CAN 原始记录 JSON 已损坏，不能认定为有效检测证据。", error);
            }
        }
        try
        {
            using (var canStream = new StreamReader(rawCan.Open(),
                new System.Text.UTF8Encoding(false, true),
                detectEncodingFromByteOrderMarks: false))
            {
                // StreamReader.ReadLine() allocates the ENTIRE line before a
                // caller can check its length. A corrupt ZIP can otherwise
                // allocate arbitrarily large strings on the history screen.
                // The fixed buffer includes one optional Windows CR character.
                var buffer = new char[8193];
                var used = 0;
                void AcceptLine()
                {
                    var count = used > 0 && buffer[used - 1] == '\r'
                        ? used - 1 : used;
                    if (count is < 2 or > 8192)
                        throw new InvalidDataException("CAN 记录行大小无效。");
                    using var record = ReadCanRow(new string(buffer, 0, count));
                    var entry = record.RootElement;
                    // A JSON object with only {Kind} is not a real CAN
                    // observation. Preserve the physical frame's typed envelope,
                    // while distinguishing a USB acknowledgement from bus RX.
                    if (entry.ValueKind != JsonValueKind.Object ||
                        !entry.TryGetProperty("Kind", out var kindField) ||
                        kindField.ValueKind != JsonValueKind.String ||
                        !entry.TryGetProperty("TimeUtc", out var time) ||
                        time.ValueKind != JsonValueKind.String ||
                        !time.TryGetDateTimeOffset(out _) ||
                        !entry.TryGetProperty("Bus", out var bus) ||
                        bus.ValueKind != JsonValueKind.String ||
                        bus.GetString() is not ("DutCan" or "KeypadCan") ||
                        !entry.TryGetProperty("Id", out var idField) ||
                        idField.ValueKind != JsonValueKind.Number ||
                        !idField.TryGetUInt32(out var canId) ||
                        !entry.TryGetProperty("ExtendedId", out var extendedField) ||
                        extendedField.ValueKind is not (JsonValueKind.True or JsonValueKind.False) ||
                        !entry.TryGetProperty("Dlc", out var dlcField) ||
                        dlcField.ValueKind != JsonValueKind.Number ||
                        !dlcField.TryGetByte(out var dlc) || dlc > 8 ||
                        canId > (extendedField.GetBoolean() ? 0x1FFFFFFFu : 0x7FFu) ||
                        !entry.TryGetProperty("Data", out var dataField) ||
                        dataField.ValueKind != JsonValueKind.String ||
                        dataField.GetString() is not { } data ||
                        // Classic CAN's payload contains exactly DLC
                        // bytes. Extra bytes would be a fabricated padded
                        // frame, not the received ECU/KEY observation.
                        data.Length != 2 * dlc || !data.All(Uri.IsHexDigit))
                        throw new InvalidDataException("CAN 记录缺少有效时间、总线或帧字段。");
                    var kind = kindField.GetString();
                    if (kind == "CAN_RX_OBSERVED")
                    {
                        if (!entry.TryGetProperty("LostFrames", out var lostField) ||
                            lostField.ValueKind != JsonValueKind.Number ||
                            !lostField.TryGetInt64(out var lost) || lost < 0)
                            throw new InvalidDataException("CAN 接收记录丢帧字段无效。");
                        if (formalOutcome && lost > 0)
                            throw new InvalidDataException(
                                "正式检测的 CAN 接收事实包含丢帧，禁止发布 PASS/FAIL。");
                        observedCan++;
                        if (bus.GetString() == "DutCan") observedDutCan++;
                    }
                    else if (kind == "CAN_TX_USB_ACK_NOT_BUS_PROOF")
                        acknowledgedTx++;
                    else
                        throw new InvalidDataException("CAN 记录含未知事件类型。");
                    used = 0;
                }
                // Buffered decoding prevents a per-character TextReader call
                // on long, high-rate station CAN traces.
                var chunk = new char[4096];
                int read;
                while ((read = canStream.Read(chunk, 0, chunk.Length)) > 0)
                {
                    for (var i = 0; i < read; i++)
                    {
                        var character = chunk[i];
                        if (character == '\n')
                        {
                            AcceptLine();
                            continue;
                        }
                        if (used >= buffer.Length)
                            throw new InvalidDataException(
                                "CAN 原始日志含超限单行，不允许无界读入。");
                        buffer[used++] = character;
                    }
                }
                // The real station capture writes one complete newline-
                // terminated JSON object per event. A partial trailing line is
                // not evidence of another observed CAN frame, even when its JSON
                // happens to parse. Do not certify truncation as a full run.
                if (used != 0)
                    throw new InvalidDataException(
                        "连续 CAN 原始记录末行未完整写入，不允许归档为有效证据。");
            }
        }
        catch (System.Text.DecoderFallbackException error)
        {
            throw new InvalidDataException(
                "CAN 原始记录包含损坏的 UTF-8 字节，不允许发布检测结果。", error);
        }
        // A KEY-board CAN observation is not an ECU response. Formal
        // production requires a physically observed DUT CAN bus frame, not
        // a USB transmit acknowledgement or a frame from the KEY simulator.
        if (formalOutcome && observedDutCan == 0)
            throw new InvalidDataException(
                "正式检测没有任何 ECU CAN 实际接收帧；KEY CAN 和发送 ACK 不能代替 DUT 总线证据。");
        // Even a stopped or failed inspection must not publish incorrect
        // CAN counts. Only the additional requirement of actual ECU RX
        // is exclusive to a formal PASS/functional FAIL.
        if (!root.TryGetProperty("CanReceived", out var expectedRx) ||
            !expectedRx.TryGetInt64(out var received) || received < 0 ||
            !root.TryGetProperty("CanTxUsbAcknowledged", out var expectedTx) ||
            !expectedTx.TryGetInt64(out var transmitted) || transmitted < 0 ||
            observedCan != received || acknowledgedTx != transmitted ||
            formalOutcome && observedCan <= 0)
            throw new InvalidDataException(
                "检测档案 CAN 原始帧数与清单接收/USB 确认计数不一致。");

    }

    private static void ValidateWaveFiles(
        Dictionary<string, ZipArchiveEntry> entries,
        Dictionary<string, string> checkedFiles,
        Dictionary<Guid, Guid> referencedWaves)
    {
        foreach (var (id, owningCaseRunId) in referencedWaves)
        {
            var name = "waves/" + id.ToString("N") + ".wave.json";
            var sidecar = name + ".sha256";
            if (!entries.TryGetValue(name, out var wave) ||
                !entries.TryGetValue(sidecar, out var shaFile) ||
                !checkedFiles.TryGetValue(name, out var verifiedSha) ||
                !checkedFiles.ContainsKey(sidecar))
                throw new InvalidDataException(
                    "本次检测引用的波形证据缺失：" + name);
            if (!string.Equals(ReadArchiveShaSidecar(shaFile), verifiedSha,
                    StringComparison.OrdinalIgnoreCase))
                throw new InvalidDataException(
                    "波形证据与原始 SHA256 文件不一致：" + name);
            using var waveDoc = ReadArchiveJson(wave, 48);
            var waveRoot = waveDoc.RootElement;
            if (!waveRoot.TryGetProperty("id", out var waveIdentity) ||
                !waveIdentity.TryGetGuid(out var verifiedWaveId) ||
                verifiedWaveId != id ||
                !waveRoot.TryGetProperty("run", out var owner) ||
                !owner.TryGetGuid(out var waveRunId) ||
                waveRunId != owningCaseRunId)
                throw new InvalidDataException(
                    "波形证据不属于本次真实 TEST 用例：" + name);
            if (waveRoot.TryGetProperty("referenceAssetId", out var refId) &&
                refId.ValueKind != JsonValueKind.Null)
            {
                if (!refId.TryGetGuid(out var standardId) ||
                    standardId == Guid.Empty ||
                    !waveRoot.TryGetProperty("referenceRevision", out var revision) ||
                    !revision.TryGetInt32(out var version) || version < 1 ||
                    !waveRoot.TryGetProperty("referenceFingerprint", out var fingerprint) ||
                    fingerprint.ValueKind != JsonValueKind.String ||
                    fingerprint.GetString() is not { Length: 64 } expectedHash)
                    throw new InvalidDataException(
                        "波形标准引用身份不完整：" + name);
                var standard = "snapshot/wave-standards/assets/" +
                    standardId.ToString("N") + "-r" + version + ".wfm.json";
                if (!checkedFiles.TryGetValue(standard, out var standardSha) ||
                    !string.Equals(standardSha, expectedHash,
                        StringComparison.OrdinalIgnoreCase) ||
                    !entries.TryGetValue(standard + ".sha256", out var standardSidecar) ||
                    !checkedFiles.ContainsKey(standard + ".sha256"))
                    throw new InvalidDataException(
                        "检测档案缺少本次判定使用的 SHA 固定标准波形：" + standard);
                if (!string.Equals(ReadArchiveShaSidecar(standardSidecar),
                        standardSha, StringComparison.OrdinalIgnoreCase))
                    throw new InvalidDataException(
                        "正式标准波形的原始校验文件不一致：" + standard);
            }
        }
        // Never include unrelated DUT wave files merely because they exist
        // under the shared station output directory.
        if (entries.Keys.Any(name =>
                name.StartsWith("waves/", StringComparison.Ordinal) &&
                name.EndsWith(".wave.json", StringComparison.Ordinal) &&
                !referencedWaves.ContainsKey(
                    Guid.TryParse(Path.GetFileNameWithoutExtension(
                        Path.GetFileNameWithoutExtension(name)), out var id)
                        ? id : Guid.Empty)))
            throw new InvalidDataException(
                "检测档案混入未被本次用例引用的波形证据。");
    }

    private static void ValidateProjectTimeline(
        Dictionary<string, ZipArchiveEntry> entries,
        Dictionary<string, string> checkedFiles,
        JsonElement parent, JsonElement cases,
        int sequence, Guid runId, bool formalOutcome)
    {
        // A completed TEST invocation requires the complete shared project
        // session summary and continuous CAN timeline, not just individual
        // per-case snippets. Early preflight/FLASH stops have zero cases.
        if (sequence > 0)
        {
            if (!entries.TryGetValue("project-run/summary.json", out var summary) ||
                !entries.TryGetValue("project-run/can-timeline.json", out var timeline) ||
                !checkedFiles.ContainsKey("project-run/summary.json") ||
                !checkedFiles.ContainsKey("project-run/can-timeline.json"))
                throw new InvalidDataException("整组 TEST 连续运行记录不完整。");
            using var sessionDocument = ReadArchiveJson(summary, 48);
            var session = sessionDocument.RootElement;
            if (!session.TryGetProperty("ProjectRunId", out var projectRun) ||
                !projectRun.TryGetGuid(out var projectRunId) ||
                projectRunId != runId ||
                !session.TryGetProperty("CompletedCases", out var count) ||
                count.GetInt32() != sequence ||
                !session.TryGetProperty("DutSerial", out var dut) ||
                dut.GetString() != parent.GetProperty("DutSerial").GetString())
                throw new InvalidDataException("整组 TEST 会话身份或用例数量与本台不一致。");
            // Historical certified archives without the new assessment fields
            // remain readable; any present modern ledger must be internally
            // consistent and match the formal terminal outcome.
            var hasAssessment = session.TryGetProperty("AssessedCases",
                out var assessedCases);
            if (hasAssessment)
            {
                if (!assessedCases.TryGetInt32(out var attempted) ||
                    attempted != sequence ||
                    !session.TryGetProperty("VerifiedCompletedCases",
                        out var completedAssessment) ||
                    !completedAssessment.TryGetInt32(out var verified) ||
                    verified < 0 || verified > attempted ||
                    !session.TryGetProperty("AssessedSequenceStopped",
                        out var stoppedAssessment) ||
                    stoppedAssessment.ValueKind is not
                        (JsonValueKind.True or JsonValueKind.False) ||
                    !session.TryGetProperty("FunctionalResult",
                        out var functionalAssessment) ||
                    functionalAssessment.ValueKind != JsonValueKind.String ||
                    functionalAssessment.GetString() is not
                        ("NotJudged" or "Passed" or "Failed"))
                    throw new InvalidDataException(
                        "连续 TEST 的判定摘要不完整或与实际用例数量矛盾。");
                if (formalOutcome)
                {
                    var expectedResult = parent.GetProperty("Outcome").GetString()
                        == "生产检测 PASS" ? "Passed" : "Failed";
                    if (verified != sequence ||
                        stoppedAssessment.ValueKind != JsonValueKind.False ||
                        functionalAssessment.GetString() != expectedResult)
                        throw new InvalidDataException(
                            "正式检测结果与 Application 用例判定及执行完成情况矛盾。");
                }
            }
            // From the first pinned-session release onward the ZIP contains
            // the full immutable WAVE standard closure, not just references
            // that happened to appear in successful comparison facts.
            // Older certified archives without this field are still readable.
            if (session.TryGetProperty("WaveReferences", out var standardPins))
            {
                if (standardPins.ValueKind != JsonValueKind.Array)
                    throw new InvalidDataException("波形标准冻结清单格式无效。");
                var expectedStandards = new HashSet<string>(StringComparer.Ordinal);
                foreach (var pin in standardPins.EnumerateArray())
                {
                    if (!pin.TryGetProperty("AssetId", out var identity) ||
                        !identity.TryGetGuid(out var id) || id == Guid.Empty ||
                        !pin.TryGetProperty("Revision", out var revision) ||
                        !revision.TryGetInt32(out var version) || version < 1 ||
                        !pin.TryGetProperty("Sha256", out var hash) ||
                        hash.ValueKind != JsonValueKind.String ||
                        hash.GetString() is not { Length: 64 } expectedSha ||
                        !expectedSha.All(Uri.IsHexDigit))
                        throw new InvalidDataException("冻结的标准波形身份无效。");
                    var name = "snapshot/wave-standards/assets/" +
                        id.ToString("N") + "-r" + version + ".wfm.json";
                    if (!expectedStandards.Add(name) ||
                        !checkedFiles.TryGetValue(name, out var actual) ||
                        !string.Equals(actual, expectedSha,
                            StringComparison.OrdinalIgnoreCase) ||
                        !entries.TryGetValue(name + ".sha256", out var sidecar) ||
                        !checkedFiles.ContainsKey(name + ".sha256"))
                        throw new InvalidDataException(
                            "归档缺少冻结波形标准或内容 SHA 不一致：" + name);
                    if (!string.Equals(ReadArchiveShaSidecar(sidecar), actual,
                            StringComparison.OrdinalIgnoreCase))
                        throw new InvalidDataException(
                            "冻结波形标准旁证 SHA 无效：" + name);
                }
                if (checkedFiles.Keys.Where(name =>
                        name.StartsWith("snapshot/wave-standards/assets/",
                            StringComparison.Ordinal) &&
                        name.EndsWith(".wfm.json", StringComparison.Ordinal))
                    .Any(name => !expectedStandards.Contains(name)))
                    throw new InvalidDataException(
                        "正式检测档案混入本次 TEST 未冻结的标准波形。");
            }
            if (formalOutcome &&
                (!session.TryGetProperty("ProjectCanTimelineDropped", out var sessionDrops) ||
                 sessionDrops.GetInt64() != 0))
                throw new InvalidDataException(
                    "正式检测存在跨用例 CAN 时间线丢帧，不能提交终态。");
            if (!session.TryGetProperty("Cases", out var executedCases) ||
                executedCases.ValueKind != JsonValueKind.Array ||
                executedCases.GetArrayLength() != sequence)
                throw new InvalidDataException("整组 TEST 会话缺少完整的用例执行列表。");
            var sequenceIndex = 0;
            foreach (var executed in executedCases.EnumerateArray())
            {
                var reported = cases[sequenceIndex++];
                if (!executed.TryGetProperty("CaseRunId", out var childRun) ||
                    !childRun.TryGetGuid(out var childRunId) ||
                    childRunId != reported.GetProperty("RunId").GetGuid() ||
                    !executed.TryGetProperty("Verdict", out var childVerdict) ||
                    childVerdict.ValueKind != JsonValueKind.String ||
                    childVerdict.GetString() != reported.GetProperty("Verdict").GetString())
                    throw new InvalidDataException(
                        "整组 TEST 会话用例顺序或判定与正式检测记录不一致。");
                if (hasAssessment)
                {
                    if (!executed.TryGetProperty("Continuation", out var continuation) ||
                        continuation.ValueKind != JsonValueKind.String ||
                        !executed.TryGetProperty("AssessedState", out var assessedState) ||
                        assessedState.ValueKind != JsonValueKind.String ||
                        string.IsNullOrWhiteSpace(assessedState.GetString()))
                        throw new InvalidDataException(
                            "连续 TEST 用例缺少 Application 的实际判定和继续条件。");
                    if (formalOutcome)
                    {
                        var expected = childVerdict.GetString() == "Failed"
                            ? "ContinueAfterFunctionalFailure" : "Continue";
                        if (continuation.GetString() != expected)
                            throw new InvalidDataException(
                                "正式检测的用例存在阻断执行或不一致的功能 FAIL 判定。");
                    }
                }
            }
            using var timelineDocument = ReadArchiveJson(timeline, 48);
            var timelineRoot = timelineDocument.RootElement;
            if (!timelineRoot.TryGetProperty("ProjectRunId", out var timelineRun) ||
                !timelineRun.TryGetGuid(out var timelineId) ||
                timelineId != runId ||
                !timelineRoot.TryGetProperty("ContinuousAcrossCaseBoundaries", out var continuous) ||
                continuous.ValueKind != JsonValueKind.True)
                throw new InvalidDataException("整组连续 CAN 时间线身份不一致。");
            if (formalOutcome &&
                (!timelineRoot.TryGetProperty("ObservedFrames", out var observed) ||
                 observed.GetInt64() <= 0 ||
                 !timelineRoot.TryGetProperty("DroppedEvents", out var timelineDrops) ||
                 timelineDrops.GetInt64() != 0))
                throw new InvalidDataException(
                    "正式检测的整组 TEST CAN 时间线为空或不完整。");
        }
    }

    /// <summary>
    /// Called only after the complete parent JSON and human-readable report
    /// have both been written and verified. The marker is the final durable
    /// publication boundary; no prior intermediate file is a production PASS.
    /// </summary>
    public static void CommitTerminal(DateTimeOffset startedUtc, Guid runId,
        string terminalOutcome, string? root = null,
        bool requireArchive = true, CancellationToken ct = default)
    {
        // This exact gate is also held by OperatorReceiptWriter.SaveJson and
        // SaveHtml. A late UI receipt update cannot race between checking
        // the marker and replacing the immutable bytes the marker certifies.
        lock (InspectionRecordPaths.TerminalPublicationGate)
            CommitTerminalCore(startedUtc, runId, terminalOutcome,
                root, requireArchive, ct);
    }

    private static void CommitTerminalCore(DateTimeOffset startedUtc, Guid runId,
        string terminalOutcome, string? root, bool requireArchive,
        CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        if (runId == Guid.Empty || string.IsNullOrWhiteSpace(terminalOutcome) ||
            terminalOutcome == "执行中")
            throw new InvalidDataException("本次正式检测尚未形成终态，禁止归档提交。");
        // A completed production judgement must never opt out of the
        // independently verified CAN/TEST/FLASH evidence archive. Only an
        // interrupted attempt may retain a parent receipt without a ZIP.
        if (!requireArchive &&
            terminalOutcome is ("生产检测 PASS" or "生产检测 FAIL"))
            throw new InvalidDataException(
                "正式生产 PASS/FAIL 必须提交完整 CAN、TEST 与工程快照归档。");
        var folder = FolderFor(startedUtc, root);
        var receiptPath = Path.Combine(folder, runId.ToString("N") + ".json");
        var htmlPath = Path.Combine(folder, runId.ToString("N") + ".html");
        // History accepts at most 8 MB of parent JSON. Formal publication
        // must reject the same oversized receipt rather than certifying an
        // inspection that no history query can later display.
        var parentSize = new FileInfo(receiptPath).Length;
        if (parentSize is < 2 or > 8_000_000)
            throw new InvalidDataException("正式检测父记录大小不合法，禁止归档提交。");
        var json = ReadBoundedFile(receiptPath, 2, 8_000_000);
        if (json.Length is < 2 or > 8_000_000)
            throw new InvalidDataException("正式检测父记录读取期间大小发生异常。");
        using (var doc = JsonDocument.Parse(json))
        {
            var row = doc.RootElement;
            if (row.GetProperty("Mode").GetString() != "PRODUCTION" ||
                row.GetProperty("VerificationId").GetGuid() != runId ||
                row.GetProperty("Outcome").GetString() != terminalOutcome ||
                row.GetProperty("EndedUtc").ValueKind == JsonValueKind.Null ||
                row.GetProperty("StartedUtc").GetDateTimeOffset() != startedUtc)
                throw new InvalidDataException("检测终态父记录与本次真实检测不一致，禁止提交。");
        }
        if (new FileInfo(htmlPath).Length == 0)
            throw new InvalidDataException("单台正式检测 HTML 报告为空，禁止提交。");
        // Reports can contain large tables; hash by streaming instead of
        // materializing one copy during commit and another during history.
        var htmlSha = FileSha(htmlPath);
        var archive = ArchivePath(folder, runId);
        if (requireArchive && !File.Exists(archive))
            throw new IOException("本次检测的完整 CAN/用例档案尚未生成，不能提交结果。");
        // Keep the exact ZIP open for validation, digest and marker
        // publication. On Windows FileShare.Read denies concurrent writes
        // and replacement, so validated bytes cannot be swapped before hash.
        using var archiveInput = requireArchive
            ? new FileStream(archive, FileMode.Open, FileAccess.Read, FileShare.Read)
            : null;
        string? archiveSha = null;
        if (archiveInput is not null)
        {
            ValidateArchive(archiveInput, runId, json, htmlSha);
            archiveInput.Position = 0;
            archiveSha = Convert.ToHexString(SHA256.HashData(archiveInput));
        }
        var commit = new TerminalCommit(requireArchive ? 2 : 1,
            runId, terminalOutcome, Sha(json), htmlSha, archiveSha);
        Directory.CreateDirectory(folder);
        var marker = MarkerPath(folder, runId);
        if (File.Exists(marker))
            throw new IOException("本次检测终态已经提交，禁止覆盖旧结果。");
        var temp = marker + "." + Guid.NewGuid().ToString("N") + ".tmp";
        try
        {
            var bytes = JsonSerializer.SerializeToUtf8Bytes(commit);
            using (var output = new FileStream(temp, FileMode.CreateNew,
                FileAccess.Write, FileShare.None, 8192, FileOptions.WriteThrough))
            {
                output.Write(bytes);
                output.Flush(flushToDisk: true);
            }
            // Marker creation is the durable linearization point for a
            // completed inspection. A STOP before this point rejects the
            // candidate and leaves the original evidence uncommitted.
            ct.ThrowIfCancellationRequested();
            File.Move(temp, marker);
            if (!VerifyTerminal(folder, runId, terminalOutcome,
                    Sha(json), htmlSha))
                throw new IOException("正式检测终态回执写入后校验失败，禁止发布结果。");
        }
        finally { if (File.Exists(temp)) File.Delete(temp); }
    }

    private static bool VerifyTerminal(string folder, Guid id, string outcome,
        string receiptSha, string htmlSha) =>
        VerifyTerminal(folder, id, outcome, receiptSha, htmlSha, out _);

    private static bool VerifyTerminal(string folder, Guid id, string outcome,
        string receiptSha, string htmlSha, out string? verifiedArchiveSha)
    {
        verifiedArchiveSha = null;
        var path = MarkerPath(folder, id);
        if (!File.Exists(path)) return false;
        if (new FileInfo(path).Length is < 1 or > 8192) return false;
        var data = ReadBoundedFile(path, 1, 8192);
        if (data.Length is < 1 or > 8192) return false;
        var saved = JsonSerializer.Deserialize<TerminalCommit>(data);
        if (saved is not { SchemaVersion: 1 or 2 } ||
            saved.VerificationId != id || saved.Outcome != outcome ||
            !string.Equals(saved.ReceiptSha256, receiptSha,
                StringComparison.OrdinalIgnoreCase) ||
            !string.Equals(saved.HtmlSha256, htmlSha,
                StringComparison.OrdinalIgnoreCase))
            return false;
        // Schema 1 is reserved for incomplete attempts without a ZIP.
        // Old or externally supplied schema-1 PASS/FAIL markers are NOT a
        // certified production release. Display them as record anomalies.
        if (saved.SchemaVersion == 1)
            return outcome is not ("生产检测 PASS" or "生产检测 FAIL");
        var archive = ArchivePath(folder, id);
        if (!File.Exists(archive) || string.IsNullOrWhiteSpace(saved.ArchiveSha256))
            return false;
        var actual = FileSha(archive);
        if (!string.Equals(saved.ArchiveSha256, actual,
                StringComparison.OrdinalIgnoreCase))
            return false;
        // No second gigabyte-scale ZIP hash is needed within this inspection
        // history read; this exact SHA just passed the immutable marker check.
        verifiedArchiveSha = actual;
        return true;
    }

    /// <summary>
    /// Copies an ALREADY certified inspection ZIP, after the caller has checked
    /// its current terminal marker. Copy to a new file beside the selected
    /// destination, hash both streams, then replace the visible export path.
    /// A short write, disk full or failed copy must not leave a partial ZIP
    /// masquerading as an exported inspection or destroy a prior export.
    /// This method does not grant a production verdict.
    /// </summary>
    public static void CopyArchiveWithHashCheck(string source, string destination,
        string? expectedArchiveSha256 = null)
    {
        var from = Path.GetFullPath(source);
        var to = Path.GetFullPath(destination);
        if (string.Equals(from, to, StringComparison.OrdinalIgnoreCase))
            throw new InvalidDataException("不能将正式归档复制并覆盖其自身。");
        var temporary = to + "." + Guid.NewGuid().ToString("N") + ".tmp";
        try
        {
            // Keep one source handle from copy through hash comparison.
            // Production export supplies the verified terminal's digest,
            // not merely the digest of whatever file now occupies this path.
            using var original = new FileStream(from, FileMode.Open,
                FileAccess.Read, FileShare.Read);
            using (var output = new FileStream(temporary, FileMode.CreateNew,
                FileAccess.Write, FileShare.None, 65536, FileOptions.WriteThrough))
            {
                original.CopyTo(output);
                output.Flush(flushToDisk: true);
            }
            original.Position = 0;
            var sourceHash = SHA256.HashData(original);
            if (expectedArchiveSha256 is not null &&
                !string.Equals(Convert.ToHexString(sourceHash), expectedArchiveSha256,
                    StringComparison.OrdinalIgnoreCase))
                throw new IOException("正式检测档案已发生变化；原导出文件未更改。");
            using (var candidate = File.OpenRead(temporary))
                if (!sourceHash.AsSpan().SequenceEqual(SHA256.HashData(candidate)))
                    throw new IOException("检测档案复制校验失败；原导出文件未更改。");
            File.Move(temporary, to, overwrite: true);
        }
        finally
        {
            if (File.Exists(temporary))
                File.Delete(temporary);
        }
    }

    // Switching output location must not make past inspections disappear from
    // history. The default station directory is read-only historical input
    // once the user chooses a new location; writes always target the new root.
    private static IReadOnlyList<string> SearchRoots(string? archiveRoot)
    {
        if (archiveRoot is not null) return [archiveRoot];
        return InspectionOutputStorage.ReadKnownRoots()
            .Select(InspectionOutputStorage.ProductionDirectory)
            .Distinct(StringComparer.OrdinalIgnoreCase).ToArray();
    }

    public static DaySummary ReadDay(DateTime? localDate = null,
        string? archiveRoot = null) =>
        ReadDayFromRoots(localDate, SearchRoots(archiveRoot));

    // Isolate history lookup from the station's persisted directory setting.
    // This lets reconciliation be tested on real files in temporary roots.
    internal static DaySummary ReadDayFromRoots(DateTime? localDate,
        IReadOnlyList<string> archiveRoots)
    {
        var today = (localDate ?? DateTime.Today).Date;
        var date = today.ToString("yyyyMMdd",
            System.Globalization.CultureInfo.InvariantCulture);
        var folders = archiveRoots
            .Select(root => Path.Combine(root, date))
            .Where(Directory.Exists).ToArray();
        if (folders.Length == 0) return new(0, 0, 0, 0, 0);

        // History may include copied attempts in the current and previous
        // output locations. A partial copy cannot hide an intact, certified
        // record for the same physical RunId. Conflicting certified receipts
        // are never arbitrarily promoted to PASS.
        var attempts = new Dictionary<Guid,
            (int Priority, string State, string? Dut, string? ReceiptSha,
                string? HtmlSha, string? ArchiveSha)>();
        var unidentifiableCorrupt = 0;
        void Remember(Guid id, int priority, string state, string? dut,
            string? receiptSha = null, string? htmlSha = null,
            string? archiveSha = null)
        {
            if (attempts.TryGetValue(id, out var previous))
            {
                if (previous.Priority >= 4) return;
                if (previous.Priority == 3 && priority == 3 &&
                    (!string.Equals(previous.State, state, StringComparison.Ordinal) ||
                     !string.Equals(previous.Dut, dut, StringComparison.Ordinal) ||
                     !string.Equals(previous.ReceiptSha, receiptSha,
                         StringComparison.OrdinalIgnoreCase) ||
                     !string.Equals(previous.HtmlSha, htmlSha,
                         StringComparison.OrdinalIgnoreCase) ||
                     !string.Equals(previous.ArchiveSha, archiveSha,
                         StringComparison.OrdinalIgnoreCase)))
                {
                    attempts[id] = (4, "Corrupt", null, null, null, null);
                    return;
                }
                if (previous.Priority >= priority) return;
            }
            attempts[id] = (priority, state, dut, receiptSha, htmlSha, archiveSha);
        }

        foreach (var folder in folders)
        foreach (var path in Directory.EnumerateFiles(folder, "*.json",
                     SearchOption.TopDirectoryOnly)
                 .Where(x => !x.EndsWith(".committed.json",
                     StringComparison.OrdinalIgnoreCase)))
        {
            var id = Guid.TryParseExact(Path.GetFileNameWithoutExtension(path),
                "N", out var parsed) ? parsed : Guid.Empty;
            try
            {
                var file = new FileInfo(path);
                if (file.Length is < 2 or > 8_000_000)
                    throw new InvalidDataException("检测记录大小不合法。");
                var receipt = ReadBoundedFile(path, 2, 8_000_000);
                using var document = JsonDocument.Parse(receipt,
                    new JsonDocumentOptions { MaxDepth = 24 });
                var data = document.RootElement;
                if (data.GetProperty("Mode").GetString() != "PRODUCTION")
                    continue;
                var run = data.GetProperty("VerificationId").GetGuid();
                if (id == Guid.Empty || run != id ||
                    data.GetProperty("StartedUtc").GetDateTimeOffset()
                        .ToLocalTime().Date != today)
                    throw new InvalidDataException("检测记录编号或日期与文件不一致。");

                if (data.GetProperty("EndedUtc").ValueKind == JsonValueKind.Null)
                {
                    Remember(id, 1, "Active", null);
                    continue;
                }
                var dut = data.GetProperty("DutSerial").GetString();
                if (string.IsNullOrWhiteSpace(dut))
                    throw new InvalidDataException("检测记录未包含 ECU 编号。");
                var outcome = data.GetProperty("Outcome").GetString() ?? "";
                var htmlPath = Path.Combine(folder, id.ToString("N") + ".html");
                // Uncommitted snapshots can never be counted as PASS/FAIL.
                if (!File.Exists(MarkerPath(folder, id)))
                {
                    Remember(id, 2, "Incomplete", dut);
                    continue;
                }
                if (!File.Exists(htmlPath))
                    throw new InvalidDataException("检测报告不存在。");
                var receiptSha = Sha(receipt);
                var htmlSha = FileSha(htmlPath);
                if (!VerifyTerminal(folder, id, outcome, receiptSha, htmlSha,
                        out var certifiedArchiveSha))
                    throw new InvalidDataException("检测终态标记或内容校验失败。");
                Remember(id, 3, outcome switch
                {
                    "生产检测 PASS" => "Passed",
                    "生产检测 FAIL" => "Failed",
                    _ => "Incomplete"
                }, dut, receiptSha, htmlSha, certifiedArchiveSha);
            }
            catch (Exception e) when (e is IOException or JsonException or
                                       FormatException or KeyNotFoundException or
                                       InvalidOperationException or UnauthorizedAccessException or
                                       InvalidDataException)
            {
                if (id == Guid.Empty) unidentifiableCorrupt++;
                else Remember(id, 0, "Corrupt", null);
            }
        }
        var recorded = attempts.Values.ToArray();
        return new(
            recorded.Count(item => item.State == "Passed"),
            recorded.Count(item => item.State == "Failed"),
            recorded.Count(item => item.State == "Incomplete"),
            recorded.Count(item => item.State == "Active"),
            unidentifiableCorrupt + recorded.Count(item => item.State == "Corrupt"))
        {
            DistinctDutCount = recorded
                .Where(item => item.State is "Passed" or "Failed" or "Incomplete")
                .Select(item => item.Dut)
                .Where(dut => !string.IsNullOrWhiteSpace(dut))
                .Distinct(StringComparer.Ordinal).Count()
        };
    }

    /// <summary>
    /// Canonical history source: one row per physical production attempt.
    /// Only a matching terminal marker + report bytes may display PASS/FAIL.
    /// SQLite TEST case runs remain child evidence, not additional DUTs.
    /// </summary>
    public sealed record InspectionCaseSummary(string Name, string Verdict,
        string RunId, string ReportFile)
    {
        public string VerdictLabel => Verdict switch
        {
            "Passed" => "通过",
            "Failed" => "不通过",
            "CompletedNoAssertion" => "动作完成",
            "Inconclusive" => "未得结论",
            "Aborted" => "已停止",
            "NotRun" => "未执行",
            _ => "执行异常"
        };
        public string Label => Name + " · " + VerdictLabel;
    }

    public sealed record InspectionHistoryEntry(
        Guid InspectionId, string DutSerial, DateTimeOffset StartedUtc,
        DateTimeOffset? EndedUtc, string Result, string ProjectName,
        string ProjectPath, string FlashState, string Error,
        IReadOnlyList<InspectionCaseSummary> Cases,
        IReadOnlyList<string> Events, string ReceiptPath, string? ReportPath,
        string StartSource)
    {
        public string StartedLabel => StartedUtc.ToLocalTime().ToString("yyyy-MM-dd HH:mm:ss");
        public string CaseCountLabel =>
            Cases.Count(x => x.Verdict != "NotRun") + "/" + Cases.Count + " 项";
        public string ErrorLabel => Result switch
        {
            "记录异常" => "检测档案完整性校验失败，不能确认检测结果。" +
                (string.IsNullOrWhiteSpace(Error) ? "" : " 原始异常：" + Error),
            "未结案" => "本次检测没有形成正式归档结果。" +
                (string.IsNullOrWhiteSpace(Error) ? "" : " " + Error),
            _ when !string.IsNullOrWhiteSpace(Error) => Error,
            "FAIL" when FunctionalFailure.Length > 0 => FunctionalFailure,
            "PASS" => "未发现功能判定失败",
            _ => "本次记录没有提供明确的终止原因"
        };
        public string InterruptionStage { get; init; } = "";
        public string StationDisposition { get; init; } = "";
        public string FunctionalFailure { get; init; } = "";
        public bool HasCertifiedReport => ReportPath is not null;
        public string? EvidenceArchivePath { get; init; }
        public string? EvidenceArchiveSha256 { get; init; }
        internal string? VerifiedReceiptSha256 { get; init; }
        internal string? VerifiedReportSha256 { get; init; }
        public string InspectionNumber => InspectionId.ToString("N");
        public string StartSourceLabel => StartSource switch
        {
            "PHYSICAL_START" => "实体按键",
            "SOFTWARE_START" => "界面按钮",
            _ => string.IsNullOrWhiteSpace(StartSource) ? "未记录" : StartSource
        };
    }

    private static string Field(JsonElement value, string name)
    {
        if (value.ValueKind != JsonValueKind.Object ||
            !value.TryGetProperty(name, out var child) ||
            child.ValueKind != JsonValueKind.String)
            return "";
        return child.GetString() ?? "";
    }

    /// <summary>
    /// Read actual parent Inspection receipts, not case-level SQLite rows.
    /// This query never repairs or promotes an incomplete attempt.
    /// </summary>
    public static IReadOnlyList<InspectionHistoryEntry> ReadHistory(
        string? dutSearch = null, int maxResults = 500, string? archiveRoot = null) =>
        ReadHistoryFromRoots(SearchRoots(archiveRoot), dutSearch, maxResults);

    internal static IReadOnlyList<InspectionHistoryEntry> ReadHistoryFromRoots(
        IReadOnlyList<string> archiveRoots, string? dutSearch = null,
        int maxResults = 500)
    {
        if (maxResults is < 1 or > 5000)
            throw new ArgumentOutOfRangeException(nameof(maxResults));
        var roots = archiveRoots.Where(Directory.Exists).ToArray();
        if (roots.Length == 0) return [];
        var results = new Dictionary<Guid, InspectionHistoryEntry>();
        var conflictingCertificates = new HashSet<Guid>();
        var filter = (dutSearch ?? "").Trim();
        foreach (var root in roots)
        foreach (var day in Directory.EnumerateDirectories(root)
            .OrderByDescending(x => Path.GetFileName(x), StringComparer.Ordinal))
        {
            if (!DateTime.TryParseExact(Path.GetFileName(day), "yyyyMMdd",
                System.Globalization.CultureInfo.InvariantCulture,
                System.Globalization.DateTimeStyles.None, out _))
                continue;
            foreach (var file in Directory.EnumerateFiles(day, "*.json",
                SearchOption.TopDirectoryOnly).Where(x =>
                    !x.EndsWith(".committed.json", StringComparison.OrdinalIgnoreCase)))
            {
                try
                {
                    var info = new FileInfo(file);
                    if (info.Length is < 2 or > 8_000_000) continue;
                    var receipt = ReadBoundedFile(file, 2, 8_000_000);
                    using var doc = JsonDocument.Parse(receipt,
                        new JsonDocumentOptions { MaxDepth = 32 });
                    var row = doc.RootElement;
                    if (Field(row, "Mode") != "PRODUCTION") continue;
                    if (!row.TryGetProperty("VerificationId", out var idField) ||
                        !idField.TryGetGuid(out var id) || id == Guid.Empty ||
                        !string.Equals(Path.GetFileNameWithoutExtension(file),
                            id.ToString("N"), StringComparison.OrdinalIgnoreCase))
                        continue;
                    var dut = Field(row, "DutSerial");
                    if (string.IsNullOrWhiteSpace(dut))
                        continue;
                    // The caller's search filter is applied only AFTER all
                    // copies sharing one immutable RunId have been compared.
                    // A conflicting certified ECU identity cannot be hidden
                    // simply by querying the first copy's barcode.
                    var started = row.GetProperty("StartedUtc").GetDateTimeOffset();
                    if (started.ToLocalTime().ToString("yyyyMMdd",
                        System.Globalization.CultureInfo.InvariantCulture) !=
                        Path.GetFileName(day))
                        continue;
                    DateTimeOffset? ended = null;
                    if (row.TryGetProperty("EndedUtc", out var endField) &&
                        endField.ValueKind == JsonValueKind.String)
                        ended = endField.GetDateTimeOffset();
                    var outcome = Field(row, "Outcome");
                    var html = Path.Combine(day, id.ToString("N") + ".html");
                    var marker = MarkerPath(day, id);
                    var hasMarker = File.Exists(marker);
                    var certified = false;
                    var certificateError = "";
                    string? receiptHash = null, reportHash = null, archiveHash = null;
                    if (ended.HasValue && hasMarker && File.Exists(html))
                    {
                        try
                        {
                            receiptHash = Sha(receipt);
                            reportHash = FileSha(html);
                            certified = VerifyTerminal(day, id, outcome,
                                receiptHash, reportHash, out archiveHash);
                        }
                        catch (Exception error) when (error is IOException or
                            UnauthorizedAccessException or JsonException or
                            InvalidDataException or ArgumentException or FormatException)
                        {
                            // A damaged ZIP or unreadable terminal marker is
                            // still an identifiable physical attempt. Never
                            // silently omit it from the station history.
                            certificateError = "检测归档无法校验：" + error.Message;
                        }
                    }
                    if (hasMarker && !certified && certificateError.Length == 0)
                        certificateError = "检测终态标记、HTML 或 ZIP 内容不一致。";
                    // Never derive a release verdict from the uncommitted JSON.
                    var verdict = certified ? outcome switch
                    {
                        "生产检测 PASS" => "PASS",
                        "生产检测 FAIL" => "FAIL",
                        _ => "未完成"
                    } : hasMarker ? "记录异常" : "未结案";
                    var cases = new List<InspectionCaseSummary>();
                    if (row.TryGetProperty("Cases", out var caseArray) &&
                        caseArray.ValueKind == JsonValueKind.Array)
                    {
                        foreach (var item in caseArray.EnumerateArray())
                        {
                            if (item.ValueKind != JsonValueKind.Object) continue;
                            cases.Add(new(Field(item, "Name"), Field(item, "Verdict"),
                                Field(item, "RunId"), Field(item, "ReportFile")));
                        }
                    }
                    if (row.TryGetProperty("PlannedCases", out var planned) &&
                        planned.ValueKind == JsonValueKind.Array)
                    {
                        var ordered = planned.EnumerateArray().ToArray();
                        for (var i = cases.Count; i < ordered.Length; i++)
                            if (ordered[i].ValueKind == JsonValueKind.String)
                                cases.Add(new(
                                    ordered[i].GetString() ?? "", "NotRun", "", ""));
                    }
                    var events = new List<string>();
                    if (row.TryGetProperty("ObservedEvents", out var eventArray) &&
                        eventArray.ValueKind == JsonValueKind.Array)
                    {
                        foreach (var item in eventArray.EnumerateArray())
                            if (item.ValueKind == JsonValueKind.String)
                                events.Add(item.GetString() ?? "");
                    }
                    var entry = new InspectionHistoryEntry(id, dut, started, ended, verdict,
                        Field(row, "ProjectName"), Field(row, "ProjectPath"),
                        Field(row, "FlashState"),
                        certificateError.Length == 0 ? Field(row, "Error") :
                            certificateError,
                        cases, events, file, certified ? html : null,
                        Field(row, "StartSource"))
                    {
                        // A schema-1 incomplete receipt has no certified ZIP,
                        // even if an uncommitted draft ZIP happens to exist.
                        EvidenceArchivePath = certified && archiveHash is not null
                            ? ArchivePath(day, id) : null,
                        EvidenceArchiveSha256 = certified ? archiveHash : null,
                        VerifiedReceiptSha256 = certified ? receiptHash : null,
                        VerifiedReportSha256 = certified ? reportHash : null,
                        InterruptionStage = Field(row, "InterruptionStage"),
                        StationDisposition = Field(row, "StationDisposition"),
                        FunctionalFailure = Field(row, "FunctionalFailure")
                    };
                    if (conflictingCertificates.Contains(id)) continue;
                    if (!results.TryGetValue(id, out var previous))
                    {
                        results.Add(id, entry);
                    }
                    else if (entry.HasCertifiedReport && previous.HasCertifiedReport)
                    {
                        // Two immutable terminal markers for the same physical
                        // run must identify the same original receipt. Conflicting
                        // copies are corrupt, never whichever file was read first.
                        if (entry.Result != previous.Result ||
                            entry.DutSerial != previous.DutSerial ||
                            entry.VerifiedReceiptSha256 != previous.VerifiedReceiptSha256 ||
                            entry.VerifiedReportSha256 != previous.VerifiedReportSha256 ||
                            !string.Equals(entry.EvidenceArchiveSha256,
                                previous.EvidenceArchiveSha256,
                                StringComparison.OrdinalIgnoreCase))
                        {
                            conflictingCertificates.Add(id);
                            results[id] = previous with
                            {
                                Result = "记录异常",
                                ReportPath = null,
                                EvidenceArchivePath = null,
                                EvidenceArchiveSha256 = null,
                                VerifiedReceiptSha256 = null,
                                VerifiedReportSha256 = null,
                                Error = "同一检测记录在不同保存位置存在冲突，不能确认正式结果。"
                            };
                        }
                    }
                    else if (entry.HasCertifiedReport ||
                             !previous.HasCertifiedReport &&
                             previous.EndedUtc is null && entry.EndedUtc.HasValue)
                    {
                        // Prefer an authenticated terminal result, otherwise a
                        // later completed snapshot over a still-active copy.
                        results[id] = entry;
                    }
                }
                catch (Exception error) when (error is IOException or
                    UnauthorizedAccessException or JsonException or
                    InvalidDataException or ArgumentException or
                    FormatException or InvalidOperationException or
                    KeyNotFoundException)
                {
                    // A broken receipt must never be promoted to a finished
                    // production result; daily aggregate already counts anomalies.
                    System.Diagnostics.Trace.TraceWarning(
                        "Inspection history omitted unreadable file: " + error.Message);
                }
            }
        }
        return results.Values
            .Where(x => filter.Length == 0 ||
                x.DutSerial.Contains(filter, StringComparison.OrdinalIgnoreCase))
            .OrderByDescending(x => x.StartedUtc)
            .Take(maxResults).ToArray();
    }
}
