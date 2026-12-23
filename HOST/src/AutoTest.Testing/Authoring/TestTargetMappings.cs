using System.Collections.Immutable;
using AutoTest.Contracts;
using AutoTest.Core;

namespace AutoTest.Testing.Authoring;

/// <summary>Operations saved by TEST; DBC signals use the project definition.</summary>
public enum TestTargetKind { Signal, Button, CanMessage, Ignition, WaveProfile, RawCan, RawKey, UdsPreset }

/// <summary>
/// A mapping belongs to the TEST document and can be rebound without rewriting
/// its step tree. It does not authorize any physical write.
/// Signal and CAN IDs are wire arbitration IDs; DBC extendedness is explicit.
/// </summary>
public sealed record TestTargetMapping(
    string Name, TestTargetKind Kind, AssetId Asset,
    int AssetRevision, string AssetSha256,
    BusRole Role = BusRole.DutCan, uint CanId = 0, bool Extended = false,
    string SignalName = "", string Unit = "",
    Guid ControllerId = default, Guid StateId = default, string? OperationName = null)
{
    /// <summary>
    /// Discard file-generation metadata when recording a TEST DBC choice.
    /// This does not apply to acquired wave standards or controller profiles.
    /// </summary>
    public TestTargetMapping ForCurrentProjectDbc() =>
        Kind is TestTargetKind.Signal or TestTargetKind.CanMessage
            ? this with { Asset = default, AssetRevision = 0,
                AssetSha256 = "", Unit = "" }
            : this;

    /// <summary>
    /// TEST steps store a physical signal selection, not a second DBC file revision.
    /// The run's decoder is bound to the verified current project DBC before
    /// execution. Compare only the physical signal and the decoder's own unit.
    /// Exact asset/revision/SHA checks remain in the DBC binding and evidence
    /// layers, where the true source bytes are available.
    /// </summary>
    public bool MatchesCurrentDbcObservation(SignalObservation observation)
    {
        ArgumentNullException.ThrowIfNull(observation);
        var source = observation.Signal;
        return Kind == TestTargetKind.Signal &&
            source.Role == Role && source.FrameId == CanId &&
            string.Equals(source.SignalName, SignalName, StringComparison.Ordinal) &&
            string.Equals(observation.Unit, source.Unit, StringComparison.Ordinal) &&
            (string.IsNullOrEmpty(Unit) ||
             string.Equals(Unit, source.Unit, StringComparison.Ordinal));
    }

    public TestTargetMapping Validate()
    {
        if (string.IsNullOrWhiteSpace(Name) || Name.Length > 128 ||
            !Enum.IsDefined(Kind) || !Enum.IsDefined(Role))
            throw new ArgumentException("Invalid target mapping identity.");
        if (Kind == TestTargetKind.Ignition) return this;
        if (Kind == TestTargetKind.RawCan)
        {
            if (Role != BusRole.DutCan || CanId > (Extended ? 0x1FFFFFFFu : 0x7FFu) ||
                Asset.Value != Guid.Empty)
                throw new ArgumentException("Raw ECU CAN target requires a valid frame ID without a DBC asset.");
            return this;
        }
        if (Kind == TestTargetKind.RawKey)
        {
            if (Role != BusRole.KeypadCan || Asset.Value != Guid.Empty)
                throw new ArgumentException("Raw KEY CAN action requires the keypad role without an ECU profile asset.");
            return this;
        }
        if (Kind is TestTargetKind.Signal or TestTargetKind.CanMessage)
        {
            // Signal use is a semantic reference into the current project DBC.
            // Neither its content fingerprint nor unit is owned by a TEST step.
            if (Role != BusRole.DutCan ||
                CanId > (Extended ? 0x1FFFFFFFu : 0x7FFu))
                throw new ArgumentException("DBC target requires valid ECU CAN ID and frame format.");
            if (Kind == TestTargetKind.Signal && string.IsNullOrWhiteSpace(SignalName))
                throw new ArgumentException("DBC target requires a signal name.");
            return this;
        }
        if (Asset.Value == Guid.Empty || AssetRevision < 1 || AssetSha256 is not { Length: 64 } ||
            !AssetSha256.All(Uri.IsHexDigit))
            throw new ArgumentException("Non-DBC resource must name a saved project asset.");
        if (Kind == TestTargetKind.UdsPreset &&
            (string.IsNullOrWhiteSpace(OperationName) || OperationName.Length > 128))
            throw new ArgumentException("UDS preset requires an exact saved service name.");
        if (Kind == TestTargetKind.Button &&
            (ControllerId == Guid.Empty || StateId == Guid.Empty))
            throw new ArgumentException("Mapped button must name a configured controller and state.");
        return this;
    }
}

public static class TestTargetMappings
{
    public static ImmutableArray<string> Validate(ImmutableArray<TestTargetMapping> mappings)
    {
        var errors = ImmutableArray.CreateBuilder<string>();
        if (mappings.IsDefault) { errors.Add("Mapping list missing"); return errors.ToImmutable(); }
        var names = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var m in mappings)
        {
            if (m is null) { errors.Add("Null mapping"); continue; }
            if (!names.Add(m.Name)) errors.Add("Duplicate mapping " + m.Name);
            try { m.Validate(); }
            catch (ArgumentException ex) { errors.Add(m.Name + ": " + ex.Message); }
        }
        return errors.ToImmutable();
    }
}
