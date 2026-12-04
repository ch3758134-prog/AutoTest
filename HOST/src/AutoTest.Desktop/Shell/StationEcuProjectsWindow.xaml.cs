using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Data;
using System.Windows.Input;
using System.Windows.Media;
using AutoTest.Desktop.Projects;
using AutoTest.FlashLab.Programming;
using AutoTest.Projects.Project;
using Microsoft.Win32;

namespace AutoTest.Desktop.Shell;

/// <summary>
/// 生产端 ECU 工程管理：一行一份工程，右侧直接修改基本信息。
/// 所有资源只从原始 .autotest 读取，绝不创建另一套测试配方。
/// </summary>
public sealed class StationEcuProjectsWindow : Window
{
    private readonly StationEcuProjectRegistry _registry;
    private readonly Func<bool> _canEdit;
    private readonly Action _changed;
    private readonly DataGrid _projects = new();
    private readonly TextBox _name = new();
    private readonly TextBox _model = new();
    private readonly TextBox _customer = new();
    private readonly TextBlock _resources = new();
    private readonly TextBlock _location = new();
    private readonly TextBlock _status = new();
    private readonly Button _save;
    private readonly Button _relocate;
    private readonly Button _remove;
    private bool _busy;

    // 仅 UI 投影。工程身份和内容均以实际磁盘文件为准。
    public sealed record ProjectRow(StationEcuProject Project,
        string Name, string Model, string Customer, string Resources, string Location);

    public StationEcuProjectsWindow(StationEcuProjectRegistry registry,
        Func<bool> canEdit, Action changed)
    {
        _registry = registry;
        _canEdit = canEdit;
        _changed = changed;
        _save = MakeButton("保存修改", Save_Click);
        _relocate = MakeButton("重新定位", Relocate_Click);
        _remove = MakeButton("移除工程", Remove_Click);
        BuildWindow();
        Loaded += async (_, _) => await RefreshAsync();
    }

