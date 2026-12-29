using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.RegularExpressions;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using ICSharpCode.AvalonEdit;
using UndertaleModLib;
using UndertaleModLib.Compiler;
using UndertaleModLib.Models;
using static UndertaleModLib.Compiler.NativeIdentifierScope;

namespace UndertaleModTool;

public partial class UndertaleCodeEditor
{
    private sealed class ExtractFunctionAnalysis
    {
        public string Source;
        public string SelectedSource;
        public string BodySource;
        public int SelectionStart;
        public int SelectionLength;
        public string LeadingIndent;
        public string TrailingDelimiter;
        public List<string> Parameters = new();
        public List<string> Issues = new();
    }
    private static ExtractFunctionAnalysis analyze_extract_function_selection(ICSharpCode.AvalonEdit.TextEditor editor)
    {
        var result = new ExtractFunctionAnalysis();
        if (editor?.Document == null || editor.SelectionLength <= 0)
        {
            result.Issues.Add("Select one or more complete GML statements first.");
            return result;
        }

        string source = editor.Document.Text ?? string.Empty;
        int start = Math.Max(0, Math.Min(editor.SelectionStart, source.Length));
        int end = Math.Max(start, Math.Min(source.Length, start + editor.SelectionLength));
        result.Source = source;
        result.SelectionStart = start;
        result.SelectionLength = end - start;
        result.SelectedSource = source.Substring(start, end - start);
        if (string.IsNullOrWhiteSpace(result.SelectedSource))
        {
            result.Issues.Add("The selection contains no GML statements.");
            return result;
        }

        var firstLine = editor.Document.GetLineByOffset(start);
        var lastLine = editor.Document.GetLineByOffset(Math.Max(start, end - 1));
        string firstPrefix = source.Substring(firstLine.Offset, Math.Max(0, start - firstLine.Offset));
        if (firstPrefix.Any(c => !char.IsWhiteSpace(c)))
            result.Issues.Add("The selection begins in the middle of a statement. Select complete statement lines.");
        int lastContentEnd = lastLine.EndOffset;
        if (end < lastContentEnd)
        {
            string suffix = source.Substring(end, lastContentEnd - end);
            if (suffix.Any(c => !char.IsWhiteSpace(c)))
                result.Issues.Add("The selection ends in the middle of a statement. Select complete statement lines.");
        }

        string lineText = source.Substring(firstLine.Offset, firstLine.Length);
        result.LeadingIndent = get_leading_whitespace(lineText);
        if (result.SelectedSource.EndsWith("\r\n", StringComparison.Ordinal))
            result.TrailingDelimiter = "\r\n";
        else if (result.SelectedSource.EndsWith("\n", StringComparison.Ordinal))
            result.TrailingDelimiter = "\n";
        else if (result.SelectedSource.EndsWith("\r", StringComparison.Ordinal))
            result.TrailingDelimiter = "\r";
        else
            result.TrailingDelimiter = string.Empty;

        string cleanSource = strip_strings_and_comments(source);
        string cleanSelected = strip_strings_and_comments(result.SelectedSource);
        if (!extract_selection_delimiters_balanced(cleanSelected))
            result.Issues.Add("The selection has unmatched (), [] or {} delimiters.");
        if (Regex.IsMatch(cleanSelected, @"(?<![A-Za-z0-9_])(return|break|continue|exit)(?![A-Za-z0-9_])"))
            result.Issues.Add("Selections containing return, break, continue, or exit are not safe to extract yet.");
        if (Regex.IsMatch(cleanSelected, @"(?<![A-Za-z0-9_])function(?![A-Za-z0-9_])"))
            result.Issues.Add("Nested function declarations are not supported by Extract to Function yet.");
        if (Regex.IsMatch(cleanSelected, @"(?<![A-Za-z0-9_])(case|default)(?![A-Za-z0-9_])"))
            result.Issues.Add("Switch case/default labels cannot be moved into a separate function safely.");
        if (Regex.IsMatch(cleanSelected, @"(?<![A-Za-z0-9_])argument(?:[0-9]+)?(?![A-Za-z0-9_])"))
            result.Issues.Add("Legacy argument/argumentN references are not supported by Extract to Function yet.");

        int scopeStart = 0;
        int scopeEnd = source.Length;
        bool inFunction = try_get_containing_function_range(cleanSource, Math.Min(start, Math.Max(0, cleanSource.Length - 1)), out int functionStart, out int functionEnd);
        if (inFunction)
        {
            scopeStart = functionStart;
            scopeEnd = functionEnd;
            if (end > functionEnd)
                result.Issues.Add("The selection crosses the boundary of its containing function.");
        }
        else if (end > start && try_get_containing_function_range(cleanSource, Math.Max(start, end - 1), out _, out _))
        {
            result.Issues.Add("The selection crosses into a nested function.");
        }

        var declarations = collect_gml_declarations(source);
        var visible = new HashSet<string>(StringComparer.Ordinal);
        foreach (DeclarationSymbol declaration in declarations)
        {
            if (declaration.Offset >= start || (declaration.Kind != "local" && declaration.Kind != "static"))
                continue;
            bool declarationInFunction = is_offset_inside_any_function(cleanSource, declaration.Offset);
            if (inFunction)
            {
                if (declaration.Offset >= scopeStart && declaration.Offset <= scopeEnd)
                    visible.Add(declaration.Name);
            }
            else if (!declarationInFunction)
            {
                visible.Add(declaration.Name);
            }
        }
        if (inFunction)
        {
            foreach (string parameter in get_function_parameter_names_at_range(cleanSource, functionStart))
                visible.Add(parameter);
        }

        var captureOffsets = new List<(string Name, int Offset)>();
        foreach (string name in visible)
        {
            Match match = Regex.Match(cleanSelected, @"(?<![A-Za-z0-9_\.])" + Regex.Escape(name) + @"(?![A-Za-z0-9_])");
            if (!match.Success)
                continue;
            captureOffsets.Add((name, match.Index));
            if (is_extract_captured_local_written(cleanSelected, name))
                result.Issues.Add("Caller-local '" + name + "' is written by the selection. Extracting it would stop that assignment from reaching the caller.");
        }
        result.Parameters = captureOffsets.OrderBy(x => x.Offset).ThenBy(x => x.Name, StringComparer.Ordinal).Select(x => x.Name).ToList();

        var selectedDeclarations = declarations
            .Where(x => (x.Kind == "local" || x.Kind == "static") && x.Offset >= start && x.Offset < end)
            .Select(x => x.Name)
            .Distinct(StringComparer.Ordinal)
            .ToList();
        if (selectedDeclarations.Count > 0 && end < scopeEnd)
        {
            string after = cleanSource.Substring(end, Math.Max(0, scopeEnd - end));
            foreach (string name in selectedDeclarations)
            {
                if (Regex.IsMatch(after, @"(?<![A-Za-z0-9_\.])" + Regex.Escape(name) + @"(?![A-Za-z0-9_])"))
                    result.Issues.Add("Local '" + name + "' is declared inside the selection and used afterward. Moving its declaration would break the caller.");
            }
        }

        result.BodySource = dedent_extract_selection(result.SelectedSource, result.LeadingIndent, result.TrailingDelimiter);
        if (string.IsNullOrWhiteSpace(result.BodySource))
            result.Issues.Add("The selected function body would be empty.");
        result.Issues = result.Issues.Distinct(StringComparer.Ordinal).ToList();
        return result;
    }

