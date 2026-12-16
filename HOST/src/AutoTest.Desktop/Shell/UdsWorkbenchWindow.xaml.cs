using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Globalization;
using System.IO;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Threading;
using AutoTest.Contracts;
using AutoTest.Core;
using AutoTest.Desktop.Hardware;
using AutoTest.Specialists.Uds;
using AutoTest.Specialists.Uds.Workbench;
using Microsoft.Win32;
using Prism.Mvvm;

using AutoTest.Application.Production;
namespace AutoTest.Desktop.Shell;

/// <summary>一条可编辑的诊断请求。执行状态与响应不会回写进请求配置文件。</summary>
public sealed class UdsServiceEditRow : BindableBase
{
    private string _name;
    private string _request;
    private string _expected;
    private string _status = "待执行";
    private string _responsePreview = "";
    public UdsServiceEditRow(string name, string request, string expected)
    {
        _name = name;
        _request = request;
        _expected = expected;
    }
    public string Name { get => _name; set => SetProperty(ref _name, value ?? ""); }
    public string RequestHex { get => _request; set => SetProperty(ref _request, value ?? ""); }
    public string ExpectedHex { get => _expected; set => SetProperty(ref _expected, value ?? ""); }
    public string Status { get => _status; set => SetProperty(ref _status, value); }
    public string ResponsePreview
    {
        get => _responsePreview;
        set => SetProperty(ref _responsePreview, value);
    }
    public StationUdsRead? LastExchange { get; set; }
}

/// <summary>
/// 独立工程 UDS 工作台：同一请求定义用于单次执行和连续执行。
/// ECU 真正的收发数据始终来自 HardwareConnectionService，绝不使用回放模拟现场。
/// </summary>
public partial class UdsWorkbenchWindow : Window
{
    public ObservableCollection<UdsServiceEditRow> ServiceRows { get; } = new();
    public ObservableCollection<string> TraceRows { get; } = new();

    private readonly HardwareConnectionService _hardware;
    private readonly DispatcherTimer _autosave = new() { Interval = TimeSpan.FromSeconds(4) };
    private readonly DispatcherTimer _testerPresent = new() { Interval = TimeSpan.FromMilliseconds(500) };
    private readonly List<object> _runEvidence = new();
    private CancellationTokenSource? _runCancel;
    private string? _documentPath;
    private string? _loadedSha;
    private DateTime _lastEditUtc = DateTime.UtcNow;
    private DateTimeOffset _lastRequestUtc;
    private bool _loading;
    private bool _busy;
    private bool _dirty;
    private bool _keepaliveBusy;
    private bool _sessionActive;
    private bool _closing;
    private bool _closeApproved;

    public UdsWorkbenchWindow(HardwareConnectionService hardware)
    {
        _hardware = hardware ?? throw new ArgumentNullException(nameof(hardware));
        _loading = true;
        InitializeComponent();
        DataContext = this;
        TraceList.ItemsSource = TraceRows;
        ServiceRows.CollectionChanged += (_, _) =>
        {
            MarkDirty();
            UpdateActions();
        };
        ApplySettings(new UdsToolProfile("UDS 诊断序列", "ECU",
            0x7E0, 0x7E8, 50, 5000, Transport: new UdsTransportSettings()));
        _loading = false;
        UpdateActions();
        Loaded += (_, _) =>
        {
            DesktopWindowSizing.FitToVisibleWorkspace(this);
            _autosave.Start();
            _testerPresent.Start();
        };
        _autosave.Tick += async (_, _) =>
        {
            if (!_dirty || _documentPath is null || _busy || _closing ||
                DateTime.UtcNow - _lastEditUtc < TimeSpan.FromSeconds(2)) return;
            await SaveCurrentAsync(_documentPath, silent: true);
        };
        _testerPresent.Tick += TesterPresent_Tick;
        _hardware.ConnectionChanged += StationChanged;
        _hardware.EcuCanBitrateSelectionChanged += BitrateChanged;
        Closing += ClosingGuard;
        Closed += (_, _) =>
        {
            _autosave.Stop();
            _testerPresent.Stop();
            _runCancel?.Cancel();
            _hardware.ConnectionChanged -= StationChanged;
            _hardware.EcuCanBitrateSelectionChanged -= BitrateChanged;
        };
    }

    private void StationChanged(long epoch)
    {
        if (Dispatcher.HasShutdownStarted) return;
        _ = Dispatcher.BeginInvoke(new Action(() =>
        {
            if (epoch == 0)
            {
                _sessionActive = false;
                _runCancel?.Cancel();
            }
            UpdateActions();
        }));
    }

