using System.Collections.ObjectModel;
using System.ComponentModel;
using System.IO;
using System.Windows.Threading;
using System.Windows;
using AutoTest.Desktop.Projects;
using AutoTest.Desktop.Hardware;
using AutoTest.Testing.Preparation;
using AutoTest.Testing.Runtime;
using AutoTest.Core;
using AutoTest.Projects.Resources;
using AutoTest.Testing.Authoring;
using Prism.Commands;
using Prism.Mvvm;

namespace AutoTest.Desktop.Testing;

public sealed record TestProjectPackageChoice(AssetEntry Asset)
{
    public string Label => Asset.Name;
}

public sealed class TestProjectPackageRow : BindableBase
{
    private int _order;
    private bool _runSelected = true;
    private bool _enabled = true;
    private bool _resourceAvailable = true;
    private string _stepCountLabel = "读取中";
    public Guid ItemId { get; }
    public Guid AssetId { get; }
    public string Name { get; }
    public int Order { get => _order; set => SetProperty(ref _order, value); }
    public string StepCountLabel
    {
        get => _stepCountLabel;
        set => SetProperty(ref _stepCountLabel, value);
    }
    public bool RunSelected
    {
        get => _runSelected;
        set => SetProperty(ref _runSelected, value);
    }
    public bool Enabled
    {
        get => _enabled;
        set => SetProperty(ref _enabled, value);
    }
    public bool ResourceAvailable
    {
        get => _resourceAvailable;
        private set => SetProperty(ref _resourceAvailable, value);
    }
    public TestProjectPackageRow(TestProjectEntry entry)
    {
        ItemId = entry.ItemId;
        AssetId = entry.PackageAssetId;
        Name = entry.DisplayName;
        _enabled = entry.Enabled;
    }
    public TestProjectEntry ToEntry() => new(ItemId, AssetId, Name, Enabled);
    public void RefreshAvailableRevision(int? revision, string? sha256) =>
        ResourceAvailable = revision is > 0 && !string.IsNullOrWhiteSpace(sha256);
}

public sealed class TestProjectWorkbenchViewModel : BindableBase
{
    private readonly ProjectWorkspaceService _workspace;
    private readonly TestEditorDialogs _dialogs;
    private readonly ProjectRunSelectionState? _selection;
    private readonly RealTestWorkbenchService? _realTest;
    private readonly HardwareConnectionService? _hardware;
    private sealed record FrozenSelectedCase(TestProjectEntry Entry, TestDocument Document,
        string PlanSha256, int AssetRevision, string AssetSha256);
    private readonly List<FrozenSelectedCase> _frozen = new();
    private long _frozenStationEpoch;
    private string? _frozenManifestSha;
    private string _frozenDut = "";
    private string _dutIdentity = "";
    private CancellationTokenSource? _batchCancellation;
    public ObservableCollection<string> BatchResults { get; } = new();
    public string DutIdentity
    {
        get => _dutIdentity;
        set { if (SetProperty(ref _dutIdentity, value) && !IsBusy) ResetFrozenSelection(); }
    }
    public bool IsPrepared => _frozen.Count > 0;
    private TestProjectEditorSession _session;
    private bool _busy;
    private string _name;
    private string _status = "从右侧选择测试用例并加入执行列表。";
    private TestProjectPackageChoice? _selectedAvailable;
    private TestProjectPackageRow? _selectedPackage;
    public Action<Guid>? OpenPackageRequested { get; set; }
    public Func<Task>? CreateNewPackageRequested { get; set; }
    public Action? PackageRowsChanged { get; set; }
    public void OpenSelectedPackage()
    {
        if (SelectedPackage is { } row) OpenPackageRequested?.Invoke(row.AssetId);
    }

    /// <summary>Focus an existing invocation without updating a revision or
    /// implying that its latest resource is safe to use.</summary>
    public bool FocusInvocation(Guid invocationId)
    {
        var row = Packages.FirstOrDefault(x => x.ItemId == invocationId);
        if (row is null) return false;
        SelectedPackage = row;
        return true;
    }
    public void OpenPackage(TestProjectPackageRow row)
    {
        if (Packages.Contains(row)) OpenPackageRequested?.Invoke(row.AssetId);
    }
    public void MoveRow(TestProjectPackageRow row, int direction)
    {
        if (!Packages.Contains(row)) return;
        SelectedPackage = row;
        Move(direction);
    }
    public async Task RemoveRowAsync(TestProjectPackageRow row)
    {
        if (!Packages.Contains(row)) return;
        SelectedPackage = row;
        await RemoveSelectedPackageAsync();
    }

    private readonly DispatcherTimer _autosaveTimer = new() { Interval = TimeSpan.FromMilliseconds(850) };

