using System;
using System.Linq;
using System.Text;
using System.Text.RegularExpressions;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using ICSharpCode.AvalonEdit;
using UndertaleModLib;
using UndertaleModLib.Compiler;
using UndertaleModLib.Models;
using UndertaleModTool.Windows;

namespace UndertaleModTool;

public partial class UndertaleCodeEditor
{
    private void init_scoped_rename()
    {
        DecompiledEditor.TextArea.PreviewMouseRightButtonDown += scoped_rename_menu;
        DecompiledEditor.TextArea.PreviewKeyDown += (_, e) =>
        {
            if (e.Key != Key.F2 || Keyboard.Modifiers != ModifierKeys.None)
                return;
            if (DecompiledEditor.Document == null || DecompiledEditor.IsReadOnly)
                return;
            e.Handled = true;
            string source = DecompiledEditor.Text;
            int caret = Math.Clamp(DecompiledEditor.CaretOffset, 0, source.Length);
            string identifier = DecompiledEditor.SelectionLength > 0 &&
                DecompiledEditor.SelectedText.IndexOf('\n') < 0 && DecompiledEditor.SelectedText.IndexOf('\r') < 0
                ? DecompiledEditor.SelectedText.Trim()
                : NativeIdentifierScope.identifier_at(source, caret);
            show_safe_rename_symbol(identifier, caret);
        };
    }

    private bool should_use_identifier_menu(UndertaleData data, string source, string identifier)
    {
        return data != null && !string.IsNullOrEmpty(identifier) &&
            !NativeIdentifierScope.is_resource(data, identifier) &&
            !NativeIdentifierScope.is_function(data, source, identifier);
    }

    private bool get_scoped_repl(UndertaleData data, string source, string identifier,
        int caret, out UndertaleGameObject owner, out UndertaleCode root, out GmlSourceSymbols.LocalRename local)
    {
        owner = null;
        root = null;
        local = null;
        if (DecompiledEditor.Document == null || DecompiledEditor.IsReadOnly || data == null ||
            !can_show_history || string.IsNullOrEmpty(identifier) ||
            !Regex.IsMatch(identifier, @"\A[A-Za-z_][A-Za-z0-9_]*\z") ||
            !should_use_identifier_menu(data, source, identifier))
            return false;
        var code = CurrentDecompiled;
        if (DecompiledChanged || DisassemblyChanged || last_clean_source == null)
            return false;
        var snapshot = GmlSourceSymbols.analyze(source);
        if (snapshot.AllNames.Contains(identifier))
        {
            string normalized = clean_parens(last_clean_source);
            var projection = localization_projections.GetOrCreateValue(data);
            if (!string.Equals(source, last_clean_source, StringComparison.Ordinal) &&
                !string.Equals(source, normalized, StringComparison.Ordinal) &&
                !string.Equals(source, projection.Render(last_clean_source, lookup_localization, pizza_localization?.Aliases), StringComparison.Ordinal) &&
                !string.Equals(source, projection.Render(normalized, lookup_localization, pizza_localization?.Aliases), StringComparison.Ordinal))
                return false;
            local = GmlSourceSymbols.local_rename(last_clean_source, source, identifier, caret);
            if (local == null)
                return false;
        }
        var code_owner = NativeObjectSearchScope.find_owner(data, code);
        var query = NativeIdentifierScope.build_find_usage_query(data, code.Name?.Content,
            code_owner?.Name?.Content, source, identifier, caret);
        if (query == null || query.SearchLabel.StartsWith("global.", StringComparison.Ordinal) || (query.CurrentOnly && local == null))
            return false;
        if (local == null && NativeIdentifierScope.is_builtin_variable(data, identifier) && !query.CurrentOnly)
            return false;
        owner = code_owner;
        if (owner != null)
        {
            if (local == null && !query.CurrentOnly && string.IsNullOrEmpty(query.ObjectName))
                return false;
            NativeObjectSearchScope.get_roots(data, owner);
            return true;
        }
        root = NativeObjectSearchScope.standalone_root(data, code);
        return root != null;
    }

