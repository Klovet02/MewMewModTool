using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.RegularExpressions;
using UndertaleModLib;
using UndertaleModLib.Compiler;
using UndertaleModLib.Decompiler;
using UndertaleModLib.Models;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Windows;
using System.Windows.Controls;
using UndertaleModTool.Collaboration;
using System.Windows.Media;

namespace UndertaleModTool;

internal static class GlobalVariableDescriptionMetadata
{
    private sealed class GlobalInitialization
    {
        internal readonly List<GlobalInitializerAssignment> Assignments = new();
    }

    private sealed record GlobalInitializerAssignment(string Target, string Expression, string CodeName, bool Indexed, string[] Parameters);

    private sealed class GlobalTooltipProjectState
    {
        internal readonly object Gate = new();
        internal string Profile;
        internal UndertaleData Data;
        internal Dictionary<string, string> Descriptions = new(StringComparer.Ordinal);
        internal Dictionary<string, GlobalInitialization> Initializers;
        internal (UndertaleCode Code, string Name, long Revision)[] InitializerVersions;
    }

    private static readonly Regex GlobalInitializationPattern = new(
        @"(?<![A-Za-z0-9_.])global\s*\.\s*([A-Za-z_][A-Za-z0-9_]*)",
        RegexOptions.Compiled | RegexOptions.CultureInvariant);
    private static readonly System.Runtime.CompilerServices.ConditionalWeakTable<UndertaleData, GlobalTooltipProjectState> projects = new();


    internal sealed record Assignment(string Target, string Expression, string CodeName, bool Indexed, IReadOnlyList<string> Parameters);
    internal sealed record Lookup(string Description, IReadOnlyList<Assignment> Assignments);

    private static bool is_deltarune(UndertaleData data)
    {
        var info = data?.GeneralInfo;
        return info != null && new[] { info.Name?.Content, info.DisplayName?.Content, info.FileName?.Content }
            .Any(value => value?.StartsWith("deltarune", StringComparison.OrdinalIgnoreCase) == true);
    }

    internal static void invalidate(UndertaleData data)
    {
        if (data != null)
            projects.Remove(data);
    }

    internal static Lookup lookup(UndertaleData data, string name)
    {
        if (data == null || string.IsNullOrEmpty(name) || name is "flag" or "tempflag")
            return null;
        string profile = FeatherGameProfiles.clean_name(Settings.Instance.FeatherGameProfile);
        var state = projects.GetValue(data, current => new GlobalTooltipProjectState { Data = current });
        lock (state.Gate)
        {
            if (!string.Equals(profile, state.Profile, StringComparison.OrdinalIgnoreCase))
            {
                state.Descriptions = new Dictionary<string, string>(StringComparer.Ordinal);
                state.Profile = profile;
                string path = get_global_tooltip_description_path(profile);
                try
                {
                    if (path != null && File.Exists(path))
                        state.Descriptions = JsonSerializer.Deserialize<Dictionary<string, string>>(File.ReadAllText(path)) ??
                            new Dictionary<string, string>(StringComparer.Ordinal);
                }
                catch (Exception error) when (error is IOException or UnauthorizedAccessException or JsonException)
                {
                    error_log.Report(nameof(GlobalVariableDescriptionMetadata) + ": ", error);
                }
            }
            check_dr_inits(state);
            state.Descriptions.TryGetValue(name, out string description);
            if (ReferenceEquals((Application.Current?.MainWindow as MainWindow)?.Data, data) &&
                CollaborationTooltips.get_profile_tooltip(profile, "global", name, out string collaborativeDescription))
                description = collaborativeDescription;
            GlobalInitialization initialization = null;
            state.Initializers?.TryGetValue(name, out initialization);
            return new Lookup(description, initialization?.Assignments.Select(item =>
                new Assignment(item.Target, item.Expression, item.CodeName, item.Indexed, item.Parameters)).ToArray() ?? Array.Empty<Assignment>());
        }
    }

