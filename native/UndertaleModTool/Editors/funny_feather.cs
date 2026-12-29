using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Runtime.CompilerServices;
using System.Runtime.Versioning;
using System.Windows;
using System.Windows.Media;
using System.Windows.Threading;
using ICSharpCode.AvalonEdit;
using UndertaleModLib;
using UndertaleModLib.Compiler;

namespace UndertaleModTool;

[SupportedOSPlatform("windows7.0")]
internal static class FunnyFeather
{
    private sealed class FunnyFeatherEditorState
    {
        public FunnyFeatherAdorner Adorner;
        public System.Windows.Threading.DispatcherTimer Timer;
        public FeatherDiagnostic Diagnostic;
        public string DiagnosticKey;
        public long MessageCount;
        public bool Attached;
        public bool Critical;
        public bool CriticalMonitoringHooked;
    }

    private static readonly ConditionalWeakTable<ICSharpCode.AvalonEdit.TextEditor, FunnyFeatherEditorState> FunnyFeatherEditorStates = new();

    private static readonly string[] CriticalFunnyFeatherMessages =
    {
        "REMOVE THIS",
        "DELETE THIS LINE",
        "THIS WILL BRICK THE DATA FILE"
    };

    private static readonly Dictionary<string, string> funny_lines = new(StringComparer.Ordinal)
    {
        ["GM1005"] = "give it an argument hello??",
        ["GM1008"] = "you can't change that one",
        ["GM1015"] = "you cannot divide by zero genius",
        ["GM1019"] = "too many arguments",
        ["GM1020"] = "you forgot the rest of the arguments",
        ["GM1031"] = "that's an asset not a variable",
        ["MMF1001"] = "great !!!!",
        ["MMF1002"] = "you forgot to close this",
        ["MMF1003"] = "finish the line please",
        ["GM1033"] = "why are there two of those",
        ["GM1051"] = "don't put that at the end of a macro",
        ["MMF2002"] = "huh?? that variable doesn't exist there",
        ["MMF2003"] = "pick a different name they're already using that",
        ["MMF2101"] = "make up your mind what type is this",
        ["MMF2102"] = "this miiiight be noone",
        ["MMF2103"] = "You need to rename this parameter too, dummy.",
        ["MMF2104"] = "you forgot the ()",
        ["MMF2105"] = "you forgot to close the ini",
        ["MMF2004"] = "why did you even declare this",
        ["MMF2005"] = "you wrote over it without even reading it"
    };

    private static string get_funny_line(FeatherDiagnostic diagnostic)
    {
        if (diagnostic?.Code == null)
            return null;
        return funny_lines.TryGetValue(diagnostic.Code, out string line) ? line : null;
    }

    private static bool is_single_line(FeatherDiagnostic diagnostic) =>
        diagnostic != null && (get_funny_line(diagnostic) != null || !string.Equals(diagnostic.Severity, "Error", StringComparison.Ordinal));

    private static int max_messages(FeatherDiagnostic diagnostic) =>
        is_single_line(diagnostic) ? 1 : FunnyFeatherMessages.Length;

    // general
    private static readonly string[] FunnyFeatherMessages =
    {
        "?????????????",
        "What the fuck are you doing",
        "Address me",
        "FIX FIX FIX THIS",
        "i swear to god",
        "hello?????",
        "you see this right",
        "FIX IT",
        "i am begging you",
        "WHY",
        "LOOK AT ME",
        "on my SOUL",
        "please respond",
        "????????????????????",
        "i swear to god (again)"
    };

    private static int get_span(string source, int offset)
    {
        if (string.IsNullOrEmpty(source) || offset < 0 || offset >= source.Length)
            return 1;
        char c = source[offset];
        if (char.IsLetterOrDigit(c) || c == '_')
        {
            int end = offset + 1;
            while (end < source.Length && (char.IsLetterOrDigit(source[end]) || source[end] == '_'))
                end++;
            return Math.Max(1, end - offset);
        }
        return 1;
    }

    private static void get_pos(string source, int offset, out int line, out int column)
    {
        line = 1;
        column = 1;
        if (string.IsNullOrEmpty(source))
            return;

        offset = Math.Max(0, Math.Min(offset, source.Length));
        int lineStart = 0;
        for (int i = 0; i < offset; i++)
        {
            if (source[i] == '\n')
            {
                line++;
                lineStart = i + 1;
            }
        }
        column = offset - lineStart + 1;
    }

