using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.RegularExpressions;

internal static class NativeSearchSafety
{
    internal static string identifier_pattern(string identifier) =>
        @"(?<![A-Za-z0-9_])" + Regex.Escape(identifier) + @"(?![A-Za-z0-9_])";

    internal static string name_filter(IEnumerable<string> names)
    {
        var escaped = names.Distinct(StringComparer.Ordinal).Select(Regex.Escape).ToArray();
        return escaped.Length == 0 ? "(?!)" : @"\A(?:" + string.Join("|", escaped) + @")\z";
    }

    internal static bool has_uncompiled_edits(bool decompiledChanged, bool disassemblyChanged)
        => decompiledChanged || disassemblyChanged;

    internal static Func<string, string> replacement(string query, string? replacement,
        bool caseSensitive, bool isRegex, bool multilineRegex)
    {
        Regex? expression = isRegex ? new Regex(query,
            (caseSensitive ? RegexOptions.None : RegexOptions.IgnoreCase) |
            (multilineRegex ? RegexOptions.Multiline : RegexOptions.None),
            TimeSpan.FromSeconds(2)) : null;
        var comparison = caseSensitive ? StringComparison.Ordinal : StringComparison.OrdinalIgnoreCase;
        return source => expression != null
            ? expression.Replace(source ?? string.Empty, replacement ?? string.Empty)
            : (source ?? string.Empty).Replace(query, replacement ?? string.Empty, comparison);
    }

    internal static string? verified_replacement(
        string codeName, string decompiled, string? authored, bool verified,
        Func<string, string> replace)
    {
        ArgumentNullException.ThrowIfNull(replace);
        string original = verified && authored != null ? authored : decompiled ?? string.Empty;
        string updated = replace(original);
        return string.Equals(original, updated, StringComparison.Ordinal) ? null : updated;
    }
}