    public TestProjectWorkbenchViewModel(ProjectWorkspaceService workspace,
        TestEditorDialogs dialogs, TestProjectEditorSession session,
        ProjectRunSelectionState? selection = null,
        RealTestWorkbenchService? realTest = null, HardwareConnectionService? hardware = null)
    {
        _workspace = workspace; _dialogs = dialogs; _session = session;
        _autosaveTimer.Tick += async (_, _) =>
        {
            _autosaveTimer.Stop();
            // Invalid or transient user input must remain visible; never create
            // an unwanted project revision while the operator is still typing.
            if (IsBusy || !IsDirty || _realTest?.IsRunning == true ||
                _hardware?.IsTestRunApproved == true || string.IsNullOrWhiteSpace(Name)) return;
            try { await SaveAsync(silent: true); }
            catch (Exception error) when (error is not OutOfMemoryException)
            {
                StatusMessage = "测试项目自动保存失败，修改仍保留：" + error.Message;
                System.Diagnostics.Trace.TraceWarning("TEST project autosave failed: " + error);
            }
        };
        _selection = selection; _realTest = realTest; _hardware = hardware;
        if (_selection is not null) _selection.Changed += OnNavigationSelectionChanged;
        _name = session.Document.Name;
        AddCommand = new DelegateCommand(Add, () => SelectedAvailable is not null && !IsBusy);
        CreateNewPackageCommand = new DelegateCommand(async () =>
        {
            if (!IsBusy && CreateNewPackageRequested is { } create) await create();
        }, () => !IsBusy);
        RemoveCommand = new DelegateCommand(async () => await RemoveSelectedPackageAsync(),
            () => SelectedPackage is not null && !IsBusy);
        UpCommand = new DelegateCommand(() => Move(-1), () => CanMove(-1));
        DownCommand = new DelegateCommand(() => Move(1), () => CanMove(1));
        SaveCommand = new DelegateCommand(async () => await SaveAsync(), () => !IsBusy && IsDirty);
        ReloadCommand = new DelegateCommand(async () => await ReloadAsync(), () => !IsBusy);
        SelectAllCommand = new DelegateCommand(() => SetSelection(true));
        ClearSelectionCommand = new DelegateCommand(() => SetSelection(false));
        RunSelectedCommand = new DelegateCommand(async () => await RunSelectedAsync(),
            () => !IsBusy && Packages.Any(x => x.RunSelected));
        StopSelectedCommand = new DelegateCommand(StopSelected,
            () => _batchCancellation is not null);
        LoadRows(session.Document);
        RefreshAvailable();
        RefreshReferences();
    }

    public ObservableCollection<TestProjectPackageChoice> AvailablePackages { get; } = new();
    public ObservableCollection<TestProjectPackageRow> Packages { get; } = new();
    public string Name
    {
        get => _name;
        set { if (SetProperty(ref _name, value)) RefreshCommands(); }
    }
    public string AssetName => _session.AssetName;
    public string FilePath => _session.FilePath;
    public int Revision => _session.AssetRevision;
    public AssetId ProjectAssetId => _session.AssetId;
    public string StatusMessage { get => _status; private set => SetProperty(ref _status, value); }
    public bool IsBusy
    {
        get => _busy;
        private set { if (SetProperty(ref _busy, value)) RefreshCommands(); }
    }
    // Dirty detection is valid even while the user is midway through typing a name.
    // Never serialize+validate on each TextBox keystroke.
    public bool IsDirty => !string.Equals(Name, _session.Document.Name, StringComparison.Ordinal) ||
        !Packages.Select(x => x.ToEntry()).SequenceEqual(_session.Document.Packages);
    public TestProjectPackageChoice? SelectedAvailable
    {
        get => _selectedAvailable;
        set { if (SetProperty(ref _selectedAvailable, value)) RefreshCommands(); }
    }
    public TestProjectPackageRow? SelectedPackage
    {
        get => _selectedPackage;
        set { if (SetProperty(ref _selectedPackage, value)) RefreshCommands(); }
    }

    public DelegateCommand AddCommand { get; }
    public DelegateCommand CreateNewPackageCommand { get; }
    public DelegateCommand RemoveCommand { get; }
    public DelegateCommand UpCommand { get; }
    public DelegateCommand DownCommand { get; }
    public DelegateCommand SaveCommand { get; }
    public DelegateCommand ReloadCommand { get; }
    public DelegateCommand SelectAllCommand { get; }
    public DelegateCommand ClearSelectionCommand { get; }
    public DelegateCommand RunSelectedCommand { get; }
    public DelegateCommand StopSelectedCommand { get; }

