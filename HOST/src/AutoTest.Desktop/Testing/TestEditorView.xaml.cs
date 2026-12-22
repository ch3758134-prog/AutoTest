using System.Collections.ObjectModel;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Threading;
using AutoTest.Desktop.Shell;

namespace AutoTest.Desktop.Testing;

/// <summary>Professional TEST TreeGrid backed by one validated TEST editor transaction.</summary>
public partial class TestEditorView : UserControl
{
    private readonly TestEditorViewModel _viewModel;
    private readonly MainWindowViewModel? _shell;
    private TestStepInspector? _inspector;
    private bool _inspectorInitialized;
    private bool _restoringProfessionalTree;
    private bool _treeExpansionRestoreQueued;
    private readonly HashSet<string> _expandedNodeKeys = new(StringComparer.Ordinal);
    private readonly HashSet<string> _collapsedNodeKeys = new(StringComparer.Ordinal);
    private IReadOnlyList<TestActionOption> _paletteActions = Array.Empty<TestActionOption>();
    private TestActionOption[] _visiblePaletteActions = [];
    private StepPaletteSection[] _paletteSections = [];
    private string _paletteSection = "common";
    private bool _changingPaletteCategory;
    private bool _focusPrimaryOnNextInspector;
    private bool _committingQuickValue;
    private StepTreeItem? _activeQuickItem;
    private bool _openingContinuousTestRun;
    public bool IsPropertyEditorOpen => StepPropertyOverlay.Visibility == Visibility.Visible;

    public TestEditorView(TestEditorViewModel viewModel,
        MainWindowViewModel? liveCanSource = null)
    {
        InitializeComponent();
        // Never let the grid directly move mutable view nodes: a real drag
        // reorders immutable TEST steps through the shared single-undo editor.

        _shell = liveCanSource;
        _viewModel = viewModel;
        DataContext = viewModel;
        RebuildVisibleRows();
        _viewModel.StepRoots.CollectionChanged += (_, _) =>
            QueueTreeExpansionRestore();
        _viewModel.ActiveRunStepChanged += FollowCurrentRunStep;
        _viewModel.InspectorRequested += ShowInspector;
        _viewModel.InspectorLoading += ShowInspectorLoading;
        _viewModel.ActionPaletteRequested += OpenActionPalette;
        _viewModel.AllowEditorAction = TryLeaveInspector;
        _viewModel.PropertyChanged += (_, changed) =>
        {
            if (changed.PropertyName == nameof(TestEditorViewModel.SelectedRow))
                Dispatcher.BeginInvoke(new Action(SyncProfessionalSelection),
                    DispatcherPriority.Background);
        };
        _viewModel.CanAutoPersist = () =>
            !IsPropertyEditorOpen && _activeQuickItem is null;
        Loaded += (_, _) =>
        {
            // A document tab can be unloaded/reloaded whenever the user switches
            // workspaces. Re-loading must NEVER reset an in-progress Inspector.
            if (_inspectorInitialized) return;
            _inspectorInitialized = true;
            _viewModel.ResetInspector();
            // Respect root-only expansion for large TEST documents. Targeted
            // search/run navigation expands just the required branch.
            SyncProfessionalSelection();
        };
    }

    private static string NodeIdentity(StepTreeItem item) => item.Kind switch
    {
        StepTreeItemKind.Step when item.Step is { } step =>
            "step:" + step.Id,
        StepTreeItemKind.Slot when item.Parent?.Step is { } owner =>
            "slot:" + owner.Id + ":" + item.SlotName,
        _ => "phase:" + item.Phase
    };

    private static int TreeDepth(StepTreeItem item)
    {
        var depth = 0;
        for (var parent = item.Parent; parent is not null; parent = parent.Parent)
            depth++;
        return depth;
    }

    private void RecordExpansion(StepTreeItem? item, bool expanded)
    {
        if (item is null || _viewModel.IsProjectingStepTree) return;
        var key = NodeIdentity(item);
        if (expanded)
        {
            _expandedNodeKeys.Add(key);
            _collapsedNodeKeys.Remove(key);
        }
        else
        {
            _expandedNodeKeys.Remove(key);
            _collapsedNodeKeys.Add(key);
        }
    }

    private void QueueTreeExpansionRestore()
    {
        if (!IsLoaded || _treeExpansionRestoreQueued) return;
        _treeExpansionRestoreQueued = true;
        Dispatcher.BeginInvoke(new Action(() =>
        {
            _treeExpansionRestoreQueued = false;
            RestoreTreeExpansion();
        }), DispatcherPriority.Loaded);
    }

    // The grid only receives visible rows. The canonical tree and all edits
    // remain owned by the TEST transaction, including drag reorder.
    public ObservableCollection<StepTreeItem> VisibleStepRows { get; } = new();

