using System.IO;
using System.Text.RegularExpressions;

namespace AutoTest.Application.Production;

/// <summary>
/// The complete physical ECU barcode is retained unchanged. The station's
/// configured recognition markers select the project without a fixed delimiter.
/// </summary>
public sealed record FixedMarkerBarcode(string FullBarcode, string Marker)
{
    private static readonly Regex MarkerPattern = new(
        @"\A[A-Z0-9_]{2,32}\z",
        RegexOptions.Compiled | RegexOptions.CultureInvariant);

    public static string NormalizeMarker(string? marker)
    {
        if (string.IsNullOrWhiteSpace(marker) || marker != marker.Trim())
            throw new InvalidDataException("识别标记不能为空或包含空格。");
        var value = marker.ToUpperInvariant();
        if (!MarkerPattern.IsMatch(value))
            throw new InvalidDataException(
                "识别标记应为 2～32 位字母、数字或下划线。");
        return value;
    }

    /// <summary>
    /// Use the SAME identifier matching rule for station routing and
    /// formal TEST admission. The model marker may appear anywhere in the
    /// complete barcode; at least one alphanumeric character must remain.
    /// This identifies a project, not permission to activate hardware.
    /// </summary>
    public static bool MatchesConfiguredMarker(string? raw, string? marker)
    {
        if (string.IsNullOrWhiteSpace(marker) || marker != marker.Trim())
            return false;
        var normalized = marker.ToUpperInvariant();
        if (!MarkerPattern.IsMatch(normalized) ||
            !TryParse(raw, out var parsed, out _) || parsed is null)
            return false;
        var position = parsed.FullBarcode.IndexOf(
            normalized, StringComparison.OrdinalIgnoreCase);
        return position >= 0 && parsed.FullBarcode.Remove(position, normalized.Length)
            .Any(char.IsLetterOrDigit);
    }

    public static bool TryParse(string? raw, out FixedMarkerBarcode? barcode,
        out string reason)
    {
        barcode = null;
        reason = "";
        // The scanner COM framing has already removed CR/LF. Do not trim,
        // split or otherwise rewrite the DUT's complete physical identity.
        if (string.IsNullOrEmpty(raw) || raw.Length > 129 ||
            raw.Any(char.IsControl) || raw != raw.Trim())
        {
            reason = "扫码编号为空、过长或包含首尾空格/不可见字符。";
            return false;
        }

        // Convenience hint for the existing first-binding confirmation only.
        // Production matching always uses the station's configured marker
        // list, regardless of its position or the presence of '-'.
        var split = raw.IndexOf('-');
        var hint = split > 0 ? raw[..split].ToUpperInvariant() : "";
        if (!MarkerPattern.IsMatch(hint)) hint = "";
        barcode = new(raw, hint);
        return true;
    }
}
