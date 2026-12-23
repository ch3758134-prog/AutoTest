using System.Collections.ObjectModel;
using System.Globalization;
using System.IO;
using System.Text.Json;
using System.Windows.Media;
using System.Windows.Shapes;
using AutoTest.Specialists.Wave;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using AutoTest.Contracts;
using AutoTest.Core;
using AutoTest.Desktop.Configuration;
using AutoTest.Desktop.Dbc;
using AutoTest.Projects.Dbc;
using AutoTest.Testing.Authoring;
using Prism.Mvvm;

namespace AutoTest.Desktop.Testing;

public sealed record TestActionOption(string Key, string Category, string Title, string StepType,
    string TargetCategory, string Description, bool IsFrequent = false, bool ContextualOnly = false)
{
    public string DisplayName => Category + "  /  " + Title;
    public string Group => Category;
    // UI-only descriptions; the canonical TEST action descriptor owns the
    // real step type, parameters, defaults and execution capabilities.
    public string PaletteHint => StepActionPaletteCatalog.Hint(Key, Description);
    public string PaletteAccent => StepActionPaletteCatalog.Accent(Key);
}

public sealed record TestStepFieldChoice(string Value, string Label);

public sealed record PublicFlowChoice(Guid AssetId, int Revision, string Sha256, string Name)
{
    public string Label => Name;
}

public sealed class TestStepInputField : BindableBase
{
    private string _value;
    public TestStepInputField(string key, string value, string? label = null,
        string stepType = "", IReadOnlyList<TestStepFieldChoice>? customChoices = null)
    {
        Key = key;
        Label = label ?? StepUiCatalog.PropertyLabel(key);
        _value = value;
        Choices = customChoices ?? (key switch
        {
            "frameFormat" when stepType == "CanStopPeriodic" =>
            [
                new("Standard", "标准帧（11 位）"),
                new("Extended", "扩展帧（29 位）")
            ],
            "mode" when value is "Latest" or "Next" =>
            [
                new("Latest", "读取最近一次收到的信号"),
                new("Next", "等待下一次收到的信号")
            ],
            "operator" when stepType == "Calculate" &&
                value is "+" or "-" or "*" or "/" =>
            [
                new("+", "加"),
                new("-", "减"),
                new("*", "乘"),
                new("/", "除")
            ],
            "operator" when (stepType is "If" or "Expect" or "WaitUntil" or "AssertSignal") &&
                (value is "==" or "!=" or ">" or ">=" or "<" or "<=") =>
            [
                new("==", "等于"),
                new("!=", "不等于"),
                new(">", "大于"),
                new(">=", "大于等于"),
                new("<", "小于"),
                new("<=", "小于等于")
            ],
            _ => []
        });
    }
    public string Key { get; }
    public string Label { get; }
    public IReadOnlyList<TestStepFieldChoice> Choices { get; }
    public bool HasChoices => Choices.Count > 0;
    public string Value { get => _value; set => SetProperty(ref _value, value ?? ""); }
}
public sealed class TestSignalInputField : DbcEditableSignal
{
    public bool IsEditable { get; }
    public TestSignalInputField(DbcSignal signal, string value, string? displayName = null,
        string? description = null, IReadOnlyDictionary<long, string>? rawLabels = null,
        string? summary = null, bool isEditable = true)
        : base(signal, displayName, description, rawLabels, value, summary)
        => IsEditable = isEditable;
}

public sealed record StepCompositionResult(StepNode Step, TestTargetMapping? Mapping);

public sealed class WaveToleranceItem : BindableBase
{
    private string _value;
    public Guid ReferenceId { get; }
    public string Name { get; }
    public string Unit { get; }
    public string Value { get => _value; set => SetProperty(ref _value, value ?? ""); }
    public WaveToleranceItem(Guid referenceId, string name, string unit, string value)
    {
        ReferenceId = referenceId;
        Name = name;
        Unit = unit;
        _value = value;
    }
}

// Operator-facing reference. The TEST runtime continues to use the canonical
// captureKey supplied by a real WaveStart/WaveStop step.
public sealed record WaveCapturePickerOption(
    string CaptureKey, string Label, string SignalMappingName, bool Verified);

/// <summary>
/// A single user-facing action-to-step transaction. Selection and editing are offline only;
/// the physical execution fence remains exclusively in RealTestWorkbenchService.
/// </summary>
public partial class TestStepInspector : UserControl
{
    private static readonly StepDescriptorCatalog Catalog = StepDescriptorCatalog.Builtins();
    private static readonly HashSet<string> NewActionKeys = Catalog.EditingActions
        .Where(action => !action.HiddenFromPalette)
        .Select(action => action.Key).ToHashSet(StringComparer.Ordinal);
    private static readonly IReadOnlyList<TestActionOption> Options =
        Catalog.EditingActions.Select(action => new TestActionOption(
            action.Key, action.Category, action.Title, action.StepType,
            action.TargetCategory, action.Description, action.IsFrequent,
            action.ContextualOnly)).ToArray();

    public static IReadOnlyList<TestActionOption> PaletteActions(bool caseOnly) =>
        Options.Where(option => NewActionKeys.Contains(option.Key) &&
            option.ContextualOnly == caseOnly).ToArray();

    private readonly StepNode? _editing;
    private readonly WaveCaptureOptions? _captureOptions;
    private readonly IReadOnlyList<TestStepFieldChoice> _ifVariables;
     private IReadOnlyList<MappingChoice> _catalog;
    private readonly IReadOnlyList<TestTargetMapping> _boundMappings;
    private bool _ready;
    private TestActionOption? _selected;
    private MappingChoice? _selectedTarget;
    private readonly List<MappingChoice> _allTargets = [];
    private string _targetRevisionWarning = "";
    private bool _loadingCanData;
    private bool? _canStacked;
    private void Inspector_PreviewMouseWheel(object sender, MouseWheelEventArgs e)
    {
        // A wheel over a CLOSED ComboBox is navigation of the inspector,
        // never consent to alter KEY/IGN/wave/DBC configuration. When the
        // dropdown is open it legitimately scrolls the choices instead.
        var source = e.OriginalSource as DependencyObject;
        while (source is not null && !ReferenceEquals(source, this))
        {
            if (source is ComboBox picker)
            {
                if (picker.IsDropDownOpen) return;
                e.Handled = true;
                InspectorScroll.ScrollToVerticalOffset(
                    InspectorScroll.VerticalOffset - e.Delta / 3.0);
                return;
            }
            source = source is Visual
                ? VisualTreeHelper.GetParent(source)
                : LogicalTreeHelper.GetParent(source);
        }
    }

    private void CanSendPanel_SizeChanged(object sender, SizeChangedEventArgs e)
    {
        if (e.NewSize.Width <= 0 || CanDbcCard is null ||
            CanLeftColumn is null || CanGapColumn is null || CanRightColumn is null)
            return;
        // The full editor is now over both the TEST grid and CAN monitor.
        // On narrow windows, data and the optional DBC assistant stack instead
        // of forcing the 2-column minimum width beyond the visible viewport.
        var stack = e.NewSize.Width < 720;
        if (_canStacked == stack) return;
        _canStacked = stack;
        if (stack)
        {
            Grid.SetRow(CanDbcCard, 1);
            Grid.SetColumn(CanDbcCard, 0);
            CanLeftColumn.Width = new GridLength(1, GridUnitType.Star);
            CanGapColumn.Width = new GridLength(0);
            CanRightColumn.Width = new GridLength(0);
            CanDbcCard.Margin = new Thickness(0, 3, 0, 8);
        }
        else
        {
            Grid.SetRow(CanDbcCard, 0);
            Grid.SetColumn(CanDbcCard, 2);
            CanLeftColumn.Width = new GridLength(1, GridUnitType.Star);
            CanGapColumn.Width = new GridLength(12);
            CanRightColumn.Width = new GridLength(1.15, GridUnitType.Star);
            CanDbcCard.Margin = new Thickness(0);
        }
    }
    private bool _explicitRawCan;
    private uint? _rawFormatId;
    private bool _rawFormatExtended;
    private string _canSignalError = "";
    private bool _filteringTargets;
    private bool IsCanSend => _selected?.Key == "can";
    private bool IsDbcSignal => _selected?.TargetCategory == "signal";
    public double PreferredEditorWidth => _selected?.StepType == "WaveCheck" ? 680 :
        IsCanSend ? 970 :
        _selected?.Key == "key" ? 790 :
        _selected?.StepType == "WaveStop" ? 450 :
        _selected?.TargetCategory == "wave" ? 960 :
        IsDbcSignal ? 880 : 620;
    public double PreferredEditorHeight => _selected?.StepType == "WaveCheck" ? 710 :
        IsCanSend ? 600 :
        _selected?.Key == "key" ? 525 :
        _selected?.StepType == "WaveStop" ? 310 :
        _selected?.TargetCategory == "wave" ? 560 :
        IsDbcSignal ? 620 : 440;
    // CAN sending uses the DBC picker, not a second hidden ComboBox.
    // Keep its draft selection in the editor model rather than in WPF state.
    private MappingChoice? _canTargetCandidate;
    private MappingChoice? ActiveTargetChoice => IsCanSend
        ? _canTargetCandidate : TargetPicker.SelectedItem as MappingChoice;

    private void SelectActiveTarget(MappingChoice? selected)
    {
        if (IsCanSend) _canTargetCandidate = selected;
        else TargetPicker.SelectedItem = selected;
    }
    private uint _selectedMask;
    private readonly CheckBox[] _rawKeys = new CheckBox[20];
    private bool _updatingRawKeys;

     public ObservableCollection<MappingChoice> AvailableTargets { get; } = new();
    public ObservableCollection<TestStepInputField> ParameterFields { get; } = new();
    public ObservableCollection<PublicFlowChoice> AvailableFlowChoices { get; } = new();
    public ObservableCollection<WaveCapturePickerOption> WaveCaptureSources { get; } = new();
    public ObservableCollection<TestSignalInputField> SignalValues { get; } = new();
    public ObservableCollection<WaveStandardGroup> WaveStandardChoices { get; } = new();
    public ObservableCollection<TestStepFieldChoice> WaveStartChoices { get; } = new();
    public ObservableCollection<WaveToleranceItem> WaveToleranceChoices { get; } = new();
    private bool _populatingWaveCheck;
     public StepCompositionResult? Result { get; private set; }
    public Action? OpenWaveWorkbenchRequested { get; set; }
    public Func<Task<IReadOnlyList<MappingChoice>>>? ReloadWaveProfilesAsync { get; set; }
    private bool _reloadingWaveProfiles;
    private string? _waveCatalogError;
    public Func<StepCompositionResult, bool>? ApplyRequested { get; set; }
    public Func<string>? ApplyFailureReason { get; set; }
    public Action<string>? StepActionRequested { get; set; }
    public event Action? Cancelled;
    /// <summary>
    /// Raised only after the canonical TEST transaction was accepted and the
    /// Inspector dirty flag was cleared, not during the applying callback.
    /// </summary>
    public event Action? AppliedSuccessfully;
    public bool HasPendingEdits { get; private set; }
    public bool AddNextAfterApply { get; private set; }
    private bool _trackEdits;

    public void FocusName()
    {
        NameInput.Focus();
        NameInput.SelectAll();
    }

    public void FocusPrimary()
    {
        // The primary task is configuring an operation, not renaming it.
        if (IsCanSend) { FrameIdInput.Focus(); FrameIdInput.SelectAll(); return; }
        if (_selected?.StepType == "WaveCheck")
        {
            WaveStandardPicker.Focus();
            return;
        }
        if (_selected?.StepType == "WaveStop")
        {
            WaveCapturePicker.Focus();
            return;
        }
        if (_selected?.TargetCategory == "wave")
        {
            TargetPicker.Focus();
            return;
        }
        if (_selected?.TargetCategory == "signal")
        {
            SignalDbcPicker.Focus();
            return;
        }
        if (_selected?.Key == "ign") { IgnitionState.Focus(); return; }
        if (_selected?.Key == "key") { KeyHoldMode.Focus(); return; }

        // Ordinary scalar steps enter their actual parameter directly.
        var field = FirstEditableField(ParameterList);
        if (field is not null)
        {
            field.Focus();
            if (field is TextBox text) text.SelectAll();
            return;
        }
        FocusName();
    }

    private static Control? FirstEditableField(DependencyObject current)
    {
        if (current is TextBox { IsVisible: true } box) return box;
        if (current is ComboBox { IsVisible: true } picker) return picker;
        for (var i = 0; i < VisualTreeHelper.GetChildrenCount(current); ++i)
        {
            var child = FirstEditableField(VisualTreeHelper.GetChild(current, i));
            if (child is not null) return child;
        }
        return null;
    }

    public void ShowPendingWarning() =>
        ErrorText.Text = "请完成当前字段；有效修改将自动保存，输入有误时会保留本窗口。";

    private void MarkDraftChanged()
    {
        if (!_trackEdits) return;
        HasPendingEdits = true;
        ErrorText.Text = "";
    }

