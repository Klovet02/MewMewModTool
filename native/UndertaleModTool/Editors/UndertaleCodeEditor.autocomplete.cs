using System;
using System.Collections.Generic;
using System.Linq;
using System.Runtime.CompilerServices;
using System.Windows.Input;
using ICSharpCode.AvalonEdit;
using ICSharpCode.AvalonEdit.Document;
using UndertaleModLib;
using UndertaleModLib.Compiler;
using UndertaleModLib.Models;
using static UndertaleModTool.FeatherMemberCompletion;

namespace UndertaleModTool;

public partial class UndertaleCodeEditor
{
    private static readonly ConditionalWeakTable<TextEditor, UndertaleCodeEditor> completion_editors = new();
    private static bool completion_input_hooked;
    private static bool completion_tab_held;
    private string completion_expression;
    private UndertaleData completion_project;
    private UndertaleCode completion_code;
    private TextDocument completion_document;
    private long completion_revision;
    private long completion_generation;

    private bool autocomplete_valid(UndertaleData data) => Settings.Instance.Autocomplete && data != null &&
        DecompiledEditor.IsLoaded && !DecompiledEditor.IsReadOnly && !presenting_source &&
        mainWindow.can_read_editor_metadata && ReferenceEquals(data, mainWindow.Data) &&
        ReferenceEquals(data, displayed_data) && CurrentDecompiled != null && ReferenceEquals(CurrentDecompiled, DataContext);

    private bool completion_popup_valid(UndertaleData data)
    {
        if (!autocomplete_valid(data) || !ReferenceEquals(completion_project, data) ||
            !ReferenceEquals(completion_code, CurrentDecompiled) || !ReferenceEquals(completion_document, DecompiledEditor.Document) ||
            (completion_expression == "global" && !Settings.Instance.autocomplete_global_variables))
            return false;
        var cache = mainWindow.feather_resources;
        cache.init(data);
        return completion_revision == data.compilation_revision && completion_generation == cache.Generation;
    }

    private List<AutocompleteCandidate> normal_completion_matches(UndertaleData data, string prefix, bool allowAll)
    {
        var cache = mainWindow.feather_resources;
        var editor = DecompiledEditor;
        var snapshot = rainbow_transformer?.current_source_symbols ?? GmlSourceSymbols.analyze(editor.Document.Text);
        IEnumerable<string> names = snapshot != null ? GmlSourceSymbols.visible_names(snapshot, editor.CaretOffset) : CurrentLocals;
        var local = (names ?? Array.Empty<string>()).Where(name => !string.IsNullOrWhiteSpace(name))
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .Select(name => new AutocompleteCandidate { Name = name, Category = "Local", Detail = "Local variable" });
        var declared = new List<AutocompleteCandidate>();
        var enumNames = new HashSet<string>(snapshot.EnumMembers.Keys, StringComparer.Ordinal);
        var macroNames = new HashSet<string>(snapshot.MacroNames, StringComparer.Ordinal);
        cache.init(data);
        var embedded = cache.Declarations.request(data);
        if (embedded != null)
        {
            enumNames.UnionWith(embedded.Members.Keys);
            macroNames.UnionWith(embedded.Macros);
        }
        foreach (string name in enumNames)
            declared.Add(new AutocompleteCandidate { Name = name, Category = "Enum", Detail = "Enum" });
        foreach (string name in macroNames)
            declared.Add(new AutocompleteCandidate { Name = name, Category = "Macro", Detail = "Macro" });
        return cache.Completion.matches(cache, data, prefix, allowAll, feather_completion_ranking, local, declared, scoped_candidates);
    }

    private bool open_enum_completion(UndertaleData data, string source, string expression, string prefix)
    {
        var snapshot = GmlSourceSymbols.analyze(source);
        var cache = mainWindow.feather_resources;
        cache.init(data);
        var embedded = cache.Declarations.request(data);
        if (!snapshot.EnumMembers.TryGetValue(expression, out var members) &&
            (embedded == null || !embedded.Members.TryGetValue(expression, out members)))
            return false;
        if (feather_completion != null && completion_expression == expression)
            return true;
        close_completion();
        var candidates = enum_candidates(members, expression, prefix, feather_completion_ranking);
        if (candidates.Count > 0)
        {
            show_completion(data, prefix, candidates, true);
            if (feather_completion != null)
                completion_expression = expression;
        }
        return true;
    }

