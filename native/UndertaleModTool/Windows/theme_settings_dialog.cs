using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using static UndertaleModTool.NativeSettingsDialogs;

namespace UndertaleModTool;

internal static class ThemeSettingsDialog
{
    private static readonly string[] theme_display_names = NativeTheme.choices.Select(choice => choice.Name).ToArray();
    private static int theme_index(string key) => Math.Max(0, Array.FindIndex(NativeTheme.choices, choice => choice.Key == key));
    private static string theme_key(int index) => NativeTheme.choices[Math.Clamp(index, 0, NativeTheme.choices.Length - 1)].Key;
    private static ComboBox combo(double width) => new ComboBoxDark { Width = width };
    private static Button button(string label) => new ButtonDark { Content = label };

    internal sealed class NamedPresetSelector
    {
        internal GroupBox Group { get; }
        internal ComboBox Selection { get; }
        internal TextBox Name { get; }
        private readonly StackPanel content;
        private readonly WrapPanel buttons;
        private readonly Func<string[]> names;

        internal NamedPresetSelector(string header, string selectionLabel, string nameLabel,
            string selectionTooltip, string nameTooltip, Func<string[]> names)
        {
            this.names = names;
            Group = new GroupBox
            {
                Header = header,
                Margin = new Thickness(0, 0, 0, 8),
                Padding = new Thickness(8)
            };
            content = new StackPanel();
            Group.Content = content;
            Selection = combo(250);
            Name = new TextBoxDark { Text = "", Width = 250 };
            content.Children.Add(make_labeled_row(selectionLabel, Selection, selectionTooltip, 125));
            content.Children.Add(make_labeled_row(nameLabel, Name, nameTooltip, 125));
            Selection.SelectionChanged += (_, _) =>
            {
                if (Selection.SelectedItem is string name)
                    Name.Text = name;
            };
            buttons = new WrapPanel { Margin = new Thickness(0, 2, 0, 0) };
            content.Children.Add(buttons);
        }

        internal void AddStatus(FrameworkElement status) =>
            content.Children.Insert(content.Children.IndexOf(buttons), status);

        internal Button AddButton(string label)
        {
            var button = ThemeSettingsDialog.button(label);
            button.Margin = new Thickness(0, 0, 7, 6);
            button.Padding = new Thickness(9, 3, 9, 3);
            buttons.Children.Add(button);
            return button;
        }

        internal void Refresh(string select = null)
        {
            string previous = select ?? Selection.SelectedItem as string;
            Selection.Items.Clear();
            foreach (string name in names())
                Selection.Items.Add(name);
            if (!string.IsNullOrEmpty(previous))
                Selection.SelectedItem = Selection.Items.Cast<object>().OfType<string>().FirstOrDefault(name =>
                    string.Equals(name, previous, StringComparison.OrdinalIgnoreCase));
        }
    }