    private void ConfirmAndAdd_Click(object sender, RoutedEventArgs e)
    {
        AddNextAfterApply = true;
        if (!TryApplyChanges()) AddNextAfterApply = false;
    }

    private void Cancel_Click(object sender, RoutedEventArgs e)
    {
        HasPendingEdits = false;
        Cancelled?.Invoke();
    }

    public TestStepInspector(IReadOnlyList<MappingChoice> catalog,
        IReadOnlyList<TestTargetMapping> boundMappings, StepNode? editing = null,
        string? initialActionKey = null, bool caseOnly = false,
        IReadOnlyList<PublicFlowChoice>? publicFlows = null,
        IReadOnlyList<TestStepFieldChoice>? ifVariables = null,
        string? waveCatalogError = null,
        WaveCaptureOptions? captureOptions = null,
        IReadOnlyList<WaveStandardGroup>? waveStandards = null,
        IReadOnlyList<TestStepFieldChoice>? waveStartSteps = null)
    {
        _captureOptions = captureOptions;
        _ifVariables = ifVariables ?? [];
        _waveCatalogError = waveCatalogError;
         _catalog = catalog;
        _boundMappings = boundMappings;
        _editing = editing;
        InitializeComponent();
        DataContext = this;
        BuildRawKeyGrid();
        _ready = true;
        // A STEP Inspector is never the place to create a new node.
        // The only creation path is ActionPalette -> transaction.Insert -> StepId.
        if (editing is null)
            throw new ArgumentNullException(nameof(editing),
                "先从中央步骤列表选择操作类型，不能在 Inspector 内直接新增。");
        Heading.Text = "编辑步骤";
        StepEnabledInput.IsChecked = StepExecutionPolicy.IsEnabled(editing);
        StepActionsPanel.Visibility = Visibility.Collapsed;
        ConfirmButton.Content = "完成";
        ConfirmAndAddButton.Visibility = initialActionKey is null
            ? Visibility.Collapsed : Visibility.Visible;
        var mapping = boundMappings.FirstOrDefault(m =>
            string.Equals(m.Name, editing.Properties.GetValueOrDefault("target", ""),
                StringComparison.OrdinalIgnoreCase));
        // One canonical persisted-action resolver is shared with the edit
        // command. The selected editor must not depend on a now-lost
        // insertion-time palette key or a translated STEP display name.
        var editingAction = StepEditingActionResolver.Resolve(
            StepDescriptorCatalog.Builtins(), editing, boundMappings, initialActionKey);
        // An applied raw mapping remains raw when reopening its inspector.
        _explicitRawCan = mapping?.Kind == TestTargetKind.RawCan &&
            mapping.Name.StartsWith("RAW-ECU-CAN-", StringComparison.OrdinalIgnoreCase);
        var chosen = Options.FirstOrDefault(x => x.Key == editingAction?.Key &&
            x.StepType == editing.Type);
        if (chosen is null)
        {
            TypeLabel.Text = "未知步骤类型";
            ActionDescription.Visibility = Visibility.Visible;
            ActionDescription.Text = "当前 TEST 格式不支持此步骤类型。请删除该节点，并使用当前步骤目录重新创建。";
            NameInput.Text = editing.Name;
            StepCode.Text = editing.Id.ToString()[^5..];
            ConfirmButton.IsEnabled = false;
            ErrorText.Text = "未知步骤类型不能编辑或执行。";
        }
        else
        {
            _selected = chosen;
            TypeIcon.Text = chosen.StepType switch
            {
                "Write" or "Read" or "WaitUntil" or "AssertSignal" => "⇄",
                "WaveStart" or "WaveStop" or "WaveAnalyze" or "WaveCompare" or
                    "WaveCheck" => "〰",
                "If" or "Switch" or "Case" => "⑂",
                "Loop" => "⟳",
                "Wait" => "◷",
                _ => "▣"
            };
            TypeLabel.Text = chosen.Title;
            StepCode.Text = editing.Id.ToString()[^5..];
            ActionDescription.Text = chosen.Description;
            if (chosen.StepType == "If")
                ActionDescription.Text = "IF 只选择执行分支，不负责判定 ECU PASS/FAIL。变量必须由前面的读取、设置或计算步骤产生；数据无效时不进入 ELSE。";
            ActionDescription.Visibility = chosen.StepType is "If" or "Write"
                ? Visibility.Visible : Visibility.Collapsed;
            TypeLabel.ToolTip = chosen.Description;
            NameInput.Text = editing.Name;
            BuildParameters(chosen);
            BuildTargets(chosen);
            BuildPublicFlowPicker(chosen, editing, publicFlows ?? []);
            InitializeWaveCaptureEditor(initialActionKey is not null);
            InitializeWaveCheck(waveStandards ?? [], waveStartSteps ?? []);
            TargetPicker.SelectionChanged += (_, _) => UpdateWaveCaptureHint();
        }
        AddHandler(TextBox.TextChangedEvent,
            new TextChangedEventHandler((sender, e) =>
            {
                if (ReferenceEquals(e.OriginalSource, TargetSearch) ||
                    ReferenceEquals(e.OriginalSource, CanSignalSearch)) return;
                MarkDraftChanged();
                if (IsCanSend && !_loadingCanData && CanDataCard is not null)
                    UpdateCanFramePreview();
            }), true);
        AddHandler(Selector.SelectionChangedEvent,
            new SelectionChangedEventHandler((sender, e) =>
            {
                MarkDraftChanged();
                if (IsCanSend && !_loadingCanData && CanDataCard is not null)
                    UpdateCanFramePreview();
            }), true);
        AddHandler(ToggleButton.CheckedEvent,
            new RoutedEventHandler((sender, e) => MarkDraftChanged()), true);
        AddHandler(ToggleButton.UncheckedEvent,
            new RoutedEventHandler((sender, e) => MarkDraftChanged()), true);
        Loaded += (_, _) =>
        {
            _trackEdits = true;
        };
    }

    private static Guid StandardIdentity(WaveStandardGroup group) =>
        group.Channels[0].StandardId ?? group.Channels[0].Reference.Asset.Id.Value;

    private void InitializeWaveCheck(
        IReadOnlyList<WaveStandardGroup> standards,
        IReadOnlyList<TestStepFieldChoice> earlierSteps)
    {
        var active = _selected?.StepType == "WaveCheck";
        WaveCheckPanel.Visibility = active ? Visibility.Visible : Visibility.Collapsed;
        ObjectAndWaveGrid.Visibility = active ? Visibility.Collapsed : Visibility.Visible;
        if (!active) return;
        _populatingWaveCheck = true;
        try
        {
            WaveStandardChoices.Clear();
            foreach (var standard in standards) WaveStandardChoices.Add(standard);
            WaveStartChoices.Clear();
            foreach (var step in earlierSteps) WaveStartChoices.Add(step);

            var wantedStandard = _editing?.Properties.GetValueOrDefault("standardId", "");
            var wantedStart = _editing?.Properties.GetValueOrDefault("startStepId", "");
            // One unambiguous resource/start can be selected immediately.
            // Never guess when the engineer has multiple standards or starts;
            // never silently replace a previously saved missing reference.
            WaveStandardPicker.SelectedItem = WaveStandardChoices.FirstOrDefault(x =>
                StandardIdentity(x).ToString("D") == wantedStandard) ??
                (string.IsNullOrWhiteSpace(wantedStandard) &&
                 WaveStandardChoices.Count == 1 ? WaveStandardChoices[0] : null);
            WaveStartPicker.SelectedItem = WaveStartChoices.FirstOrDefault(x =>
                x.Value == wantedStart) ??
                (string.IsNullOrWhiteSpace(wantedStart) &&
                 WaveStartChoices.Count == 1 ? WaveStartChoices[0] : null);
            WaveCheckShiftInput.Text = _editing is null ? "0" :
                _editing.Properties.GetValueOrDefault("fixedOffsetMs",
                    _editing.Properties.GetValueOrDefault("shiftMs", "") == "0" ? "0" : "");
            WaveCheckDurationInput.Text = _editing?.Properties.GetValueOrDefault(
                "captureDurationMs", "10000") ?? "10000";
            WaveCheckDurationToleranceInput.Text = _editing?.Properties.GetValueOrDefault(
                "durationToleranceMs", "500") ?? "500";
            WaveCheckMaxGapInput.Text = _editing?.Properties.GetValueOrDefault(
                "maximumSampleGapMs", "0") ?? "0";
        }
        finally { _populatingWaveCheck = false; }
        RefreshWaveChannelTolerances();
        InitializeWaveRules();
        if (!_waveRulesHaveInvalidSavedJson)
            WaveCheckStatus.Text = WaveStandardChoices.Count == 0
                ? "当前工程没有标准波形，请先在波形工作台保存一次真实采集。"
                : WaveStartChoices.Count == 0
                    ? "请在判定步骤前先添加实际测试动作，然后选择采集起点。"
                    : "";
    }

    private void WaveStandardPicker_SelectionChanged(object sender,
        SelectionChangedEventArgs e)
    {
        if (_populatingWaveCheck) return;
        RefreshWaveChannelTolerances();
        RefreshWavePreviewChoices();
    }

    private void RefreshWaveChannelTolerances()
    {
        WaveToleranceChoices.Clear();
        if (WaveStandardPicker.SelectedItem is not WaveStandardGroup group) return;
        IReadOnlyDictionary<Guid, double> saved = new Dictionary<Guid, double>();
        var stored = _editing?.Properties.GetValueOrDefault("tolerances", "") ?? "";
        // A new selection has no previous per-channel values: supply genuine
        // editable defaults. An existing saved selection is authoritative;
        // invalid/missing stored entries stay visible for explicit repair.
        var sameSavedStandard = _editing?.Properties.GetValueOrDefault("standardId", "") ==
            StandardIdentity(group).ToString("D");
        var hasSavedValues = sameSavedStandard && !string.IsNullOrWhiteSpace(stored);
        if (hasSavedValues)
        {
            try { saved = WaveCheckScope.ReadTolerances(stored); }
            catch (ArgumentException) { /* Do not hide an invalid saved value. */ }
        }
        foreach (var channel in group.Channels)
        {
            var id = channel.Reference.Asset.Id.Value;
            var value = saved.TryGetValue(id, out var tolerance)
                ? tolerance.ToString("R", CultureInfo.InvariantCulture)
                : hasSavedValues ? ""
                    : WaveCheckScope.DefaultAbsoluteTolerance(channel.Signal.Unit)
                        .ToString("R", CultureInfo.InvariantCulture);
            WaveToleranceChoices.Add(new WaveToleranceItem(id,
                channel.Signal.SignalName, channel.Signal.Unit, value));
        }
    }

    private static bool IsWaveManagedParameter(string type, string property) =>
        (type is "WaveStart" or "WaveStop" or "WaveAnalyze" or "WaveCompare")
            && property == "captureKey" ||
        (type is "WaveStop" or "WaveAnalyze" or "WaveCompare")
            && property == "variable";

    private void InitializeWaveCaptureEditor(bool newStep)
    {
        if (_selected?.StepType is not ("WaveStop" or "WaveAnalyze" or "WaveCompare"))
            return;

        WaveCapturePanel.Visibility = Visibility.Visible;
        var stopOnly = _selected.StepType == "WaveStop";
        WaveCaptureHeading.Text = stopOnly ? "结束哪次采集" : "本次实测波形";
        ObjectParameterGrid.Visibility = stopOnly ? Visibility.Collapsed : Visibility.Visible;
        Grid.SetColumn(WaveCapturePanel, stopOnly ? 0 : 2);
        WaveGapColumn.Width = new GridLength(stopOnly ? 0 : 12);
        WaveRightColumn.Width = stopOnly
            ? new GridLength(0) : new GridLength(0.9, GridUnitType.Star);
        if (!stopOnly) ObjectAndWaveGrid.ColumnDefinitions[0].Width =
            new GridLength(1.2, GridUnitType.Star);

        var current = _editing?.Properties.GetValueOrDefault("captureKey", "") ?? "";
        WaveCaptureSources.Clear();
        foreach (var source in _captureOptions?.Sources ?? [])
            WaveCaptureSources.Add(new WaveCapturePickerOption(source.CaptureKey,
                source.Label + (source.SignalMappingName.Length > 0
                    ? " · " + source.SignalMappingName : ""),
                source.SignalMappingName, true));

        // Preserve an existing persisted reference without pretending that its
        // path was statically verified; never offer it as a new binding.
        if (!newStep && current.Length > 0 &&
            !WaveCaptureSources.Any(x => string.Equals(x.CaptureKey, current,
                StringComparison.OrdinalIgnoreCase)))
            WaveCaptureSources.Add(new WaveCapturePickerOption(current,
                "原关联（当前分支无法确认）", "", false));

        var saved = !newStep ? WaveCaptureSources.FirstOrDefault(x =>
            string.Equals(x.CaptureKey, current, StringComparison.OrdinalIgnoreCase)) : null;
        if (saved is not null)
            WaveCapturePicker.SelectedItem = saved;
        else if (_captureOptions?.InRepeatedLoop != true &&
                 WaveCaptureSources.Count == 1 &&
                 WaveCaptureSources[0].Verified &&
                 (stopOnly || IsCompatibleWaveSignal(WaveCaptureSources[0].SignalMappingName)))
            WaveCapturePicker.SelectedIndex = 0;

        WaveResultVariableInput.Text = _editing?.Properties.GetValueOrDefault(
            "variable", stopOnly ? "waveSamples" :
                _selected.StepType == "WaveCompare" ? "waveVerdict" : "waveResult") ?? "";
        UpdateWaveCaptureHint();
    }