    /// <summary>
    /// Checks the edited canonical TEST project and the resources actually
    /// referenced by its cases. No scanner, USB grant, FLASH or hardware
    /// actuation is required for an authoring check.
    /// </summary>
    public async Task CheckDefinitionAsync()
    {
        if (IsBusy) return;
        IsBusy = true;
        try
        {
            var definition = Compose();
            definition.Validate();
            var context = _workspace.Current ??
                throw new InvalidOperationException("请先打开 ECU 工程。");
            var inherited = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (var entry in definition.Packages)
            {
                var asset = context.Definition.Assets.FirstOrDefault(a =>
                    a.Id.Value == entry.PackageAssetId &&
                    a.Kind == ProjectWorkspaceService.TestProgramKind);
                if (asset is null)
                    throw new InvalidDataException("TEST 用例资源不存在：" + entry.DisplayName);
                var opened = await _workspace.OpenTestEditorAsync(asset.Id);
                var plan = _realTest is null
                    ? new PlanCompiler().Prepare(opened.Document,
                        allowRealOperations: true, inheritedVariables: inherited)
                    : _realTest.Prepare(opened.Document, inherited);
                if (!plan.Diagnostics.IsEmpty)
                    throw new InvalidDataException(entry.DisplayName + "：" +
                        string.Join("；", plan.Diagnostics));
                foreach (var map in TestRunStepScope.RequiredMappings(opened.Document))
                    await AutomaticTestResourceContract.ValidateMappingAsync(
                        context, map, CancellationToken.None);
                inherited.UnionWith(TestVariableFlowValidator.GuaranteedAfter(
                    opened.Document, inherited));
            }
            if (!ReferenceEquals(context, _workspace.Current))
                throw new IOException("检查期间工程已发生变化，请重试。");
            StatusMessage = "TEST 项目定义及 " + definition.Packages.Count +
                " 个有序用例检查完成；未启动设备或运行测试。";
        }
        catch (Exception error) when (error is not OutOfMemoryException)
        {
            StatusMessage = "TEST 项目需要修改：" + error.Message;
        }
        finally { IsBusy = false; }
    }

    public int SelectedCount => Packages.Count(x => x.RunSelected);
    public int TotalCount => Packages.Count;
    public string SelectionSummary => SelectedCount + " / " + TotalCount + " 个用例（本次实际运行范围）";

    private void Renumber()
    {
        for (var i = 0; i < Packages.Count; i++) Packages[i].Order = i + 1;
    }
    private void OnNavigationSelectionChanged(Guid projectId)
    {
        if (projectId != _session.AssetId.Value) return;
        foreach (var row in Packages)
        {
            var value = _selection!.Get(projectId, row.ItemId, true).IsSelected;
            if (row.RunSelected != value) row.RunSelected = value;
        }
    }

    private void LoadRows(TestProjectDocument doc)
    {
        foreach (var row in Packages) row.PropertyChanged -= RowChanged;
        Packages.Clear();
        foreach (var item in doc.Packages)
        {
            var row = new TestProjectPackageRow(item);
            if (_selection is not null)
                row.RunSelected = _selection.Get(_session.AssetId.Value, row.ItemId, true).IsSelected;
            row.PropertyChanged += RowChanged;
            Packages.Add(row);
        }
        Renumber();
        ResetFrozenSelection();
        SelectedPackage = null;
        RaisePropertyChanged(nameof(SelectedCount));
        RaisePropertyChanged(nameof(TotalCount));
        RaisePropertyChanged(nameof(SelectionSummary));
        RaisePropertyChanged(nameof(IsDirty));
        PackageRowsChanged?.Invoke();
        RefreshReferences();
    }
    private void RowChanged(object? sender, PropertyChangedEventArgs e)
    {
        // Step counts and derived labels are informational. A late asynchronous
        // count refresh must NEVER clear a frozen test batch or disable Run.
        if (e.PropertyName is nameof(TestProjectPackageRow.StepCountLabel))
            return;
        if (!IsBusy) ResetFrozenSelection();
        if (e.PropertyName == nameof(TestProjectPackageRow.RunSelected))
        {
            if (sender is TestProjectPackageRow row && _selection is not null)
                _selection.Get(_session.AssetId.Value, row.ItemId, true).IsSelected = row.RunSelected;
            RaisePropertyChanged(nameof(SelectedCount));
            RaisePropertyChanged(nameof(SelectionSummary));
        }
        RefreshCommands();
        PackageRowsChanged?.Invoke();
    }
    private void SetSelection(bool select)
    {
        foreach (var row in Packages) row.RunSelected = select;
        StatusMessage = select ? "已选择本项目所有用例，仅影响本次检查。" :
            "已清空本次检查选择；工程默认未修改。";
        PackageRowsChanged?.Invoke();
    }
    private void ResetFrozenSelection()
    {
        if (_batchCancellation is not null) return;
        _frozen.Clear();
        _frozenManifestSha = null;
        _frozenDut = "";
        RaisePropertyChanged(nameof(IsPrepared));
        RunSelectedCommand?.RaiseCanExecuteChanged();
    }

