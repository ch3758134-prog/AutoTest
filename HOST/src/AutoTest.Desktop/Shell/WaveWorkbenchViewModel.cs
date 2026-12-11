using System.Collections.ObjectModel;
using System.IO;
using AutoTest.Core;
using AutoTest.Desktop.Projects;
using AutoTest.Specialists.Wave;
using AutoTest.Desktop.Hardware;
using AutoTest.Desktop.Testing;
using Prism.Commands;
using Prism.Mvvm;

using AutoTest.Application.Production;
namespace AutoTest.Desktop.Shell;

/// <summary>
/// Read-only real waveform evidence/reference browser. Uses the project evidence
/// codec, verified sidecars and waveform chart projection; no invented samples,
/// CAN subscriptions, UI-created reference files or simulated captures.
/// </summary>
public sealed partial class WaveWorkbenchViewModel : BindableBase
{
    public sealed record WaveItem(string Title, string Detail, Guid Id, bool IsReference,
        WaveReferenceEntry? Reference, string Kind = "Capture")
    {
        public string Display => Title + " · " + Detail;
    }

    private readonly ProjectWorkspaceService _project;
    private CancellationTokenSource? _refreshStop;
    private int _selectionGeneration;
    private bool _closed;
    private string? _lastManifestPath;
    private string? _independentWaveRoot;
    private string? _displaySourceIdentity;
    private string? _lastDbcResourceIdentity;
    private bool _dbcReloadPending;

    // An independent wave archive is an explicit folder, never an implicit
    // fake ECU project. All evidence is read through the same SHA-verified
    // stores as the engineering workspace.
    public string? WaveSourceRoot => _independentWaveRoot ??
        (_project.Current is { } p ? ProjectWavePaths.Root(p.RootDirectory) : null);
    public string? WaveSourceIdentity => _independentWaveRoot ??
        _project.Current?.ManifestPath;
    public bool IsIndependentArchive => _independentWaveRoot is not null;
    public bool CanEditProjectWaveSettings => !IsIndependentArchive && _project.Current is not null;
    public bool HasEcuProject => _project.Current is not null;
    public string SourceDescription => IsIndependentArchive
        ? "独立波形目录 · " + _independentWaveRoot
        : _project.Current is { } p
            ? "工程波形 · " + p.Definition.Name
            : "未选择波形来源；可以打开已采集的独立波形目录";

    public void OpenIndependentArchive(string folder)
    {
        if (IsCapturing || IsObserving || _acquisitionRunning)
            throw new InvalidOperationException("先停止真实采集或刺激流程，再切换波形来源。");
        var root = Path.GetFullPath(folder);
        if (!Directory.Exists(root) ||
            (!Directory.Exists(Path.Combine(root, "evidence")) &&
             !Directory.Exists(Path.Combine(root, "references"))))
            throw new InvalidDataException(
                "请选择包含采集记录或标准波形的有效文件夹。");
        _independentWaveRoot = root;
        AbortCaptureForProjectChange();
        LoadAcquisitionRecipes();
        ReloadAvailableSignals(); // no project-bound live choices while browsing an independent archive
        RaisePropertyChanged(nameof(SourceDescription));
        RaisePropertyChanged(nameof(CanEditProjectWaveSettings));
        RefreshCaptureCommands();
        Refresh();
    }

