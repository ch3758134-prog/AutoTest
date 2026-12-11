using System.IO;
using System.Text.Json;
using AutoTest.Contracts;
using AutoTest.Core;
using AutoTest.Projects.Dbc;
using AutoTest.Specialists.Wave;

namespace AutoTest.Desktop.Projects;

/// <summary>
/// Transfer a real reference waveform with the exact physical signal decoder
/// that produced its engineering values. No historical DBC file, test-run log
/// or SHA revision archive is needed in the reusable library.
/// </summary>
public sealed record PortableWaveDecoder(uint FrameId, bool Extended, int Dlc,
    string SignalName, int StartBit, int BitLength, bool Intel, bool Signed,
    double Factor, double Offset, string Unit, string? Multiplexer)
{
    public static PortableWaveDecoder From(DbcMessage message, DbcSignal signal) =>
        new(message.ArbitrationId, message.IsExtended, message.Dlc, signal.Name,
            signal.StartBit, signal.BitLength, signal.Intel, signal.Signed,
            signal.Factor, signal.Offset, signal.Unit, signal.Multiplexer);

    public bool Matches(DbcMessage message, DbcSignal signal) =>
        message.ArbitrationId == FrameId && message.IsExtended == Extended &&
        message.Dlc == Dlc && signal.Name == SignalName &&
        signal.StartBit == StartBit && signal.BitLength == BitLength &&
        signal.Intel == Intel && signal.Signed == Signed &&
        signal.Factor == Factor && signal.Offset == Offset &&
        signal.Unit == Unit && signal.Multiplexer == Multiplexer;
}

public sealed record PortableWaveChannel(PortableWaveDecoder Decoder, byte[] ReferenceData);
public sealed record PortableWaveStandard(int Schema, string Name,
    IReadOnlyList<PortableWaveChannel> Channels);

public static class PortableWaveStandardLibrary
{
    private const int Schema = 1;
    private const int MaxBytes = 64 * 1024 * 1024;
    private static readonly JsonSerializerOptions Json = new()
    {
        WriteIndented = false,
        PropertyNameCaseInsensitive = false
    };

    public static PortableWaveStandard Read(ReadOnlySpan<byte> bytes)
    {
        if (bytes.Length is < 1 or > MaxBytes)
            throw new InvalidDataException("标准波形文件为空或过大。");
        var portable = JsonSerializer.Deserialize<PortableWaveStandard>(bytes, Json)
            ?? throw new InvalidDataException("标准波形文件没有内容。");
        if (portable.Schema != Schema ||
            string.IsNullOrWhiteSpace(portable.Name) ||
            portable.Name.Length > 80 ||
            portable.Channels is null or { Count: < 1 or > 32 } ||
            portable.Channels.Any(channel => channel is null ||
                channel.Decoder is null || channel.ReferenceData is null ||
                channel.ReferenceData.Length == 0))
            throw new InvalidDataException("标准波形的资源结构无效。");
        foreach (var item in portable.Channels)
        {
            var saved = WaveEvidenceCodec.ReadReference(item.ReferenceData);
            if (saved.Series.Signal.Role != BusRole.DutCan ||
                saved.Series.Signal.FrameId != item.Decoder.FrameId ||
                saved.Series.Signal.SignalName != item.Decoder.SignalName ||
                saved.Series.Signal.Unit != item.Decoder.Unit)
                throw new InvalidDataException("标准波形的真实采集信号与导出定义不一致。");
        }
        return portable;
    }

    public static async Task<byte[]> ExportAsync(OpenProjectContext project,
        WaveStandardGroup standard, CancellationToken ct = default)
    {
        var active = ProjectDbcDefinition.CurrentAsset(project);
        var decoded = DbcSource.Load(await AutomaticTestResourceContract.ReadPinnedAsync(
            project, active, ct)).Parse(active.Name);
        var catalog = new WaveReferenceCatalog(ProjectWavePaths.References(
            project.RootDirectory));
        var channels = new List<PortableWaveChannel>();
        foreach (var entry in standard.Channels)
        {
            ct.ThrowIfCancellationRequested();
            var recorded = catalog.Load(entry.Reference).Series;
            _ = await ProjectDbcSignalCompatibility.VerifyAsync(
                project, recorded.Signal, ct);
            var message = decoded.Messages.SingleOrDefault(m =>
                m.ArbitrationId == recorded.Signal.FrameId &&
                m.Signals.Any(s => s.Name == recorded.Signal.SignalName &&
                    s.Unit == recorded.Signal.Unit));
            if (message is null)
                throw new InvalidDataException("标准波形的 CAN 报文在当前 DBC 中不存在。");
            var signal = message.Signals.SingleOrDefault(s =>
                s.Name == recorded.Signal.SignalName && s.Unit == recorded.Signal.Unit)
                ?? throw new InvalidDataException("标准波形信号在当前 DBC 中不存在。");
            channels.Add(new(PortableWaveDecoder.From(message, signal),
                WaveEvidenceCodec.WriteReference(entry.Reference.Asset.Id,
                    entry.Reference.Asset.Revision, standard.Name, recorded)));
        }
        return JsonSerializer.SerializeToUtf8Bytes(
            new PortableWaveStandard(Schema, standard.Name, channels), Json);
    }

    public static async Task<WaveStandardGroup> ImportAsync(
        OpenProjectContext project, ReadOnlyMemory<byte> data, CancellationToken ct = default)
    {
        var portable = Read(data.Span);
        var active = ProjectDbcDefinition.CurrentAsset(project);
        var dbc = DbcSource.Load(await AutomaticTestResourceContract.ReadPinnedAsync(
            project, active, ct)).Parse(active.Name);
        var channels = new List<WaveSeries>();
        foreach (var entry in portable.Channels)
        {
            ct.ThrowIfCancellationRequested();
            var saved = WaveEvidenceCodec.ReadReference(entry.ReferenceData);
            var message = dbc.Messages.SingleOrDefault(m =>
                m.ArbitrationId == entry.Decoder.FrameId &&
                m.IsExtended == entry.Decoder.Extended)
                ?? throw new InvalidDataException("当前 DBC 不包含标准波形使用的 CAN ID：" +
                    entry.Decoder.FrameId.ToString("X"));
            var signal = message.Signals.SingleOrDefault(s =>
                s.Name == entry.Decoder.SignalName)
                ?? throw new InvalidDataException("当前 DBC 缺少信号：" +
                    entry.Decoder.SignalName);
            if (!entry.Decoder.Matches(message, signal))
                throw new InvalidDataException("标准波形的位定义、大小端、系数或单位与当前 DBC 不同：" +
                    entry.Decoder.SignalName);
            var rebinding = new SignalRef(active.ToReference(),
                saved.Series.Signal.Role, saved.Series.Signal.FrameId,
                saved.Series.Signal.SignalName, saved.Series.Signal.Unit);
            channels.Add(saved.Series with { Signal = rebinding });
        }

        var catalog = new WaveReferenceCatalog(ProjectWavePaths.References(
            project.RootDirectory));
        var used = catalog.ListStandards().Select(x => x.Name)
            .ToHashSet(StringComparer.OrdinalIgnoreCase);
        var name = portable.Name;
        for (var suffix = 2; used.Contains(name); suffix++)
        {
            name = portable.Name + " (" + suffix + ")";
            if (name.Length > 80)
                throw new InvalidDataException("标准波形名称过长，请在资源库中先重命名。");
        }
        return catalog.SaveStandard(name, channels);
    }
}