    private void open_autocomplete(UndertaleData data, string prefix, bool allowAll = false)
    {
        try
        {
            close_completion();
            prefix ??= string.Empty;
            if (!autocomplete_valid(data) || (!allowAll && prefix.Length < 2))
                return;
            var matches = normal_completion_matches(data, prefix, allowAll);
            if (matches.Count > 0)
                show_completion(data, prefix, matches, false);
            request_scoped_completion(data, prefix, allowAll);
        }
        catch
        {
            close_completion();
        }
    }

    private bool refresh_open_autocomplete(UndertaleData data, string prefix)
    {
        if (feather_completion == null || DecompiledEditor.Document == null)
            return false;
        try
        {
            if (!completion_popup_valid(data))
            {
                close_completion();
                return false;
            }
            request_scoped_completion(data, prefix, false);
            var matches = normal_completion_matches(data, prefix, false);
            if (matches.Count == 0)
            {
                close_completion(scoped_pending);
                return true;
            }
            var list = feather_completion.CompletionList;
            bool added = false;
            foreach (var candidate in matches)
            {
                if (!completion_keys.Add(candidate.Name))
                    continue;
                double priority = feather_completion_ranking.rank(candidate.Name, candidate.Category, prefix, candidate.Snippet != null);
                list.CompletionData.Add(new FeatherCompletionData(this, DecompiledEditor, data, candidate, priority));
                added = true;
            }
            if (added)
                reset_completion_filter(list);
            list.SelectItem(prefix);
            if (list.ListBox.Items.Count == 0)
                close_completion(scoped_pending);
            return true;
        }
        catch
        {
            close_completion();
            return true;
        }
    }