    private void BitrateChanged(int value)
    {
        if (!Dispatcher.HasShutdownStarted)
            _ = Dispatcher.BeginInvoke(new Action(UpdateActions));
    }

    private void MarkDirty()
    {
        if (_loading) return;
        _dirty = true;
        _lastEditUtc = DateTime.UtcNow;
        SourceText.Text = (_documentPath ?? "未保存的 UDS 诊断序列") + " · 已修改";
    }

    private void ChangedSettings()
    {
        if (!_loading)
        {
            // 端点与定时参数已变，旧 ECU 会话不能继续发送自动保活。
            _sessionActive = false;
            MarkDirty();
        }
    }
    private void SettingsChanged(object sender, TextChangedEventArgs e) => ChangedSettings();
    private void SettingsSelectionChanged(object sender, SelectionChangedEventArgs e) => ChangedSettings();
    private void SettingsCheckChanged(object sender, RoutedEventArgs e) => ChangedSettings();

    private void AddRow(UdsServiceEditRow row)
    {
        row.PropertyChanged += (_, e) =>
        {
            if (e.PropertyName is nameof(UdsServiceEditRow.Name) or
                nameof(UdsServiceEditRow.RequestHex) or nameof(UdsServiceEditRow.ExpectedHex))
            {
                row.Status = "待执行";
                row.ResponsePreview = "";
                row.LastExchange = null;
                MarkDirty();
                ShowSelectedResponse();
            }
        };
        ServiceRows.Add(row);
    }

    private UdsServiceEditRow? SelectedRow => ServiceGrid.SelectedItem as UdsServiceEditRow;
    private bool FinishEdit() =>
        ServiceGrid.CommitEdit(DataGridEditingUnit.Cell, true) &&
        ServiceGrid.CommitEdit(DataGridEditingUnit.Row, true);

    private static uint ParseCanId(string source)
    {
        var text = source.Trim();
        if (text.StartsWith("0x", StringComparison.OrdinalIgnoreCase)) text = text[2..];
        if (!uint.TryParse(text, NumberStyles.AllowHexSpecifier,
                CultureInfo.InvariantCulture, out var id) || id > 0x1FFFFFFF)
            throw new InvalidDataException("请填写有效的 11/29 位十六进制 CAN ID。");
        return id;
    }

    private static int ParseInt(TextBox input, string name, int min, int max)
    {
        if (!int.TryParse(input.Text, NumberStyles.None, CultureInfo.InvariantCulture,
                out var result) || result < min || result > max)
            throw new InvalidDataException(name + " 必须为 " + min + "～" + max + "。");
        return result;
    }

    private static byte ParseHexByte(TextBox input)
    {
        var text = input.Text.Trim();
        if (text.StartsWith("0x", StringComparison.OrdinalIgnoreCase)) text = text[2..];
        if (text.Length is < 1 or > 2 ||
            !byte.TryParse(text, NumberStyles.AllowHexSpecifier,
                CultureInfo.InvariantCulture, out var value))
            throw new InvalidDataException("填充字节必须是 00～FF 的 HEX。");
        return value;
    }

    private UdsToolProfile CaptureProfile()
    {
        var dlc = FlowDlcCombo.SelectedItem is ComboBoxItem selected &&
                  selected.Content?.ToString() == "3" ? (byte)3 : (byte)8;
        var settings = new UdsTransportSettings(
            FrameTimeoutMs: ParseInt(FrameTimeoutInput, "ISO-TP 帧超时", 20, 30000),
            ReceiveBlockSize: (byte)ParseInt(BlockSizeInput, "BlockSize", 0, 255),
            ReceiveStMin: UdsTransportSettings.ParseReceiveStMin(StMinInput.Text),
            FlowControlDlc: dlc,
            PadRequestToEight: PadRequestCheck.IsChecked == true,
            PaddingByte: ParseHexByte(PaddingByteInput),
            S3ClientMs: ParseInt(S3ClientInput, "S3 Client", 100, 60000),
            S3ServerMs: ParseInt(S3ServerInput, "S3 Server", 100, 120000),
            AutoTesterPresent: AutoTesterPresentCheck.IsChecked == true,
            SuppressTesterPresentResponse: NoResponseCheck.IsChecked == true);
        settings.Validate();
        var profile = new UdsToolProfile(SequenceName.Text.Trim(),
            EcuIdentity.Text.Trim(), ParseCanId(RequestCanId.Text),
            ParseCanId(ResponseCanId.Text),
            ParseInt(P2Input, "P2", 1, 60000),
            ParseInt(P2StarInput, "P2*", 1, 120000),
            Transport: settings);
        _ = UdsToolDocumentStore.ToEndpoint(profile);
        return profile;
    }

