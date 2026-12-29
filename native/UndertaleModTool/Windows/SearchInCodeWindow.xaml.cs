using System;
using System.Collections;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Linq;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Threading;
using System.Windows.Media;
using UndertaleModLib;
using UndertaleModLib.Compiler;
using UndertaleModLib.Decompiler;
using UndertaleModLib.Models;

namespace UndertaleModTool.Windows;

public partial class SearchInCodeView : UserControl
{
    private enum Mode { Code, Replace, Rooms, Sprite, Flag }
    private sealed record CodeOptions(bool CaseSensitive, bool Regex, bool Multiline, bool Assembly,
        bool FilterExpanded, string NameFilter, bool NameCase, bool NameRegex, bool ExcludeComments, bool ExcludeStrings);

    private readonly MainWindow mainWindow;
    private static bool isSearchInProgress;
    internal static bool has_pending_changes => isSearchInProgress;
    private readonly NativeSearchDataScope data_scope = new();
    private readonly NativeSearchResultHistory<Mode> history = new();
    private readonly Dictionary<Mode, CodeOptions> options = new();
    private Mode mode;
    private bool switching;
    private bool busy;
    private bool navigating;
    private bool disposed;
    internal bool Busy => busy || navigating;

    public readonly record struct Result(string Code, int LineNumber, string LineText, UndertaleResource Target,
        bool Assembly = false, string Location = null)
    {
        public string DisplayText => Location == null
            ? GmlResourceNames.Display(Code, Settings.Instance.HideGmlPrefixes) + " at line " + LineNumber + ":  " + LineText
            : Code + " - " + Location + ":  " + LineText;
    }

    public ObservableCollection<Result> Results { get; private set; } = new();

    public SearchInCodeView(MainWindow owner, string query = null, bool inAssembly = false)
    {
        mainWindow = owner ?? throw new ArgumentNullException(nameof(owner));
        InitializeComponent();
        ModeSelector.ItemsSource = new[] { "Search in Code", "Search & Replace", "Find Objects in Rooms", "Find Objects with Sprite", "Flag Search" };
        init_replacement_controls();
        ModeSelector.SelectedIndex = 0;
        ResultsListView.ItemsSource = Results;
        ResultsListView.SetResourceReference(Control.BackgroundProperty, SystemColors.ControlBrushKey);
        ResultsListView.SetResourceReference(Control.ForegroundProperty, SystemColors.ControlTextBrushKey);
        ResultsListView.SetResourceReference(Control.BorderBrushProperty, SystemColors.ActiveBorderBrushKey);
        ResultsListView.Loaded += (_, _) => ThemeSearchScrollSurface(ResultsListView);
        ResultsListView.IsEnabledChanged += (_, _) =>
            Dispatcher.BeginInvoke(new Action(() => ThemeSearchScrollSurface(ResultsListView)), DispatcherPriority.Loaded);
        ModeSelector.SelectionChanged += change_mode;
        SearchTextBox.TextChanged += (_, _) => refresh_flag_description();
        SearchLayout.SizeChanged += (_, _) => limit_flag_description_height();
        FlagDescriptionSplitter.DragCompleted += (_, _) => save_flag_description_height();
        FlagDescriptionSplitter.KeyUp += (_, e) =>
        {
            if (e.Key is Key.Up or Key.Down)
                save_flag_description_height();
        };
        IsVisibleChanged += (_, _) => refresh_flag_description();
        Loaded += (_, _) =>
        {
            FlagDescriptionMetadata.Changed -= refresh_flag_description;
            FlagDescriptionMetadata.Changed += refresh_flag_description;
            refresh_flag_description();
        };
        Unloaded += (_, _) => FlagDescriptionMetadata.Changed -= refresh_flag_description;
        mainWindow.PropertyChanged += data_changed;
        data_scope.refresh(mainWindow.Data);
        focus_query(query, inAssembly);
        update_mode();
    }

    private static ScrollViewer FindSearchScrollViewer(DependencyObject root)
    {
        if (root is ScrollViewer scroll)
            return scroll;
        for (int i = 0; i < VisualTreeHelper.GetChildrenCount(root); i++)
        {
            var found = FindSearchScrollViewer(VisualTreeHelper.GetChild(root, i));
            if (found != null)
                return found;
        }
        return null;
    }

    private static void ThemeSearchScrollSurface(ListView list)
    {
        if (!list.IsLoaded)
            return;
        var scroll = FindSearchScrollViewer(list);
        if (scroll == null)
            return;
        scroll.SetResourceReference(Control.BackgroundProperty, SystemColors.ControlBrushKey);
        scroll.SetResourceReference(Control.ForegroundProperty, SystemColors.ControlTextBrushKey);
        scroll.SetResourceReference(Control.BorderBrushProperty, SystemColors.ActiveBorderBrushKey);
    }