    /// <summary>Freeze every selected and revision-pinned package before ANY
    /// physical TEST authorization. There is no second TEST executor here.</summary>
    private async Task PrepareSelectedAsync()
    {
        if (IsBusy) return;
        ResetFrozenSelection();
        if (_realTest is null || _hardware is null)
        {
            StatusMessage = "BLOCKED_BY_BACKEND：项目批量真实执行服务尚未注入。";
            return;
        }
        if (IsDirty)
        {
            await SaveAsync(silent: true);
            if (IsDirty)
            {
                StatusMessage = "当前测试项目有未保存或无效修改，请先修正后重试检查。";
                return;
            }
        }
        if (DutIdentity.Length > 0 &&
            (string.IsNullOrWhiteSpace(DutIdentity) || DutIdentity != DutIdentity.Trim() ||
             DutIdentity.Length > 256 || DutIdentity.Any(char.IsControl)))
        {
            StatusMessage = "ECU 编号格式不合法；开发批次允许留空，按未绑定 DUT 诊断记录归档。";
            return;
        }
        var selected = Packages.Where(x => x.RunSelected).ToArray();
        if (selected.Length == 0)
        {
            StatusMessage = "至少勾选一个测试用例。";
            return;
        }
        if (!_hardware.IsConnected || _hardware.CurrentStationEpoch <= 0)
        {
            StatusMessage = "BLOCKED_BY_HW：先连接真实 USB 主控，不能使用模拟设备。";
            return;
        }
        IsBusy = true;
        try
        {
            var context = _workspace.Current ??
                throw new InvalidOperationException("工程已经关闭。");
            var projectAsset = context.Definition.Assets.SingleOrDefault(a =>
                a.Id == _session.AssetId && a.Kind == ProjectWorkspaceService.TestProjectKind);
            if (projectAsset is null || projectAsset.Revision != _session.AssetRevision ||
                !projectAsset.Sha256.Equals(_session.FileSha256, StringComparison.OrdinalIgnoreCase))
                throw new InvalidDataException("测试项目自身修订已变化；请重新打开并确认。");

            var fixedManifest = context.ManifestSha256;
            var fixedEpoch = _hardware.CurrentStationEpoch;
            var prepared = new List<FrozenSelectedCase>();
            var inherited = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (var row in selected)
            {
                var asset = context.Definition.Assets.FirstOrDefault(a =>
                    a.Id.Value == row.AssetId && a.Kind == ProjectWorkspaceService.TestProgramKind);
                if (asset is null)
                    throw new InvalidDataException("用例文件不存在：" + row.Name);
                var opened = await _workspace.OpenTestEditorAsync(AssetId.Create(row.AssetId));
                if (opened.AssetRevision != asset.Revision ||
                    !string.Equals(opened.FileHash, asset.Sha256, StringComparison.OrdinalIgnoreCase))
                    throw new IOException("准备时 TEST 用例“" + row.Name + "”被外部修改。");
                var plan = _realTest.Prepare(opened.Document, inherited);
                if (!plan.Diagnostics.IsEmpty)
                    throw new InvalidDataException(row.Name + " 步骤预检：" +
                        string.Join("; ", plan.Diagnostics));
                var runDocument = plan.RestoreDocument();
                var mappings = TestRunStepScope.RequiredMappings(runDocument);
                var actionCheck = new ConfiguredStationActionPort(_hardware, _workspace);
                await actionCheck.PrepareAsync(mappings, CancellationToken.None);
                actionCheck.ValidateRunSteps(runDocument);

                prepared.Add(new FrozenSelectedCase(row.ToEntry(), runDocument,
                    plan.Fingerprint, asset.Revision, asset.Sha256));
                inherited.UnionWith(TestVariableFlowValidator.GuaranteedAfter(
                    runDocument, inherited));
            }
            if (!ReferenceEquals(context, _workspace.Current) ||
                context.ManifestSha256 != fixedManifest ||
                _hardware.CurrentStationEpoch != fixedEpoch ||
                !_hardware.IsConnected)
                throw new IOException("准备期间工程或设备会话已变化，必须重新确认。");

            _frozen.AddRange(prepared);
            _frozenManifestSha = fixedManifest;
            _frozenStationEpoch = fixedEpoch;
            _frozenDut = DutIdentity;
            BatchResults.Clear();
            StatusMessage = "已准备运行 " + _frozen.Count + " 个选中用例。";
            RaisePropertyChanged(nameof(IsPrepared));
        }
        catch (Exception ex)
        {
            // UI preflight performs no physical writes. Format/profile/DLL/unknown
            // resource errors must be reported inline instead of escaping an
            // async WPF DelegateCommand and crashing the application.
            ResetFrozenSelection();
            StatusMessage = "BLOCKED_PREFLIGHT：" + ex.Message;
        }
        finally
        {
            IsBusy = false;
            RunSelectedCommand.RaiseCanExecuteChanged();
        }
    }

