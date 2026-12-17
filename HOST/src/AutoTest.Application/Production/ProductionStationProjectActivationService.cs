using System.IO;
using AutoTest.Desktop.Hardware;
using AutoTest.Desktop.Projects;
using AutoTest.Desktop.Shell;
using AutoTest.Projects.Project;
using AutoTest.Specialists.Flash;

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
        var (exact, context) = await
            StationEcuProjectRegistry.OpenProjectContextAsync(selected.ManifestPath, ct);
        if (exact.ProjectId != selected.ProjectId)
            throw new InvalidDataException("路径对应的 ECU 工程已经改变，请重新定位工程。");
        // A barcode-matched model must never alter a connected MCU's CAN
        // rate through another ECU model's FLASH profile. Reject before
        // changing the TEST selection or making any USB configuration call.
        var flash = await NativeFlashProfileStore.LoadAsync(context.RootDirectory, ct);
        flash?.Profile.RequireProjectModel(context.Definition.EcuModelCode);
        // Resolve and validate the new TEST plan before changing the
        // connected controller's bitrate. An invalid project must not
        // disturb the CAN configuration of the currently selected ECU.
        var prior = _plans.Current?.Project;
        var originalRate = _hardware.RequestedEcuCanBitrateKbps;
        var originalRateConfirmed = _hardware.IsEcuCanBitrateApplied;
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
            await _projects.SelectAsync(exact, ct);
            return exact;
        }
        catch (Exception activationError) when (activationError is not
            OutOfMemoryException and not AccessViolationException)
        {
            // A rejected model switch must restore the controller's requested
            // CAN rate as well as its TEST plan. Restoring only the visual TEST
            // tree could leave the old ECU selected at the new model's bitrate.
            // Recovery is deliberately not cancelled by the failed scan.
            try
            {
                if (_hardware.RequestedEcuCanBitrateKbps != originalRate)
                    _hardware.SelectRequestedEcuCanBitrate(originalRate);
                if (originalRateConfirmed && _hardware.IsConnected &&
                    !_hardware.IsEcuCanBitrateApplied)
                    await _hardware.ApplyRequestedEcuCanBitrateAsync();

                if (prior is null)
                    _plans.ClearForProductionScan();
                else
                {
                    await _plans.RestoreAsync(prior, CancellationToken.None);
                    if (_plans.Current is not { ResourceReady: true } recovered ||
                        recovered.Project.Definition.Id != prior.Definition.Id ||
                        !string.Equals(recovered.Project.ManifestSha256,
                            prior.ManifestSha256, StringComparison.OrdinalIgnoreCase))
                        throw new InvalidDataException(
                            "原工程 TEST 无法恢复：" + _plans.Issue);
                }
            }
            catch (Exception recoveryError) when (recoveryError is not
                OutOfMemoryException and not AccessViolationException)
            {
                // Never leave a runnable TEST plan paired with an uncertain
                // controller rate. The next DUT must reselect and rescan.
                _plans.ClearForProductionScan();
                throw new InvalidOperationException(
                    "工程切换失败且工位状态无法恢复，请重新选择工程并核对主控 ECU CAN 配置。",
                    new AggregateException(activationError, recoveryError));
            }
            throw;
        }
    }
}
