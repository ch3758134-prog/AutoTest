using System.IO;
using System.Collections.ObjectModel;
using AutoTest.Desktop.Testing;
using AutoTest.Desktop.Projects;
using AutoTest.FlashLab.Programming;
using AutoTest.Projects.Project;
using Prism.Commands;

namespace AutoTest.Desktop.Shell;

/// <summary>
/// Engineer's single project workflow overview. Readiness is derived from the
/// canonical project, native published flash and local station; this file does
/// not store another recipe, TEST selection or scanner-to-flash mapping.
/// </summary>
public sealed partial class MainWindowViewModel
{
    // Coalesce rapid TEST/DBC autosaves into one engineering readiness refresh.
    // Readiness is still recalculated when opening the project overview.
    private readonly System.Windows.Threading.DispatcherTimer _setupRefreshDebounce =
        new() { Interval = TimeSpan.FromMilliseconds(400) };

    private void QueueEngineeringSetupRefresh()
    {
        _setupRefreshDebounce.Stop();
        _setupRefreshDebounce.Start();
    }

    private int _setupRefreshId;
    private string _setupModelStatus = "尚未检查";
    private string _setupTestStatus = "尚未检查";
    private string _setupTestIssueDetails = "请先打开 ECU 工程并进行资源预检。";
    public ObservableCollection<ResourceDependencyGroup> SetupDependencyGroups { get; } = new();
    public int SetupRootCauseCount => SetupDependencyGroups.Count;
    public string SetupDependencySummary => SetupRootCauseCount == 0
        ? "未发现资源引用问题"
        : "发现 " + SetupRootCauseCount + " 组资源问题";
    private string _setupScanStatus = "尚未检查";
    private string _setupFlashStatus = "尚未检查";
    private string _setupStationStatus = "尚未检查";
    private string _setupOverallStatus = "工程和工位尚未核对。";
    public async Task OpenDependencyGroupAsync(ResourceDependencyGroup group)
    {
        if (_workspace.Current is null) return;
        if (group.InvocationId is Guid invocation)
        {
            await OpenFirstAssetAsync(ProjectWorkspaceService.TestProjectKind,
                CreateTestProjectAsync);
            if (ActiveEditorTab?.Editor is TestProjectWorkbenchViewModel project &&
                project.FocusInvocation(invocation))
            {
                StatusMessage = "已定位受影响的 TEST 调用实例。请检查对应定义、引用版本和步骤映射：" +
                    group.Title;
                return;
            }
        }
        if (group.ResourceId is Guid resource)
        {
            var asset = _workspace.Current.Definition.Assets.FirstOrDefault(x =>
                x.Id.Value == resource);
            if (asset is not null && asset.Kind != ProjectWorkspaceService.TestProjectKind)
            {
                SelectAsset(asset.Id);
                await OpenSelectedResourceAsync();
                StatusMessage = "已定位原始资源；请核对资产内容及受影响调用后再明确采用修订。";
                return;
            }
        }
        await OpenFirstAssetAsync(ProjectWorkspaceService.TestProjectKind,
            CreateTestProjectAsync);
        StatusMessage = "已打开正式 TEST 项目；此问题需在工程中核对：" + group.Title;
    }

    public DelegateCommand RefreshEngineeringSetupCommand { get; private set; } = null!;
    public DelegateCommand ReadEngineeringClampGpioCommand { get; private set; } = null!;
    public DelegateCommand EngineeringClamp1PressCommand { get; private set; } = null!;
    public DelegateCommand EngineeringClamp1ReleaseCommand { get; private set; } = null!;
    public DelegateCommand EngineeringClamp2PressCommand { get; private set; } = null!;
    public DelegateCommand EngineeringClamp2ReleaseCommand { get; private set; } = null!;
    public DelegateCommand EngineeringIgnOnCommand { get; private set; } = null!;
    public DelegateCommand EngineeringIgnOffCommand { get; private set; } = null!;
    private int _engineeringOperationBusy;

