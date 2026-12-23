using AutoTest.Testing.Authoring;
using Xunit;

namespace AutoTest.Testing.Tests;

public sealed class StepActionCatalogContractTests
{
    [Fact]
    public void ExpandedFlowInternalsAreExecutableWithoutBeingAuthoringActions()
    {
        var catalog = StepDescriptorCatalog.Builtins();
        foreach (var type in new[] { "FlowAssign", "FlowReturn" })
        {
            var descriptor = Assert.IsType<StepDescriptor>(catalog.Lookup(type));
            Assert.True(descriptor.ExpansionOnly);
            Assert.Equal(StepExecutionCapability.Interpreter, descriptor.Execution);
            Assert.DoesNotContain(catalog.EditingActions, action => action.StepType == type);
        }
    }

    [Fact]
    public void EveryPaletteActionHasOneExecutableNodeDefinition()
    {
        var catalog = StepDescriptorCatalog.Builtins();

        Assert.Equal(catalog.Actions.Count, catalog.Actions.Select(x => x.Key)
            .Distinct(StringComparer.Ordinal).Count());

        foreach (var action in catalog.Actions)
        {
            var descriptor = Assert.IsType<StepDescriptor>(catalog.Lookup(action.StepType));
            Assert.NotEqual(StepExecutionCapability.Unsupported, descriptor.Execution);
        }

        Assert.DoesNotContain(catalog.Actions, x => x.StepType is "Flash" or "TryCatch" or "When");
        Assert.Contains(catalog.Actions, x => x.StepType == "UdsRequest");
    }

    [Fact]
    public void SharedWriteNodeUsesActionSpecificDefaults()
    {
        var catalog = StepDescriptorCatalog.Builtins();

        var can = catalog.CreateNodeForAction("can");
        var key = catalog.CreateNodeForAction("key");
        var ign = catalog.CreateNodeForAction("ign");

        Assert.Equal("HEX:0000000000000000", can.Properties["value"]);
        Assert.Equal("0", can.Properties["periodMs"]);
        Assert.Equal("Hold:0x00000:1000", key.Properties["value"]);
        Assert.Equal("ON", ign.Properties["value"]);
        Assert.Equal("target", catalog.FindAction("can")!.TargetProperty);
    }

    [Fact]
    public void SelectivePeriodicStopSharesTypedAuthoringAndRuntimeContract()
    {
        var catalog = StepDescriptorCatalog.Builtins();
        var node = catalog.CreateNodeForAction("stop-one-can");
        Assert.Equal("One", node.Properties["mode"]);
        Assert.Empty(catalog.ValidateParameters(node, "CAN"));
        Assert.NotEmpty(catalog.ValidateParameters(node.WithProperty("canId", "0x800"), "CAN"));
        Assert.Empty(catalog.ValidateParameters(node.WithProperty("frameFormat", "Extended")
            .WithProperty("canId", "0x1FFFFFFF"), "CAN"));
        Assert.NotEmpty(catalog.ValidateParameters(node.WithProperty("frameFormat", "Extended")
            .WithProperty("canId", "0x20000000"), "CAN"));
        Assert.Empty(catalog.ValidateParameters(catalog.CreateNodeForAction("stop-can"), "CAN"));
    }

    [Fact]
    public void ContextualCaseIsNotOfferedAsAGlobalAction()
    {
        var catalog = StepDescriptorCatalog.Builtins();
        var caseAction = Assert.Single(catalog.EditingActions, x => x.Key == "case");

        Assert.True(caseAction.ContextualOnly);
        Assert.Equal("Case", caseAction.StepType);
        Assert.DoesNotContain(catalog.Actions, x => x.Key == "case");
    }

    [Fact]
    public void NewActionsPrefillAllNonIdentityNumericAndChoiceParameters()
    {
        var catalog = StepDescriptorCatalog.Builtins();
        foreach (var action in catalog.Actions)
        {
            var node = catalog.CreateNodeForAction(action.Key);
            var descriptor = catalog.Lookup(action.StepType)!;
            foreach (var parameter in descriptor.Parameters.Where(p =>
                p.Kind is StepParameterKind.Integer or StepParameterKind.Number or
                    StepParameterKind.Choice &&
                p.Key != "flowRevision"))
            {
                var value = node.Properties[parameter.Key];
                Assert.False(string.IsNullOrWhiteSpace(value),
                    action.Key + " / " + parameter.Key + " has no default.");
                Assert.DoesNotContain(catalog.ValidateParameters(node,
                    action.Key, allowIncompleteSteps: true),
                    issue => issue.Contains(parameter.Label, StringComparison.Ordinal));
            }
        }
    }

    [Fact]
    public void StepDefaultsAreEditableAndNeverOverwriteSavedParameters()
    {
        var catalog = StepDescriptorCatalog.Builtins();
        var wave = catalog.CreateNodeForAction("wave-check");
        Assert.Equal("10000", wave.Properties["captureDurationMs"]);
        Assert.Equal("500", wave.Properties["durationToleranceMs"]);
        Assert.Equal("0", wave.Properties["fixedOffsetMs"]);
        Assert.Equal("0", wave.Properties["maximumSampleGapMs"]);

        var changed = wave.WithProperty("captureDurationMs", "18000")
            .WithProperty("maximumSampleGapMs", "120");
        Assert.Equal("18000", changed.Properties["captureDurationMs"]);
        Assert.Equal("120", changed.Properties["maximumSampleGapMs"]);
        Assert.Equal("10000", wave.Properties["captureDurationMs"]);

        var dbc = catalog.CreateNodeForAction("assert-signal");
        // Actual expected values and signal identities are NOT guessed.
        Assert.Empty(dbc.Properties["expected"]);
        Assert.Empty(dbc.Properties["target"]);
        Assert.Equal("5000", dbc.Properties["timeoutMs"]);
        var editedDbc = dbc.WithProperty("expected", "5")
            .WithProperty("timeoutMs", "8000");
        Assert.Equal("5", editedDbc.Properties["expected"]);
        Assert.Equal("8000", editedDbc.Properties["timeoutMs"]);
    }

    [Fact]
    public void EveryNewActionCreatesItsRequiredSlotsAndParameterDefaults()
    {
        var catalog = StepDescriptorCatalog.Builtins();

        foreach (var action in catalog.Actions)
        {
            var descriptor = catalog.Lookup(action.StepType)!;
            var node = catalog.CreateNodeForAction(action.Key);

            Assert.All(descriptor.RequiredSlots, slot => Assert.True(node.Slots.ContainsKey(slot)));
            Assert.All(descriptor.Parameters,
                parameter => Assert.True(node.Properties.ContainsKey(parameter.Key)));
        }
    }
}
