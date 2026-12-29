using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Text.RegularExpressions;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using ICSharpCode.AvalonEdit;
using ICSharpCode.AvalonEdit.Document;

namespace UndertaleModTool;

internal static class color_util
{
    private const int max_held_colors = 16;
    private static List<Color> held_colors;
    internal static event Action held_colors_changed;
    internal static bool enabled => Settings.Instance?.show_held_colors == true;

    private static List<Color> init_held_colors()
    {
        if (held_colors != null)
            return held_colors;
        held_colors = new List<Color>();
        var saved = Settings.Instance?.held_colors;
        if (saved != null)
        {
            foreach (string entry in saved)
            {
                if (decode_gml_color(entry, out Color color) && !held_colors.Contains(color))
                {
                    held_colors.Add(color);
                    if (held_colors.Count >= max_held_colors)
                        break;
                }
            }
        }
        return held_colors;
    }

    private static void save_held_colors()
    {
        var list = init_held_colors();
        if (Settings.Instance == null)
            return;
        Settings.Instance.held_colors = list.Select(c => $"#{c.R:X2}{c.G:X2}{c.B:X2}").ToList();
        Settings.Save();
    }

    internal static IReadOnlyList<Color> get_held_colors() => init_held_colors();

    internal static void hold_color(Color color)
    {
        var list = init_held_colors();
        list.RemoveAll(existing => existing == color);
        list.Insert(0, color);
        if (list.Count > max_held_colors)
            list.RemoveRange(max_held_colors, list.Count - max_held_colors);
        save_held_colors();
        held_colors_changed?.Invoke();
    }

    internal static void remove_held_color(Color color)
    {
        var list = init_held_colors();
        if (list.RemoveAll(existing => existing == color) > 0)
        {
            save_held_colors();
            held_colors_changed?.Invoke();
        }
    }

    internal static void clear_held_colors()
    {
        var list = init_held_colors();
        if (list.Count == 0)
            return;
        list.Clear();
        save_held_colors();
        held_colors_changed?.Invoke();
    }

    private static Border color_swatch_icon(Color color)
    {
        var brush = new SolidColorBrush(color);
        if (brush.CanFreeze)
            brush.Freeze();
        return new Border
        {
            Width = 14,
            Height = 14,
            Background = brush,
            BorderBrush = Brushes.Gray,
            BorderThickness = new Thickness(1),
            CornerRadius = new CornerRadius(2)
        };
    }

    private static MenuItemDark make_held_colors_menu(Func<Color, string> format, Func<string, bool> apply, Func<bool> current, bool is_enabled)
    {
        var list = init_held_colors();
        var menu = new MenuItemDark { Header = "Use Held Color…", IsEnabled = is_enabled && list.Count > 0 };
        foreach (Color held in list)
        {
            string replacement = format(held);
            var item = new MenuItemDark
            {
                Header = replacement,
                Icon = color_swatch_icon(held),
                IsEnabled = is_enabled
            };
            item.Click += (_, _) =>
            {
                try
                {
                    if (current())
                        apply(replacement);
                }
                catch (Exception ex)
                {
                    MessageBoxExtensions.ShowMewMewDialog(Application.Current?.MainWindow, ex.GetType().Name + ": " + ex.Message,
                        "Use Held Color Failed", MessageBoxButton.OK, MessageBoxImage.Error);
                }
            };
            menu.Items.Add(item);
        }
        return menu;
    }

    internal static void append_held_color_menu(UndertaleCodeEditor editor, MenuItem edit, Func<bool> current)
    {
        if (!enabled || init_held_colors().Count == 0)
            return;
        var text_editor = editor.DecompiledEditor;
        var menu = make_held_colors_menu(
            color => format_gml_color_literal(color, null),
            replacement =>
            {
                if (text_editor.IsReadOnly || text_editor.Document == null)
                    return false;
                int start = text_editor.SelectionStart;
                int length = text_editor.SelectionLength;
                text_editor.Document.Replace(start, length, replacement);
                text_editor.CaretOffset = Math.Min(text_editor.Document.TextLength, start + replacement.Length);
                text_editor.Focus();
                return true;
            },
            current,
            !text_editor.IsReadOnly);
        edit.Items.Add(menu);
    }