    private bool IsCompatibleWaveSignal(string signalMappingName)
    {
        if (_selected?.TargetCategory != "wave" ||
            _selectedTarget?.WaveSettings is not { } settings)
            return true;
        var mapping = _boundMappings.FirstOrDefault(x =>
            x.Kind == TestTargetKind.Signal &&
            string.Equals(x.Name, signalMappingName, StringComparison.OrdinalIgnoreCase));
        // TEST signal mappings deliberately omit a DBC asset revision, hash
        // and unit. The preview only checks physical signal selection; the
        // frozen WAVE reference is checked against the full DBC definition
        // during execution/preflight. Never compare the cleared TEST pins.
        return mapping is not null &&
            settings.Bus == mapping.Role && settings.CanId == mapping.CanId &&
            string.Equals(settings.SignalName, mapping.SignalName,
                StringComparison.Ordinal);
    }

    private void UpdateWaveCaptureHint()
    {
        if (WaveCapturePanel.Visibility != Visibility.Visible) return;
        if (_captureOptions?.InRepeatedLoop == true)
            WaveCaptureHint.Text =
                "重复循环会再次使用同一采集标识，而当前运行端每次运行只允许该标识采集一次。请在循环外完成采集，不能静默绑定。";
        else if (WaveCapturePicker.SelectedItem is WaveCapturePickerOption chosen)
            WaveCaptureHint.Text = !chosen.Verified
                ? "原引用没有在当前执行分支得到证明；此处保留原配置，不会自动重定向。"
                : !IsCompatibleWaveSignal(chosen.SignalMappingName)
                    ? "采集信号与当前判定标准的 DBC、帧或信号身份不一致，请重新选择。"
                    : "采集来源已关联；判定使用该步骤运行时产生的真实样本。";
        else
            WaveCaptureHint.Text = WaveCaptureSources.Count == 0
                ? "当前直线执行路径中没有可用采集。先添加开始/结束波形采集步骤。"
                : "找到多次采集，请选择本步骤使用哪一次。";
    }

    private void WaveCapturePicker_SelectionChanged(object sender,
        SelectionChangedEventArgs e) => UpdateWaveCaptureHint();

    private void BuildParameters(TestActionOption action)
    {
        ParameterFields.Clear();
        // Write 是共享的存储节点，不代表 CAN、KEY、IGN 拥有相同参数。
        // 三种动作各有专用编辑区；不把 CAN 周期误显示在按键/IGN 上。
        if (StepUiCatalog.UsesDedicatedWriteEditor(action.Key, action.StepType))
            return;
        var node = _editing ?? throw new InvalidOperationException("步骤编辑器需要真实 StepId。");
        foreach (var item in node.Properties.OrderBy(x => x.Key, StringComparer.Ordinal))
        {
            if (!StepUiCatalog.IsOperatorProperty(item.Key) ||
                (item.Key == "target" && !string.IsNullOrEmpty(action.TargetCategory)) ||
                (item.Key == "value" && action.StepType == "Write") ||
                IsWaveManagedParameter(action.StepType, item.Key) ||
                ((item.Key == "profile" || item.Key == "reference") &&
                    (action.StepType == "WaveAnalyze" ||
                     action.StepType == "WaveCompare"))) continue;
            ParameterFields.Add(new TestStepInputField(item.Key, item.Value,
                label: action.StepType is "WaveAnalyze" or "WaveCompare"
                    ? item.Key switch
                    {
                        "captureKey" => "采集标识（与开始/结束采集一致）",
                        "variable" => action.StepType == "WaveCompare"
                            ? "判定结果变量（供后续步骤使用）"
                            : "分析结果变量（供后续步骤使用）",
                        _ => null
                    }
                    : null,
                stepType: action.StepType));
        }

        var descriptor = StepDescriptorCatalog.Builtins().Lookup(action.StepType);
        if (descriptor is not null)
            foreach (var parameter in descriptor.Parameters)
            {
                if (parameter.Key == "target" && !string.IsNullOrEmpty(action.TargetCategory)) continue;
                if (parameter.Key == "value" && action.StepType == "Write") continue;
                if (IsWaveManagedParameter(action.StepType, parameter.Key)) continue;
                if ((parameter.Key == "profile" || parameter.Key == "reference") &&
                    (action.StepType == "WaveAnalyze" || action.StepType == "WaveCompare")) continue;
                if (ParameterFields.Any(field => field.Key == parameter.Key)) continue;
                ParameterFields.Add(new TestStepInputField(parameter.Key,
                    node.Properties.GetValueOrDefault(parameter.Key, parameter.DefaultValue),
                    label: action.StepType is "WaveAnalyze" or "WaveCompare"
                        ? parameter.Key switch
                        {
                            "captureKey" => "采集标识（与开始/结束采集一致）",
                            "variable" => action.StepType == "WaveCompare"
                                ? "判定结果变量（供后续步骤使用）"
                                : "分析结果变量（供后续步骤使用）",
                            _ => null
                        }
                        : null,
                    stepType: action.StepType));
            }
        // The flow identity/revision/SHA is selected as ONE typed resource.
        // Three separate editable hash/ID text boxes would be a technical
        // artifact, not a usable industrial step editor.
        if (action.StepType == "CallPublicFlow") ParameterFields.Clear();
        if (action.StepType == "CanStopPeriodic")
        {
            ParameterFields.Clear();
            if (action.Key == "stop-one-can")
            {
                ParameterFields.Add(new TestStepInputField("canId",
                    node.Properties.GetValueOrDefault("canId", "0x123"),
                    "CAN ID（例如 0x123）", "CanStopPeriodic"));
                ParameterFields.Add(new TestStepInputField("frameFormat",
                    node.Properties.GetValueOrDefault("frameFormat", "Standard"),
                    "帧格式", "CanStopPeriodic"));
            }
        }

        if (action.StepType == "If")
        {
            // Two ways of providing one typed condition: a previous variable,
            // or a fresh pinned DBC signal. The user never needs an artificial
            // Read step solely to select THEN/ELSE.
            ParameterFields.Clear();
            if (action.Key == "if-signal")
            {
                ParameterFields.Add(new TestStepInputField("timeoutMs",
                    node.Properties.GetValueOrDefault("timeoutMs", "1000"),
                    "等待下一帧有效信号（ms）", "If"));
                ParameterFields.Add(new TestStepInputField("maxAgeMs",
                    node.Properties.GetValueOrDefault("maxAgeMs", "500"),
                    "最大数据年龄（ms）", "If"));
            }
            else
            {
                var variable = node.Properties.GetValueOrDefault("variable", "");
                var choices = _ifVariables.ToList();
                if (!string.IsNullOrWhiteSpace(variable) &&
                    !choices.Any(x => string.Equals(x.Value, variable,
                        StringComparison.OrdinalIgnoreCase)))
                    choices.Add(new TestStepFieldChoice(variable,
                        variable + "（没有可保证的上游来源）"));
                ParameterFields.Add(new TestStepInputField("variable", variable,
                    "条件变量（由前面步骤产生）", "If", choices));
            }
            ParameterFields.Add(new TestStepInputField("operator",
                node.Properties.GetValueOrDefault("operator", "=="),
                "比较方式", "If"));
            ParameterFields.Add(new TestStepInputField("equals",
                node.Properties.GetValueOrDefault("equals", "1"),
                "比较值（常量或 $其他变量）", "If"));
        }
        else if (action.StepType == "Switch")
        {
            var variable = node.Properties.GetValueOrDefault("variable", "");
            var choices = _ifVariables.ToList();
            if (!string.IsNullOrWhiteSpace(variable) &&
                !choices.Any(x => string.Equals(x.Value, variable,
                    StringComparison.OrdinalIgnoreCase)))
                choices.Add(new TestStepFieldChoice(variable,
                    variable + "（前面的步骤尚未赋值）"));
            ParameterFields.Clear();
            ParameterFields.Add(new TestStepInputField("variable", variable,
                "条件来源（必须是前面真实产生的变量）", "Switch", choices));
        }
        else if (action.StepType == "Case")
        {
            ParameterFields.Clear();
            ParameterFields.Add(new TestStepInputField("equals",
                node.Properties.GetValueOrDefault("equals", ""),
                "匹配值（填写 default 即默认分支，其他值大小写不敏感）",
                "Case"));
        }
    }


    private void BuildPublicFlowPicker(TestActionOption action, StepNode node,
        IReadOnlyList<PublicFlowChoice> publicFlows)
    {
        PublicFlowPanel.Visibility = action.StepType == "CallPublicFlow"
            ? Visibility.Visible : Visibility.Collapsed;
        AvailableFlowChoices.Clear();
        if (action.StepType != "CallPublicFlow") return;
        foreach (var flow in publicFlows.OrderBy(f => f.Name, StringComparer.CurrentCultureIgnoreCase))
            AvailableFlowChoices.Add(flow);
        var idText = node.Properties.GetValueOrDefault("flowAssetId", "");
        var revisionText = node.Properties.GetValueOrDefault("flowRevision", "");
        var sha = node.Properties.GetValueOrDefault("flowSha", "");
        PublicFlowChoice? pinned = null;
        if (Guid.TryParse(idText, out var guid) && int.TryParse(revisionText, out var revision))
            pinned = AvailableFlowChoices.FirstOrDefault(f => f.AssetId == guid &&
                f.Revision == revision && string.Equals(f.Sha256, sha,
                    StringComparison.OrdinalIgnoreCase));
        PublicFlowPicker.SelectedItem = pinned;
        PublicFlowReferenceStatus.Text = pinned is not null || idText.Length == 0
            ? "选择公共流程；若流程内容更新，请重新选择。"
            : "当前公共流程内容已改变，请重新选择。";
    }