    private void RestoreTreeExpansion()
    {
        RebuildVisibleRows();
        SyncProfessionalSelection();
    }

    private void RebuildVisibleRows()
    {
        // DataGrid clears its selection when ItemsSource is cleared. Preserve
        // only identities still visible in the new projection, including across
        // immutable tree rebuilds. Hidden rows must never remain batch targets.
        var selectedKeys = ProfessionalStepsTree.SelectedItems.OfType<StepTreeItem>()
            .Select(NodeIdentity).ToHashSet(StringComparer.Ordinal);
        _restoringProfessionalTree = true;
        try
        {
            VisibleStepRows.Clear();
            void AddVisible(StepTreeItem item)
            {
                var key = NodeIdentity(item);
                item.IsExpanded = _expandedNodeKeys.Contains(key) ||
                    (item.Kind == StepTreeItemKind.Phase && !_collapsedNodeKeys.Contains(key));
                VisibleStepRows.Add(item);
                if (item.IsExpanded)
                    foreach (var child in item.Children) AddVisible(child);
            }
            foreach (var root in _viewModel.StepRoots) AddVisible(root);
            foreach (var row in VisibleStepRows.Where(row => selectedKeys.Contains(NodeIdentity(row))))
                ProfessionalStepsTree.SelectedItems.Add(row);
        }
        finally { _restoringProfessionalTree = false; }
        _viewModel.UpdateSelectedItems(ProfessionalStepsTree.SelectedItems.OfType<StepTreeItem>());
    }

    private void ProfessionalExpand_Click(object sender, RoutedEventArgs e)
    {
        if (sender is not FrameworkElement { DataContext: StepTreeItem item }) return;
        if (item.IsExpanded && _viewModel.SelectedItem is { } selected &&
            IsDescendantOf(selected, item))
        {
            if (!TryLeaveInspector()) return;
            _viewModel.SelectItem(item);
            if (!ReferenceEquals(_viewModel.SelectedItem, item)) return;
        }
        RecordExpansion(item, !item.IsExpanded);
        RebuildVisibleRows();
        SyncProfessionalSelection();
    }

    private static bool IsDescendantOf(StepTreeItem item, StepTreeItem ancestor)
    {
        for (var parent = item.Parent; parent is not null; parent = parent.Parent)
            if (ReferenceEquals(parent, ancestor)) return true;
        return false;
    }

    public bool HasPendingInspectorDraft =>
        IsPropertyEditorOpen || _inspector?.HasPendingEdits == true || _viewModel.HasNewStepDraft;

    /// <summary>
    /// Every navigation/command leaves this inspector only after its input is
    /// validated and applied to the undoable TEST draft. Invalid input remains
    /// visible and the previous step selection is preserved.
    /// </summary>
    public bool TryLeaveInspector()
    {
        if (_viewModel.IsApplyingInspector) return true;
        // An invalid inline value must block changing rows, tabs or searching;
        // the edit remains visibly in place instead of silently disappearing.
        if (!_committingQuickValue && _activeQuickItem is { } item &&
            !CommitProfessionalQuickValue(item))
            return false;
        if (IsPropertyEditorOpen)
            return TryDismissPropertyEditor();
        if (_viewModel.HasNewStepDraft) return false;
        return true;
    }

    /// <summary>
    /// Explicit save-on-close first validates/applies pending Inspector edits, then
    /// awaits real TEST document persistence. On failure both drafts stay in place.
    /// </summary>
    public async Task<bool> SaveForCloseAsync()
    {
        try
        {
            if (_activeQuickItem is { } item &&
                !CommitProfessionalQuickValue(item))
                return false;
            // Explicit save/close may finish a valid property draft. The
            // shell's idle autosave still skips documents with open overlays.
            if (!TryDismissPropertyEditor()) return false;
            return await _viewModel.SaveForCloseAsync();
        }
        catch (Exception error) when (error is not OutOfMemoryException)
        {
            // An unexpected persistence or editor exception must never crash a
            // WPF async-void Save button/keyboard handler or silently exit.
            System.Diagnostics.Trace.TraceError("TEST SaveForClose failed: " + error);
            MessageBox.Show(Window.GetWindow(this), "步骤或测试程序保存失败，草稿仍在本窗口中：\n" +
                error.Message, "保存未完成", MessageBoxButton.OK, MessageBoxImage.Warning);
            return false;
        }
    }

    private void ShowInspectorLoading(string selectedStepName)
    {
        _inspector = null;
        StepPropertyHost.Content = new TextBlock
        {
            Text = selectedStepName + "\n\n正在载入工程资源…",
            TextWrapping = TextWrapping.Wrap,
            FontSize = 13, Margin = new Thickness(18)
        };
        SetInspectorPopupOpen(true);
        StepPropertyOverlay.Focus();
    }

