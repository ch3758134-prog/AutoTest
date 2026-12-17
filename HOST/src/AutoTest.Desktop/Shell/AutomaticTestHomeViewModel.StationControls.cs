using System.IO;
using System.Windows;
using AutoTest.Desktop.Projects;
using AutoTest.Desktop.Hardware;
using Prism.Commands;

namespace AutoTest.Desktop.Shell;

/// <summary>
/// ONE ECU station, clamp 1 only, first RGB LED group.
/// The operator maps three real MCU KEY inputs to green START/RESUME,
/// yellow PAUSE and red STOP in station settings. STOP triggers software cancellation/cleanup,
/// not a certified independent hardware emergency-stop circuit.
/// </summary>
public sealed partial class AutomaticTestHomeViewModel
{
    private bool _pauseRequested;
    private bool _pauseActive;
    private bool _emergencyStopLatched;
    private byte? _lastPhysicalStopPressedLevel;
    private TaskCompletionSource<bool>? _resumeSignal;
    private readonly SemaphoreSlim _stationLampGate = new(1, 1);
    private long _stationLampRevision;
    private string _stationLampStatus = "状态灯尚未读回";
    public string StationLampStatus
    {
        get => _stationLampStatus;
        private set => SetProperty(ref _stationLampStatus, value);
    }
    public bool IsStationPauseRequested => _pauseRequested;
    public bool IsStationPaused => _pauseActive;
    public bool IsEmergencyStopLatched => _emergencyStopLatched;
    public Visibility ProductionIndicatorVisibility =>
        _isProductionWorkspace() ? Visibility.Visible : Visibility.Collapsed;
    public Visibility StationPauseVisibility =>
        IsOperatorRunning ? Visibility.Visible : Visibility.Collapsed;
    public Visibility StationResetVisibility =>
        _emergencyStopLatched && !IsOperatorRunning ?
            Visibility.Visible : Visibility.Collapsed;

    public DelegateCommand PauseOperatorCommand { get; private set; } = null!;
    public DelegateCommand ResetEmergencyStopCommand { get; private set; } = null!;

    private void InitializeStationControls()
    {
        PauseOperatorCommand = new DelegateCommand(RequestOperatorPause,
            () => IsOperatorRunning && !_pauseRequested && !_emergencyStopLatched);
        ResetEmergencyStopCommand = new DelegateCommand(
            async () => await ResetEmergencyStopAsync(),
            () => _emergencyStopLatched && !IsOperatorRunning);
    }

    private void RefreshStationControls()
    {
        RefreshProductionVisualState();
        RaisePropertyChanged(nameof(IsStationPauseRequested));
        RaisePropertyChanged(nameof(IsStationPaused));
        RaisePropertyChanged(nameof(IsEmergencyStopLatched));
        RaisePropertyChanged(nameof(StationPauseVisibility));
        RaisePropertyChanged(nameof(StationResetVisibility));
        RaisePropertyChanged(nameof(SoftwareStartButtonText));
        RaisePropertyChanged(nameof(SoftwareStartVisibility));
        RaisePropertyChanged(nameof(CanRequestSoftwareStart));
        RaisePropertyChanged(nameof(ProductionHeadline));
        RaisePropertyChanged(nameof(ProductionDisplayStage));
        PauseOperatorCommand?.RaiseCanExecuteChanged();
        ResetEmergencyStopCommand?.RaiseCanExecuteChanged();
        RequestSoftwareStartCommand?.RaiseCanExecuteChanged();
        StartOperatorVerificationCommand?.RaiseCanExecuteChanged();
    }

    /// <summary>Pause requests never interrupt FLASH or an active TEST case.
    /// The coordinator can pause at validated stage/case boundaries only.</summary>
    private void RequestOperatorPause()
    {
        if (!IsOperatorRunning || _emergencyStopLatched ||
            _pauseRequested || _operatorStop?.IsCancellationRequested == true)
            return;
        _pauseRequested = true;
        _resumeSignal = new TaskCompletionSource<bool>(
            TaskCreationOptions.RunContinuationsAsynchronously);
        AddOperatorEvent("黄色 PAUSE：已请求在当前 FLASH 或用例完成后的边界暂停。");
        OperatorRunState = "请求暂停 · 等待当前阶段结束";
        RefreshStationControls();
    }

    private void RequestOperatorResume()
    {
        if (!IsOperatorRunning || !_pauseRequested || _emergencyStopLatched) return;
        if (_pauseActive) AddOperatorEvent("绿色 START：继续本台尚未完成的检测。");
        else AddOperatorEvent("绿色 START：取消尚未到达暂停边界的请求。");
        _resumeSignal?.TrySetResult(true);
        if (!_pauseActive)
        {
            _pauseRequested = false;
            _resumeSignal = null;
            OperatorRunState = "继续当前执行阶段";
        }
        RefreshStationControls();
    }

