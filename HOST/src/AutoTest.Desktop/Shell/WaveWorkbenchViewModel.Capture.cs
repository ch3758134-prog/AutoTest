using System.Collections.Concurrent;
using System.Collections.ObjectModel;
using System.Globalization;
using System.IO;
using AutoTest.Contracts;
using AutoTest.Core;
using AutoTest.Desktop.Hardware;
using AutoTest.Desktop.Projects;
using AutoTest.Desktop.Configuration;
using AutoTest.Desktop.Testing;
using AutoTest.Specialists.Wave;
using AutoTest.Testing.Authoring;
using AutoTest.Testing.Runtime;
using Prism.Commands;

using AutoTest.Application.Production;
namespace AutoTest.Desktop.Shell;

/// <summary>Independent, real USB/CAN observation and grouped wave capture.
/// Monitoring is not a TEST judgement. Actual records use the existing
/// loss-aware, immutable WaveCaptureService evidence format.</summary>
public sealed partial class WaveWorkbenchViewModel
{
    private LiveDbcSignalService _liveSignals = null!;
    private HardwareConnectionService _hardware = null!;
    private RealTestWorkbenchService _realTest = null!;
    private readonly SemaphoreSlim _captureGate = new(1, 1);
    private readonly ConcurrentQueue<(string Name, TestSignalResult Result)> _observations = new();
    private int _queuedObservations;
    private long _discardedPreviewUpdates;
    private bool _isObserving;
    private bool _isCapturing;
    private bool _previewPaused;
    private DateTimeOffset _observedFromUtc;
    private MappingChoice? _selectedSignal;
    private int _durationSeconds = 0;
    private string _referenceName = "";
    private bool _savingReference;
    private string _standardPublicationStatus = "";
    private string _standardRelativeToleranceText = "0";
    private string _standardMinimumPassRatioText = "0.95";
    private string _standardMaximumShiftText = "0.05";
    private string _standardMaximumOutsideText = "0";
    public string StandardPublicationStatus
    {
        get => _standardPublicationStatus;
        private set => SetProperty(ref _standardPublicationStatus, value);
    }
    public string StandardRelativeToleranceText
    {
        get => _standardRelativeToleranceText;
        set
        {
            if (SetProperty(ref _standardRelativeToleranceText, value))
                NotifyChartChanged();
        }
    }
    public string StandardMinimumPassRatioText
    {
        get => _standardMinimumPassRatioText;
        set => SetProperty(ref _standardMinimumPassRatioText, value);
    }
    public string StandardMaximumShiftText
    {
        get => _standardMaximumShiftText;
        set => SetProperty(ref _standardMaximumShiftText, value);
    }
    public string StandardMaximumOutsideText
    {
        get => _standardMaximumOutsideText;
        set => SetProperty(ref _standardMaximumOutsideText, value);
    }
    // The host owns the only WinUSB session; tools do not open or close it.
    public string ToolUsbStatus => _hardware.IsConnected
        ? "主控 USB 已连接 · " + _hardware.EcuCanBitrateStatus
        : "主控 USB 未连接";
    private int _signalRefreshVersion;
    private WaveCaptureService? _captureService;
    private readonly Dictionary<WaveCaptureId, string> _captureIds = new();
    private CancellationTokenSource? _captureTimer;
    private string? _captureManifest;
    private string? _captureRoot;
    private DateTimeOffset _captureStarted;
    private Guid? _selectRecordedSession;
    private Guid? _latestCaptureSessionId;
    private string _latestCaptureSummary = "本次尚未采集波形。";
    public Guid? LatestCaptureSessionId => _latestCaptureSessionId;
    public bool HasLatestCapture => _latestCaptureSessionId is not null;
    public string LatestCaptureSummary
    {
        get => _latestCaptureSummary;
        private set => SetProperty(ref _latestCaptureSummary, value);
    }
    public event Action? CaptureResultReady;
    public Func<string, bool>? ConfirmApplyStandardRules { get; set; }

