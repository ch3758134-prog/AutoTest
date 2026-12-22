using System.Collections.ObjectModel;
using System.Windows;
using System.Windows.Input;
using AutoTest.Desktop.Hardware;
using AutoTest.Desktop.Configuration;
using AutoTest.Contracts;
using AutoTest.Application.TestAuthoring;
using AutoTest.Devices.Can;
using System.Globalization;
using AutoTest.Specialists.Scan;
using System.IO;
using System.Windows.Controls;
using AutoTest.Core;
using AutoTest.Desktop.Projects;
using AutoTest.Desktop.Dbc;
using AutoTest.Desktop.Testing;
using AutoTest.Desktop.Diagnostics;
using AutoTest.FlashLab.Shell;
using AutoTest.Specialists.Flash;
using System.Text.Json;
using AutoTest.Projects.Project;
using AutoTest.Projects.Resources;
using AutoTest.Testing.Authoring;
using Prism.Commands;
using Prism.Mvvm;

using AutoTest.Application.Production;
namespace AutoTest.Desktop.Shell;

public sealed class EditorTabModel(string key, string title, UserControl view, Func<bool> confirmClose)
{
    public string Key { get; } = key;
    public string Title { get; set; } = title;
    public UserControl View { get; } = view;
    public Func<bool> ConfirmClose { get; } = confirmClose;
    public object? Editor => View.DataContext;

    public CloseDraftDocument CloseDraft => View switch
    {
        TestEditorView view when Editor is TestEditorViewModel testVm =>
            new(Title, () => testVm.IsBusy, () => testVm.IsDirty || view.HasPendingInspectorDraft,
                view.SaveForCloseAsync) { PendingSave = () => testVm.PendingSave },
        PublicFlowEditorView flow =>
            new(Title, () => flow.IsBusy, () => flow.IsDirty,
                () => flow.SaveForCloseAsync()),
        TestProjectWorkbenchView when Editor is TestProjectWorkbenchViewModel projectVm =>
            new(Title, () => projectVm.IsBusy, () => projectVm.IsDirty,
                projectVm.SaveForCloseAsync) { PendingSave = () => projectVm.PendingSave },
        DbcWorkbenchView dbcView when Editor is DbcWorkbenchViewModel dbcVm =>
            new(Title, () => dbcVm.IsBusy, () => dbcVm.IsDirty,
                async () => dbcView.TryFinishEditing() && await dbcVm.SaveForCloseAsync()),
        ConfigurationWorkbenchView when Editor is ConfigurationWorkbenchViewModel configVm =>
            new(Title, () => configVm.IsBusy, () => configVm.IsDirty, configVm.SaveForCloseAsync),
        ProjectConfigurationOverviewView configurationOverview =>
            new(Title, () => configurationOverview.IsBusy,
                () => configurationOverview.HasUnsavedDrafts,
                configurationOverview.SaveForCloseAsync),
        _ => new(Title, () => false, () => false, () => Task.FromResult(true))
    };
}

/// <summary>Only presentation state and UX commands. Project data remains in ProjectWorkspaceService.</summary>
public sealed partial class MainWindowViewModel : BindableBase
{
    // Identifies the binary that is ACTUALLY loaded, not the latest GitHub
    // branch. A stale EXE is visible even if local source was updated.
    public string RuntimeBuildLabel => RuntimeBuildIdentity.ShortLabel;
    public string RuntimeBuildDetails => RuntimeBuildIdentity.DiagnosticText;
    private readonly ProjectWorkspaceService _workspace;
    private readonly HardwareConnectionService _hardware;
    private readonly RealTestWorkbenchService _realTest;
    private readonly TestAuthoringUseCases _testAuthoring;
    private readonly LiveDbcSignalService _liveSignals;
    // Specialist monitor decoding is independent of the TEST run's DBC pins.
    private readonly LiveDbcSignalService _canMonitorSignals;
    private readonly SemaphoreSlim _canDecodeBindGate = new(1, 1);
    private string? _canMonitorBoundDbcFingerprint;
    private string? _activeEditorProjectPath;
    private OpenProjectContext? _resourceTreeSnapshot;
    private string _hardwareStatus = "USB 未连接";
    private string _scanStatus = "扫码未开始";
    private bool _hardwareBusy;
    private bool _ecuCanBaudApplying;
    public DelegateCommand ApplyEcuCanBitrateCommand { get; }
    private string _canId = "";
    private bool _canExtended;
    private string _canData = "00 00 00 00 00 00 00 00";
    private string _canTxStatus = "等待发送";
    private readonly NewProjectDialogService _newDialog;
    private readonly ProjectFileDialogService _fileDialogs;
    private readonly DbcEditorDialogs _dbcDialogs;
    private readonly TestEditorDialogs _testDialogs;
    private readonly DocumentWorkspaceState<EditorTabModel> _documents = new();
    private bool _closeGuardActive;
    private bool _savingActive;
    private bool _autosaveActive;
    private readonly SemaphoreSlim _editorSaveGate = new(1, 1);
    private readonly Dictionary<Guid, (Window Window, DbcWorkbenchViewModel Editor)>
        _dbcToolWindows = new();
    private DbcToolHomeWindow? _dbcHomeWindow;
    public ObservableCollection<EditorTabModel> OpenEditors => _documents.Tabs;
    private readonly RecentProjectStore _recentProjects;
    private readonly RecentEditorDocumentStore _recentEditors = new();
    private string _statusMessage = "尚未打开工程";
    private string _engineeringNameDraft = "";
    private string _engineeringModelDraft = "";
    private string _engineeringCustomerDraft = "";
    private string _engineeringBarcodeStructureDraft =
        ProjectBarcodeExpectation.ExampleTemplate;
    private bool _isBusy;
    private ResourceTreeNode? _selectedResource;
    private AssetId? _lastTestCaseAssetId;
    private readonly ProjectRunSelectionState _runSelections = new();

    public MainWindowViewModel(
        ProjectWorkspaceService workspace, NewProjectDialogService newDialog,
        ProjectFileDialogService fileDialogs, DbcEditorDialogs dbcDialogs,
        TestEditorDialogs testDialogs, RecentProjectStore recentProjects,
        HardwareConnectionService hardware, RealTestWorkbenchService realTest,
        LiveDbcSignalService liveSignals, TestAuthoringUseCases testAuthoring)
    {
        _workspace = workspace;
        _runSelections.Changed += RefreshProjectCounts;
        _hardware = hardware;
        _hardware.EcuCanBitrateSelectionChanged += OnSelectedEcuCanRateChanged;
        _realTest = realTest;
        _testAuthoring = testAuthoring;
        _liveSignals = liveSignals;
        _canMonitorSignals = liveSignals.Fork();
        InitializeScannerWorkbench();
        InitializeProductionWorkspace();
        _newDialog = newDialog;
        _fileDialogs = fileDialogs;
        _dbcDialogs = dbcDialogs;
        _testDialogs = testDialogs;
        _recentProjects = recentProjects;
        StartPrimaryCommand = new DelegateCommand(async () => await StartPrimaryAsync());
        StartSecondaryCommand = new DelegateCommand(async () => await StartSecondaryAsync());
        NewProjectCommand = new DelegateCommand(async () => await OpenNewProjectAsync(), () => !IsBusy);
        OpenProjectCommand = new DelegateCommand(async () => await OpenProjectAsync(), () => !IsBusy);
        NewTestProgramCommand = new DelegateCommand(async () => await CreateTestProgramAsync(),
            () => HasProject && !IsBusy);
        NewTestProjectCommand = new DelegateCommand(async () => await CreateTestProjectAsync(),
            () => HasProject && !IsBusy);
        ImportDbcCommand = new DelegateCommand(async () => await ImportDbcAsync(),
            () => HasProject && !IsBusy);
        ImportFirmwareCommand = new DelegateCommand(async () => await ImportFirmwareAsync(),
            () => HasProject && !IsBusy);
        ImportWaveCommand = new DelegateCommand(async () => await ImportWaveAsync(),
            () => HasProject && !IsBusy);
        CreateControllerConfigCommand = new DelegateCommand(
            async () => await CreateConfigurationAsync(ProjectWorkspaceService.ControllerKind),
            () => HasProject && !IsBusy);
        CreateWaveConfigCommand = new DelegateCommand(
            async () => await CreateConfigurationAsync(ProjectWorkspaceService.WaveSettingsKind),
            () => HasProject && !IsBusy);
        CreateFlashConfigCommand = new DelegateCommand(
            OpenNativeFlashProfile, () => HasProject && !IsBusy);
        CreateScanConfigCommand = new DelegateCommand(
            OpenProductionProjectLibrary, () => HasProject && !IsBusy);
        OpenConfigurationCommand = new DelegateCommand(async () => await OpenSelectedConfigurationAsync(),
            () => SelectedResourceIsConfiguration && !IsBusy);
        OpenDbcCommand = new DelegateCommand(async () => await OpenSelectedDbcAsync(),
            () => SelectedResourceIsDbc && !IsBusy);
        OpenTestProgramCommand = new DelegateCommand(async () => await OpenSelectedTestProgramAsync(),
            () => SelectedResourceIsTestProgram && !IsBusy);
        RenameProjectCommand = new DelegateCommand(async () => await RenameProjectAsync(),
            () => HasProject && !IsBusy);
        SaveEngineeringProjectInfoCommand = new DelegateCommand(
            async () => await SaveEngineeringProjectInfoAsync(),
            () => HasProject && !IsBusy);
        SaveEngineeringBarcodeCommand = new DelegateCommand(
            async () => await SaveEngineeringBarcodeAsync(),
            () => HasProject && !IsBusy);
        RenameCurrentDbcCommand = new DelegateCommand(async () => await RenameCurrentDbcAsync(),
            () => HasProject && !IsBusy);
        RenameResourceCommand = new DelegateCommand(async () => await RenameResourceAsync(),
            () => _selectedResource?.Asset is not null && !IsBusy);
        RemoveReferenceCommand = new DelegateCommand(async () => await RemoveReferenceAsync(),
            () => _selectedResource?.Asset is not null && !IsBusy);
        ConnectHardwareCommand = new DelegateCommand(async () => await ToggleHardwareAsync(),
            () => _hardware.PhysicalHardwareAccessAllowed && !_hardwareBusy && !_ecuCanBaudApplying);
        ApplyEcuCanBitrateCommand = new DelegateCommand(
            async () => await ApplyEcuCanBitrateAsync(),
            () => !_hardwareBusy && !_ecuCanBaudApplying);
        OpenCanMonitorCommand = new DelegateCommand(async () => await OpenCanMonitorAsync());
        TransmitCanCommand = new DelegateCommand(async () => await TransmitCanAsync(),
            () => !_hardwareBusy && _hardware.IsConnected &&
                  _hardware.IsEcuCanBitrateApplied);
        SaveActiveCommand = new DelegateCommand(async () => await SaveActiveAsync());
        UndoActiveCommand = new DelegateCommand(UndoActive);
        RedoActiveCommand = new DelegateCommand(RedoActive);
        CheckActiveCommand = new DelegateCommand(CheckActive);
        OpenDbcToolCommand = new DelegateCommand(async () => await OpenDbcToolAsync());
        OpenIndependentDbcCommand = new DelegateCommand(async () => await OpenIndependentDbcAsync());
        NewIndependentDbcCommand = new DelegateCommand(async () => await NewIndependentDbcAsync());
        OpenUdsWorkbenchCommand = new DelegateCommand(OpenUdsWorkbench);
        OpenRecordHistoryCommand = new DelegateCommand(OpenRecordHistory);
        ReturnToTestCommand = new DelegateCommand(async () => await ReturnToTestAsync());
        OpenFirstTestProjectCommand = new DelegateCommand(async () => await OpenFirstAssetAsync(
            ProjectWorkspaceService.TestProjectKind, CreateTestProjectAsync));
        NewPublicFlowCommand = new DelegateCommand(async () => await CreatePublicFlowAsync(),
            () => HasProject && !IsBusy);
        OpenFirstTestProgramCommand = new DelegateCommand(async () => await OpenFirstAssetAsync(
            ProjectWorkspaceService.TestProgramKind, CreateTestProgramAsync));
        OpenProjectConfigurationOverviewCommand = new DelegateCommand(ShowProjectConfiguration);
        RefreshEngineeringSetupCommand = new DelegateCommand(async () => await RefreshEngineeringSetupAsync());
        _setupRefreshDebounce.Tick += async (_, _) =>
        {
            _setupRefreshDebounce.Stop();
            await RefreshEngineeringSetupAsync();
        };
        ReadEngineeringClampGpioCommand = new DelegateCommand(async () => await ReadEngineeringClampGpioAsync());
        EngineeringClamp1PressCommand = new DelegateCommand(async () => await RunEngineeringClampAsync(1, true));
        EngineeringClamp1ReleaseCommand = new DelegateCommand(async () => await RunEngineeringClampAsync(1, false));
        EngineeringClamp2PressCommand = new DelegateCommand(async () => await RunEngineeringClampAsync(2, true));
        EngineeringClamp2ReleaseCommand = new DelegateCommand(async () => await RunEngineeringClampAsync(2, false));
        EngineeringIgnOnCommand = new DelegateCommand(async () => await RunEngineeringIgnAsync(true));
        EngineeringIgnOffCommand = new DelegateCommand(async () => await RunEngineeringIgnAsync(false));
        OpenControllerCommand = new DelegateCommand(async () => await OpenConfigurationKindAsync(
            ProjectWorkspaceService.ControllerKind));
        OpenWaveConfigCommand = new DelegateCommand(async () => await OpenConfigurationKindAsync(
            ProjectWorkspaceService.WaveSettingsKind));
        OpenScanConfigCommand = new DelegateCommand(OpenProductionProjectLibrary);
        OpenFlashConfigCommand = new DelegateCommand(OpenNativeFlashProfile);
        OpenWaveWorkbenchCommand = new DelegateCommand(async () => await OpenWaveWorkbenchAsync());
        OpenManualBenchCommand = new DelegateCommand(async () => await OpenManualBenchAsync());
        OpenFlashWorkbenchCommand = new DelegateCommand(async () => await OpenFlashWorkbenchAsync(),
            () => !_openingFlashLab && !_hardwareBusy);
        OpenNativeFlashProfileCommand = new DelegateCommand(OpenNativeFlashProfile);
        InitializeEngineeringResourceWorkbench();
        InitializeEngineeringHomeNavigation();
        // The ECU project itself is the authoring scope; no TCF/TBC
        // selection is required to begin configuring this fixed station.
        OpenFirstConfigurationCommand = new DelegateCommand(ShowProjectConfiguration);
        HelpCommand = new DelegateCommand(() =>
            MessageBox.Show(
                "测试工程：左侧单击用例编辑，新增用例自动加入正式 TEST 顺序。\n" +
                "双击步骤编辑，Ctrl+Space 插入步骤，F9 断点，Ctrl+Z/Y 撤销重做。\n" +
                "DBC、波形、烧录和公共流程属于当前工程的共享专业资源。\n" +
                "临时调试范围不改变生产执行顺序，正式生产仍需真实工位验证。",
                "AutoTest · 编辑帮助", MessageBoxButton.OK, MessageBoxImage.Information));
        // USB diagnostics may burst during faults; coalesce instead of queueing WPF invocations.
        _hardware.EvidenceRecorded += QueueHardwareStatusUi;
        // CAN UI uses one bounded, fixed-rate dispatcher batch; never queue one WPF job per frame.
        InitializeCanMonitorUi();
        _workspace.CurrentChanged += OnWorkspaceChanged;
        RebuildResourceTree();
        RaiseStartStateChanged();
    }

    private void OnWorkspaceChanged(object? sender, EventArgs e)
    {
        var dispatcher = global::System.Windows.Application.Current?.Dispatcher;
        if (dispatcher is not null && !dispatcher.CheckAccess())
        {
            if (!dispatcher.HasShutdownStarted && !dispatcher.HasShutdownFinished)
                dispatcher.BeginInvoke(new Action(HandleWorkspaceChanged));
            return;
        }

        HandleWorkspaceChanged();
    }

