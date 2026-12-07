using System.Collections.ObjectModel;
using System.ComponentModel;
using System.IO;
using System.Windows.Threading;
using AutoTest.Desktop.Projects;
using AutoTest.Desktop.Testing;
using AutoTest.Testing.Authoring;
using AutoTest.Testing.Runtime;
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
    private Guid? _dbcAssetId;
    private uint? _dbcMessageId;
    private string? _dbcMessageTitle;

    public Guid? DbcAssetId { get => _dbcAssetId; set => SetProperty(ref _dbcAssetId, value); }
    public uint? DbcMessageId { get => _dbcMessageId; set => SetProperty(ref _dbcMessageId, value); }
    public string? DbcMessageTitle
    {
        get => _dbcMessageTitle;
        set
        {
            if (SetProperty(ref _dbcMessageTitle, value))
                RaisePropertyChanged(nameof(DbcAssistLabel));
        }
    }
    public string DbcAssistLabel => string.IsNullOrWhiteSpace(DbcMessageTitle)
        ? "引用 DBC…" : "DBC · " + DbcMessageTitle;

    public string Kind
    {
        get => _kind;
        set
        {
            if (!SetProperty(ref _kind, value)) return;
            if (value is "CanOnce" or "CanPeriodic" &&
                !_target.StartsWith("0x", StringComparison.OrdinalIgnoreCase))
                Target = "";
            else if (value == "KeyHold" && !_target.StartsWith('K'))
                Target = "K1";
            if (value is not ("CanOnce" or "CanPeriodic"))
                ClearDbcSource();
            RaisePropertyChanged(nameof(HasTarget));
            RaisePropertyChanged(nameof(HasData));
            RaisePropertyChanged(nameof(HasTime));
            RaisePropertyChanged(nameof(HasFrameFormat));
            RaisePropertyChanged(nameof(HasRawTarget));
            RaisePropertyChanged(nameof(HasParameters));
            RaisePropertyChanged(nameof(TargetHint));
            RaisePropertyChanged(nameof(TimeHint));
            RaisePropertyChanged(nameof(ActionSummary));
        }
    }
    // Direct byte or CAN-ID edits supersede any remembered DBC editing source.
    private void ClearDbcSource()
    {
        DbcAssetId = null;
        DbcMessageId = null;
        DbcMessageTitle = null;
    }
    public string Target
    {
        get => _target;
        set
        {
            if (SetProperty(ref _target, value ?? ""))
            {
                ClearDbcSource();
                RaisePropertyChanged(nameof(ActionSummary));
            }
        }
    }
    public string Data
    {
        get => _data;
        set { if (SetProperty(ref _data, value ?? "")) ClearDbcSource(); }
    }
    public string Milliseconds
    {
        get => _milliseconds;
        set
        {
            if (SetProperty(ref _milliseconds, value ?? ""))
                RaisePropertyChanged(nameof(ActionSummary));
        }
    }
    public bool Extended
    {
        get => _extended;
        set { if (SetProperty(ref _extended, value)) ClearDbcSource(); }
    }
    public bool HasTarget => Kind is "CanOnce" or "CanPeriodic" or "KeyHold";
    public bool HasRawTarget => Kind is "CanOnce" or "CanPeriodic";
    public bool HasParameters => Kind is "CanOnce" or "CanPeriodic" or "KeyHold" or "Wait";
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
    // Concise read-only description shown until the user chooses to edit.
    // Actual typed fields remain the sole source for execution and persistence.
    public string ActionSummary => Kind switch
    {
        "KeyHold" => "KEY " + (string.IsNullOrWhiteSpace(Target) ? "未选择" : Target) +
            " · 保持 " + Milliseconds + " ms",
        "KeyRelease" => "释放全部 KEY",
        "CanOnce" => "CAN 单发 · " + (string.IsNullOrWhiteSpace(Target) ? "未设置 ID" : Target),
        "CanPeriodic" => "周期 CAN · " + (string.IsNullOrWhiteSpace(Target) ? "未设置 ID" : Target) +
            " / " + Milliseconds + " ms",
        "Wait" => "等待 " + Milliseconds + " ms",
        "IgnOn" => "IGN ON",
        "IgnOff" => "IGN OFF",
        "StopCan" => "停止周期 CAN",
        _ => Kind
    };
    public WaveStimulusStepData Snapshot() =>
        new(Kind, Target, Data, Milliseconds, Extended,
            DbcAssetId, DbcMessageId, DbcMessageTitle);
    public static WaveStimulusRow From(WaveStimulusStepData data) => new()
    {
        Kind = data.Kind, Target = data.Target, Data = data.Data,
        Milliseconds = data.Milliseconds, Extended = data.Extended,
        DbcAssetId = data.DbcAssetId, DbcMessageId = data.DbcMessageId,
        DbcMessageTitle = data.DbcMessageTitle
    };
}