    public ObservableCollection<MappingChoice> AvailableSignals { get; } = new();
    public IReadOnlyList<WaveTimeChoice> DurationChoices { get; } =
    [new(0, "手动停止"), new(2, "2 秒"), new(5, "5 秒"),
     new(10, "10 秒"), new(20, "20 秒"), new(30, "30 秒"),
     new(60, "60 秒"), new(120, "120 秒"), new(300, "300 秒")];
    public WaveTimeChoice SelectedDuration
    {
        get => DurationChoices.First(x => x.Seconds == CaptureDurationSeconds);
        set { if (value is not null) CaptureDurationSeconds = value.Seconds; }
    }
    public DelegateCommand ReloadSignalsCommand { get; private set; } = null!;
    public DelegateCommand AddSignalCommand { get; private set; } = null!;
    public DelegateCommand StartObserveCommand { get; private set; } = null!;
    public DelegateCommand StopObserveCommand { get; private set; } = null!;
    public DelegateCommand PausePreviewCommand { get; private set; } = null!;
    public DelegateCommand StartCaptureCommand { get; private set; } = null!;
    public DelegateCommand StopCaptureCommand { get; private set; } = null!;
    public DelegateCommand SaveReferenceCommand { get; private set; } = null!;
    public DelegateCommand SaveStandardCommand { get; private set; } = null!;
    public DelegateCommand<WaveStandardGroup> ApplyStandardRulesCommand { get; private set; } = null!;

    public MappingChoice? SelectedSignal
    {
        get => _selectedSignal;
        set { if (SetProperty(ref _selectedSignal, value)) RefreshCaptureCommands(); }
    }
    public int CaptureDurationSeconds
    {
        get => _durationSeconds;
        set
        {
            if (!DurationChoices.Any(x => x.Seconds == value) ||
                !SetProperty(ref _durationSeconds, value)) return;
            RaisePropertyChanged(nameof(SelectedDuration));
            RaisePropertyChanged(nameof(CaptureDurationLabel));
        }
    }
    public string CaptureDurationLabel => CaptureDurationSeconds == 0
        ? "手动停止（最长 60 分钟）" : CaptureDurationSeconds + " 秒";
    public string ReferenceName
    {
        get => _referenceName;
        set { if (SetProperty(ref _referenceName, value)) RefreshCaptureCommands(); }
    }
    public bool IsObserving
    {
        get => _isObserving;
        private set { if (SetProperty(ref _isObserving, value)) RefreshCaptureCommands(); }
    }
    public bool IsCapturing
    {
        get => _isCapturing;
        private set
        {
            if (!SetProperty(ref _isCapturing, value)) return;
            // If the USB session, capture timer or recorder ended while the
            // operator was still observing the ECU response, wake the recipe
            // run rather than leaving it waiting for a button indefinitely.
            if (!value && _acquisitionRunning && _acquisitionActionsComplete &&
                _finishCaptureRequested is { Task.IsCompleted: false } requested)
            {
                _captureEndedUnexpectedly = true;
                requested.TrySetResult(false);
            }
            RefreshCaptureCommands();
        }
    }
    public bool IsPreviewPaused
    {
        get => _previewPaused;
        private set { if (SetProperty(ref _previewPaused, value)) RefreshCaptureCommands(); }
    }
    public string PauseLabel => IsPreviewPaused ? "继续画面" : "暂停画面";
    // A direct capture has no mandatory automated stimulus sequence.
    public string CaptureSignalName => Tracks.Count switch
    {
        0 => "尚未选择信号",
        1 => DbcPresentation.CanId(Tracks[0].Choice.Mapping.CanId) + " · " +
             DbcSignalHierarchy.SignalTitle(Tracks[0].Choice),
        _ => Tracks.Count + " 路信号 · " +
             string.Join("、", Tracks.Take(3).Select(x =>
                 DbcSignalHierarchy.SignalTitle(x.Choice))) +
             (Tracks.Count > 3 ? "…" : "")
    };

    public string DirectCapturePreparationText
    {
        get
        {
            if (IsCapturing) return "正在记录 ECU 信号，动作完成后结束记录。";
            if (IsIndependentArchive) return "请切回当前工程后采集。";
            if (_project.Current is null) return "请先打开 ECU 工程。";
            if (Tracks.Count is < 1 or > 12) return "先选择 1～12 路 DBC 信号。";
            if (!_hardware.IsConnected) return "请先连接主控 USB。";
            if (!_hardware.IsEcuCanBitrateApplied)
                return "请先应用 ECU CAN 波特率。";
            if (_realTest.IsRunning) return "TEST 执行结束后可以开始独立采集。";
            return "可以开始记录，再通过台架或 ECU 动作触发电流变化。";
        }
    }

    public string CaptureState => IsCapturing
        ? "正在记录真实数据 · " + _captureIds.Count + " 信号"
        : IsObserving
            ? IsPreviewPaused ? "画面已暂停 · 不影响后台原始记录" :
                "正在观察 · " + Tracks.Count + " 信号"
            : "未开始观察";
    public string LiveSourceStatus => !_hardware.IsConnected
        ? "USB 未连接" : IsObserving ? "共享 CAN / DBC 真实接收" : "USB 已连接 · 待开始观察";

