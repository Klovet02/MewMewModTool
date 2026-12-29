using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.RegularExpressions;
using UndertaleModLib;
using UndertaleModLib.Compiler;
using UndertaleModLib.Models;

namespace UndertaleModTool;

internal sealed class FeatherInstanceInference
{
    internal sealed class InstanceInference
    {
        public readonly HashSet<string> Objects = new(StringComparer.Ordinal);
        public readonly HashSet<string> Sources = new(StringComparer.Ordinal);
    }

    private FeatherResourceCache ResourceCache;
    private long ResourceGeneration = -1;
    private string OwnerObject;
    private string PreCreateSource;
    private string CreateSource;
    private string InferenceSource;
    private string InferenceCodeName;
    private Dictionary<string, InstanceInference> BaseInference;
    private Dictionary<string, InstanceInference> CurrentInference;

    internal Dictionary<string, InstanceInference> get_instance_inference(FeatherResourceCache cache, UndertaleData data,
        string codeName, string source, Func<UndertaleData, UndertaleCode, string> decompile)
    {
        string owner = cache.find_owner(data, codeName);
        string precreate = null, create = null;
        if (!string.IsNullOrEmpty(owner))
        {
            var precreateCode = find_code_by_name(data, "gml_Object_" + owner + "_PreCreate_0");
            var createCode = find_code_by_name(data, "gml_Object_" + owner + "_Create_0");
            if (precreateCode != null)
                precreate = decompile(data, precreateCode);
            if (createCode != null)
                create = decompile(data, createCode);
        }
        if (!ReferenceEquals(ResourceCache, cache) || ResourceGeneration != cache.Generation || OwnerObject != owner ||
            BaseInference == null || PreCreateSource != precreate || CreateSource != create)
        {
            ResourceCache = cache;
            ResourceGeneration = cache.Generation;
            OwnerObject = owner;
            PreCreateSource = precreate;
            CreateSource = create;
            BaseInference = new Dictionary<string, InstanceInference>(StringComparer.Ordinal);
            CurrentInference = null;
            infer_instance_assignments(cache, precreate, "PreCreate", BaseInference);
            infer_instance_assignments(cache, create, "Create", BaseInference);
        }
        if (CurrentInference != null && InferenceSource == source &&
            string.Equals(InferenceCodeName, codeName, StringComparison.Ordinal))
            return CurrentInference;

        var result = clone_inference(BaseInference);
        infer_instance_assignments(cache, source, event_label_from_code_name(codeName), result);
        CurrentInference = result;
        InferenceSource = source;
        InferenceCodeName = codeName;
        return result;
    }

    private static Dictionary<string, InstanceInference> clone_inference(Dictionary<string, InstanceInference> source)
    {
        var result = new Dictionary<string, InstanceInference>(StringComparer.Ordinal);
        foreach (var pair in source)
        {
            var copy = new InstanceInference();
            copy.Objects.UnionWith(pair.Value.Objects);
            copy.Sources.UnionWith(pair.Value.Sources);
            result[pair.Key] = copy;
        }
        return result;
    }

    private static UndertaleCode find_code_by_name(UndertaleData data, string name)
    {
        if (data?.Code == null)
            return null;
        foreach (var code in data.Code)
        {
            if (code?.Name?.Content == name)
                return code;
        }
        return null;
    }

    private static string event_label_from_code_name(string codeName)
    {
        if (string.IsNullOrEmpty(codeName))
            return "current event";
        foreach (string name in new[] { "PreCreate", "Create", "BeginStep", "Step", "EndStep", "Draw", "Destroy", "Cleanup", "Alarm", "Other", "Collision", "Keyboard", "KeyPress", "KeyRelease", "Mouse", "Gesture", "Async" })
        {
            if (codeName.Contains("_" + name + "_", StringComparison.Ordinal))
                return name;
        }
        return "current event";
    }

