using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Data;
using System.Windows.Input;
using System.Windows.Media;
using AutoTest.Desktop.Projects;
using AutoTest.Specialists.Flash;
using AutoTest.Projects.Project;
using Microsoft.Win32;

namespace AutoTest.Desktop.Shell;

/// <summary>
/// 生产端只维护工位可用工程的关联与位置，不编辑 ECU 工程定义。
/// 工程名称、产品型号及客户代码由工程调试端负责保存。
/// </summary>
public sealed class StationEcuProjectsWindow : Window
{
    private readonly StationEcuProjectRegistry _registry;
    private readonly Func<bool> _canEdit;
    private readonly Action _changed;
    private readonly DataGrid _projects = new();
    private readonly TextBlock _name = new();
    private readonly TextBlock _model = new();
    private readonly TextBlock _customer = new();
    private readonly TextBlock _resources = new();
    private readonly TextBlock _location = new();
    private readonly TextBlock _status = new();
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
        _relocate = MakeButton("重新定位", Relocate_Click);
        _remove = MakeButton("移除工程", Remove_Click);
        BuildWindow();
        Loaded += async (_, _) =>
        {
            try
            {
                DesktopWindowSizing.FitToVisibleWorkspace(this);
                await RefreshAsync();
            }
            catch (Exception error) when (error is not OutOfMemoryException and
                not AccessViolationException)
            {
                // A damaged station registry is a repairable data error, not
                // a global WPF dispatcher crash. Keep the original file and
                // let the operator reselect/relink when storage is available.
                _projects.ItemsSource = null;
                await ShowSelectionAsync();
                _status.Text = "无法读取工位工程列表：" + error.Message +
                    "。原始文件未修改，请检查保存位置或恢复有效记录。";
            }
        };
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
            Text = "工程详情",
            FontSize = 17,
            FontWeight = FontWeights.SemiBold,
            Margin = new Thickness(0, 0, 0, 12)
        });

        detailStack.Children.Add(Field("工程名称", _name));
        detailStack.Children.Add(Field("产品型号", _model));
        detailStack.Children.Add(Field("客户代码", _customer));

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

    private static StackPanel Field(string title, TextBlock output)
    {
        output.MinHeight = 30;
        output.Margin = new Thickness(0, 4, 0, 12);
        output.TextWrapping = TextWrapping.Wrap;
        output.FontWeight = FontWeights.SemiBold;
        output.Foreground = ColorBrush(0x24, 0x47, 0x65);
        var stack = new StackPanel();
        stack.Children.Add(new TextBlock
        {
            Text = title,
            Foreground = ColorBrush(0x4C, 0x64, 0x79)
        });
        stack.Children.Add(output);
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
                var overview = await ProjectResourceOverviewReader.ReadAsync(
                    detail.Definition, detail.Project.ManifestPath);
                var resourceText = overview.OperatorSummary;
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
        var enabled = selected is not null && !_busy && _canEdit();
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
            if (!_canEdit())
                throw new InvalidOperationException(
                    "工位已开始检测，本次导入尚未登记到工程列表。");
            await _registry.AddAsync(project);
            await RefreshAsync(project.ProjectId);
            _status.Text = "工程已添加。型号和客户由工程调试端维护。";
            _changed();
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
            _status.Text = "已从工位移除，工程文件已保留。";
        });
    }

    private async Task ModifyAsync(Func<Task> action)
    {
        if (_busy) return;
        _busy = true;
        SetEditorEnabled(false);
        _status.Text = "";
        try
        {
            if (!_canEdit())
                throw new InvalidOperationException(
                    "工位正在执行检测，当前不能修改工程列表。");
            await action();
        }
        catch (Exception error) when (error is not OutOfMemoryException)
        {
            _status.Text = "操作未保存：" + error.Message;
        }
        finally
        {
            _busy = false;
            SetEditorEnabled(Selected is not null && _canEdit());
        }
    }
}
