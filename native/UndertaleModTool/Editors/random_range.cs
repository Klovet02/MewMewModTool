using System;
using System.Collections.Generic;
using System.Linq;

namespace UndertaleModTool;

internal static class FeatherRandomRange
{
    private const double PreviewStepsPerSecond = 30.0;

    internal static bool get_range(string source, string identifier, int offset, out string rangeLine)
    {
        rangeLine = null;
        string name = identifier?.ToLowerInvariant();
        int expectedArguments;
        bool exclusiveUpperBound;
        bool startsAtZero;
        switch (name)
        {
            case "irandom":
                expectedArguments = 1;
                exclusiveUpperBound = false;
                startsAtZero = true;
                break;
            case "irandom_range":
                expectedArguments = 2;
                exclusiveUpperBound = false;
                startsAtZero = false;
                break;
            case "irandomx":
            case "randint":
                expectedArguments = 1;
                exclusiveUpperBound = true;
                startsAtZero = true;
                break;
            case "irandomx_range":
            case "randint_range":
                expectedArguments = 2;
                exclusiveUpperBound = true;
                startsAtZero = false;
                break;
            default:
                return false;
        }

        if (!get_hover_fn_paren(source, identifier, offset, out int openParen) ||
            !get_call_args(source, openParen, out List<(int Start, int End)> arguments) ||
            arguments.Count != expectedArguments)
            return false;

        string firstText = GetArgumentText(source, arguments[0]);
        string secondText = expectedArguments == 2 ? GetArgumentText(source, arguments[1]) : null;
        if (string.IsNullOrWhiteSpace(firstText) || (expectedArguments == 2 && string.IsNullOrWhiteSpace(secondText)))
            return false;

        bool firstKnown = eval_const_range(firstText, out double firstValue);
        double secondValue = 0.0;
        bool secondKnown = expectedArguments == 1 || eval_const_range(secondText, out secondValue);
        if (firstKnown && secondKnown)
        {
            double first = startsAtZero ? 0.0 : firstValue;
            double second = expectedArguments == 1 ? firstValue : secondValue;
            if (exclusiveUpperBound)
                second -= 1.0;
            long a = (long)Math.Floor(first);
            long b = (long)Math.Floor(second);
            long low = Math.Min(a, b);
            long high = Math.Max(a, b);
            rangeLine = "Picking through " + low.ToString(System.Globalization.CultureInfo.InvariantCulture) + " and " + high.ToString(System.Globalization.CultureInfo.InvariantCulture);
            return true;
        }

        string startDisplay = startsAtZero ? "0" : firstText;
        string endDisplay = expectedArguments == 1 ? firstText : secondText;
        if (exclusiveUpperBound)
            endDisplay = FormatExclusiveRangeEnd(endDisplay);
        if (startDisplay.IndexOf('\n') >= 0 || startDisplay.IndexOf('\r') >= 0 || endDisplay.IndexOf('\n') >= 0 || endDisplay.IndexOf('\r') >= 0)
            return false;
        rangeLine = "Picking through " + startDisplay + " and " + endDisplay;
        return true;
    }

    private static bool get_hover_fn_paren(string source, string identifier, int offset, out int openParen)
    {
        openParen = -1;
        if (string.IsNullOrEmpty(source) || string.IsNullOrEmpty(identifier) || source.Length == 0)
            return false;

        int index = Math.Min(Math.Max(offset, 0), source.Length - 1);
        if (!(char.IsLetterOrDigit(source[index]) || source[index] == '_'))
        {
            if (index == 0 || !(char.IsLetterOrDigit(source[index - 1]) || source[index - 1] == '_'))
                return false;
            index--;
        }

        int start = index;
        while (start > 0 && (char.IsLetterOrDigit(source[start - 1]) || source[start - 1] == '_'))
            start--;
        int end = index + 1;
        while (end < source.Length && (char.IsLetterOrDigit(source[end]) || source[end] == '_'))
            end++;
        if (!string.Equals(source.Substring(start, end - start), identifier, StringComparison.Ordinal))
            return false;

        int scan = end;
        while (scan < source.Length && char.IsWhiteSpace(source[scan]))
            scan++;
        if (scan >= source.Length || source[scan] != '(')
            return false;
        openParen = scan;
        return true;
    }

