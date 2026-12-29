using System;
using System.Collections.Generic;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Threading;
using ICSharpCode.AvalonEdit;
using ICSharpCode.AvalonEdit.Document;
using UndertaleModLib;
using UndertaleModLib.Compiler;
using UndertaleModLib.Models;

namespace UndertaleModTool;

public partial class UndertaleCodeEditor
{
    private Popup feather_tooltip;
    private DispatcherTimer feather_hover_close_timer;

    private sealed class HoverInfo
    {
        public UndertaleSprite Sprite;
        public int SpriteFrame;
        public bool ShowSpriteFrame;
        public double SpritePreviewScale = 1.0;
        public UndertaleSprite SecondarySprite;
        public int SecondarySpriteFrame;
        public bool ShowSecondarySpriteFrame;
        public double SecondarySpritePreviewScale = 1.0;
        public UndertaleSprite TertiarySprite;
        public int TertiarySpriteFrame;
        public string Header;
        public string Kind;
        public string AccentHex;
        public string AccentToken;
        public bool IsGlobalVariable;
        public string Description;
        public string Arguments;
        public string RangeInfo;
        public List<HashSet<string>> RangeLineParameters;
        public string AssetInfo;
        public string Text;
        public Color? SwatchColor;
        public string SwatchLabel;
        public Color? SecondarySwatchColor;
        public string SecondarySwatchLabel;
        public List<(Color Color, string Label)> InitializerSwatches;
    }

    internal void attach_preview_hover(TextEditor preview_editor)
    {
        if (preview_editor?.TextArea?.TextView == null)
            return;
        preview_editor.TextArea.TextView.MouseHover += (_, e) => show_feather_hover(e, preview_editor);
        preview_editor.TextArea.TextView.MouseHoverStopped += (_, _) => schedule_close_feather_hover();
        preview_editor.PreviewMouseWheel += (_, e) =>
        {
            if (Keyboard.Modifiers == ModifierKeys.Shift && adjust_hover_speed(Math.Sign(e.Delta)))
                e.Handled = true;
        };
    }

    private void attach_feather_hover()
    {
        var editor = DecompiledEditor;
        editor.TextArea.TextView.MouseHover += (_, e) => show_feather_hover(e);
        editor.TextArea.TextView.MouseHoverStopped += (_, _) => schedule_close_feather_hover();
        editor.PreviewMouseWheel += (_, e) =>
        {
            if (Keyboard.Modifiers == ModifierKeys.Shift && adjust_hover_speed(Math.Sign(e.Delta)))
                e.Handled = true;
        };
        editor.PreviewTextInput += (_, e) =>
        {
            if (!editor.IsKeyboardFocusWithin || (Keyboard.Modifiers & (ModifierKeys.Control | ModifierKeys.Alt | ModifierKeys.Windows)) != 0)
                return;
            int direction = e.Text == "+" ? 1 : e.Text == "-" ? -1 : 0;
            if (adjust_hover_speed(direction))
                e.Handled = true;
        };
        editor.TextArea.TextView.ScrollOffsetChanged += (_, _) => close_feather_hover();
        editor.TextChanged += (_, _) => close_feather_hover();
        editor.DocumentChanged += (_, _) => close_feather_hover();
        editor.DataContextChanged += (_, _) => close_feather_hover();
        editor.PreviewMouseDown += async (_, e) =>
        {
            close_feather_hover();
            if (e.Handled)
                return;
            if (e.ChangedButton == MouseButton.Middle && Keyboard.Modifiers == ModifierKeys.Control)
            {
                double defaultSize = Settings.Instance.CodeEditorFontSize > 0 ? Settings.Instance.CodeEditorFontSize : 14;
                ZoomFontSize = defaultSize;
                LastZoomFontSize = defaultSize;
                if (DecompiledEditor != null)
                    DecompiledEditor.FontSize = defaultSize;
                if (DisassemblyEditor != null)
                    DisassemblyEditor.FontSize = defaultSize;
                e.Handled = true;
                return;
            }
            bool altInspectorClick = e.ChangedButton == MouseButton.Left && Keyboard.Modifiers == ModifierKeys.Alt;
            if (e.ChangedButton != MouseButton.Middle && !altInspectorClick)
                return;
            var data = mainWindow.Data;
            var code = CurrentDecompiled;
            if (data == null || code == null || !ReferenceEquals(DataContext, code) || editor.Document == null)
                return;
            try
            {
                string source = editor.Document.Text;
                var view = editor.TextArea.TextView;
                var pos = view.GetPositionFloor(e.GetPosition(view) + view.ScrollOffset);
                if (!pos.HasValue)
                    return;
                int offset = editor.Document.GetOffset(pos.Value.Location);
                if (offset < 0 || offset >= source.Length || is_inside_string_or_comment(source, offset))
                    return;
                string identifier = NativeIdentifierScope.identifier_at(source, offset);
                if (string.IsNullOrEmpty(identifier) || !(char.IsLetter(identifier[0]) || identifier[0] == '_'))
                    return;
                if (!mainWindow.has_uncompiled_code)
                {
                    if (!altInspectorClick && mainWindow.can_read_editor_metadata && FeatherFunctionDocs.open_manual(data, identifier))
                        e.Handled = true;
                    if (!altInspectorClick)
                        return;
                }

                var line = view.GetVisualLine(pos.Value.Line);
                var target = line?.Elements.OfType<ClickVisualLineText>().FirstOrDefault(element =>
                    offset >= line.StartOffset + element.RelativeTextOffset &&
                    offset < line.StartOffset + element.RelativeTextOffset + element.DocumentLength)?.navigation_target;
                var origin = DataContext;
                e.Handled = true;
                if (mainWindow.has_uncompiled_code &&
                    !await mainWindow.finish_compile(data, () => IsLoaded && ReferenceEquals(DataContext, origin)))
                    return;
                if (!altInspectorClick && FeatherFunctionDocs.open_manual(data, identifier))
                    return;
                if (target == null && get_live_feather_src(data, code, out string live))
                {
                    var cache = mainWindow.feather_resources;
                    cache.init(data);
                    var symbols = GmlSourceSymbols.analyze(source);
                    if (GmlSourceSymbols.binding_at(symbols, identifier, offset) == GmlSourceSymbols.SourceBindingKind.None)
                    {
                        cache.ResourceObjectCache.TryGetValue(identifier, out target);
                        if (target == null && data.GlobalFunctions?.TryGetFunction(identifier, out Underanalyzer.IGMFunction function) == true)
                            target = data.Code?.FirstOrDefault(item => item?.Name?.Content == function.Name.Content);
                    }
                }
                if (target != null)
                    await mainWindow.open_reference(data, this, target, true, respect_inspector: true);
            }
            catch (Exception error)
            {
                error_log.Report(nameof(attach_feather_hover) + ": ", error);
            }
        };
        editor.PreviewKeyDown += (_, e) =>
        {
            if (e.Handled || !editor.IsKeyboardFocusWithin || (Keyboard.Modifiers & (ModifierKeys.Control | ModifierKeys.Alt | ModifierKeys.Windows)) != 0)
                return;
            bool shift = (Keyboard.Modifiers & ModifierKeys.Shift) != 0;
            int direction = e.Key == Key.Add || (e.Key == Key.OemPlus && shift) ? 1 :
                e.Key == Key.Subtract || (e.Key == Key.OemMinus && !shift) ? -1 : 0;
            if (adjust_hover_speed(direction))
                e.Handled = true;
        };
        editor.Loaded += (_, _) =>
        {
            FlagDescriptionMetadata.Changed -= close_feather_hover;
            FlagDescriptionMetadata.Changed += close_feather_hover;
        };
        editor.Unloaded += (_, _) =>
        {
            FlagDescriptionMetadata.Changed -= close_feather_hover;
            close_feather_hover();
        };
    }

