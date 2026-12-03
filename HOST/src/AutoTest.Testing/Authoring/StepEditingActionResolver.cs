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

        var actions = catalog.EditingActions.Where(a =>
            string.Equals(a.StepType, step.Type, StringComparison.Ordinal)).ToArray();
        if (actions.Length == 0) return null;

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

        // A saved binding is authoritative: even a stale insertion-time key
        // must never turn an existing KEY or IGN action into a CAN action.
        var resolved = actions.FirstOrDefault(a => a.Key == key);
        if (resolved is not null) return resolved;

        // A fresh Write draft has no target yet. Its insertion-time palette
        // action is the only available clue until the engineer binds it.
        if (!string.IsNullOrWhiteSpace(initialActionKey))
        {
            var explicitAction = actions.FirstOrDefault(a =>
                string.Equals(a.Key, initialActionKey, StringComparison.Ordinal));
            if (explicitAction is not null) return explicitAction;
        }

        // If a saved binding is missing, allow the engineer to open an editor
        // to repair it. This never grants permission for physical execution.
        return actions[0];
    }
}