    private void BuildTargets(TestActionOption action)
    {
        _allTargets.Clear();
        AvailableTargets.Clear();
        _selectedTarget = null;
        _canTargetCandidate = null;
        _targetRevisionWarning = "";
        TargetSearch.Text = "";
        CanSendPanel.Visibility = IsCanSend ? Visibility.Visible : Visibility.Collapsed;
        // Wave comparison is a single resource choice, not a half-empty
        // two-column form next to unrelated raw operation fields.
        var split = IsDbcSignal;
        var isWave = action.TargetCategory == "wave";
        WaveProfileActions.Visibility = isWave ? Visibility.Visible : Visibility.Collapsed;
        TargetTitle.Text = isWave ? "工程判定标准" : "操作对象";
        TargetSearch.Visibility = isWave ? Visibility.Collapsed : Visibility.Visible;
        ObjectParameterLeft.Width = new GridLength(split ? 0.48 : 1, GridUnitType.Star);
        ObjectParameterGap.Width = new GridLength(split ? 18 : 0);
        ObjectParameterRight.Width = new GridLength(split ? 0.52 : 0, GridUnitType.Star);
        Grid.SetColumn(ParameterList, split ? 2 : 0);
        Grid.SetRow(ParameterList, split ? 0 : 1);
        TargetPanel.Visibility = !IsCanSend && !string.IsNullOrEmpty(action.TargetCategory)
            ? Visibility.Visible : Visibility.Collapsed;
        DbcSignalPickerPanel.Visibility = IsDbcSignal ? Visibility.Visible : Visibility.Collapsed;
        LegacyTargetPanel.Visibility = IsDbcSignal ? Visibility.Collapsed : Visibility.Visible;
        DbcCanPanel.Visibility = KeyPanel.Visibility =
            IgnitionPanel.Visibility = Visibility.Collapsed;
        if (IsCanSend) ConfigureCanSending();
        if (TargetPanel.Visibility == Visibility.Collapsed && !IsCanSend) return;

        bool Eligible(TestTargetMapping mapping) => action.TargetCategory switch
        {
            "can" => mapping.Kind is TestTargetKind.CanMessage or TestTargetKind.RawCan,
            // Normal authoring uses the direct 20-Key action; retain legacy
            // Button target only while editing that exact existing reference.
            "button" => mapping.Kind == TestTargetKind.RawKey ||
                mapping.Kind == TestTargetKind.Button && _editing is { } oldStep &&
                string.Equals(oldStep.Properties.GetValueOrDefault("target", ""), mapping.Name,
                    StringComparison.OrdinalIgnoreCase),
            "ign" => mapping.Kind == TestTargetKind.Ignition,
            "signal" => mapping.Kind == TestTargetKind.Signal,
            "wave" => mapping.Kind == TestTargetKind.WaveProfile,
            _ => false
        };
        foreach (var item in _catalog.Where(x =>
            Eligible(x.Mapping) &&
            (!isWave || x.WaveSettings?.IsComparisonReviewCurrent == true)))
            _allTargets.Add(item);
        if (action.TargetCategory == "ign")
            _allTargets.Add(new MappingChoice("台架 / IGN",
                new TestTargetMapping("IGN", TestTargetKind.Ignition,
                    default, 0, "")));
        if (action.TargetCategory == "can")
            _allTargets.Add(new MappingChoice("CAN 字节直编 · DBC 辅助可选",
                new TestTargetMapping("原始 ECU CAN", TestTargetKind.RawCan, default, 0, "",
                    BusRole.DutCan, 0)));
        else if (action.TargetCategory == "button")
            _allTargets.Add(new MappingChoice("20 Key 按键组合",
                new TestTargetMapping("原始 KEY_SIM 20 Key", TestTargetKind.RawKey,
                    default, 0, "", BusRole.KeypadCan)));

        foreach (var mapping in _boundMappings.Where(Eligible))
            if (!isWave && !_allTargets.Any(x => x.Mapping == mapping) &&
                DbcCurrentSelection.Find(_allTargets, mapping) is null)
                _allTargets.Add(new MappingChoice(mapping.Kind switch
                {
                    TestTargetKind.RawKey => "20 Key 按键组合",
                    TestTargetKind.Ignition => "IGN 电源",
                    TestTargetKind.RawCan => "原始 CAN 报文 · 0x" + mapping.CanId.ToString("X"),
                    TestTargetKind.Signal => "当前信号 · " + mapping.SignalName,
                    TestTargetKind.CanMessage => "当前报文 · 0x" + mapping.CanId.ToString("X"),
                    TestTargetKind.Button => "当前按键动作 · " + mapping.Name,
                    _ => mapping.Name
                }, mapping));
        var oldTargetName = _editing?.Properties.GetValueOrDefault(
            action.TargetCategory == "wave" ? "profile" : "target", "");
        // Restore the current project's DBC definition for a saved signal.
        // A TEST mapping is not a second, independently versioned DBC file.
        var persisted = _boundMappings.FirstOrDefault(x =>
            string.Equals(x.Name, oldTargetName, StringComparison.OrdinalIgnoreCase));
        var originallyBound = persisted is not null
            ? DbcCurrentSelection.Find(_allTargets, persisted)?.Mapping ?? persisted
            : null;
        // WAVE acquired references have independent semantics. DBC signal
        // editors always read the current project definition.
        var oldPinnedWaveUnavailable = isWave && originallyBound is not null &&
            !_allTargets.Any(x => x.Mapping == originallyBound);
        ApplyTargetFilter("", originallyBound,
            oldPinnedWaveUnavailable ? null : oldTargetName);
        if (originallyBound is not null &&
            !_catalog.Any(x => x.Mapping == originallyBound) &&
            originallyBound.Kind is not (TestTargetKind.RawCan or TestTargetKind.RawKey or
                TestTargetKind.Ignition or TestTargetKind.Signal or TestTargetKind.CanMessage))
            _targetRevisionWarning = "请核对当前工程中的报文、信号或波形资源。";
        if (!IsCanSend && !isWave)
        {
            TargetHint.Text = _targetRevisionWarning.Trim();
            TargetHint.Visibility = TargetHint.Text.Length == 0 ? Visibility.Collapsed : Visibility.Visible;
        }
        else if (isWave && oldPinnedWaveUnavailable)
        {
            TargetHint.Text = "原绑定标准的工程版本已改变；请明确重新选择已确认的判定标准。";
            TargetHint.Visibility = Visibility.Visible;
        }
        // No pointless resource picker for the single built-in IGN or direct
        // 20-Key action. Hardware/DBC-backed choices retain their picker.
        if (_allTargets.Count > 0 &&
            _allTargets.All(x => x.Mapping.Kind == TestTargetKind.RawKey) ||
            _allTargets.Count > 0 &&
            _allTargets.All(x => x.Mapping.Kind == TestTargetKind.Ignition))
            TargetPanel.Visibility = Visibility.Collapsed;
    }

    private void TargetSearch_Changed(object sender, TextChangedEventArgs e)
    {
        // DBC pickers search their own popup results and never mutate the draft
        // just because a query changed. This legacy path remains for KEY/IGN/wave.
        if (!_ready || _filteringTargets || _selected is null ||
            IsCanSend || IsDbcSignal) return;
        ApplyTargetFilter(TargetSearch.Text.Trim(), _selectedTarget?.Mapping);
    }

    private void DbcReference_ChoiceCommitted(object? sender, DbcReferenceChosenEventArgs e)
    {
        if (!_ready || _filteringTargets || (!IsCanSend && !IsDbcSignal)) return;
        var match = AvailableTargets.FirstOrDefault(x => x.Mapping == e.Choice.Mapping);
        if (match is null)
        {
            ErrorText.Text = "所选 DBC 已不在当前工程资源列表；请刷新工程后重新选择。";
            RefreshDbcPickers();
            return;
        }
        if (IsCanSend && match.Mapping.Kind == TestTargetKind.RawCan)
        {
            ClearCanDbcAssistance();
            return;
        }
        if (_selectedTarget?.Mapping == match.Mapping) return;
        _filteringTargets = true;
        try { SelectActiveTarget(match); }
        finally { _filteringTargets = false; }
        UpdateTarget();
        MarkDraftChanged();
    }

    private void RefreshDbcPickers()
    {
        if (IsCanSend)
            CanDbcPicker.SetChoices(_allTargets.Where(x => x.Mapping.Kind == TestTargetKind.CanMessage),
                _selectedTarget?.Mapping.Kind == TestTargetKind.CanMessage ? _selectedTarget : null);
        else if (IsDbcSignal)
            SignalDbcPicker.SetChoices(_allTargets, _selectedTarget);
    }

    private void ApplyTargetFilter(string query, TestTargetMapping? preferredMapping,
        string? preferredName = null)
    {
        var matches = _allTargets.Where(x =>
            x.Label.Contains(query, StringComparison.OrdinalIgnoreCase) ||
            x.Mapping.Name.Contains(query, StringComparison.OrdinalIgnoreCase)).ToList();
        // Keep the currently edited CAN message as a pinned choice while
        // filtering. Typing a search must not destroy unsaved signal values.
        if (IsCanSend && _selectedTarget is { } pinned &&
            !matches.Any(x => x.Mapping == pinned.Mapping))
            matches.Insert(0, pinned);
        _filteringTargets = true;
        try
        {
            AvailableTargets.Clear();
            foreach (var item in matches) AvailableTargets.Add(item);
        }
        finally { _filteringTargets = false; }
        var preferred = preferredMapping is null ? null :
            AvailableTargets.FirstOrDefault(x => x.Mapping == preferredMapping);
        preferred ??= AvailableTargets.FirstOrDefault(x => x.Mapping.Name == preferredName);
        if (preferred is null && IsCanSend && string.IsNullOrWhiteSpace(preferredName))
            preferred = AvailableTargets.FirstOrDefault(x =>
                x.Mapping.Kind == TestTargetKind.RawCan);
        // New KEY actions bind directly to the station's 20-switch interface.
        if (preferred is null && _selected?.TargetCategory == "button" &&
            string.IsNullOrWhiteSpace(preferredName) && query.Length == 0)
            preferred = AvailableTargets.FirstOrDefault(x =>
                x.Mapping.Kind == TestTargetKind.RawKey);
        // Avoid silently binding the first DBC signal/message when a new
        // STEP has not explicitly chosen its operation object.
        // A unique IGN / raw-only option may be preselected for convenience.
        _filteringTargets = true;
        try
        {
            SelectActiveTarget(preferred ??
                (AvailableTargets.Count == 1 ? AvailableTargets[0] : null));
        }
        finally { _filteringTargets = false; }
        UpdateTarget();
        RefreshDbcPickers();
        if (!IsCanSend)
        {
            TargetHint.Text = _selected?.TargetCategory == "wave"
                ? AvailableTargets.Count == 0
                    ? "当前没有可选的已确认标准；请在波形工作台采集并确认判据，再刷新此处。"
                    : _targetRevisionWarning.Trim()
                : AvailableTargets.Count == 0
                    ? "没有可用对象：请检查搜索内容或导入 DBC。"
                    : _targetRevisionWarning.Trim();
            TargetHint.Visibility = TargetHint.Text.Length == 0
                ? Visibility.Collapsed : Visibility.Visible;
        }
        if (_selected?.TargetCategory == "wave")
            UpdateWaveProfileState();
    }

    private void UpdateWaveProfileState()
    {
        var available = _allTargets.Count;
        var other = _catalog.Count(x =>
            x.Mapping.Kind == TestTargetKind.WaveProfile &&
            x.WaveSettings?.IsComparisonReviewCurrent != true);
        WaveProfileStatus.Text = _waveCatalogError is not null
            ? "工程波形资源读取失败：" + _waveCatalogError
            : available == 0
            ? other > 0
                ? "当前有 " + other + " 项波形配置尚未确认判据；请先在波形工作台完成标准与判据。"
                : "当前工程尚无可用的标准波形判定配置。先采集标准并确认判据。"
            : "当前工程有 " + available +
              " 项已确认的判定标准；选定后可预览标准波形与允许偏差。";
        TargetPicker.Visibility = available > 0
            ? Visibility.Visible : Visibility.Collapsed;
        ConfirmButton.IsEnabled = available > 0;
    }

    private void OpenWaveWorkbench_Click(object sender, RoutedEventArgs e)
    {
        try
        {
            if (OpenWaveWorkbenchRequested is null)
                throw new InvalidOperationException("当前工作区无法打开标准波形采集。");
            // Do not apply/cancel a TEST draft as a side-effect of opening
            // the independent waveform acquisition tool.
            OpenWaveWorkbenchRequested();
        }
        catch (Exception error) when (error is not OutOfMemoryException)
        {
            ErrorText.Text = "打开标准波形工作台失败：" + error.Message;
        }
    }

    private async void ReloadWaveProfiles_Click(object sender, RoutedEventArgs e)
    {
        if (_reloadingWaveProfiles ||
            _selected is not { TargetCategory: "wave" } action) return;
        if (ReloadWaveProfilesAsync is null)
        {
            ErrorText.Text = "工程资源刷新入口不可用。";
            return;
        }
        _reloadingWaveProfiles = true;
        ReloadWaveProfilesButton.IsEnabled = false;
        var selectedName = _selectedTarget?.Mapping.Name;
        try
        {
            var fresh = await ReloadWaveProfilesAsync();
            if (_selected?.TargetCategory != "wave") return;
            _catalog = fresh;
            _waveCatalogError = null;
            BuildTargets(action);
            if (!string.IsNullOrWhiteSpace(selectedName))
            {
                var matching = AvailableTargets.FirstOrDefault(x =>
                    string.Equals(x.Mapping.Name, selectedName,
                        StringComparison.OrdinalIgnoreCase));
                if (matching is not null) TargetPicker.SelectedItem = matching;
            }
            ErrorText.Text = "";
        }
        catch (Exception error) when (error is not OutOfMemoryException)
        {
            // Do not clear current choice if a file read failed.
            ErrorText.Text = "波形判定标准刷新失败：" + error.Message;
        }
        finally
        {
            _reloadingWaveProfiles = false;
            ReloadWaveProfilesButton.IsEnabled = true;
        }
    }

    private void TargetPicker_Changed(object sender, SelectionChangedEventArgs e)
    {
        if (!_ready || _filteringTargets) return;
        UpdateTarget();
        RefreshDbcPickers();
    }