    private void show_safe_rename_symbol(string identifier, int caret)
    {
        if (DecompiledEditor.Document == null || DecompiledEditor.IsReadOnly)
            return;
        var data = mainWindow.Data;
        if (data == null)
            return;
        try
        {
            if (get_scoped_repl(data, DecompiledEditor.Text, identifier, caret, out var owner, out var root, out var local) &&
                mainWindow.show_scoped_rename(data, owner, root, identifier, local == null ? null : CurrentDecompiled, local))
                return;
        }
        catch (Exception ex)
        {
            System.Diagnostics.Debug.WriteLine(ex);
        }
        MessageBoxExtensions.ShowMewMewDialog(Window.GetWindow(this) ?? mainWindow,
            "Unable to safely determine the scope of '" + identifier + "'.\n\n" +
            "Safe Rename still refuses project-wide global, asset, function/script, and ambiguous renames. Use Search in Code to review those references instead.",
            "Rename", MessageBoxButton.OK, MessageBoxImage.Warning);
    }

    private void scoped_rename_menu(object sender, MouseButtonEventArgs e)
    {
        var position = DecompiledEditor.GetPositionFromPoint(e.GetPosition(DecompiledEditor));
        if (DecompiledEditor.Document == null)
            return;
        int offset = position == null ? -1 : DecompiledEditor.Document.GetOffset(position.Value.Location);
        var data = mainWindow.Data;
        var code = CurrentDecompiled;
        string source = DecompiledEditor.Text;
        string identifier = offset < 0 ? string.Empty : NativeIdentifierScope.identifier_at(source, offset);
        int flagId = 0;
        bool tempFlag = false;
        bool flag = offset >= 0 && get_flag_ctx(DecompiledEditor.Document, offset, out flagId, out tempFlag, out int start, out int end) &&
            NativeSearchMatches.is_code_span(source, start, end - start);
        decimal plot_value = 0;
        int plot_chapter = offset >= 0 && mainWindow.can_read_editor_metadata &&
            get_plot_ctx(DecompiledEditor.Document, offset, out plot_value, out _, out _) ?
            PlotDescriptionMetadata.chapter(data, mainWindow.FilePath) : -1;
        bool identifier_menu = !string.IsNullOrEmpty(identifier) &&
            Regex.IsMatch(identifier, @"\A[A-Za-z_][A-Za-z0-9_]*\z") &&
            should_use_identifier_menu(data, source, identifier);
        var color_target = offset >= 0 && color_util.get_color_lit_at(DecompiledEditor.Document, offset, out string color_token,
            out int color_start, out var color) ? new color_util.ColorLiteralTarget(DecompiledEditor, color_token, color_start, color) : null;
        string global_name = null;
        bool global_description = offset >= 0 && get_global_at(source, offset, out global_name) &&
            !is_special_flag_array_global(global_name);
        UndertaleSound find_sound(string name) => data?.Sounds.ByName(name);
        var context_sound = find_sound(identifier);
        bool selected_sequence = code_sound_preview.parse_sel_seq(DecompiledEditor.SelectedText, find_sound, out var sequence);
        string referenceTarget = offset >= 0 && mainWindow.can_read_editor_metadata &&
            get_live_feather_src(data, code, out string liveSource) && liveSource == source
            ? find_ref_target(data, source, identifier, offset) : null;
        var visual = position != null ? DecompiledEditor.TextArea.TextView.GetVisualLine(position.Value.Line) : null;
        var clicked = visual?.Elements.OfType<ClickVisualLineText>().FirstOrDefault(element =>
            element.has_click_action && offset >= visual.StartOffset + element.RelativeTextOffset &&
            offset < visual.StartOffset + element.RelativeTextOffset + element.DocumentLength);
        if (plot_chapter < 0 && !flag && !identifier_menu && referenceTarget == null && color_target == null && !global_description &&
            context_sound == null && !selected_sequence && clicked != null)
            return;
        var menu = new ContextMenuDark();
        bool current() => ReferenceEquals(data, mainWindow.Data) && ReferenceEquals(code, CurrentDecompiled) &&
            ReferenceEquals(code, DataContext) && string.Equals(source, DecompiledEditor.Text, StringComparison.Ordinal);
        if (plot_chapter >= 0)
        {
            string profile = PlotDescriptionMetadata.profile_for(data);
            var item = new MenuItemDark
            {
                Header = PlotDescriptionMetadata.Store.get(profile, plot_chapter, plot_value, out _) ? "Description" : "Add plot point"
            };
            item.Click += (_, _) =>
            {
                if (current() && mainWindow.can_read_editor_metadata && PlotDescriptionMetadata.profile_for(data) == profile)
                    PlotDescriptionMetadata.EditPlotDescription(profile, plot_chapter, plot_value, Window.GetWindow(this));
            };
            menu.Items.Add(item);
        }
        if (global_description)
        {
            var description = new MenuItemDark { Header = "Edit Global Description…",
                ToolTip = "Write a Code Tooltip description for global." + global_name + "." };
            description.Click += (_, _) =>
            {
                if (current())
                    GlobalVariableDescriptionMetadata.edit_global_variable_description(Window.GetWindow(this), global_name);
            };
            menu.Items.Add(description);
        }
        if (flag)
        {
            var description = new MenuItemDark
            {
                Header = tempFlag ? "Set Tempflag Description…" : "Set Flag Description…",
                ToolTip = "Choose a game, then change the Code Tooltip description for " + (tempFlag ? "Tempflag " : "Flag ") + flagId + "."
            };
            description.Click += (_, _) =>
            {
                if (current())
                    FlagDescriptionMetadata.prompt_and_edit(flagId, tempFlag, Window.GetWindow(this));
            };
            menu.Items.Add(description);
        }
        if (identifier_menu)
        {
            var rename = new MenuItemDark { Header = "Rename…", InputGestureText = "F2", Icon = asset_browser_ui.CreateGameMakerMenuIcon("Code") };
            try
            {
                rename.IsEnabled = get_scoped_repl(data, source, identifier, offset, out _, out _, out _);
            }
            catch
            {
                rename.IsEnabled = false;
            }
            if (!rename.IsEnabled)
            {
                rename.ToolTip = "Compile your code first.";
                ToolTipService.SetShowOnDisabled(rename, true);
            }
            rename.Click += (_, _) =>
            {
                if (current())
                {
                    DecompiledEditor.CaretOffset = Math.Clamp(offset, 0, DecompiledEditor.Document.TextLength);
                    show_safe_rename_symbol(identifier, offset);
                }
            };
            menu.Items.Add(rename);
        }
        if (clicked?.navigation_target is UndertaleNamedResource target)
        {
            var open = new MenuItemDark { Header = "Open in new tab" };
            open.Click += async (_, _) =>
            {
                if (!current())
                    return;
                await mainWindow.open_reference(data, this, target, true);
            };
            menu.Items.Add(open);
        }
        append_split_definition_menu(menu, identifier, offset, current, clicked?.navigation_target);
        if (!string.IsNullOrEmpty(referenceTarget))
        {
            var usages = new MenuItemDark { Header = "Search usages", ToolTip = "Find references to " + referenceTarget,
                Icon = asset_browser_ui.CreateGameMakerMenuIcon("Search") };
            usages.Click += (_, _) =>
            {
                if (current() && mainWindow.can_read_editor_metadata)
                    SearchInCodeWindow.OpenFindReferencesSearch(mainWindow, data, referenceTarget, Window.GetWindow(this));
            };
            menu.Items.Add(usages);
        }
        if (context_sound != null || selected_sequence)
        {
            var play = new MenuItemDark { Header = "Play Sound" };
            if (selected_sequence)
                play.ToolTip = "Play " + sequence.Count + " selected sound call" + (sequence.Count == 1 ? "" : "s") + " with detected timing?";
            else if (code_sound_preview.infer_echo_seq(source, offset, context_sound, out var echo))
            {
                sequence = echo;
                play.ToolTip = "Play " + identifier + " with snd_play_echo (" + sequence.Count + " echo" + (sequence.Count == 1 ? "" : "es") + ")?";
            }
            double pitch = 1.0;
            if (sequence == null && code_sound_preview.infer_pitch(source, offset, out double inferred, out string function, out bool randomized))
            {
                pitch = inferred;
                play.ToolTip = "Play " + identifier + " at " + (randomized ? "randomized " : "") + pitch.ToString("0.###", System.Globalization.CultureInfo.InvariantCulture) + "x pitch from " + function + "?";
            }
            play.ToolTip ??= "Play " + identifier + "?";
            string path = mainWindow.FilePath;
            void report(Window owner, string message, string title, MessageBoxImage image) =>
                MessageBoxExtensions.ShowMewMewDialog(owner, message, title, MessageBoxButton.OK, image);
            play.Click += (_, _) =>
            {
                if (!current() || !mainWindow.can_read_editor_metadata || path != mainWindow.FilePath)
                    return;
                if (sequence != null)
                    code_sound_preview.Play(sequence, data, path, Window.GetWindow(this), report);
                else
                    code_sound_preview.Play(context_sound, data, path, Window.GetWindow(this), report, pitch);
            };
            menu.Items.Add(play);
        }
        append_function_description_menu(menu, identifier, offset, current);
        append_object_description_menu(menu, identifier, offset, current);
        if (menu.Items.Count > 0)
            menu.Items.Add(new Separator());
        foreach (var item in new[] { ("Cut", ApplicationCommands.Cut), ("Copy", ApplicationCommands.Copy),
            ("Paste", ApplicationCommands.Paste) })
            menu.Items.Add(new MenuItemDark { Header = item.Item1, Command = item.Item2, CommandTarget = DecompiledEditor.TextArea,
                Icon = asset_browser_ui.CreateGameMakerMenuIcon(item.Item1) });
        menu.Items.Add(new Separator());
        menu.Items.Add(new MenuItemDark { Header = "Select All", Command = ApplicationCommands.SelectAll,
            CommandTarget = DecompiledEditor.TextArea });

        append_gamemaker_document_tool_menus(menu, color_target, current);
        e.Handled = true;
        menu.PlacementTarget = DecompiledEditor;
        menu.Placement = PlacementMode.MousePoint;
        menu.IsOpen = true;
    }