    private void ShowInspector(StepInspectorContext context)
    {
        if (context.Original is null) return;
        if (_inspector?.HasPendingEdits == true && !_viewModel.IsApplyingInspector) return;
        var editor = new TestStepInspector(context.Choices, context.ExistingMappings,
            context.Original, context.InitialActionKey, context.CaseOnly,
            context.PublicFlows, context.IfVariables, context.WaveCatalogError,
            context.CaptureOptions, context.WaveStandards, context.WaveStartSteps);
        editor.LoadWaveReferenceRequested = _viewModel.LoadWaveReferenceForInspector;
        editor.RefreshWavePreviewChoices();
        editor.ApplyRequested = _viewModel.ApplyInspector;
        editor.OpenWaveWorkbenchRequested = () =>
        {
            if (_shell is null)
                throw new InvalidOperationException("当前工程窗口没有可用的标准波形采集入口。");
            _shell.OpenWaveWorkbenchCommand.Execute();
        };
        editor.ReloadWaveProfilesAsync = _viewModel.LoadWaveProfilesForInspectorAsync;
        editor.ApplyFailureReason = () => _viewModel.StatusMessage;
        editor.Cancelled += () =>
        {
            if (!ReferenceEquals(_inspector, editor)) return;
            ClosePropertyOverlay();
            _viewModel.CancelInspectorEdit();
        };
        editor.AppliedSuccessfully += () =>
        {
            if (!ReferenceEquals(_inspector, editor)) return;
            // Canonical document is already updated. Close queues one debounced
            // persist; a direct Run or Ctrl+S awaits the same save contract.
            // Do not race a second async save from this synchronous event.
            var addNext = editor.AddNextAfterApply;
            ClosePropertyOverlay();
            if (addNext)
                Dispatcher.BeginInvoke(new Action(() =>
                {
                    // The insertion target comes from the selected TEST row;
                    // the centered chooser no longer anchors itself to a row button.
                    if (_viewModel.AddAfterCommand.CanExecute())
                        _viewModel.AddAfterCommand.Execute();
                }), DispatcherPriority.Background);
        };
        _inspector = editor;
        StepPropertyHost.Content = editor;
        SetInspectorPopupOpen(true);
        if (_focusPrimaryOnNextInspector)
        {
            _focusPrimaryOnNextInspector = false;
            Dispatcher.BeginInvoke(new Action(editor.FocusPrimary), DispatcherPriority.Input);
        }
        else StepPropertyOverlay.Focus();
    }

    private void ClosePropertyOverlay()
    {
        SetInspectorPopupOpen(false);
        StepPropertyHost.Content = null;
        _inspector = null;
        _focusPrimaryOnNextInspector = false;
        _viewModel.QueueAutoSave();
        ProfessionalStepsTree.Focus();
    }

    /// <summary>
    /// Floating editor sizing follows the existing step-specific inspector
    /// contract, without modifying TEST list width, scroll, selection or CAN
    /// observation. A draft must still pass the original apply/cancel contract.
    /// </summary>
    private void SetInspectorPopupOpen(bool open)
    {
        if (open)
        {
            // Keep the floating editor inside the visible TEST viewport.
            var width = Math.Max(220, EditorSurface.ActualWidth - 24);
            var height = Math.Max(210, EditorSurface.ActualHeight - 24);
            StepPropertyCard.Width = Math.Min(
                _inspector?.PreferredEditorWidth ?? 620, width);
            StepPropertyCard.Height = Math.Min(
                _inspector?.PreferredEditorHeight ?? 420, height);
        }
        StepPropertyOverlay.Visibility = open
            ? Visibility.Visible : Visibility.Collapsed;
    }

    private void StepPropertyOverlay_MouseLeftButtonDown(
        object sender, MouseButtonEventArgs e)
    {
        // An outside click is not Apply or Cancel. This protects unfinished
        // physical CAN/KEY/Wave parameters and validation errors.
        if (ReferenceEquals(e.OriginalSource, StepPropertyOverlay))
            e.Handled = true;
    }

    private void FinishPropertyOverlay_Click(object sender, RoutedEventArgs e) =>
        TryDismissPropertyEditor();

    public bool TryDismissPropertyEditor()
    {
        if (!IsPropertyEditorOpen) return !_viewModel.HasNewStepDraft;
        if (_viewModel.IsApplyingInspector) return false;
        if (_inspector is not { } editor)
        {
            // No editor exists yet, so there is nothing to apply. Keep a
            // provisional new step open until its editor is ready or cancelled.
            if (_viewModel.HasNewStepDraft) return false;
            ClosePropertyOverlay();
            _viewModel.CancelInspectorEdit(); // invalidate the outstanding request
            return true;
        }
        if (!editor.HasPendingEdits && !_viewModel.HasNewStepDraft)
        {
            ClosePropertyOverlay();
            return true;
        }
        // Reuse exactly the same validation and transaction as Apply.
        // On failure leave the editor and the original step intact.
        return editor.TryApplyChanges();
    }