    internal static void show(Window owner)
    {
        var settings = Settings.Instance;
        var window = new MewWindow
        {
            Title = "Mew Mew - Theme",
            Owner = owner,
            Width = 540,
            Height = 690,
            MinWidth = 460,
            MinHeight = 520,
            WindowStartupLocation = WindowStartupLocation.CenterOwner,
            ShowInTaskbar = false
        };
        fit_settings_window(window);

        bool classic = SettingsWindow.is_classic_layout;
        TabControlDark tabs = null;
        ScrollViewer classic_scroll = null;
        StackPanel presets_tab, interface_tab, canvases_tab;
        if (classic)
        {
            var classic_root = new StackPanel { Margin = new Thickness(4, 0, 4, 8) };
            presets_tab = interface_tab = canvases_tab = classic_root;
            classic_scroll = new ScrollViewer
            {
                Content = classic_root,
                VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
                HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled,
                CanContentScroll = false,
                PanningMode = PanningMode.VerticalOnly,
                Margin = new Thickness(0, 0, 0, 8)
            };
        }
        else
        {
            var tab_template = window.TryFindResource("MewMewEditorTab") as ControlTemplate;
            tabs = new TabControlDark
            {
                Margin = new Thickness(0, 0, 0, 8),
                BorderThickness = new Thickness(1)
            };
            tabs.SetResourceReference(Control.BackgroundProperty, SystemColors.WindowBrushKey);
            tabs.SetResourceReference(Control.BorderBrushProperty, SystemColors.ActiveBorderBrushKey);

            TabItemDark add_tab(string header, out StackPanel body)
            {
                body = new StackPanel { Margin = new Thickness(10) };
                var item = new TabItemDark
                {
                    Header = header,
                    Padding = new Thickness(10, 4, 10, 4),
                    Content = new ScrollViewer
                    {
                        Content = body,
                        VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
                        HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled,
                        CanContentScroll = false,
                        PanningMode = PanningMode.VerticalOnly
                    }
                };
                if (tab_template != null)
                    item.Template = tab_template;
                tabs.Items.Add(item);
                return item;
            }

            add_tab("Presets", out presets_tab);
            add_tab("Interface", out interface_tab);
            add_tab("Canvases", out canvases_tab);
        }

        var shell = new DockPanel { Margin = new Thickness(14), LastChildFill = true };
        var title_text = new TextBlock
        {
            Text = "Theme",
            FontSize = 18,
            FontWeight = FontWeights.Bold,
            Margin = new Thickness(2, 0, 0, 8)
        };
        DockPanel.SetDock(title_text, Dock.Top);
        shell.Children.Add(title_text);

        var root = presets_tab;
        var presetRow = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(0, 0, 0, 8) };
        presetRow.Children.Add(new TextBlock { Text = "Preset:", Width = 150, VerticalAlignment = VerticalAlignment.Center });
        var preset = combo(240);
        foreach (string name in theme_display_names)
            preset.Items.Add(name);
        preset.SelectedIndex = theme_index(settings.Theme);
        presetRow.Children.Add(preset);
        presets_tab.Children.Add(presetRow);

        var scrolling = new StackPanel { Margin = new Thickness(8, 5, 0, 2) };
        var code_scrolling = make_check("Code Editor", null, settings.SmoothScrolling);
        var asset_scrolling = make_check("Asset Browser", null, settings.smooth_scroll_assets);
        var resource_scrolling = make_check("Resource Editors", null, settings.smooth_scroll_resources);
        code_scrolling.Checked += (_, _) => { settings.SmoothScrolling = true; Settings.Save(); };
        code_scrolling.Unchecked += (_, _) => { settings.SmoothScrolling = false; Settings.Save(); };
        asset_scrolling.Checked += (_, _) => { settings.smooth_scroll_assets = true; Settings.Save(); };
        asset_scrolling.Unchecked += (_, _) => { settings.smooth_scroll_assets = false; Settings.Save(); };
        resource_scrolling.Checked += (_, _) => { settings.smooth_scroll_resources = true; Settings.Save(); };
        resource_scrolling.Unchecked += (_, _) => { settings.smooth_scroll_resources = false; Settings.Save(); };
        scrolling.Children.Add(code_scrolling);
        scrolling.Children.Add(asset_scrolling);
        scrolling.Children.Add(resource_scrolling);
        var scrollingExpander = new Expander { Header = "Smooth scrolling", IsExpanded = false, Margin = new Thickness(0, 0, 0, 8), Content = scrolling };
        presets_tab.Children.Add(scrollingExpander);

        presets_tab.Children.Add(new TextBlock
        {
            Text = "Choose a theme or edit the colors below. Named themes can be saved, loaded, and shared.",
            TextWrapping = TextWrapping.Wrap,
            Opacity = 0.78,
            Margin = new Thickness(0, 0, 0, 8)
        });

