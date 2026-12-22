using System.Collections.ObjectModel;
using System.IO;
using System.Text.Json;
using System.Windows.Threading;
using AutoTest.Core;
using AutoTest.Contracts;
using AutoTest.Application.TestAuthoring;
using AutoTest.Desktop.Projects;
using AutoTest.Projects.Project;
using AutoTest.Testing.Authoring;
using AutoTest.Testing.Runtime;
using AutoTest.Testing.Preparation;
using AutoTest.Specialists.Wave;
using Prism.Commands;
using Prism.Mvvm;

namespace AutoTest.Desktop.Testing;

public sealed record StepInspectorContext(
    StepNode? Original, string? InitialActionKey,
    IReadOnlyList<MappingChoice> Choices,
    IReadOnlyList<TestTargetMapping> ExistingMappings,
    bool CaseOnly = false,
    IReadOnlyList<PublicFlowChoice>? PublicFlows = null,
    IReadOnlyList<TestStepFieldChoice>? IfVariables = null,
    string? WaveCatalogError = null,
    WaveCaptureOptions? CaptureOptions = null,
    IReadOnlyList<WaveStandardGroup>? WaveStandards = null,
    IReadOnlyList<TestStepFieldChoice>? WaveStartSteps = null);


/// <summary>Operator-only projection; the original runtime evidence remains untouched.</summary>
public sealed record OperatorStepRunRow(string Type, string Status, string Actual, string Detail);

/// <summary>One StepEditTransaction per TEST document; no alternate authoring model.</summary>
public sealed class TestEditorViewModel : BindableBase, IDisposable
{
    private readonly ProjectWorkspaceService _workspace;

    /// <summary>Only read immutable, SHA-checked historical waveform bytes;
    /// the Inspector never invokes a physical CAN operation for preview.</summary>
    public WaveSeries LoadWaveReferenceForInspector(WaveStandardGroup group)
    {
        var project = _workspace.Current ??
            throw new InvalidOperationException("当前未打开工程。");
        if (group.Channels.Count != 1)
            throw new InvalidOperationException("多路波形需在波形工作台联合分析。");
        var catalog = new WaveReferenceCatalog(
            ProjectWavePaths.References(project.RootDirectory));
        return catalog.Load(group.Channels[0].Reference).Series;
    }
    private readonly TestEditorDialogs _dialogs;
    private readonly RealTestWorkbenchService _realTest;
    private readonly TestAuthoringUseCases _authoring;
    private TestTargetMapping? _selectedMapping;
    private string _approval = "";
    private string _dutIdentity = "";
    private long _preparedStationEpoch;
    private string _preparedDutIdentity = "";
    private StepId? _preparedStepId;
    private TestDocument? _preparedRunDocument;
    private CancellationTokenSource? _singleRunCancellation;
    private string _runSummary = "尚未执行";
    // This is only a WPF UI transaction gate: device authorization remains
    // inside the existing RealTestWorkbenchService and USB physical fence.
    private bool _runLaunchPending;
    private bool _runLaunchCancelled;
    private bool _engineeringDebugPaused;
    public bool IsDebugPaused
    {
        get => _engineeringDebugPaused;
        private set
        {
            if (_engineeringDebugPaused == value) return;
            _engineeringDebugPaused = value;
            RaisePropertyChanged(nameof(IsDebugPaused));
        }
    }
    private TestPhase? _pausedDebugPhase;
    private StepId? _runToTarget;
    private TaskCompletionSource<bool>? _saveCompletion;
    public Task<bool>? PendingSave => _saveCompletion?.Task;
    private long _runDisplayGeneration;
    private string _runVisualStatus = "待运行";
    private string _runCurrentStep = "当前步骤：—";
    private string _runLatestFact = "";
    public string RunVisualStatus
    {
        get => _runVisualStatus;
        private set => SetProperty(ref _runVisualStatus, value);
    }
    public string RunCurrentStep
    {
        get => _runCurrentStep;
        private set => SetProperty(ref _runCurrentStep, value);
    }
    public string RunLatestFact
    {
        get => _runLatestFact;
        private set => SetProperty(ref _runLatestFact, value);
    }
    private bool _runLatestFactIsError;
    public bool RunLatestFactIsError
    {
        get => _runLatestFactIsError;
        private set => SetProperty(ref _runLatestFactIsError, value);
    }
    public event Action<StepId>? ActiveRunStepChanged;
    private OpenProjectContext? _choiceContext;
    private IReadOnlyList<MappingChoice>? _choiceCache;
    private Task<IReadOnlyList<MappingChoice>>? _choiceLoading;

    private TestEditorSession _session;
    private StepEditTransaction _transaction;
    private StepTreeItem? _selectedItem; // transient projection; stable identity lives in _interaction
    private readonly TestEditorInteractionState _interaction = new();
    private StepUiChoice _selectedType = StepUiCatalog.Choices[0];
    private bool _isBusy;
    private readonly DispatcherTimer _autosaveTimer = new() { Interval = TimeSpan.FromMilliseconds(650) };
    private bool _disposed;
    private string? _lastProjectedDocument;
    // The view suppresses persistence while a property overlay holds uncommitted inputs.
    public Func<bool>? CanAutoPersist { get; set; }
    public void QueueAutoSave()
    {
        if (_disposed || HasNewStepDraft || !IsDirty) return;
        _autosaveTimer.Stop();
        _autosaveTimer.Start();
    }
    private string _status = "请选择阶段或步骤进行编辑。";

    public TestEditorViewModel(ProjectWorkspaceService workspace,
        TestEditorDialogs dialogs, TestEditorSession session,
        RealTestWorkbenchService realTest, TestAuthoringUseCases authoring)
    {
        _workspace = workspace;
        _dialogs = dialogs;
        _realTest = realTest;
        _authoring = authoring ?? throw new ArgumentNullException(nameof(authoring));
        _autosaveTimer.Tick += async (_, _) =>
        {
            _autosaveTimer.Stop();
            if (_disposed) return;
            try
            {
                if (IsBusy || HasNewStepDraft || _realTest.IsRunning ||
                    CanAutoPersist?.Invoke() == false)
                {
                    // A transient busy state or open property overlay cannot
                    // drop pending autosave, and an uncommitted STEP draft
                    // must never be written to the saved engineering project.
                    if (IsDirty) _autosaveTimer.Start();
                    return;
                }
                if (IsDirty) await SaveAsync(silent: true);
            }
            catch (Exception error) when (error is not OutOfMemoryException)
            {
                // DispatcherTimer uses async void: do not crash WPF on an
                // unexpected filesystem or serialization failure.
                StatusMessage = "自动保存失败，编辑内容仍保留：" + error.Message;
                System.Diagnostics.Trace.TraceWarning("TEST autosave failed: " + error);
            }
        };
        _session = session;
        _transaction = new StepEditTransaction(session.Document);
        NormalizeLiteralCanSends();

        AddChildCommand = new DelegateCommand(() => BeginInsert(null),
            () => !IsBusy && StepInsertionTarget.CanAppend(SelectedItem));
        // Main action: phase/slot -> append; existing step -> insert below.
        AddStepCommand = new DelegateCommand(() => BeginInsertAtSelection(null),
            () => !IsBusy && SelectedItem is not null);
        QuickAddCommand = new DelegateCommand<string>(BeginInsertAtSelection,
            _ => !IsBusy && SelectedItem is not null);
        AddAfterCommand = new DelegateCommand(BeginInsertAfter,
            () => CanEditSelectedStep);
        EditParametersCommand = new DelegateCommand(() =>
        {
            if (_selectedItem?.Step is not { } original || !CanProceed()) return;
            // Restore the actual business editor from this saved STEP's
            // canonical type + target mapping. CAN/KEY/IGN all persist as
            // Write; a transient palette selection is never required to edit.
            var action = _authoring.ResolveEditingAction(
                original, _transaction.Current.Mappings);
            if (action is null)
            {
                StatusMessage = "步骤编辑器不支持当前操作类型：" + original.Type +
                    "（" + original.Name + "）。" +
                    AutoTest.Desktop.Diagnostics.RuntimeBuildIdentity.ShortLabel;
                System.Diagnostics.Trace.TraceError("TEST editor action missing: type=" +
                    original.Type + ", stepId=" + original.Id + ", " +
                    AutoTest.Desktop.Diagnostics.RuntimeBuildIdentity.DiagnosticText);
                return;
            }
            _inspectorAdding = false;
            _ = PublishInspectorAsync(original, action.Key);
        }, () => CanEditSelectedStep);
        DuplicateCommand = new DelegateCommand(Duplicate, () => CanEditSelectedStep);
        DeleteCommand = new DelegateCommand(Delete, () => CanEditSelectedStep);
        MoveUpCommand = new DelegateCommand(() => Move(-1), () => CanMoveUp);
        MoveDownCommand = new DelegateCommand(() => Move(1), () => CanMoveDown);
        UndoCommand = new DelegateCommand(Undo, () => _transaction.CanUndo && !IsBusy);
        RedoCommand = new DelegateCommand(Redo, () => _transaction.CanRedo && !IsBusy);
        SaveCommand = new DelegateCommand(async () => await SaveAsync(), () => IsDirty && !IsBusy);
        ReloadCommand = new DelegateCommand(async () => await ReloadAsync(), () => !IsBusy);
        PreflightCommand = new DelegateCommand(
            async () => await PreflightOnlyAsync(), () => !IsBusy);
        CopyStepCommand = new DelegateCommand(CopyToClipboard, () => CanEditSelectedStep);
        CopyAsPublicFlowCommand = new DelegateCommand(
            async () => await CopyAsPublicFlowAsync(replaceSource: false),
            () => CanEditSelectedStep);
        ExtractPublicFlowCommand = new DelegateCommand(
            async () => await CopyAsPublicFlowAsync(replaceSource: true),
            () => CanEditSelectedStep);
        InsertPublicFlowCommand = new DelegateCommand(InsertPublicFlowAtSelection,
            () => !IsBusy && SelectedItem is not null);
        // Available in any open TEST case; the clipboard is a detached
        // snapshot shared by all editor tabs, not an ID in this document.
        PasteStepCommand = new DelegateCommand(PasteFromClipboard,
            () => !IsBusy && SelectedItem is not null);
        AddMappingCommand = new DelegateCommand(async () => await AddMappingAsync(), () => !IsBusy);
        RemoveMappingCommand = new DelegateCommand(RemoveMapping, () => SelectedMapping is not null && !IsBusy);
        PrepareRunApprovalCommand = new DelegateCommand(PrepareRealRunApproval,
            () => !IsBusy && !IsDirty && !HasNewStepDraft);
        RunCommand = new DelegateCommand(async () => await RunCurrentCaseInteractiveAsync(),
            () => !_runLaunchPending && (!IsBusy || _saveCompletion is not null) &&
                !HasNewStepDraft);
        RunSelectedStepCommand = new DelegateCommand(
            async () => await RunSelectedStepInteractiveAsync(),
            () => !_runLaunchPending &&
                (!IsBusy || _saveCompletion is not null) && !HasNewStepDraft &&
                SelectedItem?.Kind == StepTreeItemKind.Step);
        RunToStepCommand = new DelegateCommand(
            async () => await RunToSelectedStepInteractiveAsync(),
            () => !_runLaunchPending &&
                (!IsBusy || _saveCompletion is not null) && !HasNewStepDraft &&
                SelectedItem is { Kind: StepTreeItemKind.Step,
                    Phase: TestPhase.Test });
        ToggleBreakpointCommand = new DelegateCommand(
            ToggleBreakpoint, () => !IsBusy && !HasNewStepDraft &&
                SelectedItem is { Kind: StepTreeItemKind.Step,
                    Phase: TestPhase.Test });
        ContinueDebugCommand = new DelegateCommand(() =>
        {
            if (!_engineeringDebugPaused || !IsBusy) return;
            _realTest.ContinueEngineering();
            IsDebugPaused = false;
            _pausedDebugPhase = null;
            RunVisualStatus = "正在运行";
            RefreshCommands();
        }, () => IsBusy && _engineeringDebugPaused);
        StepDebugCommand = new DelegateCommand(() =>
        {
            if (!_engineeringDebugPaused || !IsBusy) return;
            _realTest.StepEngineering();
            IsDebugPaused = false;
            _pausedDebugPhase = null;
            RunVisualStatus = "单步执行中";
            RefreshCommands();
        }, () => IsBusy && _engineeringDebugPaused);
        SkipDebugCommand = new DelegateCommand(() =>
        {
            if (!_engineeringDebugPaused || !IsBusy ||
                _pausedDebugPhase != TestPhase.Test) return;
            _realTest.SkipPausedEngineeringStep();
            IsDebugPaused = false;
            _pausedDebugPhase = null;
            RunVisualStatus = "当前步骤已跳过";
            RefreshCommands();
        }, () => IsBusy && _engineeringDebugPaused &&
            _pausedDebugPhase == TestPhase.Test);
        StopRunCommand = new DelegateCommand(() =>
        {
            // Editor autosave, project loading and inspector changes also
            // set IsBusy. They do not own a physical TEST lease, so a click
            // during those activities must never stop another real executor.
            if (!_runLaunchPending && _singleRunCancellation is null)
                return;
            _runLaunchCancelled = true;
            _singleRunCancellation?.Cancel();
            if (_singleRunCancellation is not null)
                _realTest.RequestStop();
            if (_runLaunchPending && _singleRunCancellation is null)
            {
                RunVisualStatus = "已取消";
                RunCurrentStep = "本次运行未启动";
            }
        }, () => _runLaunchPending ||
            (_singleRunCancellation is not null && IsBusy));
        RefreshMappings();
        RefreshTree(null);
        ReportResourceIssuesOnOpen();
    }

