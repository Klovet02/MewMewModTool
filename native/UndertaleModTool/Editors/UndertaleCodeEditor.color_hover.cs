using System;
using System.Collections;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using System.Text.RegularExpressions;
using System.Windows.Media;
using ICSharpCode.AvalonEdit.Document;
using UndertaleModLib;
using UndertaleModLib.Compiler;

namespace UndertaleModTool;

public partial class UndertaleCodeEditor
{
    private static HoverInfo make_flag_hover(TextDocument document, int offset)
    {
        if (string.IsNullOrWhiteSpace(Settings.Instance.FeatherGameProfile) ||
            !get_flag_ctx(document, offset, out int flagId, out bool tempFlag, out int start, out int end) ||
            !NativeSearchMatches.is_code_span(document.Text, start, end - start) ||
            !FlagDescriptionMetadata.get_entry(Settings.Instance.FeatherGameProfile, flagId, tempFlag, out string description))
            return null;
        return new HoverInfo
        {
            Text = (tempFlag ? "Tempflag " : "Flag ") + flagId + "\n" + description,
            AccentHex = Settings.Instance.ActiveCodeNumberColor,
            AccentToken = document.GetText(start, end - start)
        };
    }

    private static HoverInfo make_lit_color_hover(TextDocument document, int offset)
    {
        if (!color_util.get_color_lit_at(document, offset, out string token, out _, out Color color))
            return null;
        string encoding = token.StartsWith("$", StringComparison.Ordinal)
            ? "GameMaker $BBGGRR color literal"
            : token.StartsWith("make_color_rgb", StringComparison.OrdinalIgnoreCase) || token.StartsWith("make_colour_rgb", StringComparison.OrdinalIgnoreCase)
                ? "GameMaker RGB color expression"
                : token.StartsWith("c_", StringComparison.Ordinal)
                    ? "GameMaker named color constant"
                    : "RGB #RRGGBB color literal";
        return make_num_color_hover(token, color_util.pack_gml_color(color), encoding);
    }

    private static HoverInfo make_packed_color_hover(UndertaleData data, TextDocument document, int offset)
    {
        if (document == null || document.TextLength == 0)
            return null;
        int probe = Math.Max(0, Math.Min(offset, document.TextLength - 1));
        var line = document.GetLineByOffset(probe);
        string lineText = document.GetText(line.Offset, line.Length);
        if (!GmlPackedColorLiteral.find_packed(lineText, probe - line.Offset, out string token, out int relativeStart, out int packed) ||
            is_inside_string_or_comment(document.Text, line.Offset + relativeStart))
            return null;
        bool explicitSixDigitHex = Regex.IsMatch(token, @"^0[xX][0-9A-Fa-f]{6}$");
        bool semanticColor = false;
        if (!explicitSixDigitHex && get_enclosing_call(document, line.Offset + relativeStart,
                out string functionName, out int argumentIndex))
            semanticColor = underanalyzer_argument_accepts_color(data, functionName, argumentIndex) ||
                is_merge_color_argument(functionName, argumentIndex);
        return explicitSixDigitHex || semanticColor
            ? make_num_color_hover(token, packed, explicitSixDigitHex
                ? "GameMaker packed hexadecimal color" : "GameMaker numeric color") : null;
    }

    private static bool get_enclosing_call(ICSharpCode.AvalonEdit.Document.TextDocument document, int tokenStart,
        out string functionName, out int argumentIndex)
    {
        functionName = null;
        argumentIndex = -1;
        if (document == null || tokenStart <= 0 || tokenStart >= document.TextLength)
            return false;

        string source = document.Text;
        string clean = GmlLexicalText.MaskCommentsAndStrings(source, true, true);
        if (clean[tokenStart] != source[tokenStart])
            return false;

        return GmlLexicalText.get_call(source, clean, tokenStart, out functionName, out _, out _, out argumentIndex);
    }

    private sealed record GmlArgumentRange(int Start, int End);

    private static List<GmlArgumentRange> get_top_level_argument_ranges(
        string source, string clean, int start, int end)
    {
        var result = new List<GmlArgumentRange>();
        if (string.IsNullOrEmpty(source) || string.IsNullOrEmpty(clean) ||
            start < 0 || end < start)
            return result;

        int paren = 0, bracket = 0, brace = 0;
        int current = start;
        int limit = Math.Min(end, Math.Min(source.Length, clean.Length));

        void AddRange(int from, int to)
        {
            int a = Math.Max(0, Math.Min(from, source.Length));
            int b = Math.Max(a, Math.Min(to, source.Length));
            while (a < b && char.IsWhiteSpace(source[a]))
                a++;
            while (b > a && char.IsWhiteSpace(source[b - 1]))
                b--;
            result.Add(new GmlArgumentRange(a, b));
        }

        for (int i = Math.Max(0, start); i < limit; i++)
        {
            switch (clean[i])
            {
                case '(':
                    paren++;
                    break;
                case ')':
                    if (paren > 0)
                        paren--;
                    break;
                case '[':
                    bracket++;
                    break;
                case ']':
                    if (bracket > 0)
                        bracket--;
                    break;
                case '{':
                    brace++;
                    break;
                case '}':
                    if (brace > 0)
                        brace--;
                    break;
                case ',' when paren == 0 && bracket == 0 && brace == 0:
                    AddRange(current, i);
                    current = i + 1;
                    break;
            }
        }
        AddRange(current, limit);
        return result;
    }