    private UdsToolDocument CaptureDocument()
    {
        if (!FinishEdit())
            throw new InvalidDataException("请先完成当前单元格编辑。");
        var document = new UdsToolDocument(1, CaptureProfile(),
            ServiceRows.Select(r => new UdsServiceDefinition(
                r.Name.Trim(), r.RequestHex.Trim(), r.ExpectedHex.Trim())).ToList());
        UdsToolDocumentStore.Validate(document);
        return document;
    }

    private void ApplySettings(UdsToolProfile profile)
    {
        _loading = true;
        try
        {
            SequenceName.Text = profile.Name;
            EcuIdentity.Text = profile.EcuIdentity;
            RequestCanId.Text = "0x" + profile.TxId.ToString("X");
            ResponseCanId.Text = "0x" + profile.RxId.ToString("X");
            P2Input.Text = profile.P2Ms.ToString(CultureInfo.InvariantCulture);
            P2StarInput.Text = profile.P2StarMs.ToString(CultureInfo.InvariantCulture);
            var s = profile.EffectiveTransport;
            FrameTimeoutInput.Text = s.FrameTimeoutMs.ToString(CultureInfo.InvariantCulture);
            BlockSizeInput.Text = s.ReceiveBlockSize.ToString(CultureInfo.InvariantCulture);
            StMinInput.Text = UdsTransportSettings.FormatReceiveStMin(s.ReceiveStMin);
            FlowDlcCombo.SelectedIndex = s.FlowControlDlc == 3 ? 0 : 1;
            PadRequestCheck.IsChecked = s.PadRequestToEight;
            PaddingByteInput.Text = s.PaddingByte.ToString("X2");
            S3ClientInput.Text = s.S3ClientMs.ToString(CultureInfo.InvariantCulture);
            S3ServerInput.Text = s.S3ServerMs.ToString(CultureInfo.InvariantCulture);
            AutoTesterPresentCheck.IsChecked = s.AutoTesterPresent;
            NoResponseCheck.IsChecked = s.SuppressTesterPresentResponse;
        }
        finally { _loading = false; }
    }

    private bool ConfirmDiscard() =>
        !_dirty || MessageBox.Show(this, "当前诊断序列尚未保存，确定放弃修改？",
            "UDS 诊断", MessageBoxButton.YesNo, MessageBoxImage.Question) ==
            MessageBoxResult.Yes;

    private void New_Click(object sender, RoutedEventArgs e)
    {
        if (_busy || !ConfirmDiscard()) return;
        _sessionActive = false;
        _loading = true;
        try
        {
            ServiceRows.Clear();
            ApplySettings(new UdsToolProfile("UDS 诊断序列", "ECU",
                0x7E0, 0x7E8, 50, 5000, Transport: new UdsTransportSettings()));
            _documentPath = null;
            _loadedSha = null;
            _dirty = false;
            SourceText.Text = "未保存的 UDS 诊断序列";
            StatusText.Text = "新建诊断序列；添加请求后可运行或保存。";
            ShowSelectedResponse();
        }
        finally { _loading = false; }
    }

    private async void Open_Click(object sender, RoutedEventArgs e)
    {
        if (_busy || !ConfirmDiscard()) return;
        var dlg = new OpenFileDialog
        {
            Title = "打开 UDS 诊断序列",
            Filter = "UDS 序列 (*.json)|*.json",
            CheckFileExists = true
        };
        if (dlg.ShowDialog(this) != true) return;
        try
        {
            var snapshot = await UdsToolDocumentStore.LoadSnapshotAsync(dlg.FileName);
            _sessionActive = false;
            _loading = true;
            try
            {
                ServiceRows.Clear();
                ApplySettings(snapshot.Document.Profile);
                foreach (var entry in snapshot.Document.Services)
                    AddRow(new UdsServiceEditRow(entry.Name,
                        entry.RequestHex, entry.ExpectedHex));
                _documentPath = Path.GetFullPath(dlg.FileName);
                _loadedSha = snapshot.Sha256;
                _dirty = false;
                SourceText.Text = _documentPath;
                StatusText.Text = "诊断序列已打开，共 " + ServiceRows.Count + " 项。";
                if (ServiceRows.Count > 0) ServiceGrid.SelectedIndex = 0;
                ShowSelectedResponse();
            }
            finally { _loading = false; }
        }
        catch (Exception error) when (error is not OutOfMemoryException)
        {
            StatusText.Text = "打开失败，原始文件未修改：" + error.Message;
        }
    }