        var boxes = new List<(TextBox Box, Action<string> Set)>();
        bool updating = false;
        TextBlock activeThemeStatus = null;
        ThemePresetPalette pendingColors = null;
        string pendingName = null;
        var themeSaveTimer = new System.Windows.Threading.DispatcherTimer
        {
            Interval = TimeSpan.FromMilliseconds(350)
        };
        var apply_timer = new System.Windows.Threading.DispatcherTimer { Interval = TimeSpan.FromMilliseconds(220) };
        void apply_theme()
        {
            apply_timer.Stop();
            MainWindow.SetTransparencyGridColors(settings.TransparencyGridColor1, settings.TransparencyGridColor2);
            MainWindow.SetDarkMode(NativeTheme.is_dark(settings));
        }
        apply_timer.Tick += (_, _) => apply_theme();
        window.Closed += (_, _) => apply_theme();
        void ApplyAndSave()
        {
            Settings.Save();
            apply_timer.Stop();
            apply_timer.Start();
        }
        void RefreshThemeStatus()
        {
            if (activeThemeStatus == null)
                return;
            var theme = settings;
            activeThemeStatus.Text = theme.Theme == "Custom" &&
                !string.IsNullOrEmpty(theme.ThemeActivePresetName)
                ? "Active: " + theme.ThemeActivePresetName + " (changes save automatically)"
                : "Active: " + theme_display_names[theme_index(theme.Theme)];
        }
        void FlushThemeColors()
        {
            themeSaveTimer.Stop();
            ThemePresetPalette palette = pendingColors;
            string name = pendingName;
            pendingColors = null;
            pendingName = null;
            if (palette == null)
                return;
            try
            {
                if (string.IsNullOrEmpty(name))
                    ThemePresetStore.SaveLegacy(palette, settings.WelcomeAppearance);
                else
                    ThemePresetStore.Save(name, palette, overwrite: true);
            }
            catch (Exception ex)
            {
                System.Diagnostics.Debug.WriteLine(ex);
                if (window.IsVisible)
                    MessageBoxExtensions.ShowMewMewDialog(window, ex.Message, "Could not save theme colors",
                        MessageBoxButton.OK, MessageBoxImage.Error);
            }
        }
        void RestoreLegacySafely(Settings theme)
        {
            try
            {
                ThemePresetStore.RestoreLegacy(theme);
                var welcome = ThemePresetStore.LoadLegacyWelcome();
                if (welcome != null)
                    settings.WelcomeAppearance = welcome;
            }
            catch (Exception ex)
            {
                MessageBoxExtensions.ShowMewMewDialog(window, ex.Message, "Could not load Custom theme",
                    MessageBoxButton.OK, MessageBoxImage.Error);
            }
        }
        themeSaveTimer.Tick += (_, _) => FlushThemeColors();
        window.Closed += (_, _) => FlushThemeColors();
        void QueueThemeColors()
        {
            pendingColors = ThemePresetPalette.Capture(settings);
            pendingName = settings.ThemeActivePresetName;
            themeSaveTimer.Stop();
            themeSaveTimer.Start();
        }
        bool EditTheme(Action change)
        {
            if (updating)
                return false;
            var theme = settings;
            if (theme.Theme != "Custom")
            {
                FlushThemeColors();
                try
                {
                    ThemePresetStore.SaveLegacy(theme, theme.WelcomeAppearance);
                }
                catch (Exception ex)
                {
                    MessageBoxExtensions.ShowMewMewDialog(window, ex.Message, "Could not save Custom theme",
                        MessageBoxButton.OK, MessageBoxImage.Error);
                    return false;
                }
                NativeTheme.capture(theme).ApplyTo(theme);
                theme.ThemeActivePresetName = "";
            }
            theme.Theme = "Custom";
            updating = true;
            try
            {
                preset.SelectedIndex = theme_index("Custom");
            }
            finally
            {
                updating = false;
            }
            change();
            QueueThemeColors();
            RefreshThemeStatus();
            ApplyAndSave();
            return true;
        }
        TextBox AddThemeColor(Panel host, string label, string value, Action<string> set, bool allowAlpha = false)
        {
            var box = add_color_row(host, label, value, normalized => EditTheme(() => set(normalized)), allowAlpha);
            boxes.Add((box, set));
            return box;
        }
        ComboBox tooltipMode = null;
        TextBox tooltipColor = null;
        void RefreshTooltipControls(ThemePresetPalette palette)
        {
            var theme = settings;
            tooltipMode.SelectedItem = theme.Theme == "Custom" ? theme.ThemeTooltipTextMode : "Normal";
            tooltipColor.Text = theme.Theme == "Custom" ? theme.ThemeTooltipTextColor : palette.TextColor;
            if (tooltipColor.Parent is FrameworkElement row)
                row.IsEnabled = Equals(tooltipMode.SelectedItem, "Custom");
        }
        void PopulateBoxes(ThemePresetPalette palette)
        {
            updating = true;
            try
            {
                string[] values =
                {
                    palette.WindowColor, palette.ControlColor, palette.ControlLightColor, palette.BorderColor,
                    palette.TextColor, palette.GrayTextColor, palette.InactiveSelectionColor, palette.HighlightColor,
                    palette.HighlightTextColor, palette.EditorBackgroundColor, palette.EditorTextColor,
                    palette.EditorLineNumbersColor, palette.EditorSelectionColor, palette.EditorSelectionTextColor,
                    palette.RoomBackgroundColor, palette.RoomGridColor,
                    settings.TransparencyGridColor1, settings.TransparencyGridColor2,
                    NativeTheme.capture(settings).WelcomeTile1Color, NativeTheme.capture(settings).WelcomeTile2Color
                };
                for (int i = 0; i < boxes.Count && i < values.Length; i++)
                    boxes[i].Box.Text = values[i];
                RefreshTooltipControls(palette);
            }
            finally
            {
                updating = false;
            }
        }