    private void HandleWorkspaceChanged()
    {
            var previous = _resourceTreeSnapshot;
            var current = _workspace.Current;
            var isProjectSwitch = ProjectWorkspaceChangeClassifier.IsProjectSwitch(
                previous, current);
            var projectInfoChanged = isProjectSwitch ||
                !string.Equals(previous?.Definition.Name, current?.Definition.Name,
                    StringComparison.Ordinal) ||
                !string.Equals(previous?.Definition.EcuModelCode,
                    current?.Definition.EcuModelCode, StringComparison.Ordinal) ||
                !string.Equals(previous?.Definition.CustomerCode,
                    current?.Definition.CustomerCode, StringComparison.Ordinal) ||
                !string.Equals(previous?.Definition.BarcodeExpectation?.ToTemplate(),
                    current?.Definition.BarcodeExpectation?.ToTemplate(),
                    StringComparison.Ordinal);
            RaisePropertyChanged(nameof(SelectedConfigurationSummary));
            if (_activeEditorProjectPath is not null &&
                !string.Equals(_activeEditorProjectPath, _workspace.Current?.ManifestPath,
                    StringComparison.OrdinalIgnoreCase))
                ClearEditor();
            RaisePropertyChanged(nameof(HasProject));
            RaisePropertyChanged(nameof(CurrentProjectName));
            // TEST autosave cannot overwrite an in-progress engineering-info draft.
            if (projectInfoChanged) SyncEngineeringProjectInfoDraft();
            RaisePropertyChanged(nameof(CurrentProjectPath));
            RaisePropertyChanged(nameof(AssetCount));
            RaisePropertyChanged(nameof(TestProjectCount));
            RaisePropertyChanged(nameof(ActiveDbcLabel));
            RaisePropertyChanged(nameof(TestProgramCount));
            RaisePropertyChanged(nameof(ConfigurationCount));
            foreach (var projectTab in OpenEditors.ToArray())
            {
                if (projectTab.Editor is TestProjectWorkbenchViewModel projectEditor)
                    projectEditor.RefreshReferences();
                else if (projectTab.Editor is TestEditorViewModel testEditor)
                    _ = testEditor.SynchronizeSavedRevisionAsync();
                else if (projectTab.View is PublicFlowEditorView flowEditor)
                    _ = flowEditor.SynchronizeSavedRevisionAsync();
            }
            ReconcileResourceTree();
            // One UI-dispatched owner updates resource and navigation state.
            // ProjectWorkspaceService may raise CurrentChanged from an I/O
            // continuation; neither command updates nor resource collections
            // may run on that background thread.
            RefreshEngineeringResourceWorkspaceState();
            OpenEngineeringHomeCommand.RaiseCanExecuteChanged();
            // The independent CAN monitor is permanently docked in the
            // engineering workspace, not owned by the specialist tool tab.
            // Only project/DBC revision changes rebind its decoder: TEST case
            // switching and step edits must never clear live signals or DATA.
            _ = RefreshCanMonitorDecodingAsync();
            RaiseStartStateChanged();
            // Resource edits and idle autosaves are not project-opening events.
            // Do not overwrite an actual run, save or hardware status with a
            // generic "project loaded" message on every manifest revision.
            if (isProjectSwitch)
            {
                StatusMessage = current is not null
                    ? "工程已载入：" + current.ManifestPath
                    : "尚未打开工程";
                if (current is not null)
                {
                    try { _recentProjects.Remember(current.ManifestPath); }
                    catch (Exception error) when (error is IOException or
                        UnauthorizedAccessException or ArgumentException or JsonException)
                    {
                        StatusMessage = "工程已打开，但无法保存最近工程记录：" +
                            error.Message;
                    }
                }
            }
            RefreshCommands();
            QueueEngineeringSetupRefresh();
    }

    public sealed record CanMonitorRow(string Time, string Port, string Id, string Format,
        byte Dlc, string Data, long Lost, string Direction = "RX")
    {
        // Compact visual timestamp; full precision remains in Time and logs.
        public string CompactTime => Time.Length > 9 ? Time[^9..] : Time;
        public string SpacedData => CanByteDisplay.Spaced(Data, Dlc);
    }

    /// <summary>
    /// Independent engineering CAN monitor row. Grouping uses channel, IDE,
    /// CAN ID and RX/TX-ACK so unlike raw trace records it never shifts a row
    /// for each new frame. The count is a UI-observed sample, not a physical
    /// bus frame counter or durable test evidence.
    /// </summary>
    public sealed class CanIdMonitorRow : BindableBase
    {
        private string _time;
        private string _data;
        private byte _dlc;
        private long _count;
        private long _lost;
        public CanIdMonitorRow(CanMonitorRow sample, long order, long observations = 1)
        {
            Port = sample.Port;
            Id = sample.Id;
            Format = sample.Format;
            Direction = sample.Direction;
            _time = sample.Time;
            _data = sample.Data;
            _dlc = sample.Dlc;
            _lost = sample.Lost;
            _count = observations;
            LastOrder = order;
        }
        public string Port { get; }
        public string Id { get; }
        public string Format { get; }
        public string Direction { get; }
        public string Time
        {
            get => _time;
            private set
            {
                if (SetProperty(ref _time, value))
                {
                    RaisePropertyChanged(nameof(CompactTime));
                    RaisePropertyChanged(nameof(MonitorTime));
                }
            }
        }
        // Keep the full timestamp for tooltips; the live table is compact.
        public string CompactTime => Time.Length > 9 ? Time[^9..] : Time;
        public string MonitorTime => Time.Length >= 8 ? Time[..8] : Time;
        public string CompactData => CanByteDisplay.Compact(Data, Dlc);
        // One complete hex payload in the CAN monitor. DLC is the real
        // frame length, so shorter frames never display fabricated bytes.
        public string SpacedData => CanByteDisplay.Spaced(Data, Dlc);
        public string Data
        {
            get => _data;
            private set
            {
                if (SetProperty(ref _data, value))
                {
                    RaisePropertyChanged(nameof(SpacedData));
                    RaisePropertyChanged(nameof(CompactData));
                }
            }
        }
        public byte Dlc
        {
            get => _dlc;
            private set
            {
                if (SetProperty(ref _dlc, value))
                {
                    RaisePropertyChanged(nameof(SpacedData));
                    RaisePropertyChanged(nameof(CompactData));
                }
            }
        }
        public long Count
        {
            get => _count;
            private set
            {
                if (SetProperty(ref _count, value)) RaisePropertyChanged(nameof(CountDisplay));
            }
        }
        // RX/TX-ACK count observations; MCU mode has no 0x55 counter and
        // must not pretend it observed CAN TX-complete events.
        public string CountDisplay => Direction == "MCU" ? "—" : Count.ToString();
        public long Lost { get => _lost; private set => SetProperty(ref _lost, value); }
        private string _periodDisplay = "—";
        public string PeriodDisplay
        {
            get => _periodDisplay;
            private set => SetProperty(ref _periodDisplay, value);
        }
        public long LastOrder { get; private set; }

        /// <summary>
        /// Immutable-in-practice display snapshot for Pause. RX continues to
        /// update the live source, without touching this row or the hardware.
        /// </summary>
        public CanIdMonitorRow Snapshot()
        {
            var frame = new CanMonitorRow(Time, Port, Id, Format, Dlc,
                Data, Lost, Direction);
            var snapshot = new CanIdMonitorRow(frame, LastOrder, Count)
            {
                PeriodDisplay = PeriodDisplay
            };
            return snapshot;
        }

        internal void Update(CanMonitorRow frame, long order, long observations = 1)
        {
            // Only the newest observation of the SAME physical CAN identity
            // may change a row. RX and TX-ACK never overwrite one another.
            Time = frame.Time;
            Data = frame.Data;
            Dlc = frame.Dlc;
            Lost = frame.Lost;
            Count += observations;
            LastOrder = order;
        }
        internal void UpdateMcuConfiguration(CanMonitorRow frame, long order,
            ushort periodMs)
        {
            // ID/DATA are the acknowledged 0x50 HOST configuration for this
            // USB session. Running is separately confirmed by MCU 0x53.
            // No per-frame TX counter can be inferred from these commands.
            Time = frame.Time;
            Data = frame.Data;
            Dlc = frame.Dlc;
            Lost = 0;
            PeriodDisplay = periodMs.ToString() + "ms";
            LastOrder = order;
        }
    }

    public sealed record DecodedCanRow(string Time, string Target, string Value,
        string Unit, string Status)
    {
        public string CompactTime => Time.Length > 9 ? Time[^9..] : Time;
    }
    public MonitorDisplayCollection<CanMonitorRow> CanRecords { get; } = new();
    public ObservableCollection<CanIdMonitorRow> CanIdRecords { get; } = new();
    public MonitorDisplayCollection<DecodedCanRow> DecodedCanRecords { get; } = new();
    public string ActiveDbcLabel => _workspace.Current?.Definition.Assets
        .FirstOrDefault(a => a.Kind == ProjectWorkspaceService.DbcKind)?.Name ?? "设置 DBC";

    public ObservableCollection<ResourceTreeNode> ResourceNodes { get; } = new();

    // The old asset tree remains an internal adapter during migration, but the
    // operator-facing navigation only projects the sole ordered TEST program.
    // Reusable flows are secondary and never imply inclusion in production.
    public ObservableCollection<ResourceTreeNode> OrderedCaseNodes { get; } = new();
    public ObservableCollection<ResourceTreeNode> OrderedCaseTreeRoots { get; } = new();
    public ObservableCollection<ResourceTreeNode> PublicFlowNodes { get; } = new();
    public int OrderedCaseCount => OrderedCaseNodes.Count;
    public bool HasOrderedCases => OrderedCaseNodes.Count != 0;

    private void RefreshCaseNavigation()
    {
        var currentProject = ResourceNodes.FirstOrDefault(n => n.Role == "Project");
        var previousSelection = _selectedResource?.RunSelection;
        var selectedCaseAsset = _selectedResource?.Role == "Case"
            ? _selectedResource.Asset?.Id : null;
        OrderedCaseNodes.Clear();
        OrderedCaseTreeRoots.Clear();
        if (currentProject is not null)
        {
            foreach (var child in currentProject.Children)
                OrderedCaseTreeRoots.Add(child);
            foreach (var node in AllNodes(currentProject.Children)
                .Where(n => n.Role == "Case" && n.Asset is not null))
                OrderedCaseNodes.Add(node);
        }
        if (selectedCaseAsset is not null)
        {
            var replacement = OrderedCaseNodes.FirstOrDefault(x =>
                previousSelection is not null &&
                ReferenceEquals(x.RunSelection, previousSelection))
                ?? OrderedCaseNodes.FirstOrDefault(x => x.Asset?.Id == selectedCaseAsset);
            if (replacement is not null && !ReferenceEquals(_selectedResource, replacement))
            {
                if (_selectedResource is not null) _selectedResource.IsSelected = false;
                _selectedResource = replacement;
                replacement.IsSelected = true;
                RaiseSelectedResourceChanges();
            }
        }
        PublicFlowNodes.Clear();
        foreach (var flow in ResourceNodes.Where(n => n.Asset?.Kind ==
            ProjectWorkspaceService.PublicFlowKind))
            PublicFlowNodes.Add(flow);
        RaisePropertyChanged(nameof(OrderedCaseCount));
        RaisePropertyChanged(nameof(HasOrderedCases));
    }
    public string HardwareStatus
    {
        get => _hardwareStatus;
        private set => SetProperty(ref _hardwareStatus, value);
    }
    public string ScanStatus
    {
        get => _scanStatus;
        private set => SetProperty(ref _scanStatus, value);
    }
    public IReadOnlyList<HardwareConnectionService.EcuCanRateChoice> EcuCanRateChoices =>
        HardwareConnectionService.EcuCanRateChoices;
    public int RequestedEcuCanBitrateKbps
    {
        get => _hardware.RequestedEcuCanBitrateKbps;
        set
        {
            if (value == _hardware.RequestedEcuCanBitrateKbps) return;
            try
            {
                _hardware.SelectRequestedEcuCanBitrate(value);
                StatusMessage = "ECU CAN 已选择 " + value + " kbit/s；点击应用。";
                RaisePropertyChanged(nameof(EcuCanRateStatus));
            }
            catch (Exception error) when (error is InvalidOperationException or
                ArgumentOutOfRangeException)
            {
                StatusMessage = "ECU CAN 波特率未改变：" + error.Message;
                RaisePropertyChanged(nameof(RequestedEcuCanBitrateKbps));
            }
        }
    }

    public string EcuCanRateStatus => _hardware.EcuCanBitrateStatus;

    private async Task ApplyEcuCanBitrateAsync()
    {
        if (_hardwareBusy || _ecuCanBaudApplying) return;
        _ecuCanBaudApplying = true;
        ApplyEcuCanBitrateCommand.RaiseCanExecuteChanged();
        ConnectHardwareCommand.RaiseCanExecuteChanged();
        try
        {
            var confirmed = await _hardware.ApplyRequestedEcuCanBitrateAsync();
            StatusMessage = "ECU CAN 已设置：" + confirmed + " kbit/s。";
        }
        catch (Exception error)
        {
            StatusMessage = "ECU CAN 波特率应用失败：" + error.Message;
        }
        finally
        {
            _ecuCanBaudApplying = false;
            RaisePropertyChanged(nameof(EcuCanRateStatus));
            ApplyEcuCanBitrateCommand.RaiseCanExecuteChanged();
            ConnectHardwareCommand.RaiseCanExecuteChanged();
        }
    }

    private void OnSelectedEcuCanRateChanged(int kbps)
    {
        var dispatcher = global::System.Windows.Application.Current?.Dispatcher;
        if (dispatcher is null) return;
        void NotifyRate()
        {
            RaisePropertyChanged(nameof(RequestedEcuCanBitrateKbps));
            RaisePropertyChanged(nameof(EcuCanRateStatus));
            TransmitCanCommand?.RaiseCanExecuteChanged();
        }
        if (dispatcher.CheckAccess()) NotifyRate();
        else dispatcher.BeginInvoke(new Action(NotifyRate));
    }

    public string ConnectionButtonText => !_hardware.PhysicalHardwareAccessAllowed
        ? "离线验收（已禁用）" : _hardwareBusy ? "正在操作…" :
        _hardware.HasSession ? "断开" : "连接";
    public DelegateCommand ConnectHardwareCommand { get; }
    public DelegateCommand OpenCanMonitorCommand { get; }
    public DelegateCommand TransmitCanCommand { get; }
    public DelegateCommand SaveActiveCommand { get; }
    public DelegateCommand UndoActiveCommand { get; }
    public DelegateCommand RedoActiveCommand { get; }
    public DelegateCommand CheckActiveCommand { get; }
    public DelegateCommand OpenDbcToolCommand { get; }
    public DelegateCommand OpenIndependentDbcCommand { get; }
    public DelegateCommand NewIndependentDbcCommand { get; }
    public DelegateCommand OpenUdsWorkbenchCommand { get; }
    public DelegateCommand OpenRecordHistoryCommand { get; }
    public DelegateCommand HelpCommand { get; }
    public DelegateCommand OpenFirstTestProjectCommand { get; }

    public DelegateCommand NewPublicFlowCommand { get; }
    public DelegateCommand ReturnToTestCommand { get; }
    public DelegateCommand OpenFirstTestProgramCommand { get; }
    public DelegateCommand OpenFirstConfigurationCommand { get; }
    public DelegateCommand OpenProjectConfigurationOverviewCommand { get; }
    public DelegateCommand OpenControllerCommand { get; }
    public DelegateCommand OpenWaveConfigCommand { get; }
    public DelegateCommand OpenScanConfigCommand { get; }
    public DelegateCommand OpenFlashConfigCommand { get; }
    public DelegateCommand OpenWaveWorkbenchCommand { get; }
    public DelegateCommand OpenManualBenchCommand { get; }
    public DelegateCommand OpenFlashWorkbenchCommand { get; }
    public DelegateCommand OpenNativeFlashProfileCommand { get; }
    public int TestProjectCount => _workspace.Current?.Definition.Assets.Count(x =>
        x.Kind == ProjectWorkspaceService.TestProjectKind) ?? 0;
    public int TestProgramCount => _workspace.Current?.Definition.Assets.Count(x =>
        x.Kind == ProjectWorkspaceService.TestProgramKind) ?? 0;
    // Counts actual manifest resources, excluding TEST definitions and old
    // format placeholders. Native FLASH publication is managed separately.
    public int ConfigurationCount => _workspace.Current?.Definition.Assets.Count(x =>
        x.Kind is ProjectWorkspaceService.DbcKind or ProjectWorkspaceService.FirmwareKind
            or ProjectWorkspaceService.WaveKind or ProjectWorkspaceService.WaveSettingsKind
            or ProjectWorkspaceService.InspectionKind) ?? 0;
    private async Task OpenFirstAssetAsync(string kind, Func<Task> create)
    {
        if (_workspace.Current is null) return;
        var first = _workspace.Current.Definition.Assets.FirstOrDefault(a => a.Kind == kind);
        if (first is null)
        {
            if (kind == ProjectWorkspaceService.TestProjectKind)
            {
                StatusMessage = "当前工程缺少必要的 TEST 顺序，无法打开。";
                return;
            }
            await create();
            return;
        }
        SelectAsset(first.Id);
        if (kind == ProjectWorkspaceService.TestProjectKind) await OpenSelectedTestProjectAsync();
        else await OpenSelectedTestProgramAsync();
    }
    /// <summary>
    /// The ECU project home is a normal editor document, not a detached
    /// information popup that hides the workspace and opens dead buttons.
    /// </summary>
    // A project root opens the actual work object. Resource review remains an
    // The real ECU engineering home is an ordinary non-blocking work surface.
    // TEST, DBC, WAVE, FLOW and FLASH all navigate from the SAME project.
    public void ShowOverview()
    {
        if (_workspace.Current is null) return;
        ActivateEditor("project-overview",
            new ProjectOverviewView(this),
            "ECU 工程 · " + CurrentProjectName, () => true);
        QueueEngineeringSetupRefresh();
    }