    public ObservableCollection<StepTreeItem> StepRoots { get; } = new();
    public ObservableCollection<StepRowProjection> StepRows { get; } = new();
    public string StepCountLabel => _transaction.Current.Walk().Count() + " 步";
    private StepRowProjection? _selectedRow;
    private readonly Dictionary<StepTreeItem, StepRowProjection> _stepRowsByItem =
        new(ReferenceEqualityComparer.Instance);
    private readonly Dictionary<StepId, List<StepRowProjection>> _stepRowsById = new();
    private bool _syncingRowSelection;
    public bool IsProjectingStepTree => _syncingRowSelection;
    public StepRowProjection? SelectedRow
    {
        get => _selectedRow;
        set
        {
            if (_syncingRowSelection)
            {
                SetProperty(ref _selectedRow, value);
                return;
            }
            if (ReferenceEquals(_selectedRow, value)) return;
            // WPF temporarily clears selection while filtering/rebuilding rows.
            // Do not erase the canonical StepId or call an Inspector leave guard.
            if (value is null)
            {
                RaisePropertyChanged(nameof(SelectedRow));
                return;
            }
            SelectItem(value.Item);
        }
    }
    // The editor selection is a document selection, not a temporary ListBox row.
    // Multiple roots must share one sibling list so their original ordering and
    // one-step Undo semantics remain unambiguous.
    private AutoTest.Core.StepId[] _selectedBatchStepIds = [];
    public int SelectedStepCount => _selectedBatchStepIds.Length;

    public void UpdateBatchSelection(IEnumerable<StepRowProjection> selectedRows) =>
        UpdateSelectedItems(selectedRows.Select(row => row.Item));

    public void UpdateSelectedItems(IEnumerable<StepTreeItem> selectedItems)
    {
        var ids = selectedItems.Where(item => item.Kind == StepTreeItemKind.Step &&
            item.Step is not null).Select(item => item.Step!.Id).Distinct().ToArray();
        if (_selectedBatchStepIds.SequenceEqual(ids)) return;
        _selectedBatchStepIds = ids;
        RaisePropertyChanged(nameof(SelectedStepCount));
        MoveUpCommand.RaiseCanExecuteChanged();
        MoveDownCommand.RaiseCanExecuteChanged();
    }

    private StepNode[] SelectedClipboardRoots()
    {
        StepId[] ids = _selectedBatchStepIds.Length > 1
            ? _selectedBatchStepIds : _selectedItem?.Step is { } selected
                ? new[] { selected.Id } : Array.Empty<StepId>();
        if (ids.Length == 0)
            throw new InvalidOperationException("请先选择测试步骤。");
        var selectedIds = ids.ToHashSet();
        var treeItems = StepTreeItem.Walk(StepRoots)
            .Where(item => item.Step is { } step && selectedIds.Contains(step.Id))
            .ToArray();
        if (treeItems.Length != selectedIds.Count)
            throw new InvalidOperationException("选中步骤已变化，请重新选择。");
        var first = treeItems[0];
        if (treeItems.Any(item => item.Phase != first.Phase ||
            !ReferenceEquals(item.Parent, first.Parent)))
            throw new InvalidOperationException("请选择同一层级的步骤进行批量操作。");
        var live = _transaction.Current.Walk().ToDictionary(step => step.Id);
        return treeItems.OrderBy(item => item.Index)
            .Select(item => live[item.Step!.Id]).ToArray();
    }

    public string StepFind
    {
        get => _stepFind;
        set
        {
            if (!CanProceed())
            {
                RaisePropertyChanged(nameof(StepFind));
                return;
            }
            if (SetProperty(ref _stepFind, value ?? ""))
            {
                // Searching changes only the visual hit markers. Recreating
                // all StepRows on each keystroke discards inline edit state
                // and forces the virtualized editor to re-measure the tree.
                foreach (var row in StepRows)
                    row.UpdateSearch(_stepFind);
                RaisePropertyChanged(nameof(SearchMatchCount));
            }
        }
    }
    // The visible hit markers were already computed on each StepRow.
    // Counting them does not re-run DBC label/step property searches.
    public int SearchMatchCount => StepRows.Count(row => row.IsSearchMatch);
    private bool MatchesSearch(StepTreeItem item)
    {
        var query = _stepFind.Trim();
        if (query.Length == 0 || item.Step is not { } node) return false;
        return (node.Name + " " + StepUiCatalog.Label(node, _transaction.Current.Mappings) + " " +
            string.Join(" ", node.Properties.Where(x => StepUiCatalog.IsOperatorProperty(x.Key))
                .Select(x => StepUiCatalog.PropertyLabel(x.Key) + " " + x.Value)))
            .Contains(query, StringComparison.CurrentCultureIgnoreCase);
    }
    public bool NavigateSearch(bool reverse = false)
    {
        if (string.IsNullOrWhiteSpace(_stepFind)) return false;
        var matches = StepTreeItem.Walk(StepRoots).Where(MatchesSearch).ToArray();
        if (matches.Length == 0)
        {
            StatusMessage = "没有找到匹配的步骤。";
            return false;
        }
        var currentId = _selectedItem?.Step?.Id;
        var current = Array.FindIndex(matches, x => x.Step?.Id == currentId);
        var next = reverse
            ? (current < 0 ? matches.Length - 1 : (current - 1 + matches.Length) % matches.Length)
            : (current + 1) % matches.Length;
        if (!CanProceed()) return false;
        var target = matches[next];
        _interaction.ExpandAncestors(target);
        RefreshRows();
        SelectItem(target);
        StatusMessage = "已定位第 " + (next + 1) + "/" + matches.Length + " 条搜索结果。";
        return true;
    }
    private string _stepFind = "";
    public void ToggleExpansion(StepRowProjection row)
    {
        var wanted = StepSelectionKey.Of(row.Item);
        if (wanted is null) return;
        SelectItem(row.Item);
        if (_interaction.Selection != wanted) return; // rejected leave: do not fold
        // SelectItem already resolved the live identity and checked the
        // pending Inspector. A second whole-tree lookup is redundant.
        var current = _selectedItem;
        if (current is null) return;
        _interaction.ToggleCollapsed(current);
        RefreshRows();
    }
    public ObservableCollection<TestTargetMapping> Mappings { get; } = new();
    public ObservableCollection<RealStepFact> RunFacts { get; } = new();
    public ObservableCollection<OperatorStepRunRow> RunFactRows { get; } = new();
    private static string OperatorStepType(string type) => type switch
    {
        "Run" => "运行",
        "Cleanup" => "后续操作",
        "WaveCleanup" => "波形采集资源释放",
        "StationCleanup" => "本次操作权限释放",
        _ => StepUiCatalog.Label(type)
    };
    private static string OperatorVerdict(RealTestVerdict verdict) => verdict switch
    {
        RealTestVerdict.Passed => "通过",
        RealTestVerdict.Failed => "失败",
        RealTestVerdict.Inconclusive => "无法判定",
        RealTestVerdict.Error => "执行错误",
        RealTestVerdict.Aborted => "已中止",
        _ => "状态未知"
    };
    private static string OperatorExecutionDetail(string detail)
    {
        if (detail.StartsWith("Branch source unavailable: ", StringComparison.Ordinal))
            return "分支判断所需的数据不可用：" + detail["Branch source unavailable: ".Length..];
        if (detail == "Branch: then") return "条件成立，进入成立分支";
        if (detail == "Branch: else") return "条件不成立，进入否则分支";
        if (detail == "Condition observed") return "已观察到满足条件的信号";
        if (detail == "Condition not observed before timeout") return "等待超时，条件未满足";
        if (detail == "No valid CAN signal") return "未收到有效的 CAN 信号";
        if (detail == "Operand unavailable") return "计算所需的数据不可用";
        if (detail == "Missing or invalid observation") return "缺少有效的测量数据";
        if (detail == "Expectation met") return "实际结果满足期望";
        if (detail == "Expectation failed") return "实际结果不满足期望";
        if (detail == "Capture started") return "已开始采集波形";
        if (detail == "Operator stopped run") return "已手动停止测试";
        // Retain unknown device diagnostics intact instead of mistranslating
        // error codes, CAN identifiers, UDS replies or evidence references.
        return detail;
    }
    private static string OperatorExecutionStatus(RealStepStatus status) => status switch
    {
        RealStepStatus.Completed => "执行成功",
        RealStepStatus.Skipped => "已跳过",
        RealStepStatus.ConditionFalse => "条件不成立",
        RealStepStatus.NoData => "未收到数据",
        RealStepStatus.Timeout => "超时",
        RealStepStatus.InvalidData => "数据无效",
        RealStepStatus.DeviceError => "设备错误",
        RealStepStatus.Cancelled => "已取消",
        _ => "结果待核查"
    };

    private static string OperatorExecutionStatus(RealStepFact fact) =>
        fact.Type switch
        {
            "AssertSignal" or "Expect" or "WaitUntil" or "WaveCompare" when
                fact.Status == RealStepStatus.Completed => "判定通过",
            "AssertSignal" or "Expect" or "WaitUntil" or "WaveCompare" when
                fact.Status == RealStepStatus.ConditionFalse => "判定失败",
            "WaveCompare" when fact.Status is RealStepStatus.NoData or RealStepStatus.InvalidData
                => "波形无法判定",
            _ => OperatorExecutionStatus(fact.Status)
        };

    public TestTargetMapping? SelectedMapping
    {
        get => _selectedMapping;
        set
        {
            if (SetProperty(ref _selectedMapping, value))
                RemoveMappingCommand?.RaiseCanExecuteChanged();
        }
    }
    /// <summary>Volatile operator consent; never part of the persisted TestDocument.</summary>
    /// <summary>Actual operator/scanner value, not generated by the TEST editor.</summary>
    public string DutIdentity
    {
        get => _dutIdentity;
        set
        {
            if (SetProperty(ref _dutIdentity, value))
                RunCommand?.RaiseCanExecuteChanged();
        }
    }
    public string RunApproval
    {
        get => _approval;
        set
        {
            if (SetProperty(ref _approval, value))
                RunCommand?.RaiseCanExecuteChanged();
        }
    }
    public string ExpectedApproval
    {
        get
        {
            try
            {
                return RealTestWorkbenchService.ExpectedApproval(
                    _realTest.Prepare(_preparedRunDocument ?? _transaction.Current));
            }
            catch { return ""; }
        }
    }
    public string RunSummary { get => _runSummary; private set => SetProperty(ref _runSummary, value); }
    public string MappingInfo => Mappings.Count + " 个已配置对象";
    public IReadOnlyList<StepUiChoice> StepTypes => StepUiCatalog.Choices;
    public ObservableCollection<KeyValuePair<string, string>> InspectorProperties { get; } = new();
    public StepUiChoice SelectedStepType
    {
        get => _selectedType;
        set => SetProperty(ref _selectedType, value);
    }
    public string DocumentName => _session.AssetName;
    public string DocumentPath => _session.FilePath;
    public int AssetRevision => _session.AssetRevision;
    private TestDocument? _dirtySavedInstance;
    private TestDocument? _dirtyCurrentInstance;
    private string? _dirtySavedBytes;
    private bool _dirtyCached;
    private TestDocument? _serializedCurrentInstance;
    private string? _serializedCurrentBytes;

    // Tree refresh and command state both need the same canonical content.
    // A transaction swaps immutable documents on edit/undo/redo, so serialize
    // each current instance once and reuse it throughout that UI update.
    private string SerializeCurrentDocument()
    {
        var current = _transaction.Current;
        if (!ReferenceEquals(current, _serializedCurrentInstance))
        {
            var bytes = TestDocumentCodec.Serialize(current);
            _serializedCurrentBytes = bytes;
            _serializedCurrentInstance = current;
        }
        return _serializedCurrentBytes!;
    }

    public bool IsDirty
    {
        get
        {
            // The editor uses immutable TEST records and undo/redo swaps
            // document instances. A selection change must never serialize
            // an entire 1000-step TEST twice merely to query a WPF button.
            var saved = _session.Document;
            if (!ReferenceEquals(saved, _dirtySavedInstance))
            {
                _dirtySavedInstance = saved;
                _dirtySavedBytes = TestDocumentCodec.Serialize(saved);
                _dirtyCurrentInstance = null;
            }
            var current = _transaction.Current;
            if (!ReferenceEquals(current, _dirtyCurrentInstance))
            {
                _dirtyCached = !ReferenceEquals(current, saved) &&
                    !string.Equals(SerializeCurrentDocument(),
                        _dirtySavedBytes, StringComparison.Ordinal);
                _dirtyCurrentInstance = current;
            }
            return _dirtyCached;
        }
    }
    public bool CanAddChild => !IsBusy && StepInsertionTarget.CanAppend(SelectedItem);
    public bool CanEditSelectedStep => !IsBusy &&
        SelectedItem?.Kind == StepTreeItemKind.Step;
    private bool CanMoveBatch(int direction)
    {
        if (_selectedBatchStepIds.Length <= 1) return false;
        var chosen = _selectedBatchStepIds.ToHashSet();
        var items = StepTreeItem.Walk(StepRoots).Where(item =>
            item.Step is { } step && chosen.Contains(step.Id)).ToArray();
        if (items.Length != chosen.Count || items.Length == 0) return false;
        var first = items[0];
        if (items.Any(item => item.Phase != first.Phase ||
            !ReferenceEquals(item.Parent, first.Parent))) return false;
        var siblings = first.Parent?.Children;
        if (siblings is null) return false;
        if (direction < 0)
            return siblings.Skip(1).Any(item => item.Step is { } step &&
                chosen.Contains(step.Id) && item.Index > 0 &&
                siblings[item.Index - 1].Step is { } previous &&
                !chosen.Contains(previous.Id));
        return siblings.Take(siblings.Count - 1).Any(item =>
            item.Step is { } step && chosen.Contains(step.Id) &&
            siblings[item.Index + 1].Step is { } next &&
            !chosen.Contains(next.Id));
    }

