using System.Globalization;

namespace AutoTest.Specialists.Flash;

/// <summary>Shared strict parser for hexadecimal FLASH parameters and CAN identifiers.</summary>
public static class FlashValueParser
{
    public static uint ParseHexUInt(string text, string label)
    {
        if (string.IsNullOrWhiteSpace(text))
            throw new FormatException(label + " 尚未配置。");

        var value = text.Trim();
        if (value.StartsWith("0x", StringComparison.OrdinalIgnoreCase))
            value = value[2..];

        if (!uint.TryParse(value, NumberStyles.AllowHexSpecifier,
                CultureInfo.InvariantCulture, out var parsed))
            throw new FormatException(label + " 必须是 32 位十六进制数。");

        return parsed;
    }
}
