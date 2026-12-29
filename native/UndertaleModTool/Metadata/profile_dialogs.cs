using System;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;

namespace UndertaleModTool;

internal static class FeatherGameProfileDialogs
{
    internal static void populate_feather_game_combo(ComboBox combo, bool includeNone, string selectedProfile)
    {
        if (combo == null)
            return;
        combo.Items.Clear();
        if (includeNone)
            combo.Items.Add("None");
        foreach (string profile in FeatherGameProfiles.installed_profiles(Settings.Instance.FeatherGameProfiles))
            combo.Items.Add(profile);

        selectedProfile = FeatherGameProfiles.clean_name(selectedProfile);
        int selectedIndex = -1;
        for (int i = 0; i < combo.Items.Count; i++)
        {
            string item = combo.Items[i]?.ToString() ?? string.Empty;
            if ((selectedProfile.Length == 0 && includeNone && item == "None") ||
                string.Equals(item, selectedProfile, StringComparison.OrdinalIgnoreCase))
            {
                selectedIndex = i;
                break;
            }
        }
        if (selectedIndex < 0 && combo.Items.Count > 0)
            selectedIndex = 0;
        combo.SelectedIndex = selectedIndex;
    }

    internal static void show_feather_profiles(Window owner, ComboBox linkedCombo = null, bool linkedComboIncludesNone = false)
    {
        var profiles = FeatherGameProfiles.installed_profiles(Settings.Instance.FeatherGameProfiles);
        var palette = NativeTheme.current(Settings.Instance);
        var list = new ListBox
        {
            MinHeight = 170,
            Margin = new Thickness(0, 8, 0, 8),
            Background = new SolidColorBrush(palette.Control),
            Foreground = new SolidColorBrush(palette.Text),
            BorderBrush = new SolidColorBrush(palette.Border),
            BorderThickness = new Thickness(1)
        };
        list.Resources[SystemColors.HighlightBrushKey] = new SolidColorBrush(palette.Highlight);
        list.Resources[SystemColors.InactiveSelectionHighlightBrushKey] = new SolidColorBrush(palette.Highlight);
        list.Resources[SystemColors.HighlightTextBrushKey] = new SolidColorBrush(palette.HighlightText);

        var itemStyle = new Style(typeof(ListBoxItem));
        itemStyle.Setters.Add(new Setter(Control.ForegroundProperty, new SolidColorBrush(palette.Text)));
        itemStyle.Setters.Add(new Setter(Control.BackgroundProperty, Brushes.Transparent));
        itemStyle.Setters.Add(new Setter(Control.PaddingProperty, new Thickness(7, 4, 7, 4)));
        itemStyle.Setters.Add(new Setter(Control.HorizontalContentAlignmentProperty, HorizontalAlignment.Stretch));
        var selectedTrigger = new Trigger { Property = ListBoxItem.IsSelectedProperty, Value = true };
        selectedTrigger.Setters.Add(new Setter(Control.BackgroundProperty, new SolidColorBrush(palette.Highlight)));
        selectedTrigger.Setters.Add(new Setter(Control.ForegroundProperty, new SolidColorBrush(palette.HighlightText)));
        itemStyle.Triggers.Add(selectedTrigger);
        var hoverTrigger = new Trigger { Property = UIElement.IsMouseOverProperty, Value = true };
        hoverTrigger.Setters.Add(new Setter(Control.BackgroundProperty, new SolidColorBrush(palette.ControlLight)));
        itemStyle.Triggers.Add(hoverTrigger);
        list.ItemContainerStyle = itemStyle;
        list.ItemsSource = profiles;

        var input = new TextBoxDark();
        input.ToolTip = "Keep descriptions separate by game profile.";
        input.Margin = new Thickness(0, 0, 0, 8);

        var add = new ButtonDark { Content = "Add" };
        add.MinWidth = 80;
        var remove = new ButtonDark { Content = "Remove selected" };
        remove.MinWidth = 120;
        remove.Margin = new Thickness(6, 0, 0, 0);
        var close = new ButtonDark { Content = "Close" };
        close.MinWidth = 80;
        close.Margin = new Thickness(6, 0, 0, 0);

        var buttons = new StackPanel
        {
            Orientation = Orientation.Horizontal,
            HorizontalAlignment = HorizontalAlignment.Right
        };
        buttons.Children.Add(add);
        buttons.Children.Add(remove);
        buttons.Children.Add(close);

        var stack = new StackPanel { Margin = new Thickness(12) };
        stack.Children.Add(new TextBlock
        {
            Text = "Code Tooltip game profiles",
            FontWeight = FontWeights.Bold,
            FontSize = 16
        });
        stack.Children.Add(new TextBlock
        {
            Text = "Add or remove games shown by “What game is this for?”.",
            TextWrapping = TextWrapping.Wrap,
            Opacity = 0.78,
            Margin = new Thickness(0, 4, 0, 6)
        });
        stack.Children.Add(list);
        stack.Children.Add(input);
        stack.Children.Add(buttons);

        var window = new MewWindow
        {
            Title = "Code Tooltip Game Profiles",
            Width = 520,
            Height = 390,
            MinWidth = 430,
            MinHeight = 330,
            WindowStartupLocation = WindowStartupLocation.CenterOwner,
            ResizeMode = ResizeMode.CanResizeWithGrip,
            Content = stack,
            Owner = owner,
            ShowInTaskbar = false
        };

        Action refresh = () =>
        {
            profiles = FeatherGameProfiles.installed_profiles(Settings.Instance.FeatherGameProfiles);
            list.ItemsSource = null;
            list.ItemsSource = profiles;
            if (linkedCombo != null)
                populate_feather_game_combo(linkedCombo, linkedComboIncludesNone, Settings.Instance.FeatherGameProfile);
        };

        add.Click += (_, _) =>
        {
            string name = FeatherGameProfiles.clean_name(input.Text);
            if (name.Length == 0)
            {
                MessageBoxExtensions.ShowMewMewDialog(window, "You cannot create an empty profile.", "Code Tooltip Game Profiles", MessageBoxButton.OK, MessageBoxImage.Warning);
                return;
            }
            if (name.Contains('\t') || name.Contains('\r') || name.Contains('\n'))
                return;
            if (name.Length > 120)
                name = name.Substring(0, 120).Trim();
            if (profiles.Contains(name, StringComparer.OrdinalIgnoreCase))
            {
                MessageBoxExtensions.ShowMewMewDialog(window, "You cannot create a duplicate profile.", "Code Tooltip Game Profiles", MessageBoxButton.OK, MessageBoxImage.Warning);
                return;
            }
            profiles.Add(name);
            Settings.Instance.FeatherGameProfiles = FeatherGameProfiles.persisted_profiles(profiles);
            if (string.IsNullOrWhiteSpace(Settings.Instance.FeatherGameProfile))
                Settings.Instance.select_feather_profile(name);
            Settings.Save();
            FlagDescriptionMetadata.notify_changed();
            input.Clear();
            refresh();
            list.SelectedItem = name;
        };

        remove.Click += (_, _) =>
        {
            string selected = list.SelectedItem?.ToString() ?? string.Empty;
            if (selected.Length == 0)
                return;
            profiles.RemoveAll(x => string.Equals(x, selected, StringComparison.OrdinalIgnoreCase));
            Settings.Instance.FeatherGameProfiles = FeatherGameProfiles.persisted_profiles(profiles);
            if (string.Equals(Settings.Instance.FeatherGameProfile, selected, StringComparison.OrdinalIgnoreCase))
                Settings.Instance.select_feather_profile(string.Empty);
            Settings.Save();
            FlagDescriptionMetadata.notify_changed();
            refresh();
        };

        close.Click += (_, _) => window.Close();
        window.ShowDialog();
    }