    /// <summary>
    /// Real, one-shot engineering verification using exactly the same manual
    /// device calls as the existing bench. This NEVER saves a production
    /// fixture procedure or grants a TEST run authorization.
    /// </summary>
    private async Task RunEngineeringClampAsync(byte clamp, bool press)
    {
        if (System.Threading.Interlocked.Exchange(ref _engineeringOperationBusy, 1) != 0)
            return;
        try
        {
            if (!_hardware.IsConnected)
                throw new IOException("主控 USB 未连接。");
            if (!_hardware.HasV02GpioContract)
                throw new InvalidOperationException(
                    "当前主控未确认夹具协议，禁止向电磁阀发送动作。");
            var consent = "AUTHORIZE CLAMP " + clamp + (press ? " PRESS" : " RELEASE");
            await _hardware.SendManualClampAsync(clamp, press, consent);
            EngineeringClampReadback = "夹具" + clamp + " 已向主控请求" +
                (press ? "压紧" : "释放") + "，USB ACK 已返回；正在读取 MCU GPIO。";
            await ReadEngineeringClampGpioAsync();
        }
        catch (Exception error) when (error is IOException or InvalidOperationException or
            InvalidDataException or TimeoutException or UnauthorizedAccessException)
        {
            EngineeringClampReadback = "夹具" + clamp + " 实体操作未确认，实际状态 UNKNOWN：" +
                error.Message;
        }
        finally { System.Threading.Interlocked.Exchange(ref _engineeringOperationBusy, 0); }
    }

    private async Task RunEngineeringIgnAsync(bool on)
    {
        if (System.Threading.Interlocked.Exchange(ref _engineeringOperationBusy, 1) != 0)
            return;
        try
        {
            if (!_hardware.IsConnected)
                throw new IOException("主控 USB 未连接。");
            await _hardware.SendManualIgnAsync(on,
                "AUTHORIZE IGN " + (on ? "ON" : "OFF"));
            var level = await _hardware.ReadIgnLevelAsync();
            EngineeringClampReadback = "IGN " + (on ? "ON" : "OFF") +
                " 请求已由主控 ACK；MCU GPIO 回读为 " +
                (level ? "HIGH" : "LOW") +
                "。不代表 ECU 的 IGN 引脚实测电压。";
        }
        catch (Exception error) when (error is IOException or InvalidOperationException or
            InvalidDataException or TimeoutException or UnauthorizedAccessException)
        {
            EngineeringClampReadback = "IGN 请求状态 UNKNOWN：" + error.Message;
        }
        finally { System.Threading.Interlocked.Exchange(ref _engineeringOperationBusy, 0); }
    }

    private string _engineeringClampReadback = "尚未在本次工位会话读取夹具 MCU GPIO。";
    public string EngineeringClampReadback
    {
        get => _engineeringClampReadback;
        private set => SetProperty(ref _engineeringClampReadback, value);
    }

    private async Task ReadEngineeringClampGpioAsync()
    {
        if (!_hardware.IsConnected)
        {
            EngineeringClampReadback = "USB 主控未连接；没有读取任何 GPIO。";
            return;
        }
        if (!_hardware.HasV02GpioContract)
        {
            EngineeringClampReadback =
                "主控尚未确认夹具协议版本；不发送夹具读取或控制命令。";
            return;
        }
        try
        {
            var value = await _hardware.ReadClampLevelsAsync();
            EngineeringClampReadback = "本次真实 MCU GPIO 回读：" +
                "夹具1=" + ((value & 1) != 0 ? "HIGH" : "LOW") +
                "；夹具2=" + ((value & 2) != 0 ? "HIGH" : "LOW") +
                "。这不是机械到位信号，不能宣告工位就绪。";
        }
        catch (Exception error) when (error is IOException or InvalidOperationException or
            InvalidDataException or TimeoutException or UnauthorizedAccessException)
        {
            EngineeringClampReadback = "读取失败，实际夹具状态 UNKNOWN：" + error.Message;
        }
    }