    private void BuildWindow()
    {
        Title = "ECU 工程管理";
        Width = 980;
        Height = 600;
        MinWidth = 780;
        MinHeight = 500;
        WindowStartupLocation = WindowStartupLocation.CenterOwner;
        Background = ColorBrush(0xF5, 0xF7, 0xFA);
        Foreground = ColorBrush(0x25, 0x39, 0x4D);
        FontFamily = new FontFamily("Microsoft YaHei UI");
        FontSize = 13;

        var root = new Grid { Margin = new Thickness(18) };
        root.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        root.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });
        root.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });

        var header = new DockPanel { Margin = new Thickness(0, 0, 0, 14) };
        var add = MakeButton("添加工程", Add_Click);
        add.Padding = new Thickness(17, 9, 17, 9);
        add.Background = ColorBrush(0x19, 0x6D, 0xB0);
        add.Foreground = Brushes.White;
        add.BorderThickness = new Thickness(0);
        DockPanel.SetDock(add, Dock.Right);
        header.Children.Add(add);
        header.Children.Add(new TextBlock
        {
            Text = "ECU 工程",
            FontSize = 21,
            FontWeight = FontWeights.SemiBold,
            VerticalAlignment = VerticalAlignment.Center
        });
        Grid.SetRow(header, 0);
        root.Children.Add(header);

        var center = new Grid();
        center.ColumnDefinitions.Add(new ColumnDefinition
        {
            Width = new GridLength(47, GridUnitType.Star)
        });
        center.ColumnDefinitions.Add(new ColumnDefinition
        {
            Width = new GridLength(12)
        });
        center.ColumnDefinitions.Add(new ColumnDefinition
        {
            Width = new GridLength(53, GridUnitType.Star)
        });

        _projects.AutoGenerateColumns = false;
        _projects.IsReadOnly = true;
        _projects.CanUserAddRows = false;
        _projects.RowHeaderWidth = 0;
        _projects.ColumnHeaderHeight = 38;
        _projects.RowHeight = 41;
        _projects.SelectionMode = DataGridSelectionMode.Single;
        _projects.GridLinesVisibility = DataGridGridLinesVisibility.Horizontal;
        _projects.HorizontalGridLinesBrush = ColorBrush(0xE4, 0xEA, 0xF0);
        _projects.BorderBrush = ColorBrush(0xDA, 0xE3, 0xEC);
        _projects.Background = Brushes.White;
        _projects.Columns.Add(new DataGridTextColumn
        {
            Header = "工程名称",
            Width = new DataGridLength(1, DataGridLengthUnitType.Star),
            Binding = new Binding(nameof(ProjectRow.Name))
        });
        _projects.Columns.Add(new DataGridTextColumn
        {
            Header = "产品型号",
            Width = new DataGridLength(100),
            Binding = new Binding(nameof(ProjectRow.Model))
        });
        _projects.Columns.Add(new DataGridTextColumn
        {
            Header = "客户",
            Width = new DataGridLength(90),
            Binding = new Binding(nameof(ProjectRow.Customer))
        });
        _projects.SelectionChanged += async (_, _) => await ShowSelectionAsync();
        _projects.MouseDoubleClick += (_, _) =>
        {
            // 双击列表直接定位到右侧可编辑内容，不弹出第二个窗口。
            if (_projects.CurrentColumn == _projects.Columns[1]) _model.Focus();
            else if (_projects.CurrentColumn == _projects.Columns[2]) _customer.Focus();
            else _name.Focus();
            Keyboard.Focus(_projects.CurrentColumn == _projects.Columns[1] ? _model :
                _projects.CurrentColumn == _projects.Columns[2] ? _customer : _name);
        };
        Grid.SetColumn(_projects, 0);
        center.Children.Add(_projects);

        var details = new Border
        {
            Background = Brushes.White,
            BorderBrush = ColorBrush(0xDA, 0xE3, 0xEC),
            BorderThickness = new Thickness(1),
            CornerRadius = new CornerRadius(7),
            Padding = new Thickness(16)
        };
        Grid.SetColumn(details, 2);
        center.Children.Add(details);
        var detailStack = new StackPanel();
        details.Child = new ScrollViewer
        {
            VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
            Content = detailStack
        };
        detailStack.Children.Add(new TextBlock
        {
            Text = "工程信息",
            FontSize = 17,
            FontWeight = FontWeights.SemiBold,
            Margin = new Thickness(0, 0, 0, 12)
        });

        detailStack.Children.Add(Field("工程名称", _name));
        detailStack.Children.Add(Field("产品型号", _model));
        detailStack.Children.Add(Field("客户代码", _customer));
        detailStack.Children.Add(new TextBlock
        {
            Text = "扫码固定为：型号-客户-YYYYMMDD-五位流水号",
            Foreground = ColorBrush(0x61, 0x78, 0x8B),
            TextWrapping = TextWrapping.Wrap,
            FontSize = 12,
            Margin = new Thickness(0, 0, 0, 11)
        });

        _save.Padding = new Thickness(18, 8, 18, 8);
        _save.Background = ColorBrush(0x19, 0x6D, 0xB0);
        _save.Foreground = Brushes.White;
        _save.BorderThickness = new Thickness(0);
        _save.HorizontalAlignment = HorizontalAlignment.Left;
        detailStack.Children.Add(_save);

        detailStack.Children.Add(new Border
        {
            Height = 1,
            Background = ColorBrush(0xE0, 0xE8, 0xF0),
            Margin = new Thickness(0, 17, 0, 14)
        });
        detailStack.Children.Add(new TextBlock
        {
            Text = "工程资源",
            FontWeight = FontWeights.SemiBold,
            Margin = new Thickness(0, 0, 0, 8)
        });
        _resources.TextWrapping = TextWrapping.Wrap;
        _resources.Foreground = ColorBrush(0x46, 0x5C, 0x70);
        _resources.Margin = new Thickness(0, 0, 0, 14);
        detailStack.Children.Add(_resources);

        detailStack.Children.Add(new TextBlock
        {
            Text = "工程文件",
            FontWeight = FontWeights.SemiBold,
            Margin = new Thickness(0, 0, 0, 6)
        });
        _location.TextWrapping = TextWrapping.Wrap;
        _location.Foreground = ColorBrush(0x61, 0x78, 0x8B);
        _location.FontSize = 12;
        _location.Margin = new Thickness(0, 0, 0, 10);
        detailStack.Children.Add(_location);
        var maintenance = new StackPanel { Orientation = Orientation.Horizontal };
        _relocate.Margin = new Thickness(0, 0, 9, 0);
        _relocate.Padding = new Thickness(11, 7, 11, 7);
        _remove.Padding = new Thickness(11, 7, 11, 7);
        _remove.Foreground = ColorBrush(0xA3, 0x33, 0x2C);
        maintenance.Children.Add(_relocate);
        maintenance.Children.Add(_remove);
        detailStack.Children.Add(maintenance);

        Grid.SetRow(center, 1);
        root.Children.Add(center);

        _status.Margin = new Thickness(0, 11, 0, 0);
        _status.Foreground = ColorBrush(0xA3, 0x33, 0x2C);
        _status.TextWrapping = TextWrapping.Wrap;
        Grid.SetRow(_status, 2);
        root.Children.Add(_status);
        Content = root;
        SetEditorEnabled(false);
    }

    private static StackPanel Field(string title, TextBox input)
    {
        input.MinHeight = 32;
        input.Padding = new Thickness(8, 5, 8, 5);
        input.Margin = new Thickness(0, 3, 0, 10);
        input.BorderBrush = ColorBrush(0xCA, 0xD7, 0xE4);
        var stack = new StackPanel();
        stack.Children.Add(new TextBlock
        {
            Text = title,
            Foreground = ColorBrush(0x4C, 0x64, 0x79)
        });
        stack.Children.Add(input);
        return stack;
    }

    private static SolidColorBrush ColorBrush(byte red, byte green, byte blue) =>
        new(Color.FromRgb(red, green, blue));

    private static Button MakeButton(string title, RoutedEventHandler clicked)
    {
        var button = new Button
        {
            Content = title,
            Background = Brushes.White,
            BorderBrush = ColorBrush(0xCA, 0xD7, 0xE4)
        };
        button.Click += clicked;
        return button;
    }

    private ProjectRow? Selected => _projects.SelectedItem as ProjectRow;

    private void SetEditorEnabled(bool value)
    {
        _name.IsEnabled = value;
        _model.IsEnabled = value;
        _customer.IsEnabled = value;
        _save.IsEnabled = value;
        _relocate.IsEnabled = value;
        _remove.IsEnabled = value;
    }

    private async Task RefreshAsync(Guid? preferId = null)
    {
        preferId ??= Selected?.Project.ProjectId;
        var rows = new List<ProjectRow>();
        foreach (var project in await _registry.ListAsync())
        {
            try
            {
                var detail = await _registry.GetDetailsAsync(project);
                var assets = detail.Definition.Assets;
                var testCount = assets.Count(a => a.Kind == ProjectWorkspaceService.TestProgramKind);
                var dbc = assets.FirstOrDefault(a => a.Kind == ProjectWorkspaceService.DbcKind);
                var waves = assets.Count(a => a.Kind.StartsWith("wave", StringComparison.Ordinal));
                var flashStatus = "未配置";
                try
                {
                    var flash = await NativeFlashProfileStore.LoadAsync(
                        Path.GetDirectoryName(project.ManifestPath)!);
                    if (flash is not null) flashStatus = "已配置";
                }
                catch (Exception error) when (error is not OutOfMemoryException)
                {
                    flashStatus = "无法读取：" + error.Message;
                }
                var resourceText = "TEST：" + testCount + " 个用例" +
                    "\nDBC：" + (dbc?.Name ?? "未绑定") +
                    "\nFLASH：" + flashStatus +
                    "\n波形相关资源：" + waves + " 项";
                rows.Add(new ProjectRow(detail.Project, detail.Project.ProjectName,
                    detail.ModelCode, detail.CustomerCode, resourceText,
                    detail.Project.ManifestPath));
            }
            catch (Exception error) when (error is not OutOfMemoryException)
            {
                rows.Add(new ProjectRow(project, project.ProjectName, "", "",
                    "无法读取工程：" + error.Message, project.ManifestPath));
            }
        }
        _projects.ItemsSource = rows;
        _projects.SelectedItem = rows.FirstOrDefault(x => x.Project.ProjectId == preferId)
            ?? rows.FirstOrDefault();
        if (rows.Count == 0) await ShowSelectionAsync();
    }

    private Task ShowSelectionAsync()
    {
        var selected = Selected;
        var enabled = selected is not null && !_busy;
        SetEditorEnabled(enabled);
        _name.Text = selected?.Name ?? "";
        _model.Text = selected?.Model ?? "";
        _customer.Text = selected?.Customer ?? "";
        _resources.Text = selected?.Resources ?? "添加 ECU 工程后可查看资源。";
        _location.Text = selected?.Location ?? "";
        return Task.CompletedTask;
    }

    private bool CanChange()
    {
        if (!_busy && _canEdit()) return true;
        _status.Text = "工位正在执行检测，完成本台 ECU 后再修改工程。";
        return false;
    }

    private async void Add_Click(object sender, RoutedEventArgs e)
    {
        if (!CanChange()) return;
        var dialog = new OpenFileDialog
        {
            Title = "添加 ECU 工程",
            Filter = "ECU 工程 (*.autotest)|*.autotest|完整工程包 (*.atpkg)|*.atpkg",
            CheckFileExists = true
        };
        if (dialog.ShowDialog(this) != true) return;
        await ModifyAsync(async () =>
        {
            var project = await _registry.ImportFileAsync(dialog.FileName);
            await _registry.AddAsync(project);
            await RefreshAsync(project.ProjectId);
            _status.Text = "已添加工程。请核对产品型号与客户代码。";
            _changed();
        });
    }

    private async void Save_Click(object sender, RoutedEventArgs e)
    {
        if (!CanChange() || Selected is not { } row) return;
        var name = _name.Text;
        var model = _model.Text;
        var customer = _customer.Text;
        await ModifyAsync(async () =>
        {
            await _registry.UpdateProjectAsync(row.Project.ProjectId, name, model, customer);
            _changed();
            await RefreshAsync(row.Project.ProjectId);
            _status.Text = "工程名称、型号和客户已保存。";
        });
    }

    private async void Relocate_Click(object sender, RoutedEventArgs e)
    {
        if (!CanChange() || Selected is not { } row) return;
        var dialog = new OpenFileDialog
        {
            Title = "重新定位原 ECU 工程",
            Filter = "ECU 工程 (*.autotest)|*.autotest",
            CheckFileExists = true
        };
        if (dialog.ShowDialog(this) != true) return;
        await ModifyAsync(async () =>
        {
            await _registry.RelocateAsync(row.Project.ProjectId, dialog.FileName);
            _changed();
            await RefreshAsync(row.Project.ProjectId);
            _status.Text = "工程已重新定位。";
        });
    }

    private async void Remove_Click(object sender, RoutedEventArgs e)
    {
        if (!CanChange() || Selected is not { } row) return;
        if (MessageBox.Show(this, "从当前工位移除工程“" + row.Name +
                "”？\n不会删除工程文件及其资源。",
                "移除工程", MessageBoxButton.YesNo, MessageBoxImage.Question,
                MessageBoxResult.No) != MessageBoxResult.Yes)
            return;
        await ModifyAsync(async () =>
        {
            await _registry.RemoveAsync(row.Project.ProjectId);
            _changed();
            await RefreshAsync();
            _status.Text = "已移除工位关联，工程文件没有删除。";
        });
    }

    private async Task ModifyAsync(Func<Task> action)
    {
        if (_busy) return;
        _busy = true;
        SetEditorEnabled(false);
        _status.Text = "";
        try { await action(); }
        catch (Exception error) when (error is not OutOfMemoryException)
        {
            _status.Text = "操作未保存：" + error.Message;
        }
        finally
        {
            _busy = false;
            SetEditorEnabled(Selected is not null);
        }
    }
}