    private void schedule_close_feather_hover()
    {
        if (feather_tooltip == null)
            return;
        if (feather_tooltip.IsMouseOver)
            return;
        if (feather_hover_close_timer == null)
        {
            feather_hover_close_timer = new DispatcherTimer(DispatcherPriority.Background, Dispatcher)
            {
                Interval = TimeSpan.FromMilliseconds(180)
            };
            feather_hover_close_timer.Tick += (_, _) =>
            {
                feather_hover_close_timer.Stop();
                if (feather_tooltip?.IsMouseOver == true)
                    return;
                close_feather_hover();
            };
        }
        feather_hover_close_timer.Stop();
        feather_hover_close_timer.Start();
    }

    private void open_feather_popup(TextEditor editor, UIElement content)
    {
        var popup = new Popup
        {
            Child = content,
            PlacementTarget = editor,
            Placement = PlacementMode.Mouse,
            AllowsTransparency = true,
            PopupAnimation = SystemParameters.ToolTipPopupAnimation,
            StaysOpen = true
        };
        popup.MouseEnter += (_, _) => feather_hover_close_timer?.Stop();
        popup.MouseLeave += (_, _) =>
        {
            if (ReferenceEquals(feather_tooltip, popup))
                schedule_close_feather_hover();
        };
        popup.IsOpen = true;
        feather_tooltip = popup;
    }

    private void close_feather_hover()
    {
        feather_hover_close_timer?.Stop();
        refresh_hover_sprite_speed = null;
        if (feather_tooltip == null)
            return;
        feather_tooltip.IsOpen = false;
        feather_tooltip = null;
    }

