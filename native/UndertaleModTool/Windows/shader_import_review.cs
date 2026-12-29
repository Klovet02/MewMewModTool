using System;
using System.IO;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using UndertaleModLib;

namespace UndertaleModTool;

public static class ShaderImportReview
{
    private sealed class Entry
    {
        internal string Folder;
        internal string Name;
        internal string Action;
        internal string[] Files;
        internal bool Included = true;
    }

    public static string[] pick(UndertaleData data, string[] folders)
    {
        if (Application.Current.MainWindow is not MainWindow main || !ReferenceEquals(main.Data, data) || folders.Length == 0)
            return Array.Empty<string>();
        var entries = folders.Select(folder => new Entry
        {
            Folder = folder,
            Name = Path.GetFileName(folder),
            Action = data.Shaders.ByName(Path.GetFileName(folder)) == null ? "Create" : "Replace",
            Files = Directory.GetFiles(folder).OrderBy(path => path, StringComparer.OrdinalIgnoreCase).ToArray()
        }).ToArray();
        var window = new MewWindow
        {
            Title = "Review Shaders Import", Owner = main, Width = 1100, Height = 680, MinWidth = 660, MinHeight = 420,
            WindowStartupLocation = WindowStartupLocation.CenterOwner, ShowInTaskbar = false
        };
        var root = new DockPanel { Margin = new Thickness(12) };
        var header = new StackPanel { Margin = new Thickness(0, 0, 0, 10) };
        header.Children.Add(new TextBlock { Text = "Import Shaders", FontSize = 20, FontWeight = FontWeights.SemiBold });
        header.Children.Add(new TextBlock
        {
            Text = "Select shaders to import. Missing source files clear the corresponding existing fields.",
            TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 5, 0, 0)
        });
        DockPanel.SetDock(header, Dock.Top);
        root.Children.Add(header);
        var footer = new DockPanel { Margin = new Thickness(0, 10, 0, 0) };
        var actions = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right };
        Button button(string label)
        {
            var result = new Button { Content = label, Padding = new Thickness(12, 4, 12, 4), Margin = new Thickness(5, 0, 0, 0) };
            GitCollaborationWindow.ThemeButton(result);
            actions.Children.Add(result);
            return result;
        }
        var all = button("Select all");
        var none = button("Select none");
        var cancel = button("Cancel");
        var accept = button("Import selected");
        cancel.IsCancel = true;
        DockPanel.SetDock(actions, Dock.Right);
        footer.Children.Add(actions);
        var count = new TextBlock { VerticalAlignment = VerticalAlignment.Center };
        footer.Children.Add(count);
        DockPanel.SetDock(footer, Dock.Bottom);
        root.Children.Add(footer);
        var body = new Grid();
        body.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(2, GridUnitType.Star), MinWidth = 200 });
        body.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(5) });
        body.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(3, GridUnitType.Star), MinWidth = 250 });
        var left = new DockPanel();
        var search = new TextBox { Margin = new Thickness(0, 0, 0, 6), ToolTip = "Filter shaders by name or action" };
        GitCollaborationWindow.ThemeTextBox(search);
        DockPanel.SetDock(search, Dock.Top);
        left.Children.Add(search);
        var list = new ListBox();
        GitCollaborationWindow.ThemeListBox(list);
        left.Children.Add(list);
        body.Children.Add(left);
        var divider = new GridSplitter { Width = 5, HorizontalAlignment = HorizontalAlignment.Stretch, VerticalAlignment = VerticalAlignment.Stretch, ShowsPreview = true };
        Grid.SetColumn(divider, 1);
        body.Children.Add(divider);
        var right = new DockPanel { Margin = new Thickness(6, 0, 0, 0) };
        var title = new TextBlock { FontWeight = FontWeights.SemiBold, TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 0, 0, 6) };
        DockPanel.SetDock(title, Dock.Top);
        right.Children.Add(title);
        var files = new ComboBoxDark { Margin = new Thickness(0, 0, 0, 6) };
        DockPanel.SetDock(files, Dock.Top);
        right.Children.Add(files);
        var preview = new TextBox { IsReadOnly = true, AcceptsReturn = true, TextWrapping = TextWrapping.NoWrap,
            FontFamily = new FontFamily("Consolas"), HorizontalScrollBarVisibility = ScrollBarVisibility.Auto, VerticalScrollBarVisibility = ScrollBarVisibility.Auto };
        GitCollaborationWindow.ThemeTextBox(preview);
        right.Children.Add(preview);
        Grid.SetColumn(right, 2);
        body.Children.Add(right);
        root.Children.Add(body);
        window.Content = root;
        void refresh_count()
        {
            int selected = entries.Count(entry => entry.Included);
            count.Text = selected + " / " + entries.Length + " selected";
            accept.IsEnabled = selected > 0;
        }
        void refresh_rows()
        {
            var selected = (list.SelectedItem as ListBoxItem)?.Tag as Entry;
            list.Items.Clear();
            foreach (var entry in entries.Where(entry => entry.Name.Contains(search.Text.Trim(), StringComparison.OrdinalIgnoreCase) || entry.Action.Contains(search.Text.Trim(), StringComparison.OrdinalIgnoreCase)))
            {
                var row = new DockPanel();
                var check = new CheckBox { IsChecked = entry.Included, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 0, 8, 0) };
                DockPanel.SetDock(check, Dock.Left);
                row.Children.Add(check);
                check.Checked += (_, _) => { entry.Included = true; refresh_count(); };
                check.Unchecked += (_, _) => { entry.Included = false; refresh_count(); };
                var labels = new StackPanel();
                labels.Children.Add(new TextBlock { Text = entry.Name, FontWeight = FontWeights.SemiBold, TextTrimming = TextTrimming.CharacterEllipsis });
                labels.Children.Add(new TextBlock { Text = entry.Action + ": " + entry.Files.Length + " source file(s)" });
                row.Children.Add(labels);
                var item = new ListBoxItem { Content = row, Tag = entry, ToolTip = entry.Folder };
                list.Items.Add(item);
                if (ReferenceEquals(entry, selected))
                    list.SelectedItem = item;
            }
            if (list.SelectedItem == null && list.Items.Count > 0)
                list.SelectedIndex = 0;
            refresh_count();
        }
        list.SelectionChanged += (_, _) =>
        {
            var entry = (list.SelectedItem as ListBoxItem)?.Tag as Entry;
            title.Text = entry == null ? "No shader selected" : entry.Name + " - " + entry.Action;
            files.ItemsSource = entry?.Files.Select(path => new ComboBoxItem { Content = Path.GetFileName(path), Tag = path }).ToArray();
            files.SelectedIndex = files.Items.Count > 0 ? 0 : -1;
            if (files.SelectedIndex < 0)
                preview.Text = entry == null ? "" : "No source files. Existing fields will be cleared.";
        };
        files.SelectionChanged += (_, _) =>
        {
            if ((files.SelectedItem as ComboBoxItem)?.Tag is not string path)
                return;
            try
            {
                var info = new FileInfo(path);
                if (!string.Equals(info.Extension, ".txt", StringComparison.OrdinalIgnoreCase))
                    preview.Text = info.Name + " - " + info.Length + " bytes (binary or non-text file).";
                else if (info.Length > 2 * 1024 * 1024)
                    preview.Text = "File is too large to preview (" + info.Length + " bytes).";
                else
                    preview.Text = File.ReadAllText(path);
            }
            catch (Exception ex)
            {
                preview.Text = ex.Message;
            }
        };
        search.TextChanged += (_, _) => refresh_rows();
        all.Click += (_, _) => { foreach (var entry in entries) entry.Included = true; refresh_rows(); };
        none.Click += (_, _) => { foreach (var entry in entries) entry.Included = false; refresh_rows(); };
        accept.Click += (_, _) => { if (ReferenceEquals(main.Data, data)) window.DialogResult = true; };
        refresh_rows();
        return window.ShowDialog() == true && ReferenceEquals(main.Data, data)
            ? entries.Where(entry => entry.Included).Select(entry => entry.Name).ToArray() : Array.Empty<string>();
    }
}
