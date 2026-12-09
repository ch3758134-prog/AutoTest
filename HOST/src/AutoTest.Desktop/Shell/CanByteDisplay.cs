namespace AutoTest.Desktop.Shell;

/// <summary>
/// UI-only classic CAN data slots. DLC is the actual byte count; the eight
/// screen positions must never invent missing RX bytes or show USB padding.
/// </summary>
public static class CanByteDisplay
{
    public static string At(string? data, byte dlc, int index)
    {
        if (index is < 0 or > 7) throw new ArgumentOutOfRangeException(nameof(index));
        if (index >= dlc) return "—";
        var hex = string.Concat((data ?? "").Where(c => !char.IsWhiteSpace(c)));
        var at = index * 2;
        if (hex.Length < at + 2 ||
            !Uri.IsHexDigit(hex[at]) || !Uri.IsHexDigit(hex[at + 1]))
            return "??";
        return hex.Substring(at, 2).ToUpperInvariant();
    }

    public static string Spaced(string? data, byte dlc) =>
        string.Join(" ", Enumerable.Range(0, Math.Min(8, (int)dlc))
            .Select(i => At(data, dlc, i)));

    // Narrow dock: exactly the received DLC bytes without visual separators.
    // The tooltip can still show Spaced() for byte-by-byte reading.
    public static string Compact(string? data, byte dlc) =>
        string.Concat(Enumerable.Range(0, Math.Min(8, (int)dlc))
            .Select(i => At(data, dlc, i)));
}
