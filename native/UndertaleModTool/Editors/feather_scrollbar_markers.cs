using System;
using System.Collections.Generic;
using System.Linq;
using System.Windows;
using System.Windows.Media;
using System.Windows.Input;
using ICSharpCode.AvalonEdit;

namespace UndertaleModTool;

internal sealed class FeatherDiagnosticRail : FrameworkElement
{
    private const double ScrollbarGap = 17.0;
    private readonly TextEditor editor;
    private readonly FeatherEditorDiagnostics owner;
    private List<FeatherDiagnostic> diagnostics = new();

    internal FeatherDiagnosticRail(TextEditor editor, FeatherEditorDiagnostics owner)
    {
        this.editor = editor;
        this.owner = owner;
        HorizontalAlignment = HorizontalAlignment.Stretch;
        VerticalAlignment = VerticalAlignment.Stretch;
        System.Windows.Controls.ToolTipService.SetInitialShowDelay(this, 80);
    }

    internal void SetDiagnostics(IEnumerable<FeatherDiagnostic> values)
    {
        diagnostics = values?.ToList() ?? new();
        ToolTip = null;
        Cursor = null;
        InvalidateVisual();
    }

    private Rect GetDiagnosticRailRect()
    {
        if (!Settings.Instance.feather_diag_scrollbar || ActualWidth < 80 || ActualHeight < 40)
            return Rect.Empty;
        double height = Math.Max(20, ActualHeight - 8);
        double left = Math.Max(0, ActualWidth - ScrollbarGap - 6);
        return new Rect(left, 4, 4, height);
    }

    private Rect get_hit_rect()
    {
        Rect rail = GetDiagnosticRailRect();
        return rail.IsEmpty ? Rect.Empty : new Rect(Math.Max(0, rail.Left - 4), rail.Top, 12, rail.Height);
    }

    private double marker_y(int line, int lineCount, Rect rail)
    {
        int clamped = Math.Max(1, Math.Min(line, lineCount));
        return rail.Top + ((clamped - 0.5) / lineCount) * rail.Height;
    }

    protected override HitTestResult HitTestCore(PointHitTestParameters hitTestParameters)
    {
        Rect hit = get_hit_rect();
        return owner.has_current_diagnostics() && !hit.IsEmpty && hit.Contains(hitTestParameters.HitPoint)
            ? new PointHitTestResult(this, hitTestParameters.HitPoint) : null;
    }

    private List<FeatherDiagnostic> nearby(Point point, Rect hit)
    {
        if (hit.IsEmpty || !hit.Contains(point) || !owner.has_current_diagnostics() || diagnostics.Count == 0 || editor.Document == null)
            return null;
        int count = Math.Max(1, editor.Document.LineCount);
        var matches = diagnostics
            .Select(d => (Diag: d, Dist: Math.Abs(marker_y(d.Line, count, hit) - point.Y)))
            .Where(x => x.Dist <= 8.0)
            .OrderBy(x => x.Dist)
            .ThenBy(x => x.Diag.Line)
            .Select(x => x.Diag)
            .Take(6)
            .ToList();
        return matches.Count > 0 ? matches : null;
    }

    protected override void OnMouseLeftButtonDown(MouseButtonEventArgs e)
    {
        base.OnMouseLeftButtonDown(e);
        if (nearby(e.GetPosition(this), get_hit_rect()) is { Count: > 0 } matches)
        {
            owner.navigate(matches[0]);
            e.Handled = true;
        }
    }

    protected override void OnMouseMove(MouseEventArgs e)
    {
        base.OnMouseMove(e);
        var matches = nearby(e.GetPosition(this), get_hit_rect());
        if (matches != null)
        {
            Cursor = Cursors.Hand;
            ToolTip = string.Join("\n\n", matches.Select(d =>
                d.Code + ": " + d.Severity + ": line " + d.Line + "\n" + d.Message));
        }
        else
        {
            Cursor = null;
            ToolTip = null;
        }
    }

    protected override void OnMouseLeave(MouseEventArgs e)
    {
        base.OnMouseLeave(e);
        Cursor = null;
        ToolTip = null;
    }

    protected override void OnRender(DrawingContext drawingContext)
    {
        base.OnRender(drawingContext);
        if (!owner.has_current_diagnostics() || editor.Document == null)
            return;
        Rect rail = GetDiagnosticRailRect();
        if (!rail.IsEmpty && diagnostics.Count > 0)
        {
            int lineCount = Math.Max(1, editor.Document.LineCount);
            var error = new SolidColorBrush(NativeTheme.color(Settings.Instance.ActiveCodeNumberColor, "#FF6464"));
            var warning = new SolidColorBrush(NativeTheme.color(Settings.Instance.ActiveRainbowBracketColor1, "#FFD75F"));
            var suggestion = new SolidColorBrush(NativeTheme.color(Settings.Instance.ActiveRainbowBracketColor3, "#5FD7FF"));
            if (error.CanFreeze)
                error.Freeze();
            if (warning.CanFreeze)
                warning.Freeze();
            if (suggestion.CanFreeze)
                suggestion.Freeze();

            foreach (var group in diagnostics.GroupBy(x => new { x.Line, x.Severity }))
            {
                int line = Math.Max(1, Math.Min(group.Key.Line, lineCount));
                double y = rail.Top + ((line - 0.5) / lineCount) * rail.Height;
                Brush brush = group.Key.Severity == "Error" ? error : group.Key.Severity == "Warning" ? warning : suggestion;
                drawingContext.DrawRectangle(brush, null, new Rect(rail.Left, Math.Max(rail.Top, y - 1.25), rail.Width, 2.5));
            }
        }
    }
}
