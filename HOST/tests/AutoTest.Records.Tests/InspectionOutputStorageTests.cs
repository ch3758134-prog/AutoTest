using System.Text.Json;
using AutoTest.Records.Operator;
using Xunit;

namespace AutoTest.Records.Tests;

public sealed class InspectionOutputStorageTests
{
    [Fact]
    public void AllOutputTypesStayUnderTheSameSelectedRoot()
    {
        var root = Path.Combine(Path.GetTempPath(),
            "autotest-storage-" + Guid.NewGuid().ToString("N"));
        try
        {
            var production = InspectionOutputStorage.ProductionDirectory(root);
            var engineering = InspectionOutputStorage.EngineeringDirectory(root);
            var diagnostics = InspectionOutputStorage.DiagnosticsDirectory(root);
            var waves = InspectionOutputStorage.WaveEvidenceDirectory(production);
            Assert.Equal(Path.Combine(root, "inspections"), production);
            Assert.Equal(Path.Combine(root, "engineering"), engineering);
            Assert.Equal(Path.Combine(root, "logs"), diagnostics);
            Assert.Equal(Path.Combine(production, "wave-evidence"), waves);
            InspectionOutputStorage.EnsureWritable(production);
            InspectionOutputStorage.EnsureWritable(engineering);
            InspectionOutputStorage.EnsureWritable(diagnostics);
            InspectionOutputStorage.EnsureWritable(waves);
            Assert.True(Directory.Exists(production));
            Assert.True(Directory.Exists(engineering));
            Assert.True(Directory.Exists(diagnostics));
            Assert.True(Directory.Exists(waves));
        }
        finally
        {
            if (Directory.Exists(root)) Directory.Delete(root, recursive: true);
        }
    }

    [Fact]
    public void ProductionJsonAndHtmlAreWrittenToThePinnedRoot()
    {
        var root = Path.Combine(Path.GetTempPath(),
            "autotest-pin-" + Guid.NewGuid().ToString("N"));
        var production = InspectionOutputStorage.ProductionDirectory(root);
        var id = Guid.NewGuid();
        var started = DateTimeOffset.UtcNow;
        var record = new RealOperatorRunReceipt(
            id, "PRODUCTION", started, started.AddSeconds(3),
            "ECU-2026", Guid.NewGuid(), "USB", "project.autotest",
            "fingerprint", "firmware", "main-controller", 1,
            "烧录完成", [], "生产检测 FAIL", "CAN 信号不符合条件",
            [], 0, 0, "HydEPB", "SOFTWARE_START")
        {
            PlannedCases = ["电流检测"]
        };
        try
        {
            OperatorReceiptWriter.SaveJson(production, record);
            var html = OperatorReceiptWriter.SaveHtml(production, record);
            var folder = InspectionRecordPaths.FolderFor(started, production);
            var json = Path.Combine(folder, id.ToString("N") + ".json");
            Assert.True(File.Exists(json));
            Assert.Equal(Path.Combine(folder, id.ToString("N") + ".html"), html);
            using var document = JsonDocument.Parse(File.ReadAllBytes(json));
            Assert.Equal("ECU-2026",
                document.RootElement.GetProperty("DutSerial").GetString());
            Assert.Empty(Directory.GetFiles(root, "*.json"));
        }
        finally
        {
            if (Directory.Exists(root)) Directory.Delete(root, recursive: true);
        }
    }
}