    private async Task<bool> SaveCurrentAsync(string destination, bool silent = false)
    {
        if (_busy) return false;
        _busy = true;
        try
        {
            var document = CaptureDocument();
            var target = Path.GetFullPath(destination);
            var creatingNew = !File.Exists(target);
            if (!creatingNew)
            {
                await using var existing = File.OpenRead(target);
                var sha = Convert.ToHexString(
                    await SHA256.HashDataAsync(existing));
                if (_loadedSha is null || !string.Equals(_documentPath, target,
                        StringComparison.OrdinalIgnoreCase) ||
                    !string.Equals(sha, _loadedSha, StringComparison.OrdinalIgnoreCase))
                    throw new IOException("目标文件已经存在或被外部修改，请另存为其他名称。");
            }
            await UdsToolDocumentStore.SaveAsync(target, document,
                expectedSha256: creatingNew ? null : _loadedSha,
                requireNew: creatingNew);
            var snapshot = await UdsToolDocumentStore.LoadSnapshotAsync(target);
            _loadedSha = snapshot.Sha256;
            _documentPath = target;
            _dirty = false;
            SourceText.Text = target;
            StatusText.Text = "诊断序列已保存：" + document.Services.Count + " 条请求。";
            return true;
        }
        catch (Exception error) when (error is not OutOfMemoryException)
        {
            StatusText.Text = (silent ? "自动保存失败：" : "保存失败：") + error.Message;
            return false;
        }
        finally { _busy = false; UpdateActions(); }
    }

    private async void Save_Click(object sender, RoutedEventArgs e)
    {
        if (_busy) return;
        if (_documentPath is null) await SaveAsAsync();
        else await SaveCurrentAsync(_documentPath);
    }

    private async void SaveAs_Click(object sender, RoutedEventArgs e) => await SaveAsAsync();

    private async Task SaveAsAsync()
    {
        if (_busy) return;
        var dlg = new SaveFileDialog
        {
            Title = "保存 UDS 诊断序列",
            Filter = "UDS 序列 (*.json)|*.json",
            FileName = "诊断序列.uds.json",
            AddExtension = true,
            OverwritePrompt = false
        };
        if (dlg.ShowDialog(this) == true) await SaveCurrentAsync(dlg.FileName);
    }

    private void Add_Click(object sender, RoutedEventArgs e)
    {
        if (_busy || !FinishEdit()) return;
        var n = ServiceRows.Count + 1;
        var name = "请求 " + n.ToString("D2", CultureInfo.InvariantCulture);
        while (ServiceRows.Any(x => x.Name == name))
            name = "请求 " + (++n).ToString("D2", CultureInfo.InvariantCulture);
        var row = new UdsServiceEditRow(name, "", "");
        AddRow(row);
        ServiceGrid.SelectedItem = row;
        ServiceGrid.ScrollIntoView(row);
        ServiceGrid.CurrentCell = new DataGridCellInfo(row, ServiceGrid.Columns[1]);
        ServiceGrid.BeginEdit();
        StatusText.Text = "在列表中直接编辑请求 PDU；可连续运行全部请求。";
    }

    private void Copy_Click(object sender, RoutedEventArgs e)
    {
        if (_busy || !FinishEdit() || SelectedRow is not { } row) return;
        var copy = new UdsServiceEditRow(row.Name + " 副本", row.RequestHex, row.ExpectedHex);
        AddRow(copy);
        ServiceRows.Move(ServiceRows.IndexOf(copy), ServiceRows.IndexOf(row) + 1);
        ServiceGrid.SelectedItem = copy;
    }

    private void Up_Click(object sender, RoutedEventArgs e) => Move(-1);
    private void Down_Click(object sender, RoutedEventArgs e) => Move(1);
    private void Move(int delta)
    {
        if (_busy || !FinishEdit() || SelectedRow is not { } row) return;
        var index = ServiceRows.IndexOf(row);
        if (index + delta < 0 || index + delta >= ServiceRows.Count) return;
        ServiceRows.Move(index, index + delta);
        ServiceGrid.SelectedItem = row;
    }

    private void Delete_Click(object sender, RoutedEventArgs e)
    {
        if (_busy || SelectedRow is not { } row) return;
        ServiceRows.Remove(row);
        ShowSelectedResponse();
    }

    private void Selected_Changed(object sender, SelectionChangedEventArgs e)
    {
        if (ResponseHexView is not null)
        {
            ShowSelectedResponse();
            UpdateActions();
        }
    }

