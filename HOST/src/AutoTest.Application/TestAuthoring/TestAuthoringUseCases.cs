using System.Collections.Immutable;
using AutoTest.Core;
using AutoTest.Testing.Authoring;
using AutoTest.Testing.Preparation;

namespace AutoTest.Application.TestAuthoring;

/// <summary>
/// Application use cases for the single canonical TEST authoring model.
/// Desktop views request actions and validation outcomes; they do not decide
/// which TEST node can be created or which runtime mode may compile it.
/// </summary>
public sealed class TestAuthoringUseCases
{
    private readonly StepDescriptorCatalog _catalog;
    private readonly PlanCompiler _compiler;

    // Single public constructor is intentional. Prism.DryIoc creates this
    // service reflectively; exposing a second public (catalog, compiler)
    // overload lets the container activate an EMPTY StepDescriptorCatalog
    // using its parameterless constructor. The TEST tree still renders, but
    // every stored Write/Read/Wait action then appears "unsupported" in the
    // editor. Never accept an arbitrary DI-created catalog here.
    public TestAuthoringUseCases()
    {
        _catalog = StepDescriptorCatalog.Builtins();
        _compiler = new PlanCompiler(_catalog);

        // Startup invariant: editing capability is a product contract, not a
        // permissive optional plugin. Fail at construction rather than show
        // dozens of uneditable TEST steps during real engineering.
        if (!_catalog.Actions.Any(a => a.Key == "can" && a.StepType == "Write") ||
            !_catalog.Actions.Any(a => a.Key == "key" && a.StepType == "Write") ||
            !_catalog.Actions.Any(a => a.Key == "ign" && a.StepType == "Write"))
            throw new InvalidOperationException(
                "TEST 操作目录未完整初始化：CAN / KEY / IGN 的编辑操作不可用。");
    }

    public IReadOnlyList<StepActionDefinition> AvailableActions => _catalog.Actions;

    public StepNode CreateStepDraft(string actionKey) =>
        _catalog.CreateNodeForAction(actionKey);

    // A node descriptor without a corresponding editor action is NOT
    // evidence that a persisted STEP can actually be reopened for editing.
    public bool SupportsEditing(string stepType) =>
        _catalog.Actions.Any(action =>
            string.Equals(action.StepType, stepType, StringComparison.Ordinal));

    public StepActionDefinition? ResolveEditingAction(
        StepNode step, IReadOnlyList<TestTargetMapping> mappings,
        string? initialActionKey = null) =>
        StepEditingActionResolver.Resolve(_catalog, step, mappings, initialActionKey);

    public IReadOnlyList<TestVariableFlowValidator.AvailableVariable> AvailableVariables(
        TestDocument document, StepId step) =>
        TestVariableFlowValidator.Before(document, step);

    public ImmutableArray<string> ValidateEditableDocument(TestDocument document)
    {
        ArgumentNullException.ThrowIfNull(document);
        return StepTreeValidator.ValidateTree(document, _catalog,
            allowIncompleteSteps: true);
    }

    public PreparedTestPlan PrepareForExecution(TestDocument document,
        IReadOnlyCollection<string>? inheritedVariables = null) =>
        _compiler.Prepare(document, allowRealOperations: true,
            inheritedVariables: inheritedVariables);
}