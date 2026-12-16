using System.Diagnostics;
using System.IO;
using Microsoft.Win32;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using AutoTest.Records.Operator;

namespace AutoTest.Desktop.Shell;

/// <summary>
/// The operator searches one real Inspection per ECU attempt, never a pile of
/// unrelated TEST child runs or hand-selected SQLite databases. Drill-down to
/// the existing TEST record explorer is optional and keeps the parent identity.
/// </summary>
public partial class ProductionInspectionHistoryWindow : Window
{
    private ProductionInspectionArchive.InspectionHistoryEntry? _selected;
    private bool _busy;
    private bool _refreshRequested;
    private bool _openingReport;
    private bool _exportingArchive;

    public ProductionInspectionHistoryWindow()
    {
        InitializeComponent();
    }

    private async void Window_Loaded(object sender, RoutedEventArgs e)
    {
        DesktopWindowSizing.FitToVisibleWorkspace(this);
        await RefreshAsync();
    }

    private async void Query_Click(object sender, RoutedEventArgs e) =>
        await RefreshAsync();

    private async void StorageFolder_Click(object sender, RoutedEventArgs e)
    {
        try
        {
            if (new InspectionStorageSettingsWindow { Owner = this }.ShowDialog() == true)
                await RefreshAsync();
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException
            or InvalidDataException or ArgumentException)
        {
            StatusText.Text = "保存位置不可用：" + error.Message;
        }
    }

    private async void All_Click(object sender, RoutedEventArgs e)
    {
        DutFilter.Text = "";
        await RefreshAsync();
    }