    public void UseProjectArchive()
    {
        if (IsCapturing || IsObserving)
            throw new InvalidOperationException("请先停止真实采集再切换波形来源。");
        if (_project.Current is null)
            throw new InvalidOperationException("当前没有 ECU 工程；请先打开工程或选择独立波形目录。");
        _independentWaveRoot = null;
        AbortCaptureForProjectChange();
        LoadAcquisitionRecipes();
        ReloadAvailableSignals(); // restore the live, revision-pinned project DBC choices
        RaisePropertyChanged(nameof(SourceDescription));
        RaisePropertyChanged(nameof(CanEditProjectWaveSettings));
        RefreshCaptureCommands();
        Refresh();
    }
    private string _emptyListMessage = "";
    private WaveItem? _selected;
    private WaveItem? _loadedItem;
    private WaveSeries? _series;
    private IReadOnlyList<WaveChartPoint> _points = Array.Empty<WaveChartPoint>();
    private string _status = "打开工程后刷新，查看已保存的真实波形证据与参考波形。";
    private string _info = "";
    private string _cursorInfo = "点击曲线两次测量时间差、数值差与区间极值。";
    public ObservableCollection<WaveItem> Items { get; } = new();
    public DelegateCommand RefreshCommand { get; }
    public WaveWorkbenchViewModel(ProjectWorkspaceService project,
        LiveDbcSignalService signals, HardwareConnectionService hardware,
        RealTestWorkbenchService realTest)
    {
        _project = project;
        RefreshCommand = new DelegateCommand(Refresh);
        // Wave owns a decoder fork, not the shared TEST run's mutable bindings.
        InitializeCapture(signals.Fork(), hardware, realTest);
        InitializeWorkspace();
        InitializeAcquisition();
        _project.CurrentChanged += ProjectChanged;
        Refresh();
    }
    public event Action? ChartChanged;
    public WaveItem? Selected
    {
        get => _selected;
        set
        {
            if (!SetProperty(ref _selected, value)) return;
            if (value is not null)
            {
                // An explicitly selected single evidence item replaces the
                // active grouped session. Invalidate a pending group load so
                // it cannot repaint the wrong waveform after this selection.
                _selectedSession = null;
                _isSessionLoading = false;
                RaisePropertyChanged(nameof(SelectedSession));
                ++_sessionLoadGeneration;
                _sessionSeries.Clear();
                ClearDisplayProjections();
                ClearCrop();
                IsLiveView = false;
                RaisePropertyChanged(nameof(DisplayMode));
            }
            _comparison = null;
            _referenceOverlay = null;
            ComparisonSummary = "选择一条真实采集记录和对应参考后进行比较。";
            CompareCommand?.RaiseCanExecuteChanged();
            LoadSelected();
        }
    }
    public string Status { get => _status; private set => SetProperty(ref _status, value); }
    public string Info { get => _info; private set => SetProperty(ref _info, value); }
    public string CursorInfo { get => _cursorInfo; set => SetProperty(ref _cursorInfo, value); }
    public IReadOnlyList<WaveChartPoint> Points => _points;
    public WaveSeries? Series => _series;
    // Cheap state check for the window; do not convert immutable evidence
    // into chart points every 250 ms just to decide which view to show.
    public bool HasVisibleWaveSamples => IsLiveView
        ? Tracks.Any(t => t.Visible && t.Received > 0)
        : _sessionSeries.Count > 0 || _points.Count > 0;
    public string EmptyWaveMessage => IsLiveView
        ? Tracks.Any(t => t.Visible) ? "" : "请选择要观察的 DBC 信号。"
        : _sessionSeries.Count > 0 || _points.Count > 0 ? "" :
            "请选择一条采集记录或参考波形。";
    public string EmptyListMessage { get => _emptyListMessage; private set => SetProperty(ref _emptyListMessage, value); }
    private void NotifyChartChanged()
    {
        RaisePropertyChanged(nameof(EmptyWaveMessage));
        SaveReferenceCommand?.RaiseCanExecuteChanged();
        SaveStandardCommand?.RaiseCanExecuteChanged();
        ChartChanged?.Invoke();
    }

    private string CurrentDbcResourceIdentity() =>
        string.Join("|", _project.Current?.Definition.Assets
            .Where(x => x.Kind == ProjectWorkspaceService.DbcKind)
            .OrderBy(x => x.Id.ToString())
            .Select(x => x.Id + ":" + x.Revision + ":" + x.Sha256)
            ?? Enumerable.Empty<string>());

