using System;
using System.Globalization;
using System.Text.RegularExpressions;

internal static class GmlPackedColorLiteral
{
    private static readonly Regex Tokens = new(
        @"(?<![\w.$#])(?:0[xX][0-9A-Fa-f]+|[0-9]+(?:\.[0-9]*)?(?:[eE][+-]?[0-9]+)?)(?![\w.])");

    internal static bool parse_packed(string token, out int packed)
    {
        packed = 0;
        if (string.IsNullOrEmpty(token))
            return false;
        bool hex = token.StartsWith("0x", StringComparison.OrdinalIgnoreCase);
        if (hex && (token.Length < 3 || token.Length > 8))
            return false;
        return int.TryParse(hex ? token.Substring(2) : token,
            hex ? NumberStyles.AllowHexSpecifier : NumberStyles.None,
            CultureInfo.InvariantCulture, out packed) && packed >= 0 && packed <= 0xFFFFFF;
    }

    internal static bool find_packed(string line, int probe, out string token, out int start, out int packed)
    {
        token = null;
        start = -1;
        packed = 0;
        if (string.IsNullOrEmpty(line) || probe < 0 || probe > line.Length)
            return false;
        foreach (Match match in Tokens.Matches(line))
        {
            if (probe < match.Index || probe > match.Index + match.Length)
                continue;
            if (!parse_packed(match.Value, out int value))
                return false;
            token = match.Value;
            start = match.Index;
            packed = value;
            return true;
        }
        return false;
    }

    internal static string format_hex(int packed) => "0x" + packed.ToString("X6", CultureInfo.InvariantCulture);

    internal static string format_like(int packed, string original)
    {
        if (!parse_packed(original, out _))
            return null;
        if (!original.StartsWith("0x", StringComparison.OrdinalIgnoreCase))
            return packed.ToString(CultureInfo.InvariantCulture);
        bool lower = Regex.IsMatch(original.Substring(2), "[a-f]");
        return original.Substring(0, 2) + packed.ToString(lower ? "x6" : "X6", CultureInfo.InvariantCulture);
    }
}
