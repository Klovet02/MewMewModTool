using System;
using System.Globalization;
using System.Linq;
using System.Runtime.CompilerServices;
using System.Windows;
using System.Windows.Media;
using ICSharpCode.AvalonEdit;
using ICSharpCode.AvalonEdit.Editing;

namespace UndertaleModTool;

internal static class StableLineNumberGutter
{
    private const string ReservedDigits = "9999";
    private static readonly ConditionalWeakTable<TextEditor, EditorState> States = new();

    internal static void Apply(TextEditor editor)
    {
        if (editor?.TextArea == null)
            return;
        States.GetValue(editor, value => new EditorState(value)).Refresh();
    }

    private sealed class EditorState
    {
        private readonly TextEditor editor;
        private LineNumberMargin lastMargin;
        private FontFamily lastFamily;
        private FontStyle lastStyle;
        private FontWeight lastWeight;
        private FontStretch lastStretch;
        private double lastSize = double.NaN;
        private double lastDpi = double.NaN;
        private double lastMinimumWidth = double.NaN;

        internal EditorState(TextEditor editor)
        {
            this.editor = editor;
            editor.Loaded += (_, _) => Refresh();
            editor.TextArea.LeftMargins.CollectionChanged += (_, _) => Refresh();
            editor.TextArea.TextView.VisualLinesChanged += (_, _) => Refresh();
        }

        internal void Refresh()
        {
            if (!editor.ShowLineNumbers)
                return;
            LineNumberMargin margin = editor.TextArea.LeftMargins
                .OfType<LineNumberMargin>().FirstOrDefault();
            if (margin == null)
                return;

            FontFamily family = editor.FontFamily;
            FontStyle style = editor.FontStyle;
            FontWeight weight = editor.FontWeight;
            FontStretch stretch = editor.FontStretch;
            double size = editor.FontSize;
            double dpi = VisualTreeHelper.GetDpi(editor).PixelsPerDip;

            if (ReferenceEquals(margin, lastMargin) &&
                Equals(family, lastFamily) && style == lastStyle &&
                weight == lastWeight && stretch == lastStretch &&
                size == lastSize && dpi == lastDpi &&
                margin.MinWidth == lastMinimumWidth)
                return;

            var digits = new FormattedText(ReservedDigits,
                CultureInfo.CurrentCulture, FlowDirection.LeftToRight,
                new Typeface(family, style, weight, stretch),
                size, Brushes.Black, dpi);
            double minimum = Math.Ceiling(digits.Width + 4);
            if (margin.MinWidth != minimum)
                margin.MinWidth = minimum;

            lastMargin = margin;
            lastFamily = family;
            lastStyle = style;
            lastWeight = weight;
            lastStretch = stretch;
            lastSize = size;
            lastDpi = dpi;
            lastMinimumWidth = minimum;
        }
    }
}
