using AutoTest.Desktop.Projects;
using Xunit;

namespace AutoTest.Projects.Tests;

public sealed class WorkspaceAssemblyBoundaryTests
{
    [Fact]
    public void ProjectWorkspaceAndResourceContractsLiveInProjectsAssembly()
    {
        var assembly = typeof(ProjectWorkspaceService).Assembly;
        Assert.Equal("AutoTest.Projects", assembly.GetName().Name);
        Assert.Same(assembly, typeof(AutomaticTestResourceContract).Assembly);
        Assert.Same(assembly, typeof(ProjectResourceRevisionArchive).Assembly);
        Assert.Same(assembly, typeof(ProjectDbcDefinition).Assembly);
        Assert.Same(assembly, typeof(ProjectDbcSignalCompatibility).Assembly);

        var references = assembly.GetReferencedAssemblies()
            .Select(reference => reference.Name ?? "")
            .ToHashSet(StringComparer.Ordinal);
        Assert.DoesNotContain("AutoTest.Desktop", references);
        Assert.DoesNotContain("PresentationFramework", references);
        Assert.DoesNotContain("PresentationCore", references);
        Assert.DoesNotContain("WindowsBase", references);
    }
}
