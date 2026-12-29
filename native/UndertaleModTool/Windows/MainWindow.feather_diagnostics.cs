using System;
using System.Collections.Generic;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Data;
using System.Windows.Media;
using System.Windows.Threading;
using UndertaleModLib;
using UndertaleModLib.Models;

namespace UndertaleModTool;

public partial class MainWindow
{
    internal static GridViewColumn severity_column()
    {
        var severityPanel = new FrameworkElementFactory(typeof(StackPanel));
        severityPanel.SetValue(StackPanel.OrientationProperty, Orientation.Horizontal);
        severityPanel.SetValue(FrameworkElement.VerticalAlignmentProperty, VerticalAlignment.Center);
        var severityIcon = new FrameworkElementFactory(typeof(Image));
        severityIcon.SetBinding(Image.SourceProperty, new Binding(nameof(FeatherDiagnostic.SeverityIcon)));
        severityIcon.SetValue(FrameworkElement.WidthProperty, 16.0);
        severityIcon.SetValue(FrameworkElement.HeightProperty, 16.0);
        severityIcon.SetValue(FrameworkElement.MarginProperty, new Thickness(0, 0, 5, 0));
        severityIcon.SetValue(FrameworkElement.VerticalAlignmentProperty, VerticalAlignment.Center);
        severityIcon.SetValue(Image.StretchProperty, Stretch.Uniform);
        severityPanel.AppendChild(severityIcon);
        var severityLabel = new FrameworkElementFactory(typeof(TextBlock));
        severityLabel.SetBinding(TextBlock.TextProperty, new Binding(nameof(FeatherDiagnostic.Severity)));
        severityLabel.SetValue(FrameworkElement.VerticalAlignmentProperty, VerticalAlignment.Center);
        severityPanel.AppendChild(severityLabel);
        severityLabel.SetBinding(TextBlock.ForegroundProperty, new Binding("Foreground")
        {
            RelativeSource = new RelativeSource(RelativeSourceMode.FindAncestor, typeof(ListViewItem), 1)
        });
        return new GridViewColumn { Header = "Severity", Width = 105, CellTemplate = new DataTemplate { VisualTree = severityPanel } };
    }

    internal static CheckBox visibility_option(string label, bool visible) => new()
    {
        Content = label,
        IsChecked = visible,
        Margin = new Thickness(6, 5, 6, 5),
        VerticalAlignment = VerticalAlignment.Center
    };
    internal static void configure_visibility_popup(Button button, Popup popup, StackPanel options)
    {
        var surface = new Border
        {
            Padding = new Thickness(8, 5, 8, 5),
            BorderThickness = new Thickness(1),
            CornerRadius = new CornerRadius(5),
            Child = options
        };
        surface.SetResourceReference(Border.BackgroundProperty, SystemColors.ControlBrushKey);
        surface.SetResourceReference(Border.BorderBrushProperty, SystemColors.ActiveBorderBrushKey);
        popup.StaysOpen = false;
        popup.AllowsTransparency = true;
        popup.Placement = PlacementMode.Bottom;
        popup.VerticalOffset = 3;
        popup.PlacementTarget = button;
        popup.Child = surface;
        button.Click += (_, _) => popup.IsOpen = !popup.IsOpen;
    }
    private void show_feather_diagnostics(object sender, RoutedEventArgs args) => show_feather_diagnostics(sender, args, null);

