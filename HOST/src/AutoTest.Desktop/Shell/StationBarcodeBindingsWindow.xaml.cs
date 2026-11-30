using System.IO;
using System.Windows;
using System.Windows.Controls;
using AutoTest.Desktop.Projects;
using Microsoft.Win32;

namespace AutoTest.Desktop.Shell;

/// <summary>
/// Maintains only the actual station model-marker-to-engineering-project
/// mapping. A new firmware/TEST revision is still the SAME ECU project.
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

    private void ChooseProject_Click(object sender, RoutedEventArgs e)
    {
        var choose = new OpenFileDialog
        {
            Title = "选择 ECU 工程",
            Filter = "ECU 工程|project.autotest-project.json",
            CheckFileExists = true,
            Multiselect = false
        };
        if (choose.ShowDialog(this) == true)
            ProjectPath.Text = choose.FileName;
    }

    private async Task RefreshAsync()
    {
        try
        {
            BindingsGrid.ItemsSource = await _registry.ListAsync();
            StatusText.Text = "标记只关联 ECU 工程；修改固件、DBC 或 TEST 不需重新关联。";
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or
            InvalidDataException or ArgumentException)
        {
            StatusText.Text = "无法读取工位型号关系：" + e.Message;
        }
    }

    private async void Save_Click(object sender, RoutedEventArgs e) =>
        await ModifyAsync(async () =>
        {
            var path = ProjectPath.Text.Trim();
            var project = await StationEcuProjectRegistry.OpenProjectAsync(path);
            await _registry.BindAsync(MarkerInput.Text.Trim(), project);
            StatusText.Text = "已关联：" + MarkerInput.Text.Trim() +
                " → " + project.ProjectName + "。同型号后续扫码直接使用该工程。";
        });

    private async void Remove_Click(object sender, RoutedEventArgs e)
    {
        if (BindingsGrid.SelectedItem is not StationEcuRoute row) return;
        if (MessageBox.Show(this,
            "确认解除 " + row.Marker + " 与工程 “" + row.Project.ProjectName +
            "” 的对应关系？\n工程文件不会删除。",
            "解除型号关联", MessageBoxButton.YesNo,
            MessageBoxImage.Question, MessageBoxResult.No) != MessageBoxResult.Yes)
            return;
        await ModifyAsync(() => _registry.UnbindAsync(row.Marker));
    }

    private async Task ModifyAsync(Func<Task> operation)
    {
        if (_busy) return;
        if (!_canEdit())
        {
            StatusText.Text = "工位正在执行真实检测，结束后才能修改扫码关系。";
            return;
        }
        _busy = true;
        try
        {
            await operation();
            await RefreshAsync();
            _changed();
        }
        catch (Exception error) when (error is IOException or InvalidDataException or
            UnauthorizedAccessException or ArgumentException or FormatException)
        {
            StatusText.Text = "未保存：" + error.Message;
        }
        finally { _busy = false; }
    }

    private void BindingsGrid_SelectionChanged(
        object sender, SelectionChangedEventArgs e)
    {
        if (BindingsGrid.SelectedItem is not StationEcuRoute route) return;
        MarkerInput.Text = route.Marker;
        ProjectPath.Text = route.Project.ManifestPath;
    }

    private void Close_Click(object sender, RoutedEventArgs e) => Close();
}
