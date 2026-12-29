using System;
using System.Collections.Generic;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Data;
using System.Windows.Input;
using static UndertaleModTool.FeatherSnippets;

namespace UndertaleModTool;

public partial class UndertaleCodeEditor
{
    private sealed class SnippetStop
    {
        public int Number;
        public ICSharpCode.AvalonEdit.Document.ITextAnchor Start;
        public ICSharpCode.AvalonEdit.Document.ITextAnchor End;
    }

    private List<SnippetStop> snippet_stops;
    private int snippet_index = -1;
    private MewWindow snippet_window;

    private void attach_snippets()
    {
        var editor = DecompiledEditor;
        editor.DocumentChanged += (_, _) => { clear_snippet_session(); snippet_window?.Close(); };
        DataContextChanged += (_, _) => { clear_snippet_session(); snippet_window?.Close(); };
        editor.Unloaded += (_, _) => { clear_snippet_session(); snippet_window?.Close(); };
        editor.TextChanged += (_, _) =>
        {
            if (snippet_stops == null)
                return;
            if (snippet_stops.Any(x => x.Start == null || x.End == null || x.Start.IsDeleted || x.End.IsDeleted))
                snippet_stops = snippet_stops.Where(x => x.Start != null && x.End != null && !x.Start.IsDeleted && !x.End.IsDeleted).ToList();
            if (snippet_stops.Count == 0)
                clear_snippet_session();
        };
        editor.TextArea.PreviewKeyDown += (_, e) =>
        {
            if (e.Handled || editor.IsReadOnly)
                return;
            if (e.Key == Key.F4 && Keyboard.Modifiers == ModifierKeys.Shift)
            {
                e.Handled = true;
                show_snippets();
                return;
            }
            if (feather_completion != null || snippet_stops == null || snippet_stops.Count == 0)
                return;
            if (e.Key == Key.Tab && (Keyboard.Modifiers & (ModifierKeys.Control | ModifierKeys.Alt)) == 0)
            {
                e.Handled = true;
                move_snippet_stop((Keyboard.Modifiers & ModifierKeys.Shift) != 0);
            }
            else if (e.Key == Key.Escape)
            {
                clear_snippet_session();
                e.Handled = true;
            }
        };
    }

