using System.Collections.Immutable;
using AutoTest.Contracts;
using AutoTest.Core;
using AutoTest.Testing.Authoring;
using AutoTest.Testing.Preparation;
using Xunit;

namespace AutoTest.Testing.Tests;

public sealed class TestMappingContractTests
{
    [Fact]
    public void Mapping_RoundTripsInsideOriginalTestDocumentAndEnablesRealSteps()
    {
        var binding = new TestTargetMapping("VehicleState", TestTargetKind.Signal,
            AssetId.New(), 3, new string('a', 64), BusRole.DutCan, 0x123,
            SignalName: "Status", Unit: "");
        var tx = new StepEditTransaction(TestDocument.Create("Bound ECU"));
        tx.UpsertMapping(binding);
        tx.Insert(TestPhase.Test, null, null, 0, StepNode.Create("Read")
            .WithProperty("target", binding.Name).WithProperty("variable", "state")
            .WithProperty("mode", "Next").WithProperty("timeoutMs", "1000")
            .WithProperty("maxAgeMs", "1000"));
        var json = TestDocumentCodec.Serialize(tx.Current);
        var restored = TestDocumentCodec.Deserialize(json);
        Assert.Single(restored.Mappings);
        Assert.Equal(binding.ForCurrentProjectDbc(), restored.Mappings[0]);
        Assert.NotEmpty(new PlanCompiler().Prepare(restored).Diagnostics);
        Assert.Empty(new PlanCompiler().Prepare(restored, allowRealOperations: true).Diagnostics);
    }

    [Fact]
    public void ReferencedMapping_CannotBeRemoved()
    {
        var binding = new TestTargetMapping("Button", TestTargetKind.Button,
            AssetId.New(), 1, new string('b', 64), ControllerId: Guid.NewGuid(),
            StateId: Guid.NewGuid());
        var tx = new StepEditTransaction(TestDocument.Create("Test"));
        tx.UpsertMapping(binding);
        tx.Insert(TestPhase.Test, null, null, 0, StepNode.Create("Write")
            .WithProperty("target", "Button").WithProperty("value", "Hold"));
        Assert.Throws<InvalidOperationException>(() => tx.RemoveMapping("Button"));
    }
    [Fact]
    public void EditingSameDbcSignalUsesCurrentProjectDefinitionAndIsOneUndo()
    {
        var asset = AssetId.New();
        var original = new TestTargetMapping("VCU_EPB_Command1",
            TestTargetKind.CanMessage, asset, 1, new string('A', 64),
            BusRole.DutCan, 0x18FF5027, Extended: true);
        var revised = original with { AssetRevision = 2,
            AssetSha256 = new string('B', 64) };
        var tx = new StepEditTransaction(TestDocument.Create("当前工程 DBC"));
        var first = StepNode.Create("Write").WithProperty("target", original.Name)
            .WithProperty("value", "HEX:0020320000000000");
        var second = StepNode.Create("Write").WithProperty("target", original.Name)
            .WithProperty("value", "HEX:FFEE000000000000");
        tx.InsertWithMapping(TestPhase.Test, null, null, 0, first, original);
        tx.Insert(TestPhase.Test, null, null, 1, second);
        // An ordinary edit must not demand confirmation of DBC revisions.
        tx.ReplaceWithMapping(first.Id, first.WithProperty("value",
            "HEX:0000000000000000"), revised);
        Assert.Equal(revised, tx.Current.Mappings.Single());
        // DBC is not an independently versioned TEST resource.
        Assert.False(StepEditTransaction.CanRebindSamePhysicalIdentity(original, revised));
        Assert.False(StepEditTransaction.CanRebindSamePhysicalIdentity(original,
            revised with { CanId = 0x18FF5028 }));
        Assert.False(StepEditTransaction.CanRebindSamePhysicalIdentity(original,
            revised with { Asset = AssetId.New() }));
        Assert.Single(tx.Current.Mappings);
        Assert.Equal(revised, tx.Current.Mappings.Single());
        Assert.Equal(2, tx.Current.Walk().Count(step =>
            step.Properties.GetValueOrDefault("target", "") == original.Name));
        Assert.Equal("HEX:0000000000000000",
            tx.Current.Walk().Single(step => step.Id == first.Id)
                .Properties["value"]);
        tx.Undo();
        Assert.Equal(original, tx.Current.Mappings.Single());
        Assert.Equal("HEX:0020320000000000",
            tx.Current.Walk().Single(step => step.Id == first.Id)
                .Properties["value"]);
        tx.Redo();
        Assert.Equal(revised, tx.Current.Mappings.Single());
    }

