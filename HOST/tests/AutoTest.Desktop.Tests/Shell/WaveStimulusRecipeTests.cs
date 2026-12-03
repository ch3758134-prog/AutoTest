using AutoTest.Desktop.Shell;
using AutoTest.Testing.Authoring;
using AutoTest.Testing.Preparation;
using Xunit;

namespace AutoTest.Desktop.Tests.Shell;

public sealed class WaveStimulusRecipeTests
{
    [Fact]
    public void ParkingStimulusCompilesIntoRealOrderedStepsWithoutWaveJudgement()
    {
        var recipe = new WaveStimulusRecipe(Guid.NewGuid(), "驻车电流采集",
        [
            new("IgnOn", "", "", ""),
            new("CanPeriodic", "0x123", "00 01 00 00 00 00 00 00", "20"),
            new("Wait", "", "", "200"),
            new("KeyHold", "K1,K3", "", "500"),
            new("Wait", "", "", "3000"),
            new("KeyRelease", "", "", ""),
            new("StopCan", "", "", "")
        ], ["EPB.LeftCurrent", "EPB.RightCurrent"]);

        var program = WaveStimulusRecipeCompiler.Compile(recipe);
        var steps = program.Get(TestPhase.Test);
        Assert.Equal(
            new[] { "Write", "Write", "Wait", "Write", "Wait", "Write", "CanStopPeriodic" },
            steps.Select(x => x.Type).ToArray());
        Assert.Equal("20", steps[1].Properties["periodMs"]);
        Assert.Equal("HEX:0001000000000000", steps[1].Properties["value"]);
        Assert.Equal("Hold:0x00005:500", steps[3].Properties["value"]);
        Assert.Equal("Release", steps[5].Properties["value"]);
        Assert.DoesNotContain(program.Walk(), step =>
            step.Type is "WaveStart" or "WaveStop" or "WaveAnalyze" or "WaveCompare");
        Assert.Empty(new PlanCompiler().Prepare(program, allowRealOperations: true).Diagnostics);
        var loaded = TestDocumentCodec.Deserialize(TestDocumentCodec.Serialize(program));
        Assert.Equal(program.Id, loaded.Id);
        Assert.Equal(program.Mappings.Length, loaded.Mappings.Length);
    }

    [Theory]
    [InlineData("K0")]
    [InlineData("K21")]
    [InlineData("K1,K1")]
    [InlineData("")]
    public void InvalidKeyCombinationsNeverBecomeHardwareSteps(string keys)
    {
        var recipe = new WaveStimulusRecipe(Guid.NewGuid(), "错误KEY",
            [new("KeyHold", keys, "", "1000")], []);
        Assert.Throws<FormatException>(() => WaveStimulusRecipeCompiler.Compile(recipe));
    }

    [Fact]
    public void InvalidCanIdAndPeriodDoNotCreatePhysicalWrites()
    {
        var missingId = new WaveStimulusRecipe(Guid.NewGuid(), "错误CAN",
            [new("CanPeriodic", "0x800", "0000000000000000", "20")], []);
        Assert.Throws<FormatException>(() => WaveStimulusRecipeCompiler.Compile(missingId));
        var badPeriod = missingId with
        {
            Steps = [new("CanPeriodic", "0x123", "0000000000000000", "3")]
        };
        Assert.Throws<FormatException>(() => WaveStimulusRecipeCompiler.Compile(badPeriod));
        var ambiguousId = missingId with
        {
            Steps = [new("CanOnce", "123", "0000000000000000", "")]
        };
        Assert.Throws<FormatException>(() => WaveStimulusRecipeCompiler.Compile(ambiguousId));
    }

    [Fact]
    public void RecipesAreProjectLocalAndReloadWithoutTestAssets()
    {
        var root = Path.Combine(Path.GetTempPath(), "autotest-wave-recipe-" +
            Guid.NewGuid().ToString("N"));
        try
        {
            Assert.Empty(WaveStimulusRecipeStore.Load(root));
            var stored = new WaveStimulusRecipe(Guid.NewGuid(), "驻车",
                [new("Wait", "", "", "1000")], ["Left", "Right"]);
            WaveStimulusRecipeStore.Save(root, [stored]);
            var loaded = Assert.Single(WaveStimulusRecipeStore.Load(root));
            Assert.Equal(stored.Id, loaded.Id);
            Assert.Equal(stored.Steps, loaded.Steps);
            Assert.Equal(new[] { "Left", "Right" }, loaded.Signals);
        }
        finally
        {
            if (Directory.Exists(root)) Directory.Delete(root, recursive: true);
        }
    }
}