    private void show_feather_hover(MouseEventArgs e, TextEditor target_editor = null)
    {
        close_feather_hover();
        bool preview = target_editor != null;
        var editor = target_editor ?? DecompiledEditor;
        var data = displayed_data;
        if (feather_completion?.IsVisible == true || !editor.IsLoaded || (!preview && editor.IsReadOnly) || !mainWindow.can_read_editor_metadata || data == null ||
            !ReferenceEquals(mainWindow.Data, data) || !ReferenceEquals(CurrentDecompiled, DataContext))
            return;
        try
        {
            var view = editor.TextArea.TextView;
            var pos = view.GetPositionFloor(e.GetPosition(view) + view.ScrollOffset);
            if (!pos.HasValue || editor.Document == null)
                return;
            int offset = editor.Document.GetOffset(pos.Value.Location);
            var diagnostic = preview ? null : feather_diagnostics?.diagnostic_at(offset);
            if (diagnostic != null)
            {
                var palette = NativeTheme.current(Settings.Instance);
                var panel = new StackPanel { Margin = new Thickness(9, 7, 9, 7) };
                apply_feather_tooltip_typography(panel);
                panel.Children.Add(new TextBlock
                {
                    Text = diagnostic.Code + ": " + diagnostic.Severity,
                    FontWeight = FontWeights.SemiBold,
                    Foreground = new SolidColorBrush(palette.Text)
                });
                panel.Children.Add(new TextBlock
                {
                    Text = diagnostic.Message,
                    TextWrapping = TextWrapping.Wrap,
                    MaxWidth = 420,
                    Margin = new Thickness(0, 4, 0, 0),
                    Foreground = new SolidColorBrush(GetTooltipBodyColor(palette))
                });
                var border = new Border
                {
                    Child = panel,
                    Background = new SolidColorBrush(palette.Control),
                    BorderBrush = new SolidColorBrush(palette.Border),
                    BorderThickness = new Thickness(1),
                    CornerRadius = new CornerRadius(2)
                };
                open_feather_popup(editor, border);
                e.Handled = true;
                return;
            }

            if (!Settings.Instance.tooltip_hover)
                return;
            make_face_hover(editor, offset, out var dialogue);
            string dialogueMeter = GetDialogueOverflowMeter(editor, offset, out string dialogueMeterHeader);
            if (dialogueMeter != null)
            {
                if (dialogue == null)
                {
                    dialogue = new HoverInfo
                    {
                        Header = dialogueMeterHeader,
                        AccentHex = Settings.Instance.ActiveCodeStringColor,
                        RangeInfo = dialogueMeter
                    };
                }
                else
                    dialogue.RangeInfo = dialogueMeterHeader + "\n" + dialogueMeter;
            }
            var info = dialogue ?? make_lit_color_hover(editor.Document, offset) ??
                make_plot_hover(data, editor.Document, offset) ??
                make_flag_hover(editor.Document, offset) ??
                make_packed_color_hover(data, editor.Document, offset);
            if (info?.SwatchColor.HasValue == true)
                attach_merge_color(editor.Document, offset, info);
            if (info == null)
                make_item_hover(editor.Document, offset, data, CurrentDecompiled?.Name?.Content, out info);
            if (info == null)
            {
                string hoveredSource = editor.Document.Text;
                if (get_global_at(hoveredSource, offset, out string globalName))
                {
                    if (is_special_flag_array_global(globalName))
                        return;
                    info = global_hover(data, globalName);
                }
                else
                    info = make_ident_hover(data, hoveredSource, offset);
            }
            if (!preview && info == null && gmlive_dim_transformer?.is_dimmed_at(offset) == true)
                info = new HoverInfo
                {
                    Text = "GMLive code\nThis code was added during a Live Playtest. It hasn't been saved yet.",
                    AccentHex = Settings.Instance.ActiveCodeIdentifierColor
                };
            if (info == null)
                return;
            open_feather_popup(editor, make_tooltip(info));
            e.Handled = true;
        }
        catch (Exception error)
        {
            error_log.Report(nameof(show_feather_hover) + ": ", error);
            close_feather_hover();
        }
    }

    private static Color GetTooltipBodyColor(NativeTheme.Palette palette)
    {
        var settings = Settings.Instance;
        if (settings.Theme != "Custom")
            return palette.Text;
        return settings.ThemeTooltipTextMode switch
        {
            "Dim" => palette.GrayText,
            "Custom" => NativeTheme.color(settings.ThemeTooltipTextColor, $"#{palette.Text.R:X2}{palette.Text.G:X2}{palette.Text.B:X2}"),
            _ => palette.Text
        };
    }

    private static void ApplyFeatherToolTipChrome(ToolTip tip)
    {
        if (tip == null)
            return;

        tip.OverridesDefaultStyle = true;
        tip.Padding = new Thickness(0);
        tip.BorderThickness = new Thickness(0);
        tip.BorderBrush = Brushes.Transparent;
        tip.Background = Brushes.Transparent;

        var template = new ControlTemplate(typeof(ToolTip));
        var presenter = new FrameworkElementFactory(typeof(ContentPresenter));
        presenter.SetValue(ContentPresenter.ContentSourceProperty, "Content");
        presenter.SetValue(ContentPresenter.SnapsToDevicePixelsProperty, true);
        template.VisualTree = presenter;
        tip.Template = template;
    }

    private static FrameworkElement make_color_swatch(Color color, string label,
        NativeTheme.Palette palette, double topMargin)
    {
        var row = new StackPanel
        {
            Orientation = Orientation.Horizontal,
            Margin = new Thickness(0, topMargin, 0, 0)
        };
        row.Children.Add(new Border
        {
            Width = 42,
            Height = 22,
            Background = new SolidColorBrush(color),
            BorderBrush = Brushes.Gray,
            BorderThickness = new Thickness(1),
            CornerRadius = new CornerRadius(2)
        });
        if (!string.IsNullOrWhiteSpace(label))
            row.Children.Add(new TextBlock
            {
                Text = label,
                Margin = new Thickness(8, 2, 0, 0),
                FontFamily = new FontFamily("Consolas")
            });
        return row;
    }

