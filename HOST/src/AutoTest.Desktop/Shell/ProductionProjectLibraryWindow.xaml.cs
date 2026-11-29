using System.Windows;
using System.Windows.Controls;
using AutoTest.Desktop.Projects;
using AutoTest.Application.Production;
using AutoTest.Projects.Project;
using Microsoft.Win32;

namespace AutoTest.Desktop.Shell;

/// <summary>Admin workbench only. Preview never actuates the station.</summary>
public partial class ProductionProjectLibraryWindow : Window
{
    private readonly ProductionProjectCatalog _catalog;
    private readonly ProjectWorkspaceService _workspace;
    private readonly Func<bool> _canModify;
    private readonly Func<bool> _canExport;
    private readonly Action _configurationChanged;
    private bool _busy;
    private bool _loading;
    private Guid? _shownEngineeringProjectId;
    private string? _preferredPackageSha;
    private IReadOnlyList<InstalledProductionPackage> _loadedPackages =
        Array.Empty<InstalledProductionPackage>();
    private IReadOnlyList<BindingDisplay> _loadedBindings = Array.Empty<BindingDisplay>();

    public sealed record BindingDisplay(
        string Marker, string ProjectName, int ProjectRevision,
        int Revision, string PackageSha256);

    public ProductionProjectLibraryWindow(ProductionProjectCatalog catalog,
        ProjectWorkspaceService workspace, Func<bool> canModify,
        Func<bool> canExport, Action configurationChanged,
        string? preferredPackageSha = null)
    {
        _catalog = catalog;
        _workspace = workspace;
        _canModify = canModify;
        _canExport = canExport;
        _configurationChanged = configurationChanged;
        _preferredPackageSha = preferredPackageSha;
        InitializeComponent();
        ExportButton.Visibility = _canExport() ? Visibility.Visible : Visibility.Collapsed;
        Loaded += async (_, _) => await ReloadAsync();
    }

    /// <summary>Focus the exact immutable version just installed from
    /// the engineering workbench; do not make the user find its SHA manually.</summary>
    public void PreferPackage(string packageSha)
    {
        _preferredPackageSha = packageSha;
        if (SearchBox is not null) SearchBox.Clear();
        _ = ReloadAsync();
    }

    private InstalledProductionPackage? Selection =>
        CatalogTable.SelectedItem as InstalledProductionPackage;

    private void Say(string message) => Status.Text = message;