    private void UpdateTarget()
    {
        var selected = ActiveTargetChoice;
        if (IsCanSend && selected is not null && _selectedTarget is { } prior &&
            selected.Mapping == prior.Mapping &&
            (selected.Message is null) == (prior.Message is null))
            return;
        var previousTarget = _selectedTarget;
        var enteredBytes = IsCanSend ? RawCanDataInput.Text : "";
        var enteredId = IsCanSend ? FrameIdInput.Text : "";
        var enteredExtended = IsCanSend && GetCanFrameExtended();
        _selectedTarget = selected;
        RefreshTargetDetail(selected);
        if (IsCanSend) CanSignalSearch.Clear();
        DbcCanPanel.Visibility = KeyPanel.Visibility =
            IgnitionPanel.Visibility = Visibility.Collapsed;
        SignalValues.Clear();
        if (IsCanSend)
        {
            _canSignalError = "";
            CanRebindButton.Visibility = Visibility.Collapsed;
            CanTargetHint.Text = "发送只使用 CAN ID、帧格式和 DATA；DBC 仅辅助编辑字节，不参与运行时绑定。";
            CanPreviewIssue.Text = "";
            CanFramePreview.Text = "填写 CAN ID 和 DATA";
            _loadingCanData = true;
            try
            {
                FrameIdInput.IsReadOnly = false;
                FrameIdInput.Text = "";
                RawCanDataInput.Text = "";
                CanFrameFormatLabel.Text = "等待 CAN ID";
                CanDlcInput.Text = "8";
            }
            finally { _loadingCanData = false; }
        }
        if (selected is null) return;
        var mapping = selected.Mapping;
        if (IsCanSend && mapping.Kind is (TestTargetKind.CanMessage or TestTargetKind.RawCan))
        {
            var definition = selected.Message;
            var isDbc = mapping.Kind == TestTargetKind.CanMessage;
            if (isDbc) { _explicitRawCan = false; _rawFormatId = null; }
            var savedTarget = _editing?.Properties.GetValueOrDefault("target", "") ?? "";
            var sameSaved = string.Equals(mapping.Name, savedTarget, StringComparison.OrdinalIgnoreCase);
            var stored = sameSaved
                ? _editing?.Properties.GetValueOrDefault("value", "") ?? "" : "";
            var bytesText = "";
            var warning = "";

            if (previousTarget is not null &&
                mapping.Kind == TestTargetKind.RawCan)
            {
                // Explicitly removing the DBC must not throw away the actual bytes.
                bytesText = enteredBytes;
            }
            else if (previousTarget is { } compatible &&
                definition is not null)
            {
                // A raw CAN ID entered by the engineer may resolve to a DBC
                // definition on focus loss. Keep exactly those existing bytes
                // if their ID, frame format and DLC match; do not reset to 00.
                var previousIdText = enteredId.Trim();
                if (previousIdText.StartsWith("0x", StringComparison.OrdinalIgnoreCase))
                    previousIdText = previousIdText[2..];
                var sameFrame = compatible.Mapping.Kind == TestTargetKind.RawCan
                    ? uint.TryParse(previousIdText, NumberStyles.HexNumber,
                        CultureInfo.InvariantCulture, out var rawId) &&
                        rawId == mapping.CanId
                    : compatible.Mapping.CanId == mapping.CanId &&
                        compatible.Mapping.Extended == mapping.Extended;
                if (sameFrame)
                {
                    try
                    {
                        var preserved = ParseHex(enteredBytes, 8);
                        if (preserved.Length == definition.Dlc)
                            bytesText = FormatCanBytes(preserved);
                    }
                    catch (ArgumentException) { /* Incomplete bytes still need explicit review. */ }
                }
            }
            if (bytesText.Length == 0 && stored.Length > 0)
            {
                try
                {
                    byte[] loaded;
                    if (stored.StartsWith("HEX:", StringComparison.OrdinalIgnoreCase))
                        loaded = ParseHex(stored[4..], 8);
                    else if (stored.Contains('=') && definition is not null)
                        loaded = DbcCanMessageEncoder.Encode(definition, stored);
                    else if (stored.All(ch => char.IsAsciiHexDigit(ch) ||
                                                 char.IsWhiteSpace(ch) || ch == '-'))
                        loaded = ParseHex(stored.Replace("-", ""), 8);
                    else throw new ArgumentException("不是有效的 HEX 或 DBC 信号赋值。");
                    if (loaded.Length == 0 ||
                        definition is not null && loaded.Length != definition.Dlc)
                        throw new ArgumentException("字节长度与当前报文定义不一致。");
                    bytesText = FormatCanBytes(loaded);
                }
                catch (Exception error) when (error is ArgumentException or
                    FormatException or OverflowException or
                    AutoTest.Projects.Project.ProjectDataException)
                {
                    // Never replace an unparseable previously saved ECU
                    // command with 00 bytes. That would quietly change the
                    // physical CAN action on the next editor save.
                    bytesText = stored.StartsWith("HEX:", StringComparison.OrdinalIgnoreCase)
                        ? stored[4..] : stored;
                    warning = "原 DATA 格式无效，已保留原文；请确认后再保存。";
                }
            }
            // A CAN frame is immediately editable: new frames default to
            // 8 zero bytes; a DBC frame defaults to exactly its declared DLC.
            // Never require the operator to populate every byte manually.
            if (bytesText.Length == 0 && stored.Length == 0)
                bytesText = FormatCanBytes(new byte[definition?.Dlc ?? 8]);
            _loadingCanData = true;
            try
            {
                FrameIdInput.Text = mapping.Kind == TestTargetKind.RawCan && !sameSaved
                    ? previousTarget is not null ? enteredId : ""
                    : "0x" + mapping.CanId.ToString("X");
                FrameIdInput.IsReadOnly = isDbc && definition is not null;
                RawCanDataInput.Text = bytesText;
                CanDlcInput.Text = (definition?.Dlc ?? 8)
                    .ToString(CultureInfo.InvariantCulture);
                UpdateCanFrameFormatLabel();
            }
            finally { _loadingCanData = false; }
            if (isDbc)
            {
                if (definition is null)
                {
                    CanTargetHint.Text = "原 DBC 辅助版本已更新，不能编辑旧信号值；CAN ID 和 DATA 仍可正常保存为原始发送，不依赖 DBC。需要信号辅助时可重新选择当前 DBC。";
                    var candidates = CurrentCanRebindCandidates();
                    CanRebindButton.Visibility = candidates.Length == 1 ?
                        Visibility.Visible : Visibility.Collapsed;
                }
                else
                {
                    DbcCanPanel.Visibility = Visibility.Visible;
                    DbcMessageInfo.Text = (selected.DisplayNames?.MessageLabel(definition) ??
                        definition.Name) + " · 0x" + definition.ArbitrationId.ToString("X") +
                        " · DLC " + definition.Dlc;
                    var safeToEdit = !HasOverlappingCanSignals(definition) &&
                        !definition.Signals.Any(sig => !string.IsNullOrEmpty(sig.Multiplexer));
                    CanTargetHint.Text = safeToEdit
                        ? "已关联 " + (selected.DisplayNames?.MessageLabel(definition) ??
                            definition.Name) + " · 修改信号直接更新 DATA"
                        : "DBC 含复用或重叠信号，仅解析查看；DATA 仍可直接编辑。";
                    foreach (var signal in definition.Signals)
                    {
                        var alias = selected.DisplayNames?.SignalAlias(definition.Id, signal.Name);
                        var labels = selected.MessageValueLabels is not null &&
                            selected.MessageValueLabels.TryGetValue(signal.Name, out var valueLabels)
                            ? valueLabels : null;
                        var field = new TestSignalInputField(signal, "",
                            string.IsNullOrWhiteSpace(alias) ? signal.Name : alias,
                            selected.DisplayNames?.SignalDescription(definition.Id, signal.Name),
                            labels, selected.DisplayNames?.SignalSummary(definition.Id, signal.Name),
                            safeToEdit);
                        field.PropertyChanged += (_, e) =>
                        {
                            if (e.PropertyName == nameof(TestSignalInputField.Value) &&
                                !_loadingCanData) PatchCanSignal(field);
                        };
                        SignalValues.Add(field);
                    }
                    SynchronizeCanSignals();
                }
            }
            else CanTargetHint.Text = "DATA 可直接编辑；需要 DBC 辅助时，选择对应报文。";
            UpdateCanFramePreview();
            if (warning.Length > 0) CanPreviewIssue.Text = warning;
            return;
        }
        // Non-CAN editors use their existing inputs and semantics.
        else if (mapping.Kind is TestTargetKind.Button or TestTargetKind.RawKey)
        {
            KeyPanel.Visibility = Visibility.Visible;
            RawKeyMaskPanel.Visibility = mapping.Kind == TestTargetKind.RawKey
                ? Visibility.Visible : Visibility.Collapsed;
            var old = _editing?.Properties.GetValueOrDefault("value", "") ?? "";
            var parts = old.Split(':', StringSplitOptions.TrimEntries);
            var operation = parts[0] is "Hold" or "Release" or "Wait"
                ? parts[0] : "Hold";
            SelectKeyOperation(operation);
            var selectedMask = mapping.Kind == TestTargetKind.RawKey && parts.Length > 1 &&
                parts[1].StartsWith("0x", StringComparison.OrdinalIgnoreCase) &&
                uint.TryParse(parts[1][2..], NumberStyles.HexNumber,
                    CultureInfo.InvariantCulture, out var mask) ? mask : 0;
            SetRawKeyMask(selectedMask);
            KeyDurationInput.Text = operation == "Wait" &&
                mapping.Kind == TestTargetKind.RawKey && parts.Length == 2 ? parts[1] :
                operation == "Hold" && mapping.Kind == TestTargetKind.RawKey &&
                parts.Length == 3 ? parts[2] : "1000";
            UpdateKeyTimingVisibility();
        }
        else if (mapping.Kind == TestTargetKind.Signal &&
            _selected?.StepType == "AssertSignal" && _selectedTarget?.ValueLabels is { Count: > 0 } labels)
        {
            var index = Array.FindIndex(ParameterFields.ToArray(), x => x.Key == "expected");
            if (index >= 0)
            {
                var current = ParameterFields[index].Value.Trim();
                if (!double.TryParse(current, NumberStyles.Float, CultureInfo.InvariantCulture, out _) &&
                    !current.StartsWith("$", StringComparison.Ordinal))
                {
                    var matching = labels.Where(x =>
                        string.Equals(x.Value.Trim(), current, StringComparison.OrdinalIgnoreCase)).ToArray();
                    if (matching.Length == 1)
                        current = matching[0].Key.ToString(CultureInfo.InvariantCulture);
                }
                var choices = labels.OrderBy(x => x.Key).Select(x =>
                    new TestStepFieldChoice(x.Key.ToString(CultureInfo.InvariantCulture),
                        x.Value + "（" + x.Key + "）")).ToArray();
                ParameterFields[index] = new TestStepInputField("expected", current, "期望信号状态",
                    "AssertSignal", choices);
            }
        }
        else if (mapping.Kind == TestTargetKind.Ignition)
        {
            IgnitionPanel.Visibility = Visibility.Visible;
            var old = _editing?.Properties.GetValueOrDefault("value", "ON") ?? "ON";
            IgnitionState.SelectedIndex = old.Equals("OFF", StringComparison.OrdinalIgnoreCase) ? 1 : 0;
        }
    }

    private int _targetPreviewVersion;

    private void RefreshTargetDetail(MappingChoice? choice)
    {
        var request = ++_targetPreviewVersion;
        TargetDetailCard.Visibility = Visibility.Collapsed;
        WaveReferenceView.Visibility = Visibility.Collapsed;
        WaveReferenceCanvas.Children.Clear();
        WaveReferenceStatus.Text = "";
        if (choice is null) return;
        if (choice.Mapping.Kind == TestTargetKind.Signal)
        {
            TargetDetailCard.Visibility = Visibility.Visible;
            var signal = choice.Message?.Signals.FirstOrDefault(s => s.Name == choice.Mapping.SignalName);
            TargetDetail.Text = "CAN ID  0x" + choice.Mapping.CanId.ToString("X") +
                (choice.Mapping.Extended ? " · 扩展帧" : " · 标准帧") +
                "\n信号  " + choice.Mapping.SignalName +
                "\n信号定义  " + (signal is null ? "待检查" : "已找到") +
                (signal is null ? "\n原始信号定义未找到，请重新选择有效资源。" :
                    "\n物理范围  " + signal.Minimum.ToString("G", CultureInfo.InvariantCulture) +
                    " ～ " + signal.Maximum.ToString("G", CultureInfo.InvariantCulture) + " " + signal.Unit +
                    "\n位长  " + signal.BitLength + (signal.Intel ? " · Intel" : " · Motorola"));
            return;
        }
        if (choice.Mapping.Kind != TestTargetKind.WaveProfile) return;
        TargetDetailCard.Visibility = Visibility.Visible;
        if (choice.WaveSettings is not { } settings || choice.WaveProjectRoot is null)
        {
            TargetDetail.Text = "未能读取波形判定配置，请检查工程资源。";
            return;
        }
        var cfg = settings.Comparison;
        TargetDetail.Text = "信号  " + settings.SignalName + " " + settings.Unit +
            " · 0x" + settings.CanId.ToString("X") +
            "\n参考  " + (string.IsNullOrWhiteSpace(settings.ReferenceName) ? "未指定" : settings.ReferenceName) +
            "\n绝对容差  " + cfg.AbsoluteTolerance.ToString("G") + " " + settings.Unit +
            "   相对容差  " + cfg.RelativeTolerance.ToString("P1") +
            "\n覆盖率 ≥ " + cfg.MinimumCoverage.ToString("P1") +
            "   通过比例 ≥ " + cfg.MinimumPassRatio.ToString("P1") +
            "\n最大时间偏移  " + (cfg.MaximumShiftSeconds * 1000).ToString("G") + " ms" +
            "\n最大连续越界  " + (cfg.MaximumOutOfToleranceSeconds * 1000).ToString("G") + " ms" +
            "\n比较类型  " + (cfg.InterpolationMode == WaveInterpolationMode.StepHold
                ? "离散状态（阶梯保持）" : "连续数值（线性插值）") +
            "\n判定设置  " + (settings.IsComparisonReviewCurrent
                ? "已确认" : "待确认") +
            "\n参数可在波形判定配置中修改。";
        if (string.IsNullOrWhiteSpace(settings.ReferenceName) || !settings.DbcAssetId.HasValue)
        {
            WaveReferenceStatus.Text = "尚无已配置参考波形。";
            return;
        }
        WaveReferenceStatus.Text = "正在读取真实参考波形…";
        _ = LoadWavePreviewAsync(choice, request);
    }