    private void ProjectChanged(object? sender, EventArgs e) =>
        System.Windows.Application.Current.Dispatcher.BeginInvoke(new Action(() =>
        {
            if (IsIndependentArchive) return;
            RaisePropertyChanged(nameof(SourceDescription));
            RaisePropertyChanged(nameof(CanEditProjectWaveSettings));
            RaisePropertyChanged(nameof(HasEcuProject));
            var nextPath = _project.Current?.ManifestPath;
            var currentDbc = CurrentDbcResourceIdentity();
            // Same open project: do not erase waves for every autosave.
            // But a genuine DBC replacement must refresh the signal picker.
            if (string.Equals(nextPath, _lastManifestPath, StringComparison.OrdinalIgnoreCase))
            {
                if (string.Equals(currentDbc, _lastDbcResourceIdentity,
                        StringComparison.Ordinal)) return;
                _lastDbcResourceIdentity = currentDbc;
                if (IsCapturing || IsObserving || _acquisitionRunning)
                    _dbcReloadPending = true;
                else ReloadAvailableSignals();
                return;
            }
            _lastManifestPath = nextPath;
            _lastDbcResourceIdentity = currentDbc;
            _dbcReloadPending = false;
            AbortCaptureForProjectChange();
            LoadAcquisitionRecipes();
            ReloadAvailableSignals();
            Refresh();
        }));

    public void Refresh() => _ = RefreshAsync();

    // Reconcile by identity rather than clearing an entire observable list.
    // Existing objects retain WPF selection and scroll position.
    private static void Synchronize<T, TKey>(ObservableCollection<T> target,
        IReadOnlyList<T> incoming, Func<T, TKey> key, Func<T, T, bool> unchanged)
        where TKey : notnull
    {
        var comparer = EqualityComparer<TKey>.Default;
        for (var i = 0; i < incoming.Count; i++)
        {
            var desired = incoming[i];
            var id = key(desired);
            if (i < target.Count && comparer.Equals(key(target[i]), id))
            {
                if (!unchanged(target[i], desired)) target[i] = desired;
                continue;
            }
            var existing = -1;
            for (var j = i + 1; j < target.Count; j++)
                if (comparer.Equals(key(target[j]), id)) { existing = j; break; }
            if (existing < 0) target.Insert(i, desired);
            else
            {
                target.Move(existing, i);
                if (!unchanged(target[i], desired)) target[i] = desired;
            }
        }
        while (target.Count > incoming.Count)
            target.RemoveAt(target.Count - 1);
    }

    private void ApplyEmptyWaveSource()
    {
        _displaySourceIdentity = null;
        _selectionGeneration++;
        ++_sessionLoadGeneration;
        _selected = null;
        _loadedItem = null;
        _selectedSession = null;
        _selectedReference = null;
        _series = null;
        _points = Array.Empty<WaveChartPoint>();
        _sessionSeries.Clear();
        ClearDisplayProjections();
        ClearCrop();
        _referenceOverlay = null;
        _comparison = null;
        Items.Clear();
        Captures.Clear();
        Comparisons.Clear();
        References.Clear();
        Standards.Clear();
        Sessions.Clear();
        RaisePropertyChanged(nameof(Selected));
        RaisePropertyChanged(nameof(SelectedSession));
        RaisePropertyChanged(nameof(SelectedReference));
        RaisePropertyChanged(nameof(DataQuality));
        NotifyChartChanged();
    }

