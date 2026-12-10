using System.Windows.Controls.Primitives;
using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Shapes;
using System.Windows.Threading;
using AutoTest.Specialists.Wave;

namespace AutoTest.Desktop.Shell;

/// <summary>Light industrial multi-lane renderer. It only receives real signal
/// previews or verified evidence; all waveform judgement remains in Specialists.</summary>
public partial class WaveWorkbenchWindow : Window
{
    private readonly WaveWorkbenchViewModel _model;
    private bool _toolClosePrepared;
    private bool _toolCloseInProgress;
    private readonly Action _openConfiguration;
    private double? _cursorA;
    private double? _cursorB;
    private Guid? _lastCropSessionId;
    private int _cursorLane;
    // 0 = no drag; 1 = start cursor A; 2 = end cursor B.
    private int _movingCropCursor;
    private (double Min, double Max)? _lastPlotRange;
    private long _lastCropDragUpdate;
    private bool _lastLiveMode = true;
    private bool _isRendering;
    private bool _renderQueued;
    private enum WaveWorkspaceMode { Capture, History, Standards, Comparison }
    private WaveWorkspaceMode _workspaceMode = WaveWorkspaceMode.Capture;
    private bool _isCaptureTask => _workspaceMode == WaveWorkspaceMode.Capture;
    private bool _lastPreparationVisible = true;
    private Line? _cropStartLine;
    private Line? _cropEndLine;
    private TextBlock? _cropStartLabel;
    private TextBlock? _cropEndLabel;
    private Rectangle? _cropLeftShade;
    private Rectangle? _cropRightShade;
    private const double LeftMargin = 110;
    private const double RightMargin = 22;
    // Prefer using available chart height; only scroll when many tracks exist.
    private double _laneHeight = 174;
    private const double TopMargin = 22;
    private const double BottomMargin = 38;
    private readonly DispatcherTimer _previewTimer = new()
    {
        Interval = TimeSpan.FromMilliseconds(250)
    };

    public WaveWorkbenchWindow(WaveWorkbenchViewModel model, Action openConfiguration)
    {
        _model = model;
        _openConfiguration = openConfiguration;
        _model.ConfirmAcquisition = review =>
            MessageBox.Show(this, review, "确认真实 ECU 标准波形采集",
                MessageBoxButton.YesNo, MessageBoxImage.Warning,
                MessageBoxResult.No) == MessageBoxResult.Yes;
        _model.ConfirmApplyStandardRules = review =>
            MessageBox.Show(this, review, "确认应用波形判定规则",
                MessageBoxButton.YesNo, MessageBoxImage.Question,
                MessageBoxResult.No) == MessageBoxResult.Yes;
        DataContext = model;
        InitializeComponent();
        Loaded += (_, _) => DesktopWindowSizing.FitToVisibleWorkspace(this);
        StateChanged += (_, _) =>
        {
            if (WindowState == WindowState.Normal)
                _ = Dispatcher.BeginInvoke(new Action(() =>
                    DesktopWindowSizing.FitToVisibleWorkspace(this)), DispatcherPriority.Loaded);
        };
        _model.ChartChanged += OnChartChanged;
        _model.CaptureResultReady += FocusCaptureResult;
        Closing += OnToolClosing;
        _previewTimer.Tick += (_, _) =>
        {
            _model.PollCapturePreview();
            UpdateWaveVisualFocus();
        };
        Closed += (_, _) =>
        {
            _previewTimer.Stop();
            _model.ChartChanged -= OnChartChanged;
            _model.CaptureResultReady -= FocusCaptureResult;
            _model.Close();
        };
        Loaded += (_, _) =>
        {
            UpdateWaveVisualFocus();
            RenderWave();
            _previewTimer.Start();
        };
    }

    private void OpenCaseEditor(WaveStimulusRecipe draft)
    {
        if (!_model.CanEditAcquisition) return;
        var editor = new WaveAcquisitionCaseEditorWindow(
            draft, _model.AvailableSignals.ToArray())
        {
            Owner = this,
            Commit = updated => _model.SaveAcquisitionCase(updated)
        };
        // The dialog commits its complete draft before it can close with OK.
        // A failed save leaves the editor open; Cancel never writes the case.
        _ = editor.ShowDialog();
        UpdateWaveVisualFocus();
    }

    private void ChooseCaptureSignal_Click(object sender, RoutedEventArgs e)
    {
        if (!_model.CanEditAcquisition) return;
        var picker = new WaveAcquisitionSignalPickerDialog(
            _model.AvailableSignals.ToArray(),
            _model.Tracks.Select(track => track.Key).ToArray())
        {
            Owner = this
        };
        if (picker.ShowDialog() != true) return;
        try
        {
            _model.ApplyAcquisitionSignalSelection(picker.SelectedChoices);
            UpdateWaveVisualFocus();
        }
        catch (Exception error) when (error is not OutOfMemoryException)
        {
            MessageBox.Show(this, error.Message, "选择采集信号",
                MessageBoxButton.OK, MessageBoxImage.Warning);
        }
    }

    private void NewCase_Click(object sender, RoutedEventArgs e)
    {
        if (!_model.CanEditAcquisition) return;
        OpenCaseEditor(_model.NewAcquisitionCaseDraft());
        e.Handled = true;
    }

    private void EditCase_Click(object sender, RoutedEventArgs e)
    {
        if (_model.SelectedAcquisitionRecipe is { } selected)
            OpenCaseEditor(selected);
        e.Handled = true;
    }

    private void CopyCase_Click(object sender, RoutedEventArgs e)
    {
        if (_model.SelectedAcquisitionRecipe is not null &&
            _model.CanEditAcquisition)
            OpenCaseEditor(_model.CopyAcquisitionCase());
        e.Handled = true;
    }