    [Fact]
    public void CompleteDbcAssistedLiteralCanBecomesIndependentRawFrameInOneUndo()
    {
        var mapping = new TestTargetMapping("EPB_Command",
            TestTargetKind.CanMessage, AssetId.New(), 1, new string('A', 64),
            BusRole.DutCan, 0x18FF5027, Extended: true);
        var send = StepNode.Create("Write", "发送报文")
            .WithProperty("target", mapping.Name)
            .WithProperty("value", "HEX:0020320000000000")
            .WithProperty("periodMs", "100")
            .WithProperty("durationMs", "1200");
        var tx = new StepEditTransaction(TestDocument.Create("ECU"));
        tx.InsertWithMapping(TestPhase.Test, null, null, 0, send, mapping);

        Assert.Equal(1, tx.ConvertDbcCanSendsToRaw());
        var edited = tx.Current.Walk().Single(node => node.Id == send.Id);
        Assert.Equal("HEX:0020320000000000", edited.Properties["value"]);
        Assert.Equal("100", edited.Properties["periodMs"]);
        Assert.Equal("1200", edited.Properties["durationMs"]);
        Assert.Equal(send.Id, edited.Id);
        var direct = tx.Current.Mappings.Single(m => m.Name == edited.Properties["target"]);
        Assert.Equal(TestTargetKind.RawCan, direct.Kind);
        Assert.Equal(0x18FF5027u, direct.CanId);
        Assert.True(direct.Extended);
        Assert.Equal(0, tx.ConvertDbcCanSendsToRaw());

        tx.Undo();
        Assert.Equal(mapping.Name, tx.Current.Walk().Single(node => node.Id == send.Id)
            .Properties["target"]);
        Assert.DoesNotContain(tx.Current.Mappings, m => m.Kind == TestTargetKind.RawCan);
        tx.Redo();
        Assert.Equal(TestTargetKind.RawCan, tx.Current.Mappings.Single(
            m => m.Name == tx.Current.Walk().Single(node => node.Id == send.Id)
                .Properties["target"]).Kind);
    }

    [Fact]
    public void IncompleteOrNonLiteralDbcSendIsNeverSilentlyConverted()
    {
        var mapping = new TestTargetMapping("EPB_Command",
            TestTargetKind.CanMessage, AssetId.New(), 1, new string('B', 64),
            BusRole.DutCan, 0x123);
        var tx = new StepEditTransaction(TestDocument.Create("ECU"));
        var bad = StepNode.Create("Write", "不完整数据")
            .WithProperty("target", mapping.Name)
            .WithProperty("value", "HEX:GG");
        tx.InsertWithMapping(TestPhase.Test, null, null, 0, bad, mapping);

        Assert.Equal(0, tx.ConvertDbcCanSendsToRaw());
        Assert.Equal(mapping.Name, tx.Current.Walk().Single().Properties["target"]);
        Assert.Single(tx.Current.Mappings);
    }

    [Theory]
    [InlineData(false, 0x7FFu, true)]
    [InlineData(false, 0x800u, false)]
    [InlineData(true, 0x1FFFFFFFu, true)]
    [InlineData(true, 0x20000000u, false)]
    public void RawCanMapping_ValidatesFrameFormatWithoutDbc(
        bool extended, uint id, bool valid)
    {
        var mapping = new TestTargetMapping("CAN1_RAW", TestTargetKind.RawCan,
            default, 0, "", BusRole.DutCan, id, extended);
        if (valid) Assert.Same(mapping, mapping.Validate());
        else Assert.Throws<ArgumentException>(() => mapping.Validate());
    }

