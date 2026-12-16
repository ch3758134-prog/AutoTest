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
        // Command refresh is performed by the WPF-dispatched main
        // workspace handler, not from the project's arbitrary callback thread.
    }
}