    private void StopSelected()
    {
        _batchCancellation?.Cancel();
        _realTest?.RequestStop();
        StatusMessage = "已请求停止；当前真实步骤将中止并尝试工位清理。";
    }

    /// <summary>Engineer RunSelected is a temporary ordered scope. All
    /// selected functional TEST cases share one real physical grant and CAN
    /// sender set, with each case retaining its own RunId/CaseAttempt/RECORD.
    /// A solitary explicit FLASH debug case stays isolated under its original
    /// destructive authorization; FLASH cannot be mixed with a continuous
    /// functional batch.</summary>
    private async Task RunSelectedAsync()
    {
        if (IsBusy || _realTest is null || _hardware is null) return;
        // One user action: save and prepare the current selected scope before
        // acquiring the real device. No separate "check selected" workflow.
        if (IsDirty)
        {
            await SaveAsync(silent: true);
            if (IsDirty) return;
        }
        if (!IsPrepared) await PrepareSelectedAsync();
        if (!IsPrepared || _frozenManifestSha is null) return;
        if (DutIdentity != _frozenDut ||
            _hardware.CurrentStationEpoch != _frozenStationEpoch || !_hardware.IsConnected ||
            _workspace.Current?.ManifestSha256 != _frozenManifestSha ||
            !Packages.Where(x => x.RunSelected).Select(x => x.ItemId)
                .SequenceEqual(_frozen.Select(x => x.Entry.ItemId)))
        {
            ResetFrozenSelection();
            StatusMessage = "工程、用例选择、ECU 编号或主控会话发生变化，请重新核对。";
            return;
        }
        var batch = _frozen.ToArray();
        _batchCancellation = new CancellationTokenSource();
        var token = _batchCancellation.Token;
        IsBusy = true;
        StopSelectedCommand.RaiseCanExecuteChanged();
        BatchResults.Clear();
        var index = 0;
        var functionalFailure = false;
        RealTestWorkbenchService.ProjectExecutionSession? shared = null;
        try
        {
            var ordered = batch.Select(x => x.Document).ToArray();
            shared = await _realTest.OpenProjectSessionAsync(
                ordered, Guid.NewGuid(), _frozenDut, token,
                allowOrderedSubset: true);
            var activeProjectRun = shared ??
                throw new IOException("TEST 项目运行会话未能创建。");
            BatchResults.Add("同一 TEST 会话执行选中用例，CAN 周期发送保持至显式停止或结束。");

            foreach (var item in batch)
            {
                token.ThrowIfCancellationRequested();
                index++;
                if (!_hardware.IsConnected || _hardware.CurrentStationEpoch != _frozenStationEpoch ||
                    _workspace.Current?.ManifestSha256 != _frozenManifestSha ||
                    DutIdentity != _frozenDut)
                    throw new IOException("批次中途工程、ECU 编号或 USB 主控会话已变化。");
                var latest = await _workspace.OpenTestEditorAsync(AssetId.Create(item.Entry.PackageAssetId), token);
                if (latest.AssetRevision != item.AssetRevision ||
                    !latest.FileHash.Equals(item.AssetSha256, StringComparison.OrdinalIgnoreCase) ||
                    _realTest.Prepare(latest.Document).Fingerprint != item.PlanSha256)
                    throw new IOException("运行前 TEST 资源指纹已变动：" + item.Entry.DisplayName);

                StatusMessage = "正在执行 " + index + "/" + batch.Length + "：" +
                    item.Entry.DisplayName + "；真实步骤持续写入 RECORD。";
                void OnStep(RealStepFact fact)
                {
                    var dispatcher = global::System.Windows.Application.Current?.Dispatcher;
                    dispatcher?.BeginInvoke(new Action(() =>
                    {
                        if (_batchCancellation is not null)
                            StatusMessage = "用例 " + index + "/" + batch.Length + " · " +
                                fact.Type + "：" + fact.Status + " · " + fact.Detail;
                    }));
                }
                _realTest.StepReported += OnStep;
                RealRunResult result;
                try
                {
                    result = await activeProjectRun.ExecuteCaseAsync(item.Document, token);
                }
                finally { _realTest.StepReported -= OnStep; }
                BatchResults.Add(index + ". " + item.Entry.DisplayName + " · " +
                    result.Verdict + " · RunId=" + result.Run.Value +
                    (result.EvidencePath is null ? "" : " · HTML=" + result.EvidencePath));
                if (result.Verdict == RealTestVerdict.Failed)
                {
                    // A normal function assertion failure never becomes PASS,
                    // but healthy later cases may collect further diagnosis.
                    // Prepare/Cleanup failures are not safe to continue.
                    if (result.Facts.Any(f => f.Type == "PrepareGate" ||
                        f.Phase is TestPhase.Prepare or TestPhase.Cleanup &&
                        f.Status is not (RealStepStatus.Completed or RealStepStatus.Skipped)))
                        throw new InvalidDataException("用例准备/收尾步骤失败，禁止继续：" +
                            item.Entry.DisplayName);
                    functionalFailure = true;
                    BatchResults.Add("功能 FAIL 已保留；继续后续已冻结的调试用例。");
                }
                else if (result.Verdict is not (RealTestVerdict.Passed or
                    RealTestVerdict.CompletedNoAssertion))
                    throw new InvalidDataException("当前用例数据无效或运行被中止，" +
                        "不能安全继续后续物理动作：" +
                        item.Entry.DisplayName + " · " + result.Verdict);
                if (shared is not null)
                {
                    await shared.Actions.CheckHealthAsync(token);
                    var activeCan = shared.PeriodicTasks
                        .Where(x => x.StoppedUtc is null).ToArray();
                    BatchResults.Add("项目周期 CAN：正在发送 " + activeCan.Length +
                        " 条" + (activeCan.Length == 0 ? "" : " · " +
                        string.Join("；", activeCan.Take(6).Select(x =>
                            "0x" + x.CanId.ToString("X") + " / " +
                            x.PeriodMs + "ms / USB ACK " + x.UsbAcks))));
                    if (shared.LastCaseStoppedPeriodic.Count > 0)
                        BatchResults.Add("本用例停止周期 CAN：" +
                            string.Join("；", shared.LastCaseStoppedPeriodic.Select(x =>
                                "0x" + x.CanId.ToString("X") + " " + x.StopReason +
                                "（源用例 " + x.SourceCaseId + "）")) +
                            "；如后续用例依赖该报文，请检查显式停止和持续时间。");
                }
            }
            shared?.MarkCompleted();
            StatusMessage = functionalFailure
                ? "勾选范围结束：存在真实功能 FAIL，各用例证据已保留；非生产放行。"
                : "勾选范围执行完成：每个用例均有独立记录；动作完成不等于 ECU PASS。";
        }
        catch (OperationCanceledException)
        {
            StatusMessage = "批次已取消。已运行的用例报告保留，剩余用例未执行。";
        }
        catch (Exception error)
        {
            BatchResults.Add("中止于第 " + index + " 个用例：" + error.Message);
            StatusMessage = "批次异常；已停止后续用例，请检查最后一个 RunId、设备与报告。";
        }
        finally
        {
            if (shared is not null)
            {
                try { await shared.DisposeAsync(); }
                catch (Exception cleanupError)
                {
                    BatchResults.Add("项目周期发送/物理授权收尾失败：" +
                        cleanupError.Message);
                    StatusMessage = "设备清理或跨用例证据存在异常；状态 UNKNOWN，" +
                        "不能宣称调试/生产通过。";
                }
            }
            _batchCancellation?.Dispose();
            _batchCancellation = null;
            IsBusy = false;
            ResetFrozenSelection();
            StopSelectedCommand.RaiseCanExecuteChanged();
        }
    }

