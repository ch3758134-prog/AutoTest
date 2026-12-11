using AutoTest.Application.Production;
using Xunit;

namespace AutoTest.Application.Tests;

public sealed class ProductionBarcodeContractTests
{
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

}
