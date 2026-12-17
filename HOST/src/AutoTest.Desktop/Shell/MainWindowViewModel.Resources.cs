using System.Collections.ObjectModel;
using System.IO;
using AutoTest.Desktop.Projects;
using AutoTest.Desktop.Dbc;
using AutoTest.Specialists.Flash;
using AutoTest.Specialists.Wave;
using Prism.Commands;

namespace AutoTest.Desktop.Shell;

/// <summary>
/// One ECU project, four meaningful content types. This is a projection of the
/// actual engineering model, NOT a second asset store/recipe or execution engine.
/// File-oriented DBC, capture-oriented waveform standards, TEST-oriented flows
/// and native FLASH parameters each open their own real specialist environment.
/// </summary>
public sealed partial class MainWindowViewModel
{
    public DelegateCommand OpenEngineeringResourcesCommand { get; private set; } = null!;
    public DelegateCommand OpenResourceLibraryCommand { get; private set; } = null!;
    public DelegateCommand RefreshEngineeringResourcesCommand { get; private set; } = null!;
    public DelegateCommand NewEngineeringDbcCommand { get; private set; } = null!;
    public DelegateCommand<ResourceTreeNode> OpenEngineeringFlowCommand { get; private set; } = null!;

    public ObservableCollection<WaveStandardGroup> EngineeringWaveStandards { get; } = new();
    private string _engineeringWaveStatus = "打开工程后查看标准波形";
    private string _engineeringFlashStatus = "打开工程后查看烧录设置";

    public bool CanCreateEngineeringDbc => _workspace.Current is { } project &&
        project.Definition.Assets.All(a => a.Kind != ProjectWorkspaceService.DbcKind);

    public string EngineeringDbcName
    {
        get
        {
            var dbc = _workspace.Current?.Definition.Assets
                .Where(a => a.Kind == ProjectWorkspaceService.DbcKind).ToArray();
            return dbc?.Length switch
            {
                0 => "尚未选择 DBC",
                1 => dbc[0].Name + ".dbc",
                > 1 => "当前工程包含多份 DBC，请保留一份",
                _ => "尚未打开工程"
            };
        }
    }

    public string EngineeringDbcDescription => _workspace.Current is null
        ? "未打开工程" : "已绑定当前工程";

    public string EngineeringWaveStatus
    {
        get => _engineeringWaveStatus;
        private set => SetProperty(ref _engineeringWaveStatus, value);
    }

    public string EngineeringFlashStatus
    {
        get => _engineeringFlashStatus;
        private set => SetProperty(ref _engineeringFlashStatus, value);
    }

    public string EngineeringFlowStatus => PublicFlowNodes.Count == 0
        ? "暂无公共流程"
        : "已有 " + PublicFlowNodes.Count + " 个公共流程";

    private string? _lastEngineeringResourcesFingerprint;
    private long _engineeringResourcesRefreshGeneration;

    private static string EngineeringResourcesFingerprint(OpenProjectContext? context)
    {
        if (context is null) return "";
        var assets = context.Definition.Assets.Where(asset =>
            asset.Kind is ProjectWorkspaceService.DbcKind or
                ProjectWorkspaceService.WaveKind or
                ProjectWorkspaceService.WaveSettingsKind or
                ProjectWorkspaceService.FlashSettingsKind);
        return context.Definition.Id + "|" + context.ManifestPath + "|" + string.Join("|",
            assets.OrderBy(a => a.Id.Value).Select(a =>
                a.Id.Value + ":" + a.Revision + ":" + a.Sha256 + ":" + a.Name));
    }

    private void InitializeEngineeringResourceWorkbench()
    {
        OpenEngineeringResourcesCommand = new DelegateCommand(OpenEngineeringResources,
            () => HasProject && !IsBusy);
        OpenResourceLibraryCommand = new DelegateCommand(OpenResourceLibrary);
        RefreshEngineeringResourcesCommand =
            new DelegateCommand(async () => await RefreshEngineeringResourcesAsync());
        NewEngineeringDbcCommand = new DelegateCommand(async () =>
            await CreateDbcForProjectAsync(), () => HasProject && !IsBusy &&
                CanCreateEngineeringDbc);
        OpenEngineeringFlowCommand = new DelegateCommand<ResourceTreeNode>(
            async node =>
            {
                if (node?.Asset?.Kind != ProjectWorkspaceService.PublicFlowKind) return;
                SelectResource(node);
                await OpenSelectedPublicFlowAsync();
            });
    }

    /// <summary>
    /// Called by the ONE main-window workspace event owner on the WPF
    /// dispatcher. Do not install a second un-marshalled CurrentChanged
    /// listener that mutates commands and collections from worker threads.
    /// </summary>
    private void RefreshEngineeringResourceWorkspaceState()
    {
        // Public-flow count belongs to the resource tree, not the disk I/O
        // fingerprint of WAVE/FLASH/DBC.
        RaisePropertyChanged(nameof(EngineeringFlowStatus));
        var fingerprint = EngineeringResourcesFingerprint(_workspace.Current);
        if (string.Equals(fingerprint, _lastEngineeringResourcesFingerprint,
            StringComparison.Ordinal)) return;
        _lastEngineeringResourcesFingerprint = fingerprint;
        RaisePropertyChanged(nameof(EngineeringDbcName));
        RaisePropertyChanged(nameof(CanCreateEngineeringDbc));
        RaisePropertyChanged(nameof(EngineeringDbcDescription));
        RaisePropertyChanged(nameof(EngineeringFlowStatus));
        OpenEngineeringResourcesCommand.RaiseCanExecuteChanged();
        NewEngineeringDbcCommand.RaiseCanExecuteChanged();
        // Resource changes update only the corresponding specialist panel;
        // current TEST editor selection and live CAN monitor are independent.
        _ = RefreshEngineeringResourcesAsync();
    }