    private async void DutFilter_KeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key != Key.Enter) return;
        e.Handled = true;
        await RefreshAsync();
    }

    private async Task RefreshAsync()
    {
        if (_busy)
        {
            // A new search or storage-location change during ZIP verification
            // must not be discarded. Keep one latest request, not overlapping
            // expensive archive scans or stale results on the operator screen.
            _refreshRequested = true;
            return;
        }
        _busy = true;
        try
        {
            do
            {
                _refreshRequested = false;
                var filter = DutFilter.Text;
                StatusText.Text = "正在核查正式检测归档…";
                try
                {
                    var data = await Task.Run(() =>
                        ProductionInspectionArchive.ReadHistory(filter, 500));
                    // A newer query is queued: never display this stale result.
                    if (_refreshRequested) continue;
                    var previous = _selected?.InspectionId;
                    InspectionGrid.ItemsSource = data;
                    var passed = data.Count(x => x.Result == "PASS");
                    var failed = data.Count(x => x.Result == "FAIL");
                    var other = data.Count - passed - failed;
                    StatusText.Text = "检测 " + data.Count + " 次 · PASS " + passed +
                        " · FAIL " + failed + (other == 0 ? "" :
                            " · 未结案/异常 " + other) +
                        "。每行对应一次实体检测，复检独立记录；最多显示最近 500 次。";
                    var restore = data.FirstOrDefault(x => x.InspectionId == previous)
                        ?? data.FirstOrDefault();
                    InspectionGrid.SelectedItem = restore;
                    if (restore is not null) InspectionGrid.ScrollIntoView(restore);
                    if (restore is null) ShowSelection(null);
                }
                catch (Exception error) when (error is IOException or UnauthorizedAccessException or
                    InvalidDataException or ArgumentException)
                {
                    if (_refreshRequested) continue;
                    StatusText.Text = "读取正式检测历史失败：" + error.Message;
                    InspectionGrid.ItemsSource = null;
                    ShowSelection(null);
                }
            } while (_refreshRequested);
        }
        finally { _busy = false; }
    }

    private void InspectionGrid_SelectionChanged(
        object sender, SelectionChangedEventArgs e) =>
        ShowSelection(InspectionGrid.SelectedItem as
            ProductionInspectionArchive.InspectionHistoryEntry);

    private void ShowSelection(ProductionInspectionArchive.InspectionHistoryEntry? row)
    {
        _selected = row;
        SelectedDut.Text = row?.DutSerial ?? "请选择左侧检测记录";
        SelectedResult.Text = row?.Result ?? "—";
        SelectedResult.Foreground = new System.Windows.Media.SolidColorBrush(
            row?.Result == "PASS"
                ? System.Windows.Media.Color.FromRgb(31, 125, 78)
                : row?.Result == "FAIL"
                    ? System.Windows.Media.Color.FromRgb(176, 48, 48)
                    : System.Windows.Media.Color.FromRgb(80, 102, 120));
        SelectedProject.Text = "工程：" +
            (string.IsNullOrWhiteSpace(row?.ProjectName) ? "未记录" : row.ProjectName);
        SelectedFlash.Text = "烧录：" + (row?.FlashState ?? "—");
        SelectedStart.Text = "启动方式：" + (row?.StartSourceLabel ?? "—");
        SelectedError.Text = row?.ErrorLabel ?? "—";
        SelectedStopPosition.Text = "发生位置：" + (row?.InterruptionStage ?? "");
        SelectedStopPosition.Visibility =
            !string.IsNullOrWhiteSpace(row?.InterruptionStage)
                ? Visibility.Visible : Visibility.Collapsed;
        SelectedStationDisposition.Text = "工位收尾：" + (row?.StationDisposition ?? "");
        SelectedStationDisposition.Visibility =
            !string.IsNullOrWhiteSpace(row?.StationDisposition)
                ? Visibility.Visible : Visibility.Collapsed;
        EvidenceStatusText.Text = row is null ? "选择记录查看归档状态" :
            row.EvidenceArchivePath is not null ? "完整检测档案已归档，可导出。" :
            row.HasCertifiedReport ? "检测报告已保存，完整检测档案不可导出。" :
            "本次检测没有通过正式归档校验，不可作为放行依据。";
        CaseGrid.ItemsSource = row?.Cases;
        OpenReceiptButton.IsEnabled = row is not null &&
            File.Exists(row.ReceiptPath);
        OpenRecordFolderButton.IsEnabled = row is not null &&
            Directory.Exists(Path.GetDirectoryName(row.ReceiptPath));
        ExportArchiveButton.IsEnabled = !_exportingArchive &&
            row?.EvidenceArchivePath is { } archive &&
            File.Exists(archive);
        OpenReportButton.IsEnabled = !_openingReport &&
            row is { HasCertifiedReport: true } &&
            File.Exists(row.ReportPath);
        OpenEvidenceButton.IsEnabled = row?.Cases.Any(x =>
            !string.IsNullOrWhiteSpace(x.RunId)) == true &&
            LocateCaseEvidenceRoot(row) is not null;
    }

    private static void OpenDocument(string file)
    {
        Process.Start(new ProcessStartInfo(file) { UseShellExecute = true });
    }

    private async void OpenReport_Click(object sender, RoutedEventArgs e)
    {
        if (_openingReport || _selected is not { HasCertifiedReport: true } selected) return;
        _openingReport = true;
        OpenReportButton.IsEnabled = false;
        try
        {
            // SHA-256 verification may walk large, multi-year inspection ZIPs.
            // Do it off the WPF dispatcher, but always recheck the actual
            // immutable terminal marker before opening the report.
            var latest = await Task.Run(() =>
                ProductionInspectionArchive.ReadHistory(
                    selected.DutSerial, 500).FirstOrDefault(x =>
                        x.InspectionId == selected.InspectionId));
            if (_selected?.InspectionId != selected.InspectionId) return;
            if (latest is not { HasCertifiedReport: true } ||
                string.IsNullOrWhiteSpace(latest.ReportPath) ||
                !File.Exists(latest.ReportPath))
                throw new InvalidDataException(
                    "报告不再通过正式检测归档校验；不可作为生产放行记录。");
            OpenDocument(latest.ReportPath);
        }
        catch (Exception error) when (error is IOException or
            InvalidDataException or System.ComponentModel.Win32Exception)
        {
            MessageBox.Show(this, error.Message, "打开报告失败",
                MessageBoxButton.OK, MessageBoxImage.Warning);
        }
        finally
        {
            _openingReport = false;
            OpenReportButton.IsEnabled =
                _selected is { HasCertifiedReport: true } row &&
                File.Exists(row.ReportPath);
        }
    }

    private void OpenReceipt_Click(object sender, RoutedEventArgs e)
    {
        if (_selected is not { } selected) return;
        try
        {
            if (!File.Exists(selected.ReceiptPath))
                throw new FileNotFoundException("本次原始记录已不存在。");
            OpenDocument(selected.ReceiptPath);
        }
        catch (Exception error) when (error is IOException or
            System.ComponentModel.Win32Exception)
        {
            MessageBox.Show(this, error.Message, "打开原始记录失败",
                MessageBoxButton.OK, MessageBoxImage.Warning);
        }
    }

    private void OpenRecordFolder_Click(object sender, RoutedEventArgs e)
    {
        if (_selected is not { } selected) return;
        try
        {
            var folder = Path.GetDirectoryName(selected.ReceiptPath);
            if (string.IsNullOrEmpty(folder) || !Directory.Exists(folder))
                throw new DirectoryNotFoundException("本次检测文件夹已不存在。");
            Process.Start(new ProcessStartInfo(folder) { UseShellExecute = true });
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException
            or System.ComponentModel.Win32Exception)
        {
            MessageBox.Show(this, error.Message, "无法打开检测文件夹",
                MessageBoxButton.OK, MessageBoxImage.Warning);
        }
    }

    private async void ExportArchive_Click(object sender, RoutedEventArgs e)
    {
        if (_exportingArchive || _selected is not { } selected) return;
        _exportingArchive = true;
        ExportArchiveButton.IsEnabled = false;
        try
        {
            // Always recheck the committed parent marker and ZIP digest before export.
            var latest = await Task.Run(() =>
                ProductionInspectionArchive.ReadHistory(
                    selected.DutSerial, 500).FirstOrDefault(x =>
                        x.InspectionId == selected.InspectionId));
            if (_selected?.InspectionId != selected.InspectionId) return;
            if (latest?.EvidenceArchivePath is not { } source ||
                latest.EvidenceArchiveSha256 is not { } verifiedSha || !File.Exists(source))
                throw new InvalidDataException("本次完整检测档案不存在或未通过校验。");
            var dialog = new SaveFileDialog
            {
                Title = "导出本台 ECU 完整检测档案",
                InitialDirectory = InspectionOutputStorage.GetRoot(),
                Filter = "检测档案 (*.zip)|*.zip",
                FileName = selected.InspectionId.ToString("N") + ".zip",
                AddExtension = true,
                OverwritePrompt = true
            };
            if (dialog.ShowDialog(this) != true) return;
            if (string.Equals(Path.GetFullPath(dialog.FileName), Path.GetFullPath(source),
                    StringComparison.OrdinalIgnoreCase))
                return;
            var destination = dialog.FileName;
            await Task.Run(() =>
                ProductionInspectionArchive.CopyArchiveWithHashCheck(
                    source, destination, verifiedSha));
            StatusText.Text = "检测档案已导出：" + destination;
        }
        catch (Exception error) when (error is IOException or InvalidDataException or
            UnauthorizedAccessException or System.Security.Cryptography.CryptographicException)
        {
            MessageBox.Show(this, error.Message, "检测档案导出失败",
                MessageBoxButton.OK, MessageBoxImage.Warning);
        }
        finally
        {
            _exportingArchive = false;
            ExportArchiveButton.IsEnabled = _selected?.EvidenceArchivePath is { } path &&
                File.Exists(path);
        }
    }

    // A production Inspection lives at <selected root>/inspections/<day>/<run>.json.
    // Its TEST/SQLite is at the SAME pinned inspections root, NOT inside
    // the authored ECU engineering project. The case IDs still limit which
    // child facts the record window may show. Existing project-local stores
    // remain a read-only historical fallback, never a new write destination.
    private static string? LocateCaseEvidenceRoot(
        ProductionInspectionArchive.InspectionHistoryEntry? row)
    {
        if (row is null) return null;
        var dayFolder = Path.GetDirectoryName(row.ReceiptPath);
        var captureRoot = dayFolder is null ? null : Path.GetDirectoryName(dayFolder);
        if (!string.IsNullOrWhiteSpace(captureRoot) &&
            File.Exists(Path.Combine(captureRoot,
                "test-records", "r1-records.sqlite")))
            return captureRoot;
        var authoredRoot = Path.GetDirectoryName(row.ProjectPath);
        return !string.IsNullOrWhiteSpace(authoredRoot) &&
            File.Exists(Path.Combine(authoredRoot,
                "test-records", "r1-records.sqlite"))
            ? authoredRoot : null;
    }

    private void OpenEvidence_Click(object sender, RoutedEventArgs e)
    {
        if (_selected is not { } selected) return;
        var evidenceRoot = LocateCaseEvidenceRoot(selected);
        if (evidenceRoot is null)
        {
            MessageBox.Show(this, "本次用例数据库尚不可用；单台报告和工位事件仍可查看。",
                "步骤证据", MessageBoxButton.OK, MessageBoxImage.Information);
            return;
        }
        new RecordHistoryWindow(evidenceRoot, selected.DutSerial,
            selected.Cases.Select(x => x.RunId)
                .Where(x => !string.IsNullOrWhiteSpace(x)).ToArray())
        { Owner = this }.Show();
    }
}
