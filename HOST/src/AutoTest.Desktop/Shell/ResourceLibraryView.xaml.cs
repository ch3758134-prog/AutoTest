using System.Collections.ObjectModel;
using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Threading;
using AutoTest.Desktop.Projects;
using AutoTest.Projects.Resources;
using AutoTest.Specialists.Wave;
using Microsoft.Win32;

namespace AutoTest.Desktop.Shell;

/// <summary>Search, save and select reusable files without maintaining a second project manifest.</summary>
public partial class ResourceLibraryView : UserControl
{
    private sealed record ProjectOption(AssetEntry? Asset,
        WaveStandardGroup? Standard, string Label);
    private readonly ProjectWorkspaceService _workspace;
    private readonly Func<string, Task> _openIndependentDbc;
    private readonly Func<Task> _onProjectResourcesChanged;
    private readonly LocalResourceLibrary _library = new();
    private readonly ObservableCollection<LibraryResource> _items = new();
    private readonly ObservableCollection<ProjectOption> _projectItems = new();
    private bool _busy;
    private readonly DispatcherTimer _searchTimer = new()
    {
        Interval = TimeSpan.FromMilliseconds(180)
    };

    public ResourceLibraryView(ProjectWorkspaceService workspace,
        Func<string, Task> openIndependentDbc,
        Func<Task> onProjectResourcesChanged)
    {
        _workspace = workspace;
        _openIndependentDbc = openIndependentDbc;
        _onProjectResourcesChanged = onProjectResourcesChanged;
        InitializeComponent();
        _searchTimer.Tick += (_, _) =>
        {
            _searchTimer.Stop();
            Refresh();
        };
        LibraryGrid.ItemsSource = _items;
        // SfDataGrid raises its own GridSelectionChangedEventArgs rather
        // than WPF's SelectionChangedEventArgs used by the ComboBox.
        LibraryGrid.SelectionChanged += (_, _) => UpdateButtons();
        ProjectResourceList.ItemsSource = _projectItems;
        LibraryLocation.Text = _library.RootDirectory;
        LibraryLocation.ToolTip = _library.RootDirectory;
    }

    private void View_Loaded(object sender, RoutedEventArgs e)
    {
        _workspace.CurrentChanged -= WorkspaceChanged;
        _workspace.CurrentChanged += WorkspaceChanged;
        Refresh();
    }

    private void View_Unloaded(object sender, RoutedEventArgs e)
    {
        _searchTimer.Stop();
        _workspace.CurrentChanged -= WorkspaceChanged;
    }

    private void WorkspaceChanged(object? sender, EventArgs e)
    {
        if (Dispatcher.CheckAccess()) RefreshProject();
        else Dispatcher.BeginInvoke((Action)RefreshProject);
    }

    private void Refresh()
    {
        var path = (LibraryGrid.SelectedItem as LibraryResource)?.FullPath;
        try
        {
            _items.Clear();
            foreach (var item in _library.List(LibrarySearch.Text)) _items.Add(item);
            LibraryGrid.SelectedItem = _items.FirstOrDefault(x =>
                string.Equals(x.FullPath, path, StringComparison.OrdinalIgnoreCase));
            LibraryStatus.Text = _items.Count == 0 ? "暂无资源。可导入 DBC、TEST、公共流程或标准波形。"
                : "找到 " + _items.Count + " 项资源";
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException)
        {
            LibraryStatus.Text = "资源库读取失败：" + error.Message;
        }
        RefreshProject();
    }

    private void RefreshProject()
    {
        var current = _workspace.Current;
        ProjectName.Text = current?.Definition.Name ?? "尚未打开工程";
        var previous = (ProjectResourceList.SelectedItem as ProjectOption)?.Label;
        _projectItems.Clear();
        if (current is not null)
        {
            foreach (var item in current.Definition.Assets.Where(x =>
                LocalResourceLibrary.CanStore(x.Kind)).OrderBy(x => x.Name))
            {
                var title = item.Kind switch
                {
                    ProjectWorkspaceService.DbcKind => "DBC",
                    ProjectWorkspaceService.TestProgramKind => "TEST",
                    _ => "公共流程"
                };
                _projectItems.Add(new(item, null, title + " · " + item.Name));
            }
            try
            {
                var standards = new WaveReferenceCatalog(
                    ProjectWavePaths.References(current.RootDirectory))
                    .ListStandards();
                foreach (var standard in standards)
                    _projectItems.Add(new(null, standard,
                        "标准波形 · " + standard.Name));
            }
            catch (Exception error) when (error is IOException or
                UnauthorizedAccessException or InvalidDataException or
                ArgumentException or FormatException or
                System.Text.Json.JsonException)
            {
                LibraryStatus.Text = "标准波形读取失败：" + error.Message;
            }
        }
        ProjectResourceList.SelectedItem =
            _projectItems.FirstOrDefault(x => x.Label == previous) ??
            _projectItems.FirstOrDefault();
        UpdateButtons();
    }