    private async Task RefreshAsync()
    {
        if (_closed) return;
        _refreshStop?.Cancel();
        var stop = new CancellationTokenSource();
        _refreshStop = stop;
        var root = WaveSourceRoot;
        var manifest = WaveSourceIdentity;
        if (root is null || manifest is null)
        {
            ApplyEmptyWaveSource();
            Status = "请选择已采集的波形目录或打开 ECU 工程。";
            return;
        }
        _lastManifestPath = _project.Current?.ManifestPath;
        Status = "正在后台校验真实波形证据与参考资源…";
        try
        {
            // Evidence store verifies immutable files. Only pure filesystem and
            // codec work runs off the dispatcher; ObservableCollection stays UI.
            var collected = await Task.Run(() =>
            {
                var items = new List<WaveItem>();
                var evidencePath = Path.Combine(root, "evidence");
                if (Directory.Exists(evidencePath))
                {
                    var store = new WaveEvidenceStore(evidencePath);
                    foreach (var file in Directory.EnumerateFiles(evidencePath, "*.wave.json")
                                 .OrderByDescending(File.GetLastWriteTimeUtc).Take(500))
                    {
                        stop.Token.ThrowIfCancellationRequested();
                        var prefix = Path.GetFileName(file).Split('.')[0];
                        if (!Guid.TryParseExact(prefix, "N", out var id)) continue;
                        try
                        {
                            var actual = store.Read(new EvidenceRef(id));
                            items.Add(new WaveItem(actual.Actual.Signal.SignalName,
                                actual.Kind + " · " + actual.CreatedUtc.ToLocalTime().ToString("yyyy-MM-dd HH:mm:ss") +
                                " · " + actual.Actual.Samples.Length + " 点",
                                id, false, null, actual.Kind));
                        }
                        catch (Exception error) when (error is IOException or InvalidDataException or
                                                       ArgumentException or UnauthorizedAccessException)
                        {
                            // Damaged capture is never offered as verified evidence.
                        }
                    }
                }
                stop.Token.ThrowIfCancellationRequested();
                var catalog = new WaveReferenceCatalog(Path.Combine(root, "references"));
                foreach (var reference in catalog.List())
                {
                    stop.Token.ThrowIfCancellationRequested();
                    items.Add(new WaveItem(reference.Name,
                        "参考 · " + reference.Signal.SignalName + " · " +
                        reference.CreatedUtc.ToLocalTime().ToString("yyyy-MM-dd HH:mm"),
                        reference.Reference.Asset.Id.Value, true, reference, "Reference"));
                }
                return (Items: items, Sessions: ReadSessionIndex(root),
                    Standards: catalog.ListStandards());
            }, stop.Token);
            if (_closed || stop.IsCancellationRequested || !ReferenceEquals(_refreshStop, stop) ||
                WaveSourceIdentity != manifest) return;
            if (!string.Equals(_displaySourceIdentity, manifest,
                    StringComparison.OrdinalIgnoreCase))
            {
                ApplyEmptyWaveSource();
                _displaySourceIdentity = manifest;
            }
            // Keep matching, immutable view objects in place. A catalog
            // change must not reset an unrelated waveform/crop selection.
            var all = collected.Items.ToArray();
            Synchronize(Items, all, x => x.Id,
                (a, b) => a.Title == b.Title && a.Detail == b.Detail &&
                    a.Kind == b.Kind && a.IsReference == b.IsReference);
            Synchronize(Captures, all.Where(x => x.Kind == "Capture").ToArray(),
                x => x.Id, (a, b) => a.Title == b.Title && a.Detail == b.Detail);
            Synchronize(Comparisons, all.Where(x => x.Kind == "Comparison").ToArray(),
                x => x.Id, (a, b) => a.Title == b.Title && a.Detail == b.Detail);
            Synchronize(References, all.Where(x => x.IsReference && x.Reference is not null)
                    .Select(x => x.Reference!).ToArray(),
                x => x.Reference.Asset.Id.Value,
                (a, b) => a.Name == b.Name);
            Synchronize(Sessions, collected.Sessions,
                x => x.Id, (a, b) => true);
            Synchronize(Standards, collected.Standards,
                WaveReferenceCatalog.Identity,
                (a, b) => a.Name == b.Name && a.Description == b.Description &&
                    a.Channels.Count == b.Channels.Count &&
                    a.Channels.Select(x => x.Reference.Asset.Id.Value)
                        .SequenceEqual(b.Channels.Select(x => x.Reference.Asset.Id.Value)));
            // Restore the selected object only if its actual metadata changed
            // or it was removed; unchanged sessions keep loaded traces and A/B.
            if (_selected is { } selected)
            {
                var existing = Items.FirstOrDefault(x => x.Id == selected.Id);
                if (!ReferenceEquals(existing, selected)) Selected = existing;
            }
            if (_selectedSession is { } selectedSession)
            {
                var existing = Sessions.FirstOrDefault(x => x.Id == selectedSession.Id);
                if (existing is null) SelectedSession = null;
                else if (!ReferenceEquals(existing, selectedSession)) SelectedSession = existing;
            }
            if (_selectedReference is { } selectedRef)
            {
                var existing = References.FirstOrDefault(x =>
                    x.Reference.Asset.Id.Value == selectedRef.Reference.Asset.Id.Value);
                if (!ReferenceEquals(existing, selectedRef)) SelectedReference = existing;
            }
            EmptyListMessage = Items.Count == 0
                ? "此目录没有有效波形证据或参考记录。" : "";
            Status = Items.Count == 0
                ? "当前来源暂无已验证的波形证据。"
                : "已载入 " + Items.Count + " 条波形记录。";
            if (_selectRecordedSession is { } captureId)
            {
                var newlySaved = Sessions.FirstOrDefault(x => x.Id == captureId);
                _selectRecordedSession = null;
                if (newlySaved is not null)
                {
                    SelectedSession = newlySaved;
                    CaptureResultReady?.Invoke();
                }
            }
            else if (!IsLiveView && Selected is null && SelectedSession is null &&
                     Captures.Count > 0)
                Selected = Captures[0];
        }
        catch (OperationCanceledException) when (stop.IsCancellationRequested) { }
        catch (Exception error)
        {
            if (!_closed && ReferenceEquals(_refreshStop, stop))
                Status = "读取真实波形记录失败：" + error.Message;
        }
        finally
        {
            if (ReferenceEquals(_refreshStop, stop)) _refreshStop = null;
            stop.Dispose();
        }
    }

