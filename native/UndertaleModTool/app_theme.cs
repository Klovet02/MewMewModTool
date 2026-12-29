using System;
using System.Collections.Generic;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Data;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Imaging;

namespace UndertaleModTool;

internal static class NativeTheme
{
    internal sealed record Palette(Color Window, Color Control, Color ControlLight, Color Border, Color Text, Color GrayText, Color InactiveSelection, Color Highlight, Color HighlightText, Color EditorBackground, Color EditorText, Color EditorLineNumbers, Color EditorSelection, Color EditorSelectionText);
    internal sealed record Choice(string Key, string Name);
    internal static readonly Choice[] choices =
    [
        new("MewMewPink", "Mew Mew Pink"), new("MaddieLavender", "Maddie Lavender"),
        new("UTMTLight", "UTMT Light"), new("UTMTDark", "UTMT Dark"),
        new("GameMakerDark", "GameMaker Dark"), new("GameMakerLight", "GameMaker Light"), new("Dracula", "Dracula"),
        new("Graphite", "Graphite"), new("Midnight", "Midnight"), new("TrueBlack", "True Black"), new("Custom", "Custom")
    ];

    private static readonly Dictionary<string, Palette> presets = new(StringComparer.Ordinal)
    {
        ["MewMewPink"] = palette("#202020", "#302B2D", "#48373B", "#6A444B", "#E2E2E2", "#9B8C8F", "#6A444B", "#FD9297", "#202020", "#181516", "#E6E6E6", "#81777A", "#6A444B", "#FFFFFF"),
        ["MaddieLavender"] = palette("#202020", "#2F2D34", "#463F50", "#605270", "#E2E2E2", "#9992A0", "#605270", "#B39DDB", "#202020", "#17151C", "#E7E4ED", "#827C8D", "#5C4D70", "#FFFFFF"),
        ["UTMTLight"] = palette("#F0F0F0", "#FFFFFF", "#E8E8E8", "#A0A0A0", "#202020", "#666666", "#D4D4D4", "#0078D7", "#FFFFFF", "#FFFFFF", "#1E1E1E", "#767676", "#ADD6FF", "#000000"),
        ["UTMTDark"] = palette("#202020", "#303030", "#3C3C3C", "#5A5A5A", "#DEDEDE", "#888888", "#707070", "#4D6E91", "#FFFFFF", "#1E1E1E", "#E6E6E6", "#7F7F7F", "#355A7A", "#FFFFFF"),
        ["GameMakerDark"] = palette("#171717", "#242424", "#303030", "#444444", "#D6D6D6", "#8E8E8E", "#343D3B", "#008E72", "#FFFFFF", "#1E1E1E", "#D4D4D4", "#49A4C6", "#365D64", "#FFFFFF"),
        ["GameMakerLight"] = palette("#E5E5E5", "#F2F2F2", "#FFFFFF", "#B5B5B5", "#202020", "#6E6E6E", "#CAD8D4", "#008E72", "#FFFFFF", "#E0E0E0", "#333333", "#666666", "#8CB5E3", "#000000"),
        ["Dracula"] = palette("#282A36", "#2D2F3C", "#44475A", "#565A72", "#F8F8F2", "#8C96BE", "#44475A", "#BD93F9", "#282A36", "#282A36", "#F8F8F2", "#6272A4", "#4B5578", "#F8F8F2"),
        ["Graphite"] = palette("#181818", "#242424", "#303030", "#505050", "#E4E4E4", "#969696", "#555555", "#8C8C8C", "#101010", "#121212", "#E8E8E8", "#767676", "#3F3F3F", "#FFFFFF"),
        ["Midnight"] = palette("#11131A", "#1A1E29", "#242B39", "#3B465D", "#E4E8F2", "#8F98AB", "#39445A", "#7189D9", "#0B0D12", "#0B0D12", "#E8ECF5", "#70798D", "#33456F", "#FFFFFF"),
        ["TrueBlack"] = palette("#000000", "#0D0D0D", "#181818", "#343434", "#F0F0F0", "#8A8A8A", "#303030", "#5A5A5A", "#FFFFFF", "#000000", "#F2F2F2", "#696969", "#333333", "#FFFFFF"),
    };