    private async Task OpenDefaultEngineeringDocumentAsync()
    {
        if (_workspace.Current is null) return;
        if (TestProjectCount != 1)
        {
            // Legacy or damaged projects are repairable, never guessed from a
            // second TEST project and never allowed to throw on window startup.
            StatusMessage = "当前工程不具备完整的 TEST 结构，无法打开测试程序。";
            ShowOverview();
            return;
        }
        try
        {
        // Opening an ECU project means editing its TEST cases, not opening a
        // management editor for the invocation list or an empty project tree.
        var project = _workspace.Current.Definition.Assets.SingleOrDefault(a =>
            a.Kind == ProjectWorkspaceService.TestProjectKind);
        if (project is null) return;
        var session = await _workspace.OpenTestProjectEditorAsync(project.Id);
        var first = session.Document.Packages.FirstOrDefault();
        if (first is null)
        {
            await OpenFirstAssetAsync(ProjectWorkspaceService.TestProjectKind,
                CreateTestProjectAsync);
            return;
        }
        var caseAsset = _workspace.Current.Definition.Assets.FirstOrDefault(a =>
            a.Kind == ProjectWorkspaceService.TestProgramKind &&
            a.Id.Value == first.PackageAssetId);
        if (caseAsset is null)
        {
            StatusMessage = "正式 TEST 中引用的用例缺失；请打开检测顺序修复引用。";
            await OpenFirstAssetAsync(ProjectWorkspaceService.TestProjectKind,
                CreateTestProjectAsync);
            return;
        }
        SelectResource(AllNodes(ResourceNodes).FirstOrDefault(n => n.Role == "Case" &&
            n.Asset?.Id == caseAsset.Id) ??
            new ResourceTreeNode(caseAsset.Name, "", caseAsset.RelativePath,
                caseAsset.Kind, caseAsset, role: "Case"));
        await OpenSelectedResourceAsync();
        }
        catch (Exception error) when (error is not OutOfMemoryException)
        {
            // A broken TEST definition should show an actionable engineering
            // problem, not escape through startup's async void UI event.
            StatusMessage = "当前 TEST 项目无法打开：" + error.Message +
                "。工程内其他资源仍可在工程首页使用。";
            System.Diagnostics.Trace.TraceWarning("Default TEST editor failed: " + error);
            ShowOverview();
        }
    }

    private async Task ReturnToTestAsync()
    {
        if (_workspace.Current is null) return;
        var current = _workspace.Current;
        var last = _lastTestCaseAssetId is { } id
            ? current.Definition.Assets.FirstOrDefault(a =>
                a.Id == id && a.Kind == ProjectWorkspaceService.TestProgramKind)
            : null;
        if (last is null)
        {
            await OpenDefaultEngineeringDocumentAsync();
            return;
        }
        SelectResource(OrderedCaseNodes.FirstOrDefault(n => n.Asset?.Id == last.Id) ??
            new ResourceTreeNode(last.Name, "", last.RelativePath,
                last.Kind, last, role: "Case"));
        await OpenSelectedResourceAsync();
    }

    public void ShowProjectConfiguration()
    {
        // Keep the old command name as a private handler only. The user now
        // navigates one ECU engineering resource workbench; a secondary
        // config/inspection approval page is no longer an authoring task.
        OpenEngineeringResources();
    }

    private bool _openingFlashLab;
    private ManualBenchWindow? _manualBenchWindow;
    private WaveWorkbenchWindow? _waveWorkbenchWindow;

    private Task OpenWaveWorkbenchAsync()
    {
        // Wave archives can be opened without an ECU project. Live CAN capture
        // still requires a revision-checked project DBC and is not fabricated.
        if (_waveWorkbenchWindow is { IsVisible: true })
        {
            _waveWorkbenchWindow.Activate();
            return Task.CompletedTask;
        }
        // Opening a READ-ONLY observer must never disconnect a live USB
        // session. The independent wave decoder owns no USB handle.
        WaveWorkbenchViewModel? model = null;
        try
        {
            model = new WaveWorkbenchViewModel(
                _workspace, _liveSignals, _hardware, _realTest);
            var view = new WaveWorkbenchWindow(model,
                () => OpenWaveConfigCommand.Execute());
            _waveWorkbenchWindow = view;
            view.Owner = global::System.Windows.Application.Current.MainWindow;
            view.Closed += async (_, _) =>
            {
                _waveWorkbenchWindow = null;
                await RefreshEngineeringResourcesAsync();
            };
            view.Show();
        }
        catch (Exception error)
        {
            // A failed WPF window must not leave a decoder fork subscribed
            // to hardware frames or project-revision events.
            model?.Close();
            _waveWorkbenchWindow = null;
            StatusMessage = "波形工具未能启动：" + error.Message;
        }
        return Task.CompletedTask;
    }

    private Task OpenManualBenchAsync()
    {
        if (_manualBenchWindow is { IsVisible: true })
        {
            _manualBenchWindow.Activate();
            return Task.CompletedTask;
        }
        // The bench observes the same station; only actual WRITE operations
        // compete for the hardware authorisation gate, not window opening.
        ManualBenchViewModel? model = null;
        try
        {
            model = new ManualBenchViewModel(_workspace, _hardware);
            var view = new ManualBenchWindow(model);
            _manualBenchWindow = view;
            view.Closed += async (_, _) =>
            {
                _manualBenchWindow = null;
                await RefreshEngineeringSetupAsync();
            };
            view.Owner = global::System.Windows.Application.Current.MainWindow;
            view.Show();
        }
        catch (Exception error)
        {
            // Closing a window is not the same as constructing an observer:
            // failed window creation must dispose the partially open bench.
            model?.Dispose();
            _manualBenchWindow = null;
            StatusMessage = "手动台架未能启动：" + error.Message;
        }
        return Task.CompletedTask;
    }

    /// <summary>Open the verified FlashLab WPF workbench in-process, without
    /// starting another EXE or duplicating the CanTool/UDS implementation.
    /// The host session is fully released before FlashLab may open WinUSB.
    /// After closing, the main IDE stays disconnected until explicit reconnection.</summary>
    private NativeFlashProfileWindow? _nativeFlashProfileWindow;

    /// <summary>
    /// Direct engineering entry to the project's native flash configuration.
    /// It edits a draft and never opens WinUSB or authorizes programming.
    /// The standalone FlashLab remains a separate physical diagnostic tool.
    /// </summary>
    /// <summary>
    /// ECU CAN rate is defined once by this ECU project's FLASH parameters.
    /// No bench-side selection or separate TEST configuration may override it.
    /// Applied only on the idle real USB station and verified by readback.
    /// </summary>
    private async Task SynchronizeProjectEcuCanAsync()
    {
        var project = _workspace.Current;
        if (project is null) return;
        try
        {
            var flash = await NativeFlashProfileStore.LoadAsync(project.RootDirectory);
            if (flash is null || !string.Equals(_workspace.Current?.ManifestPath,
                    project.ManifestPath, StringComparison.OrdinalIgnoreCase))
                return;
            if (_realTest.IsRunning || _hardwareBusy ||
                _hardware.IsTestRunApproved || _hardware.IsManualCanBatchApproved ||
                _hardware.IsManualKeyActionApproved || _hardware.IsFlashSecuritySensitive)
                return;
            var desired = flash.Profile.EcuCanKbps;
            _hardware.SelectRequestedEcuCanBitrate(desired);
            if (_hardware.IsConnected)
            {
                var actual = await _hardware.ApplyRequestedEcuCanBitrateAsync();
                if (actual != desired)
                    throw new IOException("主控 ECU CAN 波特率与当前烧录参数不一致。");
            }
            RaisePropertyChanged(nameof(RequestedEcuCanBitrateKbps));
            RaisePropertyChanged(nameof(EcuCanRateStatus));
        }
        catch (Exception error) when (error is IOException or InvalidDataException or
            FormatException or InvalidOperationException or NotSupportedException or
            ArgumentOutOfRangeException or UnauthorizedAccessException)
        {
            StatusMessage = "ECU CAN 未能使用工程烧录参数：" + error.Message;
            System.Diagnostics.Trace.TraceWarning("Project ECU CAN sync failed: " + error);
        }
    }

    private void OpenNativeFlashProfile()
    {
        if (_workspace.Current is not { } project)
        {
            MessageBox.Show("请先打开 ECU 工程，再将经过确认的烧录工艺保存到工程。",
                "烧录配置", MessageBoxButton.OK, MessageBoxImage.Information);
            return;
        }
        if (_realTest.IsRunning || _hardwareBusy)
        {
            MessageBox.Show("当前正在执行测试或切换硬件会话。请停止后再编辑烧录配置。",
                "烧录配置暂不可编辑", MessageBoxButton.OK, MessageBoxImage.Information);
            return;
        }
        if (_nativeFlashProfileWindow is { IsVisible: true } existing)
        {
            existing.Activate();
            return;
        }
        var window = new NativeFlashProfileWindow(project.RootDirectory)
        {
            Owner = global::System.Windows.Application.Current.MainWindow,
            WindowStartupLocation = WindowStartupLocation.CenterOwner
        };
        _nativeFlashProfileWindow = window;
        window.Closed += async (_, _) =>
        {
            if (ReferenceEquals(_nativeFlashProfileWindow, window))
                _nativeFlashProfileWindow = null;
            await SynchronizeProjectEcuCanAsync();
            await RefreshEngineeringSetupAsync();
            await RefreshEngineeringResourcesAsync();
        };
        window.Show();
    }

    private async Task OpenFlashWorkbenchAsync()
    {
        if (_openingFlashLab || _hardwareBusy) return;
        if (_hardware.IsTestRunApproved || _hardware.IsManualCanBatchApproved ||
            _hardware.IsManualKeyActionApproved)
        {
            MessageBox.Show("自动测试、手动 CAN 或 KEY 操作仍持有工位授权。请先停止相应操作。",
                "烧录工具不可接管 USB", MessageBoxButton.OK, MessageBoxImage.Warning);
            return;
        }
        if (_manualBenchWindow is { IsVisible: true })
        {
            MessageBox.Show("请先关闭手动台架窗口，再打开烧录专业工具。防止后台周期发送与烧录争用同一 CAN 总线。",
                "先关闭手动台架", MessageBoxButton.OK, MessageBoxImage.Information);
            return;
        }
        if (!await TakeUsbForToolAsync("FLASH")) return;
        _openingFlashLab = true;
        _hardwareBusy = true;
        OpenFlashWorkbenchCommand.RaiseCanExecuteChanged();
        ConnectHardwareCommand.RaiseCanExecuteChanged();
        RaisePropertyChanged(nameof(ConnectionButtonText));
        try
        {
            if (_hardware.HasSession) await _hardware.DisconnectAsync();
            HardwareStatus = "USB 已释放给烧录专业工具";
            StatusMessage = "烧录工具使用独立的受控会话；原主界面已断开主控板。";
            // Modal owner prevents concurrent main-window reconnect while the
            // FlashLab specialist owns the exclusive native WinUSB handle.
            var window = new FlashLabWindow
            {
                NativeProjectRoot = _workspace.Current?.RootDirectory,
                NativeProjectModelCode = _workspace.Current?.Definition.EcuModelCode,
                Owner = global::System.Windows.Application.Current.MainWindow,
                WindowStartupLocation = WindowStartupLocation.CenterOwner
            };
            window.ShowDialog();
            HardwareStatus = "烧录工具已关闭，主工位将自动重新连接";
            StatusMessage = HardwareStatus;
        }
        catch (Exception error)
        {
            HardwareStatus = "烧录工具启动或 USB 移交失败：" + error.Message;
            StatusMessage = HardwareStatus;
            MessageBox.Show(error.Message, "烧录专业工具", MessageBoxButton.OK,
                MessageBoxImage.Error);
        }
        finally
        {
            _hardwareBusy = false;
            _openingFlashLab = false;
            await ReturnUsbFromToolAsync("FLASH");
            OpenFlashWorkbenchCommand.RaiseCanExecuteChanged();
            ConnectHardwareCommand.RaiseCanExecuteChanged();
            RaisePropertyChanged(nameof(ConnectionButtonText));
        }
    }

    private async Task OpenConfigurationKindAsync(string kind)
    {
        var asset = _workspace.Current?.Definition.Assets.FirstOrDefault(x => x.Kind == kind);
        if (asset is null) { await CreateConfigurationAsync(kind); return; }
        SelectAsset(asset.Id);
        await OpenSelectedConfigurationAsync();
    }

    // No EnsureOverview: the empty workspace chooses its action from real assets.

    private bool HasLinkedTestCases => ResourceNodes.Any(n => n.Role == "Project" &&
        n.Children.Any(c => c.Role == "Case" && c.Asset is not null));
    private string StartMode => WorkspaceStartPolicy.Choose(
        HasProject, TestProjectCount, HasLinkedTestCases);
    public string StartTitle => StartMode switch
    {
        "none" => "打开测试工程",
        "project" => "创建第一个测试项目",
        "case" => "向测试项目添加测试用例",
        _ => "继续编辑测试用例"
    };
    public string StartDescription => StartMode switch
    {
        "none" => "打开已有 ECU 测试工程，或创建新工程。",
        "project" => "当前工程还没有测试项目。先建立项目，再组织具体测试用例。",
        "case" => "项目已经建立。进入项目后可新建空白用例或加入已有用例。",
        _ => "测试编辑器已就绪。"
    };
    public string StartPrimaryLabel => StartMode switch
    {
        "none" => "打开工程",
        "project" => "TEST 不可用",
        "case" => "进入项目 · 新建或加入用例",
        _ => "打开测试用例"
    };
    public string StartSecondaryLabel => StartMode switch
    {
        "none" => "新建工程",
        "project" when TestProgramCount > 0 => "打开独立用例",
        "ready" => "工程首页",
        _ => "查看工程信息"
    };
    public bool ShowStartSecondary => StartMode is "none" or "ready" ||
        StartMode == "project" && TestProgramCount > 0;
    public DelegateCommand StartPrimaryCommand { get; }
    public DelegateCommand StartSecondaryCommand { get; }

    private void RaiseStartStateChanged()
    {
        RaisePropertyChanged(nameof(StartTitle));
        RaisePropertyChanged(nameof(StartDescription));
        RaisePropertyChanged(nameof(StartPrimaryLabel));
        RaisePropertyChanged(nameof(StartSecondaryLabel));
        RaisePropertyChanged(nameof(ShowStartSecondary));
    }
    private async Task StartPrimaryAsync()
    {
        if (IsBusy) return;
        switch (StartMode)
        {
            case "none": await OpenProjectAsync(); break;
            case "project": await CreateTestProjectAsync(); break;
            case "case": await OpenFirstAssetAsync(ProjectWorkspaceService.TestProjectKind,
                CreateTestProjectAsync); break;
            default: await OpenFirstLinkedCaseAsync(); break;
        }
    }

    private async Task OpenFirstLinkedCaseAsync()
    {
        var linked = ResourceNodes.Where(x => x.Role == "Project")
            .SelectMany(x => x.Children)
            .FirstOrDefault(x => x.Role == "Case" && x.Asset is not null);
        if (linked is null)
        {
            await OpenFirstAssetAsync(ProjectWorkspaceService.TestProjectKind,
                CreateTestProjectAsync);
            return;
        }
        SelectResource(linked);
        await OpenSelectedResourceAsync();
    }
    private async Task StartSecondaryAsync()
    {
        if (IsBusy) return;
        switch (StartMode)
        {
            case "none": await OpenNewProjectAsync(); break;
            case "project" when TestProgramCount > 0:
                await OpenFirstAssetAsync(ProjectWorkspaceService.TestProgramKind,
                    CreateTestProgramAsync); break;
            case "ready": ShowProjectConfiguration(); break;
            default: ShowOverview(); break;
        }
    }
    private UdsWorkbenchWindow? _udsWorkbenchWindow;
    private void OpenUdsWorkbench()
    {
        if (_udsWorkbenchWindow is { IsVisible: true } existing)
        {
            existing.Activate();
            return;
        }
        if (_closeGuardActive ||
            global::System.Windows.Application.Current?.Dispatcher.HasShutdownStarted == true)
            return;
        var window = new UdsWorkbenchWindow(_hardware)
        {
            Owner = global::System.Windows.Application.Current?.MainWindow
        };
        _udsWorkbenchWindow = window;
        window.Closed += (_, _) =>
        {
            if (ReferenceEquals(_udsWorkbenchWindow, window))
                _udsWorkbenchWindow = null;
        };
        window.Show();
        StatusMessage = "UDS 诊断工具已打开。";
    }

    private ProductionInspectionHistoryWindow? _recordHistoryWindow;
    private void OpenRecordHistory()
    {
        if (_recordHistoryWindow is { IsVisible: true })
        {
            _recordHistoryWindow.Activate();
            return;
        }
        // One parent Inspection per physical attempt is the default operator
        // history. The specialist TEST SQLite explorer remains a child-evidence
        // drill-down instead of the only entry to production records.
        var window = new ProductionInspectionHistoryWindow
        {
            Owner = global::System.Windows.Application.Current.MainWindow
        };
        _recordHistoryWindow = window;
        window.Closed += (_, _) =>
        {
            if (ReferenceEquals(_recordHistoryWindow, window))
                _recordHistoryWindow = null;
        };
        window.Show();
    }

