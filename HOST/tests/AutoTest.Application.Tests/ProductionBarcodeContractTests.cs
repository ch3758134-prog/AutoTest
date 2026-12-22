using AutoTest.Application.Production;
using Xunit;

namespace AutoTest.Application.Tests;

public sealed class ProductionBarcodeContractTests
{
    [Theory]
    [InlineData(@"\\?\HID#VID_1234&PID_5678#A", @"\\?\HID#VID_1234&PID_5678#A", true)]
    [InlineData(@"\\?\HID#VID_1234&PID_5678#B", @"\\?\HID#VID_1234&PID_5678#A", false)]
    [InlineData(@"\\?\HID#VID_1234&PID_5678#A", "", false)]
    [InlineData("KEYBOARD", "KEYBOARD", false)]
    public void HidInputRequiresTheExplicitlyBoundPhysicalEndpoint(
        string incoming, string bound, bool accepted)
    {
        Assert.Equal(accepted, ProductionScanSourcePolicy.IsBoundHidDevice(incoming, bound));
    }

    [Fact]
    public void FixtureFingerprintTracksTheActualFrozenSettings()
    {
        var fixture = AutoTest.Desktop.Projects.ProductionFixtureConfiguration.Draft;
        var fingerprint = AutoTest.Desktop.Projects.StationDeviceConfigurationStore
            .FingerprintFixture(fixture);
        Assert.Equal(fingerprint, AutoTest.Desktop.Projects.StationDeviceConfigurationStore
            .FingerprintFixture(fixture with { }));
        Assert.NotEqual(fingerprint, AutoTest.Desktop.Projects.StationDeviceConfigurationStore
            .FingerprintFixture(fixture with { SettleDelayMs = fixture.SettleDelayMs + 1 }));
        Assert.NotEqual(fingerprint, AutoTest.Desktop.Projects.StationDeviceConfigurationStore
            .FingerprintFixture(fixture with { StationSlotId = "SLOT-02" }));
    }

    [Fact]
    public async Task OversizedStationProjectRegistryCannotLoadOrReplaceSavedRouting()
    {
        var path = Path.Combine(Path.GetTempPath(),
            "autotest-station-registry-" + Guid.NewGuid().ToString("N") +
            ".json");
        try
        {
            using (var file = File.Create(path))
                file.SetLength(1_000_001);
            var registry = new AutoTest.Desktop.Projects.StationEcuProjectRegistry(path);
            await Assert.ThrowsAsync<InvalidDataException>(() =>
                registry.ListAsync());
            Assert.Equal(1_000_001, new FileInfo(path).Length);
        }
        finally { File.Delete(path); }
    }

    [Theory]
    [InlineData("HYDEPB-LvTong-20261130-00001")]
    [InlineData("HYDEPB|LvTong|20261130|00001")]
    [InlineData("HYDEPB/LvTong/00001")]
    [InlineData("HYDEPBLvTong00001")]
    public void FinalProductionStartAcceptsTheSameBarcodeAsScanRouting(string raw)
    {
        Assert.True(EcuProjectBarcodeMatch.Matches(raw, "HYDEPB", "LvTong"));
        EcuProjectBarcodeMatch.RequireMatch(raw, "HYDEPB-LvTong",
            "HYDEPB", "LvTong");
    }

    [Theory]
    [InlineData("OTHER-LvTong-00001")]
    [InlineData("HYDEPB-LvTong")]
    [InlineData("HYDEPB-Other-00001")]
    [InlineData("HYDEPB-LvTong-00001\r")]
    public void MismatchedIdentityCannotAuthorizeTest(string raw)
    {
        Assert.False(EcuProjectBarcodeMatch.Matches(raw, "HYDEPB", "LvTong"));
        Assert.Throws<InvalidDataException>(() =>
            EcuProjectBarcodeMatch.RequireMatch(raw, "HYDEPB-LvTong",
                "HYDEPB", "LvTong"));
    }