    private void InitializeCapture(LiveDbcSignalService signals,
        HardwareConnectionService hardware, RealTestWorkbenchService realTest)
    {
        _liveSignals = signals;
        _hardware = hardware;
        _realTest = realTest;
        _hardware.ConnectionChanged += CaptureStationChanged;
        _hardware.EcuCanBitrateSelectionChanged += CaptureCanBitrateChanged;
        ReloadSignalsCommand = new DelegateCommand(ReloadAvailableSignals,
            () => !_closed && !IsObserving && !IsCapturing);
        AddSignalCommand = new DelegateCommand(() =>
        {
            if (SelectedSignal is not { } choice || IsObserving || IsCapturing) return;
            if (Tracks.Any(t => t.Key == choice.Mapping.Name))
            {
                Status = "该信号已经在观察列表中。";
                return;
            }
            if (Tracks.Count >= 12)
            {
                Status = "同次最多采集 12 路波形。";
                return;
            }
            var track = new WaveSignalTrack(choice, TraceColors[Tracks.Count % TraceColors.Length]);
            track.PropertyChanged += (_, args) =>
            {
                if (args.PropertyName is nameof(WaveSignalTrack.Visible) or
                    nameof(WaveSignalTrack.StepStyle)) NotifyChartChanged();
            };
            Tracks.Add(track);
            AcquisitionChanged();
            SelectedTrack = track;
            Status = "已加入观察列表：" + choice.Mapping.SignalName;
            RefreshCaptureCommands();
            NotifyChartChanged();
        }, () => !_closed && !IsObserving && !IsCapturing && SelectedSignal is not null);
        StartObserveCommand = new DelegateCommand(async () => await StartObservationAsync(),
            () => !_closed && !IsIndependentArchive && !IsObserving && !_realTest.IsRunning &&
                _hardware.IsConnected && _hardware.IsEcuCanBitrateApplied &&
                Tracks.Count > 0);
        StopObserveCommand = new DelegateCommand(() => StopObservation(),
            () => !_closed && IsObserving && !IsCapturing);
        PausePreviewCommand = new DelegateCommand(() =>
        {
            IsPreviewPaused = !IsPreviewPaused;
            if (!IsPreviewPaused) NotifyChartChanged();
        }, () => !_closed && IsObserving);
        StartCaptureCommand = new DelegateCommand(async () => await StartCaptureAsync(),
            () => !_closed && !IsIndependentArchive && !IsCapturing && !_realTest.IsRunning &&
                _hardware.IsConnected && _hardware.IsEcuCanBitrateApplied &&
                Tracks.Count is >= 1 and <= 12);
        StopCaptureCommand = new DelegateCommand(async () => await StopCaptureAsync(),
            () => !_closed && IsCapturing && !_acquisitionRunning);
        SaveReferenceCommand = new DelegateCommand(
            async () => await SaveReferenceAsync(),
            () => !_closed && !IsCapturing && !_savingReference && _series is not null &&
                Selected is { IsReference: false, Kind: "Capture" } &&
                ReferenceEquals(_loadedItem, Selected) &&
                !string.IsNullOrWhiteSpace(ReferenceName));
        SaveStandardCommand = new DelegateCommand(async () => await SaveStandardAsync(),
            () => !_closed && !IsCapturing && !_savingReference &&
                SelectedSession is not null && _sessionSeries.Count is >= 1 and <= 12 &&
                CanPublishSelectedCrop && !string.IsNullOrWhiteSpace(ReferenceName));
        ApplyStandardRulesCommand = new DelegateCommand<WaveStandardGroup>(
            async group => await ApplyStandardRulesAsync(group),
            group => !_closed && !IsCapturing && !_savingReference &&
                !IsIndependentArchive && _project.Current is not null && group is not null);
        ReloadAvailableSignals();
    }

    private void RefreshCaptureCommands()
    {
        RaisePropertyChanged(nameof(CaptureState));
        RaisePropertyChanged(nameof(CaptureSignalName));
        RaisePropertyChanged(nameof(DirectCapturePreparationText));
        RaisePropertyChanged(nameof(LiveSourceStatus));
        RaisePropertyChanged(nameof(PauseLabel));
        RaisePropertyChanged(nameof(CaptureDurationLabel));
        RaisePropertyChanged(nameof(ToolUsbStatus));
        RaisePropertyChanged(nameof(AcquisitionStopLabel));
        ReloadSignalsCommand?.RaiseCanExecuteChanged();
        AddSignalCommand?.RaiseCanExecuteChanged();
        RemoveTrackCommand?.RaiseCanExecuteChanged();
        StartObserveCommand?.RaiseCanExecuteChanged();
        StopObserveCommand?.RaiseCanExecuteChanged();
        PausePreviewCommand?.RaiseCanExecuteChanged();
        StartCaptureCommand?.RaiseCanExecuteChanged();
        StopCaptureCommand?.RaiseCanExecuteChanged();
        SaveReferenceCommand?.RaiseCanExecuteChanged();
        SaveStandardCommand?.RaiseCanExecuteChanged();
        ApplyStandardRulesCommand?.RaiseCanExecuteChanged();
        RaisePropertyChanged(nameof(CanManageStandard));
        RefreshAcquisitionCommands();
        if (_dbcReloadPending && !_closed && !IsCapturing && !IsObserving &&
            !_acquisitionRunning)
        {
            _dbcReloadPending = false;
            ReloadAvailableSignals();
        }
    }