    private static bool is_merge_color_argument(string functionName, int argumentIndex) =>
        argumentIndex >= 0 && argumentIndex <= 1 &&
        (functionName?.Equals("merge_color", StringComparison.OrdinalIgnoreCase) == true ||
         functionName?.Equals("merge_colour", StringComparison.OrdinalIgnoreCase) == true);

    internal static bool find_static_color(string expression, out Color color)
    {
        color = Colors.Transparent;
        string value = expression?.Trim();
        if (string.IsNullOrEmpty(value))
            return false;

        if (color_util.decode_gml_color(value, out color))
            return true;

        Match rgb = Regex.Match(value,
            @"^(?:make_color_rgb|make_colour_rgb)\s*\(\s*(\d{1,3})\s*,\s*(\d{1,3})\s*,\s*(\d{1,3})\s*\)$",
            RegexOptions.IgnoreCase);
        if (rgb.Success &&
            int.TryParse(rgb.Groups[1].Value, out int r) &&
            int.TryParse(rgb.Groups[2].Value, out int g) &&
            int.TryParse(rgb.Groups[3].Value, out int b) &&
            r >= 0 && r <= 255 && g >= 0 && g <= 255 && b >= 0 && b <= 255)
        {
            color = Color.FromRgb((byte)r, (byte)g, (byte)b);
            return true;
        }

        if (color_util.get_named_color_val(value, out int named))
        {
            uint packedNamed = unchecked((uint)named);
            color = Color.FromRgb(
                (byte)(packedNamed & 0xff),
                (byte)((packedNamed >> 8) & 0xff),
                (byte)((packedNamed >> 16) & 0xff));
            return true;
        }

        int packed;
        if (Regex.IsMatch(value, @"^0[xX][0-9A-Fa-f]{1,6}$"))
        {
            if (!int.TryParse(value.Substring(2),
                    System.Globalization.NumberStyles.HexNumber,
                    System.Globalization.CultureInfo.InvariantCulture,
                    out packed))
                return false;
        }
        else if (!int.TryParse(value,
                     System.Globalization.NumberStyles.Integer,
                     System.Globalization.CultureInfo.InvariantCulture,
                     out packed))
        {
            return false;
        }

        if (packed < 0 || packed > 0xFFFFFF)
            return false;
        uint raw = unchecked((uint)packed);
        color = Color.FromRgb(
            (byte)(raw & 0xff),
            (byte)((raw >> 8) & 0xff),
            (byte)((raw >> 16) & 0xff));
        return true;
    }

    private static bool attach_merge_color(
        ICSharpCode.AvalonEdit.Document.TextDocument document,
        int hoverOffset, HoverInfo info)
    {
        if (document == null || info == null || !info.SwatchColor.HasValue)
            return false;

        string source = document.Text ?? string.Empty;
        string clean = NativeIdentifierScope.strip_strings_and_comments(source);
        int probe = Math.Max(0, Math.Min(hoverOffset, source.Length));

        for (int depth = 0; depth < 8 && probe >= 0; depth++)
        {
            if (!FeatherCallContext.find_call_at_caret(source, clean, probe,
                    out string functionName, out int openParen,
                    out int closeParen, out int argumentIndex))
                return false;

            if (functionName.Equals("merge_color", StringComparison.OrdinalIgnoreCase) ||
                functionName.Equals("merge_colour", StringComparison.OrdinalIgnoreCase))
            {
                if (argumentIndex < 0 || argumentIndex > 1 || closeParen < 0)
                    return false;

                var ranges = get_top_level_argument_ranges(
                    source, clean, openParen + 1, closeParen);
                if (ranges.Count != 3)
                    return false;

                string first = source.Substring(
                    ranges[0].Start, ranges[0].End - ranges[0].Start);
                string second = source.Substring(
                    ranges[1].Start, ranges[1].End - ranges[1].Start);
                string amountText = source.Substring(
                    ranges[2].Start, ranges[2].End - ranges[2].Start).Trim();

                if (!find_static_color(first, out Color a) ||
                    !find_static_color(second, out Color b) ||
                    !double.TryParse(amountText,
                        System.Globalization.NumberStyles.Float,
                        System.Globalization.CultureInfo.InvariantCulture,
                        out double amount))
                    return false;

                amount = Math.Max(0d, Math.Min(1d, amount));
                byte Mix(byte x, byte y) => (byte)Math.Max(0, Math.Min(255,
                    (int)Math.Round(x + ((y - x) * amount),
                        MidpointRounding.AwayFromZero)));

                Color merged = Color.FromRgb(
                    Mix(a.R, b.R), Mix(a.G, b.G), Mix(a.B, b.B));
                info.SecondarySwatchColor = merged;
                info.SecondarySwatchLabel =
                    $"merge_color result: {amount:0.###} → #{merged.R:X2}{merged.G:X2}{merged.B:X2}";
                return true;
            }

            if (openParen <= 0 || openParen >= probe)
                return false;
            probe = openParen;
        }

        return false;
    }