    private void DeleteCase_Click(object sender, RoutedEventArgs e)
    {
        if (_model.SelectedAcquisitionRecipe is not { } selected ||
            !_model.CanEditAcquisition) return;
        if (MessageBox.Show(this,
                "删除采集用例“" + selected.Name +
                "”？\n已有采集记录和标准波形不会删除。",
                "删除采集用例", MessageBoxButton.YesNo,
                MessageBoxImage.Question, MessageBoxResult.No) != MessageBoxResult.Yes)
            return;
        try { _model.RemoveAcquisitionCase(selected.Id); }
        catch (Exception error) when (error is not OutOfMemoryException)
        {
            MessageBox.Show(this, error.Message, "删除采集用例",
                MessageBoxButton.OK, MessageBoxImage.Warning);
        }
        e.Handled = true;
    }

    private static ListBoxItem? CaseItemFrom(DependencyObject? source)
    {
        while (source is not null)
        {
            if (source is ListBoxItem listItem) return listItem;
            source = source is Visual or System.Windows.Media.Media3D.Visual3D
                ? VisualTreeHelper.GetParent(source)
                : LogicalTreeHelper.GetParent(source);
        }
        return null;
    }

    private void CaseList_DoubleClick(object sender, MouseButtonEventArgs e)
    {
        if (CaseItemFrom(e.OriginalSource as DependencyObject) is not { } item)
            return;
        item.IsSelected = true;
        EditCase_Click(sender, e);
        e.Handled = true;
    }

    private void CaseList_RightClick(object sender, MouseButtonEventArgs e)
    {
        if (CaseItemFrom(e.OriginalSource as DependencyObject) is { } item)
            item.IsSelected = true;
    }

    private void CaseList_KeyDown(object sender, KeyEventArgs e)
    {
        if (!_model.CanEditAcquisition || !CaseList.IsKeyboardFocusWithin) return;
        if (Keyboard.Modifiers == ModifierKeys.Control)
        {
            switch (e.Key)
            {
                case Key.N: NewCase_Click(sender, e); break;
                case Key.D: CopyCase_Click(sender, e); break;
                case Key.E: EditCase_Click(sender, e); break;
                default: return;
            }
        }
        else if (Keyboard.Modifiers == ModifierKeys.None)
        {
            switch (e.Key)
            {
                case Key.F2: EditCase_Click(sender, e); break;
                case Key.Delete: DeleteCase_Click(sender, e); break;
                default: return;
            }
        }
        else return;
        e.Handled = true;
    }

    private void SetEvidencePanelOpen(bool expanded)
    {
        EvidencePanel.Visibility = expanded ? Visibility.Visible : Visibility.Collapsed;
        EvidenceSplitter.Visibility = expanded ? Visibility.Visible : Visibility.Collapsed;
        // Standards require a real management workspace, not a 335px tray.
        // Other modes keep the chart as the main canvas.
        EvidenceColumn.Width = !expanded ? new GridLength(0) :
            _workspaceMode == WaveWorkspaceMode.Standards
                ? new GridLength(1.1, GridUnitType.Star)
                : new GridLength(335);
        EvidenceSplitterColumn.Width = new GridLength(expanded ? 7 : 0);
        RenderWave();
    }

    private void SetCapturePreparationVisible(bool visible)
    {
        CapturePreparationPanel.Visibility = visible ? Visibility.Visible : Visibility.Collapsed;
        CapturePreparationSplitter.Visibility = visible ? Visibility.Visible : Visibility.Collapsed;
        CapturePreparationColumn.MinWidth = visible ? 280 : 0;
        CapturePreparationColumn.Width = new GridLength(visible ? 310 : 0);
        RenderWave();
    }

    /// <summary>
    /// Keep the visual focus on the action before capture, on the real wave
    /// while running, and on the stored evidence after capture.
    /// The chart and the action editor are never two competing primary panels.
    /// </summary>
    private void UpdateWaveVisualFocus()
    {
        if (!IsLoaded || WaveLandingSurface is null) return;
        var busy = _model.IsAcquisitionRunning || _model.IsCapturing ||
            _model.IsObserving;
        var hasActualData = _model.HasVisibleWaveSamples;
        // Display controls only when a curve is available or expected during
        // live capture. The empty preparation screen is not a wave navigator.
        var showWaveControls = !_isCaptureTask || busy || hasActualData;
        var toolbarVisibility = showWaveControls
            ? Visibility.Visible : Visibility.Collapsed;
        if (WaveDisplayToolbar.Visibility != toolbarVisibility)
            WaveDisplayToolbar.Visibility = toolbarVisibility;
        // Opening a new capture shows its central action even if an earlier
        // capture remains available in history. A selected record still loads
        // visibly instead of flashing a new-capture overlay.
        var landing = _isCaptureTask && !busy && !hasActualData &&
            _model.SelectedSession is null;
        // Recorded waveform owns the entire plot width while cropping.
        var showPreparation = _isCaptureTask && !busy &&
            _model.SelectedSession is null;

        if (_lastPreparationVisible != showPreparation ||
            (CapturePreparationPanel.Visibility == Visibility.Visible) != showPreparation)
        {
            _lastPreparationVisible = showPreparation;
            SetCapturePreparationVisible(showPreparation);
        }
        var newLandingVisibility = landing ? Visibility.Visible : Visibility.Collapsed;
        if (WaveLandingSurface.Visibility != newLandingVisibility)
            WaveLandingSurface.Visibility = newLandingVisibility;
        var waitingForSamples = _isCaptureTask && busy && !hasActualData;
        var waitingVisibility = waitingForSamples
            ? Visibility.Visible : Visibility.Collapsed;
        if (WaveAwaitingDataHint.Visibility != waitingVisibility)
            WaveAwaitingDataHint.Visibility = waitingVisibility;
        WaveRuntimeHint.Visibility = busy ? Visibility.Visible : Visibility.Collapsed;
        WaveHeaderStartButton.Visibility = _isCaptureTask && !busy && !landing &&
            _model.SelectedSession is null
            ? Visibility.Visible : Visibility.Collapsed;
        // Stop remains reachable even if the user navigates to another task.
        WaveHeaderStopButton.Visibility = _model.IsAcquisitionRunning
            ? Visibility.Visible : Visibility.Collapsed;
        WaveHeaderEndRecording.Visibility = _model.IsCapturing &&
            !_model.IsAcquisitionRunning
            ? Visibility.Visible : Visibility.Collapsed;
        WaveHeaderStopObservation.Visibility = _model.IsObserving &&
            !_model.IsCapturing && !_model.IsAcquisitionRunning
            ? Visibility.Visible : Visibility.Collapsed;
        // Do not show the previous ECU's crop/save panel when the engineer
        // has deliberately returned to the preparation page for a new take.
        var comparing = _workspaceMode == WaveWorkspaceMode.Comparison;
        var showingRecorded = _workspaceMode is WaveWorkspaceMode.Capture
            or WaveWorkspaceMode.History;
        var showResult = !busy && (comparing ||
            (showingRecorded && _model.SelectedSession is not null));
        WaveCropSaveHeader.Visibility = comparing
            ? Visibility.Collapsed : Visibility.Visible;
        WaveCropSaveFooter.Visibility = comparing
            ? Visibility.Collapsed : Visibility.Visible;
        WaveCompareSummary.Visibility = comparing
            ? Visibility.Visible : Visibility.Collapsed;
        CompareSettings.Visibility = comparing
            ? Visibility.Visible : Visibility.Collapsed;
        var newResultVisibility = showResult ? Visibility.Visible : Visibility.Collapsed;
        if (WaveResultPanel.Visibility != newResultVisibility)
            WaveResultPanel.Visibility = newResultVisibility;
        var heading = _model.IsAcquisitionRunning
            ? _model.AreStimulusActionsComplete
                ? "采集中 · 等待完整响应" : "采集中 · 执行动作"
            : _model.IsCapturing ? "正在记录真实波形"
            : _workspaceMode switch
            {
                WaveWorkspaceMode.Capture when _model.SelectedSession is not null =>
                    "截取波形 · 保存标准",
                WaveWorkspaceMode.Capture => "采集波形",
                WaveWorkspaceMode.History when _model.SelectedSession is not null =>
                    "历史波形 · 调整 A/B",
                WaveWorkspaceMode.History => "历史波形",
                WaveWorkspaceMode.Standards => "标准波形管理",
                WaveWorkspaceMode.Comparison => "实测与标准比较",
                _ => "波形工作台"
            };
        if (WaveChartHeading.Text != heading)
            WaveChartHeading.Text = heading;
    }

