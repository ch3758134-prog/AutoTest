using System.Collections.Immutable;
using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Globalization;
using System.IO;
using System.Security.Cryptography;
using System.Text;
using System.Windows;
using AutoTest.Contracts;
using AutoTest.Devices.Can;
using AutoTest.Projects.Dbc;
using AutoTest.Projects.Project;
using AutoTest.Desktop.Projects;
using Prism.Commands;
using Prism.Mvvm;

namespace AutoTest.Desktop.Shell;

/// <summary>Real ECU CAN transmission list, isolated from KEY CAN and TEST execution.</summary>
public sealed partial class ManualBenchViewModel
{
    public sealed class BenchCanRow : BindableBase
    {
        private string _name;
        private string _idHex = "701", _dataHex = "00 00 00 00 00 00 00 00", _periodText = "100", _result = "待发送";
        private bool _included = true, _extended, _periodic, _useDbc;
        private bool _batchInProgress;
        private DbcChoice? _dbcChoice;
        private int _sent;
        private bool _synchronizingCanSignals;
        private string _signalEditError = "";
        private bool _explicitRawCan;
        public bool ExplicitRawCan => _explicitRawCan;
        private ManualBenchCanDraftStore.DbcPin? _staleDbcPin;
        public ManualBenchCanDraftStore.DbcPin? BoundDbcPin =>
            UseDbc && DbcMessage is { } dbc
                ? new(dbc.AssetId, dbc.Revision, dbc.Sha256, dbc.Message.Id)
                : _staleDbcPin;
        public void MarkUnresolvedDbc(ManualBenchCanDraftStore.DbcPin pin)
        {
            // A stale resource is a safety restriction, not a presentation hint.
            // Even a copy, raw-data edit, or automatic DBC lookup cannot bypass it.
            if (_dbcChoice is not null) DbcMessage = null;
            _staleDbcPin = pin;
            Notify();
        }
        public BenchCanRow DuplicateForEditing(string name)
        {
            var row = new BenchCanRow(name, DbcChoices)
            {
                IdHex = IdHex,
                Extended = Extended,
                PeriodText = PeriodText,
                IsPeriodic = IsPeriodic,
                Included = Included,
                DbcMessage = UseDbc ? DbcMessage : null
            };
            row.DataHex = DataHex;
            if (!UseDbc) row.UseDbc = false;
            row._explicitRawCan = _explicitRawCan;
            if (_staleDbcPin is { } pin) row.MarkUnresolvedDbc(pin);
            return row;
        }
        public event Action? Edited;

        public BenchCanRow(string name) : this(name, new ObservableCollection<DbcChoice>()) { }
        public BenchCanRow(string name, ObservableCollection<DbcChoice> dbcChoices)
        {
            _name = name;
            DbcChoices = dbcChoices;
        }
        // Share the live project DBC list, rather than duplicate DBC data
        // inside each editable row or reopen an independent selector window.
        public ObservableCollection<DbcChoice> DbcChoices { get; }
        public string Name { get => _name; set { if (SetProperty(ref _name, value ?? "")) Notify(); } }
        public string IdHex { get => _idHex; set { if (SetProperty(ref _idHex, value ?? "")) Notify(); } }
        public string DataHex
        {
            get => _dataHex;
            set
            {
                if (!SetProperty(ref _dataHex, value ?? "")) return;
                _signalEditError = "";
                SynchronizeCanSignals();
                Notify();
            }
        }
        public string PeriodText { get => _periodText; set { if (SetProperty(ref _periodText, value ?? "")) Notify(); } }
        public bool Included { get => _included; set { if (SetProperty(ref _included, value)) Notify(); } }
        public bool CanToggleIncluded => !_batchInProgress;
        public bool CanEditFields => !_batchInProgress;
        public bool IsTransmitting => _batchInProgress;
        public string RunLabel => _batchInProgress ? "停止" : "启动";
        public void SetBatchMembership(bool running, bool authorized)
        {
            _batchInProgress = running;
            RaisePropertyChanged(nameof(CanToggleIncluded));
            RaisePropertyChanged(nameof(CanEditFields));
            RaisePropertyChanged(nameof(IsTransmitting));
            RaisePropertyChanged(nameof(RunLabel));
        }
        public bool Extended { get => _extended; set { if (SetProperty(ref _extended, value)) Notify(); } }
        public bool IsPeriodic { get => _periodic; set { if (SetProperty(ref _periodic, value)) Notify(); } }
        public bool UseDbc
        {
            get => _useDbc;
            set
            {
                if (!SetProperty(ref _useDbc, value)) return;
                if (value && _dbcChoice is not null)
                    AdoptDbcIdentity(_dbcChoice);
                SynchronizeCanSignals();
                Notify();
            }
        }
        public bool IsRaw => !UseDbc;
        public DbcChoice? DbcMessage
        {
            get => _dbcChoice;
            set
            {
                if (!SetProperty(ref _dbcChoice, value)) return;
                foreach (var signal in SignalValues) signal.PropertyChanged -= OnSignalChanged;
                SignalValues.Clear();
                _signalEditError = "";
                if (value is not null)
                {
                    _staleDbcPin = null;
                    var previousId = IdHex.Trim();
                    if (previousId.StartsWith("0x", StringComparison.OrdinalIgnoreCase))
                        previousId = previousId[2..];
                    var sameFrame = uint.TryParse(previousId, NumberStyles.HexNumber,
                            CultureInfo.InvariantCulture, out var oldId) &&
                        oldId == value.Message.ArbitrationId &&
                        CleanDataHex().Length == value.Message.Dlc * 2 &&
                        CleanDataHex().All(Uri.IsHexDigit);
                    // The DBC owns the IDE bit. Preserve valid DATA for the
                    // same numeric ID even for a low-numbered extended frame.
                    _explicitRawCan = false;
                    _useDbc = true;
                    RaisePropertyChanged(nameof(UseDbc));
                    AdoptDbcIdentity(value);
                    if (!sameFrame)
                        DataHex = FormatHex(new byte[value.Message.Dlc]);

                    var overlapping = new HashSet<int>();
                    var editingSafe = !value.Message.Signals.Any(signal =>
                        !string.IsNullOrEmpty(signal.Multiplexer) ||
                        DbcSignalCodec.BitPositions(signal).Any(bit => !overlapping.Add(bit)));
                    foreach (var signal in value.Message.Signals)
                    {
                        var alias = value.DisplayNames.SignalAlias(value.Message.Id, signal.Name);
                        var labels = value.ValueLabels is not null &&
                            value.ValueLabels.TryGetValue(signal.Name, out var table) ? table : null;
                        var entry = new DbcSignalValue(signal,
                            string.IsNullOrWhiteSpace(alias) ? signal.Name : alias,
                            value.DisplayNames.SignalDescription(value.Message.Id, signal.Name),
                            labels, summary: value.DisplayNames.SignalSummary(value.Message.Id, signal.Name),
                            isEditable: editingSafe);
                        entry.PropertyChanged += OnSignalChanged;
                        SignalValues.Add(entry);
                    }
                    SynchronizeCanSignals();
                }
                else
                {
                    _useDbc = false;
                    RaisePropertyChanged(nameof(UseDbc));
                }
                Notify();
            }
        }

