using System;
using System.Linq;
using System.Runtime.InteropServices;
using System.Text.RegularExpressions;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Input;
using ICSharpCode.AvalonEdit;
using UndertaleModLib;
using UndertaleModLib.Compiler;
using UndertaleModLib.Models;

namespace UndertaleModTool;

public partial class UndertaleCodeEditor
{
    private bool handle_edit_cmd(KeyEventArgs e)
    {
        if (e.Handled || !DecompiledEditor.TextArea.IsKeyboardFocused || DecompiledEditor.Document == null)
            return false;
        var editor = DecompiledEditor;
        Key key = e.Key == Key.System ? e.SystemKey : e.Key;
        ModifierKeys modifiers = Keyboard.Modifiers;
        const ModifierKeys ctrl = ModifierKeys.Control;
        const ModifierKeys shift = ModifierKeys.Shift;
        const ModifierKeys alt = ModifierKeys.Alt;
        Action action = null;
        if ((modifiers == ctrl || modifiers == (ctrl | shift)) && get_slot(key, out int slot))
            action = () => { if (!e.IsRepeat) { if (modifiers.HasFlag(shift)) SetOrToggle(slot); else _ = Jump(slot); } };
        else if (key == Key.Enter && modifiers == (ctrl | shift))
            action = () => { if (!e.IsRepeat) _ = CompileCommandBody(this, EventArgs.Empty); };
        else if (key == Key.Enter && modifiers == (ctrl | alt))
            action = () => { if (!e.IsRepeat) _ = force_recompile(); };
        else if ((key == Key.OemMinus || key == Key.Subtract) && (modifiers == ctrl || modifiers == (ctrl | shift)))
            action = () => { if (!e.IsRepeat) _ = navigate_location_history(modifiers.HasFlag(shift)); };
        else if ((key == Key.D3 || key == Key.NumPad3) && modifiers == alt)
            action = () => { if (!e.IsRepeat) show_declarations(); };
        else if (key == Key.F1 && modifiers == shift)
            action = () => { if (!e.IsRepeat) _ = show_find_usages(); };
        else if (key == Key.F1 && modifiers == ModifierKeys.None)
            action = () => { if (!e.IsRepeat) _ = navigate_definition(); };
        else if ((key == Key.Home || key == Key.End) && modifiers == (ctrl | alt))
            action = () => { if (!e.IsRepeat) _ = navigate_document_boundary(key == Key.End); };
        else if (key == Key.M && modifiers == (ctrl | alt))
            action = () => feather_diagnostics?.toggle_problems();
        else if (key == Key.K && (modifiers == ctrl || modifiers == (ctrl | shift)))
            action = () => SetEditorLineComments(editor, modifiers.HasFlag(shift));
        else if (key == Key.J && modifiers == ctrl)
            action = () => JoinEditorLines(editor);
        else if (key == Key.D && modifiers == ctrl)
            action = () => DuplicateEditorLines(editor);
        else if (key == Key.L && modifiers == (ctrl | shift) && editor.SelectionLength == 0)
            action = () => DeleteCurrentGameMakerLine(editor);
        else if (editor.SelectionLength == 0 && ((key == Key.C && modifiers == ctrl) || (key == Key.Insert && modifiers == ctrl)))
            action = () => CopyCurrentGameMakerLine(editor);
        else if (editor.SelectionLength == 0 && ((key == Key.X && modifiers == ctrl) || (key == Key.Delete && modifiers == shift)))
            action = () => CutCurrentGameMakerLine(editor);
        else if (key == Key.U && (modifiers == ctrl || modifiers == (ctrl | shift)))
            action = () => convert_editor_selection_case(editor, modifiers.HasFlag(shift));
        else if (key == Key.U && (modifiers == (ctrl | alt) || (modifiers == (alt | shift) && editor.SelectionLength > 0)))
            action = () => convert_editor_selection_named_case(editor, modifiers == (ctrl | alt));
        else if (key == Key.OemOpenBrackets && modifiers == ctrl)
            action = () => JumpToMatchingBrace(editor);
        else if ((key == Key.Up || key == Key.Down) && modifiers == (ctrl | alt))
            action = () => navigate_code_region(editor, key == Key.Down);
        if (action == null)
            return false;
        e.Handled = true;
        action();
        return true;
    }