    internal static bool valid_theme(string name) => choices.Any(choice => choice.Key == name);

    internal static string editor_color(Settings settings, string dark, string light, string dracula) =>
        settings.Theme == "Dracula" ? dracula : is_dark(settings, true) ? dark : light;

    internal static string valid_color(string value, string fallback)
    {
        if (value == null || value.Length != 7 || value[0] != '#' || !value.Skip(1).All(Uri.IsHexDigit))
            return fallback;
        return value.ToUpperInvariant();
    }

    internal static Color color(string value, string fallback) =>
        (Color)System.Windows.Media.ColorConverter.ConvertFromString(valid_color(value, fallback));

    internal static SolidColorBrush brush(Color value)
    {
        var result = new SolidColorBrush(value);
        result.Freeze();
        return result;
    }

    private static Palette palette(params string[] values) =>
        new(color(values[0], "#202020"), color(values[1], "#302B2D"), color(values[2], "#48373B"), color(values[3], "#6A444B"), color(values[4], "#E2E2E2"), color(values[5], "#9B8C8F"), color(values[6], "#6A444B"), color(values[7], "#FD9297"), color(values[8], "#202020"), color(values[9], "#181516"), color(values[10], "#E6E6E6"), color(values[11], "#81777A"), color(values[12], "#6A444B"), color(values[13], "#FFFFFF"));

    internal static Palette current(Settings settings)
    {
        if (settings.Theme != "Custom")
            return presets.GetValueOrDefault(settings.Theme ?? "", presets["MewMewPink"]);
        return palette(settings.ThemeWindowColor, settings.ThemeControlColor, settings.ThemeControlLightColor, settings.ThemeBorderColor, settings.ThemeTextColor, settings.ThemeGrayTextColor, settings.ThemeInactiveSelectionColor, settings.ThemeHighlightColor, settings.ThemeHighlightTextColor, settings.ThemeEditorBackgroundColor, settings.ThemeEditorTextColor, settings.ThemeEditorLineNumbersColor, settings.ThemeEditorSelectionColor, settings.ThemeEditorSelectionTextColor);
    }

    internal static ThemePresetPalette capture(Settings settings)
    {
        if (settings.Theme == "Custom")
            return ThemePresetPalette.Capture(settings);
        var p = current(settings);
        var result = ThemePresetPalette.Capture(settings);
        result.WindowColor = hex(p.Window);
        result.ControlColor = hex(p.Control);
        result.ControlLightColor = hex(p.ControlLight);
        result.BorderColor = hex(p.Border);
        result.TextColor = hex(p.Text);
        result.GrayTextColor = hex(p.GrayText);
        result.InactiveSelectionColor = hex(p.InactiveSelection);
        result.HighlightColor = hex(p.Highlight);
        result.HighlightTextColor = hex(p.HighlightText);
        result.EditorBackgroundColor = hex(p.EditorBackground);
        result.EditorTextColor = hex(p.EditorText);
        result.EditorLineNumbersColor = hex(p.EditorLineNumbers);
        result.EditorSelectionColor = hex(p.EditorSelection);
        result.EditorSelectionTextColor = hex(p.EditorSelectionText);
        result.TooltipTextMode = "Normal";
        result.TooltipTextColor = hex(p.Text);
        result.WelcomeTile1Color = ThemeColorDefaults.WelcomeTile1;
        result.WelcomeTile2Color = ThemeColorDefaults.WelcomeTile2;
        result.RoomBackgroundColor = settings.Theme is "UTMTLight" or "UTMTDark" ? "#808080" : ThemeColorDefaults.RoomBackground;
        result.RoomGridColor = ThemeColorDefaults.RoomGrid;
        return result;
    }

    internal static string hex(Color value) => $"#{value.R:X2}{value.G:X2}{value.B:X2}";

    internal static bool is_dark(Settings settings, bool editor = false)
    {
        Palette p = current(settings);
        Color value = editor ? p.EditorBackground : p.Window;
        return (value.R * 299 + value.G * 587 + value.B * 114) < 128000;
    }

