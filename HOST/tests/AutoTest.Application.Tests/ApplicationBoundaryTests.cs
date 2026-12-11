using AutoTest.Application.Production;
using Xunit;

namespace AutoTest.Application.Tests;

public sealed class ApplicationBoundaryTests
{
    [Fact]
    public void ProductionEvidenceCaptureLivesInWpfFreeApplicationAssembly()
    {
        var assembly = typeof(ProductionInspectionCapture).Assembly;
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