    private async Task force_recompile()
    {
        if (mainWindow.Data != null && CurrentDecompiled?.Name?.Content is string liveName &&
            gmlive_mailbox.has_active_target(mainWindow.Data, liveName) && DecompiledEditor?.Document != null)
        {
            LoaderDialog dialog = new("Sending to Live", "Sending to Live, please wait...")
            {
                Owner = Window.GetWindow(this),
                PreventClose = true
            };
            try
            {
                _ = Dispatcher.BeginInvoke(() =>
                {
                    if (!dialog.IsClosed)
                        dialog.show_dialog_safe();
                });

                if (!gmlive_mailbox.push_update(mainWindow.Data, liveName, DecompiledEditor.Document.Text, out string requestId, out string err))
                {
                    if (!string.IsNullOrEmpty(err))
                        mainWindow.append_message("Error in " + liveName + ": " + err);
                    dialog.StatusText = string.IsNullOrEmpty(err) ? "Failed to send." : err;
                    await Task.Delay(900);
                    return;
                }

                var reply = await gmlive_mailbox.wait_for_reply(mainWindow.Data, requestId, 60000);
                dialog.StatusText = reply.Message;
                if (reply.TimedOut)
                    mainWindow.append_message("Timed out sending " + liveName + " to Live.");
                await Task.Delay(reply.Ok ? 450 : 900);
            }
            finally
            {
                dialog.close_safe();
            }
            return;
        }
        if (!can_show_history || !mainWindow.can_read_editor_metadata || DisassemblyChanged ||
            !mainWindow.CanSave || !mainWindow.CanSafelySave ||
            mainWindow.find_other_dirty_copy_for_extract(this, CurrentDecompiled, out _))
            return;
        if (!get_live_feather_src(mainWindow.Data, CurrentDecompiled, out _))
            return;
        DecompiledChanged = true;
        DecompiledFocused = true;
        await CompileCommandBody(this, EventArgs.Empty);
    }

    private static void navigate_code_region(TextEditor editor, bool next)
    {
        if (editor?.Document == null || editor.Document.TextLength == 0)
            return;
        var foldings = GmlFolding.CreateGmlFoldings(editor.Text)
            .Select(x => x.StartOffset)
            .Distinct()
            .OrderBy(x => x)
            .ToList();
        if (foldings.Count == 0)
            return;
        int caret = Math.Max(0, Math.Min(editor.CaretOffset, editor.Document.TextLength));
        int target = next
            ? foldings.Where(x => x > caret).DefaultIfEmpty(-1).First()
            : foldings.Where(x => x < caret).DefaultIfEmpty(-1).Last();
        if (target < 0 || target > editor.Document.TextLength)
            return;
        editor.CaretOffset = target;
        editor.SelectionLength = 0;
        editor.ScrollToLine(editor.Document.GetLineByOffset(target).LineNumber);
        editor.Focus();
    }

    private static bool set_clipboard_text(string text, string operation)
    {
        try
        {
            Clipboard.SetText(text);
            return true;
        }
        catch (ExternalException error)
        {
            error_log.Report(operation + ": ", error);
            return false;
        }
    }

    private static void CopyCurrentGameMakerLine(ICSharpCode.AvalonEdit.TextEditor editor)
    {
        if (editor?.Document == null)
            return;
        var document = editor.Document;
        int caret = Math.Max(0, Math.Min(editor.CaretOffset, document.TextLength));
        var line = document.GetLineByOffset(caret);
        string content = document.GetText(line.Offset, line.Length);
        if (string.IsNullOrWhiteSpace(content))
            return;

        string clipboardText = document.GetText(line.Offset, line.TotalLength);
        if (line.DelimiterLength == 0)
            clipboardText += DetectEditorNewLine(document);
        if (string.IsNullOrEmpty(clipboardText))
            return;
        set_clipboard_text(clipboardText, nameof(CopyCurrentGameMakerLine));
    }

    private static void CutCurrentGameMakerLine(ICSharpCode.AvalonEdit.TextEditor editor)
    {
        if (editor?.Document == null || editor.IsReadOnly)
            return;

        var document = editor.Document;
        int caret = Math.Max(0, Math.Min(editor.CaretOffset, document.TextLength));
        var line = document.GetLineByOffset(caret);
        string content = document.GetText(line.Offset, line.Length);

        if (!string.IsNullOrWhiteSpace(content))
        {
            string clipboardText = document.GetText(line.Offset, line.TotalLength);
            if (line.DelimiterLength == 0)
                clipboardText += DetectEditorNewLine(document);
            if (!string.IsNullOrEmpty(clipboardText) &&
                !set_clipboard_text(clipboardText, nameof(CutCurrentGameMakerLine)))
                return;
        }

        int removeStart = line.Offset;
        int removeLength = line.TotalLength;
        int newCaret = line.Offset;

        if (line.DelimiterLength == 0 && line.PreviousLine != null)
        {
            removeStart = line.PreviousLine.EndOffset;
            removeLength = document.TextLength - removeStart;
            newCaret = line.PreviousLine.EndOffset;
        }

        if (removeLength > 0)
            document.Remove(removeStart, removeLength);

        editor.Select(0, 0);
        editor.CaretOffset = Math.Max(0, Math.Min(newCaret, document.TextLength));
        editor.Focus();
    }