    internal static Dictionary<ResourceKey, object> resources(Settings settings)
    {
        Palette p = current(settings);
        return new()
        {
            [SystemColors.WindowTextBrushKey] = brush(p.Text),
            [SystemColors.ControlTextBrushKey] = brush(p.Text),
            [SystemColors.WindowBrushKey] = brush(p.Window),
            [SystemColors.ControlBrushKey] = brush(p.Control),
            [SystemColors.ControlLightBrushKey] = brush(p.ControlLight),
            [SystemColors.ControlLightLightBrushKey] = brush(p.ControlLight),
            [SystemColors.ActiveBorderBrushKey] = brush(p.Border),
            [SystemColors.ControlDarkBrushKey] = brush(p.Border),
            [SystemColors.ControlDarkDarkBrushKey] = brush(p.Border),
            [SystemColors.MenuTextBrushKey] = brush(p.Text),
            [SystemColors.MenuBrushKey] = brush(p.Control),
            [SystemColors.GrayTextBrushKey] = brush(p.GrayText),
            [SystemColors.InactiveSelectionHighlightBrushKey] = brush(p.InactiveSelection),
            [SystemColors.InactiveSelectionHighlightTextBrushKey] = brush(p.Text),
            [SystemColors.HighlightBrushKey] = brush(p.Highlight),
            [SystemColors.HighlightTextBrushKey] = brush(p.HighlightText),
            [SystemColors.InfoBrushKey] = brush(p.Control),
            [SystemColors.InfoTextBrushKey] = brush(settings.Theme == "Custom" ? settings.ThemeTooltipTextMode switch
            {
                "Dim" => p.GrayText,
                "Custom" => color(settings.ThemeTooltipTextColor, "#E2E2E2"),
                _ => p.Text
            } : p.Text)
        };
    }

    private static BitmapSource original_history_arrow;
    private static readonly Dictionary<Color, BitmapSource> history_arrows = new();

    private static BitmapSource history_arrow(Color color)
    {
        if (history_arrows.TryGetValue(color, out var cached))
            return cached;
        original_history_arrow ??= new BitmapImage(new Uri("pack://application:,,,/Resources/arrow_blue.png"));
        var bitmap = BitmapColorTint.Apply(original_history_arrow, color);
        history_arrows[color] = bitmap;
        return bitmap;
    }

    internal static void theme_asset_tree(TreeView tree, Settings settings)
    {
        if (settings.gm_appearance && settings.gm_style_tree)
        {
            var palette = current(settings);
            tree.Resources[SystemColors.HighlightBrushKey] = brush(palette.EditorSelection);
            tree.Resources[SystemColors.HighlightTextBrushKey] = brush(palette.Text);
            tree.Resources[SystemColors.InactiveSelectionHighlightBrushKey] = brush(palette.InactiveSelection);
        }
        else
        {
            tree.Resources.Remove(SystemColors.HighlightBrushKey);
            tree.Resources.Remove(SystemColors.HighlightTextBrushKey);
            tree.Resources.Remove(SystemColors.InactiveSelectionHighlightBrushKey);
        }
    }

    internal static Color diff_marker(bool dark, bool added) => added
        ? (dark ? Color.FromRgb(0x8B, 0xD4, 0x9C) : Color.FromRgb(0x15, 0x7C, 0x35))
        : (dark ? Color.FromRgb(0xFF, 0x8E, 0x99) : Color.FromRgb(0xB3, 0x26, 0x1E));

