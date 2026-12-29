using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Input;
using System.Windows.Threading;
using UndertaleModLib;
using UndertaleModLib.Compiler;
using UndertaleModLib.Decompiler;
using UndertaleModLib.Models;

namespace UndertaleModTool.Windows;

public partial class SearchInCodeView
{
    private async Task replace_all()
    {
        if (Busy || disposed || isSearchInProgress || mode != Mode.Replace)
            return;
        reset_scope();
        var data = mainWindow.Data;
        if (data == null)
        {
            StatusBarTextBlock.Text = "No data.win loaded.";
            return;
        }
        if (!set_scope(out var scope))
            return;

        NativeSearchReplace.Plan plan;
        bool rename_functions = RenameFunctions.IsChecked == true;
        var settings = capture_options();
        var project = mainWindow.Project;
        var lexical = local_rename;
        string lexical_name = ReplacementText.Text;
        try
        {
            if (lexical != null && (rename_functions || scope == null || scope.Count != 1 || !scope.Contains(local_rename_root) ||
                !string.Equals(SearchTextBox.Text, NativeSearchSafety.identifier_pattern(lexical.Identifier), StringComparison.Ordinal) ||
                NativeIdentifierScope.is_resource(data, lexical_name) || NativeIdentifierScope.is_function(data, lexical.Source, lexical_name) ||
                NativeIdentifierScope.is_builtin_variable(data, lexical_name)))
                throw new InvalidOperationException("The requested Rename is not safe in this code scope.");
            if (mainWindow.has_uncompiled_code)
                throw new InvalidOperationException("Compile or save the currently edited code before using Search & Replace.");
            if (settings.Assembly && !rename_functions)
                throw new InvalidOperationException("Replace All requires GML search, not disassembly.");
            if (rename_functions && scope != null)
                throw new InvalidOperationException("Replacement would exceed the current object scope.");
            if (rename_functions && project != null)
                throw new InvalidOperationException("Function renaming requires a loaded data.win, not an open project.");
            plan = rename_functions
                ? NativeSearchReplace.preflight_batch(data, read_rename_pairs())
                : NativeSearchReplace.preflight(data, SearchTextBox.Text.Replace("\r\n", "\n"), ReplacementText.Text,
                    settings.CaseSensitive, settings.Regex, settings.Multiline,
                    scope == null && settings.FilterExpanded ? settings.NameFilter : null,
                    settings.NameCase, settings.NameRegex, scope);
        }
        catch (Exception ex)
        {
            StatusBarTextBlock.Text = "Error: " + ex.Message;
            return;
        }
        if (plan.CodeRoots.Length == 0)
            return;

        busy = isSearchInProgress = true;
        ModeSelector.IsEnabled = SearchButton.IsEnabled = ReplaceButton.IsEnabled = false;
        Window host = Window.GetWindow(this) ?? mainWindow;
        var enabled_windows = Application.Current.Windows.Cast<Window>()
            .Where(window => window.IsEnabled && window.IsVisible).ToArray();
        LoaderDialog loader = null;
        DispatcherTimer timer = null;
        using var cancellation = new CancellationTokenSource();
        bool mutation_started = false;
        bool committed = false;
        bool rollback_failed = false;
        Collaboration.RenameTracking.Pending pending_rename = null;
        string failure = null;
        int processed = 0;
        try
        {
            loader = new LoaderDialog("Preparing code entries...", null) { Owner = host, PreventClose = true, Focusable = true };
            loader.PreviewKeyDown += (_, e) =>
            {
                if (e.Key == Key.Escape)
                {
                    e.Handled = true;
                    if (!mutation_started)
                        cancellation.Cancel();
                }
            };
            loader.Show();
            foreach (Window window in enabled_windows)
                window.IsEnabled = false;
            if (loader.IsActive)
                loader.Focus();
            loader.Maximum = plan.CodeRoots.Length;
            loader.SavedStatusText = "Code entries";
            loader.ReportProgress(0);
            timer = new DispatcherTimer(DispatcherPriority.Background, Dispatcher) { Interval = TimeSpan.FromMilliseconds(100) };
            timer.Tick += (_, _) => loader.ReportProgress(Volatile.Read(ref processed));
            timer.Start();
            Func<string, string> replace = lexical == null ? plan.replacement() : source => lexical.replace(source, lexical_name);
            var source_index = new Mewsrc.SourceIndex(data);
            var context = new GlobalDecompileContext(data);
            var changes = await Task.Run(() =>
            {
                var result = new List<NativeSearchReplace.SourceChange>();
                var authored_records = Mewsrc.capture_records(data)
                    .GroupBy(record => record.Split(':', 4)[2], StringComparer.Ordinal)
                    .ToDictionary(group => group.Key, group => group.ToArray(), StringComparer.Ordinal);
                foreach (var code in plan.CodeRoots)
                {
                    cancellation.Token.ThrowIfCancellationRequested();
                    string name = code.Name.Content;
                    string source;
                    if (project == null || !project.TryGetCodeSource(code, out source))
                    {
                        string raw = new Underanalyzer.Decompiler.DecompileContext(context, code,
                            data.ToolInfo.DecompilerSettings).DecompileToString();
                        if (raw == null || raw.StartsWith("/*\nDECOMPILER FAILED", StringComparison.Ordinal) ||
                            raw.StartsWith("/*\r\nDECOMPILER FAILED", StringComparison.Ordinal))
                            throw new InvalidOperationException("Could not decompile " + name);
                        source = raw;
                        if (source_index.has_record(name))
                        {
                            var resolved = Mewsrc.ResolveDecompiled(name, raw, source_index);
                            if (resolved.Provenance == "underanalyzer-decompiled")
                            {
                                string key = Convert.ToBase64String(System.Text.Encoding.UTF8.GetBytes(name));
                                if (lexical == null && !rename_functions && string.Equals(raw, replace(raw), StringComparison.Ordinal) &&
                                    authored_records.TryGetValue(key, out var candidates) &&
                                    candidates.All(record => Mewsrc.TryDecodeEmbeddedSourceRecord(record, out var authored) &&
                                        string.Equals(authored.CodeName, name, StringComparison.Ordinal) &&
                                        string.Equals(authored.Source, replace(authored.Source), StringComparison.Ordinal)))
                                {
                                    Interlocked.Increment(ref processed);
                                    continue;
                                }
                                throw new InvalidOperationException("Could not verify Mewsrc for " + name);
                            }
                            source = resolved.Source;
                        }
                    }
                    string updated = replace(source);
                    if (!string.Equals(source, updated, StringComparison.Ordinal))
                        result.Add(new NativeSearchReplace.SourceChange(code, name, updated, source));
                    Interlocked.Increment(ref processed);
                }
                return result;
            });
            timer.Stop();
            cancellation.Token.ThrowIfCancellationRequested();
            if (!ReferenceEquals(data, mainWindow.Data) || !ReferenceEquals(project, mainWindow.Project) ||
                mainWindow.has_uncompiled_code || !set_scope(out var current_scope) ||
                (scope != null && (current_scope == null || !scope.SetEquals(current_scope))))
                throw new InvalidOperationException("The loaded .win changed during preparation.");
            if (changes.Count == 0)
            {
                if (rename_functions)
                    throw new InvalidOperationException("No matching GML source was found for the function rename.");
                StatusBarTextBlock.Text = "";
                return;
            }
            NativeSearchReplace.validate_sources(plan, changes);
            var structure = rename_functions ? new NativeSearchReplace.MetadataStructure(data) : null;
            var slots = plan.CodeRenames.Select(code =>
            {
                var function = plan.FunctionRenames.Single(item => item.From == code.From && item.To == code.To);
                var script = plan.ScriptRenames.Single(item => item.From == code.From && item.To == code.To);
                return new AtomicSearchExecution.RenameSlot((UndertaleCode)code.Entry,
                    (UndertaleFunction)function.Entry, (UndertaleScript)script.Entry, code.From, code.To);
            }).ToArray();
            var replacements = changes.Select(change =>
                new AtomicSearchExecution.Replacement(change.Entry, change.CodeName, change.ReplacedSource)).ToArray();
            loader.ReportProgress("Replacing...");
            StatusBarTextBlock.Text = "Replacing...";
            var previous_lookup = rename_functions
                ? AssetCollectionStore.make_lookup(data, AssetCollections.StoreServices)
                : null;
            if (rename_functions && PrivateConfiguration.PrivateMode)
                pending_rename = Collaboration.RenameTracking.Begin(data, mainWindow.FilePath, plan, changes);
            pending_rename?.MarkMutationStarted();
            mutation_started = true;
            var compiled = await Task.Run(() => AtomicSearchExecution.execute(data, replacements, slots,
                action => Dispatcher.Invoke(action), () =>
                {
                    if (!ReferenceEquals(data, mainWindow.Data) || !ReferenceEquals(project, mainWindow.Project))
                        throw new InvalidOperationException("The loaded data file was changed during replacement.");
                    structure?.verify(plan);
                    pending_rename?.Complete();
                }));
            if (!compiled.Successful)
                throw new InvalidOperationException(compiled.PrintAllErrors(true));

            committed = true;
            if (rename_functions)
                AssetCollections.apply_resource_renames(data, plan.CodeRenames.Concat(plan.FunctionRenames).Concat(plan.ScriptRenames)
                    .Select(rename => ((object)rename.Entry, rename.From, rename.To)), previous_lookup);
            if (project != null)
                foreach (var change in changes)
                {
                    project.UpdateCodeSource(change.Entry, change.ReplacedSource);
                    project.MarkAssetForExport(change.Entry);
                }
            history.clear();
            set_results(new ObservableCollection<Result>());
            StatusBarTextBlock.Text = "Code replacement completed.";
        }
        catch (OperationCanceledException) when (cancellation.IsCancellationRequested && !mutation_started)
        {
            StatusBarTextBlock.Text = "Replacement canceled.";
        }
        catch (Exception ex)
        {
            if (!committed && pending_rename != null)
            {
                try
                {
                    if (mutation_started && ex is not AggregateException && !data.ToolInfo.rollback_failed)
                        pending_rename.RollbackAfterMutation();
                    else if (!mutation_started)
                        pending_rename.AbortBeforeMutation();
                }
                catch (Exception journal_error)
                {
                    ex = new AggregateException(ex, journal_error);
                }
            }
            System.Diagnostics.Debug.WriteLine(ex);
            if (committed)
            {
                StatusBarTextBlock.Text = "Code replacement completed.";
                failure = ex.Message;
            }
            else if (mutation_started)
            {
                rollback_failed = ex is AggregateException || data.ToolInfo.rollback_failed;
                if (rollback_failed)
                {
                    mainWindow.CanSafelySave = false;
                    StatusBarTextBlock.Text = "The rollback failed. Do not save this data file.";
                    failure = "The rollback failed. Do not save this data file.\n\n" + ex;
                }
                else
                {
                    StatusBarTextBlock.Text = "Search & Replace failed. Changes were reverted.";
                    failure = StatusBarTextBlock.Text + "\n\n" + ex.Message;
                }
                history.clear();
                set_results(new ObservableCollection<Result>());
            }
            else
                StatusBarTextBlock.Text = "Error: " + ex.Message;
        }
        finally
        {
            timer?.Stop();
            try
            {
                if (mutation_started && !rollback_failed && ReferenceEquals(data, mainWindow.Data))
                {
                    mainWindow.UpdateTree();
                    await MainWindow.refresh_code_editors_async(data);
                }
            }
            catch (Exception ex)
            {
                System.Diagnostics.Debug.WriteLine(ex);
                if (committed)
                    failure ??= ex.Message;
            }
            finally
            {
                finish_search(loader, host, enabled_windows, focus_results: false, reset_rename: true);
            }
        }
        if (failure != null)
            MessageBoxExtensions.ShowMewMewDialog(host, failure, "Search & Replace - Import error",
                MessageBoxButton.OK, MessageBoxImage.Error);
    }
}