    private void OpenEngineeringResources()
    {
        if (_workspace.Current is null || IsBusy) return;
        _ = RefreshEngineeringResourcesAsync();
        ActivateEditor("engineering-resources",
            new EngineeringResourcesView { DataContext = this },
            "工程资源", () => true);
    }

    private void OpenResourceLibrary()
    {
        ActivateEditor("resource-library",
            new ResourceLibraryView(_workspace, OpenLibraryDbcAsync,
                OnLibraryResourcesChangedAsync),
            "资源库", () => true);
    }

    private async Task OnLibraryResourcesChangedAsync()
    {
        await RefreshEngineeringResourcesAsync();
        QueueEngineeringSetupRefresh();
    }

    private async Task OpenLibraryDbcAsync(string path)
    {
        if (_closeGuardActive || IsBusy) return;
        var full = Path.GetFullPath(path);
        if (!full.EndsWith(".dbc", StringComparison.OrdinalIgnoreCase))
            throw new InvalidDataException("请选择 DBC 文件。");
        var existing = _dbcToolWindows.Values.FirstOrDefault(x =>
            string.Equals(x.Editor.FilePath, full, StringComparison.OrdinalIgnoreCase));
        if (existing.Window is { IsVisible: true })
        {
            existing.Window.Activate();
            return;
        }
        var loaded = await AutoTest.Projects.Dbc.Editing.DbcDocumentStore.OpenAsync(full);
        var editor = DbcWorkbenchViewModel.ForIndependentFile(
            _dbcDialogs, loaded.Document, loaded.Receipt);
        ShowDbcWindowCore(Guid.NewGuid(), Path.GetFileName(full), editor);
    }

    private async Task RefreshEngineeringResourcesAsync()
    {
        var uiDispatcher = System.Windows.Application.Current?.Dispatcher;
        if (uiDispatcher is not null && !uiDispatcher.CheckAccess())
        {
            // The refresh can originate from background scanner/project I/O.
            // Reenter on the UI dispatcher before any WPF binding is changed.
            await await uiDispatcher.InvokeAsync(() => RefreshEngineeringResourcesAsync());
            return;
        }
        var project = _workspace.Current;
        var fingerprint = EngineeringResourcesFingerprint(project);
        var generation = ++_engineeringResourcesRefreshGeneration;
        _lastEngineeringResourcesFingerprint = fingerprint;
        bool IsCurrentRefresh() => generation == _engineeringResourcesRefreshGeneration &&
            string.Equals(fingerprint, EngineeringResourcesFingerprint(_workspace.Current),
                StringComparison.Ordinal);
        if (project is null)
        {
            EngineeringWaveStandards.Clear();
            EngineeringWaveStatus = "未打开工程";
            EngineeringFlashStatus = "未打开工程";
            return;
        }

        var root = project.RootDirectory;
        // Independent resources must fail independently. A broken FLASH
        // profile must not hide valid standard waveforms, or vice versa.
        try
        {
            var standards = await Task.Run(() =>
                new WaveReferenceCatalog(ProjectWavePaths.References(root))
                    .ListStandards().ToArray());
            if (!IsCurrentRefresh()) return;
            EngineeringWaveStandards.Clear();
            foreach (var standard in standards)
                EngineeringWaveStandards.Add(standard);
            EngineeringWaveStatus = standards.Length == 0
                ? "尚无标准波形"
                : standards.Length + " 项标准波形";
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or
            InvalidDataException or FormatException or ArgumentException or
            System.Text.Json.JsonException)
        {
            if (!IsCurrentRefresh()) return;
            EngineeringWaveStandards.Clear();
            EngineeringWaveStatus = "标准波形读取失败：" + ex.Message;
        }

        try
        {
            var flash = await NativeFlashProfileStore.LoadAsync(root);
            if (!IsCurrentRefresh()) return;
            EngineeringFlashStatus = flash is null
                ? "尚未设置 HEX 与烧录参数"
                : flash.Profile.FirmwareRelativePath is null
                    ? "烧录参数已保存，尚未选择 HEX"
                    : flash.Profile.GetFirmwareDisplayLabel() +
                      " · ECU CAN " + flash.Profile.EcuCanKbps + " kbit/s";
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or
            InvalidDataException or FormatException or ArgumentException or
            System.Text.Json.JsonException)
        {
            if (!IsCurrentRefresh()) return;
            EngineeringFlashStatus = "烧录参数读取失败：" + ex.Message;
        }
        RaisePropertyChanged(nameof(EngineeringDbcName));
        RaisePropertyChanged(nameof(CanCreateEngineeringDbc));
        NewEngineeringDbcCommand.RaiseCanExecuteChanged();
        RaisePropertyChanged(nameof(EngineeringFlowStatus));
    }
}