    private static string extract_init_expr(string source, int start)
    {
        while (start < source.Length && char.IsWhiteSpace(source[start]))
            start++;
        int pos = start;
        char quote = '\0';
        bool escaped = false;
        int depth = 0;
        while (pos < source.Length && pos - start < 2048)
        {
            char c = source[pos];
            char next = pos + 1 < source.Length ? source[pos + 1] : '\0';
            if (quote != '\0')
            {
                if (escaped)
                    escaped = false;
                else if (c == '\\')
                    escaped = true;
                else if (c == quote)
                    quote = '\0';
                pos++;
                continue;
            }
            if (c == '"' || c == '\'')
            {
                quote = c;
                pos++;
                continue;
            }
            if (c == '/' && (next == '/' || next == '*'))
                break;
            if (c == '(' || c == '[' || c == '{')
                depth++;
            else if (c == ')' || c == ']' || c == '}')
            {
                if (depth == 0)
                    break;
                depth--;
            }
            if (depth == 0 && (c == ';' || c == '\n' || c == '\r'))
                break;
            pos++;
        }
        if (depth != 0 || quote != '\0' || pos - start >= 2048)
            return null;
        string result = source.Substring(start, pos - start).Trim();
        return result.Length == 0 ? null : result;
    }

    private static int dr_init_order(string name, Dictionary<string, int> globalScriptOrder) => name switch
    {
        "gml_Object_obj_initializer_Create_0" => 0,
        "gml_Object_obj_initializer2_Create_0" => 1,
        "gml_Object_obj_time_Create_0" => 2,
        _ when globalScriptOrder != null && globalScriptOrder.TryGetValue(name, out int index) => 10 + index,
        _ when name != null && name.StartsWith("gml_GlobalScript_", StringComparison.Ordinal) => int.MaxValue - 1,
        _ => int.MaxValue
    };

    private static Dictionary<string, int> dr_global_script_order(UndertaleData data)
    {
        var order = new Dictionary<string, int>(StringComparer.Ordinal);
        if (data?.GlobalInitScripts != null)
        {
            for (int i = 0; i < data.GlobalInitScripts.Count; i++)
            {
                string name = data.GlobalInitScripts[i]?.Code?.Name?.Content;
                if (!string.IsNullOrEmpty(name))
                    order.TryAdd(name, i);
            }
        }
        return order;
    }

    private static bool IsDeltaruneInitializerCode(string name) =>
        name is "gml_Object_obj_time_Create_0" or "gml_Object_obj_initializer_Create_0" or
            "gml_Object_obj_initializer2_Create_0" ||
        (name != null && name.StartsWith("gml_GlobalScript_", StringComparison.Ordinal));

    private static string[] parameters_at(GmlSourceSymbols.Snapshot snapshot, int offset)
    {
        if (snapshot == null)
            return Array.Empty<string>();
        HashSet<string> names = null;
        for (int i = 0; i < snapshot.Ranges.Count; i++)
        {
            var range = snapshot.Ranges[i];
            if (offset < range.Start || offset >= range.End)
                continue;
            if (snapshot.Parameters.TryGetValue(range.Start, out var parameters) && parameters.Count > 0)
            {
                names ??= new HashSet<string>(StringComparer.Ordinal);
                names.UnionWith(parameters);
            }
        }
        return names == null ? Array.Empty<string>() : names.ToArray();
    }

    private static void ReadGlobalInitializations(string source, string codeName,
        Dictionary<string, GlobalInitialization> values)
    {
        if (string.IsNullOrEmpty(source))
            return;
        string clean = NativeIdentifierScope.strip_strings_and_comments(source);
        GmlSourceSymbols.Snapshot symbols = null;
        bool symbolsLoaded = false;
        foreach (Match match in GlobalInitializationPattern.Matches(clean))
        {
            string name = match.Groups[1].Value;
            if (name is "flag" or "tempflag")
                continue;
            int pos = match.Index + match.Length;
            int targetEnd = pos;
            bool indexed = false;
            bool valid = true;
            while (true)
            {
                while (pos < clean.Length && char.IsWhiteSpace(clean[pos]))
                    pos++;
                if (pos >= clean.Length || clean[pos] != '[')
                    break;
                indexed = true;
                int depth = 1;
                pos++;
                while (pos < clean.Length && depth > 0)
                {
                    if (clean[pos] == '[')
                        depth++;
                    else if (clean[pos] == ']')
                        depth--;
                    pos++;
                }
                if (depth != 0)
                {
                    valid = false;
                    break;
                }
                targetEnd = pos;
            }
            if (!valid || pos >= clean.Length || clean[pos] != '=' ||
                (pos + 1 < clean.Length && (clean[pos + 1] == '=' || clean[pos + 1] == '>')))
                continue;

            if (!symbolsLoaded)
            {
                symbols = GmlSourceSymbols.analyze(source);
                symbolsLoaded = true;
            }
            string expression = extract_init_expr(source, pos + 1);
            string target = source.Substring(match.Index, targetEnd - match.Index).Trim();
            string[] parameters = parameters_at(symbols, match.Index);
            var assignment = new GlobalInitializerAssignment(target, expression, codeName, indexed, parameters);
            if (!values.TryGetValue(name, out var initialization))
                values[name] = initialization = new GlobalInitialization();
            if (!initialization.Assignments.Any(existing =>
                existing.Target == target && existing.Expression == expression &&
                existing.CodeName == codeName && existing.Indexed == indexed))
                initialization.Assignments.Add(assignment);
        }
    }

