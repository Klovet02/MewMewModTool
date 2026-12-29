using System.Linq;
using System;
using System.Collections.Generic;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Data;
using System.Windows.Media;
using System.Windows.Input;

namespace UndertaleModTool;

internal static partial class NativeSettingsDialogs
{
    private static MewWindow create(SettingsWindow owner, string title, double width, double height, out StackPanel root)
    {
        root = new StackPanel { Margin = new Thickness(16), DataContext = owner };
        var window = new MewWindow
        {
            Title = title,
            Owner = owner,
            Width = width,
            Height = height,
            MaxHeight = SystemParameters.WorkArea.Height - 24,
            MinWidth = Math.Min(width, 430),
            MinHeight = 280,
            WindowStartupLocation = WindowStartupLocation.CenterOwner,
            ShowInTaskbar = false,
            Content = new ScrollViewer { Content = root, VerticalScrollBarVisibility = ScrollBarVisibility.Auto, HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled }
        };
        smooth_scroll.init(window, () => Settings.Instance.smooth_scroll_resources, nameof(Settings.smooth_scroll_resources));
        return window;
    }

    private static StackPanel section(Panel root, string title)
    {
        root.Children.Add(make_section(title, out var stack));
        return stack;
    }

    private static void heading(Panel root, string title)
    {
        root.Children.Add(new TextBlock { Text = title, FontSize = 18, FontWeight = FontWeights.Bold, Margin = new Thickness(0, 0, 0, 8) });
    }

    private static Button button(Panel root, string title, Action action)
    {
        var button = new ButtonDark { Content = title, HorizontalAlignment = HorizontalAlignment.Left, Margin = new Thickness(0, 2, 0, 5), Padding = new Thickness(8, 3, 8, 3) };
        button.Click += (_, _) => action();
        root.Children.Add(button);
        return button;
    }

    private static void row(Panel root, string title, FrameworkElement control)
    {
        root.Children.Add(make_labeled_row(title, control));
    }

    private static CheckBox bound_check(Panel root, string title, string path, string tooltip = null)
    {
        var box = make_check(title, tooltip, false);
        box.SetBinding(ToggleButton.IsCheckedProperty, new Binding(path) { Mode = BindingMode.TwoWay });
        root.Children.Add(box);
        return box;
    }

    private static CheckBox check(Panel root, string title, bool value, Action<bool> change, string tooltip = null)
    {
        var box = make_check(title, tooltip, value);
        box.Checked += (_, _) => change(true);
        box.Unchecked += (_, _) => change(false);
        root.Children.Add(box);
        return box;
    }

    private static void apply()
    {
        Settings.Save();
        MainWindow.SetDarkMode(Settings.Instance.EnableDarkMode);
    }

