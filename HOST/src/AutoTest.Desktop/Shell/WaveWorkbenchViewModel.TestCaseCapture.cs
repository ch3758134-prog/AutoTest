using System.Collections.ObjectModel;
using System.IO;
using AutoTest.Core;
using AutoTest.Desktop.Projects;
using AutoTest.Testing.Authoring;
using Prism.Commands;

namespace AutoTest.Desktop.Shell;

/// <summary>A selection of an existing TEST invocation; not another stimulus model.</summary>
public sealed record WaveTestCaseChoice(Guid InvocationId, string DisplayName,
    string ContentSha256, TestDocument Program);

public sealed partial class WaveWorkbenchViewModel
{
    public ObservableCollection<WaveTestCaseChoice> TestCaseChoices { get; } = new();
    private WaveTestCaseChoice? _selectedTestCase;
    public WaveTestCaseChoice? SelectedTestCase
    {
        get => _selectedTestCase;
        set
        {
            if (SetProperty(ref _selectedTestCase, value))
                ClearPreparedTestCase();
        }
    }
    private string _testRunApproval = "";
    public string TestRunApproval
    {
        get => _testRunApproval;
        private set => SetProperty(ref _testRunApproval, value);
    }
    private string _testRunConfirmation = "";
    public string TestRunConfirmation
    {
        get => _testRunConfirmation;
        set
        {
            if (SetProperty(ref _testRunConfirmation, value))
                RunTestCaptureCommand?.RaiseCanExecuteChanged();
        }
    }
    private string _testCaptureStatus = "选择用例及观察信号，准备后执行。";
    public string TestCaptureStatus
    {
        get => _testCaptureStatus;
        private set => SetProperty(ref _testCaptureStatus, value);
    }

    private bool _testCaptureActive;
    private TestDocument? _frozenCaptureCase;
    private Guid _frozenCaptureInvocation;
    private string? _frozenCaptureSourceSha;
    private string? _frozenCaptureProject;
    private string? _frozenCaptureFingerprint;
    private long _frozenCaptureEpoch;
    public DelegateCommand ReloadTestCasesCommand { get; private set; } = null!;
    public DelegateCommand PrepareTestCaptureCommand { get; private set; } = null!;
    public DelegateCommand RunTestCaptureCommand { get; private set; } = null!;
    public DelegateCommand StopTestCaptureCommand { get; private set; } = null!;

    private void InitializeTestCaseCapture()
    {
        ReloadTestCasesCommand = new DelegateCommand(
            async () => await RefreshTestCasesAsync(), () => !_closed && !_testCaptureActive);
        PrepareTestCaptureCommand = new DelegateCommand(PrepareTestCapture, CanPrepareTestCapture);
        RunTestCaptureCommand = new DelegateCommand(
            async () => await RunTestCaptureAsync(), CanRunTestCapture);
        StopTestCaptureCommand = new DelegateCommand(() =>
        {
            _realTest.RequestStop();
            TestCaptureStatus = "正在停止 TEST，采集证据会在执行结束后归档。";
        }, () => _testCaptureActive);
        _ = RefreshTestCasesAsync();
    }

    private bool CanPrepareTestCapture() =>
        !_closed && !_testCaptureActive && !IsCapturing && !_realTest.IsRunning &&
        !IsIndependentArchive && _hardware.IsConnected && Tracks.Count > 0 &&
        SelectedTestCase is not null;

    private bool CanRunTestCapture() =>
        CanPrepareTestCapture() && _frozenCaptureCase is not null &&
        SelectedTestCase?.InvocationId == _frozenCaptureInvocation &&
        _hardware.CurrentStationEpoch == _frozenCaptureEpoch &&
        string.Equals(TestRunConfirmation, TestRunApproval, StringComparison.Ordinal);

    private void RefreshTestCaptureCommands()
    {
        ReloadTestCasesCommand?.RaiseCanExecuteChanged();
        PrepareTestCaptureCommand?.RaiseCanExecuteChanged();
        RunTestCaptureCommand?.RaiseCanExecuteChanged();
        StopTestCaptureCommand?.RaiseCanExecuteChanged();
    }

    private void ClearPreparedTestCase()
    {
        _frozenCaptureCase = null;
        _frozenCaptureInvocation = Guid.Empty;
        _frozenCaptureSourceSha = null;
        _frozenCaptureProject = null;
        _frozenCaptureFingerprint = null;
        _frozenCaptureEpoch = 0;
        TestRunApproval = "";
        TestRunConfirmation = "";
        RefreshTestCaptureCommands();
    }

