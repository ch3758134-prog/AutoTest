using System.IO;
using System.Security.Cryptography;
using System.Text.Json;

namespace AutoTest.Desktop.Shell;

/// <summary>
/// A station-owned parent Inspection is ONE physical attempt, not a TEST case.
/// A terminal PASS/FAIL is never published merely because a report or JSON was
/// written. The final marker is committed LAST and binds BOTH verified bytes.
/// Missing markers (including power loss between writes) are not successful runs.
/// </summary>
public static class ProductionInspectionArchive
{
    public static string Root => Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
        "AutoTest", "records", "inspections");

    public static string FolderFor(DateTimeOffset startedUtc, string? root = null) =>
        Path.Combine(root ?? Root, startedUtc.ToLocalTime().ToString("yyyyMMdd",
            System.Globalization.CultureInfo.InvariantCulture));

    private sealed record TerminalCommit(int SchemaVersion, Guid VerificationId,
        string Outcome, string ReceiptSha256, string HtmlSha256);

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

    private static string Sha(byte[] bytes) =>
        Convert.ToHexString(SHA256.HashData(bytes));

    /// <summary>
    /// Called only after the complete parent JSON and human-readable report
    /// have both been written and verified. The marker is the final durable
    /// publication boundary; no prior intermediate file is a production PASS.
    /// </summary>
    public static void CommitTerminal(DateTimeOffset startedUtc, Guid runId,
        string terminalOutcome, string? root = null)
    {
        if (runId == Guid.Empty || string.IsNullOrWhiteSpace(terminalOutcome) ||
            terminalOutcome == "执行中")
            throw new InvalidDataException("本次正式检测尚未形成终态，禁止归档提交。");
        var folder = FolderFor(startedUtc, root);
        var receiptPath = Path.Combine(folder, runId.ToString("N") + ".json");
        var htmlPath = Path.Combine(folder, runId.ToString("N") + ".html");
        var json = File.ReadAllBytes(receiptPath);
        var html = File.ReadAllBytes(htmlPath);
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
        if (html.Length == 0)
            throw new InvalidDataException("单台正式检测 HTML 报告为空，禁止提交。");
        var commit = new TerminalCommit(1, runId, terminalOutcome,
            Sha(json), Sha(html));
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
            File.Move(temp, marker);
            if (!VerifyTerminal(folder, runId, terminalOutcome,
                    Sha(json), Sha(html)))
                throw new IOException("正式检测终态回执写入后校验失败，禁止发布结果。");
        }
        finally { if (File.Exists(temp)) File.Delete(temp); }
    }

    private static bool VerifyTerminal(string folder, Guid id, string outcome,
        string receiptSha, string htmlSha)
    {
        var path = MarkerPath(folder, id);
        if (!File.Exists(path)) return false;
        var data = File.ReadAllBytes(path);
        if (data.Length is < 1 or > 8192) return false;
        var saved = JsonSerializer.Deserialize<TerminalCommit>(data);
        return saved is { SchemaVersion: 1 } &&
               saved.VerificationId == id && saved.Outcome == outcome &&
               string.Equals(saved.ReceiptSha256, receiptSha,
                   StringComparison.OrdinalIgnoreCase) &&
               string.Equals(saved.HtmlSha256, htmlSha,
                   StringComparison.OrdinalIgnoreCase);
    }

    public static DaySummary ReadDay(DateTime? localDate = null,
        string? archiveRoot = null)
    {
        var today = (localDate ?? DateTime.Today).Date;
        var folder = Path.Combine(archiveRoot ?? Root,
            today.ToString("yyyyMMdd",
                System.Globalization.CultureInfo.InvariantCulture));
        if (!Directory.Exists(folder)) return new(0, 0, 0, 0, 0);
        var passed = 0;
        var failed = 0;
        var incomplete = 0;
        var active = 0;
        var corrupt = 0;
        var seen = new HashSet<Guid>();
        var uniqueDuts = new HashSet<string>(StringComparer.Ordinal);
        foreach (var path in Directory.EnumerateFiles(folder, "*.json",
                     SearchOption.TopDirectoryOnly)
                 .Where(x => !x.EndsWith(".committed.json",
                     StringComparison.OrdinalIgnoreCase)))
        {
            try
            {
                var file = new FileInfo(path);
                if (file.Length is < 2 or > 8_000_000)
                {
                    corrupt++;
                    continue;
                }
                var receipt = File.ReadAllBytes(path);
                using var document = JsonDocument.Parse(receipt,
                    new JsonDocumentOptions { MaxDepth = 24 });
                var data = document.RootElement;
                if (data.GetProperty("Mode").GetString() != "PRODUCTION")
                    continue;
                var run = data.GetProperty("VerificationId").GetGuid();
                if (run == Guid.Empty || !seen.Add(run) ||
                    !string.Equals(Path.GetFileNameWithoutExtension(path),
                        run.ToString("N"), StringComparison.OrdinalIgnoreCase))
                {
                    corrupt++;
                    continue;
                }
                if (data.GetProperty("StartedUtc").GetDateTimeOffset()
                        .ToLocalTime().Date != today)
                {
                    corrupt++;
                    continue;
                }
                if (data.GetProperty("EndedUtc").ValueKind == JsonValueKind.Null)
                {
                    active++;
                    continue;
                }
                var dut = data.GetProperty("DutSerial").GetString();
                if (string.IsNullOrWhiteSpace(dut))
                {
                    corrupt++;
                    continue;
                }
                var outcome = data.GetProperty("Outcome").GetString() ?? "";
                var htmlPath = Path.Combine(folder, run.ToString("N") + ".html");
                // An interrupted two-file write is INCOMPLETE, even if a
                // candidate PASS appeared in the JSON before the crash.
                if (!File.Exists(MarkerPath(folder, run)))
                {
                    incomplete++;
                    uniqueDuts.Add(dut);
                    continue;
                }
                if (!File.Exists(htmlPath) || !VerifyTerminal(folder, run, outcome,
                        Sha(receipt), Sha(File.ReadAllBytes(htmlPath))))
                {
                    corrupt++;
                    continue;
                }
                uniqueDuts.Add(dut);
                switch (outcome)
                {
                    case "生产检测 PASS": passed++; break;
                    case "生产检测 FAIL": failed++; break;
                    default: incomplete++; break;
                }
            }
            catch (Exception e) when (e is IOException or JsonException or
                                       FormatException or KeyNotFoundException or
                                       InvalidOperationException or UnauthorizedAccessException)
            {
                corrupt++;
            }
        }
        return new(passed, failed, incomplete, active, corrupt)
        {
            DistinctDutCount = uniqueDuts.Count
        };
    }
}
