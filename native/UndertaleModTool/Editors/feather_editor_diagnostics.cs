using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Threading;
using ICSharpCode.AvalonEdit;
using ICSharpCode.AvalonEdit.Document;
using ICSharpCode.AvalonEdit.Rendering;
using UndertaleModLib;
using UndertaleModLib.Models;

namespace UndertaleModTool;

internal sealed class FeatherEditorDiagnostics : IBackgroundRenderer
{
    private readonly TextEditor editor;
    private readonly Func<UndertaleData> get_data;
    private readonly Func<UndertaleCode> get_code;
    private readonly Func<bool> can_read;
    private readonly Func<string> get_previous_source;
    private readonly DispatcherTimer timer;
    private long scan_generation;
    private long analysis_revision;
    private int analysis_settings;
    private ITextSourceVersion version;
    private UndertaleData data;
    private UndertaleCode code;
    private string source;
    private string previous_source;
    private List<FeatherDiagnostic> raw = new();
    private List<FeatherDiagnostic> shown = new();
    private FeatherProblemsAdorner problems;
    private FeatherDiagnosticRail rail;

    internal void attach_ui(Action full_view)
    {
        if (editor.Parent is not Grid grid || problems != null)
            return;
        rail = new FeatherDiagnosticRail(editor, this);
        problems = new FeatherProblemsAdorner(editor, this, full_view);
        grid.Children.Add(rail);
        grid.Children.Add(problems);
        refresh_ui();
    }

    private void refresh_ui()
    {
        if (problems != null)
        {
            problems.Visibility = Settings.Instance.feather_problems_panel ? Visibility.Visible : Visibility.Collapsed;
            if (!feather_autoscan.ShouldAnalyze(editor.Document?.TextLength ?? 0, false) && !current())
                problems.diagnostic_donot();
            else
                problems.SetDiagnostics(current() ? shown : null);
        }
        if (rail != null)
        {
            rail.Visibility = Settings.Instance.feather_diag_scrollbar ? Visibility.Visible : Visibility.Collapsed;
            rail.SetDiagnostics(current() ? shown : null);
        }
    }

    internal void toggle_problems()
    {
        if (problems != null && Settings.Instance.feather_problems_panel)
            problems.SetExpanded(!problems.IsExpanded);
    }

    internal bool has_current_diagnostics() => current();

    internal void navigate(FeatherDiagnostic diagnostic)
    {
        if (!current() || !shown.Contains(diagnostic))
            return;
        editor.CaretOffset = Math.Clamp(diagnostic.Offset, 0, editor.Document.TextLength);
        editor.ScrollToLine(editor.Document.GetLineByOffset(editor.CaretOffset).LineNumber);
        editor.Focus();
    }

    internal FeatherEditorDiagnostics(TextEditor editor, Func<UndertaleData> get_data, Func<UndertaleCode> get_code, Func<bool> can_read, Func<string> get_previous_source)
    {
        this.editor = editor;
        this.get_data = get_data;
        this.get_code = get_code;
        this.can_read = can_read;
        this.get_previous_source = get_previous_source;
        timer = new DispatcherTimer(DispatcherPriority.Background, editor.Dispatcher)
        {
            Interval = TimeSpan.FromMilliseconds(950)
        };
        timer.Tick += async (_, _) =>
        {
            timer.Stop();
            if (!can_read())
            {
                if (editor.IsLoaded && get_data() != null && get_code() != null)
                    timer.Start();
                return;
            }
            await scan(false);
        };
        editor.TextChanged += (_, _) => refresh(false);
        editor.DocumentChanged += (_, _) => refresh(false);
        editor.DataContextChanged += (_, _) => refresh(false);
        editor.Loaded += (_, _) => refresh(true);
        editor.Unloaded += (_, _) =>
        {
            timer.Stop();
            clear();
        };
        editor.TextArea.Caret.PositionChanged += (_, _) =>
        {
            if (current())
                present();
        };
        editor.TextArea.TextView.BackgroundRenderers.Add(this);
    }

    internal void refresh(bool force)
    {
        timer.Stop();
        clear();
        if (!editor.IsLoaded || get_data() == null || get_code() == null)
            return;
        if ((Settings.Instance.feather_diag_underline || Settings.Instance.FunnyFeather || Settings.Instance.feather_problems_panel || Settings.Instance.feather_diag_scrollbar) &&
            (force || Settings.Instance.FeatherLiveDiagnostics) &&
            feather_autoscan.ShouldAnalyze(editor.Document?.TextLength ?? 0, false))
            timer.Start();
    }

    private bool current() => version != null && can_read() && editor.IsLoaded && !editor.IsReadOnly &&
        ReferenceEquals(version, editor.Document?.Version) &&
        ReferenceEquals(data, get_data()) && ReferenceEquals(code, get_code()) &&
        data.compilation_revision == analysis_revision && FeatherDiagnostics.settings_mask() == analysis_settings &&
        previous_source == get_previous_source();

    private void clear()
    {
        scan_generation++;
        version = null;
        data = null;
        code = null;
        source = null;
        previous_source = null;
        raw.Clear();
        shown.Clear();
        FunnyFeather.clear(editor);
        refresh_ui();
        editor.TextArea.TextView.InvalidateLayer(KnownLayer.Background);
    }

