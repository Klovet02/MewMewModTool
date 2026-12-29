using System;
using System.Collections.Generic;
using System.Linq;
using System.Runtime.CompilerServices;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Data;
using System.Windows.Input;
using System.Windows.Media;
using UndertaleModLib;
using UndertaleModLib.Models;

namespace UndertaleModTool;

internal static class FlagListWindow
{
    private static Window activeFlagListWindow;
    private static UndertaleData activeFlagListData;

    private static readonly string[] FlagInitializationCodes =
    {
        "gml_GlobalScript_scr_gamestart",
        "gml_Object_obj_initializer2_Create_0",
        "gml_Script_SCR_GAMESTART",
        "gml_Script_scr_gamestart"
    };

    private sealed class FlagRangeCache
    {
        internal (UndertaleCode Code, long Revision)[] Versions;
        internal DeltaruneFlagArrayRanges Ranges;
    }

    private static readonly ConditionalWeakTable<UndertaleData, FlagRangeCache> range_caches = new();

    private static DeltaruneFlagArrayRanges? cached_flag_ranges(UndertaleData data)
    {
        if (data?.Code == null || data.IsYYC())
            return null;
        var versions = FlagInitializationCodes.Select(name => data.Code.FirstOrDefault(code => code?.Name?.Content == name))
            .Select(code => (Code: code, Revision: code?.content_revision ?? 0)).ToArray();
        var state = range_caches.GetValue(data, _ => new FlagRangeCache());
        if (state.Versions != null && versions.SequenceEqual(state.Versions))
            return state.Ranges;
        var sources = new List<string>();
        var context = new UndertaleModLib.Decompiler.GlobalDecompileContext(data);
        foreach (var entry in versions)
        {
            if (entry.Code == null)
                continue;
            try
            {
                sources.Add(new Underanalyzer.Decompiler.DecompileContext(context, entry.Code,
                    data.ToolInfo.DecompilerSettings).DecompileToString());
            }
            catch (Exception error)
            {
                error_log.Report(nameof(cached_flag_ranges) + ": ", error);
            }
        }
        state.Ranges = DeltaruneFlagArrayRangeDetector.Detect(sources);
        state.Versions = versions;
        return state.Ranges;
    }

    private static ListView CreateFlagList(FlagListRows rows, Brush numberBrush, Action<FlagListRow> edit)
    {
        var list = PlotDescriptionMetadata.CreateNumberDescriptionList(rows, numberBrush, typeof(FlagListRow), 56d);

        void EditEntry(FlagListRow row)
        {
            if (row == null)
                return;
            edit(row);
        }

        list.AddHandler(UIElement.MouseLeftButtonUpEvent,
            new MouseButtonEventHandler((_, e) =>
            {
                if (e.OriginalSource is not DependencyObject origin ||
                    ItemsControl.ContainerFromElement(list, origin) is not ListViewItem item ||
                    item.DataContext is not FlagListRow row)
                    return;
                EditEntry(row);
                e.Handled = true;
            }), true);
        list.KeyDown += (_, e) =>
        {
            if (e.Key != Key.Enter || list.SelectedItem is not FlagListRow row)
                return;
            EditEntry(row);
            e.Handled = true;
        };
        return list;
    }

