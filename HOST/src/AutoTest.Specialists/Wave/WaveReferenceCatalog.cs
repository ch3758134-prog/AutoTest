using System.Text.Json;
using AutoTest.Contracts;
using AutoTest.Core;

namespace AutoTest.Specialists.Wave;

public sealed record WaveReferenceEntry(ReferenceRef Reference, SignalRef Signal,
    string Name, DateTimeOffset CreatedUtc)
{
    /// <summary>Explicit same-session group identity. Null is a historical
    /// single-channel reference and must never be grouped by matching name.</summary>
    public Guid? StandardId { get; init; }
    public DateTimeOffset? SourceCapturedUtc { get; init; }
    public string SourceLabel => Signal.SignalName + " · CAN 0x" +
        Signal.FrameId.ToString("X") + " · " + Signal.Unit +
        (SourceCapturedUtc.HasValue ? " · 采集 " : " · 保存 ") +
        (SourceCapturedUtc ?? CreatedUtc).ToLocalTime()
            .ToString("yyyy-MM-dd HH:mm:ss");
}

/// <summary>One named standard may contain multiple verified signal references
/// from the same capture session. No user-facing file type is introduced.</summary>
public sealed record WaveStandardGroup(string Name,
    IReadOnlyList<WaveReferenceEntry> Channels)
{
    public string Description => Channels.Count + " 路信号 · " +
        string.Join("、", Channels.Select(x => x.Signal.SignalName).Take(4));
}

/// <summary>
/// Index of immutable reference assets. JSON stores only validated primitives, never relies on
/// the default deserializer for the private-constructor RevisionFingerprint value object.
/// </summary>
public sealed class WaveReferenceCatalog
{
    private sealed record Row(Guid ReferenceId, int ReferenceRevision, string ReferenceSha256,
        Guid DbcId, int DbcRevision, string DbcSha256, BusRole Role, uint FrameId,
        string SignalName, string Unit, string Name, DateTimeOffset CreatedUtc,
        Guid? StandardId = null, DateTimeOffset? SourceCapturedUtc = null);

    private readonly string _path;
    private readonly WaveReferenceRepository _repository;
    // A project wave catalog can be reopened by UI/TEST services within
    // the same process. Serialize index read/modify/write across instances.
    private static readonly object IndexGate = new();