    private void LoadSelected() => _ = LoadSelectedAsync();

    private async Task LoadSelectedAsync()
    {
        var generation = ++_selectionGeneration;
        _loadedItem = null;
        CompareCommand?.RaiseCanExecuteChanged();
        SaveReferenceCommand?.RaiseCanExecuteChanged();
        if (_closed || Selected is not { } selected)
        {
            _series = null;
            _points = Array.Empty<WaveChartPoint>();
            Info = "";
            NotifyChartChanged();
            return;
        }
        // Keep the previous rendered curve visible until the newly selected
        // immutable evidence has been read and projected in the background.
        var root = WaveSourceRoot;
        var manifest = WaveSourceIdentity;
        if (root is null || manifest is null) return;
        Status = "正在后台读取和投影真实波形…";
        try
        {
            var projected = await Task.Run(() =>
            {
                WaveEvidenceDocument? evidence = selected.IsReference ? null :
                    new WaveEvidenceStore(Path.Combine(root, "evidence"))
                        .Read(new EvidenceRef(selected.Id));
                var series = selected.IsReference
                    ? new WaveReferenceCatalog(Path.Combine(root, "references"))
                        .Load(selected.Reference!.Reference).Series
                    : evidence!.Actual;
                var points = WaveChartAnalysis.FromSeries(series);
                var quality = DescribeQuality(series);
                var reference = evidence?.Reference;
                (IReadOnlyList<WaveChartPoint> Points, string Quality)? referenceDisplay =
                    reference is null ? null :
                    ((IReadOnlyList<WaveChartPoint>)WaveChartAnalysis.FromSeries(reference),
                     DescribeQuality(reference));
                return (Series: series, Points: points, Quality: quality,
                    ReferenceDisplay: referenceDisplay, Evidence: evidence);
            });
            if (_closed || generation != _selectionGeneration ||
                Selected != selected || WaveSourceIdentity != manifest) return;
            _series = projected.Series;
            _points = projected.Points;
            _displayProjections[projected.Series] =
                (projected.Points, projected.Quality);
            if (projected.Evidence?.Reference is { } actualReference &&
                projected.ReferenceDisplay is { } referenceDisplay)
                _displayProjections[actualReference] =
                    (referenceDisplay.Points, referenceDisplay.Quality);
            _loadedItem = selected;
            if (projected.Evidence is { Kind: "Comparison", Reference: not null,
                    Result: not null } record)
            {
                _referenceOverlay = record.Reference;
                _comparison = record.Result;
                if (record.Configuration is not null)
                {
                    AbsoluteToleranceText = record.Configuration.AbsoluteTolerance.ToString(
                        "G", System.Globalization.CultureInfo.InvariantCulture);
                    MinimumCoverageText = record.Configuration.MinimumCoverage.ToString(
                        "G", System.Globalization.CultureInfo.InvariantCulture);
                }
                ComparisonSummary = "已载入历史比较证据 · " + record.Result.Verdict +
                    " · 覆盖率 " + record.Result.Coverage.ToString("P1") +
                    " · " + record.Result.Code;
                RaisePropertyChanged(nameof(ComparisonTone));
            }
            var values = _series.Samples.Select(x => x.Sample.Value).ToArray();
            var min = values.Length == 0 ? "" : values.Min().ToString("G6");
            var max = values.Length == 0 ? "" : values.Max().ToString("G6");
            Info = _series.Signal.SignalName + " · " + _series.Signal.Unit +
                " · CAN ID 0x" + _series.Signal.FrameId.ToString("X") +
                " · " + _series.Samples.Length + " 个样本" +
                " · 最小 " + min + " · 最大 " + max +
                " · 丢失标记 " + (_series.HasGap || _series.Overflow ? "存在" : "未标记");
            RaisePropertyChanged(nameof(DataQuality));
            CompareCommand?.RaiseCanExecuteChanged();
            CursorInfo = "点击同一信号轨道两次，测量时间差、幅值差与区间极值。";
            Status = selected.Kind == "Comparison"
                ? "历史比较证据已核验；实际波形、参考、容差与计算结果均来自归档文件。"
                : "显示真实样本；降采样仅用于绘图，不用于判定。";
        }
        catch (Exception error)
        {
            if (_closed || generation != _selectionGeneration) return;
            _points = Array.Empty<WaveChartPoint>();
            _series = null;
            _loadedItem = null;
            Info = "";
            Status = "波形证据无法读取：" + error.Message;
        }
        finally
        {
            if (!_closed && generation == _selectionGeneration)
                NotifyChartChanged();
        }
    }

    public void SetCursorMeasure(double first, double second)
    {
        try
        {
            var lane = GetPlotLanes().FirstOrDefault(x => x.Actual.Count > 0);
            var measurement = lane is null ? null :
                WaveChartAnalysis.Measure(lane.Actual, first, second);
            CursorInfo = measurement is null ? "当前没有可测量的真实样本。" :
                lane!.Name + " · Δt=" + measurement.DeltaSeconds.ToString("F4") + " s" +
                " · Δy=" + measurement.DeltaValue.ToString("G6") + " " + lane.Unit +
                " · 最小=" + measurement.Minimum.ToString("G6") +
                " · 最大=" + measurement.Maximum.ToString("G6");
        }
        catch (Exception ex) { CursorInfo = "无法计算游标：" + ex.Message; }
    }

    public void Close()
    {
        if (_closed) return;
        AbortCaptureForWindowClose();
        _closed = true;
        _selectionGeneration++;
        _refreshStop?.Cancel();

        _project.CurrentChanged -= ProjectChanged;
        _liveSignals.Dispose();
    }
}