    private void UpdateButtons()
    {
        UseResourceButton.IsEnabled = !_busy && _workspace.Current is not null &&
            LibraryGrid.SelectedItems.Count > 0;
        SaveProjectResourceButton.IsEnabled = !_busy && _workspace.Current is not null &&
            ProjectResourceList.SelectedItem is ProjectOption;
        ImportFilesButton.IsEnabled = !_busy;
        SaveAllResourcesButton.IsEnabled = !_busy && _workspace.Current is not null;
        EditDbcButton.IsEnabled = !_busy && LibraryGrid.SelectedItems.Count == 1 &&
            LibraryGrid.SelectedItem is LibraryResource
            { Kind: ProjectWorkspaceService.DbcKind };
    }

    private void Search_Changed(object sender, TextChangedEventArgs e)
    {
        if (LibraryGrid is null) return;
        // Disk-backed resource catalogs should not be re-enumerated for each
        // individual keystroke or stall the user's current editing gesture.
        _searchTimer.Stop();
        _searchTimer.Start();
    }

    private void Refresh_Click(object sender, RoutedEventArgs e) => Refresh();

    private void Selection_Changed(object sender, SelectionChangedEventArgs e) =>
        UpdateButtons();

    private async void EditDbc_Click(object sender, RoutedEventArgs e)
    {
        if (LibraryGrid.SelectedItems.Count != 1 ||
            LibraryGrid.SelectedItem is not LibraryResource
            { Kind: ProjectWorkspaceService.DbcKind } selected) return;
        await RunAsync(() => _openIndependentDbc(selected.FullPath));
    }

    private async Task RunAsync(Func<Task> action)
    {
        if (_busy) return;
        _busy = true;
        UpdateButtons();
        try { await action(); }
        catch (Exception error) when (error is not OutOfMemoryException)
        {
            LibraryStatus.Text = "操作未完成：" + error.Message;
        }
        finally { _busy = false; UpdateButtons(); }
    }

    private async void ImportFiles_Click(object sender, RoutedEventArgs e)
    {
        var dialog = new OpenFileDialog
        {
            Title = "向资源库添加文件",
            Filter = "资源文件 (*.dbc;*.test.json;*.flow.json;*.wave-standard.json)|*.dbc;*.test.json;*.flow.json;*.wave-standard.json",
            Multiselect = true,
            CheckFileExists = true
        };
        if (dialog.ShowDialog(Window.GetWindow(this)) != true) return;
        await RunAsync(async () =>
        {
            foreach (var path in dialog.FileNames) await _library.ImportFileAsync(path);
            Refresh();
            LibraryStatus.Text = "已处理 " + dialog.FileNames.Length + " 份资源";
        });
    }

    private async void SaveFromProject_Click(object sender, RoutedEventArgs e)
    {
        if (ProjectResourceList.SelectedItem is not ProjectOption source ||
            _workspace.Current is not { } project) return;
        await RunAsync(async () =>
        {
            var saved = source.Standard is { } standard
                ? await _library.SaveWaveStandardAsync(project, standard)
                : await _library.SaveProjectResourceAsync(project, source.Asset!);
            Refresh();
            LibraryGrid.SelectedItem = _items.FirstOrDefault(x => x.FullPath == saved.FullPath);
            LibraryStatus.Text = "已保存到资源库：" + saved.Name;
        });
    }

