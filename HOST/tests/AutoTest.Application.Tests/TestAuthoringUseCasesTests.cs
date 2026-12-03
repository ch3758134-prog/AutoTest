using System.Collections.Immutable;
using AutoTest.Contracts;
using AutoTest.Application.TestAuthoring;
using AutoTest.Testing.Authoring;
using Xunit;

namespace AutoTest.Application.Tests;

public sealed class TestAuthoringUseCasesTests
{
    [Fact]
    public void CreatesActionSpecificDraftsFromTheCanonicalTestSchema()
    {
        var useCases = new TestAuthoringUseCases();

        var can = useCases.CreateStepDraft("can");
        var key = useCases.CreateStepDraft("key");
        var branch = useCases.CreateStepDraft("if");

        Assert.Equal("Write", can.Type);
        Assert.Equal("HEX:0000000000000000", can.Properties["value"]);
        Assert.Equal("Hold:0x00000:1000", key.Properties["value"]);
        Assert.Equal("==", branch.Properties["operator"]);
        Assert.Contains("then", branch.Slots.Keys);
        Assert.Contains("else", branch.Slots.Keys);
    }

    [Fact]
    public void DoesNotExposeUnimplementedOrRemovedNodesForEditing()
    {
        var useCases = new TestAuthoringUseCases();

        Assert.True(useCases.SupportsEditing("Write"));
        Assert.True(useCases.SupportsEditing("WaveCompare"));
        Assert.False(useCases.SupportsEditing("When"));
        Assert.False(useCases.SupportsEditing("TryCatch"));
        Assert.False(useCases.SupportsEditing("Flash"));
        Assert.False(useCases.SupportsEditing("CanSend"));
    }

    [Fact]
    public void SavedWavePrimitivesRemainEditableButCannotBeNewPaletteActions()
    {
        // The constructor's completeness guard must not reject a directory
        // containing internal wave primitives that are not new-step actions.
        var authoring = new TestAuthoringUseCases();
        var internalActions = new[]
        {
            ("WaveStart", "wave-start"),
            ("WaveStop", "wave-stop"),
            ("WaveAnalyze", "wave-analyze"),
            ("WaveCompare", "wave-compare")
        };
        foreach (var (stepType, key) in internalActions)
        {
            Assert.True(authoring.SupportsEditing(stepType));
            Assert.Equal(key, authoring.ResolveEditingAction(
                StepNode.Create(stepType), [])?.Key);
            Assert.DoesNotContain(authoring.AvailableActions,
                action => action.StepType == stepType);
            Assert.Throws<ArgumentException>(() => authoring.CreateStepDraft(key));
        }
        Assert.Contains(authoring.AvailableActions,
            action => action.Key == "wave-check" && action.StepType == "WaveCheck");
    }

    [Fact]
    public void SavedHydEpbRawCanAndKeyWritesRecoverTheirEditingActionsAfterCodecRoundTrip()
    {
        var authoring = new TestAuthoringUseCases();
        var can = authoring.CreateStepDraft("can")
            .WithProperty("target", "RAW-ECU-CAN-0x18FF5027-EXT")
            .WithProperty("value", "HEX:0020320000000000")
            .WithProperty("periodMs", "65")
            .WithProperty("durationMs", "0");
        var key = authoring.CreateStepDraft("key")
            .WithProperty("target", "KEY_20")
            .WithProperty("value", "Hold:0x01800:1000");
        var mappings = ImmutableArray.Create(
            new TestTargetMapping("RAW-ECU-CAN-0x18FF5027-EXT",
                TestTargetKind.RawCan, default, 0, "",
                BusRole.DutCan, 0x18FF5027, true),
            new TestTargetMapping("KEY_20", TestTargetKind.RawKey,
                default, 0, "", BusRole.KeypadCan));

        var empty = TestDocument.Create("HydEPB");
        var original = empty with
        {
            Mappings = mappings,
            Phases = empty.Phases.SetItem(TestPhase.Test,
                ImmutableArray.Create(can, key))
        };
        var reopened = TestDocumentCodec.Deserialize(TestDocumentCodec.Serialize(original));
        var steps = reopened.Get(TestPhase.Test);

        Assert.Equal(2, steps.Length);
        Assert.True(authoring.SupportsEditing(steps[0].Type));
        Assert.True(authoring.SupportsEditing(steps[1].Type));
        Assert.Equal("can", authoring.ResolveEditingAction(steps[0], reopened.Mappings)?.Key);
        Assert.Equal("key", authoring.ResolveEditingAction(steps[1], reopened.Mappings)?.Key);
        // The persisted physical mapping must win even if an obsolete
        // insertion-time action hint is accidentally passed on reopen.
        Assert.Equal("key",
            authoring.ResolveEditingAction(steps[1], reopened.Mappings, "can")?.Key);
    }

    [Fact]
    public void CanMessageAndIgnitionSavedWritesAlsoResolveWithoutTransientActionKey()
    {
        var authoring = new TestAuthoringUseCases();
        var dbcAsset = AutoTest.Core.AssetId.Create(Guid.NewGuid());
        var mappings = new[]
        {
            new TestTargetMapping("VCU", TestTargetKind.CanMessage,
                dbcAsset, 1, new string('A', 64),
                BusRole.DutCan, 0x18FF5027, true),
            new TestTargetMapping("IGN", TestTargetKind.Ignition, default, 0, "")
        };
        var send = authoring.CreateStepDraft("can")
            .WithProperty("target", "VCU");
        var ign = authoring.CreateStepDraft("ign")
            .WithProperty("target", "IGN");
        Assert.Equal("can", authoring.ResolveEditingAction(send, mappings)?.Key);
        Assert.Equal("ign", authoring.ResolveEditingAction(ign, mappings)?.Key);
        // Sequence is a first-class palette action and must remain editable.
        Assert.True(authoring.SupportsEditing("Sequence"));
        Assert.Equal("sequence",
            authoring.ResolveEditingAction(
                authoring.CreateStepDraft("sequence"), mappings)?.Key);
        Assert.False(authoring.SupportsEditing("UnknownUnregisteredStep"));
    }

    [Fact]
    public void ExposesOnlyVariablesProvenAvailableBeforeTheSelectedStep()
    {
        var useCases = new TestAuthoringUseCases();
        var document = TestDocument.Create("Variable flow");
        var tx = new StepEditTransaction(document);
        tx.Insert(TestPhase.Test, null, null, 0,
            StepNode.Create("SetVariable").WithProperty("variable", "brakeState")
                .WithProperty("value", "1"));
        var selected = StepNode.Create("If").WithProperty("variable", "brakeState")
            .WithProperty("operator", "==").WithProperty("equals", "1")
            .WithSlot("then").WithSlot("else");
        tx.Insert(TestPhase.Test, null, null, 1, selected);

        Assert.Contains(useCases.AvailableVariables(tx.Current, selected.Id),
            variable => variable.Name == "brakeState");
    }
}