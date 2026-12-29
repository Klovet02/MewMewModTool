using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using System.Windows.Threading;
using UndertaleModLib;
using static UndertaleModTool.FeatherMemberCompletion;

namespace UndertaleModTool;

public partial class UndertaleCodeEditor
{
    private static readonly FeatherCompletionRanking feather_completion_ranking = new();
    private long member_request;
    private string scoped_key;
    private bool scoped_pending;
    private List<AutocompleteCandidate> scoped_candidates;

    private async void request_scoped_completion(UndertaleData data, string prefix, bool allowAll)
    {
        var editor = DecompiledEditor;
        var document = editor.Document;
        var code = CurrentDecompiled;
        var cache = mainWindow.feather_resources;
        cache.init(data);
        string source = document.Text;
        int caret = editor.CaretOffset;
        string codeName = code?.Name?.Content;
        string owner = cache.find_owner(data, codeName);
        string key = codeName + "\0" + source.Remove(caret - prefix.Length, prefix.Length) + "\0" + (caret - prefix.Length);
        if (scoped_key == key)
            return;
        scoped_key = key;
        scoped_candidates = null;
        scoped_pending = false;
        long request = ++member_request;
        try
        {
            var inference = feather_instances.get_instance_inference(cache, data, codeName, source, decompile_code);
            bool withScope = find_with_objs(cache, data, codeName, source, caret, inference, out var objects);
            string script = null;
            if (!withScope && Settings.Instance.autocomplete_obj_vars)
            {
                if (!string.IsNullOrEmpty(owner))
                    objects.Add(owner);
                else
                    script = script_name(code);
            }
            if (!withScope && objects.Count == 0 && script == null)
                return;
            scoped_pending = true;
            long generation = cache.Generation;
            long revision = data.compilation_revision;
            bool current()
            {
                if (request != member_request || scoped_key != key || !autocomplete_valid(data) ||
                    !ReferenceEquals(document, editor.Document) || !ReferenceEquals(code, CurrentDecompiled) ||
                    (!editor.IsKeyboardFocusWithin && feather_completion?.IsKeyboardFocusWithin != true))
                    return false;
                cache.init(data);
                return cache.Generation == generation && data.compilation_revision == revision;
            }
            async Task<bool> checkpoint()
            {
                await Dispatcher.Yield(DispatcherPriority.Background);
                return current();
            }
            var all = script != null ? script_candidates(data, script, source) :
                await make_candidates_async(cache, data, objects, owner, source,
                    (project, entry) => decompile_code(project, entry, false), gm_dock_layout.event_label,
                    checkpoint, withScope ? caret : -1);
            if (all == null || !current() || autocomplete_suppressed(editor, Math.Max(0, editor.CaretOffset - 1)))
                return;
            string now = autocomplete_prefix(editor);
            if ((!allowAll && now.Length < 2) || get_ctx(document.Text, editor.CaretOffset, out _, out _) ||
                key != codeName + "\0" + document.Text.Remove(editor.CaretOffset - now.Length, now.Length) + "\0" + (editor.CaretOffset - now.Length))
                return;
            if (!withScope && !Settings.Instance.autocomplete_obj_vars)
                return;
            var ready = scoped_candidates_for(all, withScope);
            scoped_candidates = ready;
            if (ready.Count == 0)
                return;
            var matches = normal_completion_matches(data, now, allowAll);
            if (matches.Count == 0)
                return;
            show_completion(data, now, matches, false);
            scoped_key = key;
            scoped_candidates = ready;
        }
        catch (Exception error)
        {
            System.Diagnostics.Debug.WriteLine(error);
        }
        finally
        {
            if (request == member_request)
                scoped_pending = false;
        }
    }