    public WaveReferenceCatalog(string root)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(root);
        var directory = Path.GetFullPath(root);
        _path = Path.Combine(directory, "index.json");
        _repository = new WaveReferenceRepository(Path.Combine(directory, "assets"));
    }

    public IReadOnlyList<WaveReferenceEntry> List()
    {
        lock (IndexGate) return ReadIndex();
    }

    public IReadOnlyList<WaveStandardGroup> ListStandards() =>
        // Every promoted capture owns an explicit group ID. Legacy individual
        // references remain separate even when they happen to share a name.
        List().GroupBy(x => x.StandardId ?? x.Reference.Asset.Id.Value)
            .Select(g => new WaveStandardGroup(g.First().Name, g.ToArray()))
            .OrderBy(x => x.Name, StringComparer.CurrentCultureIgnoreCase).ToArray();

    /// <summary>
    /// Promote one verified multi-signal capture as a single logical standard.
    /// Validate every channel before indexing anything. Original measurement
    /// evidence is never edited or replaced.
    /// </summary>
    public WaveStandardGroup SaveStandard(string name, IReadOnlyList<WaveSeries> captured)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(name);
        ArgumentNullException.ThrowIfNull(captured);
        if (name.Trim().Length > 128 || captured.Count is < 1 or > 32)
            throw new ArgumentException("标准名称无效，或超过最多 32 路信号。");
        if (captured.Any(x => x is null) ||
            captured.Select(x => x.Signal).Distinct().Count() != captured.Count)
            throw new InvalidDataException("标准不能含有空波形或重复信号。");
        if (captured.Any(x => !WaveTimeQuality.Describe(x).CanJudge))
            throw new InvalidDataException("采集数据质量不足，不能设为标准。");
        ValidateSharedStandardWindow(captured);
        name = name.Trim();
        lock (IndexGate)
        {
            var existing = ReadIndex();
            if (existing.Any(x => string.Equals(x.Name, name,
                    StringComparison.OrdinalIgnoreCase)))
                throw new InvalidDataException("同名标准已存在，请使用其他名称。");
            var all = new List<WaveReferenceEntry>();
            var groupId = Guid.NewGuid();
            foreach (var series in captured)
            {
                var created = _repository.SaveReference(
                    AssetId.New(), AssetRevision.Create(1), name, series);
                all.Add(new WaveReferenceEntry(created.Reference, series.Signal,
                    name, DateTimeOffset.UtcNow)
                { StandardId = groupId, SourceCapturedUtc = series.Origin.Utc });
            }
            // A partially written reference asset is not a discoverable
            // standard until all channels are indexed in one atomic update.
            existing.AddRange(all);
            PersistIndex(existing);
            return new WaveStandardGroup(name, all);
        }
    }

    /// <summary>
    /// A reference GROUP must represent a shared observation interval, not a
    /// collection of independently valid snapshots from arbitrary times.
    /// Cross-channel timing precision still depends on the actual clock source;
    /// HostArrival is NOT certified hardware synchronous sampling.
    /// </summary>
    private static void ValidateSharedStandardWindow(IReadOnlyList<WaveSeries> channels)
    {
        if (channels.Count < 2) return;
        var first = channels[0];
        if (channels.Any(x =>
                x.Signal.DbcAsset != first.Signal.DbcAsset ||
                x.Origin.Source != first.Origin.Source ||
                x.Origin.Quality != first.Origin.Quality))
            throw new InvalidDataException(
                "多路标准必须采用相同 DBC 修订和一致的时间来源；不能混入另一时钟或另一 ECU 定义。");
        var sharedStart = channels.Max(x => x.Samples[0].Sample.Time.Utc);
        var sharedEnd = channels.Min(x => x.Samples[^1].Sample.Time.Utc);
        if (sharedEnd <= sharedStart)
            throw new InvalidDataException(
                "多路波形没有共同的实际采集时间窗口，不能保存为一组标准。");
        if (channels.Any(x => x.Samples.Count(sample =>
                sample.Sample.Time.Utc >= sharedStart &&
                sample.Sample.Time.Utc <= sharedEnd) < 2))
            throw new InvalidDataException(
                "多路标准在共同时间窗口内存在少于两次观测的信号，不能进行联合时间分析。");
    }

    public WaveReference Save(string name, WaveSeries captured)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(name);
        ArgumentNullException.ThrowIfNull(captured);
        if (!WaveTimeQuality.Describe(captured).CanJudge)
            throw new InvalidDataException("Cannot promote invalid or incomplete waveform to reference.");
        lock (IndexGate)
        {
            var existing = ReadIndex();
            if (existing.Any(x => x.Signal == captured.Signal &&
                string.Equals(x.Name, name, StringComparison.OrdinalIgnoreCase)))
                throw new InvalidDataException("A reference with this name already exists for the selected DBC signal.");
            var created = _repository.SaveReference(AssetId.New(), AssetRevision.Create(1), name, captured);
            existing.Add(new WaveReferenceEntry(created.Reference, captured.Signal,
                name, DateTimeOffset.UtcNow) { SourceCapturedUtc = captured.Origin.Utc });
            PersistIndex(existing);
            return created;
        }
    }

    /// <summary>
    /// The group identity is stable across display-name edits. Legacy
    /// one-channel references use their own immutable reference asset ID.
    /// </summary>
    public static Guid Identity(WaveStandardGroup group) =>
        group.Channels.Count == 0
            ? throw new InvalidDataException("标准没有关联信号。")
            : group.Channels[0].StandardId ??
              group.Channels[0].Reference.Asset.Id.Value;

    private static Guid EntryIdentity(WaveReferenceEntry entry) =>
        entry.StandardId ?? entry.Reference.Asset.Id.Value;

    private static string ValidName(string name)
    {
        if (string.IsNullOrWhiteSpace(name) || name.Trim() != name ||
            name.Length > 80)
            throw new ArgumentException("标准名称应为 1～80 个字符，不能首尾留空。");
        return name;
    }

    /// <summary>Change only discoverable display metadata, never sample bytes,
    /// reference asset IDs, immutable historical evidence or approved criteria.</summary>
    public WaveStandardGroup RenameStandard(Guid groupId, string newName)
    {
        ValidName(newName);
        lock (IndexGate)
        {
            var rows = ReadIndex();
            var members = rows.Where(x => EntryIdentity(x) == groupId).ToArray();
            if (members.Length == 0)
                throw new InvalidDataException("标准波形已不存在，请刷新列表。");
            if (rows.Any(x => EntryIdentity(x) != groupId &&
                string.Equals(x.Name, newName, StringComparison.OrdinalIgnoreCase)))
                throw new InvalidDataException("同名标准已存在。");
            if (members.Any(x => x.Name != newName))
            {
                var ids = members.Select(x => x.Reference.Asset.Id.Value).ToHashSet();
                for (var i = 0; i < rows.Count; i++)
                    if (ids.Contains(rows[i].Reference.Asset.Id.Value))
                        rows[i] = rows[i] with { Name = newName };
                PersistIndex(rows);
            }
            return new WaveStandardGroup(newName,
                members.Select(x => x with { Name = newName }).ToArray());
        }
    }

    /// <summary>
    /// Unlist a standard after the caller verified no authored TEST/profile
    /// references. Keep all original SHA-pinned reference assets and run
    /// evidence untouched so historical reports remain verifiable.
    /// </summary>
    public void RemoveStandard(Guid groupId)
    {
        lock (IndexGate)
        {
            var rows = ReadIndex();
            if (rows.RemoveAll(x => EntryIdentity(x) == groupId) == 0)
                throw new InvalidDataException("标准波形已不存在，请刷新列表。");
            PersistIndex(rows);
        }
    }

    /// <summary>
    /// Replace the active standard using another verified real capture.
    /// Never overwrite the old reference assets. The caller must first
    /// prove the standard has no external saved references.
    /// </summary>
    public WaveStandardGroup ReplaceStandard(Guid groupId,
        IReadOnlyList<WaveSeries> captured)
    {
        ArgumentNullException.ThrowIfNull(captured);
        if (captured.Count is < 1 or > 12 || captured.Any(x =>
                x is null || !WaveTimeQuality.Describe(x).CanJudge) ||
            captured.Select(x => x.Signal).Distinct().Count() != captured.Count)
            throw new InvalidDataException("替换数据必须来自完整有效的真实采集。");
        ValidateSharedStandardWindow(captured);
        lock (IndexGate)
        {
            var rows = ReadIndex();
            var previous = rows.Where(x => EntryIdentity(x) == groupId).ToArray();
            if (previous.Length == 0)
                throw new InvalidDataException("标准波形已不存在，请刷新列表。");
            if (previous.Length != captured.Count)
                throw new InvalidDataException("替换波形的信号路数与现有标准不同。");
            var expected = previous.Select(x => x.Signal).ToArray();
            foreach (var source in captured)
            {
                if (!expected.Any(old => old.Role == source.Signal.Role &&
                    old.FrameId == source.Signal.FrameId &&
                    old.SignalName == source.Signal.SignalName &&
                    old.Unit == source.Signal.Unit &&
                    old.DbcAsset.Id == source.Signal.DbcAsset.Id))
                    throw new InvalidDataException("替换采集的真实信号与标准不匹配：" +
                        source.Signal.SignalName);
            }
            var name = previous[0].Name;
            var replaced = new List<WaveReferenceEntry>();
            foreach (var source in captured)
            {
                var created = _repository.SaveReference(AssetId.New(),
                    AssetRevision.Create(1), name, source);
                replaced.Add(new WaveReferenceEntry(created.Reference,
                    source.Signal, name, DateTimeOffset.UtcNow)
                { StandardId = groupId, SourceCapturedUtc = source.Origin.Utc });
            }
            rows.RemoveAll(x => EntryIdentity(x) == groupId);
            rows.AddRange(replaced);
            PersistIndex(rows);
            return new WaveStandardGroup(name, replaced);
        }
    }

    public WaveReference? LatestFor(SignalRef signal)
    {
        WaveTimeQuality.ValidateSignal(signal);
        lock (IndexGate)
        {
            var row = ReadIndex().LastOrDefault(x => x.Signal == signal);
            return row is null ? null : _repository.LoadReference(row.Reference);
        }
    }

    public WaveReference Load(ReferenceRef reference) => _repository.LoadReference(reference);

    private List<WaveReferenceEntry> ReadIndex()
    {
        if (!File.Exists(_path)) return new List<WaveReferenceEntry>();
        try
        {
            // A catalog is part of the authoritative WAVE project resource.
            // Bound its actual stream before allocating, including when an
            // external process changes the index between checks.
            using var input = new FileStream(_path, FileMode.Open,
                FileAccess.Read, FileShare.Read, 65536,
                FileOptions.SequentialScan);
            if (input.Length is <= 0 or > 8_388_608)
                throw new InvalidDataException("Wave reference catalog size invalid.");
            var bytes = new byte[(int)input.Length];
            input.ReadExactly(bytes);
            if (input.ReadByte() != -1)
                throw new InvalidDataException("Wave catalog changed during reading.");
            var rows = JsonSerializer.Deserialize<List<Row>>(bytes)
                ?? throw new InvalidDataException("Wave reference catalog is null.");
            if (rows.Count > 10_000) throw new InvalidDataException("Wave catalog limit exceeded.");
            return rows.Select(row =>
            {
                var reference = new ReferenceRef(new AssetRef(AssetId.Create(row.ReferenceId),
                    AssetRevision.Create(row.ReferenceRevision),
                    RevisionFingerprint.FromSha256(row.ReferenceSha256)));
                var signal = new SignalRef(new AssetRef(AssetId.Create(row.DbcId),
                    AssetRevision.Create(row.DbcRevision), RevisionFingerprint.FromSha256(row.DbcSha256)),
                    row.Role, row.FrameId, row.SignalName, row.Unit);
                WaveTimeQuality.ValidateSignal(signal);
                return new WaveReferenceEntry(reference, signal, row.Name, row.CreatedUtc)
                { StandardId = row.StandardId,
                  SourceCapturedUtc = row.SourceCapturedUtc };
            }).ToList();
        }
        catch (Exception ex) when (ex is JsonException or ArgumentException)
        { throw new InvalidDataException("Wave reference catalog is corrupt.", ex); }
    }

    private void PersistIndex(List<WaveReferenceEntry> entries)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(_path)!);
        var temp = _path + "." + Guid.NewGuid().ToString("N") + ".tmp";
        try
        {
            var rows = entries.Select(entry => new Row(entry.Reference.Asset.Id.Value,
                entry.Reference.Asset.Revision.Value, entry.Reference.Asset.Fingerprint.Sha256,
                entry.Signal.DbcAsset.Id.Value, entry.Signal.DbcAsset.Revision.Value,
                entry.Signal.DbcAsset.Fingerprint.Sha256, entry.Signal.Role, entry.Signal.FrameId,
                entry.Signal.SignalName, entry.Signal.Unit, entry.Name, entry.CreatedUtc,
                entry.StandardId, entry.SourceCapturedUtc)).ToArray();
            var bytes = JsonSerializer.SerializeToUtf8Bytes(rows);
            if (bytes.Length is < 2 or > 8_388_608)
                throw new InvalidDataException(
                    "Wave catalog would exceed its own readable size; existing standards were not replaced.");
            File.WriteAllBytes(temp, bytes);
            File.Move(temp, _path, true);
        }
        finally { if (File.Exists(temp)) File.Delete(temp); }
    }
}
