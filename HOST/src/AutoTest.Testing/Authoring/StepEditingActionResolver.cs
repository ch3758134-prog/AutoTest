namespace AutoTest.Testing.Authoring;

/// <summary>
/// Resolves an existing saved STEP to the SAME business action available in
/// the new-step palette.  Write is a storage node for CAN, KEY and IGN;
/// only the saved target binding can distinguish those editors on reopen.
/// Do not infer a new action from the displayed Chinese label or a transient
/// action key that existed only during insertion.
/// </summary>
public static class StepEditingActionResolver
{
    public static StepActionDefinition? Resolve(
        StepDescriptorCatalog catalog, StepNode step,
        IReadOnlyList<TestTargetMapping> mappings,
        string? initialActionKey = null)
    {
        ArgumentNullException.ThrowIfNull(catalog);
        ArgumentNullException.ThrowIfNull(step);
        ArgumentNullException.ThrowIfNull(mappings);

        var actions = catalog.Actions.Where(a =>
            string.Equals(a.StepType, step.Type, StringComparison.Ordinal)).ToArray();
        if (actions.Length == 0) return null;

        // Fresh insertion has an explicit action identity before target
        // selection. Reopening a saved STEP must work without it.
        if (!string.IsNullOrWhiteSpace(initialActionKey))
        {
            var explicitAction = actions.FirstOrDefault(a =>
                string.Equals(a.Key, initialActionKey, StringComparison.Ordinal));
            if (explicitAction is not null) return explicitAction;
        }

        string? key = null;
        if (step.Type == "Write")
        {
            var targetName = step.Properties.GetValueOrDefault("target", "");
            var mapped = mappings.FirstOrDefault(m =>
                string.Equals(m.Name, targetName, StringComparison.OrdinalIgnoreCase));
            key = mapped?.Kind switch
            {
                TestTargetKind.RawCan or TestTargetKind.CanMessage => "can",
                TestTargetKind.RawKey or TestTargetKind.Button => "key",
                TestTargetKind.Ignition => "ign",
                _ => null
            };
        }
        else if (step.Type == "If")
            key = step.Properties.GetValueOrDefault("sourceKind", "Variable") == "Signal"
                ? "if-signal" : "if";
        else if (step.Type == "CanStopPeriodic")
            key = step.Properties.GetValueOrDefault("mode", "All") == "One"
                ? "stop-one-can" : "stop-can";

        // If a saved resource binding is missing, the editor must still open
        // so the engineer can repair the STEP. Choosing an editor is NOT
        // permission to execute the STEP with a guessed physical resource.
        return actions.FirstOrDefault(a => a.Key == key) ?? actions[0];
    }
}
