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
    public void NewCanStimulusHasNoInventedArbitrationId()
    {
        var row = new WaveStimulusRow { Kind = "CanPeriodic" };
        Assert.Equal("", row.Target);
        Assert.Throws<FormatException>(() =>
            WaveStimulusRecipeCompiler.Compile(
                new WaveStimulusRecipe(Guid.NewGuid(), "CAN", [row.Snapshot()], [])));
    }

    [Fact]
    public void CompactActionLabelReflectsEditedRealActionParameters()
    {
        var row = new WaveStimulusRow
        {
            Kind = "KeyHold",
            Target = "K7,K10",
            Milliseconds = "1000"
        };
        var notifications = new List<string>();
        row.PropertyChanged += (_, e) =>
        {
            if (e.PropertyName is not null)
                notifications.Add(e.PropertyName);
        };
        Assert.Contains("K7,K10", row.ActionSummary);
        Assert.Contains("1000", row.ActionSummary);
        row.Milliseconds = "800";
        Assert.Contains("800", row.ActionSummary);
        Assert.Contains(nameof(WaveStimulusRow.ActionSummary), notifications);
        row.Kind = "KeyRelease";
        Assert.Equal("释放全部 KEY", row.ActionSummary);
        Assert.Equal("KeyRelease", row.Snapshot().Kind);
    }

    [Fact]
    public void DbcAssistedCanStoresTheReferenceButExecutesOnlyExplicitRawBytes()
    {
        var assetId = Guid.NewGuid();
        var aid = new WaveStimulusStepData("CanPeriodic", "0x123",
            "12 34 56 78 00 00 00 00", "20", false,
            assetId, 291, "车辆状态");
        var editRow = WaveStimulusRow.From(aid);
        Assert.Equal(aid, editRow.Snapshot());
        var program = WaveStimulusRecipeCompiler.Compile(
            new WaveStimulusRecipe(Guid.NewGuid(), "DBC 辅助发送", [aid], []));
        var send = Assert.Single(program.Get(TestPhase.Test));
        Assert.Equal("HEX:1234567800000000", send.Properties["value"]);
        Assert.Single(program.Mappings, mapping =>
            mapping.Kind == TestTargetKind.RawCan && mapping.CanId == 0x123u);
        Assert.DoesNotContain(program.Mappings, mapping =>
            mapping.Kind == TestTargetKind.CanMessage ||
            mapping.Kind == TestTargetKind.Signal);

        // Changing concrete bytes revokes an outdated DBC editing label.
        editRow.Data = "00 00 00 00 00 00 00 00";
        Assert.Null(editRow.DbcAssetId);
        Assert.Null(editRow.DbcMessageId);
        Assert.Null(editRow.DbcMessageTitle);
    }

    [Fact]
    public void DbcSourceMetadataSurvivesRecipeSaveAndReload()
    {
        var root = Path.Combine(Path.GetTempPath(), "autotest-dbc-wave-" +
            Guid.NewGuid().ToString("N"));
        try
        {
            var entry = new WaveStimulusStepData("CanOnce", "0x701",
                "00 00 00 00 00 00 00 00", "", false,
                Guid.NewGuid(), 1793, "EPB 调试命令");
            WaveStimulusRecipeStore.Save(root,
                [new WaveStimulusRecipe(Guid.NewGuid(), "参考采集", [entry], [])]);
            var loaded = Assert.Single(WaveStimulusRecipeStore.Load(root));
            Assert.Equal(entry, Assert.Single(loaded.Steps));
            Assert.Equal("HEX:0000000000000000",
                Assert.Single(WaveStimulusRecipeCompiler.Compile(loaded)
                    .Get(TestPhase.Test)).Properties["value"]);
        }
        finally
        {
            if (Directory.Exists(root)) Directory.Delete(root, recursive: true);
        }
    }

    [Fact]
    public void CaptureEndPolicyIsIndependentOfKeyHoldAndPersists()
    {
        var root = Path.Combine(Path.GetTempPath(),
            "autotest-wave-tail-" + Guid.NewGuid().ToString("N"));
        try
        {
            var recipe = new WaveStimulusRecipe(Guid.NewGuid(), "驻车响应",
                [new("KeyHold", "K7,K10", "", "1000")],
                ["RightMotorCurrent", "LeftMotorCurrent"], ResponseTailSeconds: 20);
            WaveStimulusRecipeStore.Save(root, [recipe]);
            var loaded = Assert.Single(WaveStimulusRecipeStore.Load(root));
            Assert.Equal(20, loaded.ResponseTailSeconds);
            Assert.Equal("1000", Assert.Single(loaded.Steps).Milliseconds);
            Assert.Equal("Hold:0x00240:1000",
                WaveStimulusRecipeCompiler.Compile(loaded)
                    .Get(TestPhase.Test)[0].Properties["value"]);
        }
        finally
        {
            if (Directory.Exists(root)) Directory.Delete(root, recursive: true);
        }
    }

    [Fact]
    public void ExistingRecipeWithoutResponseTailDefaultsToManualEnd()
    {
        var root = Path.Combine(Path.GetTempPath(),
            "autotest-wave-existing-" + Guid.NewGuid().ToString("N"));
        try
        {
            Directory.CreateDirectory(root);
            File.WriteAllText(Path.Combine(root, "acquisition-recipes.json"),
                System.Text.Json.JsonSerializer.Serialize(new
                {
                    Schema = 1,
                    Recipes = new[]
                    {
                        new
                        {
                            Id = Guid.NewGuid(),
                            Name = "驻车采集",
                            Steps = new[] { new { Kind = "Wait", Target = "",
                                Data = "", Milliseconds = "1000", Extended = false } },
                            Signals = new[] { "LeftMotorCurrent" }
                        }
                    }
                }));
            var recipe = Assert.Single(WaveStimulusRecipeStore.Load(root));
            Assert.Equal(0, recipe.ResponseTailSeconds);
        }
        finally
        {
            if (Directory.Exists(root)) Directory.Delete(root, recursive: true);
        }
    }

    [Fact]
    public void InvalidResponseTailCannotBeSavedAsWorkingRecipe()
    {
        var root = Path.Combine(Path.GetTempPath(),
            "autotest-wave-invalid-tail-" + Guid.NewGuid().ToString("N"));
        try
        {
            var invalid = new WaveStimulusRecipe(Guid.NewGuid(), "错误停止条件",
                [new("Wait", "", "", "1000")], [],
                ResponseTailSeconds: 7);
            Assert.Throws<InvalidDataException>(() =>
                WaveStimulusRecipeStore.Save(root, [invalid]));
        }
        finally
        {
            if (Directory.Exists(root)) Directory.Delete(root, recursive: true);
        }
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