    /// <summary>
    /// Called when TEST assets change or when returning to the project tab.
    /// Never silently rewrites TestProjectEntry.PackageRevision/PackageSha256.
    /// </summary>
    public void RefreshReferences()
    {
        _ = SynchronizeSavedRevisionAsync();
        var project = _workspace.Current;
        foreach (var row in Packages)
        {
            var current = project?.Definition.Assets.FirstOrDefault(asset =>
                asset.Id.Value == row.AssetId &&
                asset.Kind == ProjectWorkspaceService.TestProgramKind);
            row.RefreshAvailableRevision(current?.Revision, current?.Sha256);
        }
        RaisePropertyChanged(nameof(HasStaleReferences));
        _ = RefreshStepCountsAsync();
    }

    public bool HasStaleReferences => Packages.Any(x => !x.ResourceAvailable);

    public AssetEntry? CurrentAssetFor(TestProjectPackageRow row) =>
        _workspace.Current?.Definition.Assets.FirstOrDefault(x =>
            x.Id.Value == row.AssetId && x.Kind == ProjectWorkspaceService.TestProgramKind);

    private async Task RefreshStepCountsAsync()
    {
        var current = _workspace.Current;
        if (current is null) return;
        foreach (var row in Packages.ToArray())
        {
            if (!Packages.Contains(row)) continue;
            try
            {
                var asset = current.Definition.Assets.FirstOrDefault(x =>
                    x.Id.Value == row.AssetId &&
                    x.Kind == ProjectWorkspaceService.TestProgramKind);
                if (asset is null)
                {
                    row.StepCountLabel = "引用失效";
                    continue;
                }
                var document = await _workspace.OpenTestEditorAsync(AssetId.Create(row.AssetId));
                if (!Packages.Contains(row)) continue;
                row.StepCountLabel = document.Document.Walk().Count().ToString();
            }
            catch (Exception error) when (error is IOException or InvalidDataException or
                                          ArgumentException or UnauthorizedAccessException or
                                          AutoTest.Projects.Project.ProjectDataException)
            {
                row.StepCountLabel = "读取失败";
            }
        }
    }

