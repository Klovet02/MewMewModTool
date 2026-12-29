using System;
using System.Collections.Generic;
using System.Globalization;
using System.Text.RegularExpressions;

internal readonly record struct DeltaruneFlagArrayRanges(int? FlagCount, int? TempflagCount);

internal static class DeltaruneFlagArrayRangeDetector
{
    private static readonly Regex Initialization = new(
        @"\bfor\s*\(\s*(?:var\s+)?(?<index>[A-Za-z_]\w*)\s*=\s*0\s*;\s*\k<index>\s*(?<relation><=|<)\s*(?<limit>\d+)\s*;\s*(?:\+\+\s*\k<index>|\k<index>\s*(?:\+\+|\+=\s*1|=\s*\k<index>\s*\+\s*1))\s*\)\s*(?<braced>\{)?\s*(?<![A-Za-z0-9_.])global\.(?<array>flag|tempflag)\s*\[\s*\k<index>\s*\]\s*=\s*0\s*;\s*(?(braced)\})",
        RegexOptions.CultureInvariant);

    internal static DeltaruneFlagArrayRanges Detect(IEnumerable<string> sources)
    {
        int? flagCount = null;
        int? tempflagCount = null;
        if (sources == null)
            return new DeltaruneFlagArrayRanges(flagCount, tempflagCount);

        foreach (string source in sources)
        {
            if (string.IsNullOrWhiteSpace(source))
                continue;

            string code = MaskNonCode(source);
            foreach (Match match in Initialization.Matches(code))
            {
                if (!int.TryParse(match.Groups["limit"].Value, NumberStyles.None,
                    CultureInfo.InvariantCulture, out int limit))
                    continue;
                if (match.Groups["relation"].Value == "<=")
                {
                    if (limit == int.MaxValue)
                        continue;
                    limit++;
                }
                if (limit <= 0)
                    continue;

                if (match.Groups["array"].Value == "flag")
                    flagCount = Math.Max(flagCount ?? 0, limit);
                else
                    tempflagCount = Math.Max(tempflagCount ?? 0, limit);
            }
        }
        return new DeltaruneFlagArrayRanges(flagCount, tempflagCount);
    }

    private static string MaskNonCode(string source)
    {
        char[] code = source.ToCharArray();
        for (int i = 0; i < source.Length;)
        {
            int start = i;
            if (source[i] == '/' && i + 1 < source.Length && source[i + 1] == '/')
            {
                i += 2;
                while (i < source.Length && source[i] != '\r' && source[i] != '\n')
                    i++;
            }
            else if (source[i] == '/' && i + 1 < source.Length && source[i + 1] == '*')
            {
                i += 2;
                while (i + 1 < source.Length &&
                    !(source[i] == '*' && source[i + 1] == '/'))
                    i++;
                i = Math.Min(source.Length, i + 2);
            }
            else if (source[i] == '"' || source[i] == '\'')
            {
                char quote = source[i];
                bool verbatim = quote == '"' && i > 0 && source[i - 1] == '@';
                if (verbatim)
                    start--;
                i++;
                while (i < source.Length)
                {
                    if (!verbatim && source[i] == '\\' && i + 1 < source.Length)
                    {
                        i += 2;
                        continue;
                    }
                    if (source[i] == quote)
                    {
                        if (verbatim && i + 1 < source.Length && source[i + 1] == quote)
                        {
                            i += 2;
                            continue;
                        }
                        i++;
                        break;
                    }
                    i++;
                }
            }
            else
            {
                i++;
                continue;
            }

            for (int position = start; position < i; position++)
                if (code[position] != '\r' && code[position] != '\n')
                    code[position] = ' ';
        }
        return new string(code);
    }
}