    private static void apply_feather_tooltip_typography(FrameworkElement content)
    {
        content.SetResourceReference(System.Windows.Documents.TextElement.FontFamilyProperty, "MewMewWindowFontFamily");
        content.SetResourceReference(System.Windows.Documents.TextElement.FontSizeProperty, "MewMewWindowFontSize");
    }

    private FrameworkElement make_tooltip(HoverInfo info)
    {
        var palette = NativeTheme.current(Settings.Instance);
        var stack = new StackPanel
        {
            Margin = new Thickness(8, 6, 8, 6),
            MaxWidth = 620
        };
        apply_feather_tooltip_typography(stack);
        System.Windows.Documents.TextElement.SetForeground(stack, new SolidColorBrush(GetTooltipBodyColor(palette)));

        Color accentColor = NativeTheme.color(info.AccentHex, $"#{palette.Highlight.R:X2}{palette.Highlight.G:X2}{palette.Highlight.B:X2}");
        var accentBrush = new SolidColorBrush(accentColor);
        if (accentBrush.CanFreeze)
            accentBrush.Freeze();

        if (!string.IsNullOrWhiteSpace(info.Header))
        {
            var headerText = new TextBlock
            {
                FontFamily = new FontFamily("Consolas"),
                FontWeight = FontWeights.SemiBold,
                Foreground = new SolidColorBrush(palette.Text),
                TextWrapping = TextWrapping.Wrap
            };
            if (info.IsGlobalVariable && info.Header.StartsWith("global.", StringComparison.Ordinal))
            {
                headerText.Inlines.Add(new System.Windows.Documents.Run("global")
                {
                    Foreground = new SolidColorBrush(NativeTheme.color((NativeTheme.editor_color(Settings.Instance, "#FF8080", "#7F4C4C", "#8BE9FD")), "#FF8080"))
                });
                headerText.Inlines.Add(new System.Windows.Documents.Run(info.Header.Substring(6))
                {
                    Foreground = accentBrush
                });
            }
            else if (!string.IsNullOrWhiteSpace(info.AccentToken) && info.Header.StartsWith(info.AccentToken, StringComparison.Ordinal))
            {
                headerText.Inlines.Add(new System.Windows.Documents.Run(info.AccentToken) { Foreground = accentBrush });
                string suffix = info.Header.Substring(info.AccentToken.Length);
                if (suffix.StartsWith("(", StringComparison.Ordinal))
                    colorize_tooltip_lines(headerText, suffix, palette, new[] { extract_signature_params(suffix) });
                else
                    headerText.Inlines.Add(new System.Windows.Documents.Run(suffix) { Foreground = new SolidColorBrush(palette.Text) });
            }
            else
            {
                headerText.Text = info.Header;
                headerText.Foreground = accentBrush;
            }
            stack.Children.Add(headerText);
            if (!string.IsNullOrWhiteSpace(info.Kind))
            {
                stack.Children.Add(new TextBlock
                {
                    Text = info.Kind,
                    Margin = new Thickness(0, 3, 0, 0),
                });
            }
            if (info.IsGlobalVariable && !string.IsNullOrWhiteSpace(info.Description))
            {
                stack.Children.Add(new TextBlock
                {
                    Text = info.Description,
                    MaxWidth = 580,
                    TextWrapping = TextWrapping.Wrap,
                    Margin = new Thickness(0, 3, 0, 0),
                });
            }
            if (!string.IsNullOrWhiteSpace(info.Arguments))
            {
                stack.Children.Add(new TextBlock
                {
                    Text = info.Arguments,
                    Margin = new Thickness(0, 2, 0, 0),
                });
            }
            if (!string.IsNullOrWhiteSpace(info.RangeInfo))
            {
                var rangeBlock = new TextBlock
                {
                    TextWrapping = TextWrapping.Wrap
                };
                if (info.IsGlobalVariable)
                {
                    colorize_tooltip_lines(rangeBlock, info.RangeInfo, palette, info.RangeLineParameters);
                    UIElement scrollContent = rangeBlock;
                    if (info.InitializerSwatches != null && info.InitializerSwatches.Count > 0)
                    {
                        var scrollPanel = new StackPanel();
                        scrollPanel.Children.Add(rangeBlock);
                        double margin = 6;
                        foreach (var swatch in info.InitializerSwatches)
                        {
                            scrollPanel.Children.Add(make_color_swatch(swatch.Color, swatch.Label, palette, margin));
                            margin = 5;
                        }
                        scrollContent = scrollPanel;
                    }
                    stack.Children.Add(new ScrollViewer
                    {
                        VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
                        HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled,
                        MaxHeight = 120,
                        Margin = new Thickness(0, 2, 0, 0),
                        Padding = new Thickness(0, 0, 4, 0),
                        Content = scrollContent
                    });
                }
                else
                {
                    rangeBlock.Margin = new Thickness(0, 2, 0, 0);
                    rangeBlock.Text = info.RangeInfo;
                    stack.Children.Add(rangeBlock);
                }
            }
            if (!string.IsNullOrWhiteSpace(info.AssetInfo))
            {
                stack.Children.Add(new TextBlock
                {
                    Text = info.AssetInfo,
                    Margin = new Thickness(0, 2, 0, 0),
                });
            }
        }
        else if (!string.IsNullOrWhiteSpace(info.Text))
        {
            int newline = info.Text.IndexOf('\n');
            string firstLine = newline >= 0 ? info.Text.Substring(0, newline) : info.Text;
            string remainder = newline >= 0 ? info.Text.Substring(newline + 1) : null;
            var first = new TextBlock
            {
                FontFamily = new FontFamily("Consolas"),
                FontWeight = FontWeights.SemiBold,
                TextWrapping = TextWrapping.Wrap
            };
            if (!string.IsNullOrWhiteSpace(info.AccentToken) && firstLine.StartsWith(info.AccentToken, StringComparison.Ordinal))
            {
                first.Inlines.Add(new System.Windows.Documents.Run(info.AccentToken) { Foreground = accentBrush });
                if (firstLine.Length > info.AccentToken.Length)
                    first.Inlines.Add(new System.Windows.Documents.Run(firstLine.Substring(info.AccentToken.Length)) { Foreground = new SolidColorBrush(palette.Text) });
            }
            else
            {
                first.Text = firstLine;
                first.Foreground = accentBrush;
            }
            stack.Children.Add(first);
            if (!string.IsNullOrEmpty(remainder))
            {
                stack.Children.Add(new TextBlock
                {
                    Text = remainder,
                    Margin = new Thickness(0, 3, 0, 0),
                    TextWrapping = TextWrapping.Wrap
                });
            }
        }

        if (info.SwatchColor.HasValue)
            stack.Children.Add(make_color_swatch(info.SwatchColor.Value, info.SwatchLabel, palette, 6));
        if (info.SecondarySwatchColor.HasValue)
            stack.Children.Add(make_color_swatch(info.SecondarySwatchColor.Value, info.SecondarySwatchLabel, palette, 5));
        if (!info.IsGlobalVariable && info.InitializerSwatches != null)
        {
            double margin = 6;
            foreach (var swatch in info.InitializerSwatches)
            {
                stack.Children.Add(make_color_swatch(swatch.Color, swatch.Label, palette, margin));
                margin = 5;
            }
        }

        if (Settings.Instance.FunctionDescriptions && !info.IsGlobalVariable &&
            !string.IsNullOrWhiteSpace(info.Description))
        {
            stack.Children.Add(new TextBlock
            {
                Text = info.Description,
                Margin = new Thickness(0, 6, 0, 0),
                MaxWidth = 580,
                TextWrapping = TextWrapping.Wrap,
                FontStyle = FontStyles.Normal
            });
        }
        if (Settings.Instance.tooltip_sprite_preview && info.Sprite != null)
        {
            bool showPrimarySpriteName = info.ShowSpriteFrame ||
                !string.Equals(info.Sprite.Name?.Content, info.AccentToken, StringComparison.Ordinal);
            FrameworkElement primaryPreview = make_hover_sprite(info.Sprite, info.SpriteFrame, info.ShowSpriteFrame, info.SpritePreviewScale, showPrimarySpriteName);
            if (primaryPreview != null)
            {
                if (info.SecondarySprite != null)
                {
                    FrameworkElement secondaryPreview = make_hover_sprite(info.SecondarySprite, info.SecondarySpriteFrame, info.ShowSecondarySpriteFrame, info.SecondarySpritePreviewScale);
                    var previewRow = new StackPanel
                    {
                        Orientation = Orientation.Horizontal,
                        Margin = new Thickness(0, 6, 0, 0)
                    };
                    previewRow.Children.Add(primaryPreview);
                    if (secondaryPreview != null)
                    {
                        secondaryPreview.Margin = new Thickness(14, 0, 0, 0);
                        previewRow.Children.Add(secondaryPreview);
                    }
                    if (info.TertiarySprite != null)
                    {
                        FrameworkElement tertiaryPreview = make_hover_sprite(info.TertiarySprite, info.TertiarySpriteFrame, true, info.SpritePreviewScale);
                        if (tertiaryPreview != null)
                        {
                            tertiaryPreview.Margin = new Thickness(14, 0, 0, 0);
                            previewRow.Children.Add(tertiaryPreview);
                        }
                    }
                    stack.Children.Add(previewRow);
                }
                else
                {
                    primaryPreview.Margin = new Thickness(0, 6, 0, 0);
                    stack.Children.Add(primaryPreview);
                }
            }
        }

        return new Border
        {
            Background = new SolidColorBrush(palette.Control),
            BorderBrush = accentBrush,
            BorderThickness = new Thickness(1),
            CornerRadius = new CornerRadius(3),
            Child = stack
        };
    }

