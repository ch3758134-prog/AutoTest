using AutoTest.Desktop.Shell;
using AutoTest.Desktop.Hardware;
using AutoTest.Desktop.Testing;
using AutoTest.Desktop.Projects;
using Xunit;

namespace AutoTest.Desktop.Tests.Shell;

/// <summary>
/// Application-boundary contract, without starting a real USB link, scanner,
/// or attempting a production scan in unit tests.
/// </summary>
public sealed class StandaloneProductionHostTests
{
    [Fact]
    public void ProductionHostConstructsWithoutEngineeringShellOrEditor()
    {
        var constructor = Assert.Single(typeof(ProductionStationHostViewModel).GetConstructors());
        var parameters = constructor.GetParameters().Select(p => p.ParameterType).ToArray();
        Assert.DoesNotContain(typeof(MainWindowViewModel), parameters);
        Assert.DoesNotContain(typeof(MainWindow), parameters);
        Assert.Contains(typeof(HardwareConnectionService), parameters);
        Assert.Contains(typeof(RealTestWorkbenchService), parameters);
        Assert.Contains(typeof(ProjectWorkspaceService), parameters);
    }

    [Fact]
    public void SeparateStationRetainsOneRealOperatorExecutionType()
    {
        var property = typeof(ProductionStationHostViewModel)
            .GetProperty(nameof(ProductionStationHostViewModel.Operator));
        Assert.NotNull(property);
        Assert.Equal(typeof(AutomaticTestHomeViewModel), property!.PropertyType);
        // Existing physical execution and production Inspection logic remains
        // one path; no alternative simulator or separate production recipe.
        Assert.NotNull(typeof(AutomaticTestHomeViewModel)
            .GetMethod(nameof(AutomaticTestHomeViewModel.StopOperatorForShutdownAsync)));
    }
}