    [Fact]
    public void AnIncorrectPinnedMarkerCannotAuthorizeARealEcu()
    {
        Assert.Throws<InvalidDataException>(() =>
            EcuProjectBarcodeMatch.RequireMatch("HYDEPB-LvTong-00001",
                "OTHER-LvTong", "HYDEPB", "LvTong"));
    }
    [Fact]
    public void ConfiguredBarcodeOrderIsUsedByBothScanAndPhysicalStart()
    {
        var rule = AutoTest.Projects.Project.ProjectBarcodeExpectation.FromTemplate(
            "{DutSerial}|{CustomerCode}|{ModelCode}|{ProductionDate}",
            "HYDEPB", "LvTong");
        var project = AutoTest.Projects.Project.ProjectDefinition.Create("HYD") with
        {
            EcuModelCode = "HYDEPB", CustomerCode = "LvTong",
            BarcodeExpectation = rule
        };
        project.Validate();
        Assert.Equal("{DutSerial}|{CustomerCode}|{ModelCode}|{ProductionDate}",
            rule.ToTemplate());
        const string scan = "00001|LvTong|HYDEPB|20261130";
        Assert.True(EcuProjectBarcodeMatch.Matches(scan, project));
        EcuProjectBarcodeMatch.RequireMatch(scan, "HYDEPB-LvTong", project);
        Assert.False(EcuProjectBarcodeMatch.Matches(
            "00001|Wrong|HYDEPB|20261130", project));
        Assert.Throws<InvalidDataException>(() =>
            EcuProjectBarcodeMatch.RequireMatch(scan, "OTHER-LvTong", project));
    }

    [Fact]
    public void FixedPositionWithoutAnyDelimiterMatchesTheSameProductionProject()
    {
        var rule = AutoTest.Projects.Project.ProjectBarcodeExpectation.FromTemplate(
            "fixed:{ModelCode:1:6}{CustomerCode:7:6}{ProductionDate:13:8}{DutSerial:21:5}",
            "HYDEPB", "LvTong");
        var project = AutoTest.Projects.Project.ProjectDefinition.Create("Hyd") with
        {
            EcuModelCode = "HYDEPB", CustomerCode = "LvTong",
            BarcodeExpectation = rule
        };
        Assert.Equal("fixed:{ModelCode:1:6}{CustomerCode:7:6}{ProductionDate:13:8}{DutSerial:21:5}",
            rule.ToTemplate());
        const string raw = "HYDEPBLvTong2026113000001";
        Assert.True(EcuProjectBarcodeMatch.Matches(raw, project));
        EcuProjectBarcodeMatch.RequireMatch(raw, "HYDEPB-LvTong", project);
        Assert.False(EcuProjectBarcodeMatch.Matches(raw + "X", project));
        Assert.False(EcuProjectBarcodeMatch.Matches(
            "HYDEPBWrongX2026113000001", project));
    }

    [Theory]
    [InlineData("fixed:{ModelCode:1:6}{CustomerCode:6:6}{DutSerial:12:5}")]
    [InlineData("fixed:{ModelCode:1:5}{CustomerCode:6:6}{DutSerial:12:5}")]
    [InlineData("fixed:{ModelCode:1:6}{CustomerCode:8:6}{DutSerial:14:5}")]
    public void FixedStructureRejectsOverlapGapsAndIncorrectExpectedLengths(
        string template)
    {
        Assert.Throws<AutoTest.Projects.Project.ProjectDataException>(() =>
            AutoTest.Projects.Project.ProjectBarcodeExpectation.FromTemplate(
                template, "HYDEPB", "LvTong"));
    }