    private static bool eval_const_range(string expression, out double value)
    {
        value = 0.0;
        if (string.IsNullOrWhiteSpace(expression))
            return false;
        if (!eval_pitch(expression, out value, out bool randomized))
            return false;
        return !randomized && !double.IsNaN(value) && !double.IsInfinity(value);
    }

    private static string FormatExclusiveRangeEnd(string expression)
    {
        string value = expression?.Trim() ?? string.Empty;
        if (IsSimpleGmlIdentifier(value) || double.TryParse(value, System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out _))
            return value + " - 1";
        return "(" + value + ") - 1";
    }

    internal static string GetArgumentText(string source, (int Start, int End) range)
        => source.Substring(range.Start, Math.Max(0, range.End - range.Start)).Trim();

    internal static bool IsSimpleGmlIdentifier(string text)
    {
        if (string.IsNullOrWhiteSpace(text) || !(char.IsLetter(text[0]) || text[0] == '_'))
            return false;
        for (int i = 1; i < text.Length; i++)
        {
            if (!(char.IsLetterOrDigit(text[i]) || text[i] == '_'))
                return false;
        }
        return true;
    }

    internal static bool get_call_args(string source, int openParen, out List<(int Start, int End)> arguments)
    {
        arguments = new List<(int Start, int End)>();
        int argumentStart = openParen + 1;
        int parenDepth = 0;
        int bracketDepth = 0;
        int braceDepth = 0;
        bool lineComment = false;
        bool blockComment = false;
        char quote = '\0';
        bool escaped = false;

        for (int i = openParen + 1; i < source.Length; i++)
        {
            char c = source[i];
            char next = i + 1 < source.Length ? source[i + 1] : '\0';

            if (lineComment)
            {
                if (c == '\n' || c == '\r')
                    lineComment = false;
                continue;
            }
            if (blockComment)
            {
                if (c == '*' && next == '/')
                {
                    blockComment = false;
                    i++;
                }
                continue;
            }
            if (quote != '\0')
            {
                if (escaped)
                    escaped = false;
                else if (c == '\\')
                    escaped = true;
                else if (c == quote)
                    quote = '\0';
                continue;
            }
            if (c == '/' && next == '/')
            {
                lineComment = true;
                i++;
                continue;
            }
            if (c == '/' && next == '*')
            {
                blockComment = true;
                i++;
                continue;
            }
            if (c == '"' || c == '\'')
            {
                quote = c;
                continue;
            }

            if (c == '(')
            {
                parenDepth++;
                continue;
            }
            if (c == ')')
            {
                if (parenDepth > 0)
                {
                    parenDepth--;
                    continue;
                }
                if (bracketDepth == 0 && braceDepth == 0)
                {
                    arguments.Add((argumentStart, i));
                    return true;
                }
                continue;
            }
            if (c == '[')
            {
                bracketDepth++;
                continue;
            }
            if (c == ']')
            {
                if (bracketDepth > 0)
                    bracketDepth--;
                continue;
            }
            if (c == '{')
            {
                braceDepth++;
                continue;
            }
            if (c == '}')
            {
                if (braceDepth > 0)
                    braceDepth--;
                continue;
            }
            if (c == ',' && parenDepth == 0 && bracketDepth == 0 && braceDepth == 0)
            {
                arguments.Add((argumentStart, i));
                argumentStart = i + 1;
            }
        }
        return false;
    }

    private sealed class GmlPitchExpressionParser
    {
        private readonly string text;
        private int position;
        internal bool UsesRandom { get; private set; }

        internal GmlPitchExpressionParser(string expression)
        {
            text = expression ?? string.Empty;
        }

        internal bool parse_expr(out double value)
        {
            value = 1.0;
            position = 0;
            UsesRandom = false;
            try
            {
                if (!parse_add(out value))
                    return false;
                SkipWhitespace();
                return position == text.Length && !double.IsNaN(value) && !double.IsInfinity(value);
            }
            catch
            {
                value = 1.0;
                return false;
            }
        }