        public void ClearDbcAssistance()
        {
            _explicitRawCan = true;
            _staleDbcPin = null;
            DbcMessage = null;
            Notify();
        }

        public void AttachUniqueMatchingDbc()
        {
            if (_explicitRawCan || _staleDbcPin is not null || DbcMessage is not null) return;
            var rawId = IdHex.Trim();
            if (rawId.StartsWith("0x", StringComparison.OrdinalIgnoreCase))
                rawId = rawId[2..];
            if (!uint.TryParse(rawId, NumberStyles.HexNumber,
                    CultureInfo.InvariantCulture, out var id)) return;
            var matches = DbcChoices.Where(x => x.Message.ArbitrationId == id).ToArray();
            // Never guess when multiple DBC definitions share an arbitration ID.
            if (matches.Length != 1) return;
            var data = CleanDataHex();
            if (data.Length == matches[0].Message.Dlc * 2 &&
                data.All(Uri.IsHexDigit))
                DbcMessage = matches[0];
        }

        private void AdoptDbcIdentity(DbcChoice choice)
        {
            IdHex = "0x" + choice.Message.ArbitrationId.ToString("X", CultureInfo.InvariantCulture);
            Extended = choice.Message.IsExtended;
        }

        private void SynchronizeCanSignals()
        {
            if (_synchronizingCanSignals || !UseDbc || DbcMessage is null) return;
            byte[]? data = null;
            try
            {
                var bytes = ReadDataBytes();
                if (bytes.Length == DbcMessage.Message.Dlc) data = bytes;
            }
            catch (ArgumentException) { /* DATA can be incomplete while typing. */ }

            _synchronizingCanSignals = true;
            try
            {
                foreach (var field in SignalValues)
                {
                    var decoded = "";
                    if (data is not null)
                    {
                        try
                        {
                            decoded = DbcSignalCodec.DecodePhysical(field.Signal, data)
                                .ToString("G12", CultureInfo.InvariantCulture);
                        }
                        catch (Exception error) when (error is ArgumentException or
                            IndexOutOfRangeException or ProjectDataException) { }
                    }
                    field.Value = decoded;
                }
            }
            finally { _synchronizingCanSignals = false; }
        }