    private void attach_autocomplete()
    {
        var editor = DecompiledEditor;
        completion_editors.Add(editor, this);
        attach_snippets();
        init_completion_hook();
        editor.Loaded += (_, _) =>
        {
            FlagDescriptionMetadata.Changed -= close_completion;
            FlagDescriptionMetadata.Changed += close_completion;
            editor.Dispatcher.BeginInvoke(new Action(() =>
            {
                var data = mainWindow.Data;
                if (autocomplete_valid(data))
                {
                    var cache = mainWindow.feather_resources;
                    cache.Completion.init(cache, data);
                    cache.Declarations.request(data);
                }
            }), System.Windows.Threading.DispatcherPriority.ContextIdle);
        };
        editor.Unloaded += (_, _) =>
        {
            FlagDescriptionMetadata.Changed -= close_completion;
            close_completion();
        };
        editor.DocumentChanged += (_, _) => close_completion();
        DataContextChanged += (_, _) => close_completion();
        editor.IsVisibleChanged += (_, _) =>
        {
            if (!editor.IsVisible)
                close_completion();
        };
        editor.TextArea.TextEntered += (sender, e) =>
        {
            var data = mainWindow.Data;
            if (!autocomplete_valid(data) || string.IsNullOrEmpty(e.Text) || editor.Document == null)
            {
                close_completion();
                return;
            }
            try
            {
                if (feather_completion != null && !completion_popup_valid(data))
                    close_completion();
                int caret = editor.CaretOffset;
                bool contextualSpace = e.Text == " " && Settings.Instance.CompletionAfterSpace;
                bool argumentTrigger = (e.Text == "(" || e.Text == ",") && Settings.Instance.CompletionInArguments;
                if (!contextualSpace && !argumentTrigger && get_ctx(editor.Document.Text, caret, out string expression, out string memberPrefix))
                {
                    if (autocomplete_suppressed(editor, Math.Max(0, caret - 1)))
                        close_completion();
                    else if ((expression == "global" && Settings.Instance.autocomplete_global_variables) ||
                        !open_enum_completion(data, editor.Document.Text, expression, memberPrefix))
                        open_member_completion(data, editor.Document.Text, caret, expression);
                    return;
                }
                if (completion_expression != null)
                    close_completion();
                string prefix = string.Empty;
                if (!contextualSpace && !argumentTrigger)
                {
                    prefix = autocomplete_prefix(editor);
                    if (prefix.Length < 2)
                    {
                        close_completion();
                        return;
                    }
                }
                if (autocomplete_suppressed(editor, Math.Max(0, caret - 1)))
                {
                    close_completion();
                    return;
                }
                if (feather_completion != null && !contextualSpace && !argumentTrigger && refresh_open_autocomplete(data, prefix))
                    return;
                string source = contextualSpace || argumentTrigger ? editor.Document.Text : null;
                if ((contextualSpace && contextual_completion_space(source, caret)) ||
                    (argumentTrigger && known_argument_context(data, source, caret)))
                {
                    open_autocomplete(data, "", true);
                    return;
                }
                open_autocomplete(data, prefix);
            }
            catch
            {
                close_completion();
            }
        };
        editor.TextArea.PreviewKeyDown += (_, e) =>
        {
            if (e.Handled)
                return;
            var data = mainWindow.Data;
            if (feather_completion != null && !completion_popup_valid(data))
                close_completion();
            if (autocomplete_valid(data) && e.Key == Key.Space && (Keyboard.Modifiers & ModifierKeys.Control) != 0)
            {
                string manualPrefix = autocomplete_prefix(editor);
                if (!autocomplete_suppressed(editor, Math.Max(0, editor.CaretOffset - 1)))
                {
                    if (get_ctx(editor.Document.Text, editor.CaretOffset, out string expression, out string _) &&
                        ((expression == "global" && Settings.Instance.autocomplete_global_variables) ||
                         ((expression is "self" or "id") && Settings.Instance.autocomplete_obj_vars &&
                          script_name(CurrentDecompiled) != null)))
                        open_member_completion(data, editor.Document.Text, editor.CaretOffset, expression);
                    else
                        open_autocomplete(data, manualPrefix, manualPrefix.Length < 2);
                }
                e.Handled = true;
                return;
            }
            if (feather_completion == null)
            {
                if ((completion_expression != null || scoped_pending) && e.Key == Key.Escape)
                {
                    close_completion();
                    e.Handled = true;
                }
                return;
            }
            if (e.Key == Key.Enter || e.Key == Key.Return)
            {
                feather_completion.CompletionList.RequestInsertion(e);
                e.Handled = true;
                return;
            }
            if (e.Key == Key.Escape)
            {
                close_completion();
                e.Handled = true;
            }
        };
        editor.TextArea.TextEntering += (_, e) =>
        {
            if ((feather_completion != null || completion_expression != null || scoped_pending) && e.Text.Length > 0 && !completion_identifier_char(e.Text[0]))
                close_completion();
        };
    }

    private static bool completion_identifier_char(char c) => char.IsLetterOrDigit(c) || c == '_';

    private static bool known_argument_context(UndertaleData data, string source, int caret)
    {
        if (!FeatherCallContext.find_call_at_caret(source, NativeIdentifierScope.strip_strings_and_comments(source), caret,
            out string functionName, out _, out _, out _))
            return false;
        var cache = mainWindow.feather_resources;
        cache.Completion.init(cache, data);
        return FeatherFunctionDocs.function_names().Contains(functionName, StringComparer.OrdinalIgnoreCase) ||
            cache.BuiltinFunctionArityCache.ContainsKey(functionName) || cache.ProjectFunctions.GlobalFunctionNames.Contains(functionName) ||
            (cache.ResourceObjectCache.TryGetValue(functionName, out var resource) && resource is UndertaleScript);
    }