    private static readonly List<WeakReference<TextEditor>> GameMakerAlarmEditors = new();
    private static NAudio.Wave.WaveOutEvent GameMakerAlarmPlayer;
    private static NAudio.Wave.MediaFoundationReader GameMakerAlarmReader;
    private static bool GameMakerAlarmPlaying;
    private static bool GameMakerAlarmExitHooked;

    internal static void init(ICSharpCode.AvalonEdit.TextEditor editor)
    {
        if (editor == null)
            return;

        FunnyFeatherEditorState state = FunnyFeatherEditorStates.GetValue(editor, _ =>
        {
            var created = new FunnyFeatherEditorState
            {
                Timer = new System.Windows.Threading.DispatcherTimer
                {
                    Interval = TimeSpan.FromMilliseconds(1350)
                }
            };
            created.Timer.Tick += (_, _) =>
            {
                if ((!created.Critical && !Settings.Instance.FunnyFeather) || created.Diagnostic == null)
                {
                    created.Timer.Stop();
                    return;
                }

                if (created.Critical)
                {
                    if (created.MessageCount < long.MaxValue)
                        created.MessageCount++;
                    created.Adorner?.InvalidateVisual();
                }
                else
                {
                    int limit = max_messages(created.Diagnostic);
                    if (created.MessageCount < limit)
                    {
                        created.MessageCount++;
                        created.Adorner?.InvalidateVisual();
                    }
                    if (created.MessageCount >= limit)
                        created.Timer.Stop();
                }

            };
            return created;
        });

        if (!state.CriticalMonitoringHooked)
        {
            state.CriticalMonitoringHooked = true;
            alarm_register(editor);
        }

        if (state.Attached)
            return;

        Action attach = null;
        attach = () =>
        {
            if (state.Attached)
                return;
            var layer = System.Windows.Documents.AdornerLayer.GetAdornerLayer(editor);
            if (layer == null)
                return;

            state.Adorner = new FunnyFeatherAdorner(editor, state)
            {
                IsHitTestVisible = false
            };
            layer.Add(state.Adorner);
            state.Attached = true;

            editor.TextArea.TextView.ScrollOffsetChanged += (_, _) => state.Adorner?.InvalidateVisual();
            editor.TextArea.TextView.VisualLinesChanged += (_, _) => state.Adorner?.InvalidateVisual();
            editor.SizeChanged += (_, _) => state.Adorner?.InvalidateVisual();
        };

        if (editor.IsLoaded)
            editor.Dispatcher.BeginInvoke(attach, System.Windows.Threading.DispatcherPriority.Loaded);
        else
            editor.Loaded += (_, _) => editor.Dispatcher.BeginInvoke(attach, System.Windows.Threading.DispatcherPriority.Loaded);
    }

    private static string get_key(FeatherDiagnostic diagnostic)
    {
        if (diagnostic == null)
            return string.Empty;
        return diagnostic.Code + "|" + diagnostic.Line + "|" + diagnostic.Message;
    }

    internal static void update(ICSharpCode.AvalonEdit.TextEditor editor, IEnumerable<FeatherDiagnostic> diagnostics)
    {
        if (editor == null)
            return;

        init(editor);
        if (alarm_check(editor))
            return;
        if (!FunnyFeatherEditorStates.TryGetValue(editor, out var state))
            return;

        if (!Settings.Instance.FunnyFeather)
        {
            clear(editor);
            return;
        }

        FeatherDiagnostic diagnostic = diagnostics?
            .Where(item => string.Equals(item.Severity, "Error", StringComparison.Ordinal) ||
                (!string.Equals(item.Code, "GM2047", StringComparison.Ordinal) && get_funny_line(item) != null))
            .OrderBy(item => item.Severity switch
            {
                "Error" => 0,
                "Warning" => 1,
                _ => 2
            })
            .ThenBy(item => item.Line)
            .ThenBy(item => item.Column)
            .FirstOrDefault();

        if (diagnostic == null)
        {
            clear(editor);
            return;
        }

        string key = get_key(diagnostic);
        if (!string.Equals(state.DiagnosticKey, key, StringComparison.Ordinal))
        {
            state.DiagnosticKey = key;
            state.Diagnostic = diagnostic;
            state.MessageCount = 1;
        }
        else
        {
            state.Diagnostic = diagnostic;
            if (state.MessageCount <= 0)
                state.MessageCount = 1;
        }

        state.Adorner?.InvalidateVisual();
        state.Timer.Stop();
        if (!is_single_line(diagnostic) && state.MessageCount < max_messages(diagnostic))
            state.Timer.Start();
    }