    internal static void show(MainWindow main)
    {
        UndertaleData data = main.Data;
        if (data == null || !main.can_read_editor_metadata)
            return;
        if (activeFlagListWindow != null)
        {
            if (ReferenceEquals(activeFlagListData, data))
            {
                activeFlagListWindow.Activate();
                return;
            }
            activeFlagListWindow.Close();
        }

        var ranges = cached_flag_ranges(data);
        var palette = NativeTheme.current(Settings.Instance);
        var profile = new TextBlock
        {
            Text = FeatherGameProfiles.clean_name(Settings.Instance.FeatherGameProfile),
            Foreground = new SolidColorBrush(palette.Text),
            Margin = new Thickness(0, 0, 0, 8)
        };
        var numberBrush = new SolidColorBrush(NativeTheme.color(Settings.Instance.ActiveCodeNumberColor, "#FF8080"));
        var hideUnused = NativeSettingsDialogs.make_check("Hide unused", "Hide unused flags", false);
        var hideUsed = NativeSettingsDialogs.make_check("Hide used", "Hide used flags", false);
        hideUnused.Margin = new Thickness(0, 0, 12, 6);
        hideUsed.Margin = new Thickness(0, 0, 0, 6);
        var filters = new StackPanel { Orientation = Orientation.Horizontal };
        filters.Children.Add(hideUnused);
        filters.Children.Add(hideUsed);
        var export = new ButtonDark { Content = "Export...", BorderThickness = new Thickness(1),
            Padding = new Thickness(8, 3, 8, 3), MinHeight = 25 };
        export.SetResourceReference(Control.BackgroundProperty, SystemColors.ControlBrushKey);
        export.SetResourceReference(Control.ForegroundProperty, SystemColors.ControlTextBrushKey);
        export.SetResourceReference(Control.BorderBrushProperty, SystemColors.ActiveBorderBrushKey);
        export.Template = NativeTheme.CreateMewMewButtonTemplate();
        export.Margin = new Thickness(12, 0, 0, 6);
        filters.Children.Add(export);
        bool updatingFilters = false;
        bool editing = false;
        bool closing = false;
        Window window = null;
        var descriptions = FlagDescriptionMetadata.Snapshot(profile.Text);
        var lists = new Dictionary<(bool Tempflag, int Filter), FlagListRows>();

        int? Count(bool tempflag)
        {
            int? count = tempflag ? ranges?.TempflagCount : ranges?.FlagCount;
            if (!tempflag && string.Equals(profile.Text, FeatherGameProfiles.Undertale, StringComparison.OrdinalIgnoreCase))
                count = Math.Max(count.GetValueOrDefault(), UndertaleVanillaFlagDescriptions.FlagCount);
            return count;
        }

        FlagListRows Rows(bool tempflag)
        {
            int filter = hideUnused.IsChecked == true ? 1 : hideUsed.IsChecked == true ? 2 : 0;
            var key = (tempflag, filter);
            if (lists.TryGetValue(key, out var rows))
                return rows;
            var entries = tempflag ? descriptions.Tempflags : descriptions.Flags;
            int? count = Count(tempflag);
            Func<int, bool, bool> include = filter == 0 ? null :
                (id, _) => entries.ContainsKey(id) == (filter == 1);
            rows = new FlagListRows(count, tempflag, (id, _) =>
                PlotDescriptionMetadata.FormatFlagListDescription(entries.TryGetValue(id, out string value) ? value : null), include);
            lists.Add(key, rows);
            return rows;
        }

        ListView flags = null, tempflags = null;
        void RefreshLists()
        {
            if (closing)
                return;
            flags.ItemsSource = Rows(false);
            tempflags.ItemsSource = Rows(true);
        }

        bool SameEntries(Dictionary<int, string> left, Dictionary<int, string> right) =>
            left.Count == right.Count && left.All(entry =>
                right.TryGetValue(entry.Key, out string value) &&
                string.Equals(value, entry.Value, StringComparison.Ordinal));

        void RefreshMetadata()
        {
            if (closing || !main.can_read_editor_metadata || !ReferenceEquals(main.Data, data))
                return;
            var current = cached_flag_ranges(data);
            string currentProfile = FeatherGameProfiles.clean_name(Settings.Instance.FeatherGameProfile);
            var next = FlagDescriptionMetadata.Snapshot(currentProfile);
            bool changed = current != ranges || profile.Text != currentProfile ||
                !SameEntries(descriptions.Flags, next.Flags) ||
                !SameEntries(descriptions.Tempflags, next.Tempflags);
            if (!changed)
                return;
            ranges = current;
            profile.Text = currentProfile;
            descriptions = next;
            lists.Clear();
            RefreshLists();
        }

        void EditEntry(FlagListRow row)
        {
            if (!main.can_read_editor_metadata || !ReferenceEquals(main.Data, data))
                return;
            editing = true;
            try
            {
                FlagDescriptionMetadata.edit_current_profile(row.Id, row.Tempflag, window);
            }
            finally
            {
                editing = false;
            }
            RefreshMetadata();
        }

        export.Click += (_, _) =>
        {
            try
            {
                var dialog = new Microsoft.Win32.SaveFileDialog
                {
                    FileName = "Master Flags.txt",
                    DefaultExt = ".txt",
                    Filter = "Text files (*.txt)|*.txt",
                    AddExtension = true,
                    OverwritePrompt = true
                };
                if (dialog.ShowDialog(window) != true || closing || !ReferenceEquals(main.Data, data))
                    return;
                RefreshMetadata();
                using var writer = new System.IO.StreamWriter(dialog.FileName, false, new System.Text.UTF8Encoding(false));
                FlagListExport.Write(writer, Count(false), descriptions.Flags, Count(true), descriptions.Tempflags);
            }
            catch (Exception ex)
            {
                MessageBoxExtensions.ShowMewMewDialog(window, ex.Message, "Flag List", MessageBoxButton.OK, MessageBoxImage.Error);
            }
        };

        flags = CreateFlagList(Rows(false), numberBrush, EditEntry);
        tempflags = CreateFlagList(Rows(true), numberBrush, EditEntry);
        void FilterChecked(CheckBox other)
        {
            updatingFilters = true;
            try
            {
                other.IsChecked = false;
            }
            finally
            {
                updatingFilters = false;
            }
            RefreshLists();
        }
        hideUnused.Checked += (_, _) => FilterChecked(hideUsed);
        hideUsed.Checked += (_, _) => FilterChecked(hideUnused);
        hideUnused.Unchecked += (_, _) =>
        {
            if (!updatingFilters)
                RefreshLists();
        };
        hideUsed.Unchecked += (_, _) =>
        {
            if (!updatingFilters)
                RefreshLists();
        };
        var tabs = new TabControl
        {
            Background = new SolidColorBrush(palette.Control),
            Foreground = new SolidColorBrush(palette.Text),
            BorderBrush = new SolidColorBrush(palette.Border)
        };
        var tabStyle = new Style(typeof(TabItem));
        tabStyle.Setters.Add(new Setter(Control.BackgroundProperty, new SolidColorBrush(palette.Control)));
        tabStyle.Setters.Add(new Setter(Control.ForegroundProperty, new SolidColorBrush(palette.Text)));
        tabStyle.Setters.Add(new Setter(Control.BorderBrushProperty, new SolidColorBrush(palette.Border)));
        tabStyle.Setters.Add(new Setter(Control.BorderThicknessProperty, new Thickness(1)));
        tabStyle.Setters.Add(new Setter(Control.FocusVisualStyleProperty, null));
        var tabTemplate = new ControlTemplate(typeof(TabItem));
        var tabBorder = new FrameworkElementFactory(typeof(Border));
        tabBorder.SetBinding(Border.BackgroundProperty,
            new Binding("Background") { RelativeSource = RelativeSource.TemplatedParent });
        tabBorder.SetBinding(Border.BorderBrushProperty,
            new Binding("BorderBrush") { RelativeSource = RelativeSource.TemplatedParent });
        tabBorder.SetBinding(Border.BorderThicknessProperty,
            new Binding("BorderThickness") { RelativeSource = RelativeSource.TemplatedParent });
        var tabHeader = new FrameworkElementFactory(typeof(ContentPresenter));
        tabHeader.SetValue(ContentPresenter.ContentSourceProperty, "Header");
        tabHeader.SetValue(ContentPresenter.RecognizesAccessKeyProperty, true);
        tabHeader.SetValue(FrameworkElement.MarginProperty, new Thickness(10, 4, 10, 4));
        tabHeader.SetBinding(System.Windows.Documents.TextElement.ForegroundProperty,
            new Binding("Foreground") { RelativeSource = RelativeSource.TemplatedParent });
        tabBorder.AppendChild(tabHeader);
        tabTemplate.VisualTree = tabBorder;
        tabStyle.Setters.Add(new Setter(Control.TemplateProperty, tabTemplate));
        var hoveredTab = new Trigger { Property = UIElement.IsMouseOverProperty, Value = true };
        hoveredTab.Setters.Add(new Setter(Control.BackgroundProperty, new SolidColorBrush(palette.ControlLight)));
        tabStyle.Triggers.Add(hoveredTab);
        var selectedTab = new Trigger { Property = TabItem.IsSelectedProperty, Value = true };
        selectedTab.Setters.Add(new Setter(Control.BackgroundProperty, new SolidColorBrush(palette.ControlLight)));
        selectedTab.Setters.Add(new Setter(Control.ForegroundProperty, new SolidColorBrush(palette.Text)));
        tabStyle.Triggers.Add(selectedTab);
        tabs.ItemContainerStyle = tabStyle;
        tabs.Items.Add(new TabItem { Header = "Flags", Content = flags });
        tabs.Items.Add(new TabItem { Header = "Tempflags", Content = tempflags });

        var layout = new DockPanel { Margin = new Thickness(12), LastChildFill = true };
        DockPanel.SetDock(profile, Dock.Top);
        layout.Children.Add(profile);
        DockPanel.SetDock(filters, Dock.Top);
        layout.Children.Add(filters);
        layout.Children.Add(tabs);
        window = new MewWindow
        {
            Title = "Flag List",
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
        activeFlagListWindow = window;
        activeFlagListData = data;
        bool firstActivation = true;
        window.Activated += (_, _) =>
        {
            if (closing || editing)
                return;
            if (!ReferenceEquals(main.Data, data))
            {
                window.Close();
                return;
            }
            if (firstActivation)
            {
                firstActivation = false;
                return;
            }
            RefreshMetadata();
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
            FlagDescriptionMetadata.Changed -= RefreshMetadata;
            if (ReferenceEquals(activeFlagListWindow, window))
            {
                activeFlagListWindow = null;
                activeFlagListData = null;
            }
        };
        FlagDescriptionMetadata.Changed += RefreshMetadata;
        window.Show();
    }
}
