using System.Collections.ObjectModel;
using System.ComponentModel;
using System.IO;
using System.Windows.Threading;
using AutoTest.Desktop.Projects;
using AutoTest.Desktop.Testing;
using AutoTest.Testing.Authoring;
using Prism.Commands;
using Prism.Mvvm;

namespace AutoTest.Desktop.Shell;

/// <summary>Editable engineering stimulus action. Its small, named fields are
/// not a second TEST language; the compiler maps each action to a real step.</summary>
public sealed class WaveStimulusRow : BindableBase
{
    private string _kind = "Wait";
    private string _target = "";
    private string _data = "00 00 00 00 00 00 00 00";
    private string _milliseconds = "1000";
    private bool _extended;

    public string Kind
    {
        get => _kind;
        set
        {
            if (!SetProperty(ref _kind, value)) return;
            if (value is "CanOnce" or "CanPeriodic" &&
                !_target.StartsWith("0x", StringComparison.OrdinalIgnoreCase))
                Target = "0x123";
            else if (value == "KeyHold" && !_target.StartsWith('K'))
                Target = "K1";
            RaisePropertyChanged(nameof(HasTarget));
            RaisePropertyChanged(nameof(HasData));
            RaisePropertyChanged(nameof(HasTime));
            RaisePropertyChanged(nameof(HasFrameFormat));
            RaisePropertyChanged(nameof(TargetHint));
            RaisePropertyChanged(nameof(TimeHint));
        }
    }
    public string Target { get => _target; set => SetProperty(ref _target, value ?? ""); }
    public string Data { get => _data; set => SetProperty(ref _data, value ?? ""); }
    public string Milliseconds
    {
        get => _milliseconds;
        set => SetProperty(ref _milliseconds, value ?? "");
    }
    public bool Extended { get => _extended; set => SetProperty(ref _extended, value); }
    public bool HasTarget => Kind is "CanOnce" or "CanPeriodic" or "KeyHold";
    public bool HasData => Kind is "CanOnce" or "CanPeriodic";
    public bool HasFrameFormat => HasData;
    public bool HasTime => Kind is "CanPeriodic" or "KeyHold" or "Wait";
    public string TargetHint => Kind == "KeyHold" ? "K1,K2…" : "CAN ID 0x...";
    public string TimeHint => Kind switch
    {
        "CanPeriodic" => "周期 ms",
        "KeyHold" => "保持 ms",
        _ => "等待 ms"
    };
    public WaveStimulusStepData Snapshot() =>
        new(Kind, Target, Data, Milliseconds, Extended);
    public static WaveStimulusRow From(WaveStimulusStepData data) => new()
    {
        Kind = data.Kind, Target = data.Target, Data = data.Data,
        Milliseconds = data.Milliseconds, Extended = data.Extended
    };
}

/// <summary>
/// Engineer can create a reference wave without editing a production TEST.
/// This is a project-local set of small stimulus recipes, executed by the
/// existing real TEST gate under the same shared USB connection.
/// </summary>
public sealed partial class WaveWorkbenchViewModel
{
    private readonly DispatcherTimer _acquisitionSaveTimer = new()
    {
        Interval = TimeSpan.FromMilliseconds(550)
    };
    private bool _loadingAcquisition;
    private bool _acquisitionRunning;
    private CancellationTokenSource? _acquisitionStop;
    private TestDocument? _preparedAcquisition;
    private string _preparedAcquisitionConsent = "";
    private long _preparedAcquisitionEpoch;
    private string? _preparedAcquisitionProject;
    private string[] _preparedAcquisitionSignals = [];
    private WaveStimulusRecipe? _selectedAcquisitionRecipe;
    private string _acquisitionName = "标准波形采集";
    private string _acquisitionStatus = "选择要采集的信号，编辑刺激动作，然后采集。";
    private string _acquisitionConfirmation = "";

    public ObservableCollection<WaveStimulusRecipe> AcquisitionRecipes { get; } = new();
    public ObservableCollection<WaveStimulusRow> AcquisitionActions { get; } = new();