    public bool CanMoveUp => CanEditSelectedStep &&
        (_selectedBatchStepIds.Length > 1
            ? CanMoveBatch(-1) : SelectedItem!.Index > 0);
    public bool CanMoveDown => CanEditSelectedStep &&
        (_selectedBatchStepIds.Length > 1
            ? CanMoveBatch(1) : SelectedItem?.Parent is { } p &&
              SelectedItem.Index + 1 < p.Children.Count);
    public string SelectedTitle => _selectedItem?.Label ?? "选择一个阶段或步骤";
    public string SelectedTypeLabel => _selectedItem?.Step is { } n
        ? StepUiCatalog.Label(n, _transaction.Current.Mappings) + " · " + n.Type
        : _selectedItem?.Kind == StepTreeItemKind.Slot ? "子步骤容器" : "测试阶段";
    public string SelectedId => _selectedItem?.Step?.Id.ToString() ?? "";
    public string SelectedDescription => _selectedItem switch
    {
        { Kind: StepTreeItemKind.Phase } => "此阶段的步骤按顺序执行。点击“＋ 添加步骤”并直接配置。",
        { Kind: StepTreeItemKind.Slot } => "这是条件/循环的子分支；点击“＋ 添加步骤”将动作加入此分支。",
        { Kind: StepTreeItemKind.Step, Step: { } n } =>
            StepUiCatalog.Choices.FirstOrDefault(x => x.Type == n.Type)?.Summary
            ?? "当前步骤的参数和子分支由正式数据模型管理。",
        _ => "在左侧选择测试步骤或明确的前置、后续操作。"
    };
    public string StatusMessage { get => _status; private set => SetProperty(ref _status, value); }
    public bool IsBusy
    {
        get => _isBusy;
        private set { if (SetProperty(ref _isBusy, value)) RefreshCommands(); }
    }
    public StepTreeItem? SelectedItem => _selectedItem;
    public event Action<StepInspectorContext>? InspectorRequested;
    public event Action<string>? InspectorLoading;
    public Func<bool>? AllowEditorAction { get; set; }
    private bool _applyingInspector;
    public bool IsApplyingInspector => _applyingInspector;
    private bool CanProceed() => _applyingInspector || (AllowEditorAction?.Invoke() ?? true);

    private StepInsertionTarget? _pendingInsertion;
    private bool _inspectorAdding;
    private StepId? _newDraftId;
    private string? _newDraftActionKey;
    // If the user cancels an insertion by Undo, Ctrl+Y must restore the
    // provisional state rather than silently reintroducing a saveable step.
    private StepId? _cancelledDraftId;
    private string? _cancelledDraftActionKey;
    public bool HasNewStepDraft => _newDraftId is not null;
    public event Action<bool>? ActionPaletteRequested;
    // Inspector request versions are owned by TestEditorInteractionState.

    private void BeginInsert(string? actionKey) =>
        StartInsert(_selectedItem, actionKey, StepInsertionMode.Append);

    private void BeginInsertAtSelection(string? actionKey) =>
        StartInsert(_selectedItem, actionKey, _selectedItem?.Kind == StepTreeItemKind.Step
            ? StepInsertionMode.After : StepInsertionMode.Append);

    private void BeginInsertAfter() =>
        StartInsert(_selectedItem, null, StepInsertionMode.After);

    /// <summary>Used by each explicit THEN/ELSE/CASE/Loop context-menu command.</summary>
    public void BeginInsertInto(StepTreeItem slot) =>
        StartInsert(slot, null, StepInsertionMode.Append);

    private StepTreeItem? ResolveLiveTreeItem(StepTreeItem? requested) =>
        requested is not null && _stepRowsByItem.ContainsKey(requested)
            ? requested
            : StepSelectionKey.Of(requested) is { } key
                ? key.FindIn(StepRoots) : null;

    private void StartInsert(StepTreeItem? location, string? actionKey, StepInsertionMode mode)
    {
        if (IsBusy || location is null || !CanProceed()) return;
        // Applying pending edits may reconstruct the tree or insert a sibling.
        // Capture new coordinates only after resolving the live location.
        location = ResolveLiveTreeItem(location);
        if (location is null)
        {
            StatusMessage = "目标分支已经变化，请重新选择插入位置。";
            return;
        }
        try { _pendingInsertion = StepInsertionTarget.Resolve(location, mode); }
        catch (InvalidOperationException error)
        {
            StatusMessage = error.Message;
            return;
        }
        _inspectorAdding = true;
        if (string.IsNullOrWhiteSpace(actionKey))
        {
            ActionPaletteRequested?.Invoke(_pendingInsertion.RequiresCase);
            StatusMessage = "选择要添加的步骤类型。";
            return;
        }
        ChooseNewStepAction(actionKey);
    }

    /// <summary>
    /// The palette creates ONE real, undoable TEST transaction immediately.
    /// The inserted node remains an unsaved editor draft until its Inspector
    /// completes required mapping/field validation. No second persistent model.
    /// </summary>
    public bool ChooseNewStepAction(string actionKey)
    {
        var place = _pendingInsertion;
        var chosen = TestStepInspector.PaletteActions(place?.RequiresCase == true)
            .FirstOrDefault(x => x.Key == actionKey);
        if (place is null || chosen is null || IsBusy) return false;
        try
        {
            var node = _authoring.CreateStepDraft(chosen.Key);
            // A new real capture owns one identifier. The runtime rejects reuse
            // within a RunId, so independent starts must never default to capture1.
            if (node.Type == "WaveStart")
                node = node.WithProperty("captureKey",
                    "capture_" + node.Id.Value.ToString("N"));
            place.ValidateNode(node);
            _transaction.Insert(place.Phase, place.ParentId, place.Slot, place.Index, node);
            _cancelledDraftId = null;
            _cancelledDraftActionKey = null;
            _newDraftId = node.Id;
            _newDraftActionKey = chosen.Key;
            _inspectorAdding = false;
            _pendingInsertion = null;
            RefreshTree(node.Id);
            StatusMessage = "步骤已添加，请编辑属性。";
            return true;
        }
        catch (Exception error) when (IsEditorError(error))
        {
            StatusMessage = "无法插入步骤：" + error.Message;
            return false;
        }
    }

    public void CancelInspectorEdit()
    {
        _interaction.NextInspectorRequest(); // invalidate any late catalog load
        if (_newDraftId is { } provisional)
        {
            try
            {
                // This provisional insertion is the latest operation: the
                // editor disallows unrelated mutations until it is applied.
                // Undo restores the prior document and history without an
                // extra compensating Delete operation in the undo stack.
                if (_transaction.Current.Walk().Any(x => x.Id == provisional))
                {
                    if (!_transaction.CanUndo)
                        throw new InvalidOperationException("缺少可撤销的新步骤插入事务。");
                    _transaction.Undo();
                }
                _cancelledDraftId = provisional;
                _cancelledDraftActionKey = _newDraftActionKey;
                _newDraftId = null;
                _newDraftActionKey = null;
                RefreshTree(null);
                StatusMessage = "已取消新增步骤。";
                return;
            }
            catch (Exception error) when (IsEditorError(error))
            {
                StatusMessage = "取消草稿失败：" + error.Message;
                return;
            }
        }
        ResetInspector();
    }

    public void ResetInspector()
    {
        _inspectorAdding = _selectedItem?.Kind != StepTreeItemKind.Step;
        _pendingInsertion = null;
        _interaction.NextInspectorRequest();
        if (_selectedItem?.Step is { } draft && draft.Id == _newDraftId)
            _ = PublishInspectorAsync(draft, _newDraftActionKey);
    }

    private async Task PublishInspectorAsync(StepNode? original, string? initialActionKey)
    {
        var request = _interaction.NextInspectorRequest();
        if (original is null)
        {
            // Phase/slot navigation must be immediate and independent of DBC I/O.
            InspectorRequested?.Invoke(new StepInspectorContext(null, null,
                Array.Empty<MappingChoice>(), _transaction.Current.Mappings.ToArray(), false));
            return;
        }
        // A freshly inserted Write node does not have its mapping yet. The
        // chosen UI action is already known and must be considered BEFORE
        // deciding whether any heavy DBC directory load is necessary.
        if (original.Id == _newDraftId && initialActionKey is null)
            initialActionKey = _newDraftActionKey;
        // The inspector must remain responsive when a user selects IGN, KEY,
        // Wait, a control-flow node or a public-flow call. Resolving all DBC
        // messages and signals for every click makes ordinary authoring look hung.
        // Resource-heavy catalog loading is restricted to steps that actually
        // select DBC signals, CAN messages or wave analysis profiles.
        var mappedTargetName = original.Properties.GetValueOrDefault("target", "");
        var mappedTarget = _transaction.Current.Mappings.FirstOrDefault(x =>
            string.Equals(x.Name, mappedTargetName, StringComparison.OrdinalIgnoreCase));
        var requiresCatalog = initialActionKey is "can" or "read" or "wait-signal" or
            "wave-start" or "wave-analyze" or "can-wait" or "can-send" or "wave-capture" or
            "wave-compare" ||
            original.Type is "Read" or "WaitUntil" or "AssertSignal" or "CanSend" or
                "CanWait" or "WaveStart" or "WaveAnalyze" or "WaveCapture" or "WaveCompare" ||
            (original.Type == "Write" && initialActionKey is not ("ign" or "key") &&
             mappedTarget?.Kind is not (TestTargetKind.Ignition or TestTargetKind.RawKey or
                 TestTargetKind.Button));
        IReadOnlyList<MappingChoice> choices;
        string? waveCatalogError = null;
        IReadOnlyList<WaveStandardGroup> waveStandards = [];
        IReadOnlyList<TestStepFieldChoice> waveStartSteps = [];
        if (original.Type == "WaveCheck")
        {
            if (!_applyingInspector) InspectorLoading?.Invoke(original.Name);
            try
            {
                var project = _workspace.Current ??
                    throw new InvalidOperationException("当前没有打开的 ECU 工程。");
                waveStandards = await Task.Run(() =>
                    (IReadOnlyList<WaveStandardGroup>)new WaveReferenceCatalog(
                        ProjectWavePaths.References(project.RootDirectory)).ListStandards());
                waveStartSteps = WaveCheckScope.EligibleStarts(_transaction.Current,
                    original.Id).Select(x =>
                        new TestStepFieldChoice(x.Id.ToString(), x.Name)).ToArray();
            }
            catch (Exception error) when (error is not OutOfMemoryException)
            {
                waveCatalogError = error.Message;
                StatusMessage = "无法读取标准波形：" + error.Message;
            }
        }
        if (original.Type == "WaveCheck")
        {
            choices = [];
        }
        else if (original.Type is "WaveAnalyze" or "WaveCompare")
        {
            // Wave comparison is its own engineering resource line.
            // Loading DBC messages for CAN-send/DBC actions must not suppress
            // a real, already published waveform comparison profile.
            if (!_applyingInspector) InspectorLoading?.Invoke(original.Name);
            try { choices = await LoadWaveProfilesForInspectorAsync(); }
            catch (Exception error) when (error is not OutOfMemoryException)
            {
                waveCatalogError = error.Message;
                StatusMessage = "无法读取工程波形判定标准：" + error.Message;
                choices = [];
            }
        }
        else if (requiresCatalog)
        {
            if (!_applyingInspector) InspectorLoading?.Invoke(original.Name);
            choices = await AvailableObjectsAsync();
        }
        else choices = Array.Empty<MappingChoice>();
        if (!_interaction.IsCurrentInspectorRequest(request)) return;
        var insertion = _pendingInsertion;
        if (insertion is null && _inspectorAdding && _selectedItem is { } selected &&
            StepInsertionTarget.CanAppend(selected))
            insertion = StepInsertionTarget.Resolve(selected, StepInsertionMode.Append);
        if (original?.Id == _newDraftId && initialActionKey is null)
            initialActionKey = _newDraftActionKey;
        var flowChoices = _workspace.Current?.Definition.Assets
            .Where(asset => asset.Kind == ProjectWorkspaceService.PublicFlowKind)
            .Select(asset => new PublicFlowChoice(asset.Id.Value,
                asset.Revision, asset.Sha256, asset.Name))
            .ToArray() ?? [];
        // Resolve variables from the actual execution path before this node,
        // not from arbitrary DBC resources or later steps in the document.
        var ifVariables = original?.Type is ("If" or "Switch")
            ? _authoring.AvailableVariables(_transaction.Current, original.Id)
                .Select(x => new TestStepFieldChoice(x.Name,
                    x.Name + "（来自：" + x.Source + "）")).ToArray()
            : Array.Empty<TestStepFieldChoice>();
        InspectorRequested?.Invoke(new StepInspectorContext(original, initialActionKey,
            choices, _transaction.Current.Mappings.ToArray(), insertion?.RequiresCase == true,
            flowChoices, ifVariables, waveCatalogError,
            original is { Type: "WaveStop" or "WaveAnalyze" or "WaveCompare" }
                ? WaveCaptureBindingCatalog.Before(_transaction.Current, original.Id)
                : null, waveStandards, waveStartSteps));
    }