    private void RefreshAvailable()
    {
        AvailablePackages.Clear();
        var assets = _workspace.Current?.Definition.Assets
            .Where(x => x.Kind == ProjectWorkspaceService.TestProgramKind)
            .OrderBy(x => x.Name, StringComparer.CurrentCultureIgnoreCase)
            .ToArray() ?? Array.Empty<AssetEntry>();
        foreach (var asset in assets)
            AvailablePackages.Add(new TestProjectPackageChoice(asset));
        SelectedAvailable = AvailablePackages.FirstOrDefault();
    }

    private TestProjectDocument Compose() =>
        new(TestProjectDocument.CurrentSchema, _session.Document.Id, (Name ?? "").Trim(),
            Packages.Select(x => x.ToEntry()).ToList());

    private void Add()
    {
        if (SelectedAvailable is not { } choice || IsBusy) return;
        var asset = choice.Asset;
        var row = new TestProjectPackageRow(new TestProjectEntry(
            Guid.NewGuid(), asset.Id.Value, asset.Name));
        if (_selection is not null)
            row.RunSelected = _selection.Get(_session.AssetId.Value, row.ItemId, true).IsSelected;
        row.PropertyChanged += RowChanged;
        Packages.Add(row);
        Renumber();
        SelectedPackage = row;
        RaisePropertyChanged(nameof(SelectionSummary));
        RaisePropertyChanged(nameof(TotalCount));
        row.RefreshAvailableRevision(asset.Revision, asset.Sha256);
        StatusMessage = "已加入测试用例：" + asset.Name + "。重复引用会形成独立的执行条目。";
        RefreshCommands();
        PackageRowsChanged?.Invoke();
        _ = RefreshStepCountsAsync();
    }
    public void AddNewFormalPackage(AssetEntry asset)
    {
        if (IsBusy || asset.Kind != ProjectWorkspaceService.TestProgramKind)
            throw new InvalidOperationException("无法关联非 TEST 资产或忙碌的项目编辑器。");
        RefreshAvailable();
        SelectedAvailable = AvailablePackages.FirstOrDefault(x => x.Asset.Id == asset.Id)
            ?? throw new InvalidOperationException("新 TEST 资产尚未登记在当前工程。");
        Add();
    }

    private async Task RemoveSelectedPackageAsync()
    {
        if (IsBusy || SelectedPackage is not { } row) return;
        if (!_dialogs.Confirm("从当前测试项目移除用例“" + row.Name + "”？" +
            "\\n此操作不会删除源 TEST 文件，也不会影响其他项目引用。")) return;
        Remove();
        // This is a deliberate destructive edit: persist it immediately rather
        // than waiting for an idle timer or expecting the operator to press Save.
        await SaveAsync();
    }