    private static void check_dr_inits(GlobalTooltipProjectState state)
    {
        if (state == null || !is_deltarune(state.Data))
            return;
        lock (state.Gate)
        {
            var data = state.Data;
            if (data.Code == null)
                return;
            var scriptOrder = dr_global_script_order(data);
            var candidates = data.Code.Where(code => code != null && code.ParentEntry == null &&
                IsDeltaruneInitializerCode(code.Name?.Content))
                .OrderBy(code => dr_init_order(code.Name.Content, scriptOrder))
                .ThenBy(code => code.Name.Content, StringComparer.Ordinal)
                .ToArray();
            var versions = candidates.Select(code => (code, code.Name.Content, code.content_revision)).ToArray();
            if (state.Initializers != null && state.InitializerVersions != null &&
                state.InitializerVersions.SequenceEqual(versions))
                return;
            var values = new Dictionary<string, GlobalInitialization>(StringComparer.Ordinal);
            try
            {
                if (candidates.Length > 0)
                {
                    var context = new GlobalDecompileContext(data);
                    var sourceIndex = new Mewsrc.SourceIndex(data);
                    foreach (var code in candidates)
                    {
                        string raw = new Underanalyzer.Decompiler.DecompileContext(
                            context, code, data.ToolInfo.DecompilerSettings).DecompileToString();
                        string source = Mewsrc.ResolveDecompiled(
                            code.Name.Content, raw, sourceIndex).Source;
                        ReadGlobalInitializations(source, code.Name.Content, values);
                    }
                }
                state.Initializers = values;
                state.InitializerVersions = versions;
            }
            catch (Exception ex)
            {
                state.Initializers = null;
                state.InitializerVersions = null;
                error_log.Report(nameof(check_dr_inits) + ": ", ex);
            }
        }
    }

    internal static IReadOnlyList<KeyValuePair<string, string>> ExistingGlobalTooltipDescriptions(UndertaleData data)
    {
        if (data == null)
            return Array.Empty<KeyValuePair<string, string>>();
        string profile = FeatherGameProfiles.clean_name(Settings.Instance.FeatherGameProfile);
        string path = get_global_tooltip_description_path(profile);
        if (path == null || !File.Exists(path))
            return Array.Empty<KeyValuePair<string, string>>();
        var descriptions = JsonSerializer.Deserialize<Dictionary<string, string>>(File.ReadAllText(path));
        if (descriptions == null)
            return Array.Empty<KeyValuePair<string, string>>();
        var available = new HashSet<string>(data.Variables?
            .Where(variable => variable?.InstanceType == UndertaleInstruction.InstanceType.Global &&
                !string.IsNullOrEmpty(variable.Name?.Content))
            .Select(variable => variable.Name.Content) ?? Enumerable.Empty<string>(), StringComparer.Ordinal);
        return descriptions.Where(entry => !string.IsNullOrWhiteSpace(entry.Key) &&
            !string.IsNullOrWhiteSpace(entry.Value) && entry.Key is not ("flag" or "tempflag") &&
            available.Contains(entry.Key)).ToArray();
    }

