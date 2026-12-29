using System;
using System.Collections.Generic;
using System.Linq;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Data;
using System.Windows.Interop;

namespace UndertaleModTool;

public partial class SettingsWindow
{
    private static readonly DependencyProperty sidebar_active_prop = DependencyProperty.RegisterAttached(
        "sidebar_active", typeof(bool), typeof(SettingsWindow), new PropertyMetadata(false));

    private static readonly Style sidebar_button_style = create_sidebar_button_style();

    internal static bool is_classic_layout =>
        Settings.Instance.settings_layout == "classic" ||
        (string.IsNullOrEmpty(Settings.Instance.settings_layout) && Settings.Instance.use_classic_settings);

    private static bool settings_use_top_bar => Settings.Instance.settings_layout != "sidebar";

    private void apply_settings_sidebar()
    {
        string[] categories = { "General", "Appearance", "Code Editor", "Tools & Media" };
        var pages = new Dictionary<string, StackPanel>(StringComparer.Ordinal);
        var category_views = new Dictionary<string, ScrollViewer>(StringComparer.Ordinal);
        var category_buttons = new Dictionary<string, Button>(StringComparer.Ordinal);

        foreach (string name in categories)
        {
            var page = new StackPanel
            {
                Margin = new Thickness(16, 10, 20, 14),
                MaxWidth = 860,
                HorizontalAlignment = HorizontalAlignment.Stretch
            };
            page.Children.Add(new TextBlock
            {
                Text = name,
                FontSize = 18,
                FontWeight = FontWeights.SemiBold,
                Margin = new Thickness(0, 0, 0, 10)
            });
            pages[name] = page;
        }

        static void detach(UIElement element)
        {
            if (element == null)
                return;
            switch (LogicalTreeHelper.GetParent(element))
            {
                case Panel panel:
                    panel.Children.Remove(element);
                    break;
                case ContentControl cc:
                    cc.Content = null;
                    break;
                case Decorator dec:
                    dec.Child = null;
                    break;
            }
        }

        static void add_section(StackPanel page, string title, params UIElement[] items)
        {
            var list = items.Where(x => x != null).ToArray();
            if (list.Length == 0)
                return;
            var stack = NativeSettingsDialogs.make_section(title, out var content);
            foreach (var item in list)
            {
                detach(item);
                if (item is CheckBox cb)
                {
                    cb.MinHeight = Math.Max(cb.MinHeight, 30);
                    cb.Padding = new Thickness(0, 2, 0, 2);
                    cb.VerticalContentAlignment = VerticalAlignment.Center;
                    cb.Margin = new Thickness(0, 1, 0, 1);
                }
                else if (item is Button btn && btn.Margin == default)
                {
                    btn.Margin = new Thickness(0, 3, 0, 3);
                }
                content.Children.Add(item);
            }
            page.Children.Add(stack);
        }

        var code_children = new List<UIElement>();
        UIElement pizza_tower_check = null;
        UIElement utdr_expander = null;
        var tooltip_items = new List<UIElement>();
        var autocomplete_items = new List<UIElement>();
        var diagnostics_items = new List<UIElement>();
        var other_code_items = new List<UIElement>();

        if (CodeFeatureSettings.Content is Panel code_panel)
        {
            code_children.AddRange(code_panel.Children.Cast<UIElement>());
            code_panel.Children.Clear();
        }
        foreach (var child in code_children)
        {
            if (child is CheckBox cb && cb.Content is string text)
            {
                if (text.StartsWith("Pizza Tower", StringComparison.Ordinal))
                    pizza_tower_check = child;
                else if (text.Contains("Tooltip", StringComparison.Ordinal) ||
                         text.Contains("descriptions", StringComparison.OrdinalIgnoreCase))
                    tooltip_items.Add(child);
                else if (text.Contains("autocomplete", StringComparison.OrdinalIgnoreCase) ||
                         text.Contains("Middle-click", StringComparison.OrdinalIgnoreCase))
                    autocomplete_items.Add(child);
                else if (text.Contains("Feather", StringComparison.OrdinalIgnoreCase) ||
                         text.Contains("History", StringComparison.OrdinalIgnoreCase) ||
                         text.Contains("Recompile", StringComparison.OrdinalIgnoreCase))
                    diagnostics_items.Add(child);
                else
                    other_code_items.Add(child);
            }
            else if (child is Expander exp && string.Equals(exp.Header as string, "UTDR", StringComparison.Ordinal))
            {
                utdr_expander = child;
            }
            else if (child is Grid g && g.Children.OfType<TextBlock>().Any(tb => tb.Text.Contains("Code Tooltip", StringComparison.Ordinal)))
            {
                tooltip_items.Add(child);
            }
            else
            {
                other_code_items.Add(child);
            }
        }

        detach(UpdateAppButton);
        add_section(pages["General"], "Startup & folders", RememberWindowPlacementsCheck, AppDataButton, NicheTweaksButton);
        add_section(pages["General"], PrivateConfiguration.PrivateMode ? "Asset Browser & Collaboration" : "Asset Browser",
            HierarchicalScriptsCheck,
            NativeCategoryFoldersCheck,
            collaborationAssetStatus,
            sharedNativeFolders,
            reviewSharedFolders);
        add_section(pages["General"], "Saving & recovery",
            SaveExtensionlessWinBackupCheck,
            WinMirrorButton);
        add_section(pages["General"], "Room grid overrides", GlobalGridSection);
        add_section(pages["General"], "Extras",
            pizza_tower_check,
            UpdateAppButton);

        add_section(pages["Appearance"], "Theme & scaling",
            ThemeRow,
            ThemeSettingsButton,
            GameMakerAppearanceButton,
            UiScaleSettings,
            IconSizeRow);
        add_section(pages["Appearance"], "Layout",
            ObjectInspectorSetting,
            GameMakerDockLayoutCheck);

        detach(CodeEditorSettingsButton);
        CodeEditorSettingsButton.Margin = new Thickness(0, 0, 0, 10);
        pages["Code Editor"].Children.Add(CodeEditorSettingsButton);
        add_section(pages["Code Editor"], "Tooltips & descriptions", tooltip_items.ToArray());
        add_section(pages["Code Editor"], "Autocomplete & navigation", autocomplete_items.ToArray());
        add_section(pages["Code Editor"], "Diagnostics & saving", diagnostics_items.ToArray());
        if (other_code_items.Count > 0)
            add_section(pages["Code Editor"], "Other", other_code_items.ToArray());
        if (utdr_expander != null)
        {
            detach(utdr_expander);
            pages["Code Editor"].Children.Add(utdr_expander);
        }

        add_section(pages["Tools & Media"], "Runners", Gms1PathRow, Gms2PathRow);
        Grid.SetIsSharedSizeScope(pages["Tools & Media"], true);
        add_section(pages["Tools & Media"], "Lock-On tools", AsepritePathRow, AudacityPathRow, GmlivePathRow, GmliveAllLiveCheck);
        detach(MusicSettings);
        detach(DiscordPresenceSettings);
        pages["Tools & Media"].Children.Add(MusicSettings);
        pages["Tools & Media"].Children.Add(DiscordPresenceSettings);

        var shell = new Grid { HorizontalAlignment = HorizontalAlignment.Stretch };
        shell.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        shell.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });
        shell.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(164) });
        shell.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });

        var nav_stack = new StackPanel();
        var nav_scroll = new ScrollViewer
        {
            Content = nav_stack,
            VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
            HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled
        };
        shell.Children.Add(nav_scroll);

        var nav_divider = new Border { IsHitTestVisible = false };
        nav_divider.SetResourceReference(Border.BorderBrushProperty, SystemColors.ActiveBorderBrushKey);
        shell.Children.Add(nav_divider);

        var content_host = new Grid();
        foreach (string name in categories)
        {
            var view = new ScrollViewer
            {
                Content = pages[name],
                VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
                HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled,
                Visibility = name == "General" ? Visibility.Visible : Visibility.Collapsed
            };
            category_views[name] = view;
            content_host.Children.Add(view);
        }
        shell.Children.Add(content_host);

        var tab_control = new TabControlDark
        {
            Margin = new Thickness(8, 8, 8, 8),
            BorderThickness = new Thickness(1)
        };
        tab_control.SetResourceReference(Control.BackgroundProperty, SystemColors.WindowBrushKey);
        tab_control.SetResourceReference(Control.BorderBrushProperty, SystemColors.ActiveBorderBrushKey);
        var tab_template = TryFindResource("MewMewEditorTab") as ControlTemplate;
        var tab_items = new Dictionary<string, TabItemDark>(StringComparer.Ordinal);
        var tab_scrolls = new Dictionary<string, ScrollViewer>(StringComparer.Ordinal);
        string selected_category = "General";

        foreach (string name in categories)
        {
            var tab_scroll = new ScrollViewer
            {
                VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
                HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled
            };
            var tab_item = new TabItemDark
            {
                Header = name,
                Content = tab_scroll,
                Padding = new Thickness(10, 5, 10, 5)
            };
            if (tab_template != null)
                tab_item.Template = tab_template;
            tab_scrolls[name] = tab_scroll;
            tab_items[name] = tab_item;
            tab_control.Items.Add(tab_item);
        }

        void select_settings_category(string selected)
        {
            selected_category = selected;
            foreach (string name in categories)
            {
                bool active = name == selected;
                category_views[name].Visibility = active ? Visibility.Visible : Visibility.Collapsed;
                category_buttons[name].SetValue(sidebar_active_prop, active);
            }
            if (tab_items.TryGetValue(selected, out var tab_item))
                tab_control.SelectedItem = tab_item;
        }

        tab_control.SelectionChanged += (_, e) =>
        {
            if (e.Source == tab_control && tab_control.SelectedItem is TabItemDark item && item.Header is string header)
            {
                selected_category = header;
                foreach (string name in categories)
                {
                    bool active = name == header;
                    category_views[name].Visibility = active ? Visibility.Visible : Visibility.Collapsed;
                    category_buttons[name].SetValue(sidebar_active_prop, active);
                }
            }
        };

        foreach (string name in categories)
        {
            string captured = name;
            var btn = new Button
            {
                Content = name,
                Style = sidebar_button_style,
                Padding = new Thickness(10, 7, 10, 7)
            };
            btn.Click += (_, _) => select_settings_category(captured);
            nav_stack.Children.Add(btn);
            category_buttons[name] = btn;
        }
        select_settings_category("General");

        var root_host = new Grid { Resources = SettingsRootGrid.Resources };
        root_host.SetResourceReference(Panel.BackgroundProperty, SystemColors.WindowBrushKey);
        root_host.Children.Add(tab_control);
        root_host.Children.Add(shell);

        void apply_nav_layout()
        {
            if (settings_use_top_bar)
            {
                shell.Visibility = Visibility.Collapsed;
                tab_control.Visibility = Visibility.Visible;
                foreach (string name in categories)
                {
                    category_views[name].Content = null;
                    tab_scrolls[name].Content = pages[name];
                    pages[name].MaxWidth = 960;
                }
                select_settings_category(selected_category);
            }
            else
            {
                tab_control.Visibility = Visibility.Collapsed;
                shell.Visibility = Visibility.Visible;
                shell.ColumnDefinitions[0].Width = new GridLength(164);
                shell.RowDefinitions[0].Height = new GridLength(0);
                nav_stack.Orientation = Orientation.Vertical;
                nav_stack.Margin = new Thickness(8, 10, 8, 10);
                nav_scroll.VerticalScrollBarVisibility = ScrollBarVisibility.Auto;
                nav_scroll.HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled;
                Grid.SetRow(nav_scroll, 0);
                Grid.SetColumn(nav_scroll, 0);
                Grid.SetRowSpan(nav_scroll, 2);
                Grid.SetColumnSpan(nav_scroll, 1);
                Grid.SetRow(nav_divider, 0);
                Grid.SetColumn(nav_divider, 0);
                Grid.SetRowSpan(nav_divider, 2);
                Grid.SetColumnSpan(nav_divider, 1);
                nav_divider.BorderThickness = new Thickness(0, 0, 1, 0);
                Grid.SetRow(content_host, 0);
                Grid.SetColumn(content_host, 1);
                Grid.SetRowSpan(content_host, 2);
                Grid.SetColumnSpan(content_host, 1);
                foreach (var btn in category_buttons.Values)
                {
                    btn.HorizontalAlignment = HorizontalAlignment.Stretch;
                    btn.HorizontalContentAlignment = HorizontalAlignment.Left;
                    btn.Margin = new Thickness(0, 0, 0, 4);
                }
                foreach (string name in categories)
                {
                    tab_scrolls[name].Content = null;
                    category_views[name].Content = pages[name];
                    pages[name].MaxWidth = 860;
                }
                select_settings_category(selected_category);
            }
        }

        apply_nav_layout();

        SettingsRootGrid.Children.Clear();
        Content = root_host;

        Rect work = SystemParameters.WorkArea;
        SizeToContent = SizeToContent.Manual;
        ResizeMode = ResizeMode.CanResize;
        Width = Math.Min(1010, Math.Max(680, work.Width - 80));
        Height = Math.Min(630, Math.Max(440, work.Height - 80));
        MinWidth = Math.Min(770, Math.Max(540, work.Width - 40));
        MinHeight = Math.Min(480, Math.Max(360, work.Height - 40));

        SourceInitialized += (_, _) => disable_maximize_box();
        Loaded += (_, _) => disable_maximize_box();
        disable_maximize_box();
    }

    private static Style create_sidebar_button_style()
    {
        var template = new ControlTemplate(typeof(Button));
        var chrome = new FrameworkElementFactory(typeof(Border), "Chrome");
        chrome.SetValue(Border.BackgroundProperty, new TemplateBindingExtension(Control.BackgroundProperty));
        chrome.SetValue(Border.BorderBrushProperty, new TemplateBindingExtension(Control.BorderBrushProperty));
        chrome.SetValue(Border.BorderThicknessProperty, new TemplateBindingExtension(Control.BorderThicknessProperty));
        chrome.SetValue(Border.CornerRadiusProperty, new CornerRadius(2));
        var presenter = new FrameworkElementFactory(typeof(ContentPresenter));
        presenter.SetValue(ContentPresenter.ContentSourceProperty, "Content");
        presenter.SetValue(FrameworkElement.HorizontalAlignmentProperty, new TemplateBindingExtension(Control.HorizontalContentAlignmentProperty));
        presenter.SetValue(FrameworkElement.VerticalAlignmentProperty, VerticalAlignment.Center);
        presenter.SetValue(FrameworkElement.MarginProperty, new TemplateBindingExtension(Control.PaddingProperty));
        chrome.AppendChild(presenter);
        template.VisualTree = chrome;

        var hoverInactive = new MultiTrigger();
        hoverInactive.Conditions.Add(new Condition(UIElement.IsEnabledProperty, true));
        hoverInactive.Conditions.Add(new Condition(UIElement.IsMouseOverProperty, true));
        hoverInactive.Conditions.Add(new Condition(sidebar_active_prop, false));
        hoverInactive.Setters.Add(new Setter(Border.BackgroundProperty, new DynamicResourceExtension(SystemColors.ControlLightBrushKey), "Chrome"));
        hoverInactive.Setters.Add(new Setter(Border.BorderBrushProperty, new DynamicResourceExtension(SystemColors.HighlightBrushKey), "Chrome"));
        template.Triggers.Add(hoverInactive);

        var hoverActive = new MultiTrigger();
        hoverActive.Conditions.Add(new Condition(UIElement.IsEnabledProperty, true));
        hoverActive.Conditions.Add(new Condition(UIElement.IsMouseOverProperty, true));
        hoverActive.Conditions.Add(new Condition(sidebar_active_prop, true));
        hoverActive.Setters.Add(new Setter(Border.BackgroundProperty, new DynamicResourceExtension(SystemColors.HighlightBrushKey), "Chrome"));
        hoverActive.Setters.Add(new Setter(Border.BorderBrushProperty, new DynamicResourceExtension(SystemColors.ControlTextBrushKey), "Chrome"));
        template.Triggers.Add(hoverActive);

        var pressed = new Trigger { Property = ButtonBase.IsPressedProperty, Value = true };
        pressed.Setters.Add(new Setter(Border.OpacityProperty, 0.85, "Chrome"));
        template.Triggers.Add(pressed);

        var style = new Style(typeof(Button));
        style.Setters.Add(new Setter(Control.TemplateProperty, template));
        style.Setters.Add(new Setter(Control.BackgroundProperty, System.Windows.Media.Brushes.Transparent));
        style.Setters.Add(new Setter(Control.ForegroundProperty, new DynamicResourceExtension(SystemColors.ControlTextBrushKey)));
        style.Setters.Add(new Setter(Control.BorderBrushProperty, System.Windows.Media.Brushes.Transparent));
        style.Setters.Add(new Setter(Control.BorderThicknessProperty, new Thickness(1)));
        style.Setters.Add(new Setter(Control.FontWeightProperty, FontWeights.Normal));

        var active = new Trigger { Property = sidebar_active_prop, Value = true };
        active.Setters.Add(new Setter(Control.BackgroundProperty, new DynamicResourceExtension(SystemColors.HighlightBrushKey)));
        active.Setters.Add(new Setter(Control.ForegroundProperty, new DynamicResourceExtension(SystemColors.HighlightTextBrushKey)));
        active.Setters.Add(new Setter(Control.BorderBrushProperty, new DynamicResourceExtension(SystemColors.HighlightBrushKey)));
        active.Setters.Add(new Setter(Control.FontWeightProperty, FontWeights.SemiBold));
        style.Triggers.Add(active);

        return style;
    }

    private void disable_maximize_box()
    {
        if (PresentationSource.FromVisual(this) is not HwndSource source)
            return;
        const int gwl_style = -16;
        const int ws_maximizebox = 0x00010000;
        int style = get_settings_window_style(source.Handle, gwl_style);
        if ((style & ws_maximizebox) == 0)
            return;
        set_settings_window_style(source.Handle, gwl_style, style & ~ws_maximizebox);
        refresh_settings_window_frame(source.Handle, IntPtr.Zero, 0, 0, 0, 0, 0x0001 | 0x0002 | 0x0004 | 0x0020);
    }

    [DllImport("user32.dll", EntryPoint = "GetWindowLongW", SetLastError = true)]
    private static extern int get_settings_window_style(IntPtr hwnd, int index);

    [DllImport("user32.dll", EntryPoint = "SetWindowLongW", SetLastError = true)]
    private static extern int set_settings_window_style(IntPtr hwnd, int index, int style);

    [DllImport("user32.dll", EntryPoint = "SetWindowPos", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool refresh_settings_window_frame(IntPtr hwnd, IntPtr after, int x, int y, int width, int height, uint flags);
}
