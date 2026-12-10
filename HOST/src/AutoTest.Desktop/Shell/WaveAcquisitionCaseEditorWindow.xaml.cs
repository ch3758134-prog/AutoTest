using System.Collections.ObjectModel;
using System.ComponentModel;
using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Threading;
using AutoTest.Desktop.Testing;

namespace AutoTest.Desktop.Shell;

/// <summary>
/// Modal editor of a disconnected acquisition-case draft. No property or
/// collection edit can write a project file or activate an ECU output.
/// </summary>
public partial class WaveAcquisitionCaseEditorWindow : Window, INotifyPropertyChanged
{
    private readonly WaveStimulusRecipe _original;
    private readonly IReadOnlyList<MappingChoice> _availableSignals;
    private readonly DispatcherTimer _undoTimer = new()
    {
        Interval = TimeSpan.FromMilliseconds(500)
    };
    private readonly Stack<WaveStimulusStepData[]> _undo = new();
    private readonly Stack<WaveStimulusStepData[]> _redo = new();
    private WaveStimulusStepData[] _known = [];
    private WaveStimulusRow? _selectedAction;
    private string[] _selectedSignals;
    private bool _restoring;
    private Point? _dragStart;
    private WaveStimulusRow? _dragItem;

    public event PropertyChangedEventHandler? PropertyChanged;
    public ObservableCollection<WaveStimulusRow> Actions { get; } = new();
    public string CaseName { get; set; }
    public string SelectedSignalTitle => _selectedSignals.Length == 0
        ? "请选择 DBC 信号…" :
        _selectedSignals.Length == 1 ? _selectedSignals[0] :
        _selectedSignals.Length + " 路 · " + string.Join("、", _selectedSignals.Take(3)) +
        (_selectedSignals.Length > 3 ? "…" : "");
    public WaveStimulusRow? SelectedAction
    {
        get => _selectedAction;
        set
        {
            if (ReferenceEquals(value, _selectedAction)) return;
            _selectedAction = value;
            PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(SelectedAction)));
        }
    }
    public WaveStimulusRecipe? Result { get; private set; }
    public Action<WaveStimulusRecipe>? Commit { get; set; }

    public WaveAcquisitionCaseEditorWindow(WaveStimulusRecipe original,
        IReadOnlyList<MappingChoice> availableSignals)
    {
        _original = original;
        _availableSignals = availableSignals;
        _selectedSignals = original.Signals.Take(12).ToArray();
        CaseName = original.Name;
        foreach (var data in original.Steps)
            Append(WaveStimulusRow.From(data));
        _known = Snapshot();
        _undoTimer.Tick += (_, _) => CommitEdit();
        InitializeComponent();
        DataContext = this;
        SelectedAction = Actions.FirstOrDefault();
        ActionList.SelectedItem = SelectedAction;
        Loaded += (_, _) =>
        {
            DesktopWindowSizing.FitToVisibleWorkspace(this);
            CaseNameInput.Focus();
            CaseNameInput.SelectAll();
        };
        Closed += (_, _) => _undoTimer.Stop();
    }

    private void Append(WaveStimulusRow row)
    {
        row.PropertyChanged += RowChanged;
        Actions.Add(row);
    }

    private void RowChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (_restoring) return;
        _undoTimer.Stop();
        _undoTimer.Start();
    }

    private WaveStimulusStepData[] Snapshot() =>
        Actions.Select(action => action.Snapshot()).ToArray();

    private static bool Same(WaveStimulusStepData[] left, WaveStimulusStepData[] right) =>
        left.SequenceEqual(right);

    private void CommitEdit()
    {
        _undoTimer.Stop();
        if (_restoring) return;
        var current = Snapshot();
        if (Same(current, _known)) return;
        _undo.Push(_known);
        _known = current;
        _redo.Clear();
        if (_undo.Count > 100)
        {
            // Bound history while keeping the most recent operations.
            var last = _undo.Take(100).Reverse().ToArray();
            _undo.Clear();
            foreach (var item in last) _undo.Push(item);
        }
    }

    private void Modify(Action action)
    {
        CommitEdit();
        _restoring = true;
        try { action(); }
        finally { _restoring = false; }
        CommitEdit();
        ActionList.ScrollIntoView(SelectedAction);
    }

    private void Restore(WaveStimulusStepData[] snapshot)
    {
        _restoring = true;
        try
        {
            foreach (var item in Actions)
                item.PropertyChanged -= RowChanged;
            Actions.Clear();
            foreach (var data in snapshot)
                Append(WaveStimulusRow.From(data));
            SelectedAction = Actions.FirstOrDefault();
            ActionList.SelectedItem = SelectedAction;
            _known = Snapshot();
        }
        finally { _restoring = false; }
    }

    private void Undo()
    {
        CommitEdit();
        if (_undo.Count == 0) return;
        _redo.Push(Snapshot());
        Restore(_undo.Pop());
    }

    private void Redo()
    {
        CommitEdit();
        if (_redo.Count == 0) return;
        _undo.Push(Snapshot());
        Restore(_redo.Pop());
    }

    private void AddAction_Click(object sender, RoutedEventArgs e)
    {
        if (sender is not FrameworkElement { Tag: string kind }) return;
        if (Actions.Count >= 100)
        {
            MessageBox.Show(this, "一个采集用例最多包含 100 个动作。",
                "添加动作", MessageBoxButton.OK, MessageBoxImage.Information);
            return;
        }
        Modify(() =>
        {
            var row = new WaveStimulusRow { Kind = kind };
            var index = SelectedAction is null ? Actions.Count :
                Actions.IndexOf(SelectedAction) + 1;
            row.PropertyChanged += RowChanged;
            Actions.Insert(index, row);
            SelectedAction = row;
            ActionList.SelectedItem = row;
        });
        FocusSelectedAction();
    }

    private void CopyAction_Click(object sender, RoutedEventArgs e)
    {
        if (SelectedAction is not { } selected || Actions.Count >= 100) return;
        Modify(() =>
        {
            var copy = WaveStimulusRow.From(selected.Snapshot());
            copy.PropertyChanged += RowChanged;
            Actions.Insert(Actions.IndexOf(selected) + 1, copy);
            SelectedAction = copy;
            ActionList.SelectedItem = copy;
        });
    }

    private void DeleteAction_Click(object sender, RoutedEventArgs e)
    {
        if (SelectedAction is not { } selected) return;
        Modify(() =>
        {
            var position = Actions.IndexOf(selected);
            selected.PropertyChanged -= RowChanged;
            Actions.Remove(selected);
            SelectedAction = Actions.ElementAtOrDefault(Math.Min(position, Actions.Count - 1));
            ActionList.SelectedItem = SelectedAction;
        });
    }

    private void Move(int direction)
    {
        if (SelectedAction is not { } item) return;
        var oldIndex = Actions.IndexOf(item);
        var newIndex = oldIndex + direction;
        if (oldIndex < 0 || newIndex < 0 || newIndex >= Actions.Count) return;
        Modify(() =>
        {
            Actions.Move(oldIndex, newIndex);
            SelectedAction = item;
            ActionList.SelectedItem = item;
        });
    }

    private void MoveUp_Click(object sender, RoutedEventArgs e) => Move(-1);
    private void MoveDown_Click(object sender, RoutedEventArgs e) => Move(1);
    private void Undo_Click(object sender, RoutedEventArgs e) => Undo();
    private void Redo_Click(object sender, RoutedEventArgs e) => Redo();

    private static ListBoxItem? ItemFrom(DependencyObject? element)
    {
        while (element is not null)
        {
            if (element is ListBoxItem item) return item;
            element = element is Visual or System.Windows.Media.Media3D.Visual3D
                ? VisualTreeHelper.GetParent(element)
                : LogicalTreeHelper.GetParent(element);
        }
        return null;
    }

    private void ActionList_RightClick(object sender, MouseButtonEventArgs e)
    {
        var item = ItemFrom(e.OriginalSource as DependencyObject);
        if (item is not null) item.IsSelected = true;
    }

    private void ActionList_MouseDown(object sender, MouseButtonEventArgs e)
    {
        _dragStart = e.GetPosition(ActionList);
        _dragItem = ItemFrom(e.OriginalSource as DependencyObject)?.DataContext
            as WaveStimulusRow;
    }

    private void ActionList_MouseMove(object sender, MouseEventArgs e)
    {
        if (_dragStart is not { } origin || _dragItem is not { } item ||
            e.LeftButton != MouseButtonState.Pressed) return;
        var current = e.GetPosition(ActionList);
        if (Math.Abs(current.X - origin.X) < SystemParameters.MinimumHorizontalDragDistance &&
            Math.Abs(current.Y - origin.Y) < SystemParameters.MinimumVerticalDragDistance)
            return;
        _dragStart = null;
        _ = DragDrop.DoDragDrop(ActionList,
            new DataObject(typeof(WaveStimulusRow), item), DragDropEffects.Move);
        _dragItem = null;
    }

    private void ActionList_DragOver(object sender, DragEventArgs e)
    {
        e.Effects = e.Data.GetDataPresent(typeof(WaveStimulusRow))
            ? DragDropEffects.Move : DragDropEffects.None;
        e.Handled = true;
    }

    private void ActionList_Drop(object sender, DragEventArgs e)
    {
        _dragStart = null;
        var source = e.Data.GetData(typeof(WaveStimulusRow)) as WaveStimulusRow;
        var target = ItemFrom(e.OriginalSource as DependencyObject)?.DataContext
            as WaveStimulusRow;
        if (source is null || target is null || ReferenceEquals(source, target))
            return;
        var from = Actions.IndexOf(source);
        var to = Actions.IndexOf(target);
        if (from < 0 || to < 0) return;
        Modify(() =>
        {
            Actions.Move(from, to);
            SelectedAction = source;
            ActionList.SelectedItem = source;
        });
        e.Handled = true;
    }

    private void ActionList_DoubleClick(object sender, MouseButtonEventArgs e)
    {
        var item = ItemFrom(e.OriginalSource as DependencyObject);
        if (item is null) return;
        item.IsSelected = true;
        FocusSelectedAction();
        e.Handled = true;
    }

    private void FocusAction_Click(object sender, RoutedEventArgs e) =>
        FocusSelectedAction();

    private void FocusSelectedAction()
    {
        switch (SelectedAction?.Kind)
        {
            case "KeyHold": KeyChoice.Focus(); break;
            case "CanOnce":
            case "CanPeriodic": CanIdInput.Focus(); CanIdInput.SelectAll(); break;
            case "Wait": TimeInput.Focus(); TimeInput.SelectAll(); break;
            default: ActionKindBox.Focus(); break;
        }
    }

    private void ActionKind_Wheel(object sender, MouseWheelEventArgs e)
    {
        // Scrolling a long editor must not silently switch the action kind.
        if (sender is ComboBox { IsDropDownOpen: false }) e.Handled = true;
    }

    private void ChooseSignal_Click(object sender, RoutedEventArgs e)
    {
        if (_availableSignals.Count == 0)
        {
            MessageBox.Show(this, "工程当前 DBC 没有可选信号。",
                "采集信号", MessageBoxButton.OK, MessageBoxImage.Information);
            return;
        }
        var dialog = new WaveAcquisitionSignalPickerDialog(_availableSignals,
            _selectedSignals)
        { Owner = this };
        if (dialog.ShowDialog() != true ||
            dialog.SelectedChoices.Count is < 1 or > 12) return;
        _selectedSignals = dialog.SelectedChoices.Select(x => x.Mapping.Name).ToArray();
        PropertyChanged?.Invoke(this,
            new PropertyChangedEventArgs(nameof(SelectedSignalTitle)));
    }

    private void ChooseCan_Click(object sender, RoutedEventArgs e)
    {
        if (SelectedAction is not { } selected ||
            selected.Kind is not ("CanOnce" or "CanPeriodic")) return;
        var dialog = new WaveCanDbcEditorDialog(_availableSignals, selected)
        { Owner = this };
        if (dialog.ShowDialog() != true || dialog.SelectedChoice is not { } choice ||
            dialog.SelectedPayload is not { } bytes) return;
        // The draft owns the raw CAN frame; DBC is only an editing aid.
        var message = choice.Message!;
        selected.Target = "0x" + message.ArbitrationId.ToString("X");
        selected.Extended = message.IsExtended;
        selected.Data = string.Join(" ", bytes.Select(x => x.ToString("X2")));
        selected.DbcAssetId = choice.Mapping.Asset.Value;
        selected.DbcMessageId = message.Id;
        selected.DbcMessageTitle = choice.DisplayNames?.MessageLabel(message) ?? message.Name;
    }

    private void ChooseKeys_Click(object sender, RoutedEventArgs e)
    {
        if (SelectedAction is not { Kind: "KeyHold" } selected) return;
        var selectedKeys = selected.Target.Split([',', '，', ' ', ';', '+', '、'],
            StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
        var cells = Enumerable.Range(1, 20).Select(index => new CheckBox
        {
            Content = "K" + index,
            Tag = index,
            IsChecked = selectedKeys.Contains("K" + index,
                StringComparer.OrdinalIgnoreCase),
            Margin = new Thickness(8), FontSize = 14
        }).ToArray();
        var grid = new UniformGrid { Columns = 5, Rows = 4 };
        foreach (var cell in cells) grid.Children.Add(cell);
        var layout = new DockPanel { Margin = new Thickness(16) };
        var buttons = new StackPanel { Orientation = Orientation.Horizontal,
            HorizontalAlignment = HorizontalAlignment.Right };
        var cancel = new Button { Content = "取消", Width = 85, Height = 33,
            IsCancel = true, Margin = new Thickness(0, 0, 8, 0) };
        var confirm = new Button { Content = "确定", Width = 98, Height = 33 };
        buttons.Children.Add(cancel);
        buttons.Children.Add(confirm);
        DockPanel.SetDock(buttons, Dock.Bottom);
        layout.Children.Add(buttons);
        layout.Children.Add(grid);
        var picker = new Window
        {
            Title = "选择 KEY 组合", Owner = this, Width = 510, Height = 335,
            MinWidth = 440, MinHeight = 300,
            WindowStartupLocation = WindowStartupLocation.CenterOwner,
            ShowInTaskbar = false, Content = layout
        };
        confirm.Click += (_, _) =>
        {
            if (!cells.Any(cell => cell.IsChecked == true))
            {
                MessageBox.Show(picker, "请至少选择一个 KEY。释放请添加 KEY 释放动作。",
                    "KEY 选择", MessageBoxButton.OK, MessageBoxImage.Information);
                return;
            }
            picker.DialogResult = true;
        };
        if (picker.ShowDialog() == true)
            selected.Target = string.Join(",", cells.Where(x => x.IsChecked == true)
                .Select(x => "K" + x.Tag));
    }

    private void Editor_PreviewKeyDown(object sender, KeyEventArgs e)
    {
        var ctrl = Keyboard.Modifiers == ModifierKeys.Control;
        var inText = Keyboard.FocusedElement is TextBoxBase;
        if (ctrl && e.Key == Key.S)
        {
            Save();
            e.Handled = true;
        }
        else if (!inText && ctrl && e.Key == Key.D)
        {
            CopyAction_Click(sender, e);
            e.Handled = true;
        }
        else if (!inText && ctrl && e.Key == Key.Z)
        {
            Undo();
            e.Handled = true;
        }
        else if (!inText && ctrl && e.Key == Key.Y)
        {
            Redo();
            e.Handled = true;
        }
        else if (!inText && Keyboard.Modifiers == ModifierKeys.Alt &&
            e.Key is Key.Up or Key.Down)
        {
            Move(e.Key == Key.Up ? -1 : 1);
            e.Handled = true;
        }
        else if (!inText && e.Key == Key.Delete && ActionList.IsKeyboardFocusWithin)
        {
            DeleteAction_Click(sender, e);
            e.Handled = true;
        }
    }

    private void Save_Click(object sender, RoutedEventArgs e) => Save();

    private void Save()
    {
        CommitEdit();
        try
        {
            var name = CaseNameInput.Text.Trim();
            if (name.Length is < 1 or > 80)
                throw new InvalidDataException("请输入 1～80 个字符的用例名称。");
            if (_selectedSignals.Length is < 1 or > 12 ||
                _selectedSignals.Distinct(StringComparer.OrdinalIgnoreCase).Count() !=
                    _selectedSignals.Length ||
                _selectedSignals.Any(name => !_availableSignals.Any(choice =>
                    string.Equals(choice.Mapping.Name, name,
                        StringComparison.OrdinalIgnoreCase))))
                throw new InvalidDataException("请从当前 DBC 选择 1～12 路不同的采集信号。");
            if (Actions.Count is < 1 or > 100)
                throw new InvalidDataException("请添加 1～100 个动作。");
            var result = _original with
            {
                Name = name,
                Steps = Snapshot(),
                Signals = _selectedSignals.ToArray(),
                ResponseTailSeconds = 0
            };
            _ = WaveStimulusRecipeCompiler.Compile(result);
            if (Commit is null)
                throw new InvalidOperationException("未设置采集用例保存操作。");
            // A failed project save must leave the draft editor open.
            Commit(result);
            Result = result;
            DialogResult = true;
        }
        catch (Exception error) when (error is not OutOfMemoryException)
        {
            MessageBox.Show(this, error.Message, "采集用例配置", MessageBoxButton.OK,
                MessageBoxImage.Warning);
        }
    }

    private void Cancel_Click(object sender, RoutedEventArgs e) =>
        DialogResult = false;
}