    internal static void append_color_menu(UndertaleCodeEditor editor, ContextMenu menu, MenuItem edit, ColorLiteralTarget target, Func<bool> current, MainWindow mainWindow)
    {
        if (target == null)
            return;
        var text_editor = editor.DecompiledEditor;
        var picker = new MenuItemDark { Header = "Edit Color…", ToolTip = "Change this color?", IsEnabled = !text_editor.IsReadOnly };
        picker.Click += (_, _) =>
        {
            try
            {
                if (!current() || target.Editor.IsReadOnly || !target.is_current())
                {
                    MessageBoxExtensions.ShowMewMewDialog(Window.GetWindow(editor), "The color literal changed before the picker was applied.",
                        "Edit Color", MessageBoxButton.OK, MessageBoxImage.Warning);
                    return;
                }
                Color originalColor = target.Color;
                string rgbStart = $"#{originalColor.R:X2}{originalColor.G:X2}{originalColor.B:X2}";
                if (!NativeSettingsDialogs.show_color_picker(rgbStart, out string selected) || !decode_gml_color(selected, out Color picked))
                    return;
                if (!current() || !target.apply_color_edit(format_gml_color_literal(picked, target.Token)))
                    MessageBoxExtensions.ShowMewMewDialog(Window.GetWindow(editor), "The color literal changed before the picker was applied.",
                        "Edit Color", MessageBoxButton.OK, MessageBoxImage.Warning);
            }
            catch (Exception ex)
            {
                MessageBoxExtensions.ShowMewMewDialog(Window.GetWindow(editor), ex.GetType().Name + ": " + ex.Message,
                    "Edit Color Failed", MessageBoxButton.OK, MessageBoxImage.Error);
            }
        };
        int index = 0;
        for (int i = 0; i < menu.Items.Count; i++)
        {
            if (menu.Items[i] is MenuItem existing)
            {
                string header = existing.Header?.ToString();
                if (header == "Cut" || header == "Copy")
                {
                    index = i;
                    break;
                }
                index = i + 1;
            }
        }
        menu.Items.Insert(Math.Min(index, menu.Items.Count), picker);
        if (enabled)
        {
            var hold = new MenuItemDark
            {
                Header = "Hold Color",
                Icon = color_swatch_icon(target.Color),
                ToolTip = "Save this color to Held Colors."
            };
            hold.Click += (_, _) =>
            {
                hold_color(target.Color);
                mainWindow.show_held_colors();
            };
            menu.Items.Insert(Math.Min(index + 1, menu.Items.Count), hold);
            if (init_held_colors().Count > 0)
            {
                var useHeld = make_held_colors_menu(
                    color => format_gml_color_literal(color, target.Token),
                    replacement =>
                    {
                        if (!target.apply_color_edit(replacement))
                        {
                            MessageBoxExtensions.ShowMewMewDialog(Window.GetWindow(editor), "Unable to locate the original color.",
                                "Use Held Color", MessageBoxButton.OK, MessageBoxImage.Warning);
                            return false;
                        }
                        return true;
                    },
                    current,
                    !target.Editor.IsReadOnly);
                menu.Items.Insert(Math.Min(index + 2, menu.Items.Count), useHeld);
            }
        }
        var convert = new MenuItemDark { Header = "Convert color to…" };
        foreach (var conversion in make_color_convs(target.Color))
        {
            string replacement = conversion.Replacement;
            var item = new MenuItemDark
            {
                Header = conversion.Label,
                IsCheckable = true,
                IsChecked = string.Equals(target.Token, replacement, StringComparison.OrdinalIgnoreCase)
            };
            item.IsEnabled = !target.Editor.IsReadOnly && !item.IsChecked;
            item.Click += (_, _) =>
            {
                try
                {
                    if (!current() || !target.apply_color_edit(replacement))
                        MessageBoxExtensions.ShowMewMewDialog(Window.GetWindow(editor), "Unable to locate the original color.",
                            "Convert Color", MessageBoxButton.OK, MessageBoxImage.Warning);
                }
                catch (Exception ex)
                {
                    MessageBoxExtensions.ShowMewMewDialog(Window.GetWindow(editor), ex.GetType().Name + ": " + ex.Message,
                        "Convert Color Failed", MessageBoxButton.OK, MessageBoxImage.Error);
                }
            };
            convert.Items.Add(item);
        }
        edit.Items.Add(convert);
    }