    private static bool extract_selection_delimiters_balanced(string clean)
    {
        int paren = 0, bracket = 0, brace = 0;
        foreach (char c in clean ?? string.Empty)
        {
            if (c == '(')
                paren++;
            else if (c == ')')
            {
                if (--paren < 0)
                    return false;
            }
            else if (c == '[')
                bracket++;
            else if (c == ']')
            {
                if (--bracket < 0)
                    return false;
            }
            else if (c == '{')
                brace++;
            else if (c == '}')
            {
                if (--brace < 0)
                    return false;
            }
        }
        return paren == 0 && bracket == 0 && brace == 0;
    }

    private static int find_top_level_default_assignment(string text)
    {
        if (string.IsNullOrEmpty(text))
            return -1;
        int paren = 0, bracket = 0, brace = 0;
        char quote = '\0';
        bool escaped = false;
        for (int i = 0; i < text.Length; i++)
        {
            char c = text[i];
            if (quote != '\0')
            {
                if (escaped)
                    escaped = false;
                else if (c == '\\')
                    escaped = true;
                else if (c == quote)
                    quote = '\0';
                continue;
            }
            if (c == '"' || c == '\'')
            {
                quote = c;
                continue;
            }
            if (c == '(')
            {
                paren++;
                continue;
            }
            if (c == ')')
            {
                paren--;
                continue;
            }
            if (c == '[')
            {
                bracket++;
                continue;
            }
            if (c == ']')
            {
                bracket--;
                continue;
            }
            if (c == '{')
            {
                brace++;
                continue;
            }
            if (c == '}')
            {
                brace--;
                continue;
            }
            if (c != '=' || paren != 0 || bracket != 0 || brace != 0)
                continue;
            char prev = i > 0 ? text[i - 1] : '\0';
            char next = i + 1 < text.Length ? text[i + 1] : '\0';
            if (prev == '=' || prev == '!' || prev == '<' || prev == '>' || next == '=')
                continue;
            return i;
        }
        return -1;
    }

