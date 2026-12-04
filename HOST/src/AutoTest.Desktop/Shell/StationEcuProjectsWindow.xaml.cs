using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Data;
using System.Windows.Media;
using System.Windows.Threading;
using Prism.Mvvm;
using AutoTest.Desktop.Projects;
using AutoTest.Projects.Project;
using Microsoft.Win32;

namespace AutoTest.Desktop.Shell;

/// <summary>
/// A compact list of ECU projects installed at this station.
/// Barcode input never opens this window; routine production only scans.
/// </summary>
public sealed class StationEcuProjectsWindow : Window
{
    private readonly StationEcuProjectRegistry _registry;
    private readonly Func<bool> _canEdit;
    private readonly Action _changed;
    private bool _busy;
    private readonly DataGrid ProjectsGrid = new();
    private readonly TextBlock StatusText = new();
    private readonly DataGridTextColumn _nameColumn = new();
    private readonly DataGridTextColumn _markerColumn = new();

    // Editable UI projection only. The persisted station route and actual
    // project manifest are changed by their services after cell commit.
    private sealed class EditableRoute(StationEcuRoute route) : BindableBase
    {
        private string _name = route.Project.ProjectName;
        private string _marker = route.Marker;
        public StationEcuRoute Original { get; } = route;
        public string Name
        {
            get => _name;
            set => SetProperty(ref _name, value);
        }
        public string Marker
        {
            get => _marker;
            set => SetProperty(ref _marker, value);
        }
        public void Restore()
        {
            Name = Original.Project.ProjectName;
            Marker = Original.Marker;
        }
    }

    public StationEcuProjectsWindow(StationEcuProjectRegistry registry,
        Func<bool> canEdit, Action changed)
    {
        _registry = registry;
        _canEdit = canEdit;
        _changed = changed;
        InitializeVisualTree();
        Loaded += Window_Loaded;
    }

