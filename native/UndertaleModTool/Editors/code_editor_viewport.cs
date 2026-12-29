using System;
using ICSharpCode.AvalonEdit;
using ICSharpCode.AvalonEdit.Editing;

namespace UndertaleModTool;

internal sealed class CodeEditorViewport
{
    internal int Line { get; private init; }
    internal int Column { get; private init; }
    internal double VerticalOffset { get; private init; }
    private double HorizontalOffset { get; init; }
    private int CaretOffset { get; init; }
    private int SelectionStart { get; init; }
    private int SelectionLength { get; init; }
    private int SourceLength { get; init; }
    private int SourceHash { get; init; }

    internal static CodeEditorViewport capture(TextEditor editor)
    {
        if (editor?.Document == null)
            return null;
        var caret = editor.TextArea.Caret;
        return new CodeEditorViewport
        {
            Line = caret.Line,
            Column = caret.Column,
            VerticalOffset = editor.VerticalOffset,
            HorizontalOffset = editor.HorizontalOffset,
            CaretOffset = editor.CaretOffset,
            SelectionStart = editor.SelectionStart,
            SelectionLength = editor.SelectionLength,
            SourceLength = editor.Document.TextLength,
            SourceHash = editor.Text.GetHashCode(StringComparison.Ordinal)
        };
    }

    internal bool source_matches(TextEditor editor) => editor?.Document != null &&
        SourceLength == editor.Document.TextLength &&
        SourceHash == editor.Text.GetHashCode(StringComparison.Ordinal);

    internal void restore(TextEditor editor)
    {
        if (editor?.Document == null)
            return;
        var document = editor.Document;
        bool sameSource = source_matches(editor);
        int offset;
        if (sameSource)
            offset = Math.Clamp(CaretOffset, 0, document.TextLength);
        else
        {
            var line = document.GetLineByNumber(Math.Clamp(Line, 1, document.LineCount));
            offset = line.Offset + Math.Clamp(Column - 1, 0, line.Length);
        }
        editor.TextArea.ClearSelection();
        editor.CaretOffset = offset;
        if (sameSource && SelectionLength > 0)
        {
            int start = Math.Clamp(SelectionStart, 0, document.TextLength);
            int end = start + Math.Clamp(SelectionLength, 0, document.TextLength - start);
            editor.TextArea.Selection = offset == start
                ? Selection.Create(editor.TextArea, end, start)
                : Selection.Create(editor.TextArea, start, end);
        }
        editor.UpdateLayout();
        if (double.IsFinite(VerticalOffset))
            editor.ScrollToVerticalOffset(Math.Max(0, VerticalOffset));
        if (double.IsFinite(HorizontalOffset))
            editor.ScrollToHorizontalOffset(Math.Max(0, HorizontalOffset));
        editor.UpdateLayout();
    }
}