    private static void init_completion_hook()
    {
        if (completion_input_hooked)
            return;
        InputManager.Current.PreProcessInput += (_, e) =>
        {
            try
            {
                if (e.StagingItem.Input is not KeyEventArgs keyEvent)
                    return;
                Key key = keyEvent.Key == Key.System ? keyEvent.SystemKey : keyEvent.Key;
                if (key != Key.Tab)
                    return;
                if (keyEvent.RoutedEvent == Keyboard.PreviewKeyUpEvent)
                {
                    if (completion_tab_held)
                    {
                        completion_tab_held = false;
                        keyEvent.Handled = true;
                    }
                    return;
                }
                if (keyEvent.RoutedEvent != Keyboard.PreviewKeyDownEvent || keyEvent.Handled)
                    return;
                foreach (var pair in completion_editors)
                {
                    var owner = pair.Value;
                    if (owner.feather_completion == null || (!pair.Key.IsKeyboardFocusWithin && !owner.feather_completion.IsKeyboardFocusWithin))
                        continue;
                    if (!owner.completion_popup_valid(mainWindow.Data))
                    {
                        owner.close_completion();
                        break;
                    }
                    if (!completion_tab_held)
                    {
                        owner.cycle_completion((Keyboard.Modifiers & ModifierKeys.Shift) != 0);
                        completion_tab_held = true;
                    }
                    keyEvent.Handled = true;
                    break;
                }
            }
            catch
            {
            }
        };
        completion_input_hooked = true;
    }

    private static bool autocomplete_suppressed(ICSharpCode.AvalonEdit.TextEditor editor, int offset)
    {
        if (editor?.Document == null || editor.Document.TextLength == 0)
            return false;

        int probe = Math.Max(0, Math.Min(offset, editor.Document.TextLength - 1));
        try
        {
            var highlighter = editor.TextArea?.GetService(typeof(ICSharpCode.AvalonEdit.Highlighting.IHighlighter))
                as ICSharpCode.AvalonEdit.Highlighting.IHighlighter;
            if (highlighter != null)
            {
                var line = editor.Document.GetLineByOffset(probe);
                var highlighted = highlighter.HighlightLine(line.LineNumber);
                foreach (var section in highlighted.Sections)
                {
                    if (probe < section.Offset || probe >= section.Offset + section.Length)
                        continue;
                    string name = section.Color?.Name ?? string.Empty;
                    return name.IndexOf("String", StringComparison.OrdinalIgnoreCase) >= 0 ||
                           name.IndexOf("Comment", StringComparison.OrdinalIgnoreCase) >= 0;
                }
                return false;
            }
        }
        catch
        {
        }

        return is_inside_string_or_comment(editor.Document.Text ?? string.Empty, probe);
    }

    private static string autocomplete_prefix(ICSharpCode.AvalonEdit.TextEditor editor)
    {
        if (editor?.Document == null)
            return string.Empty;
        int caret = Math.Max(0, Math.Min(editor.CaretOffset, editor.Document.TextLength));
        int start = caret;
        while (start > 0 && completion_identifier_char(editor.Document.GetCharAt(start - 1)))
            start--;
        return editor.Document.GetText(start, caret - start);
    }

    private static bool contextual_completion_space(string source, int caret)
    {
        if (string.IsNullOrEmpty(source) || caret <= 0 || caret > source.Length || source[caret - 1] != ' ')
            return false;
        int p = caret - 2;
        while (p >= 0 && (source[p] == ' ' || source[p] == '\t'))
            p--;
        if (p < 0)
            return false;
        char c = source[p];
        if ("=,+-*/%?:([{!<>&|".IndexOf(c) >= 0)
            return true;
        if (!completion_identifier_char(c))
            return false;
        int end = p + 1;
        while (p >= 0 && completion_identifier_char(source[p]))
            p--;
        string token = source.Substring(p + 1, end - p - 1);
        return token is "return" or "case" or "new" or "with" or "throw" or "delete";
    }

    private void cycle_completion(bool reverse)
    {
        var list = feather_completion?.CompletionList;
        var listBox = list?.ListBox;
        if (list == null || listBox == null)
            return;
        int count = list.CompletionData.Count;
        if (count <= 0)
            return;
        int current = listBox.SelectedIndex;
        int next = reverse
            ? (current <= 0 ? count - 1 : current - 1)
            : (current < 0 || current >= count - 1 ? 0 : current + 1);
        listBox.SelectedIndex = next;
        if (listBox.SelectedItem != null)
            listBox.ScrollIntoView(listBox.SelectedItem);
    }

}
