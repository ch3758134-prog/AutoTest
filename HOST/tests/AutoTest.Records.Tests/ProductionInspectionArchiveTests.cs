using System.Text.Json;
using AutoTest.Records.Operator;
using Xunit;

namespace AutoTest.Records.Tests;

public sealed class ProductionInspectionArchiveTests
{
    private static Guid Save(string folder, DateTimeOffset startedAt,
        string outcome, DateTimeOffset? endedAt, string dut, bool commit)
    {
        var id = Guid.NewGuid();
        File.WriteAllText(Path.Combine(folder, id.ToString("N") + ".json"),
            JsonSerializer.Serialize(new
            {
                Mode = "PRODUCTION", VerificationId = id,
                StartedUtc = startedAt, EndedUtc = endedAt,
                DutSerial = dut, Outcome = outcome,
                Cases = new[] { "case1", "case2", "case3" }
            }));
        if (endedAt.HasValue)
        {
            File.WriteAllText(Path.Combine(folder, id.ToString("N") + ".html"),
                "<html lang=\"zh-CN\"><body>Inspection " + outcome + "</body></html>");
            if (commit) ProductionInspectionArchive.CommitTerminal(startedAt, id, outcome,
                Path.GetDirectoryName(folder), requireArchive: false);
        }
        return id;
    }

    [Fact]
    public void TerminalCommitCountsAttemptsNotCasesAndDistinctDutsSeparately()
    {
        var root = Path.Combine(Path.GetTempPath(),
            "autotest-inspections-" + Guid.NewGuid().ToString("N"));
        var started = DateTimeOffset.Now;
        var folder = ProductionInspectionArchive.FolderFor(started, root);
        Directory.CreateDirectory(folder);
        try
        {
            Save(folder, started, "生产检测 PASS", started.AddSeconds(12), "ECU-001", true);
            Save(folder, started, "生产检测 FAIL", started.AddSeconds(12), "ECU-001", true);
            Save(folder, started, "检测未完成", started.AddSeconds(12), "ECU-002", true);
            Save(folder, started, "执行中", null, "ECU-003", false);
            var summary = ProductionInspectionArchive.ReadDay(started.LocalDateTime.Date, root);
            Assert.Equal(1, summary.Passed);
            Assert.Equal(1, summary.Failed);
            Assert.Equal(1, summary.Incomplete);
            Assert.Equal(1, summary.Active);
            Assert.Equal(3, summary.Finished);
            Assert.Equal(2, summary.DistinctDutCount);
            Assert.Contains("检测 3 次", summary.Display);
        }
        finally { Directory.Delete(root, recursive: true); }
    }

    [Fact]
    public void NewInspectionPassRequiresIntactEvidenceZip()
    {
        var root = Path.Combine(Path.GetTempPath(),
            "autotest-archive-integrity-" + Guid.NewGuid().ToString("N"));
        var started = DateTimeOffset.Now;
        var folder = ProductionInspectionArchive.FolderFor(started, root);
        Directory.CreateDirectory(folder);
        try
        {
            var id = Save(folder, started, "生产检测 PASS",
                started.AddSeconds(8), "ECU-ARCHIVE", false);
            Assert.Throws<IOException>(() => ProductionInspectionArchive.CommitTerminal(
                started, id, "生产检测 PASS", root, requireArchive: true));

            var archive = Path.Combine(folder, id.ToString("N") + ".zip");
            using (var output = File.Create(archive))
            using (var zip = new System.IO.Compression.ZipArchive(
                       output, System.IO.Compression.ZipArchiveMode.Create))
            {
                using var writer = new StreamWriter(zip.CreateEntry("can.jsonl").Open());
                writer.WriteLine("{\"Kind\":\"CAN_RX_OBSERVED\"}");
            }
            ProductionInspectionArchive.CommitTerminal(
                started, id, "生产检测 PASS", root, requireArchive: true);
            Assert.Equal(1, ProductionInspectionArchive
                .ReadDay(started.LocalDateTime.Date, root).Passed);
            var saved = Assert.Single(ProductionInspectionArchive.ReadHistory(
                "ECU-ARCHIVE", 20, root));
            Assert.Equal(archive, saved.EvidenceArchivePath);
            File.AppendAllText(archive, "tamper");
            Assert.Equal(1, ProductionInspectionArchive
                .ReadDay(started.LocalDateTime.Date, root).Corrupt);
        }
        finally { Directory.Delete(root, recursive: true); }
    }