    internal static FrameworkElement make_ui_scale_settings()
    {
        var scaleRow = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(0, 2, 0, 5) };
        scaleRow.Children.Add(new TextBlock
        {
            Text = "UI scale:",
            Width = 110,
            VerticalAlignment = VerticalAlignment.Center
        });
        var scaleSlider = new Slider
        {
            Minimum = 60,
            Maximum = 120,
            TickFrequency = 1,
            IsSnapToTickEnabled = true,
            SmallChange = 1,
            LargeChange = 10,
            Width = 130,
            VerticalAlignment = VerticalAlignment.Center,
            ToolTip = "Scale the UI.",
            Value = Math.Clamp(Math.Round(Settings.Instance.UiScale * 100), 60, 120)
        };
        var scaleText = new TextBoxDark { Text = scaleSlider.Value.ToString("0", System.Globalization.CultureInfo.InvariantCulture), Width = 44 };
        scaleText.Margin = new Thickness(6, 0, 0, 0);
        scaleText.VerticalContentAlignment = VerticalAlignment.Center;
        scaleText.MaxLength = 3;
        scaleText.PreviewTextInput += (_, e) => e.Handled = e.Text.Any(c => c < '0' || c > '9');
        DataObject.AddPastingHandler(scaleText, (_, e) =>
        {
            if (!e.DataObject.GetDataPresent(DataFormats.UnicodeText) ||
                e.DataObject.GetData(DataFormats.UnicodeText) is not string text ||
                text.Length == 0 || text.Any(c => c < '0' || c > '9'))
                e.CancelCommand();
        });
        void CommitScaleText()
        {
            if (int.TryParse(scaleText.Text, out int value))
                scaleSlider.Value = Math.Clamp(value, 60, 120);
            scaleText.Text = scaleSlider.Value.ToString("0", System.Globalization.CultureInfo.InvariantCulture);
        }
        scaleText.LostKeyboardFocus += (_, _) => CommitScaleText();
        scaleText.PreviewKeyDown += (_, e) =>
        {
            if (e.Key == Key.Enter)
            {
                CommitScaleText();
                e.Handled = true;
            }
            else if (e.Key == Key.Escape)
            {
                scaleText.Text = scaleSlider.Value.ToString("0", System.Globalization.CultureInfo.InvariantCulture);
                e.Handled = true;
            }
        };
        scaleSlider.ValueChanged += (_, _) =>
        {
            scaleText.Text = scaleSlider.Value.ToString("0", System.Globalization.CultureInfo.InvariantCulture);
            Settings.Instance.UiScale = scaleSlider.Value / 100.0;
            Settings.Save();
            ui_scale.queue_refresh();
        };
        scaleRow.Children.Add(scaleSlider);
        scaleRow.Children.Add(scaleText);
        scaleRow.Children.Add(new TextBlock { Text = "%", Margin = new Thickness(3, 0, 0, 0), VerticalAlignment = VerticalAlignment.Center });
        return scaleRow;
    }

    internal static void show_niche(SettingsWindow owner)
    {
        var window = create(owner, "Niche Tweaks", 520, 520, out var root);
        check(root, "Hide GML prefixes", Settings.Instance.HideGmlPrefixes, value =>
        {
            Settings.Instance.HideGmlPrefixes = value;
            Settings.Save();
        });
        check(root, "Simplify anonymous function names", Settings.Instance.SimplifyAnonymousFunctionNames, value =>
        {
            Settings.Instance.SimplifyAnonymousFunctionNames = value;
            Settings.Save();
        });
        check(root, "Reuse Search in Code window", Settings.Instance.ReuseSearchInCodeWindow, value =>
        {
            Settings.Instance.ReuseSearchInCodeWindow = value;
            Settings.Save();
        });
        check(root, "Better-ish sprite preview", Settings.Instance.EnhancedSpritePreview, value =>
        {
            Settings.Instance.EnhancedSpritePreview = value;
            Settings.Save();
        }, "Make sprites in the sprite viewer larger.");
        check(root, "Better-ish asset search", Settings.Instance.SmartResourceSearch, value =>
        {
            Settings.Instance.SmartResourceSearch = value;
            Settings.Save();
            (Application.Current?.MainWindow as MainWindow)?.refresh_asset_search();
        }, "Automatically expands Asset Browser sections while searching. Things in the Other section stay closed.");
        check(root, "Show Disassembly tab", Settings.Instance.CodeShowDisassemblyTab, value =>
        {
            Settings.Instance.CodeShowDisassemblyTab = value;
            Settings.Save();
            (Application.Current.MainWindow as MainWindow)?.refresh_native_editor_settings();
        }, "Show or hide the Decompiled and Disassembly tab buttons. (Because who is using Disassembly ever.)");
        check(root, "Hide code metadata", Settings.Instance.CodeHideMetadata, value =>
        {
            Settings.Instance.CodeHideMetadata = value;
            Settings.Save();
        }, "Hide the locals count, arguments count, and offset fields in the Code Editor.");
        check(root, "Rename Asset Browser to Resource Tree", Settings.Instance.rename_asset_browser, value =>
        {
            Settings.Instance.rename_asset_browser = value;
            Settings.Save();
        }, "It's the Asset Browser!\nIt looks like the Asset Browser, but due to UTMT terminology - it's not.\nStill, we should use it like the Asset Browser!\nThough it isn't.");
        check(root, "Show globals in autocomplete", Settings.Instance.autocomplete_global_variables, value =>
        {
            Settings.Instance.autocomplete_global_variables = value;
            Settings.Save();
        });
        check(root, "Load rooms while launching", Settings.Instance.load_rooms, value =>
        {
            Settings.Instance.load_rooms = value;
            Settings.Save();
        }, "Load rooms while Mew Mew opens to reduce lag when opening them.");
        bound_check(root, "Omit condition parentheses", nameof(SettingsWindow.OmitConditionParentheses), "Remove unnecessary parentheses around conditions.");
        bound_check(root, "Keep multiline arrays", nameof(SettingsWindow.PreserveMultilineArrays), "Keep line breaks and indentation inside multiline [ ... ]");
        check(root, "Show room previews in Inspector", Settings.Instance.InspectorRoomPreview, value =>
        {
            Settings.Instance.InspectorRoomPreview = value;
            Settings.Save();
        });
        check(root, "Held Colors", Settings.Instance.show_held_colors, value =>
        {
            Settings.Instance.show_held_colors = value;
            Settings.Save();
            (Application.Current?.MainWindow as MainWindow)?.refresh_held_colors_setting();
        });
        var settingsLayout = new ComboBoxDark { Width = 180 };
        settingsLayout.Items.Add("Top bar");
        settingsLayout.Items.Add("Sidebar");
        settingsLayout.Items.Add("Old menu");
        string currentLayout = string.IsNullOrEmpty(Settings.Instance.settings_layout)
            ? (Settings.Instance.use_classic_settings ? "classic" : "top_bar")
            : Settings.Instance.settings_layout;
        settingsLayout.SelectedIndex = currentLayout switch
        {
            "sidebar" => 1,
            "classic" => 2,
            _ => 0
        };
        settingsLayout.SelectionChanged += (_, _) =>
        {
            string value = settingsLayout.SelectedIndex switch
            {
                1 => "sidebar",
                2 => "classic",
                _ => "top_bar"
            };
            Settings.Instance.settings_layout = value;
            Settings.Instance.use_classic_settings = value == "classic";
            Settings.Save();
        };
        root.Children.Add(make_labeled_row("Settings layout:", settingsLayout));
        check(root, "Keep UI text unscaled", Settings.Instance.KeepUiTextUnscaled, value =>
        {
            Settings.Instance.KeepUiTextUnscaled = value;
            Settings.Save();
            ui_scale.queue_refresh();
        });
        root.Children.Add(new Separator { Margin = new Thickness(0, 8, 0, 8) });
        bound_check(root, "Automatically associate GameMaker data files", nameof(SettingsWindow.AutomaticFileAssociation));
        bound_check(root, "Show \"Run game under GMS debugger\" file option", nameof(SettingsWindow.ShowDebuggerOption));
        bound_check(root, "Warn about saving before closing", nameof(SettingsWindow.WarnOnClose));
        bound_check(root, "Warn about temp running", nameof(SettingsWindow.TempRunMessageShow));
        bound_check(root, "Show null entries in Asset Browser", nameof(SettingsWindow.ShowNullEntriesInResourceTree));
        window.ShowDialog();
    }

    internal static FrameworkElement make_object_inspector_setting()
    {
        var root = new StackPanel();
        var object_inspector = check(root, "GameMaker-style object inspector", Settings.Instance.gm_obj_inspector, value =>
        {
            Settings.Instance.gm_obj_inspector = value;
            Settings.Save();
        }, "Show a compact object inspector with a larger sprite preview, and the ability to create events easier.");
        object_inspector.ToolTipOpening += (_, _) =>
        {
            object_inspector.ToolTip = Random.Shared.Next(10) == 0
                ? "Show a compact object inspector with a larger sprite preview, and the ability to create events in a non-dogshit way."
                : "Show a compact object inspector with a larger sprite preview, and the ability to create events easier.";
        };
        return root;
    }

    internal static FrameworkElement make_code_features(SettingsWindow window)
    {
        var settings = Settings.Instance;
        var code = new StackPanel { DataContext = window };
        check(code, "Code Tooltips", settings.tooltip_hover, value =>
        {
            settings.tooltip_hover = value;
            Settings.Save();
            FlagDescriptionMetadata.notify_changed();
        }, "Show information when hovering functions, sprites, sounds, objects, and other GML.");
        check(code, "Code Tooltip sprite previews", settings.tooltip_sprite_preview, value =>
        {
            settings.tooltip_sprite_preview = value;
            Settings.Save();
            FlagDescriptionMetadata.notify_changed();
        }, "Preview sprites and the sprites assigned to objects or instances.");
        check(code, "Animate Code Tooltip sprites", settings.tooltip_sprite_animate, value =>
        {
            settings.tooltip_sprite_animate = value;
            Settings.Save();
            FlagDescriptionMetadata.notify_changed();
        }, "Animate sprites in Code Tooltips.");
        check(code, "Parameter Tooltip", settings.ParameterTooltip, value =>
        {
            settings.ParameterTooltip = value;
            Settings.Save();
        }, "Show parameter help near the caret while editing a function call.");
        CheckBox object_variables = null;
        CheckBox completion_after_space = null;
        CheckBox completion_in_arguments = null;
        check(code, "Autocomplete", settings.Autocomplete, value =>
        {
            settings.Autocomplete = value;
            if (object_variables != null)
                object_variables.IsEnabled = value;
            if (completion_after_space != null)
                completion_after_space.IsEnabled = value;
            if (completion_in_arguments != null)
                completion_in_arguments.IsEnabled = value;
            Settings.Save();
            FlagDescriptionMetadata.notify_changed();
        }, "Show completion suggestions for resources and functions.");
        object_variables = check(code, "Show instance variables in autocomplete", settings.autocomplete_obj_vars, value =>
        {
            settings.autocomplete_obj_vars = value;
            Settings.Save();
            FlagDescriptionMetadata.notify_changed();
        }, "Show instance variables belonging to the current object or script, regardless of with or other.");
        object_variables.IsEnabled = settings.Autocomplete;
        completion_after_space = check(code, "Open autocomplete after typing a space", settings.CompletionAfterSpace, value =>
        {
            settings.CompletionAfterSpace = value;
            Settings.Save();
        }, "Automatically open autocomplete after typing a space in supported contexts.");
        completion_after_space.IsEnabled = settings.Autocomplete;
        completion_in_arguments = check(code, "Open autocomplete in function arguments", settings.CompletionInArguments, value =>
        {
            settings.CompletionInArguments = value;
            Settings.Save();
        }, "Automatically open autocomplete after typing an opening parenthesis or comma in supported argument contexts.");
        completion_in_arguments.IsEnabled = settings.Autocomplete;
        check(code, "Function descriptions", settings.FunctionDescriptions, value =>
        {
            settings.FunctionDescriptions = value;
            Settings.Save();
            FlagDescriptionMetadata.notify_changed();
        }, "Show function descriptions in Code Tooltips and autocomplete.");
        check(code, "Object descriptions", settings.ObjectDescriptions, value =>
        {
            settings.ObjectDescriptions = value;
            Settings.Save();
            FlagDescriptionMetadata.notify_changed();
        }, "Show object descriptions in Code Tooltips. Right-click an object or its name in code to set its description.");
        check(code, "Show Feather Diagnostics", settings.feather_problems_panel, value =>
        {
            settings.feather_problems_panel = value;
            Settings.Save();
            (Application.Current.MainWindow as MainWindow)?.refresh_native_editor_settings();
        }, "Show a Feather status button while editing code. Click it to expand diagnostics.");
        check(code, "Middle-click to show in Inspector", settings.code_wheel_inspector, value =>
        {
            settings.code_wheel_inspector = value;
            Settings.Save();
        }, "Middle-click or Alt+Click a resource in code to show it in the Inspector. Click again to open it in a new tab.");
        bound_check(code, "Keep History", nameof(SettingsWindow.LocalCodeHistory), "Keep older versions of code for comparison and restoration.");
        check(code, "Recompile all code on data file save", settings.recompile_on_data_save, value =>
        {
            settings.recompile_on_data_save = value;
            Settings.Save();
        }, "Recompile all GML code sources when saving a data.win.");
        check(code, "Recompile all code on project save", settings.RecompileAllCodeSourcesOnProjectSave, value =>
        {
            settings.RecompileAllCodeSourcesOnProjectSave = value;
            Settings.Save();
        }, "Recompile all GML code sources when saving a project.");
        var profile = new ComboBoxDark { Width = 260, HorizontalAlignment = HorizontalAlignment.Left };
        FeatherGameProfileDialogs.populate_feather_game_combo(profile, true, settings.FeatherGameProfile);
        profile.ToolTip = "Choose the game profile for function, Flag and Tempflag descriptions.";
        profile.SelectionChanged += (_, _) =>
        {
            if (profile.SelectedItem is string name)
            {
                settings.select_feather_profile(name);
                Settings.Save();
                FlagDescriptionMetadata.notify_changed();
            }
        };
        var manageGameProfiles = new ButtonDark { Content = "Edit list…", Margin = new Thickness(6, 0, 0, 0),
            VerticalAlignment = VerticalAlignment.Center,
            ToolTip = "Add or remove games from the Code Tooltip game list." };
        manageGameProfiles.Click += (_, _) => FeatherGameProfileDialogs.show_feather_profiles(window, profile, true);
        var profileRow = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(0, 2, 0, 3), MinHeight = 30,
            ToolTip = "Choose which game's descriptions appear in Code Tooltips." };
        profileRow.Children.Add(new TextBlock { Text = "Code Tooltip game profile:", Width = 220, VerticalAlignment = VerticalAlignment.Center });
        profileRow.Children.Add(profile);
        profileRow.Children.Add(manageGameProfiles);
        code.Children.Add(profileRow);
        var utdrStack = new StackPanel { Margin = new Thickness(8, 5, 0, 2) };
        check(utdrStack, "Dialogue expression picker", settings.dialogue_face_picker, value =>
        {
            settings.dialogue_face_picker = value;
            Settings.Save();
            FlagDescriptionMetadata.notify_changed();
        }, "In Undertale and Deltarune, when typing \\E in a dialogue string, show expressions for the current speaker.");
        check(utdrStack, "Highlight dialogue overflow", settings.FeatherDialogueOverflow, value =>
        {
            settings.FeatherDialogueOverflow = value;
            Settings.Save();
            FlagDescriptionMetadata.notify_changed();
        }, "Highlight dialogue characters that exceed the writer's line length limit.");
        check(utdrStack, "Show Dialogue Box indexes.", settings.code_dialogue_indexes, value =>
        {
            settings.code_dialogue_indexes = value;
            apply();
        }, "Number dialogue boxes and c_facenext calls to make c_wait_box easier to use.");
        check(utdrStack, "Item/equipment ID descriptions", settings.FeatherItemDescriptions, value =>
        {
            settings.FeatherItemDescriptions = value;
            Settings.Save();
            FlagDescriptionMetadata.notify_changed();
        }, "Show names for recognized item, weapon, armor and equipment IDs. For example, hovering over 13 in an item script will show it as a ShadowCrystal.");
        code.Children.Add(new Expander { Header = "UTDR", IsExpanded = false, Margin = new Thickness(0, 0, 0, 6), Content = utdrStack });
        check(code, "Pizza Tower state enum resolver (UTMT: CE)", settings.pt_enum_resolve, value =>
        {
            settings.pt_enum_resolve = value;
            Settings.Save();
            string error = pt_enums.ApplySetting(value);
            if (!string.IsNullOrEmpty(error))
                MessageBoxExtensions.ShowMewMewDialog(window,
                    (value ? "Could not enable the Pizza Tower enum resolver." : "Could not disable the Pizza Tower enum resolver.") + "\n\n" + error,
                    "Pizza Tower Enum Resolver", MessageBoxButton.OK, MessageBoxImage.Error);
        }, "Resolve unknown Pizza Tower enums to states. Applies when opening or reopening a game file.");
        return code;
    }

    internal static void show_code(SettingsWindow owner)
    {
        var settings = Settings.Instance;
        var window = create(owner, "Mew Mew - Code Editor", 720, 680, out var root);
        window.MinWidth = 620;
        window.MinHeight = 480;
        fit_settings_window(window);
        heading(root, "Code Editor");

        bool classic = SettingsWindow.is_classic_layout;
        TabControlDark tabs = null;
        TabItemDark editing_tab_item = null;
        StackPanel code_tab, editing_tab, feather_tab, style_tab;
        if (classic)
        {
            code_tab = editing_tab = feather_tab = style_tab = root;
        }
        else
        {
            var tab_template = window.TryFindResource("MewMewEditorTab") as ControlTemplate;
            tabs = new TabControlDark
            {
                Margin = new Thickness(0, 0, 0, 6),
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
                        HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled
                    }
                };
                if (tab_template != null)
                    item.Template = tab_template;
                tabs.Items.Add(item);
                return item;
            }

            add_tab("Code & Mewsrc", out code_tab);
            editing_tab_item = add_tab("Editing", out editing_tab);
            add_tab("Feather", out feather_tab);
            add_tab("Font & Colors", out style_tab);
        }

        var preservation = section(code_tab, "Mewsrc preservation");
        bound_check(preservation, "Keep comments", nameof(SettingsWindow.PreserveSourceComments), "Restore // and /* */ comments after the code is compiled.");
        bound_check(preservation, "Keep names", nameof(SettingsWindow.PreserveSymbolicResourceNames), "Keep resource names instead of asset IDs after compiling.");
        bound_check(preservation, "Keep line spacing", nameof(SettingsWindow.PreserveSourceLineSpacing), "Keep line breaks and intentional blank lines.");
        bound_check(preservation, "Keep indentation", nameof(SettingsWindow.PreserveSourceIndentation), "Keep the leading spaces/tabs after line breaks.");
        bound_check(preservation, "Keep horizontal spacing", nameof(SettingsWindow.PreserveSourceHorizontalSpacing), "Keep spaces and tabs between code unchanged.");
        var normalize = bound_check(preservation, "Convert GML word operators to symbols", nameof(SettingsWindow.NormalizeWordOperators));
        var and_then = bound_check(preservation, "Do not normalize `and then`", nameof(SettingsWindow.PreserveAndThenOperator), "Prevent and then from being converted into && ( || ).");
        and_then.SetBinding(UIElement.IsEnabledProperty, new Binding(nameof(ToggleButton.IsChecked)) { Source = normalize });
        bound_check(preservation, "Allow the compiler to convert while loops to for loops", nameof(SettingsWindow.InferForLoopsFromWhilePatterns), "When possible, convert while(...) loops into for(...) loops.");
        var compiler = section(code_tab, "Compiler & decompiler");
        button(compiler, "Advanced compiler/decompiler settings…", () =>
        {
            var dialog = new GMLSettingsWindow(settings) { Owner = window };
            dialog.ShowDialog();
            Settings.Save();
        });

        var editing = section(editing_tab, "Editing & indentation");
        check(editing, "Auto-close parentheses and quotes", settings.AutoClosePairs, value =>
        {
            settings.AutoClosePairs = value;
            Settings.Save();
        }, "Close parentheses and quotes automatically. Skip existing closers and remove empty pairs with Backspace.");
        bound_check(editing, "Enable code folding", nameof(SettingsWindow.CodeFolding), "Show folding controls for multi-line { } blocks, switch cases, and multi-line comments.");
        var autoIndentMode = new ComboBoxDark { Width = 240 };
        autoIndentMode.Items.Add("Off");
        autoIndentMode.Items.Add("Keep indentation");
        autoIndentMode.Items.Add("Move closing brace only");
        autoIndentMode.Items.Add("Braces");
        autoIndentMode.Items.Add("Full");
        autoIndentMode.SelectedIndex = settings.CodeAutoIndentMode switch
        {
            CodeIndentMode.Off => 0,
            CodeIndentMode.Keep => 1,
            CodeIndentMode.ClosingBrace => 2,
            CodeIndentMode.Braces => 3,
            _ => 4
        };
        autoIndentMode.SelectionChanged += (_, _) =>
        {
            settings.CodeAutoIndentMode = autoIndentMode.SelectedIndex switch
            {
                0 => CodeIndentMode.Off,
                1 => CodeIndentMode.Keep,
                2 => CodeIndentMode.ClosingBrace,
                3 => CodeIndentMode.Braces,
                _ => CodeIndentMode.Full
            };
            Settings.Save();
        };
        editing.Children.Add(make_labeled_row("Auto indent mode:", autoIndentMode, "Choose how much indentation is handled automatically."));

        var tabSize = new ComboBoxDark { Width = 240 };
        foreach (int tab_size in new[] { 1, 2, 3, 4, 5, 6, 7, 8, 12, 16 })
            tabSize.Items.Add(tab_size.ToString(System.Globalization.CultureInfo.InvariantCulture));
        tabSize.SelectedItem = settings.CodeTabSize.ToString(System.Globalization.CultureInfo.InvariantCulture);
        if (tabSize.SelectedIndex < 0)
            tabSize.SelectedItem = "4";
        tabSize.SelectionChanged += (_, _) =>
        {
            if (int.TryParse(tabSize.SelectedItem?.ToString(), out int size))
            {
                settings.CodeTabSize = Math.Max(1, Math.Min(16, size));
                Settings.Save();
                (Application.Current.MainWindow as MainWindow)?.refresh_native_editor_settings();
            }
        };
        editing.Children.Add(make_labeled_row("Tab size:", tabSize, null));

        var tabType = new ComboBoxDark { Width = 240 };
        tabType.Items.Add("Space");
        tabType.Items.Add("Tab");
        tabType.SelectedIndex = settings.CodeTabType == "Tab" ? 1 : 0;
        tabType.SelectionChanged += (_, _) =>
        {
            settings.CodeTabType = tabType.SelectedIndex == 1 ? "Tab" : "Space";
            Settings.Save();
            (Application.Current.MainWindow as MainWindow)?.refresh_native_editor_settings();
        };
        editing.Children.Add(make_labeled_row("Tab type:", tabType, null));

        check(editing, "Auto-extend multiline comments on new line", settings.CodeAutoExtendComments, value =>
        {
            settings.CodeAutoExtendComments = value;
            Settings.Save();
        }, "Continue `///` comments and insert `*` inside multiline comments when pressing Enter.");
        check(editing, "Strict selection commenting", settings.code_strict_comment, value =>
        {
            settings.code_strict_comment = value;
            Settings.Save();
        }, "Comment the exact text selection instead of commenting entire lines.");
        check(editing, "Allow overwrite mode", settings.CodeAllowOverwriteMode, value =>
        {
            settings.CodeAllowOverwriteMode = value;
            Settings.Save();
            (Application.Current.MainWindow as MainWindow)?.refresh_native_editor_settings();
        }, "Allow the Insert key to toggle between inserting and replacing text.");
        check(editing, "Allow selected text drag and drop", settings.code_drag_drop, value =>
        {
            settings.code_drag_drop = value;
            Settings.Save();
            (Application.Current.MainWindow as MainWindow)?.refresh_native_editor_settings();
        }, "Drag selected code within the editor.");
        check(editing, "Trim leading whitespace on Backspace", settings.code_trim_backspace, value =>
        {
            settings.code_trim_backspace = value;
            Settings.Save();
        }, "Backspace removes one indentation level instead of one space.");
        check(editing, "Allow overscroll", settings.CodeOverscroll, value =>
        {
            settings.CodeOverscroll = value;
            Settings.Save();
            (Application.Current.MainWindow as MainWindow)?.refresh_native_editor_settings();
        }, "Allow scrolling past the end of the code.");
        var undoLimit = new TextBoxDark
        {
            Width = 92,
            Text = settings.UndoRedoStackLimit.ToString(System.Globalization.CultureInfo.InvariantCulture)
        };
        void commit_undo_limit()
        {
            if (int.TryParse(undoLimit.Text.Trim(), System.Globalization.NumberStyles.Integer,
                System.Globalization.CultureInfo.InvariantCulture, out int limit))
            {
                if (settings.UndoRedoStackLimit != limit)
                {
                    settings.UndoRedoStackLimit = limit;
                    Settings.Save();
                    (Application.Current.MainWindow as MainWindow)?.refresh_native_editor_settings();
                }
                undoLimit.Text = limit.ToString(System.Globalization.CultureInfo.InvariantCulture);
            }
            else
            {
                undoLimit.Text = settings.UndoRedoStackLimit.ToString(System.Globalization.CultureInfo.InvariantCulture);
            }
        }
        undoLimit.LostFocus += (_, _) => commit_undo_limit();
        undoLimit.KeyDown += (_, e) =>
        {
            if (e.Key == Key.Enter)
            {
                commit_undo_limit();
                e.Handled = true;
            }
        };
        editing.Children.Add(make_labeled_row("Undo/redo limit:", undoLimit, "Maximum number of undoable changes in the Code Editor. Negative values permit unlimited history."));

        var guides = section(editing_tab, "Guides & highlights");
        check(guides, "Show line numbers", settings.CodeShowLineNumbers, value => { settings.CodeShowLineNumbers = value; apply(); });
        check(guides, "Highlight current cursor line", settings.code_highlight_line, value => { settings.code_highlight_line = value; apply(); }, "Highlight the line containing the caret.");
        check(guides, "Show indent guides", settings.CodeIndentGuides, value =>
        {
            settings.CodeIndentGuides = value;
            Settings.Save();
            (Application.Current.MainWindow as MainWindow)?.refresh_native_editor_settings();
        }, "Show vertical guides attached to each bracket.");
        check(guides, "Show whitespace", settings.CodeWhitespace, value =>
        {
            settings.CodeWhitespace = value;
            Settings.Save();
            (Application.Current.MainWindow as MainWindow)?.refresh_native_editor_settings();
        }, "Show spaces and tabs in the code editor.");
        check(guides, "Highlight selection matches", settings.code_highlight_matches, value =>
        {
            settings.code_highlight_matches = value;
            Settings.Save();
            (Application.Current.MainWindow as MainWindow)?.refresh_native_editor_settings();
        }, "Highlight other occurrences of text selection.");
        check(guides, "Highlight symbol pairs", settings.code_highlight_pairs, value =>
        {
            settings.code_highlight_pairs = value;
            Settings.Save();
            (Application.Current.MainWindow as MainWindow)?.refresh_native_editor_settings();
        }, "Highlight matching (), [] or {} around the cursor.");

        var feather_display = section(feather_tab, "Display & timing");
        check(feather_display, "Run Feather diagnostics while editing", settings.FeatherLiveDiagnostics, value =>
        {
            settings.FeatherLiveDiagnostics = value;
            Settings.Save();
            (Application.Current.MainWindow as MainWindow)?.refresh_native_editor_settings();
        }, "Automatically run Feather diagnostics as you edit code.");
        check(feather_display, "Delay Feather syntax errors while editing", settings.feather_delay_edit, value =>
        {
            settings.feather_delay_edit = value;
            Settings.Save();
            (Application.Current.MainWindow as MainWindow)?.refresh_native_editor_settings();
        }, "Do not underline Feather syntax errors on the line where the cursor is currently typing. This is to prevent Feather from being really fucking annoying.");
        check(feather_display, "Underline Feather diagnostics in code", settings.feather_diag_underline, value =>
        {
            settings.feather_diag_underline = value;
            Settings.Save();
            (Application.Current.MainWindow as MainWindow)?.refresh_native_editor_settings();
        }, "Underline errors, warnings and suggestions. Hover over them for details.");
        check(feather_display, "Show Feather diagnostics on scrollbar", settings.feather_diag_scrollbar, value =>
        {
            settings.feather_diag_scrollbar = value;
            Settings.Save();
            (Application.Current.MainWindow as MainWindow)?.refresh_native_editor_settings();
        }, "Mark errors, warnings and suggestions beside the scrollbar.");

        var feather_checks = section(feather_tab, "Checks & style");
        check(feather_checks, "Feather: syntax diagnostics", settings.feather_diag_syntax, value =>
        {
            settings.feather_diag_syntax = value;
            Settings.Save();
            (Application.Current.MainWindow as MainWindow)?.refresh_native_editor_settings();
        }, "Warn about fucked up (), [] and {} if you're not typing there.");
        check(feather_checks, "Feather: unused locals", settings.feather_diag_unused_locals, value =>
        {
            settings.feather_diag_unused_locals = value;
            Settings.Save();
            (Application.Current.MainWindow as MainWindow)?.refresh_native_editor_settings();
        }, "Suggest removing unused local variables.");
        check(feather_checks, "Feather: overwritten locals", settings.feather_diag_overwritten, value =>
        {
            settings.feather_diag_overwritten = value;
            Settings.Save();
            (Application.Current.MainWindow as MainWindow)?.refresh_native_editor_settings();
        }, "Warn when a local value is overwritten before it is read.");
        check(feather_checks, "Feather: unknown variables", settings.feather_diag_unknown_vars, value =>
        {
            settings.feather_diag_unknown_vars = value;
            Settings.Save();
            (Application.Current.MainWindow as MainWindow)?.refresh_native_editor_settings();
        }, "Warn when a variable accessed on an object or struct is not known.");
        check(feather_checks, "Feather: shadowing", settings.feather_diag_shadowing, value =>
        {
            settings.feather_diag_shadowing = value;
            Settings.Save();
            (Application.Current.MainWindow as MainWindow)?.refresh_native_editor_settings();
        }, "Warn when a local variable shares a name with an instance variable or parameter.");
        check(feather_checks, "Feather: type conflicts", settings.feather_diag_types, value =>
        {
            settings.feather_diag_types = value;
            Settings.Save();
            (Application.Current.MainWindow as MainWindow)?.refresh_native_editor_settings();
        }, "Warn when a value's inferred type conflicts with how it is used or assigned.");
        check(feather_checks, "Feather: invalid instances", settings.feather_diag_instances, value =>
        {
            settings.feather_diag_instances = value;
            Settings.Save();
            (Application.Current.MainWindow as MainWindow)?.refresh_native_editor_settings();
        }, "Warn when an instance reference or asset target is missing or invalid.");
        check(feather_checks, "Funny Feather", settings.FunnyFeather, value =>
        {
            settings.FunnyFeather = value;
            Settings.Save();
            (Application.Current.MainWindow as MainWindow)?.refresh_native_editor_settings();
        }, "When Feather detects a mistake, comments will begin appearing around it until you fix it.");

        var typography = section(style_tab, "Editor font");
        var fonts = new ComboBoxDark { ItemsSource = owner.EditorFonts, IsEditable = true, Width = 240 };
        fonts.SetBinding(ComboBox.TextProperty, new Binding(nameof(SettingsWindow.EditorFont)) { Mode = BindingMode.TwoWay, UpdateSourceTrigger = UpdateSourceTrigger.LostFocus });
        row(typography, "Font:", fonts);
        var size = new TextBoxDark { Width = 80 };
        size.SetBinding(TextBox.TextProperty, new Binding(nameof(SettingsWindow.EditorFontSize)) { Mode = BindingMode.TwoWay, UpdateSourceTrigger = UpdateSourceTrigger.LostFocus });
        row(typography, "Font size:", size);
        bound_check(typography, "Combine code symbols", nameof(SettingsWindow.CodeEditorLigatures));
        var brackets = section(style_tab, "Rainbow brackets");
        bound_check(brackets, "Enable bracket coloring", nameof(SettingsWindow.RainbowBrackets), "Colors brackets and braces by nesting depth.");
        bound_check(brackets, "Rainbow Ternaries", nameof(SettingsWindow.RainbowTernaries), "Colors ternaries by nesting depth");
        var mode = new ComboBoxDark { ItemsSource = owner.BracketChoices, DisplayMemberPath = "Name", SelectedValuePath = "Key", Width = 240 };
        mode.SetBinding(Selector.SelectedValueProperty, new Binding(nameof(SettingsWindow.SelectedBracketMode)) { Mode = BindingMode.TwoWay });
        row(brackets, "Mode:", mode);
        brackets.Children.Add(new TextBlock { Text = "Bracket colors (#RRGGBB)", Margin = new Thickness(0, 8, 0, 3) });
        var syntax = section(style_tab, "Syntax colors");
        syntax.Children.Add(new TextBlock { Text = "Change the colors of text to your SOUL's content.", TextWrapping = TextWrapping.Wrap });
        var colors = new List<(TextBox Box, Action<string> Set, string Default)>();
        void color_row(Panel panel, string label, Func<string> get, Action<string> set, string fallback)
        {
            var field = add_color_row(panel, label, get(), value =>
            {
                if (value == get())
                    return;
                set(value);
                apply();
            });
            colors.Add((field, set, fallback));
        }
        bool light_editor = !NativeTheme.is_dark(settings, true);
        bool dracula_editor = settings.Theme == "Dracula";
        color_row(brackets, "Depth 1", () => dracula_editor ? settings.DraculaRainbowBracketColor1 : light_editor ? settings.LightRainbowBracketColor1 : settings.RainbowBracketColor1, value => { if (dracula_editor) settings.DraculaRainbowBracketColor1 = value; else if (light_editor) settings.LightRainbowBracketColor1 = value; else settings.RainbowBracketColor1 = value; }, dracula_editor ? "#FF79C6" : light_editor ? "#0070C0" : "#FFD75F");
        color_row(brackets, "Depth 2", () => dracula_editor ? settings.DraculaRainbowBracketColor2 : light_editor ? settings.LightRainbowBracketColor2 : settings.RainbowBracketColor2, value => { if (dracula_editor) settings.DraculaRainbowBracketColor2 = value; else if (light_editor) settings.LightRainbowBracketColor2 = value; else settings.RainbowBracketColor2 = value; }, dracula_editor ? "#8BE9FD" : light_editor ? "#C02020" : "#FF6FD8");
        color_row(brackets, "Depth 3", () => dracula_editor ? settings.DraculaRainbowBracketColor3 : light_editor ? settings.LightRainbowBracketColor3 : settings.RainbowBracketColor3, value => { if (dracula_editor) settings.DraculaRainbowBracketColor3 = value; else if (light_editor) settings.LightRainbowBracketColor3 = value; else settings.RainbowBracketColor3 = value; }, dracula_editor ? "#50FA7B" : light_editor ? "#2A8A10" : "#5FD7FF");
        color_row(brackets, "Depth 4", () => dracula_editor ? settings.DraculaRainbowBracketColor4 : light_editor ? settings.LightRainbowBracketColor4 : settings.RainbowBracketColor4, value => { if (dracula_editor) settings.DraculaRainbowBracketColor4 = value; else if (light_editor) settings.LightRainbowBracketColor4 = value; else settings.RainbowBracketColor4 = value; }, dracula_editor ? "#BD93F9" : light_editor ? "#8A20C0" : "#AF87FF");
        color_row(brackets, "{ } only", () => dracula_editor ? settings.DraculaRainbowCurlyOnlyColor : light_editor ? settings.LightRainbowCurlyOnlyColor : settings.RainbowCurlyOnlyColor, value => { if (dracula_editor) settings.DraculaRainbowCurlyOnlyColor = value; else if (light_editor) settings.LightRainbowCurlyOnlyColor = value; else settings.RainbowCurlyOnlyColor = value; }, dracula_editor ? "#FF79C6" : light_editor ? "#0004F7" : "#FFD75F");
        color_row(syntax, "Keywords", () => dracula_editor ? settings.DraculaCodeKeywordColor : light_editor ? settings.LightCodeKeywordColor : settings.CodeKeywordColor, value => { if (dracula_editor) settings.DraculaCodeKeywordColor = value; else if (light_editor) settings.LightCodeKeywordColor = value; else settings.CodeKeywordColor = value; }, dracula_editor ? "#FF79C6" : light_editor ? "#0004F7" : "#F9B46F");
        color_row(syntax, "Constants", () => dracula_editor ? settings.DraculaCodeConstantColor : light_editor ? settings.LightCodeConstantColor : settings.CodeConstantColor, value => { if (dracula_editor) settings.DraculaCodeConstantColor = value; else if (light_editor) settings.LightCodeConstantColor = value; else settings.CodeConstantColor = value; }, dracula_editor ? "#BD93F9" : light_editor ? "#7F4C4C" : "#FF8080");
        color_row(syntax, "Comments", () => dracula_editor ? settings.DraculaCodeCommentColor : light_editor ? settings.LightCodeCommentColor : settings.CodeCommentColor, value => { if (dracula_editor) settings.DraculaCodeCommentColor = value; else if (light_editor) settings.LightCodeCommentColor = value; else settings.CodeCommentColor = value; }, dracula_editor ? "#6272A4" : light_editor ? "#027F00" : "#5B995B");
        color_row(syntax, "Strings", () => dracula_editor ? settings.DraculaCodeStringColor : light_editor ? settings.LightCodeStringColor : settings.CodeStringColor, value => { if (dracula_editor) settings.DraculaCodeStringColor = value; else if (light_editor) settings.LightCodeStringColor = value; else settings.CodeStringColor = value; }, dracula_editor ? "#F1FA8C" : light_editor ? "#000099" : "#FFFF00");
        color_row(syntax, "Template fields", () => dracula_editor ? settings.DraculaCodeTemplateStringFieldColor : light_editor ? settings.LightCodeTemplateStringFieldColor : settings.CodeTemplateStringFieldColor, value => { if (dracula_editor) settings.DraculaCodeTemplateStringFieldColor = value; else if (light_editor) settings.LightCodeTemplateStringFieldColor = value; else settings.CodeTemplateStringFieldColor = value; }, dracula_editor ? "#FF79C6" : light_editor ? "#333333" : "#C0C0C0");
        color_row(syntax, "Identifiers", () => dracula_editor ? settings.DraculaCodeIdentifierColor : light_editor ? settings.LightCodeIdentifierColor : settings.CodeIdentifierColor, value => { if (dracula_editor) settings.DraculaCodeIdentifierColor = value; else if (light_editor) settings.LightCodeIdentifierColor = value; else settings.CodeIdentifierColor = value; }, dracula_editor ? "#FFB86C" : light_editor ? "#58587F" : "#B2B1FF");
        color_row(syntax, "Functions", () => dracula_editor ? settings.DraculaCodeFunctionColor : light_editor ? settings.LightCodeFunctionColor : settings.CodeFunctionColor, value => { if (dracula_editor) settings.DraculaCodeFunctionColor = value; else if (light_editor) settings.LightCodeFunctionColor = value; else settings.CodeFunctionColor = value; }, dracula_editor ? "#50FA7B" : light_editor ? "#BF0000" : "#B2B1FF");
        color_row(syntax, "Internal functions", () => dracula_editor ? settings.DraculaCodeInternalFunctionColor : light_editor ? settings.LightCodeInternalFunctionColor : settings.CodeInternalFunctionColor, value => { if (dracula_editor) settings.DraculaCodeInternalFunctionColor = value; else if (light_editor) settings.LightCodeInternalFunctionColor = value; else settings.CodeInternalFunctionColor = value; }, dracula_editor ? "#50FA7B" : light_editor ? "#990000" : "#B2B1FF");
        color_row(syntax, "Arguments", () => dracula_editor ? settings.DraculaCodeArgumentColor : light_editor ? settings.LightCodeArgumentColor : settings.CodeArgumentColor, value => { if (dracula_editor) settings.DraculaCodeArgumentColor = value; else if (light_editor) settings.LightCodeArgumentColor = value; else settings.CodeArgumentColor = value; }, dracula_editor ? "#F8F8F2" : light_editor ? "#4C4CFF" : "#FFF899");
        color_row(syntax, "Numbers", () => dracula_editor ? settings.DraculaCodeNumberColor : light_editor ? settings.LightCodeNumberColor : settings.CodeNumberColor, value => { if (dracula_editor) settings.DraculaCodeNumberColor = value; else if (light_editor) settings.LightCodeNumberColor = value; else settings.CodeNumberColor = value; }, dracula_editor ? "#BD93F9" : light_editor ? "#FF3030" : "#FF6464");
        var aliases = new ComboBoxDark
        {
            ItemsSource = dracula_editor ? new[] { "Built-in variable (cyan)", "Local variable (white)" } : light_editor ? new[] { "Built-in variable (red)", "Local variable (blue)" } : new[] { "Built-in variable (green)", "Local variable (yellow)" }, // should prrrrrobably do something about this if i keep adding themes
            SelectedIndex = settings.code_arg_alias_style == "BuiltInVariable" ? 0 : 1,
            Width = 240
        };
        aliases.SelectionChanged += (_, _) =>
        {
            if (aliases.SelectedIndex < 0)
                return;
            settings.code_arg_alias_style = aliases.SelectedIndex == 0 ? "BuiltInVariable" : "LocalVariable";
            apply();
        };
        row(syntax, "arg0 / arg1 color:", aliases);
        var restore = button(syntax, "Restore default colors", () =>
        {
            foreach (var color in colors)
            {
                color.Set(color.Default);
                color.Box.Text = color.Default;
            }
            apply();
        });
        restore.ToolTip = "Restore all of the text to the original colors.";

        if (tabs != null)
        {
            tabs.SelectedItem = editing_tab_item;
            var shell = new DockPanel { Margin = new Thickness(16), DataContext = owner, LastChildFill = true };
            if (root.Children.Count > 0)
            {
                var header = root.Children[0];
                root.Children.RemoveAt(0);
                DockPanel.SetDock(header, Dock.Top);
                shell.Children.Add(header);
            }
            shell.Children.Add(tabs);
            window.Content = shell;
        }
        window.ShowDialog();
    }

    internal static void show_appearance(SettingsWindow owner)
    {
        var settings = Settings.Instance;
        var window = new MewWindow
        {
            Title = "Mew Mew - GameMaker Appearance",
            Owner = owner,
            Width = 540,
            Height = 650,
            MinWidth = 470,
            MinHeight = 500,
            WindowStartupLocation = WindowStartupLocation.CenterOwner,
            ShowInTaskbar = false
        };
        fit_settings_window(window);

        var root = new StackPanel { Margin = new Thickness(16) };
        var scroll = new ScrollViewer
        {
            VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
            HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled,
            Content = root
        };
        root.Children.Add(new TextBlock
        {
            Text = "GameMaker Appearance",
            FontSize = 18,
            FontWeight = FontWeights.Bold,
            Margin = new Thickness(0, 0, 0, 6)
        });
        root.Children.Add(new TextBlock
        {
            Text = "A mock IDE. Still isn't the real thing, but helps you pretend a little more.",
            TextWrapping = TextWrapping.Wrap,
            Opacity = 0.78,
            Margin = new Thickness(0, 0, 0, 10)
        });

        var enabled = make_check("Use GameMaker IDE appearance", "Apply GameMaker-style appearance to MewMewModTool.", settings.gm_appearance);
        enabled.FontWeight = FontWeights.Bold;
        root.Children.Add(enabled);

        var skinRow = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(0, 7, 0, 8) };
        skinRow.Children.Add(new TextBlock { Text = "Skin:", Width = 150, VerticalAlignment = VerticalAlignment.Center });
        var skin = new ComboBoxDark { Width = 220 };
        skin.Items.Add("GameMaker Dark (default)");
        skin.Items.Add("GameMaker Light");
        skin.Items.Add("Dracula");
        skin.SelectedIndex = settings.gm_skin switch { "Light" => 1, "Dracula" => 2, _ => 0 };
        skinRow.Children.Add(skin);
        root.Children.Add(skinRow);

        var full = new ButtonDark { Content = "Apply full GameMaker preset" };
        full.HorizontalAlignment = HorizontalAlignment.Left;
        full.Margin = new Thickness(0, 0, 0, 9);
        full.ToolTip = "Apply the selected skin and all GameMaker appearance options.";
        root.Children.Add(full);

        var group = new GroupBox { Header = "IDE styling", Margin = new Thickness(0, 0, 0, 8), Padding = new Thickness(8) };
        var stack = new StackPanel();
        group.Content = stack;
        var font = make_check("Use GameMaker IDE font (Open Sans)", "Use Open Sans across windows if it's installed.", settings.gm_ide_font);
        var compact = make_check("Compact UI", "Reduce the spacing and size of UI elements.", settings.gm_compact_controls);
        var asset = make_check("Style asset tree and result lists", "Use GameMaker colors for the Asset Browser and result lists.", settings.gm_style_tree);
        var panels = make_check("Style tabs, panels and splitters", "Apply GameMaker-style colors to tabs, panels and splitters.", settings.gm_style_panels);
        var menus = make_check("Style menus, toolbars and status bars", "Apply GameMaker-style colors to menus, toolbars and status bars.", settings.gm_style_menus);
        var chrome = make_check("Accent window chrome", "Apply theme colors to window borders and title bars.", settings.gm_window_chrome);
        stack.Children.Add(font);
        stack.Children.Add(compact);
        stack.Children.Add(asset);
        stack.Children.Add(panels);
        stack.Children.Add(menus);
        stack.Children.Add(chrome);
        var popupAnimations = make_check("Disable popup animations", null,
            settings.gm_no_popup_anim);
        stack.Children.Add(popupAnimations);
        var roomLayout = new ComboBoxDark { Width = 220 };
        roomLayout.Items.Add("Elements");
        roomLayout.Items.Add("Instances");
        roomLayout.SelectedIndex = settings.gm_embedded_elements ? 1 : 0;
        roomLayout.SelectionChanged += (_, _) =>
        {
            settings.gm_embedded_elements = roomLayout.SelectedIndex == 1;
            Settings.Save();
            (Application.Current.MainWindow as MainWindow)?.queue_room_elements();
        };
        var roomLayoutRow = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(0, 3, 0, 3) };
        roomLayoutRow.Children.Add(new TextBlock { Text = "Room Editor", Width = 150, VerticalAlignment = VerticalAlignment.Center });
        roomLayoutRow.Children.Add(roomLayout);
        stack.Children.Add(roomLayoutRow);
        root.Children.Add(group);

        root.Children.Add(new TextBlock
        {
            Text = "GameMaker Dark/Light are also UI Theme presets. That lets you keep the GameMaker colour palette while turning the extra layout styling off, or combine the GameMaker-style layout with another Mew Mew palette.",
            TextWrapping = TextWrapping.Wrap,
            Opacity = 0.75,
            Margin = new Thickness(0, 0, 0, 10)
        });

        var refresh_timer = new System.Windows.Threading.DispatcherTimer { Interval = TimeSpan.FromMilliseconds(220) };
        void RefreshAppearance()
        {
            refresh_timer.Stop();
            MainWindow.SetDarkMode(NativeTheme.is_dark(settings));
        }
        refresh_timer.Tick += (_, _) => RefreshAppearance();
        window.Closed += (_, _) => RefreshAppearance();
        void SaveAndRefresh()
        {
            Settings.Save();
            refresh_timer.Stop();
            refresh_timer.Start();
        }
        void SetGameMakerAppearanceEnabled(bool enabled)
        {
            if (enabled == settings.gm_appearance)
            {
                SaveAndRefresh();
                return;
            }
            if (enabled)
            {
                if (settings.Theme is not ("GameMakerDark" or "GameMakerLight" or "Dracula"))
                    settings.gm_prev_theme = settings.Theme;
                settings.Theme = settings.gm_skin switch { "Light" => "GameMakerLight", "Dracula" => "Dracula", _ => "GameMakerDark" };
                settings.gm_appearance = true;
            }
            else
            {
                settings.gm_appearance = false;
                if (settings.Theme is "GameMakerDark" or "GameMakerLight" or "Dracula")
                    settings.Theme = NativeTheme.valid_theme(settings.gm_prev_theme) &&
                        settings.gm_prev_theme is not ("GameMakerDark" or "GameMakerLight" or "Dracula")
                        ? settings.gm_prev_theme : "MewMewPink";
            }
            SaveAndRefresh();
        }
        enabled.Checked += (_, _) => SetGameMakerAppearanceEnabled(true);
        enabled.Unchecked += (_, _) => SetGameMakerAppearanceEnabled(false);
        skin.SelectionChanged += (_, _) =>
        {
            settings.gm_skin = skin.SelectedIndex switch { 1 => "Light", 2 => "Dracula", _ => "Dark" };
            if (settings.gm_appearance)
                settings.Theme = settings.gm_skin switch { "Light" => "GameMakerLight", "Dracula" => "Dracula", _ => "GameMakerDark" };
            SaveAndRefresh();
        };
        font.Checked += (_, _) =>
        {
            settings.gm_ide_font = true;
            SaveAndRefresh();
        };
        font.Unchecked += (_, _) =>
        {
            settings.gm_ide_font = false;
            SaveAndRefresh();
        };
        compact.Checked += (_, _) =>
        {
            settings.gm_compact_controls = true;
            SaveAndRefresh();
        };
        compact.Unchecked += (_, _) =>
        {
            settings.gm_compact_controls = false;
            SaveAndRefresh();
        };
        asset.Checked += (_, _) =>
        {
            settings.gm_style_tree = true;
            SaveAndRefresh();
        };
        asset.Unchecked += (_, _) =>
        {
            settings.gm_style_tree = false;
            SaveAndRefresh();
        };
        panels.Checked += (_, _) =>
        {
            settings.gm_style_panels = true;
            SaveAndRefresh();
        };
        panels.Unchecked += (_, _) =>
        {
            settings.gm_style_panels = false;
            SaveAndRefresh();
        };
        menus.Checked += (_, _) =>
        {
            settings.gm_style_menus = true;
            SaveAndRefresh();
        };
        menus.Unchecked += (_, _) =>
        {
            settings.gm_style_menus = false;
            SaveAndRefresh();
        };
        chrome.Checked += (_, _) =>
        {
            settings.gm_window_chrome = true;
            SaveAndRefresh();
        };
        chrome.Unchecked += (_, _) =>
        {
            settings.gm_window_chrome = false;
            SaveAndRefresh();
        };
        void ChangePopupAnimations()
        {
            settings.gm_no_popup_anim = popupAnimations.IsChecked == true;
            Settings.Save();
            NativeWindowAppearance.refresh();
        }
        popupAnimations.Checked += (_, _) => ChangePopupAnimations();
        popupAnimations.Unchecked += (_, _) => ChangePopupAnimations();
        full.Click += (_, _) =>
        {
            popupAnimations.IsChecked = true;
            settings.gm_ide_font = true;
            settings.gm_compact_controls = true;
            settings.gm_accent_tabs = false;
            settings.gm_style_tree = true;
            settings.gm_style_panels = true;
            settings.gm_style_menus = true;
            settings.gm_thin_scrollbars = true;
            settings.gm_window_chrome = true;
            font.IsChecked = compact.IsChecked = asset.IsChecked = panels.IsChecked = menus.IsChecked = chrome.IsChecked = true;
            if (enabled.IsChecked != true)
                enabled.IsChecked = true;
            else
                SetGameMakerAppearanceEnabled(true);
        };

        var close = new ButtonDark { Content = "Close" };
        close.Width = 90;
        close.HorizontalAlignment = HorizontalAlignment.Right;
        close.Click += (_, _) => window.Close();
        root.Children.Add(close);

        window.Content = scroll;
        smooth_scroll.init(window, () => Settings.Instance.smooth_scroll_resources, nameof(Settings.smooth_scroll_resources));
        window.ShowDialog();
    }

    internal static CheckBox make_check(string text, string tooltip, bool value)
    {
        var box = new CheckBox
        {
            Content = text,
            ToolTip = tooltip,
            IsChecked = value,
            Margin = new Thickness(0, 1, 0, 1),
            MinHeight = 30,
            Padding = new Thickness(0, 2, 0, 2),
            VerticalContentAlignment = VerticalAlignment.Center,
            HorizontalContentAlignment = HorizontalAlignment.Stretch
        };
        if (text != "Rename Asset Browser to Resource Tree" && text?.Contains("Asset Browser", StringComparison.Ordinal) == true)
            asset_browser_text.bind(box, ContentControl.ContentProperty, text);
        if (tooltip?.Contains("Asset Browser", StringComparison.Ordinal) == true)
            asset_browser_text.bind(box, FrameworkElement.ToolTipProperty, tooltip);
        return box;
    }

    internal static Border make_section(string title, out StackPanel content)
    {
        var sectionRoot = new StackPanel();
        sectionRoot.Children.Add(new TextBlock
        {
            Text = title,
            FontSize = 14,
            FontWeight = FontWeights.SemiBold,
            Margin = new Thickness(0, 0, 0, 6)
        });
        content = new StackPanel();
        sectionRoot.Children.Add(content);

        var section = new Border
        {
            Child = sectionRoot,
            Padding = new Thickness(10, 9, 10, 10),
            Margin = new Thickness(0, 0, 0, 10),
            BorderThickness = new Thickness(1),
            CornerRadius = new CornerRadius(2)
        };
        section.SetResourceReference(Border.BackgroundProperty, SystemColors.WindowBrushKey);
        section.SetResourceReference(Border.BorderBrushProperty, SystemColors.ActiveBorderBrushKey);
        return section;
    }

    internal static StackPanel make_labeled_row(string label, FrameworkElement control, string tooltip = null, double labelWidth = 220)
    {
        var row = new StackPanel
        {
            Orientation = Orientation.Horizontal,
            Margin = new Thickness(0, 2, 0, 3),
            MinHeight = 30,
            ToolTip = tooltip
        };
        row.Children.Add(new TextBlock
        {
            Text = label,
            Width = labelWidth,
            VerticalAlignment = VerticalAlignment.Center
        });
        control.VerticalAlignment = VerticalAlignment.Center;
        row.Children.Add(control);
        return row;
    }
    internal static void fit_settings_window(Window window)
    {
        if (window == null)
            return;

        void ApplyBounds()
        {
            Rect work = SystemParameters.WorkArea;
            double maxHeight = Math.Max(320, work.Height - 32);
            window.MaxHeight = maxHeight;
            if (window.MinHeight > maxHeight)
                window.MinHeight = Math.Max(240, maxHeight);
            if (double.IsNaN(window.Height) || window.Height > maxHeight)
                window.Height = maxHeight;

            double actualHeight = window.ActualHeight > 0 ? window.ActualHeight : window.Height;
            if (!double.IsNaN(window.Top))
            {
                double top = window.Top;
                if (top < work.Top + 8)
                    top = work.Top + 8;
                if (top + actualHeight > work.Bottom - 8)
                    top = Math.Max(work.Top + 8, work.Bottom - 8 - actualHeight);
                window.Top = top;
            }
        }

        ApplyBounds();
        window.Loaded += (_, _) => ApplyBounds();
    }

    internal static TextBox add_color_row(Panel host, string label, string value, Action<string> apply,
        bool allowAlpha = false)
    {
        var row = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(0, 2, 0, 2) };
        row.Children.Add(new TextBlock { Text = label + ":", Width = 150, VerticalAlignment = VerticalAlignment.Center });
        var box = new TextBoxDark { Text = value, Width = 92 };
        box.Margin = new Thickness(0, 0, 8, 0);
        var swatch = new Border
        {
            Width = 34,
            Height = 18,
            BorderThickness = new Thickness(1),
            VerticalAlignment = VerticalAlignment.Center,
            Background = new SolidColorBrush(allowAlpha ? parse_color(value, Colors.Transparent) : parse_color(value, Colors.Transparent)),
            ToolTip = "Click to choose a color",
            Cursor = Cursors.Hand
        };
        swatch.SetResourceReference(Border.BorderBrushProperty, SystemColors.ActiveBorderBrushKey);
        var pick = new ButtonDark { Content = "Pick…" };
        pick.Width = 58;
        pick.Margin = new Thickness(8, 0, 0, 0);
        pick.Padding = new Thickness(4, 1, 4, 1);
        pick.ToolTip = "Open the system color picker";
        void ChooseColor()
        {
            string current = allowAlpha ? NativeTheme.hex(parse_color(box.Text, Colors.White)) : box.Text;
            if (show_color_picker(current, out string picked))
                box.Text = allowAlpha ? "#" + parse_color(box.Text, Colors.White).A.ToString("X2") + picked.Substring(1) : picked;
        }
        swatch.MouseLeftButtonUp += (_, _) => ChooseColor();
        pick.Click += (_, _) => ChooseColor();
        box.TextChanged += (_, _) =>
        {
            string normalized;
            if (!(allowAlpha ? SettingsValidation.parse_bg_color(box.Text, out normalized) :
                SettingsValidation.parse_hex_color(box.Text, out normalized)))
                return;
            swatch.Background = new SolidColorBrush(allowAlpha ? parse_color(normalized, Colors.Transparent) : parse_color(normalized, Colors.Transparent));
            apply(normalized);
        };
        row.Children.Add(box);
        row.Children.Add(swatch);
        row.Children.Add(pick);
        host.Children.Add(row);
        return box;
    }

    private static Color parse_color(string value, Color fallback)
    {
        try { return System.Windows.Media.ColorConverter.ConvertFromString(value) is Color color ? color : fallback; }
        catch (FormatException) { return fallback; }
    }

    internal static bool show_color_picker(string current, out string selected)
    {
        selected = current;
        try
        {
            Color start = parse_color(current, Colors.White);
            using var dialog = new System.Windows.Forms.ColorDialog
            {
                FullOpen = true,
                AnyColor = true,
                Color = System.Drawing.Color.FromArgb(start.R, start.G, start.B)
            };
            if (dialog.ShowDialog() != System.Windows.Forms.DialogResult.OK)
                return false;
            selected = $"#{dialog.Color.R:X2}{dialog.Color.G:X2}{dialog.Color.B:X2}";
            return true;
        }
        catch
        {
            return false;
        }
    }

}