    private static bool get_global_init_color(string expression, out Color color)
    {
        if (color_util.decode_gml_color(expression, out color))
            return true;
        if (string.IsNullOrWhiteSpace(expression))
            return false;
        var document = new TextDocument(expression);
        return color_util.get_color_lit_at(document, 0, out string token, out _, out color) &&
            string.Equals(token, expression, StringComparison.Ordinal);
    }

    private static bool is_arg_alias(string word) =>
        word.Length > 3 && word.StartsWith("arg", StringComparison.Ordinal) && word.Skip(3).All(char.IsDigit);

    private static HashSet<string> extract_signature_params(string signature)
    {
        var result = new HashSet<string>(StringComparer.Ordinal);
        if (string.IsNullOrEmpty(signature) || signature[0] != '(')
            return result;
        int depth = 0;
        int start = 1;
        bool in_default = false;
        bool in_str = false;
        char quote = '\0';
        for (int i = 1; i < signature.Length; i++)
        {
            char c = signature[i];
            if (in_str)
            {
                if (c == '\\' && i + 1 < signature.Length) { i++; continue; }
                if (c == quote) in_str = false;
                continue;
            }
            if (c is '"' or '\'')
            {
                in_str = true;
                quote = c;
                continue;
            }
            if (c is '(' or '[' or '{') { depth++; continue; }
            if (c is ')' or ']' or '}')
            {
                if (depth == 0)
                {
                    if (!in_default)
                    {
                        string token = signature.Substring(start, i - start).Trim();
                        if (token.Length > 0 && (char.IsLetter(token[0]) || token[0] == '_') &&
                            token.All(ch => char.IsLetterOrDigit(ch) || ch == '_'))
                            result.Add(token);
                    }
                    break;
                }
                depth--;
                continue;
            }
            if (depth == 0)
            {
                if (c == '=')
                {
                    if (!in_default)
                    {
                        string token = signature.Substring(start, i - start).Trim();
                        if (token.Length > 0 && (char.IsLetter(token[0]) || token[0] == '_') &&
                            token.All(ch => char.IsLetterOrDigit(ch) || ch == '_'))
                            result.Add(token);
                        in_default = true;
                    }
                }
                else if (c == ',')
                {
                    if (!in_default)
                    {
                        string token = signature.Substring(start, i - start).Trim();
                        if (token.Length > 0 && (char.IsLetter(token[0]) || token[0] == '_') &&
                            token.All(ch => char.IsLetterOrDigit(ch) || ch == '_'))
                            result.Add(token);
                    }
                    start = i + 1;
                    in_default = false;
                }
            }
        }
        return result;
    }