    internal void dock_results(Grid host)
    {
        SearchLayout.Children.Remove(ResultsListView);
        Grid.SetRow(ResultsListView, 0);
        host.Children.Add(ResultsListView);
        SearchControlsRow.Height = new GridLength(1, GridUnitType.Star);
        Grid.SetRow(FlagDescriptionSplitter, 1);
        OptionsRow.Height = new GridLength(1, GridUnitType.Star);
        ResultsRow.Height = new GridLength(0);
        OptionsScroller.VerticalScrollBarVisibility = ScrollBarVisibility.Auto;
        NameFilterPanel.Orientation = Orientation.Vertical;
        NameFilterTextBox.Width = double.NaN;
        NameFilterTextBox.HorizontalAlignment = HorizontalAlignment.Stretch;
    }

    internal void restore_results(Grid host)
    {
        host.Children.Remove(ResultsListView);
        if (ResultsListView.Parent == null)
        {
            Grid.SetRow(ResultsListView, 4);
            SearchLayout.Children.Add(ResultsListView);
        }
        SearchControlsRow.Height = GridLength.Auto;
        Grid.SetRow(FlagDescriptionSplitter, 3);
        OptionsRow.Height = GridLength.Auto;
        ResultsRow.Height = new GridLength(1, GridUnitType.Star);
        OptionsScroller.VerticalScrollBarVisibility = ScrollBarVisibility.Disabled;
        NameFilterPanel.Orientation = Orientation.Horizontal;
        NameFilterTextBox.Width = 180;
        NameFilterTextBox.HorizontalAlignment = HorizontalAlignment.Left;
    }

    internal void dispose()
    {
        if (disposed)
            return;
        disposed = true;
        mainWindow.PropertyChanged -= data_changed;
        history.clear();
        Results.Clear();
    }

    internal void focus_query(string query, bool inAssembly)
    {
        if (Busy)
            return;
        if (!string.IsNullOrEmpty(query) && query.Length <= 256 && query.Count(x => x == '\n') <= 16)
        {
            ModeSelector.SelectedIndex = (int)Mode.Code;
            SearchTextBox.Text = query;
            InAssemblyCheckBox.IsChecked = inAssembly;
        }
        Dispatcher.BeginInvoke(new Action(() =>
        {
            if (!disposed && IsVisible)
            {
                SearchTextBox.Focus();
                SearchTextBox.SelectAll();
            }
        }), DispatcherPriority.Input);
    }

    internal async Task find_reference_target(UndertaleData data, string target, bool findObjectsInRooms, bool reset_code_options = false)
    {
        if (Busy || disposed || isSearchInProgress || !ReferenceEquals(mainWindow.Data, data))
            return;
        ModeSelector.SelectedIndex = findObjectsInRooms ? (int)Mode.Rooms : (int)Mode.Code;
        if (reset_code_options && !findObjectsInRooms)
            restore_options(new CodeOptions(false, false, false, false, false, "", false, false, false, false));
        SearchTextBox.Text = target;
        await search();
    }

    internal async Task find_usages(UndertaleData data, string pattern, string namePattern)
    {
        if (Busy || disposed || isSearchInProgress || !ReferenceEquals(mainWindow.Data, data))
            return;
        ModeSelector.SelectedIndex = (int)Mode.Code;
        SearchTextBox.Text = pattern;
        RegexSearchCheckBox.IsChecked = true;
        CaseSensitiveCheckBox.IsChecked = true;
        MultilineRegexCheckBox.IsChecked = false;
        InAssemblyCheckBox.IsChecked = false;
        ExcludeCommentsCheckBox.IsChecked = true;
        ExcludeStringsCheckBox.IsChecked = true;
        FilterByNameExpander.IsExpanded = namePattern != null;
        NameFilterTextBox.Text = namePattern ?? "";
        NameRegexSearchCheckBox.IsChecked = namePattern != null;
        NameCaseSensitiveCheckBox.IsChecked = true;
        await search();
    }