    private async Task OpenDbcToolAsync()
    {
        var databases = _workspace.Current?.Definition.Assets
            .Where(a => a.Kind == ProjectWorkspaceService.DbcKind).ToArray();
        if (databases is not { Length: > 0 })
        {
            // Entry into the DBC tool does not request a file or create an
            // asset. The engineer makes that choice inside the tool window.
            ShowDbcHomeWindow();
            return;
        }
        await ShowDbcWindowAsync(databases[0].Id, databases[0].Name);
    }

    private void ShowDbcHomeWindow()
    {
        if (_dbcHomeWindow is { IsVisible: true } existing)
        {
            existing.Activate();
            return;
        }
        var hasProject = _workspace.Current is not null;
        var window = new DbcToolHomeWindow(
            () => NewIndependentDbcAsync(),
            () => OpenIndependentDbcAsync(),
            hasProject ? () => CreateDbcForProjectAsync() : null);
        if (global::System.Windows.Application.Current?.MainWindow is { IsLoaded: true } owner)
            window.Owner = owner;
        else window.WindowStartupLocation = WindowStartupLocation.CenterScreen;
        _dbcHomeWindow = window;
        window.Closed += (_, _) =>
        {
            if (ReferenceEquals(_dbcHomeWindow, window))
                _dbcHomeWindow = null;
        };
        window.Show();
    }

    private void CloseDbcHomeIfOpen()
    {
        if (_dbcHomeWindow is { IsVisible: true } home)
            home.Close();
    }

    /// <summary>Uses existing formal editor save contracts. Never skips Inspector validation,
    /// never writes when editor/Test is busy, never discards an invalid draft.</summary>
    public async Task AutoSaveOpenEditorsAsync()
    {
        if (_autosaveActive || _savingActive || _closeGuardActive || IsBusy ||
            _workspace.Current is null || _hardware.IsTestRunApproved) return;
        if (!await _editorSaveGate.WaitAsync(0)) return;
        _autosaveActive = true;
        try
        {
            foreach (var tab in OpenEditors.ToArray())
            {
                if (!OpenEditors.Contains(tab)) continue;
                if (tab.View is TestEditorView { IsPropertyEditorOpen: true } ||
                    tab.View is PublicFlowEditorView { IsPropertyEditorOpen: true }) continue;
                // An inspector, active cell, or incomplete signal value is
                // still the operator's draft. Do not force DBC validation on
                // every idle tick or starve other open editors when it fails.
                if (tab.View is DbcWorkbenchView dbc &&
                    dbc.DataContext is DbcWorkbenchViewModel dbcVm &&
                    (dbcVm.HasOpenEditor || dbcVm.HasActiveGridEdit ||
                     dbcVm.HasPendingSignalDraft)) continue;
                var draft = tab.CloseDraft;
                if (draft.IsBusy() || !draft.IsDirty()) continue;
                var success = await draft.SaveAsync();
                if (!success || draft.IsDirty())
                {
                    StatusMessage = "自动保存未完成：" + draft.Title + "；草稿保持原样。";
                    break;
                }
                StatusMessage = "已自动保存：" + draft.Title;
            }
        }
        catch (Exception error) when (error is not OutOfMemoryException)
        {
            StatusMessage = "自动保存失败，草稿仍保留：" + error.Message;
            System.Diagnostics.Trace.TraceWarning("AutoSave failed: " + error);
        }
        finally { _autosaveActive = false; _editorSaveGate.Release(); }
    }

    private async Task SaveActiveAsync()
    {
        if (_savingActive || _closeGuardActive) return;
        _savingActive = true;
        var gateEntered = false;
        try
        {
            // One revision-checked file writer for explicit save, idle autosave
            // and close. No concurrent SaveAsync may overwrite another snapshot.
            await _editorSaveGate.WaitAsync();
            gateEntered = true;
            bool saved = ActiveEditorTab?.View switch
            {
                TestEditorView editor => await editor.SaveForCloseAsync(),
                PublicFlowEditorView flow => await flow.SaveForCloseAsync(),
                TestProjectWorkbenchView project when project.DataContext is TestProjectWorkbenchViewModel projectModel
                    => await projectModel.SaveForCloseAsync(),
                DbcWorkbenchView dbc when dbc.DataContext is DbcWorkbenchViewModel dbcModel
                    => dbc.TryFinishEditing() && await dbcModel.SaveForCloseAsync(),
                ConfigurationWorkbenchView config when config.DataContext is ConfigurationWorkbenchViewModel configModel
                    => await configModel.SaveForCloseAsync(),
                ProjectConfigurationOverviewView overview => await overview.SaveForCloseAsync(),
                _ => false
            };
            StatusMessage = saved ? "当前文档的正式保存检查已通过。"
                : "保存未完成：请检查当前步骤属性、配置字段或编辑器错误提示。草稿已保留。";
        }
        catch (Exception error) when (error is not OutOfMemoryException)
        {
            StatusMessage = "保存异常，草稿已保留：" + error.Message;
            _fileDialogs.ShowError(StatusMessage);
        }
        finally
        {
            if (gateEntered) _editorSaveGate.Release();
            _savingActive = false;
        }
    }
    private void UndoActive()
    {
        if (ActiveEditorTab?.Editor is TestEditorViewModel editor &&
            editor.UndoCommand.CanExecute()) editor.UndoCommand.Execute();
        else StatusMessage = "此编辑页当前没有可撤销的步骤操作。";
    }
    private void RedoActive()
    {
        if (ActiveEditorTab?.Editor is TestEditorViewModel editor &&
            editor.RedoCommand.CanExecute()) editor.RedoCommand.Execute();
        else StatusMessage = "此编辑页当前没有可重做的步骤操作。";
    }
    private async void CheckActive()
    {
        switch (ActiveEditorTab?.Editor)
        {
            case TestProjectWorkbenchViewModel project:
                await project.CheckDefinitionAsync(); break;
            case TestEditorViewModel editor:
                editor.PreflightCommand.Execute(); break;
            default: StatusMessage = "请先打开测试项目或用例，再检查真实工程资源与 TEST 结构。"; break;
        }
    }
    public string CanId
    {
        get => _canId;
        set => SetProperty(ref _canId, value);
    }
    public string CanData
    {
        get => _canData;
        set => SetProperty(ref _canData, value);
    }
    public bool CanExtended
    {
        get => _canExtended;
        set => SetProperty(ref _canExtended, value);
    }
    public string CanTxStatus
    {
        get => _canTxStatus;
        private set => SetProperty(ref _canTxStatus, value);
    }
    private CanFrame BuildCanFrame()
    {
        var text = CanId.Trim().Replace("0x", "", StringComparison.OrdinalIgnoreCase);
        if (!uint.TryParse(text, NumberStyles.AllowHexSpecifier, CultureInfo.InvariantCulture, out var id))
            throw new FormatException("CAN ID 必须是十六进制整数。");
        var bytes = Convert.FromHexString(string.Concat(CanData.Where(c => !char.IsWhiteSpace(c))));
        return CanFrame.Create(BusRole.DutCan, extended: CanExtended, id, bytes);
    }
    private async Task TransmitCanAsync()
    {
        if (_hardwareBusy) return;
        try
        {
            var frame = BuildCanFrame();
            // The click authorizes exactly the frame's physical payload.
            // The existing USB transport fence still verifies that payload.
            var authorization = "AUTHORIZE CAN TX " +
                Convert.ToHexString(CanFrameCodec.ToUsbPayload(frame,
                    StationCanWiring.Current));
            _hardwareBusy = true;
            ConnectHardwareCommand.RaiseCanExecuteChanged();
            TransmitCanCommand.RaiseCanExecuteChanged();
            await _hardware.SendCanOnceAsync(frame, authorization);
            CanTxStatus = "设备已 ACK；请核对 CAN 接收和 DUT 响应。";
        }
        catch (Exception error)
        {
            CanTxStatus = "发送失败或状态未知：" + error.Message;
        }
        finally
        {
            _hardwareBusy = false;
            ConnectHardwareCommand.RaiseCanExecuteChanged();
            TransmitCanCommand.RaiseCanExecuteChanged();
        }
    }

    private async Task ToggleHardwareAsync()
    {
        if (_hardwareBusy) return;
        _hardwareBusy = true;
        RaisePropertyChanged(nameof(ConnectionButtonText));
        ConnectHardwareCommand.RaiseCanExecuteChanged();
        try
        {
            if (_hardware.HasSession) await _hardware.DisconnectAsync();
            else await _hardware.ConnectAsync();
            HardwareStatus = _hardware.IsConnected ? "USB 主控已连接（只读检测通过）" : "USB 已断开";
        }
        catch (Exception error)
        {
            HardwareStatus = "USB 操作失败：" + error.Message;
            StatusMessage = HardwareStatus;
        }
        finally
        {
            _hardwareBusy = false;
            RaisePropertyChanged(nameof(ConnectionButtonText));
            ConnectHardwareCommand.RaiseCanExecuteChanged();
            ApplyEcuCanBitrateCommand.RaiseCanExecuteChanged();
            TransmitCanCommand.RaiseCanExecuteChanged();
        }
    }
    /// <summary>Owned tool windows are closed as part of the IDE exit, not
    /// one-by-one by the operator. The bench must finish physical writes
    /// before the shared hardware service is disposed.</summary>
    public async Task<bool> PrepareToolWindowsForCloseAsync(bool exitingApplication = false)
    {
        // The engineering run monitor is an observer only. Stop/revoke the
        // physical run before reaching this point; disposal cannot rely on a
        // separately open monitor window.
        if (_automaticTestHome?.IsOperatorRunning == true) return false;
        CloseEngineeringVerificationMonitor();
        if (!await PrepareDbcWindowsForCloseAsync(exitingApplication)) return false;
        if (exitingApplication && _udsWorkbenchWindow is { IsVisible: true } uds &&
            !await uds.PrepareForParentShutdownAsync()) return false;
        // Save and close the owned native FLASH editor explicitly before WPF
        // closes the parent or switches the active ECU project. A child's async
        // Closing event must not outlive the project and its source files.
        if (_nativeFlashProfileWindow is { IsVisible: true } flashEditor &&
            !await flashEditor.PrepareForParentShutdownAsync())
            return false;
        if (_manualBenchWindow is { IsVisible: true } bench &&
            !await bench.PrepareForParentShutdownAsync())
            return false;
        if (_waveWorkbenchWindow is { IsVisible: true } wave &&
            !await wave.PrepareForParentShutdownAsync())
            return false;
        CloseSerialScannerWindow();
        return true;
    }

    public async Task ShutdownAsync()
    {
        _setupRefreshDebounce.Stop();
        StopAutomaticUsbConnection();
        StopCanMonitorUi();
        _canMonitorSignals.Dispose();
        await _automaticTestHome.StopOperatorForShutdownAsync();
        _hardware.EcuCanBitrateSelectionChanged -= OnSelectedEcuCanRateChanged;
        _automaticTestHome.Dispose();
        await _scannerWorkbench.DisposeAsync();
        try { await _hardware.DisposeAsync(); }
        catch (Exception error)
        {
            StatusMessage = "程序关闭期间主控断开失败，设备状态 UNKNOWN：" + error.Message;
            throw new IOException(StatusMessage, error);
        }
    }

    private async Task OpenCanMonitorAsync()
    {
        if (IsAlreadyOpen("can|monitor")) return;
        await RefreshCanMonitorDecodingAsync();
        ActivateEditor("can|monitor", new CanMonitorView(this), "CAN 监视", () => true);
    }

    private async Task RefreshCanMonitorDecodingAsync()
    {
        await _canDecodeBindGate.WaitAsync();
        try
        {
            var project = _workspace.Current;
            var signature = EngineeringCanDecodeCatalog.Fingerprint(project);
            if (signature == _canMonitorBoundDbcFingerprint) return;
            // The old DBC is no longer authoritative. Clear its labels and
            // values before the asynchronous read, including on read failure.
            // Raw CAN reception remains independent and visible.
            _canMonitorBoundDbcFingerprint = null;
            DecodedCanRecords.Clear();
            ClearCanDbcPresentation();
            if (project is null)
            {
                // Raw CAN remains independent; only project-bound DBC labels
                // are invalid without an engineering project.
                _canMonitorBoundDbcFingerprint = signature;
                return;
            }

            // A CAN specialist reads its own DBC, never the TEST step catalog.
            var catalog = await EngineeringCanDecodeCatalog.LoadCatalogAsync(_workspace);
            if (signature != EngineeringCanDecodeCatalog.Fingerprint(_workspace.Current))
                return; // A newer workspace event is queued behind the gate.
            await _canMonitorSignals.BindAsync(catalog.Mappings);
            if (signature != EngineeringCanDecodeCatalog.Fingerprint(_workspace.Current))
                return;
            _canMonitorBoundDbcFingerprint = signature;
            DecodedCanRecords.Clear();
            ApplyCanDbcPresentation(catalog);
        }
        catch (Exception error) when (error is not OutOfMemoryException)
        {
            StatusMessage = "CAN 监视 DBC 解码更新失败：" + error.Message;
        }
        finally { _canDecodeBindGate.Release(); }
    }

    /// <summary>Only navigation state; TEST editing and persistence stay in their sessions.</summary>
    public EditorTabModel? ActiveEditorTab
    {
        get => _documents.Active;
        set
        {
            if (ReferenceEquals(_documents.Active, value)) return;
            if (!_documents.TryActivate(value, CanLeaveActiveDocument))
            {
                StatusMessage = "当前步骤属性尚未通过检查；保留原文档与修改，请先修正字段或取消编辑。";
                RaisePropertyChanged(nameof(ActiveEditorTab));
                return;
            }
            RaiseActiveEditorChanged();
        }
    }

    private static bool CanLeaveActiveDocument(EditorTabModel? from) =>
        from?.View switch
        {
            TestEditorView test => test.TryDismissPropertyEditor() && test.TryLeaveInspector(),
            PublicFlowEditorView flow => flow.TryDismissPropertyEditor(),
            _ => true
        };

    private void RaiseActiveEditorChanged()
    {
        if (ActiveEditorTab is { } active && _workspace.Current is { } current)
        {
            try { _recentEditors.Remember(current.ManifestPath, active.Key); }
            catch (Exception error) when (error is IOException or UnauthorizedAccessException or
                                           ArgumentException or JsonException)
            {
                // Navigation must remain functional if local UI preferences cannot be written.
                System.Diagnostics.Trace.TraceWarning("Recent editor not persisted: " + error.Message);
            }
        }
        RaisePropertyChanged(nameof(ActiveEditorTab));
        if (ActiveEditorTab?.Editor is TestProjectWorkbenchViewModel projectEditor)
            projectEditor.RefreshReferences();
        else if (ActiveEditorTab?.Editor is TestEditorViewModel testEditor)
            _ = testEditor.SynchronizeSavedRevisionAsync();
        else if (ActiveEditorTab?.View is PublicFlowEditorView flowEditor)
            _ = flowEditor.SynchronizeSavedRevisionAsync();
        RaisePropertyChanged(nameof(ActiveEditorView));
        RaisePropertyChanged(nameof(ActiveEditorTitle));
        RaisePropertyChanged(nameof(IsOverviewActive));
        RaisePropertyChanged(nameof(IsEngineeringOverviewSelected));
        RaisePropertyChanged(nameof(IsEngineeringTestSelected));
        RaisePropertyChanged(nameof(IsEngineeringResourcesSelected));
        RaisePropertyChanged(nameof(IsProjectActive));
        RaisePropertyChanged(nameof(IsCaseActive));
        RaisePropertyChanged(nameof(IsConfigurationActive));
        RaisePropertyChanged(nameof(IsEngineeringHomeSpace));
        RaisePropertyChanged(nameof(WindowTitle));
        RaiseStartStateChanged();
    }
    public UserControl? ActiveEditorView => ActiveEditorTab?.View;
    // The engineering navigation is a stable task selector, separate from
    // transient TEST/resource document tabs. All three buttons derive their
    // selection from the SAME current document identity.
    public bool IsOverviewActive => ActiveEditorTab?.Key == "project-overview";
    public bool IsEngineeringOverviewSelected => IsOverviewActive;
    public bool IsEngineeringTestSelected => ActiveEditorTab?.Key is { } key &&
        (key.StartsWith("project|", StringComparison.Ordinal) ||
         key.StartsWith("test|", StringComparison.Ordinal));
    public bool IsEngineeringResourcesSelected => ActiveEditorTab?.Key is { } resourceKey &&
        (resourceKey == "engineering-resources" || resourceKey == "config-overview" ||
         resourceKey.StartsWith("flow|", StringComparison.Ordinal) ||
         resourceKey.StartsWith("config|", StringComparison.Ordinal) ||
         resourceKey.StartsWith("dbc|", StringComparison.Ordinal));
    public bool IsProjectActive => ActiveEditorTab?.Key.StartsWith("project|", StringComparison.Ordinal) == true;
    public bool IsCaseActive => ActiveEditorTab?.Key.StartsWith("test|", StringComparison.Ordinal) == true;
    public bool IsConfigurationActive => ActiveEditorTab?.Key == "config-overview" ||
        ActiveEditorTab?.Key.StartsWith("config|", StringComparison.Ordinal) == true;

