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

using AutoTest.Application.Production;
namespace AutoTest.Desktop.Testing;

public sealed record TestProjectPackageChoice(AssetEntry Asset)
{
    public string Label => Asset.Name;
}

public sealed class TestProjectFolderRow : BindableBase
{
    private string _name;
    private Guid? _parentFolderId;
    private int _position;
    public Guid FolderId { get; }
    public string Name { get => _name; set => SetProperty(ref _name, value); }
    public Guid? ParentFolderId
    {
        get => _parentFolderId;
        set => SetProperty(ref _parentFolderId, value);
    }
    public int Position { get => _position; set => SetProperty(ref _position, value); }
    public ObservableCollection<object> Children { get; } = new();
    public TestProjectFolderRow(TestProjectFolder folder)
    {
        FolderId = folder.FolderId;
        _name = folder.Name;
        _parentFolderId = folder.ParentFolderId;
        _position = folder.Position;
    }
    public TestProjectFolder ToFolder() => new(FolderId, ParentFolderId, Name, Position);
}

public sealed record TestProjectFolderChoice(Guid? FolderId, string Label);

public sealed class TestProjectPackageRow : BindableBase
{
    private int _order;
    private bool _runSelected = true;
    private Guid? _folderId;
    private int _position;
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
    public Guid? FolderId
    {
        get => _folderId;
        set => SetProperty(ref _folderId, value);
    }
    public int Position
    {
        get => _position;
        set => SetProperty(ref _position, value);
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
        _folderId = entry.FolderId;
        _position = entry.Position;
    }
    public TestProjectEntry ToEntry() => new(ItemId, AssetId, Name,
        FolderId, Position);
    public void RefreshAvailableRevision(int? revision, string? sha256) =>
        ResourceAvailable = revision is > 0 && !string.IsNullOrWhiteSpace(sha256);
}

public sealed class TestProjectWorkbenchViewModel : BindableBase, IDisposable
{
    private bool _disposed;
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
    private RealTestWorkbenchService.ProjectExecutionSession? _activeProjectSession;
    private readonly DispatcherTimer _periodicStatusTimer =
        new() { Interval = TimeSpan.FromMilliseconds(1500) };
    private string _periodicStatus = "周期 CAN：无任务";
    public string PeriodicStatus
    {
        get => _periodicStatus;
        private set => SetProperty(ref _periodicStatus, value);
    }
    public bool HasProjectRun => _batchCancellation is not null;
    private bool _refreshingMcuBroadcast;
    private async Task RefreshPeriodicStatusAsync()
    {
        if (_refreshingMcuBroadcast || _activeProjectSession is null ||
            _hardware is null) return;
        _refreshingMcuBroadcast = true;
        try
        {
            // MCU 0x53 reports running/count; ID/DATA come from this USB
            // session's acknowledged 0x50 commands, not firmware readback.
            var board = await _hardware.ReadMcuBroadcastAsync();
            PeriodicStatus = !board.Running ? "主控周期 CAN：未运行" :
                "主控周期 CAN：" + string.Join("；", board.Frames.Take(3)
                    .Select(x => "0x" + x.Id.ToString("X") + " / " +
                        x.PeriodMs + "ms")) +
                (board.Frames.Count > 3 ? " 等 " + board.Frames.Count + " 条" : "");
        }
        catch (Exception ex)
        {
            PeriodicStatus = "主控周期 CAN 状态读取失败：" + ex.Message;
        }
        finally { _refreshingMcuBroadcast = false; }
    }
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
    private string _status = "选择目录或用例，编辑正式 TEST 顺序。";
    private bool _rebuildingTree;
    private TestProjectFolderRow? _selectedFolder;
    private TestProjectFolderChoice? _targetFolder;
    public ObservableCollection<TestProjectFolderRow> Folders { get; } = new();
    public ObservableCollection<object> TreeRoots { get; } = new();
    public ObservableCollection<TestProjectFolderChoice> FolderChoices { get; } = new();
    public TestProjectFolderRow? SelectedFolder
    {
        get => _selectedFolder;
        set
        {
            if (SetProperty(ref _selectedFolder, value))
            {
                RenameFolderCommand?.RaiseCanExecuteChanged();
                DeleteFolderCommand?.RaiseCanExecuteChanged();
                MoveFolderUpCommand?.RaiseCanExecuteChanged();
                MoveFolderDownCommand?.RaiseCanExecuteChanged();
            }
        }
    }
    public TestProjectFolderChoice? TargetFolder
    {
        get => _targetFolder;
        set
        {
            if (SetProperty(ref _targetFolder, value))
            {
                MoveCaseToFolderCommand?.RaiseCanExecuteChanged();
                MoveFolderToParentCommand?.RaiseCanExecuteChanged();
            }
        }
    }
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
    private TaskCompletionSource<bool>? _saveCompletion;
    public Task<bool>? PendingSave => _saveCompletion?.Task;