    internal static void clear(ICSharpCode.AvalonEdit.TextEditor editor)
    {
        if (editor == null || !FunnyFeatherEditorStates.TryGetValue(editor, out var state))
            return;
        if (alarm_check(editor))
            return;

        state.Timer?.Stop();
        state.Diagnostic = null;
        state.DiagnosticKey = null;
        state.MessageCount = 0;
        state.Adorner?.InvalidateVisual();
    }

    private static void critical_show(ICSharpCode.AvalonEdit.TextEditor editor, FeatherDiagnostic diagnostic)
    {
        if (!FunnyFeatherEditorStates.TryGetValue(editor, out var state))
            return;
        string key = get_key(diagnostic);
        if (!state.Critical || !string.Equals(state.DiagnosticKey, key, StringComparison.Ordinal))
        {
            state.DiagnosticKey = key;
            state.MessageCount = 1;
        }
        state.Critical = true;
        state.Diagnostic = diagnostic;
        state.Timer.Interval = TimeSpan.FromMilliseconds(85);
        state.Adorner?.InvalidateVisual();
        if (!state.Timer.IsEnabled)
            state.Timer.Start();
    }

    private static void critical_stop(ICSharpCode.AvalonEdit.TextEditor editor)
    {
        if (!FunnyFeatherEditorStates.TryGetValue(editor, out var state) || !state.Critical)
            return;
        state.Critical = false;
        state.Timer.Stop();
        state.Timer.Interval = TimeSpan.FromMilliseconds(1350);
        state.Diagnostic = null;
        state.DiagnosticKey = null;
        state.MessageCount = 0;
        state.Adorner?.InvalidateVisual();
    }

    private static void alarm_exit_init()
    {
        if (GameMakerAlarmExitHooked || Application.Current == null)
            return;
        GameMakerAlarmExitHooked = true;
        Application.Current.Exit += (_, _) =>
        {
            alarm_stop();
            CriticalEffects.sound_set(false);
            CriticalEffects.shake_stop();
        };
    }

    internal static bool alarm_check(TextEditor editor)
    {
        if (editor == null || !FunnyFeatherEditorStates.TryGetValue(editor, out var state))
            return false;

        UndertaleData data = (Application.Current?.MainWindow as MainWindow)?.Data;
        var matches = editor.IsReadOnly || data == null || !editor.IsLoaded
            ? new List<(string Name, int Offset)>()
            : GameMakerVersionCompatibility.find_incompatible(editor.Document?.Text, data);

        if (matches.Count == 0)
        {
            critical_stop(editor);
            alarm_refresh();
            return false;
        }

        (string name, int offset) = matches[0];
        string source = editor.Document.Text;
        get_pos(source, offset, out int line, out int column);
        critical_show(editor, new FeatherDiagnostic
        {
            Severity = "Error",
            Code = string.Empty,
            Message = "THIS WILL BRICK THE DATA FILE",
            Resource = (editor.DataContext as UndertaleModLib.Models.UndertaleCode)?.Name?.Content,
            Line = line,
            Column = column,
            Offset = offset
        });
        alarm_refresh();
        return true;
    }

    private static void alarm_register(TextEditor editor)
    {
        GameMakerAlarmEditors.Add(new WeakReference<TextEditor>(editor));
        editor.TextChanged += (_, _) => alarm_check(editor);
        editor.DocumentChanged += (_, _) => alarm_check(editor);
        editor.DataContextChanged += (_, _) => alarm_check(editor);
        editor.Loaded += (_, _) => alarm_check(editor);
        editor.Unloaded += (_, _) =>
        {
            critical_stop(editor);
            state_clear(editor);
            alarm_refresh();
        };
        alarm_check(editor);
    }