        private bool parse_add(out double value)
        {
            if (!parse_mul(out value))
                return false;
            while (true)
            {
                SkipWhitespace();
                if (Match('+'))
                {
                    if (!parse_mul(out double right))
                        return false;
                    value += right;
                }
                else if (Match('-'))
                {
                    if (!parse_mul(out double right))
                        return false;
                    value -= right;
                }
                else
                    return true;
            }
        }

        private bool parse_mul(out double value)
        {
            if (!parse_unary(out value))
                return false;
            while (true)
            {
                SkipWhitespace();
                if (Match('*'))
                {
                    if (!parse_unary(out double right))
                        return false;
                    value *= right;
                }
                else if (Match('/'))
                {
                    if (!parse_unary(out double right) || right == 0.0)
                        return false;
                    value /= right;
                }
                else if (Match('%'))
                {
                    if (!parse_unary(out double right) || right == 0.0)
                        return false;
                    value %= right;
                }
                else
                    return true;
            }
        }

        private bool parse_unary(out double value)
        {
            SkipWhitespace();
            if (Match('+'))
                return parse_unary(out value);
            if (Match('-'))
            {
                if (!parse_unary(out value))
                    return false;
                value = -value;
                return true;
            }
            return parse_primary(out value);
        }

        private bool parse_primary(out double value)
        {
            value = 0.0;
            SkipWhitespace();
            if (Match('('))
            {
                if (!parse_add(out value))
                    return false;
                SkipWhitespace();
                return Match(')');
            }

            if (position < text.Length && (char.IsDigit(text[position]) || text[position] == '.'))
                return parse_num(out value);

            if (position < text.Length && (char.IsLetter(text[position]) || text[position] == '_'))
            {
                string identifier = ParseIdentifier();
                SkipWhitespace();
                if (!Match('('))
                {
                    if (identifier.Equals("pi", StringComparison.OrdinalIgnoreCase))
                    {
                        value = Math.PI;
                        return true;
                    }
                    return false;
                }

                var arguments = new List<double>();
                SkipWhitespace();
                if (!Match(')'))
                {
                    while (true)
                    {
                        if (!parse_add(out double argument))
                            return false;
                        arguments.Add(argument);
                        SkipWhitespace();
                        if (Match(')'))
                            break;
                        if (!Match(','))
                            return false;
                    }
                }
                return eval_fn(identifier, arguments, out value);
            }
            return false;
        }

        private bool parse_num(out double value)
        {
            value = 0.0;
            int start = position;
            bool sawDigit = false;
            while (position < text.Length && char.IsDigit(text[position]))
            {
                sawDigit = true;
                position++;
            }
            if (position < text.Length && text[position] == '.')
            {
                position++;
                while (position < text.Length && char.IsDigit(text[position]))
                {
                    sawDigit = true;
                    position++;
                }
            }
            if (!sawDigit)
            {
                position = start;
                return false;
            }
            if (position < text.Length && (text[position] == 'e' || text[position] == 'E'))
            {
                int exponentStart = position;
                position++;
                if (position < text.Length && (text[position] == '+' || text[position] == '-'))
                    position++;
                int digitsStart = position;
                while (position < text.Length && char.IsDigit(text[position]))
                    position++;
                if (position == digitsStart)
                    position = exponentStart;
            }
            return double.TryParse(text.Substring(start, position - start), System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out value);
        }

        private string ParseIdentifier()
        {
            int start = position;
            while (position < text.Length && (char.IsLetterOrDigit(text[position]) || text[position] == '_'))
                position++;
            return text.Substring(start, position - start);
        }