    public string SetupModelStatus => _setupModelStatus;
    public string SetupTestStatus => _setupTestStatus;
    /// <summary>Exact authoring resource blockers returned by the one
    /// canonical TEST resolver. Diagnostic only: never creates an alternate
    /// test plan or changes physical execution permissions.</summary>
    public string SetupTestIssueDetails => _setupTestIssueDetails;
    private string _setupResourcesStatus = "未打开工程";
    public string SetupResourcesStatus => _setupResourcesStatus;
    public string SetupScanStatus => _setupScanStatus;
    public string SetupFlashStatus => _setupFlashStatus;
    public string SetupStationStatus => _setupStationStatus;
    public string SetupOverallStatus => _setupOverallStatus;

    private void UpdateSetupStatuses(string model, string test, string scan,
        string flash, string station, string overall)
    {
        _setupModelStatus = model;
        _setupTestStatus = test;
        _setupScanStatus = scan;
        _setupFlashStatus = flash;
        _setupStationStatus = station;
        _setupOverallStatus = overall;
        RaisePropertyChanged(nameof(SetupModelStatus));
        RaisePropertyChanged(nameof(SetupTestStatus));
        RaisePropertyChanged(nameof(SetupResourcesStatus));
        RaisePropertyChanged(nameof(SetupScanStatus));
        RaisePropertyChanged(nameof(SetupFlashStatus));
        RaisePropertyChanged(nameof(SetupStationStatus));
        RaisePropertyChanged(nameof(SetupOverallStatus));
    }

