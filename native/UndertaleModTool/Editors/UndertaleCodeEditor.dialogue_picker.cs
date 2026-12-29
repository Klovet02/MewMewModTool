using System;
using System.Collections.Generic;
using System.Linq;
using System.Runtime.CompilerServices;
using System.Threading;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using UndertaleModLib;
using UndertaleModLib.Compiler;
using UndertaleModLib.Models;
using static UndertaleModTool.FeatherDialogueFaces;

namespace UndertaleModTool;

public partial class UndertaleCodeEditor
{
    private sealed class DialogueExpressionPickerState
    {
        public Popup Popup;
        public int InsertOffset = -1;
        public UndertaleData Data;
        public UndertaleCode Code;
        public object Document;
        public object Version;
    }

    private sealed class DialogueExpressionPreviewKey
    {
        public UndertaleSprite Sprite;
        public int Frame;
    }

    private sealed class DialogueExpressionPreviewRequest
    {
        public DialogueExpressionPreviewKey Key;
        public WeakReference<Image> Target;
    }

    private static readonly ConditionalWeakTable<ICSharpCode.AvalonEdit.TextEditor, DialogueExpressionPickerState> face_picker_states = new();
    private static readonly object face_queue_lock = new();
    private static readonly Queue<DialogueExpressionPreviewRequest> face_preview_queue = new();
    private static bool face_loading;

    private bool make_face_hover(ICSharpCode.AvalonEdit.TextEditor editor, int offset, out HoverInfo info)
    {
        info = null;
        if (editor?.Document == null)
            return false;

        string source = editor.Document.Text;
        if (!get_face_escape_at(source, offset, out int tokenStart, out int tokenLength, out int expression, out int stringEnd))
            return false;

        var data = displayed_data;
        if (data == null)
            return false;
        DialogueFaceProjectCache project = GetDialogueFaceProjectCache(data, mainWindow.FilePath);
        if (project == null)
            return false;

        int scanStart = 0;
        int scanEnd = source.Length;
        string clean = NativeIdentifierScope.strip_strings_and_comments(source);
        foreach (var range in NativeIdentifierScope.get_function_ranges(clean))
        {
            if (tokenStart >= range.Start && tokenStart <= range.End)
            {
                scanStart = range.Start;
                scanEnd = range.End;
                break;
            }
        }

        DialogueFaceSourceState state = AnalyzeDialogueFaceSourceState(source, clean, scanStart, tokenStart);
        apply_next_face_cmd(source, clean, stringEnd, scanEnd, state);

        if (!find_face_for_state(project, state, expression, out UndertaleSprite sprite, out int frame,
            out UndertaleSprite secondarySprite, out int secondaryFrame, out UndertaleSprite tertiarySprite, out int tertiaryFrame, out bool ambiguous, out string speakerLabel, out double previewScale))
            return false;

        string token = source.Substring(tokenStart, tokenLength);
        string assetInfo = secondarySprite != null && tertiarySprite == null
            ? "Expression " + expression + ": two possible faces"
            : "Expression " + expression + ": subimage " + frame;
        if (ambiguous)
            assetInfo += ": face can vary in-game";
        int previewFrame = get_face_preview(sprite, frame, out int normalizedFrame) ? normalizedFrame : frame;
        int secondaryPreviewFrame = secondarySprite != null && get_face_preview(secondarySprite, secondaryFrame, out int normalizedSecondaryFrame)
            ? normalizedSecondaryFrame
            : secondaryFrame;
        int tertiaryPreviewFrame = tertiarySprite != null && get_face_preview(tertiarySprite, tertiaryFrame, out int normalizedTertiaryFrame) ? normalizedTertiaryFrame : tertiaryFrame;
        info = new HoverInfo
        {
            Header = token,
            Kind = "Dialogue face: " + (string.IsNullOrWhiteSpace(speakerLabel) ? "speaker" : speakerLabel),
            AssetInfo = assetInfo,
            Sprite = sprite,
            SpriteFrame = previewFrame,
            ShowSpriteFrame = true,
            SpritePreviewScale = previewScale,
            SecondarySprite = secondarySprite,
            SecondarySpriteFrame = secondaryPreviewFrame,
            ShowSecondarySpriteFrame = secondarySprite != null,
            TertiarySprite = tertiarySprite,
            TertiarySpriteFrame = tertiaryPreviewFrame,
            AccentHex = Settings.Instance.ActiveCodeStringColor,
            AccentToken = token
        };
        return true;
    }