        private void OnSignalChanged(object? sender, PropertyChangedEventArgs e)
        {
            if (e.PropertyName != nameof(DbcSignalValue.Value) ||
                _synchronizingCanSignals || !UseDbc ||
                sender is not DbcSignalValue signal || !signal.IsEditable) return;
            try
            {
                if (!double.TryParse(signal.Value, NumberStyles.Float,
                        CultureInfo.InvariantCulture, out var physical) ||
                    !double.IsFinite(physical))
                    throw new ArgumentException("信号必须是有效物理数值。");
                if (physical < signal.Signal.Minimum || physical > signal.Signal.Maximum)
                    throw new ArgumentException("信号值超出 DBC 范围。");
                var data = ReadDataBytes();
                if (data.Length != DbcMessage?.Message.Dlc)
                    throw new ArgumentException("请先填写完整 CAN DATA。");
                DbcSignalCodec.EncodePhysical(signal.Signal, physical, data);
                _signalEditError = "";
                DataHex = FormatHex(data);
            }
            catch (Exception error) when (error is ArgumentException or FormatException or
                OverflowException or ProjectDataException)
            {
                _signalEditError = signal.DisplayName + "：" + error.Message;
                Notify();
            }
        }
        public ObservableCollection<DbcSignalValue> SignalValues { get; } = new();
        public string Summary => UseDbc && DbcMessage is not null
            ? DbcMessage.DisplayNames.MessageLabel(DbcMessage.Message) + " · 0x" + DbcMessage.Message.ArbitrationId.ToString("X")
            : "0x" + IdHex + (Extended ? " 扩展" : " 标准");
        public string ModeLabel => IsPeriodic ? "周期 " + PeriodText + "ms" : "单发";
        // The send table is the only persistent raw-data preview. DBC signal
        // edits are encoded by the same production codec used when sending.
        public string PreviewId
        {
            get
            {
                if (UseDbc)
                {
                    var m = DbcMessage?.Message;
                    return m is null ? "选择 DBC" :
                        "0x" + m.ArbitrationId.ToString(m.IsExtended ? "X8" : "X3");
                }
                var value = IdHex.Trim().StartsWith("0x", StringComparison.OrdinalIgnoreCase)
                    ? IdHex.Trim()[2..] : IdHex.Trim();
                if (!uint.TryParse(value, NumberStyles.HexNumber,
                        CultureInfo.InvariantCulture, out var id) ||
                    id > 0x1FFFFFFFu)
                    return "ID 无效";
                var extended = Extended || id > 0x7FFu;
                return "0x" + id.ToString(extended ? "X8" : "X3");
            }
        }
        public string PreviewFrameFormat
        {
            get
            {
                if (UseDbc && DbcMessage is { } bound)
                    return bound.Message.IsExtended ? "扩展帧 · DBC" : "标准帧 · DBC";
                var text = IdHex.Trim();
                if (text.StartsWith("0x", StringComparison.OrdinalIgnoreCase))
                    text = text[2..];
                return uint.TryParse(text, NumberStyles.HexNumber,
                    CultureInfo.InvariantCulture, out var id) && (Extended || id > 0x7FFu)
                    ? "扩展帧 · 自动" : "标准帧 · 默认";
            }
        }
        public string PreviewDlc
        {
            get
            {
                if (UseDbc) return DbcMessage?.Message.Dlc.ToString(CultureInfo.InvariantCulture) ?? "—";
                var hex = CleanDataHex();
                return hex.Length <= 16 && hex.Length % 2 == 0 &&
                    hex.All(Uri.IsHexDigit)
                    ? (hex.Length / 2).ToString(CultureInfo.InvariantCulture) : "—";
            }
        }
        private string CleanDataHex() =>
            new(DataHex.Where(c => !char.IsWhiteSpace(c) && c is not '-' and not ',').ToArray());

