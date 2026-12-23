using System.Collections.Concurrent;
using System.Collections.Immutable;
using System.Globalization;
using System.IO;
using AutoTest.Contracts;
using AutoTest.Core;
using AutoTest.Desktop.Hardware;
using AutoTest.Desktop.Projects;
using AutoTest.Devices.Station;
using AutoTest.Devices.Usb;
using AutoTest.Projects.ControllerConfig;
using AutoTest.Projects.Dbc;
using AutoTest.Projects.Project;
using AutoTest.Projects.Resources;
using AutoTest.Specialists.Uds;
using AutoTest.Specialists.Uds.Workbench;
using AutoTest.Testing.Authoring;
using AutoTest.Testing.Runtime;

using AutoTest.Application.Production;
namespace AutoTest.Desktop.Testing;

/// <summary>
/// Real station operations on configured TEST targets. It is not a mock adapter:
/// all CAN/IGN writes route through the bounded, typed-consent WinUSB physical fence.
/// Device ACK is reported as an operation fact, never as a DUT test verdict.
/// </summary>
public sealed partial class ConfiguredStationActionPort : ITestActuationPort, ITestStepContextPort, ITestUdsPort
{
    private readonly HardwareConnectionService _hardware;
    private readonly ProjectWorkspaceService _projects;
    private readonly OpenProjectContext? _runProject;
    private readonly SemaphoreSlim _serial = new(1, 1);
    // Use pinned identity rather than TEST document-local display aliases.
    private readonly Dictionary<TestTargetMapping, (EcuControlProfile Profile, StateReference State)>
        _buttons = new();
    private readonly Dictionary<TestTargetMapping, (TestTargetMapping Target, DbcMessage Message)>
        _can = new();
    private readonly Dictionary<TestTargetMapping, (UdsToolProfile Profile,
        UdsServiceDefinition Service, TestDiagnosticScope Scope)> _uds = new();
    private ImmutableArray<StateReference> _active = ImmutableArray<StateReference>.Empty;
    private EcuControlProfile? _activeProfile;
    private HardwareKeyPolicy? _policy;
    private string? _fingerprint;
    private long _authorizedStationEpoch;
    private bool _unknown;
    private bool _hasRawKey;
    private uint _rawMask;
    // MCU owns real CAN timing across independent TEST cases.
    private readonly Dictionary<(BusRole Role, bool Extended, uint Id),
        PeriodicTracker> _mcuPeriodic = new();

    public ConfiguredStationActionPort(HardwareConnectionService hardware,
        ProjectWorkspaceService projects, OpenProjectContext? runProject = null)
    {
        _hardware = hardware;
        _projects = projects;
        _runProject = runProject;
    }

