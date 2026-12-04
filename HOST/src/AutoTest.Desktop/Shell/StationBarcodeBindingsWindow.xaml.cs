using System.IO;
using System.Windows;
using AutoTest.Desktop.Projects;
using AutoTest.Projects.Project;
using Microsoft.Win32;

namespace AutoTest.Desktop.Shell;

/// <summary>
/// A compact list of ECU projects installed at this station.
/// Barcode input never opens this window; routine production only scans.
/// </summary>
public partial class StationBarcodeBindingsWindow : Window
{
    private readonly StationEcuProjectRegistry _registry;
    private readonly Func<bool> _canEdit;
    private readonly Action _changed;
    private bool _busy;

    public StationBarcodeBindingsWindow(StationEcuProjectRegistry registry,
        Func<bool> canEdit, Action changed)
    {
        _registry = registry;
        _canEdit = canEdit;
        _changed = changed;
        InitializeComponent();
    }

    private async void Window_Loaded(object sender, RoutedEventArgs e) =>
        await RefreshAsync();

    private async Task RefreshAsync()
    {
        try
        {
            ProjectsGrid.ItemsSource = await _registry.ListAsync();
            StatusText.Text = "";
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or
            InvalidDataException or ProjectDataException or ArgumentException)
        {
            StatusText.Text = "无法读取已添加工程：" + error.Message;
        }
    }

    private async void AddProject_Click(object sender, RoutedEventArgs e)
    {
        if (_busy || !_canEdit())
        {
            StatusText.Text = "正在执行检测，结束后再修改 ECU 工程。";
            return;
        }

        var dialog = new OpenFileDialog
        {
            Title = "添加 ECU 工程",
            Filter = "ECU 工程 (*.autotest)|*.autotest|" +
                "完整 ECU 工程包 (*.atpkg)|*.atpkg",
            CheckFileExists = true,
            Multiselect = false
        };
        if (dialog.ShowDialog(this) != true) return;
        await ModifyAsync(async () =>
        {
            var project = await _registry.ImportFileAsync(dialog.FileName);
            if (!await StationProjectAssociation.EnsureRegisteredAsync(
                    _registry, project, this))
                return;
            await RefreshAsync();
            _changed();
        });
    }

    private async void EditMarker_Click(object sender, RoutedEventArgs e)
    {
        if (ProjectsGrid.SelectedItem is not StationEcuRoute selected)
        {
            StatusText.Text = "先选中要修改的 ECU 工程。";
            return;
        }
        if (_busy || !_canEdit())
        {
            StatusText.Text = "正在执行检测，结束后再修改型号标记。";
            return;
        }
        var dialog = new ResourceNameDialog("设置扫码识别标记", selected.Marker)
        {
            Owner = this
        };
        if (dialog.ShowDialog() != true) return;
        await ModifyAsync(async () =>
        {
            await _registry.RenameMarkerAsync(selected.Marker, dialog.ResourceName);
            await RefreshAsync();
            _changed();
        });
    }

    private async void RemoveProject_Click(object sender, RoutedEventArgs e)
    {
        if (ProjectsGrid.SelectedItem is not StationEcuRoute selected)
        {
            StatusText.Text = "先选中要移除的 ECU 工程。";
            return;
        }
        if (_busy || !_canEdit())
        {
            StatusText.Text = "正在执行检测，结束后再修改 ECU 工程。";
            return;
        }
        if (MessageBox.Show(this,
            "移除 " + selected.Project.ProjectName + " 的扫码对应关系？" +
            "\n不会删除工程文件。",
            "移除工程", MessageBoxButton.YesNo, MessageBoxImage.Question,
            MessageBoxResult.No) != MessageBoxResult.Yes)
            return;
        await ModifyAsync(async () =>
        {
            await _registry.UnbindAsync(selected.Marker);
            await RefreshAsync();
            _changed();
        });
    }

    private async Task ModifyAsync(Func<Task> action)
    {
        if (_busy) return;
        _busy = true;
        try
        {
            await action();
        }
        catch (Exception error) when (error is IOException or InvalidDataException or
            ProjectDataException or UnauthorizedAccessException or ArgumentException or
            FormatException)
        {
            StatusText.Text = "操作未完成：" + error.Message;
        }
        finally { _busy = false; }
    }

    private void Close_Click(object sender, RoutedEventArgs e) => Close();
}