    public WaveStimulusRecipe? SelectedAcquisitionRecipe
    {
        get => _selectedAcquisitionRecipe;
        set
        {
            if (ReferenceEquals(_selectedAcquisitionRecipe, value) || _acquisitionRunning)
                return;
            if (!_loadingAcquisition) PersistAcquisition();
            if (!SetProperty(ref _selectedAcquisitionRecipe, value)) return;
            LoadSelectedAcquisition();
        }
    }
    public string AcquisitionName
    {
        get => _acquisitionName;
        set
        {
            if (SetProperty(ref _acquisitionName, value ?? ""))
                AcquisitionChanged();
        }
    }
    public string AcquisitionStatus
    {
        get => _acquisitionStatus;
        private set => SetProperty(ref _acquisitionStatus, value);
    }
    public string AcquisitionConsent
    {
        get => _acquisitionConfirmation;
        set
        {
            if (SetProperty(ref _acquisitionConfirmation, value ?? ""))
                RunAcquisitionCommand?.RaiseCanExecuteChanged();
        }
    }
    public string PreparedAcquisitionConsent
    {
        get => _preparedAcquisitionConsent;
        private set => SetProperty(ref _preparedAcquisitionConsent, value);
    }
    public bool IsAcquisitionRunning => _acquisitionRunning;
    public bool CanEditAcquisition => !_acquisitionRunning && !_closed &&
        !IsObserving && !IsCapturing && !IsIndependentArchive &&
        _project.Current is not null;

    public DelegateCommand NewAcquisitionCommand { get; private set; } = null!;
    public DelegateCommand SaveAcquisitionCommand { get; private set; } = null!;
    public DelegateCommand<WaveStimulusRow> RemoveAcquisitionStepCommand { get; private set; } = null!;
    public DelegateCommand<WaveStimulusRow> MoveAcquisitionStepUpCommand { get; private set; } = null!;
    public DelegateCommand<WaveStimulusRow> MoveAcquisitionStepDownCommand { get; private set; } = null!;
    public DelegateCommand PrepareAcquisitionCommand { get; private set; } = null!;
    public DelegateCommand RunAcquisitionCommand { get; private set; } = null!;
    public DelegateCommand StopAcquisitionCommand { get; private set; } = null!;

    private void InitializeAcquisition()
    {
        _acquisitionSaveTimer.Tick += (_, _) =>
        {
            _acquisitionSaveTimer.Stop();
            PersistAcquisition();
        };
        NewAcquisitionCommand = new DelegateCommand(NewAcquisition,
            () => CanEditAcquisition);
        SaveAcquisitionCommand = new DelegateCommand(PersistAcquisition,
            () => CanEditAcquisition && SelectedAcquisitionRecipe is not null);
        RemoveAcquisitionStepCommand = new DelegateCommand<WaveStimulusRow>(
            row => { if (!CanEditAcquisition || row is null) return;
                DetachAcquisitionRow(row); AcquisitionActions.Remove(row);
                AcquisitionChanged();
            });
        MoveAcquisitionStepUpCommand = new DelegateCommand<WaveStimulusRow>(
            row => MoveAcquisitionStep(row, -1));
        MoveAcquisitionStepDownCommand = new DelegateCommand<WaveStimulusRow>(
            row => MoveAcquisitionStep(row, 1));
        PrepareAcquisitionCommand = new DelegateCommand(PrepareAcquisition,
            CanPrepareAcquisition);
        RunAcquisitionCommand = new DelegateCommand(
            async () => await RunAcquisitionAsync(), CanRunAcquisition);
        StopAcquisitionCommand = new DelegateCommand(() =>
        {
            _acquisitionStop?.Cancel();
            _realTest.RequestStop();
            AcquisitionStatus = "正在停止刺激流程；已接收的数据将保存为真实记录。";
        }, () => _acquisitionRunning);
        LoadAcquisitionRecipes();
    }

