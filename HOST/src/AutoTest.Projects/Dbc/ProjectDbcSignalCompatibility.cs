using System.IO;
using AutoTest.Contracts;
using AutoTest.Core;
using AutoTest.Projects.Dbc;
using AutoTest.Projects.Project;
using AutoTest.Projects.Resources;

namespace AutoTest.Desktop.Projects;

/// <summary>
/// The sole current-DBC versus recorded-wave compatibility rule.
/// A wave standard keeps its original DBC SHA and original sample evidence.
/// Reuse after DBC modification is allowed only when an immutable archived
/// source verifies the same CAN frame layout, signal decoding and physical unit.
/// </summary>
public static class ProjectDbcSignalCompatibility
{
    public sealed record VerifiedSource(AssetEntry CurrentAsset,
        DbcMessage CurrentMessage, bool VerifiedHistoricalDbc);

    public static bool SamePhysicalSignal(SignalRef left, SignalRef right) =>
        left.Role == right.Role && left.FrameId == right.FrameId &&
        string.Equals(left.SignalName, right.SignalName, StringComparison.Ordinal) &&
        string.Equals(left.Unit, right.Unit, StringComparison.Ordinal);

    public static bool SameDecoderDefinition(DbcMessage priorMessage,
        DbcSignal prior, DbcMessage currentMessage, DbcSignal current) =>
        priorMessage.ArbitrationId == currentMessage.ArbitrationId &&
        priorMessage.IsExtended == currentMessage.IsExtended &&
        priorMessage.Dlc == currentMessage.Dlc &&
        string.Equals(prior.Name, current.Name, StringComparison.Ordinal) &&
        prior.StartBit == current.StartBit &&
        prior.BitLength == current.BitLength &&
        prior.Intel == current.Intel &&
        prior.Signed == current.Signed &&
        prior.Factor == current.Factor &&
        prior.Offset == current.Offset &&
        string.Equals(prior.Unit, current.Unit, StringComparison.Ordinal) &&
        string.Equals(prior.Multiplexer, current.Multiplexer, StringComparison.Ordinal);

    private static (DbcMessage Message, DbcSignal Signal) Resolve(
        DbcDatabase dbc, SignalRef source)
    {
        var frames = dbc.Messages.Where(x =>
            x.ArbitrationId == source.FrameId).Take(2).ToArray();
        if (frames.Length != 1)
            throw new InvalidDataException("波形使用的 CAN ID 不存在或存在歧义：0x" +
                source.FrameId.ToString("X"));
        var message = frames[0];
        var signal = message.Signals.SingleOrDefault(x =>
            string.Equals(x.Name, source.SignalName, StringComparison.Ordinal))
            ?? throw new InvalidDataException("当前 DBC 缺少标准波形信号：" +
                source.SignalName);
        if (!string.Equals(signal.Unit, source.Unit, StringComparison.Ordinal) ||
            signal.Multiplexer is not null)
            throw new InvalidDataException("标准波形的信号单位或复用定义已改变：" +
                source.SignalName);
        return (message, signal);
    }

    public static async Task<VerifiedSource> VerifyAsync(OpenProjectContext project,
        SignalRef recordedSignal, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(project);
        ArgumentNullException.ThrowIfNull(recordedSignal);
        var currentAsset = ProjectDbcDefinition.CurrentAsset(project);
        if (recordedSignal.Role != BusRole.DutCan ||
            recordedSignal.DbcAsset.Id != currentAsset.Id)
            throw new InvalidDataException("标准波形不属于当前 ECU 工程 DBC。");

        var currentBytes = await AutomaticTestResourceContract.ReadPinnedAsync(
            project, currentAsset, ct);
        var currentDbc = DbcSource.Load(currentBytes).Parse(currentAsset.Name);
        var (currentMessage, currentSignal) = Resolve(currentDbc, recordedSignal);
        var oldRef = recordedSignal.DbcAsset;
        var currentRevision = oldRef.Revision.Value == currentAsset.Revision &&
            string.Equals(oldRef.Fingerprint.Sha256, currentAsset.Sha256,
                StringComparison.OrdinalIgnoreCase);
        if (!currentRevision)
        {
            // Do not silently assume that an old DBC changed only its aliases.
            // Without its original SHA-verified bytes compatibility is unknown.
            var historicalBytes = await ProjectResourceRevisionArchive.TryReadAsync(
                project.RootDirectory, oldRef.Id, oldRef.Revision.Value,
                oldRef.Fingerprint.Sha256, ct);
            if (historicalBytes is null)
                throw new InvalidDataException("标准波形的历史 DBC 原始定义不可用；" +
                    "无法确认新旧信号的解码意义一致，请先核对 DBC 与标准。");
            var originalDbc = DbcSource.Load(historicalBytes).Parse("采集时 DBC");
            var (originalMessage, originalSignal) = Resolve(originalDbc, recordedSignal);
            if (!SameDecoderDefinition(originalMessage, originalSignal,
                    currentMessage, currentSignal))
                throw new InvalidDataException("标准波形使用的 CAN 位定义、帧类型、" +
                    "DLC、缩放系数或单位已经改变，不能直接用旧标准判定：" +
                    recordedSignal.SignalName);
        }
        return new VerifiedSource(currentAsset, currentMessage, !currentRevision);
    }
}
