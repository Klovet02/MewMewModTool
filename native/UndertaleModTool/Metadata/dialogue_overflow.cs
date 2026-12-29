using System;
using System.Collections.Generic;
using System.Text.RegularExpressions;

namespace UndertaleModTool;

internal static class DialogueOverflow
{
    private enum Kind { Text, Space, Padding, Break, Control, Portrait }

    private readonly record struct Token(int Start, int End, Kind Type, char Value);

    internal readonly record struct LineUsage(int Used, int Limit);
    internal sealed class Meter
    {
        internal readonly List<LineUsage> Lines = new();
        internal int Overflow;
        internal int Remaining
        {
            get
            {
                if (Overflow > 0)
                    return 0;
                int remaining = 0;
                foreach (var line in Lines)
                    remaining += Math.Max(0, line.Limit - line.Used);
                return remaining;
            }
        }
    }

    private static readonly Regex TyperContext = new(
        @"\bglobal\.typer\s*=(?!=)\s*(?<type>\d+)(?=\s*(?:;|\r?\n|}|$))|\bglobal\.typer\s*=(?!=)|\b(?:c_speaker|scr_speaker|scr_anyface|scr_anyface_next|c_facenext)\s*\(",
        RegexOptions.Compiled | RegexOptions.CultureInvariant);

    private static readonly Regex WriterConsumer = new(
        @"\b(?:(?<box>d_make|d_make_plat)\s*\(|(?:instance_create|instance_create_depth|instance_create_layer|i_cr)\s*\([^;{}\r\n]*?\b(?<object>obj_writer|obj_dialoguer|obj_dialoguer_plat)\b)",
        RegexOptions.Compiled | RegexOptions.CultureInvariant);

    private static List<int> BracePath(string clean, int start, int end)
    {
        var path = new List<int>();
        for (int i = start; i < end; i++)
        {
            if (clean[i] == '{')
                path.Add(i);
            else if (clean[i] == '}' && path.Count != 0)
                path.RemoveAt(path.Count - 1);
        }
        return path;
    }

    private static bool IsEnclosingPath(List<int> candidate, List<int> target)
    {
        if (candidate.Count > target.Count)
            return false;
        for (int i = 0; i < candidate.Count; i++)
            if (candidate[i] != target[i])
                return false;
        return true;
    }

    internal sealed class TyperCursor
    {
        private readonly string clean;
        private readonly List<int?> values = new() { null };
        private readonly List<int> path = new() { -1 };
        internal IReadOnlyList<int> Path => path;
        private Match next;
        private int cursor;

        internal TyperCursor(string clean, int start)
        {
            this.clean = clean;
            cursor = start;
            next = TyperContext.Match(clean, start);
        }

        private void Advance(int end)
        {
            for (; cursor < end; cursor++)
            {
                if (clean[cursor] == '{')
                {
                    values.Add(values[^1]);
                    path.Add(cursor);
                }
                else if (clean[cursor] == '}' && values.Count > 1)
                {
                    values.RemoveAt(values.Count - 1);
                    path.RemoveAt(path.Count - 1);
                }
            }
        }

        internal int? At(int message)
        {
            while (next.Success && next.Index < message)
            {
                Advance(next.Index);
                values[^1] = int.TryParse(next.Groups["type"].Value, out int typer) ? typer : null;
                next = next.NextMatch();
            }
            Advance(message);
            return values[^1];
        }
    }

    internal sealed class WriterIndex
    {
        private readonly Dictionary<int, List<(int Offset, bool Standalone)>> consumers = new();

        internal WriterIndex(string clean, int start, int end)
        {
            var path = new List<int> { -1 };
            int cursor = start;
            for (Match match = WriterConsumer.Match(clean, start); match.Success && match.Index < end; match = match.NextMatch())
            {
                for (; cursor < match.Index; cursor++)
                {
                    if (clean[cursor] == '{')
                        path.Add(cursor);
                    else if (clean[cursor] == '}' && path.Count > 1)
                        path.RemoveAt(path.Count - 1);
                }
                if (!consumers.TryGetValue(path[^1], out var entries))
                    consumers.Add(path[^1], entries = new());
                entries.Add((match.Index, match.Groups["object"].Value == "obj_writer"));
            }
        }

        internal bool IsStandalone(int message, IReadOnlyList<int> path)
        {
            int earliest = int.MaxValue;
            bool standalone = false;
            foreach (int scope in path)
            {
                if (!consumers.TryGetValue(scope, out var entries))
                    continue;
                int low = 0, high = entries.Count;
                while (low < high)
                {
                    int middle = low + (high - low) / 2;
                    if (entries[middle].Offset < message)
                        low = middle + 1;
                    else
                        high = middle;
                }
                if (low < entries.Count && entries[low].Offset < earliest)
                {
                    earliest = entries[low].Offset;
                    standalone = entries[low].Standalone;
                }
            }
            return standalone;
        }
    }

    internal static int? FindTyperOverride(string clean, int start, int message)
    {
        if (string.IsNullOrEmpty(clean) || start < 0 || message <= start || message > clean.Length)
            return null;

        var target = BracePath(clean, start, message);
        int? result = null;
        var path = new List<int>();
        int cursor = start;
        foreach (Match match in TyperContext.Matches(clean, start))
        {
            if (match.Index >= message)
                break;
            for (; cursor < match.Index; cursor++)
            {
                if (clean[cursor] == '{')
                    path.Add(cursor);
                else if (clean[cursor] == '}' && path.Count != 0)
                    path.RemoveAt(path.Count - 1);
            }
            if (IsEnclosingPath(path, target))
                result = int.TryParse(match.Groups["type"].Value, out int typer) ? typer : null;
        }
        return result;
    }