    private void show_snippets()
    {
        var editor = DecompiledEditor;
        var data = displayed_data;
        var document = editor.Document;
        var code = CurrentDecompiled;
        bool valid() => data != null && ReferenceEquals(data, mainWindow.Data) && ReferenceEquals(data, displayed_data) &&
            ReferenceEquals(code, CurrentDecompiled) && ReferenceEquals(code, DataContext) && ReferenceEquals(document, editor.Document) &&
            editor.IsLoaded && !editor.IsReadOnly && mainWindow.can_read_editor_metadata;
        if (!valid())
            return;
        if (snippet_window != null)
        {
            snippet_window.Activate();
            return;
        }
        close_completion();
        var snippets = definitions();
        var window = new MewWindow
        {
            Title = "Mew Mew - Code Snippets",
            Owner = mainWindow,
            Width = 620,
            Height = 460,
            MinWidth = 460,
            MinHeight = 300,
            WindowStartupLocation = WindowStartupLocation.CenterOwner,
            ShowInTaskbar = false,
            ResizeMode = ResizeMode.CanResizeWithGrip
        };

        var root = new Grid { Margin = new Thickness(10) };
        root.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        root.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });
        var search = new TextBox();
        search.ToolTip = "Filter snippets by prefix or name.";
        root.Children.Add(search);
        var list = new ListView { Margin = new Thickness(0, 8, 0, 0), HorizontalContentAlignment = HorizontalAlignment.Stretch };
        var grid = new GridView();
        grid.Columns.Add(new GridViewColumn { Header = "Prefix", Width = 120, DisplayMemberBinding = new Binding(nameof(MewMewSnippetDefinition.Prefix)) });
        grid.Columns.Add(new GridViewColumn { Header = "Snippet", Width = 210, DisplayMemberBinding = new Binding(nameof(MewMewSnippetDefinition.Name)) });
        grid.Columns.Add(new GridViewColumn { Header = "Description", Width = 250, DisplayMemberBinding = new Binding(nameof(MewMewSnippetDefinition.Description)) });
        list.View = grid;
        Grid.SetRow(list, 1);
        root.Children.Add(list);

        Action insert = () =>
        {
            if (list.SelectedItem is not MewMewSnippetDefinition snippet)
                return;
            if (!valid())
            {
                window.Close();
                return;
            }
            int start = editor.SelectionLength > 0 ? editor.SelectionStart : editor.CaretOffset;
            int length = editor.SelectionLength;
            insert_snippet(start, length, snippet);
            window.Close();
            editor.Focus();
        };
        Action filter = () =>
        {
            var shown = FeatherSnippets.filter(snippets, search.Text);
            list.ItemsSource = shown;
            if (shown.Count > 0)
                list.SelectedIndex = 0;
        };
        search.TextChanged += (_, _) => filter();
        search.PreviewKeyDown += (_, e) =>
        {
            if (e.Key == Key.Enter)
            {
                e.Handled = true;
                insert();
            }
            else if (e.Key == Key.Down && list.Items.Count > 0)
            {
                e.Handled = true;
                list.Focus();
            }
        };
        list.MouseDoubleClick += (_, _) => insert();
        list.PreviewKeyDown += (_, e) =>
        {
            if (e.Key == Key.Enter)
            {
                e.Handled = true;
                insert();
            }
        };
        window.PreviewKeyDown += (_, e) =>
        {
            if (e.Key == Key.Escape)
            {
                e.Handled = true;
                window.Close();
            }
        };
        window.Content = root;
        filter();
        window.Closed += (_, _) =>
        {
            if (ReferenceEquals(snippet_window, window))
                snippet_window = null;
        };
        snippet_window = window;
        try
        {
            window.Show();
            search.Focus();
        }
        catch
        {
            snippet_window = null;
            throw;
        }
    }

    private void insert_snippet(int replaceStart, int replaceLength, MewMewSnippetDefinition snippet)
    {
        var editor = DecompiledEditor;
        if (editor?.Document == null || snippet == null)
            return;
        replaceStart = Math.Max(0, Math.Min(replaceStart, editor.Document.TextLength));
        replaceLength = Math.Max(0, Math.Min(replaceLength, editor.Document.TextLength - replaceStart));
        var line = editor.Document.GetLineByOffset(replaceStart);
        string before = editor.Document.GetText(line.Offset, Math.Max(0, replaceStart - line.Offset));
        string baseIndent = GetLeadingWhitespace(before);
        string indentUnit = GetEditorIndentUnit(editor);
        FeatherSnippets.parse_and_indent(snippet.Body, baseIndent, indentUnit, out string text, out List<ParsedSnippetStop> parsedStops);
        editor.Document.Replace(replaceStart, replaceLength, text);

        clear_snippet_session();
        snippet_stops = new List<SnippetStop>();
        foreach (var parsed in parsedStops.OrderBy(x => x.Number).ThenBy(x => x.Start))
        {
            var start = editor.Document.CreateAnchor(replaceStart + parsed.Start);
            var end = editor.Document.CreateAnchor(replaceStart + parsed.Start + parsed.Length);
            start.MovementType = ICSharpCode.AvalonEdit.Document.AnchorMovementType.BeforeInsertion;
            end.MovementType = ICSharpCode.AvalonEdit.Document.AnchorMovementType.AfterInsertion;
            start.SurviveDeletion = true;
            end.SurviveDeletion = true;
            snippet_stops.Add(new SnippetStop { Number = parsed.Number, Start = start, End = end });
        }
        snippet_index = -1;
        if (snippet_stops.Count > 0)
            move_snippet_stop(false);
        else
            editor.CaretOffset = replaceStart + text.Length;
    }

    private void move_snippet_stop(bool reverse)
    {
        var editor = DecompiledEditor;
        if (editor?.Document == null || snippet_stops == null || snippet_stops.Count == 0)
            return;
        var valid = snippet_stops.Where(x => x.Start != null && x.End != null && !x.Start.IsDeleted && !x.End.IsDeleted).ToList();
        if (valid.Count == 0)
        {
            clear_snippet_session();
            return;
        }
        snippet_stops = valid;
        int next = reverse ? snippet_index - 1 : snippet_index + 1;
        if (next < 0)
            next = reverse ? valid.Count - 1 : 0;
        if (next >= valid.Count)
        {
            var last = valid[valid.Count - 1];
            editor.Select(last.End.Offset, 0);
            editor.CaretOffset = last.End.Offset;
            clear_snippet_session();
            return;
        }
        snippet_index = next;
        var stop = valid[next];
        int start = Math.Max(0, Math.Min(stop.Start.Offset, editor.Document.TextLength));
        int end = Math.Max(start, Math.Min(stop.End.Offset, editor.Document.TextLength));
        editor.Select(start, end - start);
        editor.CaretOffset = end;
        editor.ScrollToLine(editor.Document.GetLineByOffset(start).LineNumber);
    }

    private void clear_snippet_session()
    {
        snippet_stops = null;
        snippet_index = -1;
    }

}