    internal async Task scan(bool explicitlyRequested)
    {
        if (!can_read() || !editor.IsLoaded || editor.IsReadOnly || editor.Document == null ||
            get_data() is not UndertaleData currentData || get_code() is not UndertaleCode currentCode ||
            !feather_autoscan.ShouldAnalyze(editor.Document.TextLength, explicitlyRequested))
            return;
        timer.Stop();
        long generation = ++scan_generation;
        var document = editor.Document;
        var currentVersion = document.Version;
        long revision = currentData.compilation_revision;
        int settings = FeatherDiagnostics.settings_mask();
        string resource = currentCode.Name?.Content;
        string previousSource = get_previous_source();
        bool is_current() => generation == scan_generation && can_read() && editor.IsLoaded && !editor.IsReadOnly &&
            ReferenceEquals(document, editor.Document) && ReferenceEquals(currentVersion, document.Version) &&
            ReferenceEquals(currentData, get_data()) && ReferenceEquals(currentCode, get_code()) &&
            resource == currentCode.Name?.Content && revision == currentData.compilation_revision &&
            settings == FeatherDiagnostics.settings_mask() && previousSource == get_previous_source();
        try
        {
            string currentSource = document.Text;
            var result = explicitlyRequested
                ? await FeatherDiagnostics.analyze_async(currentSource, currentData, resource, CancellationToken.None, is_current, previousSource)
                : FeatherDiagnostics.analyze(currentSource, currentData, resource, previousSource);
            if (!is_current())
                return;
            version = currentVersion;
            analysis_revision = revision;
            analysis_settings = settings;
            data = currentData;
            code = currentCode;
            source = currentSource;
            previous_source = previousSource;
            raw = result;
            present();
        }
        catch (OperationCanceledException)
        {
        }
        catch (Exception error)
        {
            if (generation == scan_generation)
                clear();
            error_log.Report(nameof(FeatherDiagnostics) + ": ", error);
        }
    }

    private void present()
    {
        if (!current())
            return;
        IEnumerable<FeatherDiagnostic> values = raw;
        if (Settings.Instance.feather_delay_edit && editor.Document.LineCount > 0)
        {
            int line = editor.Document.GetLineByOffset(Math.Clamp(editor.CaretOffset, 0, editor.Document.TextLength)).LineNumber;
            values = values.Where(value => !(value.Code.StartsWith("MMF1", StringComparison.Ordinal) && value.Line == line));
        }
        var next = values.ToList();
        bool changed = !shown.SequenceEqual(next);
        shown = next;
        refresh_ui();
        if (changed)
            FunnyFeather.update(editor, shown);
        editor.TextArea.TextView.InvalidateLayer(KnownLayer.Background);
    }

    internal FeatherDiagnostic diagnostic_at(int offset)
    {
        if (!Settings.Instance.feather_diag_underline || !current())
            return null;
        foreach (var diagnostic in shown)
        {
            int start = Math.Clamp(diagnostic.Offset, 0, source.Length);
            int length = FeatherDiagnostics.GetFeatherDiagnosticSpanLength(source, start);
            if (offset >= start && offset < start + Math.Max(1, length))
                return diagnostic;
        }
        return null;
    }

    public KnownLayer Layer => KnownLayer.Background;

    public void Draw(TextView textView, DrawingContext drawingContext)
    {
        if (Settings.Instance.feather_diag_underline && current() && textView.VisualLinesValid && shown.Count > 0)
            DrawFeatherDiagnostics(textView, drawingContext, NativeTheme.current(Settings.Instance));
    }

    private void DrawFeatherDiagnostics(ICSharpCode.AvalonEdit.Rendering.TextView textView, DrawingContext drawingContext, NativeTheme.Palette palette)
    {
        int visibleStart = 0;
        int visibleEnd = editor.Document.TextLength;
        if (textView.VisualLines.Count > 0)
        {
            visibleStart = textView.VisualLines[0].FirstDocumentLine.Offset;
            visibleEnd = textView.VisualLines[textView.VisualLines.Count - 1].LastDocumentLine.EndOffset;
        }
        string text = source ?? string.Empty;
        foreach (var diagnostic in shown)
        {
            int start = Math.Max(0, Math.Min(diagnostic.Offset, text.Length));
            if (start >= text.Length || start > visibleEnd)
                continue;
            int length = FeatherDiagnostics.GetFeatherDiagnosticSpanLength(text, start);
            int end = Math.Min(text.Length, start + Math.Max(1, length));
            if (end < visibleStart)
                continue;

            Color color = diagnostic.Severity == "Error"
                ? Color.FromRgb(255, 92, 92)
                : diagnostic.Severity == "Warning"
                    ? Color.FromRgb(255, 194, 82)
                    : palette.Highlight;
            var brush = new SolidColorBrush(color);
            var pen = new Pen(brush, 1.35) { DashStyle = DashStyles.Dot };
            if (brush.CanFreeze)
                brush.Freeze();
            if (pen.CanFreeze)
                pen.Freeze();
            var segment = new ICSharpCode.AvalonEdit.Document.TextSegment { StartOffset = start, Length = Math.Max(1, end - start) };
            foreach (Rect rect in ICSharpCode.AvalonEdit.Rendering.BackgroundGeometryBuilder.GetRectsForSegment(textView, segment))
            {
                double y = Math.Max(rect.Top, rect.Bottom - 1.2);
                drawingContext.DrawLine(pen, new Point(rect.Left, y), new Point(rect.Right, y));
            }
        }
    }
}
