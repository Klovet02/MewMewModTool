using System;
using UndertaleModLib;
using UndertaleModLib.Compiler;
using UndertaleModLib.Models;

namespace UndertaleModTool;

internal static class FeatherFunctionArity
{
    private static void merge_arity(ref bool found, ref int minArgs, ref int maxArgs, int candidateMin, int candidateMax)
    {
        if (candidateMin < 0 || candidateMax < candidateMin)
            return;
        if (!found)
        {
            minArgs = candidateMin;
            maxArgs = candidateMax;
            found = true;
            return;
        }
        minArgs = Math.Min(minArgs, candidateMin);
        maxArgs = Math.Max(maxArgs, candidateMax);
    }

    internal static bool find(string source, string clean, UndertaleData data, FeatherResourceCache cache,
        string name, bool documented, int documentedMin, int documentedMax, Func<string> project_source,
        out int minArgs, out int maxArgs)
    {
        minArgs = maxArgs = -1;
        if (documented)
        {
            minArgs = documentedMin;
            maxArgs = documentedMax;
            return true;
        }

        bool found = false;
        cache.init(data);
        cache.init_builtin_arities(data);
        if (NativeIdentifierScope.try_extract_function_signature(source, clean, name, out _, out int localMin, out int localMax))
        {
            merge_arity(ref found, ref minArgs, ref maxArgs, localMin, localMax);
        }
        else if (cache.ResourceObjectCache.TryGetValue(name, out var resource) && resource is UndertaleScript script && script.Code != null)
        {
            int scriptArgs = script.Code.ArgumentsCount;
            if (scriptArgs > 0)
                merge_arity(ref found, ref minArgs, ref maxArgs, scriptArgs, scriptArgs);
        }

        if (cache.BuiltinFunctionArityCache.TryGetValue(name, out var builtin))
            merge_arity(ref found, ref minArgs, ref maxArgs, builtin.Min, builtin.Max);

        if (FeatherFunctionDocs.get_arity(name, out int metadataMin, out int metadataMax))
            merge_arity(ref found, ref minArgs, ref maxArgs, metadataMin, metadataMax);

        if (!found)
        {
            string globalSource = project_source?.Invoke();
            if (!string.IsNullOrEmpty(globalSource) && NativeIdentifierScope.try_extract_function_signature(globalSource, NativeIdentifierScope.strip_strings_and_comments(globalSource), name, out _, out int globalMin, out int globalMax))
                merge_arity(ref found, ref minArgs, ref maxArgs, globalMin, globalMax);
        }
        return found;
    }
}