    [Fact]
    public void RawKeyMapping_UsesOnlyFixedKeypadBusAndPreservesTestFingerprint()
    {
        var mapping = new TestTargetMapping("KEY_SIM20", TestTargetKind.RawKey,
            default, 0, "", BusRole.KeypadCan);
        mapping.Validate();
        Assert.Throws<ArgumentException>(() =>
            (mapping with { Role = BusRole.DutCan }).Validate());
        var tx = new StepEditTransaction(TestDocument.Create("Press"));
        tx.InsertWithMapping(TestPhase.Test, null, null, 0,
            StepNode.Create("Write").WithProperty("target", mapping.Name)
                .WithProperty("value", "Pulse:0x00001:300"), mapping);
        var plan = new PlanCompiler().Prepare(tx.Current, allowRealOperations: true);
        Assert.Empty(plan.Diagnostics);
        Assert.True(plan.ValidateFingerprint());
    }


    [Fact]
    public void R2StyleAssetlessIgnRawCanAndKeySimMappings_RoundTripWithoutInventingAssetIds()
    {
        var doc = TestDocument.Create("R2 Contract") with
        {
            Mappings = ImmutableArray.Create(
                new TestTargetMapping("台架.IGN", TestTargetKind.Ignition, default, 0, ""),
                new TestTargetMapping("待核.CAN", TestTargetKind.RawCan, default, 0, "",
                    BusRole.DutCan, 0x7B0),
                new TestTargetMapping("台架.KEY_SIM.20Key", TestTargetKind.RawKey,
                    default, 0, "", BusRole.KeypadCan))
        };
        var restored = TestDocumentCodec.Deserialize(TestDocumentCodec.Serialize(doc));
        Assert.Equal(3, restored.Mappings.Length);
        Assert.All(restored.Mappings, x => Assert.Equal(Guid.Empty, x.Asset.Value));
    }

    [Fact]
    public void NonDbcResourceWithoutAssetIdReportsItsExactName()
    {
        var doc = TestDocument.Create("Bad Generated Project") with
        {
            Mappings = ImmutableArray.Create(
                new TestTargetMapping("绿通.缺失的波形配置", TestTargetKind.WaveProfile,
                    default, 1, new string('a', 64)))
        };
        var error = Assert.Throws<FormatException>(() =>
            TestDocumentCodec.Deserialize(TestDocumentCodec.Serialize(doc)));
        Assert.Contains("绿通.缺失的波形配置", error.Message);
    }

    [Fact]
    public void DbcSignalReferenceOnlyPersistsSemanticIdentity()
    {
        var original = new TestTargetMapping("HydEPB.Debug_702.KeyStat",
            TestTargetKind.Signal, AssetId.New(), 7, new string('B', 64),
            BusRole.DutCan, 0x702, false, "KeyStat", "rpm");
        var semantic = original.ForCurrentProjectDbc().Validate();
        Assert.Equal(original.Name, semantic.Name);
        Assert.Equal(original.CanId, semantic.CanId);
        Assert.Equal("KeyStat", semantic.SignalName);
        Assert.Equal(Guid.Empty, semantic.Asset.Value);
        Assert.Equal(0, semantic.AssetRevision);
        Assert.Equal("", semantic.AssetSha256);
        Assert.Equal("", semantic.Unit);
        var doc = TestDocument.Create("当前工程信号")
            with { Mappings = ImmutableArray.Create(semantic) };
        var stored = TestDocumentCodec.Deserialize(TestDocumentCodec.Serialize(doc));
        Assert.Equal(semantic, Assert.Single(stored.Mappings));
    }