    private static string HexDump(IEnumerable<byte> source)
    {
        var bytes = source.ToArray();
        if (bytes.Length == 0) return "未取得 ECU 响应";
        var text = new StringBuilder();
        for (var i = 0; i < bytes.Length; i += 8)
        {
            text.Append(i.ToString("X4", CultureInfo.InvariantCulture));
            text.Append("  ");
            text.AppendLine(UdsHex.Format(bytes.Skip(i).Take(8)));
        }
        return text.ToString();
    }

    // Binary service headers are kept in HEX. ASCII only renders
    // printable characters; all other response bytes become dots.
    private static string AsciiDump(IEnumerable<byte> source)
    {
        var text = new StringBuilder();
        foreach (var value in source)
            text.Append(value is >= 0x20 and <= 0x7E ? (char)value : '.');
        return text.ToString();
    }

    private void ShowSelectedResponse()
    {
        var row = SelectedRow;
        if (row is null)
        {
            SelectedStatusText.Text = "选择一条诊断请求";
            RequestHexView.Text = "";
            ResponseMetaText.Text = "";
            ResponseHexView.Text = "尚无 ECU 响应";
            ResponseAsciiView.Text = "";
            return;
        }
        SelectedStatusText.Text = row.Name + " · " + row.Status;
        RequestHexView.Text = "请求　" + row.RequestHex;
        if (row.LastExchange is { } item)
        {
            ResponseMetaText.Text = "响应 " + item.Exchange.ResponsePdu.Length +
                " 字节 · " + item.ElapsedMilliseconds + " ms" +
                (item.Exchange.NegativeResponseCode is { } nrc
                    ? " · NRC 0x" + nrc.ToString("X2") : "");
            ResponseHexView.Text = HexDump(item.Exchange.ResponsePdu);
            ResponseAsciiView.Text = AsciiDump(item.Exchange.ResponsePdu);
        }
        else
        {
            ResponseMetaText.Text = "";
            ResponseHexView.Text = row.ResponsePreview.Length == 0
                ? "尚无 ECU 响应" : row.ResponsePreview;
            ResponseAsciiView.Text = "";
        }
    }

    private void CopyResponse_Click(object sender, RoutedEventArgs e)
    {
        if (SelectedRow?.LastExchange is not { } exchange ||
            exchange.Exchange.ResponsePdu.IsDefaultOrEmpty)
        {
            StatusText.Text = "选中请求还没有可复制的实际响应数据。";
            return;
        }
        try
        {
            Clipboard.SetText(UdsHex.Format(exchange.Exchange.ResponsePdu));
            StatusText.Text = "已复制 ECU 完整响应 HEX。";
        }
        catch (Exception error) when (error is not OutOfMemoryException)
        {
            StatusText.Text = "无法复制响应数据：" + error.Message;
        }
    }

    private void UpdateActions()
    {
        if (RunAllBtn is null) return;
        var connected = _hardware.IsConnected && _hardware.IsEcuCanBitrateApplied;
        RunAllBtn.IsEnabled = !_busy && !_keepaliveBusy && connected && ServiceRows.Count > 0;
        RunSelectedBtn.IsEnabled = !_busy && !_keepaliveBusy && connected &&
            SelectedRow is not null;
        StopBtn.IsEnabled = _runCancel is not null;
        ExportBtn.IsEnabled = _runEvidence.Count > 0 && !_busy;
        ServiceGrid.IsReadOnly = _busy;
        // One hardware configuration is captured per real request sequence.
        // Editing endpoints mid-request or while TesterPresent is on the
        // wire would display settings that were never actually applied.
        SettingsExpander.IsEnabled = !_busy && !_keepaliveBusy && !_closing;
        // Connection refresh is not allowed to erase a save failure, NRC
        // explanation or the outcome of a just-finished real sequence.
        const string disconnected = "连接主控并确认 ECU CAN 波特率后，可执行真实 UDS 请求。";
        if (connected && StatusText.Text == disconnected)
            StatusText.Text = "已连接主控，可执行诊断请求。";
        else if (!connected && !_busy &&
            (string.IsNullOrWhiteSpace(StatusText.Text) ||
             StatusText.Text is "编辑请求并运行，查看 ECU 响应。" or
                "已连接主控，可执行诊断请求。"))
            StatusText.Text = disconnected;
    }

    private void RunAll_Click(object sender, RoutedEventArgs e) => _ = RunAsync(false);
    private void RunSelected_Click(object sender, RoutedEventArgs e) => _ = RunAsync(true);