    private bool get_face_picker_ctx(ICSharpCode.AvalonEdit.TextEditor editor, int caret,
        out DialogueFaceProjectCache project, out DialogueFaceSourceState state, out string speakerLabel)
    {
        project = null;
        state = null;
        speakerLabel = null;
        if (editor?.Document == null || caret < 2)
            return false;

        string source = editor.Document.Text;
        if (caret > source.Length || source[caret - 1] != 'E')
            return false;
        int slash = caret - 2;
        if (slash < 0 || source[slash] != '\\')
            return false;
        while (slash > 0 && source[slash - 1] == '\\')
            slash--;

        if (!get_gml_string_at(source, caret - 1, out _, out int stringEnd))
            return false;

        var data = displayed_data;
        if (data == null)
            return false;
        project = GetDialogueFaceProjectCache(data, mainWindow.FilePath);
        if (project == null)
            return false;

        int scanStart = 0;
        int scanEnd = source.Length;
        string clean = NativeIdentifierScope.strip_strings_and_comments(source);
        foreach (var range in NativeIdentifierScope.get_function_ranges(clean))
        {
            if (slash >= range.Start && slash <= range.End)
            {
                scanStart = range.Start;
                scanEnd = range.End;
                break;
            }
        }

        state = AnalyzeDialogueFaceSourceState(source, clean, scanStart, slash);
        apply_next_face_cmd(source, clean, stringEnd, scanEnd, state);

        string special = state.SpecialMode;
        if (!string.Equals(state.Speaker, "pink", StringComparison.OrdinalIgnoreCase))
            special = null;
        if (!state.SpecialModeKnown && special == null && string.Equals(state.Speaker, "pink", StringComparison.OrdinalIgnoreCase))
            special = "pink";

        if (!string.IsNullOrEmpty(special))
        {
            speakerLabel = special switch
            {
                "pink_ext" => "Pink (extended)",
                "maddie" => "Maddie",
                _ => "Pink"
            };
            return true;
        }

        if (string.IsNullOrWhiteSpace(state.Speaker) || !get_speaker_face(project, state.Speaker, out _))
            return false;
        speakerLabel = state.Speaker;
        return true;
    }

    private static Image make_face_icon(UndertaleSprite sprite, int frame, double size)
    {
        if (!get_face_preview(sprite, frame, out int previewFrame))
            return null;
        frame = previewFrame;
        var image = new Image
        {
            Width = size,
            Height = size,
            Stretch = Stretch.Uniform,
            HorizontalAlignment = HorizontalAlignment.Center,
            VerticalAlignment = VerticalAlignment.Center,
            SnapsToDevicePixels = true
        };
        RenderOptions.SetBitmapScalingMode(image, BitmapScalingMode.NearestNeighbor);

        BitmapImage cached = sprite_preview.get_cached(sprite, frame);
        if (cached != null)
        {
            image.Source = cached;
            return image;
        }

        var key = new DialogueExpressionPreviewKey { Sprite = sprite, Frame = frame };
        image.Tag = key;
        queue_face_preview(key, image);
        return image;
    }

    private static void queue_face_preview(DialogueExpressionPreviewKey key, Image target)
    {
        if (key?.Sprite == null || target == null)
            return;
        bool startWorker = false;
        lock (face_queue_lock)
        {
            face_preview_queue.Enqueue(new DialogueExpressionPreviewRequest
            {
                Key = key,
                Target = new WeakReference<Image>(target)
            });
            if (!face_loading)
            {
                face_loading = true;
                startWorker = true;
            }
        }
        if (startWorker)
            ThreadPool.QueueUserWorkItem(_ => DialogueExpressionPreviewWorker());
    }