    private async Task ReloadAsync()
    {
        if (_loading) return;
        _loading = true;
        try
        {
            var packages = await _catalog.ListAsync();
            var bindings = await _catalog.ListBindingsAsync();
            _loadedPackages = packages;
            if (!string.IsNullOrEmpty(_preferredPackageSha) && SearchBox is not null)
                SearchBox.Clear();
            ApplySearchFilter();
            var preferred = packages.FirstOrDefault(p => string.Equals(
                p.PackageSha256, _preferredPackageSha,
                StringComparison.OrdinalIgnoreCase));
            if (preferred is not null)
            {
                CatalogTable.SelectedItem = preferred;
                CatalogTable.ScrollIntoView(preferred);
            }
            else if (CatalogTable.SelectedItem is null && packages.Count == 1)
            {
                CatalogTable.SelectedItem = packages[0];
            }
            _preferredPackageSha = null;
            // A missing catalogue is one clear user task, not an empty
            // full-height DataGrid with a paragraph laid across its cells.
            CatalogTable.Visibility = packages.Count == 0
                ? Visibility.Collapsed : Visibility.Visible;
            EmptyCatalogPanel.Visibility = packages.Count == 0
                ? Visibility.Visible : Visibility.Collapsed;
            // The engineering project exists even before it has an installed
            // production snapshot. Never present it as if there were no project.
            // In production mode _workspace.Current may be the activated,
            // read-only installed snapshot, not the engineer's source project.
            // Never offer an action that takes an already-installed snapshot
            // and presents it as a newly authored ECU engineering project.
            var engineering = _canExport() ? _workspace.Current : null;
            CurrentEngineeringSummary.Text = engineering is null
                ? "未打开开发工程。可以选择一个已保存的工程，或导入跨电脑工程包。"
                : "正在编辑：" + engineering.Definition.Name +
                  "。工程更改会自动保存；只有点击下方按钮才更新生产版本。";
            if (engineering is not null)
            {
                var currentId = engineering.Definition.Id.Value;
                if (_shownEngineeringProjectId != currentId)
                {
                    _shownEngineeringProjectId = currentId;
                    // A marker is its own station routing identity, NOT
                    // inferred from the project's ECU/FLASH model code.
                    // When updating this same ECU project, reuse its already
                    // approved marker instead of forcing users to retype it.
                    CurrentProjectMarkerInput.Text = bindings.FirstOrDefault(x =>
                        packages.Any(p => p.PackageSha256 == x.PackageSha256 &&
                                          p.ProjectId == currentId))?.Marker ?? "";
                }
            }
            else _shownEngineeringProjectId = null;
            var canInstall = engineering is not null && _canModify();
            InstallCurrentAdditionalButton.IsEnabled = canInstall;
            InstallCurrentAdditionalButton.Visibility = engineering is null
                ? Visibility.Collapsed : Visibility.Visible;
            _loadedBindings = bindings.Select(binding =>
            {
                var package = packages.FirstOrDefault(item =>
                    item.PackageSha256 == binding.PackageSha256);
                return new BindingDisplay(binding.Marker,
                    package?.ProjectName ?? "已失效的工程",
                    package?.ProjectRevision ?? 0, binding.Revision,
                    binding.PackageSha256);
            }).ToArray();
            BindingsTable.ItemsSource = _loadedBindings;
            UpdateSelectedProject();
            Say("本机有 " + packages.Count + " 份生产工程版本，" +
                bindings.Count + " 个固定扫码标记。");
        }
        catch (Exception error) when (error is not OutOfMemoryException)
        {
            Say("读取生产工程库失败：" + error.Message);
        }
        finally { _loading = false; }
    }

    private void SearchChanged(object sender, TextChangedEventArgs e) =>
        ApplySearchFilter();

    private void ApplySearchFilter()
    {
        if (SearchBox is null || CatalogTable is null) return;
        var text = SearchBox.Text.Trim();
        CatalogTable.ItemsSource = string.IsNullOrEmpty(text)
            ? _loadedPackages
            : _loadedPackages.Where(p =>
                p.ProjectName.Contains(text, StringComparison.OrdinalIgnoreCase) ||
                p.PackageSha256.Contains(text, StringComparison.OrdinalIgnoreCase) ||
                p.ProjectRevision.ToString().Contains(text,
                    StringComparison.OrdinalIgnoreCase)).ToArray();
    }

    private void CatalogSelectionChanged(object sender, SelectionChangedEventArgs e) =>
        UpdateSelectedProject();

    private void UpdateSelectedProject()
    {
        if (SelectedSummary is null || MarkerInput is null) return;
        if (Selection is not { } selected)
        {
            SelectedSummary.Text = "请选择左侧 ECU 工程。";
            MarkerInput.Text = "";
            return;
        }
        var assigned = _loadedBindings.FirstOrDefault(b =>
            string.Equals(b.PackageSha256, selected.PackageSha256,
                StringComparison.OrdinalIgnoreCase));
        MarkerInput.Text = assigned?.Marker ?? "";
        SelectedSummary.Text = selected.ProjectName + " · 工程修订 " +
            selected.ProjectRevision + (assigned is null
                ? " · 尚未关联扫码标记"
                : " · 扫码标记：" + assigned.Marker) +
            "\n本机安装时间：" + selected.InstalledAtUtc.ToLocalTime()
                .ToString("yyyy-MM-dd HH:mm");
    }