        var uiGroup = new GroupBox { Header = "Interface", Margin = new Thickness(0, 0, 0, 8), Padding = new Thickness(8) };
        var ui = new StackPanel();
        uiGroup.Content = ui;
        var effective = NativeTheme.capture(settings);
        AddThemeColor(ui, "Window background", effective.WindowColor, v => settings.ThemeWindowColor = v);
        AddThemeColor(ui, "Panels / controls", effective.ControlColor, v => settings.ThemeControlColor = v);
        AddThemeColor(ui, "Raised / hover", effective.ControlLightColor, v => settings.ThemeControlLightColor = v);
        AddThemeColor(ui, "Borders", effective.BorderColor, v => settings.ThemeBorderColor = v);
        AddThemeColor(ui, "Text", effective.TextColor, v => settings.ThemeTextColor = v);
        AddThemeColor(ui, "Muted text", effective.GrayTextColor, v => settings.ThemeGrayTextColor = v);
        tooltipMode = combo(160);
        foreach (string mode in new[] { "Normal", "Dim", "Custom" })
            tooltipMode.Items.Add(mode);
        ui.Children.Add(make_labeled_row("Tooltip text:", tooltipMode, null, 150));
        tooltipColor = add_color_row(ui, "Tooltip color", effective.TextColor,
            value => EditTheme(() => settings.ThemeTooltipTextColor = value));
        updating = true;
        try { RefreshTooltipControls(effective); }
        finally { updating = false; }
        tooltipMode.SelectionChanged += (_, _) =>
        {
            if (updating || tooltipMode.SelectedItem is not string mode)
                return;
            EditTheme(() => settings.ThemeTooltipTextMode = mode);
            updating = true;
            try { RefreshTooltipControls(NativeTheme.capture(settings)); }
            finally { updating = false; }
        };
        AddThemeColor(ui, "Inactive selection", effective.InactiveSelectionColor, v => settings.ThemeInactiveSelectionColor = v);
        AddThemeColor(ui, "Accent / selection", effective.HighlightColor, v => settings.ThemeHighlightColor = v);
        AddThemeColor(ui, "Accent text", effective.HighlightTextColor, v => settings.ThemeHighlightTextColor = v);
        interface_tab.Children.Add(uiGroup);

        var editorGroup = new GroupBox { Header = "Code editor canvas", Margin = new Thickness(0, 0, 0, 8), Padding = new Thickness(8) };
        var editor = new StackPanel();
        editorGroup.Content = editor;
        AddThemeColor(editor, "Editor background", effective.EditorBackgroundColor, v => settings.ThemeEditorBackgroundColor = v);
        AddThemeColor(editor, "Default text", effective.EditorTextColor, v => settings.ThemeEditorTextColor = v);
        AddThemeColor(editor, "Line numbers", effective.EditorLineNumbersColor, v => settings.ThemeEditorLineNumbersColor = v);
        AddThemeColor(editor, "Selection", effective.EditorSelectionColor, v => settings.ThemeEditorSelectionColor = v);
        AddThemeColor(editor, "Selected text", effective.EditorSelectionTextColor, v => settings.ThemeEditorSelectionTextColor = v);
        canvases_tab.Children.Add(editorGroup);

        var roomGroup = new GroupBox { Header = "Room editor canvas", Margin = new Thickness(0, 0, 0, 8), Padding = new Thickness(8) };
        var roomColors = new StackPanel();
        roomGroup.Content = roomColors;
        AddThemeColor(roomColors, "Room background", effective.RoomBackgroundColor, v => settings.ThemeRoomBackgroundColor = v);
        AddThemeColor(roomColors, "Grid color", effective.RoomGridColor, v => settings.ThemeRoomGridColor = v);
        canvases_tab.Children.Add(roomGroup);