    /// <summary>Full asset hash and mapping checks before any authorization.</summary>
    public async Task PrepareAsync(IEnumerable<TestTargetMapping> mappings, CancellationToken ct)
    {
        var project = _runProject ?? _projects.Current ??
            throw new InvalidOperationException("工程未打开。");
        _buttons.Clear(); _can.Clear(); _uds.Clear(); _active = []; _activeProfile = null;
        // An ACKed KEY request persists across TEST case boundaries. Do not
        // silently assume all switches are open after the previous run.
        _unknown = false; _hasRawKey = false;
        _rawMask = _hardware.AcknowledgedKeyRequestMask ?? 0;
        foreach (var target in mappings)
        {
            ct.ThrowIfCancellationRequested();
            target.Validate();
            if (target.Kind == TestTargetKind.Ignition) continue;
            if (target.Kind is TestTargetKind.RawCan or TestTargetKind.Signal) continue;
            if (target.Kind == TestTargetKind.RawKey)
            {
                _hasRawKey = true;
                continue;
            }
            var asset = target.Kind == TestTargetKind.CanMessage
                ? ProjectDbcDefinition.CurrentAsset(project)
                : project.Definition.Assets.SingleOrDefault(a => a.Id == target.Asset)
                    ?? throw new ProjectDataException("MAPPING_ASSET_MISSING",
                        "目标「" + target.Name + "」使用的工程资源不存在。");
            if (target.Kind != TestTargetKind.CanMessage &&
                (asset.Revision != target.AssetRevision ||
                 !string.Equals(asset.Sha256, target.AssetSha256, StringComparison.OrdinalIgnoreCase)))
                throw new ProjectDataException("MAPPING_RESOURCE_CHANGED",
                    "目标「" + target.Name + "」使用的资源内容已改变。");
            // KEY_SIM and DBC execution mappings must use the SAME bounded,
            // SHA-pinned resource read as the project preflight. No fresh,
            // unbounded I/O may cross the physical execution boundary.
            var bytes = await AutomaticTestResourceContract.ReadPinnedAsync(
                project, asset, ct).ConfigureAwait(false);
            if (target.Kind == TestTargetKind.UdsPreset)
            {
                if (asset.Kind != ProjectWorkspaceService.UdsKind)
                    throw new ProjectDataException("UDS_PROFILE_KIND", target.Name);
                var document = UdsToolDocumentStore.Decode(bytes);
                var service = document.Services.SingleOrDefault(x => x.Name == target.OperationName)
                    ?? throw new ProjectDataException("UDS_PRESET_MISSING", target.Name);
                var request = UdsHex.Parse(service.RequestHex);
                if (request[0] is 0x27 or 0x34 or 0x35 or 0x36 or 0x37 or 0x38 or 0x3D)
                    throw new ProjectDataException("UDS_SERVICE_RESTRICTED", target.Name);
                _ = UdsOperationAnalysis.ExpectedNegative(service);
                _uds.Add(target, (document.Profile, service,
                    HardwareConnectionService.CreateTestDiagnosticScope(document.Profile, request)));
            }
            else if (target.Kind == TestTargetKind.Button)
            {
                if (asset.Kind != ProjectWorkspaceService.ControllerKind)
                    throw new ProjectDataException("BUTTON_PROFILE_KIND", target.Name);
                var profile = ControllerRepository.Decode(bytes);
                if (_activeProfile is not null && _activeProfile.ProfileId != profile.ProfileId)
                    throw new ProjectDataException("MULTI_BOARD_UNSUPPORTED",
                        "One hardware KEY_SIM station cannot combine two different controller profiles.");
                var reference = new StateReference(profile.ProfileId, target.ControllerId,
                    target.StateId, profile.Revision);
                _ = reference.Resolve(profile);
                _activeProfile = profile;
                _policy = profile.KeyHardwarePolicy?.Validate() ??
                    throw new ProjectDataException("CTRL_HARDWARE_NOT_CONFIGURED",
                        "真实按键执行要求工程师先配置可用 Key 和禁止组合规则。");
                _buttons.Add(target, (profile, reference));
            }
            else if (target.Kind == TestTargetKind.CanMessage)
            {
                if (target.Role != BusRole.DutCan)
                    throw new ProjectDataException("CAN_TX_ROLE",
                        "自动测试 DBC 报文必须绑定 ECU CAN，不能向 KEY CAN 发送：" + target.Name);
                if (asset.Kind != ProjectWorkspaceService.DbcKind)
                    throw new ProjectDataException("CAN_MAPPING_KIND", target.Name);
                var dbc = DbcSource.Load(bytes).Parse(asset.Name);
                var message = ProjectDbcDefinition.Message(dbc, target);
                _can.Add(target, (target, message));
            }
        }
        if (_hasRawKey && _buttons.Count > 0)
            throw new ProjectDataException("KEY_CONTROL_MODE_CONFLICT",
                "一个测试程序不能同时使用原始 20 Key 操作和已配置功能按键，以免覆盖保持状态。");
    }

