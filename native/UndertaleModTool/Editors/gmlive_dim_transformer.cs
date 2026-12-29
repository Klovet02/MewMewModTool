using System;
using System.Collections.Generic;
using System.Windows.Media;
using System.Windows.Threading;
using ICSharpCode.AvalonEdit;
using ICSharpCode.AvalonEdit.Document;
using ICSharpCode.AvalonEdit.Rendering;
using UndertaleModLib;
using UndertaleModTool.Collaboration;

namespace UndertaleModTool;

internal sealed class gmlive_dim_transformer : DocumentColorizingTransformer
{
    private const double dim_opacity = 0.65;
    private readonly TextEditor editor;
    private readonly Func<UndertaleData> get_data;
    private readonly Func<string> get_code_name;
    private readonly Func<bool> is_presenting;
    private readonly DispatcherTimer timer;
    private readonly Dictionary<(Color Color, double Opacity), Brush> cache = new();
    private HashSet<int> added_lines = new();
    private Dictionary<int, List<(int Start, int Length)>> modified_spans = new();
    private bool active;

    internal gmlive_dim_transformer(TextEditor editor, Func<UndertaleData> get_data,
        Func<string> get_code_name, Func<bool> is_presenting)
    {
        this.editor = editor;
        this.get_data = get_data;
        this.get_code_name = get_code_name;
        this.is_presenting = is_presenting;
        timer = new DispatcherTimer(DispatcherPriority.Background, editor.Dispatcher)
        {
            Interval = TimeSpan.FromMilliseconds(180)
        };
        timer.Tick += (_, _) => recompute();
        editor.Document.Changing += document_changing;
        editor.Document.Changed += (_, _) => schedule();
        editor.Loaded += (_, _) =>
        {
            active = true;
            refresh();
        };
        editor.Unloaded += (_, _) =>
        {
            active = false;
            timer.Stop();
        };
        active = editor.IsLoaded;
        refresh();
    }

    internal void refresh()
    {
        timer.Stop();
        var data = get_data();
        string code_name = get_code_name();
        if (data == null || string.IsNullOrEmpty(code_name) ||
            gmlive_mailbox.get_live_baseline(data, code_name) == null)
        {
            if (added_lines.Count != 0 || modified_spans.Count != 0)
            {
                added_lines = new();
                modified_spans = new();
                editor.TextArea.TextView.Redraw();
            }
            return;
        }
        if (active)
            recompute();
        else
            schedule();
    }

    private void document_changing(object sender, DocumentChangeEventArgs e)
    {
        if (is_presenting())
            return;
        var data = get_data();
        string code_name = get_code_name();
        if (data == null || string.IsNullOrEmpty(code_name))
            return;
        if (!gmlive_mailbox.has_active_target(data, code_name))
            return;
        gmlive_mailbox.record_live_baseline(data, code_name, editor.Document.Text);
    }

    private void schedule()
    {
        timer.Stop();
        if (!active)
            return;
        var data = get_data();
        string code_name = get_code_name();
        if (data == null || string.IsNullOrEmpty(code_name) ||
            gmlive_mailbox.get_live_baseline(data, code_name) == null)
        {
            if (added_lines.Count != 0 || modified_spans.Count != 0)
            {
                added_lines = new();
                modified_spans = new();
                editor.TextArea.TextView.Redraw();
            }
            return;
        }
        timer.Start();
    }

    private void recompute()
    {
        timer.Stop();
        var data = get_data();
        string code_name = get_code_name();
        string baseline = gmlive_mailbox.get_live_baseline(data, code_name);
        if (baseline == null || editor.Document == null)
        {
            added_lines = new();
            modified_spans = new();
            editor.TextArea.TextView.Redraw();
            return;
        }
        var diff = gml_conflict_diff.diff_lines(baseline, editor.Document.Text);
        added_lines = diff.added_lines;
        modified_spans = diff.right_intraline;
        editor.TextArea.TextView.Redraw();
    }

    private Brush dim_brush(Brush original)
    {
        original ??= editor.Foreground;
        if (original is not SolidColorBrush solid)
        {
            if (original == null)
                return null;
            Brush copy = (Brush)original.CloneCurrentValue();
            copy.Opacity *= dim_opacity;
            if (copy.CanFreeze)
                copy.Freeze();
            return copy;
        }
        var key = (solid.Color, solid.Opacity);
        if (cache.TryGetValue(key, out var cached))
            return cached;
        var faded = new SolidColorBrush(solid.Color)
        {
            Opacity = solid.Opacity * dim_opacity
        };
        if (faded.CanFreeze)
            faded.Freeze();
        cache[key] = faded;
        return faded;
    }

    internal bool is_dimmed_at(int offset)
    {
        if ((added_lines.Count == 0 && modified_spans.Count == 0) || editor.Document == null)
            return false;
        if (offset < 0 || offset > editor.Document.TextLength)
            return false;
        var line = editor.Document.GetLineByOffset(offset);
        if (modified_spans.TryGetValue(line.LineNumber, out var spans) && spans.Count > 0)
        {
            int col = offset - line.Offset;
            foreach (var span in spans)
                if (col >= span.Start && col < span.Start + span.Length)
                    return true;
            return false;
        }
        return added_lines.Contains(line.LineNumber) && offset >= line.Offset && offset < line.EndOffset;
    }

    protected override void ColorizeLine(DocumentLine line)
    {
        if (added_lines.Count == 0 && modified_spans.Count == 0)
            return;
        int line_number = line.LineNumber;
        if (modified_spans.TryGetValue(line_number, out var spans) && spans.Count > 0)
        {
            int line_start = line.Offset;
            int line_end = line.EndOffset;
            foreach (var span in spans)
            {
                int start = line_start + span.Start;
                int end = Math.Min(line_end, start + span.Length);
                if (start >= line_end || end <= start)
                    continue;
                ChangeLinePart(start, end, element =>
                    element.TextRunProperties.SetForegroundBrush(dim_brush(element.TextRunProperties.ForegroundBrush)));
            }
            return;
        }
        if (added_lines.Contains(line_number) && line.EndOffset > line.Offset)
        {
            ChangeLinePart(line.Offset, line.EndOffset, element =>
                element.TextRunProperties.SetForegroundBrush(dim_brush(element.TextRunProperties.ForegroundBrush)));
        }
    }
}
