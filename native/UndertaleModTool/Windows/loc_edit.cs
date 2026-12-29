using System;
using System.Collections.ObjectModel;
using System.ComponentModel;
using System.IO;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Data;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Threading;
using UndertaleModLib;

namespace UndertaleModTool;

internal sealed class loc_edit : UserControl, IDisposable
{
    private sealed class row : INotifyPropertyChanged
    {
        internal row(string key, string raw, bool added = false)
        {
            Key = key;
            Raw = raw;
            saved_key = added ? null : key;
            saved_raw = raw;
        }

        public string Key { get; private set; }
        public string Raw { get; private set; }
        private string saved_key, saved_raw;
        private bool saved, draft;
        internal bool Deleted { get; private set; }
        internal bool Added => saved_key == null;
        internal bool Pending => Deleted || Added || Key != saved_key || Raw != saved_raw || draft;
        public int Change => Pending ? 1 : saved ? 2 : 0;
        public TextDecorationCollection Decoration => Deleted ? TextDecorations.Strikethrough : null;
        public event PropertyChangedEventHandler PropertyChanged;

        private void changed()
        {
            foreach (string property in new[] { nameof(Key), nameof(Raw), nameof(Change), nameof(Decoration) })
                PropertyChanged?.Invoke(this, new(property));
        }

        internal void edit(string key, string raw)
        {
            Key = key;
            Raw = raw;
            draft = false;
            changed();
        }

        internal void set_draft(bool value)
        {
            if (draft == value)
                return;
            draft = value;
            changed();
        }

        internal void delete()
        {
            Deleted = true;
            draft = false;
            changed();
        }

        internal void mark_saved()
        {
            saved |= Pending;
            saved_key = Key;
            saved_raw = Raw;
            draft = false;
            changed();
        }
    }

    private readonly MainWindow owner;
    private readonly ComboBoxDark files = new();
    private readonly TextBoxDark search = new() { ToolTip = "Search keys and values" };
    private readonly DataGridDark entries = new() { AutoGenerateColumns = false, IsReadOnly = true, CanUserAddRows = false,
        CanUserDeleteRows = false, SelectionMode = DataGridSelectionMode.Single, HeadersVisibility = DataGridHeadersVisibility.Column };
    private readonly TextBoxDark key = new();
    private readonly TextBoxDark value = new() { AcceptsReturn = true, TextWrapping = TextWrapping.Wrap, VerticalScrollBarVisibility = ScrollBarVisibility.Auto };
    private readonly ButtonDark add = new() { Content = "Add" };
    private readonly ButtonDark remove = new() { Content = "Delete" };
    private readonly ButtonDark reload = new() { Content = "Reload" };
    private readonly ButtonDark save_button = new() { Content = "Save" };
    private readonly TextBlock status = new() { TextWrapping = TextWrapping.Wrap };
    private readonly ObservableCollection<row> rows = new();
    private readonly ICollectionView filtered;
    private UndertaleData data;
    private string win;
    private loc_doc document;
    private row selected;
    private string query = "";
    private bool updating;
    private bool disposed;
    private bool prompting;

