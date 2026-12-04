using System.IO;
using System.Windows;
using AutoTest.Application.Production;
using AutoTest.Desktop.Projects;
using AutoTest.Projects.Project;

namespace AutoTest.Desktop.Shell;

/// <summary>
/// One-time station setup when an ECU project is added. Barcode reception
/// never opens this dialog; a physical scan only resolves saved associations.
/// Both Desktop and the independent Production executable use this same path.
/// </summary>
internal static class StationProjectAssociation
{
    public static async Task<bool> EnsureRegisteredAsync(
        StationEcuProjectRegistry registry, StationEcuProject project, Window? owner)
    {
        ArgumentNullException.ThrowIfNull(registry);
        ArgumentNullException.ThrowIfNull(project);
        var associated = await registry.ListAsync();
        if (associated.Any(x => x.Project.ProjectId == project.ProjectId))
            return true;

        var definition = await ProjectRepository.OpenDefinitionAsync(project.ManifestPath);
        var suggestion = "";
        try
        {
            suggestion = FixedMarkerBarcode.NormalizeMarker(definition.EcuModelCode);
        }
        catch (InvalidDataException)
        {
            // An engineering project name is not a barcode rule. Let the
            // operator enter the actual stable marker on this one occasion.
        }

        var dialog = new ResourceNameDialog(
            "设置扫码识别标记", suggestion) { Owner = owner };
        if (dialog.ShowDialog() != true) return false;
        await registry.BindAsync(dialog.ResourceName, project);
        return true;
    }
}
