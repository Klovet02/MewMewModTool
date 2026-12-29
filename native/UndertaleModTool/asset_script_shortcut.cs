using System;

internal static class AssetCollectionScriptShortcut
{
    internal static string ReadableName(string rawName)
    {
        if (string.IsNullOrEmpty(rawName))
            return rawName ?? "";
        const string global = "gml_GlobalScript_";
        const string script = "gml_Script_";
        if (rawName.StartsWith(global, StringComparison.OrdinalIgnoreCase))
            return rawName.Substring(global.Length);
        if (rawName.StartsWith(script, StringComparison.OrdinalIgnoreCase))
            return rawName.Substring(script.Length);
        return rawName;
    }

    internal static string ScriptEntryLabel(
        string scriptName, string codeName, string parentScriptName, bool isChild)
    {
        if (!isChild)
            return scriptName ?? "";
        return Label(string.IsNullOrWhiteSpace(codeName) ? scriptName : codeName,
            parentScriptName);
    }

    internal static object SelectOpenTarget(
        object resource, object code, bool isScript, bool isFunction,
        bool hierarchicalScripts, bool isYyc)
    {
        if (code != null &&
            (isFunction || (isScript && hierarchicalScripts && !isYyc)))
            return code;
        return resource;
    }

    internal static string Label(string functionName, string parentScriptName)
    {
        string name = ReadableName(functionName);
        if (string.IsNullOrWhiteSpace(parentScriptName))
            return name;
        string parent = ReadableName(parentScriptName);
        if (string.IsNullOrWhiteSpace(parent) ||
            string.Equals(name, parent, StringComparison.OrdinalIgnoreCase))
            return name;
        return parent + " › " + name;
    }
}