    [Fact]
    public void EnabledStepScope_ExcludesDisabledSubtreeAndUnusedHardwarePermissions()
    {
        var active = new TestTargetMapping("ECU_CAN", TestTargetKind.RawCan,
            default, 0, "", BusRole.DutCan, 0x123);
        var unused = new TestTargetMapping("KEY_UNUSED", TestTargetKind.RawKey,
            default, 0, "", BusRole.KeypadCan);
        var disabled = StepNode.Create("Sequence").WithProperty("enabled", "false")
            .WithSlot("body", StepNode.Create("Write")
                .WithProperty("target", unused.Name)
                .WithProperty("value", "Hold:0x00001:1000"));
        var enabled = StepNode.Create("Write")
            .WithProperty("target", active.Name).WithProperty("value", "HEX:0102");
        var doc = TestDocument.Create("Scope") with
        {
            Mappings = ImmutableArray.Create(active, unused)
        };
        doc = doc with { Phases = doc.Phases.SetItem(TestPhase.Test,
            ImmutableArray.Create(disabled, enabled)) };
        Assert.Single(TestRunStepScope.RequiredMappings(doc));
        Assert.Equal(active.Name, TestRunStepScope.RequiredMappings(doc)[0].Name);
        Assert.True(TestRunStepScope.RequiresPhysicalWrite(doc));
        var withoutActive = doc with
        {
            Phases = doc.Phases.SetItem(TestPhase.Test, ImmutableArray.Create(disabled))
        };
        Assert.False(TestRunStepScope.RequiresPhysicalWrite(withoutActive));
    }

    [Fact]
    public void RealPreflight_RejectsShortCanCycleAndAccidentalKeypadDbcTransmit()
    {
        var raw = new TestTargetMapping("CAN0_ECU", TestTargetKind.RawCan,
            default, 0, "", BusRole.DutCan, 0x701);
        var dbcWrongBus = new TestTargetMapping("DBC_TO_KEYPAD", TestTargetKind.CanMessage,
            AssetId.New(), 1, new string('a', 64), BusRole.KeypadCan, 0x123);
        var doc = TestDocument.Create("InvalidOperation") with
        {
            Mappings = ImmutableArray.Create(raw, dbcWrongBus)
        };
        doc = doc with
        {
            Phases = doc.Phases.SetItem(TestPhase.Test, ImmutableArray.Create(
                StepNode.Create("Write").WithProperty("target", raw.Name)
                    .WithProperty("value", "HEX:01").WithProperty("periodMs", "15"),
                StepNode.Create("Write").WithProperty("target", dbcWrongBus.Name)
                    .WithProperty("value", "HEX:0000000000000000")))
        };
        var plan = new PlanCompiler().Prepare(doc, allowRealOperations: true);
        Assert.Contains(plan.Diagnostics, issue => issue.Contains("CAN 周期", StringComparison.Ordinal));
        Assert.Contains(plan.Diagnostics, issue => issue.Contains("ECU CAN", StringComparison.Ordinal));
    }
    [Fact]
    public void DbcAssistedCanSendConvertsToLiteralFrameWithoutChangingPayloadOrTiming()
    {
        var asset = AssetId.New();
        var bound = new TestTargetMapping("HydEPB.VCU_EPB_Command2",
            TestTargetKind.CanMessage, asset, 1, new string('A', 64),
            BusRole.DutCan, 0x18FF5027, Extended: true);
        var firstRaw = DirectCanSendMigration.DirectTarget(0x7B0, extended: false);
        var tx = new StepEditTransaction(TestDocument.Create("DBC 辅助发送回归"));
        var first = StepDescriptorCatalog.Builtins().CreateNodeForAction("can") with
        {
            Name = "纯字节单发"
        };
        first = first.WithProperty("target", firstRaw.Name)
            .WithProperty("value", "HEX:FFEE000000000000")
            .WithProperty("periodMs", "0");
        var second = StepDescriptorCatalog.Builtins().CreateNodeForAction("can") with
        {
            Name = "DBC 辅助周期发送"
        };
        second = second.WithProperty("target", bound.Name)
            .WithProperty("value", "HEX:0020320000000000")
            .WithProperty("periodMs", "65").WithProperty("durationMs", "0");
        tx.InsertWithMapping(TestPhase.Test, null, null, 0, first, firstRaw);
        tx.InsertWithMapping(TestPhase.Test, null, null, 1, second, bound);

        var original = TestDocumentCodec.Serialize(tx.Current);
        Assert.Single(DirectCanSendMigration.Candidates(tx.Current));
        Assert.Equal(1, tx.ConvertDbcCanSendsToRaw());

        var changed = tx.Current;
        var newSteps = changed.Get(TestPhase.Test);
        Assert.Equal(first, newSteps[0]);
        Assert.Equal(second.Id, newSteps[1].Id);
        Assert.Equal(second.Name, newSteps[1].Name);
        Assert.Equal("HEX:0020320000000000", newSteps[1].Properties["value"]);
        Assert.Equal("65", newSteps[1].Properties["periodMs"]);
        Assert.Equal("0", newSteps[1].Properties["durationMs"]);
        Assert.Equal("RAW-ECU-CAN-0x18FF5027-EXT", newSteps[1].Properties["target"]);
        var required = TestRunStepScope.RequiredMappings(changed);
        Assert.Equal(2, required.Count);
        Assert.All(required, m => Assert.Equal(TestTargetKind.RawCan, m.Kind));
        Assert.All(required, m => Assert.Equal(Guid.Empty, m.Asset.Value));
        Assert.Empty(new PlanCompiler().Prepare(changed, allowRealOperations: true).Diagnostics);

        tx.Undo();
        Assert.Equal(original, TestDocumentCodec.Serialize(tx.Current));
        tx.Redo();
        Assert.Equal("RAW-ECU-CAN-0x18FF5027-EXT",
            tx.Current.Get(TestPhase.Test)[1].Properties["target"]);
    }