    internal loc_edit(MainWindow owner)
    {
        this.owner = owner;
        var layout = new Grid { Margin = new Thickness(6) };
        layout.RowDefinitions.Add(new() { Height = GridLength.Auto });
        layout.RowDefinitions.Add(new() { Height = GridLength.Auto });
        layout.RowDefinitions.Add(new() { Height = new GridLength(3, GridUnitType.Star), MinHeight = 48 });
        layout.RowDefinitions.Add(new() { Height = GridLength.Auto });
        layout.RowDefinitions.Add(new() { Height = new GridLength(2, GridUnitType.Star), MinHeight = 70 });
        layout.RowDefinitions.Add(new() { Height = GridLength.Auto });

        var file_row = new DockPanel { Margin = new Thickness(0, 0, 0, 5) };
        foreach (var button in new[] { reload, save_button })
        {
            button.Margin = new Thickness(5, 0, 0, 0);
            DockPanel.SetDock(button, Dock.Right);
            file_row.Children.Add(button);
        }
        file_row.Children.Add(files);
        layout.Children.Add(file_row);

        var search_row = new DockPanel { Margin = new Thickness(0, 0, 0, 5) };
        foreach (var button in new[] { remove, add })
        {
            DockPanel.SetDock(button, Dock.Right);
            button.Margin = new Thickness(5, 0, 0, 0);
            search_row.Children.Add(button);
        }
        search_row.Children.Add(search);
        Grid.SetRow(search_row, 1);
        layout.Children.Add(search_row);

        var marker = new FrameworkElementFactory(typeof(Border));
        var marker_style = new Style(typeof(Border));
        marker_style.Setters.Add(new Setter(Border.BackgroundProperty, Brushes.Transparent));
        foreach (var pair in new[] { (1, "MewMewDiffRemovedMarker", "Pending change"), (2, "MewMewDiffAddedMarker", "Saved change") })
        {
            var trigger = new DataTrigger { Binding = new Binding(nameof(row.Change)), Value = pair.Item1 };
            trigger.Setters.Add(new Setter(Border.BackgroundProperty, new DynamicResourceExtension(pair.Item2)));
            trigger.Setters.Add(new Setter(ToolTipProperty, pair.Item3));
            marker_style.Triggers.Add(trigger);
        }
        marker.SetValue(StyleProperty, marker_style);
        marker.SetValue(WidthProperty, 3.0);
        marker.SetValue(HorizontalAlignmentProperty, HorizontalAlignment.Center);
        marker.SetValue(MarginProperty, new Thickness(0, 1, 0, 1));
        entries.Columns.Add(new DataGridTemplateColumn { Header = "", Width = new DataGridLength(10),
            CanUserResize = false, CanUserSort = false, CellTemplate = new DataTemplate { VisualTree = marker } });
        var text_style = new Style(typeof(TextBlock));
        text_style.Setters.Add(new Setter(TextBlock.TextTrimmingProperty, TextTrimming.CharacterEllipsis));
        text_style.Setters.Add(new Setter(TextBlock.TextDecorationsProperty, new Binding(nameof(row.Decoration))));
        entries.Columns.Add(new DataGridTextColumn { Header = "Key", Binding = new Binding(nameof(row.Key)),
            ElementStyle = text_style, Width = new DataGridLength(1, DataGridLengthUnitType.Star) });
        entries.Columns.Add(new DataGridTextColumn { Header = "Value", Binding = new Binding(nameof(row.Raw)),
            ElementStyle = text_style, Width = new DataGridLength(2, DataGridLengthUnitType.Star) });
        filtered = CollectionViewSource.GetDefaultView(rows);
        filtered.Filter = item => item is row entry && (entry.Key.Contains(query, StringComparison.OrdinalIgnoreCase) ||
            entry.Raw.Contains(query, StringComparison.OrdinalIgnoreCase));
        entries.ItemsSource = filtered;
        Grid.SetRow(entries, 2);
        layout.Children.Add(entries);
        var splitter = new GridSplitter { Height = 5, HorizontalAlignment = HorizontalAlignment.Stretch,
            VerticalAlignment = VerticalAlignment.Center, ResizeDirection = GridResizeDirection.Rows,
            ResizeBehavior = GridResizeBehavior.PreviousAndNext, Background = Brushes.Transparent };
        Grid.SetRow(splitter, 3);
        layout.Children.Add(splitter);
        var fields = new DockPanel { LastChildFill = true, Margin = new Thickness(0, 3, 0, 3) };
        var header = new StackPanel();
        header.Children.Add(new TextBlock { Text = "Key" });
        key.Margin = new Thickness(0, 2, 0, 4);
        header.Children.Add(key);
        header.Children.Add(new TextBlock { Text = "Value", Margin = new Thickness(0, 0, 0, 2) });
        DockPanel.SetDock(header, Dock.Top);
        fields.Children.Add(header);
        fields.Children.Add(value);
        Grid.SetRow(fields, 4);
        layout.Children.Add(fields);
        Grid.SetRow(status, 5);
        layout.Children.Add(status);
        Content = layout;

        files.SelectionChanged += (_, _) => switch_file();
        search.TextChanged += (_, _) =>
        {
            if (updating)
                return;
            if (!commit())
            {
                updating = true;
                search.Text = query;
                updating = false;
                return;
            }
            query = search.Text;
            refresh_entries(selected);
        };
        entries.SelectionChanged += (_, _) =>
        {
            if (updating)
                return;
            if (!commit())
            {
                updating = true;
                entries.SelectedItem = selected;
                updating = false;
                return;
            }
            select(entries.SelectedItem as row);
        };
        foreach (var field in new[] { key, value })
        {
            field.TextChanged += (_, _) =>
            {
                if (!updating && selected != null)
                {
                    selected.set_draft(key.Text != selected.Key || value.Text != selected.Raw);
                    update_buttons();
                }
            };
            field.LostKeyboardFocus += (_, _) => commit();
            field.PreviewKeyDown += (_, e) =>
            {
                if (e.Key == Key.Enter)
                {
                    e.Handled = true;
                    commit();
                }
            };
        }
        PreviewKeyDown += (_, e) =>
        {
            if (e.Key == Key.S && Keyboard.Modifiers == ModifierKeys.Control)
            {
                e.Handled = true;
                save();
            }
        };
        CommandBindings.Add(new CommandBinding(ApplicationCommands.Save, (_, e) =>
        {
            save();
            e.Handled = true;
        }, (_, e) => { e.CanExecute = document != null; e.Handled = true; }));
        reload.Click += (_, _) => { if (confirm_leave()) bind(force: true); };
        save_button.Click += (_, _) => save();
        add.Click += (_, _) => add_entry();
        remove.Click += (_, _) => delete_entry();
        owner.PropertyChanged += project_changed;
        bind();
    }

