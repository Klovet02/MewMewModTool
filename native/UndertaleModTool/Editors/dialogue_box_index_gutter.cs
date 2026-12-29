using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Runtime.CompilerServices;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Documents;
using System.Windows.Media;
using System.Windows.Threading;
using ICSharpCode.AvalonEdit;
using ICSharpCode.AvalonEdit.Rendering;

namespace UndertaleModTool;

internal static class DialogueBoxIndexGutter
{
    private static readonly ConditionalWeakTable<TextEditor, EditorContext> Contexts = new();

    internal static void Apply(TextEditor editor, bool active = true)
    {
        if (editor?.TextArea?.TextView == null)
            return;
        if (!Settings.Instance.code_dialogue_indexes && !Contexts.TryGetValue(editor, out _))
            return;
        Contexts.GetValue(editor, value => new EditorContext(value)).SetEnabled(Settings.Instance.code_dialogue_indexes && active);
    }

    internal static void RefreshAfterCompile(TextEditor editor, string compiledSource)
    {
        if (editor == null || !Settings.Instance.code_dialogue_indexes)
            return;
        Contexts.GetValue(editor, value => new EditorContext(value)).Refresh(compiledSource);
    }

    internal static void RefreshAfterLoad(TextEditor editor)
    {
        if (editor == null || !Settings.Instance.code_dialogue_indexes)
            return;
        Contexts.GetValue(editor, value => new EditorContext(value)).Refresh(editor.Document?.Text ?? string.Empty);
    }

    private sealed class EditorContext
    {
        private readonly TextEditor editor;
        private readonly DialogueAdorner adorner;
        private Dictionary<int, int> indexes = new();
        private AdornerLayer layer;
        private int revision;
        private bool enabled;

        internal EditorContext(TextEditor editor)
        {
            this.editor = editor;
            adorner = new DialogueAdorner(editor, () => indexes);
            editor.DocumentChanged += (_, _) =>
            {
                revision++;
                indexes = new();
                adorner.InvalidateVisual();
                if (enabled)
                    Refresh(editor.Document?.Text ?? string.Empty);
            };
            editor.DataContextChanged += (_, _) =>
            {
                revision++;
                indexes = new();
                adorner.InvalidateVisual();
            };
            editor.Loaded += (_, _) =>
            {
                if (enabled)
                {
                    Attach();
                    Refresh(editor.Document?.Text ?? string.Empty);
                }
            };
            editor.Unloaded += (_, _) =>
            {
                revision++;
                indexes = new();
                if (layer != null)
                    layer.Remove(adorner);
                layer = null;
            };
            editor.TextArea.TextView.VisualLinesChanged += (_, _) => adorner.InvalidateVisual();
            editor.TextArea.TextView.ScrollOffsetChanged += (_, _) => adorner.InvalidateVisual();
        }

        internal void SetEnabled(bool value)
        {
            if (enabled == value)
                return;
            enabled = value;
            revision++;
            if (!enabled)
            {
                indexes = new();
                adorner.InvalidateVisual();
                if (layer != null)
                {
                    layer.Remove(adorner);
                    layer = null;
                }
                return;
            }
            Attach();
            Refresh(editor.Document?.Text ?? string.Empty);
        }

        private void Attach()
        {
            if (layer != null || !editor.IsLoaded)
                return;
            try
            {
                layer = AdornerLayer.GetAdornerLayer(editor);
                layer?.Add(adorner);
            }
            catch
            {
                layer = null;
            }
        }

        internal void Refresh(string source)
        {
            if (!enabled)
                return;
            int requestedRevision = ++revision;
            var document = editor.Document;
            Task.Run(() => DialogueIndexParser.Calculate(source ?? string.Empty)).ContinueWith(task =>
            {
                if (task.Status != TaskStatus.RanToCompletion)
                    return;
                try
                {
                    editor.Dispatcher.BeginInvoke(new Action(() =>
                    {
                        if (!enabled || revision != requestedRevision || !ReferenceEquals(editor.Document, document))
                            return;
                        indexes = task.Result;
                        adorner.InvalidateVisual();
                    }), DispatcherPriority.Background);
                }
                catch
                {
                }
            }, TaskScheduler.Default);
        }
    }