        public string PreviewData
        {
            get
            {
                try { return FormatHex(ReadDataBytes()); }
                catch (ArgumentException) { return "HEX 尚未输入完整"; }
            }
        }
        private byte[] ReadDataBytes()
        {
            var hex = CleanDataHex();
            if (hex.Length > 16 || hex.Length % 2 != 0 || !hex.All(Uri.IsHexDigit))
                throw new ArgumentException("CAN DATA 必须是最多 8 个完整十六进制字节。");
            return Convert.FromHexString(hex);
        }
        public string PreviewError
        {
            get
            {
                if (_signalEditError.Length > 0) return _signalEditError;
                try
                {
                    _ = BuildFrame();
                    return "";
                }
                catch (Exception e) when (e is ArgumentException or FormatException or
                                            InvalidOperationException or ProjectDataException)
                {
                    return e.Message;
                }
            }
        }
        public string PreviewFull => PreviewId + " · DLC " + PreviewDlc + " · " +
            PreviewData + (string.IsNullOrWhiteSpace(PreviewError) ? "" :
                " · " + PreviewError);
        private static string FormatHex(byte[] data) =>
            string.Join(" ", data.Select(x => x.ToString("X2", CultureInfo.InvariantCulture)));
        public string DataSummary => "DATA " + DataHex.Trim() +
            (UseDbc && DbcMessage is not null
                ? " · DBC " + DbcMessage.DisplayNames.MessageLabel(DbcMessage.Message) : "");
        public bool IsSendFault => _result.StartsWith("异常停止", StringComparison.Ordinal) ||
            _result.StartsWith("撤销发送授权失败", StringComparison.Ordinal);
        public string Result
        {
            get => _result;
            set
            {
                if (SetProperty(ref _result, value)) RaisePropertyChanged(nameof(IsSendFault));
            }
        }
        public int Sent { get => _sent; set => SetProperty(ref _sent, value); }
        private void Notify()
        {
            RaisePropertyChanged(nameof(Summary));
            RaisePropertyChanged(nameof(DataSummary));
            RaisePropertyChanged(nameof(ModeLabel));
            RaisePropertyChanged(nameof(PreviewId));
            RaisePropertyChanged(nameof(PreviewDlc));
            RaisePropertyChanged(nameof(PreviewFrameFormat));
            RaisePropertyChanged(nameof(PreviewData));
            RaisePropertyChanged(nameof(PreviewError));
            RaisePropertyChanged(nameof(PreviewFull));
            RaisePropertyChanged(nameof(IsRaw));
            Edited?.Invoke();
        }
        public CanFrame BuildFrame()
        {
            if (_staleDbcPin is not null)
                throw new InvalidOperationException(
                    "已保存的 DBC 修订/报文不再匹配。请显式重新绑定最新 DBC，或清除辅助后核对原始 DATA。");
            if (_signalEditError.Length > 0)
                throw new ArgumentException(_signalEditError);
            var bytes = ReadDataBytes();
            if (UseDbc)
            {
                var dbc = DbcMessage ?? throw new InvalidOperationException("请先选择 DBC 报文。");
                if (bytes.Length != dbc.Message.Dlc)
                    throw new ArgumentException("CAN DATA 字节数必须与 DBC DLC 一致。");
                return CanFrame.Create(BusRole.DutCan, dbc.Message.IsExtended,
                    dbc.Message.ArbitrationId, bytes);
            }
            var rawId = IdHex.Trim();
            if (rawId.StartsWith("0x", StringComparison.OrdinalIgnoreCase)) rawId = rawId[2..];
            var canId = uint.Parse(rawId, NumberStyles.HexNumber, CultureInfo.InvariantCulture);
            return CanFrame.Create(BusRole.DutCan, Extended || canId > 0x7FFu, canId, bytes);
        }
    }

    // Only an in-memory view of autonomous MCU tasks. No WPF owned
    // periodic sender, CancellationTokenSource, or implicit STOP on close.
    private sealed record RunningCanRow(bool Extended, uint Id);
    private readonly Dictionary<BenchCanRow, RunningCanRow> _canWorkers = new();
    private readonly System.Windows.Threading.DispatcherTimer _mcuCanViewTimer =
        new() { Interval = TimeSpan.FromMilliseconds(1500) };
    private bool _mcuCanViewPolling;
    private bool _stoppingAllCanRows;
    private bool _canBatchRunning;
    private int _newCanRowNumber;
    private BenchCanRow? _selectedCanRow;
    private string? _canDraftRoot;
    private bool _canRowsLoading;
    private long _canEditGeneration, _canSavedGeneration;
    private readonly SemaphoreSlim _canDraftWriteGate = new(1, 1);
    public bool CanRowsDirty => _canDraftRoot is not null &&
        _canEditGeneration != _canSavedGeneration;
    private void MarkCanRowsDirty()
    {
        if (_canRowsLoading || _canDraftRoot is null) return;
        _canEditGeneration++;
        RaisePropertyChanged(nameof(CanRowsDirty));
    }
    public ObservableCollection<BenchCanRow> CanSendRows { get; } = new();
    public BenchCanRow? SelectedCanRow
    {
        get => _selectedCanRow;
        set
        {
            if (SetProperty(ref _selectedCanRow, value))
            {
                RaisePropertyChanged(nameof(HasSelectedCanRow));
                RaiseCommands();
            }
        }
    }
    public bool HasSelectedCanRow => SelectedCanRow is not null;
    public bool IsCanBatchRunning
    {
        get => _canBatchRunning;
        private set { if (SetProperty(ref _canBatchRunning, value)) RaiseCommands(); }
    }
    public bool CanEditCanRows => !IsBusy;
    public bool CanStartCanRows => !IsBusy && !_hardware.IsTestRunApproved &&
        !_stoppingAllCanRows &&
        CanSendRows.Any(x => x.Included && !_canWorkers.ContainsKey(x));
    public bool CanStopCanRows => !IsBusy && !_hardware.IsTestRunApproved &&
        _hardware.IsConnected && _anyMcuBroadcastRunning;

    public DelegateCommand AddCanRowCommand { get; private set; } = null!;
    public DelegateCommand CopyCanRowCommand { get; private set; } = null!;
    public DelegateCommand DeleteCanRowCommand { get; private set; } = null!;
    public DelegateCommand MoveCanRowUpCommand { get; private set; } = null!;
    public DelegateCommand MoveCanRowDownCommand { get; private set; } = null!;
    public DelegateCommand StartCanRowsCommand { get; private set; } = null!;
    public DelegateCommand StopCanRowsCommand { get; private set; } = null!;
    public DelegateCommand<BenchCanRow> SendCanRowOnceCommand { get; private set; } = null!;
    public DelegateCommand<BenchCanRow> ToggleCanRowCommand { get; private set; } = null!;

