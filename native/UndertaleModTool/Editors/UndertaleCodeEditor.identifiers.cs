using System;
using System.Collections;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using System.Runtime.CompilerServices;
using System.Text.RegularExpressions;
using UndertaleModLib;
using UndertaleModLib.Compiler;
using UndertaleModLib.Models;
using static UndertaleModTool.FeatherFunctionDocs;

namespace UndertaleModTool;

public partial class UndertaleCodeEditor
{
    private readonly FeatherInstanceInference feather_instances = new();

    private static (UndertaleNamedResource Resource, string Type, int Id) find_hover_resource(UndertaleData data, string name)
    {
        var cache = mainWindow.feather_resources;
        cache.init(data);
        if (cache.ResourceObjectCache.TryGetValue(name, out var resource))
            return (resource, cache.ResourceTypeCache[name], cache.ResourceIdCache[name]);
        return (null, null, -1);
    }

    private HoverInfo make_ident_hover(UndertaleData data, string source, int offset)
    {
        string identifier = NativeIdentifierScope.identifier_at(source, offset);
        if (string.IsNullOrEmpty(identifier) || is_inside_string_or_comment(source, offset))
            return null;
        var (resource, assetType, assetId) = find_hover_resource(data, identifier);
        var cache = mainWindow.feather_resources;
        string codeName = CurrentDecompiled?.Name?.Content;
        var embedded = cache.Declarations.request(data);
        if (embedded?.Macros.Contains(identifier) == true || source.Contains("#macro", StringComparison.Ordinal))
        {
            var macro = FeatherEmbeddedDeclarations.get_macro(embedded, codeName, source, identifier);
            if (macro != null)
                return new HoverInfo
                {
                    Header = "#macro " + identifier + " " + macro.Source,
                    RangeInfo = macro.Expansion != null ? "Expands to: " + macro.Expansion : null,
                    AccentHex = Settings.Instance.ActiveCodeKeywordColor,
                    AccentToken = "#macro " + identifier
                };
        }
        var inference = feather_instances.get_instance_inference(cache, data, codeName, source, decompile_code);
        if (identifier.Equals("other", StringComparison.Ordinal) &&
            FeatherInstanceInference.find_other_obj(cache, data, codeName, source, inference, offset, out string otherObject))
        {
            UndertaleSprite otherSprite = cache.ResourceObjectCache.TryGetValue(otherObject, out var otherResource) ? sprite_preview.associated_sprite(otherResource) : null;
            string otherAssetId = cache.ResourceIdCache.TryGetValue(otherObject, out int otherId) ? "\nAsset ID: " + otherId : "";
            return new HoverInfo { Text = "other\nId.Instance\nInstance of " + otherObject + otherAssetId, Sprite = otherSprite, AccentHex = (NativeTheme.editor_color(Settings.Instance, "#FF8080", "#7F4C4C", "#8BE9FD")), AccentToken = "other" };
        }
        if (inference.TryGetValue(identifier, out var instance) && instance.Objects.Count > 0)
        {
            string objects = string.Join(" | ", instance.Objects.OrderBy(x => x, StringComparer.Ordinal));
            UndertaleSprite instanceSprite = null;
            if (instance.Objects.Count == 1)
            {
                string objectName = instance.Objects.First();
                if (cache.ResourceObjectCache.TryGetValue(objectName, out var instanceResource))
                    instanceSprite = sprite_preview.associated_sprite(instanceResource);
            }
            string instanceAssetId = "";
            if (instance.Objects.Count == 1 && cache.ResourceIdCache.TryGetValue(instance.Objects.First(), out int objectId))
                instanceAssetId = "\nAsset ID: " + objectId;
            bool localToken = FeatherInstanceInference.collect_local_names(source).Contains(identifier);
            string accent = localToken ? Settings.Instance.ActiveCodeArgumentColor : Settings.Instance.ActiveCodeIdentifierColor;
            return new HoverInfo { Text = identifier + "\nId.Instance\nInstance of " + objects + instanceAssetId, Sprite = instanceSprite, AccentHex = accent, AccentToken = identifier };
        }
        var builtin_info = make_builtin_var_hover(data, identifier);
        if (builtin_info != null)
            return builtin_info;
        var function = make_fn_hover(data, source, identifier, offset, resource as UndertaleScript, assetId);
        if (function != null)
            return function;
        if (resource == null)
            return null;
        string facts = "";
        if (resource is UndertaleSprite sprite)
        {
            facts = "\n" + sprite.Width + " x " + sprite.Height +
                "\nFrames: " + (sprite.Textures?.Count ?? 0) +
                "\nOrigin: " + sprite.OriginX + ", " + sprite.OriginY;
            if (sprite.IsSpecialType)
                facts += "\nSpeed: " + sprite.GMS2PlaybackSpeed + " " + sprite.GMS2PlaybackSpeedType;
        }
        string description = "";
        if (Settings.Instance.ObjectDescriptions && resource is UndertaleGameObject &&
            ObjectDescriptionMetadata.get(identifier, out string describedObject))
            description = "\n" + describedObject;
        return new HoverInfo
        {
            Text = identifier + "\n" + assetType + "\nAsset ID: " + assetId + facts + description,
            Sprite = sprite_preview.associated_sprite(resource),
            AccentHex = (NativeTheme.editor_color(Settings.Instance, "#FF8080", "#7F4C4C", "#8BE9FD")),
            AccentToken = identifier
        };
    }