    public bool HasActiveEditor => OpenEditors.Count > 0;
    public bool NoOpenEditors => OpenEditors.Count == 0;
    public string ActiveEditorTitle => ActiveEditorTab?.Title ?? "";
    /// <summary>
    /// One Save/Discard/Cancel gate for app exit, document close and project switch.
    /// A pending TEST inspector is counted as a draft even when its StepNode has not
    /// yet been applied to the formal TEST document.
    /// </summary>
    public async Task<bool> PrepareEditorsForCloseAsync(IEnumerable<EditorTabModel>? subset = null)
    {
        if (_closeGuardActive)
        {
            StatusMessage = "已有关闭确认或保存操作正在进行，请先完成当前操作。";
            return false;
        }
        _closeGuardActive = true;
        try
        {
            if (!await _editorSaveGate.WaitAsync(TimeSpan.FromSeconds(8)))
            {
                ReportCloseBlocked("其他文档自动保存尚未结束，已保护草稿，请稍后重试关闭。");
                return false;
            }
            try
            {
                var documents = (subset ?? OpenEditors).Select(x => x.CloseDraft).ToList();
            documents.Insert(0, new CloseDraftDocument("当前工程/设备操作",
                () => IsBusy || _savingActive || _hardwareBusy ||
                    _realTest.IsRunning || (_automaticTestHome?.IsOperatorRunning ?? false),
                () => false, () => Task.FromResult(true)));
                return await CloseDraftGuard.PrepareWithAutoSaveAsync(documents, ReportCloseBlocked);
            }
            finally { _editorSaveGate.Release(); }
        }
        finally { _closeGuardActive = false; }
    }

    private static CloseDraftDecision PromptDraftClose(IReadOnlyList<string> names)
    {
        var lines = string.Join("\n", names.Take(8).Select(x => "  • " + x));
        if (names.Count > 8) lines += "\n  …及另外 " + (names.Count - 8) + " 个文档";
        var answer = MessageBox.Show(global::System.Windows.Application.Current.MainWindow,
            "以下内容尚未保存（包括浮窗中尚未应用的步骤属性）：\n\n" + lines +
            "\n\n【是】应用并保存全部修改，再继续关闭" +
            "\n【否】放弃这些草稿，直接继续关闭" +
            "\n【取消】留在当前窗口继续编辑" +
            "\n\n保存失败或校验未通过时不会退出，也不会丢弃草稿。",
            "未保存修改 · 保存 / 放弃 / 取消",
            MessageBoxButton.YesNoCancel, MessageBoxImage.Warning, MessageBoxResult.Cancel);
        return answer switch
        {
            MessageBoxResult.Yes => CloseDraftDecision.Save,
            MessageBoxResult.No => CloseDraftDecision.Discard,
            _ => CloseDraftDecision.Cancel
        };
    }

    private void ReportCloseBlocked(string message)
    {
        StatusMessage = message;
        MessageBox.Show(global::System.Windows.Application.Current.MainWindow, message, "关闭已取消",
            MessageBoxButton.OK, MessageBoxImage.Warning);
    }

    public async Task<bool> CloseEditorAsync(EditorTabModel tab)
    {
        if (!OpenEditors.Contains(tab) || !await PrepareEditorsForCloseAsync([tab])) return false;
        return CloseEditor(tab, alreadyConfirmed: true);
    }

    public bool CloseEditor(EditorTabModel tab, bool alreadyConfirmed = false)
    {
        if (!OpenEditors.Contains(tab) || (!alreadyConfirmed && !tab.ConfirmClose())) return false;
        // The save/discard decision has already been made. Never run the leave
        // guard again while removing a closed tab.
        if (!_documents.RemoveApproved(tab)) return false;
        DisposeClosedEditor(tab);
        RaiseActiveEditorChanged();
        RaisePropertyChanged(nameof(HasActiveEditor));
        RaisePropertyChanged(nameof(NoOpenEditors));
        // Closing a document is intentional: do not immediately reopen the
        // same document or create an extra configuration window behind it.
        if (OpenEditors.Count == 0 && HasProject && IsEngineerWorkspace && !IsBusy)
            StatusMessage = "已关闭。单击左侧文件可重新打开。";
        return true;
    }
    private bool IsAlreadyOpen(string key)
    {
        var opened = OpenEditors.FirstOrDefault(tab => tab.Key == key);
        if (opened is null) return false;
        ActiveEditorTab = opened;
        return true;
    }
    private void ActivateEditor(string key, UserControl editor, string title, Func<bool> confirmClose)
    {
        if (IsAlreadyOpen(key))
        {
            DisposeClosedEditor(new EditorTabModel(key, title, editor, confirmClose));
            return;
        }
        var tab = new EditorTabModel(key, title, editor, confirmClose);
        if (!_documents.TryOpen(tab, CanLeaveActiveDocument))
        {
            DisposeClosedEditor(tab);
            StatusMessage = "未能切换：请先完成或取消当前步骤属性编辑。新编辑页未被打开。";
            RaisePropertyChanged(nameof(ActiveEditorTab));
            return;
        }
        _activeEditorProjectPath = _workspace.Current?.ManifestPath;
        RaiseActiveEditorChanged();
        RaisePropertyChanged(nameof(HasActiveEditor));
        RaisePropertyChanged(nameof(NoOpenEditors));
    }

    private static void DisposeClosedEditor(EditorTabModel tab)
    {
        // Only TEST editor sessions own these timers and selection subscriptions.
        // Unloading a view on tab switch is not closure; disposal is explicit.
        if (tab.Editor is TestProjectWorkbenchViewModel project) project.Dispose();
        else if (tab.Editor is TestEditorViewModel test) test.Dispose();
    }

    private void ClearEditor()
    {
        // CurrentChanged only calls this after an explicitly approved project
        // switch; all tabs and their drafts belong to the old project.
        var closed = OpenEditors.ToArray();
        _documents.ClearApproved();
        foreach (var tab in closed) DisposeClosedEditor(tab);
        _activeEditorProjectPath = null;
        RaiseActiveEditorChanged();
        RaisePropertyChanged(nameof(HasActiveEditor));
        RaisePropertyChanged(nameof(NoOpenEditors));
    }
    public bool HasProject => _workspace.Current is not null;
    public string CurrentProjectName => _workspace.Current?.Definition.Name ?? "未打开工程";
    public string EngineeringNameDraft
    {
        get => _engineeringNameDraft;
        set => SetProperty(ref _engineeringNameDraft, value);
    }
    public string EngineeringModelDraft
    {
        get => _engineeringModelDraft;
        set => SetProperty(ref _engineeringModelDraft, value);
    }
    public string EngineeringCustomerDraft
    {
        get => _engineeringCustomerDraft;
        set => SetProperty(ref _engineeringCustomerDraft, value);
    }
    public string EngineeringBarcodeStructureDraft
    {
        get => _engineeringBarcodeStructureDraft;
        set => SetProperty(ref _engineeringBarcodeStructureDraft, value);
    }
    private void SyncEngineeringProjectInfoDraft()
    {
        var current = _workspace.Current?.Definition;
        EngineeringNameDraft = current?.Name ?? "";
        EngineeringModelDraft = current?.EcuModelCode ?? "";
        EngineeringCustomerDraft = current?.CustomerCode ?? "";
        EngineeringBarcodeStructureDraft = current?.BarcodeExpectation?.ToTemplate() ??
            ProjectBarcodeExpectation.ExampleTemplate;
    }
    public string CurrentProjectPath => _workspace.Current?.ManifestPath ?? "";
    public int AssetCount => _workspace.Current?.Definition.Assets.Length ?? 0;
    public string SelectedConfigurationSummary =>
        "ECU 工程：" + (_workspace.Current?.Definition.Name ?? "未打开");
    public bool HasSelectedResource => _selectedResource is not null && HasProject;
    public bool SelectedResourceIsAsset => _selectedResource?.Asset is not null;
    public bool SelectedResourceIsDbc => string.Equals(_selectedResource?.Asset?.Kind,
        ProjectWorkspaceService.DbcKind, StringComparison.OrdinalIgnoreCase);
    public bool SelectedResourceIsTestProgram => string.Equals(_selectedResource?.Asset?.Kind,
        ProjectWorkspaceService.TestProgramKind, StringComparison.OrdinalIgnoreCase);
    public bool SelectedResourceIsTestProject => string.Equals(_selectedResource?.Asset?.Kind,
        ProjectWorkspaceService.TestProjectKind, StringComparison.OrdinalIgnoreCase);
    public bool SelectedResourceIsPublicFlow => string.Equals(_selectedResource?.Asset?.Kind,
        ProjectWorkspaceService.PublicFlowKind, StringComparison.OrdinalIgnoreCase);
    public bool SelectedResourceIsConfiguration => _selectedResource?.Asset is { } asset &&
        ProjectConfigurationCodec.IsConfiguration(asset.Kind);
    public string SelectedResourceTitle => _selectedResource?.Label ?? "";
    public string SelectedResourceDescription => _selectedResource?.Description ?? "";
    public string SelectedResourcePath => _selectedResource?.Asset?.RelativePath ?? "";
    public string SelectedResourceRevision => _selectedResource?.Asset?.Revision.ToString() ?? "";
    public string SelectedResourceKind => _selectedResource?.Asset?.Kind ?? "";

    public string StatusMessage
    {
        get => _statusMessage;
        private set => SetProperty(ref _statusMessage, value);
    }
    public bool IsBusy
    {
        get => _isBusy;
        private set
        {
            if (SetProperty(ref _isBusy, value)) RefreshCommands();
        }
    }

    public DelegateCommand NewProjectCommand { get; }
    public DelegateCommand OpenProjectCommand { get; }
    public DelegateCommand NewTestProgramCommand { get; }
    public DelegateCommand NewTestProjectCommand { get; }
    public DelegateCommand ImportDbcCommand { get; }
    public DelegateCommand ImportFirmwareCommand { get; }
    public DelegateCommand ImportWaveCommand { get; }
    public DelegateCommand CreateControllerConfigCommand { get; }
    public DelegateCommand CreateWaveConfigCommand { get; }
    public DelegateCommand CreateFlashConfigCommand { get; }
    public DelegateCommand CreateScanConfigCommand { get; }
    public DelegateCommand OpenConfigurationCommand { get; }
    public DelegateCommand OpenDbcCommand { get; }
    public DelegateCommand OpenTestProgramCommand { get; }
    public DelegateCommand RenameProjectCommand { get; }
    public DelegateCommand SaveEngineeringProjectInfoCommand { get; }
    public DelegateCommand SaveEngineeringBarcodeCommand { get; }
    public DelegateCommand RenameCurrentDbcCommand { get; }
    public DelegateCommand RenameResourceCommand { get; }
    public DelegateCommand RemoveReferenceCommand { get; }

