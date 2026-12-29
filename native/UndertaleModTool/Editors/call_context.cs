using System;
using UndertaleModLib.Compiler;

internal static class FeatherCallContext
{
    internal static bool find_call_at_caret(string source, string clean, int caret, out string functionName, out int openParen, out int closeParen, out int argumentIndex) =>
        GmlLexicalText.get_call(source, clean, caret, out functionName, out openParen, out closeParen, out argumentIndex);

    internal static string parameter_detail(string signature, int argumentIndex, int minArgs, int maxArgs)
    {
        string activeName = null;
        int lp = signature.IndexOf('(');
        int rp = signature.LastIndexOf(')');
        if (lp >= 0 && rp > lp)
        {
            string rawArgs = signature.Substring(lp + 1, rp - lp - 1);
            if (!string.IsNullOrWhiteSpace(rawArgs) && rawArgs.Trim() != "...")
            {
                var args = NativeIdentifierScope.split_top_level_arguments(rawArgs);
                if (argumentIndex >= 0 && argumentIndex < args.Count)
                    activeName = args[argumentIndex].Trim();
            }
        }
        string expected = minArgs < 0
            ? "argument count unknown"
            : maxArgs < 0 || maxArgs == int.MaxValue ? minArgs + "+ arguments"
            : minArgs == maxArgs ? minArgs + " argument" + (minArgs == 1 ? "" : "s")
            : minArgs + "-" + maxArgs + " arguments";
        string detail = "Argument " + (argumentIndex + 1) + ": accepts " + expected;
        if (!string.IsNullOrWhiteSpace(activeName))
            detail += ": " + activeName;
        return detail;
    }
}