/// <summary>
/// Stable UI item. WPF selects this object by ID; saving a recipe changes its
/// name in place and never replaces the ComboBox's currently selected item.
/// </summary>
public sealed class WaveRecipeChoice : BindableBase
{
    public Guid Id { get; }
    private string _name;

    public WaveRecipeChoice(Guid id, string name)
    {
        Id = id;
        _name = name;
    }

    public string Name
    {
        get => _name;
        set => SetProperty(ref _name, value);
    }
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
    private bool _acquisitionSaveFailed;
    private CancellationTokenSource? _acquisitionStop;
    private TaskCompletionSource<bool>? _finishCaptureRequested;
    private bool _acquisitionActionsComplete;
    private bool _captureEndedUnexpectedly;
    private int _responseTailSeconds;
    public IReadOnlyList<WaveTimeChoice> ResponseTailChoices { get; } =
    [
        new(0, "手动结束（推荐）"),
        new(3, "动作后 3 秒"),
        new(5, "动作后 5 秒"),
        new(10, "动作后 10 秒"),
        new(20, "动作后 20 秒"),
        new(30, "动作后 30 秒"),
        new(60, "动作后 60 秒"),
        new(120, "动作后 120 秒"),
        new(300, "动作后 300 秒")
    ];
    public WaveTimeChoice SelectedResponseTail
    {
        get => ResponseTailChoices.First(x => x.Seconds == _responseTailSeconds);
        set
        {
            if (value is null || value.Seconds == _responseTailSeconds ||
                !CanEditAcquisition) return;
            _responseTailSeconds = value.Seconds;
            RaisePropertyChanged(nameof(SelectedResponseTail));
            RaisePropertyChanged(nameof(ResponseEndDescription));
            AcquisitionChanged();
        }
    }
    public string ResponseEndDescription => _responseTailSeconds == 0
        ? "动作执行完后仍会记录，看到完整响应再点结束采集。"
        : "动作完成后继续记录 " + _responseTailSeconds +
            " 秒；也可以提前手动结束。";
    public bool AreStimulusActionsComplete => _acquisitionActionsComplete;
    public string AcquisitionStopLabel => _acquisitionActionsComplete
        ? "结束采集并保存" : "中止动作并保存已采数据";
    private readonly Dictionary<Guid, WaveStimulusRecipe> _recipesById = new();
    private WaveStimulusRecipe? _selectedAcquisitionRecipe;
    private string _acquisitionName = "标准波形采集";
    private string _acquisitionStatus = "配置一条信号及动作，开始记录，动作完成后手动结束。";

    /// <summary>One visible preflight reason matching the actual run gate.</summary>
    public string CapturePreparationText
    {
        get
        {
            if (_acquisitionRunning) return _acquisitionActionsComplete
                ? "采集仍在继续，确认 ECU 响应完整后结束并保存。"
                : "正在执行采集动作，同时记录 ECU 实际响应。";
            if (IsCapturing) return "正在记录信号；请先结束本次记录。";
            if (IsIndependentArchive) return "当前是独立记录目录；切回工程才能采集。";
            if (_project.Current is null) return "请先打开 ECU 工程。";
            if (SelectedAcquisitionRecipe is null) return "请先选择采集方案。";
            if (Tracks.Count != 1) return "请先选择一条采集信号。";
            if (AcquisitionActions.Count == 0) return "请先添加至少 1 个采集动作。";
            if (_acquisitionSaveFailed) return "采集方案保存失败，请检查下方提示。";
            if (!_hardware.IsConnected) return "主控 USB 未连接，请先连接设备。";
            if (!_hardware.IsEcuCanBitrateApplied) return "请先配置 ECU CAN 波特率。";
            if (_realTest.IsRunning) return "TEST 正在执行，请在结束后采集。";
            return "已就绪 · 将按方案执行动作并同步记录 " +
                Tracks.Count + " 路信号。";
        }
    }
    public string CapturePrimaryLabel => _acquisitionRunning
        ? "正在采集波形…" : "开始采集波形";
    public string CaptureOverview =>
        (string.IsNullOrWhiteSpace(AcquisitionName) ? "未命名方案" : AcquisitionName) +
        " · 1 路波形 · " + AcquisitionActions.Count + " 个动作";