    /// <summary>Full literal TEST operation preflight, before physical authorization.
    /// Dynamic $variables are verified at their execution boundary, never
    /// substituted by empty strings or silently encoded as zeros.</summary>
    public void ValidateRunSteps(TestDocument document)
    {
        var mappings = TestRunStepScope.RequiredMappings(document)
            .ToDictionary(x => x.Name, StringComparer.OrdinalIgnoreCase);
        foreach (var node in TestRunStepScope.EnabledSteps(document))
        {
            if (node.Type != "Write") continue;
            try
            {
                var name = node.Properties.GetValueOrDefault("target", "");
                if (!mappings.TryGetValue(name, out var target))
                    throw new InvalidOperationException("步骤没有可用的真实操作目标。");
                string action = node.Properties.GetValueOrDefault("value", "");
                if (string.IsNullOrWhiteSpace(action))
                    throw new FormatException("硬件操作值不能为空。");

                var periodText = node.Properties.GetValueOrDefault("periodMs", "0");
                var durationText = node.Properties.GetValueOrDefault("durationMs", "0");
                if (!int.TryParse(periodText, NumberStyles.None, CultureInfo.InvariantCulture,
                    out var period) || period != 0 && period is < 5 or > 60000)
                    throw new FormatException("CAN 周期必须为 0（单发）或 5～60000ms。");
                if (!int.TryParse(durationText, NumberStyles.None, CultureInfo.InvariantCulture,
                    out var duration) || duration is < 0 or > 1800000)
                    throw new FormatException("周期发送持续时间必须为 0～1800000ms。");
                if (period > 0 && target.Kind is not (TestTargetKind.RawCan or TestTargetKind.CanMessage))
                    throw new FormatException("只有 ECU CAN 报文可以进行周期发送。");
                if (target.Kind == TestTargetKind.CanMessage && target.Role != BusRole.DutCan)
                    throw new InvalidOperationException("DBC 发送目标必须在 ECU CAN。");
                if (period == 0 && duration > 0 &&
                    target.Kind is TestTargetKind.RawCan or TestTargetKind.CanMessage)
                    throw new FormatException("需要先设置 CAN 发送周期才能设置持续时间。");
                if (action.StartsWith("$", StringComparison.Ordinal))
                    continue; // Runtime rejects an unavailable or invalid variable.

                if (target.Kind == TestTargetKind.RawKey)
                    _ = RawKeyAction.Parse(action);
                else if (target.Kind == TestTargetKind.RawCan)
                {
                    if (!action.StartsWith("HEX:", StringComparison.OrdinalIgnoreCase))
                        throw new FormatException("原始 CAN 数据必须以 HEX: 开头。");
                    var raw = Convert.FromHexString(string.Concat(action[4..]
                        .Where(c => !char.IsWhiteSpace(c))));
                    if (raw.Length > 8)
                        throw new FormatException("经典 CAN 最多只能发送 8 字节。");
                }
                else if (target.Kind == TestTargetKind.CanMessage)
                {
                    if (!_can.TryGetValue(target, out var mapping) || mapping.Target != target)
                        throw new InvalidOperationException("DBC 报文绑定无效。");
                    _ = DbcCanMessageEncoder.Encode(mapping.Message, action);
                }
                else if (target.Kind == TestTargetKind.Ignition)
                {
                    if (action is not ("ON" or "OFF" or "on" or "off" or "true" or "false" or "0" or "1"))
                        throw new FormatException("IGN 仅支持 ON/OFF/true/false/0/1。");
                }
                else if (target.Kind == TestTargetKind.Button)
                {
                    var parts = action.Split(':', 2);
                    if (!Enum.TryParse<ButtonActuation>(parts[0], true, out _))
                        throw new FormatException("功能按键只能选择 Pulse、Hold、Release。");
                    if (parts.Length == 2 && (!int.TryParse(parts[1],
                            NumberStyles.None, CultureInfo.InvariantCulture, out var hold) ||
                        hold is < 1 or > 60000))
                        throw new FormatException("按键时间必须在 1～60000ms 之间。");
                }
                else
                    throw new InvalidOperationException("目标类型不允许执行硬件 Write：" + target.Kind);
            }
            catch (Exception error) when (error is ArgumentException or FormatException or
                InvalidOperationException or ProjectDataException)
            {
                throw new InvalidOperationException("运行前步骤检查失败“" + node.Name +
                    "”（" + node.Id + "）：" + error.Message, error);
            }
        }
    }

