using AutoTest.Desktop.Projects;
using AutoTest.Application.TestAuthoring;
using AutoTest.Desktop.Dbc;
using AutoTest.Desktop.Testing;
using AutoTest.Desktop.Hardware;
using AutoTest.Desktop.Shell;
using Prism.Ioc;

using AutoTest.Application.Production;
namespace AutoTest.Desktop.Bootstrap;

public static class PrismRegistration
{
    public static void RegisterTypes(IContainerRegistry registry,
        bool physicalHardwareAccessAllowed = true)
    {
        registry.RegisterInstance(new HardwareConnectionService(physicalHardwareAccessAllowed));
        registry.RegisterSingleton<LiveDbcSignalService>();
        registry.RegisterSingleton<RealTestWorkbenchService>();
        registry.RegisterSingleton<TestAuthoringUseCases>();
        // Offline review must not reopen or update the operator's last project.
        if (physicalHardwareAccessAllowed)
            registry.RegisterSingleton<RecentProjectStore>();
        else
            registry.RegisterInstance(new RecentProjectStore(System.IO.Path.Combine(
                System.IO.Path.GetTempPath(), "AutoTest-UI-Review",
                Environment.ProcessId.ToString(), "desktop-settings.json")));
        registry.RegisterSingleton<ProjectWorkspaceService>();
        registry.RegisterSingleton<NewProjectDialogService>();
        registry.RegisterSingleton<ProjectFileDialogService>();
        registry.RegisterSingleton<DbcEditorDialogs>();
        registry.RegisterSingleton<TestEditorDialogs>();
        registry.Register<MainWindowViewModel>();
        registry.Register<MainWindow>();
    }
}