    private async void SaveAllFromProject_Click(object sender, RoutedEventArgs e)
    {
        if (_workspace.Current is not { } project) return;
        await RunAsync(async () =>
        {
            var saved = 0;
            var failures = new List<string>();
            bool StillSameProject() => _workspace.Current is { } current &&
                current.Definition.Id == project.Definition.Id &&
                string.Equals(current.ManifestPath, project.ManifestPath,
                    StringComparison.OrdinalIgnoreCase);
            var assets = project.Definition.Assets.Where(x =>
                LocalResourceLibrary.CanStore(x.Kind)).ToArray();
            foreach (var asset in assets)
            {
                if (!StillSameProject())
                {
                    failures.Add("工程已切换，批量保存提前结束");
                    break;
                }
                try
                {
                    await _library.SaveProjectResourceAsync(project, asset);
                    saved++;
                }
                catch (Exception error) when (error is IOException or InvalidDataException or
                    UnauthorizedAccessException or ArgumentException or FormatException or
                    AutoTest.Projects.Project.ProjectDataException)
                {
                    failures.Add(asset.Name + "：" + error.Message);
                }
            }
            if (StillSameProject())
            {
                try
                {
                    var catalog = new WaveReferenceCatalog(
                    ProjectWavePaths.References(project.RootDirectory));
                foreach (var standard in catalog.ListStandards())
                {
                    if (!StillSameProject())
                    {
                        failures.Add("工程已切换，标准波形未继续保存");
                        break;
                    }
                    try
                    {
                        await _library.SaveWaveStandardAsync(project, standard);
                        saved++;
                    }
                    catch (Exception error) when (error is IOException or
                        InvalidDataException or UnauthorizedAccessException or
                        ArgumentException or FormatException or
                        AutoTest.Projects.Project.ProjectDataException)
                    {
                        failures.Add(standard.Name + "：" + error.Message);
                    }
                }
            }
                catch (Exception error) when (error is IOException or
                    InvalidDataException or UnauthorizedAccessException or
                    ArgumentException or FormatException or System.Text.Json.JsonException)
                {
                    failures.Add("标准波形目录：" + error.Message);
                }
            }
            Refresh();
            LibraryStatus.Text = "已保存 " + saved + " 项" +
                (failures.Count == 0 ? "" :
                    "，失败 " + failures.Count + " 项：" +
                    string.Join("；", failures.Take(2)));
        });
    }

    private async void UseResource_Click(object sender, RoutedEventArgs e)
    {
        var choices = LibraryGrid.SelectedItems.OfType<LibraryResource>().ToArray();
        if (choices.Length == 0 || _workspace.Current is not { } project) return;
        var dbcs = choices.Where(x => x.Kind == ProjectWorkspaceService.DbcKind).ToArray();
        if (dbcs.Length > 1)
        {
            LibraryStatus.Text = "同一 ECU 工程只能选择一份有效 DBC，请取消多选。";
            return;
        }
        if (dbcs.Length == 1 &&
            project.Definition.Assets.Any(x => x.Kind == ProjectWorkspaceService.DbcKind))
        {
            if (MessageBox.Show(Window.GetWindow(this),
                "替换当前工程的 DBC？请核对 TEST 和标准波形使用的实际信号定义。",
                "替换 DBC", MessageBoxButton.YesNo, MessageBoxImage.Question,
                MessageBoxResult.No) != MessageBoxResult.Yes) return;
        }
        // Resolve the active DBC first, then shared flows and ordered TEST.
        // Each imported resource is individually committed; errors are shown.
        var ordered = choices.OrderBy(x => x.Kind switch
        {
            ProjectWorkspaceService.DbcKind => 0,
            LocalResourceLibrary.WaveStandardKind => 1,
            ProjectWorkspaceService.PublicFlowKind => 2,
            _ => 3
        }).ToArray();
        await RunAsync(async () =>
        {
            var added = 0;
            var errors = new List<string>();
            foreach (var resource in ordered)
            {
                // Import may await disk access. A project switch must stop
                // this batch rather than silently binding the remainder into
                // a different ECU model.
                var current = _workspace.Current;
                if (current is null ||
                    current.Definition.Id != project.Definition.Id ||
                    !string.Equals(current.ManifestPath, project.ManifestPath,
                        StringComparison.OrdinalIgnoreCase))
                {
                    errors.Add("工程已经切换，剩余资源未加入");
                    break;
                }
                try
                {
                    if (resource.Kind == LocalResourceLibrary.WaveStandardKind)
                        await _library.AddWaveStandardToProjectAsync(current, resource);
                    else
                        await _library.AddToProjectAsync(_workspace, resource);
                    added++;
                }
                catch (Exception error) when (error is IOException or InvalidDataException or
                    UnauthorizedAccessException or ArgumentException or
                    AutoTest.Projects.Project.ProjectDataException or
                    FormatException or NotSupportedException or InvalidOperationException)
                {
                    errors.Add(resource.Name + "：" + error.Message);
                }
            }
            RefreshProject();
            if (added > 0) await _onProjectResourcesChanged();
            LibraryStatus.Text = "已加入 " + added + " 项" +
                (errors.Count == 0 ? "" :
                    "；未加入 " + errors.Count + " 项：" +
                    string.Join("；", errors.Take(3)));
        });
    }
}
