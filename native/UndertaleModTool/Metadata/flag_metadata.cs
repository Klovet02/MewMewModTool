using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using System.Windows;
using System.Windows.Controls;
using UndertaleModTool.Collaboration;

namespace UndertaleModTool;

internal static class FlagDescriptionMetadata
{
    static FlagDescriptionMetadata() => load();

    internal static bool get_entry(string profile, int flag_id, bool temp_flag, out string description)
    {
        description = null;
        profile = FeatherGameProfiles.clean_name(profile);
        if (profile.Length == 0 || !FeatherGameProfiles.installed_profiles(Settings.Instance.FeatherGameProfiles).Contains(profile, StringComparer.OrdinalIgnoreCase))
            return false;
        if (CollaborationTooltips.get_profile_tooltip(profile, temp_flag ? "tempflag" : "flag",
            flag_id.ToString(System.Globalization.CultureInfo.InvariantCulture), out description))
            return true;
        var overrides = get_overrides(profile, temp_flag);
        if (overrides.TryGetValue(flag_id, out description) && !string.IsNullOrWhiteSpace(description))
            return true;
        return get_defaults(profile, temp_flag).TryGetValue(flag_id, out description) && !string.IsNullOrWhiteSpace(description);
    }

    private static readonly string StoragePath = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "MewMewModTool", "flag_descriptions.txt");
    private static readonly Dictionary<string, Dictionary<int, string>> FlagDescriptionOverrides = new(StringComparer.OrdinalIgnoreCase);
    private static readonly Dictionary<string, Dictionary<int, string>> TempFlagDescriptionOverrides = new(StringComparer.OrdinalIgnoreCase);
    private static readonly Dictionary<int, string> EmptyFlagDescriptions = new();

    internal static (Dictionary<int, string> Flags, Dictionary<int, string> Tempflags) Snapshot(string profile)
    {
        profile = FeatherGameProfiles.clean_name(profile);
        Dictionary<int, string> Capture(bool tempFlag, Dictionary<int, string> shared)
        {
            var descriptions = new Dictionary<int, string>();
            if (profile.Length == 0)
                return descriptions;
            foreach (var entry in get_defaults(profile, tempFlag))
                if (!string.IsNullOrWhiteSpace(entry.Value))
                    descriptions[entry.Key] = entry.Value;
            foreach (var entry in get_overrides(profile, tempFlag))
                if (!string.IsNullOrWhiteSpace(entry.Value))
                    descriptions[entry.Key] = entry.Value;
            foreach (var entry in shared)
                descriptions[entry.Key] = entry.Value;
            return descriptions;
        }
        var collaboration = CollaborationCodeTooltips.ReadFlagDescriptions(CollaborationTooltips.CurrentWinPath(), profile);
        return (Capture(false, collaboration.Flags), Capture(true, collaboration.Tempflags));
    }

    internal static IEnumerable<(string Kind, string Name, string Description)>
        ExistingForCollaboration(string profile)
    {
        profile = FeatherGameProfiles.clean_name(profile);
        if (string.IsNullOrEmpty(profile))
            yield break;
        foreach (bool tempFlag in new[] { false, true })
        {
            var overrides = get_overrides(profile, tempFlag);
            foreach (var entry in overrides.OrderBy(item => item.Key))
                if (!string.IsNullOrWhiteSpace(entry.Value))
                    yield return (tempFlag ? "tempflag" : "flag",
                        entry.Key.ToString(System.Globalization.CultureInfo.InvariantCulture),
                        entry.Value);
        }
    }

    private static Dictionary<int, string> get_overrides(string profile, bool tempFlag)
    {
        profile = FeatherGameProfiles.clean_name(profile);
        var profiles = tempFlag ? TempFlagDescriptionOverrides : FlagDescriptionOverrides;
        if (!profiles.TryGetValue(profile, out var descriptions))
        {
            descriptions = new Dictionary<int, string>();
            profiles[profile] = descriptions;
        }
        return descriptions;
    }

    private static Dictionary<int, string> get_defaults(string profile, bool tempFlag)
    {
        profile = FeatherGameProfiles.clean_name(profile);
        if (string.Equals(profile, FeatherGameProfiles.Deltarune, StringComparison.OrdinalIgnoreCase))
            return tempFlag ? EmptyFlagDescriptions : DeltaruneVanillaFlagDescriptions.Descriptions;
        if (string.Equals(profile, FeatherGameProfiles.Undertale, StringComparison.OrdinalIgnoreCase))
            return tempFlag ? EmptyFlagDescriptions : UndertaleVanillaFlagDescriptions.Descriptions;
        if (PrivateConfiguration.get_profile(profile, out var external))
            return tempFlag ? external.Tempflags : external.Flags;
        return EmptyFlagDescriptions;
    }

    internal static void load()
    {
        FlagDescriptionOverrides.Clear();
        TempFlagDescriptionOverrides.Clear();
        try
        {
            if (!File.Exists(StoragePath))
                return;
            foreach (string line in File.ReadAllLines(StoragePath))
            {
                string[] parts = line.Split('\t');
                string profile;
                string kind;
                string idText;
                string encoded;

                if (parts.Length == 3)
                {
                    profile = FeatherGameProfiles.DeltaruneTwistedRoute;
                    kind = parts[0];
                    idText = parts[1];
                    encoded = parts[2];
                }
                else if (parts.Length == 4)
                {
                    profile = FeatherGameProfiles.clean_name(parts[0]);
                    kind = parts[1];
                    idText = parts[2];
                    encoded = parts[3];
                    if (profile.Length == 0)
                        continue;
                }
                else
                {
                    continue;
                }

                if (!int.TryParse(idText, out int flagId))
                    continue;
                bool tempFlag;
                if (kind.Equals("flag", StringComparison.OrdinalIgnoreCase))
                    tempFlag = false;
                else if (kind.Equals("tempflag", StringComparison.OrdinalIgnoreCase))
                    tempFlag = true;
                else
                    continue;

                try
                {
                    string description = Encoding.UTF8.GetString(Convert.FromBase64String(encoded));
                    if (!string.IsNullOrWhiteSpace(description))
                        get_overrides(profile, tempFlag)[flagId] = description;
                }
                catch (FormatException error)
                {
                    System.Diagnostics.Debug.WriteLine(error);
                }
            }
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException)
        {
            System.Diagnostics.Debug.WriteLine(error);
        }
    }


    internal static event Action Changed;
    internal static void notify_changed() => Changed?.Invoke();

    internal static bool save_desc_override<TKey>(Dictionary<TKey, string> overrides,
        TKey key, string value, Action save, Window window)
    {
        bool hadPrevious = overrides.TryGetValue(key, out string previous);
        if (value == null)
            overrides.Remove(key);
        else
            overrides[key] = value;

        try
        {
            save();
            return true;
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException)
        {
            if (hadPrevious)
                overrides[key] = previous;
            else
                overrides.Remove(key);
            System.Diagnostics.Debug.WriteLine(error);
            MessageBoxExtensions.ShowMewMewDialog(window, error.Message, window.Title, MessageBoxButton.OK, MessageBoxImage.Error);
            return false;
        }
    }

    private static void save()
    {
        var lines = new List<string>();
        var profileNames = FlagDescriptionOverrides.Keys
            .Concat(TempFlagDescriptionOverrides.Keys)
            .Where(x => !string.IsNullOrWhiteSpace(x))
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .OrderBy(x => x, StringComparer.OrdinalIgnoreCase)
            .ToList();
        foreach (string profile in profileNames)
        {
            foreach (bool tempFlag in new[] { false, true })
            {
                var overrides = get_overrides(profile, tempFlag);
                var defaults = get_defaults(profile, tempFlag);
                string kind = tempFlag ? "tempflag" : "flag";
                lines.AddRange(overrides
                    .Where(x => !string.IsNullOrWhiteSpace(x.Value) &&
                        (!defaults.TryGetValue(x.Key, out string defaultValue) || !string.Equals(x.Value, defaultValue, StringComparison.Ordinal)))
                    .OrderBy(x => x.Key)
                    .Select(x => profile + "\t" + kind + "\t" + x.Key + "\t" + Convert.ToBase64String(Encoding.UTF8.GetBytes(x.Value))));
            }
        }
        AtomicFileWrite.WriteLines(StoragePath, lines);
    }

    internal static void prompt_and_edit(int flagId, bool tempFlag, Window owner = null)
    {
        try
        {
            owner ??= Application.Current.MainWindow;
            var game = new ComboBoxDark { Width = 320 };
            FeatherGameProfileDialogs.populate_feather_game_combo(game, false, Settings.Instance.FeatherGameProfile);

            var next = new ButtonDark { Content = "Continue" };
            var cancel = new ButtonDark { Content = "Cancel" };
            next.MinWidth = 90;
            next.Margin = new Thickness(4, 0, 0, 0);
            cancel.MinWidth = 80;
            cancel.Margin = new Thickness(4, 0, 0, 0);

            var buttons = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right, Margin = new Thickness(0, 12, 0, 0) };
            buttons.Children.Add(cancel);
            buttons.Children.Add(next);
            var stack = new StackPanel { Margin = new Thickness(12) };
            stack.Children.Add(new TextBlock { Text = "Which game is this " + (tempFlag ? "Tempflag" : "Flag") + " for?", FontWeight = FontWeights.Bold, FontSize = 15, Margin = new Thickness(0, 0, 0, 8) });
            var manageGames = new ButtonDark { Content = "Edit list…" };
            manageGames.Margin = new Thickness(0, 6, 0, 0);
            manageGames.HorizontalAlignment = HorizontalAlignment.Left;
            manageGames.ToolTip = "Add or remove games from this list.";
            stack.Children.Add(game);
            stack.Children.Add(manageGames);
            stack.Children.Add(buttons);

            var window = new MewWindow
            {
                Title = "Set " + (tempFlag ? "Tempflag" : "Flag") + " Description - Choose Game",
                Width = 430,
                Height = 225,
                MinWidth = 390,
                MinHeight = 205,
                WindowStartupLocation = WindowStartupLocation.CenterOwner,
                ResizeMode = ResizeMode.NoResize,
                Content = stack,
                Owner = owner,
                ShowInTaskbar = false
            };

            manageGames.Click += (_, _) => FeatherGameProfileDialogs.show_feather_profiles(window, game, false);

            string selectedProfile = string.Empty;
            cancel.Click += (_, _) => window.Close();
            next.Click += (_, _) =>
            {
                selectedProfile = game.SelectedItem?.ToString()?.Trim() ?? string.Empty;
                if (selectedProfile.Length == 0)
                    return;
                window.DialogResult = true;
                window.Close();
            };

            if (window.ShowDialog() == true && selectedProfile.Length > 0)
                edit(selectedProfile, flagId, tempFlag, owner);
        }
        catch
        {
        }
    }

    internal static void edit_current_profile(int flagId, bool tempFlag, Window owner = null)
    {
        string profile = FeatherGameProfiles.clean_name(Settings.Instance.FeatherGameProfile);
        if (profile.Length > 0)
            edit(profile, flagId, tempFlag, owner);
    }

    private static void edit(string profile, int flagId, bool tempFlag, Window owner = null)
    {
        try
        {
            owner ??= Application.Current.MainWindow;
            var box = new TextBoxDark();

            var save = new ButtonDark { Content = "Save" };
            var reset = new ButtonDark { Content = "" };
            var cancel = new ButtonDark { Content = "Cancel" };

            var defaults = get_defaults(profile, tempFlag);
            var overrides = get_overrides(profile, tempFlag);
            defaults.TryGetValue(flagId, out string defaultValue);
            overrides.TryGetValue(flagId, out string overrideValue);
            string current = !string.IsNullOrWhiteSpace(overrideValue) ? overrideValue : defaultValue ?? string.Empty;


            if (CollaborationTooltips.get_profile_tooltip(profile, tempFlag ? "tempflag" : "flag",
                flagId.ToString(System.Globalization.CultureInfo.InvariantCulture), out string collaborationValue))
                current = collaborationValue;
            box.Text = current;
            box.AcceptsReturn = true;
            box.AcceptsTab = true;
            box.TextWrapping = TextWrapping.Wrap;
            box.VerticalScrollBarVisibility = ScrollBarVisibility.Auto;
            box.MinHeight = 130;

            save.MinWidth = 80;
            save.Margin = new Thickness(4, 0, 0, 0);
            reset.Content = string.IsNullOrWhiteSpace(defaultValue) ? "Remove override" : "Reset to built-in";
            reset.MinWidth = 120;
            reset.Margin = new Thickness(4, 0, 0, 0);
            reset.IsEnabled = overrides.ContainsKey(flagId) ||
                CollaborationTooltips.get_profile_tooltip(profile, tempFlag ? "tempflag" : "flag",
                    flagId.ToString(System.Globalization.CultureInfo.InvariantCulture), out _);
            cancel.MinWidth = 80;
            cancel.Margin = new Thickness(4, 0, 0, 0);

            var label = tempFlag ? "Tempflag " : "Flag ";
            var stack = new StackPanel { Margin = new Thickness(12) };
            stack.Children.Add(new TextBlock { Text = profile, FontWeight = FontWeights.Bold, FontSize = 14, Margin = new Thickness(0, 0, 0, 3) });
            stack.Children.Add(new TextBlock { Text = label + flagId, FontWeight = FontWeights.Bold, FontSize = 16, Margin = new Thickness(0, 0, 0, 6) });
            if (string.IsNullOrWhiteSpace(defaultValue))
                stack.Children.Add(new TextBlock
                {
                    Text = "This game has no default Code Tooltip for this flag. You can save one here.",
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
                Title = "Flag Description - " + profile + " - " + label.Trim() + " " + flagId,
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
                if (!save_desc_override(overrides, flagId, null, FlagDescriptionMetadata.save, window))
                    return;
                CollaborationTooltips.save_profile_tooltip(profile, tempFlag ? "tempflag" : "flag",
                    flagId.ToString(System.Globalization.CultureInfo.InvariantCulture), null);
                window.Close();
                notify_changed();
            };
            save.Click += (_, _) =>
            {
                string value = box.Text.Trim();
                bool useDefault = value.Length == 0 ||
                    (!string.IsNullOrWhiteSpace(defaultValue) && string.Equals(value, defaultValue, StringComparison.Ordinal));
                if (!save_desc_override(overrides, flagId, useDefault ? null : value, FlagDescriptionMetadata.save, window))
                    return;
                CollaborationTooltips.save_profile_tooltip(profile, tempFlag ? "tempflag" : "flag",
                    flagId.ToString(System.Globalization.CultureInfo.InvariantCulture), value);
                window.Close();
                notify_changed();
            };
            window.ShowDialog();
        }
        catch
        {
        }
    }
}