    private void data_changed(object sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName == nameof(MainWindow.Data))
            reset_scope();
    }

    private bool reset_scope()
    {
        if (!data_scope.refresh(mainWindow.Data))
            return false;
        history.clear();
        invalidate_scope();
        set_results(new ObservableCollection<Result>());
        StatusBarTextBlock.Text = "";
        update_mode();
        return true;
    }

    private CodeOptions capture_options() => new(CaseSensitiveCheckBox.IsChecked == true,
        RegexSearchCheckBox.IsChecked == true, MultilineRegexCheckBox.IsChecked == true,
        InAssemblyCheckBox.IsChecked == true, FilterByNameExpander.IsExpanded, NameFilterTextBox.Text,
        NameCaseSensitiveCheckBox.IsChecked == true, NameRegexSearchCheckBox.IsChecked == true,
        ExcludeCommentsCheckBox.IsChecked == true, ExcludeStringsCheckBox.IsChecked == true);

    private void restore_options(CodeOptions value)
    {
        CaseSensitiveCheckBox.IsChecked = value.CaseSensitive;
        RegexSearchCheckBox.IsChecked = value.Regex;
        MultilineRegexCheckBox.IsChecked = value.Multiline;
        InAssemblyCheckBox.IsChecked = value.Assembly;
        FilterByNameExpander.IsExpanded = value.FilterExpanded;
        NameFilterTextBox.Text = value.NameFilter;
        NameCaseSensitiveCheckBox.IsChecked = value.NameCase;
        NameRegexSearchCheckBox.IsChecked = value.NameRegex;
        ExcludeCommentsCheckBox.IsChecked = value.ExcludeComments;
        ExcludeStringsCheckBox.IsChecked = value.ExcludeStrings;
    }

    private void change_mode(object sender, SelectionChangedEventArgs e)
    {
        if (switching || ModeSelector.SelectedIndex < 0 || (Mode)ModeSelector.SelectedIndex == mode)
            return;
        if (Busy)
        {
            switching = true;
            ModeSelector.SelectedIndex = (int)mode;
            switching = false;
            return;
        }
        reset_scope();
        if (mode == Mode.Replace)
        {
            CurrentObjectOnly.IsChecked = false;
            invalidate_scope();
        }
        history.save(mode, Results, StatusBarTextBlock.Text, "", ResultsListView.SelectedIndex);
        options[mode] = capture_options();
        mode = (Mode)ModeSelector.SelectedIndex;
        if (options.TryGetValue(mode, out var previous))
            restore_options(previous);
        var saved = history.get_or_create(mode, () => new ObservableCollection<Result>());
        set_results((ObservableCollection<Result>)saved.Results);
        StatusBarTextBlock.Text = saved.CodeStatus;
        if (saved.SelectedIndex >= 0 && saved.SelectedIndex < Results.Count)
            ResultsListView.SelectedIndex = saved.SelectedIndex;
        update_mode();
    }

    private void update_mode()
    {
        bool replace = mode == Mode.Replace;
        bool batch = replace && RenameFunctions.IsChecked == true;
        bool code = mode == Mode.Code || replace;
        bool scoped = replace && (CurrentObjectOnly.IsChecked == true || standalone_scope != null);
        CodeOptionsPanel.Visibility = code && !batch ? Visibility.Visible : Visibility.Collapsed;
        FilterByNameExpander.Visibility = code && !batch && !scoped ? Visibility.Visible : Visibility.Collapsed;
        ExcludeCommentsCheckBox.Visibility = ExcludeStringsCheckBox.Visibility = mode == Mode.Code ? Visibility.Visible : Visibility.Collapsed;
        SpriteOptionsPanel.Visibility = mode == Mode.Sprite ? Visibility.Visible : Visibility.Collapsed;
        ReplacementControls.Visibility = ReplaceButton.Visibility = replace ? Visibility.Visible : Visibility.Collapsed;
        ReplaceButton.IsEnabled = replace && !Busy && !isSearchInProgress;
        StandardReplacementControls.Visibility = SearchTextBox.Visibility = batch ? Visibility.Collapsed : Visibility.Visible;
        BatchRenameControls.Visibility = batch ? Visibility.Visible : Visibility.Collapsed;
        CurrentObjectOnly.IsEnabled = !batch && !standalone_scope_locked;
        SearchTextBox.IsReadOnly = replace && local_rename != null;
        CaseSensitiveCheckBox.IsEnabled = RegexSearchCheckBox.IsEnabled = MultilineRegexCheckBox.IsEnabled = InAssemblyCheckBox.IsEnabled = !replace || local_rename == null;
        SearchButton.Visibility = batch ? Visibility.Collapsed : Visibility.Visible;
        SearchButton.Content = mode switch { Mode.Replace => "Find All", Mode.Rooms or Mode.Sprite => "Find Objects", Mode.Flag => "Find Flags", _ => "Search" };
        refresh_flag_description();
    }

    private void refresh_flag_description()
    {
        if (FlagDescriptionTextBlock == null)
            return;
        string description = null;
        bool found = mode == Mode.Flag && int.TryParse(SearchTextBox.Text.Trim(), out int id) && id >= 0 &&
            FlagDescriptionMetadata.get_entry(Settings.Instance.FeatherGameProfile, id, false, out description);
        string text = found ? description : "";
        if (FlagDescriptionTextBlock.Text != text)
        {
            FlagDescriptionTextBlock.Text = text;
            FlagDescriptionPane.ScrollToHome();
        }
        bool was_visible = FlagDescriptionPane.Visibility == Visibility.Visible;
        FlagDescriptionPane.Visibility = found ? Visibility.Visible : Visibility.Collapsed;
        FlagDescriptionSplitter.Visibility = found ? Visibility.Visible : Visibility.Collapsed;
        if (!found)
            FlagDescriptionRow.Height = new GridLength(0);
        else if (!was_visible)
        {
            double height = Settings.Instance.FlagDescriptionHeight;
            FlagDescriptionRow.Height = new GridLength(double.IsFinite(height) && height >= 0 ? height : 96);
        }
        limit_flag_description_height();
    }

    private void limit_flag_description_height()
    {
        double height = SearchLayout.ActualHeight;
        double reserved = Math.Min(180, height * 0.65);
        FlagDescriptionRow.MaxHeight = Math.Max(0, height - reserved - FlagDescriptionSplitter.Height);
    }

    private void save_flag_description_height()
    {
        if (FlagDescriptionPane.Visibility != Visibility.Visible)
            return;
        double height = Math.Min(FlagDescriptionRow.Height.Value, FlagDescriptionRow.MaxHeight);
        if (!double.IsFinite(height) || height < 0 || Math.Abs(Settings.Instance.FlagDescriptionHeight - height) < 0.5)
            return;
        Settings.Instance.FlagDescriptionHeight = height;
        Settings.Save();
    }

    private void set_results(ObservableCollection<Result> value)
    {
        Results = value;
        ResultsListView.ItemsSource = value;
    }

    private static Regex regex(string pattern, bool case_sensitive, bool multiline = false) => new(pattern,
        RegexOptions.Compiled | (case_sensitive ? RegexOptions.None : RegexOptions.IgnoreCase) |
        (multiline ? RegexOptions.Multiline : RegexOptions.None), TimeSpan.FromSeconds(2));

    private static Dictionary<string, string> localization_snapshot(Dictionary<string, string> source) =>
        source == null ? null : new Dictionary<string, string>(source, StringComparer.Ordinal);

    private static string count_status(int results, int entries, int failed)
    {
        string text = $"{results} result{(results == 1 ? "" : "s")} found in {entries} code entr{(entries == 1 ? "y" : "ies")}.";
        return failed == 0 ? text : text + $" {failed} code entr{(failed == 1 ? "y" : "ies")} with an error.";
    }

    private void finish_search(LoaderDialog loader, Window host, IEnumerable<Window> enabled_windows,
        bool focus_results, bool reset_rename = false)
    {
        bool restore_focus = loader?.IsActive == true || host.IsActive;
        try
        {
            foreach (Window window in enabled_windows)
                window.IsEnabled = true;
        }
        finally
        {
            loader?.close_safe();
            busy = isSearchInProgress = false;
            ModeSelector.IsEnabled = SearchButton.IsEnabled = true;
            if (reset_rename)
                RenameFunctions.IsChecked = false;
            update_mode();
        }

        if (!restore_focus || disposed)
            return;
        FrameworkElement target = focus_results && ResultsListView.IsVisible ? ResultsListView :
            SearchTextBox.IsVisible ? SearchTextBox : this;
        Window target_window = Window.GetWindow(target) ?? host;
        if (target_window.IsVisible && target_window.IsEnabled && target_window.WindowState != WindowState.Minimized)
        {
            target_window.Activate();
            if (target_window.IsActive)
                target.Focus();
        }
        else if (host.IsVisible && host.IsEnabled && host.WindowState != WindowState.Minimized)
            host.Activate();
    }

    private async Task search()
    {
        reset_scope();
        UndertaleData data = mainWindow.Data;
        Window host = Window.GetWindow(this) ?? mainWindow;
        if (data == null)
        {
            host.ShowError("No data.win loaded.");
            return;
        }
        if (Busy || isSearchInProgress || disposed)
            return;
        Mode selected = mode;
        bool code_search = selected == Mode.Code || selected == Mode.Replace || selected == Mode.Flag;
        if (selected == Mode.Replace && RenameFunctions.IsChecked == true)
            return;
        if (!set_scope(out var scoped_roots))
            return;
        if (code_search && (data.IsYYC() || data.Code == null))
        {
            host.ShowError("Can't search code in YYC game, there's no code to search.");
            return;
        }
        string query = SearchTextBox.Text.Replace("\r\n", "\n");
        if (string.IsNullOrEmpty(query))
            return;
        CodeOptions settings = capture_options();
        bool assembly = (selected == Mode.Code || selected == Mode.Replace) && settings.Assembly;
        if (selected == Mode.Replace && assembly)
        {
            StatusBarTextBlock.Text = "Replace All requires GML search, not disassembly.";
            return;
        }
        var lexical = selected == Mode.Replace ? local_rename : null;
        bool sprite_regex = SpriteRegexCheckBox.IsChecked == true;
        bool sprite_case = SpriteCaseCheckBox.IsChecked == true;
        Regex expression = null;
        Regex name_expression = null;
        try
        {
            if (selected == Mode.Flag)
            {
                if (!int.TryParse(query.Trim(), out int flag) || flag < 0)
                {
                    StatusBarTextBlock.Text = "Enter a non-negative global Flag ID.";
                    return;
                }
                expression = regex(NativeSearchQueries.flag_pattern(flag), false);
            }
            else if ((selected == Mode.Code || selected == Mode.Replace) && settings.Regex)
                expression = regex(query, settings.CaseSensitive, settings.Multiline);
            if ((selected == Mode.Code || selected == Mode.Replace) && scoped_roots == null && settings.FilterExpanded && settings.NameRegex && !string.IsNullOrEmpty(settings.NameFilter))
                name_expression = regex(settings.NameFilter, settings.NameCase);
        }
        catch (ArgumentException ex)
        {
            host.ShowError("Invalid Regex: " + ex.Message);
            return;
        }

        busy = isSearchInProgress = true;
        ModeSelector.IsEnabled = SearchButton.IsEnabled = ReplaceButton.IsEnabled = false;
        LoaderDialog loader = null;
        DispatcherTimer progress = null;
        Window[] enabled_windows = Array.Empty<Window>();
        using var cancellation = new CancellationTokenSource();
        bool focus_results = false;
        string failure = null;
        int processed = 0;
        try
        {
            if (await mainWindow.SaveCodeChanges() == MainWindow.SaveResult.Error ||
                !ReferenceEquals(data, mainWindow.Data) || disposed)
                return;
            if (!set_scope(out var current_scope) || (scoped_roots != null &&
                (current_scope == null || !scoped_roots.SetEquals(current_scope))))
                return;
            int revision = data_scope.Revision;
            var project = mainWindow.Project;
            var roots = code_search ? data.Code.Where(code => code != null && code.ParentEntry == null &&
                !string.IsNullOrEmpty(code.Name?.Content) && (scoped_roots == null || scoped_roots.Contains(code))).ToArray() : Array.Empty<UndertaleCode>();
            var duplicate_names = roots.GroupBy(code => code.Name.Content, StringComparer.Ordinal)
                .Where(group => group.Count() != 1).Select(group => group.Key).ToHashSet(StringComparer.Ordinal);
            var entries = (selected == Mode.Code || selected == Mode.Replace) && scoped_roots == null && settings.FilterExpanded && !string.IsNullOrEmpty(settings.NameFilter)
                ? roots.Where(code => name_expression != null ? name_expression.IsMatch(code.Name.Content) :
                    code.Name.Content.Contains(settings.NameFilter, settings.NameCase ? StringComparison.Ordinal : StringComparison.OrdinalIgnoreCase)).ToArray()
                : roots;
            if (code_search && entries.Length == 0)
            {
                host.ShowMessage("There are no code entries that match the name filter.");
                return;
            }
            Mewsrc.SourceIndex source_index = null;
            Dictionary<string, string> gettext = null;
            Dictionary<string, string> gettext_json = null;
            if (code_search && !assembly && project == null && !data.IsYYC() && data.Strings != null)
            {
                try
                {
                    source_index = new Mewsrc.SourceIndex(data);
                    gettext = localization_snapshot(UndertaleCodeEditor.gettext);
                    gettext_json = localization_snapshot(UndertaleCodeEditor.gettextJSON);
                }
                catch (Exception ex)
                {
                    System.Diagnostics.Debug.WriteLine(ex);
                }
            }
            enabled_windows = new[] { mainWindow, host }.Distinct().Where(window => window.IsEnabled).ToArray();
            loader = new LoaderDialog("Searching...", null) { Owner = host, PreventClose = true, Focusable = true };
            loader.PreviewKeyDown += (_, e) =>
            {
                if (e.Key == Key.Escape)
                {
                    e.Handled = true;
                    cancellation.Cancel();
                }
            };
            loader.Show();
            foreach (Window window in enabled_windows)
                window.IsEnabled = false;
            if (loader.IsActive)
                loader.Focus();
            if (code_search)
            {
                loader.Maximum = entries.Length;
                loader.SavedStatusText = "Code entries";
                loader.ReportProgress(0);
                progress = new DispatcherTimer(DispatcherPriority.Background, Dispatcher) { Interval = TimeSpan.FromMilliseconds(100) };
                progress.Tick += (_, _) => loader.ReportProgress(Volatile.Read(ref processed));
                progress.Start();
            }
            List<Result> results;
            string status;
            if (code_search)
            {
                var result_sets = new List<Result>[entries.Length];
                int failed = 0;
                var context = assembly ? null : new GlobalDecompileContext(data);
                string win_path = mainWindow.FilePath;
                var pizza = selected == Mode.Code && !assembly && !settings.ExcludeComments
                    ? await Task.Run(() => localization_files.get(data, win_path)) : null;
                try
                {
                    await Task.Run(() => Parallel.For(0, entries.Length,
                        new ParallelOptions { CancellationToken = cancellation.Token }, index =>
                        {
                            var code = entries[index];
                            try
                            {
                                string name = code.Name.Content;
                                if (duplicate_names.Contains(name))
                                    throw new InvalidOperationException("Ambiguous code name.");
                                string source;
                                bool verified = false;
                                if (assembly)
                                    source = code.Disassemble(data.Variables, data.CodeLocals?.For(code), data.CodeLocals is null);
                                else if (project == null || !project.TryGetCodeSource(code, out source))
                                {
                                    source = new Underanalyzer.Decompiler.DecompileContext(context, code, data.ToolInfo.DecompilerSettings).DecompileToString();
                                    if (source == null || source.StartsWith("/*\nDECOMPILER FAILED", StringComparison.Ordinal) ||
                                        source.StartsWith("/*\r\nDECOMPILER FAILED", StringComparison.Ordinal))
                                        throw new InvalidOperationException("Could not decompile " + name);
                                    try
                                    {
                                        if (source_index?.has_record(name) == true)
                                        {
                                            var resolved = Mewsrc.ResolveDecompiled(name, source, source_index);
                                            if (resolved.Provenance != "underanalyzer-decompiled")
                                            {
                                                source = resolved.Source;
                                                verified = true;
                                            }
                                        }
                                    }
                                    catch (Exception ex)
                                    {
                                        System.Diagnostics.Debug.WriteLine(ex);
                                    }
                                }
                                if (!assembly && lexical == null &&
                                    ((!verified && project == null && (gettext != null || gettext_json != null)) || pizza?.Values != null))
                                {
                                    try
                                    {
                                        source = new loc_comments().Render(source, (family, key) =>
                                        {
                                            if (family == "lang_get_value")
                                                return pizza?.lookup(key);
                                            if (verified || project != null)
                                                return null;
                                            var dictionary = family == "scr_gettext" ? gettext : family == "scr_84_get_lang_string" ? gettext_json : null;
                                            return dictionary == null ? null : dictionary.TryGetValue(key, out string value) ? value : "<localization fetch error>";
                                        }, pizza?.Aliases);
                                    }
                                    catch (Exception ex)
                                    {
                                        System.Diagnostics.Debug.WriteLine(ex);
                                    }
                                }
                                if (lexical != null && !string.Equals(source, lexical.Source, StringComparison.Ordinal))
                                    throw new InvalidOperationException("Code changed during Search & Replace.");
                                var hits = NativeSearchMatches.find(source, query, expression, settings.CaseSensitive,
                                    selected == Mode.Code && !assembly && settings.ExcludeComments,
                                    selected == Mode.Code && !assembly && settings.ExcludeStrings,
                                    include_offset: lexical == null ? null : offset => lexical.Offsets.Contains(offset));
                                if (hits.Count > 0)
                                    result_sets[index] = hits.Select(hit => new Result(name, hit.LineNumber, hit.LineText, code, assembly)).ToList();
                            }
                            catch (Exception ex)
                            {
                                System.Diagnostics.Debug.WriteLine(ex);
                                Interlocked.Increment(ref failed);
                            }
                            finally
                            {
                                Interlocked.Increment(ref processed);
                            }
                        }));
                }
                catch (OperationCanceledException) when (cancellation.IsCancellationRequested)
                {
                }
                results = result_sets.Where(set => set != null).SelectMany(set => set).ToList();
                status = count_status(results.Count, result_sets.Count(set => set != null), failed);
            }
            else
            {
                var found = await Task.Run(() => selected == Mode.Rooms ? NativeSearchQueries.find_rooms(data, query, cancellation.Token) :
                    NativeSearchQueries.find_sprites(data, query, sprite_regex, sprite_case, cancellation.Token));
                results = found.Select(hit => new Result(hit.Resource, 0, hit.Match, hit.Target, Location: hit.Location)).ToList();
                status = results.Count == 1 ? "1 result." : $"{results.Count} results.";
            }
            if (!disposed && selected == mode && ReferenceEquals(data, mainWindow.Data) && data_scope.is_current(data, revision))
            {
                set_results(new ObservableCollection<Result>(results));
                StatusBarTextBlock.Text = cancellation.IsCancellationRequested
                    ? $"Search canceled. {results.Count} result{(results.Count == 1 ? "" : "s")} found."
                    : status;
                focus_results = true;
            }
        }
        catch (Exception ex)
        {
            failure = "Search failed: " + ex.Message;
        }
        finally
        {
            progress?.Stop();
            finish_search(loader, host, enabled_windows, focus_results);
        }
        if (failure != null)
            host.ShowError(failure);
    }

    private async Task open_results(bool in_new_tab = false, Result? specific = null)
    {
        if (disposed || Busy || isSearchInProgress || reset_scope())
            return;
        var selected = specific.HasValue ? new[] { specific.Value } : ResultsListView.SelectedItems.Cast<Result>().ToArray();
        var data = mainWindow.Data;
        if (data == null || selected.Length == 0)
            return;
        int revision = data_scope.Revision;
        Mode selected_mode = mode;
        bool current() => !disposed && mode == selected_mode && ReferenceEquals(data, mainWindow.Data) &&
            data_scope.is_current(data, revision) && !isSearchInProgress;
        navigating = true;
        try
        {
            foreach (var result in selected)
            {
                if (!current() || !Results.Contains(result))
                    break;
                if (result.Target is UndertaleCode code && data.Code?.Contains(code) == true &&
                    string.Equals(code.Name?.Content, result.Code, StringComparison.Ordinal))
                {
                    if (!await mainWindow.open_search_code(data, code, result.LineNumber, result.Assembly
                        ? UndertaleCodeEditor.CodeEditorTab.Disassembly : UndertaleCodeEditor.CodeEditorTab.Decompiled, in_new_tab,
                        () => current() && Results.Contains(result) && data.Code?.Contains(code) == true &&
                            string.Equals(code.Name?.Content, result.Code, StringComparison.Ordinal)))
                    {
                        if (current() && mainWindow.has_uncompiled_code)
                            StatusBarTextBlock.Text = "Fix the current code's compiler error before navigating away.";
                        break;
                    }
                }
                else if (result.Target is UndertaleRoom room && data.Rooms.Contains(room) ||
                    result.Target is UndertaleGameObject obj && data.GameObjects.Contains(obj))
                {
                    var tab = mainWindow.CurrentTab;
                    var previous = mainWindow.Selected;
                    if (await mainWindow.SaveCodeChanges() == MainWindow.SaveResult.Error || !current() ||
                        !ReferenceEquals(tab, mainWindow.CurrentTab) || !ReferenceEquals(previous, mainWindow.Selected) ||
                        !Results.Contains(result))
                        break;
                    mainWindow.ChangeSelection(result.Target, in_new_tab);
                    await Dispatcher.InvokeAsync(() => { }, DispatcherPriority.ContextIdle);
                    if (!current() || !ReferenceEquals(mainWindow.Selected, result.Target))
                        break;
                }
                else
                    continue;
                in_new_tab = true;
            }
            if (current())
                mainWindow.Activate();
        }
        catch (Exception error)
        {
            System.Diagnostics.Debug.WriteLine(error);
        }
        finally { navigating = false; }
    }

    private void copy_items(IEnumerable items)
    {
        try
        {
            Clipboard.SetText(string.Join('\n', items.Cast<Result>().Select(result => result.Location == null
                ? $"{result.Code}\t{result.LineNumber}\t{result.LineText}"
                : $"{result.Code}\t{result.Location}\t{result.LineText}")));
        }
        catch (Exception ex)
        {
            (Window.GetWindow(this) ?? mainWindow).ShowError("Can't copy the item name to clipboard due to this error:\n" +
                ex.Message + ".\nYou probably should try again.");
        }
    }

    private async void SearchButton_Click(object sender, RoutedEventArgs e) => await search();
    private async void SearchTextBox_PreviewKeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key == Key.Enter && !Keyboard.Modifiers.HasFlag(ModifierKeys.Shift))
        {
            e.Handled = true;
            await search();
        }
    }
    private async void ListViewItem_PreviewMouseDown(object sender, MouseButtonEventArgs e)
    {
        if (e.ChangedButton == MouseButton.Middle && e.ButtonState == MouseButtonState.Pressed &&
            sender is ListViewItem row && row.DataContext is Result result)
        {
            e.Handled = true;
            await open_results(true, result);
        }
    }
    private async void ListViewItem_MouseDoubleClick(object sender, MouseButtonEventArgs e)
    {
        if (e.ChangedButton == MouseButton.Left)
            await open_results();
    }
    private async void ListViewItem_KeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key == Key.Return)
        {
            e.Handled = true;
            await open_results();
        }
    }
    private async void MenuItemOpen_Click(object sender, RoutedEventArgs e) => await open_results();
    private async void MenuItemOpenInNewTab_Click(object sender, RoutedEventArgs e) => await open_results(true);
    private void MenuItemCopyAll_Click(object sender, RoutedEventArgs e) => copy_items(ResultsListView.Items);
    private void CopyCommand_Executed(object sender, ExecutedRoutedEventArgs e) =>
        copy_items(ResultsListView.SelectedItems.Cast<Result>().OrderBy(item => ResultsListView.Items.IndexOf(item)));
}