    private static void colorize_tooltip_lines(TextBlock target, string text, NativeTheme.Palette palette,
        IReadOnlyList<HashSet<string>> lineParameters = null)
    {
        var main = Application.Current?.MainWindow as MainWindow;
        var data = main?.Data;
        var activeEditor = main?.DataEditor is UndertaleCodeEditor direct
            ? direct
            : main != null ? MainWindow.FindVisualChild<UndertaleCodeEditor>(main.DataEditor) : null;
        var highlighting = activeEditor?.DecompiledEditor?.SyntaxHighlighting;
        var codeFont = activeEditor?.DecompiledEditor?.FontFamily ?? new FontFamily("Consolas");
        var semanticResource = Application.Current?.Resources["MewMewSemanticResource"] as Brush;
        var semanticFunction = Application.Current?.Resources["MewMewSemanticFunction"] as Brush;
        var semanticGlobal = Application.Current?.Resources["MewMewSemanticGlobal"] as Brush;
        var semanticConstant = Application.Current?.Resources["MewMewSemanticConstant"] as Brush;
        var semanticBuiltin = Application.Current?.Resources["MewMewSemanticBuiltin"] as Brush;
        var semanticLocal = Application.Current?.Resources["MewMewSemanticLocal"] as Brush;
        var paramBrush = Settings.Instance.code_arg_alias_style == "BuiltInVariable"
            ? semanticBuiltin
            : semanticLocal;
        var cache = main?.feather_resources;
        if (data != null && cache != null)
            cache.init(data);

        string[] lines = text.Split('\n');
        for (int i = 0; i < lines.Length; i++)
        {
            if (i > 0)
                target.Inlines.Add(new System.Windows.Documents.LineBreak());
            string line = lines[i];
            if (highlighting == null || line.StartsWith("Source: ", StringComparison.Ordinal))
            {
                target.Inlines.Add(new System.Windows.Documents.Run(line));
                continue;
            }
            const string initPrefix = "Initialized as: ";
            string codePart = line;
            if (line.StartsWith(initPrefix, StringComparison.Ordinal))
            {
                target.Inlines.Add(new System.Windows.Documents.Run(initPrefix));
                codePart = line.Substring(initPrefix.Length);
            }
            HashSet<string> lineParams = lineParameters != null && i < lineParameters.Count ? lineParameters[i] : null;
            var doc = new TextDocument(codePart);
            var highlighter = new ICSharpCode.AvalonEdit.Highlighting.DocumentHighlighter(doc, highlighting);
            var highlighted = highlighter.HighlightLine(1);
            var baseBrushes = new Brush[codePart.Length];
            var baseBold = new bool[codePart.Length];
            foreach (var section in highlighted.Sections)
            {
                Brush brush = section.Color?.Foreground?.GetBrush(null);
                bool bold = section.Color?.FontWeight == FontWeights.Bold;
                for (int k = section.Offset; k < section.Offset + section.Length && k < codePart.Length; k++)
                {
                    baseBrushes[k] = brush;
                    baseBold[k] = bold;
                }
            }
            if (data != null)
            {
                string clean = NativeIdentifierScope.strip_strings_and_comments(codePart);
                foreach (System.Text.RegularExpressions.Match match in System.Text.RegularExpressions.Regex.Matches(clean, @"\b[A-Za-z_][A-Za-z0-9_]*\b"))
                {
                    string word = match.Value;
                    int start = match.Index;
                    int end = start + match.Length;
                    int prev = start - 1;
                    while (prev >= 0 && char.IsWhiteSpace(codePart[prev]))
                        prev--;
                    bool isMember = prev >= 0 && codePart[prev] == '.';
                    Brush overrideBrush = null;
                    bool overrideBold = false;
                    if (start >= 7 && codePart.AsSpan(start - 7, 7).SequenceEqual("global.".AsSpan()))
                    {
                        overrideBrush = semanticGlobal;
                    }
                    else if (word != "global")
                    {
                        if (!isMember && lineParams != null && lineParams.Contains(word))
                        {
                            overrideBrush = paramBrush;
                        }
                        else
                        {
                            bool isFunc = (cache != null && cache.BuiltinFunctionArityCache.ContainsKey(word)) ||
                                data.BuiltinList?.Functions?.ContainsKey(word) == true ||
                                data.Scripts?.ByName(word) != null ||
                                data.GlobalFunctions?.TryGetFunction(word, out _) == true;
                            if (isFunc)
                            {
                                overrideBrush = semanticFunction;
                                overrideBold = true;
                            }
                            else if (data.BuiltinList?.Constants?.ContainsKey(word) == true ||
                                     word is "true" or "false" or "self" or "other" or "all" or "noone" or "undefined")
                                overrideBrush = semanticConstant;
                            else if (data.BuiltinList?.GlobalVars?.ContainsKey(word) == true ||
                                     data.BuiltinList?.InstanceVars?.ContainsKey(word) == true ||
                                     data.BuiltinList?.GlobalArrayVars?.ContainsKey(word) == true)
                                overrideBrush = semanticBuiltin;
                            else if (!isMember && is_arg_alias(word))
                                overrideBrush = paramBrush;
                            else if (cache != null && cache.ResourceObjectCache.ContainsKey(word))
                                overrideBrush = semanticResource;
                        }
                    }
                    if (overrideBrush != null)
                    {
                        for (int k = start; k < end && k < codePart.Length; k++)
                        {
                            baseBrushes[k] = overrideBrush;
                            baseBold[k] = overrideBold;
                        }
                    }
                }
            }
            var rbSettings = Settings.Instance;
            if (rbSettings.RainbowBrackets || rbSettings.RainbowTernaries)
            {
                var rainbowColors = GmlRainbow.color_map(codePart, rbSettings.RainbowBrackets,
                    rbSettings.RainbowBracketMode == "CurlyOnly", rbSettings.RainbowTernaries);
                if (rainbowColors.Count > 0)
                {
                    var rbPalette = new Brush[]
                    {
                        NativeTheme.brush(NativeTheme.color(rbSettings.ActiveRainbowBracketColor1, "#FFD75F")),
                        NativeTheme.brush(NativeTheme.color(rbSettings.ActiveRainbowBracketColor2, "#FF6FD8")),
                        NativeTheme.brush(NativeTheme.color(rbSettings.ActiveRainbowBracketColor3, "#5FD7FF")),
                        NativeTheme.brush(NativeTheme.color(rbSettings.ActiveRainbowBracketColor4, "#AF87FF"))
                    };
                    var curlyBrush = NativeTheme.brush(NativeTheme.color(rbSettings.ActiveRainbowCurlyOnlyColor, "#FFD75F"));
                    foreach (var symbol in rainbowColors)
                    {
                        if (symbol.Offset >= 0 && symbol.Offset < codePart.Length)
                        {
                            baseBrushes[symbol.Offset] = symbol.CurlyOnly ? curlyBrush : rbPalette[symbol.Depth % rbPalette.Length];
                            baseBold[symbol.Offset] = false;
                        }
                    }
                }
            }
            int runStart = 0;
            while (runStart < codePart.Length)
            {
                Brush brush = baseBrushes[runStart];
                bool bold = baseBold[runStart];
                int runEnd = runStart + 1;
                while (runEnd < codePart.Length && ReferenceEquals(baseBrushes[runEnd], brush) && baseBold[runEnd] == bold)
                    runEnd++;
                var run = new System.Windows.Documents.Run(codePart.Substring(runStart, runEnd - runStart))
                {
                    FontFamily = codeFont
                };
                if (brush != null)
                    run.Foreground = brush;
                if (bold)
                    run.FontWeight = FontWeights.Bold;
                target.Inlines.Add(run);
                runStart = runEnd;
            }
        }
    }