    private void CaptureCanBitrateChanged(int bitrate)
    {
        var dispatcher = System.Windows.Application.Current?.Dispatcher;
        dispatcher?.BeginInvoke(new Action(() =>
        {
            if (!_closed) RefreshCaptureCommands();
        }));
    }

    private void CaptureStationChanged(long stationEpoch)
    {
        var dispatcher = System.Windows.Application.Current?.Dispatcher;
        if (dispatcher is null) return;
        dispatcher.BeginInvoke(new Action(() =>
        {
            if (_closed) return;
            if (!_hardware.IsConnected)
            {
                if (IsCapturing) _ = StopCaptureAsync();
                StopObservation();
                Status = "USB 已断开；实时观察停止，记录将保存已有的真实样本。";
            }
            RefreshCaptureCommands();
        }));
    }

    private void ReloadAvailableSignals() => _ = LoadSignalsAsync();

    private async Task LoadSignalsAsync()
    {
        if (_closed || IsObserving || IsCapturing) return;
        var version = Interlocked.Increment(ref _signalRefreshVersion);
        var project = IsIndependentArchive ? null : _project.Current;
        if (project is null)
        {
            AvailableSignals.Clear();
            SelectedSignal = null;
            return;
        }
        try
        {
            var choices = await TestTargetCatalog.LoadAsync(_project, includeAllDbcSignals: true);
            if (_closed || version != _signalRefreshVersion ||
                _project.Current?.ManifestPath != project.ManifestPath) return;
            var previous = SelectedSignal?.Mapping.Name;
            AvailableSignals.Clear();
            foreach (var item in choices.Where(x => x.Mapping.Kind == TestTargetKind.Signal)
                         .GroupBy(x => x.Mapping.Name, StringComparer.OrdinalIgnoreCase)
                         .Select(x => x.First()))
                AvailableSignals.Add(item);
            SelectedSignal = AvailableSignals.FirstOrDefault(x =>
                string.Equals(x.Mapping.Name, previous, StringComparison.OrdinalIgnoreCase))
                ?? AvailableSignals.FirstOrDefault();
            RestoreAcquisitionSignals();
            if (AvailableSignals.Count == 0)
                Status = "当前工程没有可采集的 DBC 信号；请先配置工程 DBC。";
        }
        catch (Exception error)
        {
            if (!_closed && version == _signalRefreshVersion)
                Status = "加载工程 DBC 信号失败：" + error.Message;
        }
    }

    private void OnLiveSignal(string name, TestSignalResult result)
    {
        if (!IsObserving || _closed) return;
        _observations.Enqueue((name, result));
        if (Interlocked.Increment(ref _queuedObservations) > 15000 &&
            _observations.TryDequeue(out _))
        {
            Interlocked.Decrement(ref _queuedObservations);
            Interlocked.Increment(ref _discardedPreviewUpdates);
        }
    }

    private async Task<bool> StartObservationAsync()
    {
        if (_closed || IsObserving) return IsObserving;
        if (_realTest.IsRunning || !_hardware.IsConnected ||
            _project.Current is null || IsIndependentArchive || Tracks.Count == 0)
        {
            Status = IsIndependentArchive
                ? "当前只查看历史记录。采集请切回工程并选择 DBC 信号。"
                : "请打开工程、连接主控并选择 DBC 信号；运行测试时不能启动采集。";
            return false;
        }
        if (!_hardware.IsEcuCanBitrateApplied)
        {
            Status = "ECU CAN 波特率尚未应用，不能记录有效的 ECU CAN 波形。";
            return false;
        }
        try
        {
            await _liveSignals.BindAsync(Tracks.Select(t => t.Choice.Mapping).ToArray());
            if (!_hardware.IsConnected || _realTest.IsRunning)
                throw new InvalidOperationException("准备期间 USB 连接或 TEST 执行状态发生变化。");
            while (_observations.TryDequeue(out _)) { }
            Interlocked.Exchange(ref _queuedObservations, 0);
            Interlocked.Exchange(ref _discardedPreviewUpdates, 0);
            _observedFromUtc = DateTimeOffset.UtcNow;
            foreach (var track in Tracks) track.Reset();
            _liveSignals.SignalReceived += OnLiveSignal;
            IsPreviewPaused = false;
            IsObserving = true;
            IsLiveView = true;
            RaisePropertyChanged(nameof(DisplayMode));
            Status = "开始观察真实 ECU CAN 信号；可以在观察期间开始记录。";
            NotifyChartChanged();
            return true;
        }
        catch (Exception error)
        {
            Status = "不能启动真实观察：" + error.Message;
            return false;
        }
    }

