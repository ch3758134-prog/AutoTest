using AutoTest.Projects.Project;

namespace AutoTest.Application.Production;

/// <summary>
/// A complete barcode and its physical input origin are ONE observation.
/// Neither a delayed WPF callback nor a second incoming barcode may swap
/// the source after the real scanner event was captured.
/// </summary>
public sealed record PhysicalBarcodeObservation(
    string RawBarcode, string SourcePort, DateTimeOffset CapturedAtUtc);

/// <summary>
/// Production identity requires one genuine observed scanner source: the
/// explicitly connected COM port or the exact currently verified Windows
/// Raw Input USB HID PnP endpoint. Unbound HID and typed keyboard text are
/// never accepted. Neither source implies a physical START authorization.
/// </summary>
public static class ProductionScanSourcePolicy
{
    /// <summary>Raw Input must come from the explicitly bound USB endpoint.</summary>
    public static bool IsBoundHidDevice(string? device, string? boundPath) =>
        !string.IsNullOrWhiteSpace(device) && !string.IsNullOrWhiteSpace(boundPath) &&
        device.Contains("VID_", StringComparison.OrdinalIgnoreCase) &&
        device.Contains("PID_", StringComparison.OrdinalIgnoreCase) &&
        string.Equals(device, boundPath, StringComparison.OrdinalIgnoreCase);

    // Production has two REAL device transports: an explicitly opened COM
    // scanner, or a Win32 Raw Input keyboard-class USB HID with the exact
    // currently verified PnP path. Neither typed KEYBOARD text nor an
    // unbound HID observation may promote a DUT to START readiness.
    public static bool IsSelectedPhysicalSource(
        PhysicalBarcodeObservation observation, string? selectedCom,
        bool comConnected, string? connectedHidPath, bool hidVerified)
    {
        if (IsSelectedCom(observation, selectedCom, comConnected))
            return true;
        if (observation is null || !hidVerified ||
            string.IsNullOrWhiteSpace(connectedHidPath) ||
            !connectedHidPath.Contains("VID_", StringComparison.OrdinalIgnoreCase) ||
            !connectedHidPath.Contains("PID_", StringComparison.OrdinalIgnoreCase))
            return false;
        return string.Equals(observation.SourcePort,
            "HID:" + connectedHidPath, StringComparison.OrdinalIgnoreCase);
    }

    public static bool IsSelectedCom(
        PhysicalBarcodeObservation observation, string? selectedPort,
        bool isConnected) =>
        observation is not null && isConnected &&
        !string.IsNullOrWhiteSpace(selectedPort) &&
        selectedPort.StartsWith("COM", StringComparison.OrdinalIgnoreCase) &&
        selectedPort.Length > 3 &&
        int.TryParse(selectedPort.AsSpan(3), out var portNumber) &&
        portNumber > 0 &&
        string.Equals(observation.SourcePort, selectedPort,
            StringComparison.OrdinalIgnoreCase);
}

/// <summary>
/// The complete scanned barcode is the physical DUT identity; the project
/// model/customer fields select the frozen ECU project. Do not impose a
/// developer-invented date, separator or serial-length format on the factory.
/// </summary>
public static class EcuProjectBarcodeMatch
{
    public static bool ValidRaw(string? raw) =>
        !string.IsNullOrEmpty(raw) && raw.Length <= 256 &&
        string.Equals(raw, raw.Trim(), StringComparison.Ordinal) &&
        raw.All(character => character is >= '!' and <= '~');

    public static bool Matches(string raw, string model, string customer)
    {
        if (!ValidRaw(raw) || string.IsNullOrWhiteSpace(model) ||
            string.IsNullOrWhiteSpace(customer)) return false;

        // Optional printable separator, inferred from the label itself.
        if (raw.StartsWith(model, StringComparison.OrdinalIgnoreCase) &&
            raw.Length > model.Length + 1)
        {
            var delimiter = raw[model.Length];
            if (!char.IsLetterOrDigit(delimiter) && delimiter is >= '!' and <= '~')
            {
                var remainder = raw.AsSpan(model.Length + 1);
                if (remainder.StartsWith(customer, StringComparison.OrdinalIgnoreCase))
                {
                    var afterCustomer = model.Length + 1 + customer.Length;
                    if (raw.Length > afterCustomer + 1 &&
                        raw[afterCustomer] == delimiter)
                        return true;
                }
            }
        }
        var combined = model + customer;
        return raw.Length > combined.Length &&
            raw.StartsWith(combined, StringComparison.OrdinalIgnoreCase);
    }

    /// <summary>Production can use an authored field order instead of a
    /// hard-coded prefix. The whole original barcode remains the DUT ID.</summary>
    public static bool Matches(string raw, ProjectDefinition project) =>
        project.BarcodeExpectation is { } rule
            ? rule.Evaluate(raw, project.EcuModelCode, project.CustomerCode).Accepted
            : Matches(raw, project.EcuModelCode ?? "", project.CustomerCode ?? "");

    public static void RequireMatch(string fullBarcode, string marker,
        ProjectDefinition project)
    {
        if (!Matches(fullBarcode, project) ||
            !string.Equals(marker,
                (project.EcuModelCode ?? "") + "-" + (project.CustomerCode ?? ""),
                StringComparison.OrdinalIgnoreCase))
            throw new InvalidDataException(
                "当前扫码不符合此 ECU 工程保存的字段结构、型号或客户，禁止启动 TEST。");
    }

    /// <summary>
    /// The same match used by scan routing must hold at physical TEST START.
    /// A pinned marker cannot authorize a different model/customer project.
    /// </summary>
    public static void RequireMatch(string fullBarcode, string marker,
        string model, string customer)
    {
        if (!Matches(fullBarcode, model, customer) ||
            !string.Equals(marker, model + "-" + customer,
                StringComparison.OrdinalIgnoreCase))
            throw new InvalidDataException(
                "本台 ECU 编号与当前工程的产品型号或客户不一致，禁止启动 TEST。");
    }
}