    private static void state_clear(TextEditor editor)
    {
        if (!FunnyFeatherEditorStates.TryGetValue(editor, out var state))
            return;
        state.Timer.Stop();
        state.Diagnostic = null;
        state.DiagnosticKey = null;
        state.MessageCount = 0;
        state.Adorner?.InvalidateVisual();
    }

    private static void alarm_refresh()
    {
        bool active = false;
        for (int i = GameMakerAlarmEditors.Count - 1; i >= 0; i--)
        {
            if (!GameMakerAlarmEditors[i].TryGetTarget(out TextEditor editor))
            {
                GameMakerAlarmEditors.RemoveAt(i);
                continue;
            }

            if (editor.IsLoaded &&
                FunnyFeatherEditorStates.TryGetValue(editor, out var state) &&
                state.Critical)
                active = true;
        }

        CriticalEffects.shake_set(active);
        CriticalEffects.sound_set(active);
        if (active)
            alarm_start();
        else
            alarm_stop();
    }

    private static string alarm_path()
    {
        string directory = Path.Combine(Path.GetTempPath(), "MewMewModTool");
        Directory.CreateDirectory(directory);
        string path = Path.Combine(directory, "about_to_brick_the_data_file.m4a");
        Assembly assembly = typeof(FunnyFeather).Assembly;
        using Stream embedded = assembly.GetManifestResourceStream("MewMew.Alarm.about_to_brick_the_data_file.m4a");
        if (embedded == null)
            return null;

        using FileStream output = new(path, FileMode.Create, FileAccess.Write, FileShare.Read);
        embedded.CopyTo(output);
        return path;
    }

    private static void alarm_start()
    {
        if (GameMakerAlarmPlaying)
            return;
        alarm_exit_init();

        try
        {
            string path = alarm_path();
            if (path == null)
                return;

            var reader = new NAudio.Wave.MediaFoundationReader(path);
            var player = new NAudio.Wave.WaveOutEvent();
            player.Init(reader);
            GameMakerAlarmReader = reader;
            GameMakerAlarmPlayer = player;
            GameMakerAlarmPlaying = true;
            player.PlaybackStopped += (_, _) =>
            {
                Dispatcher dispatcher = Application.Current?.Dispatcher;
                if (dispatcher == null || dispatcher.HasShutdownStarted)
                    return;

                dispatcher.BeginInvoke(new Action(() =>
                {
                    if (!GameMakerAlarmPlaying || !ReferenceEquals(GameMakerAlarmPlayer, player))
                        return;
                    try
                    {
                        reader.Position = 0;
                        player.Play();
                    }
                    catch
                    {
                        alarm_stop();
                    }
                }), DispatcherPriority.Background);
            };
            player.Play();
        }
        catch
        {
            alarm_stop();
        }
    }

    private static void alarm_stop()
    {
        GameMakerAlarmPlaying = false;
        var player = GameMakerAlarmPlayer;
        var reader = GameMakerAlarmReader;
        GameMakerAlarmPlayer = null;
        GameMakerAlarmReader = null;

        try { player?.Stop(); } catch { }
        try { player?.Dispose(); } catch { }
        try { reader?.Dispose(); } catch { }
    }

    private sealed class FunnyFeatherAdorner : System.Windows.Documents.Adorner
    {
        private readonly ICSharpCode.AvalonEdit.TextEditor editor;
        private readonly FunnyFeatherEditorState state;

        internal FunnyFeatherAdorner(ICSharpCode.AvalonEdit.TextEditor editor, FunnyFeatherEditorState state) : base(editor)
        {
            this.editor = editor;
            this.state = state;
        }