    private static List<string> get_function_parameter_names_at_range(string clean, int functionStart)
    {
        var result = new List<string>();
        if (string.IsNullOrEmpty(clean) || functionStart < 0 || functionStart >= clean.Length)
            return result;
        int open = clean.IndexOf('(', functionStart);
        if (open < 0)
            return result;
        int close = find_matching_paren(clean, open);
        if (close <= open)
            return result;
        foreach (string raw in split_top_level_arguments(clean.Substring(open + 1, close - open - 1)))
        {
            string item = raw.Trim();
            int equals = find_top_level_default_assignment(item);
            if (equals >= 0)
                item = item.Substring(0, equals).Trim();
            Match match = Regex.Match(item, @"^([A-Za-z_][A-Za-z0-9_]*)$");
            if (match.Success && !result.Contains(match.Groups[1].Value, StringComparer.Ordinal))
                result.Add(match.Groups[1].Value);
        }
        return result;
    }

    private static bool is_extract_captured_local_written(string cleanSelection, string name)
    {
        if (string.IsNullOrEmpty(cleanSelection) || string.IsNullOrEmpty(name))
            return false;
        string id = Regex.Escape(name);
        string direct = @"(?<![A-Za-z0-9_\.])" + id + @"\s*(?:\+\+|--|\+=|-=|\*=|/=|%=|\|=|&=|\^=|<<=|>>=|=(?!=))";
        string prefix = @"(?:\+\+|--)\s*" + id + @"(?![A-Za-z0-9_])";
        return Regex.IsMatch(cleanSelection, direct) || Regex.IsMatch(cleanSelection, prefix);
    }

    private static string dedent_extract_selection(string selected, string baseIndent, string trailingDelimiter)
    {
        selected ??= string.Empty;
        if (!string.IsNullOrEmpty(trailingDelimiter) && selected.EndsWith(trailingDelimiter, StringComparison.Ordinal))
            selected = selected.Substring(0, selected.Length - trailingDelimiter.Length);
        string normalized = selected.Replace("\r\n", "\n").Replace('\r', '\n');
        string[] lines = normalized.Split('\n');
        for (int i = 0; i < lines.Length; i++)
        {
            if (!string.IsNullOrEmpty(baseIndent) && lines[i].StartsWith(baseIndent, StringComparison.Ordinal))
                lines[i] = lines[i].Substring(baseIndent.Length);
        }
        while (lines.Length > 0 && string.IsNullOrWhiteSpace(lines[0]))
            lines = lines.Skip(1).ToArray();
        while (lines.Length > 0 && string.IsNullOrWhiteSpace(lines[lines.Length - 1]))
            lines = lines.Take(lines.Length - 1).ToArray();
        return string.Join("\n", lines);
    }