    private static HoverInfo global_hover(UndertaleData data, string name)
    {
        var lookup = GlobalVariableDescriptionMetadata.lookup(data, name);
        if (lookup == null)
            return null;
        string description = lookup.Description;

        string fullName = "global." + name;
        var info = new HoverInfo
        {
            Header = fullName,
            Kind = "Global variable",
            AccentHex = (NativeTheme.editor_color(Settings.Instance, CodeColorDefaults.GlobalVariable, "#113C77", "#FFB86C")),
            AccentToken = fullName,
            IsGlobalVariable = true,
            Description = string.IsNullOrWhiteSpace(description) ? null : description
        };
        var assignments = lookup.Assignments;
        if (assignments.Count == 0)
            return info;
        if (assignments.Count != 1 || assignments[0].Indexed ||
            string.IsNullOrWhiteSpace(assignments[0].Expression))
        {
            var lines = new List<string>();
            var lineParameters = new List<HashSet<string>>();
            foreach (var group in assignments.GroupBy(a => a.CodeName))
            {
                lines.Add("Source: " + GmlResourceNames.Display(group.Key, Settings.Instance.HideGmlPrefixes));
                lineParameters.Add(null);
                foreach (var assignment in group)
                {
                    if (string.IsNullOrWhiteSpace(assignment.Expression))
                        continue;
                    lines.Add(assignment.Target + " = " + assignment.Expression);
                    lineParameters.Add(assignment.Parameters != null && assignment.Parameters.Count > 0
                        ? new HashSet<string>(assignment.Parameters, StringComparer.Ordinal)
                        : null);
                    if (get_global_init_color(assignment.Expression, out Color assignmentColor))
                    {
                        var preview = make_num_color_hover(assignment.Expression, color_util.pack_gml_color(assignmentColor));
                        info.InitializerSwatches ??= new();
                        if (preview.SwatchColor.HasValue)
                            info.InitializerSwatches.Add((preview.SwatchColor.Value, preview.SwatchLabel));
                    }
                }
            }
            info.RangeInfo = string.Join("\n", lines);
            info.RangeLineParameters = lineParameters;
            return info;
        }

        string expression = assignments[0].Expression;
        info.RangeInfo = "Initialized as: " + expression +
            "\nSource: " + GmlResourceNames.Display(assignments[0].CodeName, Settings.Instance.HideGmlPrefixes);
        info.RangeLineParameters = new List<HashSet<string>>
        {
            assignments[0].Parameters != null && assignments[0].Parameters.Count > 0
                ? new HashSet<string>(assignments[0].Parameters, StringComparer.Ordinal)
                : null,
            null
        };
        if (get_global_init_color(expression, out Color color))
        {
            int packed = color_util.pack_gml_color(color);
            HoverInfo colorInfo = make_num_color_hover(expression, packed);
            info.Kind = "Global variable: Color";
            info.SwatchColor = colorInfo.SwatchColor;
            info.SwatchLabel = colorInfo.SwatchLabel;
            string[] colorLines = colorInfo.Text.Split('\n');
            if (colorLines.Length >= 4)
                info.RangeInfo += "\n" + colorLines[2] + "\n" + colorLines[3];
        }
        else if (expression is "true" or "false")
            info.Kind = "Global variable: Boolean";
        else if (expression.StartsWith("\"", StringComparison.Ordinal) ||
                 expression.StartsWith("'", StringComparison.Ordinal))
            info.Kind = "Global variable: String";
        else if (double.TryParse(expression, System.Globalization.NumberStyles.Float,
                     System.Globalization.CultureInfo.InvariantCulture, out _))
            info.Kind = "Global variable: Number";
        else
            info.Kind = "Global variable: Expression";
        return info;
    }