    private static string get_global_tooltip_description_path(string profile)
    {
        profile = FeatherGameProfiles.clean_name(profile);
        if (profile.Length == 0)
            return null;
        string hash = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(profile.ToUpperInvariant()))).ToLowerInvariant();
        return Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
            "MewMewModTool", "global_tooltips", "profiles", hash + ".json");
    }

    internal static void edit_global_variable_description(Window owner, string name)
    {
        if (string.IsNullOrEmpty(name))
            return;
        string profile = FeatherGameProfileDialogs.prompt_for_profile(owner, "global." + name);
        if (profile.Length == 0)
            return;
        string path = get_global_tooltip_description_path(profile);
        Dictionary<string, string> descriptions;
        try
        {
            descriptions = File.Exists(path) ?
                JsonSerializer.Deserialize<Dictionary<string, string>>(File.ReadAllText(path)) ??
                    new Dictionary<string, string>(StringComparer.Ordinal) :
                new Dictionary<string, string>(StringComparer.Ordinal);
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or JsonException)
        {
            MessageBoxExtensions.ShowMewMewDialog(owner, error.Message, "Global Code Tooltip: global." + name, MessageBoxButton.OK, MessageBoxImage.Error);
            return;
        }
        descriptions.TryGetValue(name, out string existing);
        if (CollaborationTooltips.get_profile_tooltip(profile, "global", name, out string collaborativeDescription))
            existing = collaborativeDescription;
        var box = new TextBoxDark
        {
            Text = existing ?? string.Empty,
            AcceptsReturn = true,
            AcceptsTab = true,
            TextWrapping = TextWrapping.Wrap,
            VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
            MinHeight = 120
        };
        var save = new ButtonDark { Content = "Save", MinWidth = 80, Margin = new Thickness(4, 0, 0, 0) };
        var remove = new ButtonDark
        {
            Content = "Remove description",
            MinWidth = 120,
            Margin = new Thickness(4, 0, 0, 0),
            IsEnabled = !string.IsNullOrWhiteSpace(existing)
        };
        var cancel = new ButtonDark { Content = "Cancel", MinWidth = 80, Margin = new Thickness(4, 0, 0, 0) };

        var stack = new StackPanel { Margin = new Thickness(12) };
        stack.Children.Add(new TextBlock { Text = profile, FontWeight = FontWeights.Bold, FontSize = 14, Margin = new Thickness(0, 0, 0, 3) });
        stack.Children.Add(new TextBlock { Text = "global." + name, FontWeight = FontWeights.Bold, FontSize = 16, Margin = new Thickness(0, 0, 0, 6) });
        stack.Children.Add(box);

        var buttons = new StackPanel
        {
            Orientation = Orientation.Horizontal,
            HorizontalAlignment = HorizontalAlignment.Right,
            Margin = new Thickness(0, 10, 0, 0)
        };
        buttons.Children.Add(remove);
        buttons.Children.Add(cancel);
        buttons.Children.Add(save);
        stack.Children.Add(buttons);

        var dialog = new MewWindow
        {
            Title = "Code Tooltip Description - " + profile + " - global." + name,
            Owner = owner,
            WindowStartupLocation = owner == null ? WindowStartupLocation.CenterScreen : WindowStartupLocation.CenterOwner,
            Width = 600,
            Height = 350,
            MinWidth = 450,
            MinHeight = 280,
            ResizeMode = ResizeMode.CanResizeWithGrip,
            Content = stack,
            ShowInTaskbar = false
        };
        void save_value(string value)
        {
            try
            {
                var updated = new Dictionary<string, string>(descriptions, StringComparer.Ordinal);
                if (value.Length == 0)
                    updated.Remove(name);
                else
                    updated[name] = value;

                AtomicFileWrite.WriteText(path,
                    JsonSerializer.Serialize(updated, new JsonSerializerOptions { WriteIndented = true }),
                    new UTF8Encoding(false));
                descriptions = updated;
                CollaborationTooltips.save_profile_tooltip(profile, "global", name, value.Length == 0 ? null : value);
                if (Application.Current.MainWindow is MainWindow main)
                    invalidate(main.Data);
                FlagDescriptionMetadata.notify_changed();
            }
            catch (Exception error) when (error is IOException or UnauthorizedAccessException)
            {
                System.Diagnostics.Debug.WriteLine(error);
                MessageBoxExtensions.ShowMewMewDialog(dialog, error.Message, dialog.Title, MessageBoxButton.OK, MessageBoxImage.Error);
                return;
            }
            dialog.DialogResult = true;
        }
        cancel.Click += (_, _) => dialog.DialogResult = false;
        remove.Click += (_, _) => save_value(string.Empty);
        save.Click += (_, _) => save_value(box.Text.Trim());
        dialog.Loaded += (_, _) => box.Focus();
        dialog.ShowDialog();
    }

}