    [Fact]
    public void IncompleteHistoricBarcodeDraftDoesNotMakeTheEcuProjectUnreadable()
    {
        var draft = AutoTest.Projects.Project.ProjectBarcodeExpectation.CreateDraft(
            "HYDEPB");
        var project = AutoTest.Projects.Project.ProjectDefinition.Create("Hyd") with
        {
            EcuModelCode = "HYDEPB", CustomerCode = "LvTong",
            BarcodeExpectation = draft
        };
        // Engineering can still open and correct a previous draft.
        project.Validate();
        // The same draft is never accepted as a production barcode rule.
        Assert.False(EcuProjectBarcodeMatch.Matches(
            "HYDEPB-LvTong-20261130-00001", project));
    }

    [Fact]
    public void InvalidOldBarcodeFieldsRemainEditableWithoutAUiCrash()
    {
        var draft = AutoTest.Projects.Project.ProjectBarcodeExpectation
            .CreateDraft("HYDEPB", "LvTong") with
        {
            Fields = default
        };
        var project = AutoTest.Projects.Project.ProjectDefinition.Create("Hyd") with
        {
            EcuModelCode = "HYDEPB", CustomerCode = "LvTong",
            BarcodeExpectation = draft
        };
        project.Validate();
        Assert.Equal(
            AutoTest.Projects.Project.ProjectBarcodeExpectation.ExampleTemplate,
            draft.ToTemplate());
        Assert.False(EcuProjectBarcodeMatch.Matches(
            "HYDEPB-LvTong-20261130-00001", project));
    }

    [Theory]
    [InlineData(@"HID:\\?\HID#VID_0C2E&PID_0A63#ONE",
        @"\\?\HID#VID_0C2E&PID_0A63#ONE", true, true)]
    [InlineData(@"HID:\\?\HID#VID_0C2E&PID_0A63#ONE",
        @"\\?\HID#VID_0C2E&PID_0A63#ONE", false, false)]
    [InlineData(@"HID:\\?\HID#VID_0C2E&PID_0A63#OLD",
        @"\\?\HID#VID_0C2E&PID_0A63#NEW", true, false)]
    [InlineData("HID:VID_0C2E", "VID_0C2E", true, false)]
    [InlineData("KEYBOARD", @"\\?\HID#VID_0C2E&PID_0A63#ONE", true, false)]
    public void ProductionHidRequiresSameLiveVerifiedRawInputDevice(
        string incoming, string connected, bool verified, bool accepted)
    {
        var observation = new PhysicalBarcodeObservation(
            "HYDEPB-LvTong-20261130-00001", incoming, DateTimeOffset.UtcNow);
        Assert.Equal(accepted,
            ProductionScanSourcePolicy.IsSelectedPhysicalSource(
                observation, "COM4", false, connected, verified));
    }

    [Fact]
    public void RealConnectedComRemainsUsableWithoutAnyHidDevice()
    {
        var observation = new PhysicalBarcodeObservation(
            "HYDEPB-LvTong-20261130-00001", "COM4", DateTimeOffset.UtcNow);
        Assert.True(ProductionScanSourcePolicy.IsSelectedPhysicalSource(
            observation, "COM4", true, "", false));
        Assert.False(ProductionScanSourcePolicy.IsSelectedPhysicalSource(
            observation with { SourcePort = "KEYBOARD" }, "COM4", true,
            "", false));
    }

    [Theory]
    [InlineData("COM4", "COM4", true, true)]
    [InlineData("com14", "COM14", true, true)]
    [InlineData("COM4", "COM4", false, false)]
    [InlineData("HID:VID_0001", "COM4", true, false)]
    [InlineData("KEYBOARD", "COM4", true, false)]
    [InlineData("COM5", "COM4", true, false)]
    [InlineData("COM4", "COM", true, false)]
    [InlineData("COM4", "COM0", true, false)]
    public void ProductionScanRequiresAnExactOpenVirtualComEndpoint(
        string received, string selected, bool connected, bool accepted)
    {
        var observation = new PhysicalBarcodeObservation(
            "HYDEPB-LvTong-20261130-00001", received, DateTimeOffset.UtcNow);
        Assert.Equal(accepted, ProductionScanSourcePolicy.IsSelectedCom(
            observation, selected, connected));
    }

}
