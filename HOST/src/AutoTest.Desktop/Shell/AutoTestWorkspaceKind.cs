namespace AutoTest.Desktop.Shell;

/// <summary>
/// Only task workspaces that own a persistent main surface.
/// Specialist and equipment utilities are direct menus, not workspaces.
/// </summary>
internal enum AutoTestWorkspaceKind
{
    Production,
    Engineering
}