    private void StopObservation(bool preserveStatus = false)
    {
        _liveSignals.SignalReceived -= OnLiveSignal;
        if (!IsObserving) return;
        IsObserving = false;
        IsPreviewPaused = false;
        while (_observations.TryDequeue(out _)) { }
        Interlocked.Exchange(ref _queuedObservations, 0);
        if (!preserveStatus)
            Status = "实时观察已停止。已保存的采集记录不受影响。";
        RefreshCaptureCommands();
    }

    /// <summary>Called by the window's 250ms UI timer. Does no USB I/O and
    /// never generates artificial samples between observed CAN frames.</summary>
    public void PollCapturePreview()
    {
        if (_closed || !IsObserving) return;
        if (_realTest.IsRunning && !_acquisitionRunning)
        {
            if (IsCapturing) _ = StopCaptureAsync();
            StopObservation();
            Status = "真实 TEST 已开始；观察器停止，不重置信号流。";
            return;
        }
        if (!_hardware.IsConnected)
        {
            if (IsCapturing) _ = StopCaptureAsync();
            StopObservation();
            return;
        }
        var byName = Tracks.ToDictionary(t => t.Key, StringComparer.OrdinalIgnoreCase);
        var changedTracks = new HashSet<WaveSignalTrack>();
        var consumed = 0;
        while (consumed++ < 3000 && _observations.TryDequeue(out var item))
        {
            Interlocked.Decrement(ref _queuedObservations);
            if (IsPreviewPaused || !byName.TryGetValue(item.Name, out var track)) continue;
            var observation = item.Result.Observation;
            if (observation?.Value is not { } value)
            {
                track.Mark(item.Result.Status.ToString());
                continue;
            }
            track.Add((observation.Time.Utc - _observedFromUtc).TotalSeconds,
                value, observation.Time.Utc,
                observation.HasGap || item.Result.Status != TestSignalStatus.Valid,
                observation.Time.Quality, deferUi: true);
            changedTracks.Add(track);
        }
        foreach (var track in changedTracks) track.PublishPreview();
        if (!IsPreviewPaused)
        {
            var now = DateTimeOffset.UtcNow;
            foreach (var track in Tracks)
                if (track.LastSampleUtc.HasValue &&
                    now - track.LastSampleUtc.Value > TimeSpan.FromSeconds(5))
                    track.Mark("超过 5 秒无更新");
            if (consumed > 1) NotifyChartChanged();
        }
        if (Interlocked.Read(ref _discardedPreviewUpdates) > 0)
            Status = "实时绘图队列曾溢出，预览可能不完整；请查看归档的采集数据质量。";
    }

    private async Task StartCaptureAsync()
    {
        if (_closed || IsCapturing || Tracks.Count is < 1 or > 12) return;
        if (!IsObserving && !await StartObservationAsync()) return;
        if (IsIndependentArchive || _project.Current is not { } project || !_hardware.IsConnected) return;
        try
        {
            var root = ProjectWavePaths.Root(project.RootDirectory);
            var service = new WaveCaptureService(_liveSignals,
                new WaveEvidenceStore(Path.Combine(root, "evidence")),
                new WaveReferenceRepository(Path.Combine(root, "references", "assets")));
            var duration = _acquisitionRunning || CaptureDurationSeconds == 0
                ? 3600 : CaptureDurationSeconds;
            var ids = new Dictionary<WaveCaptureId, string>();
            try
            {
                foreach (var track in Tracks)
                {
                    var signal = _liveSignals.ResolveSignal(track.Choice.Mapping);
                    var id = await service.StartAsync(signal,
                        new WaveCaptureConfig(TimeSpan.FromSeconds(duration), 200000),
                        CancellationToken.None);
                    ids.Add(id, track.Name);
                }
            }
            catch
            {
                foreach (var id in ids.Keys)
                {
                    try { await service.StopAsync(id, CancellationToken.None); }
                    catch (Exception) { }
                }
                throw;
            }
            _captureService = service;
            _captureIds.Clear();
            foreach (var entry in ids) _captureIds.Add(entry.Key, entry.Value);
            _captureRoot = root;
            _captureManifest = project.ManifestPath;
            _captureStarted = DateTimeOffset.UtcNow;
            _captureTimer = new CancellationTokenSource();
            IsCapturing = true;
            _latestCaptureSessionId = null;
            RaisePropertyChanged(nameof(HasLatestCapture));
            RaisePropertyChanged(nameof(LatestCaptureSessionId));
            LatestCaptureSummary = "正在采集 " + ids.Count + " 路真实信号…";
            Status = "正在记录 " + ids.Count + " 路 ECU 信号。";
            _ = AutoStopAsync(_captureTimer, duration);
        }
        catch (Exception error)
        {
            _captureService = null;
            _captureIds.Clear();
            IsCapturing = false;
            Status = "启动记录失败：" + error.Message;
            if (!_acquisitionRunning)
                StopObservation(preserveStatus: true);
        }
    }