    private void append_object_description_menu(ContextMenu menu, string identifier, int offset, Func<bool> current = null)
    {
        var data = mainWindow.Data;
        var code = CurrentDecompiled;
        var document = DecompiledEditor.Document;
        string source = document?.Text;
        if (data?.GameObjects == null || code == null || string.IsNullOrEmpty(source) || offset < 0 ||
            string.IsNullOrEmpty(identifier) || !Regex.IsMatch(identifier, @"\A[A-Za-z_][A-Za-z0-9_]*\z") ||
            !string.Equals(NativeIdentifierScope.identifier_at(source, offset), identifier, StringComparison.Ordinal) ||
            !NativeSearchMatches.is_code_span(source, Math.Min(offset, source.Length - 1), 1))
            return;
        var symbols = GmlSourceSymbols.analyze(source);
        if (GmlSourceSymbols.binding_at(symbols, identifier, offset) != GmlSourceSymbols.SourceBindingKind.None ||
            symbols.MacroNames.Contains(identifier) || GmlSourceSymbols.is_enum_member(symbols, offset, identifier))
            return;
        var gameObject = data.GameObjects.FirstOrDefault(obj => string.Equals(obj?.Name?.Content, identifier, StringComparison.Ordinal));
        if (gameObject == null)
            return;

        current ??= () => ReferenceEquals(data, mainWindow.Data) && ReferenceEquals(code, CurrentDecompiled) &&
            ReferenceEquals(code, DataContext) && ReferenceEquals(document, DecompiledEditor.Document) &&
            string.Equals(source, DecompiledEditor.Text, StringComparison.Ordinal);
        var item = new MenuItemDark
        {
            Header = "Set Object Description…",
            ToolTip = "Set the Code Tooltip description for " + identifier + ".",
            IsEnabled = Settings.Instance.ObjectDescriptions
        };
        item.Click += (_, _) =>
        {
            if (current() && Settings.Instance.ObjectDescriptions && data.GameObjects.Contains(gameObject) &&
                string.Equals(gameObject.Name?.Content, identifier, StringComparison.Ordinal))
                ObjectDescriptionMetadata.Edit(gameObject, Window.GetWindow(this));
        };
        menu.Items.Add(item);
    }