    private void CancelPropertyOverlay_Click(object sender, RoutedEventArgs e)
    {
        ClosePropertyOverlay();
        _viewModel.CancelInspectorEdit();
    }

    private void OpenActionPalette(bool caseOnly)
    {
        _paletteActions = TestStepInspector.PaletteActions(caseOnly);
        _paletteSections = StepActionPaletteCatalog.Sections(_paletteActions);
        _paletteSection = caseOnly ? "all" : "common";
        PaletteHint.Text = DescribePaletteInsertion(_viewModel.SelectedItem, caseOnly);

        // 保留居中选择器；分类栏只在足以显示两列步骤卡片时占位。
        FitPaletteSurface(caseOnly);

        _changingPaletteCategory = true;
        try
        {
            PaletteCategories.ItemsSource = _paletteSections;
            PaletteCategories.SelectedItem = _paletteSections.FirstOrDefault(
                section => section.Key == _paletteSection);
            PaletteSearch.Clear();
        }
        finally { _changingPaletteCategory = false; }
        RefreshPaletteItems("");

        ActionPalette.PlacementTarget = EditorSurface;
        PositionPaletteSurface();
        ActionPalette.IsOpen = true;
        Dispatcher.BeginInvoke(new Action(() =>
        {
            PaletteSearch.Focus();
            PaletteSearch.SelectAll();
        }), DispatcherPriority.Input);
    }

    private void FitPaletteSurface(bool caseOnly)
    {
        var availableWidth = Math.Max(310, EditorSurface.ActualWidth);
        var availableHeight = Math.Max(330, EditorSurface.ActualHeight);
        PaletteSurface.Width = Math.Min(caseOnly ? 460 : 680, availableWidth - 20);
        PaletteSurface.Height = Math.Min(caseOnly ? 320 : 500, availableHeight - 20);

        // 158px 分类栏 + 两张 224px 卡片 + 两侧边距，不能在窄宽度强挤。
        var showRail = !caseOnly && PaletteSurface.Width >= 645;
        PaletteCategoryColumn.Width = new GridLength(showRail ? 158 : 0);
        PaletteCategoryPane.Visibility =
            showRail ? Visibility.Visible : Visibility.Collapsed;
        if (!showRail) _paletteSection = "all";
    }

    private void PositionPaletteSurface()
    {
        ActionPalette.HorizontalOffset = Math.Max(0,
            (EditorSurface.ActualWidth - PaletteSurface.Width) / 2);
        ActionPalette.VerticalOffset = Math.Max(0,
            (EditorSurface.ActualHeight - PaletteSurface.Height) / 2);
    }

    private void EditorSurface_SizeChanged(object sender, SizeChangedEventArgs e)
    {
        if (StepPropertyOverlay?.Visibility == Visibility.Visible)
            SetInspectorPopupOpen(true);

        if (ActionPalette?.IsOpen != true) return;
        // 缩放时保持选择窗与 TEST 编辑器居中，避免弹窗超界或挤压选择项。
        var caseOnly = _paletteActions.Count == 1 &&
            _paletteActions[0].Key == "case";
        FitPaletteSurface(caseOnly);
        if (PaletteCategoryPane.Visibility != Visibility.Visible)
        {
            // 窄窗口改为全部搜索时，隐藏的分类状态也必须同步。
            _changingPaletteCategory = true;
            try
            {
                PaletteCategories.SelectedItem = _paletteSections.FirstOrDefault(
                    section => section.Key == "all");
            }
            finally { _changingPaletteCategory = false; }
            RefreshPaletteItems(PaletteSearch.Text);
        }
        PositionPaletteSurface();
    }

    private static string DescribePaletteInsertion(StepTreeItem? target, bool caseOnly)
    {
        if (caseOnly) return "插入位置：当前 SWITCH 的 CASE 分支";
        if (target is null) return "插入位置：当前用例";
        return target.Kind switch
        {
            StepTreeItemKind.Phase =>
                $"插入位置：{StepUiCatalog.PhaseLabel(target.Phase)} 阶段末尾",
            StepTreeItemKind.Slot =>
                $"插入位置：{target.Parent?.Step?.Name ?? "流程"} / {StepUiCatalog.SlotLabel(target.SlotName ?? "")}",
            StepTreeItemKind.Step =>
                $"插入位置：在“{target.Step?.Name ?? target.Label}”之后",
            _ => "插入位置：当前用例"
        };
    }

    private void PaletteCategory_SelectionChanged(object sender,
        System.Windows.Controls.SelectionChangedEventArgs e)
    {
        if (_changingPaletteCategory ||
            PaletteCategories.SelectedItem is not StepPaletteSection selected)
            return;
        _paletteSection = selected.Key;
        // Choosing a category is a deliberate navigation choice. Clear an
        // old global search rather than hiding its category-filtered results.
        if (!string.IsNullOrWhiteSpace(PaletteSearch.Text))
            PaletteSearch.Clear();
        else
            RefreshPaletteItems("");
    }

