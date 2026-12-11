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
        Assert.Same(assembly, typeof(AutoTest.Desktop.Testing.DbcPresentation).Assembly);
        Assert.Same(assembly, typeof(AutoTest.Desktop.Testing.TestTargetCatalog).Assembly);
        Assert.Same(assembly, typeof(AutoTest.Desktop.Testing.DbcSignalHierarchy).Assembly);
        Assert.Same(assembly, typeof(AutoTest.Desktop.Testing.DbcCurrentSelection).Assembly);
        Assert.Same(assembly, typeof(LocalResourceLibrary).Assembly);
        Assert.Same(assembly, typeof(PortableWaveStandardLibrary).Assembly);
        Assert.Same(assembly, typeof(ProjectConfigurationCodec).Assembly);
        Assert.Same(assembly, typeof(ProjectResourceOverviewReader).Assembly);
        Assert.Same(assembly, typeof(EngineeringTestProjectPreviewReader).Assembly);
        Assert.Same(assembly, typeof(DbcEditorSession).Assembly);
        Assert.Same(assembly, typeof(TestEditorSession).Assembly);
        Assert.Same(assembly, typeof(TestProjectEditorSession).Assembly);
        Assert.Same(assembly, typeof(ResourceDependencyGroup).Assembly);
        Assert.Same(assembly, typeof(RecentProjectStore).Assembly);

        var references = assembly.GetReferencedAssemblies()
            .Select(reference => reference.Name ?? "")
            .ToHashSet(StringComparer.Ordinal);
        Assert.DoesNotContain("AutoTest.Desktop", references);
        Assert.DoesNotContain("PresentationFramework", references);
        Assert.DoesNotContain("PresentationCore", references);
        Assert.DoesNotContain("WindowsBase", references);
    }
}
