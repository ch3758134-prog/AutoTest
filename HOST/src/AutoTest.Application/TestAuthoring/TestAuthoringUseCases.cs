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

        // The whole authored TEST model must be editable, not merely the
        // "Write" symptom. A valid runtime node with no corresponding
        // palette/editor action is a startup contract failure.
        var actionTypes = _catalog.EditingActions.Select(a => a.StepType)
            .ToHashSet(StringComparer.Ordinal);
        var nonEditable = _catalog.Enumerate()
            .Where(d => d.Execution != StepExecutionCapability.Unsupported && !d.ExpansionOnly &&
                !actionTypes.Contains(d.Type))
            .Select(d => d.Type).OrderBy(x => x, StringComparer.Ordinal).ToArray();
        if (nonEditable.Length != 0 ||
            !_catalog.Actions.Any(a => a.Key == "can" && a.StepType == "Write") ||
            !_catalog.Actions.Any(a => a.Key == "key" && a.StepType == "Write") ||
            !_catalog.Actions.Any(a => a.Key == "ign" && a.StepType == "Write"))
            throw new InvalidOperationException(
                "TEST 操作目录未完整初始化，无法进入工程编辑：" +
                (nonEditable.Length == 0 ? "CAN / KEY / IGN" :
                    string.Join(", ", nonEditable)));
    }

    public IReadOnlyList<StepActionDefinition> AvailableActions => _catalog.Actions;

    public StepNode CreateStepDraft(string actionKey) =>
        _catalog.CreateNodeForAction(actionKey);

    // A node descriptor without a corresponding editor action is NOT
    // evidence that a persisted STEP can actually be reopened for editing.
    public bool SupportsEditing(string stepType) =>
        _catalog.EditingActions.Any(action =>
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
