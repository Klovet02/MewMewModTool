using Underanalyzer.Decompiler;
using UndertaleModLib.Compiler;

namespace UndertaleModLib.Decompiler;

public static class GmlDecompilerPresentation
{
    public static DecompileSettings create_settings() => new()
    {
        UnknownArgumentNamePattern = "arg{0}",
        RemoveSingleLineBlockBraces = true,
        EmptyLineAroundBranchStatements = true,
        EmptyLineBeforeSwitchCases = true
    };

    public static string clean_parens(string source, bool omit_condition_parentheses)
    {
        string simplified = GmlTernaryAnalysis.SimplifyRedundantParentheses(source);
        return omit_condition_parentheses
            ? GmlTernaryAnalysis.OmitConditionParentheses(simplified)
            : simplified;
    }
}
