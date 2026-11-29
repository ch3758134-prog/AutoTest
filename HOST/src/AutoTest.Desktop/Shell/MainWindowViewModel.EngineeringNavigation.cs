using Prism.Commands;

namespace AutoTest.Desktop.Shell;

/// <summary>Engineering navigation, without any legacy-project recovery workflow.</summary>
public sealed partial class MainWindowViewModel
{
    public DelegateCommand OpenEngineeringHomeCommand { get; private set; } = null!;

    private void InitializeEngineeringHomeNavigation()
    {
        OpenEngineeringHomeCommand = new DelegateCommand(ShowOverview,
            () => HasProject && !IsBusy);
        _workspace.CurrentChanged += (_, _) =>
            OpenEngineeringHomeCommand.RaiseCanExecuteChanged();
    }
}