    public void AddAcquisitionStep(string kind)
    {
        if (!CanEditAcquisition) return;
        if (AcquisitionActions.Count >= 100)
        {
            AcquisitionStatus = "一个采集方案最多 100 个动作。";
            return;
        }
        if (SelectedAcquisitionRecipe is null) NewAcquisition();
        var row = new WaveStimulusRow { Kind = kind };
        AttachAcquisitionRow(row);
        AcquisitionActions.Add(row);
        AcquisitionChanged();
    }

    private void MoveAcquisitionStep(WaveStimulusRow? row, int distance)
    {
        if (!CanEditAcquisition || row is null) return;
        var index = AcquisitionActions.IndexOf(row);
        var target = index + distance;
        if (index < 0 || target < 0 || target >= AcquisitionActions.Count) return;
        AcquisitionActions.Move(index, target);
        AcquisitionChanged();
    }
    private void AttachAcquisitionRow(WaveStimulusRow row) =>
        row.PropertyChanged += AcquisitionRowChanged;
    private void DetachAcquisitionRow(WaveStimulusRow row) =>
        row.PropertyChanged -= AcquisitionRowChanged;
    private void AcquisitionRowChanged(object? sender, PropertyChangedEventArgs e) =>
        AcquisitionChanged();

    private void AcquisitionChanged()
    {
        if (_loadingAcquisition || _acquisitionRunning) return;
        ClearAcquisitionApproval();
        _acquisitionSaveTimer.Stop();
        _acquisitionSaveTimer.Start();
    }
    private void ClearAcquisitionApproval()
    {
        _preparedAcquisition = null;
        _preparedAcquisitionEpoch = 0;
        _preparedAcquisitionProject = null;
        _preparedAcquisitionSignals = [];
        PreparedAcquisitionConsent = "";
        AcquisitionConsent = "";
        RefreshAcquisitionCommands();
    }
    private void RefreshAcquisitionCommands()
    {
        RaisePropertyChanged(nameof(CanEditAcquisition));
        RaisePropertyChanged(nameof(IsAcquisitionRunning));
        NewAcquisitionCommand?.RaiseCanExecuteChanged();
        SaveAcquisitionCommand?.RaiseCanExecuteChanged();
        PrepareAcquisitionCommand?.RaiseCanExecuteChanged();
        RunAcquisitionCommand?.RaiseCanExecuteChanged();
        StopAcquisitionCommand?.RaiseCanExecuteChanged();
    }
    private void LoadAcquisitionRecipes()
    {
        _acquisitionSaveTimer.Stop();
        _loadingAcquisition = true;
        try
        {
            foreach (var row in AcquisitionActions) DetachAcquisitionRow(row);
            AcquisitionActions.Clear();
            AcquisitionRecipes.Clear();
            _selectedAcquisitionRecipe = null;
            RaisePropertyChanged(nameof(SelectedAcquisitionRecipe));
            ClearAcquisitionApproval();
            if (_project.Current is null || IsIndependentArchive) return;
            var root = ProjectWavePaths.Root(_project.Current.RootDirectory);
            var saved = WaveStimulusRecipeStore.Load(root);
            foreach (var recipe in saved) AcquisitionRecipes.Add(recipe);
            if (AcquisitionRecipes.Count == 0)
                AcquisitionRecipes.Add(new WaveStimulusRecipe(Guid.NewGuid(),
                    "标准波形采集", [], []));
            SelectedAcquisitionRecipe = AcquisitionRecipes[0];
        }
        catch (Exception error) when (error is IOException or InvalidDataException or
            UnauthorizedAccessException or System.Text.Json.JsonException)
        {
            AcquisitionStatus = "采集方案读取失败：" + error.Message;
        }
        finally
        {
            _loadingAcquisition = false;
            RefreshAcquisitionCommands();
        }
    }
    private void LoadSelectedAcquisition()
    {
        _loadingAcquisition = true;
        try
        {
            foreach (var row in AcquisitionActions) DetachAcquisitionRow(row);
            AcquisitionActions.Clear();
            AcquisitionName = SelectedAcquisitionRecipe?.Name ?? "标准波形采集";
            foreach (var step in SelectedAcquisitionRecipe?.Steps ?? [])
            {
                var row = WaveStimulusRow.From(step);
                AttachAcquisitionRow(row);
                AcquisitionActions.Add(row);
            }
            ClearAcquisitionApproval();
            // Switching recipes must not silently accumulate old signals.
            if (!IsObserving && !IsCapturing)
            {
                Tracks.Clear();
                SelectedTrack = null;
            }
            RestoreAcquisitionSignals();
        }
        finally { _loadingAcquisition = false; }
    }
    private void RestoreAcquisitionSignals()
    {
        if (SelectedAcquisitionRecipe is not { } recipe || IsObserving || IsCapturing)
            return;
        if (AvailableSignals.Count == 0) return;
        foreach (var signal in recipe.Signals)
        {
            if (Tracks.Any(t => string.Equals(t.Key, signal,
                StringComparison.OrdinalIgnoreCase))) continue;
            var choice = AvailableSignals.FirstOrDefault(x =>
                string.Equals(x.Mapping.Name, signal, StringComparison.OrdinalIgnoreCase));
            if (choice is null) continue;
            SelectedSignal = choice;
            if (AddSignalCommand.CanExecute()) AddSignalCommand.Execute();
        }
    }
    private void NewAcquisition()
    {
        if (!CanEditAcquisition) return;
        PersistAcquisition();
        if (AcquisitionRecipes.Count >= 64)
        {
            AcquisitionStatus = "当前工程最多保存 64 个采集方案。";
            return;
        }
        var name = "采集方案 " + (AcquisitionRecipes.Count + 1);
        var recipe = new WaveStimulusRecipe(Guid.NewGuid(), name, [], []);
        AcquisitionRecipes.Add(recipe);
        SelectedAcquisitionRecipe = recipe;
        AcquisitionChanged();
    }
    private void PersistAcquisition()
    {
        if (_loadingAcquisition || _acquisitionRunning ||
            IsIndependentArchive || _project.Current is null ||
            SelectedAcquisitionRecipe is not { } selected) return;
        try
        {
            var name = AcquisitionName.Trim();
            if (name.Length is < 1 or > 80)
                throw new InvalidDataException("采集方案名称需在 1～80 字符之间。");
            var replacement = selected with
            {
                Name = name,
                Steps = AcquisitionActions.Select(x => x.Snapshot()).ToArray(),
                Signals = Tracks.Select(x => x.Key).ToArray()
            };
            var index = AcquisitionRecipes.IndexOf(selected);
            if (index < 0) return;
            var recipes = AcquisitionRecipes.ToArray();
            recipes[index] = replacement;
            WaveStimulusRecipeStore.Save(
                ProjectWavePaths.Root(_project.Current.RootDirectory), recipes);
            _selectedAcquisitionRecipe = replacement;
            AcquisitionRecipes[index] = replacement;
            RaisePropertyChanged(nameof(SelectedAcquisitionRecipe));
            AcquisitionStatus = "采集方案已保存。";
        }
        catch (Exception error) when (error is IOException or InvalidDataException or
            UnauthorizedAccessException)
        {
            AcquisitionStatus = "保存采集方案失败：" + error.Message;
        }
    }
    private bool CanPrepareAcquisition() =>
        CanEditAcquisition && SelectedAcquisitionRecipe is not null &&
        AcquisitionActions.Count > 0 && Tracks.Count > 0 &&
        _hardware.IsConnected && !_realTest.IsRunning && !IsCapturing &&
        _hardware.IsEcuCanBitrateApplied;
    private bool CanRunAcquisition() =>
        CanPrepareAcquisition() && _preparedAcquisition is not null &&
        _preparedAcquisitionEpoch == _hardware.CurrentStationEpoch &&
        _preparedAcquisitionProject == _project.Current?.ManifestPath &&
        AcquisitionConsent == PreparedAcquisitionConsent;