    private static void DialogueExpressionPreviewWorker()
    {
        while (true)
        {
            DialogueExpressionPreviewRequest request;
            lock (face_queue_lock)
            {
                if (face_preview_queue.Count == 0)
                {
                    face_loading = false;
                    return;
                }
                request = face_preview_queue.Dequeue();
            }

            BitmapImage bitmap = null;
            try
            {
                bitmap = sprite_preview.get_preview(request.Key.Sprite, request.Key.Frame);
            }
            catch
            {
            }

            var dispatcher = Application.Current?.Dispatcher;
            if (dispatcher == null)
                continue;
            dispatcher.BeginInvoke(new Action(() =>
            {
                if (bitmap == null || request.Target == null || !request.Target.TryGetTarget(out Image target) || target == null)
                    return;
                if (!ReferenceEquals(target.Tag, request.Key))
                    return;
                target.Source = bitmap;
            }), System.Windows.Threading.DispatcherPriority.Background);
        }
    }

    private static bool is_face_picker_focus(ICSharpCode.AvalonEdit.TextEditor editor, IInputElement element)
    {
        if (editor == null || element is not DependencyObject current ||
            !face_picker_states.TryGetValue(editor, out DialogueExpressionPickerState picker) ||
            picker.Popup?.IsOpen != true || picker.Popup.Child == null)
            return false;

        DependencyObject root = picker.Popup.Child;
        while (current != null)
        {
            if (ReferenceEquals(current, root))
                return true;
            DependencyObject parent = current is Visual or System.Windows.Media.Media3D.Visual3D
                ? VisualTreeHelper.GetParent(current)
                : null;
            parent ??= LogicalTreeHelper.GetParent(current);
            current = parent;
        }
        return false;
    }

    private static void CloseDialogueExpressionPicker(DialogueExpressionPickerState state)
    {
        if (state?.Popup == null)
            return;
        state.Popup.IsOpen = false;
        state.Popup = null;
        state.InsertOffset = -1;
        state.Data = null;
        state.Code = null;
        state.Document = null;
        state.Version = null;
    }

    private void close_dialogue_picker()
    {
        if (face_picker_states.TryGetValue(DecompiledEditor, out var picker))
            CloseDialogueExpressionPicker(picker);
    }

    private void insert_expression(ICSharpCode.AvalonEdit.TextEditor editor, DialogueExpressionPickerState picker, DialogueExpressionChoice choice)
    {
        if (editor?.Document == null || picker == null || choice == null)
            return;
        if (!mainWindow.can_read_editor_metadata || editor.IsReadOnly || !ReferenceEquals(picker.Data, displayed_data) ||
            !ReferenceEquals(picker.Data, mainWindow.Data) || !ReferenceEquals(picker.Code, CurrentDecompiled) ||
            !ReferenceEquals(picker.Code, DataContext) || !ReferenceEquals(picker.Document, editor.Document) ||
            !ReferenceEquals(picker.Version, editor.Document.Version) || picker.InsertOffset != editor.CaretOffset)
        {
            CloseDialogueExpressionPicker(picker);
            return;
        }
        int offset = picker.InsertOffset;
        editor.Document.Insert(offset, choice.Code.ToString());
        editor.CaretOffset = offset + 1;
        editor.SelectionLength = 0;
        CloseDialogueExpressionPicker(picker);
        editor.Focus();
    }