    private static HoverInfo make_num_color_hover(string token, int value, string description = "GameMaker numeric color")
    {
        uint packed = unchecked((uint)value);
        Color color = Color.FromRgb((byte)(packed & 0xff), (byte)((packed >> 8) & 0xff), (byte)((packed >> 16) & 0xff));
        double r = color.R / 255d, g = color.G / 255d, b = color.B / 255d;
        double max = Math.Max(r, Math.Max(g, b)), min = Math.Min(r, Math.Min(g, b)), delta = max - min;
        double hue = 0d;
        if (delta > 0d)
        {
            if (max == r)
                hue = 60d * (((g - b) / delta) % 6d);
            else if (max == g)
                hue = 60d * (((b - r) / delta) + 2d);
            else
                hue = 60d * (((r - g) / delta) + 4d);
            if (hue < 0d)
                hue += 360d;
        }
        double saturation = max <= 0d ? 0d : delta / max;
        return new HoverInfo
        {
            Text = token + "\n" + description + "\nRGB: " + color.R + ", " + color.G + ", " + color.B +
                   "\nHSV: " + Math.Round(hue) + " deg, " + Math.Round(saturation * 100d) + "%, " + Math.Round(max * 100d) + "%",
            AccentHex = $"#{color.R:X2}{color.G:X2}{color.B:X2}",
            AccentToken = token,
            SwatchColor = color,
            SwatchLabel = $"#{color.R:X2}{color.G:X2}{color.B:X2}"
        };
    }
}