    private static string indent_extracted_body(string body, string indentUnit, string newline)
    {
        body ??= string.Empty;
        indentUnit = string.IsNullOrEmpty(indentUnit) ? "    " : indentUnit;
        newline = string.IsNullOrEmpty(newline) ? Environment.NewLine : newline;
        string[] lines = body.Replace("\r\n", "\n").Replace('\r', '\n').Split('\n');
        return string.Join(newline, lines.Select(line => indentUnit + line));
    }

    private static string make_extract_src(string functionName, List<string> parameters, string body, string indentUnit, string newline)
    {
        string args = string.Join(", ", parameters ?? new List<string>());
        return "function " + functionName + "(" + args + ")" + newline +
               "{" + newline +
               indent_extracted_body(body, indentUnit, newline) + newline +
               "}" + newline;
    }

    private static string make_extract_call(ExtractFunctionAnalysis analysis, string functionName, string source, ICSharpCode.AvalonEdit.TextEditor editor)
    {
        string args = string.Join(", ", analysis.Parameters ?? new List<string>());
        string call = functionName + "(" + args + ");";
        int start = analysis.SelectionStart;
        var line = editor.Document.GetLineByOffset(start);
        bool selectionIncludesIndent = start == line.Offset;
        if (selectionIncludesIndent)
            call = analysis.LeadingIndent + call;
        return call + (analysis.TrailingDelimiter ?? string.Empty);
    }

    private static string get_leading_whitespace(string text)
    {
        if (string.IsNullOrEmpty(text))
            return string.Empty;
        int i = 0;
        while (i < text.Length && (text[i] == ' ' || text[i] == '\t'))
            i++;
        return text.Substring(0, i);
    }

    private static string get_editor_indent_unit(ICSharpCode.AvalonEdit.TextEditor editor)
    {
        int size = Math.Max(1, editor.Options.IndentationSize);
        return editor.Options.ConvertTabsToSpaces ? new string(' ', size) : "\t";
    }

    private static string detect_editor_new_line(ICSharpCode.AvalonEdit.Document.TextDocument document)
    {
        if (document == null || document.TextLength == 0)
            return Environment.NewLine;
        string text = document.Text;
        int lf = text.IndexOf('\n');
        if (lf >= 0)
            return lf > 0 && text[lf - 1] == '\r' ? "\r\n" : "\n";
        return text.IndexOf('\r') >= 0 ? "\r" : Environment.NewLine;
    }

    private static bool extract_function_name_available(UndertaleData data, string name, out string reason)
    {
        reason = null;
        if (!Regex.IsMatch(name ?? string.Empty, @"^[A-Za-z_][A-Za-z0-9_]*$"))
        {
            reason = "Function names must begin with a letter or underscore and contain only letters, digits, and underscores.";
            return false;
        }
        if (data.BuiltinList?.Functions?.Keys.Contains(name, StringComparer.OrdinalIgnoreCase) == true &&
            !GameMakerVersionCompatibility.is_incompatible(name, data))
        {
            reason = "'" + name + "' is a GameMaker built-in function.";
            return false;
        }
        if (NativeExtractFunction.name_exists(data, name))
        {
            reason = "A project asset or function named '" + name + "' already exists.";
            return false;
        }
        return true;
    }

