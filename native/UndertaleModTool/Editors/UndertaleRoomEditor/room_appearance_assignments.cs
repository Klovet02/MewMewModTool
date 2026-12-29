using System;
using System.Globalization;
using System.Text.RegularExpressions;
using UndertaleModLib.Compiler;

internal static class RoomAppearanceAssignments
{
    internal readonly record struct Write(bool Present, string Expression);
    internal readonly record struct Result(Write Sprite, Write Blend, Write Frame);

    private static readonly Regex Writes = new(@"(?:\b(?<field>sprite_index|image_blend|image_index)\s*(?:=(?!=)|(?:<<|>>|[+\-*/%&|^])=|\+\+|--)|(?:\+\+|--)\s*(?:self\s*\.\s*)?(?<field>sprite_index|image_blend|image_index)\b)", RegexOptions.Compiled | RegexOptions.CultureInvariant);
    private static readonly Regex Direct = new(@"^\s*(?:self\s*\.\s*)?$", RegexOptions.Compiled | RegexOptions.CultureInvariant);
    private static readonly Regex Exit = new(@"\b(?:return|exit|throw)\b", RegexOptions.Compiled | RegexOptions.CultureInvariant);
    private static readonly Regex Local = new(@"\bvar\s+[^;{}]*\b(sprite_index|image_blend|image_index)\b", RegexOptions.Compiled | RegexOptions.CultureInvariant);

    internal static Result read(string source)
    {
        if (string.IsNullOrEmpty(source))
            return default;
        string clean = GmlLexicalText.MaskCommentsAndStrings(source, true);
        var matches = Writes.Matches(clean);
        Write sprite = default, blend = default, frame = default;
        int braces = 0, parens = 0, brackets = 0, start = 0, pos = 0;
        int earlyExit = Exit.Match(clean) is { Success: true } exit ? exit.Index : int.MaxValue;
        bool local = Local.IsMatch(clean);
        foreach (Match match in matches)
        {
            for (; pos < match.Index; pos++)
            {
                switch (clean[pos])
                {
                    case '(': parens++; break;
                    case ')': parens--; break;
                    case '[': brackets++; break;
                    case ']': brackets--; break;
                    case '{': braces++; start = pos + 1; break;
                    case '}': braces--; start = pos + 1; break;
                    case ';' when parens == 0 && brackets == 0: start = pos + 1; break;
                }
            }
            string expression = null;
            bool direct = !local && braces == 0 && parens == 0 && brackets == 0 && match.Index < earlyExit &&
                Direct.IsMatch(clean.Substring(start, match.Index - start));
            if (direct && match.Value.TrimEnd().EndsWith("=", StringComparison.Ordinal) &&
                match.Value.Substring(match.Groups["field"].Length).Trim() == "=")
            {
                int end = clean.IndexOf(';', match.Index + match.Length);
                if (end < 0)
                    end = clean.Length;
                expression = clean.Substring(match.Index + match.Length, end - match.Index - match.Length).Trim();
                if (expression.Length == 0)
                    expression = null;
            }
            var write = new Write(true, expression);
            if (match.Groups["field"].Value == "sprite_index")
            {
                if (direct)
                    sprite = write;
            }
            else if (match.Groups["field"].Value == "image_index")
            {
                if (direct)
                    frame = write;
            }
            else
                blend = write;
        }
        return new Result(sprite, blend, frame);
    }

    private static readonly Regex LastFrame = new(@"^\s*(?:(?:self\s*\.\s*)?image_number\s*-\s*1|lastframe\s*\(\s*(?:id|self)?\s*\))\s*$", RegexOptions.Compiled | RegexOptions.CultureInvariant);

    internal static bool find_frame(string expression, int frameCount, out int frame)
    {
        frame = 0;
        if (expression == null)
            return false;
        if (LastFrame.IsMatch(expression))
        {
            frame = frameCount - 1;
            return true;
        }
        if (!double.TryParse(expression, NumberStyles.Float, CultureInfo.InvariantCulture, out double number) ||
            !double.IsFinite(number) || number < int.MinValue || number > int.MaxValue)
            return false;
        frame = (int)number;
        return true;
    }

    internal static void multiply_bgra(byte[] pixels, uint color)
    {
        for (int i = 0; i < pixels.Length; i += 4)
        {
            pixels[i] = (byte)((pixels[i] * (color >> 16 & 255) + 127) / 255);
            pixels[i + 1] = (byte)((pixels[i + 1] * (color >> 8 & 255) + 127) / 255);
            pixels[i + 2] = (byte)((pixels[i + 2] * (color & 255) + 127) / 255);
        }
    }

    internal static Result combine(Result precreate, Result creation) => new(
        creation.Sprite.Present ? creation.Sprite : precreate.Sprite,
        creation.Blend.Present ? creation.Blend : precreate.Blend,
        creation.Frame.Present ? creation.Frame : precreate.Frame);
}
