using System.Collections.Immutable;
using System.IO;
using System.Text;
using AutoTest.Contracts;
using AutoTest.Core;
using AutoTest.Desktop.Projects;
using AutoTest.Desktop.Shell;
using AutoTest.Projects.Project;
using AutoTest.Testing.Authoring;
using Xunit;

namespace AutoTest.Desktop.Tests.Projects;

public sealed class ProjectCompositionContractsTests
{
    private const string CurrentDbc = """
        VERSION ""

        NS_ :

        BS_:

        BU_: ECU Tester

        BO_ 291 MotorStatus: 8 ECU
         SG_ Mot_L_current : 0|16@1+ (0.1,0) [0|6553.5] "A" Tester
        """;

    [Fact]
    public async Task ProjectExportAuditUsesCurrentDbcInsteadOfObsoleteTestAssetPin()
    {
        var parent = Path.Combine(Path.GetTempPath(),
            "autotest-mapping-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(parent);
        try
        {
            var dbcFile = Path.Combine(parent, "HydEPB.dbc");
            await File.WriteAllTextAsync(dbcFile, CurrentDbc);
            var workspace = new ProjectWorkspaceService();
            await workspace.CreateAsync("ECU", parent);
            await workspace.ImportDbcAsync(dbcFile);
            var testAsset = Assert.Single(workspace.Current!.Definition.Assets,
                a => a.Kind == ProjectWorkspaceService.TestProgramKind);
            var editing = await workspace.OpenTestEditorAsync(testAsset.Id);
            var signal = new TestTargetMapping("motor",
                TestTargetKind.Signal, default, 0, "",
                BusRole.DutCan, 291, false, "Mot_L_current", "");
            await workspace.SaveTestEditorAsync(editing, editing.Document with
            {
                Mappings = ImmutableArray.Create(signal)
            });
            var opened = workspace.Current!;
            await ProjectBundleContractAudit.ValidateAsync(
                opened.Definition, opened.ManifestPath);
        }
        finally { Directory.Delete(parent, recursive: true); }
    }

    [Fact]
    public async Task SharedTestDefinitionIsVerifiedByAuditEvenWhenInvokedMoreThanOnce()
    {
        var parent = Path.Combine(Path.GetTempPath(),
            "at-test-audit-repeated-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(parent);
        try
        {
            var workspace = new ProjectWorkspaceService();
            await workspace.CreateAsync("ECU", parent);
            var plan = Assert.Single(workspace.Current!.Definition.Assets,
                a => a.Kind == ProjectWorkspaceService.TestProjectKind);
            var editor = await workspace.OpenTestProjectEditorAsync(plan.Id);
            var first = Assert.Single(editor.Document.Packages);
            await workspace.SaveTestProjectEditorAsync(editor,
                editor.Document with
                {
                    Packages =
                    [
                        first,
                        first with { ItemId = Guid.NewGuid(), DisplayName = "复核" }
                    ]
                });
            var context = workspace.Current!;
            await ProjectBundleContractAudit.ValidateAsync(
                context.Definition, context.ManifestPath);

            // Removing the shared TEST after a successful repeated-invocation
            // audit must not be overlooked merely because it is referenced
            // more than once in the execution order.
            var referenced = Assert.Single(context.Definition.Assets,
                a => a.Kind == ProjectWorkspaceService.TestProgramKind);
            var file = ProjectPathPolicy.Normalize(
                context.RootDirectory, referenced.RelativePath);
            File.Delete(file);
            await Assert.ThrowsAsync<InvalidDataException>(() =>
                ProjectBundleContractAudit.ValidateAsync(
                    context.Definition, context.ManifestPath));
        }
        finally { Directory.Delete(parent, recursive: true); }
    }

    [Fact]
    public async Task DisplayNameChangeDoesNotInvalidatePhysicalProjectEntryForPackaging()
    {
        var root = Path.Combine(Path.GetTempPath(),
            "autotest-project-rename-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(root);
        try
        {
            var workspace = new ProjectWorkspaceService();
            var project = await workspace.CreateAsync("Original", root);
            await workspace.SaveProjectInfoAsync("New Display Name", null, null);
            var testAsset = Assert.Single(workspace.Current!.Definition.Assets,
                asset => asset.Kind == ProjectWorkspaceService.TestProgramKind);
            var testEditor = await workspace.OpenTestEditorAsync(testAsset.Id);
            var executableTest = testEditor.Document with
            {
                Phases = testEditor.Document.Phases.SetItem(TestPhase.Test,
                    [StepNode.Create("Expect", "验证定义")
                        .WithProperty("left", "1")
                        .WithProperty("operator", "==")
                        .WithProperty("right", "1")])
            };
            await workspace.SaveTestEditorAsync(testEditor, executableTest);
            Assert.True(File.Exists(project.ManifestPath));
            Assert.Equal("Original.autotest", Path.GetFileName(project.ManifestPath));

            // A project with no FLASH profile is legitimately not publishable.
            // It must fail on that real dependency, not on a renamed caption.
            var error = await Assert.ThrowsAsync<InvalidDataException>(() =>
                ProductionProjectPackageService.ExportAsync(project.ManifestPath,
                    Path.Combine(root, "unconfigured.atpkg")));
            Assert.Contains("FLASH", error.Message);
            Assert.DoesNotContain("请选择工程根目录中的", error.Message);
        }
        finally { Directory.Delete(root, recursive: true); }
    }

    [Fact]
    public void ProductionProjectManagerHasNoEngineeringMetadataSaveHandler()
    {
        Assert.Null(typeof(StationEcuProjectsWindow).GetMethod("Save_Click",
            System.Reflection.BindingFlags.NonPublic |
            System.Reflection.BindingFlags.Instance));
    }
}