    [Fact]
    public void LegacyDbcNonHexWriteIsNotSilentlyChanged()
    {
        var binding = new TestTargetMapping("HydEPB.SymbolicWrite",
            TestTargetKind.CanMessage, AssetId.New(), 4, new string('b', 64),
            BusRole.DutCan, 0x123);
        var tx = new StepEditTransaction(TestDocument.Create("legacy symbolic"));
        tx.InsertWithMapping(TestPhase.Test, null, null, 0,
            StepNode.Create("Write").WithProperty("target", binding.Name)
                .WithProperty("value", "KeyStat=2"), binding);
        Assert.Empty(DirectCanSendMigration.Candidates(tx.Current));
        Assert.Equal(0, tx.ConvertDbcCanSendsToRaw());
        Assert.True(tx.CanUndo);
        Assert.Equal(binding.Name,
            tx.Current.Get(TestPhase.Test)[0].Properties["target"]);
    }

    [Fact]
    public void SingleRawCanStepDoesNotRequireDbcMappingFromLaterSteps()
    {
        var direct = DirectCanSendMigration.DirectTarget(0x7B0, false);
        var stale = new TestTargetMapping("OldDBC", TestTargetKind.CanMessage,
            AssetId.New(), 1, new string('c', 64), BusRole.DutCan, 0x18FF5027, true);
        var tx = new StepEditTransaction(TestDocument.Create("two independent steps"));
        var raw = StepDescriptorCatalog.Builtins().CreateNodeForAction("can")
            .WithProperty("target", direct.Name)
            .WithProperty("value", "HEX:FFEE0000");
        var db = StepDescriptorCatalog.Builtins().CreateNodeForAction("can")
            .WithProperty("target", stale.Name)
            .WithProperty("value", "HEX:0020320000000000");
        tx.InsertWithMapping(TestPhase.Test, null, null, 0, raw, direct);
        tx.InsertWithMapping(TestPhase.Test, null, null, 1, db, stale);
        var isolated = TestRunStepScope.ForSingleStep(tx.Current, raw.Id);
        Assert.Single(TestRunStepScope.RequiredMappings(isolated));
        Assert.Equal(TestTargetKind.RawCan, isolated.Mappings[0].Kind);
        Assert.Empty(new PlanCompiler().Prepare(isolated, allowRealOperations: true).Diagnostics);
    }

}