    private async Task WaitAtPauseBoundaryAsync(string boundary, CancellationToken ct)
    {
        if (!_pauseRequested) return;
        ct.ThrowIfCancellationRequested();
        var signal = _resumeSignal;
        if (signal is null) return;
        _pauseActive = true;
        OperatorRunState = "已暂停 · 等待绿色 START 继续";
        AddOperatorEvent("已在" + boundary + "暂停；FLASH/TEST 没有被中途冻结。");
        RefreshStationControls();
        try
        {
            await signal.Task.WaitAsync(ct);
            ct.ThrowIfCancellationRequested();
        }
        finally
        {
            _pauseActive = false;
            _pauseRequested = false;
            _resumeSignal = null;
            RefreshStationControls();
        }
    }

    private void EndPauseForCleanup()
    {
        _resumeSignal?.TrySetResult(true);
        _resumeSignal = null;
        _pauseRequested = _pauseActive = false;
        RefreshStationControls();
    }

    /// <summary>Requests cancel immediately, then existing FLASH/TEST cleanup
    /// decides the actual safe state. This USB software input is NOT a certified
    /// hardwired E-stop, nor evidence of mechanical release.</summary>
    private void RequestEmergencyStop(string source, byte? pressedLevel = null,
        bool evidenceFailure = false)
    {
        if (pressedLevel.HasValue) _lastPhysicalStopPressedLevel = pressedLevel;
        if (_emergencyStopLatched) return;
        if (_operatorCancellationReason.Length == 0)
            _operatorCancellationReason = source + "：已请求停止检测";
        _emergencyStopLatched = true;
        AddOperatorEvent(source + (evidenceFailure
            ? " · 记录故障已锁定工位，正在中止运行与受控收尾；不是实体红色按钮输入。"
            : " · 已锁定工位，正在请求中止与受控收尾；不保证机械急停。"));
        _resumeSignal?.TrySetResult(true);
        _operatorStop?.Cancel();
        _operatorEngine.RequestStop();
        // Explicit physical/software red STOP must stop MCU autonomous
        // broadcasting, even if pressed between two TEST cases or idle.
        // Capture the epoch at the actual operator STOP input. A queued
        // 0x52 must not affect a newly reconnected controller.
        var stopEpoch = _hardware.CurrentStationEpoch;
        _ = StopMcuBroadcastOnEmergencyAsync(stopEpoch);
        if (IsOperatorRunning)
            OperatorRunState = evidenceFailure
                ? "证据记录故障 · 正在处理 FLASH/TEST 和夹具受控收尾"
                : "红色紧急中止 · 正在处理 FLASH/TEST 和夹具收尾";
        else
            InvalidateScan(evidenceFailure
                ? "证据记录故障已锁定工位：核查存储和现场状态后复位重扫。"
                : "紧急中止锁定：确认现场状态、复位后重新扫码。");
        ShowProductionLamp(1, evidenceFailure ? "记录故障锁定" : "紧急中止");
        RefreshStationControls();
    }

    private async Task StopMcuBroadcastOnEmergencyAsync(long requestedEpoch)
    {
        if (requestedEpoch <= 0 || !_hardware.IsConnected)
        {
            OperatorPeriodicStatus = "主控不在线 · 周期 CAN 停止未确认";
            return;
        }
        using var stop = new CancellationTokenSource(TimeSpan.FromSeconds(5));
        try
        {
            await _hardware.StopMcuBroadcastAllAsync(
                ct: stop.Token, expectedStationEpoch: requestedEpoch);
            OperatorPeriodicStatus = "主控 MCU 周期 CAN 已收到显式 STOP";
            AddOperatorEvent("工位 STOP：原 USB 会话中周期 CAN 0x52 停止并回读确认。");
        }
        catch (Exception error) when (error is not OutOfMemoryException and
            not AccessViolationException)
        {
            OperatorPeriodicStatus = "主控 MCU 周期 CAN 停止未确认";
            AddOperatorEvent("STOP 已请求但周期 CAN 停止未确认：" + error.Message +
                "；需现场核查。");
        }
    }