    public bool ApplyInspector(StepCompositionResult result)
    {
        if (IsBusy || _selectedItem is null || _applyingInspector) return false;
        _applyingInspector = true;
        try
        {
            if (!_inspectorAdding && _selectedItem.Step is { } original)
            {
                var existing = result.Mapping is null ? null :
                    _transaction.Current.Mappings.FirstOrDefault(x =>
                        string.Equals(x.Name, result.Mapping.Name,
                            StringComparison.OrdinalIgnoreCase));
                // An edited project DBC is already the active definition.
                // No second approval is needed for a TEST signal file revision.
                var projectDbcSelection = existing is not null &&
                    (existing.Kind is TestTargetKind.Signal or TestTargetKind.CanMessage) &&
                    existing.Kind == result.Mapping?.Kind;
                var approvedRebind = existing is not null && existing != result.Mapping &&
                    !projectDbcSelection;
                if (approvedRebind)
                {
                    if (!StepEditTransaction.CanRebindSamePhysicalIdentity(
                            existing!, result.Mapping!))
                    {
                        StatusMessage = "所选资源与此步骤原来的资源不是同一对象，请重新选择。";
                        return false;
                    }
                    var affected = _transaction.Current.Walk().Count(step =>
                        string.Equals(step.Properties.GetValueOrDefault("target",
                            step.Properties.GetValueOrDefault("profile", "")),
                            result.Mapping!.Name, StringComparison.OrdinalIgnoreCase));
                    if (!_dialogs.Confirm(
                            "是否将当前工程的这个资源应用到所有使用它的步骤？" +
                            "\n\n资源：" + result.Mapping!.Name +
                            "\n涉及步骤：" + affected +
                            "\n\n本次修改可以撤销。"))
                    {
                        StatusMessage = "已取消资源修改，测试步骤保持不变。";
                        return false;
                    }
                    _transaction.ReplaceWithExplicitRebind(
                        original.Id, result.Step, result.Mapping);
                }
                else
                    _transaction.ReplaceWithMapping(original.Id, result.Step, result.Mapping);
                if (!ValidateLatestAuthoringMutation()) return false;
                if (_newDraftId == original.Id)
                {
                    _newDraftId = null;
                    _newDraftActionKey = null;
                    _cancelledDraftId = null;
                    _cancelledDraftActionKey = null;
                }
                RefreshMappings();
                RefreshTree(original.Id);
                StatusMessage = approvedRebind
                    ? "步骤引用已更新。"
                    : "步骤属性已更新。";
            }
            else
            {
                var insertion = _pendingInsertion ??
                    StepInsertionTarget.Resolve(_selectedItem, StepInsertionMode.Append);
                insertion.ValidateNode(result.Step);
                _transaction.InsertWithMapping(insertion.Phase, insertion.ParentId,
                    insertion.Slot, insertion.Index, result.Step, result.Mapping);
                if (!ValidateLatestAuthoringMutation()) return false;
                RefreshMappings();
                RefreshTree(result.Step.Id);
                StatusMessage = "已添加步骤。";
            }
            return true;
        }
        catch (Exception error) when (IsEditorError(error))
        {
            StatusMessage = "无法应用步骤属性：" + error.Message;
            return false;
        }
        finally { _applyingInspector = false; }
    }


    private bool ValidateLatestAuthoringMutation()
    {
        var issues = _authoring.ValidateEditableDocument(_transaction.Current);
        if (issues.IsEmpty) return true;

        var selectedId = _selectedItem?.Step?.Id;
        var wasNewDraft = selectedId is { } id && _newDraftId == id;
        var parentId = _pendingInsertion?.ParentId;
        _transaction.Undo();
        if (wasNewDraft)
        {
            _newDraftId = null;
            _newDraftActionKey = null;
            _cancelledDraftId = null;
            _cancelledDraftActionKey = null;
        }
        _pendingInsertion = null;
        RefreshMappings();
        RefreshTree(wasNewDraft ? parentId : selectedId);
        StatusMessage = "步骤定义未通过结构验证，本次修改已撤销：" + issues[0];
        return false;
    }

    public DelegateCommand AddChildCommand { get; }
    public DelegateCommand AddStepCommand { get; }
    public DelegateCommand<string> QuickAddCommand { get; }
    public DelegateCommand AddAfterCommand { get; }
    public DelegateCommand EditParametersCommand { get; }
    public DelegateCommand DuplicateCommand { get; }
    public DelegateCommand DeleteCommand { get; }
    public DelegateCommand MoveUpCommand { get; }
    public DelegateCommand MoveDownCommand { get; }
    public DelegateCommand UndoCommand { get; }
    public DelegateCommand RedoCommand { get; }
    public DelegateCommand SaveCommand { get; }
    public DelegateCommand ReloadCommand { get; }
    public DelegateCommand PreflightCommand { get; }
    public DelegateCommand CopyStepCommand { get; }
    public DelegateCommand CopyAsPublicFlowCommand { get; }
    public DelegateCommand ExtractPublicFlowCommand { get; }
    public DelegateCommand InsertPublicFlowCommand { get; }
    public DelegateCommand PasteStepCommand { get; }
    /// <summary>
    /// Turn an existing selection into one reusable public-flow resource.
    /// An explicit extract command also replaces the contiguous source range
    /// with a pinned invocation in a single authoring transaction. A copy
    /// leaves the original TEST program untouched.
    /// </summary>
    private async Task CopyAsPublicFlowAsync(bool replaceSource)
    {
        if (!CanEditSelectedStep || !CanProceed() || IsBusy) return;
        if (!await SaveForCloseAsync()) return;
        StepNode[] roots;
        try { roots = SelectedClipboardRoots(); }
        catch (Exception error) when (IsEditorError(error))
        {
            StatusMessage = error.Message;
            return;
        }
        var sourceIds = roots.Select(x => x.Id).ToArray();
        if (replaceSource)
        {
            var selected = sourceIds.ToHashSet();
            var indices = StepTreeItem.Walk(StepRoots).Where(item =>
                item.Step is { } step && selected.Contains(step.Id))
                .Select(item => item.Index).OrderBy(x => x).ToArray();
            if (indices.Length != roots.Length ||
                indices[^1] - indices[0] + 1 != indices.Length)
            {
                StatusMessage = "请选择同一层级连续的步骤再提取。";
                return;
            }
        }
        if (roots.Any(root => TestDocument.WalkNodes([root])
            .Any(step => step.Type == "CallPublicFlow")))
        {
            StatusMessage = "所选步骤包含公共流程调用，请先拆分以免产生循环引用。";
            return;
        }
        var defaultName = roots.Length == 1 ? roots[0].Name + " · 公共流程" :
            roots[0].Name + " 等 " + roots.Length + " 步";
        var dialog = new ResourceNameDialog(
            replaceSource ? "提取为公共流程" : "复制为公共流程", defaultName);
        if (global::System.Windows.Application.Current.MainWindow is { IsLoaded: true } owner)
            dialog.Owner = owner;
        if (dialog.ShowDialog() != true) return;
        var flowName = dialog.ResourceName;
        IsBusy = true;
        try
        {
            var snapshot = TestStepClipboardSnapshot.Capture(
                _session.ProjectId.Value, _transaction.Current, roots);
            // Clone the whole range together: physical wave capture links may
            // span siblings and must be remapped before writing the FLOW asset.
            var staging = new StepEditTransaction(TestDocument.Create(flowName));
            staging.PasteSnapshots(TestPhase.Test, null, null, 0,
                snapshot.Trees, snapshot.RequiredMappings);
            var entry = await _workspace.CreatePublicFlowAsync(flowName);
            var opened = await _workspace.OpenPublicFlowEditorAsync(entry.Id);
            var saved = await _workspace.SavePublicFlowEditorAsync(opened,
                opened.Document with
                {
                    Body = staging.Current.Get(TestPhase.Test),
                    Mappings = snapshot.RequiredMappings
                });
            if (replaceSource)
            {
                var call = StepDescriptorCatalog.Builtins()
                    .CreateNodeForAction("call-public-flow")
                    .WithProperty("flowAssetId", entry.Id.Value.ToString("D"))
                    .WithProperty("flowRevision", saved.AssetRevision.ToString())
                    .WithProperty("flowSha", saved.FileHash);
                _transaction.ReplaceSelectionWithCall(sourceIds, call);
                if (!ValidateLatestAuthoringMutation()) return;
                RefreshTree(call.Id);
                StatusMessage = "已提取公共流程“" + flowName +
                    "”并替换选中步骤；Ctrl+Z 可恢复原步骤。";
            }
            else
            {
                StatusMessage = "已创建公共流程“" + flowName +
                    "”；原 TEST 步骤保留，可在其他用例直接调用。";
            }
        }
        catch (Exception error) when (error is IOException or InvalidDataException or
            UnauthorizedAccessException or ArgumentException or
            ProjectDataException or FormatException or InvalidOperationException)
        {
            StatusMessage = "公共流程创建未完成：" + error.Message;
            _dialogs.ShowError(StatusMessage);
        }
        finally { IsBusy = false; }
    }

    /// <summary>
    /// Direct TEST insertion of a saved project flow. A pinned call remains
    /// an editable TEST step and is expanded by the normal run compiler.
    /// </summary>
    private void InsertPublicFlowAtSelection()
    {
        if (IsBusy || _selectedItem is null || !CanProceed()) return;
        if (_workspace.Current?.Definition.Assets.Any(x =>
            x.Kind == ProjectWorkspaceService.PublicFlowKind) != true)
        {
            StatusMessage = "当前工程还没有公共流程。请先在工程资源中创建或从公共资源库加入。";
            return;
        }
        BeginInsertAtSelection("call-public-flow");
    }

    private void CopyToClipboard()
    {
        if (!CanEditSelectedStep || !CanProceed()) return;
        try
        {
            var roots = SelectedClipboardRoots();
            var liveIds = roots.Select(root => root.Id).ToHashSet();
            var source = _transaction.Current.Walk().Where(node =>
                liveIds.Contains(node.Id)).ToDictionary(node => node.Id);
            var snapshot = TestStepClipboardSnapshot.Capture(_session.ProjectId.Value,
                _transaction.Current, roots.Select(root => source[root.Id]).ToArray());
            TestStepClipboard.Copy(snapshot);
            StatusMessage = roots.Length == 1
                ? "已复制步骤，可切换到其他用例粘贴。"
                : "已复制 " + roots.Length + " 个步骤，可切换到其他用例粘贴。";
        }
        catch (Exception error) when (IsEditorError(error))
        {
            StatusMessage = "复制步骤失败：" + error.Message;
        }
    }

    private void PasteFromClipboard()
    {
        if (IsBusy || _selectedItem is not { } selected || !CanProceed()) return;
        var snapshot = TestStepClipboard.Current;
        if (snapshot is null)
        {
            StatusMessage = "请先复制一个步骤或步骤分组。";
            return;
        }
        if (!snapshot.CanPasteInto(_session.ProjectId.Value))
        {
            StatusMessage = "来源步骤引用了其他 ECU 工程的资源。请先把公共资源加入当前工程，再配置调用；不会自动借用原工程的绑定。";
            return;
        }
        try
        {
            var location = ResolveLiveTreeItem(selected)
                ?? throw new InvalidOperationException("插入位置已变化，请重新选择。");
            var mode = location.Kind == StepTreeItemKind.Step
                ? StepInsertionMode.After : StepInsertionMode.Append;
            var insertion = StepInsertionTarget.Resolve(location, mode);
            foreach (var copiedNode in snapshot.Trees)
                insertion.ValidateNode(copiedNode);
            var inserted = _transaction.PasteSnapshots(insertion.Phase,
                insertion.ParentId, insertion.Slot, insertion.Index,
                snapshot.Trees, snapshot.RequiredMappings);
            if (!ValidateLatestAuthoringMutation()) return;
            RefreshMappings();
            RefreshTree(inserted[0]);
            StatusMessage = inserted.Length == 1
                ? "已粘贴独立步骤，可编辑、撤销或再次粘贴。"
                : "已粘贴 " + inserted.Length + " 个独立步骤，可一次撤销。";
        }
        catch (Exception error) when (IsEditorError(error))
        {
            StatusMessage = "无法粘贴步骤：" + error.Message;
        }
    }
    public DelegateCommand AddMappingCommand { get; }
    public DelegateCommand RemoveMappingCommand { get; }
    public DelegateCommand PrepareRunApprovalCommand { get; }
    public DelegateCommand RunCommand { get; }
    public DelegateCommand RunSelectedStepCommand { get; }
    public DelegateCommand RunToStepCommand { get; }
    public DelegateCommand ToggleBreakpointCommand { get; }
    public DelegateCommand ContinueDebugCommand { get; }
    public DelegateCommand StepDebugCommand { get; }
    public DelegateCommand SkipDebugCommand { get; }
    public DelegateCommand StopRunCommand { get; }

    /// <summary>
    /// Single entry for mouse, keyboard and programmatic STEP navigation.
    /// Never publish a new Inspector until the previous draft is validated.
    /// The identity is stable across immutable TEST tree rebuilds.
    /// </summary>
    public void SelectItem(StepTreeItem? requested)
    {
        var desired = StepSelectionKey.Of(requested);
        if (desired is null) return;
        if (desired == _interaction.Selection && ReferenceEquals(_selectedItem, requested))
            return;
        if (!_interaction.TryNavigate(desired, () => _selectedItem is null || CanProceed()))
        {
            RaisePropertyChanged(nameof(SelectedRow));
            return;
        }
        // A real click is almost always on a row from the current
        // immutable projection. Reuse the already indexed row identity
        // instead of walking the entire authored TEST tree on every click.
        var live = requested is not null && _stepRowsByItem.ContainsKey(requested)
            ? requested : desired.Value.FindIn(StepRoots);
        if (live is null)
        {
            _interaction.Restore(StepSelectionKey.Of(_selectedItem));
            RaisePropertyChanged(nameof(SelectedRow));
            StatusMessage = "步骤位置已变化，请重新选择。";
            return;
        }
        SelectProjection(live);
    }