    private static HoverInfo make_builtin_var_hover(UndertaleData data, string identifier)
    {
        var variable = data.BuiltinList?.LookupBuiltinVariable(identifier);
        if (variable != null)
        {
            var doc = get(identifier);
            string type = doc?.Type;
            if (string.IsNullOrWhiteSpace(type))
                type = fallback_variable_type(identifier);
            string scope = variable.IsGlobal ? "Built-in global variable" : "Built-in instance variable";
            if (!variable.CanSet)
                scope += " (read-only)";
            if (variable.IsAutomaticArray)
                scope += " (array)";
            return new HoverInfo
            {
                Text = identifier + (string.IsNullOrWhiteSpace(type) ? "" : " : " + type) + "\n" + scope,
                Description = doc?.Description,
                AccentHex = (NativeTheme.editor_color(Settings.Instance, "#58E35A", "#B20000", "#8BE9FD")),
                AccentToken = identifier
            };
        }
        return null;
    }

    private HoverInfo make_fn_hover(UndertaleData data, string source, string identifier, int offset, UndertaleScript script, int assetId)
    {
        var cache = mainWindow.feather_resources;
        cache.ProjectFunctions.init(cache, data);
        if (CurrentDecompiled != null && get_live_feather_src(data, CurrentDecompiled, out string liveSource) && liveSource == source)
            cache.ProjectFunctions.cache_source(CurrentDecompiled, source);
        string clean = NativeIdentifierScope.strip_strings_and_comments(source);
        bool documented = get_doc_sig(identifier, out string signature, out int min, out int max);
        if (!documented)
            NativeIdentifierScope.try_extract_function_signature(source, clean, identifier, out signature, out min, out max);
        string projectSource = null;
        if (!parse_project_jsdoc(source, clean, identifier, out _, out _, out bool localDeclaration) && !localDeclaration)
            projectSource = get_hover_function_source(data, identifier, script);
        if (signature == null && projectSource != null)
            NativeIdentifierScope.try_extract_function_signature(projectSource, NativeIdentifierScope.strip_strings_and_comments(projectSource), identifier, out signature, out min, out max);
        var builtin = data.BuiltinList?.LookupBuiltinFunction(identifier);
        if (GameMakerVersionCompatibility.is_incompatible(identifier, data))
            builtin = null;
        bool found = FeatherFunctionArity.find(source, clean, data, mainWindow.feather_resources, identifier,
            documented, min, max, () => projectSource, out min, out max);
        if (signature == null && (script != null || builtin != null || found || NativeIdentifierScope.is_function(data, source, identifier)))
            signature = identifier + "(...)";
        if (signature == null)
            return null;
        string argumentLine = min < 0 ? "Arguments: unknown" : max < 0 || max == int.MaxValue ? "Arguments: " + min + "+" :
            min == max ? "Arguments: " + max : "Arguments: " + min + "-" + max;
        string description = null;
        string returnType = null;
        if (builtin != null)
        {
            var doc = get(identifier);
            description = doc?.Description;
            returnType = doc?.Type;
        }
        else if (!parse_project_jsdoc(source, clean, identifier, out returnType, out description, out bool local) && !local && projectSource != null)
            parse_project_jsdoc(projectSource, NativeIdentifierScope.strip_strings_and_comments(projectSource), identifier, out returnType, out description, out _);
        if (string.IsNullOrWhiteSpace(description))
            FunctionDescriptionMetadata.get(identifier, out description);
        string expectedTypes = make_param_types(data, identifier, signature);
        if (!string.IsNullOrWhiteSpace(expectedTypes))
            description = join_sections(description, expectedTypes);
        FeatherRandomRange.get_range(source, identifier, offset, out string rangeLine);
        return new HoverInfo
        {
            RangeInfo = rangeLine,
            Header = signature + (string.IsNullOrWhiteSpace(returnType) ? "" : " : " + returnType),
            Kind = "Function",
            Arguments = argumentLine,
            AssetInfo = script != null && assetId >= 0 ? "Asset ID: " + assetId : null,
            Description = description,
            AccentHex = (NativeTheme.editor_color(Settings.Instance, "#FFB871", "#990000", "#50FA7B")),
            AccentToken = identifier
        };
    }