    private async Task AutoStopAsync(CancellationTokenSource timer, int seconds)
    {
        try
        {
            await Task.Delay(TimeSpan.FromSeconds(seconds), timer.Token);
            if (!_closed && ReferenceEquals(_captureTimer, timer)) await StopCaptureAsync();
        }
        catch (OperationCanceledException) { }
    }

    private async Task StopCaptureAsync()
    {
        // A second caller (USB disconnect / run finalizer / timer) must wait
        // for the first saver, not return while evidence is still being written.
        await _captureGate.WaitAsync();
        try
        {
            var service = _captureService;
            if (service is null) return;
            _captureService = null;
            var ids = _captureIds.ToArray();
            _captureIds.Clear();
            var root = _captureRoot;
            var manifest = _captureManifest;
            _captureManifest = null;
            _captureRoot = null;
            var timer = _captureTimer;
            _captureTimer = null;
            timer?.Cancel();
            timer?.Dispose();
            var captureComplete = _acquisitionRunning
                ? _cropRunCompletedNormally
                : _hardware.IsConnected && !_realTest.IsRunning;
            var completed = new List<Guid>();
            Guid? newSessionId = null;
            var names = new List<string>();
            var failures = new List<string>();
            foreach (var (id, name) in ids)
            {
                try
                {
                    var evidence = await service.StopAsync(id, CancellationToken.None);
                    completed.Add(evidence.Evidence.Value);
                    names.Add(name);
                }
                catch (Exception error)
                {
                    failures.Add(name + "：" + error.Message);
                }
            }
            if (completed.Count > 0 && root is not null)
            {
                try
                {
                    newSessionId = SaveSessionIndex(root, _captureStarted, completed, names);
                }
                catch (Exception error)
                {
                    failures.Add("采集记录：" + error.Message);
                }
                if (newSessionId is not null)
                {
                    // A/B is only a recommendation. Sidecar errors must not
                    // turn a successfully recorded ECU waveform into failure.
                    try
                    {
                        await SaveAutomaticCropAsync(root, newSessionId.Value,
                            completed.ToArray(), captureComplete &&
                            completed.Count == ids.Length && failures.Count == 0);
                    }
                    catch (Exception error) when (error is not OutOfMemoryException)
                    {
                        AutoTest.Desktop.Diagnostics.UiExceptionReporter.Record(
                            "Wave automatic crop suggestion", error);
                    }
                }
            }
            _recordedActions.Clear();
            IsCapturing = false;
            if (!_closed)
            {
                _latestCaptureSessionId = newSessionId;
                if (newSessionId is not null && string.IsNullOrWhiteSpace(ReferenceName))
                    ReferenceName = "标准_" + _captureStarted.ToLocalTime()
                        .ToString("yyyyMMdd_HHmmss");
                RaisePropertyChanged(nameof(HasLatestCapture));
                RaisePropertyChanged(nameof(LatestCaptureSessionId));
                LatestCaptureSummary = newSessionId is null
                    ? "采集记录保存失败。" :
                    failures.Count > 0
                        ? "已采集 " + completed.Count + " 路；" +
                            string.Join("；", failures.Take(2))
                        : !captureComplete
                            ? "采集意外中断 · 已保存实际波形"
                            : "采集结束 · " + completed.Count + " 路波形";
                Status = newSessionId is null
                    ? "采集记录保存失败：" + string.Join("；", failures.Take(2))
                    : !captureComplete
                        ? "采集被中断，现有数据已保存；请核对波形完整性。"
                        : "采集完成。请调整 A/B，保存标准波形。";
                if (_project.Current?.ManifestPath == manifest)
                {
                    // Select the real session that was just persisted, rather
                    // than forcing the engineer to search historical records.
                    _selectRecordedSession = newSessionId;
                    Refresh();
                }
            }
        }
        finally
        {
            IsCapturing = false;
            // Manual capture completes its live observation before showing
            // the crop/standard panel. Automated TEST capture owns its cleanup.
            if (!_acquisitionRunning)
                StopObservation(preserveStatus: true);
            _captureGate.Release();
        }
    }