    public async Task RefreshEngineeringSetupAsync()
    {
        var uiDispatcher = System.Windows.Application.Current?.Dispatcher;
        if (uiDispatcher is not null && !uiDispatcher.CheckAccess())
        {
            await await uiDispatcher.InvokeAsync(() => RefreshEngineeringSetupAsync());
            return;
        }
        var version = ++_setupRefreshId;
        var project = _workspace.Current;
        if (project is null)
        {
            _setupResourcesStatus = "未打开工程";
            _setupTestIssueDetails = "请先打开 ECU 工程。";
            RaisePropertyChanged(nameof(SetupTestIssueDetails));
            SetupDependencyGroups.Clear();
            RaisePropertyChanged(nameof(SetupRootCauseCount));
            RaisePropertyChanged(nameof(SetupDependencySummary));
            UpdateSetupStatuses("请先打开 ECU 工程", "未打开工程",
                "等待工程", "等待工程", "待连接",
                "打开或新建工程后开始配置。");
            return;
        }
        // Never claim a live result based on a resource file or USB ACK.
        var model = string.IsNullOrWhiteSpace(project.Definition.EcuModelCode)
            ? "尚未设置产品型号代码"
            : "当前工程型号：" + project.Definition.EcuModelCode;
        var test = "正在检查测试资源…";
        var testDetails = "正在检查资源引用。";
        var resources = "正在读取工程资源…";
        IReadOnlyList<ResourceDependencyGroup> problemGroups =
            Array.Empty<ResourceDependencyGroup>();
        var scan = "正在检查生产工程登记…";
        var flash = "正在读取烧录配置…";
        var station = _hardware.IsConnected
            ? "主控已连接"
            : "主控未连接";
        var productionPin = "当前保存的 ECU 工程可以直接用于生产检测";
        UpdateSetupStatuses(model, test, scan, flash, station,
            "正在检查工程…");

        try
        {
            try
            {
                var snapshot = await AutomaticTestResourceContract.ResolveAsync(project);
                problemGroups = snapshot.DependencyGroups;
                testDetails = snapshot.Issues.Count == 0
                    ? "TEST 资源引用完整"
                    : string.Join(Environment.NewLine,
                        snapshot.Issues.Select((issue, i) => $"{i + 1}. {issue}"));
                test = snapshot.CanExecute
                    ? snapshot.Cases.Count + " 个用例 · 资源完整"
                    : snapshot.Cases.Count + " 个用例 · " +
                      snapshot.Issues.Count + " 项资源问题";
            }
            catch (Exception error) when (error is IOException or InvalidDataException or
                ProjectDataException or ArgumentException or FormatException or
                UnauthorizedAccessException or NotSupportedException)
            {
                test = "TEST 项目需要处理：" + error.Message;
                testDetails = "当前测试顺序暂时无法读取：" + error.Message;
            }

            try
            {
                var overview = await ProjectResourceOverviewReader.ReadAsync(
                    project.Definition, project.ManifestPath);
                resources = overview.EngineeringSummary;
            }
            catch (Exception error) when (error is IOException or InvalidDataException or
                UnauthorizedAccessException or ArgumentException or FormatException or
                System.Text.Json.JsonException)
            {
                resources = "工程资源读取失败：" + error.Message;
            }

            try
            {
                // 工位保存工程 ProjectId 与路径；型号及客户归工程本身。
                var projects = await _stationProjects.ListAsync();
                scan = "生产端已登记 " + projects.Count + " 个 ECU 工程";
            }
            catch (Exception error) when (error is IOException or InvalidDataException or
                UnauthorizedAccessException or ArgumentException or FormatException or
                System.Text.Json.JsonException)
            {
                scan = "工位扫码对应关系无法读取：" + error.Message;
            }

            try
            {
                var saved = await NativeFlashProfileStore.LoadAsync(project.RootDirectory);
                if (saved is null)
                    flash = "尚未配置烧录参数";
                else if (!string.Equals(saved.Profile.EcuModelCode,
                    project.Definition.EcuModelCode, StringComparison.Ordinal))
                    flash = "烧录型号与工程不符，不能正式运行";
                else
                {
                    var draftJob = await Task.Run(() =>
                        NativeFlashJobBuilder.Freeze(saved.Profile, project.RootDirectory));
                    flash = "烧录配置与固件已就绪";
                }
            }
            catch (Exception error) when (error is IOException or InvalidDataException or
                UnauthorizedAccessException or ArgumentException or FormatException or
                NotSupportedException or System.Text.Json.JsonException)
            {
                flash = "烧录配置需要检查：" + error.Message;
            }

            try
            {
                var projects = await _stationProjects.ListAsync();
                var registered = projects.Any(x =>
                    x.ProjectId == project.Definition.Id.Value);
                var ecuModelCode = project.Definition.EcuModelCode;
                var ecuCustomerCode = project.Definition.CustomerCode;
                productionPin = !registered
                    ? "工程尚未加入生产端"
                    : string.IsNullOrWhiteSpace(ecuModelCode) ||
                      string.IsNullOrWhiteSpace(ecuCustomerCode)
                        ? "请填写产品型号和客户代码"
                        : "已关联生产端 · " + ecuModelCode + " / " + ecuCustomerCode;
            }
            catch (Exception error) when (error is IOException or InvalidDataException or
                UnauthorizedAccessException or ArgumentException or NotSupportedException or
                ProjectDataException or FormatException or System.Text.Json.JsonException)
            {
                productionPin = "工位扫码关系暂时无法读取：" + error.Message;
            }
        }
        finally
        {
            // A previous refresh must not overwrite a newly opened project.
            if (version == _setupRefreshId &&
                string.Equals(project.ManifestPath, _workspace.Current?.ManifestPath,
                    StringComparison.OrdinalIgnoreCase))
            {
                _setupResourcesStatus = resources;
                _setupTestIssueDetails = testDetails;
                RaisePropertyChanged(nameof(SetupTestIssueDetails));
                SetupDependencyGroups.Clear();
                foreach (var group in problemGroups) SetupDependencyGroups.Add(group);
                RaisePropertyChanged(nameof(SetupRootCauseCount));
                RaisePropertyChanged(nameof(SetupDependencySummary));
                UpdateSetupStatuses(model, test, scan, flash, station,
                    productionPin);
            }
        }
    }
}