    private void SelectProjection(StepTreeItem? item)
    {
        if (_selectedItem is not null) _selectedItem.IsSelected = false;
        _selectedItem = item;
        if (item is not null) item.IsSelected = true;
        var wasSyncing = _syncingRowSelection;
        _syncingRowSelection = true;
        try
        {
            SelectedRow = item is not null &&
                _stepRowsByItem.TryGetValue(item, out var selected)
                ? selected : null;
        }
        finally { _syncingRowSelection = wasSyncing; }
        UpdateInspector();
        _pendingInsertion = null;
        _inspectorAdding = item?.Kind != StepTreeItemKind.Step;
        // Selection is observation only. Explicit edit or a new provisional
        // step requests the property editor; ordinary navigation never loads DBC.
        _interaction.NextInspectorRequest();
        if (item?.Step is { } draft && draft.Id == _newDraftId)
            _ = PublishInspectorAsync(draft, _newDraftActionKey);
    }

    private void UpdateInspector()
    {
        InspectorProperties.Clear();
        if (_selectedItem?.Step is { } step)
        {
            foreach (var property in step.Properties
                .Where(x => StepUiCatalog.IsOperatorProperty(x.Key))
                .OrderBy(x => x.Key, StringComparer.Ordinal))
                InspectorProperties.Add(new KeyValuePair<string, string>(
                    StepUiCatalog.PropertyLabel(property.Key), property.Value));
        }
        RaisePropertyChanged(nameof(SelectedTitle));
        RaisePropertyChanged(nameof(SelectedTypeLabel));
        RaisePropertyChanged(nameof(SelectedId));
        RaisePropertyChanged(nameof(SelectedDescription));
        // A mouse click changes only selection-dependent commands. Raising
        // 30 unrelated CanExecute notifications on every click stalls the
        // virtualized step grid with large authored CASE trees.
        RefreshSelectionCommands();
    }

    private string DefaultTargetName(string stepType)
    {
        bool Suitable(TestTargetMapping m) => stepType switch
        {
            "Read" or "WaitUntil" or "WaveStart" => m.Kind == TestTargetKind.Signal,
            "Write" => m.Kind is TestTargetKind.Button or TestTargetKind.CanMessage or TestTargetKind.Ignition,
            _ => false
        };
        return Mappings.FirstOrDefault(x => x.Name == SelectedMapping?.Name && Suitable(x))?.Name
            ?? Mappings.FirstOrDefault(Suitable)?.Name ?? "";
    }

    public Task<IReadOnlyList<MappingChoice>> LoadWaveProfilesForInspectorAsync() =>
        TestTargetCatalog.LoadWaveProfilesAsync(_workspace);

    private async Task<IReadOnlyList<MappingChoice>> AvailableObjectsAsync()
    {
        var context = _workspace.Current;
        if (!ReferenceEquals(context, _choiceContext))
        {
            _choiceContext = context;
            _choiceCache = null;
            _choiceLoading = null;
        }
        if (_choiceCache is not null) return _choiceCache;
        try
        {
            var loading = _choiceLoading ??= TestTargetCatalog.LoadAsync(_workspace);
            var choices = await loading;
            if (ReferenceEquals(context, _workspace.Current))
                _choiceCache = choices;
            return choices;
        }
        catch (Exception error) when (error is IOException or InvalidDataException or
                                      UnauthorizedAccessException or ArgumentException or ProjectDataException)
        {
            _choiceLoading = null;
            StatusMessage = "部分工程操作对象无法加载：" + error.Message +
                "；仍可使用等待、条件、IGN 和无 DBC 的原始 CAN 操作。";
            return [new MappingChoice("台架 / IGN", new TestTargetMapping("IGN",
                TestTargetKind.Ignition, default, 0, ""))];
        }
    }

    private void Duplicate()
    {
        if (!CanEditSelectedStep || _selectedItem?.Step is not { } node || !CanProceed()) return;
        var selected = _selectedItem;
        var before = _transaction.Current.Walk().Select(x => x.Id).ToHashSet();
        try
        {
            var location = selected.CoordinatesForSibling();
            _transaction.Copy(node.Id, selected.Phase, location.ParentId, location.Slot, location.Index);
            var clonedId = _transaction.Current.Walk().First(x => !before.Contains(x.Id)).Id;
            RefreshTree(clonedId);
            StatusMessage = "已复制步骤。";
        }
        catch (Exception e) when (IsEditorError(e)) { _dialogs.ShowError(e.Message); }
    }

    private void Delete()
    {
        if (!CanEditSelectedStep || !CanProceed()) return;
        StepNode[] roots;
        try { roots = SelectedClipboardRoots(); }
        catch (Exception error) when (IsEditorError(error))
        {
            StatusMessage = error.Message;
            return;
        }
        var message = roots.Length == 1
            ? "删除此步骤及其全部子步骤？可通过撤销恢复。"
            : "删除选中的 " + roots.Length + " 个步骤及其子步骤？可一次撤销恢复。";
        if (!_dialogs.Confirm(message)) return;
        Mutate(() => _transaction.DeleteMany(roots.Select(root => root.Id).ToArray()),
            null, roots.Length == 1 ? "步骤已删除（可撤销）" :
                "已删除 " + roots.Length + " 个步骤（可一次撤销）");
    }

    public void MoveSelectedItemsRelative(IReadOnlyCollection<StepTreeItem> items,
        StepTreeItem target, bool after)
    {
        ArgumentNullException.ThrowIfNull(items);
        ArgumentNullException.ThrowIfNull(target);
        if (IsBusy || !CanProceed()) return;
        if (target.Step is not { } destination) return;
        var ids = items.Where(x => x.Kind == StepTreeItemKind.Step &&
            x.Step is not null).Select(x => x.Step!.Id).Distinct().ToArray();
        if (ids.Length == 0) return;
        Mutate(() => _transaction.MoveSelectionRelative(ids, destination.Id, after),
            ids[0], ids.Length == 1
                ? "步骤已移动（可撤销）"
                : "已移动 " + ids.Length + " 个步骤（可一次撤销）");
    }

    private void Move(int direction)
    {
        if (!CanEditSelectedStep || !CanProceed()) return;
        if (_selectedBatchStepIds.Length > 1)
        {
            var ids = _selectedBatchStepIds.ToArray();
            Mutate(() => _transaction.MoveSelection(ids, direction), ids[0],
                "已批量调整步骤顺序（可一次撤销）");
            return;
        }
        if (_selectedItem?.Step is not { } node) return;
        if (direction == -1 && !CanMoveUp || direction == 1 && !CanMoveDown)
            return;
        var selected = _selectedItem;
        var sibling = selected.CoordinatesForSibling(0);
        var destination = direction < 0 ? selected.Index - 1 : selected.Index + 2;
        Mutate(() => _transaction.Move(node.Id, selected.Phase, sibling.ParentId,
            sibling.Slot, destination), node.Id, "步骤顺序已调整（可撤销）");
    }

    private void Undo()
    {
        if (IsBusy || !CanProceed()) return;
        if (HasNewStepDraft)
        {
            CancelInspectorEdit();
            return;
        }
        if (!_transaction.CanUndo || !CanProceed()) return;
        _transaction.Undo();
        _cancelledDraftId = null;
        _cancelledDraftActionKey = null;
        RefreshTree(_selectedItem?.Step?.Id);
        StatusMessage = "已撤销";
    }
    private void Redo()
    {
        if (!_transaction.CanRedo || IsBusy || !CanProceed()) return;
        _transaction.Redo();
        if (_cancelledDraftId is { } cancelled &&
            _transaction.Current.Walk().Any(x => x.Id == cancelled))
        {
            _newDraftId = cancelled;
            _newDraftActionKey = _cancelledDraftActionKey;
            _cancelledDraftId = null;
            _cancelledDraftActionKey = null;
            RefreshTree(cancelled);
            StatusMessage = "已恢复未完成的新步骤；请先应用浮窗属性。";
            return;
        }
        _cancelledDraftId = null;
        _cancelledDraftActionKey = null;
        RefreshTree(_selectedItem?.Step?.Id);
        StatusMessage = "已重做";
    }

    private void Mutate(Action action, StepId? select, string status)
    {
        try
        {
            action();
            RefreshTree(select);
            StatusMessage = status;
        }
        catch (Exception error) when (IsEditorError(error)) { _dialogs.ShowError(error.Message); }
    }

    private void RefreshMappings()
    {
        var selectedName = SelectedMapping?.Name;
        Mappings.Clear();
        foreach (var item in _transaction.Current.Mappings) Mappings.Add(item);
        SelectedMapping = Mappings.FirstOrDefault(x => x.Name == selectedName) ?? Mappings.FirstOrDefault();
        RaisePropertyChanged(nameof(MappingInfo));
        RaisePropertyChanged(nameof(ExpectedApproval));
    }

    private Task AddMappingAsync()
    {
        StatusMessage = "请选择要操作的工程资源。";
        return Task.CompletedTask;
    }

    private void RemoveMapping()
    {
        if (SelectedMapping is not { } choice || IsBusy) return;
        try
        {
            _transaction.RemoveMapping(choice.Name);
            RefreshMappings();
            RefreshTree(_selectedItem?.Step?.Id);
            StatusMessage = "已移除映射：" + choice.Name;
        }
        catch (Exception e) when (IsEditorError(e)) { _dialogs.ShowError(e.Message); }
    }

    private void ReportResourceIssuesOnOpen()
    {
        var issues = TestResourceReferenceIssues.Find(_transaction.Current,
            _workspace.Current);
        if (issues.Count == 0) return;
        StatusMessage = "用例有 " + issues.Count +
            " 处需要修正的资源绑定。首项：" + issues[0];
        RunSummary = "运行前需要修正资源引用：" + issues[0];
    }

    private bool CheckResourceReferences(TestDocument candidate, bool blockRun)
    {
        var issues = TestResourceReferenceIssues.Find(candidate, _workspace.Current);
        if (issues.Count == 0) return true;
        var description = issues.Count + " 处步骤资源需要修正。首项：" +
            issues[0];
        StatusMessage = description;
        if (blockRun)
        {
            RunVisualStatus = "需修正";
            RunCurrentStep = description;
            RunSummary = description;
        }
        return false;
    }

    /// <summary>
    /// A fully specified literal CAN frame cannot depend on DBC revisions.
    /// Normalize only independently verifiable HEX sends in the existing
    /// undoable document transaction. Ambiguous sends remain editable and
    /// visible to normal TEST validation; never synthesize bytes.
    /// </summary>
    private void NormalizeLiteralCanSends()
    {
        try
        {
            _transaction.ConvertDbcCanSendsToRaw();
        }
        catch (Exception error) when (IsEditorError(error))
        {
            StatusMessage = "部分 CAN 发送配置需要核对： " + error.Message;
        }
    }

    /// <summary>
    /// Metadata checks make mismatches visible immediately at edit time.
    /// The explicit Check/Run operations also read actual pinned DBC bytes
    /// and verify message/signal identities, before any physical CAN write.
    /// </summary>
    private async Task<bool> ValidateResourceReferencesAsync(
        TestDocument candidate, bool blockRun)
    {
        if (!CheckResourceReferences(candidate, blockRun)) return false;
        var project = _workspace.Current;
        if (project is null) return true;
        foreach (var mapping in TestRunStepScope.RequiredMappings(candidate))
        {
            if (mapping.Kind is TestTargetKind.Ignition or
                TestTargetKind.RawCan or TestTargetKind.RawKey)
                continue;
            try
            {
                await AutomaticTestResourceContract.ValidateMappingAsync(
                    project, mapping, CancellationToken.None);
            }
            catch (Exception error) when (IsEditorError(error))
            {
                var owner = TestRunStepScope.EnabledSteps(candidate)
                    .FirstOrDefault(n => string.Equals(
                        n.Properties.GetValueOrDefault("target",
                            n.Properties.GetValueOrDefault("profile", "")),
                        mapping.Name, StringComparison.OrdinalIgnoreCase));
                var message = "步骤「" + (owner?.Name ?? mapping.Name) +
                    "」资源「" + mapping.Name + "」检查失败：" +
                    error.Message + (mapping.Kind == TestTargetKind.CanMessage
                        ? "。请双击步骤核对 CAN ID、帧格式和 DATA。"
                        : "。请双击该步骤重新选择资源并保存。");
                StatusMessage = message;
                if (blockRun)
                {
                    RunVisualStatus = "需修正";
                    RunCurrentStep = message;
                    RunSummary = message;
                }
                return false;
            }
        }
        try
        {
            await _realTest.ValidateWaveStandardsAsync(candidate);
        }
        catch (Exception error) when (IsEditorError(error))
        {
            var message = "波形标准或采集范围检查失败：" + error.Message;
            StatusMessage = message;
            if (blockRun)
            {
                RunVisualStatus = "需修正";
                RunCurrentStep = message;
                RunSummary = message;
            }
            return false;
        }
        return true;
    }

    private async Task PreflightOnlyAsync()
    {
        if (HasNewStepDraft)
        {
            StatusMessage = "请先完成步骤编辑。";
            return;
        }
        if (IsBusy) return;
        try
        {
            if (!await ValidateResourceReferencesAsync(
                    _transaction.Current, blockRun: false))
                return;
            var plan = _realTest.Prepare(_transaction.Current);
            if (!plan.Diagnostics.IsEmpty)
            {
                StatusMessage = "运行前检查未通过：" + plan.Diagnostics.Length +
                    " 项问题；首项：" + plan.Diagnostics[0];
                return;
            }
            StatusMessage = "检查通过，可以运行当前用例。";
        }
        catch (Exception error) when (IsEditorError(error))
        {
            StatusMessage = "运行前检查未通过：" + error.Message;
        }
    }

    private void PrepareRealRunApproval() => PrepareRunApproval(null);

