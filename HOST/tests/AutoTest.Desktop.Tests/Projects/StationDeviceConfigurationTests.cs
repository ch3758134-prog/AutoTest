using System.IO;
using AutoTest.Desktop.Projects;
using Xunit;

namespace AutoTest.Desktop.Tests.Projects;

public sealed class StationDeviceConfigurationTests
{
    [Fact]
    public void NewDeviceSettingsContainOnlyFixtureContract()
    {
        var config = StationDeviceConfiguration.New();
        config.Validate();
        Assert.Equal(3, config.SchemaVersion);
        Assert.True(config.Fixture.AutoClampEnabled);
        Assert.True(config.Fixture.UseClamp1 && config.Fixture.UseClamp2);
        Assert.Equal("NOT_WIRED", config.Fixture.PauseInput);
        Assert.Empty(typeof(StationDeviceConfiguration).GetProperties()
            .Where(p => p.Name is "Mode" or "Products" or "IdentityRows"
                or "Rules" or "FixedProjectId"));
    }

    [Fact]
    public void OldMixedProductionConfigurationIsRejected()
    {
        var obsolete = StationDeviceConfiguration.New() with { SchemaVersion = 2 };
        Assert.Throws<InvalidDataException>(() => obsolete.Validate());
    }

    [Fact]
    public void MissingActuatorSelectionCannotEnableAutomaticFixture()
    {
        var device = StationDeviceConfiguration.New() with
        {
            Fixture = ProductionFixtureConfiguration.Draft with
            {
                AutoClampEnabled = true, UseClamp1 = false, UseClamp2 = false
            }
        };
        Assert.Throws<InvalidDataException>(() => device.Validate());
        Assert.Throws<InvalidDataException>(() =>
            StationFixtureExecutionPlan.From(device.Fixture));
    }

    [Fact]
    public void ThreeColourKeysMustBeUniqueButMayRemainUnassigned()
    {
        var device = StationDeviceConfiguration.New();
        device.Validate();
        var mapped = device with
        {
            Fixture = device.Fixture with
            {
                StartInput = "MCU:KEY2",
                PauseInput = "MCU:KEY1",
                StopInput = "MCU:KEY3"
            }
        };
        mapped.Validate();
        Assert.Throws<InvalidDataException>(() => (mapped with
        {
            Fixture = mapped.Fixture with { PauseInput = "MCU:KEY3" }
        }).Validate());
    }

    [Fact]
    public void StationDeviceSetupCannotClaimPhysicalProof()
    {
        var config = StationDeviceConfiguration.New();
        Assert.Contains(config.Fixture.PhysicalBlockers(),
            x => x.Contains("START", StringComparison.Ordinal));
    }
}