        private bool eval_fn(string identifier, List<double> arguments, out double value)
        {
            value = 0.0;
            string name = identifier.ToLowerInvariant();
            switch (name)
            {
                case "irandom":
                    if (arguments.Count != 1)
                        return false;
                    UsesRandom = true;
                    return rand_int_range(0.0, arguments[0], out value);
                case "irandom_range":
                    if (arguments.Count != 2)
                        return false;
                    UsesRandom = true;
                    return rand_int_range(arguments[0], arguments[1], out value);
                case "irandomx":
                case "randint":
                    if (arguments.Count != 1)
                        return false;
                    UsesRandom = true;
                    return rand_int_range(0.0, arguments[0] - 1.0, out value);
                case "irandomx_range":
                case "randint_range":
                    if (arguments.Count != 2)
                        return false;
                    UsesRandom = true;
                    return rand_int_range(arguments[0], arguments[1] - 1.0, out value);
                case "random":
                    if (arguments.Count != 1)
                        return false;
                    UsesRandom = true;
                    value = System.Random.Shared.NextDouble() * arguments[0];
                    return true;
                case "random_range":
                    if (arguments.Count != 2)
                        return false;
                    UsesRandom = true;
                    value = arguments[0] + (System.Random.Shared.NextDouble() * (arguments[1] - arguments[0]));
                    return true;
                case "choose":
                    if (arguments.Count < 1)
                        return false;
                    UsesRandom = true;
                    value = arguments[System.Random.Shared.Next(arguments.Count)];
                    return true;
                case "seconds":
                case "scr_seconds":
                    if (arguments.Count != 1)
                        return false;
                    value = arguments[0] * PreviewStepsPerSecond;
                    return true;
                case "abs":
                    if (arguments.Count != 1)
                        return false;
                    value = Math.Abs(arguments[0]);
                    return true;
                case "min":
                    if (arguments.Count < 1)
                        return false;
                    value = arguments.Min();
                    return true;
                case "max":
                    if (arguments.Count < 1)
                        return false;
                    value = arguments.Max();
                    return true;
                case "clamp":
                    if (arguments.Count != 3)
                        return false;
                    value = Math.Max(arguments[1], Math.Min(arguments[2], arguments[0]));
                    return true;
                case "round":
                    if (arguments.Count != 1)
                        return false;
                    value = Math.Round(arguments[0], MidpointRounding.AwayFromZero);
                    return true;
                case "floor":
                    if (arguments.Count != 1)
                        return false;
                    value = Math.Floor(arguments[0]);
                    return true;
                case "ceil":
                case "ceiling":
                    if (arguments.Count != 1)
                        return false;
                    value = Math.Ceiling(arguments[0]);
                    return true;
                case "frac":
                    if (arguments.Count != 1)
                        return false;
                    value = arguments[0] - Math.Truncate(arguments[0]);
                    return true;
                case "sqrt":
                    if (arguments.Count != 1 || arguments[0] < 0.0)
                        return false;
                    value = Math.Sqrt(arguments[0]);
                    return true;
                case "power":
                    if (arguments.Count != 2)
                        return false;
                    value = Math.Pow(arguments[0], arguments[1]);
                    return true;
                case "lerp":
                    if (arguments.Count != 3)
                        return false;
                    value = arguments[0] + ((arguments[1] - arguments[0]) * arguments[2]);
                    return true;
                default:
                    return false;
            }
        }

        private static bool rand_int_range(double first, double second, out double value)
        {
            value = 0.0;
            if (double.IsNaN(first) || double.IsInfinity(first) || double.IsNaN(second) || double.IsInfinity(second))
                return false;
            long a = (long)Math.Floor(first);
            long b = (long)Math.Floor(second);
            long low = Math.Min(a, b);
            long high = Math.Max(a, b);
            double span = (double)high - low + 1.0;
            if (span <= 0.0 || double.IsInfinity(span))
                return false;
            value = low + Math.Floor(System.Random.Shared.NextDouble() * span);
            return true;
        }

        private void SkipWhitespace()
        {
            while (position < text.Length && char.IsWhiteSpace(text[position]))
                position++;
        }

        private bool Match(char expected)
        {
            if (position >= text.Length || text[position] != expected)
                return false;
            position++;
            return true;
        }
    }

    internal static bool eval_pitch(string expression, out double value, out bool randomized)
    {
        value = 1.0;
        randomized = false;
        if (string.IsNullOrWhiteSpace(expression))
            return false;
        var parser = new GmlPitchExpressionParser(expression);
        if (!parser.parse_expr(out value))
            return false;
        randomized = parser.UsesRandom;
        return true;
    }

}