    private async Task show_extract_selection_to_function_async(ICSharpCode.AvalonEdit.TextEditor editor)
    {
        if (editor?.Document == null || editor.IsReadOnly)
            return;
        UndertaleData data = mainWindow.Data;
        UndertaleCode currentCode = CurrentDecompiled;
        Window owner = Window.GetWindow(editor) ?? mainWindow;
        if (data == null || currentCode == null || !ReferenceEquals(DataContext, currentCode) || !ReferenceEquals(displayed_data, data) || has_pending_work)
        {
            MessageBoxExtensions.ShowMewMewDialog(owner, "Mew Mew could not resolve the current GML code resource.", "Extract to Function", MessageBoxButton.OK, MessageBoxImage.Warning);
            return;
        }
        string currentCodeName = currentCode.Name?.Content;
        if (mainWindow.find_other_dirty_copy_for_extract(this, currentCode, out string dirtyCopyError))
        {
            MessageBoxExtensions.ShowMewMewDialog(owner, dirtyCopyError, "Extract to Function", MessageBoxButton.OK, MessageBoxImage.Warning);
            return;
        }

        ExtractFunctionAnalysis analysis = analyze_extract_function_selection(editor);
        var window = new MewWindow
        {
            Title = "Mew Mew - Extract to Function",
            Owner = owner,
            Width = 700,
            Height = 560,
            MinWidth = 580,
            MinHeight = 430,
            WindowStartupLocation = WindowStartupLocation.CenterOwner,
            ShowInTaskbar = false,
            ResizeMode = ResizeMode.CanResizeWithGrip
        };

        var root = new Grid { Margin = new Thickness(12) };
        root.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        root.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        root.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        root.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });
        root.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });

        var namePanel = new StackPanel();
        namePanel.Children.Add(new TextBlock { Text = "Function name", Margin = new Thickness(0, 0, 0, 4) });
        var nameBox = new TextBoxDark { Text = "extracted_function" };
        nameBox.Padding = new Thickness(6, 4, 6, 4);
        namePanel.Children.Add(nameBox);
        Grid.SetRow(namePanel, 0);
        root.Children.Add(namePanel);

        var parameters = new TextBlock
        {
            Margin = new Thickness(0, 10, 0, 4),
            Text = "Parameters: " + (analysis.Parameters.Count == 0 ? "none" : string.Join(", ", analysis.Parameters)),
            TextWrapping = TextWrapping.Wrap
        };
        Grid.SetRow(parameters, 1);
        root.Children.Add(parameters);

        var status = new TextBlock { Margin = new Thickness(0, 4, 0, 8), TextWrapping = TextWrapping.Wrap };
        Grid.SetRow(status, 2);
        root.Children.Add(status);

        var preview = new TextBoxDark { Text = "" };
        preview.FontFamily = new FontFamily("Consolas");
        preview.IsReadOnly = true;
        preview.AcceptsReturn = true;
        preview.AcceptsTab = true;
        preview.VerticalScrollBarVisibility = ScrollBarVisibility.Auto;
        preview.HorizontalScrollBarVisibility = ScrollBarVisibility.Auto;
        preview.TextWrapping = TextWrapping.NoWrap;
        Grid.SetRow(preview, 3);
        root.Children.Add(preview);

        var buttons = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right, Margin = new Thickness(0, 10, 0, 0) };
        var extract = new ButtonDark { Content = "Extract" };
        extract.MinWidth = 90;
        extract.Margin = new Thickness(0, 0, 8, 0);
        var cancel = new ButtonDark { Content = "Cancel" };
        cancel.MinWidth = 90;
        buttons.Children.Add(extract);
        buttons.Children.Add(cancel);
        Grid.SetRow(buttons, 4);
        root.Children.Add(buttons);

        string originalSource = editor.Document.Text ?? string.Empty;
        var original_document = editor.Document;
        var original_project = mainWindow.Project;
        bool current() => ReferenceEquals(mainWindow.Data, data) && ReferenceEquals(mainWindow.Project, original_project) &&
            ReferenceEquals(DataContext, currentCode) && ReferenceEquals(CurrentDecompiled, currentCode) &&
            ReferenceEquals(displayed_data, data) && ReferenceEquals(editor.Document, original_document) &&
            string.Equals(editor.Document.Text, originalSource, StringComparison.Ordinal) &&
            editor.SelectionStart == analysis.SelectionStart && editor.SelectionLength == analysis.SelectionLength;
        int originalStart = analysis.SelectionStart;
        int originalLength = analysis.SelectionLength;
        string codeName = currentCodeName;
        string newline = detect_editor_new_line(editor.Document);
        string indentUnit = get_editor_indent_unit(editor);

        bool executing = false;
        bool preview_invalidated = false;
        void RefreshPreview()
        {
            if (executing || preview_invalidated)
                return;
            if (!current())
            {
                preview_invalidated = true;
                status.Text = "The source or selection changed while this preview was open. Reopen Extract to Function.";
                extract.IsEnabled = false;
                return;
            }
            string functionName = (nameBox.Text ?? string.Empty).Trim();
            bool nameOk = extract_function_name_available(data, functionName, out string nameReason);
            var problems = new List<string>(analysis.Issues);
            if (!nameOk)
                problems.Add(nameReason);
            status.Text = problems.Count == 0
                ? "Ready. The selected block will become a new Script/function asset."
                : string.Join("\n", problems.Select(x => "• " + x));
            extract.IsEnabled = problems.Count == 0;
            if (mainWindow.find_other_dirty_copy_for_extract(this, currentCode, out string conflict))
            {
                status.Text = conflict;
                extract.IsEnabled = false;
            }
            string shownName = string.IsNullOrWhiteSpace(functionName) ? "extracted_function" : functionName;
            string functionSource = make_extract_src(shownName, analysis.Parameters, analysis.BodySource, indentUnit, newline);
            string replacement = make_extract_call(analysis, shownName, originalSource, editor);
            preview.Text = functionSource + newline + "// Replaces selection in " + codeName + ":" + newline + replacement;
        }

        nameBox.TextChanged += (_, _) => RefreshPreview();
        cancel.Click += (_, _) => window.Close();
        window.PreviewKeyDown += (_, e) =>
        {
            if (e.Key == Key.Escape)
            {
                e.Handled = true;
                window.Close();
            }
        };

        window.Closing += (_, e) => { if (executing) e.Cancel = true; };
        extract.Click += async (_, _) =>
        {
            if (executing || preview_invalidated || analysis.Issues.Count != 0)
                return;
            string functionName = (nameBox.Text ?? string.Empty).Trim();
            if (!extract_function_name_available(data, functionName, out string reason))
            {
                status.Text = reason;
                extract.IsEnabled = false;
                return;
            }

            bool compiled = false;
            bool retry = false;
            executing = true;
            extract.IsEnabled = cancel.IsEnabled = nameBox.IsEnabled = false;
            var enabled_windows = Application.Current.Windows.Cast<Window>().Where(w => w.IsVisible &&
                w.IsEnabled && !ReferenceEquals(w, window)).ToArray();
            try
            {
                foreach (Window open in enabled_windows)
                    open.IsEnabled = false;
                if (!await pending_compile || !current())
                {
                    preview_invalidated = true;
                    status.Text = "The source or selection changed while this preview was open. Reopen Extract to Function.";
                    return;
                }
                await pending_decompile;
                if (mainWindow.find_other_dirty_copy_for_extract(this, currentCode, out string applyConflict))
                {
                    status.Text = applyConflict;
                    return;
                }
                if (!current() || has_pending_work || !await mainWindow.finish_other_extract_work(this, data) || !current())
                {
                    preview_invalidated = true;
                    status.Text = "The source or selection changed while this preview was open. Reopen Extract to Function.";
                    return;
                }
                if (mainWindow.find_other_dirty_copy_for_extract(this, currentCode, out applyConflict))
                {
                    status.Text = applyConflict;
                    return;
                }

                string functionSource = make_extract_src(functionName, analysis.Parameters, analysis.BodySource, indentUnit, newline);
                string replacement = make_extract_call(analysis, functionName, originalSource, editor);
                string updatedCurrent = originalSource.Remove(originalStart, originalLength).Insert(originalStart, replacement);
                status.Text = "Compiling extracted function...";
                var projection = localization_projections.GetOrCreateValue(data);
                string function_source = clean_source(projection.Strip(functionSource, lookup_localization, pizza_localization?.Aliases));
                string current_source = clean_source(projection.Strip(updatedCurrent, lookup_localization, pizza_localization?.Aliases));
                var result = await Task.Run(() => NativeExtractFunction.execute(data, currentCode, functionName,
                    function_source, current_source, action => Dispatcher.Invoke(action), () =>
                    {
                        if (!current())
                            throw new InvalidOperationException("The source or selection changed while this preview was open. Reopen Extract to Function.");
                    }));
                if (!result.Compile.Successful)
                {
                    string error = result.Compile.PrintAllErrors(false);
                    MessageBoxExtensions.ShowMewMewDialog(window, error.Length > 2000 ? error.Substring(0, 2000) + "…" : error,
                        "Extract to Function compiler error", MessageBoxButton.OK, MessageBoxImage.Error);
                    status.Text = "It failed. No editor text was changed.";
                    retry = true;
                    return;
                }
                compiled = true;
                if (original_project != null)
                {
                    original_project.UpdateCodeSource(currentCode, current_source);
                    original_project.UpdateCodeSource(result.Code, function_source);
                    original_project.MarkAssetForExport(currentCode);
                    original_project.MarkAssetForExport(result.Code);
                    original_project.MarkAssetForExport(result.Script);
                }
                DecompiledChanged = false;
                mainWindow.UpdateTree();
                await MainWindow.refresh_code_editors_async(data);
                if (ReferenceEquals(mainWindow.Data, data) && ReferenceEquals(CurrentDecompiled, currentCode) &&
                    ReferenceEquals(DataContext, currentCode) && !DecompiledChanged && !has_pending_work)
                {
                    int start = Math.Min(originalStart, editor.Document.TextLength);
                    editor.Select(start, Math.Min(replacement.Length, editor.Document.TextLength - start));
                    editor.CaretOffset = Math.Min(editor.Document.TextLength, start + replacement.Length);
                }
                executing = false;
                window.Close();
                if (ReferenceEquals(mainWindow.Data, data))
                {
                    mainWindow.HighlightObject(result.Script);
                    mainWindow.ChangeSelection(result.Script, true);
                }
                editor.Focus();
            }
            catch (Exception ex)
            {
                System.Diagnostics.Debug.WriteLine(ex);
                if (compiled)
                {
                    executing = false;
                    window.Close();
                    return;
                }
                if (ex is AggregateException)
                {
                    mainWindow.CanSafelySave = false;
                    preview_invalidated = true;
                }
                else
                    retry = true;
                MessageBoxExtensions.ShowMewMewDialog(window, ex.GetType().Name + ": " + ex.Message,
                    "Extract to Function Failed", MessageBoxButton.OK, MessageBoxImage.Error);
                status.Text = "It failed. No editor text was changed.";
            }
            finally
            {
                foreach (Window open in enabled_windows)
                    open.IsEnabled = true;
                executing = false;
                if (window.IsVisible)
                {
                    cancel.IsEnabled = nameBox.IsEnabled = true;
                    if (!current())
                        preview_invalidated = true;
                    extract.IsEnabled = retry && !preview_invalidated && !has_pending_work && analysis.Issues.Count == 0 &&
                        extract_function_name_available(data, (nameBox.Text ?? string.Empty).Trim(), out _) &&
                        !mainWindow.find_other_dirty_copy_for_extract(this, currentCode, out _);
                }
            }
        };

        window.Content = root;
        RefreshPreview();
        window.Loaded += (_, _) =>
        {
            nameBox.Focus();
            nameBox.SelectAll();
        };
        window.ShowDialog();
    }

}