    private async Task RefreshTestCasesAsync()
    {
        if (_closed || _testCaptureActive) return;
        var selectedId = SelectedTestCase?.InvocationId;
        ClearPreparedTestCase();
        TestCaseChoices.Clear();
        if (_project.Current is not { } project || IsIndependentArchive)
        {
            SelectedTestCase = null;
            TestCaptureStatus = "选择 ECU 工程后，可调用其中已有的 TEST 用例。";
            return;
        }
        try
        {
            var snapshot = await AutomaticTestResourceContract.ResolveAsync(project);
            if (_closed || _project.Current?.ManifestPath != project.ManifestPath ||
                IsIndependentArchive) return;
            foreach (var entry in snapshot.Cases)
                TestCaseChoices.Add(new(entry.Entry.ItemId, entry.Entry.DisplayName,
                    entry.ContentSha256, entry.Program));
            SelectedTestCase = TestCaseChoices.FirstOrDefault(x =>
                x.InvocationId == selectedId) ?? TestCaseChoices.FirstOrDefault();
            TestCaptureStatus = snapshot.Issues.Count > 0
                ? "工程资源提示：" + string.Join("；", snapshot.Issues.Take(2))
                : "先选择左侧真实 DBC 信号，再准备并执行 TEST 用例。";
        }
        catch (Exception error) when (error is IOException or InvalidDataException or
            UnauthorizedAccessException or ArgumentException)
        {
            SelectedTestCase = null;
            TestCaptureStatus = "读取 TEST 用例失败：" + error.Message;
        }
        RefreshTestCaptureCommands();
    }

    private void PrepareTestCapture()
    {
        if (!CanPrepareTestCapture()) return;
        ClearPreparedTestCase();
        try
        {
            var chosen = SelectedTestCase!;
            var project = _project.Current ??
                throw new InvalidOperationException("当前工程已经关闭。");
            if (!_hardware.IsEcuCanBitrateApplied)
                throw new InvalidOperationException("ECU CAN 波特率未按工程配置确认。");
            var prepared = _realTest.Prepare(chosen.Program, runProject: project);
            if (!prepared.Diagnostics.IsEmpty)
                throw new InvalidDataException(string.Join("；", prepared.Diagnostics.Take(3)));
            _frozenCaptureCase = chosen.Program;
            _frozenCaptureInvocation = chosen.InvocationId;
            _frozenCaptureSourceSha = chosen.ContentSha256;
            _frozenCaptureProject = project.ManifestPath;
            _frozenCaptureFingerprint = prepared.Fingerprint;
            _frozenCaptureEpoch = _hardware.CurrentStationEpoch;
            TestRunApproval = RealTestWorkbenchService.ExpectedApproval(prepared);
            TestCaptureStatus = "用例准备完成。确认 ECU 和动作后，输入本次实体执行授权。";
        }
        catch (Exception error) when (error is IOException or InvalidDataException or
            UnauthorizedAccessException or ArgumentException or InvalidOperationException)
        {
            TestCaptureStatus = "TEST 准备失败：" + error.Message;
        }
        RefreshTestCaptureCommands();
    }

    private async Task RunTestCaptureAsync()
    {
        if (!CanRunTestCapture()) return;
        var chosen = SelectedTestCase!;
        var document = _frozenCaptureCase!;
        var project = _project.Current!;
        try
        {
            // Recheck the one canonical project and source bytes BEFORE starting
            // recording or any physical write; never execute an old view draft.
            var latest = await AutomaticTestResourceContract.ResolveAsync(project);
            var actual = latest.Cases.SingleOrDefault(x => x.Entry.ItemId == chosen.InvocationId);
            if (actual is null || actual.ContentSha256 != _frozenCaptureSourceSha ||
                actual.Program.Id != document.Id ||
                _project.Current?.ManifestPath != _frozenCaptureProject ||
                _hardware.CurrentStationEpoch != _frozenCaptureEpoch ||
                _realTest.Prepare(actual.Program, runProject: project).Fingerprint !=
                _frozenCaptureFingerprint)
                throw new InvalidOperationException("工程、用例或 USB 会话已变化，请重新准备。");
        }
        catch (Exception error) when (error is IOException or InvalidDataException or
            UnauthorizedAccessException or ArgumentException or InvalidOperationException)
        {
            ClearPreparedTestCase();
            TestCaptureStatus = "未开始采集：" + error.Message;
            return;
        }

        _testCaptureActive = true;
        RefreshCaptureCommands();
        try
        {
            // Open shared decoded CAN subscriptions BEFORE stimulating the ECU.
            // Capture is grouped for the existing standard-wave authoring workflow.
            await StartCaptureAsync();
            if (!IsCapturing)
                throw new IOException("真实采集启动失败：" + Status);
            TestCaptureStatus = "正在记录真实信号并执行 TEST：" + chosen.DisplayName;
            var result = await _realTest.ExecuteAsync(document, TestRunApproval);
            TestCaptureStatus = "TEST 运行结论：" + result.Verdict +
                "；正在归档本次多路电流波形。";
        }
        catch (Exception error) when (error is not OutOfMemoryException)
        {
            TestCaptureStatus = "TEST 未正常完成：" + error.Message +
                "；将保存已采集到的真实数据。";
        }
        finally
        {
            try { if (IsCapturing) await StopCaptureAsync(); }
            catch (Exception error) when (error is not OutOfMemoryException)
            {
                TestCaptureStatus += "；证据归档失败：" + error.Message;
            }
            _testCaptureActive = false;
            ClearPreparedTestCase();
            RefreshCaptureCommands();
        }
    }
}
