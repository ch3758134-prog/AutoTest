using AutoTest.Desktop.Projects;
using Xunit;

namespace AutoTest.Desktop.Tests.Projects;

public sealed class StationFixtureExecutionPlanTests
{
    [Fact]
    public void FixedStationActuatesOnlyPhysicalClamp1()
    {
        var plan = StationFixtureExecutionPlan.From(ProductionFixtureConfiguration.Draft);
        Assert.Equal((byte)1, plan.AllowedOutputMask);
        Assert.Equal(new[] { new StationClampAction(1, true) }, plan.Press);
        Assert.Equal(new[] { new StationClampAction(1, false) }, plan.Release);
        Assert.Throws<ArgumentOutOfRangeException>(() =>
            plan.OutputLevelHigh(new StationClampAction(2, true)));
    }

    [Fact]
    public void InvalidOptionalFlagsCannotSilentlyActuateFixture()
    {
        var invalid = ProductionFixtureConfiguration.Draft with
        {
            AutoClampEnabled = false, UseClamp1 = false, UseClamp2 = false,
            FirstClamp = 0
        };
        Assert.Throws<System.IO.InvalidDataException>(() =>
            StationFixtureExecutionPlan.From(invalid));
    }

    [Fact]
    public void FixedHardwarePolarityMustAgreeWithStationContract()
    {
        var invalid = ProductionFixtureConfiguration.Draft with
        {
            Clamp1PressHigh = false
        };
        Assert.Throws<System.IO.InvalidDataException>(() =>
            StationFixtureExecutionPlan.From(invalid));
        var plan = StationFixtureExecutionPlan.From(ProductionFixtureConfiguration.Draft);
        Assert.All(plan.Press, x => Assert.True(plan.OutputLevelHigh(x)));
        Assert.All(plan.Release, x => Assert.False(plan.OutputLevelHigh(x)));
        Assert.DoesNotContain(plan.Press, x => x.Clamp == 2);
        Assert.DoesNotContain(plan.Release, x => x.Clamp == 2);
    }

    [Fact]
    public void StartStopInputsRequireDistinctRealControllerKeys()
    {
        var configured = ProductionFixtureConfiguration.Draft with
        {
            StartInput = "MCU:KEY1", PauseInput = "MCU:KEY3", StopInput = "MCU:KEY2"
        };
        configured.Validate();
        Assert.Throws<System.IO.InvalidDataException>(() =>
            (configured with { StopInput = "MCU:KEY1" }).Validate());
        Assert.Throws<System.IO.InvalidDataException>(() =>
            (configured with { StartInput = "SCANNER_KEY" }).Validate());
    }

    [Theory]
    [InlineData("MCU:KEY1", "MCU:KEY2", "MCU:KEY3")]
    [InlineData("MCU:KEY2", "MCU:KEY3", "MCU:KEY1")]
    [InlineData("MCU:KEY3", "MCU:KEY1", "MCU:KEY2")]
    public void StationAcceptsEveryDistinctPhysicalKeyMapping(
        string start, string pause, string stop)
    {
        var station = ProductionFixtureConfiguration.Draft with
        {
            StartInput = start, PauseInput = pause, StopInput = stop
        };
        station.Validate();
        Assert.Equal(start, station.WithConfirmedKeys().StartInput);
        Assert.Equal(pause, station.WithConfirmedKeys().PauseInput);
        Assert.Equal(stop, station.WithConfirmedKeys().StopInput);
    }

    [Theory]
    [InlineData("MCU:KEY1", "MCU:KEY1", "MCU:KEY3")]
    [InlineData("MCU:KEY2", "MCU:KEY3", "MCU:KEY2")]
    [InlineData("MCU:KEY0", "MCU:KEY2", "MCU:KEY3")]
    public void StationRejectsDuplicateOrUnwiredPhysicalRoles(
        string start, string pause, string stop)
    {
        var station = ProductionFixtureConfiguration.Draft with
        {
            StartInput = start, PauseInput = pause, StopInput = stop
        };
        Assert.Throws<System.IO.InvalidDataException>(() => station.Validate());
    }

    [Fact]
    public void TimeoutAndConfiguredSettlingRemainBounded()
    {
        var plan = StationFixtureExecutionPlan.From(
            ProductionFixtureConfiguration.Draft with
            {
                MovementTimeoutMs = 6500, SettleDelayMs = 500
            });
        Assert.Equal(6500, plan.MovementTimeoutMs);
        Assert.Equal(500, plan.SettleDelayMs);
    }

    [Fact]
    public void InvalidTimeoutRemainsAnError()
    {
        Assert.Throws<System.IO.InvalidDataException>(() =>
            StationFixtureExecutionPlan.From(
                ProductionFixtureConfiguration.Draft with { MovementTimeoutMs = 1 }));
    }
}