        protected override void OnRender(DrawingContext drawingContext)
        {
            base.OnRender(drawingContext);

            if ((!state.Critical && !Settings.Instance.FunnyFeather) ||
                state.Diagnostic == null ||
                state.MessageCount <= 0 ||
                editor?.Document == null)
                return;

            try
            {
                var textView = editor.TextArea?.TextView;
                if (textView?.VisualLines == null || textView.VisualLines.Count == 0)
                    return;

                int offset = Math.Max(0, Math.Min(state.Diagnostic.Offset, editor.Document.TextLength));
                if (editor.Document.TextLength > 0 && offset == editor.Document.TextLength)
                    offset--;

                int lineNumber = editor.Document.GetLineByOffset(offset).LineNumber;
                if (textView.GetVisualLine(lineNumber) == null)
                    return;

                int length = editor.Document.TextLength > 0 ? Math.Max(1, Math.Min(get_span(editor.Document.Text ?? string.Empty, offset), editor.Document.TextLength - offset)) : 0;
                if (length <= 0)
                    return;

                var segment = new ICSharpCode.AvalonEdit.Document.TextSegment { StartOffset = offset, Length = length };
                Rect anchorRect = ICSharpCode.AvalonEdit.Rendering.BackgroundGeometryBuilder.GetRectsForSegment(textView, segment).FirstOrDefault();
                if (anchorRect.IsEmpty || anchorRect.Width <= 0 || anchorRect.Height <= 0)
                    return;

                Point anchor = textView.TransformToAncestor(editor).Transform(new Point(anchorRect.Left, anchorRect.Top));
                if (anchor.Y + anchorRect.Height < 0 || anchor.Y > ActualHeight)
                    return;
                double lineHeight = Math.Max(15.0, editor.FontSize * 1.38);
                double pixelsPerDip = VisualTreeHelper.GetDpi(editor).PixelsPerDip;

                Color commentColor = NativeTheme.color(Settings.Instance.ActiveCodeCommentColor, "#6A9955");
                var commentBrush = new SolidColorBrush(commentColor);
                if (commentBrush.CanFreeze)
                    commentBrush.Freeze();

                var palette = NativeTheme.current(Settings.Instance);
                var backingBrush = new SolidColorBrush(Color.FromArgb(226, palette.EditorBackground.R, palette.EditorBackground.G, palette.EditorBackground.B));
                if (backingBrush.CanFreeze)
                    backingBrush.Freeze();

                var typeface = new Typeface(
                    editor.FontFamily,
                    editor.FontStyle,
                    editor.FontWeight,
                    editor.FontStretch);

                int above = 0;
                int below = 0;
                int visibleCapacity = Math.Min(160, Math.Max(2,
                    (int)Math.Ceiling(Math.Max(0, ActualHeight) / lineHeight) * 2 + 4));
                string customLine = state.Critical ? null : get_funny_line(state.Diagnostic);
                bool singleLineWarning = !state.Critical && is_single_line(state.Diagnostic);
                int count = singleLineWarning ? 1 : (int)Math.Min(state.MessageCount,
                    state.Critical ? visibleCapacity : max_messages(state.Diagnostic));
                long firstMessage = state.Critical ? state.MessageCount - count : 0;

                for (int i = 0; i < count; i++)
                {
                    bool putAbove = (i % 2) == 0 && (!singleLineWarning || anchor.Y >= lineHeight);
                    double y;
                    if (putAbove)
                    {
                        above++;
                        y = anchor.Y - (above * lineHeight);
                    }
                    else
                    {
                        below++;
                        y = anchor.Y + anchorRect.Height + ((below - 1) * lineHeight);
                    }

                    if (y < -lineHeight || y > ActualHeight)
                        continue;

                    string body;
                    if (state.Critical)
                        body = CriticalFunnyFeatherMessages[(int)((firstMessage + i) % CriticalFunnyFeatherMessages.Length)];
                    else if (customLine != null)
                        body = customLine;
                    else
                        body = FunnyFeatherMessages[i];
                    string message = "// " + body;
                    var formatted = new FormattedText(
                        message,
                        CultureInfo.CurrentUICulture,
                        FlowDirection.LeftToRight,
                        typeface,
                        Math.Max(10.0, editor.FontSize),
                        commentBrush,
                        pixelsPerDip);

                    double x = Math.Max(0, Math.Min(anchor.X, Math.Max(0, ActualWidth - formatted.WidthIncludingTrailingWhitespace - 8)));
                    var background = new Rect(
                        Math.Max(0, x - 3),
                        y - 1,
                        Math.Min(formatted.WidthIncludingTrailingWhitespace + 6, Math.Max(0, ActualWidth - Math.Max(0, x - 3))),
                        lineHeight);

                    drawingContext.DrawRectangle(backingBrush, null, background);
                    drawingContext.DrawText(formatted, new Point(x, y));
                }
            }
            catch
            {
            }
        }
    }
}