    private void PrepareRunApproval(StepId? singleStep)
    {
        if (IsBusy || IsDirty || HasNewStepDraft || !CanProceed()) return;
        _preparedStationEpoch = 0;
        _preparedDutIdentity = "";
        _preparedStepId = null;
        _preparedRunDocument = null;
        RunApproval = "";
        if (!_realTest.IsHardwareConnected || _realTest.ConnectedStationEpoch <= 0)
        {
            StatusMessage = "主控未连接。";
            RefreshCommands();
            return;
        }
        if (DutIdentity.Length > 0 &&
            (string.IsNullOrWhiteSpace(DutIdentity) ||
             DutIdentity != DutIdentity.Trim() || DutIdentity.Length > 256 ||
             DutIdentity.Any(char.IsControl)))
        {
            StatusMessage = "ECU 编号可以留空进行开发诊断；如填写，必须是真实且格式合法的编号。";
            RefreshCommands();
            return;
        }
        try
        {
            var approvedEpoch = _realTest.ConnectedStationEpoch;
            var runDocument = singleStep is { } id
                ? TestRunStepScope.ForSingleStep(_transaction.Current, id)
                : _transaction.Current;
            if (!CheckResourceReferences(runDocument, false)) return;
            var plan = _realTest.Prepare(runDocument);
            if (!plan.Diagnostics.IsEmpty)
            {
                StatusMessage = "运行准备失败：" + plan.Diagnostics[0];
                return;
            }
            if (!_realTest.IsHardwareConnected ||
                _realTest.ConnectedStationEpoch != approvedEpoch)
                throw new IOException("准备运行期间 USB 主控会话变化，请重新确认。");
            _preparedStationEpoch = approvedEpoch;
            _preparedDutIdentity = DutIdentity;
            _preparedStepId = singleStep;
            _preparedRunDocument = runDocument;
            RunApproval = RealTestWorkbenchService.ExpectedApproval(plan);
            RefreshCommands();
            StatusMessage = DutIdentity.Length == 0
                ? "未填写 ECU 编号：作为开发诊断运行，不计入出厂统计。"
                : "当前用例已准备运行。";
            RunSummary = singleStep is null
                ? "已确认当前测试用例 · 尚未执行"
                : "已确认单步骤诊断 · 尚未执行";
        }
        catch (Exception error) when (IsEditorError(error))
        {
            StatusMessage = "无法开始运行：" + error.Message;
        }
    }

    /// <summary>One visible run action: do the same version-pinned preflight/authorization
    /// as the former separate confirmation button before entering the existing executor.
    /// FLASH is a separate project-level programming workflow.</summary>
    private async Task RunCurrentCaseInteractiveAsync()
    {
        if (_runLaunchPending || HasNewStepDraft || !CanProceed()) return;
        _runLaunchPending = true;
        _runLaunchCancelled = false;
        RunVisualStatus = "正在准备";
        RunCurrentStep = "正在保存与核对当前测试用例…";
        RunLatestFact = "";
        RunLatestFactIsError = false;
        RunSummary = "正在准备本次真实用例执行…";
        RefreshCommands();
        try
        {
            // Auto-save may already own the TEST file. Await that operation
            // instead of ignoring the first button click while IsBusy=true.
            if (IsBusy)
            {
                var saving = _saveCompletion?.Task;
                if (saving is null)
                {
                    RunVisualStatus = "暂不能运行";
                    RunCurrentStep = "当前正在执行其他操作";
                    return;
                }
                await saving;
            }
            if (_runLaunchCancelled) return;
            if (!await SaveForCloseAsync())
            {
                RunVisualStatus = "准备失败";
                RunCurrentStep = StatusMessage;
                return;
            }
            if (_runLaunchCancelled) return;
            await SynchronizeSavedRevisionAsync();
            if (_runLaunchCancelled) return;
            if (!await ValidateResourceReferencesAsync(_transaction.Current, true))
                return;
            if (IsBusy || IsDirty ||
                _workspace.Current?.Definition.Assets.SingleOrDefault(
                    a => a.Id == _session.AssetId)?.Revision != _session.AssetRevision)
            {
                RunVisualStatus = "准备失败";
                RunCurrentStep = "TEST 内容在准备后发生变化，请保存并重新运行";
                StatusMessage = RunCurrentStep;
                return;
            }

            var needsPreparation = _preparedRunDocument is null || _preparedStepId is not null ||
                _preparedStationEpoch != _realTest.ConnectedStationEpoch ||
                _preparedDutIdentity != DutIdentity;
            if (!needsPreparation)
            {
                needsPreparation = _realTest.Prepare(_transaction.Current).Fingerprint !=
                    _realTest.Prepare(_preparedRunDocument!).Fingerprint;
            }
            if (needsPreparation) PrepareRunApproval(null);
            if (_runLaunchCancelled) return;
            if (_preparedRunDocument is null || _preparedStepId is not null)
            {
                RunVisualStatus = "准备失败";
                RunCurrentStep = StatusMessage;
                return;
            }
            if (_runToTarget is { } runTo &&
                !TestRunStepScope.EnabledSteps(_transaction.Current)
                    .Any(node => node.Id == runTo))
            {
                RunVisualStatus = "准备失败";
                RunCurrentStep = "运行到目标步骤已变更或禁用，请重新选择。";
                return;
            }
            await RunRealAsync();
            if (RunVisualStatus == "正在准备")
            {
                // RunRealAsync can reject an invalid/mismatched authorization
                // before opening a physical run. This must not look like a
                // button click that did nothing.
                RunVisualStatus = "未启动";
                RunCurrentStep = StatusMessage;
            }
        }
        catch (OperationCanceledException) when (_runLaunchCancelled)
        {
            RunVisualStatus = "已取消";
            RunCurrentStep = "运行准备已取消，未启动实体操作";
            RunSummary = "已取消本次运行准备。";
            StatusMessage = RunSummary;
        }
        catch (Exception error) when (error is not OutOfMemoryException)
        {
            RunVisualStatus = "无法运行";
            RunCurrentStep = error.Message;
            RunSummary = "无法开始运行：" + error.Message;
            StatusMessage = RunSummary;
        }
        finally
        {
            if (_runLaunchCancelled && RunVisualStatus == "正在准备")
            {
                RunVisualStatus = "已取消";
                RunCurrentStep = "本次运行未启动";
            }
            _runLaunchPending = false;
            RefreshCommands();
        }
    }

    private async Task RunToSelectedStepInteractiveAsync()
    {
        // The full-case launcher already waits for a pending auto-save.
        // Blocking here turns "运行到" into a button that appears to do
        // nothing precisely when the engineer has just edited a step.
        if (_runLaunchPending || HasNewStepDraft || !CanProceed() ||
            SelectedItem is not { Kind: StepTreeItemKind.Step,
                Phase: TestPhase.Test, Step: { } step }) return;
        if (!TestRunStepScope.EnabledSteps(_transaction.Current)
            .Any(node => node.Id == step.Id))
        {
            StatusMessage = "所选步骤或其上级已禁用，不能运行到该步骤。";
            return;
        }
        _runToTarget = step.Id;
        try { await RunCurrentCaseInteractiveAsync(); }
        finally { _runToTarget = null; }
    }

    private async Task RunSelectedStepInteractiveAsync()
    {
        if (_runLaunchPending || HasNewStepDraft || !CanProceed()) return;
        var selected = SelectedItem?.Step?.Id;
        if (selected is null) return;
        _runLaunchPending = true;
        _runLaunchCancelled = false;
        var launchedRealRun = false;
        RefreshCommands();
        try
        {
        // A genuine auto-save may be in flight just after the user's last
        // keystroke. Wait for that exact task rather than dropping the first
        // "运行此步骤" click, but never bypass another busy operation.
        if (IsBusy)
        {
            var saving = _saveCompletion?.Task;
            if (saving is null)
            {
                StatusMessage = "当前正在执行其他操作，暂不能运行步骤。";
                return;
            }
            try { await saving; }
            catch (Exception error) when (IsEditorError(error))
            {
                StatusMessage = "保存当前步骤失败：" + error.Message;
                return;
            }
            if (IsBusy || SelectedItem?.Step?.Id != selected)
            {
                StatusMessage = "保存期间步骤或执行状态已变化，请重新运行。";
                return;
            }
        }
        if (_runLaunchCancelled || !await SaveForCloseAsync()) return;
        if (_runLaunchCancelled) return;
        await SynchronizeSavedRevisionAsync();
        if (_runLaunchCancelled) return;
        if (IsBusy || IsDirty || _workspace.Current?.Definition.Assets.SingleOrDefault(a => a.Id == _session.AssetId)?.Revision != _session.AssetRevision) return;
        if (selected is not null && SelectedItem?.Step?.Id != selected) { StatusMessage = "用例已更新，请重新选择运行步骤。"; return; }
        if (SelectedItem?.Step is not { } step) return;
        if (!await ValidateResourceReferencesAsync(
                TestRunStepScope.ForSingleStep(_transaction.Current, step.Id),
                blockRun: false)) return;
        if (!_realTest.IsHardwareConnected || _realTest.ConnectedStationEpoch <= 0)
        {
            StatusMessage = "主控未连接，无法运行步骤。";
            return;
        }
        var periodicOnly = step.Type == "Write" &&
            int.TryParse(step.Properties.GetValueOrDefault("periodMs", "0"),
                out var cycleMs) && cycleMs > 0;
        var scopeDescription = step.Type == "WaveCheck"
            ? "从采集起点运行到波形判定结束。"
            : "只执行当前步骤及其子步骤。";
        if (!_dialogs.Confirm("将对真实 ECU 执行所选测试范围：\n" +
                step.Name + "（" + step.Type + "）\n\n" +
                scopeDescription +
                "本次操作可能改变 ECU 状态。" +
                (periodicOnly
                    ? "\n\n注意：周期 CAN 在此步骤结束后仍继续发送，" +
                      "直到显式停止、配置时长到期或 USB 断开。"
                    : "") + "\n\n继续？"))
            return;
        if (_preparedRunDocument is null || _preparedStepId != step.Id ||
            _preparedStationEpoch != _realTest.ConnectedStationEpoch ||
            _preparedDutIdentity != DutIdentity)
            PrepareRunApproval(step.Id);
        if (_preparedRunDocument is null || _preparedStepId != step.Id) return;
        if (_runLaunchCancelled) return;
        launchedRealRun = true;
        await RunRealAsync(singleStep: true);
        }
        catch (OperationCanceledException) when (_runLaunchCancelled)
        {
            RunVisualStatus = "已取消";
            RunCurrentStep = "步骤运行准备已取消";
            StatusMessage = "已取消本次独立步骤调试。";
        }
        catch (Exception error) when (error is not OutOfMemoryException)
        {
            StatusMessage = "无法运行所选步骤：" + error.Message;
            RunVisualStatus = "无法运行";
            RunCurrentStep = error.Message;
        }
        finally
        {
            if (_runLaunchCancelled && !launchedRealRun && !IsBusy)
            {
                RunVisualStatus = "已取消";
                RunCurrentStep = "本次运行未启动";
            }
            _runLaunchPending = false;
            RefreshCommands();
        }
    }