    private static void DeleteCurrentGameMakerLine(ICSharpCode.AvalonEdit.TextEditor editor)
    {
        if (editor?.Document == null || editor.IsReadOnly)
            return;

        var document = editor.Document;
        int caret = Math.Max(0, Math.Min(editor.CaretOffset, document.TextLength));
        var line = document.GetLineByOffset(caret);
        int removeStart = line.Offset;
        int removeLength = line.TotalLength;
        int newCaret = line.Offset;

        if (line.DelimiterLength == 0 && line.PreviousLine != null)
        {
            removeStart = line.PreviousLine.EndOffset;
            removeLength = document.TextLength - removeStart;
            newCaret = line.PreviousLine.EndOffset;
        }

        if (removeLength > 0)
            document.Remove(removeStart, removeLength);

        editor.Select(0, 0);
        editor.CaretOffset = Math.Max(0, Math.Min(newCaret, document.TextLength));
        editor.Focus();
    }

    private static bool SelectionNeedsStrictComment(ICSharpCode.AvalonEdit.TextEditor editor)
    {
        if (editor?.Document == null || editor.SelectionLength <= 0)
            return false;
        int start = Math.Max(0, Math.Min(editor.SelectionStart, editor.Document.TextLength));
        int end = Math.Max(start, Math.Min(editor.Document.TextLength, start + editor.SelectionLength));
        if (end <= start)
            return false;

        var first = editor.Document.GetLineByOffset(start);
        var last = editor.Document.GetLineByOffset(Math.Max(start, end - 1));
        return start > first.Offset || end < last.EndOffset;
    }

    private static bool toggle_comment(ICSharpCode.AvalonEdit.TextEditor editor, bool uncomment)
    {
        if (editor?.Document == null || editor.IsReadOnly || editor.SelectionLength <= 0)
            return false;

        var document = editor.Document;
        int start = Math.Max(0, Math.Min(editor.SelectionStart, document.TextLength));
        int length = Math.Max(0, Math.Min(editor.SelectionLength, document.TextLength - start));
        int end = start + length;
        if (length <= 0)
            return false;

        if (!uncomment)
        {
            if (!SelectionNeedsStrictComment(editor))
                return false;
            using (document.RunUpdate())
            {
                document.Insert(end, "*/");
                document.Insert(start, "/*");
            }
            editor.Select(start + 2, length);
            editor.CaretOffset = start + 2 + length;
            editor.Focus();
            return true;
        }

        string selected = document.GetText(start, length);
        if (selected.StartsWith("/*", StringComparison.Ordinal) &&
            selected.EndsWith("*/", StringComparison.Ordinal) && selected.Length >= 4)
        {
            string inner = selected.Substring(2, selected.Length - 4);
            document.Replace(start, length, inner);
            editor.Select(start, inner.Length);
            editor.CaretOffset = start + inner.Length;
            editor.Focus();
            return true;
        }

        if (start >= 2 && end + 2 <= document.TextLength &&
            document.GetText(start - 2, 2) == "/*" && document.GetText(end, 2) == "*/")
        {
            using (document.RunUpdate())
            {
                document.Remove(end, 2);
                document.Remove(start - 2, 2);
            }
            editor.Select(start - 2, length);
            editor.CaretOffset = start - 2 + length;
            editor.Focus();
            return true;
        }

        return false;
    }