        var transparencyGroup = new GroupBox { Header = "Transparency grid colors", Margin = new Thickness(0, 0, 0, 8), Padding = new Thickness(8) };
        var transparency = new StackPanel();
        transparencyGroup.Content = transparency;
        AddThemeColor(transparency, "Color 1", settings.TransparencyGridColor1,
            v => settings.TransparencyGridColor1 = v, allowAlpha: true);
        AddThemeColor(transparency, "Color 2", settings.TransparencyGridColor2,
            v => settings.TransparencyGridColor2 = v, allowAlpha: true);
        canvases_tab.Children.Add(transparencyGroup);

        var namedSelector = new NamedPresetSelector("Named custom themes", "Saved themes:", "Theme name:",
            "Select a saved theme, then load, export, or delete it.",
            "Save the current appearance as a custom theme.", ThemePresetStore.Names);
        var namedGroup = namedSelector.Group;
        var savedThemes = namedSelector.Selection;
        var themeName = namedSelector.Name;
        activeThemeStatus = new TextBlock
        {
            Margin = new Thickness(0, 6, 0, 7),
            TextWrapping = TextWrapping.Wrap,
            Opacity = 0.8
        };
        namedSelector.AddStatus(activeThemeStatus);

        void RefreshSavedThemes(string select = null)
        {
            namedSelector.Refresh(select);
            RefreshThemeStatus();
        }
        void SelectNamedTheme(string name)
        {
            FlushThemeColors();
            var theme = settings;
            if (string.IsNullOrEmpty(theme.ThemeActivePresetName))
                ThemePresetStore.SaveLegacy(theme, settings.WelcomeAppearance);
            var welcome = ThemePresetStore.LoadWelcome(name);
            if (welcome == null)
                ThemePresetStore.SaveWelcome(name, settings.WelcomeAppearance);
            else
                settings.WelcomeAppearance = welcome;
            ThemePresetStore.Apply(name, theme);
            theme.Theme = "Custom";
            theme.ThemeActivePresetName = name;
            updating = true;
            try
            {
                preset.SelectedIndex = theme_index("Custom");
                PopulateBoxes(NativeTheme.capture(settings));
            }
            finally
            {
                updating = false;
            }
            RefreshSavedThemes(name);
            ApplyAndSave();
        }
        void OfferWelcomePresetMerge(string name)
        {
            var legacy = NativeWelcomeAppearance.LoadPreset(name);
            if (legacy == null || !ThemePresetStore.Contains(name))
                return;
            if (MessageBoxExtensions.ShowMewMewDialog(window,
                "A Welcome Screen preset named '" + name +
                "' shares its name with a theme preset. Merge them?\n\n(I made them one in the same now.)",
                "Merge presets?", MessageBoxButton.YesNo,
                MessageBoxImage.Question) != MessageBoxResult.Yes)
                return;
            try
            {
                FlushThemeColors();
                ThemePresetStore.SaveWelcome(name, legacy);
                var theme = settings;
                if (theme.Theme == "Custom" &&
                    string.Equals(theme.ThemeActivePresetName, name, StringComparison.OrdinalIgnoreCase))
                {
                    settings.WelcomeAppearance = legacy;
                    Settings.Save();
                    NativeWelcomeAppearance.apply_resources(settings);
                }
                NativeWelcomeAppearance.DeletePreset(name);
            }
            catch (Exception ex)
            {
                MessageBoxExtensions.ShowMewMewDialog(window, ex.Message, "Could not save theme",
                    MessageBoxButton.OK, MessageBoxImage.Error);
            }
        }
        Button MakeThemeButton(string label) => namedSelector.AddButton(label);
        MakeThemeButton("Load").Click += (_, _) =>
        {
            if (savedThemes.SelectedItem is not string name)
                return;
            try
            {
                SelectNamedTheme(name);
            }
            catch (Exception ex)
            {
                MessageBoxExtensions.ShowMewMewDialog(window, ex.Message, "Could not load theme",
                    MessageBoxButton.OK, MessageBoxImage.Error);
            }
        };
        MakeThemeButton("Use Custom").Click += (_, _) =>
        {
            FlushThemeColors();
            var theme = settings;
            theme.ThemeActivePresetName = "";
            theme.Theme = "Custom";
            RestoreLegacySafely(theme);
            updating = true;
            try
            {
                preset.SelectedIndex = 9;
                PopulateBoxes(NativeTheme.capture(settings));
            }
            finally
            {
                updating = false;
            }
            RefreshThemeStatus();
            ApplyAndSave();
        };
        MakeThemeButton("Save as…").Click += (_, _) =>
        {
            string name = themeName.Text.Trim();
            if (!ThemePresetStore.IsValidName(name))
            {
                MessageBoxExtensions.ShowMewMewDialog(window, "Enter a name containing 1-64 characters.",
                    "Theme preset", MessageBoxButton.OK, MessageBoxImage.Warning);
                return;
            }
            try
            {
                FlushThemeColors();
                bool exists = ThemePresetStore.Contains(name);
                if (exists && MessageBoxExtensions.ShowMewMewDialog(window,
                    "Replace the existing theme '" + name + "'?", "Overwrite theme",
                    MessageBoxButton.YesNo, MessageBoxImage.Question) != MessageBoxResult.Yes)
                    return;

                var theme = settings;
                ThemePresetPalette colors = theme.Theme == "Custom"
                    ? ThemePresetPalette.Capture(theme)
                    : NativeTheme.capture(theme);
                ThemePresetStore.Save(name, colors, overwrite: exists,
                    welcome: settings.WelcomeAppearance);
                OfferWelcomePresetMerge(name);
                SelectNamedTheme(name);
            }
            catch (Exception ex)
            {
                MessageBoxExtensions.ShowMewMewDialog(window, ex.Message, "Could not save theme",
                    MessageBoxButton.OK, MessageBoxImage.Error);
            }
        };
        MakeThemeButton("Delete").Click += (_, _) =>
        {
            if (savedThemes.SelectedItem is not string name)
                return;
            if (MessageBoxExtensions.ShowMewMewDialog(window, "Delete saved theme '" + name + "'?",
                    "Delete theme", MessageBoxButton.YesNo,
                    MessageBoxImage.Question) != MessageBoxResult.Yes)
                return;
            try
            {
                FlushThemeColors();
                ThemePresetStore.Delete(name);
                var theme = settings;
                if (string.Equals(theme.ThemeActivePresetName, name, StringComparison.OrdinalIgnoreCase))
                {
                    theme.ThemeActivePresetName = "";
                    RestoreLegacySafely(theme);
                    theme.Theme = "Custom";
                    updating = true;
                    try
                    {
                        preset.SelectedIndex = 9;
                        PopulateBoxes(NativeTheme.capture(settings));
                    }
                    finally
                    {
                        updating = false;
                    }
                    ApplyAndSave();
                }
                RefreshSavedThemes();
            }
            catch (Exception ex)
            {
                MessageBoxExtensions.ShowMewMewDialog(window, ex.Message, "Could not delete theme",
                    MessageBoxButton.OK, MessageBoxImage.Error);
            }
        };
        MakeThemeButton("Import…").Click += (_, _) =>
        {
            var picker = new Microsoft.Win32.OpenFileDialog
            {
                Title = "Import theme preset",
                Filter = "Theme presets (*.zip;*.json)|*.zip;*.json|ZIP theme presets (*.zip)|*.zip|Legacy theme presets (*.json)|*.json",
                CheckFileExists = true,
                Multiselect = false
            };
            if (picker.ShowDialog(window) != true)
                return;
            try
            {
                string name = ThemePresetStore.InspectImport(picker.FileName);
                bool overwrite = ThemePresetStore.Contains(name);
                if (overwrite && MessageBoxExtensions.ShowMewMewDialog(window,
                    "Replace the existing theme '" + name + "'?", "Overwrite theme",
                    MessageBoxButton.YesNo, MessageBoxImage.Question) != MessageBoxResult.Yes)
                    return;
                FlushThemeColors();
                ThemePresetStore.Import(picker.FileName, overwrite, NativeWelcomeAppearance.import_image);
                OfferWelcomePresetMerge(name);
                if (string.Equals(settings.ThemeActivePresetName,
                    name, StringComparison.OrdinalIgnoreCase))
                    SelectNamedTheme(name);
                else
                    RefreshSavedThemes(name);
            }
            catch (Exception ex)
            {
                MessageBoxExtensions.ShowMewMewDialog(window, ex.Message, "Could not import theme",
                    MessageBoxButton.OK, MessageBoxImage.Error);
            }
        };
        MakeThemeButton("Export…").Click += (_, _) =>
        {
            if (savedThemes.SelectedItem is not string name)
                return;
            var picker = new Microsoft.Win32.SaveFileDialog
            {
                Title = "Export theme preset",
                Filter = "Theme presets (*.zip)|*.zip",
                DefaultExt = ".zip",
                AddExtension = true,
                OverwritePrompt = true,
                FileName = new string(name.Select(c =>
                    Path.GetInvalidFileNameChars().Contains(c) ? '_' : c).ToArray()) + ".zip"
            };
            if (picker.ShowDialog(window) != true)
                return;
            try
            {
                ThemePresetStore.Export(name, picker.FileName, NativeWelcomeAppearance.export_image);
            }
            catch (Exception ex)
            {
                MessageBoxExtensions.ShowMewMewDialog(window, ex.Message, "Could not export theme",
                    MessageBoxButton.OK, MessageBoxImage.Error);
            }
        };
        root.Children.Remove(scrollingExpander);
        presets_tab.Children.Add(namedGroup);
        RefreshSavedThemes(settings.ThemeActivePresetName);