    private static double ReadStandardNumber(string value, string label)
    {
        if (!double.TryParse(value, NumberStyles.Float,
            CultureInfo.InvariantCulture, out var parsed) || !double.IsFinite(parsed))
            throw new ArgumentException(label + "必须填写有效数字（小数点使用 .）。");
        return parsed;
    }

    private WaveComparisonConfig ReadStandardComparison()
    {
        var config = new WaveComparisonConfig(
            ReadStandardNumber(AbsoluteToleranceText, "允许绝对偏差"),
            ReadStandardNumber(StandardRelativeToleranceText, "允许相对偏差"),
            ReadStandardNumber(MinimumCoverageText, "最低有效覆盖率"),
            ReadStandardNumber(StandardMinimumPassRatioText, "最低合格时间比例"),
            ReadStandardNumber(StandardMaximumShiftText, "最大时间偏移"),
            1.6,
            ReadStandardNumber(StandardMaximumOutsideText, "允许超差持续时间"),
            0)
        {
            InterpolationMode = SelectedCompareMode.Mode,
            RequireSynchronizedHardwareTime = false
        };
        if (config.ValidateThresholds() is { } issue)
            throw new ArgumentException("波形比较条件不合法：" + issue);
        return config;
    }

    private async Task ApplyStandardRulesAsync(WaveStandardGroup? group)
    {
        if (group is null || _closed || _savingReference || IsCapturing ||
            IsIndependentArchive || _project.Current is null) return;
        _savingReference = true;
        RefreshCaptureCommands();
        try
        {
            var config = ReadStandardComparison();
            var review = "即将为已保存的真实标准「" + group.Name +
                "」建立 TEST 判定配置。" + Environment.NewLine +
                "绝对偏差：" + AbsoluteToleranceText +
                "，相对偏差：" + StandardRelativeToleranceText +
                Environment.NewLine +
                "覆盖率：" + MinimumCoverageText +
                "，合格时间比例：" + StandardMinimumPassRatioText +
                Environment.NewLine +
                "最大时间偏移：" + StandardMaximumShiftText +
                " 秒；最大超差持续：" + StandardMaximumOutsideText +
                " 秒。" + Environment.NewLine +
                "参考波形不会被改写。确认应用这些判据？";
            if (ConfirmApplyStandardRules?.Invoke(review) != true)
            {
                StandardPublicationStatus = "已取消判据发布；标准波形保持不变。";
                return;
            }
            StandardPublicationStatus = "正在核验已有真实标准，并更新 TEST 判定配置…";
            var profileNames = await WaveStandardAuthoringService.ApplyRulesAsync(
                _project, group, config);
            if (_closed) return;
            StandardPublicationStatus = "标准“" + group.Name + "”已绑定 " +
                profileNames.Count + " 项 TEST 判定配置：" +
                string.Join("、", profileNames.Take(4)) +
                (profileNames.Count > 4 ? "…" : "") +
                "。参考证据未改变，判据按本次确认重新冻结。";
            Refresh();
        }
        catch (Exception error) when (error is not OutOfMemoryException)
        {
            if (!_closed) StandardPublicationStatus =
                "TEST 判定配置未发布完成：" + error.Message;
        }
        finally
        {
            _savingReference = false;
            RefreshCaptureCommands();
        }
    }