    private void PrepareAcquisition()
    {
        if (!CanPrepareAcquisition()) return;
        _acquisitionSaveTimer.Stop();
        PersistAcquisition();
        ClearAcquisitionApproval();
        try
        {
            var recipe = SelectedAcquisitionRecipe ??
                throw new InvalidDataException("没有采集方案。");
            var program = WaveStimulusRecipeCompiler.Compile(recipe);
            var plan = _realTest.Prepare(program);
            if (!plan.Diagnostics.IsEmpty)
                throw new InvalidDataException(string.Join("；", plan.Diagnostics.Take(4)));
            _preparedAcquisition = program;
            _preparedAcquisitionEpoch = _hardware.CurrentStationEpoch;
            _preparedAcquisitionProject = _project.Current?.ManifestPath;
            _preparedAcquisitionSignals = Tracks.Select(x => x.Key).ToArray();
            PreparedAcquisitionConsent = RealTestWorkbenchService.ExpectedApproval(plan);
            AcquisitionStatus = "刺激动作已准备。核对 ECU 后输入执行授权，即可采集真实波形。";
        }
        catch (Exception error) when (error is InvalidDataException or IOException or
            ArgumentException or FormatException or InvalidOperationException)
        {
            AcquisitionStatus = "采集方案有问题：" + error.Message;
        }
        RefreshAcquisitionCommands();
    }

