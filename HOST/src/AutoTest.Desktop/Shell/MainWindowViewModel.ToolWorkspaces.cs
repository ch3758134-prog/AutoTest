using Prism.Commands;

namespace AutoTest.Desktop.Shell;

/// <summary>Real top-level user workspaces, never inferred from open tabs.</summary>
internal enum AutoTestWorkspaceKind
{
    Production,
    Engineering,
    Specialist,
    Equipment
}

public sealed partial class MainWindowViewModel
{
    public DelegateCommand ShowSpecialistWorkspaceCommand { get; private set; } = null!;
    public DelegateCommand ShowEquipmentWorkspaceCommand { get; private set; } = null!;
    public bool IsSpecialistWorkspace => _activeWorkspace == AutoTestWorkspaceKind.Specialist;
    public bool IsEquipmentWorkspace => _activeWorkspace == AutoTestWorkspaceKind.Equipment;
    public bool IsEngineeringHomeSpace => _activeWorkspace == AutoTestWorkspaceKind.Engineering;

    private void InitializeToolWorkspaces()
    {
        ShowSpecialistWorkspaceCommand =
            new DelegateCommand(async () => await ShowStandaloneToolsAsync(
                AutoTestWorkspaceKind.Specialist));
        ShowEquipmentWorkspaceCommand =
            new DelegateCommand(async () => await ShowStandaloneToolsAsync(
                AutoTestWorkspaceKind.Equipment));
    }

    private async Task ShowStandaloneToolsAsync(AutoTestWorkspaceKind destination)
    {
        if (_realTest.IsRunning || _automaticTestHome.IsOperatorRunning ||
            _hardware.IsFlashSecuritySensitive)
        {
            StatusMessage = "工位正在执行真实任务，请结束并完成收尾后切换工作区。";
            return;
        }
        // Navigating to a tool is not closing the engineer's open documents.
        // ActiveEditorTab navigation already validates the current inline
        // property draft; never ask every editor to save just to view a tool.
        // These are independent real tool workspaces. They can be opened on
        // a new PC without creating an ECU engineering project, and must not
        // call ShowDeveloperAsync/RestoreLastProjectAsync or affect which ECU
        // is installed for production.
        var specialist = destination == AutoTestWorkspaceKind.Specialist;
        var key = specialist ? "specialist-home" : "equipment-home";
        if (specialist)
            ActivateEditor(key, new SpecialistToolsHomeView { DataContext = this },
                "专业工具", () => true);
        else
            ActivateEditor(key, new EquipmentDebugHomeView { DataContext = this },
                "设备调试", () => true);
        // Leave the old workspace unchanged if an active editor refused to
        // commit its inline edit and the target page could not be activated.
        if (ActiveEditorTab?.Key != key) return;
        SetWorkspaceArea(destination);
    }
}