    private void append_function_description_menu(ContextMenu menu, string identifier, int offset, Func<bool> current = null)
    {
        var data = mainWindow.Data;
        var code = CurrentDecompiled;
        var document = DecompiledEditor.Document;
        string source = document?.Text;
        if (data == null || code == null || source == null || offset < 0 ||
            string.IsNullOrEmpty(identifier) || !Regex.IsMatch(identifier, @"\A[A-Za-z_][A-Za-z0-9_]*\z") ||
            !string.Equals(NativeIdentifierScope.identifier_at(source, offset), identifier, StringComparison.Ordinal) ||
            !NativeSearchMatches.is_code_span(source, Math.Min(offset, source.Length - 1), 1) ||
            !NativeIdentifierScope.is_function(data, source, identifier))
            return;

        current ??= () => ReferenceEquals(data, mainWindow.Data) && ReferenceEquals(code, CurrentDecompiled) &&
            ReferenceEquals(code, DataContext) && ReferenceEquals(document, DecompiledEditor.Document) &&
            string.Equals(source, DecompiledEditor.Text, StringComparison.Ordinal);
        var description = new MenuItemDark
        {
            Header = "Set Code Tooltip Description…",
            IsEnabled = Settings.Instance.FunctionDescriptions,
            ToolTip = "Choose a game, then change the Code Tooltip description for " + identifier + "."
        };
        description.Click += (_, _) =>
        {
            if (current() && Settings.Instance.FunctionDescriptions)
                FunctionDescriptionMetadata.PromptAndEdit(identifier, Window.GetWindow(this));
        };
        menu.Items.Add(description);
    }