    private void project_changed(object sender, PropertyChangedEventArgs args)
    {
        if (args.PropertyName is nameof(MainWindow.Data) or nameof(MainWindow.FilePath))
            Dispatcher.BeginInvoke(new Action(() => bind()), DispatcherPriority.Background);
    }

    internal void bind(bool force = false)
    {
        if (disposed || prompting)
            return;
        if (!force && ReferenceEquals(data, owner.Data) && win == owner.FilePath)
            return;
        bool same_folder = data != null && owner.Data != null && !string.IsNullOrEmpty(win) &&
            !string.IsNullOrEmpty(owner.FilePath) && string.Equals(Path.GetDirectoryName(win),
                Path.GetDirectoryName(owner.FilePath), StringComparison.OrdinalIgnoreCase);
        if (!force && same_folder)
        {
            data = owner.Data;
            win = owner.FilePath;
            return;
        }
        if (!force && !confirm_leave())
            return;
        string previous = force ? document?.Path : null;
        data = owner.Data;
        win = owner.FilePath;
        updating = true;
        try
        {
            document = null;
            select(null);
            status.Text = "";
            var found = data != null ? loc_doc.files(win) : [];
            files.ItemsSource = found;
            files.SelectedItem = found.FirstOrDefault(item => item.Path == previous) ?? found.FirstOrDefault();
        }
        catch (Exception error)
        {
            files.ItemsSource = null;
            status.Text = error.Message;
        }
        finally { updating = false; }
        open_file();
    }

    private void switch_file()
    {
        if (updating || disposed)
            return;
        if (!confirm_leave())
        {
            updating = true;
            files.SelectedItem = files.Items.OfType<loc_doc.lang_file>().FirstOrDefault(item => item.Path == document?.Path);
            updating = false;
            return;
        }
        open_file();
    }

    private void open_file()
    {
        document = null;
        try
        {
            if (files.SelectedItem is loc_doc.lang_file file)
            {
                document = new loc_doc(file.Path);
                status.Text = "";
            }
            else
                status.Text = "No localization files found.";
        }
        catch (Exception error) { status.Text = error.Message; }
        load_rows();
    }

    private void load_rows()
    {
        updating = true;
        try
        {
            select(null);
            rows.Clear();
            if (document != null)
                foreach (var item in document.Entries)
                    rows.Add(new(item.Key, item.Raw));
            filtered.Refresh();
        }
        finally { updating = false; }
        update_buttons();
    }