    private void PaletteSearch_Changed(object sender, TextChangedEventArgs e)
    {
        if (PaletteItems is null || PaletteCategories is null ||
            _changingPaletteCategory) return;
        if (!string.IsNullOrWhiteSpace(PaletteSearch.Text) &&
            _paletteSection != "all")
        {
            _paletteSection = "all";
            _changingPaletteCategory = true;
            try
            {
                PaletteCategories.SelectedItem = _paletteSections.FirstOrDefault(
                    section => section.Key == "all");
            }
            finally { _changingPaletteCategory = false; }
        }
        RefreshPaletteItems(PaletteSearch.Text);
    }

    private void RefreshPaletteItems(string query)
    {
        // Search always sees every canonical action. Category choice only
        // filters their presentation and never changes the insertion target.
        _visiblePaletteActions = StepActionPaletteCatalog.ForSection(
            _paletteActions, _paletteSection, query);
        PaletteItems.ItemsSource = _visiblePaletteActions;
        PaletteSectionTitle.Text = !string.IsNullOrWhiteSpace(query)
            ? "搜索结果"
            : _paletteSections.FirstOrDefault(
                section => section.Key == _paletteSection)?.Title ?? "全部步骤";
        PaletteMatchCount.Text = _visiblePaletteActions.Length + " 项";
        PaletteEmptyHint.Visibility = _visiblePaletteActions.Length == 0
            ? Visibility.Visible : Visibility.Collapsed;
    }