    private void InitializeCanRows()
    {
        AddCanRowCommand = new DelegateCommand(AddCanRow, () => CanEditCanRows);
        CopyCanRowCommand = new DelegateCommand(CopyCanRow, () => CanEditCanRows && HasSelectedCanRow);
        DeleteCanRowCommand = new DelegateCommand(DeleteCanRow, () => CanEditCanRows && HasSelectedCanRow);
        MoveCanRowUpCommand = new DelegateCommand(() => MoveCanRow(-1), () => CanEditCanRows && HasSelectedCanRow);
        MoveCanRowDownCommand = new DelegateCommand(() => MoveCanRow(1), () => CanEditCanRows && HasSelectedCanRow);
        StartCanRowsCommand = new DelegateCommand(async () => await StartCanRowsAsync(), () => CanStartCanRows);
        StopCanRowsCommand = new DelegateCommand(async () => await StopCanRowsAsync(), () => CanStopCanRows);
        SendCanRowOnceCommand = new DelegateCommand<BenchCanRow>(
            async row => await StartCanRowsAsync(row), row => row is not null && !IsBusy);
        ToggleCanRowCommand = new DelegateCommand<BenchCanRow>(
            async row => await ToggleCanRowAsync(row),
            row => row is not null && !IsBusy && !_hardware.IsTestRunApproved &&
                !_stoppingAllCanRows);
        AddCanRow();
        _mcuCanViewTimer.Tick += async (_, _) => await RefreshMcuCanRowsAsync();
        _mcuCanViewTimer.Start();
    }

    private void NotifyCanRows()
    {
        RaisePropertyChanged(nameof(CanEditCanRows));
        RaisePropertyChanged(nameof(CanStartCanRows));
        RaisePropertyChanged(nameof(CanStopCanRows));
        AddCanRowCommand?.RaiseCanExecuteChanged();
        CopyCanRowCommand?.RaiseCanExecuteChanged();
        DeleteCanRowCommand?.RaiseCanExecuteChanged();
        MoveCanRowUpCommand?.RaiseCanExecuteChanged();
        MoveCanRowDownCommand?.RaiseCanExecuteChanged();
        StartCanRowsCommand?.RaiseCanExecuteChanged();
        StopCanRowsCommand?.RaiseCanExecuteChanged();
        SendCanRowOnceCommand?.RaiseCanExecuteChanged();
        ToggleCanRowCommand?.RaiseCanExecuteChanged();
    }

    private void OnCanRowEdited()
    {
        if (_disposed) return;
        MarkCanRowsDirty();
        NotifyCanRows();
    }

    private void AddCanRow()
    {
        var row = new BenchCanRow("报文 " + (++_newCanRowNumber).ToString(CultureInfo.InvariantCulture), DbcMessages);
        row.Edited += OnCanRowEdited;
        CanSendRows.Add(row);
        SelectedCanRow = row;
        MarkCanRowsDirty();
        NotifyCanRows();
    }

    private void CopyCanRow()
    {
        if (SelectedCanRow is not { } source) return;
        // Duplicate through the row's domain operation, not a partial list
        // of visible fields: expired DBC pins and explicit raw intent are safety state.
        var row = source.DuplicateForEditing(source.Name + " 副本");
        row.Edited += OnCanRowEdited;
        CanSendRows.Insert(CanSendRows.IndexOf(source) + 1, row);
        SelectedCanRow = row;
        MarkCanRowsDirty();
        NotifyCanRows();
    }

    private void DeleteCanRow()
    {
        if (SelectedCanRow is not { } selected) return;
        if (selected.IsTransmitting) { Status = "请先停止该报文，再删除。"; return; }
        var index = CanSendRows.IndexOf(selected);
        selected.Edited -= OnCanRowEdited;
        CanSendRows.Remove(selected);
        SelectedCanRow = CanSendRows.Count == 0 ? null :
            CanSendRows[Math.Min(index, CanSendRows.Count - 1)];
        MarkCanRowsDirty();
        NotifyCanRows();
    }

    private void MoveCanRow(int delta)
    {
        if (SelectedCanRow is not { } selected) return;
        var current = CanSendRows.IndexOf(selected);
        var target = current + delta;
        if (target < 0 || target >= CanSendRows.Count) return;
        CanSendRows.Move(current, target);
        SelectedCanRow = selected;
        MarkCanRowsDirty();
        NotifyCanRows();
    }