    internal static void apply(Settings settings)
    {
        settings.EnableDarkMode = is_dark(settings);
        ResourceDictionary target = Application.Current.Resources;
        var values = resources(settings);
        foreach (var item in values)
            target[item.Key] = item.Value;
        var p = current(settings);
        target["CustomTextBrush"] = brush(p.Text);
        bool dark_diff = (p.Control.R * 299 + p.Control.G * 587 + p.Control.B * 114) < 128000;
        target["MewMewDiffAddedMarker"] = brush(diff_marker(dark_diff, true));
        target["MewMewDiffRemovedMarker"] = brush(diff_marker(dark_diff, false));
        target["MewMewHistoryArrow"] = history_arrow(p.Text);
        target["MewMewHistoryArrowHover"] = history_arrow(p.Highlight);
        target["MewMewHistoryArrowDisabled"] = history_arrow(p.GrayText);
        bool ide_font = settings.gm_appearance && settings.gm_ide_font;
        target["MewMewWindowFontFamily"] = ide_font
            ? Fonts.SystemFontFamilies.FirstOrDefault(font => string.Equals(font.Source, "Open Sans", StringComparison.OrdinalIgnoreCase)) ?? new FontFamily("Segoe UI")
            : SystemFonts.MessageFontFamily;
        target["MewMewWindowFontSize"] = ide_font ? 12.0 : SystemFonts.MessageFontSize;
        target["MewMewSemanticConstant"] = brush(color(settings.ActiveCodeConstantColor, "#FF8080"));
        target["MewMewSemanticMacro"] = brush(color(settings.ActiveCodeKeywordColor, "#F9B46F"));
        target["MewMewSemanticIdentifier"] = brush(color(settings.ActiveCodeIdentifierColor, "#B2B1FF"));
        target["MewMewSemanticLocal"] = brush(color(settings.ActiveCodeArgumentColor, "#FFF899"));
        target["MewMewSemanticResource"] = brush(color(settings.Theme == "Dracula" ? "#8BE9FD" : settings.ActiveCodeConstantColor, "#FF8080"));
        target["MewMewSemanticParameter"] = brush(color(settings.Theme == "Dracula" ? "#FFB86C" : settings.ActiveCodeArgumentColor, "#FFF899"));
        target["MewMewSemanticFunction"] = brush(color(editor_color(settings, "#FFB871", "#990000", "#50FA7B"), "#FFB871"));
        target["MewMewSemanticGlobal"] = brush(color(editor_color(settings, "#F97BF9", "#113C77", "#FFB86C"), "#F97BF9"));
        target["MewMewSemanticBuiltin"] = brush(color(editor_color(settings, "#58E35A", "#B20000", "#8BE9FD"), "#58E35A"));
        target["MewMewEditorBackground"] = brush(p.EditorBackground);
        target["MewMewEditorText"] = brush(p.EditorText);
        target["MewMewEditorLineNumbers"] = brush(p.EditorLineNumbers);
        bool compact = settings.gm_appearance && settings.gm_compact_controls;
        bool thin = settings.gm_appearance && settings.gm_thin_scrollbars;
        target["MewMew.EditorTab.SelectedBorder"] = brush(!settings.gm_appearance || !settings.gm_style_panels || settings.gm_accent_tabs ? p.Highlight : p.Border);
        target["MewMew.EditorTab.HeaderPadding"] = compact ? new Thickness(7, 0, 5, 0) : new Thickness(9, 0, 6, 0);
        target["MewMewGameMakerSelection"] = brush(p.EditorSelection);
        target["MewMewButtonPadding"] = compact ? new Thickness(7, 2, 7, 2) : new Thickness(8, 3, 8, 3);
        target["MewMewButtonMinHeight"] = compact ? 24.0 : 25.0;
        target["MewMewInputMinHeight"] = compact ? 23.0 : 25.0;
        target["MewMewVerticalScrollWidth"] = thin ? 11.0 : SystemParameters.VerticalScrollBarWidth;
        target["MewMewHorizontalScrollHeight"] = thin ? 11.0 : SystemParameters.HorizontalScrollBarHeight;
        target["MewMewTooltipForeground"] = values[SystemColors.InfoTextBrushKey];
        target["MewMewTooltipBackground"] = brush(p.Control);
        target["MewMewBorderBrush"] = brush(p.Border);
        target["MewMewRoomBackground"] = brush(color(settings.Theme == "Custom" ? settings.ThemeRoomBackgroundColor :
            settings.Theme is "UTMTLight" or "UTMTDark" ? "#808080" : ThemeColorDefaults.RoomBackground, ThemeColorDefaults.RoomBackground));
        target["MewMewRoomGrid"] = brush(color(settings.Theme == "Custom" ? settings.ThemeRoomGridColor :
            ThemeColorDefaults.RoomGrid, ThemeColorDefaults.RoomGrid));
        NativeWelcomeAppearance.apply_resources(settings);
        NativeMenuTheme.RefreshMainMenuTheme(settings);
    }