    public ObservableCollection<WaveRecipeChoice> AcquisitionRecipes { get; } = new();
    public ObservableCollection<WaveStimulusRow> AcquisitionActions { get; } = new();

    public WaveStimulusRecipe? SelectedAcquisitionRecipe
    {
        get => _selectedAcquisitionRecipe;
        set
        {
            if (value?.Id == _selectedAcquisitionRecipe?.Id || _acquisitionRunning)
                return;

            // The user's selection is one transaction: save the old draft
            // without replacing any items in the WPF-bound collection, then
            // load the new draft. An unreadable recipe is reported in place.
            _acquisitionSaveTimer.Stop();
            if (!_loadingAcquisition)
            {
                PersistAcquisition();
                if (_acquisitionSaveFailed)
                {
                    RaisePropertyChanged(nameof(SelectedAcquisitionRecipeId));
                    return;
                }
            }
            var previous = _selectedAcquisitionRecipe;
            try
            {
                _selectedAcquisitionRecipe = value;
                LoadSelectedAcquisition();
                RaisePropertyChanged(nameof(SelectedAcquisitionRecipe));
                RaisePropertyChanged(nameof(SelectedAcquisitionRecipeId));
                RaisePropertyChanged(nameof(CaptureOverview));
            }
            catch (Exception error) when (error is not OutOfMemoryException)
            {
                _selectedAcquisitionRecipe = previous;
                try { LoadSelectedAcquisition(); }
                catch (Exception restoreError) when (restoreError is not OutOfMemoryException)
                {
                    AutoTest.Desktop.Diagnostics.UiExceptionReporter.Record(
                        "Wave recipe selection restore", restoreError);
                }
                RaisePropertyChanged(nameof(SelectedAcquisitionRecipe));
                RaisePropertyChanged(nameof(SelectedAcquisitionRecipeId));
                AcquisitionStatus = "不能切换采集方案：" + error.Message;
                AutoTest.Desktop.Diagnostics.UiExceptionReporter.Record(
                    "Wave recipe selection", error);
            }
        }
    }
    // WPF selects the stable choice by ID. Autosave updates the recipe
    // snapshot without replacing the ComboBox's selected choice object.
    public Guid SelectedAcquisitionRecipeId
    {
        get => _selectedAcquisitionRecipe?.Id ?? Guid.Empty;
        set
        {
            if (value == Guid.Empty || value == _selectedAcquisitionRecipe?.Id)
                return;
            if (_recipesById.TryGetValue(value, out var recipe))
                SelectedAcquisitionRecipe = recipe;
            else RaisePropertyChanged(nameof(SelectedAcquisitionRecipeId));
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
    // A modal acknowledgement shows the actual frozen stimulus before any
    // physical operation. The execution fence still receives the exact
    // fingerprint of that same prepared runtime plan.
    public Func<string, bool>? ConfirmAcquisition { get; set; }

    public bool IsAcquisitionRunning => _acquisitionRunning;
    public bool CanEditAcquisition => !_acquisitionRunning && !_closed &&
        !IsObserving && !IsCapturing && !IsIndependentArchive &&
        _project.Current is not null;

    public bool IsCurrentAcquisitionDbc(MappingChoice choice) =>
        CanEditAcquisition && AvailableSignals.Contains(choice);

    public DelegateCommand NewAcquisitionCommand { get; private set; } = null!;
    public DelegateCommand SaveAcquisitionCommand { get; private set; } = null!;
    public DelegateCommand<WaveStimulusRow> RemoveAcquisitionStepCommand { get; private set; } = null!;
    public DelegateCommand<WaveStimulusRow> MoveAcquisitionStepUpCommand { get; private set; } = null!;
    public DelegateCommand<WaveStimulusRow> MoveAcquisitionStepDownCommand { get; private set; } = null!;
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
        RunAcquisitionCommand = new DelegateCommand(
            async () => await RunAcquisitionAsync(), CanRunAcquisition);
        StopAcquisitionCommand = new DelegateCommand(() =>
        {
            if (_acquisitionActionsComplete)
            {
                // The physical sequence already ended; never convert a
                // response-recording stop into a TEST cancellation.
                _finishCaptureRequested?.TrySetResult(true);
                AcquisitionStatus = "正在结束记录并保存本次真实波形…";
            }
            else
            {
                _acquisitionStop?.Cancel();
                _realTest.RequestStop();
                AcquisitionStatus = "正在中止刺激动作；已记录的数据将保存。";
            }
        }, () => _acquisitionRunning);
        LoadAcquisitionRecipes();
    }

    /// <summary>
    /// Apply a single multi-selection of current project DBC choices. Existing
    /// live tracks are retained, preserving their preview state and color.
    /// There are no USB writes or TEST edits in this operation.
    /// </summary>
    public void ApplyAcquisitionSignalSelection(IReadOnlyList<MappingChoice> desired)
    {
        if (!CanEditAcquisition) return;
        var available = AvailableSignals.ToDictionary(x => x.Mapping.Name,
            StringComparer.OrdinalIgnoreCase);
        var unique = desired.Select(x => x.Mapping.Name)
            .Distinct(StringComparer.OrdinalIgnoreCase).ToArray();
        if (unique.Length != 1 || unique.Any(key => !available.ContainsKey(key)))
            throw new InvalidDataException(
                "每次只采集一条真实 DBC 信号，请重新选择。");
        var wanted = unique.ToHashSet(StringComparer.OrdinalIgnoreCase);
        foreach (var obsolete in Tracks.Where(t => !wanted.Contains(t.Key)).ToArray())
            RemoveTrackCommand.Execute(obsolete);
        foreach (var key in unique)
        {
            if (Tracks.Any(t => string.Equals(t.Key, key,
                StringComparison.OrdinalIgnoreCase))) continue;
            SelectedSignal = available[key];
            if (AddSignalCommand.CanExecute()) AddSignalCommand.Execute();
        }
        AcquisitionChanged();
        RefreshCaptureCommands();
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
        RefreshAcquisitionCommands();
        _acquisitionSaveTimer.Stop();
        _acquisitionSaveTimer.Start();
    }
    private void RefreshAcquisitionCommands()
    {
        RaisePropertyChanged(nameof(CanEditAcquisition));
        RaisePropertyChanged(nameof(IsAcquisitionRunning));
        RaisePropertyChanged(nameof(CapturePreparationText));
        RaisePropertyChanged(nameof(CapturePrimaryLabel));
        RaisePropertyChanged(nameof(CaptureOverview));
        RaisePropertyChanged(nameof(AcquisitionStopLabel));
        RaisePropertyChanged(nameof(AreStimulusActionsComplete));
        RaisePropertyChanged(nameof(ResponseEndDescription));
        NewAcquisitionCommand?.RaiseCanExecuteChanged();
        SaveAcquisitionCommand?.RaiseCanExecuteChanged();
        RunAcquisitionCommand?.RaiseCanExecuteChanged();
        StopAcquisitionCommand?.RaiseCanExecuteChanged();
    }
    private void LoadAcquisitionRecipes()
    {
        _acquisitionSaveTimer.Stop();
        _acquisitionSaveFailed = false;
        _loadingAcquisition = true;
        try
        {
            foreach (var row in AcquisitionActions) DetachAcquisitionRow(row);
            AcquisitionActions.Clear();
            AcquisitionRecipes.Clear();
            _recipesById.Clear();
            _selectedAcquisitionRecipe = null;
            RaisePropertyChanged(nameof(SelectedAcquisitionRecipe));
            RaisePropertyChanged(nameof(SelectedAcquisitionRecipeId));
            RefreshAcquisitionCommands();
            if (_project.Current is null || IsIndependentArchive) return;
            var root = ProjectWavePaths.Root(_project.Current.RootDirectory);
            var saved = WaveStimulusRecipeStore.Load(root);
            if (saved.Length == 0)
                saved = [new WaveStimulusRecipe(Guid.NewGuid(),
                    "标准波形采集", [], [])];
            foreach (var recipe in saved)
            {
                _recipesById.Add(recipe.Id, recipe);
                AcquisitionRecipes.Add(new WaveRecipeChoice(recipe.Id, recipe.Name));
            }
            SelectedAcquisitionRecipe = _recipesById[AcquisitionRecipes[0].Id];
        }
        catch (Exception error) when (error is not OutOfMemoryException)
        {
            AcquisitionStatus = "采集方案读取失败：" + error.Message;
            AutoTest.Desktop.Diagnostics.UiExceptionReporter.Record(
                "Wave recipe load", error);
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
            // Minimal standard capture: the operator ends recording after
            // the configured actions and the actual ECU response are visible.
            _responseTailSeconds = 0;
            RaisePropertyChanged(nameof(SelectedResponseTail));
            RaisePropertyChanged(nameof(ResponseEndDescription));
            foreach (var step in SelectedAcquisitionRecipe?.Steps ?? [])
            {
                var row = WaveStimulusRow.From(step);
                AttachAcquisitionRow(row);
                AcquisitionActions.Add(row);
            }
            RefreshAcquisitionCommands();
            // Switching recipes must not silently accumulate old signals.
            if (!IsObserving && !IsCapturing)
            {
                Tracks.Clear();
                SelectedTrack = null;
            }
            RestoreAcquisitionSignals();
            RefreshCaptureCommands();
        }
        finally { _loadingAcquisition = false; }
    }
    private void RestoreAcquisitionSignals()
    {
        if (SelectedAcquisitionRecipe is not { } recipe || IsObserving || IsCapturing)
            return;
        if (AvailableSignals.Count == 0) return;
        foreach (var signal in recipe.Signals.Take(1))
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
        if (_acquisitionSaveFailed) return;
        if (AcquisitionRecipes.Count >= 64)
        {
            AcquisitionStatus = "当前工程最多保存 64 个采集方案。";
            return;
        }
        var name = "采集方案 " + (AcquisitionRecipes.Count + 1);
        var recipe = new WaveStimulusRecipe(Guid.NewGuid(), name, [], []);
        _recipesById.Add(recipe.Id, recipe);
        AcquisitionRecipes.Add(new WaveRecipeChoice(recipe.Id, recipe.Name));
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
                Signals = Tracks.Select(x => x.Key).ToArray(),
                ResponseTailSeconds = _responseTailSeconds
            };
            if (!_recipesById.ContainsKey(selected.Id)) return;
            var recipes = AcquisitionRecipes.Select(choice =>
                choice.Id == selected.Id ? replacement : _recipesById[choice.Id])
                .ToArray();
            WaveStimulusRecipeStore.Save(
                ProjectWavePaths.Root(_project.Current.RootDirectory), recipes);
            _recipesById[selected.Id] = replacement;
            _selectedAcquisitionRecipe = replacement;
            var choice = AcquisitionRecipes.First(x => x.Id == selected.Id);
            choice.Name = replacement.Name;
            // Never replace a ComboBox ItemsSource item while its selected
            // value is being changed by WPF. ID remains stable across saves.
            RaisePropertyChanged(nameof(SelectedAcquisitionRecipe));
            _acquisitionSaveFailed = false;
            RefreshAcquisitionCommands();
            // Autosave should be unobtrusive; report only actions and errors.
            if (!_acquisitionRunning && !AcquisitionStatus.StartsWith("采集", StringComparison.Ordinal))
                AcquisitionStatus = "";
        }
        catch (Exception error) when (error is not OutOfMemoryException)
        {
            _acquisitionSaveFailed = true;
            AcquisitionStatus = "保存采集方案失败：" + error.Message;
            AutoTest.Desktop.Diagnostics.UiExceptionReporter.Record(
                "Wave recipe save", error);
            RefreshAcquisitionCommands();
        }
    }
    private bool CanRunAcquisition() =>
        !_closed && !_acquisitionRunning && !_acquisitionSaveFailed &&
        !IsIndependentArchive &&
        _project.Current is not null && SelectedAcquisitionRecipe is not null &&
        AcquisitionActions.Count > 0 && Tracks.Count == 1 &&
        _hardware.IsConnected && !_realTest.IsRunning && !IsCapturing &&
        _hardware.IsEcuCanBitrateApplied;

    private static string DescribePhysicalAction(WaveStimulusStepData step) =>
        step.Kind switch
        {
            "CanPeriodic" => "周期 CAN " + step.Target +
                (step.Extended ? " 扩展帧" : " 标准帧") +
                " DATA " + step.Data + "，周期 " + step.Milliseconds + " ms",
            "CanOnce" => "CAN 单发 " + step.Target +
                (step.Extended ? " 扩展帧" : " 标准帧") + " DATA " + step.Data,
            "KeyHold" => "保持 KEY " + step.Target + " · " +
                step.Milliseconds + " ms（之后继续保持）",
            "KeyRelease" => "显式释放所有 KEY",
            "IgnOn" => "IGN ON",
            "IgnOff" => "IGN OFF",
            "Wait" => "等待 " + step.Milliseconds + " ms",
            "StopCan" => "显式停止所有周期 CAN",
            _ => step.Kind
        };

    private async Task RunAcquisitionAsync()
    {
        if (!CanRunAcquisition()) return;
        _acquisitionSaveTimer.Stop();
        PersistAcquisition();
        if (_acquisitionSaveFailed) return;
        TestDocument program;
        string consent;
        string[] signalKeys;
        string manifest;
        long stationEpoch;
        try
        {
            var recipe = SelectedAcquisitionRecipe ??
                throw new InvalidDataException("当前没有采集方案。");
            if (Tracks.Count != 1)
                throw new InvalidDataException("一次只能记录一条波形，请先选择一个信号。");
            program = WaveStimulusRecipeCompiler.Compile(recipe);
            var prepared = _realTest.Prepare(program);
            if (!prepared.Diagnostics.IsEmpty)
                throw new InvalidDataException("刺激动作配置：" +
                    string.Join("；", prepared.Diagnostics.Take(4)));
            consent = RealTestWorkbenchService.ExpectedApproval(prepared);
            signalKeys = Tracks.Select(x => x.Key).ToArray();
            manifest = _project.Current?.ManifestPath ??
                throw new InvalidOperationException("工程已经关闭。");
            stationEpoch = _hardware.CurrentStationEpoch;

            // This confirmation is for precisely this prepared program.
            // No physical USB/CAN/KEY write is performed before approval.
            var actions = recipe.Steps.Select(DescribePhysicalAction).ToArray();
            var preview = string.Join(Environment.NewLine,
                actions.Take(4).Select((action, index) =>
                    (index + 1) + ". " + action));
            var more = actions.Length > 4
                ? Environment.NewLine + "其余 " + (actions.Length - 4) +
                    " 项可在采集方案中查看。" : "";
            var responseEnd = _responseTailSeconds == 0
                ? "动作执行完后继续记录，由你手动结束并保存。"
                : "动作结束后继续记录 " + _responseTailSeconds +
                    " 秒，然后自动保存（可提前结束）。";
            var review = "执行采集方案：“" + recipe.Name + "”？" +
                Environment.NewLine + "信号：" +
                string.Join("、", Tracks.Select(x => x.Name)) +
                Environment.NewLine + "刺激动作：" + recipe.Steps.Length + " 项" +
                Environment.NewLine + preview + more +
                Environment.NewLine + Environment.NewLine + responseEnd +
                Environment.NewLine +
                "注意：KEY 和周期 CAN 不会因为结束采集而自动释放或停止。" +
                Environment.NewLine + "确认设备与夹具安全后开始。";
            if (ConfirmAcquisition?.Invoke(review) != true)
            {
                AcquisitionStatus = "本次采集已取消，没有发送实体动作。";
                return;
            }
            if (_project.Current?.ManifestPath != manifest ||
                !_hardware.IsConnected || _hardware.CurrentStationEpoch != stationEpoch ||
                _realTest.IsRunning ||
                !signalKeys.SequenceEqual(Tracks.Select(x => x.Key),
                    StringComparer.OrdinalIgnoreCase))
                throw new InvalidOperationException(
                    "确认期间工程、USB 或采集信号已变化，请重新执行。");
        }
        catch (Exception error) when (error is IOException or InvalidDataException or
            ArgumentException or InvalidOperationException or FormatException)
        {
            AcquisitionStatus = "不能开始标准采集：" + error.Message;
            return;
        }

        _acquisitionRunning = true;
        _recordedActions.Clear();
        _cropRunCompletedNormally = false;
        _acquisitionActionsComplete = false;
        _captureEndedUnexpectedly = false;
        _finishCaptureRequested = new TaskCompletionSource<bool>(
            TaskCreationOptions.RunContinuationsAsynchronously);
        _acquisitionStop = new CancellationTokenSource();
        var responseFinishedNormally = false;
        RefreshAcquisitionCommands();
        try
        {
            // The recorded waveform is a candidate, not an automatically
            // accepted standard. Pre-fill its human name for later review.
            // Each physical capture gets its own editable default name, so
            // repeated acquisitions do not collide with prior standards.
            var stem = AcquisitionName.Trim();
            if (stem.Length > 60) stem = stem[..60].TrimEnd();
            ReferenceName = stem + "_" + DateTimeOffset.Now.ToString("yyyyMMdd_HHmmss");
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
            RecordActualActionTimes(program, result);
            if (result.Verdict is RealTestVerdict.Aborted or RealTestVerdict.Error)
                throw new InvalidOperationException(
                    "采集动作未正常完成：" + result.Verdict);
            if (!IsCapturing)
                throw new IOException("动作执行期间波形记录已意外结束，不能视为完整采集。");

            // TEST completion only means the requested KEY/CAN/IGN actions
            // finished. It does NOT mean the ECU's physical response ended.
            _acquisitionActionsComplete = true;
            AcquisitionStatus = "全部刺激动作已执行；继续记录 ECU 响应。";
            Status = _responseTailSeconds == 0
                ? "正在继续记录真实波形；观察响应结束后点击“结束采集并保存”。"
                : "动作结束，继续记录响应 " + _responseTailSeconds +
                    " 秒；也可提前结束采集。";
            RefreshAcquisitionCommands();

            var captureRemaining = TimeSpan.FromHours(1) -
                (DateTimeOffset.UtcNow - _captureStarted);
            if (captureRemaining <= TimeSpan.Zero)
                throw new TimeoutException("真实波形记录已达到最长 60 分钟。");
            var responseWindow = _responseTailSeconds == 0
                ? captureRemaining
                : TimeSpan.FromSeconds(_responseTailSeconds) < captureRemaining
                    ? TimeSpan.FromSeconds(_responseTailSeconds) : captureRemaining;
            try
            {
                await _finishCaptureRequested!.Task.WaitAsync(
                    responseWindow, _acquisitionStop.Token);
            }
            catch (TimeoutException)
            {
                // An explicitly chosen response window or the hard 60-minute
                // capture limit ended; neither is a TEST action failure.
            }
            if (_captureEndedUnexpectedly)
                throw new IOException("波形记录被提前中断，无法证明 ECU 响应已经采集完整。");
            // A deliberate timeout is an approved finish for the selected
            // post-action window, not an unexpected recorder shutdown.
            _finishCaptureRequested?.TrySetResult(true);
            responseFinishedNormally = true;
            _cropRunCompletedNormally = true;
            AcquisitionStatus = "正在结束本次响应记录并保存波形…";
        }
        catch (Exception error) when (error is not OutOfMemoryException)
        {
            AcquisitionStatus = "本次采集未完整结束：" + error.Message +
                "；已采样的数据仍会尝试保存。";
        }
        finally
        {
            try
            {
                if (IsCapturing) await StopCaptureAsync();
                if (responseFinishedNormally)
                {
                    AcquisitionStatus = HasLatestCapture
                        ? "本次波形记录已保存。请先核对实际曲线，再决定是否保存标准。"
                        : "本次采集结束，但未形成可查看的记录：" + LatestCaptureSummary;
                }
                else if (HasLatestCapture)
                    AcquisitionStatus += "（已保留中断前波形，不代表响应完整）";
            }
            catch (Exception error) when (error is not OutOfMemoryException)
            {
                AcquisitionStatus += "；波形保存失败：" + error.Message;
            }
            // Observation was only a preview of this physical capture.
            // Leaving it active hides the saved result as "still busy".
            StopObservation(preserveStatus: true);
            _acquisitionActionsComplete = false;
            _cropRunCompletedNormally = false;
            _acquisitionRunning = false;
            _finishCaptureRequested = null;
            _acquisitionStop?.Dispose();
            _acquisitionStop = null;
            RefreshAcquisitionCommands();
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
