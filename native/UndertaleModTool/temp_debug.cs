using System;
using System.Text.RegularExpressions;

using UndertaleModLib.Compiler;

namespace UndertaleModTool;

internal static class TempDebug
{
    internal const string InitializerName = "gml_Object_obj_initializer2_Create_0";
    private static readonly Regex Assignment = new(
        @"(?<![\w.])global\s*\.\s*debug\s*=(?!=)",
        RegexOptions.CultureInvariant);
    private static readonly Regex LiteralAssignment = new(
        @"(?m)^[ \t]*global[ \t]*\.[ \t]*debug[ \t]*=[ \t]*(?<value>0|1|false|true)[ \t]*;",
        RegexOptions.CultureInvariant);

    internal static bool enable(string source, out string patched)
    {
        patched = source;
        if (string.IsNullOrWhiteSpace(source))
            return false;
        string masked = GmlLexicalText.MaskCommentsAndStrings(source, preserveLineBreaks: true);
        if (Assignment.Matches(masked).Count != 1)
            return false;
        MatchCollection matches = LiteralAssignment.Matches(masked);
        if (matches.Count != 1)
            return false;
        Group value = matches[0].Groups["value"];
        patched = source.Substring(0, value.Index) + "1" +
            source.Substring(value.Index + value.Length);
        return true;
    }
}
