using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.RegularExpressions;
using System.Threading.Tasks;
using UndertaleModLib;
using UndertaleModLib.Compiler;
using UndertaleModLib.Models;
using static UndertaleModTool.SplitCodeNavigation;

namespace UndertaleModTool;

public partial class UndertaleCodeEditor
{
    private sealed record CodeNavigationLocation(string CodeName, int Offset, int Line, int Column);
    private static readonly List<CodeNavigationLocation> location_back = new();
    private static readonly List<CodeNavigationLocation> location_forward = new();
    private static UndertaleData location_data;
    private static bool location_busy;
    private const int HistoryLimit = 100;

    private static void init_loc_scope(UndertaleData data)
    {
        if (ReferenceEquals(location_data, data))
            return;
        location_data = data;
        location_back.Clear();
        location_forward.Clear();
        Array.Clear(Bookmarks);
    }

    private CodeNavigationLocation capture_location(UndertaleData data)
    {
        if (data == null || !get_live_feather_src(data, CurrentDecompiled, out _))
            return null;
        string codeName = CurrentDecompiled?.Name?.Content;
        if (string.IsNullOrEmpty(codeName))
            return null;
        var editor = DecompiledEditor;
        int offset = Math.Clamp(editor.CaretOffset, 0, editor.Document.TextLength);
        var line = editor.Document.GetLineByOffset(offset);
        return new CodeNavigationLocation(codeName, offset, line.LineNumber, offset - line.Offset + 1);
    }

    private static bool SameLocation(CodeNavigationLocation a, CodeNavigationLocation b)
    {
        return a != null && b != null && string.Equals(a.CodeName, b.CodeName, StringComparison.Ordinal) &&
               (a.Offset >= 0 && b.Offset >= 0 ? a.Offset == b.Offset : a.Line == b.Line && a.Column == b.Column);
    }

    private static void AddLocation(List<CodeNavigationLocation> list, CodeNavigationLocation location)
    {
        if (location == null)
            return;
        if (list.Count > 0 && SameLocation(list[list.Count - 1], location))
            return;
        list.Add(location);
        while (list.Count > HistoryLimit)
            list.RemoveAt(0);
    }

    private static void record_departure(UndertaleData data, CodeNavigationLocation location)
    {
        if (location == null || !ReferenceEquals(mainWindow.Data, data))
            return;
        init_loc_scope(data);
        AddLocation(location_back, location);
        location_forward.Clear();
    }

    private async Task<bool> navigate_to_location(UndertaleData data, CodeNavigationLocation target)
    {
        var code = data?.Code?.FirstOrDefault(item => string.Equals(item?.Name?.Content, target.CodeName, StringComparison.Ordinal));
        if (code == null || !ReferenceEquals(mainWindow.Data, data))
            return false;
        bool place(UndertaleCodeEditor editor)
        {
            if (!ReferenceEquals(mainWindow.Data, data) || !editor.get_live_feather_src(data, code, out _))
                return false;
            PlaceEditorAtCodeLocation(editor.DecompiledEditor, target);
            return true;
        }
        if (ReferenceEquals(CurrentDecompiled, code))
            return place(this);
        if (room_mini)
        {
            if (route_room_location == null || room_selection_current?.Invoke() != true)
                return false;
            return await route_room_location(code, place);
        }
        if (split_secondary)
            return await mainWindow.navigate_split_resource(data, code, () => ReferenceEquals(mainWindow.Data, data), place);
        var currentOwner = attached_owner(data, CurrentDecompiled);
        var targetOwner = attached_owner(data, code);
        bool inNewTab = currentOwner == null || !ReferenceEquals(currentOwner, targetOwner);
        return await mainWindow.open_search_code(data, code, target.Line, CodeEditorTab.Decompiled, inNewTab,
            () => ReferenceEquals(mainWindow.Data, data), place);
    }

    private async Task navigate_location_history(bool forward)
    {
        if (location_busy)
            return;
        var data = mainWindow.Data;
        var origin = DataContext;
        if (!await mainWindow.finish_compile(data, () => IsLoaded && ReferenceEquals(DataContext, origin)))
            return;
        init_loc_scope(data);
        var current = capture_location(data);
        if (current == null)
            return;
        var source = forward ? location_forward : location_back;
        var destination = forward ? location_back : location_forward;
        int index = source.FindLastIndex(candidate => !SameLocation(candidate, current));
        if (index < 0)
        {
            mainWindow.navigate_code_history(forward);
            return;
        }
        var target = source[index];
        location_busy = true;
        try
        {
            if (await navigate_to_location(data, target) && ReferenceEquals(location_data, data) && ReferenceEquals(mainWindow.Data, data))
            {
                source.RemoveRange(index, source.Count - index);
                AddLocation(destination, current);
            }
        }
        catch (Exception error)
        {
            error_log.Report(nameof(navigate_location_history) + ": ", error);
        }
        finally
        {
            location_busy = false;
        }
    }