    private void show_face_picker(ICSharpCode.AvalonEdit.TextEditor editor)
    {
        if (!Settings.Instance.dialogue_face_picker || editor?.Document == null || editor.IsReadOnly ||
            !mainWindow.can_read_editor_metadata || displayed_data == null || !ReferenceEquals(displayed_data, mainWindow.Data) ||
            !ReferenceEquals(CurrentDecompiled, DataContext))
            return;

        int caret = Math.Max(0, Math.Min(editor.CaretOffset, editor.Document.TextLength));
        if (!get_face_picker_ctx(editor, caret, out DialogueFaceProjectCache project,
            out DialogueFaceSourceState state, out string speakerLabel))
            return;

        List<DialogueExpressionChoice> choices = make_face_choices(project, state);
        if (choices.Count == 0)
            return;

        if (!face_picker_states.TryGetValue(editor, out DialogueExpressionPickerState picker))
        {
            picker = new DialogueExpressionPickerState();
            face_picker_states.Add(editor, picker);
        }
        CloseDialogueExpressionPicker(picker);
        picker.InsertOffset = caret;
        picker.Data = displayed_data;
        picker.Code = CurrentDecompiled;
        picker.Document = editor.Document;
        picker.Version = editor.Document.Version;

        var palette = NativeTheme.current(Settings.Instance);
        Color accent = NativeTheme.color(Settings.Instance.ActiveCodeStringColor, NativeTheme.hex(palette.Highlight));
        var accentBrush = new SolidColorBrush(accent);
        var textBrush = new SolidColorBrush(palette.Text);
        var grayBrush = new SolidColorBrush(palette.GrayText);
        var borderBrush = new SolidColorBrush(palette.Border);
        var controlBrush = new SolidColorBrush(palette.Control);
        var windowBrush = new SolidColorBrush(palette.Window);

        var root = new StackPanel { Margin = new Thickness(10, 8, 10, 10) };
        root.Children.Add(new TextBlock
        {
            Text = "Dialogue expressions",
            FontWeight = FontWeights.SemiBold,
            Foreground = textBrush
        });
        root.Children.Add(new TextBlock
        {
            Text = (string.IsNullOrWhiteSpace(speakerLabel) ? "Speaker" : speakerLabel) + ": choose the character after \\\\E",
            Margin = new Thickness(0, 2, 0, 7),
            Foreground = grayBrush,
            FontSize = 11
        });

        bool hasTriplePreviews = choices.Any(x => x.TertiarySprite != null);
        bool hasDualPreviews = choices.Any(x => x.SecondarySprite != null);
        int gridColumns = hasTriplePreviews ? 2 : hasDualPreviews ? 3 : 4;
        var grid = new UniformGrid { Columns = gridColumns };
        foreach (DialogueExpressionChoice choice in choices)
        {
            var preview = new StackPanel { Margin = new Thickness(3) };
            if (choice.SecondarySprite != null)
            {
                var pair = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Center };
                Image first = make_face_icon(choice.Sprite, choice.Frame, 48);
                Image second = make_face_icon(choice.SecondarySprite, choice.SecondaryFrame, 48);
                if (first != null)
                    pair.Children.Add(first);
                if (second != null)
                {
                    second.Margin = new Thickness(2, 0, 0, 0);
                    pair.Children.Add(second);
                }
                if (choice.TertiarySprite != null)
                {
                    Image third = make_face_icon(choice.TertiarySprite, choice.TertiaryFrame, 48);
                    if (third != null)
                    {
                        third.Margin = new Thickness(2, 0, 0, 0);
                        pair.Children.Add(third);
                    }
                }
                preview.Children.Add(pair);
            }
            else
            {
                Image image = make_face_icon(choice.Sprite, choice.Frame, 70);
                if (image != null)
                    preview.Children.Add(image);
            }
            preview.Children.Add(new TextBlock
            {
                Text = choice.Code.ToString(),
                HorizontalAlignment = HorizontalAlignment.Center,
                Margin = new Thickness(0, 4, 0, 6),
                MinHeight = 18,
                FontFamily = new FontFamily("Consolas"),
                FontWeight = FontWeights.SemiBold,
                Foreground = textBrush
            });

            var button = new ButtonDark();
            button.Content = preview;
            button.Width = hasTriplePreviews ? 168 : choice.SecondarySprite != null ? 118 : 88;
            button.Height = 112;
            button.Margin = new Thickness(2);
            button.Padding = new Thickness(3);
            button.Background = windowBrush;
            button.BorderBrush = borderBrush;
            button.Focusable = false;
            button.IsTabStop = false;
            button.ToolTip = "\\\\E" + choice.Code + ": Expression " + choice.Expression +
                (choice.Ambiguous ? ": face can vary in-game" : "");
            DialogueExpressionChoice captured = choice;
            button.PreviewMouseLeftButtonDown += (_, e) =>
            {
                e.Handled = true;
                insert_expression(editor, picker, captured);
            };
            grid.Children.Add(button);
        }