    private void HighlightMode(Button selected)
    {
        foreach (var button in new[]
                 {
                     CaptureModeButton, HistoryModeButton,
                     StandardsModeButton, CompareModeButton
                 })
        {
            var active = ReferenceEquals(button, selected);
            button.Background = active
                ? new SolidColorBrush(Color.FromRgb(221, 235, 252))
                : Brushes.Transparent;
            button.Foreground = active
                ? new SolidColorBrush(Color.FromRgb(23, 77, 128))
                : new SolidColorBrush(Color.FromRgb(55, 82, 104));
            button.BorderBrush = active
                ? new SolidColorBrush(Color.FromRgb(169, 198, 232))
                : new SolidColorBrush(Color.FromRgb(218, 227, 238));
        }
    }

    private void ShowCaptureHome_Click(object sender, RoutedEventArgs e)
    {
        _workspaceMode = WaveWorkspaceMode.Capture;
        HighlightMode(CaptureModeButton);
        // Merely navigating back to Capture must not throw away the A/B
        // selection from history. Starting a NEW capture is explicit.
        if (_model.SelectedSession is null && !_model.IsCapturing &&
            !_model.IsAcquisitionRunning && !_model.IsObserving)
            _model.ShowLiveCommand?.Execute();
        SetEvidencePanelOpen(false);
        UpdateWaveVisualFocus();
    }

    private void StartNewCapture_Click(object sender, RoutedEventArgs e)
    {
        if (!_model.IsCapturing && !_model.IsAcquisitionRunning &&
            !_model.IsObserving)
        {
            _model.SelectedSession = null;
            _model.ShowLiveCommand?.Execute();
        }
        ShowCaptureHome_Click(sender, e);
    }

    private void ShowHistory_Click(object sender, RoutedEventArgs e)
    {
        _workspaceMode = WaveWorkspaceMode.History;
        HighlightMode(HistoryModeButton);
        SetEvidencePanelOpen(true);
        SameCaptureTab.IsSelected = true;
        UpdateWaveVisualFocus();
    }

    private void ShowStandards_Click(object sender, RoutedEventArgs e)
    {
        _workspaceMode = WaveWorkspaceMode.Standards;
        HighlightMode(StandardsModeButton);
        SetEvidencePanelOpen(true);
        StandardWaveTab.IsSelected = true;
        UpdateWaveVisualFocus();
    }

    private async void RenameStandard_Click(object sender, RoutedEventArgs e)
    {
        if (sender is not Button { Tag: WaveStandardGroup standard } ||
            !_model.CanManageStandard) return;
        var name = WaveStandardManageDialog.Rename(this, standard);
        if (name is null || name == standard.Name) return;
        try { await _model.RenameStandardAsync(standard, name); }
        catch (Exception error) when (error is not OutOfMemoryException)
        {
            MessageBox.Show(this, error.Message, "重命名标准",
                MessageBoxButton.OK, MessageBoxImage.Warning);
        }
        e.Handled = true;
    }

    private async void ReplaceStandard_Click(object sender, RoutedEventArgs e)
    {
        if (sender is not Button { Tag: WaveStandardGroup standard } ||
            !_model.CanManageStandard) return;
        var chosen = WaveStandardManageDialog.ChooseReplacement(
            this, standard, _model.Sessions.ToArray());
        if (chosen is null) return;
        try { await _model.ReplaceStandardAsync(standard, chosen); }
        catch (Exception error) when (error is not OutOfMemoryException)
        {
            MessageBox.Show(this, error.Message, "替换标准",
                MessageBoxButton.OK, MessageBoxImage.Warning);
        }
        e.Handled = true;
    }

