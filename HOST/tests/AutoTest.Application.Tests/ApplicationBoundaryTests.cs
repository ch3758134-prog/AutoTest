using AutoTest.Application.Production;
using Xunit;

namespace AutoTest.Application.Tests;

public sealed class ApplicationBoundaryTests
{
    [Fact]
    public void ProductionEvidenceAndHardwareServicesLiveInWpfFreeApplicationAssembly()
    {
        var assembly = typeof(ProductionInspectionCapture).Assembly;
        Assert.Same(assembly, typeof(HardwareConnectionService).Assembly);
        Assert.Equal("AutoTest.Application", typeof(HardwareConnectionService).Assembly.GetName().Name);
        Assert.Equal("AutoTest.Application", assembly.GetName().Name);

        var references = assembly.GetReferencedAssemblies()
            .Select(reference => reference.Name ?? "")
            .ToHashSet(StringComparer.Ordinal);

        Assert.DoesNotContain("AutoTest.Desktop", references);
        Assert.DoesNotContain("PresentationFramework", references);
        Assert.DoesNotContain("PresentationCore", references);
        Assert.DoesNotContain("WindowsBase", references);
    }
}
