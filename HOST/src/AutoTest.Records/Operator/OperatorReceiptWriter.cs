using System.IO;
using System.Security.Cryptography;
using System.Text.Json;

namespace AutoTest.Records.Operator;

/// <summary>
/// Station-owned, immutable parent outcome data shared by production and
/// engineering full-cycle validation. No WPF, USB, TEST editor or scanner
/// control in the record module.
/// </summary>
    public sealed record RealOperatorJudgementEvidence(string Item, string Status,
        string Expected, string Actual, string Detail);
    public sealed record RealOperatorCaseEvidence(string Name, Guid RunId,
        string Verdict, string ReportFile)
    {
        public IReadOnlyList<RealOperatorJudgementEvidence> Findings { get; init; } =
            Array.Empty<RealOperatorJudgementEvidence>();
    }
    public sealed record RealOperatorRunReceipt(Guid VerificationId, string Mode,
        DateTimeOffset StartedUtc, DateTimeOffset? EndedUtc,
        string DutSerial, Guid ScanObservation,
        string ScannerPort, string ProjectPath, string PreparationFingerprint,
        string FirmwareSha256, string UsbIdentity, long UsbEpoch,
        string FlashState, IReadOnlyList<RealOperatorCaseEvidence> Cases,
        string Outcome, string? Error, IReadOnlyList<string> ObservedEvents,
        long EventCount, long EventsEvictedFromLiveView, string ProjectName,
        string StartSource)
    {
        // Frozen authored case order of the DUT. Execution evidence remains in
        // Cases; cases not reached by an interrupted run must not disappear.
        public IReadOnlyList<string> PlannedCases { get; init; } = Array.Empty<string>();
        public string InterruptionStage { get; init; } = "";
        public string InterruptionReason { get; init; } = "";
        public string StationDisposition { get; init; } = "";
        public string FunctionalFailure { get; init; } = "";
    }


public static class InspectionRecordPaths
{
    // One PC, one physical station: saving a parent receipt and publishing
    // its terminal certificate share ONE process-local transaction boundary.
    // This closes the gap between RequireUncommitted and File.Move when an
    // asynchronous UI save races with final evidence sealing.
    internal static readonly object TerminalPublicationGate = new();
    public static string Root => InspectionOutputStorage.ProductionRoot;

    public static string FolderFor(DateTimeOffset startedUtc, string? root = null) =>
        Path.Combine(root ?? Root, startedUtc.ToLocalTime().ToString("yyyyMMdd",
            System.Globalization.CultureInfo.InvariantCulture));
}

/// <summary>
/// Canonical writer of one parent inspection JSON and human-readable HTML.
/// A production verdict becomes certified only when the existing archive
/// finalizer commits its terminal marker after all evidence is durable.
/// </summary>
public static class OperatorReceiptWriter
{
    // The terminal marker certifies the exact JSON and HTML bytes. Once
    // published, an asynchronous UI notification or a second writer must not
    // silently overwrite either file and invalidate the inspection verdict.
    private static void RequireUncommitted(RealOperatorRunReceipt receipt, string folder)
    {
        if (receipt.Mode == "PRODUCTION" &&
            File.Exists(Path.Combine(folder,
                receipt.VerificationId.ToString("N") + ".committed.json")))
            throw new IOException("本次检测已正式归档，不能修改检测记录或报告。");
    }

    public static void SaveJson(string root, RealOperatorRunReceipt receipt)
    {
        lock (InspectionRecordPaths.TerminalPublicationGate)
            SaveJsonCore(root, receipt);
    }