    private async void RemoveStandard_Click(object sender, RoutedEventArgs e)
    {
        if (sender is not Button { Tag: WaveStandardGroup standard } ||
            !_model.CanManageStandard) return;
        var confirmed = MessageBox.Show(this,
            "从工程标准目录移除“" + standard.Name +
            "”？\n仍被 TEST 引用的标准不能移除；已有历史采集和比较证据不会删除。",
            "删除标准波形", MessageBoxButton.YesNo, MessageBoxImage.Question,
            MessageBoxResult.No) == MessageBoxResult.Yes;
        if (!confirmed) return;
        try { await _model.RemoveStandardAsync(standard); }
        catch (Exception error) when (error is not OutOfMemoryException)
        {
            MessageBox.Show(this, error.Message, "删除标准",
                MessageBoxButton.OK, MessageBoxImage.Warning);
        }
        e.Handled = true;
    }

    private void ShowComparison_Click(object sender, RoutedEventArgs e)
    {
        _workspaceMode = WaveWorkspaceMode.Comparison;
        HighlightMode(CompareModeButton);
        SetEvidencePanelOpen(true);
        RawCaptureTab.IsSelected = true;
        CompareSettings.IsExpanded = true;
        UpdateWaveVisualFocus();
    }

    private void ShowLatestCapture_Click(object sender, RoutedEventArgs e)
    {
        _workspaceMode = WaveWorkspaceMode.History;
        SetEvidencePanelOpen(true);
        SameCaptureTab.IsSelected = true;
        HighlightMode(HistoryModeButton);
        UpdateWaveVisualFocus();
        if (_model.LatestCaptureSessionId is { } id)
        {
            var match = _model.Sessions.FirstOrDefault(session => session.Id == id);
            if (match is not null)
                _model.SelectedSession = match;
        }
    }

    private void GoSaveStandard_Click(object sender, RoutedEventArgs e)
    {
        if (_model.LatestCaptureSessionId is { } id)
        {
            var match = _model.Sessions.FirstOrDefault(session => session.Id == id);
            if (match is not null)
                _model.SelectedSession = match;
        }
        ShowStandards_Click(sender, e);
    }

    private void FocusCaptureResult()
    {
        if (!Dispatcher.CheckAccess())
        {
            _ = Dispatcher.BeginInvoke(new Action(FocusCaptureResult));
            return;
        }
        // Present the recorded curves before asking whether to publish
        // them as a standard. Saving a standard is a separate user choice.
        _workspaceMode = WaveWorkspaceMode.Capture;
        HighlightMode(CaptureModeButton);
        // Recorded signal stays in the center for immediate crop and save.
        SetEvidencePanelOpen(false);
        UpdateWaveVisualFocus();
    }

    /// <summary>
    /// The parent must await actual evidence finalization before releasing
    /// WinUSB or closing the station. An async Closing event cannot be treated
    /// as a synchronous successful shutdown.
    /// </summary>
    public async Task<bool> PrepareForParentShutdownAsync()
    {
        if (_toolCloseInProgress) return false;
        if (!_toolClosePrepared)
        {
            _toolCloseInProgress = true;
            try
            {
                await _model.PrepareForToolCloseAsync();
                _toolClosePrepared = true;
            }
            catch (Exception error) when (error is not OutOfMemoryException)
            {
                MessageBox.Show(this,
                    "波形记录仍未完成安全保存；已阻止主窗口退出或切换工程：" + error.Message,
                    "波形工具收尾失败", MessageBoxButton.OK, MessageBoxImage.Warning);
                return false;
            }
            finally { _toolCloseInProgress = false; }
        }
        Close();
        return !IsVisible;
    }

    private async void OnToolClosing(object? sender,
        System.ComponentModel.CancelEventArgs e)
    {
        if (_toolClosePrepared) return;
        e.Cancel = true;
        if (_toolCloseInProgress) return;
        _toolCloseInProgress = true;
        try
        {
            await _model.PrepareForToolCloseAsync();
            _toolClosePrepared = true;
            _ = Dispatcher.BeginInvoke(new Action(Close));
        }
        catch (Exception error)
        {
            MessageBox.Show(this, "波形工具仍在保存真实采集证据，尚未释放 USB：" +
                error.Message, "不能安全关闭波形工具",
                MessageBoxButton.OK, MessageBoxImage.Warning);
        }
        finally { _toolCloseInProgress = false; }
    }