    private sealed class HoverFunctionSource
    {
        internal long Revision = -1;
        internal string Name;
        internal string Source;
    }

    private static readonly ConditionalWeakTable<UndertaleCode, HoverFunctionSource> hover_function_sources = new();

    internal bool get_live_feather_src(UndertaleData data, UndertaleCode code, out string source)
    {
        source = null;
        if (has_pending_work || DisassemblyChanged || !ReferenceEquals(displayed_data, data) ||
            !ReferenceEquals(CurrentDecompiled, code) || !ReferenceEquals(DataContext, code) ||
            DecompiledEditor.IsReadOnly || DecompiledEditor.Document == null)
            return false;
        source = DecompiledEditor.Document.Text;
        return true;
    }

    private static string get_hover_function_source(UndertaleData data, string identifier, UndertaleScript script)
    {
        var cache = mainWindow.feather_resources;
        return cache.ProjectFunctions.find_source(cache, data, identifier, script, decompile_code);
    }

    internal static FeatherResourceCache diagnostic_cache(UndertaleData data)
    {
        var cache = mainWindow.feather_resources;
        cache.init(data);
        return cache;
    }

    internal static List<FeatherObjectMembers.ObjectMemberCandidate> diagnostic_members(UndertaleData data, string owner)
    {
        var cache = diagnostic_cache(data);
        return cache.Members.get_members(cache, data, owner, (project, code) => decompile_code(project, code, false),
            gm_dock_layout.event_label);
    }

    internal static Dictionary<string, FeatherInstanceInference.InstanceInference> diagnostic_inference(UndertaleData data, string codeName, string source) =>
        new FeatherInstanceInference().get_instance_inference(mainWindow.feather_resources, data, codeName, source, decompile_code);

    private static string decompile_code(UndertaleData data, UndertaleCode code) => decompile_code(data, code, true);

    internal static string decompile_code(UndertaleData data, UndertaleCode code, bool include_live)
    {
        if (code == null)
            return null;
        while (code.ParentEntry != null)
            code = code.ParentEntry;
        if (include_live && mainWindow.get_live_feather_src(data, code, out string liveSource))
            return liveSource;
        try
        {
            if (mainWindow.Project != null && mainWindow.Project.TryGetCodeSource(code, out string projectSource))
                return projectSource;
            var cache = hover_function_sources.GetOrCreateValue(code);
            if (cache.Revision == code.content_revision && cache.Name == code.Name?.Content)
                return cache.Source;
            var context = new UndertaleModLib.Decompiler.GlobalDecompileContext(data);
            string raw = new Underanalyzer.Decompiler.DecompileContext(context, code, data.ToolInfo.DecompilerSettings).DecompileToString();
            cache.Source = mainWindow.Project == null ? Mewsrc.resolve_for_editor(data, code, raw, promote_legacy: false, allow_unvalidated: true, out _).Source : raw;
            cache.Revision = code.content_revision;
            cache.Name = code.Name?.Content;
            return cache.Source;
        }
        catch (Exception error)
        {
            error_log.Report(nameof(get_hover_function_source) + ": ", error);
            return null;
        }
    }