    public async ValueTask CheckHealthAsync(CancellationToken ct)
    {
        await _serial.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            if (_fingerprint is not null &&
                (!_hardware.IsConnected || _authorizedStationEpoch <= 0 ||
                 _authorizedStationEpoch != _hardware.CurrentStationEpoch))
                throw new IOException("主控 USB 会话已失效，不能将周期 CAN 视为正常运行。");
            if (_unknown)
                throw new IOException("KEY_SIM 输出状态 UNKNOWN，停止其他真实硬件操作。");
            if (_mcuPeriodic.Values.Any(x => x.Snapshot().StoppedUtc is null))
            {
                // Real MCU table state; do not claim each USB 0x40 ACK equals
                // one periodic CAN frame because no 0x40 loop is used.
                var board = await _hardware.ReadMcuBroadcastAsync(ct).ConfigureAwait(false);
                if (!board.Running)
                    throw new IOException("主控周期 CAN 意外停止；后续 ECU 判定无效。");
                foreach (var sender in _mcuPeriodic.Values)
                {
                    var task = sender.Snapshot();
                    if (task.StoppedUtc is not null) continue;
                    var found = board.Frames.Any(x =>
                        x.Id == task.CanId && x.Extended == task.Extended &&
                        x.PeriodMs == task.PeriodMs &&
                        string.Equals(Convert.ToHexString(x.Data.ToArray()),
                            task.DataHex, StringComparison.OrdinalIgnoreCase));
                    if (!found)
                        throw new IOException("主控周期任务与 TEST 定义不一致：0x" +
                            task.CanId.ToString("X") + "，禁止继续 ECU 功能判定。");
                }
            }
        }
        finally { _serial.Release(); }
    }

    public IReadOnlyCollection<(byte Port, bool Extended, uint Id)> AuthorizedCanFrames(
        IReadOnlyList<TestTargetMapping> mappings)
    {
        var frames = new HashSet<(byte Port, bool Extended, uint Id)>();
        if (_buttons.Count > 0 || _hasRawKey)
            frames.Add((StationCanWiring.KeypadPort, false, KeypadCommandCodec.KeypadId));
        foreach (var raw in mappings.Where(x => x.Kind == TestTargetKind.RawCan))
            frames.Add((StationCanWiring.DutPort, raw.Extended, raw.CanId));
        foreach (var item in _can.Values)
        {
            var map = item.Target;
            frames.Add((StationCanWiring.PortFor(map.Role), map.Extended, map.CanId));
        }
        return frames.ToArray();
    }

    public async Task AuthorizeAsync(string fingerprint, string typedConfirmation,
        IReadOnlyList<TestTargetMapping> mappings, TestDocument document, CancellationToken ct)
    {
        if (_fingerprint is not null)
            throw new InvalidOperationException("A test run is already active.");
        // The USB fence is intentionally finite. Periodic or looped steps need
        // a larger, still hardware-bounded quota; otherwise two 65ms VCU frames
        // exhaust the default 1000 writes during a normal test.
        var highRate = TestRunStepScope.EnabledSteps(document).Any(node =>
            node.Type == "Loop" || node.Type == "Write" &&
                int.TryParse(node.Properties.GetValueOrDefault("periodMs", "0"),
                    NumberStyles.None, CultureInfo.InvariantCulture, out var period) &&
                period > 0);
        var maxWrites = highRate ? 10000 : 1000;
        var authorizedEpoch = _hardware.CurrentStationEpoch;
        await _hardware.AuthorizeTestRunAsync(fingerprint, typedConfirmation,
            AuthorizedCanFrames(mappings),
            mappings.Any(x => x.Kind == TestTargetKind.Ignition), ct,
            maxWrites: maxWrites, expectedStationEpoch: authorizedEpoch,
            diagnostics: _uds.Values.Select(x => x.Scope).Distinct().ToArray());
        _fingerprint = fingerprint;
        _authorizedStationEpoch = authorizedEpoch;
    }

    /// <summary>One union authorization for an ordered, prevalidated TEST project.
    /// The frozen CAN ID/format/IGN scope cannot grow when the next case begins.</summary>
    public async Task AuthorizeProjectAsync(string fingerprint, string confirmation,
        IReadOnlyList<TestTargetMapping> mappings, IReadOnlyList<TestDocument> cases,
        CancellationToken ct)
    {
        if (_fingerprint is not null || cases.Count == 0)
            throw new InvalidOperationException("Project TEST station is already active or empty.");
        var highRate = cases.Any(doc => TestRunStepScope.EnabledSteps(doc).Any(node =>
            node.Type == "Loop" || node.Type == "Write" &&
            int.TryParse(node.Properties.GetValueOrDefault("periodMs", "0"),
                NumberStyles.None, CultureInfo.InvariantCulture, out var period) && period > 0));
        var authorizedEpoch = _hardware.CurrentStationEpoch;
        await _hardware.AuthorizeTestRunAsync(fingerprint, confirmation,
            AuthorizedCanFrames(mappings),
            mappings.Any(x => x.Kind == TestTargetKind.Ignition), ct,
            maxWrites: highRate ? 10000 : 1000,
            expectedStationEpoch: authorizedEpoch,
            diagnostics: _uds.Values.Select(x => x.Scope).Distinct().ToArray());
        _fingerprint = fingerprint;
        _authorizedStationEpoch = authorizedEpoch;
    }

    public async Task<TestUdsResult> RequestAsync(TestTargetMapping target, CancellationToken ct)
    {
        await _serial.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            if (_fingerprint is null || _authorizedStationEpoch <= 0 || _unknown ||
                !_uds.TryGetValue(target, out var bound))
                throw new UnauthorizedAccessException("当前 TEST 没有有效的诊断预设授权。");
            var read = await _hardware.ExecuteTestUdsAsync(bound.Profile,
                UdsHex.Parse(bound.Service.RequestHex), _fingerprint,
                _authorizedStationEpoch, ct).ConfigureAwait(false);
            var assessment = UdsOperationAnalysis.Assess(bound.Service, read.Exchange, read.Error);
            var fields = assessment.Fields.Where(x => x.Error is null && x.Value is not null)
                .ToDictionary(x => x.Name, x => x.Value!, StringComparer.OrdinalIgnoreCase);
            return new TestUdsResult(assessment.ExpectedProtocolOutcome, assessment.Kind,
                assessment.ResponseHex, fields, assessment.Reason);
        }
        finally { _serial.Release(); }
    }

    public async ValueTask<TestOperationResult> WriteAsync(TestTargetMapping target, string action,
        CancellationToken ct)
    {
        await _serial.WaitAsync(ct);
        try
        {
            if (_fingerprint is null || _unknown)
                throw new InvalidOperationException(_unknown
                    ? "Previous physical output is UNKNOWN; operator intervention required."
                    : "No approved test run.");
            if (action.StartsWith("PERIODIC:", StringComparison.OrdinalIgnoreCase))
            {
                if (target.Kind is not (TestTargetKind.CanMessage or TestTargetKind.RawCan))
                    throw new InvalidOperationException("周期发送只能使用 ECU CAN 原始帧或 DBC 报文。");
                var fields = action.Split(':', 4);
                if (fields.Length != 4 ||
                    !int.TryParse(fields[1], NumberStyles.None, CultureInfo.InvariantCulture,
                        out var period) || period is < 5 or > 60000 ||
                    !int.TryParse(fields[2], NumberStyles.None, CultureInfo.InvariantCulture,
                        out var duration) || duration is < 0 or > 1_800_000)
                    throw new FormatException("周期发送须设置 5～60000 毫秒周期，持续时间为 0～1800000 毫秒。");
                byte[] payload;
                if (target.Kind == TestTargetKind.CanMessage)
                {
                    if (!_can.TryGetValue(target, out var bound) || bound.Target != target)
                        throw new InvalidOperationException("周期 CAN 报文的 DBC 绑定已失效。");
                    payload = DbcCanMessageEncoder.Encode(bound.Message, fields[3]);
                }
                else
                {
                    if (!fields[3].StartsWith("HEX:", StringComparison.OrdinalIgnoreCase))
                        throw new FormatException("原始周期 CAN 报文必须填写 HEX 数据。");
                    payload = Convert.FromHexString(string.Concat(fields[3][4..]
                        .Where(c => !char.IsWhiteSpace(c))));
                    if (payload.Length > 8)
                        throw new FormatException("当前仅支持经典 CAN 的 8 字节数据。");
                }
                var frame = CanFrame.Create(BusRole.DutCan, target.Extended,
                    target.CanId, payload);
                var key = (target.Role, target.Extended, target.CanId);
                // The MCU schedules actual CAN frames; changing this ID
                // must not interrupt the other running ID timers.
                if (_authorizedStationEpoch <= 0)
                    throw new IOException("真实 TEST 尚无有效的主控 USB 会话，不能配置周期 CAN。");
                // Reserve trace capacity before a command can reach the MCU.
                // A full history must not leave an untracked periodic task running.
                var meter = BeginPeriodicEvidence(frame, period, duration);
                HardwareConnectionService.McuBroadcastSnapshot board;
                try
                {
                    board = await _hardware.UpsertMcuBroadcastAsync(frame, period,
                        _fingerprint, ct,
                        expectedStationEpoch: _authorizedStationEpoch).ConfigureAwait(false);
                }
                catch (Exception error)
                {
                    meter.RecordFault(error);
                    throw;
                }
                if (_mcuPeriodic.TryGetValue(key, out var previous))
                    previous.StopWith("REPLACED");
                meter.BindConfiguration(board.TargetRevision, board.StationEpoch);
                meter.RecordAck(); // controller config/readback ACK, not CAN TX
                _mcuPeriodic[key] = meter;
                if (duration > 0)
                    _hardware.ScheduleTimedMcuBroadcastStop(frame, period, duration, board,
                        error => meter.RecordFault(error),
                        () => meter.StopWith("DURATION_ELAPSED"));
                // This is the actual 0x50 frame image that TEST requested,
                // followed by the REAL 0x53 state (running/count). It is not
                // proof of EAL_CAN_Send success on the physical ECU bus.
                var actualHex = string.Join(" ",
                    frame.Data.Select(value => value.ToString("X2")));
                var durationText = duration == 0
                    ? "保持到显式 STOP 或 USB 断开"
                    : duration + "ms 后停止";
                var requested = "ECU CAN ID=0x" + frame.Id.ToString("X") +
                    (frame.ExtendedId ? " 扩展帧" : " 标准帧") +
                    " DLC=" + frame.Dlc + " DATA=" + actualHex +
                    " 周期=" + period + "ms，" + durationText;
                return new TestOperationResult(true, false,
                    "MCU_CAN_PERIODIC_ACTIVE",
                    requested + "；USB 0x50/0x51 已接受，MCU 0x53=RUNNING(" +
                    board.Frames.Count +
                    " 条)。尚未证明 CAN 总线发送成功或 ECU 已收到。",
                    DateTimeOffset.UtcNow, requested) { PeriodicTaskId = meter.TaskId };
            }
            if (target.Kind == TestTargetKind.Ignition)
            {
                var on = action.Equals("ON", StringComparison.OrdinalIgnoreCase) ||
                         action.Equals("true", StringComparison.OrdinalIgnoreCase) || action == "1";
                if (!on && !action.Equals("OFF", StringComparison.OrdinalIgnoreCase) &&
                    !action.Equals("false", StringComparison.OrdinalIgnoreCase) && action != "0")
                    throw new FormatException("IGN value must be ON/OFF.");
                await _hardware.SendTestIgnAsync(on, _fingerprint, ct, expectedStationEpoch: _authorizedStationEpoch);
                return Ack("IGN_" + (on ? "ON" : "OFF"));
            }
            if (target.Kind == TestTargetKind.RawCan)
            {
                target.Validate();
                if (!action.StartsWith("HEX:", StringComparison.OrdinalIgnoreCase))
                    throw new FormatException("原始 CAN 报文必须以 HEX: 指定完整数据。");
                byte[] payload;
                try { payload = Convert.FromHexString(
                    string.Concat(action[4..].Where(c => !char.IsWhiteSpace(c)))); }
                catch (FormatException ex)
                { throw new FormatException("原始 CAN 数据不是合法的十六进制字节。", ex); }
                if (payload.Length > 8)
                    throw new FormatException("当前固定台架仅支持经典 CAN，最多 8 字节。");
                await _hardware.SendTestCanAsync(
                    CanFrame.Create(BusRole.DutCan, target.Extended, target.CanId, payload),
                    _fingerprint, ct, expectedStationEpoch: _authorizedStationEpoch);
                return Ack("RAW_CAN_TX_ACK");
            }
            if (target.Kind == TestTargetKind.RawKey)
            {
                if (!_hasRawKey || _buttons.Count > 0)
                    throw new InvalidOperationException("原始 20 Key 模式未授权或与功能按键冲突。");
                var request = RawKeyAction.Parse(action);
                if (request.Action == RawKeyOperation.Pulse &&
                    (_hardware.AcknowledgedKeyRequestMask is not 0))
                    throw new InvalidOperationException(
                        "短按要求 KEY 已明确断开；当前可能仍保持或状态未知，请先执行 Release。");
                if (request.Action == RawKeyOperation.Wait)
                {
                    // Pure wait is not a KEY request. It neither changes the
                    // physical output nor resets the last requested mask.
                    await Task.Delay(request.DurationMs, ct);
                    return Ack("RAW_KEY_WAIT_NO_CAN");
                }
                bool rawKeyAttempted = false;
                try
                {
                    rawKeyAttempted = true;
                    if (request.Action == RawKeyOperation.Release ||
                        request.Action == RawKeyOperation.Hold && request.Mask == 0)
                    {
                        // A zero-mask HOLD means all switches open for the
                        // requested time. Unlike an immediate Release, the
                        // duration is part of the executing TEST step.
                        await _hardware.SendTestCanAsync(
                            KeypadCommandCodec.EncodeReleaseAll(), _fingerprint, ct, expectedStationEpoch: _authorizedStationEpoch);
                        _rawMask = 0;
                        if (request.Action == RawKeyOperation.Hold && request.DurationMs > 0)
                            await Task.Delay(request.DurationMs, ct);
                    }
                    else
                    {
                        await _hardware.SendTestCanAsync(
                            KeypadCommandCodec.EncodeMask(request.Mask), _fingerprint, ct, expectedStationEpoch: _authorizedStationEpoch);
                        _rawMask = request.Mask;
                        if (request.Action == RawKeyOperation.Hold && request.DurationMs > 0)
                            await Task.Delay(request.DurationMs, ct);
                        if (request.Action == RawKeyOperation.Pulse)
                        {
                            await Task.Delay(request.DurationMs, ct);
                            using var release = new CancellationTokenSource(TimeSpan.FromSeconds(3));
                            await _hardware.SendTestCanAsync(
                                KeypadCommandCodec.EncodeReleaseAll(), _fingerprint, release.Token, expectedStationEpoch: _authorizedStationEpoch);
                            _rawMask = 0;
                        }
                    }
                    return Ack("RAW_KEY_" + request.Action.ToString().ToUpperInvariant());
                }
                catch
                {
                    // Never send an implicit release on cancellation, a USB
                    // write error or a timed hold interruption. The caller
                    // can request Release explicitly; the last state may
                    // have changed despite a missing ACK.
                    // A canceled hold timer is not a new physical output:
                    // preserve a last ACKed request when it is known. A
                    // write interrupted before ACK remains UNKNOWN.
                    if (rawKeyAttempted)
                        _unknown = _hardware.AcknowledgedKeyRequestMask is null;
                    throw;
                }
            }
            if (target.Kind == TestTargetKind.CanMessage)
            {
                if (!_can.TryGetValue(target, out var bound) || bound.Target != target)
                    throw new InvalidOperationException("CAN mapping was changed during run.");
                // The full mapped DBC message is the source of truth for physical-value
                // writes. HEX remains an explicitly recognizable engineering option.
                byte[] data = DbcCanMessageEncoder.Encode(bound.Message, action);
                var frame = CanFrame.Create(target.Role, target.Extended, target.CanId, data);
                await _hardware.SendTestCanAsync(frame, _fingerprint, ct, expectedStationEpoch: _authorizedStationEpoch);
                return Ack("CAN_TX_ACK");
            }
            if (target.Kind != TestTargetKind.Button ||
                !_buttons.TryGetValue(target, out var button) ||
                button.State.ControllerId != target.ControllerId ||
                button.State.StateId != target.StateId || _policy is null)
                throw new InvalidOperationException("Configured button mapping is unavailable.");

            var words = action.Split(':', 2);
            if (!Enum.TryParse<ButtonActuation>(words[0], true, out var actuation))
                throw new FormatException("Use Pulse, Hold or Release for a configured button.");
            var timing = button.State.Resolve(button.Profile).ActionTiming;
            if (words.Length == 2 && actuation == ButtonActuation.Pulse)
                timing = timing with
                {
                    DefaultPressDurationMs = int.Parse(words[1], CultureInfo.InvariantCulture)
                };
            var plan = ButtonActionPlanner.Resolve(button.Profile, _policy, _active,
                new ButtonActionRequest(button.State, actuation, timing));
            if (plan.Timing.DelayBeforePressMs > 0)
                await Task.Delay(plan.Timing.DelayBeforePressMs, ct);
            bool changed = false;
            bool attempted = false;
            try
            {
                var maskFrame = KeypadCommandCodec.EncodeMask(plan.MaskDuringOperation);
                attempted = true; // A failed USB write can still have modified hardware.
                await _hardware.SendTestCanAsync(maskFrame, _fingerprint, ct, expectedStationEpoch: _authorizedStationEpoch);
                changed = true;
                if (actuation == ButtonActuation.Pulse)
                {
                    await Task.Delay(plan.Timing.DefaultPressDurationMs, ct);
                    using var release = new CancellationTokenSource(TimeSpan.FromSeconds(3));
                    await _hardware.SendTestCanAsync(
                        KeypadCommandCodec.EncodeMask(plan.MaskAfterOperation), _fingerprint,
                        release.Token, expectedStationEpoch: _authorizedStationEpoch);
                }
                _active = plan.ActiveAfterOperation;
                if (plan.Timing.DelayAfterReleaseMs > 0)
                    await Task.Delay(plan.Timing.DelayAfterReleaseMs, ct);
                return Ack("KEY_" + actuation.ToString().ToUpperInvariant());
            }
            catch
            {
                // The combination may already have changed. Never transmit
                // a hidden "restore" mask during abnormal termination.
                if (attempted || changed) _unknown = true;
                throw;
            }
        }
        finally { _serial.Release(); }
    }

    private static TestOperationResult Ack(string code) =>
        new(true, false, code, "Device acknowledged; ECU physical response remains unverified.",
            DateTimeOffset.UtcNow);

    public async ValueTask StopPeriodicAsync(CancellationToken ct)
    {
        await _serial.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            if (_fingerprint is null)
                throw new InvalidOperationException("真实 TEST 尚未授权。");
            if (_authorizedStationEpoch <= 0)
                throw new IOException("真实 TEST 缺少当前 USB 工位会话，不能停止其他控制器的周期 CAN。");
            await _hardware.StopMcuBroadcastAllAsync(_fingerprint, ct,
                expectedStationEpoch: _authorizedStationEpoch)
                .ConfigureAwait(false);
            foreach (var task in _mcuPeriodic.Values)
                task.StopWith("EXPLICIT_STOP_ALL");
            _mcuPeriodic.Clear();
        }
        finally { _serial.Release(); }
    }

    public async ValueTask StopPeriodicTaskAsync(Guid taskId, CancellationToken ct)
    {
        await _serial.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            if (_fingerprint is null || _authorizedStationEpoch <= 0)
                throw new InvalidOperationException("真实 TEST 尚未授权。");
            var match = _mcuPeriodic.SingleOrDefault(x => x.Value.TaskId == taskId);
            var task = match.Value;
            if (task is null || task.Snapshot().StoppedUtc is not null ||
                task.StationEpoch != _authorizedStationEpoch)
                throw new InvalidOperationException("周期任务引用已失效或不属于当前工位会话。");
            await _hardware.StopMcuBroadcastTaskAsync(match.Key.Extended, match.Key.Id,
                _fingerprint, task.ConfigurationRevision, task.StationEpoch, ct).ConfigureAwait(false);
            task.StopWith("EXPLICIT_STOP_TASK");
            _mcuPeriodic.Remove(match.Key);
        }
        finally { _serial.Release(); }
    }

    public async ValueTask StopPeriodicFrameAsync(bool extended, uint canId,
        CancellationToken ct)
    {
        await _serial.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            if (_fingerprint is null)
                throw new InvalidOperationException("真实 TEST 尚未授权。");
            if (_authorizedStationEpoch <= 0)
                throw new IOException("真实 TEST 缺少当前主控会话，不能停止其他控制器的周期 CAN。");
            var key = (BusRole.DutCan, extended, canId);
            if (!_mcuPeriodic.TryGetValue(key, out var task) || task.Snapshot().StoppedUtc is not null ||
                task.StationEpoch != _authorizedStationEpoch)
                throw new InvalidOperationException("当前 TEST 没有该 ID 的有效周期任务引用。");
            await _hardware.StopMcuBroadcastTaskAsync(extended, canId, _fingerprint,
                task.ConfigurationRevision, task.StationEpoch, ct).ConfigureAwait(false);
            _mcuPeriodic.Remove(key);
            task.StopWith("EXPLICIT_STOP_ONE");
        }
        finally { _serial.Release(); }
    }

    public async ValueTask CleanupAsync(CancellationToken ct)
    {
        await _serial.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            if (_fingerprint is null) return;
            // A TEST case/project ending is NOT an explicit CAN STOP.
            // Only CanStopPeriodic, station STOP or USB disconnect ends
            // MCU autonomous broadcasting. KEY_SIM state also remains.
            await _hardware.RevokeTestRunAsync().ConfigureAwait(false);
            // If the hardware authorization fence cannot be revoked, keep
            // the local scope so a later controlled cleanup can retry. Never
            // report a revoked TEST lease before the owner confirms it.
            _fingerprint = null;
            _authorizedStationEpoch = 0;
        }
        finally { _serial.Release(); }
    }
}