        var instanceGroup = new Expander
        {
            Header = "Instance themes",
            Margin = new Thickness(0, 0, 0, 10)
        };
        var instanceOptions = new StackPanel { Margin = new Thickness(10, 8, 4, 8) };
        instanceGroup.Content = instanceOptions;
        instanceOptions.Children.Add(new TextBlock
        {
            Text = "You can set a different theme to be used for every instance of the tool open.",
            TextWrapping = TextWrapping.Wrap,
            Opacity = 0.78,
            Margin = new Thickness(0, 0, 0, 8)
        });
        instanceOptions.Children.Add(new TextBlock
        {
            Text = "Current instance: " + InstanceThemes.Slot,
            Margin = new Thickness(0, 0, 0, 6)
        });
        try
        {
            var assignments = InstanceThemes.ReadAssignments();
            for (int i = 0; i < InstanceThemes.AssignedSlots; i++)
            {
                var selector = combo(250);
                selector.Items.Add("Default theme");
                foreach (string name in ThemePresetStore.Names())
                    selector.Items.Add(name);
                if (!string.IsNullOrEmpty(assignments[i]) &&
                    !selector.Items.Cast<string>().Skip(1).Any(name =>
                        string.Equals(name, assignments[i], StringComparison.OrdinalIgnoreCase)))
                    selector.Items.Add(assignments[i]);
                selector.SelectedIndex = string.IsNullOrEmpty(assignments[i]) ? 0 :
                    1 + selector.Items.Cast<string>().Skip(1).ToList().FindIndex(name =>
                        string.Equals(name, assignments[i], StringComparison.OrdinalIgnoreCase));
                int slot = i;
                selector.SelectionChanged += (_, _) =>
                {
                    if (selector.SelectedIndex < 0)
                        return;
                    try
                    {
                        var current = InstanceThemes.ReadAssignments();
                        current[slot] = selector.SelectedIndex > 0 ? selector.SelectedItem as string : "";
                        InstanceThemes.SaveAssignments(current);
                    }
                    catch (Exception ex)
                    {
                        MessageBoxExtensions.ShowMewMewDialog(window, ex.Message, "Could not save instance themes",
                            MessageBoxButton.OK, MessageBoxImage.Error);
                    }
                };
                instanceOptions.Children.Add(make_labeled_row("Instance " + (i + 1) + ":",
                    selector, "Theme for this instance on startup.", 125));
            }
        }
        catch (Exception ex)
        {
            System.Diagnostics.Debug.WriteLine(ex);
        }
        presets_tab.Children.Add(instanceGroup);