    /// <summary>
    /// 本窗口不再使用 XAML/BAML 生成连接表。
    /// 历史版本曾将 TextBox 改为 Button，导致生成的 connectionId 类型不一致；
    /// 后续重命名又造成 pack URI 找不到资源。这里直接构建唯一的控件树，
    /// 不改变工程绑定和扫码匹配逻辑。
    /// </summary>
    private void InitializeVisualTree()
    {
        Title = "ECU 工程管理";
        Width = 670;
        Height = 470;
        MinWidth = 570;
        MinHeight = 380;
        WindowStartupLocation = WindowStartupLocation.CenterOwner;
        Background = ColorBrush(0xF5, 0xF7, 0xFA);
        Foreground = ColorBrush(0x25, 0x39, 0x4D);
        FontFamily = new FontFamily("Microsoft YaHei UI");
        FontSize = 13;

        var grid = new Grid { Margin = new Thickness(18) };
        grid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        grid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        grid.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });
        grid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        grid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });

        var header = new DockPanel { Margin = new Thickness(0, 0, 0, 15) };
        var add = MakeButton("添加工程", AddProject_Click);
        add.Padding = new Thickness(16, 9, 16, 9);
        add.Background = ColorBrush(0x19, 0x6D, 0xB0);
        add.Foreground = Brushes.White;
        add.BorderThickness = new Thickness(0);
        add.FontWeight = FontWeights.SemiBold;
        DockPanel.SetDock(add, Dock.Right);
        header.Children.Add(add);
        header.Children.Add(new TextBlock
        {
            Text = "ECU 工程",
            FontSize = 20,
            FontWeight = FontWeights.SemiBold,
            VerticalAlignment = VerticalAlignment.Center
        });
        Grid.SetRow(header, 0);
        grid.Children.Add(header);

        var separator = new Border
        {
            Height = 1,
            Background = ColorBrush(0xDA, 0xE3, 0xEC),
            Margin = new Thickness(0, 0, 0, 10)
        };
        Grid.SetRow(separator, 1);
        grid.Children.Add(separator);

        ProjectsGrid.AutoGenerateColumns = false;
        ProjectsGrid.IsReadOnly = false;
        ProjectsGrid.CanUserAddRows = false;
        ProjectsGrid.RowHeaderWidth = 0;
        ProjectsGrid.ColumnHeaderHeight = 38;
        ProjectsGrid.RowHeight = 43;
        ProjectsGrid.SelectionMode = DataGridSelectionMode.Single;
        ProjectsGrid.GridLinesVisibility = DataGridGridLinesVisibility.Horizontal;
        ProjectsGrid.HorizontalGridLinesBrush = ColorBrush(0xE4, 0xEA, 0xF0);
        ProjectsGrid.BorderBrush = ColorBrush(0xDA, 0xE3, 0xEC);
        ProjectsGrid.Background = Brushes.White;
        // WPF DataGrid enters edit mode on double click or F2.
        // Text changes are committed on leaving the cell or pressing Enter;
        // Escape cancels them without writing any file.
        _nameColumn.Header = "工程名称（双击修改）";
        _nameColumn.Width = new DataGridLength(1, DataGridLengthUnitType.Star);
        _nameColumn.Binding = new Binding(nameof(EditableRoute.Name))
        {
            Mode = BindingMode.TwoWay,
            UpdateSourceTrigger = UpdateSourceTrigger.LostFocus
        };
        _markerColumn.Header = "扫码识别标记（双击修改）";
        _markerColumn.Width = new DataGridLength(220);
        _markerColumn.Binding = new Binding(nameof(EditableRoute.Marker))
        {
            Mode = BindingMode.TwoWay,
            UpdateSourceTrigger = UpdateSourceTrigger.LostFocus
        };
        ProjectsGrid.Columns.Add(_nameColumn);
        ProjectsGrid.Columns.Add(_markerColumn);
        ProjectsGrid.BeginningEdit += ProjectsGrid_BeginningEdit;
        ProjectsGrid.CellEditEnding += ProjectsGrid_CellEditEnding;
        Grid.SetRow(ProjectsGrid, 2);
        grid.Children.Add(ProjectsGrid);

        StatusText.Foreground = ColorBrush(0xA3, 0x33, 0x2C);
        StatusText.Margin = new Thickness(0, 10, 0, 2);
        StatusText.TextWrapping = TextWrapping.Wrap;
        Grid.SetRow(StatusText, 3);
        grid.Children.Add(StatusText);

        var footer = new DockPanel { Margin = new Thickness(0, 12, 0, 0) };
        var close = MakeButton("关闭", Close_Click);
        close.Padding = new Thickness(18, 8, 18, 8);
        DockPanel.SetDock(close, Dock.Right);
        footer.Children.Add(close);

        var actions = new StackPanel { Orientation = Orientation.Horizontal };
        var remove = MakeButton("移除工程", RemoveProject_Click);
        remove.Padding = new Thickness(13, 8, 13, 8);
        remove.Foreground = ColorBrush(0xA3, 0x33, 0x2C);
        actions.Children.Add(remove);
        footer.Children.Add(actions);
        Grid.SetRow(footer, 4);
        grid.Children.Add(footer);

        Content = grid;
    }

    private static SolidColorBrush ColorBrush(byte red, byte green, byte blue) =>
        new(Color.FromRgb(red, green, blue));

    private static Button MakeButton(string title, RoutedEventHandler handler)
    {
        var button = new Button
        {
            Content = title,
            Background = Brushes.White,
            BorderBrush = ColorBrush(0xCA, 0xD7, 0xE4)
        };
        button.Click += handler;
        return button;
    }

    private async void Window_Loaded(object sender, RoutedEventArgs e) =>
        await RefreshAsync();

    private async Task RefreshAsync()
    {
        try
        {
            var selectedProjectId = (ProjectsGrid.SelectedItem as EditableRoute)?
                .Original.Project.ProjectId;
            var rows = (await _registry.ListAsync()).Select(route => new EditableRoute(route))
                .ToArray();
            ProjectsGrid.ItemsSource = rows;
            ProjectsGrid.SelectedItem = rows.FirstOrDefault(row =>
                row.Original.Project.ProjectId == selectedProjectId);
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

    private void ProjectsGrid_BeginningEdit(object sender, DataGridBeginningEditEventArgs e)
    {
        if (!_busy && _canEdit()) return;
        e.Cancel = true;
        StatusText.Text = "正在执行检测，结束后才能修改 ECU 工程。";
    }

    private void ProjectsGrid_CellEditEnding(object sender, DataGridCellEditEndingEventArgs e)
    {
        if (e.EditAction != DataGridEditAction.Commit ||
            e.Row.Item is not EditableRoute row ||
            e.EditingElement is not TextBox input)
            return;

        var renameProject = ReferenceEquals(e.Column, _nameColumn);
        var renameMarker = ReferenceEquals(e.Column, _markerColumn);
        if (!renameProject && !renameMarker) return;
        var proposed = input.Text.Trim();

        // Wait for the DataGrid cell to finish its own edit transaction before
        // replacing ItemsSource. This also avoids readonly record TwoWay errors.
        Dispatcher.BeginInvoke(new Action(() =>
        {
            _ = SaveEditedCellAsync(row, renameProject, proposed);
        }), DispatcherPriority.Background);
    }

    private async Task SaveEditedCellAsync(EditableRoute row, bool renameProject,
        string proposed)
    {
        var existing = renameProject ? row.Original.Project.ProjectName : row.Original.Marker;
        if (string.Equals(proposed, existing, StringComparison.Ordinal))
        {
            row.Restore();
            return;
        }
        if (_busy || !_canEdit())
        {
            row.Restore();
            StatusText.Text = "正在执行检测，结束后才能修改 ECU 工程。";
            return;
        }

        _busy = true;
        ProjectsGrid.IsEnabled = false;
        try
        {
            if (renameProject)
            {
                // Changes the REAL .autotest project name and its path, then
                // repairs station references while retaining the marker.
                await _registry.RenameProjectAsync(row.Original.Project, proposed);
            }
            else
            {
                await _registry.RenameMarkerAsync(row.Original.Marker, proposed);
            }

            _changed();
            await RefreshAsync();
            if (StatusText.Text.Length == 0)
                StatusText.Text = "已保存。";
        }
        catch (Exception error) when (error is not OutOfMemoryException)
        {
            row.Restore();
            StatusText.Text = "修改未保存：" + error.Message;
        }
        finally
        {
            ProjectsGrid.IsEnabled = true;
            _busy = false;
        }
    }

    private async void RemoveProject_Click(object sender, RoutedEventArgs e)
    {
        if (ProjectsGrid.SelectedItem is not EditableRoute row)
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
            "移除 " + row.Original.Project.ProjectName + " 的扫码对应关系？" +
            "\n不会删除工程文件。",
            "移除工程", MessageBoxButton.YesNo, MessageBoxImage.Question,
            MessageBoxResult.No) != MessageBoxResult.Yes)
            return;
        await ModifyAsync(async () =>
        {
            await _registry.UnbindAsync(row.Original.Marker);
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
        catch (Exception error) when (error is not OutOfMemoryException)
        {
            StatusText.Text = "操作未完成：" + error.Message;
        }
        finally { _busy = false; }
    }

    private void Close_Click(object sender, RoutedEventArgs e) => Close();
}