    internal void show_feather_diagnostics(object sender, RoutedEventArgs args, UndertaleCodeEditor requested)
    {
        var owner = this;

        var window = new MewWindow
        {
            Title = "Mew Mew - Feather Diagnostics",
            Width = 1120,
            Height = 600,
            MinWidth = 800,
            MinHeight = 380,
            Owner = owner,
            WindowStartupLocation = WindowStartupLocation.CenterOwner,
            ResizeMode = ResizeMode.CanResizeWithGrip
        };

        var root = new Grid { Margin = new Thickness(10) };
        root.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        root.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });
        root.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });

        var toolbar = new DockPanel { LastChildFill = false, Margin = new Thickness(0, 0, 0, 8) };

        var refresh = new ButtonDark { Content = "Refresh" };
        refresh.Width = 84;
        refresh.Margin = new Thickness(8, 0, 0, 0);
        DockPanel.SetDock(refresh, Dock.Right);
        toolbar.Children.Add(refresh);

        var severity = new ButtonDark { Content = "Visibility ▾" };
        severity.Width = 130;
        severity.Margin = new Thickness(8, 0, 0, 0);
        var severityPopup = new Popup();
        var severityOptions = new StackPanel();
        var showErrors = visibility_option("Errors", true);
        var showWarnings = visibility_option("Warnings", true);
        var showSuggestions = visibility_option("Suggestions", true);
        foreach (var option in new[] { showErrors, showWarnings, showSuggestions })
        {
            severityOptions.Children.Add(option);
        }
        configure_visibility_popup(severity, severityPopup, severityOptions);
        DockPanel.SetDock(severity, Dock.Right);
        toolbar.Children.Add(severity);
        toolbar.Children.Add(severityPopup);
        window.Closed += (_, _) => severityPopup.IsOpen = false;

        var scope = new ComboBoxDark { Width = 150 };
        scope.Items.Add("Current GML");
        scope.Items.Add("Current Object");
        scope.Items.Add("Entire Project");
        scope.SelectedIndex = 0;
        scope.Margin = new Thickness(8, 0, 0, 0);
        DockPanel.SetDock(scope, Dock.Right);
        toolbar.Children.Add(scope);

        var search = new TextBoxDark { Width = 280 };
        search.ToolTip = "Search by rule code, message text, or resource.";
        DockPanel.SetDock(search, Dock.Left);
        toolbar.Children.Add(search);

        Grid.SetRow(toolbar, 0);
        root.Children.Add(toolbar);

        var list = new ListView
        {
            HorizontalContentAlignment = HorizontalAlignment.Stretch
        };
        var grid = new GridView();
        grid.Columns.Add(severity_column());
        grid.Columns.Add(NativeTheme.CreateMewMewThemedGridTextColumn("Code", nameof(FeatherDiagnostic.Code), 82));
        grid.Columns.Add(NativeTheme.CreateMewMewThemedGridTextColumn("Message", nameof(FeatherDiagnostic.Message), 510));
        grid.Columns.Add(NativeTheme.CreateMewMewThemedGridTextColumn("Resource", nameof(FeatherDiagnostic.ResourceDisplay), 270));
        grid.Columns.Add(NativeTheme.CreateMewMewThemedGridTextColumn("Line", nameof(FeatherDiagnostic.Location), 62));
        list.View = grid;
        NativeTheme.theme_diagnostic_list(list, grid);
        Grid.SetRow(list, 1);
        root.Children.Add(list);

        var footer = new DockPanel { Margin = new Thickness(0, 8, 0, 0) };
        var status = new TextBlock { VerticalAlignment = VerticalAlignment.Center };
        DockPanel.SetDock(status, Dock.Left);
        footer.Children.Add(status);

        Grid.SetRow(footer, 2);
        root.Children.Add(footer);

        List<FeatherDiagnostic> diagnostics = new();
        UndertaleCodeEditor activeEditor = null;
        UndertaleData scannedData = null;
        long scannedRevision = -1;
        Func<bool> resultCurrent = null;
        Action<UndertaleData> resultInvalidation = null;
        Dictionary<string, (UndertaleCode Code, long Revision)> scannedEntries = null;
        System.Threading.CancellationTokenSource scanCancellation = null;
        int scanGeneration = 0;

        Action applyFilter = () =>
        {
            string query = search.Text?.Trim() ?? "";
            IEnumerable<FeatherDiagnostic> filtered = diagnostics.Where(x => x.Severity switch
            {
                "Error" => showErrors.IsChecked == true,
                "Warning" => showWarnings.IsChecked == true,
                "Suggestion" => showSuggestions.IsChecked == true,
                _ => false
            });
            if (query.Length > 0)
            {
                filtered = filtered.Where(x =>
                    (x.Code?.Contains(query, StringComparison.OrdinalIgnoreCase) ?? false) ||
                    (x.Message?.Contains(query, StringComparison.OrdinalIgnoreCase) ?? false) ||
                    (x.Resource?.Contains(query, StringComparison.OrdinalIgnoreCase) ?? false));
            }
            var shown = filtered
                .OrderBy(x => x.Resource, StringComparer.OrdinalIgnoreCase)
                .ThenBy(x => x.Line)
                .ThenBy(x => x.Column)
                .ThenBy(x => x.Code, StringComparer.Ordinal)
                .ToList();
            list.ItemsSource = shown;
            int errors = diagnostics.Count(x => x.Severity == "Error");
            int warnings = diagnostics.Count(x => x.Severity == "Warning");
            int suggestions = diagnostics.Count(x => x.Severity == "Suggestion");
            status.Text = diagnostics.Count == 0
                ? "No messages."
                : $"{diagnostics.Count} message{(diagnostics.Count == 1 ? "" : "s")} - {errors} error{(errors == 1 ? "" : "s")}, {warnings} warning{(warnings == 1 ? "" : "s")}, {suggestions} suggestion{(suggestions == 1 ? "" : "s")}";
        };

        Func<System.Threading.Tasks.Task> analyze = async () =>
        {
            scanCancellation?.Cancel();
            scanCancellation?.Dispose();
            scanCancellation = new System.Threading.CancellationTokenSource();
            var token = scanCancellation.Token;
            int generation = ++scanGeneration;

            activeEditor = requested != null && requested.IsLoaded && requested.IsVisible ? requested : code_editors.FirstOrDefault(editor => editor.DecompiledEditor.IsKeyboardFocusWithin) ??
                code_editors.FirstOrDefault(editor => editor.IsLoaded && editor.IsVisible && ReferenceEquals(editor.DataContext, ActiveEditorResource));
            var invoking = activeEditor;
            var data = Data;
            var code = invoking?.CurrentDecompiled;
            var editor = invoking?.DecompiledEditor;
            resultCurrent = null;
            scannedEntries = null;
            if (resultInvalidation != null)
                feather_resources.Invalidated -= resultInvalidation;
            resultInvalidation = null;
            if (editor?.Document == null || code == null)
            {
                diagnostics = new List<FeatherDiagnostic>();
                list.ItemsSource = diagnostics;
                status.Text = "Open a GML Code entry to analyze.";
                return;
            }
            if (data == null)
            {
                diagnostics = new List<FeatherDiagnostic>();
                list.ItemsSource = diagnostics;
                status.Text = "No project data is loaded.";
                return;
            }
            if (!can_read_editor_metadata || !invoking.get_live_feather_src(data, code, out string currentSource))
            {
                status.Text = "Analysis cancelled.";
                return;
            }

            string selectedScope = scope.SelectedItem?.ToString() ?? "Current GML";
            var document = editor.Document;
            var version = document.Version;
            string currentName = code.Name?.Content;
            string previousSource = invoking.parameter_diagnostic_baseline;
            int analysisSettings = FeatherDiagnostics.settings_mask();
            long revision = data.compilation_revision;
            bool invalidated = false;
            void invalidate(UndertaleData changed)
            {
                if (ReferenceEquals(changed, data))
                    invalidated = true;
            }
            bool is_current() => !token.IsCancellationRequested && generation == scanGeneration && window.IsLoaded &&
                !invalidated && can_read_editor_metadata && ReferenceEquals(Data, data) &&
                data.compilation_revision == revision && analysisSettings == FeatherDiagnostics.settings_mask() &&
                ReferenceEquals(editor.Document, document) && ReferenceEquals(document.Version, version) &&
                ReferenceEquals(invoking.CurrentDecompiled, code) && ReferenceEquals(invoking.DataContext, code) &&
                currentName == code.Name?.Content && previousSource == invoking.parameter_diagnostic_baseline;

            refresh.IsEnabled = false;
            scope.IsEnabled = false;
            bool published = false;
            feather_resources.Invalidated += invalidate;
            try
            {
                var codes = FeatherDiagnosticScope.codes(data, feather_resources, code, scope.SelectedIndex);
                if (selectedScope == "Current GML")
                    status.Text = "Checking code…";
                else
                    status.Text = $"Analyzing {selectedScope.ToLowerInvariant()}… 0/{codes.Count}";
                var all = new List<FeatherDiagnostic>();
                var entries = new Dictionary<string, (UndertaleCode Code, long Revision)>(StringComparer.Ordinal);
                int done = 0;
                foreach (var entry in codes)
                {
                    await Dispatcher.Yield(DispatcherPriority.Background);
                    if (!is_current())
                        throw new OperationCanceledException();
                    string name = entry.Name?.Content ?? "(code)";
                    string text = ReferenceEquals(entry, code) ? currentSource : UndertaleCodeEditor.decompile_code(data, entry, false);
                    if (!string.IsNullOrEmpty(text))
                    {
                        if (!entries.TryAdd(name, (entry, entry.content_revision)))
                            entries[name] = (null, 0);
                        all.AddRange(await FeatherDiagnostics.analyze_async(text, data, name, token, is_current, ReferenceEquals(entry, code) ? previousSource : null));
                    }
                    done++;
                    if (selectedScope != "Current GML" && (done == codes.Count || done % 20 == 0))
                        status.Text = $"Analyzing {selectedScope.ToLowerInvariant()}… {done}/{codes.Count}";
                }
                if (!is_current())
                    throw new OperationCanceledException();
                diagnostics = all;
                scannedData = data;
                scannedRevision = revision;
                scannedEntries = entries;
                resultCurrent = () => window.IsLoaded && !invalidated && ReferenceEquals(Data, data) &&
                    data.compilation_revision == revision && FeatherDiagnostics.settings_mask() == analysisSettings &&
                    currentName == code.Name?.Content && (!ReferenceEquals(invoking.CurrentDecompiled, code) ||
                        (invoking.get_live_feather_src(data, code, out string live) && live == currentSource &&
                            previousSource == invoking.parameter_diagnostic_baseline));
                resultInvalidation = invalidate;
                published = true;
                applyFilter();
            }
            catch (OperationCanceledException)
            {
                if (generation == scanGeneration && window.IsLoaded)
                    status.Text = "Analysis cancelled.";
            }
            catch (Exception error)
            {
                error_log.Report(nameof(show_feather_diagnostics) + ": ", error);
                if (generation == scanGeneration && window.IsLoaded)
                    status.Text = "Analysis cancelled.";
            }
            finally
            {
                if (!published)
                    feather_resources.Invalidated -= invalidate;
                if (generation == scanGeneration && window.IsLoaded)
                {
                    refresh.IsEnabled = true;
                    scope.IsEnabled = true;
                }
            }
        };

        refresh.Click += async (_, _) => await analyze();
        scope.SelectionChanged += async (_, _) =>
        {
            if (window.IsLoaded)
                await analyze();
        };
        search.TextChanged += (_, _) => applyFilter();
        foreach (var option in new[] { showErrors, showWarnings, showSuggestions })
        {
            option.Checked += (_, _) => applyFilter();
            option.Unchecked += (_, _) => applyFilter();
        }
        list.MouseDoubleClick += async (_, _) =>
        {
            if (list.SelectedItem is not FeatherDiagnostic diagnostic || activeEditor == null || resultCurrent?.Invoke() != true ||
                !can_read_editor_metadata || !ReferenceEquals(Data, scannedData) || scannedData.compilation_revision != scannedRevision)
                return;
            if (scannedEntries == null || !scannedEntries.TryGetValue(diagnostic.Resource, out var target) ||
                target.Code == null || target.Code.content_revision != target.Revision || target.Code.Name?.Content != diagnostic.Resource ||
                scannedData.Code?.Contains(target.Code) != true)
                return;
            var code = target.Code;
            var editor = activeEditor.DecompiledEditor;
            if (ReferenceEquals(activeEditor.CurrentDecompiled, code) && ReferenceEquals(activeEditor.DataContext, code) &&
                activeEditor.IsLoaded && !editor.IsReadOnly && editor.Document != null)
            {
                int offset = Math.Clamp(diagnostic.Offset, 0, editor.Document.TextLength);
                editor.CaretOffset = offset;
                editor.ScrollToLine(Math.Max(1, diagnostic.Line));
                editor.Focus();
                return;
            }
            var original = scannedData;
            var revision = scannedRevision;
            var entries = scannedEntries;
            await open_search_code(original, code, diagnostic.Line, UndertaleCodeEditor.CodeEditorTab.Decompiled, false,
                () => window.IsLoaded && ReferenceEquals(Data, original) && original.compilation_revision == revision &&
                    ReferenceEquals(scannedEntries, entries) && code.Name?.Content == diagnostic.Resource && code.content_revision == target.Revision);
        };

        window.Closed += (_, _) =>
        {
            scanCancellation?.Cancel();
            scanCancellation?.Dispose();
            if (resultInvalidation != null)
                feather_resources.Invalidated -= resultInvalidation;
            resultInvalidation = null;
        };
        window.Content = root;
        window.Show();
        _ = analyze();
    }

}