    internal static bool UsesStandaloneWriter(string clean, int start, int message, int end)
    {
        if (string.IsNullOrEmpty(clean) || start < 0 || message < start ||
            message >= end || end > clean.Length)
            return false;

        var target = BracePath(clean, start, message);
        var path = new List<int>(target);
        int cursor = message;
        foreach (Match match in WriterConsumer.Matches(clean, message))
        {
            if (match.Index >= end)
                break;
            for (; cursor < match.Index; cursor++)
            {
                if (clean[cursor] == '{')
                    path.Add(cursor);
                else if (clean[cursor] == '}' && path.Count != 0)
                    path.RemoveAt(path.Count - 1);
            }
            if (IsEnclosingPath(path, target))
                return match.Groups["object"].Value == "obj_writer";
        }
        return false;
    }

    internal static bool IsExemptTyper(int? typer) => typer is 666 or 667;

    internal static List<(int Start, int End)> Find(string text, int width = 33,
        bool portrait = false, bool pink = false, bool battle = false, bool platform = false,
        bool japanese = false, bool autoAster = true, int? typer = null, Meter meter = null)
    {
        var result = new List<(int Start, int End)>();
        if (meter != null)
        {
            meter.Lines.Clear();
            meter.Overflow = 0;
        }
        if (text == null || (text.Length == 0 && meter == null) || IsExemptTyper(typer))
            return result;
        if (typer.HasValue)
            pink = typer == 97;

        var tokens = Tokenize(text);
        int line = 0, column = 0, lastSpace = -1, lastSpaceColumn = 0;
        bool aster = false;
        int Limit() => battle ? (portrait ? 29 : 37) :
            pink && !platform ? 23 : portrait ? 26 : Math.Max(1, width);
        int overflow = tokens.Count;
        for (int i = 0; i < tokens.Count; i++)
        {
            var token = tokens[i];
            if (token.Type == Kind.Portrait)
            {
                portrait = token.Value != '0';
                continue;
            }
            if (token.Type == Kind.Control)
                continue;
            if (token.Type == Kind.Break)
            {
                meter?.Lines.Add(new LineUsage(column, Limit()));
                line++;
                column = aster && autoAster && !japanese &&
                    (i + 1 >= tokens.Count || tokens[i + 1].Value != '*') ? 2 : 0;
                lastSpace = -1;
                if (line >= 3)
                {
                    overflow = i + 1;
                    break;
                }
                continue;
            }

            int limit = Limit();
            if (token.Value == '*')
                aster = true;
            if (token.Type == Kind.Space)
            {
                lastSpace = i;
                lastSpaceColumn = column + 1;
            }

            if (column >= limit)
            {
                bool wrapAtSpace = lastSpace >= 0 && tokens[lastSpace].Start >= 2;
                int next = wrapAtSpace ? lastSpace + 1 : i;
                meter?.Lines.Add(new LineUsage(wrapAtSpace ? Math.Min(column, lastSpaceColumn) : column, limit));
                line++;
                if (line >= 3)
                {
                    overflow = next;
                    break;
                }
                column = aster && autoAster ? 2 : 0;
                lastSpace = -1;
                i = next - 1;
                continue;
            }
            column++;
        }

        if (meter != null && line < 3)
        {
            meter.Lines.Add(new LineUsage(column, Limit()));
            while (meter.Lines.Count < 3)
                meter.Lines.Add(new LineUsage(0, Math.Max(1, Limit() - (aster && autoAster ? 2 : 0))));
        }

        for (int i = overflow; i < tokens.Count; i++)
        {
            var token = tokens[i];
            if (token.Type != Kind.Text && token.Type != Kind.Space)
                continue;
            if (meter != null)
                meter.Overflow++;
            if (result.Count != 0 && result[^1].End == token.Start)
                result[^1] = (result[^1].Start, token.End);
            else
                result.Add((token.Start, token.End));
        }
        return result;
    }

    private static List<Token> Tokenize(string text)
    {
        var tokens = new List<Token>();
        for (int i = 0; i < text.Length;)
        {
            int start = i;
            char c = text[i++];
            bool literal = false;
            if (c == (char)96 && i < text.Length)
            {
                start = i;
                c = text[i++];
                literal = true;
            }
            else if (c == '\\' && i < text.Length)
            {
                char next = text[i];
                if (next == 'n' || next == 'r')
                {
                    i++;
                    tokens.Add(new Token(start, i, Kind.Break, '\n'));
                    continue;
                }
                if (next == '"' || next == '\'')
                {
                    i++;
                    c = next;
                    literal = true;
                }
                else
                {
                    if (next == '\\')
                        i++;
                    char command = i < text.Length ? text[i++] : '\0';
                    char argument = i < text.Length ? text[i++] : '\0';
                    tokens.Add(new Token(start, i, command == 'F' && argument != '\0'
                        ? Kind.Portrait : Kind.Control, argument));
                    continue;
                }
            }
            if (char.IsHighSurrogate(c) && i < text.Length && char.IsLowSurrogate(text[i]))
                i++;
            if (!literal && c == '^')
            {
                if (i < text.Length)
                    i++;
                tokens.Add(new Token(start, i, Kind.Control, c));
                continue;
            }
            if (!literal && c == '\r' && i < text.Length && text[i] == '\n')
                i++;
            Kind type = !literal && (c == '&' || c == '\n' || c == '\r') ? Kind.Break :
                !literal && (c == '/' || c == '%') ? Kind.Control :
                !literal && c == '|' ? Kind.Padding :
                c == ' ' ? Kind.Space : Kind.Text;
            tokens.Add(new Token(start, i, type, c));
        }
        return tokens;
    }
}