    internal static Style CreateMewMewListViewItemStyle()
    {
        var style = new Style(typeof(ListViewItem));
        style.Setters.Add(new Setter(Control.BackgroundProperty, Brushes.Transparent));
        style.Setters.Add(new Setter(Control.ForegroundProperty, new DynamicResourceExtension(SystemColors.ControlTextBrushKey)));
        style.Setters.Add(new Setter(Control.HorizontalContentAlignmentProperty, HorizontalAlignment.Stretch));
        style.Setters.Add(new Setter(Control.FocusVisualStyleProperty, null));
        var template = new ControlTemplate(typeof(ListViewItem));
        var border = new FrameworkElementFactory(typeof(Border));
        border.SetBinding(Border.BackgroundProperty,
            new Binding("Background") { RelativeSource = RelativeSource.TemplatedParent });
        border.SetBinding(System.Windows.Documents.TextElement.ForegroundProperty,
            new Binding("Foreground") { RelativeSource = RelativeSource.TemplatedParent });
        border.SetValue(FrameworkElement.SnapsToDevicePixelsProperty, true);
        var row = new FrameworkElementFactory(typeof(GridViewRowPresenter));
        row.SetBinding(GridViewRowPresenter.ContentProperty,
            new Binding("Content") { RelativeSource = RelativeSource.TemplatedParent });
        row.SetBinding(GridViewRowPresenter.ColumnsProperty, new Binding("View.Columns")
        {
            RelativeSource = new RelativeSource(RelativeSourceMode.FindAncestor, typeof(ListView), 1)
        });
        row.SetValue(FrameworkElement.VerticalAlignmentProperty, VerticalAlignment.Center);
        border.AppendChild(row);
        template.VisualTree = border;
        style.Setters.Add(new Setter(Control.TemplateProperty, template));

        var hover = new Trigger { Property = UIElement.IsMouseOverProperty, Value = true };
        hover.Setters.Add(new Setter(Control.BackgroundProperty, new DynamicResourceExtension(SystemColors.ControlLightBrushKey)));
        hover.Setters.Add(new Setter(Control.ForegroundProperty, new DynamicResourceExtension(SystemColors.ControlTextBrushKey)));
        style.Triggers.Add(hover);

        var selected = new Trigger { Property = ListViewItem.IsSelectedProperty, Value = true };
        selected.Setters.Add(new Setter(Control.BackgroundProperty, new DynamicResourceExtension(SystemColors.HighlightBrushKey)));
        selected.Setters.Add(new Setter(Control.ForegroundProperty, new DynamicResourceExtension(SystemColors.HighlightTextBrushKey)));
        style.Triggers.Add(selected);
        return style;
    }

