using System;
using System.Collections.Generic;
using System.Linq;
using System.Globalization;
using UndertaleModLib;
using UndertaleModLib.Models;
using UndertaleModLib.Util;

namespace UndertaleModTool.Collaboration
{
    internal static class IncomingInventory
    {
        private const string GlobalScriptPrefix = "gml_GlobalScript_";
        private const string FunctionPrefix = "gml_Script_";

        internal static IReadOnlyList<GmlResourceInventory.CodeResource> Enumerate(UndertaleData data)
        {
            var result = GmlResourceInventory.Enumerate(data).ToList();
            var existingPaths = new HashSet<string>(result.Select(entry => entry.RelativePath),
                StringComparer.OrdinalIgnoreCase);

            if (data.GlobalInitScripts == null || data.Code == null)
                return result;

            for (int index = 0; index < data.GlobalInitScripts.Count; index++)
            {
                UndertaleCode root = data.GlobalInitScripts[index]?.Code;
                string rootName = root?.Name?.Content;
                if (root == null || root.ParentEntry != null || string.IsNullOrEmpty(rootName))
                    continue;

                if (rootName.StartsWith(GlobalScriptPrefix, StringComparison.Ordinal))
                {
                    string functionName = rootName.Substring(GlobalScriptPrefix.Length);
                    if (!string.IsNullOrEmpty(functionName))
                    {
                        string path = GmlExport.ScriptPath(functionName);
                        if (existingPaths.Add(path))
                            result.Add(new GmlResourceInventory.CodeResource(
                                "script:" + functionName, path, rootName, root));
                    }
                }

                string alias = global_init_path(root, index);
                if (existingPaths.Add(alias))
                    result.Add(new GmlResourceInventory.CodeResource(
                        "script:" + alias.Split('/')[1], alias, rootName, root));
            }

            return result.OrderBy(entry => entry.Key, StringComparer.Ordinal).ToArray();
        }

        internal static string global_init_path(UndertaleCode root, int index)
        {
            string name = root.Name?.Content ?? "";
            string suffix = name.StartsWith(GlobalScriptPrefix, StringComparison.Ordinal)
                ? name.Substring(GlobalScriptPrefix.Length) : "root";
            if (string.IsNullOrWhiteSpace(suffix))
                suffix = "root";
            suffix = new string(suffix.Select(c => char.IsLetterOrDigit(c) || c == '_' ? c : '_')
                .ToArray()).Trim('_');
            if (string.IsNullOrWhiteSpace(suffix))
                suffix = "root";
            return GmlExport.ScriptPath("__mmmt_global_init_" +
                index.ToString("D4", CultureInfo.InvariantCulture) + "_" + suffix);
        }

        internal static Dictionary<string, GmlResourceInventory.CodeResource> ByPath(UndertaleData data) =>
            Enumerate(data).ToDictionary(entry => entry.RelativePath, StringComparer.OrdinalIgnoreCase);

        internal static bool HasScript(UndertaleData data, string name,
            IReadOnlyCollection<string> mappedPaths = null)
        {
            if (string.IsNullOrEmpty(name))
                return false;
            string path = GmlExport.ScriptPath(name);
            if (mappedPaths != null && mappedPaths.Contains(path))
                return true;

            if (name.StartsWith("__mmmt_global_init_", StringComparison.Ordinal) &&
                data.GlobalInitScripts != null)
                for (int i = 0; i < data.GlobalInitScripts.Count; i++)
                {
                    var root = data.GlobalInitScripts[i]?.Code;
                    if (root != null && root.ParentEntry == null && global_init_path(root, i) == path)
                        return true;
                }
            if (data.Scripts?.ByName(name) != null ||
                data.Scripts?.ByName(FunctionPrefix + name) != null)
                return true;

            return data.Code?.ByName(GlobalScriptPrefix + name) != null ||
                   data.Code?.ByName(FunctionPrefix + name) != null;
        }
    }
}
