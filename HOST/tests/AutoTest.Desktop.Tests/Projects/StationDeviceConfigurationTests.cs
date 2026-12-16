using System.IO;
using AutoTest.Desktop.Projects;
using Xunit;

namespace AutoTest.Desktop.Tests.Projects;

public sealed class StationDeviceConfigurationTests
{
    [Theory]
    [InlineData(0)]
    [InlineData(64_001)]
    public async Task InvalidStationConfigurationSizeIsRejectedBeforeAllocation(int size)
    {
        var path = Path.Combine(Path.GetTempPath(),
            "autotest-station-config-" + Guid.NewGuid().ToString("N") + ".json");
        try
        {
            using (var file = File.Create(path))
                file.SetLength(size);
            var method = typeof(StationDeviceConfigurationStore).GetMethod(
                "ReadSettingsBytesAsync",
                System.Reflection.BindingFlags.Static |
                System.Reflection.BindingFlags.NonPublic);
            Assert.NotNull(method);
            var read = (Task<byte[]>)method!.Invoke(
                null, [path, CancellationToken.None])!;
            await Assert.ThrowsAsync<InvalidDataException>(() => read);
            Assert.Equal(size, new FileInfo(path).Length);
        }
        finally { File.Delete(path); }
    }

    [Fact]
    public async Task BoundedStationConfigurationReadDoesNotRewriteActualBytes()
    {
        var path = Path.Combine(Path.GetTempPath(),
            "autotest-station-valid-" + Guid.NewGuid().ToString("N") + ".json");
        try
        {
            var expected = System.Text.Encoding.UTF8.GetBytes(
                "{\"SchemaVersion\":3}");
            await File.WriteAllBytesAsync(path, expected);
            var method = typeof(StationDeviceConfigurationStore).GetMethod(
                "ReadSettingsBytesAsync",
                System.Reflection.BindingFlags.Static |
                System.Reflection.BindingFlags.NonPublic);
            Assert.NotNull(method);
            var read = (Task<byte[]>)method!.Invoke(
                null, [path, CancellationToken.None])!;
            Assert.Equal(expected, await read);
            Assert.Equal(expected, await File.ReadAllBytesAsync(path));
        }
        finally { File.Delete(path); }
    }

    [Fact]
    public void NewDeviceSettingsContainOnlyFixtureContract()
    {
        var config = StationDeviceConfiguration.New();
        config.Validate();
        Assert.Equal(3, config.SchemaVersion);
        Assert.True(config.Fixture.AutoClampEnabled);
        Assert.True(config.Fixture.UseClamp1);
        Assert.False(config.Fixture.UseClamp2);
        Assert.Equal(ProductionFixtureConfiguration.GreenStartInput, config.Fixture.StartInput);
        Assert.Equal(ProductionFixtureConfiguration.YellowPauseInput, config.Fixture.PauseInput);
        Assert.Equal(ProductionFixtureConfiguration.RedStopInput, config.Fixture.StopInput);
        Assert.DoesNotContain(typeof(StationDeviceConfiguration).GetProperties(),
            p => p.Name is "Mode" or "Products" or "IdentityRows"
                or "Rules" or "FixedProjectId");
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
    public void SecondClampCannotBeEnabledInFixedProductionStation()
    {
        var station = ProductionFixtureConfiguration.Draft with { UseClamp2 = true };
        Assert.Throws<InvalidDataException>(() => station.Validate());
        Assert.Throws<InvalidDataException>(() => StationFixtureExecutionPlan.From(station));
    }

    [Fact]
    public void PhysicalKeysUseConfirmedColourAndNumberMapping()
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
        // Green is physically KEY1, yellow KEY2, red KEY3. Any swapped
        // or duplicated mapping is invalid for this station.
        Assert.Throws<InvalidDataException>(() => mapped.Validate());
        Assert.Throws<InvalidDataException>(() => (device with
        {
            Fixture = device.Fixture with { StopInput = "MCU:KEY2" }
        }).Validate());
    }

    [Fact]
    public void ConfirmedPhysicalKeyOrderCorrectsOnlyKeyAssignments()
    {
        var expected = ProductionFixtureConfiguration.Draft;
        var swapped = expected with
        {
            StartInput = ProductionFixtureConfiguration.YellowPauseInput,
            PauseInput = ProductionFixtureConfiguration.GreenStartInput
        };

        // Existing stored KEY1/KEY2 role swaps must not leave green inert
        // during production, but no clamp or IGN settings may be changed.
        Assert.Throws<InvalidDataException>(() => swapped.Validate());
        var corrected = swapped.WithConfirmedKeys();
        corrected.Validate();
        Assert.Equal(expected, corrected);
    }

    [Fact]
    public void StationDeviceSetupCannotClaimPhysicalProof()
    {
        var config = StationDeviceConfiguration.New();
        Assert.Contains(config.Fixture.PhysicalBlockers(),
            x => x.Contains("START", StringComparison.Ordinal));
    }
}