    public TestProjectWorkbenchViewModel(ProjectWorkspaceService workspace,
        TestEditorDialogs dialogs, TestProjectEditorSession session,
        ProjectRunSelectionState? selection = null,
        RealTestWorkbenchService? realTest = null, HardwareConnectionService? hardware = null)
    {
        _workspace = workspace; _dialogs = dialogs; _session = session;
        _periodicStatusTimer.Tick += async (_, _) => await RefreshPeriodicStatusAsync();
        _autosaveTimer.Tick += async (_, _) =>
        {
            _autosaveTimer.Stop();
            // Invalid or transient user input must remain visible; never create
            // an unwanted project revision while the operator is still typing.
            if (_disposed || IsBusy || !IsDirty || _realTest?.IsRunning == true ||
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
            () => (!IsBusy || _saveCompletion is not null) &&
                Packages.Any(x => x.RunSelected));
        StopSelectedCommand = new DelegateCommand(StopSelected,
            () => _batchCancellation is not null);
        AddFolderCommand = new DelegateCommand(AddFolder, () => !IsBusy);
        DeleteFolderCommand = new DelegateCommand(DeleteFolder,
            () => !IsBusy && SelectedFolder is not null);
        RenameFolderCommand = new DelegateCommand(() => RefreshCommands(),
            () => !IsBusy && SelectedFolder is not null);
        MoveFolderUpCommand = new DelegateCommand(() => MoveFolder(-1),
            () => !IsBusy && SelectedFolder is not null);
        MoveFolderDownCommand = new DelegateCommand(() => MoveFolder(1),
            () => !IsBusy && SelectedFolder is not null);
        MoveCaseToFolderCommand = new DelegateCommand(MoveCaseToFolder,
            () => !IsBusy && SelectedPackage is not null && TargetFolder is not null);
        MoveFolderToParentCommand = new DelegateCommand(MoveFolderToParent,
            () => !IsBusy && SelectedFolder is not null && TargetFolder is not null);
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
        !Packages.Select(x => x.ToEntry()).SequenceEqual(_session.Document.Packages) ||
        !Folders.Select(x => x.ToFolder()).SequenceEqual(_session.Document.Folders);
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
    public DelegateCommand AddFolderCommand { get; }
    public DelegateCommand DeleteFolderCommand { get; }
    public DelegateCommand RenameFolderCommand { get; }
    public DelegateCommand MoveFolderUpCommand { get; }
    public DelegateCommand MoveFolderDownCommand { get; }
    public DelegateCommand MoveCaseToFolderCommand { get; }
    public DelegateCommand MoveFolderToParentCommand { get; }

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
            if (definition.AutomaticRunEntries().Count == 0)
                throw new InvalidDataException("正式 TEST 没有任何参与的用例，不能作为生产检测工程。");
            var context = _workspace.Current ??
                throw new InvalidOperationException("请先打开 ECU 工程。");
            var inherited = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (var entry in definition.AutomaticRunEntries())
            {
                var asset = context.Definition.Assets.FirstOrDefault(a =>
                    a.Id.Value == entry.PackageAssetId &&
                    a.Kind == ProjectWorkspaceService.TestProgramKind);
                if (asset is null)
                    throw new InvalidDataException("TEST 用例资源不存在：" + entry.DisplayName);
                var opened = await _workspace.OpenTestEditorAsync(asset.Id);
                var effective = PublicFlowRuntimeExpander.Expand(context, opened.Document);
                var plan = _realTest is null
                    ? new PlanCompiler().Prepare(effective, allowRealOperations: true,
                        inheritedVariables: inherited)
                    : _realTest.Prepare(effective, inherited);
                if (!plan.Diagnostics.IsEmpty)
                    throw new InvalidDataException(entry.DisplayName + "：" +
                        string.Join("；", plan.Diagnostics));
                foreach (var map in TestRunStepScope.RequiredMappings(effective))
                    await AutomaticTestResourceContract.ValidateMappingAsync(
                        context, map, CancellationToken.None);
                inherited.UnionWith(TestVariableFlowValidator.GuaranteedAfter(
                    effective, inherited));
            }
            if (!ReferenceEquals(context, _workspace.Current))
                throw new IOException("检查期间工程已发生变化，请重试。");
            StatusMessage = "TEST 目录结构和 " +
                definition.AutomaticRunEntries().Count +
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
    public string SelectionSummary => "本次调试 " + SelectedCount + " / " + TotalCount +
        " · 正式检测 " + TotalCount + " 个有序用例";

    private void Renumber()
    {
        for (var i = 0; i < Packages.Count; i++) Packages[i].Order = i + 1;
    }
    private bool _syncingRunSelection;
    private void OnNavigationSelectionChanged(Guid projectId)
    {
        if (_disposed || projectId != _session.AssetId.Value || _syncingRunSelection) return;
        _syncingRunSelection = true;
        try
        {
            foreach (var row in Packages)
            {
                var value = _selection!.Get(projectId, row.ItemId, true).IsSelected;
                if (row.RunSelected != value) row.RunSelected = value;
            }
        }
        finally { _syncingRunSelection = false; }
        NotifyRunSelectionChanged();
    }

    private void NotifyRunSelectionChanged()
    {
        if (!IsBusy) ResetFrozenSelection();
        RaisePropertyChanged(nameof(SelectedCount));
        RaisePropertyChanged(nameof(SelectionSummary));
        RunSelectedCommand?.RaiseCanExecuteChanged();
    }

    private void LoadRows(TestProjectDocument doc)
    {
        _rebuildingTree = true;
        try
        {
            foreach (var folder in Folders) folder.PropertyChanged -= FolderChanged;
            foreach (var row in Packages) row.PropertyChanged -= RowChanged;
            Folders.Clear();
            Packages.Clear();
            foreach (var folder in doc.Folders)
            {
                var row = new TestProjectFolderRow(folder);
                row.PropertyChanged += FolderChanged;
                Folders.Add(row);
            }
            foreach (var item in doc.Packages)
            {
                var row = new TestProjectPackageRow(item);
                if (_selection is not null)
                    row.RunSelected = _selection.Get(_session.AssetId.Value,
                        row.ItemId, true).IsSelected;
                row.PropertyChanged += RowChanged;
                Packages.Add(row);
            }
        }
        finally { _rebuildingTree = false; }
        SelectedFolder = null;
        SelectedPackage = null;
        RebuildTree();
        ResetFrozenSelection();
        RaisePropertyChanged(nameof(SelectedCount));
        RaisePropertyChanged(nameof(TotalCount));
        RaisePropertyChanged(nameof(SelectionSummary));
        RaisePropertyChanged(nameof(IsDirty));
        PackageRowsChanged?.Invoke();
        RefreshReferences();
    }

    private void RowChanged(object? sender, PropertyChangedEventArgs e)
    {
        // Step-count refresh and visual numbering are not authoring changes.
        if (_disposed || _rebuildingTree || e.PropertyName is
            nameof(TestProjectPackageRow.StepCountLabel) or
            nameof(TestProjectPackageRow.ResourceAvailable) or
            nameof(TestProjectPackageRow.Order))
            return;
        if (e.PropertyName == nameof(TestProjectPackageRow.RunSelected))
        {
            if (_syncingRunSelection) return;
            if (sender is TestProjectPackageRow row && _selection is not null)
            {
                _syncingRunSelection = true;
                try
                {
                    _selection.Get(_session.AssetId.Value, row.ItemId, true).IsSelected =
                        row.RunSelected;
                }
                finally { _syncingRunSelection = false; }
            }
            // A temporary debug checkbox is not a structural edit. The
            // navigation already shares the same selection item.
            NotifyRunSelectionChanged();
            return;
        }
        if (!IsBusy) ResetFrozenSelection();
        if (e.PropertyName is nameof(TestProjectPackageRow.FolderId) or
            nameof(TestProjectPackageRow.Position))
            RebuildTree();
        RaisePropertyChanged(nameof(SelectionSummary));
        RefreshCommands();
        PackageRowsChanged?.Invoke();
    }

    private void FolderChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (_rebuildingTree) return;
        if (!IsBusy) ResetFrozenSelection();
        if (e.PropertyName is nameof(TestProjectFolderRow.Position) or
            nameof(TestProjectFolderRow.ParentFolderId))
            RebuildTree();
        RefreshCommands();
        PackageRowsChanged?.Invoke();
    }

    // One navigation tree, one persisted folder hierarchy and one formal
    // execution order. No second project plan or visual-only directory tree.
    private IEnumerable<object> SortedSiblings(Guid? parent)
    {
        var folders = Folders.Where(x => x.ParentFolderId == parent)
            .Select((x, i) => (position: x.Position, kind: 0, index: i, row: (object)x));
        var cases = Packages.Where(x => x.FolderId == parent)
            .Select((x, i) => (position: x.Position, kind: 1, index: i, row: (object)x));
        return folders.Concat(cases).OrderBy(x => x.position)
            .ThenBy(x => x.kind).ThenBy(x => x.index).Select(x => x.row);
    }

    private int NextPosition(Guid? parent) => SortedSiblings(parent)
        .Select(x => x is TestProjectFolderRow f ? f.Position :
            ((TestProjectPackageRow)x).Position)
        .DefaultIfEmpty(-1).Max() + 1;

    private void NormalizeSiblingPositions(Guid? parent)
    {
        var siblings = SortedSiblings(parent).ToArray();
        _rebuildingTree = true;
        try
        {
            for (var i = 0; i < siblings.Length; i++)
            {
                if (siblings[i] is TestProjectFolderRow f) f.Position = i;
                else ((TestProjectPackageRow)siblings[i]).Position = i;
            }
        }
        finally { _rebuildingTree = false; }
    }

    private void RebuildTree()
    {
        if (_rebuildingTree) return;
        _rebuildingTree = true;
        try
        {
            foreach (var folder in Folders) folder.Children.Clear();
            TreeRoots.Clear();
            var orderedCases = new List<TestProjectPackageRow>();
            var visitedFolders = new HashSet<Guid>();
            void Visit(Guid? parent, ICollection<object> children)
            {
                foreach (var node in SortedSiblings(parent))
                {
                    if (node is TestProjectFolderRow folder)
                    {
                        if (!visitedFolders.Add(folder.FolderId))
                            continue; // Validate() rejects cyclic folders.
                        children.Add(folder);
                        Visit(folder.FolderId, folder.Children);
                    }
                    else if (node is TestProjectPackageRow row)
                    {
                        children.Add(row);
                        orderedCases.Add(row);
                    }
                }
            }
            Visit(null, TreeRoots);
            for (var i = 0; i < orderedCases.Count; i++)
            {
                var current = Packages.IndexOf(orderedCases[i]);
                if (current != i) Packages.Move(current, i);
            }
            Renumber();
            var targetId = TargetFolder?.FolderId;
            FolderChoices.Clear();
            FolderChoices.Add(new(null, "工程根目录"));
            void AddChoices(Guid? parent, int depth)
            {
                foreach (var folder in SortedSiblings(parent).OfType<TestProjectFolderRow>())
                {
                    FolderChoices.Add(new(folder.FolderId,
                        new string('　', Math.Min(depth, 12)) + folder.Name));
                    AddChoices(folder.FolderId, depth + 1);
                }
            }
            AddChoices(null, 0);
            TargetFolder = FolderChoices.FirstOrDefault(x => x.FolderId == targetId)
                ?? FolderChoices[0];
            RaisePropertyChanged(nameof(SelectionSummary));
            RaisePropertyChanged(nameof(TotalCount));
        }
        finally { _rebuildingTree = false; }
    }

    public void SelectTreeNode(object? selected)
    {
        if (selected is TestProjectFolderRow folder)
        {
            SelectedFolder = folder;
            SelectedPackage = null;
        }
        else if (selected is TestProjectPackageRow row)
        {
            SelectedPackage = row;
            SelectedFolder = Folders.FirstOrDefault(x => x.FolderId == row.FolderId);
        }
    }

    private void AddFolder()
    {
        if (IsBusy) return;
        var parent = SelectedFolder?.FolderId;
        var name = "新建分类";
        var suffix = 2;
        while (Folders.Any(x => x.ParentFolderId == parent &&
                x.Name.Equals(name, StringComparison.OrdinalIgnoreCase)))
            name = "新建分类 " + suffix++;
        var folder = new TestProjectFolderRow(new TestProjectFolder(Guid.NewGuid(),
            parent, name, NextPosition(parent)));
        folder.PropertyChanged += FolderChanged;
        Folders.Add(folder);
        SelectedFolder = folder;
        SelectedPackage = null;
        RebuildTree();
        RefreshCommands();
        StatusMessage = "已新建分类。可直接修改目录名称，变更自动保存。";
    }

    private void DeleteFolder()
    {
        if (IsBusy || SelectedFolder is not { } folder) return;
        if (Packages.Any(x => x.FolderId == folder.FolderId) ||
            Folders.Any(x => x.ParentFolderId == folder.FolderId))
        {
            StatusMessage = "请先移走目录内的用例和子目录；不会自动删除测试用例。";
            return;
        }
        folder.PropertyChanged -= FolderChanged;
        Folders.Remove(folder);
        SelectedFolder = Folders.FirstOrDefault(x => x.FolderId == folder.ParentFolderId);
        RebuildTree();
        RefreshCommands();
    }

    private void MoveFolder(int direction)
    {
        if (IsBusy || SelectedFolder is not { } folder) return;
        var parent = folder.ParentFolderId;
        NormalizeSiblingPositions(parent);
        var siblings = SortedSiblings(parent).ToArray();
        var index = Array.IndexOf(siblings, folder);
        var target = index + direction;
        if (target < 0 || target >= siblings.Length) return;
        _rebuildingTree = true;
        try
        {
            folder.Position = target;
            if (siblings[target] is TestProjectFolderRow other) other.Position = index;
            else ((TestProjectPackageRow)siblings[target]).Position = index;
        }
        finally { _rebuildingTree = false; }
        RebuildTree();
        RefreshCommands();
    }

    private void MoveCaseToFolder()
    {
        if (IsBusy || SelectedPackage is not { } row ||
            TargetFolder is not { } target) return;
        if (row.FolderId == target.FolderId) return;
        var position = NextPosition(target.FolderId);
        _rebuildingTree = true;
        try { row.FolderId = target.FolderId; row.Position = position; }
        finally { _rebuildingTree = false; }
        SelectedFolder = Folders.FirstOrDefault(f => f.FolderId == target.FolderId);
        RebuildTree();
        RefreshCommands();
        StatusMessage = "已将用例加入所选分类，正式检测顺序同步更新。";
    }

    private void MoveFolderToParent()
    {
        if (IsBusy || SelectedFolder is not { } folder ||
            TargetFolder is not { } destination) return;
        var target = destination.FolderId;
        if (folder.ParentFolderId == target) return;
        // Verify before reparenting: the authoring tree cannot contain a cycle.
        var ancestor = target;
        while (ancestor is { } id)
        {
            if (id == folder.FolderId)
            {
                StatusMessage = "不能把目录移入自己的子目录。";
                return;
            }
            ancestor = Folders.FirstOrDefault(x => x.FolderId == id)?.ParentFolderId;
        }
        var pos = NextPosition(target);
        _rebuildingTree = true;
        try { folder.ParentFolderId = target; folder.Position = pos; }
        finally { _rebuildingTree = false; }
        RebuildTree();
        RefreshCommands();
        StatusMessage = "分类目录已移动；包含的所有测试用例随目录一起调整执行顺序。";
    }
    private void SetSelection(bool select)
    {
        if (_selection is not null)
        {
            _selection.SetAll(_session.AssetId.Value, Packages.Select(x => x.ItemId), select);
        }
        else
        {
            _syncingRunSelection = true;
            try { foreach (var row in Packages) row.RunSelected = select; }
            finally { _syncingRunSelection = false; }
            NotifyRunSelectionChanged();
        }
        StatusMessage = select ? "已选择本项目所有用例，仅影响本次检查。" :
            "已清空本次检查选择；工程默认未修改。";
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
            StatusMessage = "测试执行服务尚未就绪，请重新打开工程调试程序。";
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
            StatusMessage = "请先连接 USB 主控，再运行选中的用例。";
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
                throw new InvalidDataException("TEST 顺序已发生变化，请重新打开并检查。");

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
            StatusMessage = "运行前检查未通过：" + ex.Message;
        }
        finally
        {
            IsBusy = false;
            RunSelectedCommand.RaiseCanExecuteChanged();
        }
    }