    private static bool is_inside_string_or_comment(string text, int offset) => color_util.is_inside_string_or_comment(text, offset);

    private void append_gamemaker_document_tool_menus(ContextMenu menu, color_util.ColorLiteralTarget color_target = null, Func<bool> current = null)
    {
        var data = mainWindow.Data;
        var code = CurrentDecompiled;
        var document = DecompiledEditor.Document;
        string source = document?.Text;
        if (document == null)
            return;
        current ??= () => ReferenceEquals(data, mainWindow.Data) && ReferenceEquals(code, CurrentDecompiled) &&
            ReferenceEquals(code, DataContext) && ReferenceEquals(document, DecompiledEditor.Document) &&
            string.Equals(source, DecompiledEditor.Text, StringComparison.Ordinal);
        bool selection = DecompiledEditor.SelectionLength > 0;
        var edit = new MenuItemDark { Header = "Edit" };
        var cases = new MenuItemDark { Header = "Convert case to…" };
        foreach (var item in new[] { ("UPPERCASE", "upper"), ("lowercase", "lower"), ("Proper Case", "proper"),
            ("Sentence case", "sentence"), ("iNVERTED cASE", "invert") })
        {
            var entry = new MenuItemDark { Header = item.Item1, IsEnabled = selection && !DecompiledEditor.IsReadOnly };
            entry.Click += (_, _) => { if (current()) apply_editor_case_transform(DecompiledEditor, item.Item2); };
            cases.Items.Add(entry);
        }
        if (color_target == null)
        {
            edit.Items.Add(cases);
            color_util.append_held_color_menu(this, edit, current);
        }
        else
            color_util.append_color_menu(this, menu, edit, color_target, current, mainWindow);
        menu.Items.Add(edit);
        if (code != null && code.ParentEntry == null && !Settings.Instance.gmlive_all_live && gmlive_installation.find(Settings.Instance.gmlive_path) != null)
        {
            string codeName = code.Name?.Content;
            if (!string.IsNullOrEmpty(codeName))
            {
                var isLive = new MenuItemDark
                {
                    Header = "Is Live?",
                    IsCheckable = true,
                    IsChecked = gmlive_mailbox.is_live(data, codeName)
                };
                isLive.Click += (_, _) => gmlive_mailbox.toggle_live(data, codeName);
                menu.Items.Add(isLive);
            }
        }
        var extract = new MenuItemDark
        {
            Header = "Turn into Function…",
            Visibility = selection ? Visibility.Visible : Visibility.Collapsed,
            IsEnabled = selection && !DecompiledEditor.IsReadOnly,
            ToolTip = selection ? "Make a function from the selected code, and replace the code with a call for the function." : null
        };
        extract.Click += async (_, _) =>
        {
            if (current())
                await show_extract_selection_to_function_async(DecompiledEditor);
        };
        menu.Items.Insert(0, extract);
    }