    private void OpenWaveFolder_Click(object sender, RoutedEventArgs e)
    {
        var picker = new Microsoft.Win32.OpenFolderDialog
        {
            Title = "选择真实波形归档目录（wave-records）",
            Multiselect = false
        };
        if (picker.ShowDialog(this) != true) return;
        try { _model.OpenIndependentArchive(picker.FolderName); }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or
                                       InvalidDataException or ArgumentException or InvalidOperationException)
        {
            MessageBox.Show(this, error.Message, "无法打开独立波形目录",
                MessageBoxButton.OK, MessageBoxImage.Warning);
        }
    }

    private void UseProjectWaveSource_Click(object sender, RoutedEventArgs e)
    {
        try { _model.UseProjectArchive(); }
        catch (Exception error) when (error is InvalidOperationException or
            IOException or UnauthorizedAccessException)
        {
            MessageBox.Show(this, error.Message, "无法切换波形来源",
                MessageBoxButton.OK, MessageBoxImage.Information);
        }
    }

    private void OpenConfiguration_Click(object sender, RoutedEventArgs e) => _openConfiguration();
    private void ClearCursors_Click(object sender, RoutedEventArgs e)
    {
        _cursorA = null;
        _cursorB = null;
        _model.CursorInfo = "点击同一信号轨道的两个位置测量 Δt、Δy 与区间极值。";
        RenderWave();
    }
    private void OnChartChanged()
    {
        // A real capture source can notify from a hardware callback thread.
        // Do not access WPF controls or Canvas children off the dispatcher.
        if (!Dispatcher.CheckAccess())
        {
            _ = Dispatcher.BeginInvoke(new Action(OnChartChanged),
                DispatcherPriority.Background);
            return;
        }
        if (!IsLoaded) return;
        if (_lastLiveMode != _model.IsLiveView ||
            _lastCropSessionId != _model.SelectedSession?.Id)
        {
            _lastLiveMode = _model.IsLiveView;
            _lastCropSessionId = _model.SelectedSession?.Id;
            _cursorA = null;
            _cursorB = null;
        }
        UpdateWaveVisualFocus();
        RenderWave();
    }
    private void WavePlot_SizeChanged(object sender, SizeChangedEventArgs e) => RenderWave();
    private void WavePlotViewport_SizeChanged(object sender, SizeChangedEventArgs e) =>
        RenderWave();

    private static SolidColorBrush Brush(string hex)
    {
        var color = (Color)ColorConverter.ConvertFromString(hex)!;
        var brush = new SolidColorBrush(color);
        brush.Freeze();
        return brush;
    }

    private static TextBlock Text(string content, double size, string hex, bool bold = false)
    {
        return new TextBlock
        {
            Text = content,
            FontSize = size,
            Foreground = Brush(hex),
            FontWeight = bold ? FontWeights.SemiBold : FontWeights.Normal,
            IsHitTestVisible = false,
            TextTrimming = TextTrimming.CharacterEllipsis
        };
    }
    private TextBlock AtText(string content, double x, double y, double size,
        string hex, bool bold = false, double? width = null)
    {
        var label = Text(content, size, hex, bold);
        if (width.HasValue) label.Width = Math.Max(10, width.Value);
        Canvas.SetLeft(label, x);
        Canvas.SetTop(label, y);
        WavePlot.Children.Add(label);
        return label;
    }
    private Line Line(double x1, double y1, double x2, double y2,
        string hex, double stroke = 1, bool dashed = false)
    {
        var element = new Line
        {
            X1 = x1, X2 = x2, Y1 = y1, Y2 = y2,
            Stroke = Brush(hex), StrokeThickness = stroke,
            StrokeDashArray = dashed ? new DoubleCollection { 4, 4 } : null,
            IsHitTestVisible = false
        };
        WavePlot.Children.Add(element);
        return element;
    }

    private void RenderWave()
    {
        // One render per dispatcher turn: selection, layout, cursor and model
        // changes may all arrive together. Prefer processing mouse input first.
        if (_renderQueued || !IsLoaded || WavePlot is null) return;
        _renderQueued = true;
        _ = Dispatcher.BeginInvoke(new Action(() =>
        {
            _renderQueued = false;
            RenderWaveCore();
        }), DispatcherPriority.Background);
    }

    private void RenderWaveCore()
    {
        if (_isRendering || WavePlot is null) return;
        _isRendering = true;
        try
        {
            var lanes = _model.GetPlotLanes();
            var count = Math.Max(1, lanes.Count);
            var availableHeight = Math.Max(470, WavePlotViewport.ActualHeight);
            _laneHeight = Math.Clamp((availableHeight - TopMargin - BottomMargin) / count,
                174, 335);
            var desiredHeight = Math.Max(availableHeight,
                TopMargin + count * _laneHeight + BottomMargin);
            if (Math.Abs(WavePlot.Height - desiredHeight) > 0.5)
                WavePlot.Height = desiredHeight;
            WavePlot.Children.Clear();
            _cropStartLine = null;
            _cropEndLine = null;
            _cropStartLabel = null;
            _cropEndLabel = null;
            _cropLeftShade = null;
            _cropRightShade = null;
            var width = WavePlot.ActualWidth;
            if (width < LeftMargin + RightMargin + 80) return;
            var chartWidth = width - LeftMargin - RightMargin;
            var fullHeight = TopMargin + count * _laneHeight;
            var bounds = _model.VisibleTimeBounds(lanes);
            _lastPlotRange = bounds;
            if (bounds is not { } range)
            {
                // The XAML empty state owns the one actionable instruction.
                // Never paint a second instruction into the plot canvas.
                return;
            }
            var timeSpan = Math.Max(1e-9, range.Max - range.Min);
            double X(double time) => LeftMargin + (time - range.Min) /
                timeSpan * chartWidth;

            // All lanes share the same observation time axis.
            for (var tick = 0; tick <= 6; tick++)
            {
                var time = range.Min + (range.Max - range.Min) * tick / 6d;
                var x = X(time);
                Line(x, TopMargin, x, fullHeight, "#DFE7EF", 1, true);
                AtText(time.ToString("F2") + " s", x - 16, fullHeight + 6, 11, "#52677D");
            }
            AtText("相对时间（秒）", LeftMargin, 3, 11, "#60758B");

            for (var i = 0; i < lanes.Count; i++)
            {
                var lane = lanes[i];
                var sectionTop = TopMargin + i * _laneHeight;
                var upper = sectionTop + 24;
                var lower = sectionTop + _laneHeight - 28;
                var trackHeight = lower - upper;
                var visibleActualRaw = lane.Actual.Where(p =>
                    double.IsFinite(p.Seconds) && p.Seconds >= range.Min &&
                    p.Seconds <= range.Max).ToArray();
                var visibleReferenceRaw = (lane.Reference ?? Array.Empty<WaveChartPoint>()).Where(p =>
                    double.IsFinite(p.Seconds) && p.Seconds >= range.Min &&
                    p.Seconds <= range.Max).ToArray();
                // Invalid values remain in the polyline input so the renderer
                // knows where to BREAK the trace; they are excluded only from
                // numeric scaling and from the tolerance polygon.
                var visibleActual = visibleActualRaw.Where(p =>
                    double.IsFinite(p.Value)).ToArray();
                var visibleReference = visibleReferenceRaw.Where(p =>
                    double.IsFinite(p.Value)).ToArray();
                var allValues = visibleActual.Select(p => p.Value).Concat(
                    visibleReference.Select(p => p.Value)).ToArray();
                var minValue = allValues.Length == 0 ? 0 : allValues.Min();
                var maxValue = allValues.Length == 0 ? 1 : allValues.Max();
                if (lane.Tolerance is { } tolerance && visibleReference.Length > 0)
                {
                    var envelope = visibleReference.Max(point =>
                        tolerance + Math.Abs(point.Value) * lane.RelativeTolerance);
                    minValue -= envelope;
                    maxValue += envelope;
                }
                if (maxValue - minValue < 1e-10)
                {
                    minValue -= 0.5;
                    maxValue += 0.5;
                }
                var pad = (maxValue - minValue) * 0.10;
                minValue -= pad;
                maxValue += pad;
                double Y(double val) => upper + (maxValue - val) /
                    (maxValue - minValue) * trackHeight;

                WavePlot.Children.Add(new Rectangle
                {
                    Width = width - 2, Height = _laneHeight - 2,
                    Stroke = Brush("#DFE6EE"),
                    Fill = Brush(i % 2 == 0 ? "#FBFCFE" : "#F7FAFD"),
                    StrokeThickness = 1,
                    IsHitTestVisible = false
                });
                var panel = WavePlot.Children[WavePlot.Children.Count - 1];
                Canvas.SetLeft(panel, 1);
                Canvas.SetTop(panel, sectionTop);
                for (var grid = 0; grid <= 6; grid++)
                {
                    var time = range.Min + (range.Max - range.Min) * grid / 6d;
                    var gridX = X(time);
                    Line(gridX, sectionTop + 3, gridX,
                        sectionTop + _laneHeight - 13, "#E4EBF2", 1, true);
                }
                AtText(lane.Name, 9, sectionTop + 13, 14, "#213F5B", true, 95);
                AtText(lane.Unit, 9, sectionTop + 34, 12, "#52677D", false, 95);
                AtText(lane.Detail, 9, sectionTop + _laneHeight - 35, 10,
                    "#60758B", false, 96);
                Line(LeftMargin, lower, width - RightMargin, lower, "#B4C7D8");
                foreach (var fraction in new[] { 0d, 0.5d, 1d })
                {
                    var value = minValue + (maxValue - minValue) * fraction;
                    var y = Y(value);
                    Line(LeftMargin, y, width - RightMargin, y, "#E4EBF2");
                    AtText(value.ToString("G4"), 56, y - 7, 11, "#52677D", false, 50);
                }

                // Reference and its tolerance envelope share exactly this lane's unit.
                if (visibleReference.Length > 0)
                {
                    if (lane.Tolerance is { } band && double.IsFinite(band) && band >= 0 &&
                        visibleReference.Length >= 2 &&
                        !TraceHasDiscontinuities(visibleReferenceRaw))
                    {
                        var points = new PointCollection();
                        foreach (var point in visibleReference)
                            points.Add(new Point(X(point.Seconds),
                                Y(point.Value + band +
                                  Math.Abs(point.Value) * lane.RelativeTolerance)));
                        foreach (var point in visibleReference.Reverse())
                            points.Add(new Point(X(point.Seconds),
                                Y(point.Value - band -
                                  Math.Abs(point.Value) * lane.RelativeTolerance)));
                        WavePlot.Children.Add(new Polygon
                        {
                            Points = points,
                            Fill = new SolidColorBrush(Color.FromArgb(28, 74, 128, 170)),
                            StrokeThickness = 0,
                            IsHitTestVisible = false
                        });
                    }
                    DrawTrace(visibleReferenceRaw, X, Y, "#718AA8", 1.7, true, lane.StepStyle);
                    AtText("参考", width - 73, sectionTop + 8, 11, "#60758B");
                }
                if (visibleActual.Length > 0)
                {
                    DrawTrace(visibleActualRaw, X, Y, lane.Color, 2.3, false, lane.StepStyle);
                    if (TraceHasDiscontinuities(visibleActualRaw))
                        AtText("存在采样缺口 · 已断线显示", width - 235,
                            sectionTop + 26, 11, "#9B5D1A", false, 210);
                }
                else
                    AtText("无有效真实采样（信号未更新或数值无效）",
                        LeftMargin + 15, sectionTop + 71, 13, "#60758B");
                Line(LeftMargin, sectionTop + _laneHeight - 1,
                    width - RightMargin, sectionTop + _laneHeight - 1, "#CBD6E3");
            }

            // KEY/CAN/IGN timestamps are real completed-step facts, not
            // interpolated estimates. They use the same session time axis.
            foreach (var action in _model.IsLiveView ||
                     _model.SelectedSession is null
                     ? Array.Empty<WaveActionMarker>()
                     : _model.CropActionMarkers)
            {
                if (action.StartSeconds < range.Min || action.StartSeconds > range.Max)
                    continue;
                var markerX = X(action.StartSeconds);
                Line(markerX, TopMargin + 15, markerX, fullHeight,
                    "#95A7B9", 1, true);
                var name = action.Label.Length > 16
                    ? action.Label[..16] + "…" : action.Label;
                AtText(name, Math.Clamp(markerX + 4, LeftMargin,
                    width - RightMargin - 115), TopMargin + 3, 10, "#70879B",
                    false, 115);
            }
            if (_model.CurrentCrop is { HasSelection: true } crop &&
                ! _model.IsLiveView)
            {
                var aX = X(crop.StartSeconds!.Value);
                var bX = X(crop.EndSeconds!.Value);
                var top = TopMargin;
                var height = Math.Max(0, fullHeight - top);
                Rectangle Dim(double x, double wide)
                {
                    var shade = new Rectangle
                    {
                        Width = Math.Max(0, wide), Height = height,
                        Fill = new SolidColorBrush(Color.FromArgb(26, 65, 105, 145)),
                        IsHitTestVisible = false
                    };
                    Canvas.SetLeft(shade, x);
                    Canvas.SetTop(shade, top);
                    WavePlot.Children.Add(shade);
                    return shade;
                }
                _cropLeftShade = Dim(LeftMargin, Math.Max(0, aX - LeftMargin));
                _cropRightShade = Dim(bX, Math.Max(0, width - RightMargin - bX));
                _cropStartLine = Line(aX, top, aX, fullHeight, "#227CC0", 1.5, true);
                _cropEndLine = Line(bX, top, bX, fullHeight, "#227CC0", 1.5, true);
                _cropStartLabel = AtText("A " + crop.StartSeconds.Value.ToString("F2") + " s",
                    Math.Clamp(aX + 4, LeftMargin, width - 115),
                    fullHeight - 13, 11, "#227CC0", true, 100);
                _cropEndLabel = AtText("B " + crop.EndSeconds.Value.ToString("F2") + " s",
                    Math.Clamp(bX - 100, LeftMargin, width - 115),
                    fullHeight - 13, 11, "#227CC0", true, 100);
            }

            foreach (var mark in new[] { _cursorA, _cursorB })
            {
                if (!mark.HasValue || mark.Value < range.Min || mark.Value > range.Max) continue;
                var x = X(mark.Value);
                Line(x, TopMargin, x, fullHeight, "#C35B32", 1.4, true);
            }
        }
        catch (Exception error)
        {
            WavePlot.Children.Clear();
            AtText("绘图无法显示真实采样：" + error.Message, 18, 20, 13, "#A12A26");
        }
        finally { _isRendering = false; }
    }

    private static double VisualGapLimit(IReadOnlyList<WaveChartPoint> raw) =>
        WaveDisplayContinuity.GapLimit(raw);

    private static bool TraceHasDiscontinuities(IReadOnlyList<WaveChartPoint> raw) =>
        WaveDisplayContinuity.HasDiscontinuities(raw);

    private void DrawTrace(IReadOnlyList<WaveChartPoint> points,
        Func<double, double> x, Func<double, double> y,
        string color, double thickness, bool dashed, bool stepped)
    {
        if (points.Count == 0) return;
        var maxGap = VisualGapLimit(points);
        var stroke = Brush(color);
        var currentSegment = new List<WaveChartPoint>();

        void EmitSegment()
        {
            if (currentSegment.Count == 0) return;
            IReadOnlyList<WaveChartPoint> preview = currentSegment;
            if (preview.Count > 1900)
                preview = WaveChartAnalysis.InWindow(preview,
                    preview[0].Seconds, preview[^1].Seconds, 1700);
            if (preview.Count == 1)
            {
                var dot = new Ellipse
                {
                    Width = 5, Height = 5, Fill = stroke,
                    IsHitTestVisible = false
                };
                Canvas.SetLeft(dot, x(preview[0].Seconds) - 2.5);
                Canvas.SetTop(dot, y(preview[0].Value) - 2.5);
                WavePlot.Children.Add(dot);
            }
            else if (preview.Count > 1)
            {
                var path = new Polyline
                {
                    Stroke = stroke,
                    StrokeThickness = thickness,
                    StrokeLineJoin = PenLineJoin.Round,
                    StrokeDashArray = dashed ? new DoubleCollection { 6, 4 } : null,
                    IsHitTestVisible = false
                };
                var previous = preview[0];
                path.Points.Add(new Point(x(previous.Seconds), y(previous.Value)));
                foreach (var sample in preview.Skip(1))
                {
                    if (stepped)
                        path.Points.Add(new Point(x(sample.Seconds), y(previous.Value)));
                    path.Points.Add(new Point(x(sample.Seconds), y(sample.Value)));
                    previous = sample;
                }
                WavePlot.Children.Add(path);
            }
            currentSegment.Clear();
        }

        WaveChartPoint? last = null;
        foreach (var sample in points)
        {
            if (!double.IsFinite(sample.Seconds) || !double.IsFinite(sample.Value))
            {
                EmitSegment();
                last = null;
                continue;
            }
            if (last is { } previous &&
                (sample.Seconds <= previous.Seconds ||
                 sample.Seconds - previous.Seconds > maxGap))
                EmitSegment();
            currentSegment.Add(sample);
            last = sample;
        }
        EmitSegment();
    }

    // A cursor is an engineering observation, not a TEST verdict. Never
    // display numerical extrema for a time interval crossing missing samples.
    // Validate the complete order because WaveChartAnalysis.Nearest uses a
    // binary search and assumes monotonically increasing time coordinates.
    private static bool HasReliableCursorInterval(
        IReadOnlyList<WaveChartPoint> raw, double first, double second) =>
        WaveDisplayContinuity.CanMeasure(raw, first, second);

    private void ConfirmCrop_Click(object sender, RoutedEventArgs e)
    {
        _model.CommitCropCursor();
        RenderWave();
    }

    private void RestoreAutoCrop_Click(object sender, RoutedEventArgs e)
    {
        _model.RestoreSuggestedCrop();
        RenderWave();
    }

    private void WavePlot_MouseMove(object sender, MouseEventArgs e)
    {
        if (_movingCropCursor == 0)
        {
            if (_model.CurrentCrop is not { HasSelection: true } cursor ||
                _model.SelectedSession is null) return;
            if (_lastPlotRange is not { } b || WavePlot.ActualWidth <=
                LeftMargin + RightMargin + 50) return;
            var x = e.GetPosition(WavePlot).X;
            double X(double time) => LeftMargin + (time - b.Min) /
                (b.Max - b.Min) * (WavePlot.ActualWidth - LeftMargin - RightMargin);
            WavePlot.Cursor = Math.Min(Math.Abs(x - X(cursor.StartSeconds!.Value)),
                Math.Abs(x - X(cursor.EndSeconds!.Value))) <= 12
                ? Cursors.SizeWE : Cursors.Cross;
            return;
        }
        var now = Environment.TickCount64;
        if (now - _lastCropDragUpdate < 35) return;
        _lastCropDragUpdate = now;
        if (_lastPlotRange is not { } range || WavePlot.ActualWidth <=
            LeftMargin + RightMargin + 50) return;
        var ratio = Math.Clamp((e.GetPosition(WavePlot).X - LeftMargin) /
            (WavePlot.ActualWidth - LeftMargin - RightMargin), 0, 1);
        _model.PreviewCropCursor(_movingCropCursor == 1,
            range.Min + ratio * (range.Max - range.Min));
        UpdateCropOverlay();
    }

    private void WavePlot_MouseLeftButtonUp(object sender, MouseButtonEventArgs e)
    {
        // Commit the exact pointer release location, not just the previous
        // throttled preview frame (important for fine dashed-cursor tuning).
        if (_movingCropCursor != 0 && _lastPlotRange is { } range &&
            WavePlot.ActualWidth > LeftMargin + RightMargin + 50)
        {
            var ratio = Math.Clamp((e.GetPosition(WavePlot).X - LeftMargin) /
                (WavePlot.ActualWidth - LeftMargin - RightMargin), 0, 1);
            _model.PreviewCropCursor(_movingCropCursor == 1,
                range.Min + ratio * (range.Max - range.Min));
            UpdateCropOverlay();
        }
        EndCropDrag();
    }

    // During drag only mutate six existing lightweight overlay elements.
    // The measured sample geometry stays untouched until mouse release.
    private void UpdateCropOverlay()
    {
        if (_lastPlotRange is not { } range ||
            _model.CurrentCrop is not { HasSelection: true } crop ||
            _cropStartLine is null || _cropEndLine is null ||
            _cropStartLabel is null || _cropEndLabel is null ||
            _cropLeftShade is null || _cropRightShade is null) return;
        var width = WavePlot.ActualWidth;
        if (width <= LeftMargin + RightMargin + 50) return;
        var scale = (width - LeftMargin - RightMargin) /
            Math.Max(1e-9, range.Max - range.Min);
        var a = Math.Clamp(LeftMargin + (crop.StartSeconds!.Value - range.Min) * scale,
            LeftMargin, width - RightMargin);
        var b = Math.Clamp(LeftMargin + (crop.EndSeconds!.Value - range.Min) * scale,
            LeftMargin, width - RightMargin);
        _cropStartLine.X1 = _cropStartLine.X2 = a;
        _cropEndLine.X1 = _cropEndLine.X2 = b;
        _cropLeftShade.Width = Math.Max(0, a - LeftMargin);
        _cropRightShade.Width = Math.Max(0, width - RightMargin - b);
        Canvas.SetLeft(_cropRightShade, b);
        _cropStartLabel.Text = "A " + crop.StartSeconds.Value.ToString("F2") + " s";
        _cropEndLabel.Text = "B " + crop.EndSeconds.Value.ToString("F2") + " s";
        Canvas.SetLeft(_cropStartLabel, Math.Clamp(a + 4, LeftMargin, width - 115));
        Canvas.SetLeft(_cropEndLabel, Math.Clamp(b - 100, LeftMargin, width - 115));
    }

    private void WavePlot_LostMouseCapture(object sender, MouseEventArgs e)
    {
        EndCropDrag();
    }

    private void EndCropDrag()
    {
        if (_movingCropCursor == 0) return;
        _movingCropCursor = 0;
        if (WavePlot.IsMouseCaptured) WavePlot.ReleaseMouseCapture();
        _model.CommitCropCursor();
        RenderWave();
    }

    private void WavePlot_Click(object sender, MouseButtonEventArgs e)
    {
        var lanes = _model.GetPlotLanes();
        var bounds = _model.VisibleTimeBounds(lanes);
        if (bounds is not { } b || lanes.Count == 0 ||
            WavePlot.ActualWidth < LeftMargin + RightMargin + 50) return;
        var point = e.GetPosition(WavePlot);
        var index = (int)Math.Floor((point.Y - TopMargin) / _laneHeight);
        if (index < 0 || index >= lanes.Count || lanes[index].Actual.Count == 0) return;
        var ratio = Math.Clamp((point.X - LeftMargin) /
            (WavePlot.ActualWidth - LeftMargin - RightMargin), 0, 1);
        var seconds = b.Min + ratio * (b.Max - b.Min);
        if (_model.SelectedSession is not null &&
            _model.CurrentCrop is { HasSelection: true } crop)
        {
            double X(double time) => LeftMargin + (time - b.Min) /
                (b.Max - b.Min) * (WavePlot.ActualWidth - LeftMargin - RightMargin);
            var distanceA = Math.Abs(point.X - X(crop.StartSeconds!.Value));
            var distanceB = Math.Abs(point.X - X(crop.EndSeconds!.Value));
            if (Math.Min(distanceA, distanceB) <= 12)
            {
                _movingCropCursor = distanceA <= distanceB ? 1 : 2;
                WavePlot.CaptureMouse();
                e.Handled = true;
                return;
            }
        }
        // Two clicks select crop A/B; Shift-click retains measurement mode.
        if (_model.SelectedSession is not null &&
            Keyboard.Modifiers != ModifierKeys.Shift)
        {
            if (_cursorA is null || _cursorB is not null)
            {
                _cursorA = seconds;
                _cursorB = null;
                _cursorLane = index;
                _model.CursorInfo = "已设置截取起点 A；再次点击选取终点 B。";
            }
            else
            {
                _cursorB = seconds;
                _model.SelectCropInterval(_cursorA.Value, _cursorB.Value);
                _cursorA = null;
                _cursorB = null;
                _model.CursorInfo = _model.CropStatus;
            }
            RenderWave();
            e.Handled = true;
            return;
        }
        if (_cursorA is null || _cursorB is not null || _cursorLane != index)
        {
            _cursorA = seconds;
            _cursorB = null;
            _cursorLane = index;
            _model.CursorInfo = lanes[index].Name + "：游标 A 已设置；再次点击该轨道以测量区间。";
        }
        else
        {
            _cursorB = seconds;
            try
            {
                if (!HasReliableCursorInterval(lanes[index].Actual,
                        _cursorA.Value, _cursorB.Value))
                {
                    _model.CursorInfo = lanes[index].Name +
                        "：选区存在无效样本、乱序时间或采样缺口，不输出误导性的 Δy／极值；请缩小范围核对真实证据。";
                }
                else
                {
                    var measure = WaveChartAnalysis.Measure(lanes[index].Actual,
                        _cursorA.Value, _cursorB.Value);
                    _model.CursorInfo = measure is null ? "选定范围内没有真实样本。" :
                        lanes[index].Name + " · Δt " + measure.DeltaSeconds.ToString("F4") +
                        " s · Δy " + measure.DeltaValue.ToString("G6") + " " +
                        lanes[index].Unit + " · 最小 " + measure.Minimum.ToString("G6") +
                        " · 最大 " + measure.Maximum.ToString("G6");
                }
            }
            catch (Exception ex)
            {
                _model.CursorInfo = "游标测量失败：" + ex.Message;
            }
        }
        RenderWave();
    }
}