    private async Task RunRealAsync(bool singleStep = false)
    {
        if (IsBusy || IsDirty || HasNewStepDraft || !CanProceed()) return;
        if (_preparedRunDocument is null ||
            (singleStep ? _preparedStepId != SelectedItem?.Step?.Id
                : _preparedStepId is not null))
        {
            StatusMessage = singleStep
                ? "请重新选中并确认要运行的步骤。"
                : "请先确认当前完整测试用例。";
            return;
        }
        TestDocument candidate;
        try
        {
            candidate = singleStep && _preparedStepId is { } id
                ? TestRunStepScope.ForSingleStep(_transaction.Current, id)
                : _transaction.Current;
            if (_realTest.Prepare(candidate).Fingerprint !=
                _realTest.Prepare(_preparedRunDocument).Fingerprint)
                throw new InvalidOperationException("运行快照已变化。");
        }
        catch (Exception error) when (IsEditorError(error))
        {
            StatusMessage = "用例已更改，请重新确认：" + error.Message;
            RunApproval = "";
            return;
        }
        if (!_realTest.IsHardwareConnected || _preparedStationEpoch <= 0 ||
            _realTest.ConnectedStationEpoch != _preparedStationEpoch ||
            DutIdentity != _preparedDutIdentity)
        {
            RunApproval = "";
            _preparedStationEpoch = 0;
            _preparedDutIdentity = "";
            StatusMessage = "主控 USB 会话或 DUT 身份已改变；请重新连接/核对并确认当前用例。";
            RefreshCommands();
            return;
        }
        if (string.IsNullOrWhiteSpace(RunApproval) ||
            !string.Equals(RunApproval, ExpectedApproval, StringComparison.Ordinal))
        {
            StatusMessage = "请先确认当前用例。";
            return;
        }
        if (DutIdentity.Length > 0 &&
            (string.IsNullOrWhiteSpace(DutIdentity) ||
             DutIdentity != DutIdentity.Trim() || DutIdentity.Length > 256 ||
             DutIdentity.Any(char.IsControl)))
        {
            StatusMessage = "ECU 编号格式不正确；开发调试可留空。";
            return;
        }
        var actualRunToTarget = singleStep ? null : _runToTarget;
        var reachedRunToTarget = false;
        _singleRunCancellation = new CancellationTokenSource();
        IsDebugPaused = false;
        _pausedDebugPhase = null;
        IsBusy = true;
        RunFacts.Clear();
        RunFactRows.Clear();
        RefreshRows(); // Once at run start; step notifications update their rows in place.
        var displayGeneration = ++_runDisplayGeneration;
        RunVisualStatus = "正在运行";
        RunCurrentStep = "等待真实执行器进入步骤…";
        RunLatestFact = "";
        RunLatestFactIsError = false;
        RunSummary = singleStep
            ? "单步运行中 · MCU 周期 CAN 启动后会保持…"
            : "用例运行中 · MCU 周期 CAN 不因用例结束停止…";
        StopRunCommand.RaiseCanExecuteChanged();
        void OnPhysicalStepStarted(StepId step, string name, TestPhase phase)
        {
            var dispatcher = System.Windows.Application.Current?.Dispatcher;
            if (dispatcher is null) return;
            void ShowStarted()
            {
                if (displayGeneration != _runDisplayGeneration) return;
                RunVisualStatus = "正在运行";
                RunCurrentStep = "当前：" + name;
                // A WPF event must never block the actual TEST or USB worker.
                if (_stepRowsById.TryGetValue(step, out var activeRows))
                    foreach (var row in activeRows) row.MarkRunning();
                ActiveRunStepChanged?.Invoke(step);
            }
            if (dispatcher.CheckAccess()) ShowStarted();
            else _ = dispatcher.BeginInvoke((Action)ShowStarted);
        }

        void OnPhysicalStep(RealStepFact fact)
        {
            var dispatcher = System.Windows.Application.Current?.Dispatcher;
            if (dispatcher is null) return;
            void ShowStep()
            {
                if (displayGeneration != _runDisplayGeneration) return;
                RunFacts.Add(fact);
                RunFactRows.Add(new OperatorStepRunRow(
                    OperatorStepType(fact.Type), OperatorExecutionStatus(fact),
                    fact.Actual, OperatorExecutionDetail(fact.Detail)));
                RunSummary = "运行中 · 已产生 " + RunFacts.Count + " 条真实步骤记录";
                var status = OperatorExecutionStatus(fact);
                var actual = string.IsNullOrWhiteSpace(fact.Actual) ? "" :
                    " · 实测 " + fact.Actual;
                RunLatestFactIsError = fact.Status is
                    RealStepStatus.Timeout or RealStepStatus.NoData or
                    RealStepStatus.InvalidData or RealStepStatus.DeviceError ||
                    status == "判定失败";
                RunLatestFact = "最近：" + fact.Type + " · " + status + actual +
                    (string.IsNullOrWhiteSpace(fact.Expected) ? "" :
                        " / 期望 " + fact.Expected) +
                    (string.IsNullOrWhiteSpace(fact.Detail) ? "" :
                        " · " + OperatorExecutionDetail(fact.Detail));
                // No full StepRows.Clear/Add on each step: preserves scroll,
                // selection and WPF virtualization, avoiding UI stutter.
                if (_stepRowsById.TryGetValue(fact.Step, out var finishedRows))
                    foreach (var row in finishedRows) row.ApplyExecutionFact(fact);
            }
            if (dispatcher.CheckAccess()) ShowStep();
            else _ = dispatcher.BeginInvoke((Action)ShowStep);
        }
        void OnEngineeringStepPaused(StepId step, string name, TestPhase phase)
        {
            // The engine raised this event at the real paused StepId. Record
            // that fact NOW, not in a deferred WPF repaint: a delayed
            // Dispatcher callback can arrive after ExecuteAsync completes.
            if (actualRunToTarget == step)
                System.Threading.Volatile.Write(ref reachedRunToTarget, true);
            var dispatcher = System.Windows.Application.Current?.Dispatcher;
            if (dispatcher is null) return;
            void ShowPaused()
            {
                if (displayGeneration != _runDisplayGeneration || !IsBusy)
                    return;
                IsDebugPaused = true;
                _pausedDebugPhase = phase;
                RunVisualStatus = "已暂停";
                RunCurrentStep = "暂停于：" + name + "（尚未执行）";
                ActiveRunStepChanged?.Invoke(step);
                RefreshCommands();
            }
            if (dispatcher.CheckAccess()) ShowPaused();
            else _ = dispatcher.BeginInvoke((Action)ShowPaused);
        }
        _realTest.StepBegan += OnPhysicalStepStarted;
        _realTest.StepReported += OnPhysicalStep;
        _realTest.EngineeringStepPaused += OnEngineeringStepPaused;
        try
        {
            var result = await _realTest.ExecuteAsync(candidate, RunApproval,
                DutIdentity, _singleRunCancellation!.Token,
                isolatedStep: singleStep,
                enableEngineeringBreakpoints: !singleStep,
                pauseAtStep: singleStep ? null : _runToTarget);
            RunFacts.Clear();
            RunFactRows.Clear();
            foreach (var fact in result.Facts)
            {
                RunFacts.Add(fact);
                RunFactRows.Add(new OperatorStepRunRow(
                    OperatorStepType(fact.Type),
                    OperatorExecutionStatus(fact),
                    fact.Actual, OperatorExecutionDetail(fact.Detail)));
            }
            // Reconcile buffered UI events once, after the authoritative
            // RECORD result is available. No repeated full-list refresh.
            ++_runDisplayGeneration;
            RefreshRows();
            RunVisualStatus = result.Verdict switch
            {
                RealTestVerdict.Passed => "判定通过",
                RealTestVerdict.CompletedNoAssertion => "动作已完成",
                RealTestVerdict.Failed => "判定失败",
                RealTestVerdict.Aborted => "已停止",
                RealTestVerdict.Error => "运行异常",
                _ => "未得结论"
            };
            RunCurrentStep = "本次用例已结束 · " + OperatorVerdict(result.Verdict);
            RunLatestFactIsError = result.Verdict is
                RealTestVerdict.Failed or RealTestVerdict.Error;
            RunLatestFact = result.Facts.LastOrDefault() is { } last
                ? "最近记录：" + last.Type + " · " + OperatorExecutionStatus(last) +
                  (string.IsNullOrWhiteSpace(last.Actual) ? "" : " · " + last.Actual)
                : "";
            RunSummary = (singleStep ? "独立步骤诊断记录" :
                DutIdentity.Length == 0 ? "未绑定 ECU 诊断记录" : "正式记录（开发模式）") +
                " · " + OperatorVerdict(result.Verdict) + " · " + result.Facts.Length +
                " 条步骤记录" + (result.EvidencePath is null ? "" :
                " · HTML 报告：" + result.EvidencePath);
            // The MCU owns the periodic task independently of this case. A
            // normal independent run end revokes USB TEST write permissions
            // but does NOT send a STOP to the board.
            if (TestRunStepScope.EnabledSteps(candidate).Any(node =>
                    node.Type == "Write" &&
                    int.TryParse(node.Properties.GetValueOrDefault("periodMs", "0"),
                        out var periodMs) && periodMs > 0))
                RunSummary += " · 周期 CAN 由 MCU 保持；要停止请使用『停止周期 CAN』或 TEST 停止步骤。";
            if (actualRunToTarget is not null &&
                !System.Threading.Volatile.Read(ref reachedRunToTarget))
            {
                RunVisualStatus = "未到达目标";
                RunSummary += " · 所选步骤没有进入本次执行路径，未触发运行到暂停。";
            }
            StatusMessage = RunSummary;
        }
        catch (OperationCanceledException)
        {
            ++_runDisplayGeneration;
            RunVisualStatus = "已停止";
            RunCurrentStep = "本次执行已取消，设备持续输出未被自动复位";
            RunSummary = "已停止测试执行；原有设备状态以 MCU 实际反馈为准。";
            StatusMessage = RunSummary;
        }
        catch (Exception e)
        {
            ++_runDisplayGeneration;
            RunVisualStatus = "运行异常";
            RunCurrentStep = e.Message;
            RunSummary = "测试未完成：" + e.Message;
            StatusMessage = RunSummary;
            // Keep real-run failures in the visible status/result area, not a modal
            // dialog that blocks the operator from examining the test evidence.
        }
        finally
        {
            // KEY status is relevant only to a run that actually operates
            // KEY_SIM. CAN-only cases must not append an unrelated 'KEY
            // unknown' message to a DBC resource or CAN send failure.
            if (TestRunStepScope.RequiredMappings(candidate).Any(mapping =>
                    mapping.Kind is TestTargetKind.RawKey or TestTargetKind.Button))
                RunSummary += " · " + _realTest.KeyRequestStatus;
            StatusMessage = RunSummary;
            _realTest.StepReported -= OnPhysicalStep;
            _realTest.StepBegan -= OnPhysicalStepStarted;
            _realTest.EngineeringStepPaused -= OnEngineeringStepPaused;
            IsDebugPaused = false;
            _pausedDebugPhase = null;
            ++_runDisplayGeneration;
            _singleRunCancellation?.Dispose();
            _singleRunCancellation = null;
            _preparedStationEpoch = 0;
            _preparedDutIdentity = "";
            _preparedStepId = null;
            _preparedRunDocument = null;
            RunApproval = "";
                IsBusy = false;
        }
    }

    private void RefreshTree(StepId? preferred)
    {
        var projectedDocument = SerializeCurrentDocument();
        var documentChanged = _lastProjectedDocument is not null &&
            !string.Equals(_lastProjectedDocument, projectedDocument, StringComparison.Ordinal);
        _lastProjectedDocument = projectedDocument;
        // Any changed TEST revision makes previous-run StepId evidence stale.
        // Clear it before rebuilding; never display old PASS/error facts against
        // a newly edited document. Historical evidence remains in its own audit.
        if (documentChanged)
        {
            _preparedStationEpoch = 0;
            _preparedDutIdentity = "";
            _preparedStepId = null;
            _preparedRunDocument = null;
            RunApproval = "";
                }
        if (documentChanged && RunFacts.Count > 0)
        {
            RunFacts.Clear();
            RunFactRows.Clear();
            RunSummary = "测试步骤已更新，上次运行结果不适用于当前版本。";
        }
        // StepEditTransaction replaces immutable nodes; the UI keeps a stable
        // StepId/Phase/Slot selection while refreshing only its projections.
        var previousKey = _interaction.Selection;
        var wasSyncing = _syncingRowSelection;
        _syncingRowSelection = true;
        try
        {
            // A multi-selection belongs to the previous immutable projection;
            // do not retain stale IDs after edit, undo, paste or case reload.
            _selectedBatchStepIds = [];
            RaisePropertyChanged(nameof(SelectedStepCount));
            StepRoots.Clear();
            foreach (var phase in Enum.GetValues<TestPhase>())
            {
                var root = new StepTreeItem(StepTreeItemKind.Phase, phase,
                    StepUiCatalog.PhaseLabel(phase) + " (" +
                    _transaction.Current.Get(phase).Length + ")");
                StepRoots.Add(root);
                AddNodes(root, _transaction.Current.Get(phase));
            }
            StepTreeItem? selected = null;
            if (preferred is { } id)
                selected = StepTreeItem.Walk(StepRoots).FirstOrDefault(x => x.Step?.Id == id);
            selected ??= previousKey?.FindIn(StepRoots);
            selected ??= StepRoots.First(x => x.Phase == TestPhase.Test);
            _interaction.Restore(StepSelectionKey.Of(selected));
            RefreshRows();
            SelectProjection(selected);
        }
        finally { _syncingRowSelection = wasSyncing; }
        RaisePropertyChanged(nameof(ExpectedApproval));
        RefreshCommands();
        QueueAutoSave();
    }

    /// <summary>
    /// Commit the actual visible TreeGrid's quick editor through the same
    /// TEST transaction and validation as the previous row renderer.
    /// The temporary field never edits a StepNode until validation succeeds.
    /// </summary>
    public bool TryCommitQuickValue(StepTreeItem item)
    {
        ArgumentNullException.ThrowIfNull(item);
        var pending = item.InlineQuickValue;
        var row = StepRows.FirstOrDefault(x => ReferenceEquals(x.Item, item)) ??
            new StepRowProjection(item, 0, mappings: _transaction.Current.Mappings);
        row.QuickValue = pending;
        return TryCommitQuickValue(row);
    }

    public void CommitQuickValue(StepRowProjection row) => TryCommitQuickValue(row);

    /// <summary>Both inline and Inspector edits update the one formal TEST transaction.</summary>
    public bool TryCommitQuickValue(StepRowProjection row)
    {
        if (IsBusy || !CanProceed() || row.Item.Step is not { } step ||
            !row.IsQuickEditable) return false;

        string key;
        string value;
        if (row.IsIgnQuickEditable)
        {
            key = "value";
            value = row.QuickValue.Trim();
            if (value is not ("ON" or "OFF"))
            {
                StatusMessage = "IGN 只能选择开启或关闭；当前输入保留，可重新选择或 Esc 取消。";
                return false;
            }
        }
        else
        {
            key = step.Type == "Wait" ? "milliseconds" : "count";
            var upper = step.Type == "Wait" ? 60000 : 1000;
            if (!int.TryParse(row.QuickValue, out var number) || number < 0 || number > upper)
            {
                StatusMessage = "行内参数无效：请输入 0～" + upper +
                    " 的整数；原输入仍保留，可修正或 Esc 取消。";
                return false;
            }
            value = number.ToString();
        }

        if (row.OriginalQuickValue == value) return true;
        try
        {
            _transaction.SetProperty(step.Id, key, value);
            RefreshTree(step.Id);
            StatusMessage = "步骤参数已更新。";
            return true;
        }
        catch (Exception error) when (IsEditorError(error))
        {
            StatusMessage = "行内编辑未应用：" + error.Message;
            return false;
        }
    }

    /// <summary>Move canonical StepNode, preserving StepId, Slots and transaction undo.</summary>
    public void MoveStepAfter(StepRowProjection source, StepRowProjection target)
    {
        if (IsBusy || !CanProceed() || source.Item.Step is not { } moving ||
            target.Item.Step is not { } destination || moving.Id == destination.Id) return;
        var coords = target.Item.CoordinatesForSibling();
        Mutate(() => _transaction.Move(moving.Id, target.Item.Phase, coords.ParentId,
            coords.Slot, coords.Index), moving.Id,
            "步骤已移动；修改将自动保存，可通过 Ctrl+Z 撤销。");
    }