    private static bool get_num_ctx(ICSharpCode.AvalonEdit.Document.TextDocument document, int offset, bool allowDecimal, out int tokenStart, out int tokenEnd)
    {
        tokenStart = -1;
        tokenEnd = -1;
        if (document == null || document.TextLength == 0)
            return false;

        bool IsPart(char c) => char.IsDigit(c) || (allowDecimal && c == '.');
        int index = Math.Max(0, Math.Min(offset, document.TextLength - 1));
        if (allowDecimal && (document.GetCharAt(index) == '-' || document.GetCharAt(index) == '+') && index + 1 < document.TextLength && IsPart(document.GetCharAt(index + 1)))
            index++;
        if (!IsPart(document.GetCharAt(index)) && index > 0 && IsPart(document.GetCharAt(index - 1)))
            index--;
        if (!IsPart(document.GetCharAt(index)))
            return false;

        int start = index;
        int end = index + 1;
        while (start > 0 && IsPart(document.GetCharAt(start - 1)))
            start--;
        while (end < document.TextLength && IsPart(document.GetCharAt(end)))
            end++;
        if (allowDecimal && start > 0 && (document.GetCharAt(start - 1) == '-' || document.GetCharAt(start - 1) == '+'))
            start--;

        if (start > 0)
        {
            char c = document.GetCharAt(start - 1);
            if (char.IsLetterOrDigit(c) || c == '_' || c == '.')
                return false;
        }
        if (end < document.TextLength)
        {
            char c = document.GetCharAt(end);
            if (char.IsLetterOrDigit(c) || c == '_' || c == '.')
                return false;
        }

        tokenStart = start;
        tokenEnd = end;
        return true;
    }