    private async Task LoadWavePreviewAsync(MappingChoice choice, int request)
    {
        try
        {
            var settings = choice.WaveSettings!;
            var points = await Task.Run(() =>
            {
                var catalog = new WaveReferenceCatalog(System.IO.Path.Combine(choice.WaveProjectRoot!,
                    "WAVE", "标准波形", "references"));
                var matches = catalog.List().Where(x =>
                    x.Name == settings.ReferenceName &&
                    x.Signal.DbcAsset.Id.Value == settings.DbcAssetId &&
                    x.Signal.DbcAsset.Revision.Value == settings.DbcAssetRevision &&
                    string.Equals(x.Signal.DbcAsset.Fingerprint.Sha256, settings.DbcAssetFingerprint,
                        StringComparison.OrdinalIgnoreCase) && x.Signal.Role == settings.Bus &&
                    x.Signal.FrameId == settings.CanId && x.Signal.SignalName == settings.SignalName &&
                    x.Signal.Unit == settings.Unit).ToArray();
                if (matches.Length != 1)
                    throw new InvalidDataException("无法找到与当前信号唯一匹配的标准波形，请重新选择。");
                var reference = catalog.Load(matches[0].Reference);
                var data = WaveChartAnalysis.FromSeries(reference.Series);
                if (data.Length < 2 || data[^1].Seconds <= data[0].Seconds)
                    throw new InvalidDataException("参考波形没有足够的有效时间序列。");
                return WaveChartAnalysis.InWindow(data, data[0].Seconds, data[^1].Seconds, 400);
            });
            if (request != _targetPreviewVersion || !ReferenceEquals(choice, _selectedTarget)) return;
            var t0 = points[0].Seconds;
            var t1 = points[^1].Seconds;
            var ymin = points.Min(p => p.Value);
            var ymax = points.Max(p => p.Value);
            var span = ymax - ymin;
            if (span <= 0) span = Math.Max(1, Math.Abs(ymin) * 0.02);
            double X(double t) => 43 + 305 * (t - t0) / (t1 - t0);
            double Y(double v) => 147 - 124 * (v - ymin) / span;
            void Label(string label, double x, double y)
            {
                var text = new TextBlock { Text = label, FontSize = 10, Foreground = Brushes.SlateGray };
                Canvas.SetLeft(text, x); Canvas.SetTop(text, y);
                WaveReferenceCanvas.Children.Add(text);
            }
            void Line(double x1, double y1, double x2, double y2)
            {
                WaveReferenceCanvas.Children.Add(new Line { X1 = x1, Y1 = y1, X2 = x2,
                    Y2 = y2, Stroke = Brushes.LightSlateGray, StrokeThickness = 0.5 });
            }
            for (var i = 0; i <= 4; i++)
                Line(43, 23 + i * 31, 348, 23 + i * 31);
            Line(43, 23, 43, 147);
            Label(settings.Unit, 4, 4);
            Label(ymax.ToString("G4"), 3, 23);
            Label(ymin.ToString("G4"), 3, 137);
            Label((t0 * 1000).ToString("G4"), 43, 153);
            Label((t1 * 1000).ToString("G4") + " ms", 278, 153);
            var curve = new Polyline { Stroke = new SolidColorBrush(Color.FromRgb(52, 120, 214)),
                StrokeThickness = 1.6 };
            foreach (var point in points) curve.Points.Add(new Point(X(point.Seconds), Y(point.Value)));
            WaveReferenceCanvas.Children.Add(curve);
            WaveReferenceView.Visibility = Visibility.Visible;
            WaveReferenceStatus.Text = "已校验参考资源 · 真实样本预览（显示降采样，不用于判定）";
        }
        catch (Exception error) when (error is not OutOfMemoryException)
        {
            if (request == _targetPreviewVersion && ReferenceEquals(choice, _selectedTarget))
                WaveReferenceStatus.Text = "参考波形无法预览：" + error.Message;
        }
    }

    private void ConfigureCanSending()
    {
        var periodText = _editing?.Properties.GetValueOrDefault("periodMs", "0") ?? "0";
        var durationText = _editing?.Properties.GetValueOrDefault("durationMs", "0") ?? "0";
        var hasPeriod = int.TryParse(periodText, NumberStyles.None,
            CultureInfo.InvariantCulture, out var period) && period > 0;
        var hasDuration = int.TryParse(durationText, NumberStyles.None,
            CultureInfo.InvariantCulture, out var duration) && duration > 0;
        CanOnceMode.IsChecked = !hasPeriod;
        CanPeriodicMode.IsChecked = hasPeriod;
        CanPeriodInput.Text = hasPeriod ? period.ToString(CultureInfo.InvariantCulture) : "100";
        // 0 = MCU continues across TEST case boundaries until explicit STOP or USB disconnect.
        // Never silently change a new vehicle-environment sender to 5 seconds.
        CanTimedStop.IsChecked = hasDuration;
        CanUntilStopped.IsChecked = !hasDuration;
        CanDurationInput.Text = hasDuration ? duration.ToString(CultureInfo.InvariantCulture) : "5000";
        UpdateCanSendingMode();
    }

    private void CanSendMode_Changed(object sender, RoutedEventArgs e)
    {
        if (!_ready || CanPeriodicPanel is null || CanPeriodField is null || CanTimedDurationPanel is null) return;
        UpdateCanSendingMode();
    }

    private void CanStopMode_Changed(object sender, RoutedEventArgs e)
    {
        if (!_ready || CanTimedDurationPanel is null || CanPeriodField is null || CanPeriodicPanel is null) return;
        UpdateCanSendingMode();
    }

    private void UpdateCanSendingMode()
    {
        CanPeriodicPanel.Visibility = CanPeriodField.Visibility = CanPeriodicMode.IsChecked == true
            ? Visibility.Visible : Visibility.Collapsed;
        CanTimedDurationPanel.Visibility = CanPeriodicMode.IsChecked == true &&
            CanTimedStop.IsChecked == true ? Visibility.Visible : Visibility.Collapsed;
        if (CanPeriodicMeaning is not null)
            CanPeriodicMeaning.Text = CanTimedStop.IsChecked == true
                ? "主控板按设定周期自主发送，持续时间结束时按要求停止该 ID；其他周期报文继续发送。"
                : "主控板自主周期发送；正常用例结束、切换用例及项目结束都不停止，直到明确执行停止、红色 STOP 或 USB 断开。";
    }

    private MappingChoice[] CurrentCanRebindCandidates()
    {
        var original = _selectedTarget?.Mapping;
        if (original is null || original.Kind != TestTargetKind.CanMessage) return [];
        return _catalog.Where(x =>
            x.Mapping.Kind == TestTargetKind.CanMessage &&
            x.Mapping.Asset == original.Asset &&
            x.Mapping.CanId == original.CanId &&
            x.Mapping.Extended == original.Extended &&
            x.Message is not null).ToArray();
    }

    private void CanRebind_Click(object sender, RoutedEventArgs e)
    {
        if (!IsCanSend) return;
        var candidates = CurrentCanRebindCandidates();
        if (candidates.Length != 1)
        {
            ErrorText.Text = "当前 DBC 中没有唯一匹配的报文，请打开资源选择器核对报文。";
            CanDbcPicker.OpenWithSearch();
            return;
        }
        // A deliberate action is still required to update a pinned revision.
        ApplyTargetFilter("", candidates[0].Mapping);
        ErrorText.Text = "";
        MarkDraftChanged();
    }

    private void ClearCanDbc_Click(object sender, RoutedEventArgs e) => ClearCanDbcAssistance();

    private void ClearCanDbcAssistance()
    {
        if (!IsCanSend || _selectedTarget is null) return;
        var idText = FrameIdInput.Text;
        var data = RawCanDataInput.Text;
        var extended = GetCanFrameExtended();
        var hex = idText.Trim();
        if (hex.StartsWith("0x", StringComparison.OrdinalIgnoreCase)) hex = hex[2..];
        _rawFormatId = uint.TryParse(hex, NumberStyles.HexNumber,
            CultureInfo.InvariantCulture, out var id) ? id : null;
        _rawFormatExtended = extended;
        _explicitRawCan = true;
        var raw = _allTargets.FirstOrDefault(x =>
            x.Mapping.Kind == TestTargetKind.RawCan && x.Mapping.Name == "原始 ECU CAN");
        if (raw is null) return;
        _filteringTargets = true;
        try { SelectActiveTarget(raw); }
        finally { _filteringTargets = false; }
        UpdateTarget();
        // Keep even incomplete draft bytes; applying still validates them.
        _loadingCanData = true;
        try
        {
            FrameIdInput.IsReadOnly = false;
            FrameIdInput.Text = idText;
            RawCanDataInput.Text = data;
            DbcCanPanel.Visibility = Visibility.Collapsed;
            CanRebindButton.Visibility = Visibility.Collapsed;
            _canSignalError = "";
            UpdateCanFrameFormatLabel();
        }
        finally { _loadingCanData = false; }
        CanTargetHint.Text = "已清除 DBC 辅助；CAN ID、DATA、帧格式及发送参数保持不变。可重新选择报文。";
        RefreshDbcPickers();
        UpdateCanFramePreview();
        MarkDraftChanged();
    }

    private static string FormatCanBytes(byte[] data) =>
        string.Join(" ", data.Select(x => x.ToString("X2", CultureInfo.InvariantCulture)));

    private static bool HasOverlappingCanSignals(DbcMessage message)
    {
        var bits = new HashSet<int>();
        foreach (var signal in message.Signals)
            foreach (var bit in DbcSignalCodec.BitPositions(signal))
                if (!bits.Add(bit)) return true;
        return false;
    }

    private bool GetCanFrameExtended()
    {
        var mapping = _selectedTarget?.Mapping;
        if (mapping?.Kind == TestTargetKind.CanMessage)
            return mapping.Extended; // DBC is authoritative, including low-ID extended frames.

        var idText = FrameIdInput.Text.Trim();
        if (idText.StartsWith("0x", StringComparison.OrdinalIgnoreCase))
            idText = idText[2..];
        if (!uint.TryParse(idText, NumberStyles.HexNumber,
            CultureInfo.InvariantCulture, out var id)) return false;

        if (_rawFormatId == id) return _rawFormatExtended;

        // Preserve an explicitly saved raw frame format when editing that same ID.
        if (mapping?.Kind == TestTargetKind.RawCan &&
            mapping.Name.StartsWith("RAW-ECU-CAN-", StringComparison.OrdinalIgnoreCase) &&
            mapping.CanId == id)
            return mapping.Extended;

        // For an unbound raw frame, the 29-bit range identifies extended frames.
        // IDs within 11 bits default to standard; the numeric ID alone cannot
        // distinguish a deliberately low-numbered extended frame.
        return id > 0x7FFu;
    }

    private void UpdateCanFrameFormatLabel()
    {
        if (CanFrameFormatLabel is null) return;
        var mapping = _selectedTarget?.Mapping;
        if (mapping?.Kind == TestTargetKind.CanMessage)
        {
            CanFrameFormatLabel.Text = mapping.Extended
                ? "扩展帧 · DBC 定义" : "标准帧 · DBC 定义";
            return;
        }
        var idText = FrameIdInput.Text.Trim();
        if (idText.StartsWith("0x", StringComparison.OrdinalIgnoreCase))
            idText = idText[2..];
        if (!uint.TryParse(idText, NumberStyles.HexNumber,
            CultureInfo.InvariantCulture, out var id))
        {
            CanFrameFormatLabel.Text = "等待 CAN ID";
            return;
        }
        var extended = GetCanFrameExtended();
        CanFrameFormatLabel.Text = extended
            ? "扩展帧 · 自动识别" : "标准帧 · 默认";
    }

    private void CanId_Changed(object sender, TextChangedEventArgs e)
    {
        if (!_ready || !IsCanSend || _loadingCanData) return;
        UpdateCanFrameFormatLabel();
        UpdateCanFramePreview();
    }

    private void CanId_LostFocus(object sender, RoutedEventArgs e)
    {
        if (!IsCanSend || _loadingCanData || _explicitRawCan ||
            _selectedTarget?.Mapping.Kind != TestTargetKind.RawCan) return;
        var idText = FrameIdInput.Text.Trim();
        if (idText.StartsWith("0x", StringComparison.OrdinalIgnoreCase))
            idText = idText[2..];
        if (!uint.TryParse(idText, NumberStyles.HexNumber,
            CultureInfo.InvariantCulture, out var id))
        {
            UpdateCanFrameFormatLabel();
            return;
        }

        // Match by numeric CAN ID first. A DBC definition supplies the IDE bit,
        // so a low numeric ID can still correctly resolve to an extended frame.
        var found = _catalog.Where(x =>
            x.Mapping.Kind == TestTargetKind.CanMessage && x.Message is not null &&
            x.Mapping.CanId == id).ToArray();
        if (found.Length == 1)
        {
            // Automatic assistance must not replace entered DATA to fit a DBC.
            try
            {
                if (ParseHex(RawCanDataInput.Text, 8).Length == found[0].Message!.Dlc)
                {
                    ApplyTargetFilter("", found[0].Mapping);
                    return;
                }
            }
            catch (ArgumentException) { }
            CanTargetHint.Text = "找到对应 DBC，但 DATA 尚未与其 DLC 一致；已保留原始字节，可主动选择辅助。";
        }
        if (found.Length > 1)
        {
            // Multiple definitions exist for the same numeric ID (perhaps
            // different frame formats). Ask the user rather than guessing.
            CanDbcPicker.OpenWithSearch("0x" + id.ToString("X", CultureInfo.InvariantCulture));
            CanTargetHint.Text = "该 CAN ID 匹配多个 DBC 报文，请在候选中确认目标。";
            return;
        }
        UpdateCanFrameFormatLabel();
        UpdateCanFramePreview();
    }