    private async void open_member_completion(UndertaleData data, string source, int caret, string expression)
    {
        if (expression == "global" && Settings.Instance.autocomplete_global_variables)
        {
            try
            {
                if (!get_ctx(source, caret, out _, out string prefix))
                    return;
                var cache = mainWindow.feather_resources;
                cache.init(data);
                var candidates = filter(after_load.load_globalvar(data)
                    .Select(variable => variable.Name?.Content)
                    .Where(name => !string.IsNullOrEmpty(name) &&
                        (char.IsLetter(name[0]) || name[0] == '_') &&
                        name.All(c => char.IsLetterOrDigit(c) || c == '_'))
                    .Distinct(StringComparer.Ordinal)
                    .Select(name => new AutocompleteCandidate { Name = name, Category = "Global variable" }),
                    prefix, feather_completion_ranking);
                if (candidates.Count == 0)
                {
                    close_completion();
                    return;
                }
                if (feather_completion != null && completion_expression == expression && completion_popup_valid(data))
                {
                    var list = feather_completion.CompletionList;
                    var existing = new HashSet<string>(list.CompletionData.Select(item => item.Text), StringComparer.Ordinal);
                    bool added = false;
                    foreach (var candidate in candidates)
                    {
                        if (!existing.Add(candidate.Name))
                            continue;
                        double priority = feather_completion_ranking.rank(candidate.Name, candidate.Category, prefix);
                        list.CompletionData.Add(new FeatherCompletionData(this, DecompiledEditor, data, candidate, priority));
                        added = true;
                    }
                    if (added)
                        reset_completion_filter(list);
                    list.SelectItem(prefix);
                }
                else
                {
                    show_completion(data, prefix, candidates, true);
                    if (feather_completion != null)
                        completion_expression = expression;
                }
            }
            catch (Exception error)
            {
                System.Diagnostics.Debug.WriteLine(error);
                close_completion();
            }
            return;
        }

        if (completion_expression == expression)
            return;
        close_completion();
        long request = member_request;
        completion_expression = expression;
        try
        {
            var editor = DecompiledEditor;
            var document = editor.Document;
            var code = CurrentDecompiled;
            var cache = mainWindow.feather_resources;
            cache.init(data);
            long generation = cache.Generation;
            long revision = data.compilation_revision;
            int member_generation = cache.Members.get_generation(data);
            bool current()
            {
                if (request != member_request || !autocomplete_valid(data) || !editor.IsKeyboardFocusWithin ||
                    !ReferenceEquals(editor.Document, document) || !ReferenceEquals(CurrentDecompiled, code) ||
                    completion_expression != expression)
                    return false;
                cache.init(data);
                return generation == cache.Generation && revision == data.compilation_revision &&
                    member_generation == cache.Members.get_generation(data);
            }
            async Task<bool> checkpoint()
            {
                await Dispatcher.Yield(DispatcherPriority.Background);
                return current();
            }
            string codeName = code?.Name?.Content;
            string owner = cache.find_owner(data, codeName);
            var inference = feather_instances.get_instance_inference(cache, data, codeName, source, decompile_code);
            var objects = find_objects(cache, data, codeName, source, caret, expression, inference);
            string script = null;
            if (objects.Count == 0 && Settings.Instance.autocomplete_obj_vars && (expression is "self" or "id") &&
                !find_with_objs(cache, data, codeName, source, caret, inference, out _))
                script = script_name(code);
            if (objects.Count == 0 && script == null)
                return;
            var all = script != null ? script_candidates(data, script, source) :
                await make_candidates_async(cache, data, objects, owner, source,
                    (project, entry) => decompile_code(project, entry, false), gm_dock_layout.event_label, checkpoint);
            if (all == null || !current() || !get_ctx(document.Text, editor.CaretOffset, out string currentExpression, out string currentPrefix) ||
                currentExpression != expression || autocomplete_suppressed(editor, Math.Max(0, editor.CaretOffset - 1)))
                return;
            var candidates = filter(all, currentPrefix, feather_completion_ranking);
            if (candidates.Count > 0)
            {
                show_completion(data, currentPrefix, candidates, true);
                if (feather_completion != null)
                    completion_expression = expression;
            }
        }
        catch (Exception error)
        {
            System.Diagnostics.Debug.WriteLine(error);
        }
        finally
        {
            if (request == member_request && feather_completion == null)
                close_completion();
        }
    }
}
