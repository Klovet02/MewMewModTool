using System;
using System.IO;
using System.Linq;
using System.Runtime.CompilerServices;
using System.Text.RegularExpressions;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Data;
using System.Windows.Input;
using System.Windows.Media;
using UndertaleModLib;
using UndertaleModLib.Models;

namespace UndertaleModTool;

internal static class PlotDescriptionMetadata
{
    internal static readonly PlotDescriptionStore Store = new(Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "MewMewModTool", "plot_descriptions.txt"));
    static PlotDescriptionMetadata() => LoadStore();
    private static Window activePlotListWindow;
    private static UndertaleData activePlotListData;
    private static string activePlotListProfile;
    private static Action refreshActivePlotList;

    private sealed class PlotListRow
    {
        internal PlotListRow(decimal value, string description)
        {
            Value = value;
            Description = FormatFlagListDescription(description);
        }

        internal decimal Value { get; }
        public string Id => PlotDescriptionStore.FormatValue(Value);
        public string Description { get; }
    }

    internal static string FormatFlagListDescription(string description)
    {
        if (string.IsNullOrWhiteSpace(description))
            return "Unused";
        int newline = description.IndexOfAny(new[] { '\r', '\n' });
        if (newline < 0)
            return description;
        string firstLine = description.Substring(0, newline).TrimEnd();
        return firstLine.EndsWith("...", StringComparison.Ordinal) ? firstLine : firstLine + "...";
    }

    internal static ListView CreateNumberDescriptionList(System.Collections.IEnumerable rows, Brush numberBrush, Type rowType, double numberWidth)
    {
        var list = new ListView
        {
            HorizontalContentAlignment = HorizontalAlignment.Stretch,
            ItemsSource = rows
        };
        list.SetResourceReference(Control.BackgroundProperty, SystemColors.ControlBrushKey);
        list.SetResourceReference(Control.ForegroundProperty, SystemColors.ControlTextBrushKey);
        list.SetResourceReference(Control.BorderBrushProperty, SystemColors.ActiveBorderBrushKey);
        var palette = NativeTheme.current(Settings.Instance);
        list.Resources[SystemColors.HighlightBrushKey] = NativeTheme.brush(palette.Highlight);
        list.Resources[SystemColors.HighlightTextBrushKey] = NativeTheme.brush(palette.HighlightText);
        list.Resources[SystemColors.InactiveSelectionHighlightBrushKey] = NativeTheme.brush(palette.InactiveSelection);
        list.Resources[SystemColors.InactiveSelectionHighlightTextBrushKey] = NativeTheme.brush(palette.Text);
        var itemStyle = new Style(typeof(ListViewItem), NativeTheme.CreateMewMewListViewItemStyle());
        var itemTemplate = new ControlTemplate(typeof(ListViewItem));
        var itemBorder = new FrameworkElementFactory(typeof(Border));
        itemBorder.SetBinding(Border.BackgroundProperty,
            new Binding("Background") { RelativeSource = RelativeSource.TemplatedParent });
        itemBorder.SetValue(Border.BorderThicknessProperty, new Thickness(1));
        itemBorder.SetValue(Border.BorderBrushProperty, Brushes.Transparent);
        itemBorder.Name = "RowBorder";
        var content = new FrameworkElementFactory(typeof(ContentPresenter));
        content.SetValue(ContentPresenter.ContentSourceProperty, "Content");
        content.SetValue(FrameworkElement.HorizontalAlignmentProperty, HorizontalAlignment.Stretch);
        content.SetValue(FrameworkElement.VerticalAlignmentProperty, VerticalAlignment.Center);
        content.SetBinding(System.Windows.Documents.TextElement.ForegroundProperty,
            new Binding("Foreground") { RelativeSource = RelativeSource.TemplatedParent });
        itemBorder.AppendChild(content);
        itemTemplate.VisualTree = itemBorder;
        var selected = new Trigger { Property = ListViewItem.IsSelectedProperty, Value = true };
        selected.Setters.Add(new Setter(Border.BorderBrushProperty,
            new DynamicResourceExtension(SystemColors.HighlightBrushKey), "RowBorder"));
        itemTemplate.Triggers.Add(selected);
        itemStyle.Setters.Add(new Setter(Control.TemplateProperty, itemTemplate));
        var selectedStyle = new Trigger { Property = ListViewItem.IsSelectedProperty, Value = true };
        selectedStyle.Setters.Add(new Setter(Control.BackgroundProperty,
            new DynamicResourceExtension(SystemColors.ControlLightBrushKey)));
        selectedStyle.Setters.Add(new Setter(Control.ForegroundProperty,
            new DynamicResourceExtension(SystemColors.ControlTextBrushKey)));
        itemStyle.Triggers.Add(selectedStyle);
        list.ItemContainerStyle = itemStyle;
        VirtualizingPanel.SetIsVirtualizing(list, true);
        VirtualizingPanel.SetVirtualizationMode(list, VirtualizationMode.Recycling);
        ScrollViewer.SetCanContentScroll(list, true);
        ScrollViewer.SetVerticalScrollBarVisibility(list, ScrollBarVisibility.Auto);
        ScrollViewer.SetHorizontalScrollBarVisibility(list, ScrollBarVisibility.Auto);

        var template = new DataTemplate(rowType);
        var panel = new FrameworkElementFactory(typeof(DockPanel));
        panel.SetValue(FrameworkElement.HorizontalAlignmentProperty, HorizontalAlignment.Stretch);
        var number = new FrameworkElementFactory(typeof(TextBlock));
        number.SetBinding(TextBlock.TextProperty,
            new Binding(nameof(PlotListRow.Id)) { StringFormat = "{0}: " });
        number.SetValue(FrameworkElement.WidthProperty, numberWidth);
        number.SetValue(TextBlock.ForegroundProperty, numberBrush);
        number.SetValue(DockPanel.DockProperty, Dock.Left);
        panel.AppendChild(number);
        var description = new FrameworkElementFactory(typeof(TextBlock));
        description.SetBinding(TextBlock.TextProperty, new Binding(nameof(PlotListRow.Description)));
        description.SetBinding(TextBlock.ForegroundProperty, new Binding("Foreground")
        {
            RelativeSource = new RelativeSource(RelativeSourceMode.FindAncestor, typeof(ListViewItem), 1)
        });
        description.SetValue(TextBlock.TextTrimmingProperty, TextTrimming.CharacterEllipsis);
        description.SetValue(TextBlock.TextWrappingProperty, TextWrapping.NoWrap);
        panel.AppendChild(description);
        template.VisualTree = panel;
        list.ItemTemplate = template;
        return list;
    }

    internal static string profile_for(UndertaleData data)
    {
        string profile = FeatherGameProfiles.clean_name(Settings.Instance.FeatherGameProfile);
        if (IsUndertalePlotGame(data))
            return profile.Length == 0 || string.Equals(profile, FeatherGameProfiles.Deltarune, StringComparison.OrdinalIgnoreCase) || string.Equals(profile, FeatherGameProfiles.DeltaruneTwistedRoute, StringComparison.OrdinalIgnoreCase) ? FeatherGameProfiles.Undertale : profile;
        return profile.Length == 0 || string.Equals(profile, FeatherGameProfiles.Undertale, StringComparison.OrdinalIgnoreCase) ? FeatherGameProfiles.Deltarune : profile;
    }

    private static bool IsUndertalePlotGame(UndertaleData data)
    {
        var info = data?.GeneralInfo;
        if (info == null || IsDeltaruneGame(data))
            return false;
        return string.Equals(info.Name?.Content, "UNDERTALE", StringComparison.OrdinalIgnoreCase) || string.Equals(info.DisplayName?.Content, "UNDERTALE", StringComparison.OrdinalIgnoreCase) || string.Equals(info.FileName?.Content, "undertale", StringComparison.OrdinalIgnoreCase) || string.Equals(info.FileName?.Content, "undertale.exe", StringComparison.OrdinalIgnoreCase);
    }

    internal static bool SupportsPlotList(UndertaleData data)
        => IsDeltaruneGame(data) || IsUndertalePlotGame(data);

    private static bool IsDeltaruneGame(UndertaleData data)
    {
        var info = data?.GeneralInfo;
        if (info == null)
            return false;

        static bool ContainsDeltarune(string value) =>
            value?.IndexOf("DELTARUNE", StringComparison.OrdinalIgnoreCase) >= 0;

        return ContainsDeltarune(info.Name?.Content) ||
               ContainsDeltarune(info.DisplayName?.Content) ||
               ContainsDeltarune(info.FileName?.Content);
    }

    private sealed class ChapterCache
    {
        internal (UndertaleCode Code, long Revision)[] Versions;
        internal int Chapter;
    }

    private static readonly ConditionalWeakTable<UndertaleData, ChapterCache> chapters = new();

    internal static int chapter(UndertaleData data, string path)
    {
        if (IsUndertalePlotGame(data))
            return 0;
        if (!IsDeltaruneGame(data) || data.Code == null || data.IsYYC())
            return -1;
        var state = chapters.GetValue(data, _ => new ChapterCache());
        var versions = new[] { "gml_Object_obj_time_Create_0", "gml_Object_obj_time_Other_10", "gml_Object_obj_initializer2_Create_0" }
            .Select(name => data.Code.FirstOrDefault(code => code?.Name?.Content == name))
            .Select(code => (Code: code, Revision: code?.content_revision ?? 0)).ToArray();
        if (state.Versions == null || !versions.SequenceEqual(state.Versions))
        {
            state.Chapter = -1;
            foreach (var entry in versions)
            {
                if (entry.Code == null)
                    continue;
                try
                {
                    string source = new Underanalyzer.Decompiler.DecompileContext(
                        new UndertaleModLib.Decompiler.GlobalDecompileContext(data), entry.Code,
                        data.ToolInfo.DecompilerSettings).DecompileToString();
                    Match match = Regex.Match(source, @"\bglobal\.chapter\s*=\s*(\d+)\s*;");
                    if (match.Success && int.TryParse(match.Groups[1].Value, out int result))
                    {
                        state.Chapter = result;
                        break;
                    }
                }
                catch (Exception error)
                {
                    error_log.Report(nameof(chapter) + ": ", error);
                }
            }
            state.Versions = versions;
        }
        if (state.Chapter >= 1 && state.Chapter <= 7)
            return state.Chapter;
        if (!string.IsNullOrWhiteSpace(path))
        {
            Match match = Regex.Match(path, @"chapter\s*([1-7])", RegexOptions.IgnoreCase);
            if (match.Success && int.TryParse(match.Groups[1].Value, out int result))
                return result;
        }
        return -1;
    }

    private static void LoadStore()
    {
        try
        {
            Store.Load(error => error_log.Report(nameof(LoadStore) + ": ", error));
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException)
        {
            error_log.Report(nameof(LoadStore) + ": ", error);
        }
    }

    internal static void show(MainWindow main)
    {
        UndertaleData data = main.Data;
        if (!main.can_read_editor_metadata || !SupportsPlotList(data))
            return;
        string profile = profile_for(data);
        if (activePlotListWindow != null)
        {
            if (ReferenceEquals(activePlotListData, data) && string.Equals(activePlotListProfile, profile, StringComparison.OrdinalIgnoreCase))
            {
                activePlotListWindow.Activate();
                return;
            }
            activePlotListWindow.Close();
        }

        int detectedChapter = PlotDescriptionMetadata.chapter(data, main.FilePath);
        bool undertale = detectedChapter == 0;
        var palette = NativeTheme.current(Settings.Instance);
        var numberBrush = new SolidColorBrush(NativeTheme.color(Settings.Instance.ActiveCodeNumberColor, "#FF8080"));
        var chapter = new ComboBoxDark { Width = 150 };
        chapter.ItemsSource = Enumerable.Range(1, Math.Max(5, Math.Min(7, detectedChapter))).Select(value => "Chapter " + value).ToArray();
        chapter.SelectedIndex = detectedChapter >= 1 && detectedChapter <= chapter.Items.Count ? detectedChapter - 1 : -1;
        chapter.Visibility = undertale ? Visibility.Collapsed : Visibility.Visible;
        var add = new ButtonDark { Content = "Add plot point" };
        add.Margin = new Thickness(undertale ? 0 : 8, 0, 0, 0);
        var controls = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(0, 0, 0, 8) };
        controls.Children.Add(chapter);
        controls.Children.Add(add);
        var export = new ButtonDark { Content = "Export..." };
        export.Margin = new Thickness(8, 0, 0, 0);
        controls.Children.Add(export);
        var list = CreateNumberDescriptionList(Array.Empty<PlotListRow>(), numberBrush, typeof(PlotListRow), 80d);
        var layout = new DockPanel { Margin = new Thickness(12), LastChildFill = true };
        var profileLabel = new TextBlock { Text = profile, Foreground = new SolidColorBrush(palette.Text), Margin = new Thickness(0, 0, 0, 8) };
        DockPanel.SetDock(profileLabel, Dock.Top);
        layout.Children.Add(profileLabel);
        DockPanel.SetDock(controls, Dock.Top);
        layout.Children.Add(controls);
        layout.Children.Add(list);

        var window = new MewWindow
        {
            Title = "Plot List",
            Width = 700,
            Height = 570,
            MinWidth = 360,
            MinHeight = 270,
            WindowStartupLocation = WindowStartupLocation.CenterOwner,
            ResizeMode = ResizeMode.CanResizeWithGrip,
            Owner = main,
            Content = layout,
            ShowInTaskbar = false
        };

        bool editing = false;
        bool closing = false;

        int SelectedChapter() => undertale ? 0 : chapter.SelectedIndex >= 0 ? chapter.SelectedIndex + 1 : -1;

        void Refresh()
        {
            if (closing)
                return;
            int selectedChapter = SelectedChapter();
            add.IsEnabled = selectedChapter >= 0;
            list.ItemsSource = selectedChapter < 0 ? Array.Empty<PlotListRow>() : Store.Snapshot(profile, selectedChapter).Select(entry => new PlotListRow(entry.Key, entry.Value)).ToArray();
        }

        void EditEntry(int selectedChapter, decimal? plot)
        {
            if (!main.can_read_editor_metadata || !ReferenceEquals(main.Data, data) || !string.Equals(profile_for(data), profile, StringComparison.OrdinalIgnoreCase))
                return;
            editing = true;
            try
            {
                EditPlotDescription(profile, selectedChapter, plot, window);
            }
            finally
            {
                editing = false;
            }
        }

        export.Click += (_, _) =>
        {
            try
            {
                var dialog = new Microsoft.Win32.SaveFileDialog
                {
                    FileName = "Master Plot.txt",
                    DefaultExt = ".txt",
                    Filter = "Text files (*.txt)|*.txt",
                    AddExtension = true,
                    OverwritePrompt = true
                };
                if (dialog.ShowDialog(window) != true || closing || !ReferenceEquals(main.Data, data) ||
                    !string.Equals(profile_for(data), profile, StringComparison.OrdinalIgnoreCase))
                    return;
                using var writer = new StreamWriter(dialog.FileName, false, new System.Text.UTF8Encoding(false));
                Store.WriteExport(writer, profile, undertale);
            }
            catch (Exception ex)
            {
                MessageBoxExtensions.ShowMewMewDialog(window, ex.Message, "Plot List", MessageBoxButton.OK, MessageBoxImage.Error);
            }
        };

        chapter.SelectionChanged += (_, _) => Refresh();
        add.Click += (_, _) =>
        {
            if (SelectedChapter() >= 0)
                EditEntry(SelectedChapter(), null);
        };
        list.AddHandler(UIElement.MouseRightButtonUpEvent, new MouseButtonEventHandler((_, e) =>
        {
            int selectedChapter = SelectedChapter();
            if (selectedChapter < 0)
                return;
            var menu = new ContextMenuDark { PlacementTarget = list, Placement = PlacementMode.MousePoint };
            if (e.OriginalSource is DependencyObject origin && ItemsControl.ContainerFromElement(list, origin) is ListViewItem item && item.DataContext is PlotListRow row)
            {
                list.SelectedItem = row;
                var edit = new MenuItemDark { Header = "Description" };
                edit.Click += (_, _) => EditEntry(selectedChapter, row.Value);
                menu.Items.Add(edit);
            }
            var newPoint = new MenuItemDark { Header = "Add plot point" };
            newPoint.Click += (_, _) => EditEntry(selectedChapter, null);
            menu.Items.Add(newPoint);
            menu.IsOpen = true;
            e.Handled = true;
        }), true);
        list.KeyDown += (_, e) =>
        {
            if (e.Key != Key.Enter || SelectedChapter() < 0 || list.SelectedItem is not PlotListRow row)
                return;
            EditEntry(SelectedChapter(), row.Value);
            e.Handled = true;
        };

        activePlotListWindow = window;
        activePlotListData = data;
        activePlotListProfile = profile;
        refreshActivePlotList = Refresh;
        window.Activated += (_, _) =>
        {
            if (closing || editing)
                return;
            if (!ReferenceEquals(main.Data, data) || !string.Equals(profile_for(data), profile, StringComparison.OrdinalIgnoreCase))
                window.Close();
        };
        window.Closing += (_, e) =>
        {
            if (e.Cancel)
                return;
            closing = true;
            if (window.IsActive && window.Owner is Window returnTo &&
                returnTo.IsVisible && returnTo.IsEnabled &&
                returnTo.WindowState != WindowState.Minimized &&
                !returnTo.Dispatcher.HasShutdownStarted)
                returnTo.Activate();
        };
        window.Closed += (_, _) =>
        {
            if (ReferenceEquals(activePlotListWindow, window))
            {
                activePlotListWindow = null;
                activePlotListData = null;
                activePlotListProfile = null;
                refreshActivePlotList = null;
            }
        };
        Refresh();
        window.Show();
    }

    internal static void EditPlotDescription(string profile, int chapter, decimal? plot, Window owner = null)
    {
        string current = null;
        bool existing = plot.HasValue && Store.get(profile, chapter, plot.Value, out current);
        var overrides = Store.GetOverrides(profile, chapter);
        var value = new TextBoxDark { Text = plot.HasValue ? PlotDescriptionStore.FormatValue(plot.Value) : "" };
        value.IsReadOnly = plot.HasValue;
        var description = new TextBoxDark { Text = current ?? "" };
        description.AcceptsReturn = true;
        description.AcceptsTab = true;
        description.TextWrapping = TextWrapping.Wrap;
        description.VerticalScrollBarVisibility = ScrollBarVisibility.Auto;
        description.Height = 130;

        var save = new ButtonDark { Content = "Save" };
        save.IsDefault = true;
        var cancel = new ButtonDark { Content = "Cancel" };
        cancel.IsCancel = true;
        bool hasDefault = plot.HasValue && PlotDescriptionStore.get_default(chapter, plot.Value, out _);
        var reset = new ButtonDark { Content = hasDefault ? "Reset to built-in" : "Remove override" };
        reset.IsEnabled = plot.HasValue && overrides.ContainsKey(plot.Value);
        reset.Visibility = reset.IsEnabled ? Visibility.Visible : Visibility.Collapsed;
        var buttons = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right, Margin = new Thickness(0, 10, 0, 0) };
        foreach (Button button in new[] { reset, cancel, save })
        {
            button.MinWidth = 80;
            button.Margin = new Thickness(4, 0, 0, 0);
            buttons.Children.Add(button);
        }

        var stack = new StackPanel { Margin = new Thickness(12) };
        stack.Children.Add(new TextBlock { Text = profile, FontWeight = FontWeights.Bold });
        if (chapter > 0)
            stack.Children.Add(new TextBlock { Text = "Chapter " + chapter, Margin = new Thickness(0, 0, 0, 8) });
        stack.Children.Add(new TextBlock { Text = "Value" });
        stack.Children.Add(value);
        stack.Children.Add(new TextBlock { Text = "Description", Margin = new Thickness(0, 8, 0, 0) });
        stack.Children.Add(description);
        stack.Children.Add(buttons);

        var window = new MewWindow
        {
            Title = existing ? "Plot List" : "Add plot point",
            Width = 600,
            SizeToContent = SizeToContent.Height,
            MinWidth = 450,
            WindowStartupLocation = WindowStartupLocation.CenterOwner,
            ResizeMode = ResizeMode.NoResize,
            Content = stack,
            Owner = owner ?? Application.Current.MainWindow,
            ShowInTaskbar = false
        };

        bool get_input(out decimal point)
            => PlotDescriptionStore.parse_val(value.Text.Trim(), out point) &&
                (plot.HasValue || !Store.get(profile, chapter, point, out _)) &&
                !string.IsNullOrWhiteSpace(description.Text);

        void UpdateSave() => save.IsEnabled = get_input(out _);
        void Complete()
        {
            FlagDescriptionMetadata.notify_changed();
            refreshActivePlotList?.Invoke();
            window.Close();
        }

        value.TextChanged += (_, _) => UpdateSave();
        description.TextChanged += (_, _) => UpdateSave();
        cancel.Click += (_, _) => window.Close();
        reset.Click += (_, _) =>
        {
            if (plot.HasValue && FlagDescriptionMetadata.save_desc_override(overrides, plot.Value, null, Store.Save, window))
                Complete();
        };
        save.Click += (_, _) =>
        {
            if (!get_input(out decimal point))
                return;
            string text = description.Text.Trim();
            if (PlotDescriptionStore.get_default(chapter, point, out string defaultValue) && text == defaultValue)
                text = null;
            if (FlagDescriptionMetadata.save_desc_override(overrides, point, text, Store.Save, window))
                Complete();
        };
        UpdateSave();
        window.Loaded += (_, _) =>
        {
            if (plot.HasValue)
                description.Focus();
            else
                value.Focus();
        };
        window.ShowDialog();
    }
}