    internal static bool get_color_lit_at(TextDocument document, int offset, out string token, out int start, out Color color)
    {
        token = null;
        start = -1;
        color = Colors.Transparent;
        if (document == null || document.TextLength == 0)
            return false;

        int probe = Math.Max(0, Math.Min(offset, document.TextLength - 1));
        int lineNumber;
        try
        {
            lineNumber = document.GetLineByOffset(probe).LineNumber;
        }
        catch
        {
            return false;
        }
        var line = document.GetLineByNumber(lineNumber);
        string lineText = document.GetText(line.Offset, line.Length);

        bool ContainsProbe(int absolute, int length)
        {
            int absoluteEnd = absolute + length;
            if (probe >= absolute && probe < absoluteEnd)
                return true;
            return probe > 0 && probe - 1 >= absolute && probe - 1 < absoluteEnd;
        }

        foreach (Match match in Regex.Matches(lineText, @"(?<![A-Za-z0-9_])(?:#[0-9A-Fa-f]{6}|\$[0-9A-Fa-f]{6})(?![0-9A-Fa-f])"))
        {
            int absolute = line.Offset + match.Index;
            if (!ContainsProbe(absolute, match.Length))
                continue;
            if (is_inside_string_or_comment(document.Text, absolute))
                return false;

            string value = match.Value;
            if (!decode_gml_color(value, out color))
                return false;
            token = value;
            start = absolute;
            return true;
        }

        foreach (Match match in Regex.Matches(lineText,
                     @"(?<![A-Za-z0-9_])(?:make_color_rgb|make_colour_rgb)\s*\(\s*(\d{1,3})\s*,\s*(\d{1,3})\s*,\s*(\d{1,3})\s*\)",
                     RegexOptions.IgnoreCase))
        {
            int absolute = line.Offset + match.Index;
            if (!ContainsProbe(absolute, match.Length))
                continue;
            if (is_inside_string_or_comment(document.Text, absolute))
                return false;
            if (!int.TryParse(match.Groups[1].Value, out int r) || !int.TryParse(match.Groups[2].Value, out int g) || !int.TryParse(match.Groups[3].Value, out int b) ||
                r < 0 || r > 255 || g < 0 || g > 255 || b < 0 || b > 255)
                return false;
            token = match.Value;
            start = absolute;
            color = Color.FromRgb((byte)r, (byte)g, (byte)b);
            return true;
        }

        foreach (Match match in Regex.Matches(lineText, @"(?<![A-Za-z0-9_])c_[A-Za-z0-9_]+(?![A-Za-z0-9_])"))
        {
            int absolute = line.Offset + match.Index;
            if (!ContainsProbe(absolute, match.Length))
                continue;
            if (is_inside_string_or_comment(document.Text, absolute))
                return false;
            if (!get_named_color_val(match.Value, out int packed))
                return false;
            uint raw = unchecked((uint)packed);
            token = match.Value;
            start = absolute;
            color = Color.FromRgb(
                (byte)(raw & 0xff),
                (byte)((raw >> 8) & 0xff),
                (byte)((raw >> 16) & 0xff));
            return true;
        }

        return false;
    }

    internal static bool decode_gml_color(string token, out Color color)
    {
        color = Colors.Transparent;
        if (string.IsNullOrWhiteSpace(token) || token.Length != 7)
            return false;
        try
        {
            byte a = Convert.ToByte(token.Substring(1, 2), 16);
            byte b = Convert.ToByte(token.Substring(3, 2), 16);
            byte c = Convert.ToByte(token.Substring(5, 2), 16);
            if (token[0] == '#')
            {
                color = Color.FromRgb(a, b, c);
                return true;
            }
            if (token[0] == '$')
            {
                color = Color.FromRgb(c, b, a);
                return true;
            }
        }
        catch
        {
        }
        return false;
    }

