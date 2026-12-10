using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Threading;
using Syncfusion.UI.Xaml.Grid;
using Syncfusion.UI.Xaml.TreeGrid.Helpers;
using Syncfusion.UI.Xaml.ScrollAxis;
using AutoTest.Desktop.Shell;

namespace AutoTest.Desktop.Testing;

/// <summary>Native high-density TEST rows with explicit transactional property overlay.</summary>
public partial class TestEditorView : UserControl
{
    private readonly TestEditorViewModel _viewModel;
    private readonly MainWindowViewModel? _shell;
    private TestStepInspector? _inspector;
    private bool _inspectorInitialized;
    private bool _restoringStepRow;
    private bool _restoringProfessionalTree;
    private IReadOnlyList<TestActionOption> _paletteActions = Array.Empty<TestActionOption>();
    private TestActionOption[] _visiblePaletteActions = [];
    private StepPaletteSection[] _paletteSections = [];
    private string _paletteSection = "common";
    private bool _changingPaletteCategory;
    private bool _focusPrimaryOnNextInspector;
    private bool _committingQuickValue;
    private StepRowProjection? _activeQuickRow;
    private Point _dragStart;
    private StepRowProjection? _dragSource;
    private bool _openingContinuousTestRun;
    public bool IsPropertyEditorOpen => StepPropertyOverlay.Visibility == Visibility.Visible;

    public TestEditorView(TestEditorViewModel viewModel,
        MainWindowViewModel? liveCanSource = null)
    {
        InitializeComponent();
        _shell = liveCanSource;
        _viewModel = viewModel;
        DataContext = viewModel;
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
            !IsPropertyEditorOpen && _activeQuickRow?.IsInlineEditing != true;
        Loaded += (_, _) =>
        {
            // A document tab can be unloaded/reloaded whenever the user switches
            // workspaces. Re-loading must NEVER reset an in-progress Inspector.
            if (_inspectorInitialized) return;
            _inspectorInitialized = true;
            _viewModel.ResetInspector();
            ProfessionalStepsTree.ExpandAllNodes();
            SyncProfessionalSelection();
        };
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
        if (!_committingQuickValue && _activeQuickRow is { IsInlineEditing: true } row &&
            !CommitInlineQuickValue(row))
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
            if (_activeQuickRow is { IsInlineEditing: true } row &&
                !CommitInlineQuickValue(row))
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
        StepsList.Focus();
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

    private void EditStepRow_Click(object sender, RoutedEventArgs e)
    {
        if (sender is not Button { Tag: StepRowProjection row }) return;
        _viewModel.SelectItem(row.Item);
        if (_viewModel.SelectedItem?.Step?.Id != row.Item.Step?.Id) return;
        if (_viewModel.EditParametersCommand.CanExecute())
            _viewModel.EditParametersCommand.Execute();
        e.Handled = true;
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
        SelectionChangedEventArgs e)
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
        var rowIndex = ProfessionalStepsTree.ResolveToRowIndex(item);
        if (rowIndex < 0) return;
        ProfessionalStepsTree.ScrollInView(new RowColumnIndex(rowIndex, 1));
    }

    private async void SaveEditor_Click(object sender, RoutedEventArgs e)
    {
        e.Handled = true;
        await SaveForCloseAsync();
    }