    private static void SaveJsonCore(string root, RealOperatorRunReceipt receipt)
    {
        var folder = receipt.Mode == "PRODUCTION"
            ? InspectionRecordPaths.FolderFor(receipt.StartedUtc, root)
            : Path.Combine(root, "test-records", "operator-verifications");
        Directory.CreateDirectory(folder);
        RequireUncommitted(receipt, folder);
        var file = Path.Combine(folder, receipt.VerificationId.ToString("N") + ".json");
        var temp = file + "." + Guid.NewGuid().ToString("N") + ".tmp";
        try
        {
            var bytes = JsonSerializer.SerializeToUtf8Bytes(receipt,
                new JsonSerializerOptions { WriteIndented = true });
            // This is the same parent JSON admission limit used by history
            // and the formal terminal verifier. Never publish a file that
            // the inspection history cannot subsequently read.
            if (bytes.Length is < 2 or > 8_000_000)
                throw new InvalidDataException(
                    "本次检测汇总数据超过记录大小上限，无法作为正式记录保存。");
            using (var stream = new FileStream(temp, FileMode.CreateNew,
                FileAccess.Write, FileShare.None, 65536,
                FileOptions.WriteThrough))
            {
                stream.Write(bytes);
                stream.Flush(flushToDisk: true);
            }
            // A marker could have been committed while the temporary snapshot
            // was being written; reject a late replacement of certified bytes.
            RequireUncommitted(receipt, folder);
            // Each pre-terminal revision replaces the last coherent snapshot.
            File.Move(temp, file, overwrite: true);
            using var verification = File.OpenRead(file);
            if (verification.Length != bytes.Length ||
                !SHA256.HashData(verification).AsSpan().SequenceEqual(
                    SHA256.HashData(bytes)))
                throw new IOException("本次工程实测汇总写入后 SHA256 回读不一致。");
        }
        finally { if (File.Exists(temp)) File.Delete(temp); }
    }

    /// <summary>
    /// An inspection report is a human-readable RESULT, never a raw event dump.
    /// Complete CAN and occurrence evidence is stored in the sibling ZIP archive.
    /// </summary>
    public static string SaveHtml(
        string root, RealOperatorRunReceipt receipt)
    {
        lock (InspectionRecordPaths.TerminalPublicationGate)
            return SaveHtmlCore(root, receipt);
    }