    private static void SetEditorLineComments(ICSharpCode.AvalonEdit.TextEditor editor, bool uncomment)
    {
        if (editor?.Document == null || editor.IsReadOnly)
            return;

        var document = editor.Document;
        bool hadSelection = editor.SelectionLength > 0;
        if (hadSelection && Settings.Instance.code_strict_comment)
        {
            if (uncomment)
            {
                if (toggle_comment(editor, true))
                    return;
            }
            else if (toggle_comment(editor, false))
            {
                return;
            }
        }

        int selectionStart = editor.SelectionStart;
        int selectionEnd = selectionStart + editor.SelectionLength;
        var first = document.GetLineByOffset(Math.Max(0, Math.Min(selectionStart, document.TextLength)));
        var last = hadSelection
            ? document.GetLineByOffset(Math.Max(selectionStart, Math.Min(document.TextLength, selectionEnd) - 1))
            : first;
        int firstLineNumber = first.LineNumber;
        int lastLineNumber = last.LineNumber;
        int originalCaret = Math.Max(0, Math.Min(editor.CaretOffset, document.TextLength));
        int caretLine = document.GetLineByOffset(originalCaret).LineNumber;
        int adjustedCaret = originalCaret;

        using (document.RunUpdate())
        {
            for (int lineNumber = lastLineNumber; lineNumber >= firstLineNumber; lineNumber--)
            {
                var line = document.GetLineByNumber(lineNumber);
                string text = document.GetText(line.Offset, line.Length);
                if (uncomment)
                {
                    int indent = GetLeadingWhitespace(text).Length;
                    if (indent + 1 < text.Length && text[indent] == '/' && text[indent + 1] == '/')
                    {
                        int remove = 2;
                        if (indent + 2 < text.Length && text[indent + 2] == ' ')
                            remove++;
                        int editOffset = line.Offset + indent;
                        if (!hadSelection && lineNumber == caretLine && adjustedCaret > editOffset)
                            adjustedCaret -= Math.Min(remove, adjustedCaret - editOffset);
                        document.Remove(editOffset, remove);
                    }
                }
                else
                {
                    int indent = string.IsNullOrWhiteSpace(text) ? 0 : GetLeadingWhitespace(text).Length;
                    string marker = string.IsNullOrWhiteSpace(text) ? "//" : "// ";
                    int editOffset = line.Offset + indent;
                    if (!hadSelection && lineNumber == caretLine && adjustedCaret >= editOffset)
                        adjustedCaret += marker.Length;
                    document.Insert(editOffset, marker);
                }
            }
        }

        if (hadSelection)
        {
            var newFirst = document.GetLineByNumber(Math.Min(firstLineNumber, document.LineCount));
            var newLast = document.GetLineByNumber(Math.Min(lastLineNumber, document.LineCount));
            int end = newLast.EndOffset;
            editor.Select(newFirst.Offset, Math.Max(0, end - newFirst.Offset));
            editor.CaretOffset = end;
        }
        else
        {
            editor.Select(0, 0);
            editor.CaretOffset = Math.Max(0, Math.Min(adjustedCaret, document.TextLength));
        }
        editor.Focus();
    }

    private static string DetectEditorNewLine(ICSharpCode.AvalonEdit.Document.TextDocument document)
    {
        if (document == null || document.TextLength == 0)
            return Environment.NewLine;
        string text = document.Text;
        int lf = text.IndexOf('\n');
        if (lf >= 0)
            return lf > 0 && text[lf - 1] == '\r' ? "\r\n" : "\n";
        return text.IndexOf('\r') >= 0 ? "\r" : Environment.NewLine;
    }

    private static void DuplicateEditorLines(ICSharpCode.AvalonEdit.TextEditor editor)
    {
        if (editor?.Document == null || editor.IsReadOnly)
            return;

        var document = editor.Document;
        bool hadSelection = editor.SelectionLength > 0;
        int selectionStart = editor.SelectionStart;
        int selectionEnd = selectionStart + editor.SelectionLength;
        var firstLine = document.GetLineByOffset(Math.Max(0, Math.Min(selectionStart, document.TextLength)));
        var lastLine = hadSelection
            ? document.GetLineByOffset(Math.Max(selectionStart, Math.Min(document.TextLength, selectionEnd) - 1))
            : firstLine;
        int start = firstLine.Offset;
        int end = lastLine.Offset + lastLine.TotalLength;
        int contentEnd = lastLine.EndOffset;
        int oldCaret = editor.CaretOffset;
        int oldColumn = Math.Max(0, oldCaret - firstLine.Offset);
        string block = document.GetText(start, Math.Max(0, end - start));
        string insertion;
        int duplicateStart;
        int duplicateLength = lastLine.DelimiterLength > 0 ? end - start : contentEnd - start;
        int firstLineNumber = firstLine.LineNumber;

        if (lastLine.DelimiterLength > 0)
        {
            insertion = block;
            duplicateStart = end;
        }
        else
        {
            string content = document.GetText(start, Math.Max(0, contentEnd - start));
            string nl = DetectEditorNewLine(document);
            insertion = nl + content;
            duplicateStart = end + nl.Length;
        }

        document.Insert(end, insertion);
        if (hadSelection)
        {
            editor.Select(duplicateStart, Math.Max(0, duplicateLength));
            editor.CaretOffset = Math.Min(document.TextLength, duplicateStart + Math.Max(0, duplicateLength));
        }
        else
        {
            int duplicatedLine = Math.Min(document.LineCount, firstLineNumber + 1);
            var line = document.GetLineByNumber(duplicatedLine);
            editor.Select(0, 0);
            editor.CaretOffset = Math.Min(line.EndOffset, line.Offset + Math.Min(oldColumn, line.Length));
        }
        editor.Focus();
    }