    private void CanSignalSearch_Changed(object sender, TextChangedEventArgs e)
    {
        if (SignalGrid is null || CanSignalSearch is null) return;
        var query = CanSignalSearch.Text.Trim();
        SignalGrid.Items.Filter = item => query.Length == 0 ||
            item is TestSignalInputField signal &&
            (signal.Name.Contains(query, StringComparison.OrdinalIgnoreCase) ||
             signal.DisplayName.Contains(query, StringComparison.OrdinalIgnoreCase) ||
             signal.Definition.Contains(query, StringComparison.OrdinalIgnoreCase));
    }

    private void CanData_Changed(object sender, TextChangedEventArgs e)
    {
        if (!_ready || !IsCanSend || _loadingCanData) return;
        _canSignalError = "";
        SynchronizeCanSignals();
        UpdateCanFramePreview();
    }

    private void SynchronizeCanSignals()
    {
        if (!IsCanSend || _loadingCanData || _selectedTarget?.Message is not { } message)
            return;
        byte[]? data = null;
        try
        {
            var candidate = ParseHex(RawCanDataInput.Text, 8);
            if (candidate.Length == message.Dlc) data = candidate;
        }
        catch (ArgumentException) { /* An unfinished HEX input is not an ECU value. */ }
        _loadingCanData = true;
        try
        {
            foreach (var item in SignalValues)
            {
                var display = "";
                if (data is not null)
                {
                    try
                    {
                        display = DbcSignalCodec.DecodePhysical(item.Signal, data)
                            .ToString("G12", CultureInfo.InvariantCulture);
                    }
                    catch (Exception ex) when (ex is ArgumentException or
                        IndexOutOfRangeException or AutoTest.Projects.Project.ProjectDataException)
                    { /* Unsupported decoding must not fabricate a value. */ }
                }
                item.Value = display;
            }
        }
        finally { _loadingCanData = false; }
    }

    private void PatchCanSignal(TestSignalInputField item)
    {
        if (!IsCanSend || _loadingCanData || !item.IsEditable ||
            _selectedTarget?.Message is not { } message) return;
        try
        {
            if (!double.TryParse(item.Value, NumberStyles.Float,
                CultureInfo.InvariantCulture, out var physical) ||
                !double.IsFinite(physical))
                throw new ArgumentException("必须填写有效的信号物理值。");
            if (physical < item.Signal.Minimum || physical > item.Signal.Maximum)
                throw new ArgumentException("超过 DBC 允许的物理值范围。");
            var bytes = ParseHex(RawCanDataInput.Text, 8);
            if (bytes.Length != message.Dlc)
                throw new ArgumentException("请先填写完整 " + message.Dlc +
                    " 字节 DATA，再通过 DBC 修改信号。");
            DbcSignalCodec.EncodePhysical(item.Signal, physical, bytes);
            _canSignalError = "";
            _loadingCanData = true;
            try { RawCanDataInput.Text = FormatCanBytes(bytes); }
            finally { _loadingCanData = false; }
            SynchronizeCanSignals();
        }
        catch (Exception ex) when (ex is ArgumentException or FormatException or
            OverflowException or AutoTest.Projects.Project.ProjectDataException)
        {
            _canSignalError = item.DisplayName + "：" + ex.Message;
        }
        UpdateCanFramePreview();
    }

    private void UpdateCanFramePreview()
    {
        if (!IsCanSend || _loadingCanData || CanFramePreview is null) return;
        try
        {
            var idText = FrameIdInput.Text.Trim();
            if (idText.StartsWith("0x", StringComparison.OrdinalIgnoreCase))
                idText = idText[2..];
            if (!uint.TryParse(idText, NumberStyles.HexNumber,
                CultureInfo.InvariantCulture, out var id))
                throw new ArgumentException("需要填写有效的十六进制 CAN ID。");
            var extended = GetCanFrameExtended();
            if (id > (extended ? 0x1FFFFFFFu : 0x7FFu))
                throw new ArgumentException("CAN ID 不符合帧格式。");
            var bytes = ParseHex(RawCanDataInput.Text, 8);
            var definition = _selectedTarget?.Message;
            if (definition is not null && bytes.Length != definition.Dlc)
                throw new ArgumentException("当前 DATA 为 " + bytes.Length +
                    " 字节，DBC 定义为 " + definition.Dlc + " 字节。");
            if (_selectedTarget?.Mapping.Kind == TestTargetKind.CanMessage &&
                (definition is null || id != _selectedTarget.Mapping.CanId ||
                 extended != _selectedTarget.Mapping.Extended))
                throw new ArgumentException("DBC 旧绑定失效，或 CAN ID 与定义不一致。");
            CanDlcInput.Text = (definition?.Dlc ?? bytes.Length)
                .ToString(CultureInfo.InvariantCulture);
            CanFramePreview.Text = (extended ? "扩展帧" : "标准帧") +
                " · " + bytes.Length + " 字节 · 数据完整";
            CanPreviewIssue.Text = _canSignalError;
        }
        catch (Exception ex) when (ex is ArgumentException or FormatException or
            OverflowException or AutoTest.Projects.Project.ProjectDataException)
        {
            if (_selectedTarget?.Message is null) CanDlcInput.Text = "—";
            CanFramePreview.Text = "报文待完成";
            CanPreviewIssue.Text = _canSignalError.Length > 0
                ? _canSignalError : ex.Message;
        }
    }

    private bool _selectingKeyOperation;

    private string? SelectedKeyOperation =>
        KeyHoldMode.IsChecked == true ? "Hold" :
        KeyReleaseMode.IsChecked == true ? "Release" :
        KeyWaitMode.IsChecked == true ? "Wait" : null;

    private void SelectKeyOperation(string operation)
    {
        _selectingKeyOperation = true;
        try
        {
            KeyHoldMode.IsChecked = operation == "Hold";
            KeyReleaseMode.IsChecked = operation == "Release";
            KeyWaitMode.IsChecked = operation == "Wait";
        }
        finally { _selectingKeyOperation = false; }
        UpdateKeyTimingVisibility();
    }

    private void KeyAction_Changed(object sender, RoutedEventArgs e)
    {
        if (!_ready || _selectingKeyOperation) return;
        UpdateKeyTimingVisibility();
        MarkDraftChanged();
    }

    private void UpdateKeyTimingVisibility()
    {
        var raw = _selectedTarget?.Mapping.Kind == TestTargetKind.RawKey;
        var operation = SelectedKeyOperation;
        KeyWaitMode.IsEnabled = raw;
        if (!raw && operation == "Wait")
        {
            SelectKeyOperation("Hold");
            operation = "Hold";
        }

        KeyActionMeaning.Text = operation switch
        {
            "Hold" => "组合保持到后续步骤明确改变；计时结束不会自动释放。",
            "Release" => "向按键板发送全部断开请求。",
            "Wait" => "只计时，不改变原有按键组合。",
            _ => "请选择按键动作。"
        };
        KeyDurationLabel.Text = operation == "Wait" ? "纯等待时间（ms）" : "保持时间（ms）";
        KeyDurationPanel.Visibility = raw && operation is ("Hold" or "Wait")
            ? Visibility.Visible : Visibility.Collapsed;
        RawKeyMaskPanel.Visibility = raw && operation == "Hold"
            ? Visibility.Visible : Visibility.Collapsed;
    }

    private void RawKeyGrid_SizeChanged(object sender, SizeChangedEventArgs e)
    {
        // 宽窗口显示 10×2；窄窗口自动改为 5×4，避免按键名称截断。
        var columns = e.NewSize.Width >= 650 ? 10 : 5;
        if (RawKeyGrid.Columns == columns) return;
        RawKeyGrid.Columns = columns;
        RawKeyGrid.Rows = 20 / columns;
    }

    private void BuildRawKeyGrid()
    {
        for (var i = 0; i < _rawKeys.Length; i++)
        {
            var item = new CheckBox
            {
                Content = "Key " + (i + 1).ToString("D2", CultureInfo.InvariantCulture),
                Margin = new Thickness(3, 6, 3, 6),
                VerticalAlignment = VerticalAlignment.Center
            };
            item.Checked += (_, _) => UpdateRawKeyMaskFromControls();
            item.Unchecked += (_, _) => UpdateRawKeyMaskFromControls();
            _rawKeys[i] = item;
            RawKeyGrid.Children.Add(item);
        }
        SetRawKeyMask(0);
    }

    private void SetRawKeyMask(uint mask)
    {
        _updatingRawKeys = true;
        try
        {
            _selectedMask = mask & 0xFFFFF;
            for (var i = 0; i < _rawKeys.Length; i++)
                _rawKeys[i].IsChecked = (_selectedMask & (1u << i)) != 0;
            RawKeyMaskInput.Text = "0x" + _selectedMask.ToString("X5", CultureInfo.InvariantCulture);
        }
        finally { _updatingRawKeys = false; }
    }

    private void UpdateRawKeyMaskFromControls()
    {
        if (_updatingRawKeys) return;
        uint mask = 0;
        for (var i = 0; i < _rawKeys.Length; i++)
            if (_rawKeys[i].IsChecked == true) mask |= 1u << i;
        _selectedMask = mask;
        RawKeyMaskInput.Text = "0x" + mask.ToString("X5", CultureInfo.InvariantCulture);
    }

    private void ClearRawKeys_Click(object sender, RoutedEventArgs e) => SetRawKeyMask(0);

    private void StepAction_Click(object sender, RoutedEventArgs e)
    {
        e.Handled = true;
        if (sender is Button { Tag: string action })
            StepActionRequested?.Invoke(action);
    }

    private void Confirm_Click(object sender, RoutedEventArgs e) => TryApplyChanges();