    private async Task RunAcquisitionAsync()
    {
        if (!CanRunAcquisition()) return;
        var program = _preparedAcquisition!;
        var consent = PreparedAcquisitionConsent;
        var signalKeys = _preparedAcquisitionSignals;
        if (!signalKeys.SequenceEqual(Tracks.Select(x => x.Key),
            StringComparer.OrdinalIgnoreCase))
        {
            ClearAcquisitionApproval();
            AcquisitionStatus = "观察信号已变化；请重新准备采集。";
            return;
        }
        _acquisitionRunning = true;
        _acquisitionStop = new CancellationTokenSource();
        RefreshAcquisitionCommands();
        try
        {
            // The recorded waveform is a candidate, not an automatically
            // accepted standard. Pre-fill its human name for later review.
            ReferenceName = AcquisitionName.Trim();
            // Capture/subscribe first, then stimulate the DUT on the SAME
            // host-owned WinUSB station through its existing TEST run gate.
            await StartCaptureAsync();
            if (!IsCapturing)
                throw new IOException("真实波形采集没有启动：" + Status);
            AcquisitionStatus = "正在执行刺激动作，同时记录 " +
                signalKeys.Length + " 路真实信号。";
            if (_acquisitionStop.IsCancellationRequested)
                throw new OperationCanceledException("采集动作已停止。");
            var result = await _realTest.ExecuteAsync(program, consent,
                _acquisitionStop.Token);
            AcquisitionStatus = "动作执行结束（" + result.Verdict +
                "）。正在保存真实波形；请检查后再确认标准。";
        }
        catch (Exception error) when (error is not OutOfMemoryException)
        {
            AcquisitionStatus = "刺激过程未正常结束：" + error.Message +
                "；已采样的证据仍会尝试保存。";
        }
        finally
        {
            try { if (IsCapturing) await StopCaptureAsync(); }
            catch (Exception error) when (error is not OutOfMemoryException)
            {
                AcquisitionStatus += "；波形保存失败：" + error.Message;
            }
            _acquisitionRunning = false;
            _acquisitionStop?.Dispose();
            _acquisitionStop = null;
            ClearAcquisitionApproval();
            RefreshCaptureCommands();
        }
    }

    private async Task StopAcquisitionBeforeClosingAsync()
    {
        if (!_acquisitionRunning) return;
        _acquisitionStop?.Cancel();
        _realTest.RequestStop();
        var deadline = DateTimeOffset.UtcNow.AddSeconds(20);
        while (_acquisitionRunning && DateTimeOffset.UtcNow < deadline)
            await Task.Delay(70);
        if (_acquisitionRunning)
            throw new TimeoutException("采集刺激仍在执行，不能提前关闭波形工作台。");
    }
}