    internal static string format_gml_color_literal(Color color, string originalToken)
    {
        string numeric = GmlPackedColorLiteral.format_like(pack_gml_color(color), originalToken);
        if (numeric != null)
            return numeric;
        bool lower = !string.IsNullOrEmpty(originalToken) && originalToken.Any(ch => ch >= 'a' && ch <= 'f');
        string result;
        if (!string.IsNullOrEmpty(originalToken) && originalToken.StartsWith("make_color_rgb", StringComparison.OrdinalIgnoreCase))
            return $"make_color_rgb({color.R}, {color.G}, {color.B})";
        if (!string.IsNullOrEmpty(originalToken) && originalToken.StartsWith("make_colour_rgb", StringComparison.OrdinalIgnoreCase))
            return $"make_colour_rgb({color.R}, {color.G}, {color.B})";
        if (!string.IsNullOrEmpty(originalToken) && originalToken[0] == '$')
            result = $"${color.B:X2}{color.G:X2}{color.R:X2}";
        else
            result = $"#{color.R:X2}{color.G:X2}{color.B:X2}";
        return lower ? result.ToLowerInvariant() : result;
    }

    internal static int pack_gml_color(Color color) => color.R | (color.G << 8) | (color.B << 16);

    private static IEnumerable<string> get_exact_named_gml_colors(Color color)
    {
        int packed = pack_gml_color(color);
        string[] names =
        {
            "c_aqua", "c_black", "c_blue", "c_dkgray", "c_dkgrey", "c_fuchsia",
            "c_gray", "c_grey", "c_green", "c_lime", "c_ltgray", "c_ltgrey",
            "c_maroon", "c_navy", "c_olive", "c_orange", "c_purple", "c_red",
            "c_silver", "c_teal", "c_white", "c_yellow"
        };
        foreach (string name in names)
            if (get_named_color_val(name, out int value) && value == packed)
                yield return name;
    }

    internal static IEnumerable<(string Label, string Replacement)> make_color_convs(Color color)
    {
        string hash = $"#{color.R:X2}{color.G:X2}{color.B:X2}";
        string dollar = $"${color.B:X2}{color.G:X2}{color.R:X2}";
        string rgb = $"make_color_rgb({color.R}, {color.G}, {color.B})";
        int packedValue = pack_gml_color(color);
        string packed = packedValue.ToString(CultureInfo.InvariantCulture);
        string hex = GmlPackedColorLiteral.format_hex(packedValue);

        yield return ($"{hash}  (#RRGGBB)", hash);
        yield return ($"{dollar}  ($BBGGRR)", dollar);
        yield return (rgb, rgb);
        yield return ($"{hex}  (color)", hex);
        yield return ($"{packed}  (packed decimal)", packed);
        foreach (string name in get_exact_named_gml_colors(color))
            yield return (name, name);
    }

    internal sealed class ColorLiteralTarget
    {
        public readonly ICSharpCode.AvalonEdit.TextEditor Editor;
        public readonly TextDocument Document;
        public readonly string Token;
        public readonly int Start;
        public readonly Color Color;
        private readonly object version;

        public ColorLiteralTarget(ICSharpCode.AvalonEdit.TextEditor editor, string token, int start, Color color)
        {
            Editor = editor;
            Document = editor.Document;
            Token = token;
            Start = start;
            Color = color;
            version = Document.Version;
        }

        public bool is_current()
        {
            return ReferenceEquals(Editor.Document, Document) &&
                   ReferenceEquals(Document.Version, version) &&
                   !string.IsNullOrEmpty(Token) && Start >= 0 &&
                   Start <= Document.TextLength - Token.Length &&
                   string.Equals(Document.GetText(Start, Token.Length), Token, StringComparison.Ordinal);
        }

        public bool apply_color_edit(string replacement)
        {
            if (Editor.IsReadOnly || !is_current())
                return false;
            Document.Replace(Start, Token.Length, replacement);
            Editor.CaretOffset = Math.Min(Document.TextLength, Start + replacement.Length);
            Editor.Focus();
            return true;
        }
    }

