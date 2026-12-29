using System;
using System.Windows;
using System.Windows.Controls;

namespace UndertaleModTool;

internal static partial class NativeSettingsDialogs
{
    internal static FrameworkElement make_discord_settings()
    {
        var group = new GroupBox
        {
            Header = "Discord Rich Presence",
            Margin = new Thickness(0, 6, 0, 0),
            Padding = new Thickness(8)
        };
        var stack = new StackPanel();
        group.Content = stack;
        var settings = Settings.Instance;
        void Add(string label, string tooltip, bool initial, Action<bool> set)
        {
            var check = make_check(label, tooltip, initial);
            void Apply(bool value)
            {
                set(value);
                Settings.Save();
                DiscordRichPresence.ApplySettings();
            }
            check.Checked += (_, _) => Apply(true);
            check.Unchecked += (_, _) => Apply(false);
            stack.Children.Add(check);
        }
        Add("Discord Rich Presence", "Show your Mew Mew activity on Discord.", settings.discord_presence, value => settings.discord_presence = value);
        Add("Show project name", "Show the name of the loaded game on Discord.", settings.DiscordShowProjectName, value => settings.DiscordShowProjectName = value);
        Add("Show current resource", "Show the selected resource on Discord.", settings.discord_show_resource, value => settings.discord_show_resource = value);
        Add("Show background music", "Show the current track on Discord.", settings.discord_show_bgm, value => settings.discord_show_bgm = value);
        Add("Show elapsed time", "Show how long the current game has been open.", settings.DiscordShowElapsedTime, value => settings.DiscordShowElapsedTime = value);
        return group;
    }
}