    /// <summary>
    /// Save only the editable CAN configuration in the project, never an active
    /// physical USB grant or a runnable task. Validates the saved JSON envelope
    /// and writes atomically; incomplete HEX remains a visible draft on reopening.
    /// </summary>
    public async Task SaveCanRowsForCloseAsync()
    {
        if (_canDraftRoot is not { } root || !CanRowsDirty) return;
        var version = _canEditGeneration;
        var document = new ManualBenchCanDraftStore.Document(1, CanSendRows.Select(row =>
            new ManualBenchCanDraftStore.Row(row.Name, row.IdHex, row.DataHex,
                row.Extended, row.IsPeriodic, row.PeriodText, row.Included,
                row.BoundDbcPin, row.ExplicitRawCan)).ToList());
        await _canDraftWriteGate.WaitAsync();
        try
        {
            // An older queued save may not overwrite a newer saved snapshot.
            if (version <= _canSavedGeneration) return;
            await ManualBenchCanDraftStore.SaveAsync(root, document);
            _canSavedGeneration = version;
            RaisePropertyChanged(nameof(CanRowsDirty));
        }
        finally { _canDraftWriteGate.Release(); }
    }

    private async Task RestoreCanRowsForProjectAsync()
    {
        var root = _projects.Current?.RootDirectory;
        if (string.Equals(_canDraftRoot, root, StringComparison.OrdinalIgnoreCase))
            return;
        // Keep the previous engineering project's edits before switching scope.
        await SaveCanRowsForCloseAsync();
        if (!string.Equals(root, _projects.Current?.RootDirectory,
                StringComparison.OrdinalIgnoreCase)) return;

        ManualBenchCanDraftStore.Document? document;
        try
        {
            document = root is null ? null : await ManualBenchCanDraftStore.LoadAsync(root);
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or
                                       System.Text.Json.JsonException or InvalidDataException)
        {
            // No valid rows => no accidental physical transmit from a broken draft.
            foreach (var row in CanSendRows) row.Edited -= OnCanRowEdited;
            // Old rows belong to the previous editor only; MCU CAN output
            // is left untouched and will be re-read for the new rows.
            _canWorkers.Clear();
            IsCanBatchRunning = false;
            CanSendRows.Clear();
            SelectedCanRow = null;
            _canDraftRoot = null;
            Status = "CAN 工作配置损坏，已禁止发送并保留原文件：" + error.Message;
            NotifyCanRows();
            return;
        }

        _canRowsLoading = true;
        try
        {
            foreach (var row in CanSendRows) row.Edited -= OnCanRowEdited;
            _canWorkers.Clear(); // detach UI membership, never send MCU STOP
            IsCanBatchRunning = false;
            CanSendRows.Clear();
            _newCanRowNumber = 0;
            _canDraftRoot = root;
            _canEditGeneration = _canSavedGeneration = 0;
            if (document is { } loaded)
            {
                foreach (var entry in loaded.Rows)
                {
                    var row = new BenchCanRow(entry.Name, DbcMessages)
                    {
                        IdHex = entry.IdHex, DataHex = entry.DataHex,
                        Extended = entry.Extended, IsPeriodic = entry.IsPeriodic,
                        PeriodText = entry.PeriodText, Included = entry.Included
                    };
                    if (entry.Dbc is { } pin)
                    {
                        var match = DbcMessages.FirstOrDefault(choice =>
                            choice.AssetId == pin.AssetId && choice.Revision == pin.Revision &&
                            string.Equals(choice.Sha256, pin.Sha256,
                                StringComparison.OrdinalIgnoreCase) &&
                            choice.Message.Id == pin.MessageId);
                        if (match is null) row.MarkUnresolvedDbc(pin);
                        else row.DbcMessage = match;
                    }
                    else if (entry.ExplicitRawCan) row.ClearDbcAssistance();
                    row.Edited += OnCanRowEdited;
                    CanSendRows.Add(row);
                }
            }
            else AddCanRow(); // First use: a harmless unsent editable default.
            SelectedCanRow = CanSendRows.FirstOrDefault();
            RaisePropertyChanged(nameof(CanRowsDirty));
            NotifyCanRows();
        }
        finally { _canRowsLoading = false; }
    }

    private int GetRowPeriod(BenchCanRow row, bool forceSingle = false)
    {
        if (forceSingle || !row.IsPeriodic) return 0;
        if (!int.TryParse(row.PeriodText, NumberStyles.None,
                CultureInfo.InvariantCulture, out var ms) || ms is < 20 or > 60000)
            throw new ArgumentException(row.Name + " 的周期必须在 20～60000 ms。");
        return ms;
    }

    private async Task VerifyCanRowDbcFreshAsync(BenchCanRow row)
    {
        if (!row.UseDbc) return;
        var choice = row.DbcMessage ?? throw new InvalidOperationException(row.Name + " 没有选择 DBC 报文。");
        var project = _projects.Current ?? throw new InvalidOperationException("没有打开工程。");
        var asset = project.Definition.Assets.SingleOrDefault(a =>
            a.Id.Value == choice.AssetId && a.Kind == ProjectWorkspaceService.DbcKind)
            ?? throw new InvalidDataException(row.Name + " 的 DBC 资源不在当前工程。");
        if (asset.Revision != choice.Revision ||
            !string.Equals(asset.Sha256, choice.Sha256, StringComparison.OrdinalIgnoreCase))
            throw new InvalidDataException(row.Name + " 的 DBC 已修改，请重新加载资源。");
        var loaded = await _projects.OpenDbcEditorAsync(asset.Id);
        if (!loaded.Document.Model.Messages.Any(msg => msg.Id == choice.Message.Id &&
                msg.Name == choice.Message.Name))
            throw new InvalidDataException(row.Name + " 对应的 DBC 报文不存在。");
    }