    private sealed class DialogueAdorner : Adorner
    {
        private readonly TextEditor editor;
        private readonly Func<Dictionary<int, int>> getIndexes;

        internal DialogueAdorner(TextEditor editor, Func<Dictionary<int, int>> getIndexes) : base(editor)
        {
            this.editor = editor;
            this.getIndexes = getIndexes;
            IsHitTestVisible = false;
        }

        protected override void OnRender(DrawingContext drawingContext)
        {
            base.OnRender(drawingContext);
            var view = editor.TextArea?.TextView;
            if (view == null || !view.VisualLinesValid)
                return;
            var indexes = getIndexes();
            if (indexes.Count == 0)
                return;
            var folding = editor.TextArea.LeftMargins
                .FirstOrDefault(item => item.GetType().Name.Contains("FoldingMargin", StringComparison.Ordinal));
            if (folding is not FrameworkElement foldingMargin || foldingMargin.ActualWidth <= 0)
                return;
            Point marginOrigin = foldingMargin.TranslatePoint(new Point(0, 0), editor);
            Point textOrigin = view.TranslatePoint(new Point(0, 0), editor);
            var foreground = NativeTheme.brush(NativeTheme.color(NativeTheme.editor_color(Settings.Instance, "#FFD75F", "#0060A8", "#BD93F9"), "#FFD75F"));
            var typeface = new Typeface(editor.FontFamily, editor.FontStyle, editor.FontWeight, editor.FontStretch);
            double dip = VisualTreeHelper.GetDpi(this).PixelsPerDip;
            double labelLeft = marginOrigin.X + foldingMargin.ActualWidth + 6;
            drawingContext.PushOpacity(1.0);
            drawingContext.PushClip(new RectangleGeometry(new Rect(labelLeft, textOrigin.Y,
                32, Math.Max(0, view.ActualHeight))));
            try
            {
                foreach (var line in view.VisualLines)
                {
                    if (line.TextLines.Count == 0 ||
                        !indexes.TryGetValue(line.FirstDocumentLine.LineNumber, out int index))
                        continue;
                    string text = index.ToString(CultureInfo.InvariantCulture);
                    double size = Math.Min(Math.Max(8, editor.FontSize * 0.69),
                        Math.Max(7, (foldingMargin.ActualWidth - 2) / (text.Length * 0.57)));
                    var value = new FormattedText(text, CultureInfo.InvariantCulture,
                        FlowDirection.LeftToRight, typeface, size, foreground, dip);
                    double y = textOrigin.Y + line.GetTextLineVisualYPosition(
                        line.TextLines[0], VisualYPosition.TextTop) - view.ScrollOffset.Y;
                    double x = labelLeft;
                    drawingContext.DrawText(value, new Point(x, y));
                }
            }
            finally
            {
                drawingContext.Pop();
                drawingContext.Pop();
            }
        }
    }
}

internal sealed class DialogueIndexParser
{
    private const int Unknown = int.MinValue;
    private static readonly HashSet<string> SetCalls = new(StringComparer.Ordinal)
    {
        "c_msgset", "c_msgsetloc", "c_msgsetsub", "c_msgsetsubloc", "c_msgsetjp", "c_msgsetsubjp"
    };
    private static readonly HashSet<string> NextCalls = new(StringComparer.Ordinal)
    {
        "c_msgnext", "c_msgnextloc", "c_msgnextsub", "c_msgnextsubloc", "c_msgnextjp", "c_msgnextsubjp", "c_facenext"
    };

    private readonly string clean;
    private readonly List<int> lineStarts = new() { 0 };
    private readonly Dictionary<int, int?> labels = new();
    private int position;
    private int mutations;
    private int depth;

    private DialogueIndexParser(string source)
    {
        source ??= string.Empty;
        clean = Mask(source);
        for (int index = 0; index < source.Length; index++)
            if (source[index] == '\n')
                lineStarts.Add(index + 1);
    }

    internal static Dictionary<int, int> Calculate(string source)
    {
        var parser = new DialogueIndexParser(source);
        parser.ParseSequence(UnknownState(), false);
        var result = new Dictionary<int, int>();
        foreach (var entry in parser.labels)
            if (entry.Value.HasValue)
                result[entry.Key] = entry.Value.Value;
        return result;
    }

