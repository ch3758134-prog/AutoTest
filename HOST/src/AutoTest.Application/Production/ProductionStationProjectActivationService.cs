using System.IO;
using AutoTest.Desktop.Hardware;
using AutoTest.Desktop.Projects;
using AutoTest.Desktop.Shell;
using AutoTest.Projects.Project;

namespace AutoTest.Application.Production;

/// <summary>
/// Restores the selected production model and its pinned TEST plan without
/// depending on WPF. The executable host must serialize this operation with
/// its USB connect/retry gate and reject switching during physical execution.
/// </summary>
public sealed class ProductionStationProjectActivationService
{
    private readonly HardwareConnectionService _hardware;
    private readonly AutomaticTestPlanService _plans;
    private readonly StationEcuProjectRegistry _projects;

    public ProductionStationProjectActivationService(HardwareConnectionService hardware,
        AutomaticTestPlanService plans, StationEcuProjectRegistry projects)
    {
        _hardware = hardware ?? throw new ArgumentNullException(nameof(hardware));
        _plans = plans ?? throw new ArgumentNullException(nameof(plans));
        _projects = projects ?? throw new ArgumentNullException(nameof(projects));
    }

    public async Task<StationEcuProject> ActivateAsync(
        StationEcuProject selected, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(selected);
        var exact = await StationEcuProjectRegistry.OpenProjectAsync(selected.ManifestPath);
        if (exact.ProjectId != selected.ProjectId)
            throw new InvalidDataException("路径对应的 ECU 工程已经改变，请重新定位工程。");
        var (definition, manifestHash) =
            await ProjectRepository.OpenWithFingerprintAsync(exact.ManifestPath, ct);
        var context = new OpenProjectContext(definition, exact.ManifestPath, manifestHash);
        // Resolve and validate the new TEST plan before changing the
        // connected controller's bitrate. An invalid project must not
        // disturb the CAN configuration of the currently selected ECU.
        var prior = _plans.Current?.Project;
        try
        {
            // A rescan of the same frozen revision keeps the rendered TEST
            // order; the physical preparation independently rechecks resource
            // bytes before START.
            var sameProject = _plans.Current is { ResourceReady: true } current &&
                current.Project.Definition.Id.Value == exact.ProjectId &&
                string.Equals(current.Project.ManifestPath, exact.ManifestPath,
                    StringComparison.OrdinalIgnoreCase) &&
                string.Equals(current.Project.ManifestSha256, context.ManifestSha256,
                    StringComparison.OrdinalIgnoreCase);
            if (!sameProject)
            {
                await _plans.RestoreAsync(context, ct);
                if (_plans.Current is not { ResourceReady: true } restored ||
                    restored.Project.Definition.Id.Value != selected.ProjectId)
                    throw new InvalidDataException("工程 TEST 资源未就绪：" + _plans.Issue);
            }
            await StationCanConnectionService.ApplyProjectRateIfConnectedAsync(
                _hardware, context.RootDirectory);
            await _projects.SelectAsync(exact);
            return exact;
        }
        catch
        {
            // A rejected model switch cannot keep the other model's TEST
            // program visually installed as this ECU's selected plan.
            if (prior is not null) await _plans.RestoreAsync(prior, ct);
            else _plans.ClearForProductionScan();
            throw;
        }
    }
}
