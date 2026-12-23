using System.Buffers.Binary;

namespace AutoTest.Devices.Usb;

/// <summary>Exact diagnostic content frozen into an operator-approved TEST.
/// The grant never permits arbitrary frames on either CAN identifier.</summary>
public sealed record TestDiagnosticScope(uint TxId, uint RxId, string RequestHex,
    byte BlockSize, byte StMin, byte FlowDlc, bool PadRequest, byte Padding);


/// <summary>
/// 单次 UDS 诊断的精确物理授权。依赖真实 0x41 指示才可发 FC，不能
/// 向设备授予任意 CAN 写入权限。独立于正式 TEST 和 FLASH 授权。
/// </summary>
public sealed partial class PhysicalCommandFence
{
    private sealed class DiagnosticExchangeGrant
    {
        public required uint TxId, RxId;
        public required long Generation;
        public required DateTimeOffset Expires;
        public required byte[] RequestPdu;
        public required List<byte[]> RequestFrames;
        public required byte BlockSize, StMin, FlowDlc, Padding;
        public required bool PadRequest;
        public int NextFrame;
        public int RequestQuota;
        public int ResponseFrames;
        public int ExpectedSequence = 1;
        public int SinceFlow;
        public int FlowCount;
        public bool FlowPending;
    }

    public void AuthorizeDiagnosticRequest(uint txId, uint rxId, byte[] pdu,
        byte blockSize, byte stMin, byte flowDlc, bool padRequest, byte padding,
        long generation)
    {
        ArgumentNullException.ThrowIfNull(pdu);
        if (generation <= 0 || pdu.Length is < 1 or > 4095 ||
            txId > 0x1FFFFFFFu || rxId > 0x1FFFFFFFu || txId == rxId ||
            (txId > 0x7FFu) != (rxId > 0x7FFu) ||
            flowDlc is not (3 or 8) ||
            (stMin > 0x7F && (stMin < 0xF1 || stMin > 0xF9)))
            throw new ArgumentException("UDS 物理端点或流控设置无效。");
        var frames = BuildRequestFrames(pdu);
        lock (_sync)
        {
            if (_didGrant is not null || _programming is not null ||
                _runFingerprint is not null || _manualBatchCan is not null ||
                _manualCanRows.Count != 0 || _manualKeySteps is not null ||
                _stationFixtureFingerprint is not null)
                throw new InvalidOperationException("工位正在被 TEST、FLASH 或手动设备操作占用。");
            _singleCanPayload = null; _authorizedConnection = 0; _canExpiry = default;
            _baudPermit = null; _baudPermitEpoch = 0; _baudPermitExpires = default;
            var expiry = DateTimeOffset.UtcNow.AddMinutes(3);
            _didGrant = new DidGrant
            {
                TxId = txId, RxId = rxId, Did = 0, Generation = generation, Expires = expiry,
                Diagnostic = new DiagnosticExchangeGrant
                {
                    TxId = txId, RxId = rxId, Generation = generation, Expires = expiry,
                    RequestPdu = pdu.ToArray(), RequestFrames = frames,
                    BlockSize = blockSize, StMin = stMin, FlowDlc = flowDlc,
                    PadRequest = padRequest, Padding = padding
                }
            };
        }
    }