    private async Task jump_to_location(UndertaleData data, CodeNavigationLocation target)
    {
        if (location_busy)
            return;
        var origin = DataContext;
        if (!await mainWindow.finish_compile(data, () => IsLoaded && ReferenceEquals(DataContext, origin)))
            return;
        var departure = capture_location(data);
        if (departure == null)
            return;
        location_busy = true;
        try
        {
            if (await navigate_to_location(data, target) && !SameLocation(departure, target))
                record_departure(data, departure);
        }
        catch (Exception error)
        {
            error_log.Report(nameof(jump_to_location) + ": ", error);
        }
        finally
        {
            location_busy = false;
        }
    }

    private static bool definition_identifier_char(char c) => char.IsLetterOrDigit(c) || c == '_';

    private static string GetIdentifierAtEditorCaret(ICSharpCode.AvalonEdit.TextEditor editor, out int caret)
    {
        caret = 0;
        if (editor?.Document == null)
            return null;
        caret = Math.Max(0, Math.Min(editor.CaretOffset, editor.Document.TextLength));
        string selected = editor.SelectedText?.Trim();
        if (!string.IsNullOrEmpty(selected) && Regex.IsMatch(selected, @"^[A-Za-z_][A-Za-z0-9_]*$"))
            return selected;
        return NativeIdentifierScope.identifier_at(editor.Document.Text, caret);
    }

    private static NativeIdentifierScope.DeclarationSymbol FindCurrentDocumentDeclaration(ICSharpCode.AvalonEdit.TextEditor editor, string identifier, int caret)
    {
        if (editor?.Document == null || string.IsNullOrWhiteSpace(identifier))
            return null;
        var matches = NativeIdentifierScope.collect_gml_declarations(editor.Document.Text ?? string.Empty)
            .Where(x => string.Equals(x.Name, identifier, StringComparison.Ordinal))
            .OrderBy(x => x.Offset)
            .ToList();
        if (matches.Count == 0)
            return null;
        return matches.LastOrDefault(x => x.Offset <= caret) ?? matches[0];
    }

    private static bool get_member_at_caret(ICSharpCode.AvalonEdit.TextEditor editor, out string expression, out string memberName)
    {
        expression = null;
        memberName = null;
        if (editor?.Document == null)
            return false;

        int length = editor.Document.TextLength;
        int caret = Math.Max(0, Math.Min(editor.CaretOffset, length));
        int memberStart = caret;
        while (memberStart > 0 && definition_identifier_char(editor.Document.GetCharAt(memberStart - 1)))
            memberStart--;
        int memberEnd = Math.Max(caret, memberStart);
        while (memberEnd < length && definition_identifier_char(editor.Document.GetCharAt(memberEnd)))
            memberEnd++;
        if (memberEnd <= memberStart)
            return false;

        int dot = memberStart - 1;
        while (dot >= 0 && char.IsWhiteSpace(editor.Document.GetCharAt(dot)))
            dot--;
        if (dot < 0 || editor.Document.GetCharAt(dot) != '.')
            return false;

        int expressionEnd = dot;
        int expressionStart = expressionEnd;
        while (expressionStart > 0 && definition_identifier_char(editor.Document.GetCharAt(expressionStart - 1)))
            expressionStart--;
        if (expressionStart >= expressionEnd)
            return false;

        string left = editor.Document.GetText(expressionStart, expressionEnd - expressionStart);
        string right = editor.Document.GetText(memberStart, memberEnd - memberStart);
        if (!Regex.IsMatch(left, @"^[A-Za-z_][A-Za-z0-9_]*$") || !Regex.IsMatch(right, @"^[A-Za-z_][A-Za-z0-9_]*$"))
            return false;

        expression = left;
        memberName = right;
        return true;
    }

    private static HashSet<string> collect_def_locals(string source)
    {
        var locals = new HashSet<string>(StringComparer.Ordinal);
        if (string.IsNullOrEmpty(source))
            return locals;
        string clean = NativeIdentifierScope.strip_strings_and_comments(source);
        foreach (Match declaration in Regex.Matches(clean, @"\bvar\s+([^;\r\n]+)"))
        {
            foreach (string part in NativeIdentifierScope.split_top_level_arguments(declaration.Groups[1].Value))
            {
                Match name = Regex.Match(part.Trim(), @"^([A-Za-z_]\w*)");
                if (name.Success)
                    locals.Add(name.Groups[1].Value);
            }
        }
        foreach (Match function in Regex.Matches(clean, @"\bfunction(?:\s+[A-Za-z_]\w*)?\s*\(([^)]*)\)"))
        {
            foreach (string part in NativeIdentifierScope.split_top_level_arguments(function.Groups[1].Value))
            {
                Match name = Regex.Match(part.Trim(), @"^([A-Za-z_]\w*)");
                if (name.Success)
                    locals.Add(name.Groups[1].Value);
            }
        }
        return locals;
    }