    private static string SaveHtmlCore(
        string root, RealOperatorRunReceipt receipt)
    {
        var folder = receipt.Mode == "PRODUCTION"
            ? InspectionRecordPaths.FolderFor(receipt.StartedUtc, root)
            : Path.Combine(root, "test-records", "operator-verifications");
        Directory.CreateDirectory(folder);
        RequireUncommitted(receipt, folder);
        var path = Path.Combine(folder, receipt.VerificationId.ToString("N") + ".html");
        static string H(string? value) =>
            System.Net.WebUtility.HtmlEncode(value ?? "");
        static string CaseVerdict(string verdict) => verdict switch
        {
            "Passed" => "通过",
            "Failed" => "不通过",
            "CompletedNoAssertion" => "动作完成（无功能判定）",
            "Inconclusive" => "未得结论",
            "Aborted" => "已停止",
            "NotRun" => "未执行",
            _ => "执行异常"
        };

        var formal = receipt.Mode == "PRODUCTION";
        var passed = receipt.Outcome == "生产检测 PASS";
        var failed = receipt.Outcome == "生产检测 FAIL";
        var verdict = passed ? "PASS" : failed ? "FAIL" : "未完成";
        // This is attempt coverage, not the number of PASS results.
        // Device errors and operator aborts reached a real TEST case and
        // remain visible here, even though neither was completed normally.
        var executed = receipt.Cases.Count(x => x.Verdict != "NotRun");
        var html = new System.Text.StringBuilder(4096);
        html.Append("""
<!DOCTYPE html><html lang="zh-CN"><head><meta charset="utf-8">
<meta name="viewport" content="width=device-width,initial-scale=1">
<title>ECU 检测报告</title><style>
*{box-sizing:border-box}body{margin:0;background:#f5f7fa;color:#23384a;
font:14px/1.7 "Microsoft YaHei UI","Microsoft YaHei",sans-serif}
main{max-width:930px;margin:28px auto;padding:38px 46px;background:white;
box-shadow:0 2px 16px #14283b14}
h1{font-size:25px;margin:0}h2{font-size:17px;margin:28px 0 10px}
.small{font-size:12px;color:#748597}.head{display:flex;justify-content:space-between;
gap:20px;align-items:center;border-bottom:1px solid #e3e9ef;padding-bottom:20px}
.verdict{font-size:34px;font-weight:800} .ok{color:#177a51}.bad{color:#bd3f43}
.meta{display:grid;grid-template-columns:140px 1fr;gap:5px 16px;margin:18px 0}
dt{color:#697f92}dd{margin:0;overflow-wrap:anywhere}
table{width:100%;border-collapse:collapse}th{text-align:left;background:#f1f5f8;
color:#536b80;font-weight:600}td,th{padding:11px 13px;border-bottom:1px solid #e8eef3}
.note{border-left:3px solid #d29a40;padding:10px 13px;background:#fff8ea;
white-space:pre-wrap;overflow-wrap:anywhere}
.measure{margin:8px 0 0 0;padding:8px 12px;background:#f7f9fb}
.measure strong{display:block} .measure span{display:block;color:#536b80}
footer{margin-top:28px;border-top:1px solid #e4ebf1;padding-top:14px;color:#748597;
font-size:12px}details{margin-top:14px;color:#667b8e}
@media print{body{background:white}main{margin:0;box-shadow:none;padding:12px 18px}
details{display:none}} 
</style></head><body><main>
""");
        html.Append("<div class=\"head\"><div><h1>")
            .Append(formal ? "ECU 出厂检测报告" : "ECU 工程验证报告")
            .Append("</h1><div class=\"small\">单台 ECU · 单次检测</div></div><div class=\"verdict ")
            .Append(passed ? "ok" : "bad").Append("\">")
            .Append(verdict).Append("</div></div>");
        void Pair(string label, string? value) =>
            html.Append("<dt>").Append(H(label)).Append("</dt><dd>")
                .Append(H(value)).Append("</dd>");
        html.Append("<dl class=\"meta\">");
        Pair("ECU 编号", receipt.DutSerial);
        Pair("检测工程", receipt.ProjectName);
        Pair("检测时间", receipt.StartedUtc.ToLocalTime().ToString("yyyy-MM-dd HH:mm:ss"));
        Pair("完成时间", receipt.EndedUtc?.ToLocalTime()
            .ToString("yyyy-MM-dd HH:mm:ss") ?? "未结束");
        Pair("检测结论", verdict);
        var totalPlanned = Math.Max(receipt.Cases.Count, receipt.PlannedCases.Count);
        Pair("测试项目", executed + " / " + totalPlanned + " 项已执行");
        Pair("烧录情况", receipt.FlashState.Contains("烧录完成", StringComparison.Ordinal)
            ? "烧录完成" : receipt.FlashState);
        if (!string.IsNullOrWhiteSpace(receipt.InterruptionStage))
            Pair("中断位置", receipt.InterruptionStage);
        if (!string.IsNullOrWhiteSpace(receipt.StationDisposition))
            Pair("工位收尾", receipt.StationDisposition);
        html.Append("</dl>");

        // A later stop or archive failure must not erase an already recorded
        // functional mismatch. The overall verdict remains uncompleted.
        if (!string.IsNullOrWhiteSpace(receipt.FunctionalFailure))
            html.Append("<h2>首项功能不符合</h2><p class=\"note\">")
                .Append(H(receipt.FunctionalFailure)).Append("</p>");

        if (!string.IsNullOrWhiteSpace(receipt.Error))
            html.Append("<h2>异常说明</h2><p class=\"note\">")
                .Append(H(receipt.Error)).Append("</p>");

        html.Append("<h2>检测项目与判定</h2><table><thead><tr>")
            .Append("<th style=\"width:60px\">序号</th><th>检测项目</th>")
            .Append("<th style=\"width:190px\">结果</th></tr></thead><tbody>");
        for (var index = 0; index < totalPlanned; index++)
        {
            var executedCase = index < receipt.Cases.Count ? receipt.Cases[index] : null;
            var name = executedCase?.Name ??
                (index < receipt.PlannedCases.Count ? receipt.PlannedCases[index] : "");
            html.Append("<tr><td>").Append(index + 1).Append("</td><td>")
                .Append(H(name)).Append("</td><td>")
                .Append(executedCase is null ? "未执行" : H(CaseVerdict(executedCase.Verdict)))
                .Append("</td></tr>");
        }
        html.Append("</tbody></table>");

        foreach (var item in receipt.Cases.Where(x =>
                     x.Verdict is "Failed" or
                         "Inconclusive" or
                         "Error" or "Aborted"))
        {
            html.Append("<h2>").Append(H(item.Name)).Append(" · ")
                .Append(H(CaseVerdict(item.Verdict))).Append("</h2>");
            var noteworthy = item.Findings.Where(x =>
                x.Status is not ("已完成" or "已跳过" or "条件不成立"))
                .Take(8).ToArray();
            if (noteworthy.Length == 0)
                noteworthy = item.Findings.Take(5).ToArray();
            if (noteworthy.Length == 0)
                html.Append("<p>此用例未生成可直接展示的异常测量项，请查看完整档案。</p>");
            foreach (var finding in noteworthy)
            {
                html.Append("<div class=\"measure\"><strong>")
                    .Append(H(finding.Item)).Append(" · ")
                    .Append(H(finding.Status)).Append("</strong>");
                if (!string.IsNullOrWhiteSpace(finding.Actual))
                    html.Append("<span>实测：").Append(H(finding.Actual)).Append("</span>");
                if (!string.IsNullOrWhiteSpace(finding.Expected))
                    html.Append("<span>要求：").Append(H(finding.Expected)).Append("</span>");
                if (!string.IsNullOrWhiteSpace(finding.Detail))
                    html.Append("<span>").Append(H(finding.Detail)).Append("</span>");
                html.Append("</div>");
            }
        }
        html.Append("<footer>报告仅呈现检测结论及关键异常。")
            .Append(formal
                ? "完整步骤、CAN 通信和本次资源快照可从检测记录导出。"
                : "工程试运行记录不作为出厂放行依据；详细信息见检测记录。")
            .Append("<details><summary>检测追溯信息</summary><div>")
            .Append("记录 ID：").Append(H(receipt.VerificationId.ToString("D")))
            .Append("</div><div>启动方式：")
            .Append(H(receipt.StartSource == "PHYSICAL_START" ? "实体绿色按键" :
                receipt.StartSource == "SOFTWARE_START" ? "软件开始" : "工程启动"))
            .Append("</div></details></footer></main></body></html>");

        // The production ZIP verifier accepts at most 64 MiB of a
        // structured HTML report. Do not publish a report the same run can
        // never archive, or leave an oversized partial result on disk.
        var reportBytes = System.Text.Encoding.UTF8.GetBytes(html.ToString());
        if (reportBytes.Length is < 32 or > 64 * 1024 * 1024)
            throw new InvalidDataException(
                "检测报告大小异常，无法保存为可归档的正式记录。");
        var temp = path + "." + Guid.NewGuid().ToString("N") + ".tmp";
        try
        {
            using (var stream = new FileStream(temp, FileMode.CreateNew,
                FileAccess.Write, FileShare.None, 65536,
                FileOptions.WriteThrough))
            {
                stream.Write(reportBytes);
                stream.Flush(flushToDisk: true);
            }
            RequireUncommitted(receipt, folder);
            File.Move(temp, path, overwrite: true);
            // The parent's JSON and HTML are the exact bytes certified by
            // the final marker. Detect a damaged HTML write now, not after
            // the fixture has already released and the ZIP is assembled.
            using var verification = File.OpenRead(path);
            if (verification.Length != reportBytes.Length ||
                !SHA256.HashData(verification).AsSpan().SequenceEqual(
                    SHA256.HashData(reportBytes)))
                throw new IOException("本次检测报告写入后 SHA256 回读不一致。");
        }
        finally { if (File.Exists(temp)) File.Delete(temp); }
        return path;
    }

}
