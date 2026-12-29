using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Documents;
using System.Windows.Media;
using UndertaleModLib;
using UndertaleModLib.Compiler;
using UndertaleModLib.Models;

namespace UndertaleModTool;

internal static class LocalCodeHistoryWindow
{
    private sealed class HistoryRow
    {
        internal LocalCodeHistory.Entry Entry { get; init; }
        internal string SearchKey { get; init; }
    }

    internal static void show(MainWindow main, UndertaleCode code, Func<string> current_source, Action<string> restore_source)
    {
        if (!Settings.Instance.LocalCodeHistory)
        {
            MessageBoxExtensions.ShowMewMewDialog(main, "Local GML edit history is disabled in Code Editor Settings.", "GML History",
                MessageBoxButton.OK, MessageBoxImage.Information);
            return;
        }

        UndertaleData data = main.Data;
        string path = main.FilePath;
        if (data == null || string.IsNullOrWhiteSpace(path))
        {
            MessageBoxExtensions.ShowMewMewDialog(main, "Open a saved data.win to view its GML history.", "GML History",
                MessageBoxButton.OK, MessageBoxImage.Information);
            return;
        }

        bool single = code != null;
        bool hide_prefixes = Settings.Instance.HideGmlPrefixes;
        string current_snapshot = single && current_source != null ? current_source() : null;
        string display_single_name = single ? GmlResourceNames.Display(code.Name.Content, hide_prefixes) : "";

        bool matches() => ReferenceEquals(main.Data, data) && string.Equals(main.FilePath, path, StringComparison.OrdinalIgnoreCase) &&
            (!single || data.Code.Contains(code));

        var window = new MewWindow
        {
            Title = "Mew Mew - GML History" + (single ? " : " + display_single_name : ""),
            Owner = main,
            Width = 1120,
            Height = 680,
            MinWidth = 760,
            MinHeight = 440,
            WindowStartupLocation = WindowStartupLocation.CenterOwner,
            ShowInTaskbar = false,
            ResizeMode = ResizeMode.CanResizeWithGrip
        };

        var palette = NativeTheme.current(Settings.Instance);
        var root = new Grid { Margin = new Thickness(10) };
        root.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });
        root.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        root.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(single ? 260 : 340), MinWidth = 200 });
        root.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(6) });
        root.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star), MinWidth = 260 });

        var left_panel = new DockPanel();
        var search = new TextBoxDark
        {
            Margin = new Thickness(0, 0, 0, 6),
            Padding = new Thickness(6, 4, 6, 4),
            ToolTip = "Filter snapshots by resource name or date."
        };
        var search_hint = new TextBlock
        {
            Text = "Search resources…",
            IsHitTestVisible = false,
            Foreground = NativeTheme.brush(palette.GrayText),
            Margin = new Thickness(8, 5, 0, 0),
            VerticalAlignment = VerticalAlignment.Top
        };
        var search_host = new Grid();
        search_host.Children.Add(search);
        search_host.Children.Add(search_hint);
        if (!single)
        {
            DockPanel.SetDock(search_host, Dock.Top);
            left_panel.Children.Add(search_host);
        }

        var list = new ListBox();
        GitCollaborationWindow.ThemeListBox(list);
        list.HorizontalContentAlignment = HorizontalAlignment.Stretch;
        left_panel.Children.Add(list);
        root.Children.Add(left_panel);

        var splitter = new GridSplitter
        {
            Width = 6,
            HorizontalAlignment = HorizontalAlignment.Stretch,
            VerticalAlignment = VerticalAlignment.Stretch,
            Background = Brushes.Transparent,
            ResizeBehavior = GridResizeBehavior.PreviousAndNext
        };
        Grid.SetColumn(splitter, 1);
        root.Children.Add(splitter);

        var right_panel = new DockPanel();
        var preview_header = new TextBlock
        {
            Text = "Comparison",
            FontWeight = FontWeights.SemiBold,
            Margin = new Thickness(2, 0, 0, 6)
        };
        DockPanel.SetDock(preview_header, Dock.Top);
        right_panel.Children.Add(preview_header);

        var preview = new RichTextBox
        {
            IsReadOnly = true,
            FontFamily = new FontFamily("Consolas"),
            FontSize = 12,
            IsDocumentEnabled = false,
            HorizontalScrollBarVisibility = ScrollBarVisibility.Auto,
            VerticalScrollBarVisibility = ScrollBarVisibility.Auto
        };
        GitCollaborationWindow.ThemeRichTextBox(preview);
        right_panel.Children.Add(preview);
        Grid.SetColumn(right_panel, 2);
        root.Children.Add(right_panel);

        void set_preview(string text)
        {
            preview.Document.Blocks.Clear();
            preview.Document.Blocks.Add(new Paragraph(new Run(text)) { Margin = new Thickness(0) });
        }
        set_preview("");

        var all_rows = new List<HistoryRow>();
        var selected_fg = NativeTheme.brush(palette.HighlightText);
        var normal_time_fg = NativeTheme.brush(single ? palette.Text : palette.GrayText);

        UIElement build_row_element(HistoryRow row)
        {
            var stack = new StackPanel { Margin = new Thickness(4, 3, 4, 3) };
            TextBlock name_tb = null;
            if (!single)
            {
                name_tb = new TextBlock
                {
                    Text = GmlResourceNames.Display(row.Entry.CodeName, hide_prefixes),
                    FontWeight = FontWeights.SemiBold,
                    TextTrimming = TextTrimming.CharacterEllipsis
                };
                stack.Children.Add(name_tb);
            }
            var meta = new WrapPanel { Orientation = Orientation.Horizontal };
            var time_tb = new TextBlock
            {
                Text = row.Entry.DisplayTime,
                Foreground = normal_time_fg,
                FontWeight = single ? FontWeights.SemiBold : FontWeights.Normal,
                FontSize = single ? 12.5 : 11.5
            };
            meta.Children.Add(time_tb);
            if (row.Entry.Legacy)
            {
                meta.Children.Add(new Border
                {
                    Margin = new Thickness(6, 0, 0, 0),
                    Padding = new Thickness(5, 0, 5, 0),
                    CornerRadius = new CornerRadius(3),
                    Background = NativeTheme.brush(palette.ControlLight),
                    BorderBrush = NativeTheme.brush(palette.Border),
                    BorderThickness = new Thickness(1),
                    Child = new TextBlock { Text = "Legacy", FontSize = 10.5, Foreground = NativeTheme.brush(palette.Text) }
                });
            }
            stack.Children.Add(meta);
            var item = new ListBoxItem { Content = stack, Tag = row.Entry };
            item.Selected += (_, _) =>
            {
                time_tb.Foreground = selected_fg;
                if (name_tb != null)
                    name_tb.Foreground = selected_fg;
            };
            item.Unselected += (_, _) =>
            {
                time_tb.Foreground = normal_time_fg;
                if (name_tb != null)
                    name_tb.ClearValue(TextBlock.ForegroundProperty);
            };
            return item;
        }

        var footer = new DockPanel { Margin = new Thickness(0, 8, 0, 0) };
        var status = new TextBlock { VerticalAlignment = VerticalAlignment.Center };
        var buttons = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right };
        var merge_btn = new Button { Content = "Compare & Merge", MinWidth = 116, Padding = new Thickness(10, 4, 10, 4), Margin = new Thickness(0, 0, 6, 0), IsEnabled = false };
        var restore_btn = new Button { Content = single ? "Restore All" : "Open Code", MinWidth = 88, Padding = new Thickness(10, 4, 10, 4), Margin = new Thickness(0, 0, 6, 0), IsEnabled = false };
        var close_btn = new Button { Content = "Close", MinWidth = 74, Padding = new Thickness(10, 4, 10, 4) };
        GitCollaborationWindow.ThemeButton(merge_btn);
        GitCollaborationWindow.ThemeButton(restore_btn);
        GitCollaborationWindow.ThemeButton(close_btn);
        buttons.Children.Add(merge_btn);
        buttons.Children.Add(restore_btn);
        buttons.Children.Add(close_btn);
        DockPanel.SetDock(buttons, Dock.Right);
        footer.Children.Add(buttons);
        footer.Children.Add(status);
        Grid.SetRow(footer, 1);
        Grid.SetColumnSpan(footer, 3);
        root.Children.Add(footer);
        window.Content = root;

        void populate_list()
        {
            string query = (search.Text ?? "").Trim().ToUpperInvariant();
            search_hint.Visibility = string.IsNullOrEmpty(search.Text) ? Visibility.Visible : Visibility.Collapsed;
            var filtered = string.IsNullOrEmpty(query)
                ? all_rows
                : all_rows.Where(row => row.SearchKey.Contains(query, StringComparison.Ordinal)).ToList();
            list.Items.Clear();
            foreach (var row in filtered)
                list.Items.Add(build_row_element(row));
            status.Text = filtered.Count == 0
                ? "No snapshots yet."
                : filtered.Count == 1 ? "1 snapshot" : $"{filtered.Count} snapshots";
            if (list.Items.Count > 0)
                list.SelectedIndex = 0;
        }
        search.TextChanged += (_, _) => populate_list();

        LocalCodeHistory.Entry selected_entry() => (list.SelectedItem as ListBoxItem)?.Tag as LocalCodeHistory.Entry;

        int generation = 0;
        UndertaleCode open_code = null;
        UndertaleCode merge_code = null;
        string merge_snapshot = null;
        string merge_label = null;
        string restored = null;

        list.SelectionChanged += async (_, _) =>
        {
            int request = ++generation;
            merge_btn.IsEnabled = false;
            restore_btn.IsEnabled = false;
            var entry = selected_entry();
            if (entry == null || !matches())
                return;
            set_preview("Comparing snapshot…");
            try
            {
                string current;
                if (single)
                    current = current_source();
                else
                {
                    var selected = data.Code.SingleOrDefault(value => value != null && value.ParentEntry == null &&
                        string.Equals(value.Name?.Content, entry.CodeName, StringComparison.Ordinal));
                    if (selected == null)
                    {
                        set_preview("The selected resource no longer exists in the loaded data.win.");
                        return;
                    }
                    current = await Task.Run(() => Mewsrc.resolve_for_editor(data, selected, main.GetDecompiledText(selected),
                        promote_legacy: false, allow_unvalidated: true, out _).Source);
                    if (generation != request || !window.IsVisible || !matches())
                        return;
                }

                string text = await Task.Run(() => SourceRestore.history_diff(
                    CodeFormatting.NormalizeHistoryComparison(File.ReadAllText(entry.Path)),
                    CodeFormatting.NormalizeHistoryComparison(current), entry.DisplayTime));
                if (generation != request || !window.IsVisible || !matches())
                    return;
                bool no_diff = text.Contains("No differences.", StringComparison.Ordinal);
                if (no_diff)
                {
                    int removed_idx = list.SelectedIndex;
                    all_rows.RemoveAll(r => ReferenceEquals(r.Entry, entry));
                    if (list.SelectedItem is ListBoxItem sel_item)
                        list.Items.Remove(sel_item);
                    status.Text = all_rows.Count == 0
                        ? "No snapshots yet."
                        : all_rows.Count == 1 ? "1 snapshot" : $"{all_rows.Count} snapshots";
                    if (list.Items.Count > 0)
                        list.SelectedIndex = Math.Clamp(removed_idx, 0, list.Items.Count - 1);
                    else
                        set_preview("No snapshots with changes yet.");
                    return;
                }
                GitCollaborationWindow.RenderDiffPreview(preview,
                    text.Length <= 600000 ? text : text.Substring(0, 600000) + Environment.NewLine + "[Preview truncated]");
                merge_btn.IsEnabled = true;
                restore_btn.IsEnabled = true;
            }
            catch (Exception ex)
            {
                if (generation == request && window.IsVisible)
                    set_preview("Could not compare snapshot: " + ex.Message);
            }
        };

        merge_btn.Click += (_, _) =>
        {
            var entry = selected_entry();
            if (!matches() || entry == null)
                return;
            var target = single
                ? code
                : data.Code.SingleOrDefault(value => value != null && value.ParentEntry == null &&
                    string.Equals(value.Name?.Content, entry.CodeName, StringComparison.Ordinal));
            if (target == null)
                return;
            try
            {
                merge_snapshot = File.ReadAllText(entry.Path);
                merge_code = target;
                merge_label = entry.DisplayTime;
                window.Close();
            }
            catch (Exception ex)
            {
                set_preview("Could not read snapshot: " + ex.Message);
            }
        };

        restore_btn.Click += (_, _) =>
        {
            var entry = selected_entry();
            if (!matches() || entry == null)
                return;
            if (!single)
            {
                open_code = data.Code.SingleOrDefault(value => value != null && value.ParentEntry == null &&
                    string.Equals(value.Name?.Content, entry.CodeName, StringComparison.Ordinal));
                if (open_code != null)
                    window.Close();
                return;
            }

            try
            {
                string snapshot = File.ReadAllText(entry.Path);
                if (MessageBoxExtensions.ShowMewMewDialog(window, "Restore this snapshot into the current GML?\n\nCompile text to add it to the history.",
                        "Restore GML Snapshot", MessageBoxButton.YesNo, MessageBoxImage.Warning) != MessageBoxResult.Yes || !matches())
                    return;
                restored = snapshot;
                window.Close();
            }
            catch (Exception ex)
            {
                set_preview("Could not read snapshot: " + ex.Message);
            }
        };

        close_btn.Click += (_, _) => window.Close();
        window.Closed += (_, _) => generation++;
        status.Text = "Loading snapshots…";
        window.Loaded += async (_, _) =>
        {
            List<LocalCodeHistory.Entry> loaded;
            try
            {
                loaded = await Task.Run(() =>
                {
                    var items = LocalCodeHistory.read_entries(path, data, code?.Name?.Content);
                    if (single && current_snapshot != null)
                    {
                        string current_norm = CodeFormatting.NormalizeHistoryComparison(current_snapshot);
                        items = items.Where(entry =>
                        {
                            try
                            {
                                return !string.Equals(
                                    CodeFormatting.NormalizeHistoryComparison(File.ReadAllText(entry.Path)),
                                    current_norm, StringComparison.Ordinal);
                            }
                            catch
                            {
                                return false;
                            }
                        }).ToList();
                    }
                    return items;
                });
            }
            catch (Exception ex)
            {
                if (window.IsVisible)
                {
                    status.Text = "Failed to load snapshots.";
                    set_preview("Could not load snapshots: " + ex.Message);
                }
                return;
            }
            if (!window.IsVisible || !matches())
                return;
            all_rows.Clear();
            foreach (var entry in loaded)
            {
                string disp = GmlResourceNames.Display(entry.CodeName, hide_prefixes);
                all_rows.Add(new HistoryRow
                {
                    Entry = entry,
                    SearchKey = (entry.CodeName + " " + disp + " " + entry.DisplayTime).ToUpperInvariant()
                });
            }
            populate_list();
            if (all_rows.Count == 0)
                set_preview("No snapshots with changes yet.");
        };
        window.ShowDialog();
        if (!matches())
            return;
        if (merge_code != null && merge_snapshot != null)
            _ = main.open_history_compare(merge_code, merge_snapshot, merge_label, single ? restore_source : null);
        else if (restored != null)
            restore_source(restored);
        else if (open_code != null)
            main.OpenInTab(open_code, true);
    }
}