    public void AuthorizeTestDiagnosticRequest(string fingerprint, TestDiagnosticScope scope,
        long generation)
    {
        ArgumentNullException.ThrowIfNull(scope);
        ValidateTestDiagnosticScope(scope);
        var pdu = Convert.FromHexString(scope.RequestHex);
        var frames = BuildRequestFrames(pdu);
        lock (_sync)
        {
            if (_runFingerprint != fingerprint || _runGeneration != generation ||
                DateTimeOffset.UtcNow >= _runExpiry || _remainingWrites <= 0 ||
                _runDiagnostics is null || !_runDiagnostics.Contains(scope) ||
                _didGrant is not null || _programming is not null)
                throw new UnauthorizedAccessException("诊断请求不属于当前已批准 TEST。");
            _remainingWrites--;
            var expiry = DateTimeOffset.UtcNow.AddMinutes(3);
            if (expiry > _runExpiry) expiry = _runExpiry;
            _didGrant = new DidGrant
            {
                TxId = scope.TxId, RxId = scope.RxId, Did = 0, Generation = generation, Expires = expiry,
                Diagnostic = new DiagnosticExchangeGrant
                {
                    TxId = scope.TxId, RxId = scope.RxId, Generation = generation, Expires = expiry,
                    RequestPdu = pdu, RequestFrames = frames, BlockSize = scope.BlockSize,
                    StMin = scope.StMin, FlowDlc = scope.FlowDlc,
                    PadRequest = scope.PadRequest, Padding = scope.Padding
                }
            };
        }
    }

    private static void ValidateTestDiagnosticScope(TestDiagnosticScope scope)
    {
        if (scope.TxId > 0x1FFFFFFFu || scope.RxId > 0x1FFFFFFFu ||
            scope.TxId == scope.RxId || (scope.TxId > 0x7FFu) != (scope.RxId > 0x7FFu) ||
            scope.FlowDlc is not (3 or 8) ||
            (scope.StMin > 0x7F && (scope.StMin < 0xF1 || scope.StMin > 0xF9)) ||
            scope.RequestHex is null || scope.RequestHex.Length is < 2 or > 8190 ||
            scope.RequestHex.Length % 2 != 0 || !scope.RequestHex.All(Uri.IsHexDigit))
            throw new ArgumentException("TEST 诊断端点或请求无效。");
        var pdu = Convert.FromHexString(scope.RequestHex);
        if (pdu[0] is 0x27 or 0x34 or 0x35 or 0x36 or 0x37 or 0x38 or 0x3D)
            throw new UnauthorizedAccessException("安全访问和编程服务须使用专用工具。");
    }

    public void RevokeDiagnosticRequest()
    {
        lock (_sync)
            if (_didGrant?.Diagnostic is not null) _didGrant = null;
    }

    private static List<byte[]> BuildRequestFrames(ReadOnlySpan<byte> pdu)
    {
        var frames = new List<byte[]>();
        if (pdu.Length <= 7)
        {
            var sf = new byte[pdu.Length + 1];
            sf[0] = (byte)pdu.Length;
            pdu.CopyTo(sf.AsSpan(1));
            frames.Add(sf);
            return frames;
        }
        var ff = new byte[8];
        ff[0] = (byte)(0x10 | (pdu.Length >> 8));
        ff[1] = (byte)pdu.Length;
        pdu[..6].CopyTo(ff.AsSpan(2));
        frames.Add(ff);
        int offset = 6, seq = 1;
        while (offset < pdu.Length)
        {
            int n = Math.Min(7, pdu.Length - offset);
            var cf = new byte[n + 1];
            cf[0] = (byte)(0x20 | seq);
            pdu.Slice(offset, n).CopyTo(cf.AsSpan(1));
            frames.Add(cf);
            offset += n;
            seq = (seq + 1) & 0xF;
        }
        return frames;
    }

    private static bool FrameEquals(ReadOnlySpan<byte> actual,
        ReadOnlySpan<byte> expected, bool pad, byte padValue)
    {
        if (actual.SequenceEqual(expected)) return true;
        if (!pad || actual.Length != 8 || expected.Length >= 8 ||
            !actual[..expected.Length].SequenceEqual(expected)) return false;
        foreach (var b in actual[expected.Length..])
            if (b != padValue) return false;
        return true;
    }