    private static bool find_member_def(string source, string memberName, out int offset, out int line, out string category)
    {
        offset = -1;
        line = 0;
        category = null;
        if (string.IsNullOrEmpty(source) || string.IsNullOrWhiteSpace(memberName))
            return false;

        string clean = NativeIdentifierScope.strip_strings_and_comments(source);
        string escaped = Regex.Escape(memberName);
        const string assignmentOp = @"(?:\+\+|--|\+=|-=|\*=|/=|%=|\|=|&=|\^=|<<=|>>=|=(?!=))";
        var candidates = new List<(int Offset, int OperatorOffset)>();

        foreach (Match match in Regex.Matches(clean, @"\bself\s*\.\s*(" + escaped + @")\s*(" + assignmentOp + @")"))
            candidates.Add((match.Groups[1].Index, match.Groups[2].Index));

        var locals = collect_def_locals(source);
        if (!locals.Contains(memberName))
        {
            foreach (Match match in Regex.Matches(clean, @"(?<![A-Za-z0-9_\.])(" + escaped + @")\s*(" + assignmentOp + @")"))
                candidates.Add((match.Groups[1].Index, match.Groups[2].Index));
        }

        if (candidates.Count == 0)
            return false;
        var best = candidates.OrderBy(x => x.Offset).First();
        offset = best.Offset;
        line = 1;
        for (int i = 0; i < Math.Min(offset, source.Length); i++)
            if (source[i] == '\n')
                line++;

        category = "Member.Variable";
        int p = best.OperatorOffset;
        while (p < clean.Length && clean[p] != '=')
            p++;
        if (p < clean.Length && clean[p] == '=')
        {
            p++;
            while (p < clean.Length && char.IsWhiteSpace(clean[p]))
                p++;
            if (p + 8 <= clean.Length && clean.AsSpan(p).StartsWith("function".AsSpan(), StringComparison.Ordinal))
                category = "Member.Method";
        }
        return true;
    }

    private static CodeNavigationLocation member_location(UndertaleCode code, string source, string memberName)
    {
        if (code?.Name?.Content == null || !find_member_def(source, memberName, out int offset, out int line, out _))
            return null;
        return new CodeNavigationLocation(code.Name.Content, offset, line, 1);
    }

    private CodeNavigationLocation find_member_loc(UndertaleData data, string source)
    {
        if (!get_member_at_caret(DecompiledEditor, out string expression, out string memberName))
            return null;
        var cache = mainWindow.feather_resources;
        cache.init(data);
        string codeName = CurrentDecompiled?.Name?.Content;
        var inference = feather_instances.get_instance_inference(cache, data, codeName, source, decompile_code);
        var names = FeatherMemberCompletion.find_objects(cache, data, codeName, source, DecompiledEditor.CaretOffset, expression, inference);
        if (names.Count == 0)
            return null;
        string currentOwner = cache.find_owner(data, codeName);
        if (names.Contains(currentOwner, StringComparer.Ordinal) && member_location(CurrentDecompiled, source, memberName) is { } live)
            return live;
        var found = new List<CodeNavigationLocation>();
        foreach (string objectName in names)
        {
            var visited = new HashSet<UndertaleGameObject>();
            var obj = data.GameObjects.FirstOrDefault(candidate => candidate?.Name?.Content == objectName);
            CodeNavigationLocation candidate = null;
            while (obj != null && visited.Add(obj) && data.GameObjects.Contains(obj) && candidate == null)
            {
                foreach (var item in FeatherObjectMembers.enumerate_event_code(obj))
                {
                    var code = item.Code?.ParentEntry ?? item.Code;
                    candidate = member_location(code, decompile_code(data, code), memberName);
                    if (candidate != null)
                        break;
                }
                obj = obj.ParentId;
            }
            if (candidate != null)
                found.Add(candidate);
        }
        var distinct = found.GroupBy(candidate => (candidate.CodeName, candidate.Offset)).ToList();
        return distinct.Count == 1 ? distinct[0].First() : null;
    }