    private static Style CreateMewMewGridViewHeaderStyle()
    {
        var style = new Style(typeof(GridViewColumnHeader));
        style.Setters.Add(new Setter(Control.BackgroundProperty, new DynamicResourceExtension(SystemColors.ControlBrushKey)));
        style.Setters.Add(new Setter(Control.ForegroundProperty, new DynamicResourceExtension(SystemColors.ControlTextBrushKey)));
        style.Setters.Add(new Setter(Control.BorderBrushProperty, new DynamicResourceExtension(SystemColors.ActiveBorderBrushKey)));
        style.Setters.Add(new Setter(Control.BorderThicknessProperty, new Thickness(0, 0, 1, 1)));
        style.Setters.Add(new Setter(Control.PaddingProperty, new Thickness(6, 3, 6, 3)));
        style.Setters.Add(new Setter(Control.HorizontalContentAlignmentProperty, HorizontalAlignment.Left));
        var template = new ControlTemplate(typeof(GridViewColumnHeader));
        var border = new FrameworkElementFactory(typeof(Border));
        border.SetBinding(Border.BackgroundProperty,
            new Binding("Background") { RelativeSource = RelativeSource.TemplatedParent });
        border.SetBinding(Border.BorderBrushProperty,
            new Binding("BorderBrush") { RelativeSource = RelativeSource.TemplatedParent });
        border.SetBinding(Border.BorderThicknessProperty,
            new Binding("BorderThickness") { RelativeSource = RelativeSource.TemplatedParent });
        border.SetBinding(System.Windows.Documents.TextElement.ForegroundProperty,
            new Binding("Foreground") { RelativeSource = RelativeSource.TemplatedParent });
        border.SetValue(FrameworkElement.SnapsToDevicePixelsProperty, true);
        var layout = new FrameworkElementFactory(typeof(Grid));
        var presenter = new FrameworkElementFactory(typeof(ContentPresenter), "HeaderContent");
        presenter.SetValue(ContentPresenter.ContentSourceProperty, "Content");
        presenter.SetBinding(FrameworkElement.MarginProperty,
            new Binding("Padding") { RelativeSource = RelativeSource.TemplatedParent });
        presenter.SetBinding(FrameworkElement.HorizontalAlignmentProperty,
            new Binding("HorizontalContentAlignment") { RelativeSource = RelativeSource.TemplatedParent });
        presenter.SetValue(FrameworkElement.VerticalAlignmentProperty, VerticalAlignment.Center);
        presenter.SetValue(ContentPresenter.RecognizesAccessKeyProperty, true);
        layout.AppendChild(presenter);
        var grip = new FrameworkElementFactory(typeof(Thumb), "PART_HeaderGripper");
        grip.SetValue(FrameworkElement.WidthProperty, 8.0);
        grip.SetValue(FrameworkElement.MarginProperty, new Thickness(0, 0, -4, 0));
        grip.SetValue(FrameworkElement.HorizontalAlignmentProperty, HorizontalAlignment.Right);
        grip.SetValue(FrameworkElement.CursorProperty, Cursors.SizeWE);
        var gripTemplate = new ControlTemplate(typeof(Thumb));
        var gripSurface = new FrameworkElementFactory(typeof(Border));
        gripSurface.SetValue(Border.BackgroundProperty, Brushes.Transparent);
        gripTemplate.VisualTree = gripSurface;
        grip.SetValue(Control.TemplateProperty, gripTemplate);
        layout.AppendChild(grip);
        var floatingCanvas = new FrameworkElementFactory(typeof(Canvas), "PART_FloatingHeaderCanvas");
        floatingCanvas.SetValue(UIElement.VisibilityProperty, Visibility.Collapsed);
        floatingCanvas.SetValue(UIElement.IsHitTestVisibleProperty, false);
        layout.AppendChild(floatingCanvas);
        border.AppendChild(layout);
        template.VisualTree = border;
        var padding = new Trigger { Property = GridViewColumnHeader.RoleProperty, Value = GridViewColumnHeaderRole.Padding };
        padding.Setters.Add(new Setter(UIElement.VisibilityProperty, Visibility.Collapsed, "PART_HeaderGripper"));
        template.Triggers.Add(padding);
        var floating = new Trigger { Property = GridViewColumnHeader.RoleProperty, Value = GridViewColumnHeaderRole.Floating };
        floating.Setters.Add(new Setter(UIElement.VisibilityProperty, Visibility.Collapsed, "PART_HeaderGripper"));
        floating.Setters.Add(new Setter(UIElement.VisibilityProperty, Visibility.Collapsed, "HeaderContent"));
        floating.Setters.Add(new Setter(UIElement.VisibilityProperty, Visibility.Visible, "PART_FloatingHeaderCanvas"));
        template.Triggers.Add(floating);
        style.Setters.Add(new Setter(Control.TemplateProperty, template));
        var hover = new Trigger { Property = UIElement.IsMouseOverProperty, Value = true };
        hover.Setters.Add(new Setter(Control.BackgroundProperty, new DynamicResourceExtension(SystemColors.ControlLightBrushKey)));
        style.Triggers.Add(hover);
        return style;
    }

    internal static GridViewColumn CreateMewMewThemedGridTextColumn(string header, string path, double width)
    {
        var text = new FrameworkElementFactory(typeof(TextBlock));
        text.SetBinding(TextBlock.TextProperty, new Binding(path));
        text.SetBinding(TextBlock.ForegroundProperty, new Binding("Foreground")
        {
            RelativeSource = new RelativeSource(RelativeSourceMode.FindAncestor, typeof(ListViewItem), 1)
        });
        text.SetValue(TextBlock.VerticalAlignmentProperty, VerticalAlignment.Center);
        text.SetValue(TextBlock.TextTrimmingProperty, TextTrimming.CharacterEllipsis);
        var template = new DataTemplate { VisualTree = text };
        return new GridViewColumn { Header = header, Width = width, CellTemplate = template };
    }

