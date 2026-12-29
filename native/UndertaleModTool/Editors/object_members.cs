using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.RegularExpressions;
using UndertaleModLib;
using UndertaleModLib.Compiler;
using UndertaleModLib.Models;

namespace UndertaleModTool;

internal static class FeatherObjectMembers
{
    internal sealed class ObjectMemberCandidate
    {
        public string Name;
        public string Category;
        public string Owner;
        public string Source;
        public string Signature;
    }

    internal static void collect_members(BuiltinList builtins, string source, string ownerName, string sourceLabel, bool inherited,
        Dictionary<string, ObjectMemberCandidate> members, int withCaret = -1, bool script_scope = false)
    {
        if (string.IsNullOrEmpty(source) || members == null)
            return;
        string clean = NativeIdentifierScope.strip_strings_and_comments(source);
        var locals = new HashSet<string>(StringComparer.Ordinal);
        var script_symbols = script_scope ? GmlSourceSymbols.analyze(source) : null;
        var script_globals = new HashSet<string>(StringComparer.Ordinal);
        if (script_scope)
            foreach (Match declaration in Regex.Matches(clean, @"\bglobalvar\s+([^;\r\n]+)"))
                foreach (string part in NativeIdentifierScope.split_top_level_arguments(declaration.Groups[1].Value))
                {
                    Match name = Regex.Match(part.Trim(), @"^([A-Za-z_]\w*)");
                    if (name.Success)
                        script_globals.Add(name.Groups[1].Value);
                }
        var builtin_names = builtin_variables(builtins);
        bool hasWith = clean.Contains("with", StringComparison.Ordinal);
        var withScopes = hasWith ? new GmlWithAutocompleteScope.ScopeIndex(clean) : null;
        bool owns_offset(int offset) => withCaret >= 0
            ? withScopes?.same_scope(withCaret, offset) == true
            : withScopes?.belongs_to_owner(script_scope ? offset + 1 : offset, ownerName) != false;

        foreach (Match declaration in Regex.Matches(clean, @"\bvar\s+([^;\r\n]+)"))
        {
            foreach (string part in NativeIdentifierScope.split_top_level_arguments(declaration.Groups[1].Value))
            {
                Match name = Regex.Match(part.Trim(), @"^([A-Za-z_]\w*)");
                if (name.Success)
                    locals.Add(name.Groups[1].Value);
            }
        }
        foreach (Match function in Regex.Matches(clean, @"\bfunction(?:\s+[A-Za-z_]\w*)?\s*\(([^)]*)\)"))
        {
            foreach (string part in NativeIdentifierScope.split_top_level_arguments(function.Groups[1].Value))
            {
                Match name = Regex.Match(part.Trim(), @"^([A-Za-z_]\w*)");
                if (name.Success)
                    locals.Add(name.Groups[1].Value);
            }
        }

        Action<string, string, int, bool> addMember = (name, category, offset, explicitSelf) =>
        {
            if (string.IsNullOrWhiteSpace(name))
                return;
            if (!explicitSelf && (script_symbols == null ? locals.Contains(name) :
                script_globals.Contains(name) || script_symbols.MacroNames.Contains(name) ||
                GmlSourceSymbols.binding_at(script_symbols, name, offset) != GmlSourceSymbols.SourceBindingKind.None))
                return;
            if (name is "self" or "other" or "global" or "argument" or "argument_count")
                return;
            if (builtin_names.ContainsKey(name))
                return;
            if (members.ContainsKey(name))
                return;

            string signature = name;
            string resolvedCategory = category;
            if (offset >= 0 && offset < clean.Length)
            {
                int p = offset;
                while (p < clean.Length && char.IsWhiteSpace(clean[p]))
                    p++;
                if (p < clean.Length && clean[p] == '=')
                {
                    p++;
                    while (p < clean.Length && char.IsWhiteSpace(clean[p]))
                        p++;
                    if (p + 8 <= clean.Length && clean.AsSpan(p).StartsWith("function".AsSpan(), StringComparison.Ordinal))
                    {
                        int open = clean.IndexOf('(', p + 8);
                        int close = open >= 0 ? NativeIdentifierScope.find_matching_paren(clean, open) : -1;
                        string args = open >= 0 && close > open ? source.Substring(open + 1, close - open - 1).Trim() : string.Empty;
                        signature = name + "(" + args + ")";
                        resolvedCategory = "Member.Method";
                    }
                }
            }

            members[name] = new ObjectMemberCandidate
            {
                Name = name,
                Category = resolvedCategory,
                Owner = ownerName,
                Source = sourceLabel,
                Signature = member_popup.description(
                    signature, ownerName, inherited)
            };
        };

        foreach (Match match in Regex.Matches(clean, @"\bself\s*\.\s*([A-Za-z_]\w*)"))
        {
            if (!owns_offset(match.Index))
                continue;
            string name = match.Groups[1].Value;
            int after = match.Groups[1].Index + match.Groups[1].Length;
            int p = after;
            while (p < clean.Length && char.IsWhiteSpace(clean[p]))
                p++;
            string category = p < clean.Length && clean[p] == '(' ? "Member.Method" : "Member.Variable";
            addMember(name, category, p, true);
        }

        var assignment = new Regex(@"(?<![A-Za-z0-9_\.])([A-Za-z_]\w*)\s*(\+\+|--|\+=|-=|\*=|/=|%=|\|=|&=|\^=|<<=|>>=|=(?!=))", RegexOptions.Compiled);
        foreach (Match match in assignment.Matches(clean))
        {
            if (!owns_offset(match.Index))
                continue;
            if (script_symbols != null)
            {
                int previous = match.Index - 1;
                while (previous >= 0 && char.IsWhiteSpace(clean[previous]))
                    previous--;
                if ((previous >= 0 && clean[previous] == '.') ||
                    script_symbols.EnumDeclarationOffsets.Contains(match.Groups[1].Index))
                    continue;
            }
            string name = match.Groups[1].Value;
            string op = match.Groups[2].Value;
            int operatorOffset = match.Groups[2].Index;
            string category = "Member.Variable";
            addMember(name, category, operatorOffset, false);
        }
    }

    internal static Dictionary<string, VariableInfo> builtin_variables(BuiltinList builtins)
    {
        var result = new Dictionary<string, VariableInfo>(StringComparer.OrdinalIgnoreCase);
        if (builtins == null)
            return result;
        foreach (var dictionary in new[] { builtins.GlobalVars, builtins.GlobalArrayVars, builtins.InstanceVars, builtins.InstanceLimitedVars })
        {
            if (dictionary == null)
                continue;
            foreach (var pair in dictionary)
                if (!string.IsNullOrWhiteSpace(pair.Key) && pair.Value != null)
                    result[pair.Key] = pair.Value;
        }
        return result;
    }

    internal static IEnumerable<(int EventType, UndertaleGameObject.Event Event, UndertaleCode Code)> enumerate_event_code(UndertaleGameObject gameObject)
    {
        if (gameObject?.Events == null)
            yield break;
        for (int eventType = 0; eventType < gameObject.Events.Count; eventType++)
        {
            var events = gameObject.Events[eventType];
            if (events == null)
                continue;
            foreach (var evt in events)
            {
                if (evt?.Actions == null)
                    continue;
                UndertaleCode code = evt.Actions
                    .Select(action => action?.CodeId)
                    .FirstOrDefault(candidate => candidate != null);
                if (code != null)
                    yield return (eventType, evt, code);
            }
        }
    }

}