    /// <summary>
    /// Apply the inspector draft to the canonical StepEditTransaction. Returns false
    /// without discarding inputs when a required field or target is invalid.
    /// </summary>
    public bool TryApplyChanges()
    {
        if (_selected is null)
        {
            ErrorText.Text = "请选择有效的步骤操作类型。";
            return false;
        }
        try
        {
            var name = NameInput.Text.Trim();
            if (string.IsNullOrWhiteSpace(name) || name.Length > 120)
                throw new ArgumentException("请填写步骤名称，不超过 120 字符。");
            var node = (_editing ?? StepUiCatalog.NewNode(_selected.StepType)) with
            {
                Name = name,
                Type = _selected.StepType
            };
            foreach (var field in ParameterFields)
                node = node.WithProperty(field.Key, field.Value.Trim());
            if (_selected.StepType == "WaveCheck")
            {
                if (WaveStandardPicker.SelectedItem is not WaveStandardGroup group ||
                    group.Channels.Count is < 1 or > 12)
                    throw new ArgumentException("请选择当前工程已保存的标准波形。");
                if (WaveStartPicker.SelectedItem is not TestStepFieldChoice start)
                    throw new ArgumentException("请选择本次测试中实际波形的采集起点。");
                if (!int.TryParse(WaveCheckShiftInput.Text.Trim(), NumberStyles.Integer,
                        CultureInfo.InvariantCulture, out var shift) || shift is < -10000 or > 10000)
                    throw new ArgumentException("固定时间偏移须为 -10000～10000ms。");
                if (!int.TryParse(WaveCheckDurationInput.Text.Trim(), NumberStyles.Integer,
                        CultureInfo.InvariantCulture, out var captureMs) ||
                    captureMs is < 1000 or > WaveCheckScope.MaximumCaptureDurationMs)
                    throw new ArgumentException("采集时长须为 1000～600000ms。");
                if (!int.TryParse(WaveCheckDurationToleranceInput.Text.Trim(),
                        NumberStyles.Integer, CultureInfo.InvariantCulture,
                        out var durationToleranceMs) ||
                    durationToleranceMs is < 0 or > WaveCheckScope.MaximumCaptureDurationMs)
                    throw new ArgumentException("持续时间允许偏差须为 0～600000ms。");
                if (!int.TryParse(WaveCheckMaxGapInput.Text.Trim(),
                        NumberStyles.Integer, CultureInfo.InvariantCulture,
                        out var maximumSampleGapMs) ||
                    maximumSampleGapMs is < 0 or > WaveCheckScope.MaximumSampleGapMs)
                    throw new ArgumentException("最大采样间隔须为 0～10000ms；0 为自动。");
                // Overall waveform comparison is a complete TEST judgement.
                // Peak/time/feature rules are optional extensions, not a gate
                // that prevents saving the base comparison step.
                var featureRules = WaveRuleItems.Count == 0 ? "" :
                    WaveFeatureRules.Serialize(WaveRuleItems.Select(x => x.Rule).ToArray());
                var tolerances = new Dictionary<string, double>();
                foreach (var field in WaveToleranceChoices)
                {
                    if (!double.TryParse(field.Value, NumberStyles.Float,
                            CultureInfo.InvariantCulture, out var number) ||
                        !double.IsFinite(number) || number is < 0 or > 1_000_000)
                        number = WaveCheckScope.DefaultAbsoluteTolerance(field.Unit);
                    // Historical per-channel scalar values are not used by
                    // feature judgements and cannot block saving valid rules.
                    tolerances.Add(field.ReferenceId.ToString("D"), number);
                }
                if (tolerances.Count != group.Channels.Count)
                    throw new ArgumentException("标准波形的全部信号都必须指定允许偏差。");
                node = node.WithProperty("standardId", StandardIdentity(group).ToString("D"))
                    .WithProperty("standardName", group.Name)
                    .WithProperty("startStepId", start.Value)
                    .WithProperty("tolerances", JsonSerializer.Serialize(tolerances))
                    .WithProperty("featureRules", featureRules)
                    .WithProperty("captureDurationMs",
                        captureMs.ToString(CultureInfo.InvariantCulture))
                    .WithProperty("durationToleranceMs",
                        durationToleranceMs.ToString(CultureInfo.InvariantCulture))
                    .WithProperty("maximumSampleGapMs",
                        maximumSampleGapMs.ToString(CultureInfo.InvariantCulture))
                    .WithProperty("fixedOffsetMs", shift.ToString(CultureInfo.InvariantCulture));
            }
            if (_selected.StepType is "WaveStop" or "WaveAnalyze" or "WaveCompare")
            {
                if (_captureOptions?.InRepeatedLoop == true)
                    throw new ArgumentException(
                        "重复循环内当前不支持复用同一采集标识；请调整波形采集的执行位置。");
                if (WaveCapturePicker.SelectedItem is not WaveCapturePickerOption capture)
                    throw new ArgumentException(
                        "请选择本执行分支中的有效采集来源，不能靠默认 capture1 猜测。");
                if (capture.Verified && !IsCompatibleWaveSignal(capture.SignalMappingName))
                    throw new ArgumentException(
                        "实测采集信号与所选标准波形的 DBC / CAN ID / 信号身份不匹配。");
                var resultVariable = WaveResultVariableInput.Text.Trim();
                if (resultVariable.Length == 0)
                    throw new ArgumentException("结果变量不能为空。");
                node = node.WithProperty("captureKey", capture.CaptureKey)
                    .WithProperty("variable", resultVariable);
            }
            if (_selected.StepType == "If")
            {
                var useSignal = _selected.Key == "if-signal";
                node = node.WithProperty("sourceKind", useSignal ? "Signal" : "Variable");
                if (useSignal)
                {
                    node = node.WithProperty("variable", "");
                    var timeout = node.Properties.GetValueOrDefault("timeoutMs", "");
                    var maxAge = node.Properties.GetValueOrDefault("maxAgeMs", "");
                    if (!int.TryParse(timeout, NumberStyles.None, CultureInfo.InvariantCulture,
                            out var t) || t is < 1 or > 600000 ||
                        !int.TryParse(maxAge, NumberStyles.None, CultureInfo.InvariantCulture,
                            out var a) || a is < 0 or > 600000)
                        throw new ArgumentException("DBC 条件必须设置合法的信号读取超时及数据年龄。");
                }
                else
                {
                    node = node.WithProperty("target", "");
                    if (string.IsNullOrWhiteSpace(node.Properties.GetValueOrDefault("variable", "")))
                        throw new ArgumentException("请选择前面的有效条件变量。");
                }
            }
            if (_selected.StepType == "CanStopPeriodic")
            {
                var single = _selected.Key == "stop-one-can";
                node = node.WithProperty("mode", single ? "One" : "All");
                if (single)
                {
                    var text = node.Properties.GetValueOrDefault("canId", "");
                    var extended = node.Properties.GetValueOrDefault("frameFormat", "Standard") == "Extended";
                    if (!CanFrameIdentifier.TryParse(text, extended, out _))
                        throw new ArgumentException("CAN ID 不合法：标准帧最大 0x7FF，扩展帧最大 0x1FFFFFFF。");
                }
                else
                    node = node.WithProperty("canId", "").WithProperty("frameFormat", "Standard");
            }
            if (_selected.StepType == "Write" && !IsCanSend)
            {
                // 旧工程可能携带 Write 描述器的 CAN 专用默认字段。
                // KEY/IGN 保存时归零，防止遗留 CAN 周期参数参与状态解释。
                node = node.WithProperty("periodMs", "0")
                    .WithProperty("durationMs", "0");
            }
            if (IsCanSend)
            {
                if (_canSignalError.Length > 0)
                    throw new ArgumentException("DBC 信号修改未应用：" + _canSignalError);
                var periodic = CanPeriodicMode.IsChecked == true;
                var period = 0;
                if (periodic && (!int.TryParse(CanPeriodInput.Text.Trim(),
                        NumberStyles.None, CultureInfo.InvariantCulture, out period) ||
                    period is < 5 or > 60000))
                    throw new ArgumentException("主控周期必须是 5～60000 毫秒的整数。");
                var duration = 0;
                if (periodic && CanTimedStop.IsChecked == true &&
                    (!int.TryParse(CanDurationInput.Text.Trim(), NumberStyles.None,
                        CultureInfo.InvariantCulture, out duration) ||
                     duration is < 1 or > 1800000))
                    throw new ArgumentException("持续时间必须是 1～1800000 毫秒的整数。");
                node = node.WithProperty("periodMs", period.ToString(CultureInfo.InvariantCulture))
                    .WithProperty("durationMs", duration.ToString(CultureInfo.InvariantCulture));
            }
            node = node.WithProperty("enabled",
                StepEnabledInput.IsChecked == true ? "true" : "false");

            TestTargetMapping? mapping = null;
            if (!string.IsNullOrEmpty(_selected.TargetCategory))
            {
                if (_selectedTarget is null &&
                    _selected.TargetCategory != "wave")
                    throw new ArgumentException("还没有可用操作对象。请导入 DBC 或创建 ECU 输入配置。");
                mapping = _selectedTarget?.Mapping.ForCurrentProjectDbc();
                if (IsCanSend && mapping?.Kind is
                    (TestTargetKind.RawCan or TestTargetKind.CanMessage))
                {
                    // A DBC is only a byte-editor/decoder. Sending a fully
                    // specified CAN frame must NOT pin DBC file revision/SHA.
                    // This also repairs an older CanMessage-bound Write when
                    // the engineer opens and saves its preserved HEX bytes.
                    var hex = FrameIdInput.Text.Trim();
                    if (hex.StartsWith("0x", StringComparison.OrdinalIgnoreCase))
                        hex = hex[2..];
                    if (!uint.TryParse(hex, NumberStyles.HexNumber,
                            CultureInfo.InvariantCulture, out var id))
                        throw new ArgumentException("请填写合法 CAN ID（十六进制）。");
                    var extended = GetCanFrameExtended();
                    var bytes = ParseHex(RawCanDataInput.Text, 8);
                    mapping = DirectCanSendMigration.DirectTarget(id, extended);
                    node = node.WithProperty("value",
                        "HEX:" + Convert.ToHexString(bytes));
                }
                else if (mapping?.Kind is TestTargetKind.Button or TestTargetKind.RawKey)
                {
                    var operation = SelectedKeyOperation
                        ?? throw new ArgumentException("请选择保持、释放或纯等待。");
                    if (mapping.Kind == TestTargetKind.RawKey)
                    {
                        if (operation is "Hold" or "Wait")
                        {
                            if (!int.TryParse(KeyDurationInput.Text.Trim(), NumberStyles.None,
                                CultureInfo.InvariantCulture, out var keyMs) || keyMs is < 1 or > 600000)
                                throw new ArgumentException("保持/纯等待时间须为 1～600000 毫秒，计时结束不会自动释放 KEY。");
                        }
                        // Empty 20-switch combination is the explicit all-off
                        // action, represented by the existing Release wire syntax.
                        if (operation == "Hold" && _selectedMask == 0)
                            throw new ArgumentException(
                                "零组合会请求全部断开。仅计时请选择“纯等待”，断开请选择“明确全部断开 KEY”。");
                        var value = operation == "Release" ? "Release" :
                            operation == "Wait"
                                ? "Wait:" + KeyDurationInput.Text.Trim()
                                : operation + ":0x" + _selectedMask.ToString("X5") +
                                (string.IsNullOrWhiteSpace(KeyDurationInput.Text)
                                    ? "" : ":" + KeyDurationInput.Text.Trim());
                        _ = AutoTest.Devices.Station.RawKeyAction.Parse(value);
                        node = node.WithProperty("value", value);
                    }
                    else
                    {
                        if (operation == "Wait")
                            throw new ArgumentException("功能按键请使用单独的“等待”步骤；只有原始 KEY_SIM 支持纯等待。");
                        node = node.WithProperty("value", operation);
                    }
                }
                else if (mapping?.Kind == TestTargetKind.Ignition)
                    node = node.WithProperty("value",
                        (IgnitionState.SelectedItem as ComboBoxItem)?.Tag as string ?? "ON");

                if (_selected.TargetCategory == "wave")
                {
                    if (mapping is null || _selectedTarget?.WaveSettings is not { } profile ||
                        !profile.IsComparisonReviewCurrent)
                        throw new ArgumentException(
                            "请选择已保存、已确认判据的工程标准波形配置。先在波形工作台完成真实采集及判据确认。");
                    // TEST owns a captured signal key and the frozen WAVE profile.
                    // Reference name and tolerance come ONLY from that profile.
                    node = node.WithProperty("profile", mapping.Name)
                        .WithProperty("reference", "");
                }
                else if (mapping is not null)
                    node = node.WithProperty("target", mapping.Name);
            }
            if (node.Type == "CallPublicFlow")
            {
                var flow = PublicFlowPicker.SelectedItem as PublicFlowChoice
                    ?? throw new ArgumentException("请选择工程中已保存的公共流程；失效引用须显式更新。");
                node = node.WithProperty("flowAssetId", flow.AssetId.ToString("D"))
                    .WithProperty("flowRevision", flow.Revision.ToString(CultureInfo.InvariantCulture))
                    .WithProperty("flowSha", flow.Sha256);
            }
            if (node.Type == "AssertSignal" && mapping?.Kind != TestTargetKind.Signal)
                throw new ArgumentException("CAN 信号判定必须选择 DBC 信号。");
            if (node.Type == "AssertSignal")
            {
                var expectation = node.Properties.GetValueOrDefault("expected", "");
                if (!double.TryParse(expectation, NumberStyles.Float,
                    CultureInfo.InvariantCulture, out _) &&
                    !expectation.StartsWith("$", StringComparison.Ordinal))
                    throw new ArgumentException("期望状态必须是 DBC 枚举值对应的数值，或已定义的数值变量。请核对原始中文状态说明。");
            }
            if (node.Type == "Write" && mapping is null)
                throw new ArgumentException("请选择操作对象。");
            foreach (var required in StepDescriptorCatalog.Builtins().Lookup(node.Type)!
                .RequiredProperties)
                if (string.IsNullOrWhiteSpace(node.Properties.GetValueOrDefault(required, "")))
                    throw new ArgumentException("请填写必要参数：" + StepUiCatalog.PropertyLabel(required));

            mapping?.Validate();
            Result = new StepCompositionResult(node, mapping);
            if (ApplyRequested?.Invoke(Result) != true)
            {
                HasPendingEdits = true;
                ErrorText.Text = "无法保存此步骤：" + (ApplyFailureReason?.Invoke() ?? "测试程序拒绝了本次修改。");
                return false;
            }
            HasPendingEdits = false;
            AppliedSuccessfully?.Invoke();
            return true;
        }
        catch (Exception error) when (error is ArgumentException or FormatException or
                                      OverflowException or AutoTest.Projects.Project.ProjectDataException)
        {
            HasPendingEdits = true;
            ErrorText.Text = "参数未完成：" + error.Message;
            return false;
        }
    }

    private static int ParseDuration(string text)
    {
        if (!int.TryParse(text, NumberStyles.None, CultureInfo.InvariantCulture, out var ms) ||
            ms is < 1 or > 60000)
            throw new ArgumentException("短按时间必须在 1～60000 毫秒内。");
        return ms;
    }

    private static byte[] ParseHex(string input, int maximum)
    {
        var compact = string.Concat(input.Where(c => !char.IsWhiteSpace(c)));
        if (compact.StartsWith("HEX:", StringComparison.OrdinalIgnoreCase)) compact = compact[4..];
        byte[] bytes;
        try { bytes = Convert.FromHexString(compact); }
        catch (FormatException ex) { throw new ArgumentException("报文数据必须是完整的十六进制字节。", ex); }
        if (bytes.Length > maximum)
            throw new ArgumentException("报文数据超出允许的 " + maximum + " 字节。");
        return bytes;
    }
}