    private bool _anyMcuBroadcastRunning;
    private string _mcuCanStatus = "主控周期：尚未读取";
    public string McuCanStatus
    {
        get => _mcuCanStatus;
        private set => SetProperty(ref _mcuCanStatus, value);
    }
    private string _lastMcuCanReadError = "";

    /// <summary>
    /// Rebuild only the bench VIEW from the physical MCU state. Reopening a
    /// window or switching the editor does not stop or create CAN broadcasts.
    /// The MCU 0x53/0x54/0x55 response is authoritative, not this dictionary.
    /// </summary>
    private async Task RefreshMcuCanRowsAsync()
    {
        if (_mcuCanViewPolling || _disposed || _canRowsLoading || !_hardware.IsConnected)
            return;
        _mcuCanViewPolling = true;
        try
        {
            var board = await _hardware.ReadMcuBroadcastAsync();
            if (_disposed || _canRowsLoading) return;
            _lastMcuCanReadError = "";
            _anyMcuBroadcastRunning = board.Running && board.Frames.Count > 0;
            McuCanStatus = !board.Running ? "主控周期：未运行" :
                "主控周期：" + board.Frames.Count + " 条持续发送 · " +
                string.Join("  ", board.Frames.Take(5)
                    .Select(x => "0x" + x.Id.ToString("X") + "/" +
                        x.PeriodMs + "ms"));
            foreach (var row in CanSendRows)
            {
                AutoTest.Contracts.CanFrame frame;
                int period;
                try
                {
                    if (!row.IsPeriodic)
                    {
                        if (row.IsTransmitting) row.SetBatchMembership(false, false);
                        _canWorkers.Remove(row);
                        continue;
                    }
                    frame = row.BuildFrame();
                    period = GetRowPeriod(row);
                }
                catch
                {
                    if (row.IsTransmitting) row.SetBatchMembership(false, false);
                    _canWorkers.Remove(row);
                    continue; // an incomplete editable draft is never a CAN command
                }

                var index = board.Running
                    ? board.Frames.ToList().FindIndex(x =>
                        x.Id == frame.Id && x.Extended == frame.ExtendedId &&
                        x.PeriodMs == period &&
                        x.Data.AsSpan().SequenceEqual(frame.Data.AsSpan()))
                    : -1;
                if (index >= 0)
                {
                    _canWorkers[row] = new RunningCanRow(frame.ExtendedId, frame.Id);
                    if (!row.IsTransmitting) row.SetBatchMembership(true, true);
                    var counter = board.Counters[index];
                    row.Sent = (int)Math.Min((long)counter.Accepted, int.MaxValue);
                    row.Result = "主控周期发送中 · MCU 投递 " + counter.Accepted +
                        " / 忙 " + counter.Busy + " / 错 " + counter.Error;
                }
                else
                {
                    _canWorkers.Remove(row);
                    if (row.IsTransmitting) row.SetBatchMembership(false, false);
                    // A different ID or payload may still be running; do not
                    // assert "all CAN stopped" based on this draft row.
                }
            }
            IsCanBatchRunning = _canWorkers.Count != 0;
            NotifyCanRows();
        }
        catch (Exception error) when (error is not OutOfMemoryException)
        {
            if (_lastMcuCanReadError != error.Message)
            {
                _lastMcuCanReadError = error.Message;
                McuCanStatus = "主控周期：状态未知，读取失败";
                Status = "主控周期状态读取失败（未改变实际发送）：" + error.Message;
            }
        }
        finally { _mcuCanViewPolling = false; }
    }

    /// <summary>Clear ONLY stale UI membership after a disconnect/close.
    /// There is no USB write here. The main-control firmware owns USB loss.</summary>
    private void DetachCanRowsView()
    {
        _canWorkers.Clear();
        _anyMcuBroadcastRunning = false;
        McuCanStatus = "主控周期：视图已断开，物理状态待回读";
        foreach (var row in CanSendRows)
            if (row.IsTransmitting) row.SetBatchMembership(false, false);
        IsCanBatchRunning = false;
        NotifyCanRows();
    }