    internal static bool find_feather_arity(string source, string clean, UndertaleData data, string name, out int minArgs, out int maxArgs)
    {
        bool documented = get_doc_sig(name, out _, out int documentedMin, out int documentedMax);
        var cache = mainWindow.feather_resources;
        cache.init(data);
        cache.ResourceObjectCache.TryGetValue(name, out var resource);
        return FeatherFunctionArity.find(source, clean, data, cache, name, documented, documentedMin, documentedMax,
            () => get_hover_function_source(data, name, resource as UndertaleScript),
            out minArgs, out maxArgs);
    }

    private static bool get_doc_sig(string functionName, out string signature, out int minArgs, out int maxArgs)
    {
        signature = null;
        minArgs = maxArgs = -1;
        if (string.IsNullOrWhiteSpace(functionName) ||
            !PrivateConfiguration.get_profile(Settings.Instance.FeatherGameProfile, out var external) ||
            !external.FunctionSignatures.TryGetValue(functionName, out signature) || string.IsNullOrWhiteSpace(signature))
            return false;

        int lp = signature.IndexOf('(');
        int rp = signature.LastIndexOf(')');
        if (lp < 0 || rp < lp)
            return true;

        string raw = signature.Substring(lp + 1, rp - lp - 1).Trim();
        if (raw.Length == 0)
        {
            minArgs = maxArgs = 0;
            return true;
        }

        int min = 0;
        int max = 0;
        bool variadic = false;
        foreach (string part in NativeIdentifierScope.split_top_level_arguments(raw))
        {
            string arg = part.Trim();
            if (arg.Length == 0)
                continue;
            bool optional = arg.StartsWith("[", StringComparison.Ordinal);
            bool vararg = arg.Contains("...");
            if (!optional && !vararg)
                min++;
            if (vararg)
                variadic = true;
            else
                max++;
        }
        minArgs = min;
        maxArgs = variadic ? -1 : max;
        return true;
    }
    private static string make_param_types(UndertaleData data, string functionName, string signature)
    {
        try
        {
            UndertaleData undertaleData = data;
            object registry = undertaleData?.GetType().GetField("GameSpecificRegistry", BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance)?.GetValue(undertaleData);
            object globalNames = registry?.GetType().GetProperty("MacroResolver")?.GetValue(registry)?.GetType().GetProperty("GlobalNames")?.GetValue(
                registry.GetType().GetProperty("MacroResolver")?.GetValue(registry));
            if (globalNames == null)
                return null;

            PropertyInfo argumentsProperty = globalNames.GetType().GetProperty("FunctionArguments", BindingFlags.NonPublic | BindingFlags.Instance);
            IDictionary arguments = argumentsProperty?.GetValue(globalNames) as IDictionary;
            if (arguments == null || !arguments.Contains(functionName))
                return null;

            object macro = arguments[functionName];
            var variants = new List<List<object>>();
            collect_underanalyzer_argument_variants(macro, variants);
            if (variants.Count == 0)
                return null;

            int open = signature?.IndexOf('(') ?? -1;
            int close = signature?.LastIndexOf(')') ?? -1;
            if (open < 0 || close <= open)
                return null;
            string inside = signature.Substring(open + 1, close - open - 1);
            var names = NativeIdentifierScope.split_top_level_arguments(inside)
                .Select(part => Regex.Replace(part.Trim(), @"\s*=.*$", "").Trim())
                .Where(name => name.Length > 0 && name != "...")
                .ToList();
            if (names.Count == 0)
                return null;

            var lines = new List<string>();
            for (int i = 0; i < names.Count; i++)
            {
                var types = new List<string>();
                foreach (var variant in variants)
                {
                    if (i >= variant.Count || variant[i] == null)
                        continue;
                    string type = format_underanalyzer_macro_type(variant[i]);
                    if (!string.IsNullOrWhiteSpace(type) && !types.Contains(type, StringComparer.OrdinalIgnoreCase))
                        types.Add(type);
                }
                if (types.Count > 0)
                    lines.Add(names[i] + " : " + string.Join(" | ", types));
            }
            return lines.Count == 0 ? null : "Expected types:\n" + string.Join("\n", lines);
        }
        catch
        {
            return null;
        }
    }

}