    private static HashSet<int> UnknownState() => new() { Unknown };

    private static HashSet<int> Clone(HashSet<int> state) => new(state);

    private static HashSet<int> Merge(HashSet<int> first, HashSet<int> second)
    {
        var combined = new HashSet<int>(first);
        combined.UnionWith(second);
        return combined.Count > 24 ? UnknownState() : combined;
    }

    private HashSet<int> ParseSequence(HashSet<int> state, bool stopAtBrace)
    {
        if (++depth > 120)
        {
            depth--;
            return UnknownState();
        }
        while (position < clean.Length)
        {
            SkipWhitespace();
            if (position >= clean.Length)
                break;
            if (clean[position] == '}')
            {
                position++;
                break;
            }
            int before = position;
            state = ParseStatement(state);
            if (position <= before)
                position++;
        }
        depth--;
        return state;
    }

    private HashSet<int> ParseStatement(HashSet<int> state)
    {
        SkipWhitespace();
        if (position >= clean.Length)
            return state;
        if (clean[position] == '{')
        {
            position++;
            return ParseSequence(state, true);
        }
        if (clean[position] == '#')
        {
            while (position < clean.Length && clean[position] != '\n')
                position++;
            return state;
        }
        int startOffset = position;
        string keyword = ReadWord();
        if (keyword is "case" or "default")
        {
            while (position < clean.Length && clean[position] != ':' && clean[position] != '}')
                position++;
            if (position < clean.Length && clean[position] == ':')
                position++;
            return state;
        }
        if (keyword == "if")
        {
            string condition = ReadParenthesized();
            bool? constant = condition.Trim() switch
            {
                "true" or "1" => true,
                "false" or "0" => false,
                _ => null
            };
            HashSet<int> whenTrue = ParseStatement(Clone(state));
            SkipWhitespace();
            HashSet<int> whenFalse = Clone(state);
            if (PeekWord() == "else")
            {
                ReadWord();
                whenFalse = ParseStatement(Clone(state));
            }
            return constant == true ? whenTrue : constant == false ? whenFalse : Merge(whenTrue, whenFalse);
        }
        if (keyword is "while" or "for" or "repeat" or "with" or "switch")
        {
            ReadParenthesized();
            int before = mutations;
            ParseStatement(UnknownState());
            return mutations == before ? state : UnknownState();
        }
        if (keyword == "do")
        {
            int before = mutations;
            ParseStatement(UnknownState());
            SkipWhitespace();
            if (PeekWord() == "until")
            {
                ReadWord();
                ReadParenthesized();
                SkipWhitespace();
                if (position < clean.Length && clean[position] == ';')
                    position++;
            }
            return mutations == before ? state : UnknownState();
        }
        if (keyword == "function")
        {
            SkipToFunctionBody();
            if (position < clean.Length && clean[position] == '{')
            {
                position++;
                ParseSequence(UnknownState(), true);
            }
            return state;
        }
        if (SetCalls.Contains(keyword) || NextCalls.Contains(keyword))
        {
            SkipWhitespace();
            if (position < clean.Length && clean[position] == '(')
            {
                int argumentStart = position + 1;
                int argumentEnd = SkipBalanced('(', ')');
                if (argumentEnd >= argumentStart)
                {
                    mutations++;
                    if (SetCalls.Contains(keyword))
                    {
                        int number = ParseFirstArgument(argumentStart, argumentEnd);
                        state = new HashSet<int> { number };
                    }
                    else
                    {
                        var next = new HashSet<int>();
                        foreach (int number in state)
                            next.Add(number == Unknown || number == int.MaxValue ? Unknown : number + 1);
                        state = next;
                    }
                    if (state.Count == 1)
                    {
                        foreach (int number in state)
                            if (number != Unknown)
                                AddLabel(LineAt(startOffset), number);
                    }
                }
            }
        }
        SkipStatementRemainder();
        return state;
    }

    private void AddLabel(int line, int number)
    {
        if (!labels.ContainsKey(line))
            labels[line] = number;
        else
            labels[line] = null;
    }

    private int LineAt(int offset)
    {
        int index = lineStarts.BinarySearch(Math.Max(0, offset));
        return (index >= 0 ? index : ~index - 1) + 1;
    }