    private static void collect_underanalyzer_argument_variants(object macro, List<List<object>> variants)
    {
        if (macro == null)
            return;
        Type type = macro.GetType();
        if (type.Name == "FunctionArgsMacroType")
        {
            FieldInfo field = type.GetField("<Types>k__BackingField", BindingFlags.NonPublic | BindingFlags.Instance);
            if (field?.GetValue(macro) is IEnumerable values)
                variants.Add(values.Cast<object>().ToList());
            return;
        }
        if (type.Name == "UnionMacroType")
        {
            FieldInfo field = type.GetField("<Types>k__BackingField", BindingFlags.NonPublic | BindingFlags.Instance);
            if (field?.GetValue(macro) is IEnumerable values)
                foreach (object value in values)
                    collect_underanalyzer_argument_variants(value, variants);
        }
    }

    private static string format_underanalyzer_macro_type(object macro)
    {
        if (macro == null)
            return null;
        Type type = macro.GetType();
        if (type.Name == "AssetMacroType")
        {
            object assetType = type.GetProperty("Type")?.GetValue(macro);
            return assetType?.ToString();
        }
        if (type.Name == "InstanceMacroType")
            return "Instance";
        if (type.Name == "BooleanMacroType")
            return "Bool";
        if (type.Name == "ColorMacroType")
            return "Color";
        if (type.Name == "VirtualKeyMacroType")
            return "Virtual Key";
        if (type.Name == "ArrayInitMacroType")
            return "Array of " + format_underanalyzer_macro_type(type.GetProperty("Type")?.GetValue(macro));
        if (type.Name == "UnionMacroType" || type.Name == "IntersectMacroType")
        {
            FieldInfo field = type.GetField("<Types>k__BackingField", BindingFlags.NonPublic | BindingFlags.Instance);
            if (field?.GetValue(macro) is IEnumerable values)
            {
                var parts = values.Cast<object>().Select(format_underanalyzer_macro_type)
                    .Where(value => !string.IsNullOrWhiteSpace(value)).Distinct(StringComparer.OrdinalIgnoreCase).ToList();
                if (parts.Count > 0)
                    return string.Join(" | ", parts);
            }
        }
        string name = type.Name;
        if (name.EndsWith("MacroType", StringComparison.Ordinal))
            name = name.Substring(0, name.Length - "MacroType".Length);
        return Regex.Replace(name, "([a-z])([A-Z])", "$1 $2");
    }

    private static bool underanalyzer_argument_accepts_color(UndertaleData data, string functionName, int argumentIndex)
    {
        try
        {
            object registry = data?.GetType().GetField("GameSpecificRegistry", BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance)?.GetValue(data);
            object resolver = registry?.GetType().GetProperty("MacroResolver")?.GetValue(registry);
            object globalNames = resolver?.GetType().GetProperty("GlobalNames")?.GetValue(resolver);
            PropertyInfo argumentsProperty = globalNames?.GetType().GetProperty("FunctionArguments", BindingFlags.NonPublic | BindingFlags.Instance);
            IDictionary arguments = argumentsProperty?.GetValue(globalNames) as IDictionary;
            if (arguments == null || !arguments.Contains(functionName))
                return false;
            var variants = new List<List<object>>();
            collect_underanalyzer_argument_variants(arguments[functionName], variants);
            foreach (var variant in variants)
            {
                if (argumentIndex < 0 || argumentIndex >= variant.Count || variant[argumentIndex] == null)
                    continue;
                string type = format_underanalyzer_macro_type(variant[argumentIndex]);
                if (!string.IsNullOrWhiteSpace(type) &&
                    (type.IndexOf("Color", StringComparison.OrdinalIgnoreCase) >= 0 ||
                     type.IndexOf("Colour", StringComparison.OrdinalIgnoreCase) >= 0))
                    return true;
            }
        }
        catch
        {
        }
        return false;
    }

}