    private async Task ResetEmergencyStopAsync()
    {
        if (!_emergencyStopLatched || IsOperatorRunning) return;
        if (MessageBox.Show(
                (_lastPhysicalStopPressedLevel.HasValue
                    ? "请先松开本次触发的实体红色 STOP，再核对气动夹具与 ECU。"
                    : "请核对导致中止的记录、设备或操作故障，确认夹具与 ECU 已进入可再次操作的状态。") +
                "\n软件解锁不等于硬件安全急停复位，不能自动重新开始检测。" +
                "\n\n继续核对主控 GPIO？",
                "解除工位停止锁定", MessageBoxButton.YesNo,
                MessageBoxImage.Warning) != MessageBoxResult.Yes) return;
        try
        {
            if (!_hardware.IsConnected || _hardware.CurrentStationEpoch <= 0)
                throw new IOException("USB 主控未连接。");
            var resetEpoch = _hardware.CurrentStationEpoch;
            void RequireResetSession()
            {
                if (!_hardware.IsConnected ||
                    _hardware.CurrentStationEpoch != resetEpoch)
                    throw new IOException(
                        "复位核对期间 USB 主控会话改变，仍保持中止锁定。");
            }
            if (_lastPhysicalStopPressedLevel is byte pressed)
            {
                var station = await StationDeviceConfigurationStore.LoadAsync();
                var stopKey = ProductionPhysicalKeyGate.ParseInput(station.Fixture.StopInput);
                if (stopKey == 0)
                    throw new IOException("红色实体按钮映射已失效，不能复位。");
                var observed = await _hardware.ReadExternalKeyInputsAsync();
                RequireResetSession();
                if (((observed.Levels >> (stopKey - 1)) & 1) == pressed)
                    throw new IOException("红色实体键仍处于已触发的按下电平；请释放实体按键。");
            }
            if (StationActuationRecoveryStore.ReadPending() is not null)
                throw new IOException("仍有未完成的夹具释放核查，请先在工位设置恢复。");
            var periodic = await _hardware.ReadMcuBroadcastAsync();
            RequireResetSession();
            if (periodic.Running)
                throw new IOException(
                    "主控 0x53 仍报告周期 CAN 正在运行，不允许解除停止锁定。");
            // Formal production cannot reset without the real clamp
            // readback. Engineering on an older IGN-only controller has no
            // 0x19 clamp GPIO to interrogate; do not trap it in STOP forever.
            if (_isProductionWorkspace() || _hardware.HasV02GpioContract)
            {
                var clamp = await _hardware.ReadClampLevelsAsync();
                RequireResetSession();
                if ((clamp & 0x01) != 0)
                    throw new IOException("夹具 1 GPIO 仍有压紧请求。");
            }
            var ign = await _hardware.ReadIgnLevelAsync();
            RequireResetSession();
            if (ign)
                throw new IOException("IGN MCU GPIO 仍为 ON。");
            // A reconnect is not a reason to promote an old STOP recovery.
            RequireResetSession();
            _emergencyStopLatched = false;
            _lastPhysicalStopPressedLevel = null;
            InvalidateScan("工位中止锁定已解除；请重新扫描 ECU。", requiresAttention: false);
            ShowProductionLamp(0, "中止解除，等待扫码");
            RefreshStationControls();
        }
        catch (Exception error) when (error is not OutOfMemoryException)
        {
            StartRequestStatus = "不能解除中止锁定：" + error.Message;
        }
    }

    private void ShowProductionLamp(byte mask, string reason)
    {
        if (!_isProductionWorkspace()) return;
        var revision = Interlocked.Increment(ref _stationLampRevision);
        // The lamp operation is a presentation effect for THIS controller
        // only; a deferred callback cannot illuminate a replacement MCU.
        var epoch = _hardware.CurrentStationEpoch;
        _ = ApplyStationLampAsync(mask, reason, revision, epoch);
    }

    private async Task ApplyStationLampAsync(
        byte mask, string reason, long revision, long expectedEpoch)
    {
        await _stationLampGate.WaitAsync();
        try
        {
            if (revision != Interlocked.Read(ref _stationLampRevision)) return;
            try
            {
                if (expectedEpoch <= 0)
                    throw new IOException("主控 USB 会话不可用，工位灯未发送。");
                await _hardware.SetProductionIndicatorAsync(
                    mask, expectedStationEpoch: expectedEpoch);
                if (revision != Interlocked.Read(ref _stationLampRevision) ||
                    _hardware.CurrentStationEpoch != expectedEpoch) return;
                StationLampStatus = mask switch
                {
                    1 => "第一组红灯 · " + reason,
                    2 => "第一组黄灯 · " + reason,
                    4 => "第一组绿灯 · " + reason,
                    _ => "第一组已关闭 · " + reason
                };
            }
            catch (Exception error) when (error is not OutOfMemoryException)
            {
                if (revision != Interlocked.Read(ref _stationLampRevision) ||
                    expectedEpoch != _hardware.CurrentStationEpoch) return;
                StationLampStatus = "状态灯未确认：" + error.Message;
                // Indicator failure is visible, but cannot fabricate a FAIL
                // or interrupt a safely executing ECU flash operation.
                AddOperatorEvent("工位灯控制异常：" + error.Message);
            }
        }
        finally { _stationLampGate.Release(); }
    }
}
