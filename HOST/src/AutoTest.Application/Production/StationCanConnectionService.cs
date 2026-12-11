using System.IO;
using AutoTest.Specialists.Flash;

using AutoTest.Application.Production;
namespace AutoTest.Desktop.Hardware;

/// <summary>
/// One physical USB/ECU CAN connection policy shared by engineering and
/// production. Process ownership, tool leases and retry scheduling belong
/// to the application hosts; the device connection sequence lives here.
/// No simulated controller state and no production verdicts.
/// </summary>
public static class StationCanConnectionService
{
    /// <summary>
    /// Apply the selected ECU project's real CAN rate only while the controller
    /// is connected and its host has serialized hardware ownership.
    /// </summary>
    public static async Task ApplyProjectRateIfConnectedAsync(
        HardwareConnectionService hardware, string projectRoot)
    {
        ArgumentNullException.ThrowIfNull(hardware);
        ArgumentException.ThrowIfNullOrWhiteSpace(projectRoot);

        var publication = await NativeFlashProfileStore.LoadAsync(projectRoot);
        if (publication is null || !hardware.IsConnected) return;

        var targetKbps = publication.Profile.EcuCanKbps;
        hardware.SelectRequestedEcuCanBitrate(targetKbps);
        if (hardware.IsEcuCanBitrateApplied) return;

        var actualKbps = await hardware.ApplyRequestedEcuCanBitrateAsync();
        if (actualKbps != targetKbps)
            throw new IOException("ECU CAN 波特率与工程配置不一致。");
    }

    /// <summary>
    /// The only automatic USB connect/ECU CAN configuration sequence.
    /// Caller must hold its single-process station ownership gate. A malformed
    /// project profile is an error, not permission to use an arbitrary rate.
    /// </summary>
    public static async Task EnsureConnectedAsync(
        HardwareConnectionService hardware, string? projectRoot)
    {
        ArgumentNullException.ThrowIfNull(hardware);

        if (hardware.HasSession && !hardware.IsConnected)
            await hardware.DisconnectAsync();

        int? targetKbps = null;
        if (!string.IsNullOrWhiteSpace(projectRoot))
        {
            var publication = await NativeFlashProfileStore.LoadAsync(projectRoot);
            if (publication is not null)
            {
                targetKbps = publication.Profile.EcuCanKbps;
                hardware.SelectRequestedEcuCanBitrate(targetKbps.Value);
            }
        }

        if (!hardware.IsConnected)
            await hardware.ConnectAsync();

        if (!hardware.IsEcuCanBitrateApplied)
        {
            var actualKbps = await hardware.ApplyRequestedEcuCanBitrateAsync();
            if (targetKbps is { } target && actualKbps != target)
                throw new IOException("ECU CAN 波特率与工程配置不一致。");
        }
    }
}