    private void StopSelected()
    {
        // This button stops only the TEST interpreter. It does NOT mean
        // "stop autonomous CAN" or "reset all equipment". The dedicated
        // MCU CAN STOP control and authored CanStopPeriodic remain available.
        _batchCancellation?.Cancel();
        _realTest?.RequestStop();
        StatusMessage = "已请求停止本次 TEST 执行；主控周期 CAN 和 KEY/IGN 状态不自动复位。";
    }

    /// <summary>Engineer RunSelected is a temporary ordered scope. All
    /// selected functional TEST cases share one real physical grant and CAN
    /// sender set, with each case retaining its own RunId/CaseAttempt/RECORD.
    /// A solitary explicit FLASH debug case stays isolated under its original
    /// destructive authorization; FLASH cannot be mixed with a continuous
    /// functional batch.</summary>
    private async Task RunSelectedAsync()
    {
        if (_realTest is null || _hardware is null) return;
        if (IsBusy)
        {
            var saving = _saveCompletion?.Task;
            if (saving is null || !await saving || IsBusy) return;
        }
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
        RaisePropertyChanged(nameof(HasProjectRun));
        PeriodicStatus = "周期 CAN：正在准备实际执行…";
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
            _activeProjectSession = activeProjectRun;
            await RefreshPeriodicStatusAsync();
            _periodicStatusTimer.Start();
            BatchResults.Add("主控板自主周期 CAN：正常用例结束不停止，只有显式 STOP / 到时 / USB 断开才停止。");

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
                    throw new IOException("TEST 内容在准备后发生变化，请重新检查：" + item.Entry.DisplayName);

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
                    var board = await _hardware.ReadMcuBroadcastAsync(token);
                    BatchResults.Add(board.Running
                        ? "主控 MCU 周期 CAN：运行 " + board.Frames.Count + " 条 · " +
                          string.Join("；", board.Frames.Take(6).Select(x =>
                              "0x" + x.Id.ToString("X") + " / " + x.PeriodMs + "ms"))
                        : "主控 MCU 周期 CAN：停止/空表");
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
                ? "所选用例执行结束，存在不通过项目，请查看结果"
                : "所选用例运行结束，结果已保存";
        }
        catch (OperationCanceledException)
        {
            StatusMessage = "批次已取消。已运行的用例报告保留，剩余用例未执行。";
        }
        catch (Exception error)
        {
            BatchResults.Add("中止于第 " + index + " 个用例：" + error.Message);
            StatusMessage = "测试已中断，请查看失败用例及设备状态。";
        }
        finally
        {
            _periodicStatusTimer.Stop();
            _activeProjectSession = null;
            if (shared is not null)
            {
                try { await shared.DisposeAsync(); }
                catch (Exception cleanupError)
                {
                    BatchResults.Add("项目周期发送/物理授权收尾失败：" +
                        cleanupError.Message);
                    StatusMessage = "设备收尾异常，状态未确认，请核对硬件与记录。";
                }
            }
            _batchCancellation?.Dispose();
            _batchCancellation = null;
            RaisePropertyChanged(nameof(HasProjectRun));
            PeriodicStatus = "测试结束，周期发送保持当前状态";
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
        if (_disposed) return;
        _ = SynchronizeSavedRevisionAsync();
        RefreshAvailable();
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

    private readonly Dictionary<Guid, (int Revision, string Sha, string Count)> _stepCountCache = new();
    private long _stepCountRefreshGeneration;

    private async Task RefreshStepCountsAsync()
    {
        var generation = ++_stepCountRefreshGeneration;
        var current = _workspace.Current;
        if (_disposed || current is null || current.Definition.Id != _session.ProjectId ||
            !string.Equals(current.ManifestPath, _session.ManifestPath,
                StringComparison.OrdinalIgnoreCase)) return;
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
                if (_stepCountCache.TryGetValue(asset.Id.Value, out var cached) &&
                    cached.Revision == asset.Revision &&
                    string.Equals(cached.Sha, asset.Sha256, StringComparison.OrdinalIgnoreCase))
                {
                    row.StepCountLabel = cached.Count;
                    continue;
                }
                var document = await _workspace.OpenTestEditorAsync(AssetId.Create(row.AssetId));
                if (_disposed || generation != _stepCountRefreshGeneration ||
                    !ReferenceEquals(current, _workspace.Current)) return;
                if (!Packages.Contains(row)) continue;
                if (document.AssetRevision != asset.Revision ||
                    !string.Equals(document.FileHash, asset.Sha256, StringComparison.OrdinalIgnoreCase))
                {
                    row.StepCountLabel = "文件已变化";
                    continue;
                }
                var count = document.Document.Walk().Count().ToString();
                _stepCountCache[asset.Id.Value] = (asset.Revision, asset.Sha256, count);
                row.StepCountLabel = count;
            }
            catch (Exception error) when (error is IOException or InvalidDataException or
                                          ArgumentException or UnauthorizedAccessException or
                                          AutoTest.Projects.Project.ProjectDataException)
            {
                if (_disposed || generation != _stepCountRefreshGeneration ||
                    !ReferenceEquals(current, _workspace.Current)) return;
                if (Packages.Contains(row)) row.StepCountLabel = "读取失败";
            }
        }
    }

    private void RefreshAvailable()
    {
        if (_disposed) return;
        var assets = _workspace.Current?.Definition.Assets
            .Where(x => x.Kind == ProjectWorkspaceService.TestProgramKind)
            .OrderBy(x => x.Name, StringComparer.CurrentCultureIgnoreCase)
            .ToArray() ?? Array.Empty<AssetEntry>();
        // A manifest save unrelated to available cases must not reset the
        // selection, collection or the user's keyboard/dropdown interaction.
        if (AvailablePackages.Select(x => x.Asset).SequenceEqual(assets)) return;
        var selectedId = SelectedAvailable?.Asset.Id;
        AvailablePackages.Clear();
        foreach (var asset in assets)
            AvailablePackages.Add(new TestProjectPackageChoice(asset));
        SelectedAvailable = AvailablePackages.FirstOrDefault(x => x.Asset.Id == selectedId)
            ?? AvailablePackages.FirstOrDefault();
    }

    private TestProjectDocument Compose() =>
        new(TestProjectDocument.CurrentSchema, _session.Document.Id, (Name ?? "").Trim(),
            Packages.Select(x => x.ToEntry()).ToList())
        {
            Folders = Folders.Select(x => x.ToFolder()).ToList()
        };

    private void Add()
    {
        if (SelectedAvailable is not { } choice || IsBusy) return;
        var asset = choice.Asset;
        var parent = SelectedFolder?.FolderId;
        var row = new TestProjectPackageRow(new TestProjectEntry(
            Guid.NewGuid(), asset.Id.Value, asset.Name, parent, NextPosition(parent)));
        if (_selection is not null)
            row.RunSelected = _selection.Get(_session.AssetId.Value, row.ItemId, true).IsSelected;
        row.PropertyChanged += RowChanged;
        Packages.Add(row);
        RebuildTree();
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
        RebuildTree();
        RaisePropertyChanged(nameof(SelectedCount));
        RaisePropertyChanged(nameof(TotalCount));
        RaisePropertyChanged(nameof(SelectionSummary));
        SelectedPackage = Packages.Count == 0 ? null : Packages[Math.Min(index, Packages.Count - 1)];
        RefreshCommands();
        PackageRowsChanged?.Invoke();
    }
    private bool CanMove(int direction)
    {
        if (IsBusy || SelectedPackage is not { } row) return false;
        var siblings = SortedSiblings(row.FolderId).ToArray();
        var index = Array.IndexOf(siblings, row);
        return index >= 0 && index + direction >= 0 &&
            index + direction < siblings.Length;
    }
    private void Move(int direction)
    {
        if (!CanMove(direction) || SelectedPackage is not { } row) return;
        NormalizeSiblingPositions(row.FolderId);
        var siblings = SortedSiblings(row.FolderId).ToArray();
        var index = Array.IndexOf(siblings, row);
        var target = index + direction;
        _rebuildingTree = true;
        try
        {
            row.Position = target;
            if (siblings[target] is TestProjectFolderRow folder) folder.Position = index;
            else ((TestProjectPackageRow)siblings[target]).Position = index;
        }
        finally { _rebuildingTree = false; }
        RebuildTree();
        SelectedPackage = row;
        ResetFrozenSelection();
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
        AddFolderCommand?.RaiseCanExecuteChanged();
        DeleteFolderCommand?.RaiseCanExecuteChanged();
        RenameFolderCommand?.RaiseCanExecuteChanged();
        MoveFolderUpCommand?.RaiseCanExecuteChanged();
        MoveFolderDownCommand?.RaiseCanExecuteChanged();
        MoveCaseToFolderCommand?.RaiseCanExecuteChanged();
        MoveFolderToParentCommand?.RaiseCanExecuteChanged();
        if (!_disposed && !IsBusy && IsDirty)
        {
            _autosaveTimer.Stop();
            _autosaveTimer.Start();
        }
    }
    public bool ConfirmClose() =>
        !IsBusy && (!IsDirty || _dialogs.Confirm("TEST 目录或顺序有未保存修改。确定放弃吗？"));

    public async Task<bool> SaveForCloseAsync()
    {
        if (IsBusy)
        {
            var saving = _saveCompletion?.Task;
            if (saving is null || !await saving || IsBusy) return false;
        }
        if (!IsDirty) return true;
        await SaveAsync();
        return !IsBusy && !IsDirty;
    }

    private async Task SaveAsync(bool silent = false)
    {
        if (_disposed || !IsDirty || IsBusy) return;
        ResetFrozenSelection();
        _autosaveTimer.Stop();
        var completion = new TaskCompletionSource<bool>(
            TaskCreationOptions.RunContinuationsAsynchronously);
        _saveCompletion = completion;
        IsBusy = true;
        var saved = false;
        try
        {
            var submittedName = Name;
            var changed = Compose();
            changed.Validate();
            var selectedItem = SelectedPackage;
            var selectedAvailableId = SelectedAvailable?.Asset.Id;
            _session = await _workspace.SaveTestProjectEditorAsync(_session, changed);
            saved = true;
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
            StatusMessage = "TEST 顺序已保存。";
        }
        catch (Exception error) when (error is IOException or InvalidDataException or
                                      InvalidOperationException or ArgumentException or
                                      AutoTest.Projects.Project.ProjectDataException)
        {
            StatusMessage = "保存测试项目失败：" + error.Message;
            if (!silent) _dialogs.ShowError(StatusMessage);
        }
        finally
        {
            _saveCompletion = null;
            IsBusy = false;
            // RefreshCommands may rearm the timer for dirty content. On a
            // failed write keep the draft, but do not retry the same error
            // every 850ms. A subsequent edit or explicit save can retry.
            if (!saved) _autosaveTimer.Stop();
            completion.TrySetResult(saved);
        }
    }
    public async Task SynchronizeSavedRevisionAsync()
    {
        if (_disposed) return;
        var current = _workspace.Current;
        var asset = current?.Definition.Assets.FirstOrDefault(a => a.Id == _session.AssetId);
        if (IsBusy || asset is null || current!.Definition.Id != _session.ProjectId ||
            asset.Revision == _session.AssetRevision) return;
        if (IsDirty)
        {
            StatusMessage = "测试用例已更新，请检查当前 TEST 顺序并保存。";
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
    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        _autosaveTimer.Stop();
        _periodicStatusTimer.Stop();
        ++_stepCountRefreshGeneration;
        if (_selection is not null) _selection.Changed -= OnNavigationSelectionChanged;
        foreach (var folder in Folders) folder.PropertyChanged -= FolderChanged;
        foreach (var row in Packages) row.PropertyChanged -= RowChanged;
        PackageRowsChanged = null;
        OpenPackageRequested = null;
        CreateNewPackageRequested = null;
        _stepCountCache.Clear();
    }

}