    public async Task RestoreLastProjectAsync()
    {
        if (HasProject || IsBusy) return;
        string? path;
        try { path = _recentProjects.GetLastProjectManifest(); }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or
                                          ArgumentException or JsonException)
        {
            StatusMessage = "无法读取上次工程记录：" + error.Message;
            return;
        }
        if (string.IsNullOrWhiteSpace(path)) return;
        if (!File.Exists(path))
        {
            StatusMessage = "上次工程文件不存在，请手动打开：" + path;
            return;
        }
        IsBusy = true;
        var openedSuccessfully = false;
        StatusMessage = "正在恢复上次工程：" + Path.GetFileName(path);
        await Task.Yield();
        try
        {
            await _workspace.OpenAsync(path);
            openedSuccessfully = true;
            StatusMessage = "已自动打开上次工程：" + path;
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or
                                          ArgumentException or ProjectDataException or
                                          InvalidDataException or JsonException)
        {
            StatusMessage = "上次工程打开失败，可手动选择：" + error.Message;
        }
        finally { IsBusy = false; }
        if (openedSuccessfully)
        {
            await SynchronizeProjectEcuCanAsync();
            await RestoreRecentEditorAsync();
            if (IsEngineerWorkspace && OpenEditors.Count == 0)
                ShowOverview();
        }
    }

    /// <summary>Restore only an existing, validated resource from the opened project.</summary>
    private async Task RestoreRecentEditorAsync()
    {
        if (IsBusy || ActiveEditorTab is not null || _workspace.Current is not { } project) return;
        string? lastKey;
        try { lastKey = _recentEditors.Read(project.ManifestPath); }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or
                                           ArgumentException or JsonException)
        {
            StatusMessage = "最近文档记录无法读取，仍可从工程树打开：" + error.Message;
            return;
        }
        if (lastKey is "config-overview" or "project-overview")
        {
            ShowOverview();
            return;
        }
        if (lastKey is null) return;
        // Restore a specific test case when available; otherwise show the
        // stable project home, not an obsolete setup or approval document.
        if (!lastKey.StartsWith("test|", StringComparison.Ordinal))
        {
            ShowOverview();
            return;
        }
        var separator = lastKey.LastIndexOf('|');
        if (separator < 0 || !Guid.TryParse(lastKey[(separator + 1)..], out var guid)) return;
        var asset = project.Definition.Assets.FirstOrDefault(a => a.Id.Value == guid);
        if (asset is null) return;
        var valid = lastKey.StartsWith("test|", StringComparison.Ordinal) &&
                    asset.Kind == ProjectWorkspaceService.TestProgramKind ||
                    lastKey.StartsWith("project|", StringComparison.Ordinal) &&
                    asset.Kind == ProjectWorkspaceService.TestProjectKind ||
                    lastKey.StartsWith("flow|", StringComparison.Ordinal) &&
                    asset.Kind == ProjectWorkspaceService.PublicFlowKind ||
                    lastKey.StartsWith("config|", StringComparison.Ordinal) &&
                    ProjectConfigurationCodec.IsConfiguration(asset.Kind);
        if (!valid || !ReferenceEquals(project, _workspace.Current)) return;
        // Project-case links are read asynchronously. A valid recent TEST asset
        // must restore even before the explorer has finished loading those links.
        // This is only a transient selection over the actual manifest AssetEntry.
        var node = AllNodes(ResourceNodes).FirstOrDefault(n => n.Asset?.Id == asset.Id) ??
            new ResourceTreeNode(asset.Name, "", asset.RelativePath, asset.Kind, asset,
                role: asset.Kind == ProjectWorkspaceService.TestProgramKind ? "Case" : "Asset");
        SelectResource(node);
        await OpenSelectedResourceAsync();
    }

    // Resource selection can change while an editor is loading from disk.
    // Queue the last selected asset instead of dropping the single-click navigation.
    private bool _openingSelectedResource;
    private bool _selectedResourceChangedDuringOpen;
    public async Task OpenSelectedResourceAsync()
    {
        if (_openingSelectedResource)
        {
            _selectedResourceChangedDuringOpen = true;
            return;
        }
        if (IsBusy) return;
        _openingSelectedResource = true;
        try
        {
            do
            {
                _selectedResourceChangedDuringOpen = false;
                var assetId = _selectedResource?.Asset?.Id;
                if (assetId is null) return;
                if (SelectedResourceIsTestProgram) await OpenSelectedTestProgramAsync();
                else if (SelectedResourceIsTestProject) await OpenSelectedTestProjectAsync();
                else if (SelectedResourceIsPublicFlow) await OpenSelectedPublicFlowAsync();
                else if (SelectedResourceIsDbc) await OpenSelectedDbcAsync();
                else if (_selectedResource?.Asset?.Kind == ProjectWorkspaceService.KeyActionsKind)
                    await OpenManualBenchAsync();
                else if (SelectedResourceIsConfiguration) await OpenSelectedConfigurationAsync();
                if (_selectedResource?.Asset?.Id != assetId)
                    _selectedResourceChangedDuringOpen = true;
            } while (_selectedResourceChangedDuringOpen);
        }
        finally { _openingSelectedResource = false; }
    }

    public void SelectResource(ResourceTreeNode? item)
    {
        if (ReferenceEquals(_selectedResource, item)) return;
        if (_selectedResource is not null) _selectedResource.IsSelected = false;
        _selectedResource = item;
        if (item?.Role == "Case" &&
            item.Asset?.Kind == ProjectWorkspaceService.TestProgramKind)
            _lastTestCaseAssetId = item.Asset.Id;
        if (item is not null) item.IsSelected = true;
        RaiseSelectedResourceChanges();
    }

    private void RaiseSelectedResourceChanges()
    {
        RaisePropertyChanged(nameof(HasSelectedResource));
        RaisePropertyChanged(nameof(SelectedResourceIsAsset));
        RaisePropertyChanged(nameof(SelectedResourceIsDbc));
        RaisePropertyChanged(nameof(SelectedResourceIsTestProgram));
        RaisePropertyChanged(nameof(SelectedResourceIsTestProject));
        RaisePropertyChanged(nameof(SelectedResourceIsPublicFlow));
        RaisePropertyChanged(nameof(SelectedResourceIsConfiguration));
        RaisePropertyChanged(nameof(SelectedResourceTitle));
        RaisePropertyChanged(nameof(SelectedResourceDescription));
        RaisePropertyChanged(nameof(SelectedResourcePath));
        RaisePropertyChanged(nameof(SelectedResourceRevision));
        RaisePropertyChanged(nameof(SelectedResourceKind));
        RefreshCommands();
    }

    private static IEnumerable<ResourceTreeNode> AllNodes(IEnumerable<ResourceTreeNode> nodes)
    {
        foreach (var node in nodes)
        {
            yield return node;
            foreach (var child in AllNodes(node.Children)) yield return child;
        }
    }

    private void RefreshProjectCounts(Guid projectId)
    {
        var node = AllNodes(ResourceNodes).FirstOrDefault(n =>
            n.Role == "Project" && n.Asset?.Id.Value == projectId);
        if (node is not null) UpdateProjectCount(node);
    }

    private void RefreshUnassignedCases()
    {
        var current = _workspace.Current;
        var group = ResourceNodes.FirstOrDefault(x => x.Role == "Folder" &&
            x.Label == "未加入项目的用例");
        if (current is null) return;
        // A not-yet-loaded or failed PROJECT cannot prove any TEST is unassigned.
        // Do not briefly present false 'unassigned cases' while references load.
        if (ResourceNodes.Any(x => x.Role == "Project" &&
            (x.CountLabel == "…" || x.CountLabel == "!")))
        {
            if (group is not null) ResourceNodes.Remove(group);
            return;
        }
        var assigned = ResourceNodes.Where(x => x.Role == "Project")
            .SelectMany(x => AllNodes(x.Children))
            .Where(x => x.Asset is not null).Select(x => x.Asset!.Id)
            .ToHashSet();
        var missing = current.Definition.Assets
            .Where(x => x.Kind == ProjectWorkspaceService.TestProgramKind &&
                !assigned.Contains(x.Id))
            .OrderBy(x => x.Name, StringComparer.CurrentCultureIgnoreCase).ToArray();
        if (missing.Length == 0)
        {
            if (group is not null) ResourceNodes.Remove(group);
            return;
        }
        if (group is null)
        {
            group = new ResourceTreeNode("未加入项目的用例", "", "实际未引用的 TEST",
                role: "Folder");
            var marker = ResourceNodes.FirstOrDefault(x =>
                x.Role == "Section" && x.Label == "工程资源");
            ResourceNodes.Insert(marker is null ? ResourceNodes.Count : ResourceNodes.IndexOf(marker),
                group);
        }
        group.Children.Clear();
        foreach (var entry in missing)
            group.Children.Add(new ResourceTreeNode(entry.Name, "", entry.RelativePath,
                entry.Kind, entry, role: "Case"));
        group.CountLabel = missing.Length.ToString();
    }

    private static void UpdateProjectCount(ResourceTreeNode node)
    {
        var rows = AllNodes(node.Children).Where(n => n.IsRunSelectable).ToArray();
        node.CountLabel = rows.Count(n => n.RunSelection?.IsSelected == true) +
            "/" + rows.Length;
    }

    private ResourceTreeNode CreateCaseLink(AssetEntry project, Guid itemId, AssetEntry? asset,
        string name, bool debugSelectedByDefault, int order)
    {
        var choice = _runSelections.Get(project.Id.Value, itemId, debugSelectedByDefault);
        return new ResourceTreeNode(name, "",
            "第 " + order + " 条正式 TEST 调用 · 本次勾选仅影响调试范围",
            ProjectWorkspaceService.TestProgramKind, asset, asset is null, "Case",
            order.ToString("D2"), choice);
    }

    private void PopulateTestProjectTree(ResourceTreeNode root, AssetEntry project,
        IReadOnlyList<TestProjectFolder> folders, IReadOnlyList<TestProjectEntry> entries)
    {
        root.Children.Clear();
        var position = 0;
        var visited = new HashSet<Guid>();
        void Visit(Guid? parent, ResourceTreeNode target)
        {
            var groups = folders.Where(f => f.ParentFolderId == parent)
                .Select((x, i) => (order: x.Position, kind: 0, index: i,
                    folder: (TestProjectFolder?)x, entry: (TestProjectEntry?)null));
            var cases = entries.Where(x => x.FolderId == parent)
                .Select((x, i) => (order: x.Position, kind: 1, index: i,
                    folder: (TestProjectFolder?)null, entry: (TestProjectEntry?)x));
            foreach (var item in groups.Concat(cases)
                .OrderBy(x => x.order).ThenBy(x => x.kind).ThenBy(x => x.index))
            {
                if (item.folder is { } group)
                {
                    if (!visited.Add(group.FolderId))
                        throw new InvalidDataException("TEST 分类目录存在重复或循环引用。");
                    var node = new ResourceTreeNode(group.Name, "",
                        "TEST 分类目录；不属于可执行步骤", role: "Folder");
                    target.Children.Add(node);
                    Visit(group.FolderId, node);
                }
                else if (item.entry is { } entry)
                {
                    var asset = _workspace.Current?.Definition.Assets.FirstOrDefault(x =>
                        x.Id.Value == entry.PackageAssetId &&
                        x.Kind == ProjectWorkspaceService.TestProgramKind);
                    target.Children.Add(CreateCaseLink(project, entry.ItemId, asset,
                        entry.DisplayName, true, ++position));
                }
            }
        }
        Visit(null, root);
        if (visited.Count != folders.Count ||
            AllNodes(root.Children).Count(n => n.Role == "Case") != entries.Count)
            throw new InvalidDataException("TEST 分类目录包含孤立目录或未显示的测试用例。");
    }

    private void BindProjectNavigation(AssetEntry projectAsset, TestProjectWorkbenchViewModel editor)
    {
        void UpdateTree()
        {
            var node = AllNodes(ResourceNodes).FirstOrDefault(x =>
                x.Role == "Project" && x.Asset?.Id == projectAsset.Id);
            if (node is null) return;
            PopulateTestProjectTree(node, projectAsset,
                editor.Folders.Select(x => x.ToFolder()).ToArray(),
                editor.Packages.Select(x => x.ToEntry()).ToArray());
            UpdateProjectCount(node);
            RefreshCaseNavigation();
            RefreshUnassignedCases();
            ApplyResourceSearchHighlight();
            RaiseStartStateChanged();
        }
        editor.CreateNewPackageRequested = async () => await CreateCaseInsideProjectAsync(editor);
        editor.OpenPackageRequested = packageId =>
        {
            if (_workspace.Current?.Definition.Assets.Any(x =>
                x.Id.Value == packageId && x.Kind == ProjectWorkspaceService.TestProgramKind) != true)
            {
                StatusMessage = "TEST 顺序引用的用例不在当前工程中，请检查工程资源。";
                return;
            }
            if (packageId == Guid.Empty)
            {
                StatusMessage = "TEST 顺序存在无效用例引用，请检查工程资源。";
                return;
            }
            SelectAsset(AssetId.Create(packageId));
            _ = OpenSelectedTestProgramAsync();
        };
        editor.PackageRowsChanged = UpdateTree;
        UpdateTree();
    }

    private bool IsCurrentProjectNavigationSnapshot(
        OpenProjectContext snapshot, AssetEntry orderedProject)
    {
        var current = _workspace.Current;
        return current is not null &&
            current.Definition.Id == snapshot.Definition.Id &&
            string.Equals(current.ManifestPath, snapshot.ManifestPath,
                StringComparison.OrdinalIgnoreCase) &&
            current.Definition.Assets.Any(a => a.Id == orderedProject.Id &&
                a.Revision == orderedProject.Revision &&
                string.Equals(a.Sha256, orderedProject.Sha256,
                    StringComparison.OrdinalIgnoreCase));
    }

    private async Task PopulateProjectCasesAsync(OpenProjectContext snapshot,
        AssetEntry project, ResourceTreeNode node)
    {
        try
        {
            var session = await _workspace.OpenTestProjectEditorAsync(project.Id);
            if (!IsCurrentProjectNavigationSnapshot(snapshot, project) ||
                !AllNodes(ResourceNodes).Contains(node)) return;
            PopulateTestProjectTree(node, project,
                session.Document.Folders, session.Document.Packages);
            UpdateProjectCount(node);
            RefreshCaseNavigation();
            RefreshUnassignedCases();
            ApplyResourceSearchHighlight();
            RaiseStartStateChanged();
        }
        catch (Exception error) when (error is IOException or InvalidDataException or
            UnauthorizedAccessException or ArgumentException or ProjectDataException)
        {
            if (!IsCurrentProjectNavigationSnapshot(snapshot, project)) return;
            node.Children.Clear();
            node.Children.Add(new ResourceTreeNode("TEST 顺序无法读取", "", error.Message,
                role: "Placeholder", isPlaceholder: true));
            node.CountLabel = "!";
            RefreshCaseNavigation();
            ApplyResourceSearchHighlight();
            RaiseStartStateChanged();
        }
    }

    private string _resourceSearchText = "";

    /// <summary>
    /// Keep the complete tree and its current editor selection. Search is
    /// only a non-destructive highlight: never auto-open, filter, rename or
    /// re-order a resource on keystrokes or Enter.
    /// </summary>
    public void HighlightResourceSearch(string? raw)
    {
        _resourceSearchText = (raw ?? "").Trim();
        ApplyResourceSearchHighlight();
    }

    private void ApplyResourceSearchHighlight()
    {
        var query = _resourceSearchText;
        foreach (var node in AllNodes(ResourceNodes))
            node.IsSearchMatch = query.Length > 0 &&
                (node.Label.Contains(query, StringComparison.CurrentCultureIgnoreCase) ||
                 node.Description.Contains(query, StringComparison.CurrentCultureIgnoreCase));
    }

    /// <summary>
    /// A case autosave is not an instruction to recreate the whole tree.
    /// Only changed project identity, catalog or ordered TEST structure
    /// requires a structural refresh. Preserve selection and expansion.
    /// </summary>
    private void ReconcileResourceTree()
    {
        var next = _workspace.Current;
        var delta = ProjectWorkspaceChangeClassifier.Compare(_resourceTreeSnapshot, next);
        if (delta.NeedsTreeRebuild)
        {
            RebuildResourceTree();
            return;
        }
        if (next is not null && delta.ChangedAssetIds.Count != 0)
        {
            var assets = next.Definition.Assets.ToDictionary(a => a.Id.Value);
            foreach (var node in AllNodes(ResourceNodes))
            {
                if (node.Asset is { } old &&
                    delta.ChangedAssetIds.Contains(old.Id.Value) &&
                    assets.TryGetValue(old.Id.Value, out var updated))
                    node.UpdateAssetSnapshot(updated);
            }
        }
        _resourceTreeSnapshot = next;
    }

    private void RebuildResourceTree()
    {
        _resourceTreeSnapshot = _workspace.Current;
        var selectedId = _selectedResource?.Asset?.Id;
        ResourceNodes.Clear();
        OrderedCaseNodes.Clear();
        PublicFlowNodes.Clear();
        _selectedResource = null;
        if (_workspace.Current is not { } current)
        {
            RefreshCaseNavigation();
            RaiseSelectedResourceChanges();
            return;
        }

        // HTML navigation has a visible project root, a project-first test section,
        // and a separate categorized asset section. Do not nest the latter under root.
        ResourceNodes.Add(new ResourceTreeNode(current.Definition.Name, "", current.ManifestPath,
            role: "Root"));
        ResourceNodes.Add(new ResourceTreeNode("检测流程", "",
            "工程中按顺序执行的测试用例",
            ProjectWorkspaceService.TestProjectKind, role: "Section"));
        var assets = current.Definition.Assets;
        var projects = assets.Where(x => x.Kind == ProjectWorkspaceService.TestProjectKind)
            .OrderBy(x => x.Name, StringComparer.CurrentCultureIgnoreCase).ToArray();
        foreach (var project in projects)
        {
            var node = new ResourceTreeNode(projects.Length == 1 ? "TEST 顺序" :
                "TEST 顺序 · " + project.Name, "", project.RelativePath,
                ProjectWorkspaceService.TestProjectKind, project, role: "Project", count: "…");
            ResourceNodes.Add(node);
            _ = PopulateProjectCasesAsync(current, project, node);
        }
        if (projects.Length == 0)
            ResourceNodes.Add(new ResourceTreeNode("暂无测试项目", "", "点击自动测试分区的＋添加",
                isPlaceholder: true, role: "Placeholder"));

        // Independently saved TEST assets remain visible without creating duplicate
        // business entities; case links refer to the exact same AssetId.
        var allCases = assets.Where(x => x.Kind == ProjectWorkspaceService.TestProgramKind)
            .OrderBy(x => x.Name, StringComparer.CurrentCultureIgnoreCase).ToArray();
        // The ordered project is an execution plan. The case library is the
        // editable definitions list: a case may be called by more than one
        // ordered flow without duplicating its underlying AssetId.
        // Keep this secondary tree section collapsed rather than repeating
        // every case inside the main flow on initial entry.
        var caseLibrary = new ResourceTreeNode("用例库", "",
            "已保存的 TEST 用例定义；检测顺序由上方检测流程决定",
            ProjectWorkspaceService.TestProgramKind, role: "Advanced",
            count: allCases.Length.ToString());
        foreach (var entry in allCases)
            caseLibrary.Children.Add(new ResourceTreeNode(entry.Name, "",
                entry.RelativePath, entry.Kind, entry, role: "Case"));
        ResourceNodes.Add(caseLibrary);
        // A public flow is a reusable step resource, never a production test case.
        ResourceNodes.Add(new ResourceTreeNode("公共流程", "", "同一工程可复用的连续步骤",
            ProjectWorkspaceService.PublicFlowKind, role: "Section"));
        foreach (var flow in assets.Where(a => a.Kind == ProjectWorkspaceService.PublicFlowKind)
            .OrderBy(a => a.Name, StringComparer.CurrentCultureIgnoreCase))
            ResourceNodes.Add(ToAssetNode(flow));
        ResourceNodes.Add(new ResourceTreeNode("工程资源", "", "固定工程的配置及资产",
            role: "Section"));

        var categories = new[]
        {
            (ProjectWorkspaceService.DbcKind, "DBC 数据库"),
            (ProjectWorkspaceService.WaveKind, "波形资源")
        };
        // Show meaningful resource categories rather than empty placeholder
        // folders. Station procedure is edited only in Detection Setup;
        // the KEY library belongs to the real manual bench tool.
        foreach (var (kind, label) in categories)
        {
            var entries = assets.Where(x => x.Kind.Equals(kind, StringComparison.OrdinalIgnoreCase))
                .OrderBy(x => x.Name, StringComparer.CurrentCultureIgnoreCase).ToArray();
            if (entries.Length == 0 && kind != ProjectWorkspaceService.DbcKind &&
                kind != ProjectWorkspaceService.WaveKind) continue;
            var group = new ResourceTreeNode(label, "", "实际工程资产", kind,
                role: "Folder", count: entries.Length == 0 ? "" : entries.Length.ToString());
            foreach (var entry in entries) group.Children.Add(ToAssetNode(entry));
            ResourceNodes.Add(group);
        }
        var keyCatalogs = assets.Where(a => a.Kind == ProjectWorkspaceService.KeyActionsKind)
            .OrderBy(a => a.Name, StringComparer.CurrentCultureIgnoreCase).ToArray();
        foreach (var entry in keyCatalogs)
            ResourceNodes.Add(new ResourceTreeNode("按键动作库", "", "在手动台架中编辑、保存和运行 KEY 动作",
                entry.Kind, entry, role: "Asset"));
        // Preserve legacy/unknown files in the manifest and on disk, without
        // offering misleading empty or generic categories in the workbench.
        // Unsupported assets are reported by the resource audit, not treated
        // as new engineering configuration obligations.

        if (selectedId is { } id)
            _selectedResource = AllNodes(ResourceNodes).FirstOrDefault(x => x.Asset?.Id == id);
        else if (_selectedResource is null)
            _selectedResource = ResourceNodes.FirstOrDefault(x => x.Role == "Root");
        if (_selectedResource is not null) _selectedResource.IsSelected = true;
        ApplyResourceSearchHighlight();
        RefreshCaseNavigation();
        RaiseSelectedResourceChanges();
    }

    private static ResourceTreeNode ToAssetNode(AssetEntry entry) => new(
        entry.Name, "", "工程文件：" + entry.RelativePath,
        entry.Kind, entry, role: "Asset");

    private async Task OpenNewProjectAsync()
    {
        if (IsBusy || !await PrepareEditorsForCloseAsync() ||
            !await PrepareToolWindowsForCloseAsync()) return;
        IsBusy = true;
        var created = false;
        try { created = _newDialog.ShowDialog(); }
        catch (Exception e) { StatusMessage = "新建工程窗口打开失败：" + e.Message; }
        finally { IsBusy = false; }
        if (created && _workspace.Current is not null)
        {
            await SynchronizeProjectEcuCanAsync();
            // One current-model constructor lives in ProjectWorkspaceService.
            // The shell opens the completed engineering object, never re-creates TEST.
            await OpenDefaultEngineeringDocumentAsync();
        }
    }

    private async Task OpenProjectAsync()
    {
        var path = _fileDialogs.PickProjectManifest();
        if (path is null || !await PrepareEditorsForCloseAsync() ||
            !await PrepareToolWindowsForCloseAsync()) return;
        var opened = false;
        var timer = System.Diagnostics.Stopwatch.StartNew();
        StatusMessage = "正在读取工程清单：" + Path.GetFileName(path);
        // Paint the status before starting potentially slow project I/O.
        await Task.Yield();
        await RunOperationAsync(async () =>
        {
            // Do not drop old editor tabs until the new manifest is verified.
            await _workspace.OpenAsync(path);
            opened = true;
            StatusMessage = "工程清单已载入，正在恢复编辑器…";
        });
        if (!opened) return;
        await SynchronizeProjectEcuCanAsync();
        // A recent DBC is not auto-opened as a modal window on startup.
        await RestoreRecentEditorAsync();
        if (OpenEditors.Count == 0) ShowOverview();
        timer.Stop();
        StatusMessage = "工程打开完成 · " + Path.GetFileName(path) +
            " · " + timer.ElapsedMilliseconds + " ms";
    }

    private async Task CreateCaseInsideProjectAsync(TestProjectWorkbenchViewModel projectEditor)
    {
        // Resolve/validate pending inspector edits *before* creating a disk
        // asset. If navigation is blocked, no detached case is created.
        if (!HasProject || projectEditor.IsBusy || !CanLeaveActiveDocument(ActiveEditorTab)) return;
        var name = _fileDialogs.AskResourceName("在测试项目中新建空白用例", "新建测试用例");
        if (name is null) return;
        await RunOperationAsync(async () =>
        {
            // Finish any pending project edits before changing its saved
            // invocation list. Case creation and order insertion must be a
            // single workspace mutation; never create an orphan TEST asset.
            if (!await projectEditor.SaveForCloseAsync()) return;
            var caseAsset = await _workspace.CreateAndAppendTestProgramAsync(
                projectEditor.ProjectAssetId, projectEditor.Revision, name);
            await projectEditor.SynchronizeSavedRevisionAsync();
            var opened = await _workspace.OpenTestEditorAsync(caseAsset.Id);
            var editor = new TestEditorViewModel(_workspace, _testDialogs, opened, _realTest, _testAuthoring);
            ActivateEditor("test|" + caseAsset.Id, new TestEditorView(editor, this),
                "测试用例 · " + caseAsset.Name, editor.ConfirmClose);
            SelectAsset(caseAsset.Id);
            StatusMessage = "已将空白用例加入当前项目并保存固定引用，可直接编写步骤。";
        });
    }

    /// <summary>
    /// The ordinary "new case" action always adds the new definition to the
    /// ECU project's single ordered TEST project. Standalone definitions are
    /// an internal resource concept, never an extra setup step for users.
    /// </summary>
    private async Task CreateTestProgramAsync()
    {
        if (!HasProject || IsBusy) return;
        var project = _workspace.Current!.Definition.Assets.FirstOrDefault(a =>
            a.Kind == ProjectWorkspaceService.TestProjectKind);
        if (project is null)
        {
            StatusMessage = "当前工程没有有效的 TEST 结构，不能新增测试用例。";
            return;
        }

        var key = "project|" + project.Id;
        var open = OpenEditors.FirstOrDefault(t => t.Key == key);
        if (open is not null)
        {
            if (open.Editor is TestProjectWorkbenchViewModel existing)
                await CreateCaseInsideProjectAsync(existing);
            return;
        }

        // Reuse the same project editor/transaction that is used by the
        // "new case" button inside the ordered project. Do not create a
        // detached TEST asset which production will silently omit.
        await RunOperationAsync(async () =>
        {
            var session = await _workspace.OpenTestProjectEditorAsync(project.Id);
            var editor = new TestProjectWorkbenchViewModel(_workspace, _testDialogs,
                session, _runSelections, _realTest, _hardware);
            BindProjectNavigation(project, editor);
            ActivateEditor(key, new TestProjectWorkbenchView(editor, ShowProjectConfiguration),
                "TEST 顺序", editor.ConfirmClose);
        });
        var createdTab = OpenEditors.FirstOrDefault(t => t.Key == key);
        if (createdTab?.Editor is TestProjectWorkbenchViewModel created)
            await CreateCaseInsideProjectAsync(created);
    }

    private async Task CreateTestProjectAsync()
    {
        if (!HasProject) return;
        if (TestProjectCount != 1)
        {
            StatusMessage = "当前工程缺少有效 TEST 顺序，不能进入测试编辑。";
            return;
        }
        // Open the model born together with this ECU project, never create
        // a second plan or silently repair a missing one.
        await OpenFirstAssetAsync(ProjectWorkspaceService.TestProjectKind,
            CreateTestProjectAsync);
    }

    private async Task ImportDbcAsync()
    {
        if (!HasProject) return;
        var currentDbcs = _workspace.Current!.Definition.Assets
            .Where(a => a.Kind == ProjectWorkspaceService.DbcKind).ToArray();
        if (currentDbcs.Length == 1)
        {
            if (_dbcToolWindows.TryGetValue(currentDbcs[0].Id.Value, out var active) &&
                active.Window.IsVisible)
            {
                StatusMessage = "请先完成保存并关闭当前 DBC 编辑窗口，再执行数据库替换。";
                return;
            }
            if (MessageBox.Show(
                    "即将替换当前工程 DBC，测试用例与波形中的信号引用可能需要重新核对。" +
                    "不会自动采用新的信号定义。确定继续吗？",
                    "替换当前工程 DBC", MessageBoxButton.YesNo,
                    MessageBoxImage.Warning) != MessageBoxResult.Yes)
                return;
        }
        var path = _fileDialogs.PickDbcFile(_workspace.Current?.RootDirectory);
        if (path is null) return;
        await RunOperationAsync(async () =>
        {
            var entry = await _workspace.ImportDbcAsync(path);
            await ShowDbcWindowAsync(entry.Id, entry.Name);
            StatusMessage = currentDbcs.Length == 0
                ? "工程 DBC 已建立：" + entry.Name
                : "DBC 已更新，请核对测试步骤和波形的信号引用。";
        });
    }

    private async Task ImportFirmwareAsync()
    {
        if (!HasProject) return;
        var path = _fileDialogs.PickFirmwareFile(_workspace.Current?.RootDirectory);
        if (path is null) return;
        await RunOperationAsync(async () =>
        {
            var entry = await _workspace.ImportFirmwareAsync(path);
            SelectAsset(entry.Id);
            StatusMessage = "固件校验并登记为工程资源：" + entry.Name + "（尚未配置烧录流程）";
        });
    }

    private async Task ImportWaveAsync()
    {
        if (!HasProject) return;
        var path = _fileDialogs.PickWaveEvidenceFile(_workspace.Current?.RootDirectory);
        if (path is null) return;
        await RunOperationAsync(async () =>
        {
            var entry = await _workspace.ImportWaveEvidenceAsync(path);
            SelectAsset(entry.Id);
            StatusMessage = "波形证据校验并登记：" + entry.Name + "（不自动标为参考波形）";
        });
    }

    /// <summary>Shared real create/import path for the resource tree inline add action.</summary>
    public Task CreateFromCategoryAsync(ResourceTreeNode? node)
    {
        if (node is null || !node.IsCreatableCategory || !HasProject || IsBusy)
            return Task.CompletedTask;
        return node.Category switch
        {
            ProjectWorkspaceService.TestProgramKind => CreateTestProgramAsync(),
            ProjectWorkspaceService.PublicFlowKind => CreatePublicFlowAsync(),
            ProjectWorkspaceService.TestProjectKind => CreateTestProjectAsync(),
            ProjectWorkspaceService.DbcKind => ImportDbcAsync(),
            ProjectWorkspaceService.FirmwareKind => ImportFirmwareAsync(),
            ProjectWorkspaceService.WaveKind => ImportWaveAsync(),
            ProjectWorkspaceService.WaveSettingsKind => CreateConfigurationAsync(ProjectWorkspaceService.WaveSettingsKind),
            ProjectWorkspaceService.FlashSettingsKind => Task.CompletedTask, // legacy read only
            _ => Task.CompletedTask
        };
    }

    private async Task CreateConfigurationAsync(string kind)
    {
        if (!HasProject) return;
        var display = kind switch
        {
            ProjectWorkspaceService.ControllerKind => "旧控制器资源",
            ProjectWorkspaceService.WaveSettingsKind => "波形判定配置",
            ProjectWorkspaceService.FlashSettingsKind => "烧录配置",
            _ => "工程配置"
        };
        var name = _fileDialogs.AskResourceName("新建" + display, "新建" + display);
        if (name is null) return;
        await RunOperationAsync(async () =>
        {
            var asset = await _workspace.CreateConfigurationAsync(kind, name);
            SelectAsset(asset.Id);
            var opened = await _workspace.OpenConfigurationAsync(asset.Id);
            var editor = new ConfigurationWorkbenchViewModel(_workspace, _fileDialogs, opened);
            ActivateEditor("config|" + asset.Id, new ConfigurationWorkbenchView(editor),
                display + " · " + name, editor.ConfirmClose);
            StatusMessage = "已创建并打开" + display + "：" + name;
        });
    }

    private async Task OpenSelectedConfigurationAsync()
    {
        if (!SelectedResourceIsConfiguration || _selectedResource?.Asset is not { } asset) return;
        if (asset.Kind == ProjectWorkspaceService.InspectionKind)
        {
            // The project-station action resource was retired. Do not
            // reopen an obsolete editor; the project cannot be exported until
            // this asset is removed and product actions live in TEST.
            StatusMessage = "此工位动作已不再使用；" +
                "固定夹具由工位控制，产品动作在 TEST 中编辑。";
            return;
        }
        if (IsAlreadyOpen("config|" + asset.Id)) return;
        await RunOperationAsync(async () =>
        {
            var opened = await _workspace.OpenConfigurationAsync(asset.Id);
            var editor = new ConfigurationWorkbenchViewModel(_workspace, _fileDialogs, opened);
            ActivateEditor("config|" + asset.Id, new ConfigurationWorkbenchView(editor),
                editor.TypeLabel + " · " + asset.Name, editor.ConfirmClose);
            StatusMessage = "已打开工程配置：" + asset.Name;
        });
    }

    private async Task OpenSelectedTestProjectAsync()
    {
        if (!SelectedResourceIsTestProject || _selectedResource?.Asset is not { } asset) return;
        if (IsAlreadyOpen("project|" + asset.Id)) return;
        await RunOperationAsync(async () =>
        {
            var session = await _workspace.OpenTestProjectEditorAsync(asset.Id);
            var editor = new TestProjectWorkbenchViewModel(_workspace, _testDialogs, session, _runSelections, _realTest, _hardware);
            BindProjectNavigation(asset, editor);
            ActivateEditor("project|" + asset.Id, new TestProjectWorkbenchView(editor, ShowProjectConfiguration),
                "TEST 顺序", editor.ConfirmClose);
            StatusMessage = "已打开当前工程的 TEST 顺序。";
        });
    }

    private async Task OpenSelectedTestProgramAsync()
    {
        if (!SelectedResourceIsTestProgram || _selectedResource?.Asset is not { } asset) return;
        if (IsAlreadyOpen("test|" + asset.Id)) return;
        await RunOperationAsync(async () =>
        {
            var session = await _workspace.OpenTestEditorAsync(asset.Id);
            var editor = new TestEditorViewModel(_workspace, _testDialogs, session, _realTest, _testAuthoring);
            ActivateEditor("test|" + asset.Id, new TestEditorView(editor, this),
                asset.Name, editor.ConfirmClose);
            StatusMessage = "已打开测试程序：" + asset.Name;
        });
    }

    private async Task CreatePublicFlowAsync()
    {
        if (!HasProject) return;
        var name = _fileDialogs.AskResourceName("新建公共流程", "新建公共流程");
        if (name is null) return;
        await RunOperationAsync(async () =>
        {
            var asset = await _workspace.CreatePublicFlowAsync(name);
            SelectAsset(asset.Id);
            var session = await _workspace.OpenPublicFlowEditorAsync(asset.Id);
            var view = new PublicFlowEditorView(_workspace, session);
            ActivateEditor("flow|" + asset.Id, view, "公共流程 · " + asset.Name,
                view.ConfirmClose);
            StatusMessage = "公共流程已创建；直接添加连续测试步骤。";
        });
    }

    private async Task OpenSelectedPublicFlowAsync()
    {
        if (!SelectedResourceIsPublicFlow || _selectedResource?.Asset is not { } asset) return;
        if (IsAlreadyOpen("flow|" + asset.Id)) return;
        await RunOperationAsync(async () =>
        {
            var session = await _workspace.OpenPublicFlowEditorAsync(asset.Id);
            var view = new PublicFlowEditorView(_workspace, session);
            ActivateEditor("flow|" + asset.Id, view, "公共流程 · " + asset.Name,
                view.ConfirmClose);
            StatusMessage = "已打开公共流程：" + asset.Name;
        });
    }

    private async Task OpenSelectedDbcAsync()
    {
        if (!SelectedResourceIsDbc || _selectedResource?.Asset is not { } asset) return;
        await RunOperationAsync(async () =>
        {
            await ShowDbcWindowAsync(asset.Id, asset.Name);
            StatusMessage = "DBC 编辑器已打开，可直接切回自动测试：" + asset.Name;
        });
    }

    /// <summary>
    /// DBC is an owned nonmodal specialist tool. The same asset gets one window
    /// and one revision-checked editor session. Save before project switch/exit.
    /// </summary>
    private async Task ShowDbcWindowAsync(AssetId id, string name)
    {
        if (_dbcToolWindows.TryGetValue(id.Value, out var existing))
        {
            if (existing.Window.IsVisible)
            {
                existing.Window.Activate();
                CloseDbcHomeIfOpen();
                return;
            }
            _dbcToolWindows.Remove(id.Value);
        }
        var opened = await _workspace.OpenDbcEditorAsync(id);
        var editor = new DbcWorkbenchViewModel(_workspace, _dbcDialogs, opened);
        ShowDbcWindowCore(id.Value, name, editor);
    }

    private Window GetDbcDialogOwner()
    {
        // A file dialog requested inside a DBC window belongs to that window.
        // Otherwise it may appear behind the editor even though it is modal.
        if (_dbcHomeWindow is { IsActive: true } home)
            return home;
        var activeEditor = _dbcToolWindows.Values
            .Select(x => x.Window).FirstOrDefault(x => x.IsActive && x.IsVisible);
        return activeEditor ??
            global::System.Windows.Application.Current.MainWindow;
    }

    private async Task NewIndependentDbcAsync()
    {
        if (_closeGuardActive) return;
        var dialog = new Microsoft.Win32.SaveFileDialog
        {
            Title = "新建 DBC",
            Filter = "CAN DBC 文件 (*.dbc)|*.dbc",
            DefaultExt = ".dbc",
            AddExtension = true,
            OverwritePrompt = false
        };
        if (dialog.ShowDialog(GetDbcDialogOwner()) != true)
            return;
        try
        {
            var path = Path.GetFullPath(dialog.FileName);
            if (File.Exists(path))
                throw new IOException("同名 DBC 文件已经存在。请打开已有文件，或使用不同名称。");
            var name = Path.GetFileNameWithoutExtension(path);
            var source = AutoTest.Projects.Dbc.DbcParserAdapter.Export(
                AutoTest.Projects.Dbc.DbcDatabase.Create(name));
            var document = AutoTest.Projects.Dbc.Editing.DbcWorkbenchDocument.Import(
                name, source);
            await AutoTest.Projects.Dbc.Editing.DbcDocumentStore.SaveAsync(
                document, path, expectedFileHash: null);
            var opened = await AutoTest.Projects.Dbc.Editing.DbcDocumentStore.OpenAsync(path);
            var editor = DbcWorkbenchViewModel.ForIndependentFile(
                _dbcDialogs, opened.Document, opened.Receipt);
            ShowDbcWindowCore(Guid.NewGuid(), name, editor);
            StatusMessage = "已新建 DBC：" + name + "。可以直接添加报文和信号。";
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or
            InvalidDataException or ArgumentException or ProjectDataException or
            NotSupportedException or FormatException)
        {
            StatusMessage = "新建 DBC 失败：" + error.Message;
            _fileDialogs.ShowError(StatusMessage);
        }
    }

    private async Task CreateDbcForProjectAsync()
    {
        if (_workspace.Current is null) return;
        var name = _fileDialogs.AskResourceName("新建当前工程 DBC",
            _workspace.Current.Definition.Name + " 通讯矩阵");
        if (name is null) return;
        await RunOperationAsync(async () =>
        {
            var dbc = await _workspace.CreateDbcAsync(name);
            await ShowDbcWindowAsync(dbc.Id, dbc.Name);
            StatusMessage = "已创建工程 DBC，可以直接添加报文和信号。";
        });
    }

    /// <summary>
    /// A raw DBC is a first-class independent tool file, not a hidden ECU
    /// project. Use the same DBC editor, strict codec and atomic file receipt.
    /// </summary>
    private async Task OpenIndependentDbcAsync()
    {
        if (_closeGuardActive) return;
        var picker = new Microsoft.Win32.OpenFileDialog
        {
            Title = "打开独立 DBC 文件（不修改 ECU 工程）",
            Filter = "CAN DBC (*.dbc)|*.dbc",
            CheckFileExists = true, Multiselect = false
        };
        if (picker.ShowDialog(GetDbcDialogOwner()) != true) return;
        try
        {
            var fullPath = Path.GetFullPath(picker.FileName);
            var existing = _dbcToolWindows.Values.FirstOrDefault(x =>
                string.Equals(x.Editor.FilePath, fullPath, StringComparison.OrdinalIgnoreCase));
            if (existing.Window is { IsVisible: true })
            {
                existing.Window.Activate();
                CloseDbcHomeIfOpen();
                return;
            }
            // If the file is already a managed asset, route to its revision-
            // checked PROJECT editor. Never bypass the project's hash updates.
            if (_workspace.Current is { } current)
            {
                var managed = current.Definition.Assets.FirstOrDefault(asset =>
                    asset.Kind == ProjectWorkspaceService.DbcKind &&
                    string.Equals(Path.GetFullPath(Path.Combine(current.RootDirectory, asset.RelativePath)),
                        fullPath, StringComparison.OrdinalIgnoreCase));
                if (managed is not null)
                {
                    await ShowDbcWindowAsync(managed.Id, managed.Name);
                    return;
                }
            }
            var loaded = await AutoTest.Projects.Dbc.Editing.DbcDocumentStore.OpenAsync(fullPath);
            var editor = DbcWorkbenchViewModel.ForIndependentFile(
                _dbcDialogs, loaded.Document, loaded.Receipt);
            ShowDbcWindowCore(Guid.NewGuid(), "独立文件 · " + Path.GetFileName(fullPath), editor);
            StatusMessage = "已打开独立 DBC 文件，修改仅保存到所选文件：" + fullPath;
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or
            InvalidDataException or ArgumentException or ProjectDataException or
            NotSupportedException or FormatException)
        {
            StatusMessage = "无法打开独立 DBC：" + error.Message;
            _fileDialogs.ShowError(StatusMessage);
        }
    }

    private void ShowDbcWindowCore(Guid windowId, string name, DbcWorkbenchViewModel editor)
    {
        var availableWidth = Math.Max(480, SystemParameters.WorkArea.Width - 40);
        var availableHeight = Math.Max(360, SystemParameters.WorkArea.Height - 40);
        var window = new Window
        {
            Title = "DBC 编辑器 · " + name,
            Content = new DbcWorkbenchView(editor),
            Width = Math.Min(1560, availableWidth),
            Height = Math.Min(850, availableHeight),
            MinWidth = Math.Min(980, availableWidth),
            MinHeight = Math.Min(520, availableHeight),
            WindowStartupLocation = WindowStartupLocation.CenterOwner,
            ShowInTaskbar = false
        };
        if (global::System.Windows.Application.Current?.MainWindow is { IsLoaded: true } owner)
            window.Owner = owner;
        else window.WindowStartupLocation = WindowStartupLocation.CenterScreen;
        var timer = new System.Windows.Threading.DispatcherTimer
        {
            Interval = TimeSpan.FromSeconds(4)
        };
        var lastEdit = DateTime.UtcNow;
        bool saving = false, closing = false, closeApproved = false;
        window.PreviewMouseDown += (_, _) => lastEdit = DateTime.UtcNow;
        window.PreviewKeyDown += (_, _) => lastEdit = DateTime.UtcNow;
        window.PreviewTextInput += (_, _) => lastEdit = DateTime.UtcNow;
        timer.Tick += async (_, _) =>
        {
            if (saving || closing || !editor.IsDirty || editor.IsBusy ||
                editor.HasOpenEditor || editor.HasActiveGridEdit || editor.HasPendingSignalDraft ||
                DateTime.UtcNow - lastEdit < TimeSpan.FromSeconds(3)) return;
            saving = true;
            try { await editor.AutoSaveAsync(); }
            catch (Exception error) when (error is not OutOfMemoryException)
            {
                StatusMessage = "DBC 自动保存失败：" + error.Message;
            }
            finally { saving = false; }
        };
        window.Closing += async (_, args) =>
        {
            if (closeApproved) return;
            if (window.Content is DbcWorkbenchView view && !view.TryFinishEditing())
            { args.Cancel = true; return; }
            // If all draft edits have been saved (including the parent exit
            // path), close synchronously. Cancel-and-reclose from inside a WPF
            // Closing notification can violate Window's lifecycle contract.
            if (!saving && !editor.IsBusy && !editor.IsDirty)
            {
                closeApproved = true;
                timer.Stop();
                return;
            }
            args.Cancel = true;
            if (closing) return;
            closing = true;
            timer.Stop();
            try
            {
                if (saving || !await editor.SaveForCloseAsync())
                {
                    StatusMessage = "DBC 仍在保存或参数尚未通过校验，窗口保持打开：" + name;
                    timer.Start();
                    return;
                }
                closeApproved = true;
                // Never synchronously call Close while WPF is still unwinding
                // its original Closing event, or while Owner is shutting down.
                _ = window.Dispatcher.BeginInvoke(new Action(() =>
                {
                    if (window.IsLoaded && !window.Dispatcher.HasShutdownStarted)
                        window.Close();
                }), System.Windows.Threading.DispatcherPriority.Background);
            }
            catch (Exception error) when (error is not OutOfMemoryException)
            {
                StatusMessage = "DBC 关闭时保存失败：" + error.Message;
                timer.Start();
                _fileDialogs.ShowError(StatusMessage);
            }
            finally { closing = false; }
        };
        window.Loaded += (_, _) => timer.Start();
        window.Closed += (_, _) =>
        {
            timer.Stop();
            _dbcToolWindows.Remove(windowId);
        };
        if (_closeGuardActive || global::System.Windows.Application.Current?.Dispatcher.HasShutdownStarted == true)
            throw new InvalidOperationException("主程序正在关闭，DBC 编辑器不会重新显示。");
        _dbcToolWindows[windowId] = (window, editor);
        window.Show();
        CloseDbcHomeIfOpen();
    }

    private async Task<bool> PrepareDbcWindowsForCloseAsync(bool exitingApplication)
    {
        foreach (var (window, editor) in _dbcToolWindows.Values.ToArray())
        {
            // Standalone DBC belongs to its own file, not the open ECU
            // project. Project switching must not throw away this workspace.
            if (!exitingApplication && editor.IsIndependentFile) continue;
            if (editor.IsBusy || (window.Content is DbcWorkbenchView view && !view.TryFinishEditing()) ||
                !await editor.SaveForCloseAsync())
            {
                StatusMessage = "DBC 尚未完成保存，禁止关闭或切换工程：" + window.Title;
                return false;
            }
            window.Close();
            if (window.IsVisible)
            {
                StatusMessage = "DBC 仍未安全关闭：" + window.Title;
                return false;
            }
        }
        return true;
    }

    /// <summary>
    /// 工程开发端也可直接维护一套工程身份；不需到生产端重复配置。
    /// </summary>
    private async Task SaveEngineeringProjectInfoAsync()
    {
        if (_workspace.Current is null) return;
        if (_realTest.IsRunning || _hardware.IsTestRunApproved ||
            (_automaticTestHome?.IsOperatorRunning ?? false))
        {
            StatusMessage = "正在执行真实检测，完成本台 ECU 后再修改工程信息。";
            return;
        }
        if (string.IsNullOrWhiteSpace(EngineeringModelDraft) ||
            string.IsNullOrWhiteSpace(EngineeringCustomerDraft))
        {
            StatusMessage = "请填写工程产品型号和客户代码。";
            return;
        }
        // 与现有资源编辑器共享工程修订，先处理可能未保存的编辑草稿。
        if (!await PrepareEditorsForCloseAsync() ||
            !await PrepareToolWindowsForCloseAsync()) return;
        foreach (var tab in OpenEditors.ToArray())
            if (!CloseEditor(tab, alreadyConfirmed: true)) return;

        var saved = false;
        await RunOperationAsync(async () =>
        {
            await _workspace.SaveProjectInfoAsync(EngineeringNameDraft,
                EngineeringModelDraft, EngineeringCustomerDraft);
            saved = true;
        });
        if (!saved) return;
        StatusMessage = "工程名称、型号和客户已保存；工程文件及全部资源原样保留。";
        ShowOverview();
    }


    /// <summary>
    /// Scanner structure belongs to the ECU project, never to a COM port,
    /// a duplicated production registry, or an in-memory TEST recipe.
    /// Close editors first so no stale manifest revision can be autosaved.
    /// </summary>
    private async Task SaveEngineeringBarcodeAsync()
    {
        if (_workspace.Current is not { } opened) return;
        if (_realTest.IsRunning || _hardware.IsTestRunApproved ||
            (_automaticTestHome?.IsOperatorRunning ?? false))
        {
            StatusMessage = "正在执行真实检测，完成本台 ECU 后再修改扫码结构。";
            return;
        }
        var project = opened.Definition;
        if (string.IsNullOrWhiteSpace(project.EcuModelCode) ||
            string.IsNullOrWhiteSpace(project.CustomerCode) ||
            !string.Equals(EngineeringModelDraft, project.EcuModelCode,
                StringComparison.Ordinal) ||
            !string.Equals(EngineeringCustomerDraft, project.CustomerCode,
                StringComparison.Ordinal))
        {
            StatusMessage = "请先保存工程产品型号和客户代码，再保存扫码结构。";
            return;
        }
        ProjectBarcodeExpectation rule;
        try
        {
            rule = ProjectBarcodeExpectation.FromTemplate(
                EngineeringBarcodeStructureDraft, project.EcuModelCode,
                project.CustomerCode);
        }
        catch (Exception error) when (error is ArgumentException or
            AutoTest.Projects.Project.ProjectDataException)
        {
            StatusMessage = "扫码字段结构无效：" + error.Message;
            return;
        }
        var expected = project.BarcodeExpectation is { } old
            ? JsonSerializer.Serialize(old) : null;
        if (!await PrepareEditorsForCloseAsync() ||
            !await PrepareToolWindowsForCloseAsync()) return;
        foreach (var tab in OpenEditors.ToArray())
            if (!CloseEditor(tab, alreadyConfirmed: true)) return;
        var saved = false;
        await RunOperationAsync(async () =>
        {
            await _workspace.SaveBarcodeExpectationAsync(project.Id.Value,
                opened.ManifestPath, expected, rule);
            saved = true;
        });
        if (!saved) return;
        StatusMessage = "扫码字段结构已保存到当前 ECU 工程，生产扫描与 START 使用同一规则。";
        ShowOverview();
    }

    private async Task RenameProjectAsync()
    {
        if (_workspace.Current is not { } project) return;
        if (_realTest.IsRunning || _hardware.IsTestRunApproved ||
            (_automaticTestHome?.IsOperatorRunning ?? false))
        {
            StatusMessage = "真实设备正在运行，完成本台后再重命名工程。";
            return;
        }
        var name = _fileDialogs.AskResourceName("重命名 ECU 工程", project.Definition.Name);
        if (name is null || name == project.Definition.Name) return;
        // 工程名称写入清单，不再移动工程目录；仍处理未保存的编辑器草稿。
        if (!await PrepareEditorsForCloseAsync() ||
            !await PrepareToolWindowsForCloseAsync()) return;
        foreach (var tab in OpenEditors.ToArray())
            if (!CloseEditor(tab, alreadyConfirmed: true)) return;
        var updated = false;
        await RunOperationAsync(async () =>
        {
            await _workspace.RenameProjectAsync(name);
            updated = true;
        });
        if (!updated) return;
        StatusMessage = "工程名称已保存，目录和资源文件保持不变：" + name;
        ShowOverview();
    }

    private async Task RenameCurrentDbcAsync()
    {
        var databases = _workspace.Current?.Definition.Assets
            .Where(a => a.Kind == ProjectWorkspaceService.DbcKind).ToArray();
        if (databases is not { Length: 1 })
        {
            StatusMessage = "请先为当前工程选择唯一 DBC。";
            return;
        }
        var asset = databases[0];
        if (_dbcToolWindows.TryGetValue(asset.Id.Value, out var opened) &&
            opened.Window.IsVisible)
        {
            StatusMessage = "请先保存并关闭正在编辑的 DBC，再修改数据库名称。";
            return;
        }
        if (_realTest.IsRunning || _hardware.IsTestRunApproved)
        {
            StatusMessage = "测试运行期间不能重命名 DBC。";
            return;
        }
        var name = _fileDialogs.AskResourceName("重命名 DBC", asset.Name);
        if (name is null || name == asset.Name) return;
        await RunOperationAsync(async () =>
        {
            await _workspace.RenameAssetAsync(asset.Id, name);
            StatusMessage = "DBC 已重命名：" + name;
        });
    }

    private async Task RenameResourceAsync()
    {
        var asset = _selectedResource?.Asset;
        if (asset is null) return;
        var name = _fileDialogs.AskResourceName("重命名工程资源", asset.Name);
        if (name is null || name == asset.Name) return;
        await RunOperationAsync(async () =>
        {
            await _workspace.RenameAssetAsync(asset.Id, name);
            SelectAsset(asset.Id);
            StatusMessage = "已更新资源显示名称：" + name;
        });
    }

    private async Task RemoveReferenceAsync()
    {
        var asset = _selectedResource?.Asset;
        if (asset is null) return;
        if (_realTest.IsRunning || _hardware.IsTestRunApproved ||
            _hardware.IsManualCanBatchApproved || _hardware.IsManualKeyActionApproved)
        {
            StatusMessage = "当前有测试或设备操作正在进行，请停止操作后再修改工程资源。";
            return;
        }
        var editorsUsingAsset = OpenEditors.Where(tab =>
            tab.Key.EndsWith("|" + asset.Id, StringComparison.Ordinal)).ToArray();
        // Save every pending TEST/project draft first; a stale in-memory
        // project reference must never be silently orphaned by deleting its asset.
        if (!await PrepareEditorsForCloseAsync()) return;
        try
        {
            if (asset.Kind == ProjectWorkspaceService.TestProgramKind &&
                _workspace.Current is { } activeProject)
            {
                foreach (var projectAsset in activeProject.Definition.Assets.Where(x =>
                         x.Kind == ProjectWorkspaceService.TestProjectKind))
            {
                // Open through the revision-checked workspace codec. If one
                // project cannot be read, fail closed rather than risk dangling refs.
                var projectSession = await _workspace.OpenTestProjectEditorAsync(projectAsset.Id);
                if (projectSession.Document.Packages.Any(x => x.PackageAssetId == asset.Id.Value))
                {
                    _fileDialogs.ShowError("测试用例“" + asset.Name + "”仍被测试项目“" +
                        projectAsset.Name + "”引用。\\n请先在该项目中点“移除”，" +
                        "再从工程树移除该资源。源文件会保留以便恢复。");
                    return;
                }
                }
            }
        }
        catch (Exception error) when (error is not OutOfMemoryException)
        {
            _fileDialogs.ShowError("无法核实工程中其他测试项目的引用，因此没有移除该测试用例：\\n"
                + error.Message);
            return;
        }
        if (!_fileDialogs.ConfirmRemoveReference(asset.Name)) return;
        if (asset.Kind == ProjectWorkspaceService.DbcKind &&
            _dbcToolWindows.TryGetValue(asset.Id.Value, out var dbcWindow))
        {
            if (dbcWindow.Editor.IsBusy || !await dbcWindow.Editor.SaveForCloseAsync())
            {
                StatusMessage = "DBC 修改尚未保存，禁止移除工程资源：" + asset.Name;
                return;
            }
            dbcWindow.Window.Close();
            if (dbcWindow.Window.IsVisible) return;
        }
        await RunOperationAsync(async () =>
        {
            await _workspace.RemoveAssetReferenceAsync(asset.Id);
            foreach (var tab in editorsUsingAsset)
                CloseEditor(tab, alreadyConfirmed: true);
            SelectResource(null);
            StatusMessage = "已移除工程资源引用，磁盘原文件保留：" + asset.Name;
        });
    }

    private void SelectAsset(AssetId id)
    {
        SelectResource(AllNodes(ResourceNodes).FirstOrDefault(x => x.Asset?.Id == id));
    }

    private async Task RunOperationAsync(Func<Task> operation)
    {
        if (IsBusy) return;
        IsBusy = true;
        try { await operation(); }
        catch (Exception e) when (e is not OutOfMemoryException)
        {
            // A WPF view constructor can throw XamlParseException/InvalidOperationException.
            // The previous narrow filter let those exceptions escape an async-void
            // DelegateCommand and terminate the whole desktop process.
            var log = UiExceptionReporter.Record("Resource operation / editor opening", e);
            StatusMessage = "操作失败：" + e.Message;
            var detail = "操作失败：" + e.Message +
                (log is null ? "\n异常日志无法写入，请保留该错误信息。" :
                    "\n完整异常堆栈已保存：" + log);
            try { _fileDialogs.ShowError(detail); }
            catch (Exception dialogError)
            {
                UiExceptionReporter.Record("Failed to display resource error dialog", dialogError);
            }
        }
        finally { IsBusy = false; }
    }

    // A shell with multiple partial modules cannot maintain a manually
    // curated command subset. The notifier sees every public Prism command:
    // project home, TEST, resources, production, specialists and equipment.
    private void RefreshCommands() =>
        WorkbenchCommandStateNotifier.Refresh(this);
}
