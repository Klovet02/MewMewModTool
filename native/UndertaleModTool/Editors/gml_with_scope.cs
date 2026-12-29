using System;
using System.Collections.Generic;
using System.Text.RegularExpressions;
using UndertaleModLib.Compiler;

namespace UndertaleModTool;

internal static class GmlWithAutocompleteScope
{
    private static readonly Regex WithPattern = new(
        @"\bwith\s*\(\s*([A-Za-z_]\w*)\s*\)", RegexOptions.Compiled);

    internal sealed class ScopeIndex
    {
        private readonly List<(int Start, int End, string Target)> ranges = new();

        internal ScopeIndex(string clean)
        {
            if (string.IsNullOrEmpty(clean))
                return;

            foreach (Match match in WithPattern.Matches(clean))
            {
                int body = match.Index + match.Length;
                while (body < clean.Length && char.IsWhiteSpace(clean[body]))
                    body++;
                int end = -1;
                if (body < clean.Length && clean[body] == '{')
                {
                    end = find_matching_brace(clean, body);
                    if (end < 0)
                        end = clean.Length;
                }
                else
                {
                    int wordEnd = body;
                    while (wordEnd < clean.Length && is_identifier_char(clean[wordEnd]))
                        wordEnd++;
                    string first = clean.Substring(body, wordEnd - body);
                    if (first is "if" or "for" or "while" or "repeat" or "switch" or "do" or "try" or "catch")
                        continue;

                    int parens = 0;
                    int brackets = 0;
                    int braces = 0;
                    for (int i = body; i < clean.Length; i++)
                    {
                        char c = clean[i];
                        if (c == '(')
                            parens++;
                        else if (c == ')')
                            parens = Math.Max(0, parens - 1);
                        else if (c == '[')
                            brackets++;
                        else if (c == ']')
                            brackets = Math.Max(0, brackets - 1);
                        else if (c == '{')
                            braces++;
                        else if (c == '}')
                        {
                            if (braces == 0)
                            {
                                end = i - 1;
                                break;
                            }
                            braces--;
                        }
                        else if (c == ';' && parens == 0 && brackets == 0 && braces == 0)
                        {
                            end = i;
                            break;
                        }
                    }
                    if (end < 0)
                        end = clean.Length;
                }
                ranges.Add((body, end, match.Groups[1].Value));
            }
        }

        internal List<string> targets_at(int caret)
        {
            var targets = new List<string>();
            if (caret < 0)
                return targets;
            foreach (var range in ranges)
            {
                if (range.Start >= caret)
                    break;
                if (range.End >= caret)
                    targets.Add(range.Target);
            }
            return targets;
        }

        internal bool contains(int offset) => targets_at(offset).Count > 0;

        internal bool belongs_to_owner(int offset, string owner)
        {
            var targets = targets_at(offset);
            string find(int index)
            {
                if (index < 0)
                    return owner;
                string target = targets[index];
                if (target is "self" or "id")
                    return find(index - 1);
                if (target == "other")
                    return find(index - 2);
                return target;
            }
            return string.Equals(find(targets.Count - 1), owner,
                StringComparison.Ordinal);
        }

        internal bool same_scope(int caret, int offset)
        {
            var selected = targets_at(caret);
            if (selected.Count == 0)
                return false;
            var assigned = targets_at(offset);
            if (selected.Count != assigned.Count)
                return false;
            for (int i = 0; i < selected.Count; i++)
                if (!string.Equals(selected[i], assigned[i], StringComparison.Ordinal))
                    return false;
            return true;
        }
    }

    internal static List<string> find_targets(string clean, int caret) =>
        new ScopeIndex(clean).targets_at(caret);

    internal static bool is_in_with_scope(string clean, int offset) =>
        new ScopeIndex(clean).contains(offset);

    internal static bool is_in_same_with_scope(string clean, int caret, int offset) =>
        new ScopeIndex(clean).same_scope(caret, offset);

    private static bool is_identifier_char(char c) =>
        char.IsLetterOrDigit(c) || c == '_';

    private static int find_matching_brace(string source, int open) =>
        GmlLexicalText.FindMatchingDelimiter(source, open, '{', '}');
}
