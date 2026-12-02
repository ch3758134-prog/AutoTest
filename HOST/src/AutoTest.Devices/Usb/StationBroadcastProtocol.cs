using System.Buffers.Binary;
using System.Collections.Immutable;
using AutoTest.Contracts;

namespace AutoTest.Devices.Usb;

/// <summary>
/// Main_Control ECU CAN autonomous schedule: 0x50 SET, 0x51 START, 0x52 STOP,
/// 0x53 STATUS and R1 0x54 READ_TABLE. All payloads use the real MCU layout.
/// A USB ACK is only a controller acceptance, not CAN-bus transmission proof.
/// </summary>
public static class StationBroadcastProtocol
{
    public const byte SetTable = 0x50, Start = 0x51, Stop = 0x52;
    public const byte Status = 0x53, ReadTable = 0x54, ReadCounters = 0x55;
    /// <summary>EAL_CAN_Send return values, not confirmed bus arbitration.</summary>
    public readonly record struct Counter(uint Accepted, uint Busy, uint Error);
    public const int MaxFrames = 8, EntryLength = 16;

    public readonly record struct Entry(bool Extended, uint Id, ushort PeriodMs,
        ImmutableArray<byte> Data)
    {
        public static Entry FromFrame(CanFrame frame, int periodMs)
        {
            if (frame.Role != BusRole.DutCan ||
                periodMs is < 20 or > 60000)
                throw new ArgumentException("ECU CAN 主控周期必须为 20～60000ms。");
            return new Entry(frame.ExtendedId, frame.Id, (ushort)periodMs, frame.Data);
        }
        public void Validate()
        {
            if (Id > (Extended ? 0x1FFFFFFFu : 0x7FFu) ||
                PeriodMs is < 5 or > 60000 || Data.IsDefault ||
                Data.Length > 8)
                throw new InvalidDataException("主控周期 CAN 参数与帧格式不匹配。");
        }
        public CanFrame ToCanFrame() =>
            CanFrame.Create(BusRole.DutCan, Extended, Id, Data.AsSpan());
    }

    public static byte[] Encode(IReadOnlyList<Entry> entries)
    {
        if (entries.Count > MaxFrames)
            throw new InvalidOperationException("主控板最多可同时周期发送 8 个 CAN ID。");
        var result = new byte[1 + entries.Count * EntryLength];
        result[0] = (byte)entries.Count;
        var names = new HashSet<(bool, uint)>();
        for (var i = 0; i < entries.Count; i++)
        {
            var entry = entries[i];
            entry.Validate();
            if (!names.Add((entry.Extended, entry.Id)))
                throw new InvalidDataException("主控周期帧表存在重复 CAN ID。");
            var dest = result.AsSpan(1 + i * EntryLength, EntryLength);
            dest[0] = entry.Extended ? (byte)1 : (byte)0;
            BinaryPrimitives.WriteUInt32LittleEndian(dest.Slice(1, 4), entry.Id);
            BinaryPrimitives.WriteUInt16LittleEndian(dest.Slice(5, 2), entry.PeriodMs);
            dest[7] = (byte)entry.Data.Length;
            entry.Data.AsSpan().CopyTo(dest.Slice(8));
        }
        return result;
    }

    public static IReadOnlyList<Entry> Decode(ReadOnlySpan<byte> payload)
    {
        if (payload.IsEmpty || payload[0] > MaxFrames ||
            payload.Length != 1 + payload[0] * EntryLength)
            throw new InvalidDataException("MCU 周期帧表回读长度错误。");
        var result = new Entry[payload[0]];
        for (var i = 0; i < result.Length; i++)
        {
            var source = payload.Slice(1 + i * EntryLength, EntryLength);
            if (source[0] > 1 || source[7] > 8)
                throw new InvalidDataException("MCU 周期帧表格式错误。");
            result[i] = new Entry(source[0] == 1,
                BinaryPrimitives.ReadUInt32LittleEndian(source.Slice(1, 4)),
                BinaryPrimitives.ReadUInt16LittleEndian(source.Slice(5, 2)),
                ImmutableArray.CreateRange(source.Slice(8, source[7]).ToArray()));
            result[i].Validate();
        }
        _ = Encode(result); // reject duplicate IDs and malformed firmware state
        return result;
    }

    public static (bool Running, int Count) ParseStatus(ReadOnlySpan<byte> payload)
    {
        if (payload.Length != 2 || payload[0] > 1 || payload[1] > MaxFrames ||
            payload[0] == 1 && payload[1] == 0)
            throw new InvalidDataException("主控周期运行状态无效。");
        return (payload[0] == 1, payload[1]);
    }

    public static IReadOnlyList<Counter> ParseCounters(ReadOnlySpan<byte> payload)
    {
        if (payload.IsEmpty || payload[0] > MaxFrames ||
            payload.Length != 1 + payload[0] * 12)
            throw new InvalidDataException("MCU 0x55 周期发送计数帧格式错误。");
        var counts = new Counter[payload[0]];
        for (var i = 0; i < counts.Length; i++)
        {
            var bytes = payload.Slice(1 + i * 12, 12);
            counts[i] = new Counter(
                BinaryPrimitives.ReadUInt32LittleEndian(bytes.Slice(0, 4)),
                BinaryPrimitives.ReadUInt32LittleEndian(bytes.Slice(4, 4)),
                BinaryPrimitives.ReadUInt32LittleEndian(bytes.Slice(8, 4)));
        }
        return counts;
    }

    public static bool SameTable(IReadOnlyList<Entry> expected, IReadOnlyList<Entry> actual)
    {
        if (expected.Count != actual.Count) return false;
        var keys = actual.ToDictionary(x => (x.Extended, x.Id));
        return expected.All(entry =>
            keys.TryGetValue((entry.Extended, entry.Id), out var value) &&
            entry.PeriodMs == value.PeriodMs &&
            entry.Data.AsSpan().SequenceEqual(value.Data.AsSpan()));
    }
}