    internal static bool get_named_color_val(string identifier, out int compiledValue)
    {
        compiledValue = 0;
        switch (identifier)
        {
            case "c_aqua":
                compiledValue = 16776960;
                return true;
            case "c_black":
                compiledValue = 0;
                return true;
            case "c_blue":
                compiledValue = 16711680;
                return true;
            case "c_dkgray":
            case "c_dkgrey":
                compiledValue = 4210752;
                return true;
            case "c_fuchsia":
                compiledValue = 16711935;
                return true;
            case "c_gray":
            case "c_grey":
                compiledValue = 8421504;
                return true;
            case "c_green":
                compiledValue = 32768;
                return true;
            case "c_lime":
                compiledValue = 65280;
                return true;
            case "c_ltgray":
            case "c_ltgrey":
                compiledValue = 12632256;
                return true;
            case "c_maroon":
                compiledValue = 128;
                return true;
            case "c_navy":
                compiledValue = 8388608;
                return true;
            case "c_olive":
                compiledValue = 32896;
                return true;
            case "c_orange":
                compiledValue = 4235519;
                return true;
            case "c_purple":
                compiledValue = 8388736;
                return true;
            case "c_red":
                compiledValue = 255;
                return true;
            case "c_silver":
                compiledValue = 12632256;
                return true;
            case "c_teal":
                compiledValue = 8421376;
                return true;
            case "c_white":
                compiledValue = 16777215;
                return true;
            case "c_yellow":
                compiledValue = 65535;
                return true;
            default:
                return false;
        }
    }

    internal static bool is_inside_string_or_comment(string text, int offset)
    {
        if (string.IsNullOrEmpty(text) || offset < 0)
            return false;
        bool line = false, block = false, escaped = false;
        char quote = '\0';
        for (int i = 0; i <= offset && i < text.Length; i++)
        {
            char c = text[i];
            char next = i + 1 < text.Length ? text[i + 1] : '\0';
            if (line)
            {
                if (c == '\r' || c == '\n')
                    line = false;
                continue;
            }
            if (block)
            {
                if (c == '*' && next == '/')
                {
                    block = false;
                    i++;
                }
                continue;
            }
            if (quote != '\0')
            {
                if (escaped)
                    escaped = false;
                else if (c == '\\')
                    escaped = true;
                else if (c == quote)
                    quote = '\0';
                continue;
            }
            if (c == '/' && next == '/')
            {
                line = true;
                i++;
                continue;
            }
            if (c == '/' && next == '*')
            {
                block = true;
                i++;
                continue;
            }
            if (c == '"' || c == '\'')
                quote = c;
        }
        return line || block || quote != '\0';
    }

    internal sealed class held_colors_panel : DockPanel
    {
        private readonly MainWindow owner;
        private readonly StackPanel list;
        private readonly ButtonDark clear_button;
        private readonly TextBlock empty_text;

        internal held_colors_panel(MainWindow owner)
        {
            this.owner = owner;
            LastChildFill = true;

            var bar = new DockPanel { Margin = new Thickness(6, 6, 6, 4) };
            var add = new ButtonDark { Content = "Add…", MinWidth = 56, Margin = new Thickness(0, 0, 4, 0) };
            clear_button = new ButtonDark { Content = "Clear", MinWidth = 56 };
            add.Click += (_, _) => add_color();
            clear_button.Click += (_, _) => clear_held_colors();
            SetDock(add, Dock.Left);
            SetDock(clear_button, Dock.Left);
            bar.Children.Add(add);
            bar.Children.Add(clear_button);
            bar.Children.Add(new FrameworkElement());
            SetDock(bar, Dock.Top);
            Children.Add(bar);

            empty_text = new TextBlock
            {
                Text = "No held colors yet.\nRight-click a color in code and choose Hold Color.",
                TextWrapping = TextWrapping.Wrap,
                Opacity = 0.72,
                Margin = new Thickness(8)
            };
            list = new StackPanel { Margin = new Thickness(6, 2, 6, 6) };
            var container = new StackPanel();
            container.Children.Add(empty_text);
            container.Children.Add(list);
            Children.Add(new ScrollViewer
            {
                VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
                HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled,
                Content = container
            });

            Loaded += (_, _) =>
            {
                held_colors_changed -= refresh;
                held_colors_changed += refresh;
                refresh();
            };
            Unloaded += (_, _) => held_colors_changed -= refresh;
            refresh();
        }