    private static bool get_flag_ctx(ICSharpCode.AvalonEdit.Document.TextDocument document, int offset, out int flagId, out bool tempFlag, out int tokenStart, out int tokenEnd)
    {
        flagId = 0;
        tempFlag = false;
        tokenStart = -1;
        tokenEnd = -1;
        if (!get_num_ctx(document, offset, false, out int start, out int end))
            return false;
        if (!int.TryParse(document.GetText(start, end - start), out flagId))
            return false;

        bool globalFlag = matches_backward_ignoring_whitespace(document, start, "global.flag[") &&
                          matches_forward_ignoring_whitespace(document, end, ']');
        bool globalTempFlag = matches_backward_ignoring_whitespace(document, start, "global.tempflag[") &&
                              matches_forward_ignoring_whitespace(document, end, ']');
        bool helperFlag = matches_backward_ignoring_whitespace(document, start, "flag_get(") ||
                          matches_backward_ignoring_whitespace(document, start, "scr_flag_get(") ||
                          matches_backward_ignoring_whitespace(document, start, "flag_set(") ||
                          matches_backward_ignoring_whitespace(document, start, "scr_flag_set(");

        if (!globalFlag && !globalTempFlag && !helperFlag)
            return false;

        tempFlag = globalTempFlag;
        tokenStart = start;
        tokenEnd = end;
        return true;
    }

    private static bool matches_backward_ignoring_whitespace(ICSharpCode.AvalonEdit.Document.TextDocument document, int offset, string expected)
    {
        if (document == null || string.IsNullOrEmpty(expected))
            return false;
        int i = offset - 1;
        int j = expected.Length - 1;
        while (j >= 0)
        {
            while (i >= 0 && char.IsWhiteSpace(document.GetCharAt(i)))
                i--;
            if (i < 0 || document.GetCharAt(i) != expected[j])
                return false;
            i--;
            j--;
        }
        if (i >= 0)
        {
            char c = document.GetCharAt(i);
            if (char.IsLetterOrDigit(c) || c == '_')
                return false;
        }
        return true;
    }

    private static bool matches_forward_ignoring_whitespace(ICSharpCode.AvalonEdit.Document.TextDocument document, int offset, char expected)
    {
        if (document == null)
            return false;
        int i = offset;
        while (i < document.TextLength && char.IsWhiteSpace(document.GetCharAt(i)))
            i++;
        return i < document.TextLength && document.GetCharAt(i) == expected;
    }

    private static void apply_editor_case_transform(ICSharpCode.AvalonEdit.TextEditor editor, string operation)
    {
        if (editor?.Document == null || editor.IsReadOnly || editor.SelectionLength <= 0)
            return;
        switch (operation)
        {
            case "upper":
                convert_editor_selection_case(editor, true);
                return;
            case "lower":
                convert_editor_selection_case(editor, false);
                return;
            case "proper":
                convert_editor_selection_named_case(editor, false);
                return;
            case "sentence":
                convert_editor_selection_named_case(editor, true);
                return;
            case "invert":
                invert_editor_selection_case(editor);
                return;
        }
    }

    private static void invert_editor_selection_case(ICSharpCode.AvalonEdit.TextEditor editor)
    {
        if (editor?.Document == null || editor.IsReadOnly || editor.SelectionLength <= 0)
            return;
        int start = editor.SelectionStart;
        int length = editor.SelectionLength;
        string source = editor.Document.GetText(start, length);
        var builder = new StringBuilder(source.Length);
        foreach (char value in source)
        {
            if (char.IsUpper(value))
                builder.Append(char.ToLowerInvariant(value));
            else if (char.IsLower(value))
                builder.Append(char.ToUpperInvariant(value));
            else
                builder.Append(value);
        }
        string replacement = builder.ToString();
        editor.Document.Replace(start, length, replacement);
        editor.Select(start, replacement.Length);
        editor.CaretOffset = start + replacement.Length;
        editor.Focus();
    }

    private static void convert_editor_selection_case(ICSharpCode.AvalonEdit.TextEditor editor, bool upper)
    {
        if (editor?.Document == null || editor.IsReadOnly || editor.SelectionLength <= 0)
            return;
        int start = editor.SelectionStart;
        int length = editor.SelectionLength;
        string replacement = upper ? editor.SelectedText.ToUpperInvariant() : editor.SelectedText.ToLowerInvariant();
        editor.Document.Replace(start, length, replacement);
        editor.Select(start, replacement.Length);
        editor.CaretOffset = start + replacement.Length;
        editor.Focus();
    }