    [Fact]
    public void InterruptedHistoryShowsAllPlannedCasesAndUnreachedCasesAsNotRun()
    {
        var root = Path.Combine(Path.GetTempPath(),
            "autotest-incomplete-cases-" + Guid.NewGuid().ToString("N"));
        var started = DateTimeOffset.Now;
        var day = ProductionInspectionArchive.FolderFor(started, root);
        Directory.CreateDirectory(day);
        try
        {
            var id = Guid.NewGuid();
            var filename = Path.Combine(day, id.ToString("N") + ".json");
            var record = new
            {
                Mode = "PRODUCTION", VerificationId = id,
                StartedUtc = started, EndedUtc = started.AddSeconds(7),
                DutSerial = "EPB-015", Outcome = "检测未完成",
                Error = "第 2 项执行中断",
                InterruptionStage = "TEST · 第 2 项 电机检测",
                StationDisposition = "IGN OFF 已确认；夹具释放未确认",
                Cases = new[]
                {
                    new { Name = "夹具检测", Verdict = "Passed", RunId = "", ReportFile = "" }
                },
                PlannedCases = new[] { "夹具检测", "电机检测", "诊断检测" }
            };
            File.WriteAllText(filename, JsonSerializer.Serialize(record));
            File.WriteAllText(Path.Combine(day, id.ToString("N") + ".html"),
                "<html>incomplete</html>");
            ProductionInspectionArchive.CommitTerminal(
                started, id, "检测未完成", root, requireArchive: false);

            var entry = Assert.Single(ProductionInspectionArchive.ReadHistory(
                "EPB-015", 10, root));
            Assert.Equal("1/3 项", entry.CaseCountLabel);
            Assert.Equal("TEST · 第 2 项 电机检测", entry.InterruptionStage);
            Assert.Contains("夹具释放未确认", entry.StationDisposition);
            Assert.Equal(3, entry.Cases.Count);
            Assert.Equal("通过", entry.Cases[0].VerdictLabel);
            Assert.Equal("未执行", entry.Cases[1].VerdictLabel);
            Assert.Equal("诊断检测", entry.Cases[2].Name);
        }
        finally { Directory.Delete(root, recursive: true); }
    }

    [Fact]
    public void CandidatePassWithoutMarkerMustNeverCountAsPass()
    {
        var root = Path.Combine(Path.GetTempPath(),
            "autotest-inspections-" + Guid.NewGuid().ToString("N"));
        var started = DateTimeOffset.Now;
        var folder = ProductionInspectionArchive.FolderFor(started, root);
        Directory.CreateDirectory(folder);
        try
        {
            var id = Save(folder, started, "生产检测 PASS", started.AddSeconds(6),
                "ECU-010", false);
            var before = ProductionInspectionArchive.ReadDay(started.LocalDateTime.Date, root);
            Assert.Equal(0, before.Passed);
            Assert.Equal(1, before.Incomplete);
            ProductionInspectionArchive.CommitTerminal(started, id, "生产检测 PASS", root,
                requireArchive: false);
            Assert.Equal(1, ProductionInspectionArchive
                .ReadDay(started.LocalDateTime.Date, root).Passed);
            File.AppendAllText(Path.Combine(folder, id.ToString("N") + ".html"), "tamper");
            var corrupted = ProductionInspectionArchive.ReadDay(started.LocalDateTime.Date, root);
            Assert.Equal(0, corrupted.Passed);
            Assert.Equal(1, corrupted.Corrupt);
        }
        finally { Directory.Delete(root, recursive: true); }
    }