    private void InsertAfterRow_Click(object sender, RoutedEventArgs e)
    {
        e.Handled = true;
        if (sender is not Button { Tag: StepRowProjection { IsStep: true } row }) return;
        var expected = StepSelectionKey.Of(row.Item);
        _viewModel.SelectItem(row.Item);
        if (StepSelectionKey.Of(_viewModel.SelectedItem) != expected) return;
        if (_viewModel.AddAfterCommand.CanExecute())
            _viewModel.AddAfterCommand.Execute();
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

    private void AddAtRow_Click(object sender, RoutedEventArgs e)
    {
        e.Handled = true;
        if (sender is not Button { Tag: StepRowProjection row } ||
            !(row.IsPhase || row.IsSlot)) return;
        var expected = StepSelectionKey.Of(row.Item);
        _viewModel.SelectItem(row.Item);
        if (StepSelectionKey.Of(_viewModel.SelectedItem) != expected) return;
        if (_viewModel.AddChildCommand.CanExecute())
            _viewModel.AddChildCommand.Execute();
    }

    /// <summary>
    /// Syncfusion selection is owned by the real hierarchical TEST view.
    /// Business operations still go through the shared authoring transaction.
    /// </summary>
    private void ProfessionalStepsTree_SelectionChanged(
        object sender, GridSelectionChangedEventArgs e)
    {
        if (_restoringProfessionalTree) return;
        var selected = ProfessionalStepsTree.SelectedItems
            .OfType<StepTreeItem>().ToArray();
        _viewModel.UpdateSelectedItems(selected);
        if (ProfessionalStepsTree.SelectedItem is not StepTreeItem item) return;
        _viewModel.SelectItem(item);
        if (!ReferenceEquals(_viewModel.SelectedItem, item))
            SyncProfessionalSelection();
    }

    private void SyncProfessionalSelection()
    {
        if (_restoringProfessionalTree || ProfessionalStepsTree is null ||
            _viewModel.SelectedItem is not { } item ||
            ReferenceEquals(ProfessionalStepsTree.SelectedItem, item)) return;
        _restoringProfessionalTree = true;
        try
        {
            ProfessionalStepsTree.SelectedItem = item;
        }
        finally { _restoringProfessionalTree = false; }
    }

    private void ProfessionalStepsTree_DoubleClick(object sender,
        MouseButtonEventArgs e)
    {
        if (e.ChangedButton != MouseButton.Left || IsPropertyEditorOpen ||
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

    private void StepsList_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (_restoringStepRow || !ReferenceEquals(e.OriginalSource, StepsList)) return;
        _viewModel.UpdateBatchSelection(
            StepsList.SelectedItems.OfType<StepRowProjection>().ToArray());
        // Do not force a multi-selection back to one SelectedRow. Single-row
        // restore remains necessary when an uncommitted Inspector rejects
        // moving the current editor focus.
        if (StepsList.SelectedItems.Count > 1) return;
        Dispatcher.BeginInvoke(new Action(() =>
        {
            if (StepsList.SelectedItems.Count > 1 ||
                ReferenceEquals(StepsList.SelectedItem, _viewModel.SelectedRow)) return;
            _restoringStepRow = true;
            try { StepsList.SelectedItem = _viewModel.SelectedRow; }
            finally { _restoringStepRow = false; }
        }), DispatcherPriority.Background);
    }

    private void StepExpand_Click(object sender, RoutedEventArgs e)
    {
        if (sender is Button { DataContext: StepRowProjection row } &&
            row.ExpandMark.Length > 0)
        {
            _viewModel.ToggleExpansion(row);
            e.Handled = true;
        }
    }

    private void QuickSummary_MouseLeftButtonDown(object sender, MouseButtonEventArgs e)
    {
        if (e.ClickCount != 2 || sender is not TextBlock text ||
            text.DataContext is not StepRowProjection row || !row.IsQuickEditable) return;
        _viewModel.SelectItem(row.Item);
        if (_viewModel.SelectedItem?.Step?.Id != row.Item.Step?.Id) return;
        row.IsInlineEditing = true;
        _activeQuickRow = row;
        e.Handled = true;
        if (VisualTreeHelper.GetParent(text) is Grid grid)
        {
            if (row.IsIgnQuickEditable)
            {
                var picker = grid.Children.OfType<ComboBox>().FirstOrDefault();
                if (picker is not null)
                    Dispatcher.BeginInvoke(new Action(() =>
                    {
                        picker.Focus();
                        picker.IsDropDownOpen = true;
                    }), DispatcherPriority.Input);
            }
            else
            {
                var box = grid.Children.OfType<TextBox>().FirstOrDefault();
                if (box is not null)
                    Dispatcher.BeginInvoke(new Action(() =>
                    {
                        box.Focus();
                        box.SelectAll();
                    }), DispatcherPriority.Input);
            }
        }
    }

    private bool CommitInlineQuickValue(StepRowProjection row)
    {
        if (_committingQuickValue || !row.IsInlineEditing) return false;
        _committingQuickValue = true;
        try
        {
            if (!_viewModel.TryCommitQuickValue(row)) return false;
            row.IsInlineEditing = false;
            if (ReferenceEquals(_activeQuickRow, row)) _activeQuickRow = null;
            return true;
        }
        finally { _committingQuickValue = false; }
    }

    private void QuickField_LostFocus(object sender, RoutedEventArgs e)
    {
        if (sender is TextBox { DataContext: StepRowProjection row } &&
            row.IsInlineEditing && !_committingQuickValue)
            CommitInlineQuickValue(row);
    }

    private void QuickField_KeyDown(object sender, KeyEventArgs e)
    {
        if (sender is not TextBox box || box.DataContext is not StepRowProjection row) return;
        if (e.Key is Key.Enter or Key.Return)
        {
            if (CommitInlineQuickValue(row)) Keyboard.ClearFocus();
            e.Handled = true;
        }
        else if (e.Key == Key.Escape)
        {
            row.CancelQuickEdit();
            if (ReferenceEquals(_activeQuickRow, row)) _activeQuickRow = null;
            Keyboard.ClearFocus();
            e.Handled = true;
        }
    }

    private void QuickIgn_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (sender is not ComboBox { DataContext: StepRowProjection row } ||
            !row.IsIgnQuickEditable || !row.IsInlineEditing || _committingQuickValue)
            return;
        // SelectedValue binding completes before we commit the canonical edit.
        Dispatcher.BeginInvoke(new Action(() =>
        {
            if (row.IsInlineEditing && (row.QuickValue is "ON" or "OFF"))
                CommitInlineQuickValue(row);
        }), DispatcherPriority.Background);
    }

    private void QuickIgn_KeyDown(object sender, KeyEventArgs e)
    {
        if (sender is not ComboBox { DataContext: StepRowProjection row }) return;
        if (e.Key == Key.Escape)
        {
            row.CancelQuickEdit();
            if (ReferenceEquals(_activeQuickRow, row)) _activeQuickRow = null;
            Keyboard.ClearFocus();
            e.Handled = true;
        }
        else if (e.Key is Key.Enter or Key.Return)
        {
            if (CommitInlineQuickValue(row)) Keyboard.ClearFocus();
            e.Handled = true;
        }
    }

    private static bool IsTextEditorHit(DependencyObject? start)
    {
        var parent = start;
        while (parent is not null && parent is not ListBoxItem)
        {
            if (parent is TextBoxBase or ComboBox) return true;
            parent = VisualTreeHelper.GetParent(parent);
        }
        return false;
    }

    private void StepsList_PreviewMouseLeftButtonDown(object sender, MouseButtonEventArgs e)
    {
        _dragStart = e.GetPosition(StepsList);
        var origin = e.OriginalSource as DependencyObject;
        if (IsTextEditorHit(origin)) { _dragSource = null; return; }
        var container = origin is null ? null :
            ItemsControl.ContainerFromElement(StepsList, origin) as ListBoxItem;
        if (container?.DataContext is StepRowProjection clicked &&
            !ReferenceEquals(_viewModel.SelectedItem, clicked.Item) &&
            !TryLeaveInspector())
        {
            _dragSource = null;
            e.Handled = true; // stop WPF visually selecting a row that failed validation
            return;
        }
        _dragSource = (container?.DataContext as StepRowProjection) is { IsStep: true } row
            ? row : null;
    }

    private void StepsList_PreviewMouseMove(object sender, MouseEventArgs e)
    {
        if (_dragSource is null || e.LeftButton != MouseButtonState.Pressed) return;
        var now = e.GetPosition(StepsList);
        if (Math.Abs(now.X - _dragStart.X) < SystemParameters.MinimumHorizontalDragDistance &&
            Math.Abs(now.Y - _dragStart.Y) < SystemParameters.MinimumVerticalDragDistance) return;
        var source = _dragSource;
        _dragSource = null;
        DragDrop.DoDragDrop(StepsList, new DataObject("AutoTest.StepRow", source),
            DragDropEffects.Move);
    }

    private void StepsList_DragOver(object sender, DragEventArgs e)
    {
        e.Effects = e.Data.GetDataPresent("AutoTest.StepRow") ?
            DragDropEffects.Move : DragDropEffects.None;
        e.Handled = true;
    }

    private void StepsList_Drop(object sender, DragEventArgs e)
    {
        if (e.Data.GetData("AutoTest.StepRow") is not StepRowProjection moving) return;
        var origin = e.OriginalSource as DependencyObject;
        var container = origin is null ? null :
            ItemsControl.ContainerFromElement(StepsList, origin) as ListBoxItem;
        if (container?.DataContext is StepRowProjection target)
        {
            _viewModel.MoveStepAfter(moving, target);
            e.Handled = true;
        }
    }

    private void StepsList_RightClick(object sender, MouseButtonEventArgs e)
    {
        var source = e.OriginalSource as DependencyObject;
        var container = source is null ? null :
            ItemsControl.ContainerFromElement(StepsList, source) as ListBoxItem;
        if (container is null) return;
        var keepBatch = StepsList.SelectedItems.Count > 1 &&
            StepsList.SelectedItems.Contains(container.DataContext);
        if (!keepBatch) StepsList.SelectedItem = container.DataContext;
        if (container.DataContext is not StepRowProjection clicked) return;
        // If the previous Inspector contains invalid inputs, the selection is
        // deliberately rejected. The context menu must never edit a stale row.
        if (!keepBatch && StepSelectionKey.Of(_viewModel.SelectedItem) !=
            StepSelectionKey.Of(clicked.Item)) return;
        var menu = new ContextMenu();
        void Item(string title, ICommand command)
        {
            menu.Items.Add(new MenuItem { Header = title, Command = command });
        }
        var target = clicked.Item;
        // Multi-row context actions are limited to the whole selected range.
        // Never accidentally execute a single ECU step when multiple rows
        // are selected through the native Extended selection model.
        if (keepBatch)
        {
            Item("提取选中步骤为公共流程…", _viewModel.ExtractPublicFlowCommand);
            Item("复制选中步骤（Ctrl+C）", _viewModel.CopyStepCommand);
            Item("删除选中步骤", _viewModel.DeleteCommand);
            menu.Items.Add(new Separator());
            Item("撤销", _viewModel.UndoCommand);
            Item("重做", _viewModel.RedoCommand);
            container.ContextMenu = menu;
            return;
        }
        if (target.Kind is StepTreeItemKind.Phase or StepTreeItemKind.Slot)
            Item("＋ 在此阶段／分支末尾添加", _viewModel.AddChildCommand);
        if (target.Kind == StepTreeItemKind.Step)
        {
            Item("▶ 运行此步骤（真实 ECU 诊断）", _viewModel.RunSelectedStepCommand);
            Item("在当前步骤下方插入", _viewModel.AddAfterCommand);
            Item("调用公共流程…", _viewModel.InsertPublicFlowCommand);
            if (target.Children.Count > 0)
            {
                menu.Items.Add(new Separator());
                foreach (var branch in target.Children.Where(x => x.Kind == StepTreeItemKind.Slot))
                {
                    var slot = branch;
                    var item = new MenuItem
                    {
                        Header = "＋ 在 " + StepUiCatalog.SlotLabel(slot.SlotName ?? "") + " 中添加"
                    };
                    item.Click += (_, _) => _viewModel.BeginInsertInto(slot);
                    menu.Items.Add(item);
                }
            }
        }
        if (target.Kind != StepTreeItemKind.Step)
            Item("调用公共流程…", _viewModel.InsertPublicFlowCommand);
        menu.Items.Add(new Separator());
        Item("▶ 单独运行当前用例", _viewModel.RunCommand);
        menu.Items.Add(new Separator());
        Item("编辑步骤属性", _viewModel.EditParametersCommand);
        Item("复制步骤及子分支", _viewModel.DuplicateCommand);
        if (target.Kind == StepTreeItemKind.Step)
        {
            Item("提取为公共流程并替换…", _viewModel.ExtractPublicFlowCommand);
            Item("复制为公共流程…", _viewModel.CopyAsPublicFlowCommand);
        }
        Item("复制步骤（Ctrl+C）", _viewModel.CopyStepCommand);
        Item("粘贴步骤（Ctrl+V）", _viewModel.PasteStepCommand);
        Item("上移", _viewModel.MoveUpCommand);
        Item("下移", _viewModel.MoveDownCommand);
        Item("删除", _viewModel.DeleteCommand);
        menu.Items.Add(new Separator());
        Item("撤销", _viewModel.UndoCommand);
        Item("重做", _viewModel.RedoCommand);
        Item("保存", _viewModel.SaveCommand);
        container.ContextMenu = menu;
    }

    private void StepsList_DoubleClick(object sender, MouseButtonEventArgs e)
    {
        if (e.ChangedButton != MouseButton.Left || IsPropertyEditorOpen) return;
        var origin = e.OriginalSource as DependencyObject;
        // Inline inputs and dedicated action buttons own their gestures.
        if (origin is null) return;
        for (var ancestor = origin; ancestor is not null; ancestor = VisualTreeHelper.GetParent(ancestor))
            if (ancestor is Button or TextBox) return;
        var container = ItemsControl.ContainerFromElement(StepsList, origin) as ListBoxItem;
        if (container?.DataContext is not StepRowProjection { IsStep: true } row) return;
        _viewModel.SelectItem(row.Item);
        if (StepSelectionKey.Of(_viewModel.SelectedItem) != StepSelectionKey.Of(row.Item)) return;
        if (_viewModel.EditParametersCommand.CanExecute())
        {
            _focusPrimaryOnNextInspector = true;
            _viewModel.EditParametersCommand.Execute();
            e.Handled = true;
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
                    foreach (var item in peers)
                        ProfessionalStepsTree.SelectedItems.Add(item);
                }
                finally { _restoringProfessionalTree = false; }
                _viewModel.UpdateSelectedItems(peers);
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