    private static void infer_instance_assignments(FeatherResourceCache cache, string source, string sourceLabel, Dictionary<string, InstanceInference> map)
    {
        if (string.IsNullOrEmpty(source))
            return;
        string clean = NativeIdentifierScope.strip_strings_and_comments(source);
        var regex = new Regex(@"\b(?:var\s+)?([A-Za-z_]\w*)\s*=\s*(instance_create_depth|instance_create_layer|instance_create|i_cr)\s*\(", RegexOptions.Compiled);
        foreach (Match match in regex.Matches(clean))
        {
            int open = match.Index + match.Length - 1;
            int close = NativeIdentifierScope.find_matching_paren(clean, open);
            if (close < 0)
                continue;
            var args = NativeIdentifierScope.split_top_level_arguments(source.Substring(open + 1, close - open - 1));
            int objectIndex = match.Groups[2].Value switch
            {
                "instance_create" => 2,
                "i_cr" => 2,
                _ => 3
            };
            if (args.Count <= objectIndex)
                continue;
            var objectMatch = Regex.Match(args[objectIndex].Trim(), @"^([A-Za-z_]\w*)$");
            if (!objectMatch.Success)
                continue;
            string objectName = objectMatch.Groups[1].Value;
            if (!cache.ResourceTypeCache.TryGetValue(objectName, out string type) || type != "Asset.GMObject")
                continue;
            string variable = match.Groups[1].Value;
            if (!map.TryGetValue(variable, out var info))
            {
                info = new InstanceInference();
                map[variable] = info;
            }
            info.Objects.Add(objectName);
            if (!string.IsNullOrEmpty(sourceLabel))
                info.Sources.Add(sourceLabel);
        }
    }

    internal static bool find_other_obj(FeatherResourceCache cache, UndertaleData data, string codeName, string source,
        Dictionary<string, InstanceInference> inference, int offset, out string objectName)
    {
        objectName = null;
        string owner = cache.find_owner(data, codeName);

        var withTargets = find_containing_with_targets(source, NativeIdentifierScope.strip_strings_and_comments(source ?? string.Empty), offset);
        if (withTargets.Count > 0)
        {
            if (withTargets.Count == 1)
                objectName = owner;
            else
                objectName = find_static_obj(cache, withTargets[^2], inference);
            if (!string.IsNullOrEmpty(objectName))
                return true;
        }

        const string collisionMarker = "_Collision_";
        int collision = codeName?.IndexOf(collisionMarker, StringComparison.Ordinal) ?? -1;
        if (collision >= 0)
        {
            string suffix = codeName.Substring(collision + collisionMarker.Length);
            objectName = cache.ResourceTypeCache
                .Where(x => x.Value == "Asset.GMObject" &&
                            (suffix.Equals(x.Key, StringComparison.Ordinal) || suffix.StartsWith(x.Key + "_", StringComparison.Ordinal)))
                .Select(x => x.Key)
                .OrderByDescending(x => x.Length)
                .FirstOrDefault();
            if (!string.IsNullOrEmpty(objectName))
                return true;
        }

        return false;
    }

    private static List<string> find_containing_with_targets(string source, string clean, int offset)
    {
        var result = new List<(int Open, string Target)>();
        if (string.IsNullOrEmpty(source) || string.IsNullOrEmpty(clean) || offset < 0)
            return new List<string>();
        var regex = new Regex(@"\bwith\s*\(\s*([A-Za-z_]\w*)\s*\)\s*\{", RegexOptions.Compiled);
        foreach (Match match in regex.Matches(clean))
        {
            int open = clean.IndexOf('{', match.Index + match.Length - 1);
            if (open < 0 || open >= offset)
                continue;
            int close = GmlLexicalText.FindMatchingDelimiter(clean, open, '{', '}');
            if (close >= offset)
                result.Add((open, match.Groups[1].Value));
        }
        return result.OrderBy(x => x.Open).Select(x => x.Target).ToList();
    }

    internal static string find_static_obj(FeatherResourceCache cache, string expression, Dictionary<string, InstanceInference> inference)
    {
        if (cache.ResourceTypeCache.TryGetValue(expression, out string type) && type == "Asset.GMObject")
            return expression;
        if (inference.TryGetValue(expression, out var info) && info.Objects.Count == 1)
            return info.Objects.First();
        return null;
    }

    internal static HashSet<string> collect_local_names(string source)
    {
        var locals = new HashSet<string>(StringComparer.Ordinal);
        if (string.IsNullOrEmpty(source))
            return locals;
        string clean = NativeIdentifierScope.strip_strings_and_comments(source);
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
        return locals;
    }

}