public sealed class SearchInCodeWindow : MewWindow
{
    private readonly SearchInCodeView view;
    internal SearchInCodeView View => view;
    internal bool find_scoped_replacements(UndertaleData data, UndertaleGameObject owner, UndertaleCode root, string identifier, UndertaleCode local_root = null, GmlSourceSymbols.LocalRename local = null) =>
        view.find_scoped_replacements(data, owner, root, identifier, local_root, local);

    internal Task find_usages(UndertaleData data, string pattern, string namePattern) => view.find_usages(data, pattern, namePattern);

    internal static SearchInCodeWindow reuse_the_one_thats_already_there_because_dess_wanted_it_lmao(bool require_idle = false)
    {
        if (!Settings.Instance.ReuseSearchInCodeWindow)
            return null;
        var windows = Application.Current.Windows.OfType<SearchInCodeWindow>()
            .Where(window => window.IsVisible && ReferenceEquals(window.Content, window.view) &&
                (!require_idle || (!window.View.Busy && window.IsEnabled))).ToArray();
        var existing = windows.FirstOrDefault(window => window.IsActive) ??
            windows.LastOrDefault(window => !window.View.Busy && window.IsEnabled) ?? windows.LastOrDefault();
        if (existing == null)
            return null;
        if (existing.WindowState == WindowState.Minimized)
            existing.WindowState = WindowState.Normal;
        existing.Activate();
        return existing;
    }