    private async Task SaveStandardAsync()
    {
        if (_closed || IsCapturing || _savingReference || SelectedSession is null ||
            _sessionSeries.Count is < 1 or > 12 || !CanPublishSelectedCrop ||
            string.IsNullOrWhiteSpace(ReferenceName))
            return;
        if (IsIndependentArchive || _project.Current is null)
        {
            StandardPublicationStatus = "建立工程 TEST 标准需要打开当前 ECU 工程。";
            return;
        }
        _savingReference = true;
        SaveStandardCommand.RaiseCanExecuteChanged();
        try
        {
            var name = ReferenceName.Trim();
            // Standard reference uses the confirmed common crop window.
            // Full immutable capture remains in the session evidence store.
            var selectedCrop = _currentCrop ??
                throw new InvalidDataException("本次尚未确定有效波形区间。");
            var sources = WaveCropAnalysis.ForStandard(_sessionSeries,
                selectedCrop.StartSeconds!.Value, selectedCrop.EndSeconds!.Value);
            var identity = WaveSourceIdentity;
            StandardPublicationStatus = "正在保存标准波形…";
            var standard = await WaveStandardAuthoringService.SaveReferenceOnlyAsync(
                _project, name, sources);
            if (_closed || WaveSourceIdentity != identity) return;
            StandardPublicationStatus = "已保存标准波形：“" +
                standard.Name + "”。";
            Status = StandardPublicationStatus;
            if (!Standards.Any(x => string.Equals(x.Name, standard.Name,
                StringComparison.OrdinalIgnoreCase)))
                Standards.Add(standard);
            // The new standard must immediately be previewable. Adding only
            // its group left "查看" with no matching WaveItem until Refresh.
            foreach (var channel in standard.Channels)
            {
                var entry = channel;
                var id = entry.Reference.Asset.Id.Value;
                if (!References.Any(x => x.Reference.Asset.Id.Value == id))
                    References.Add(entry);
                if (!Items.Any(x => x.IsReference && x.Id == id))
                    Items.Add(new WaveItem(entry.Name,
                        "参考 · " + entry.Signal.SignalName + " · " +
                        entry.CreatedUtc.ToLocalTime().ToString("yyyy-MM-dd HH:mm"),
                        id, true, entry, "Reference"));
            }
            // Keep the saved name visible for immediate confirmation.
            // Keep the acquired waveform on screen. Refreshing the whole
            // workbench here would erase the crop the engineer just checked.
            RefreshCaptureCommands();
        }
        catch (Exception error) when (error is not OutOfMemoryException)
        {
            if (!_closed)
            {
                StandardPublicationStatus = "标准建立未完成：" + error.Message;
            }
        }
        finally
        {
            _savingReference = false;
            SaveStandardCommand.RaiseCanExecuteChanged();
        }
    }

    private async Task SaveReferenceAsync()
    {
        if (_closed || IsCapturing || _savingReference || _series is null ||
            Selected is not { IsReference: false, Kind: "Capture" } ||
            string.IsNullOrWhiteSpace(ReferenceName) || WaveSourceRoot is null) return;
        var selected = Selected;
        var series = _series;
        var name = ReferenceName.Trim();
        var root = WaveSourceRoot!;
        var sourceIdentity = WaveSourceIdentity;
        _savingReference = true;
        SaveReferenceCommand.RaiseCanExecuteChanged();
        Status = "正在检查时间质量并保存真实参考波形…";
        try
        {
            var saved = await Task.Run(() =>
                new WaveReferenceCatalog(Path.Combine(root, "references")).Save(name, series));
            if (_closed || WaveSourceIdentity != sourceIdentity) return;
            Status = "已保存真实参考波形：" + saved.Name +
                "。不会自动成为生产测试标准。";
            if (Selected == selected && ReferenceName.Trim() == name)
                ReferenceName = "";
            Refresh();
        }
        catch (Exception error)
        {
            if (!_closed) Status = "保存参考失败：" + error.Message;
        }
        finally
        {
            _savingReference = false;
            SaveReferenceCommand.RaiseCanExecuteChanged();
        }
    }

    public async Task PrepareForToolCloseAsync()
    {
        await StopAcquisitionBeforeClosingAsync();
        if (IsCapturing) await StopCaptureAsync();
        // Another user-triggered stop may already be finalizing the evidence.
        var deadline = DateTimeOffset.UtcNow.AddSeconds(20);
        while (IsCapturing && DateTimeOffset.UtcNow < deadline)
            await Task.Delay(60);
        if (IsCapturing)
            throw new TimeoutException("真实采集证据仍在保存，不能释放工具 USB。");
        StopObservation();
        // Crop cursor edits are queued separately from immutable sample
        // evidence. Flush their latest persisted position before the window
        // closes, or a last-second A/B adjustment may disappear on reopen.
        await FlushCropWritesAsync();
    }

    private void AbortCaptureForProjectChange()
    {
        if (_acquisitionRunning) _realTest.RequestStop();
        if (IsCapturing && !_acquisitionRunning) _ = StopCaptureAsync();
        StopObservation();
        Tracks.Clear();
        SelectedTrack = null;
        _sessionSeries.Clear();
        Sessions.Clear();
        SelectedSession = null;
        SelectedReference = null;
        _latestCaptureSessionId = null;
        RaisePropertyChanged(nameof(HasLatestCapture));
        RaisePropertyChanged(nameof(LatestCaptureSessionId));
        LatestCaptureSummary = "本次尚未采集波形。";
    }

    private void AbortCaptureForWindowClose()
    {
        _hardware.ConnectionChanged -= CaptureStationChanged;
        _hardware.EcuCanBitrateSelectionChanged -= CaptureCanBitrateChanged;
        StopObservation();
        if (IsCapturing) _ = StopCaptureAsync();
    }
}