        var welcomeGroup = new Expander
        {
            Header = "Welcome Screen",
            IsExpanded = false,
            Margin = new Thickness(0, 0, 0, 10)
        };
        var welcomeOptions = new StackPanel { Margin = new Thickness(10, 8, 4, 8) };
        welcomeOptions.Children.Add(new TextBlock
        {
            Text = "Choose the Welcome Screen art and background layout.",
            TextWrapping = TextWrapping.Wrap,
            Opacity = 0.78,
            Margin = new Thickness(0, 0, 0, 9)
        });
        var customizeWelcome = button("Customize Welcome Screen…");
        customizeWelcome.HorizontalAlignment = HorizontalAlignment.Left;
        customizeWelcome.Padding = new Thickness(10, 5, 10, 5);
        customizeWelcome.Click += (_, _) =>
        {
            FlushThemeColors();
            NativeWelcomeAppearance.show(window);
        };
        AddThemeColor(welcomeOptions, "Tile 1 color", NativeTheme.capture(settings).WelcomeTile1Color,
            v => settings.ThemeWelcomeTile1Color = v);
        AddThemeColor(welcomeOptions, "Tile 2 color", NativeTheme.capture(settings).WelcomeTile2Color,
            v => settings.ThemeWelcomeTile2Color = v);
        welcomeOptions.Children.Add(customizeWelcome);
        welcomeGroup.Content = welcomeOptions;
        presets_tab.Children.Add(welcomeGroup);
        presets_tab.Children.Add(scrollingExpander);