        private void add_color()
        {
            if (NativeSettingsDialogs.show_color_picker("#FFFFFF", out string picked) &&
                uint.TryParse(picked.TrimStart('#'), NumberStyles.HexNumber, CultureInfo.InvariantCulture, out uint rgb))
            {
                hold_color(Color.FromRgb(
                    (byte)((rgb >> 16) & 0xFF),
                    (byte)((rgb >> 8) & 0xFF),
                    (byte)(rgb & 0xFF)));
            }
        }

        private void insert_color(string hex)
        {
            var editor = owner?.DataEditor is UndertaleCodeEditor direct
                ? direct
                : owner != null ? MainWindow.FindVisualChild<UndertaleCodeEditor>(owner.DataEditor) : null;
            var textEditor = editor?.DecompiledEditor;
            if (textEditor == null || textEditor.IsReadOnly || textEditor.Document == null)
                return;
            int start = textEditor.SelectionStart;
            int length = textEditor.SelectionLength;
            textEditor.Document.Replace(start, length, hex);
            textEditor.CaretOffset = Math.Min(textEditor.Document.TextLength, start + hex.Length);
            textEditor.Focus();
        }

        private void refresh()
        {
            if (!Dispatcher.CheckAccess())
            {
                Dispatcher.BeginInvoke(refresh);
                return;
            }
            var palette = NativeTheme.current(Settings.Instance);
            var colors = get_held_colors();
            list.Children.Clear();
            empty_text.Visibility = colors.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
            clear_button.IsEnabled = colors.Count > 0;
            foreach (Color color in colors)
            {
                string hex = $"#{color.R:X2}{color.G:X2}{color.B:X2}";
                var row = new DockPanel { Margin = new Thickness(0, 0, 0, 4) };
                var swatchBrush = new SolidColorBrush(color);
                if (swatchBrush.CanFreeze)
                    swatchBrush.Freeze();
                var swatch = new Border
                {
                    Width = 26,
                    Height = 20,
                    Background = swatchBrush,
                    BorderBrush = new SolidColorBrush(palette.Border),
                    BorderThickness = new Thickness(1),
                    CornerRadius = new CornerRadius(2),
                    Margin = new Thickness(0, 0, 6, 0),
                    VerticalAlignment = VerticalAlignment.Center
                };
                SetDock(swatch, Dock.Left);
                row.Children.Add(swatch);

                var remove = new ButtonDark { Content = "×", MinWidth = 24, Margin = new Thickness(3, 0, 0, 0), ToolTip = "Remove" };
                var copy = new ButtonDark { Content = "Copy", MinWidth = 42, Margin = new Thickness(3, 0, 0, 0) };
                var insert = new ButtonDark { Content = "Insert", MinWidth = 44, Margin = new Thickness(3, 0, 0, 0) };
                Color captured = color;
                remove.Click += (_, _) => remove_held_color(captured);
                copy.Click += (_, _) =>
                {
                    try { Clipboard.SetText(hex); }
                    catch (Exception ex) { error_log.Report(nameof(held_colors_panel) + ": ", ex); }
                };
                insert.Click += (_, _) => insert_color(hex);
                SetDock(remove, Dock.Right);
                SetDock(copy, Dock.Right);
                SetDock(insert, Dock.Right);
                row.Children.Add(remove);
                row.Children.Add(copy);
                row.Children.Add(insert);

                row.Children.Add(new TextBlock
                {
                    Text = hex,
                    FontFamily = new FontFamily("Consolas"),
                    VerticalAlignment = VerticalAlignment.Center,
                    Foreground = new SolidColorBrush(palette.Text)
                });
                list.Children.Add(row);
            }
        }
    }
}