    internal static void OpenFindReferencesSearch(MainWindow main, UndertaleData data, string target, Window owner,
        bool findObjectsInRooms = false)
    {
        if (string.IsNullOrWhiteSpace(target) || data == null || !ReferenceEquals(main.Data, data))
            return;
        if (SearchInCodeView.has_pending_changes)
            return;
        var existing = reuse_the_one_thats_already_there_because_dess_wanted_it_lmao(require_idle: true);
        if (existing != null)
        {
            existing.Title = findObjectsInRooms ? "Search in Code" : "Search usages - " + target;
            _ = existing.view.find_reference_target(data, target, findObjectsInRooms, reset_code_options: true);
            return;
        }
        var window = new SearchInCodeWindow(target, false);
        owner ??= main;
        window.Owner = owner;
        window.ShowInTaskbar = false;
        if (!findObjectsInRooms)
            window.Title = "Search usages - " + target;
        window.Closing += (_, e) =>
        {
            if (!e.Cancel && window.IsActive && owner.IsVisible && owner.IsEnabled &&
                owner.WindowState != WindowState.Minimized && !owner.Dispatcher.HasShutdownStarted)
                owner.Activate();
        };
        window.Show();
        window.Dispatcher.BeginInvoke(new Action(async () =>
        {
            if (window.IsLoaded && ReferenceEquals(main.Data, data))
                await window.view.find_reference_target(data, target, findObjectsInRooms);
        }), DispatcherPriority.Background);
    }

    public SearchInCodeWindow(string query = null, bool inAssembly = false)
    {
        Title = "Search in Code";
        Height = 500;
        Width = 800;
        WindowStartupLocation = WindowStartupLocation.CenterScreen;
        view = new SearchInCodeView((MainWindow)Application.Current.MainWindow, query, inAssembly);
        Content = view;
        Closing += (_, e) => e.Cancel = view.Busy;
        Closed += (_, _) => view.dispose();
        RoutedEventHandler initial_focus = null;
        initial_focus = (_, _) =>
        {
            Loaded -= initial_focus;
            view.focus_query(query, inAssembly);
        };
        Loaded += initial_focus;
        SourceInitialized += (_, _) => ((MainWindow)Application.Current.MainWindow).observe_search_window(this);
    }
}