    private async Task ModifyAsync(Func<Task> operation, string? successMessage = null)
    {
        if (_busy) return;
        if (!_canModify())
        {
            Say("正在测试或使用设备，不能修改生产工程配置。");
            return;
        }
        _busy = true;
        try
        {
            await operation();
            _configurationChanged();
            await ReloadAsync();
            if (successMessage is not null) Say(successMessage);
        }
        catch (Exception error) when (error is not OutOfMemoryException)
        {
            Say("未能完成此操作：" + error.Message +
                "。如果工程尚未完成 TEST 或原生 FLASH 配置，请回工程开发继续编辑；" +
                "这里不会改变原工程。");
        }
        finally { _busy = false; }
    }

    private string? ReadInstallMarker()
    {
        try
        {
            return FixedMarkerBarcode.NormalizeMarker(CurrentProjectMarkerInput.Text);
        }
        catch (InvalidDataException error)
        {
            Say("先填写条码开头的固定标记：" + error.Message);
            CurrentProjectMarkerInput.Focus();
            return null;
        }
    }

    /// <summary>Only a cross-project change of a barcode's identity
    /// requires confirmation. Updating the same ECU project's actual content
    /// is the explicit intent of the "用于生产" button, with no extra dialog.</summary>
    private async Task<bool> ConfirmMarkerRedirectAsync(
        string marker, Guid targetProjectId)
    {
        var existing = (await _catalog.ListBindingsAsync())
            .FirstOrDefault(x => x.Marker == marker);
        if (existing is null) return true;
        var old = (await _catalog.ListAsync()).FirstOrDefault(x =>
            x.PackageSha256 == existing.PackageSha256);
        if (old is null || old.ProjectId == targetProjectId) return true;
        return MessageBox.Show(this,
            "扫码标记 " + marker + " 当前匹配工程“" + old.ProjectName +
            "”。\n\n是否改为另一份 ECU 工程？旧版本仍保留，但新的扫描将选择新工程。",
            "确认变更扫码匹配", MessageBoxButton.YesNo,
            MessageBoxImage.Question, MessageBoxResult.No) == MessageBoxResult.Yes;
    }

    private async void OpenEngineeringProject_Click(object sender, RoutedEventArgs e)
    {
        var marker = ReadInstallMarker();
        if (marker is null) return;
        var chooser = new OpenFileDialog
        {
            Title = "选择已保存的 ECU 工程",
            Filter = "AutoTest ECU 工程 (project.autotest-project.json)|project.autotest-project.json",
            Multiselect = false
        };
        if (chooser.ShowDialog(this) != true) return;
        try
        {
            var definition = await ProjectRepository.OpenDefinitionAsync(chooser.FileName);
            if (!await ConfirmMarkerRedirectAsync(marker, definition.Id.Value))
                return;
        }
        catch (Exception error) when (error is not OutOfMemoryException)
        {
            Say("无法读取所选 ECU 工程：" + error.Message);
            return;
        }
        await ModifyAsync(async () =>
        {
            var installed = await _catalog.InstallEngineeringProjectAsync(
                chooser.FileName);
            await _catalog.BindMarkerAsync(marker, installed.PackageSha256);
            _preferredPackageSha = installed.PackageSha256;
        }, "已将 ECU 工程用于生产。扫码标记 " + marker +
           " 将自动匹配该工程，无需额外选择 TEST 或 FLASH。");
    }

    private async void InstallCurrent_Click(object sender, RoutedEventArgs e)
    {
        if (!_canExport() || _workspace.Current is not { } project)
        {
            Say("请先在“工程开发”中打开要使用的 ECU 工程。");
            return;
        }
        var marker = ReadInstallMarker();
        if (marker is null) return;
        if (!await ConfirmMarkerRedirectAsync(marker, project.Definition.Id.Value))
            return;
        await ModifyAsync(async () =>
        {
            // One explicit action: snapshot the saved ECU project, then bind
            // its ACTUAL barcode marker. No second publication plan and no
            // opportunistic update when switching workspace tabs.
            var installed = await _catalog.InstallEngineeringProjectAsync(
                project.ManifestPath);
            await _catalog.BindMarkerAsync(marker, installed.PackageSha256);
            _preferredPackageSha = installed.PackageSha256;
        }, "当前工程已用于生产；扫描 " + marker +
           "-… 即选择它的 TEST、DBC、WAVE 和前置 FLASH。");
    }