        preset.SelectionChanged += (_, _) =>
        {
            if (updating)
                return;
            FlushThemeColors();
            var theme = settings;
            if (!string.IsNullOrEmpty(theme.ThemeActivePresetName))
            {
                theme.ThemeActivePresetName = "";
                RestoreLegacySafely(theme);
            }
            string key = theme_key(preset.SelectedIndex);
            if (key == "Custom")
            {
                theme.Theme = "Custom";
                RestoreLegacySafely(theme);
                PopulateBoxes(NativeTheme.capture(settings));
            }
            else
            {
                theme.Theme = key;
                PopulateBoxes(NativeTheme.capture(settings));
            }
            RefreshThemeStatus();
            ApplyAndSave();
        };

        var footer = new DockPanel { Margin = new Thickness(0, 2, 0, 0) };
        var reset = button("Restore Mew Mew defaults");
        reset.ToolTip = "Restore the theme to the original colors.";
        reset.HorizontalAlignment = HorizontalAlignment.Left;
        reset.Click += (_, _) =>
        {
            FlushThemeColors();
            var theme = settings;
            theme.Theme = "MewMewPink";
            theme.ThemeActivePresetName = "";
            theme.TransparencyGridColor1 = "#FF666666";
            theme.TransparencyGridColor2 = "#FF999999";
            NativeTheme.capture(theme).ApplyTo(theme);
            try
            {
                ThemePresetStore.SaveLegacy(theme, theme.WelcomeAppearance);
            }
            catch (Exception ex)
            {
                MessageBoxExtensions.ShowMewMewDialog(window, ex.Message, "Could not save Custom theme",
                    MessageBoxButton.OK, MessageBoxImage.Error);
            }
            updating = true;
            try
            {
                preset.SelectedIndex = 0;
                PopulateBoxes(NativeTheme.capture(settings));
            }
            finally
            {
                updating = false;
            }
            RefreshThemeStatus();
            ApplyAndSave();
        };
        DockPanel.SetDock(reset, Dock.Left);
        footer.Children.Add(reset);

        var close = button("Close");
        close.Width = 90;
        close.HorizontalAlignment = HorizontalAlignment.Right;
        close.Click += (_, _) => window.Close();
        DockPanel.SetDock(close, Dock.Right);
        footer.Children.Add(close);
        DockPanel.SetDock(footer, Dock.Bottom);
        shell.Children.Add(footer);
        shell.Children.Add(classic ? (UIElement)classic_scroll : tabs);

        window.Content = shell;
        smooth_scroll.init(window, () => Settings.Instance.smooth_scroll_resources, nameof(Settings.smooth_scroll_resources));
        window.Loaded += (_, _) =>
        {
            var legacyNames = NativeWelcomeAppearance.PresetNames();
            foreach (string name in ThemePresetStore.Names())
                if (legacyNames.Contains(name, StringComparer.OrdinalIgnoreCase))
                    OfferWelcomePresetMerge(name);
        };
        window.ShowDialog();
    }

}