    private static bool IsBraceCharacter(char c)
    {
        return c == '(' || c == ')' || c == '[' || c == ']' || c == '{' || c == '}';
    }

    private static char MatchingBraceFor(char c)
    {
        return c switch
        {
            '(' => ')',
            ')' => '(',
            '[' => ']',
            ']' => '[',
            '{' => '}',
            '}' => '{',
            _ => '\0'
        };
    }

    private static bool IsOpeningBrace(char c)
    {
        return c == '(' || c == '[' || c == '{';
    }

    private static int FindMatchingBraceOffset(string clean, int position)
    {
        if (string.IsNullOrEmpty(clean) || position < 0 || position >= clean.Length)
            return -1;
        char source = clean[position];
        if (!IsBraceCharacter(source))
            return -1;
        char target = MatchingBraceFor(source);
        int direction = IsOpeningBrace(source) ? 1 : -1;
        int depth = 0;
        for (int i = position; i >= 0 && i < clean.Length; i += direction)
        {
            char c = clean[i];
            if (c == source)
                depth++;
            else if (c == target && --depth == 0)
                return i;
        }
        return -1;
    }

    private static void JumpToMatchingBrace(ICSharpCode.AvalonEdit.TextEditor editor)
    {
        if (editor?.Document == null)
            return;
        string source = editor.Document.Text ?? string.Empty;
        if (source.Length == 0)
            return;
        string clean = NativeIdentifierScope.strip_strings_and_comments(source);
        int caret = Math.Max(0, Math.Min(editor.CaretOffset, source.Length));
        int brace = -1;
        if (caret < source.Length && IsBraceCharacter(clean[caret]))
            brace = caret;
        else if (caret > 0 && IsBraceCharacter(clean[caret - 1]))
            brace = caret - 1;

        int target = brace >= 0 ? FindMatchingBraceOffset(clean, brace) : -1;
        if (target < 0 && brace < 0)
        {
            int depth = 0;
            for (int i = Math.Min(caret - 1, clean.Length - 1); i >= 0; i--)
            {
                if (clean[i] == '}')
                    depth++;
                else if (clean[i] == '{')
                {
                    if (depth == 0)
                    {
                        target = i;
                        break;
                    }
                    depth--;
                }
            }
        }
        if (target < 0)
            return;

        editor.CaretOffset = target;
        editor.SelectionLength = 0;
        editor.ScrollToLine(editor.Document.GetLineByOffset(target).LineNumber);
        editor.Focus();
    }

    private static void JoinEditorLines(ICSharpCode.AvalonEdit.TextEditor editor)
    {
        if (editor?.Document == null || editor.IsReadOnly)
            return;
        var document = editor.Document;
        bool hadSelection = editor.SelectionLength > 0;
        int selectionStart = editor.SelectionStart;
        int selectionEnd = editor.SelectionStart + editor.SelectionLength;
        var firstLine = document.GetLineByOffset(selectionStart);
        var lastLine = hadSelection
            ? document.GetLineByOffset(Math.Max(selectionStart, selectionEnd - 1))
            : (firstLine.NextLine ?? firstLine);
        if (ReferenceEquals(firstLine, lastLine) && firstLine.NextLine == null)
            return;
        if (!hadSelection && firstLine.NextLine != null)
            lastLine = firstLine.NextLine;

        int start = firstLine.Offset;
        int end = lastLine.EndOffset;
        string block = document.GetText(start, end - start);
        string joined = Regex.Replace(block, @"[ \t]*(?:(?:\r\n|\r|\n)[ \t]*)+", " ");
        if (joined == block)
            return;

        int oldCaret = editor.CaretOffset;
        document.Replace(start, end - start, joined);
        if (hadSelection)
        {
            editor.Select(start, joined.Length);
            editor.CaretOffset = start + joined.Length;
        }
        else
        {
            editor.Select(0, 0);
            editor.CaretOffset = Math.Min(start + joined.Length, Math.Max(start, oldCaret));
        }
    }
}