    private int ParseFirstArgument(int start, int end)
    {
        int stop = start;
        int nesting = 0;
        while (stop < end)
        {
            char c = clean[stop];
            if (c == '(')
                nesting++;
            if (c == ')')
                nesting--;
            if (c == ',' && nesting == 0)
                break;
            stop++;
        }
        string value = clean.Substring(start, stop - start).Trim();
        return int.TryParse(value, NumberStyles.Integer, CultureInfo.InvariantCulture, out int number) && number != Unknown
            ? number : Unknown;
    }

    private string PeekWord()
    {
        int start = position;
        string value = ReadWord();
        position = start;
        return value;
    }

    private string ReadWord()
    {
        SkipWhitespace();
        int start = position;
        if (position >= clean.Length || !(char.IsLetter(clean[position]) || clean[position] == '_'))
            return string.Empty;
        position++;
        while (position < clean.Length && (char.IsLetterOrDigit(clean[position]) || clean[position] == '_'))
            position++;
        return clean.Substring(start, position - start);
    }

    private void SkipWhitespace()
    {
        while (position < clean.Length && char.IsWhiteSpace(clean[position]))
            position++;
    }

    private string ReadParenthesized()
    {
        SkipWhitespace();
        if (position >= clean.Length || clean[position] != '(')
            return string.Empty;
        int start = ++position;
        int nesting = 1;
        while (position < clean.Length && nesting > 0)
        {
            if (clean[position] == '(')
                nesting++;
            else if (clean[position] == ')')
                nesting--;
            position++;
        }
        return clean.Substring(start, Math.Max(0, position - start - 1));
    }

    private int SkipBalanced(char open, char close)
    {
        if (position >= clean.Length || clean[position] != open)
            return -1;
        int nesting = 0;
        while (position < clean.Length)
        {
            char current = clean[position++];
            if (current == open)
                nesting++;
            else if (current == close && --nesting == 0)
                return position - 1;
        }
        return -1;
    }

    private void SkipToFunctionBody()
    {
        while (position < clean.Length && clean[position] != '(' && clean[position] != '{' && clean[position] != ';')
            position++;
        if (position < clean.Length && clean[position] == '(')
            SkipBalanced('(', ')');
        SkipWhitespace();
        if (position < clean.Length && clean[position] == ':')
        {
            while (position < clean.Length && clean[position] != '{' && clean[position] != ';')
                position++;
        }
    }

    private void SkipStatementRemainder()
    {
        int nesting = 0;
        while (position < clean.Length)
        {
            char current = clean[position];
            if (current == '(' || current == '[' || current == '{')
                nesting++;
            else if (current == ')' || current == ']' || current == '}')
            {
                if (nesting == 0 && current == '}')
                    return;
                nesting = Math.Max(0, nesting - 1);
            }
            if (current == ';' && nesting == 0)
            {
                position++;
                return;
            }
            position++;
        }
    }

    private static string Mask(string source)
    {
        char[] result = source.ToCharArray();
        int position = 0;
        while (position < result.Length)
        {
            char current = source[position];
            if (current == '/' && position + 1 < result.Length && (source[position + 1] == '/' || source[position + 1] == '*'))
            {
                bool singleLine = source[position + 1] == '/';
                result[position++] = ' ';
                result[position++] = ' ';
                while (position < result.Length)
                {
                    if (singleLine && source[position] == '\n')
                        break;
                    if (!singleLine && source[position] == '*' && position + 1 < result.Length && source[position + 1] == '/')
                    {
                        result[position++] = ' ';
                        result[position++] = ' ';
                        break;
                    }
                    if (source[position] != '\n' && source[position] != '\r')
                        result[position] = ' ';
                    position++;
                }
                continue;
            }
            if (current == '"' || current == '\'')
            {
                char quote = current;
                result[position++] = ' ';
                while (position < result.Length)
                {
                    char value = source[position];
                    if (value == '\\' && position + 1 < result.Length)
                    {
                        result[position++] = ' ';
                        if (source[position] != '\n' && source[position] != '\r')
                            result[position] = ' ';
                        position++;
                        continue;
                    }
                    if (value != '\n' && value != '\r')
                        result[position] = ' ';
                    position++;
                    if (value == quote)
                        break;
                }
                continue;
            }
            position++;
        }
        return new string(result);
    }
}