    private async Task RunAsync(bool selectedOnly)
    {
        if (_busy || !FinishEdit() || !(_hardware.IsConnected &&
            _hardware.IsEcuCanBitrateApplied)) return;
        var running = (selectedOnly
            ? ServiceRows.Where(r => ReferenceEquals(r, SelectedRow))
            : ServiceRows).ToArray();
        if (running.Length == 0) return;
        UdsToolProfile profile;
        byte[][] payloads;
        try
        {
            // 单项运行只检查选中项，其他尚在编辑中的请求不会妨碍调试。
            profile = CaptureProfile();
            var selectedDocument = new UdsToolDocument(1, profile,
                running.Select(r => new UdsServiceDefinition(r.Name.Trim(),
                    r.RequestHex.Trim(), r.ExpectedHex.Trim())).ToList());
            UdsToolDocumentStore.Validate(selectedDocument);
            payloads = running.Select(r => UdsHex.Parse(r.RequestHex)).ToArray();
        }
        catch (Exception error) when (error is not OutOfMemoryException)
        {
            StatusText.Text = "请求或通信参数不正确：" + error.Message;
            return;
        }
        var catalog = new UdsServiceCatalog();
        if (payloads.Any(p => p[0] is 0x34 or 0x35 or 0x36 or 0x37 or 0x38 or 0x3D))
        {
            StatusText.Text = "固件下载/上传/传输相关服务使用独立 FLASH 工具。";
            return;
        }
        // 进入会话与会话保持是常规诊断操作，不要每次运行都额外弹授权。
        // 清 DTC、写 DID、执行例程等有实体副作用的操作整组确认一次。
        var mayChangeEcu = payloads.Any(p =>
            catalog.GetRiskLevel(p[0]) is UdsRiskLevel.StateChanging or UdsRiskLevel.Programming);
        if (mayChangeEcu && MessageBox.Show(this,
            "序列包含会话切换、写入、例程或其他改变 ECU 状态的诊断服务。\n" +
            "确认在当前真实 ECU 上执行选中的 " + running.Length + " 条请求？",
            "执行真实 UDS 诊断", MessageBoxButton.YesNo, MessageBoxImage.Warning) !=
            MessageBoxResult.Yes) return;

        if (_keepaliveBusy)
        {
            StatusText.Text = "正在进行会话维持，稍后可重新运行。";
            return;
        }
        _busy = true;
        _runCancel = new CancellationTokenSource();
        foreach (var row in running)
        {
            row.Status = "等待";
            row.ResponsePreview = "";
            row.LastExchange = null;
        }
        TraceRows.Add("--- " + DateTimeOffset.Now.ToString("HH:mm:ss") +
            " 开始真实诊断 · " + running.Length + " 项 ---");
        UpdateActions();
        var cancelled = false;
        try
        {
            var completed = await _hardware.ExecuteUdsSequenceAsync(profile, payloads,
                async update =>
                {
                    if (Dispatcher.HasShutdownStarted) return;
                    if (!Dispatcher.CheckAccess())
                        await Dispatcher.InvokeAsync(() => DisplayUpdate(running[update.Index],
                            payloads[update.Index], update));
                    else
                        DisplayUpdate(running[update.Index], payloads[update.Index], update);
                }, _runCancel.Token);
            var firstFailed = running.FirstOrDefault(row =>
                row.Status is "通信失败" or "未确认 / 超时" ||
                row.Status.StartsWith("NRC ", StringComparison.Ordinal));
            StatusText.Text = firstFailed is not null
                ? "诊断在“" + firstFailed.Name + "”处停止；原因见当前行和收发记录。"
                : "本次交互结束：" + completed.Count + " 项，实际响应见列表与记录。";
        }
        catch (OperationCanceledException)
        {
            cancelled = true;
            StatusText.Text = "诊断已停止，后续请求没有发送。";
        }
        catch (Exception error) when (error is not OutOfMemoryException)
        {
            StatusText.Text = "诊断没有完成：" + error.Message;
        }
        finally
        {
            // The sequence may have ended early, or cancellation may have
            // interrupted a request without a final ECU response. Never
            // leave rows marked "执行中" after the transport has returned,
            // and never fabricate an ECU reply for unsent requests.
            cancelled |= _runCancel?.IsCancellationRequested == true;
            foreach (var row in running)
            {
                if (row.Status == "等待") row.Status = "未执行";
                else if (row.Status == "执行中")
                    row.Status = cancelled ? "已停止" : "通信失败";
            }
            ShowSelectedResponse();
            _runCancel?.Dispose();
            _runCancel = null;
            _busy = false;
            UpdateActions();
        }
    }