    private async void Import_Click(object sender, RoutedEventArgs e)
    {
        var marker = ReadInstallMarker();
        if (marker is null) return;
        var dialog = new OpenFileDialog
        {
            Title = "从其他电脑导入完整 ECU 工程",
            Filter = "AutoTest 工程包 (*.atpkg)|*.atpkg",
            Multiselect = false
        };
        if (dialog.ShowDialog(this) != true) return;
        try
        {
            var details = await ProductionProjectPackageService.ValidateArchiveAsync(
                dialog.FileName);
            if (!await ConfirmMarkerRedirectAsync(marker, details.ProjectId))
                return;
        }
        catch (Exception error) when (error is not OutOfMemoryException)
        {
            Say("工程包无效：" + error.Message);
            return;
        }
        await ModifyAsync(async () =>
        {
            var installed = await _catalog.ImportAsync(dialog.FileName);
            await _catalog.BindMarkerAsync(marker, installed.PackageSha256);
            _preferredPackageSha = installed.PackageSha256;
        }, "工程包已导入并关联扫码标记 " + marker +
           "；生产界面现在可以识别该型号 ECU。");
    }

    private async void Export_Click(object sender, RoutedEventArgs e)
    {
        if (!_canExport() || _workspace.Current is not { } project)
        {
            Say("请在工程工作区打开并检查要导出的检测工程。");
            return;
        }
        var dialog = new SaveFileDialog
        {
            Title = "导出供生产使用的完整工程",
            Filter = "AutoTest 工程包 (*.atpkg)|*.atpkg",
            DefaultExt = ".atpkg",
            AddExtension = true,
            FileName = project.Definition.Name + ".atpkg"
        };
        if (dialog.ShowDialog(this) != true) return;
        await ModifyAsync(async () =>
        {
            await ProductionProjectPackageService.ExportAsync(
                project.ManifestPath, dialog.FileName);
        });
    }

    private async void Bind_Click(object sender, RoutedEventArgs e)
    {
        if (Selection is not { } package)
        {
            Say("请先选中要关联的工程版本。");
            return;
        }
        var marker = MarkerInput.Text;
        try
        {
            marker = FixedMarkerBarcode.NormalizeMarker(marker);
            if (!await ConfirmMarkerRedirectAsync(marker, package.ProjectId))
                return;
        }
        catch (Exception error) when (error is not OutOfMemoryException)
        {
            Say("标记无法使用：" + error.Message);
            return;
        }
        await ModifyAsync(() => _catalog.BindMarkerAsync(
            marker, package.PackageSha256),
            "扫码标记 " + marker + " 已匹配：" + package.ProjectName);
    }

    private async void RemoveBinding_Click(object sender, RoutedEventArgs e)
    {
        if (BindingsTable.SelectedItem is not BindingDisplay selected)
        {
            Say("请先选中要删除的识别标记。");
            return;
        }
        await ModifyAsync(() => _catalog.RemoveMarkerAsync(selected.Marker));
    }

    private async void Preview_Click(object sender, RoutedEventArgs e)
    {
        try
        {
            var route = await _catalog.ResolveAsync(SampleBarcodeInput.Text);
            if (!route.Accepted || route.Package is null)
            {
                PreviewResult.Text = "未匹配：" + route.Message;
                return;
            }
            await _catalog.VerifySelectionAsync(route.Package);
            PreviewResult.Text = "完整 ECU 编号：" + route.FullBarcode +
                " · 标记：" + route.Marker +
                " · 工程：" + route.Package.ProjectName +
                "。" +
                "这里只检查配置，不会启动硬件。";
        }
        catch (Exception error) when (error is not OutOfMemoryException)
        {
            PreviewResult.Text = "匹配检查失败：" + error.Message;
        }
    }

    private async void Refresh_Click(object sender, RoutedEventArgs e) =>
        await ReloadAsync();

    private void Close_Click(object sender, RoutedEventArgs e) => Close();
}