    private async Task StartCanRowsAsync(BenchCanRow? single = null) => await Execute(
        single is null ? "ECU CAN 发送" : "ECU CAN 单发", async () =>
    {
        if (!_hardware.IsConnected)
            throw new IOException("USB 未连接，请先连接主控板。");
        if (single is not null)
        {
            if (!CanSendRows.Contains(single))
                throw new InvalidOperationException("报文已删除。");
            await VerifyCanRowDbcFreshAsync(single);
            var frame = single.BuildFrame();
            await _hardware.SendManualBenchCanOnceAsync(frame);
            single.Sent++;
            single.Result = "单发完成 · USB ACK";
            Append(new BenchLogEntry(DateTime.Now.ToString("HH:mm:ss.fff"),
                "ECU CAN", "TX ACK", "0x" + frame.Id.ToString("X"),
                Convert.ToHexString(frame.Data.AsSpan()),
                single.Name + "：单次 USB ACK 不代表 DUT 收到"));
            return;
        }

        var selected = CanSendRows.Where(row => row.Included &&
            !_canWorkers.ContainsKey(row)).ToArray();
        if (selected.Length == 0)
        {
            Status = "没有需要启动的勾选报文。";
            return;
        }
        foreach (var row in selected) await StartCanRowAsync(row);
        await RefreshMcuCanRowsAsync();
        Status = "周期报文已配置在主控板；切换用例或关闭工具窗口不会停止。";
    });

    private async Task ToggleCanRowAsync(BenchCanRow? row)
    {
        if (row is null || !CanSendRows.Contains(row)) return;
        if (_canWorkers.TryGetValue(row, out var running))
        {
            await Execute("明确停止 MCU 周期 " + row.Name, async () =>
            {
                await _hardware.StopManualMcuBroadcastOneAsync(
                    running.Extended, running.Id);
                _canWorkers.Remove(row);
                row.SetBatchMembership(false, false);
                row.Result = "已明确停止主控该 CAN ID";
                await RefreshMcuCanRowsAsync();
            });
            return;
        }
        await Execute("ECU CAN " + row.Name, async () =>
        {
            await StartCanRowAsync(row);
            await RefreshMcuCanRowsAsync();
        });
    }

    private async Task StartCanRowAsync(BenchCanRow row)
    {
        if (_canWorkers.ContainsKey(row)) return;
        if (!_hardware.IsConnected) throw new IOException("USB 未连接。");
        await VerifyCanRowDbcFreshAsync(row);
        var frame = row.BuildFrame();
        var periodMs = GetRowPeriod(row);
        if (periodMs == 0)
        {
            await _hardware.SendManualBenchCanOnceAsync(frame);
            row.Sent++;
            row.Result = "单发完成 · USB ACK";
            Append(new BenchLogEntry(DateTime.Now.ToString("HH:mm:ss.fff"),
                "ECU CAN", "TX ACK", "0x" + frame.Id.ToString("X"),
                Convert.ToHexString(frame.Data.AsSpan()),
                row.Name + "：主控单次 ACK，非 DUT 收帧证明"));
            return;
        }

        // One shared MCU scheduler for both manual bench and TEST.
        // No Windows-side timer or repeated USB 0x40 CAN writes.
        var board = await _hardware.UpsertManualMcuBroadcastAsync(frame, periodMs);
        _canWorkers[row] = new RunningCanRow(frame.ExtendedId, frame.Id);
        row.SetBatchMembership(true, true);
        var index = board.Frames.ToList().FindIndex(x =>
            x.Id == frame.Id && x.Extended == frame.ExtendedId);
        var accepted = index < 0 ? 0U : board.Counters[index].Accepted;
        row.Sent = (int)Math.Min((long)accepted, int.MaxValue);
        row.Result = "主控周期已启动 · MCU 投递 " + accepted;
        _anyMcuBroadcastRunning = board.Running;
        IsCanBatchRunning = true;
        NotifyCanRows();
        Append(new BenchLogEntry(DateTime.Now.ToString("HH:mm:ss.fff"),
            "ECU CAN", "MCU PERIODIC", "0x" + frame.Id.ToString("X"),
            Convert.ToHexString(frame.Data.AsSpan()),
            row.Name + " · " + periodMs + "ms · 主控 MCU 0x50/0x51 已回读"));
    }

    /// <summary>This is an EXPLICIT "Stop all" button, never called from
    /// close, project change, auto-save, TEST approval or Dispose.</summary>
    private async Task StopCanRowsAsync()
    {
        if (_stoppingAllCanRows) return;
        _stoppingAllCanRows = true;
        NotifyCanRows();
        try
        {
            await _hardware.StopMcuBroadcastAllAsync();
            DetachCanRowsView();
            foreach (var row in CanSendRows.Where(x => x.IsPeriodic))
                row.Result = "已明确停止全部主控周期 CAN";
            McuCanStatus = "主控周期：已明确停止全部";
            Status = "已明确执行主控 MCU STOP_ALL。";
        }
        catch (Exception error) when (error is not OutOfMemoryException)
        {
            Status = "主控周期 CAN 停止未确认：" + error.Message;
            Append(new BenchLogEntry(DateTime.Now.ToString("HH:mm:ss.fff"),
                "ECU CAN", "ERROR", "", "", Status));
        }
        finally
        {
            _stoppingAllCanRows = false;
            NotifyCanRows();
        }
    }

    /// <summary>Tool close ends view refresh only; MCU state is preserved.</summary>
    private void DisposeCanRowView()
    {
        _mcuCanViewTimer.Stop();
        DetachCanRowsView();
    }

}