    private void PalettePopup_KeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key != Key.Escape) return;
        ActionPalette.IsOpen = false;
        e.Handled = true;
    }

    private void PaletteSearch_KeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key == Key.Escape)
        {
            ActionPalette.IsOpen = false;
            e.Handled = true;
        }
        else if (e.Key == Key.Enter && _visiblePaletteActions.Length > 0)
            e.Handled = TryChoosePaletteItem(_visiblePaletteActions[0]);
    }

    private void PaletteAction_Click(object sender, RoutedEventArgs e)
    {
        if (sender is Button { Tag: TestActionOption action })
            e.Handled = TryChoosePaletteItem(action);
    }

    private void PaletteCancel_Click(object sender, RoutedEventArgs e) =>
        ActionPalette.IsOpen = false;

    private bool TryChoosePaletteItem(TestActionOption chosen)
    {
        _focusPrimaryOnNextInspector = true;
        if (!_viewModel.ChooseNewStepAction(chosen.Key))
        {
            _focusPrimaryOnNextInspector = false;
            return false;
        }
        ActionPalette.IsOpen = false;
        Dispatcher.BeginInvoke(new Action(() => _inspector?.FocusPrimary()),
            DispatcherPriority.Input);
        return true;
    }

    private void StepActions_Click(object sender, RoutedEventArgs e)
    {
        e.Handled = true;
        if (sender is not Button { ContextMenu: { } menu } button) return;
        menu.PlacementTarget = button;
        menu.Placement = PlacementMode.Bottom;
        menu.IsOpen = true;
    }

    private void StepSearch_KeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key is not (Key.Enter or Key.Return)) return;
        e.Handled = true;
        if (_viewModel.NavigateSearch(Keyboard.Modifiers.HasFlag(ModifierKeys.Shift)) &&
            _viewModel.SelectedItem is { } item)
            ScrollProfessionalStepIntoView(item);
        StepSearch.Focus();
    }

    private void ScrollProfessionalStepIntoView(StepTreeItem item)
    {
        if (!IsLoaded || ProfessionalStepsTree is null) return;
        for (var parent = item.Parent; parent is not null; parent = parent.Parent)
            RecordExpansion(parent, expanded: true);
        if (!VisibleStepRows.Contains(item)) RebuildVisibleRows();
        ProfessionalStepsTree.ScrollIntoView(item);
    }

    private async void SaveEditor_Click(object sender, RoutedEventArgs e)
    {
        e.Handled = true;
        await SaveForCloseAsync();
    }

    // A single separately executed case owns its CAN senders and cleans
    // them when finished. Cross-case persistence belongs to the already
    // implemented ordered TEST project scope, never two isolated runs.
    private async void OpenProjectScope_Click(object sender, RoutedEventArgs e)
    {
        e.Handled = true;
        if (_openingContinuousTestRun) return;
        _openingContinuousTestRun = true;
        try
        {
            // Navigate only after the current TEST inspector has been applied
            // and the saved program is durable. A pending edit cannot cause
            // the project scope to run an earlier on-disk case revision.
            if (!await SaveForCloseAsync()) return;
            if (_shell?.OpenFirstTestProjectCommand?.CanExecute() == true)
                _shell.OpenFirstTestProjectCommand.Execute();
        }
        finally { _openingContinuousTestRun = false; }
    }

    private void FollowCurrentRunStep(AutoTest.Core.StepId id)
    {
        if (!IsLoaded || FollowRunningStep?.IsChecked != true) return;
        var item = StepTreeItem.Walk(_viewModel.StepRoots)
            .FirstOrDefault(x => x.Step?.Id == id);
        // Scroll only. Do not change the engineer's multi-selection, open
        // an inspector or interfere with CAN receiving while the test runs.
        if (item is not null) ScrollProfessionalStepIntoView(item);
    }

    private Point _dragStart;
    private StepTreeItem[]? _draggingSteps;

    private void ProfessionalDragMouseDown(object sender, MouseButtonEventArgs e)
    {
        _dragStart = e.GetPosition(ProfessionalStepsTree);
        _draggingSteps = null;
    }

    private void ProfessionalDragMouseMove(object sender, MouseEventArgs e)
    {
        if (e.LeftButton != MouseButtonState.Pressed || _draggingSteps is not null ||
            IsPropertyEditorOpen || e.OriginalSource is not DependencyObject origin ||
            Ancestors(origin).Any(x => x is TextBoxBase or ComboBox or Button or ScrollBar)) return;
        var p = e.GetPosition(ProfessionalStepsTree);
        if (Math.Abs(p.X - _dragStart.X) < SystemParameters.MinimumHorizontalDragDistance &&
            Math.Abs(p.Y - _dragStart.Y) < SystemParameters.MinimumVerticalDragDistance) return;
        var selected = ProfessionalStepsTree.SelectedItems.OfType<StepTreeItem>().ToArray();
        if (selected.Length == 0 || selected[0].Kind != StepTreeItemKind.Step ||
            selected.Any(x => x.Kind != StepTreeItemKind.Step ||
                x.Phase != selected[0].Phase || !ReferenceEquals(x.Parent, selected[0].Parent)) ||
            !TryLeaveInspector()) return;
        _draggingSteps = selected;
        try { DragDrop.DoDragDrop(ProfessionalStepsTree, selected, DragDropEffects.Move); }
        finally { _draggingSteps = null; }
    }

    private (StepTreeItem? Target, bool After) DropTarget(DragEventArgs e)
    {
        if (_draggingSteps is null || e.OriginalSource is not DependencyObject origin)
            return (null, false);
        var row = Ancestors(origin).OfType<DataGridRow>().FirstOrDefault();
        if (row?.Item is not StepTreeItem target || target.Kind != StepTreeItemKind.Step ||
            _draggingSteps.Contains(target) ||
            !ReferenceEquals(target.Parent, _draggingSteps[0].Parent)) return (null, false);
        return (target, e.GetPosition(row).Y >= row.ActualHeight / 2);
    }

    private void ProfessionalDragOver(object sender, DragEventArgs e)
    {
        e.Effects = DropTarget(e).Target is null ? DragDropEffects.None : DragDropEffects.Move;
        e.Handled = true;
    }

    private void ProfessionalDrop(object sender, DragEventArgs e)
    {
        var (target, after) = DropTarget(e);
        var moving = _draggingSteps;
        e.Handled = true;
        if (target is null || moving is null) return;
        Dispatcher.BeginInvoke(new Action(() =>
            _viewModel.MoveSelectedItemsRelative(moving, target, after)),
            DispatcherPriority.Background);
    }

    private void ProfessionalStepsTree_SelectionChanged(
        object sender, SelectionChangedEventArgs e)
    {
        if (!ReferenceEquals(e.OriginalSource, ProfessionalStepsTree) ||
            _restoringProfessionalTree || _viewModel.IsProjectingStepTree) return;
        var selected = ProfessionalStepsTree.SelectedItems.OfType<StepTreeItem>().ToArray();
        var item = e.AddedItems.OfType<StepTreeItem>().LastOrDefault()
            ?? ProfessionalStepsTree.SelectedItem as StepTreeItem;
        if (item is null)
        {
            _viewModel.UpdateSelectedItems(selected);
            return;
        }
        _viewModel.SelectItem(item);
        if (!ReferenceEquals(_viewModel.SelectedItem, item))
        {
            // A draft refused navigation. Restore the entire previous selection
            // instead of leaving a rejected row selected for a batch command.
            var previous = selected.Except(e.AddedItems.OfType<StepTreeItem>())
                .Concat(e.RemovedItems.OfType<StepTreeItem>()).Distinct().ToArray();
            SetProfessionalSelection(previous);
            return;
        }
        _viewModel.UpdateSelectedItems(selected);
    }

    private void SetProfessionalSelection(IEnumerable<StepTreeItem> items)
    {
        var visible = items.Where(VisibleStepRows.Contains).Distinct().ToArray();
        _restoringProfessionalTree = true;
        try
        {
            ProfessionalStepsTree.SelectedItems.Clear();
            foreach (var item in visible) ProfessionalStepsTree.SelectedItems.Add(item);
        }
        finally { _restoringProfessionalTree = false; }
        _viewModel.UpdateSelectedItems(visible);
    }

    private void SyncProfessionalSelection()
    {
        if (_restoringProfessionalTree || ProfessionalStepsTree is null ||
            _viewModel.SelectedItem is not { } item ||
            ProfessionalStepsTree.SelectedItems.Contains(item)) return;
        for (var parent = item.Parent; parent is not null; parent = parent.Parent)
            RecordExpansion(parent, expanded: true);
        if (!VisibleStepRows.Contains(item)) RebuildVisibleRows();
        SetProfessionalSelection([item]);
    }

    private static IEnumerable<DependencyObject> Ancestors(DependencyObject start)
    {
        for (DependencyObject? current = start; current is not null;)
        {
            yield return current;
            current = current is Visual or System.Windows.Media.Media3D.Visual3D
                ? VisualTreeHelper.GetParent(current)
                : LogicalTreeHelper.GetParent(current);
        }
    }

    private void ProfessionalTree_RightClick(object sender, MouseButtonEventArgs e)
    {
        if (e.OriginalSource is not DependencyObject origin) return;
        var item = Ancestors(origin).OfType<FrameworkElement>()
            .Select(element => element.DataContext).OfType<StepTreeItem>()
            .FirstOrDefault();
        if (item is null || ProfessionalStepsTree.SelectedItems.Contains(item))
            return; // A multi-selection's context menu applies to the whole selection.
        if (!TryLeaveInspector()) { e.Handled = true; return; }
        ProfessionalStepsTree.SelectedItems.Clear();
        ProfessionalStepsTree.SelectedItem = item;
        _viewModel.UpdateSelectedItems([item]);
        _viewModel.SelectItem(item);
    }

    private void ProfessionalStepsTree_DoubleClick(object sender,
        MouseButtonEventArgs e)
    {
        if (e.ChangedButton != MouseButton.Left || IsPropertyEditorOpen ||
            e.OriginalSource is not DependencyObject origin ||
            Ancestors(origin).Any(element =>
                element is TextBoxBase or ComboBox or Button or ScrollBar) ||
            ProfessionalStepsTree.SelectedItem is not StepTreeItem
                { Kind: StepTreeItemKind.Step } item) return;
        _viewModel.SelectItem(item);
        if (!ReferenceEquals(_viewModel.SelectedItem, item)) return;
        if (_viewModel.EditParametersCommand.CanExecute())
        {
            _focusPrimaryOnNextInspector = true;
            _viewModel.EditParametersCommand.Execute();
            e.Handled = true;
        }
    }

    private bool CommitProfessionalQuickValue(StepTreeItem item)
    {
        if (_committingQuickValue) return true;
        _committingQuickValue = true;
        try
        {
            if (!_viewModel.TryCommitQuickValue(item)) return false;
            _activeQuickItem = null;
            return true;
        }
        finally { _committingQuickValue = false; }
    }

    private static void ResetProfessionalQuick(StepTreeItem item)
    {
        if (item.Step is not { } step) return;
        item.InlineQuickValue = step.Type switch
        {
            "Wait" => step.Properties.GetValueOrDefault("milliseconds", ""),
            "Loop" => step.Properties.GetValueOrDefault("count", ""),
            _ => step.Properties.GetValueOrDefault("value", "")
        };
    }

    private void ProfessionalQuick_LostFocus(object sender, RoutedEventArgs e)
    {
        if (sender is not TextBox { DataContext: StepTreeItem item } input ||
            _committingQuickValue) return;
        _activeQuickItem = item;
        if (!CommitProfessionalQuickValue(item))
            Dispatcher.BeginInvoke(new Action(() => input.Focus()), DispatcherPriority.Input);
    }

    private void ProfessionalQuick_KeyDown(object sender, KeyEventArgs e)
    {
        if (sender is not TextBox { DataContext: StepTreeItem item }) return;
        if (e.Key is Key.Enter or Key.Return)
        {
            _activeQuickItem = item;
            if (CommitProfessionalQuickValue(item)) Keyboard.ClearFocus();
            e.Handled = true;
        }
        else if (e.Key == Key.Escape)
        {
            ResetProfessionalQuick(item);
            _activeQuickItem = null;
            Keyboard.ClearFocus();
            e.Handled = true;
        }
        else _activeQuickItem = item;
    }

    private void ProfessionalIgn_SelectionChanged(object sender, System.Windows.Controls.SelectionChangedEventArgs e)
    {
        if (!IsLoaded || _committingQuickValue ||
            sender is not ComboBox { DataContext: StepTreeItem item } ||
            !item.IsIgnQuickEditable) return;
        _activeQuickItem = item;
        Dispatcher.BeginInvoke(new Action(() =>
        {
            if (ReferenceEquals(_activeQuickItem, item) &&
                item.InlineQuickValue is "ON" or "OFF")
                CommitProfessionalQuickValue(item);
        }), DispatcherPriority.Background);
    }

    private void ProfessionalAddAfter_Click(object sender, RoutedEventArgs e)
    {
        e.Handled = true;
        if (sender is not Button { Tag: StepTreeItem item } ||
            item.Kind != StepTreeItemKind.Step || !TryLeaveInspector()) return;
        _viewModel.SelectItem(item);
        if (!ReferenceEquals(_viewModel.SelectedItem, item)) return;
        if (_viewModel.AddAfterCommand.CanExecute())
            _viewModel.AddAfterCommand.Execute();
    }

    private void ProfessionalEdit_Click(object sender, RoutedEventArgs e)
    {
        e.Handled = true;
        if (sender is not Button { Tag: StepTreeItem item } ||
            item.Kind != StepTreeItemKind.Step || !TryLeaveInspector()) return;
        _viewModel.SelectItem(item);
        if (!ReferenceEquals(_viewModel.SelectedItem, item)) return;
        if (_viewModel.EditParametersCommand.CanExecute())
        {
            _focusPrimaryOnNextInspector = true;
            _viewModel.EditParametersCommand.Execute();
        }
    }

    private async void Editor_KeyDown(object sender, KeyEventArgs e)
    {
        if (e.Handled) return;
        if (IsPropertyEditorOpen)
        {
            if (e.Key == Key.Escape)
            {
                CancelPropertyOverlay_Click(this, new RoutedEventArgs());
                e.Handled = true;
            }
            // Do not let step-list Delete, Ctrl+Z, F2 etc. affect the underlying
            // TEST document while a property transaction is active.
            return;
        }
        if (e.Key == Key.S && Keyboard.Modifiers.HasFlag(ModifierKeys.Control))
        {
            e.Handled = true;
            await SaveForCloseAsync(); // Ctrl+S saves only applied properties.
            return;
        }
        var focused = Keyboard.FocusedElement;
        bool typing = focused is TextBoxBase or PasswordBox or ComboBox;
        bool ctrl = Keyboard.Modifiers == ModifierKeys.Control;
        if (ctrl && e.Key == Key.F && !typing)
        {
            StepSearch.Focus(); StepSearch.SelectAll(); e.Handled = true; return;
        }
        if (typing) return; // text editing owns Delete and text Undo/Redo
        if (ctrl && e.Key == Key.A && _viewModel.SelectedItem is { } current)
        {
            if (!TryLeaveInspector()) { e.Handled = true; return; }
            var peers = StepTreeItem.Walk(_viewModel.StepRoots)
                .Where(item => item.Kind == StepTreeItemKind.Step &&
                    ReferenceEquals(item.Parent, current.Parent)).ToArray();
            if (peers.Length > 0)
            {
                _restoringProfessionalTree = true;
                try
                {
                    ProfessionalStepsTree.SelectedItems.Clear();
                    foreach (var item in peers.Where(VisibleStepRows.Contains))
                        ProfessionalStepsTree.SelectedItems.Add(item);
                }
                finally { _restoringProfessionalTree = false; }
                _viewModel.UpdateSelectedItems(peers.Where(VisibleStepRows.Contains));
            }
            e.Handled = true;
            return;
        }
        ICommand? command = null;
        if (ctrl && e.Key == Key.Z) command = _viewModel.UndoCommand;
        else if (ctrl && e.Key == Key.Y) command = _viewModel.RedoCommand;
        else if (ctrl && e.Key == Key.C) command = _viewModel.CopyStepCommand;
        else if (ctrl && e.Key == Key.V) command = _viewModel.PasteStepCommand;
        else if (ctrl && e.Key == Key.Space) command = _viewModel.AddChildCommand;
        else if (e.Key == Key.Delete) command = _viewModel.DeleteCommand;
        else if (e.Key == Key.F9)
        {
            _viewModel.ToggleBreakpoint(); e.Handled = true; return;
        }
        else if (e.Key == Key.F2)
        {
            if (_viewModel.EditParametersCommand.CanExecute())
            {
                _focusPrimaryOnNextInspector = true;
                _viewModel.EditParametersCommand.Execute();
                e.Handled = true;
            }
            return;
        }
        else if (Keyboard.Modifiers == ModifierKeys.Alt && e.Key == Key.Up)
            command = _viewModel.MoveUpCommand;
        else if (Keyboard.Modifiers == ModifierKeys.Alt && e.Key == Key.Down)
            command = _viewModel.MoveDownCommand;
        if (command?.CanExecute(null) == true)
        {
            command.Execute(null); e.Handled = true;
        }
    }
}
