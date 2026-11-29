using Prism.Commands;
namespace AutoTest.Desktop.Shell;
public sealed partial class MainWindowViewModel
{
    public DelegateCommand ShowSpecialistWorkspaceCommand { get; private set; } = null!;
    public DelegateCommand ShowEquipmentWorkspaceCommand { get; private set; } = null!;
    public bool IsSpecialistWorkspace => IsEngineerWorkspace &&
        ActiveEditorTab?.Key == "specialist-home";
    public bool IsEquipmentWorkspace => IsEngineerWorkspace &&
        ActiveEditorTab?.Key == "equipment-home";
    public bool IsEngineeringHomeSpace =>
        IsEngineerWorkspace && !IsSpecialistWorkspace && !IsEquipmentWorkspace;

    private void InitializeToolWorkspaces()
    {
        ShowSpecialistWorkspaceCommand =
            new DelegateCommand(async () => await ShowSpecialistToolsAsync());
        ShowEquipmentWorkspaceCommand =
            new DelegateCommand(async () => await ShowEquipmentToolsAsync());
    }

    private async Task ShowSpecialistToolsAsync()
    {
        if (!IsEngineerWorkspace)
        {
            await ShowDeveloperAsync();
            if (!IsEngineerWorkspace) return;
        }
        ActivateEditor("specialist-home",
            new SpecialistToolsHomeView { DataContext = this }, "专业工具", () => true);
    }

    private async Task ShowEquipmentToolsAsync()
    {
        if (!IsEngineerWorkspace)
        {
            await ShowDeveloperAsync();
            if (!IsEngineerWorkspace) return;
        }
        ActivateEditor("equipment-home",
            new EquipmentDebugHomeView { DataContext = this }, "设备调试", () => true);
    }
}