    private async Task navigate_definition()
    {
        if (location_busy)
            return;
        var data = mainWindow.Data;
        var origin = DataContext;
        if (!await mainWindow.finish_compile(data, () => IsLoaded && ReferenceEquals(DataContext, origin)))
            return;
        var departure = capture_location(data);
        if (departure == null || !get_live_feather_src(data, CurrentDecompiled, out string source))
            return;
        try
        {
            string identifier = GetIdentifierAtEditorCaret(DecompiledEditor, out int caret);
            if (string.IsNullOrWhiteSpace(identifier))
                return;
            if (find_member_loc(data, source) is { } member)
            {
                await jump_to_location(data, member);
                return;
            }
            var declaration = FindCurrentDocumentDeclaration(DecompiledEditor, identifier, caret);
            if (declaration != null)
            {
                await jump_to_location(data, new CodeNavigationLocation(departure.CodeName, declaration.Offset, declaration.Line, 1));
                return;
            }
            var cache = mainWindow.feather_resources;
            cache.init(data);
            cache.ResourceObjectCache.TryGetValue(identifier, out var resource);
            if (resource == null)
            {
                var inference = feather_instances.get_instance_inference(cache, data, departure.CodeName, source, decompile_code);
                string objectName = null;
                if (identifier == "other")
                    FeatherInstanceInference.find_other_obj(cache, data, departure.CodeName, source, inference, caret, out objectName);
                else if (inference.TryGetValue(identifier, out var inferred) && inferred.Objects.Count == 1)
                    objectName = inferred.Objects.First();
                if (objectName != null)
                    cache.ResourceObjectCache.TryGetValue(objectName, out resource);
            }
            var code = definition_code(data, source, identifier, Math.Min(caret, source.Length - 1));
            if (resource is UndertaleCode || ((split_secondary || room_mini) && code != null) || (resource == null && code != null))
            {
                code ??= resource as UndertaleCode;
                var root = code.ParentEntry ?? code;
                var child = code.ParentEntry == null ? null : child_declaration(decompile_code(data, root), code);
                await jump_to_location(data, new CodeNavigationLocation(root.Name.Content, child?.Offset ?? -1, child?.Line ?? 1, 1));
                return;
            }
            if (resource == null || room_mini)
                return;
            var currentCode = CurrentDecompiled;
            var tab = mainWindow.CurrentTab;
            location_busy = true;
            try
            {
                if (await mainWindow.SaveCodeChanges() == MainWindow.SaveResult.Error || !ReferenceEquals(mainWindow.Data, data) ||
                    !ReferenceEquals(mainWindow.CurrentTab, tab) || !ReferenceEquals(DataContext, currentCode) ||
                    !get_live_feather_src(data, currentCode, out _))
                    return;
                if (await mainWindow.open_reference(data, this, resource, true))
                    record_departure(data, departure);
            }
            finally
            {
                location_busy = false;
            }
        }
        catch (Exception error)
        {
            error_log.Report(nameof(navigate_definition) + ": ", error);
        }
    }

    private async Task navigate_document_boundary(bool end)
    {
        var data = mainWindow.Data;
        var origin = DataContext;
        if (!await mainWindow.finish_compile(data, () => IsLoaded && ReferenceEquals(DataContext, origin)) ||
            capture_location(data) == null)
            return;
        var owner = room_selection_owner ?? attached_owner(data, CurrentDecompiled) ?? NativeObjectSearchScope.find_owner(data, CurrentDecompiled);
        var entries = owner == null ? null : object_entries(owner, data, gm_dock_layout.event_label);
        if (owner != null && (entries == null || entries.Count == 0))
            return;
        var code = owner == null ? CurrentDecompiled : (end ? entries.Last() : entries.First()).Target;
        code = code?.ParentEntry ?? code;
        if (code?.Name?.Content == null)
            return;
        await jump_to_location(data, new CodeNavigationLocation(code.Name.Content, -1, end ? int.MaxValue : 1, end ? int.MaxValue : 1));
    }

    private static void PlaceEditorAtCodeLocation(ICSharpCode.AvalonEdit.TextEditor editor, CodeNavigationLocation location)
    {
        if (editor?.Document == null || location == null)
            return;
        int targetOffset = -1;
        if (location.Offset >= 0 && location.Offset <= editor.Document.TextLength)
        {
            var offsetLine = editor.Document.GetLineByOffset(location.Offset);
            if (offsetLine.LineNumber == location.Line)
                targetOffset = location.Offset;
        }
        if (targetOffset < 0)
        {
            int lineNumber = Math.Max(1, Math.Min(location.Line, editor.Document.LineCount));
            var line = editor.Document.GetLineByNumber(lineNumber);
            targetOffset = Math.Min(line.EndOffset, line.Offset + Math.Clamp(location.Column - 1, 0, line.Length));
        }
        editor.CaretOffset = Math.Max(0, Math.Min(targetOffset, editor.Document.TextLength));
        editor.SelectionLength = 0;
        editor.ScrollToLine(editor.Document.GetLineByOffset(editor.CaretOffset).LineNumber);
        editor.Focus();
    }

    internal Func<UndertaleCode, Func<UndertaleCodeEditor, bool>, Task<bool>> route_room_location;
}
