using System;

namespace UndertaleModTool;

internal static class SettingsValidation
{
    internal static bool parse_hex_color(string text, out string normalized)
    {
        normalized = null;
        if (string.IsNullOrWhiteSpace(text))
            return false;
        string value = text.Trim();
        if (value.StartsWith("#", StringComparison.Ordinal))
            value = value.Substring(1);
        if (value.Length != 6 || !int.TryParse(value, System.Globalization.NumberStyles.HexNumber, System.Globalization.CultureInfo.InvariantCulture, out _))
            return false;
        normalized = "#" + value.ToUpperInvariant();
        return true;
    }

    internal static bool parse_bg_color(string text, out string normalized)
    {
        if (parse_hex_color(text, out normalized))
        {
            normalized = "#FF" + normalized.Substring(1);
            return true;
        }
        normalized = null;
        if (string.IsNullOrWhiteSpace(text))
            return false;
        string value = text.Trim().TrimStart('#');
        if (value.Length != 8 || !uint.TryParse(value, System.Globalization.NumberStyles.HexNumber,
            System.Globalization.CultureInfo.InvariantCulture, out _))
            return false;
        normalized = "#" + value.ToUpperInvariant();
        return true;
    }
}