    private bool TryConsumeDiagnostic(DiagnosticExchangeGrant g,
        UsbRequest request, long generation)
    {
        if (g.Generation != generation || DateTimeOffset.UtcNow >= g.Expires ||
            request.Command != MainControllerCodec.CanSend || request.Payload.Length != 15)
            return false;
        var p = request.Payload;
        if (p[0] != 1 || p[1] != (g.TxId > 0x7FFu ? 1 : 0) ||
            BinaryPrimitives.ReadUInt32LittleEndian(p.AsSpan(2,4)) != g.TxId ||
            p[6] is < 1 or > 8) return false;
        var frame = p.AsSpan(7, p[6]);
        if (g.NextFrame < g.RequestFrames.Count)
        {
            if (!FrameEquals(frame, g.RequestFrames[g.NextFrame], g.PadRequest, g.Padding))
                return false;
            if (g.NextFrame > 0 && g.RequestQuota == 0) return false;
            if (g.NextFrame > 0 && g.RequestQuota != int.MaxValue)
                g.RequestQuota--;
            g.NextFrame++;
            _didGrant!.RequestSent = true;
            return true;
        }
        if (!g.FlowPending || g.ResponseFrames <= 0 || g.FlowCount >= 80 ||
            frame.Length != g.FlowDlc) return false;
        Span<byte> required = stackalloc byte[] { 0x30, g.BlockSize, g.StMin };
        if (!FrameEquals(frame, required, g.FlowDlc == 8, g.Padding))
            return false;
        g.FlowPending = false;
        g.SinceFlow = 0;
        g.FlowCount++;
        return true;
    }

    /// <summary>只有通过真实 USB 接收校验后的 ECU 响应可授予流控。</summary>
    private static void ObserveDiagnosticCanRx(
        DiagnosticExchangeGrant g, ReadOnlySpan<byte> payload)
    {
        if (payload.Length != 15 || payload[0] != 1 ||
            payload[1] != (g.RxId > 0x7FFu ? 1 : 0) ||
            BinaryPrimitives.ReadUInt32LittleEndian(payload.Slice(2,4)) != g.RxId ||
            payload[6] is < 1 or > 8 || g.NextFrame == 0) return;
        var frame = payload.Slice(7, payload[6]);
        var kind = frame[0] & 0xF0;
        if (g.NextFrame < g.RequestFrames.Count &&
            kind == 0x30 && frame.Length >= 3)
        {
            if ((frame[0] & 0xF) == 0)
                g.RequestQuota = frame[1] == 0 ? int.MaxValue : frame[1];
            return;
        }
        if (g.NextFrame != g.RequestFrames.Count) return;
        if (kind == 0x10 && frame.Length == 8 && g.ResponseFrames == 0)
        {
            var length = ((frame[0] & 0xF) << 8) | frame[1];
            if (length is < 8 or > 4095 ||
                (frame[2] != (byte)(g.RequestPdu[0] + 0x40) &&
                 !(frame[2] == 0x7F && frame[3] == g.RequestPdu[0])))
                return;
            // DID 响应必须属于本次请求，不能向同一 RX ID 的错误 DID
            // 首帧发送流控并接收一段无关的 ECU 数据。
            if (frame[2] != 0x7F &&
                (g.RequestPdu[0] is 0x22 or 0x2E or 0x2F) &&
                (g.RequestPdu.Length < 3 ||
                 frame[3] != g.RequestPdu[1] || frame[4] != g.RequestPdu[2]))
                return;
            g.ResponseFrames = (length - 6 + 6) / 7;
            g.ExpectedSequence = 1;
            g.SinceFlow = 0;
            g.FlowPending = true;
            return;
        }
        if (kind != 0x20 || g.ResponseFrames <= 0 || g.FlowPending ||
            (frame[0] & 0xF) != g.ExpectedSequence || frame.Length < 2)
            return;
        g.ResponseFrames--;
        g.ExpectedSequence = (g.ExpectedSequence + 1) & 0xF;
        g.SinceFlow++;
        if (g.ResponseFrames > 0 && g.BlockSize != 0 && g.SinceFlow >= g.BlockSize)
            g.FlowPending = true;
    }
}
