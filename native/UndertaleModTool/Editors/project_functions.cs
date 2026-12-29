using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.RegularExpressions;
using UndertaleModLib;
using UndertaleModLib.Compiler;
using UndertaleModLib.Models;

namespace UndertaleModTool;

internal sealed class FeatherProjectFunctions
{
    internal readonly HashSet<string> GlobalFunctionNames = new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<string, UndertaleCode> signature_owners = new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<UndertaleCode, string> sources = new(ReferenceEqualityComparer.Instance);
    private readonly Dictionary<string, (string Signature, int Min, int Max)> signatures = new(StringComparer.OrdinalIgnoreCase);
    private long compilation_revision = -1;

    internal void clear()
    {
        GlobalFunctionNames.Clear();
        signature_owners.Clear();
        sources.Clear();
        signatures.Clear();
        compilation_revision = -1;
    }

    internal void init(FeatherResourceCache cache, UndertaleData data)
    {
        cache.init(data);
        if (data == null)
            return;
        if (compilation_revision != data.compilation_revision)
        {
            clear();
            compilation_revision = data.compilation_revision;
            if (data.Functions != null)
                foreach (var function in data.Functions)
                {
                    string name = function?.Name?.Content;
                    if (!string.IsNullOrEmpty(name))
                        GlobalFunctionNames.Add(name.StartsWith("gml_Script_", StringComparison.Ordinal) ? name.Substring(11) : name);
                }
        }
        if (data.GlobalFunctions != null)
            foreach (string name in data.GlobalFunctions.GetFunctionNames())
                if (!string.IsNullOrEmpty(name))
                    GlobalFunctionNames.Add(name);
    }

    internal void cache_source(UndertaleCode code, string source)
    {
        if (code == null)
            return;
        if (sources.TryGetValue(code, out string previous) && previous == source)
            return;
        foreach (string name in signature_owners.Where(pair => ReferenceEquals(pair.Value, code)).Select(pair => pair.Key).ToArray())
        {
            signature_owners.Remove(name);
            signatures.Remove(name);
        }
        sources[code] = source;
        if (string.IsNullOrEmpty(source))
            return;
        string clean = NativeIdentifierScope.strip_strings_and_comments(source);
        foreach (Match match in Regex.Matches(clean, @"\bfunction\s+([A-Za-z_][A-Za-z0-9_]*)\s*\("))
        {
            string name = match.Groups[1].Value;
            if (NativeIdentifierScope.try_extract_function_signature(source, clean, name, out string signature, out int minArgs, out int maxArgs))
            {
                GlobalFunctionNames.Add(name);
                signatures[name] = (signature, minArgs, maxArgs);
                signature_owners[name] = code;
            }
        }
    }

    internal string find_source(FeatherResourceCache cache, UndertaleData data, string identifier,
        UndertaleScript script, Func<UndertaleData, UndertaleCode, string> decompile)
    {
        init(cache, data);
        if (data == null || string.IsNullOrWhiteSpace(identifier))
            return null;
        if (signature_owners.TryGetValue(identifier, out var owner))
        {
            string cachedSource = decompile(data, owner);
            cache_source(owner, cachedSource);
            if (signatures.ContainsKey(identifier))
                return cachedSource;
        }
        var code = data.Code?.FirstOrDefault(c => c?.Name?.Content == "gml_GlobalScript_" + identifier) ??
            script?.Code ?? data.Code?.FirstOrDefault(c => c?.Name?.Content == "gml_Script_" + identifier);
        if (code == null)
            return null;
        string source = decompile(data, code);
        cache_source(code, source);
        return source;
    }
}
