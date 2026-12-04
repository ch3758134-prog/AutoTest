using System.IO;

namespace AutoTest.Desktop.Projects;

/// <summary>
/// The ONLY standard station-owned fixture plan. TEST/FLASH do not infer
/// clamp actions from a barcode, MCU GPIO readback or legacy station scripts.
/// No command is dispatched by this pure authoring/verification model.
/// </summary>
public sealed record StationClampAction(byte Clamp, bool Press);

public sealed class StationFixtureExecutionPlan
{
    public IReadOnlyList<StationClampAction> Press { get; }
    public IReadOnlyList<StationClampAction> Release { get; }
    public byte AllowedOutputMask { get; }
    public int MovementTimeoutMs { get; }
    public int SettleDelayMs { get; }
    private readonly bool _clamp1PressHigh;

    /// <summary>The requested USB GPIO level for a logical press/release action.
    /// Does NOT prove any mechanical movement or physical position.</summary>
    public bool OutputLevelHigh(StationClampAction action) =>
        action.Clamp == 1
            ? action.Press == _clamp1PressHigh
            : throw new ArgumentOutOfRangeException(nameof(action),
                "当前生产工位仅使用夹具 1。");

    private StationFixtureExecutionPlan(
        IReadOnlyList<StationClampAction> press,
        IReadOnlyList<StationClampAction> release,
        byte mask, int timeoutMs, int settleMs,
        bool clamp1PressHigh)
    {
        Press = press; Release = release;
        AllowedOutputMask = mask; MovementTimeoutMs = timeoutMs;
        SettleDelayMs = settleMs;
        _clamp1PressHigh = clamp1PressHigh;
    }

    /// <summary>
    /// The current production station uses ONLY physical clamp output 1
    /// (PTB1 / J1-B5). No second fixture or output selection exists.
    /// Main controller 0x18: logical 1=press, 0=release; the real external
    /// pneumatic action still requires physical observation.
    /// </summary>
    public static StationFixtureExecutionPlan From(ProductionFixtureConfiguration fixture)
    {
        ArgumentNullException.ThrowIfNull(fixture);
        fixture.Validate();
        return new(
            new[] { new StationClampAction(1, true) },
            new[] { new StationClampAction(1, false) },
            0x01, fixture.MovementTimeoutMs, fixture.SettleDelayMs,
            clamp1PressHigh: true);
    }
}