    private void refresh_entries(row preferred)
    {
        updating = true;
        try
        {
            filtered.Refresh();
            entries.SelectedItem = preferred != null && filtered.Contains(preferred) ? preferred : null;
            select(entries.SelectedItem as row);
        }
        finally { updating = false; }
        update_buttons();
    }

    private void select(row item)
    {
        bool old = updating;
        updating = true;
        try
        {
            selected = item;
            key.Text = item?.Key ?? "";
            value.Text = item?.Raw ?? "";
        }
        finally { updating = old; }
        update_buttons();
    }

    private void update_buttons()
    {
        bool has_row = selected != null && !selected.Deleted;
        bool can_modify = has_row && document?.CanModifyEntry(row_index(selected)) == true;
        key.IsEnabled = can_modify;
        value.IsEnabled = has_row;
        remove.IsEnabled = can_modify;
        add.IsEnabled = document?.CanAddDelete == true;
        save_button.IsEnabled = document?.Dirty == true || rows.Any(item => item.Pending);
    }

    private bool has_pending => document?.Dirty == true || rows.Any(item => item.Pending);

    private int row_index(row target)
    {
        int index = 0;
        foreach (var item in rows)
        {
            if (item.Deleted)
                continue;
            if (ReferenceEquals(item, target))
                return index;
            index++;
        }
        throw new InvalidOperationException("Localization entry not found.");
    }

    private bool commit()
    {
        if (updating || document == null || selected == null || selected.Deleted ||
            (selected.Key == key.Text && selected.Raw == value.Text))
            return true;
        try
        {
            var item = document.edit(row_index(selected), key.Text, value.Text);
            selected.edit(item.Key, item.Raw);
            status.Text = "";
            update_buttons();
            return true;
        }
        catch (Exception error)
        {
            status.Text = error.Message;
            return false;
        }
    }

    private bool save()
    {
        if (document == null || !commit())
            return false;
        try
        {
            bool changed = document.Dirty;
            document.save();
            updating = true;
            try
            {
                foreach (var item in rows.ToArray())
                    if (item.Deleted)
                        rows.Remove(item);
                    else
                        item.mark_saved();
            }
            finally { updating = false; }
            refresh_entries(selected);
            status.Text = "";
            if (changed)
                owner.localization_changed(data, win, document.Path);
            return true;
        }
        catch (Exception error)
        {
            status.Text = error.Message;
            (Window.GetWindow(this) ?? owner).ShowError(error.Message, "Localization Editor");
            return false;
        }
    }

    internal bool confirm_leave()
    {
        if (disposed || document == null || !has_pending)
            return true;
        if (prompting)
            return false;
        prompting = true;
        try
        {
            var result = MessageBoxExtensions.ShowMewMewDialog(Window.GetWindow(this) ?? owner,
                "Save changes to " + Path.GetFileName(document.Path) + "?", "Localization Editor",
                MessageBoxButton.YesNoCancel, MessageBoxImage.Question, yesText: "Save", noText: "Discard");
            if (result == MessageBoxResult.Yes)
                return save();
            if (result != MessageBoxResult.No)
                return false;
            document.discard();
            load_rows();
            status.Text = "";
            return true;
        }
        finally { prompting = false; }
    }

    private void add_entry()
    {
        if (document == null || !commit())
            return;
        string name = owner.ScriptInputDialog("Add localization key", "Key:", "", "Cancel", "Add", false, false);
        if (name == null || document == null)
            return;
        try
        {
            document.add(name, "");
            var item = new row(name, "", true);
            rows.Add(item);
            search.Text = "";
            refresh_entries(item);
            status.Text = "";
            value.Focus();
        }
        catch (Exception error) { status.Text = error.Message; }
    }

    private void delete_entry()
    {
        if (document == null || selected == null || selected.Deleted || !commit())
            return;
        try
        {
            document.delete(row_index(selected));
            if (selected.Added)
            {
                var item = selected;
                select(null);
                rows.Remove(item);
            }
            else
                selected.delete();
            status.Text = "";
            update_buttons();
        }
        catch (Exception error) { status.Text = error.Message; }
    }

    public void Dispose()
    {
        if (disposed)
            return;
        disposed = true;
        owner.PropertyChanged -= project_changed;
    }
}