    private void DisplayUpdate(UdsServiceEditRow row, byte[] request,
        StationUdsStepUpdate update)
    {
        if (update.Running)
        {
            row.Status = "执行中";
            ServiceGrid.SelectedItem = row;
            ServiceGrid.ScrollIntoView(row);
            StatusText.Text = "正在发送 " + UdsHex.Format(request);
            return;
        }
        if (update.Result is { } item)
        {
            row.LastExchange = item;
            var exchange = item.Exchange;
            row.ResponsePreview = UdsHex.Format(exchange.ResponsePdu);
            row.Status = exchange.Outcome switch
            {
                Outcome.Accepted => "正响应",
                Outcome.Rejected => "NRC " +
                    (exchange.NegativeResponseCode?.ToString("X2") ?? "??"),
                _ when request is [0x3E, 0x80] => "已发送（免正响应）",
                _ => "未确认 / 超时"
            };
            _lastRequestUtc = DateTimeOffset.UtcNow;
            if (exchange.Outcome == Outcome.Accepted && request.Length >= 2 &&
                request[0] == 0x10)
                _sessionActive = (request[1] & 0x7F) != 1;
            if ((request[0] == 0x11 && exchange.Outcome == Outcome.Accepted) ||
                (request[0] == 0x10 && exchange.Outcome != Outcome.Accepted))
                _sessionActive = false;
            TraceRows.Add("请求　" + row.Name + " · " + UdsHex.Format(request));
            TraceRows.Add("响应　" + (row.ResponsePreview.Length == 0
                ? "无正响应数据" : row.ResponsePreview) + " · " + row.Status);
            foreach (var frame in item.CanFrames)
                TraceRows.Add(frame);
            _runEvidence.Add(new
            {
                TimeUtc = item.StartedUtc,
                Name = row.Name, Status = row.Status,
                RequestHex = UdsHex.Format(request),
                ResponseHex = row.ResponsePreview,
                item.ElapsedMilliseconds, item.Error,
                item.StationEpoch, CanFrames = item.CanFrames
            });
        }
        else
        {
            row.Status = update.Error is "已停止" ? "已停止" : "通信失败";
            TraceRows.Add(row.Name + " · " + row.Status + " · " + update.Error);
            _sessionActive = false;
        }
        ShowSelectedResponse();
        if (TraceRows.Count > 0) TraceList.ScrollIntoView(TraceRows[^1]);
    }

    private void Stop_Click(object sender, RoutedEventArgs e)
    {
        _sessionActive = false;
        _runCancel?.Cancel();
        StatusText.Text = "正在取消当前请求和后续诊断操作。";
    }

    private async void TesterPresent_Tick(object? sender, EventArgs e)
    {
        if (_busy || _keepaliveBusy || !_sessionActive || _closing ||
            !_hardware.IsConnected || !_hardware.IsEcuCanBitrateApplied) return;
        UdsToolProfile profile;
        try { profile = CaptureProfile(); }
        catch { _sessionActive = false; return; }
        var settings = profile.EffectiveTransport;
        if (!settings.AutoTesterPresent ||
            DateTimeOffset.UtcNow - _lastRequestUtc <
            TimeSpan.FromMilliseconds(settings.S3ClientMs)) return;
        _keepaliveBusy = true;
        UpdateActions();
        try
        {
            byte[] request = settings.SuppressTesterPresentResponse
                ? [0x3E, 0x80] : [0x3E, 0x00];
            var result = await _hardware.ExecuteUdsRequestAsync(profile, request);
            if (!settings.SuppressTesterPresentResponse &&
                result.Exchange.Outcome != Outcome.Accepted)
                throw new IOException("TesterPresent 未获得有效正响应。");
            _lastRequestUtc = DateTimeOffset.UtcNow;
            TraceRows.Add("TesterPresent TX　" + UdsHex.Format(request) +
                (settings.SuppressTesterPresentResponse
                    ? " · 已发送（不要求正响应）" : " · 正响应"));
            foreach (var frame in result.CanFrames) TraceRows.Add(frame);
        }
        catch (Exception error) when (error is not OutOfMemoryException)
        {
            _sessionActive = false;
            StatusText.Text = "会话保持已停止：" + error.Message;
        }
        finally
        {
            _keepaliveBusy = false;
            UpdateActions();
        }
    }

