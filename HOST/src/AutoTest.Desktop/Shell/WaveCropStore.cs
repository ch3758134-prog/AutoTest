using System.IO;
using AutoTest.Projects.Project;
using System.Text.Json;
using System.Runtime.CompilerServices;
using AutoTest.Specialists.Wave;

[assembly: InternalsVisibleTo("AutoTest.Desktop.Tests")]

namespace AutoTest.Desktop.Shell;

/// <summary>
/// A sidecar for one immutable group of physical wave evidence. The full
/// capture stays in evidence/*.wave.json; adjusting cursors never rewrites it.
/// </summary>
internal sealed record WaveCropRecord(
    int Schema, Guid SessionId, Guid[] EvidenceIds,
    double? StartSeconds, double? EndSeconds,
    bool AutomaticallyLocated, bool ManuallyAdjusted, bool CaptureComplete,
    string Note, WaveActionMarker[] Actions,
    DateTimeOffset SavedUtc)
{
    public bool HasSelection => StartSeconds is { } start &&
        EndSeconds is { } end && double.IsFinite(start) &&
        double.IsFinite(end) && end > start;
}

internal static class WaveCropStore
{
    private static string PathFor(string waveRoot, Guid sessionId) =>
        Path.Combine(waveRoot, "cuts", sessionId.ToString("N") + ".json");

    private static void Validate(WaveCropRecord record)
    {
        if (record.Schema != 1 || record.SessionId == Guid.Empty ||
            record.EvidenceIds is not { Length: >= 1 and <= 12 } ||
            record.EvidenceIds.Any(id => id == Guid.Empty) ||
            record.Actions is null || record.Actions.Length > 100 ||
            record.Actions.Any(a => a is null || !double.IsFinite(a.StartSeconds) ||
                !double.IsFinite(a.EndSeconds) ||
                a.EndSeconds < a.StartSeconds || string.IsNullOrWhiteSpace(a.Label) ||
                a.Label.Length > 160) ||
            record.Note is null || record.Note.Length > 1024 ||
            // Origin UTC may be recorded slightly later than the first ECU
            // sample. Negative relative timestamps are legitimate.
            // CaptureComplete / automatic confidence are diagnostic metadata,
            // never a condition for selecting genuine measured samples.
            record.StartSeconds.HasValue != record.EndSeconds.HasValue ||
            record.StartSeconds is { } start && !double.IsFinite(start) ||
            record.EndSeconds is { } end && !double.IsFinite(end) ||
            record.StartSeconds is { } beginSeconds &&
            record.EndSeconds is { } finishSeconds &&
            finishSeconds <= beginSeconds)
            throw new InvalidDataException("无效的波形截取记录，原始采样证据保持不变。");
    }

    public static WaveCropRecord? Read(string root, Guid sessionId, Guid[] evidenceIds)
    {
        var file = PathFor(root, sessionId);
        if (!File.Exists(file)) return null;
        if (new FileInfo(file).Length is <= 0 or > 65536)
            throw new InvalidDataException("波形截取记录大小异常。");
        var document = JsonSerializer.Deserialize<WaveCropRecord>(ProjectPathPolicy.ReadBounded(file, 65536))
            ?? throw new InvalidDataException("波形截取记录为空。");
        Validate(document);
        if (document.SessionId != sessionId ||
            !document.EvidenceIds.SequenceEqual(evidenceIds))
            throw new InvalidDataException("截取记录与当前波形证据不匹配。");
        return document;
    }

    public static void Save(string root, WaveCropRecord record)
    {
        Validate(record);
        // Read accepts at most 64 KiB. Check the EXACT serialized length
        // before replacing the previous A/B selection: escaping control
        // characters can expand otherwise valid action labels severalfold.
        // Never successfully save metadata the same editor cannot reopen.
        var bytes = JsonSerializer.SerializeToUtf8Bytes(record);
        if (bytes.Length is < 1 or > 65536)
            throw new InvalidDataException(
                "波形截取记录超出允许的大小，原有 A/B 位置保持不变。");
        var file = PathFor(root, record.SessionId);
        Directory.CreateDirectory(Path.GetDirectoryName(file)!);
        var temp = file + "." + Guid.NewGuid().ToString("N") + ".tmp";
        try
        {
            using (var stream = new FileStream(temp, FileMode.CreateNew,
                FileAccess.Write, FileShare.None, 16384, FileOptions.WriteThrough))
            {
                stream.Write(bytes);
                stream.Flush(flushToDisk: true);
            }
            File.Move(temp, file, overwrite: true);
        }
        finally { if (File.Exists(temp)) File.Delete(temp); }
    }
}