    public void ToggleBreakpoint()
    {
        if (_selectedItem is not { Phase: TestPhase.Test, Step: { } step } ||
            IsBusy || !CanProceed()) return;
        var next = step.Properties.GetValueOrDefault("editor.breakpoint", "false") == "true"
            ? "false" : "true";
        Mutate(() => _transaction.SetProperty(step.Id, "editor.breakpoint", next),
            step.Id, next == "true" ? "已设置断点，工程运行将在该步骤前暂停。" : "已清除断点");
    }

    public void RenameSelected(string name)
    {
        if (_selectedItem?.Step is not { } step || IsBusy || !CanProceed()) return;
        if (string.IsNullOrWhiteSpace(name) || name.Length > 120)
        {
            StatusMessage = "步骤名称不能为空且不能超过 120 字符。";
            return;
        }
        Mutate(() => _transaction.Rename(step.Id, name.Trim()), step.Id, "步骤已重命名；修改将自动保存。");
    }

    private void RefreshRows()
    {
        var wasSyncing = _syncingRowSelection;
        _syncingRowSelection = true;
        try
        {
            // The ListBox may emit SelectedItem=null during collection reset.
            // Keep the UI session's identity and never treat that as navigation.
            StepRows.Clear();
            _stepRowsByItem.Clear();
            _stepRowsById.Clear();
            var evidenceByStep = RunFacts.GroupBy(x => x.Step)
                .ToDictionary(x => x.Key, x => x.Last());
            var waveChoices = WaveCaptureBindingCatalog.Index(_transaction.Current);
            void Append(StepTreeItem item, int depth)
            {
                var collapsed = _interaction.IsCollapsed(item);
                RealStepFact? fact = null;
                if (item.Step is { } node) evidenceByStep.TryGetValue(node.Id, out fact);
                string? captureLabel = null;
                if (item.Step is { } wave &&
                    wave.Type is "WaveStop" or "WaveAnalyze" or "WaveCompare")
                {
                    var key = wave.Properties.GetValueOrDefault("captureKey", "");
                    captureLabel = waveChoices.TryGetValue(wave.Id, out var choices)
                        ? choices.Sources.FirstOrDefault(x =>
                            string.Equals(x.CaptureKey, key,
                                StringComparison.OrdinalIgnoreCase))?.Label
                        : null;
                }
                var row = new StepRowProjection(item, depth, collapsed, _stepFind,
                    item.Step?.Id == _newDraftId, _transaction.Current.Mappings, fact,
                    item.Step?.Id == _newDraftId ? _newDraftActionKey : null,
                    captureLabel);
                _stepRowsByItem.Add(item, row);
                if (item.Step is { } authored)
                {
                    if (!_stepRowsById.TryGetValue(authored.Id, out var rows))
                        _stepRowsById.Add(authored.Id, rows = new List<StepRowProjection>());
                    rows.Add(row);
                }
                StepRows.Add(row);
                // The TreeGrid owns expand/collapse visibility. Every real
                // descendant still needs its search hit, quick editor and
                // execution status projection even while its parent is closed.
                foreach (var child in item.Children)
                    Append(child, depth + (item.Kind == StepTreeItemKind.Phase ? 0 : 1));
            }
            // One ordered TEST is the normal editing surface. Explicitly
            // authored preparation and later steps remain visible as normal
            // executable steps, never hidden exceptional cleanup actions.
            foreach (var root in StepRoots)
            {
                if (root.Phase == TestPhase.Test)
                {
                    foreach (var child in root.Children) Append(child, 0);
                }
                else if (root.Children.Count > 0)
                    Append(root, 0);
            }
            SelectedRow = StepRows.FirstOrDefault(x =>
                StepSelectionKey.Of(x.Item) == _interaction.Selection);
        }
        finally { _syncingRowSelection = wasSyncing; }
        RaisePropertyChanged(nameof(StepCountLabel));
        RaisePropertyChanged(nameof(SearchMatchCount));
    }

    private static string DescribeWrite(StepNode step)
    {
        var target = step.Properties.GetValueOrDefault("target", "");
        var value = step.Properties.GetValueOrDefault("value", "");
        if (value.Contains('='))
        {
            var fields = value.Split(';', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
            return target + " · " + string.Join("; ", fields.Take(2)) +
                (fields.Length > 2 ? " · 另 " + (fields.Length - 2) + " 个信号" : "");
        }
        if (value.StartsWith("HEX:", StringComparison.OrdinalIgnoreCase))
            return target + " · 原始报文 " + value;
        return target + " · " + value;
    }

    private static void AddNodes(StepTreeItem parent, System.Collections.Immutable.ImmutableArray<StepNode> nodes)
    {
        for (var i = 0; i < nodes.Length; i++)
        {
            var step = nodes[i];
            var summary = step.Type switch
            {
                "If" => step.Properties.GetValueOrDefault("variable", "") + " " +
                    step.Properties.GetValueOrDefault("operator", "==") + " " +
                    step.Properties.GetValueOrDefault("equals", ""),
                "Loop" => step.Properties.GetValueOrDefault("count", "") + " 次",
                "Wait" => step.Properties.GetValueOrDefault("milliseconds", "") + " ms",
                "Write" => DescribeWrite(step),
                "Read" => step.Properties.GetValueOrDefault("target", "") + " → $" +
                    step.Properties.GetValueOrDefault("variable", ""),
                "WaitUntil" => step.Properties.GetValueOrDefault("target", "") + " " +
                    step.Properties.GetValueOrDefault("operator", "") + " " +
                    step.Properties.GetValueOrDefault("expected", "") + " · 超时 " +
                    step.Properties.GetValueOrDefault("timeoutMs", "") + " ms",
                "WaveStart" => step.Properties.GetValueOrDefault("target", "") + " · " +
                    step.Properties.GetValueOrDefault("captureKey", ""),
                "WaveCheck" => step.Properties.GetValueOrDefault("standardName", "标准波形") +
                    " · 从步骤 " + step.Properties.GetValueOrDefault("startStepId", "")[..Math.Min(
                        8, step.Properties.GetValueOrDefault("startStepId", "").Length)] + " 开始",
                "WaveAnalyze" => step.Properties.GetValueOrDefault("profile", ""),
                "Expect" => step.Properties.GetValueOrDefault("left", "") + " " +
                    step.Properties.GetValueOrDefault("operator", "") + " " +
                    step.Properties.GetValueOrDefault("right", ""),
                _ => ""
            };
            var caption = step.Name + (summary.Length > 0 ? "  ·  " +
                (summary.Length > 100 ? summary[..100] + "…" : summary) : "");
            var current = new StepTreeItem(StepTreeItemKind.Step, parent.Phase, caption,
                parent, step, index: i);
            parent.Children.Add(current);
            // Control-flow has semantic order, not alphabetical order (ELSE first).
            foreach (var slot in step.Slots
                .OrderBy(x => step.Type == "If" ? x.Key switch
                {
                    "then" => 0, "else" => 1, _ => 2
                } : 0)
                .ThenBy(x => x.Key, StringComparer.Ordinal))
            {
                var branch = new StepTreeItem(StepTreeItemKind.Slot, parent.Phase,
                    StepUiCatalog.SlotLabel(slot.Key) + " (" + slot.Value.Length + ")",
                    current, slot: slot.Key);
                current.Children.Add(branch);
                AddNodes(branch, slot.Value);
            }
        }
    }

    public bool ConfirmClose() =>
        !IsBusy && CanProceed() && (!IsDirty || _dialogs.Confirm("测试程序有未保存修改，确定放弃并关闭吗？"));

    public async Task<bool> SaveForCloseAsync()
    {
        if (IsBusy)
        {
            var saving = _saveCompletion?.Task;
            if (saving is null || !await saving || IsBusy) return false;
        }
        if (HasNewStepDraft)
        {
            StatusMessage = "请完成新步骤的属性编辑或取消新增。";
            return false;
        }
        if (!IsDirty) return true;
        if (!CanProceed()) return false;
        await SaveAsync();
        return !IsBusy && !IsDirty;
    }

    private async Task SaveAsync(bool silent = false)
    {
        if (HasNewStepDraft)
        {
            StatusMessage = "仍有未完成的步骤，请应用属性或取消。";
            return;
        }
        if (_disposed || !IsDirty || IsBusy || !CanProceed()) return;
        // A run click during the ongoing 650ms autosave must be able to
        // await this same save rather than silently requiring a second click.
        var completion = new TaskCompletionSource<bool>(
            TaskCreationOptions.RunContinuationsAsynchronously);
        _saveCompletion = completion;
        _autosaveTimer.Stop();
        IsBusy = true;
        var saved = false;
        try
        {
            _session = await _workspace.SaveTestEditorAsync(_session, _transaction.Current);
            saved = true;
            // Saving immutable TEST content must not rebuild rows or steal input focus.
            // Preserve undo/redo and the current selection; only disk revision/state changes.
            RaisePropertyChanged(nameof(AssetRevision));
            RefreshCommands();
            StatusMessage = "测试程序已保存 · 版本 " + AssetRevision;
        }
        catch (Exception e) when (IsEditorError(e))
        {
            StatusMessage = "保存失败，修改仍在编辑器中：" + e.Message;
            if (!silent) _dialogs.ShowError(StatusMessage);
        }
        finally
        {
            IsBusy = false;
            completion.TrySetResult(saved);
            if (ReferenceEquals(_saveCompletion, completion))
                _saveCompletion = null;
        }
    }

    public async Task SynchronizeSavedRevisionAsync()
    {
        if (_disposed || IsBusy || !CanProceed() || HasNewStepDraft) return;
        var context = _workspace.Current;
        var asset = context?.Definition.Assets.FirstOrDefault(a => a.Id == _session.AssetId);
        if (asset is null || context!.Definition.Id != _session.ProjectId ||
            asset.Revision == _session.AssetRevision) return;
        if (IsDirty)
        {
            StatusMessage = "文件已被其他操作修改；请核对后重新加载。";
            return;
        }
        await ReloadAsync();
    }

    private async Task ReloadAsync()
    {
        if (IsBusy || !CanProceed()) return;
        if (IsDirty && !_dialogs.Confirm("重新加载会放弃尚未保存的步骤修改，确定继续？")) return;
        IsBusy = true;
        try
        {
            _session = await _workspace.OpenTestEditorAsync(_session.AssetId);
            _transaction = new StepEditTransaction(_session.Document);
            NormalizeLiteralCanSends();
            _preparedRunDocument = null;
            _preparedStepId = null;
            _preparedStationEpoch = 0;
            RunApproval = "";
                    _newDraftId = null;
            _newDraftActionKey = null;
            _cancelledDraftId = null;
            _cancelledDraftActionKey = null;
            RefreshMappings();
            RefreshTree(null);
            RaisePropertyChanged(nameof(AssetRevision));
            StatusMessage = "测试程序已从磁盘重新加载。";
        }
        catch (Exception e) when (IsEditorError(e)) { StatusMessage = "重新加载失败：" + e.Message; _dialogs.ShowError(StatusMessage); }
        finally { IsBusy = false; }
    }

    private void RefreshSelectionCommands()
    {
        AddChildCommand?.RaiseCanExecuteChanged();
        AddStepCommand?.RaiseCanExecuteChanged();
        QuickAddCommand?.RaiseCanExecuteChanged();
        AddAfterCommand?.RaiseCanExecuteChanged();
        EditParametersCommand?.RaiseCanExecuteChanged();
        DuplicateCommand?.RaiseCanExecuteChanged();
        DeleteCommand?.RaiseCanExecuteChanged();
        MoveUpCommand?.RaiseCanExecuteChanged();
        MoveDownCommand?.RaiseCanExecuteChanged();
        CopyStepCommand?.RaiseCanExecuteChanged();
        CopyAsPublicFlowCommand?.RaiseCanExecuteChanged();
        ExtractPublicFlowCommand?.RaiseCanExecuteChanged();
        InsertPublicFlowCommand?.RaiseCanExecuteChanged();
        PasteStepCommand?.RaiseCanExecuteChanged();
        RunSelectedStepCommand?.RaiseCanExecuteChanged();
        RunToStepCommand?.RaiseCanExecuteChanged();
        ToggleBreakpointCommand?.RaiseCanExecuteChanged();
    }

    private void RefreshCommands()
    {
        RaisePropertyChanged(nameof(IsDirty));
        RefreshSelectionCommands();
        UndoCommand?.RaiseCanExecuteChanged();
        RedoCommand?.RaiseCanExecuteChanged();
        SaveCommand?.RaiseCanExecuteChanged();
        ReloadCommand?.RaiseCanExecuteChanged();
        PreflightCommand?.RaiseCanExecuteChanged();
        AddMappingCommand?.RaiseCanExecuteChanged();
        RemoveMappingCommand?.RaiseCanExecuteChanged();
        PrepareRunApprovalCommand?.RaiseCanExecuteChanged();
        RunCommand?.RaiseCanExecuteChanged();
        ContinueDebugCommand?.RaiseCanExecuteChanged();
        StepDebugCommand?.RaiseCanExecuteChanged();
        SkipDebugCommand?.RaiseCanExecuteChanged();
        StopRunCommand?.RaiseCanExecuteChanged();
    }

    private static bool IsEditorError(Exception e) =>
        e is IOException or UnauthorizedAccessException or ProjectDataException or
        InvalidOperationException or InvalidDataException or FormatException or
        ArgumentException or KeyNotFoundException or NotSupportedException or
        JsonException or OverflowException;
    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        _autosaveTimer.Stop();
        CanAutoPersist = null;
        AllowEditorAction = null;
    }

}