    internal static string prompt_for_profile(Window owner, string functionName)
    {
        try
        {
            owner ??= Application.Current.MainWindow;
            var game = new ComboBoxDark { Width = 320 };
            populate_feather_game_combo(game, false, Settings.Instance.FeatherGameProfile);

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
            stack.Children.Add(new TextBlock { Text = "Which game is this Code Tooltip for?", FontWeight = FontWeights.Bold, FontSize = 15, Margin = new Thickness(0, 0, 0, 8) });
            stack.Children.Add(new TextBlock { Text = functionName, Opacity = 0.78, Margin = new Thickness(0, 0, 0, 8) });
            var manageGames = new ButtonDark { Content = "Edit list…" };
            manageGames.Margin = new Thickness(0, 6, 0, 0);
            manageGames.HorizontalAlignment = HorizontalAlignment.Left;
            manageGames.ToolTip = "Add or remove games from this list.";
            stack.Children.Add(game);
            stack.Children.Add(manageGames);
            stack.Children.Add(buttons);

            var window = new MewWindow
            {
                Title = "Set Code Tooltip Description - Choose Game",
                Width = 430,
                Height = 245,
                MinWidth = 390,
                MinHeight = 225,
                WindowStartupLocation = WindowStartupLocation.CenterOwner,
                ResizeMode = ResizeMode.NoResize,
                Content = stack,
                Owner = owner,
                ShowInTaskbar = false
            };

            manageGames.Click += (_, _) => show_feather_profiles(window, game, false);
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

            return window.ShowDialog() == true ? selectedProfile : string.Empty;
        }
        catch
        {
            return string.Empty;
        }
    }

}