        var scroll = new ScrollViewer
        {
            Content = grid,
            VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
            HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled,
            MaxHeight = 400,
            MaxWidth = 390
        };
        root.Children.Add(scroll);

        var shell = new Border
        {
            Child = root,
            Background = controlBrush,
            BorderBrush = accentBrush,
            BorderThickness = new Thickness(1),
            CornerRadius = new CornerRadius(3)
        };
        shell.Focusable = false;
        scroll.Focusable = false;
        root.Focusable = false;
        var popup = new Popup
        {
            Child = shell,
            PlacementTarget = editor.TextArea,
            Placement = PlacementMode.Relative,
            AllowsTransparency = true,
            StaysOpen = true,
            Focusable = false
        };
        picker.Popup = popup;
        popup.Closed += (_, _) =>
        {
            if (ReferenceEquals(picker.Popup, popup))
            {
                picker.Popup = null;
                picker.InsertOffset = -1;
            }
        };

        try
        {
            Rect caretRect = editor.TextArea.Caret.CalculateCaretRectangle();
            double estimatedHeight = Math.Min(450, 64 + Math.Ceiling(choices.Count / (double)gridColumns) * 116);
            popup.HorizontalOffset = Math.Max(4, Math.Min(caretRect.Left, Math.Max(4, editor.ActualWidth - 410)));
            popup.VerticalOffset = Math.Max(4, caretRect.Bottom + 4);
            if (popup.VerticalOffset + estimatedHeight > editor.ActualHeight && caretRect.Top > estimatedHeight + 8)
                popup.VerticalOffset = Math.Max(4, caretRect.Top - estimatedHeight - 4);
        }
        catch
        {
            popup.HorizontalOffset = 20;
            popup.VerticalOffset = 36;
        }

        popup.IsOpen = true;
    }

    private void attach_face_picker()
    {
        var editor = DecompiledEditor;
        if (editor == null || face_picker_states.TryGetValue(editor, out _))
            return;
        face_picker_states.Add(editor, new DialogueExpressionPickerState());

        editor.TextChanged += (_, _) => close_dialogue_picker();
        editor.DocumentChanged += (_, _) => close_dialogue_picker();
        editor.DataContextChanged += (_, _) => close_dialogue_picker();
        editor.TextArea.Caret.PositionChanged += (_, _) => close_dialogue_picker();
        editor.Unloaded += (_, _) => close_dialogue_picker();

        editor.TextArea.TextEntered += (_, e) =>
        {
            if (!Settings.Instance.dialogue_face_picker || e.Text != "E")
                return;
            show_face_picker(editor);
        };
        editor.TextArea.TextEntering += (_, e) =>
        {
            if (face_picker_states.TryGetValue(editor, out DialogueExpressionPickerState picker) &&
                picker.Popup?.IsOpen == true && !string.IsNullOrEmpty(e.Text))
                CloseDialogueExpressionPicker(picker);
        };
        editor.TextArea.PreviewKeyDown += (_, e) =>
        {
            if (!face_picker_states.TryGetValue(editor, out DialogueExpressionPickerState picker) || picker.Popup?.IsOpen != true)
                return;
            if (e.Key == Key.Escape)
            {
                e.Handled = true;
                CloseDialogueExpressionPicker(picker);
                editor.Focus();
            }
        };
        editor.PreviewMouseDown += (_, _) =>
        {
            if (face_picker_states.TryGetValue(editor, out DialogueExpressionPickerState picker) && picker.Popup?.IsOpen == true)
                CloseDialogueExpressionPicker(picker);
        };
    }

}