    [Fact]
    public void HistoryUsesOneParentAttemptAndNeverPromotesTamperedOrUncommittedPass()
    {
        var root = Path.Combine(Path.GetTempPath(),
            "autotest-inspection-history-" + Guid.NewGuid().ToString("N"));
        var started = DateTimeOffset.Now;
        var folder = ProductionInspectionArchive.FolderFor(started, root);
        Directory.CreateDirectory(folder);
        try
        {
            var pass = Save(folder, started, "生产检测 PASS",
                started.AddSeconds(12), "EPB-101", true);
            var uncommitted = Save(folder, started, "生产检测 PASS",
                started.AddSeconds(14), "EPB-101", false);
            var fail = Save(folder, started, "生产检测 FAIL",
                started.AddSeconds(16), "EPB-102", true);
            var history = ProductionInspectionArchive.ReadHistory(
                "EPB-10", 100, root);
            Assert.Equal(3, history.Count);
            Assert.Equal("PASS", history.Single(x => x.InspectionId == pass).Result);
            Assert.Equal("FAIL", history.Single(x => x.InspectionId == fail).Result);
            var pending = history.Single(x => x.InspectionId == uncommitted);
            Assert.Equal("未结案", pending.Result);
            Assert.Null(pending.ReportPath);
            Assert.Equal(2, ProductionInspectionArchive
                .ReadHistory("EPB-101", 100, root).Count);

            File.AppendAllText(Path.Combine(folder, pass.ToString("N") + ".html"),
                "external modification");
            var tampered = ProductionInspectionArchive.ReadHistory(
                "EPB-101", 100, root).Single(x => x.InspectionId == pass);
            Assert.Equal("记录异常", tampered.Result);
            Assert.False(tampered.HasCertifiedReport);
        }
        finally { Directory.Delete(root, recursive: true); }
    }

    [Fact]
    public void TwoCertifiedCopiesWithDifferentCanArchivesAreAConflict()
    {
        var root = Path.Combine(Path.GetTempPath(),
            "autotest-cross-root-archive-" + Guid.NewGuid().ToString("N"));
        var firstRoot = Path.Combine(root, "first");
        var secondRoot = Path.Combine(root, "second");
        var started = DateTimeOffset.Now;
        var firstDay = ProductionInspectionArchive.FolderFor(started, firstRoot);
        var secondDay = ProductionInspectionArchive.FolderFor(started, secondRoot);
        Directory.CreateDirectory(firstDay);
        Directory.CreateDirectory(secondDay);
        try
        {
            var id = Save(firstDay, started, "生产检测 PASS",
                started.AddSeconds(8), "ECU-CROSSROOT", false);
            var stem = id.ToString("N");
            File.Copy(Path.Combine(firstDay, stem + ".json"),
                Path.Combine(secondDay, stem + ".json"));
            File.Copy(Path.Combine(firstDay, stem + ".html"),
                Path.Combine(secondDay, stem + ".html"));

            static void WriteArchive(string path, string canPayload)
            {
                using var output = File.Create(path);
                using var zip = new System.IO.Compression.ZipArchive(
                    output, System.IO.Compression.ZipArchiveMode.Create);
                using var writer = new StreamWriter(zip.CreateEntry(
                    "can/inspection.jsonl").Open());
                writer.Write(canPayload);
            }
            WriteArchive(Path.Combine(firstDay, stem + ".zip"), "CAN1-ORIGINAL");
            WriteArchive(Path.Combine(secondDay, stem + ".zip"), "CAN1-DIFFERENT");
            ProductionInspectionArchive.CommitTerminal(
                started, id, "生产检测 PASS", firstRoot, requireArchive: true);
            ProductionInspectionArchive.CommitTerminal(
                started, id, "生产检测 PASS", secondRoot, requireArchive: true);

            var roots = new[] { firstRoot, secondRoot };
            var inconsistent = ProductionInspectionArchive.ReadDayFromRoots(
                started.LocalDateTime.Date, roots);
            Assert.Equal(0, inconsistent.Passed);
            Assert.Equal(1, inconsistent.Corrupt);
            var conflicting = Assert.Single(
                ProductionInspectionArchive.ReadHistoryFromRoots(
                    roots, "ECU-CROSSROOT"));
            Assert.Equal("记录异常", conflicting.Result);
            Assert.Null(conflicting.ReportPath);
            Assert.Null(conflicting.EvidenceArchivePath);

            // Literal backups of the same signed bytes are one attempt.
            File.Copy(Path.Combine(firstDay, stem + ".zip"),
                Path.Combine(secondDay, stem + ".zip"), overwrite: true);
            File.Copy(Path.Combine(firstDay, stem + ".committed.json"),
                Path.Combine(secondDay, stem + ".committed.json"), overwrite: true);
            var restored = ProductionInspectionArchive.ReadDayFromRoots(
                started.LocalDateTime.Date, roots);
            Assert.Equal(1, restored.Passed);
            Assert.Equal(0, restored.Corrupt);
            Assert.True(Assert.Single(
                ProductionInspectionArchive.ReadHistoryFromRoots(
                    roots, "ECU-CROSSROOT")).HasCertifiedReport);
        }
        finally
        {
            Directory.Delete(root, recursive: true);
        }
    }

}