    internal static void theme_diagnostic_list(ListView list, GridView view)
    {
        list.SetResourceReference(Control.BackgroundProperty, SystemColors.ControlBrushKey);
        list.SetResourceReference(Control.ForegroundProperty, SystemColors.ControlTextBrushKey);
        list.SetResourceReference(Control.BorderBrushProperty, SystemColors.ActiveBorderBrushKey);
        list.ItemContainerStyle = CreateMewMewListViewItemStyle();
        VirtualizingPanel.SetIsVirtualizing(list, true);
        VirtualizingPanel.SetVirtualizationMode(list, VirtualizationMode.Recycling);
        ScrollViewer.SetCanContentScroll(list, true);
        ScrollViewer.SetVerticalScrollBarVisibility(list, ScrollBarVisibility.Auto);
        ScrollViewer.SetHorizontalScrollBarVisibility(list, ScrollBarVisibility.Auto);
        view.ColumnHeaderContainerStyle = CreateMewMewGridViewHeaderStyle();
    }

    internal static System.Xml.XmlReader gml_highlighting_reader(System.IO.Stream stream, Settings settings, bool disassembly = false)
    {
        var document = new System.Xml.XmlDocument { XmlResolver = null };
        document.Load(stream);
        var colors = new Dictionary<string, string>
        {
            ["Comment"] = valid_color(settings.ActiveCodeCommentColor, "#5B995B"),
            ["String"] = valid_color(settings.ActiveCodeStringColor, "#FFFF00"),
            ["TemplateStringField"] = valid_color(settings.ActiveCodeTemplateStringFieldColor, "#C0C0C0"),
            ["Identifier"] = valid_color(settings.ActiveCodeIdentifierColor, "#B2B1FF"),
            ["AltIdentifier"] = valid_color(settings.ActiveCodeArgumentColor, "#FFF899"),
            ["Function"] = valid_color(settings.ActiveCodeFunctionColor, "#B2B1FF"),
            ["InternalFunction"] = valid_color(settings.ActiveCodeInternalFunctionColor, "#B2B1FF"),
            ["Number"] = valid_color(settings.ActiveCodeNumberColor, "#FF6464"),
            ["Keyword"] = valid_color(settings.ActiveCodeKeywordColor, "#F9B46F"),
            ["Constant"] = valid_color(settings.ActiveCodeConstantColor, "#FF8080")
        };
        if (disassembly)
        {
            if (is_dark(settings, true) && settings.Theme != "Dracula")
                return new System.Xml.XmlNodeReader(document);

            bool dracula = settings.Theme == "Dracula";
            colors["Identifier"] = dracula ? "#F8F8F2" : "#333333";
            colors["BranchOpcode"] = dracula ? "#FF79C6" : "#0004F7";
            colors["Opcode"] = dracula ? "#8BE9FD" : "#333333";
            colors["Label"] = dracula ? "#50FA7B" : "#990000";
            var inline = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase)
            {
                ["#FF8080"] = dracula ? "#BD93F9" : "#7F4C4C",
                ["#E0B0B0"] = dracula ? "#FFB86C" : "#995B5B",
                ["#59c259"] = dracula ? "#50FA7B" : "#027F00"
            };
            foreach (System.Xml.XmlElement element in document.GetElementsByTagName("*"))
                if (element.LocalName != "Color" && inline.TryGetValue(element.GetAttribute("foreground"), out string value))
                    element.SetAttribute("foreground", value);
        }
        foreach (System.Xml.XmlElement element in document.GetElementsByTagName("Color"))
            if (colors.TryGetValue(element.GetAttribute("name"), out string value))
                element.SetAttribute("foreground", value);
        return new System.Xml.XmlNodeReader(document);
    }

    internal static ControlTemplate CreateMewMewButtonTemplate(bool dockChrome = false,
        double? disabledOpacity = 0.55, bool grayDisabledText = false)
    {
        var template = new ControlTemplate(typeof(Button));
        var border = new FrameworkElementFactory(typeof(Border)) { Name = "Chrome" };
        border.SetBinding(Border.BackgroundProperty, new Binding("Background") { RelativeSource = RelativeSource.TemplatedParent });
        border.SetBinding(Border.BorderBrushProperty, new Binding("BorderBrush") { RelativeSource = RelativeSource.TemplatedParent });
        border.SetBinding(Border.BorderThicknessProperty, new Binding("BorderThickness") { RelativeSource = RelativeSource.TemplatedParent });
        if (!dockChrome)
            border.SetValue(Border.CornerRadiusProperty, new CornerRadius(2));
        var presenter = new FrameworkElementFactory(typeof(ContentPresenter)) { Name = "ButtonContent" };
        presenter.SetBinding(ContentPresenter.ContentProperty, new Binding("Content") { RelativeSource = RelativeSource.TemplatedParent });
        presenter.SetBinding(ContentPresenter.ContentTemplateProperty, new Binding("ContentTemplate") { RelativeSource = RelativeSource.TemplatedParent });
        presenter.SetBinding(System.Windows.Documents.TextElement.ForegroundProperty, new Binding("Foreground") { RelativeSource = RelativeSource.TemplatedParent });
        presenter.SetValue(ContentPresenter.HorizontalAlignmentProperty, HorizontalAlignment.Center);
        presenter.SetValue(ContentPresenter.VerticalAlignmentProperty, VerticalAlignment.Center);
        if (!dockChrome)
            presenter.SetValue(ContentPresenter.MarginProperty, new Thickness(2));
        border.AppendChild(presenter);
        template.VisualTree = border;

        var hover = new MultiTrigger();
        hover.Conditions.Add(new Condition(UIElement.IsEnabledProperty, true));
        hover.Conditions.Add(new Condition(UIElement.IsMouseOverProperty, true));
        hover.Setters.Add(new Setter(Border.BackgroundProperty, new DynamicResourceExtension(SystemColors.ControlLightBrushKey), "Chrome"));
        hover.Setters.Add(new Setter(Border.BorderBrushProperty, new DynamicResourceExtension(SystemColors.HighlightBrushKey), "Chrome"));
        template.Triggers.Add(hover);
        var focused = new MultiTrigger();
        focused.Conditions.Add(new Condition(UIElement.IsEnabledProperty, true));
        focused.Conditions.Add(new Condition(UIElement.IsKeyboardFocusedProperty, true));
        focused.Setters.Add(new Setter(Border.BorderBrushProperty, new DynamicResourceExtension(SystemColors.HighlightBrushKey), "Chrome"));
        template.Triggers.Add(focused);
        var pressed = new MultiTrigger();
        pressed.Conditions.Add(new Condition(UIElement.IsEnabledProperty, true));
        pressed.Conditions.Add(new Condition(ButtonBase.IsPressedProperty, true));
        pressed.Setters.Add(new Setter(Border.BackgroundProperty, new DynamicResourceExtension(SystemColors.InactiveSelectionHighlightBrushKey), "Chrome"));
        pressed.Setters.Add(new Setter(Border.BorderBrushProperty, new DynamicResourceExtension(SystemColors.HighlightBrushKey), "Chrome"));
        template.Triggers.Add(pressed);
        if (disabledOpacity.HasValue || grayDisabledText)
        {
            var disabled = new Trigger { Property = UIElement.IsEnabledProperty, Value = false };
            if (grayDisabledText)
                disabled.Setters.Add(new Setter(System.Windows.Documents.TextElement.ForegroundProperty, new DynamicResourceExtension(SystemColors.GrayTextBrushKey), "ButtonContent"));
            if (disabledOpacity.HasValue)
                disabled.Setters.Add(new Setter(UIElement.OpacityProperty, disabledOpacity.Value, "Chrome"));
            template.Triggers.Add(disabled);
        }
        return template;
    }

    internal static FontFamily editor_font(Settings settings)
    {
        if (!string.IsNullOrWhiteSpace(settings.CodeEditorFontFamily) &&
            Fonts.SystemFontFamilies.Any(font => string.Equals(font.Source, settings.CodeEditorFontFamily, StringComparison.OrdinalIgnoreCase)))
            return new FontFamily(settings.CodeEditorFontFamily);
        return new FontFamily("Consolas");
    }
}
