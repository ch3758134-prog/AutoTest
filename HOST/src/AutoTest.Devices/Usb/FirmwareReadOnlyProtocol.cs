using System.Text;

namespace AutoTest.Devices.Usb;

/// <summary>
/// Read-only command and payload contracts for the current Main_Control USB
/// interface. These are MCU GPIO/status observations, not physical voltage or
/// actuator feedback.
/// </summary>
public static class FirmwareReadOnlyProtocol
{
    public const byte Ping = MainControllerCodec.Ping;
    public const byte GetVersion = MainControllerCodec.GetVersion;
    public const byte GetIgn = MainControllerCodec.GetIgn;
    public const byte GetClamps = MainControllerCodec.GetClamps;
    public const byte GetLeds = MainControllerCodec.GetLeds;
    public const byte GetEcuCanBaud = MainControllerCodec.GetEcuCanBaud;
    public const byte GetExternalKeyInputs = MainControllerCodec.GetExternalKeyInputs;

    public static string Explain(byte command, byte[] bytes)
    {
        ArgumentNullException.ThrowIfNull(bytes);
        if (!ValidReadOnlyPayload(command, bytes))
            return $"INVALID_READONLY_PAYLOAD: CMD=0x{command:X2}, bytes={Convert.ToHexString(bytes)}";

        if (command == Ping) return "PONG";
        if (command == GetVersion) return Encoding.ASCII.GetString(bytes);

        return command switch
        {
            GetIgn => $"IGN GPIO={(bytes[0] != 0 ? "HIGH" : "LOW")}; not a measured IGN voltage",
            GetClamps => $"Clamp GPIO mask=0x{bytes[0]:X2} (clamp1={(bytes[0] & 1) != 0}, " +
                $"clamp2={(bytes[0] & 2) != 0}); fixture position unverified",
            GetLeds => $"LED GPIO mask=0x{bytes[0]:X2}; bit0..5 are LED1..LED6; " +
                "not measured output voltage or actual lamp state",
            GetEcuCanBaud => $"ECU CAN rate={MainControllerCodec.EcuCanBaudKbps(bytes[0])} kbit/s",
            GetExternalKeyInputs => $"External KEY1..KEY3 GPIO mask=0x{bytes[0]:X2}, " +
                $"change counter={(ushort)(bytes[1] | (bytes[2] << 8))}; not the 20-key KEY_SIM",
            _ => "UNKNOWN_READBACK"
        };
    }

    public static bool ValidReadOnlyPayload(byte command, ReadOnlySpan<byte> payload)
    {
        if (command == Ping) return payload.SequenceEqual("PONG"u8);
        if (command == GetVersion)
            return Encoding.ASCII.GetString(payload) == MainControllerUsbIdentity.FirmwareVersion;

        return command switch
        {
            GetIgn => payload.Length == 1 && payload[0] <= 1,
            GetClamps => payload.Length == 1 && (payload[0] & 0xFC) == 0,
            GetLeds => payload.Length == 1 && (payload[0] & 0xC0) == 0,
            GetEcuCanBaud => payload.Length == 1 && payload[0] <= 7,
            GetExternalKeyInputs => payload.Length == 3 && (payload[0] & 0xF8) == 0,
            _ => false
        };
    }
}
