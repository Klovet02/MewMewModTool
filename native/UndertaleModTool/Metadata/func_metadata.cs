using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using System.Windows;
using System.Windows.Controls;
using UndertaleModTool.Collaboration;

namespace UndertaleModTool;

internal static class FunctionDescriptionMetadata
{
    static FunctionDescriptionMetadata() => Load();
    private static readonly string StoragePath = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "MewMewModTool", "function_descriptions.txt");
    private static readonly Dictionary<string, string> Descriptions = new(StringComparer.OrdinalIgnoreCase);
    private static readonly Dictionary<string, Dictionary<string, string>> GameDescriptionOverrides = new(StringComparer.OrdinalIgnoreCase);
    private static readonly Dictionary<string, string> Defaults = new(StringComparer.OrdinalIgnoreCase);

    private static readonly Dictionary<string, Dictionary<string, string>> DefaultGameDescriptions = new(StringComparer.OrdinalIgnoreCase)
    {
        [FeatherGameProfiles.Deltarune] = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase)
        {
            ["is_english"] = "Checks if the game is currently in English.",
            ["msgset"] = "Sets the first message in a dialogue and makes it the active message.\narg0 is the message slot, usually 0.",
            ["msgnext"] = "Adds 1 to global.msgno, then puts the text into that message.",
            ["stringset"] = "Just returns the string you give it.",
            ["msgsetsub"] = "Same as msgset, but lets you replace ~1, ~2, ~3, etc. with the arguments after the text.",
            ["msgnextsub"] = "Same as msgnext, but lets you replace ~1, ~2, ~3, etc. with the arguments after the text.",
            ["stringsetsub"] = "Same as stringset, but lets you replace ~1, ~2, ~3, etc. with the arguments after the string.",
            ["msgsetloc"] = "Same as msgset, but uses the localization ID in arg2 when the game isn't in English.",
            ["msgnextloc"] = "Same as msgnext, but uses the localization ID in arg1 when the game isn't in English.",
            ["stringsetloc"] = "Same as stringset, but uses the localization ID in arg1 when the game isn't in English.",
            ["msgsetsubloc"] = "Same as msgsetsub, but the last argument is the localization ID used outside English.",
            ["msgnextsubloc"] = "Same as msgnextsub, but the last argument is the localization ID used outside English.",
            ["stringsetsubloc"] = "Same as stringsetsub, but the last argument is the localization ID used outside English.",
            ["scr_healall"] = "Runs scr_heal on every active party member.",
            ["scr_revive"] = "Marks a party member as alive again and lets them move/be targeted.",
            ["scr_spellget"] = "Gives spell arg1 to character arg0's first empty spell slot, unless they already have it.",
            ["scr_camerareset"] = "Creates obj_camera_resetter where the caller is and sets its timertarg to arg0.",
            ["scr_textsound"] = "Decides if the character currently being typed should make the textbox sound.\nSkips punctuation/control stuff, handles the special voice behaviors, and moves the face mouth/miniface animation when a sound plays.",
        },
    };
    private static readonly Dictionary<string, string> EmptyFunctionDescriptions = new(StringComparer.OrdinalIgnoreCase);

    private static Dictionary<string, string> GetDefaultGameDescriptions(string profile)
    {
        profile = FeatherGameProfiles.clean_name(profile);
        if (PrivateConfiguration.get_profile(profile, out var external))
            return external.FunctionDescriptionOverrides;
        return EmptyFunctionDescriptions;
    }

    private static bool get_shared_desc(string profile, string functionName, out string description)
    {
        if (Descriptions.TryGetValue(functionName, out description) && !string.IsNullOrWhiteSpace(description))
            return true;
        if (PrivateConfiguration.get_profile(profile, out var external) &&
            external.FunctionDescriptions.TryGetValue(functionName, out description) &&
            !string.IsNullOrWhiteSpace(description))
            return true;
        return DefaultGameDescriptions.TryGetValue(profile, out var descriptions) &&
            descriptions.TryGetValue(functionName, out description) && !string.IsNullOrWhiteSpace(description);
    }

    private static Dictionary<string, string> GetOverrides(string profile)
    {
        profile = FeatherGameProfiles.clean_name(profile);
        if (!GameDescriptionOverrides.TryGetValue(profile, out var descriptions))
        {
            descriptions = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            GameDescriptionOverrides[profile] = descriptions;
        }
        return descriptions;
    }

    internal static void Load()
    {
        Descriptions.Clear();
        GameDescriptionOverrides.Clear();
        foreach (var pair in Defaults)
            Descriptions[pair.Key] = pair.Value;

        try
        {
            if (!File.Exists(StoragePath))
                return;

            foreach (string line in File.ReadAllLines(StoragePath))
            {
                string[] parts = line.Split('\t');
                if (parts.Length == 2)
                {
                    string name = parts[0];
                    try
                    {
                        string description = Encoding.UTF8.GetString(Convert.FromBase64String(parts[1]));
                        if (!string.IsNullOrWhiteSpace(name) && !string.IsNullOrWhiteSpace(description))
                            Descriptions[name] = description;
                    }
                    catch (FormatException error)
                    {
                        error_log.Report(nameof(FunctionDescriptionMetadata) + ".Load: ", error);
                    }
                    continue;
                }

                if (parts.Length != 3 || string.IsNullOrWhiteSpace(parts[1]))
                    continue;

                string profile = FeatherGameProfiles.clean_name(parts[0]);
                if (profile.Length == 0)
                    continue;

                try
                {
                    string description = Encoding.UTF8.GetString(Convert.FromBase64String(parts[2]));
                    if (!string.IsNullOrWhiteSpace(description))
                        GetOverrides(profile)[parts[1]] = description;
                }
                catch (FormatException error)
                {
                    error_log.Report(nameof(FunctionDescriptionMetadata) + ".Load: ", error);
                }
            }
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException)
        {
            error_log.Report(nameof(FunctionDescriptionMetadata) + ".Load: ", error);
        }
    }

    private static void Save()
    {
        var lines = Descriptions
            .Where(x => !string.IsNullOrWhiteSpace(x.Value) &&
                (!Defaults.TryGetValue(x.Key, out string defaultValue) || !string.Equals(x.Value, defaultValue, StringComparison.Ordinal)))
            .OrderBy(x => x.Key, StringComparer.OrdinalIgnoreCase)
            .Select(x => x.Key + "\t" + Convert.ToBase64String(Encoding.UTF8.GetBytes(x.Value)))
            .ToList();

        foreach (var profile in GameDescriptionOverrides.OrderBy(x => x.Key, StringComparer.OrdinalIgnoreCase))
        {
            if (string.IsNullOrWhiteSpace(profile.Key))
                continue;
            var defaults = GetDefaultGameDescriptions(profile.Key);
            lines.AddRange(profile.Value
                .Where(x => !string.IsNullOrWhiteSpace(x.Value) &&
                    (!defaults.TryGetValue(x.Key, out string defaultValue) || !string.Equals(x.Value, defaultValue, StringComparison.Ordinal)))
                .OrderBy(x => x.Key, StringComparer.OrdinalIgnoreCase)
                .Select(x => profile.Key + "\t" + x.Key + "\t" + Convert.ToBase64String(Encoding.UTF8.GetBytes(x.Value))));
        }

        AtomicFileWrite.WriteLines(StoragePath, lines);
    }

    internal static IEnumerable<KeyValuePair<string, string>> ExistingForCollaboration(
        string profile, IEnumerable<string> availableFunctions)
    {
        profile = FeatherGameProfiles.clean_name(profile);
        if (string.IsNullOrEmpty(profile) || availableFunctions == null)
            yield break;
        var overrides = GetOverrides(profile);
        var defaults = GetDefaultGameDescriptions(profile);
        foreach (string name in availableFunctions.Distinct(StringComparer.OrdinalIgnoreCase))
        {
            if (string.IsNullOrWhiteSpace(name))
                continue;
            string description = null;
            if (!overrides.TryGetValue(name, out description) ||
                string.IsNullOrWhiteSpace(description))
                if (!defaults.TryGetValue(name, out description) ||
                    string.IsNullOrWhiteSpace(description))
                    get_shared_desc(profile, name, out description);
            if (!string.IsNullOrWhiteSpace(description))
                yield return new KeyValuePair<string, string>(name, description);
        }
    }

    internal static bool get(string functionName, out string description)
    {
        if (CollaborationTooltips.get_collab_tooltip("function", functionName, out description))
            return true;
        string profile = FeatherGameProfiles.clean_name(Settings.Instance.FeatherGameProfile);
        if (profile.Length > 0 &&
            GetOverrides(profile).TryGetValue(functionName, out description) &&
            !string.IsNullOrWhiteSpace(description))
            return true;
        if (profile.Length > 0 &&
            GetDefaultGameDescriptions(profile).TryGetValue(functionName, out description) &&
            !string.IsNullOrWhiteSpace(description))
            return true;

        return get_shared_desc(profile, functionName, out description);
    }

    internal static void PromptAndEdit(string functionName, Window owner = null)
    {
        owner ??= Application.Current.MainWindow;
        string profile = FeatherGameProfileDialogs.prompt_for_profile(owner, functionName);
        if (profile.Length > 0)
            Edit(profile, functionName, owner);
    }

    private static void Edit(string profile, string functionName, Window owner)
    {
        try
        {
            var box = new TextBoxDark();
            var save = new ButtonDark { Content = "Save" };
            var reset = new ButtonDark { Content = "Reset to default" };
            var cancel = new ButtonDark { Content = "Cancel" };

            get_shared_desc(profile, functionName, out string sharedValue);
            var defaults = GetDefaultGameDescriptions(profile);
            defaults.TryGetValue(functionName, out string defaultValue);
            var overrides = GetOverrides(profile);
            overrides.TryGetValue(functionName, out string overrideValue);
            string current = !string.IsNullOrWhiteSpace(overrideValue)
                ? overrideValue
                : !string.IsNullOrWhiteSpace(defaultValue) ? defaultValue : sharedValue ?? string.Empty;

            if (CollaborationTooltips.get_profile_tooltip(profile, "function", functionName,
                out string collaborationValue))
                current = collaborationValue;

            box.Text = current;
            box.AcceptsReturn = true;
            box.AcceptsTab = true;
            box.TextWrapping = TextWrapping.Wrap;
            box.VerticalScrollBarVisibility = ScrollBarVisibility.Auto;
            box.MinHeight = 120;

            save.MinWidth = 80;
            save.Margin = new Thickness(4, 0, 0, 0);
            reset.MinWidth = 110;
            reset.Margin = new Thickness(4, 0, 0, 0);
            cancel.MinWidth = 80;
            cancel.Margin = new Thickness(4, 0, 0, 0);

            var stack = new StackPanel { Margin = new Thickness(12) };
            stack.Children.Add(new TextBlock { Text = profile, FontWeight = FontWeights.Bold, FontSize = 14, Margin = new Thickness(0, 0, 0, 3) });
            stack.Children.Add(new TextBlock { Text = functionName, FontWeight = FontWeights.Bold, FontSize = 16, Margin = new Thickness(0, 0, 0, 6) });
            stack.Children.Add(new TextBlock
            {
                Text = !string.IsNullOrWhiteSpace(defaultValue)
                    ? "This game has a Code Tooltip description for this function. Saving text here overwrites it."
                    : string.IsNullOrWhiteSpace(sharedValue)
                        ? "This game has no shared Code Tooltip description for this function. Saving text here will add a game-specific description."
                        : "This game can overwrite the shared Code Tooltip description below. Reset to default removes this game's overwrite.",
                TextWrapping = TextWrapping.Wrap,
                Opacity = 0.78,
                Margin = new Thickness(0, 0, 0, 8)
            });
            stack.Children.Add(box);

            var buttons = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right, Margin = new Thickness(0, 10, 0, 0) };
            buttons.Children.Add(reset);
            buttons.Children.Add(cancel);
            buttons.Children.Add(save);
            stack.Children.Add(buttons);

            var window = new MewWindow
            {
                Title = "Code Tooltip Description - " + profile + " - " + functionName,
                Width = 600,
                Height = 350,
                MinWidth = 450,
                MinHeight = 280,
                WindowStartupLocation = WindowStartupLocation.CenterOwner,
                ResizeMode = ResizeMode.CanResizeWithGrip,
                Content = stack,
                Owner = owner,
                ShowInTaskbar = false
            };

            cancel.Click += (_, _) => window.Close();
            reset.Click += (_, _) =>
            {
                if (!FlagDescriptionMetadata.save_desc_override(overrides, functionName, null, Save, window))
                    return;
                CollaborationTooltips.save_profile_tooltip(profile, "function", functionName, null);
                window.Close();
                FlagDescriptionMetadata.notify_changed();
            };
            save.Click += (_, _) =>
            {
                string value = box.Text.Trim();
                bool useDefault = value.Length == 0 ||
                    (!string.IsNullOrWhiteSpace(defaultValue) && string.Equals(value, defaultValue, StringComparison.Ordinal)) ||
                    (string.IsNullOrWhiteSpace(defaultValue) && !string.IsNullOrWhiteSpace(sharedValue) && string.Equals(value, sharedValue, StringComparison.Ordinal));
                if (!FlagDescriptionMetadata.save_desc_override(overrides, functionName, useDefault ? null : value, Save, window))
                    return;
                CollaborationTooltips.save_profile_tooltip(profile, "function", functionName, value);
                window.Close();
                FlagDescriptionMetadata.notify_changed();
            };
            window.ShowDialog();
        }
        catch
        {
        }
    }
}
