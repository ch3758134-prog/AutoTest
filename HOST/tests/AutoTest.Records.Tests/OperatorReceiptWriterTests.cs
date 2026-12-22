using System.Text.Json;
using AutoTest.Records.Operator;
using Xunit;

namespace AutoTest.Records.Tests;

/// <summary>
/// Pure file/report contract. Test data does not assert an ECU production PASS.
/// </summary>
public sealed class OperatorReceiptWriterTests
{
    [Fact]
    public void ParentReceiptAndHtmlShareOneIdentityAndPreserveRealResultFields()
    {
        var root = Path.Combine(Path.GetTempPath(),
            "autotest-receipt-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(root);
        try
        {
            var inspection = Guid.NewGuid();
            var caseEvidence = new RealOperatorCaseEvidence(
                "静态驻车 <验证>", Guid.NewGuid(), "Failed", "case.json")
            {
                Findings =
                [
                    new RealOperatorJudgementEvidence(
                        "KeyStat", "条件不成立", "== 2", "1", "实测不符合期望")
                ]
            };
            var now = DateTimeOffset.UtcNow;
            var receipt = new RealOperatorRunReceipt(
                inspection, "ENGINEERING_VERIFICATION", now, now,
                "HYDEPB-0001", Guid.NewGuid(), "SCANNER", "project.autotest",
                "fingerprint", "firmware", "usb", 1,
                "烧录完成", [caseEvidence], "工程验证 FAIL", "信号不符合条件",
                ["CAN RX 0x702"], 1, 0, "HydEPB", "SOFTWARE_START")
            {
                PlannedCases = ["静态驻车 <验证>", "电机电流检测", "整组收尾"],
                InterruptionStage = "TEST · 第 1 项 静态驻车",
                InterruptionReason = "信号不符合条件",
                StationDisposition = "IGN OFF 主控回读已确认；夹具释放指令已回读",
                FunctionalFailure = "静态驻车 <验证>：实测不符合期望"
            };

            OperatorReceiptWriter.SaveJson(root, receipt);
            var htmlPath = OperatorReceiptWriter.SaveHtml(root, receipt);
            var folder = Path.Combine(root, "test-records", "operator-verifications");
            var jsonPath = Path.Combine(folder, inspection.ToString("N") + ".json");
            Assert.True(File.Exists(jsonPath));
            Assert.Equal(Path.Combine(folder, inspection.ToString("N") + ".html"),
                htmlPath);

            using var saved = JsonDocument.Parse(File.ReadAllBytes(jsonPath));
            var parsed = saved.RootElement;
            Assert.Equal(inspection, parsed.GetProperty("VerificationId").GetGuid());
            Assert.Equal("HYDEPB-0001", parsed.GetProperty("DutSerial").GetString());
            Assert.Equal("TEST · 第 1 项 静态驻车",
                parsed.GetProperty("InterruptionStage").GetString());
            Assert.Equal("Failed", parsed.GetProperty("Cases")[0]
                .GetProperty("Verdict").GetString());
            Assert.Equal("1", parsed.GetProperty("Cases")[0]
                .GetProperty("Findings")[0].GetProperty("Actual").GetString());

            var html = File.ReadAllText(htmlPath);
            var htmlBytes = File.ReadAllBytes(htmlPath);
            Assert.Equal(System.Text.Encoding.UTF8.GetBytes(html), htmlBytes);
            Assert.False(htmlBytes.AsSpan().StartsWith(
                System.Text.Encoding.UTF8.GetPreamble()));
            Assert.Empty(Directory.GetFiles(folder, "*.tmp"));
            Assert.Contains("ECU 工程验证报告", html);
            Assert.Contains("静态驻车 &lt;验证&gt;", html);
            Assert.Contains("实测：1", html);
            // A completed FAIL must count as an executed test case, not be
            // incorrectly reported as 0/1 completed.
            Assert.Contains("1 / 3 项已执行", html);
            Assert.Contains("工位收尾", html);
            Assert.Contains("IGN OFF 主控回读已确认", html);
            Assert.Contains("电机电流检测", html);
            Assert.Contains("整组收尾", html);
            Assert.Contains("未执行", html);
            Assert.DoesNotContain("生产检测 PASS", html);
        }
        finally { Directory.Delete(root, recursive: true); }
    }

    [Fact]
    public void ReportCountsAttemptedErrorAndAbortedCasesWithoutClaimingTheyPassed()
    {
        var root = Path.Combine(Path.GetTempPath(),
            "autotest-incomplete-run-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(root);
        try
        {
            var started = DateTimeOffset.UtcNow;
            var receipt = new RealOperatorRunReceipt(
                Guid.NewGuid(), "ENGINEERING_VERIFICATION", started, started.AddSeconds(2),
                "HYDEPB-FAULT", Guid.NewGuid(), "SCANNER", "project.autotest",
                "preparation", "firmware", "USB", 1,
                "未完成", [
                    new RealOperatorCaseEvidence("CAN 设备", Guid.NewGuid(), "Error", "error.html"),
                    new RealOperatorCaseEvidence("按键中止", Guid.NewGuid(), "Aborted", "abort.html")
                ], "执行异常，检测未完成", "USB 异常", [], 0, 0,
                "HydEPB", "SOFTWARE_START")
            {
                PlannedCases = ["CAN 设备", "按键中止", "未执行用例"],
                FunctionalFailure = "此前用例的实测电流不符合期望"
            };
            var html = File.ReadAllText(OperatorReceiptWriter.SaveHtml(root, receipt));
            Assert.Contains("2 / 3 项已执行", html);
            Assert.Contains("CAN 设备", html);
            Assert.Contains("按键中止", html);
            Assert.Contains("执行异常", html);
            Assert.Contains("已停止", html);
            Assert.Contains("未执行用例", html);
            Assert.Contains("此前用例的实测电流不符合期望", html);
            Assert.DoesNotContain("<div class=\"verdict ok\">PASS</div>", html);
        }
        finally
        {
            Directory.Delete(root, recursive: true);
        }
    }

    [Fact]
    public void InspectionDayPathAndEngineeringRecordPathRemainSeparate()
    {
        var root = Path.Combine(Path.GetTempPath(), "autotest-archive");
        var started = new DateTimeOffset(2026, 12, 8, 8, 0, 0, TimeSpan.Zero);
        Assert.Equal(Path.Combine(root,
            started.ToLocalTime().ToString("yyyyMMdd",
                System.Globalization.CultureInfo.InvariantCulture)),
            InspectionRecordPaths.FolderFor(started, root));
    }

    [Fact]
    public void OversizedParentReceiptNeverLeavesAnUnreadableProductionJson()
    {
        var root = Path.Combine(Path.GetTempPath(),
            "autotest-parent-limit-" + Guid.NewGuid().ToString("N"));
        var now = DateTimeOffset.UtcNow;
        var id = Guid.NewGuid();
        var receipt = new RealOperatorRunReceipt(
            id, "PRODUCTION", now, now,
            "HYDEPB-BIG", Guid.NewGuid(), "SCANNER", "project.autotest",
            "fingerprint", "firmware", "USB", 1,
            "烧录完成", [], "检测未完成", new string('A', 8_000_000),
            [], 0, 0, "HydEPB", "SOFTWARE_START");
        try
        {
            Assert.Throws<InvalidDataException>(() =>
                OperatorReceiptWriter.SaveJson(root, receipt));
            var path = Path.Combine(
                InspectionRecordPaths.FolderFor(now, root),
                id.ToString("N") + ".json");
            Assert.False(File.Exists(path));
        }
        finally
        {
            if (Directory.Exists(root)) Directory.Delete(root, recursive: true);
        }
    }

    [Fact]
    public async Task ConcurrentReceiptSaveAndTerminalCommitCannotInvalidateMarker()
    {
        var root = Path.Combine(Path.GetTempPath(),
            "autotest-commit-race-" + Guid.NewGuid().ToString("N"));
        var started = DateTimeOffset.UtcNow;
        var id = Guid.NewGuid();
        var receipt = new RealOperatorRunReceipt(
            id, "PRODUCTION", started, started.AddSeconds(1),
            "ECU-CERTIFIED-STOP", Guid.NewGuid(), "HID:scanner",
            "project.autotest", "frozen", "not-flashed", "USB", 1,
            "未执行", [], "检测未完成", "记录收尾检查", [],
            0, 0, "HydEPB", "SOFTWARE_START");
        try
        {
            OperatorReceiptWriter.SaveJson(root, receipt);
            OperatorReceiptWriter.SaveHtml(root, receipt);
            using var release = new ManualResetEventSlim();
            var lateWriters = Enumerable.Range(0, 12).Select(i =>
                Task.Run(() =>
                {
                    release.Wait();
                    try
                    {
                        OperatorReceiptWriter.SaveJson(root,
                            receipt with { Error = "同时到达的界面快照 " + i });
                    }
                    catch (IOException)
                    {
                        // Expected if the immutable terminal marker won.
                    }
                })).ToArray();
            var sealing = Task.Run(() =>
            {
                release.Wait();
                ProductionInspectionArchive.CommitTerminal(
                    started, id, receipt.Outcome, root, requireArchive: false);
            });
            release.Set();
            await Task.WhenAll(lateWriters.Append(sealing));

            var history = Assert.Single(ProductionInspectionArchive.ReadHistory(
                "ECU-CERTIFIED-STOP", 10, root));
            Assert.Equal("未完成", history.Result);
            Assert.Equal(id, history.InspectionId);
            Assert.Throws<IOException>(() => OperatorReceiptWriter.SaveJson(
                root, receipt with { Error = "认证后不得更新" }));
        }
        finally
        {
            if (Directory.Exists(root)) Directory.Delete(root, recursive: true);
        }
    }

    [Fact]
    public void FailedArchiveRetractsUncommittedCandidatePassFromBothParentFiles()
    {
        var root = Path.Combine(Path.GetTempPath(),
            "autotest-candidate-retract-" + Guid.NewGuid().ToString("N"));
        var started = DateTimeOffset.UtcNow;
        var id = Guid.NewGuid();
        var candidate = new RealOperatorRunReceipt(
            id, "PRODUCTION", started, started.AddSeconds(5),
            "HYDEPB-RETRACT", Guid.NewGuid(), "HID:scanner",
            "project.autotest", "frozen", "firmware", "USB", 1,
            "烧录完成", [], "生产检测 PASS", null, [], 0, 0,
            "HydEPB", "SOFTWARE_START");
        try
        {
            OperatorReceiptWriter.SaveJson(root, candidate);
            var html = OperatorReceiptWriter.SaveHtml(root, candidate);
            Assert.Contains("class=\"verdict ok\">PASS", File.ReadAllText(html));

            var incomplete = candidate with
            {
                Outcome = "检测记录或报告归档失败",
                Error = "ZIP 校验失败，不能放行",
                InterruptionStage = "归档"
            };
            OperatorReceiptWriter.SaveJson(root, incomplete);
            OperatorReceiptWriter.SaveHtml(root, incomplete);
            using (var saved = JsonDocument.Parse(File.ReadAllBytes(Path.Combine(
                       InspectionRecordPaths.FolderFor(started, root),
                       id.ToString("N") + ".json"))))
                Assert.Equal(incomplete.Outcome,
                    saved.RootElement.GetProperty("Outcome").GetString());

            var updated = File.ReadAllText(html);
            Assert.Contains("未完成", updated);
            Assert.Contains("ZIP 校验失败，不能放行", updated);
            Assert.DoesNotContain("class=\"verdict ok\">PASS", updated);
            ProductionInspectionArchive.CommitTerminal(started, id,
                incomplete.Outcome, root, requireArchive: false);
            var history = Assert.Single(ProductionInspectionArchive.ReadHistory(
                "HYDEPB-RETRACT", 10, root));
            Assert.NotEqual("生产检测 PASS", history.Result);
        }
        finally
        {
            if (Directory.Exists(root)) Directory.Delete(root, recursive: true);
        }
    }

    [Fact]
    public void CommittedIncompleteProductionReceiptAndHtmlCannotBeOverwritten()
    {
        var root = Path.Combine(Path.GetTempPath(),
            "autotest-committed-receipt-" + Guid.NewGuid().ToString("N"));
        var started = DateTimeOffset.Now;
        var id = Guid.NewGuid();
        var receipt = new RealOperatorRunReceipt(
            id, "PRODUCTION", started, started.AddSeconds(5),
            "HYDEPB-IMMUTABLE", Guid.NewGuid(), "SCANNER", "project.autotest",
            "fingerprint", "firmware", "usb", 1, "烧录完成", [],
            "检测未完成", "预检没有完成", [], 0, 0,
            "HydEPB", "SOFTWARE_START");
        try
        {
            OperatorReceiptWriter.SaveJson(root, receipt);
            OperatorReceiptWriter.SaveHtml(root, receipt);
            ProductionInspectionArchive.CommitTerminal(
                started, id, receipt.Outcome, root, requireArchive: false);

            var folder = ProductionInspectionArchive.FolderFor(started, root);
            var stem = id.ToString("N");
            var json = Path.Combine(folder, stem + ".json");
            var html = Path.Combine(folder, stem + ".html");
            var originalJson = File.ReadAllBytes(json);
            var originalHtml = File.ReadAllBytes(html);

            Assert.Throws<IOException>(() =>
                OperatorReceiptWriter.SaveJson(root,
                    receipt with { Error = "后到的旧界面回调" }));
            Assert.Throws<IOException>(() =>
                OperatorReceiptWriter.SaveHtml(root,
                    receipt with { Error = "后到的旧界面回调" }));
            Assert.Equal(originalJson, File.ReadAllBytes(json));
            Assert.Equal(originalHtml, File.ReadAllBytes(html));
            Assert.Equal("未完成", Assert.Single(
                ProductionInspectionArchive.ReadHistory(
                    "HYDEPB-IMMUTABLE", 10, root)).Result);
        }
        finally
        {
            if (Directory.Exists(root)) Directory.Delete(root, recursive: true);
        }
    }

}