    private async void Export_Click(object sender, RoutedEventArgs e)
    {
        if (_busy || _runEvidence.Count == 0) return;
        var dlg = new SaveFileDialog
        {
            Title = "导出真实 UDS 收发记录",
            Filter = "诊断记录 (*.json)|*.json",
            FileName = "UDS_" + DateTime.Now.ToString("yyyyMMdd_HHmmss") + ".json",
            AddExtension = true,
            OverwritePrompt = false
        };
        if (dlg.ShowDialog(this) != true) return;
        try
        {
            var target = Path.GetFullPath(dlg.FileName);
            if (File.Exists(target))
                throw new IOException("同名记录已存在，请另选文件名。");
            var bytes = JsonSerializer.SerializeToUtf8Bytes(new
            {
                Kind = "ENGINEERING_UDS_NOT_PRODUCTION_RESULT",
                ExportedUtc = DateTimeOffset.UtcNow,
                Records = _runEvidence
            }, new JsonSerializerOptions { WriteIndented = true });
            var temp = target + "." + Guid.NewGuid().ToString("N") + ".tmp";
            try
            {
                await File.WriteAllBytesAsync(temp, bytes);
                File.Move(temp, target, overwrite: false);
            }
            finally { if (File.Exists(temp)) File.Delete(temp); }
            StatusText.Text = "诊断记录已导出：" + target;
        }
        catch (Exception error) when (error is not OutOfMemoryException)
        {
            StatusText.Text = "记录导出失败：" + error.Message;
        }
    }

    private void Workbench_PreviewKeyDown(object sender, KeyEventArgs e)
    {
        if (_busy && e.Key == Key.Escape)
        {
            Stop_Click(sender, new RoutedEventArgs());
            e.Handled = true;
            return;
        }
        if (_busy) return;
        if (Keyboard.Modifiers == (ModifierKeys.Control | ModifierKeys.Shift) &&
            e.Key == Key.S)
        {
            SaveAs_Click(sender, new RoutedEventArgs());
            e.Handled = true;
            return;
        }
        if (Keyboard.Modifiers == ModifierKeys.Control)
        {
            switch (e.Key)
            {
                case Key.S: Save_Click(sender, new RoutedEventArgs()); e.Handled = true; break;
                case Key.O: Open_Click(sender, new RoutedEventArgs()); e.Handled = true; break;
                case Key.N: New_Click(sender, new RoutedEventArgs()); e.Handled = true; break;
                case Key.Enter: RunSelected_Click(sender, new RoutedEventArgs()); e.Handled = true; break;
            }
        }
        else if (Keyboard.Modifiers == ModifierKeys.None && e.Key == Key.F5)
        {
            RunAll_Click(sender, new RoutedEventArgs());
            e.Handled = true;
        }
        else if (ServiceGrid.IsKeyboardFocusWithin && e.OriginalSource is not TextBoxBase)
        {
            if (e.Key == Key.Insert) { Add_Click(sender, new RoutedEventArgs()); e.Handled = true; }
            if (e.Key == Key.Delete) { Delete_Click(sender, new RoutedEventArgs()); e.Handled = true; }
        }
    }

    public async Task<bool> PrepareForParentShutdownAsync()
    {
        _sessionActive = false;
        _runCancel?.Cancel();
        // Cancelling a request does not prove USB ownership was released.
        // A concurrent TesterPresent exchange uses the SAME real CAN/UDS
        // transport; keep the tool alive until that exchange actually ends.
        if (_busy || _keepaliveBusy)
        {
            StatusText.Text = "诊断请求、会话维持或保存仍在收尾，请完成后再关闭。";
            return false;
        }

        var canClose = _dirty && _documentPath is not null
            ? await SaveCurrentAsync(_documentPath, silent: true)
            : ConfirmDiscard();
        if (!canClose) return false;

        // The parent explicitly prepares every owned editor BEFORE tearing down
        // the hardware. A successful prepare must close this window too, rather
        // than leaving a second async Closing event to race owner shutdown.
        _closeApproved = true;
        if (IsVisible) Close();
        return true;
    }

    private void ClosingGuard(object? sender, CancelEventArgs e)
    {
        if (_closeApproved) return;
        e.Cancel = true;
        if (_closing) return;
        _closing = true;
        _ = Dispatcher.BeginInvoke(new Action(() => _ = FinishCloseAsync()),
            System.Windows.Threading.DispatcherPriority.Background);
    }

    private async Task FinishCloseAsync()
    {
        try
        {
            await PrepareForParentShutdownAsync();
        }
        catch (Exception error) when (error is not OutOfMemoryException)
        {
            _closeApproved = false;
            AutoTest.Desktop.Diagnostics.UiExceptionReporter.Record(
                "UDS workbench close", error);
            StatusText.Text = "UDS 窗口收尾失败：" + error.Message;
        }
        finally
        {
            _closing = false;
            // A blocked close must restore editing once the physical
            // request finishes; it is not a permanent disabled state.
            UpdateActions();
        }
    }
}