    private static void convert_editor_selection_named_case(ICSharpCode.AvalonEdit.TextEditor editor, bool sentenceCase)
    {
        if (editor?.Document == null || editor.IsReadOnly || editor.SelectionLength <= 0)
            return;
        int start = editor.SelectionStart;
        int length = editor.SelectionLength;
        string source = editor.SelectedText ?? string.Empty;
        var result = new StringBuilder(source.Length);

        if (sentenceCase)
        {
            bool capitalizeNext = true;
            for (int i = 0; i < source.Length; i++)
            {
                char c = source[i];
                if (char.IsLetter(c))
                {
                    result.Append(capitalizeNext ? char.ToUpperInvariant(c) : char.ToLowerInvariant(c));
                    capitalizeNext = false;
                }
                else
                {
                    result.Append(c);
                    if (c == '.' || c == '!' || c == '?' || c == '\n' || c == '\r')
                        capitalizeNext = true;
                }
            }
        }
        else
        {
            bool newWord = true;
            for (int i = 0; i < source.Length; i++)
            {
                char c = source[i];
                if (char.IsLetter(c))
                {
                    result.Append(newWord ? char.ToUpperInvariant(c) : char.ToLowerInvariant(c));
                    newWord = false;
                }
                else
                {
                    result.Append(c);
                    newWord = !char.IsDigit(c);
                }
            }
        }

        string replacement = result.ToString();
        editor.Document.Replace(start, length, replacement);
        editor.Select(start, replacement.Length);
        editor.CaretOffset = start + replacement.Length;
        editor.Focus();
    }

    private static bool is_special_flag_array_global(string name) =>
        string.Equals(name, "flag", StringComparison.Ordinal) ||
        string.Equals(name, "tempflag", StringComparison.Ordinal);

    private static bool get_global_at(string source, int offset, out string variable)
    {
        variable = null;
        if (string.IsNullOrEmpty(source) || offset < 0 || offset >= source.Length ||
            is_inside_string_or_comment(source, offset))
            return false;
        int position = offset;
        if (!is_context_identifier_char(source[position]) && position > 0 &&
            is_context_identifier_char(source[position - 1]))
            position--;
        if (!is_context_identifier_char(source[position]))
            return false;
        int start = position, end = position + 1;
        while (start > 0 && is_context_identifier_char(source[start - 1]))
            start--;
        while (end < source.Length && is_context_identifier_char(source[end]))
            end++;
        string token = source.Substring(start, end - start);
        if (string.Equals(token, "global", StringComparison.Ordinal))
        {
            int p = end;
            while (p < source.Length && char.IsWhiteSpace(source[p]))
                p++;
            if (p >= source.Length || source[p] != '.')
                return false;
            p++;
            while (p < source.Length && char.IsWhiteSpace(source[p]))
                p++;
            if (p >= source.Length || !(char.IsLetter(source[p]) || source[p] == '_'))
                return false;
            int first = p++;
            while (p < source.Length && is_context_identifier_char(source[p]))
                p++;
            variable = source.Substring(first, p - first);
            return true;
        }

        int dot = start - 1;
        while (dot >= 0 && char.IsWhiteSpace(source[dot]))
            dot--;
        if (dot < 0 || source[dot] != '.')
            return false;
        int prefixEnd = dot;
        dot--;
        while (dot >= 0 && char.IsWhiteSpace(source[dot]))
            dot--;
        int prefixStart = dot - 5;
        if (prefixStart < 0 ||
            !string.Equals(source.Substring(prefixStart, 6), "global", StringComparison.Ordinal) ||
            (prefixStart > 0 && is_context_identifier_char(source[prefixStart - 1])))
            return false;
        variable = token;
        return true;
    }

    private static bool is_context_identifier_char(char c) => char.IsLetterOrDigit(c) || c == '_';
}