    private void Remove()
    {
        if (SelectedPackage is not { } row || IsBusy) return;
        row.PropertyChanged -= RowChanged;
        var index = Packages.IndexOf(row);
        Packages.Remove(row);
        Renumber();
        RaisePropertyChanged(nameof(SelectedCount));
        RaisePropertyChanged(nameof(TotalCount));
        RaisePropertyChanged(nameof(SelectionSummary));
        SelectedPackage = Packages.Count == 0 ? null : Packages[Math.Min(index, Packages.Count - 1)];
        RefreshCommands();
        PackageRowsChanged?.Invoke();
    }
    private bool CanMove(int direction) => !IsBusy && SelectedPackage is { } row &&
        Packages.IndexOf(row) + direction >= 0 &&
        Packages.IndexOf(row) + direction < Packages.Count;
    private void Move(int direction)
    {
        if (!CanMove(direction) || SelectedPackage is not { } row) return;
        var index = Packages.IndexOf(row);
        Packages.Move(index, index + direction);
        Renumber();
        SelectedPackage = row;
        RefreshCommands();
        PackageRowsChanged?.Invoke();
    }
    private void RefreshCommands()
    {
        RaisePropertyChanged(nameof(IsDirty));
        RaisePropertyChanged(nameof(HasStaleReferences));
        AddCommand?.RaiseCanExecuteChanged();
        CreateNewPackageCommand?.RaiseCanExecuteChanged();
        RemoveCommand?.RaiseCanExecuteChanged();
        UpCommand?.RaiseCanExecuteChanged(); DownCommand?.RaiseCanExecuteChanged();
        SaveCommand?.RaiseCanExecuteChanged(); ReloadCommand?.RaiseCanExecuteChanged();
        RunSelectedCommand?.RaiseCanExecuteChanged();
        StopSelectedCommand?.RaiseCanExecuteChanged();
        if (!IsBusy && IsDirty)
        {
            _autosaveTimer.Stop();
            _autosaveTimer.Start();
        }
    }
    public bool ConfirmClose() =>
        !IsBusy && (!IsDirty || _dialogs.Confirm("测试项目有未保存的用例顺序修改。确定放弃吗？"));

    public async Task<bool> SaveForCloseAsync()
    {
        if (IsBusy) return false;
        if (!IsDirty) return true;
        var previousRevision = Revision;
        await SaveAsync();
        return !IsBusy && !IsDirty && Revision > previousRevision;
    }

    private async Task SaveAsync(bool silent = false)
    {
        if (!IsDirty || IsBusy) return;
        ResetFrozenSelection();
        IsBusy = true;
        try
        {
            var submittedName = Name;
            var changed = Compose();
            changed.Validate();
            var selectedItem = SelectedPackage;
            var selectedAvailableId = SelectedAvailable?.Asset.Id;
            _session = await _workspace.SaveTestProjectEditorAsync(_session, changed);
            // Normalize only the same name draft that was just persisted. Do not
            // overwrite a fresh keystroke made while asynchronous I/O ran.
            if (string.Equals(Name, submittedName, StringComparison.Ordinal))
                Name = _session.Document.Name;
            // Do not reconstruct bound rows after each autosave: preserves selection,
            // scroll, keyboard focus and transient engineer-only checkboxes.
            RefreshAvailable();
            if (selectedAvailableId is { } targetId)
                SelectedAvailable = AvailablePackages.FirstOrDefault(x => x.Asset.Id == targetId)
                    ?? SelectedAvailable;
            if (selectedItem is not null && Packages.Contains(selectedItem))
                SelectedPackage = selectedItem;
            _ = RefreshStepCountsAsync();
            RaisePropertyChanged(nameof(Revision));
            StatusMessage = "测试项目已保存。用例列表引用当前修订；不会自动运行或连接台架。";
        }
        catch (Exception error) when (error is IOException or InvalidDataException or
                                      InvalidOperationException or ArgumentException or
                                      AutoTest.Projects.Project.ProjectDataException)
        {
            StatusMessage = "保存测试项目失败：" + error.Message;
            if (!silent) _dialogs.ShowError(StatusMessage);
        }
        finally { IsBusy = false; }
    }
    public async Task SynchronizeSavedRevisionAsync()
    {
        var current = _workspace.Current;
        var asset = current?.Definition.Assets.FirstOrDefault(a => a.Id == _session.AssetId);
        if (IsBusy || asset is null || current!.Definition.Id != _session.ProjectId ||
            asset.Revision == _session.AssetRevision) return;
        if (IsDirty)
        {
            StatusMessage = "测试项目修订已随用例更新；未保存的顺序草稿仍保留，请核对后重新加载。";
            return;
        }
        await ReloadAsync();
    }

    private async Task ReloadAsync()
    {
        ResetFrozenSelection();
        if (IsBusy || !ConfirmClose()) return;
        IsBusy = true;
        try
        {
            _session = await _workspace.OpenTestProjectEditorAsync(_session.AssetId);
            Name = _session.Document.Name;
            LoadRows(_session.Document);
            RefreshAvailable();
            _ = RefreshStepCountsAsync();
            RaisePropertyChanged(nameof(Revision));
            StatusMessage = "测试项目已从工程重新读取。";
        }
        catch (Exception error) when (error is IOException or InvalidDataException or
                                      InvalidOperationException or ArgumentException or
                                      AutoTest.Projects.Project.ProjectDataException)
        {
            StatusMessage = "重新加载失败：" + error.Message;
            _dialogs.ShowError(StatusMessage);
        }
        finally { IsBusy = false; }
    }
}
