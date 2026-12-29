using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Data;
using System.Windows.Input;
using System.Windows.Threading;
using UndertaleModLib;
using UndertaleModLib.Models;
using static UndertaleModTool.SplitCodeNavigation;
using SecondaryTab = UndertaleModTool.SplitTabs<UndertaleModLib.UndertaleNamedResource, UndertaleModTool.TabContentState>.Entry;

namespace UndertaleModTool;

public partial class MainWindow
{
    private UndertaleCodeEditor split_editor;
    private UndertaleNamedResource split_resource;
    private UndertaleData split_data;
    private bool split_busy;
    private bool split_reconciling;
    private readonly SplitHistory<UndertaleNamedResource> empty_split_history = new();
    private SplitHistory<UndertaleNamedResource> split_history => split_tabs.find(split_resource)?.History ?? empty_split_history;
    private readonly SplitTabs<UndertaleNamedResource, TabContentState> split_tabs = new();
    private bool split_selecting_tab;
    private readonly List<(SecondaryTab Entry, int Index)> split_closed_tabs = new();
    private bool split_restore_pending;
    private bool split_history_active;
    private bool split_history_overriding;
    private bool split_history_updating;

    private void attach_split_history()
    {
        void activate(bool secondary)
        {
            if (split_history_active != secondary)
            {
                split_history_active = secondary;
                queue_room_elements();
            }
            refresh_split_history();
        }
        TabsGrid.AddHandler(UIElement.PreviewMouseDownEvent, new MouseButtonEventHandler((_, _) =>
        {
            split_restore_pending = false;
            activate(false);
        }), true);
        TabsGrid.AddHandler(UIElement.GotKeyboardFocusEvent, new KeyboardFocusChangedEventHandler((_, _) => activate(false)), true);
        SplitTabsGrid.AddHandler(UIElement.PreviewMouseDownEvent, new MouseButtonEventHandler((_, _) => activate(true)), true);
        SplitTabsGrid.AddHandler(UIElement.GotKeyboardFocusEvent, new KeyboardFocusChangedEventHandler((_, _) => activate(true)), true);
        SplitPrimaryScroll.AddHandler(UIElement.PreviewMouseDownEvent, new MouseButtonEventHandler((_, _) =>
        {
            split_restore_pending = false;
            activate(false);
        }), true);
        SplitPrimaryScroll.AddHandler(UIElement.GotKeyboardFocusEvent, new KeyboardFocusChangedEventHandler((_, _) => activate(false)), true);
        SplitRightHost.AddHandler(UIElement.PreviewMouseDownEvent, new MouseButtonEventHandler((_, _) => activate(true)), true);
        SplitRightHost.AddHandler(UIElement.GotKeyboardFocusEvent, new KeyboardFocusChangedEventHandler((_, _) => activate(true)), true);
        TabsGrid.AllowDrop = true;
        SplitTabsGrid.AllowDrop = true;
        TabsGrid.Background = System.Windows.Media.Brushes.Transparent;
        SplitTabsGrid.Background = System.Windows.Media.Brushes.Transparent;
        TabsGrid.Drop += TabStrip_Drop;
        SplitTabsGrid.Drop += TabStrip_Drop;
        BackButton.IsEnabledChanged += (_, _) => refresh_split_history();
        ForwardButton.IsEnabledChanged += (_, _) => refresh_split_history();
        attach_hold_menu(BackButton, () => create_navigation_history_menu(false));
        attach_hold_menu(ForwardButton, () => create_navigation_history_menu(true));
    }

    private static void attach_hold_menu(Button button, Func<ContextMenu> createMenu)
    {
        var timer = new DispatcherTimer(DispatcherPriority.Input, button.Dispatcher)
        {
            Interval = TimeSpan.FromMilliseconds(250)
        };
        button.PreviewMouseLeftButtonDown += (_, e) =>
        {
            timer.Stop();
            if (button.IsEnabled && e.ClickCount == 1)
                timer.Start();
        };
        button.PreviewMouseLeftButtonUp += (_, _) => timer.Stop();
        button.MouseLeave += (_, _) => timer.Stop();
        button.LostMouseCapture += (_, _) => timer.Stop();
        button.Unloaded += (_, _) => timer.Stop();
        button.IsEnabledChanged += (_, _) =>
        {
            if (!button.IsEnabled)
                timer.Stop();
        };
        timer.Tick += (_, _) =>
        {
            timer.Stop();
            if (!button.IsEnabled || !button.IsMouseOver || !button.IsPressed ||
                Mouse.LeftButton != MouseButtonState.Pressed)
                return;
            ContextMenu menu = createMenu();
            if (menu == null || menu.Items.Count == 0)
                return;
            button.ReleaseMouseCapture();
            menu.PlacementTarget = button;
            menu.Placement = PlacementMode.Bottom;
            menu.IsOpen = true;
        };
    }

    private ContextMenu create_navigation_history_menu(bool forward)
    {
        var tab = CurrentTab;
        if (tab == null)
            return null;
        var data = Data;
        var menu = new ContextMenuDark();
        int step = forward ? 1 : -1;

        void AddEntry(object resource, Action navigate)
        {
            string title = resource is UndertaleCode code
                ? GmlResourceNames.Display(code.Name?.Content, Settings.Instance.HideGmlPrefixes)
                : Tab.GetTitleForObject(resource);
            if (string.IsNullOrEmpty(title))
                title = resource?.ToString();
            if (string.IsNullOrEmpty(title))
                return;
            var item = new MenuItem { Header = new TextBlock { Text = title } };
            item.Click += (_, _) => navigate();
            menu.Items.Add(item);
        }

        if (secondary_history_active())
        {
            split_history.init(data);
            if (split_busy || split_reconciling || navigation_pending || IsSaving)
                return null;
            var primary = Selected;
            var secondary = split_resource;
            int origin = split_history.Position;
            for (int i = origin + step; i >= 0 && split_history.at(i) != null; i += step)
            {
                int target = i;
                var code = split_history.at(target);
                if (data == null || data.IndexOf(code, false) < 0 || same_resource(primary as UndertaleNamedResource, code) || same_resource(secondary, code))
                    continue;
                AddEntry(code, () =>
                {
                    if (ReferenceEquals(Data, data) && ReferenceEquals(CurrentTab, tab) &&
                        secondary_history_active() && ReferenceEquals(Selected, primary) && ReferenceEquals(split_resource, secondary) &&
                        split_history.Position == origin && !split_busy && !split_reconciling &&
                        !navigation_pending && !IsSaving && ReferenceEquals(split_history.at(target), code) &&
                        data != null && data.IndexOf(code, false) >= 0)
                        _ = set_secondary(code, target);
                });
            }
        }
        else
        {
            int origin = tab.HistoryPosition;
            for (int i = origin + step; i >= 0 && i < tab.History.Count; i += step)
            {
                int target = i;
                object resource = tab.History[target];
                AddEntry(resource, () => navigate_history_entry(tab, origin, target, resource, data));
            }
        }

        return menu.Items.Count == 0 ? null : menu;
    }

    private void navigate_history_entry(Tab tab, int origin, int target, object resource, UndertaleData data)
    {
        if (!ReferenceEquals(Data, data) || !ReferenceEquals(CurrentTab, tab) || !Tabs.Contains(tab) ||
            secondary_history_active() || tab.HistoryPosition != origin || target < 0 || target >= tab.History.Count ||
            target == origin || !ReferenceEquals(tab.History[target], resource) ||
            defer_navigation(() => navigate_history_entry(tab, origin, target, resource, data)))
            return;
        tab.HistoryPosition = target;
        tab.CurrentObject = resource;
        UpdateObjectLabel(resource);
    }

    private bool secondary_history_active() => split_history_active && split_resource != null &&
        SplitRightHost.IsVisible && ReferenceEquals(split_data, Data) && Selected != null;

    private int split_history_target(bool forward) => split_busy || split_reconciling || IsSaving ? -1 :
        split_history.target(Data, Selected as UndertaleNamedResource, split_resource, forward);

    private void refresh_split_history()
    {
        if (split_history_updating || BackButton == null || ForwardButton == null)
            return;
        bool active = secondary_history_active();
        if (!active && !split_history_overriding)
            return;
        split_history_updating = true;
        try
        {
            var tab = CurrentTab;
            BackButton.SetCurrentValue(UIElement.IsEnabledProperty, active ? split_history_target(false) >= 0 : tab != null && tab.HistoryPosition > 0);
            ForwardButton.SetCurrentValue(UIElement.IsEnabledProperty, active ? split_history_target(true) >= 0 : tab != null && tab.HistoryPosition < tab.History.Count - 1);
            split_history_overriding = active;
            UpdateObjectLabel(ActiveEditorResource);
        }
        finally
        {
            split_history_updating = false;
        }
    }

    private bool open_split_history(bool forward)
    {
        if (!secondary_history_active())
            return false;
        int position = split_history_target(forward);
        if (position >= 0)
            _ = set_secondary(split_history.at(position), position);
        return true;
    }

    internal object ActiveEditorResource => secondary_history_active() ? split_resource : Selected;

    internal UndertaleRoomEditor get_resolve_preview_room_editor() =>
        active_resolve?.is_room == true ? active_resolve.preview_room_editor : null;

    internal UndertaleRoomEditor get_active_room_editor(UndertaleRoomEditor initializing = null)
    {
        if (active_resolve?.is_room == true && active_resolve.room_preview_active && active_resolve.preview_room_editor != null)
        {
            var preview = active_resolve.preview_room_editor;
            if (initializing != null)
                return ReferenceEquals(preview, initializing) ? initializing : null;
            return preview.IsLoaded && preview.IsVisible ? preview : null;
        }
        bool secondary = secondary_history_active();
        if ((!secondary && RoomRendererEnabled) || ActiveEditorResource is not UndertaleRoom room ||
            Data?.Rooms?.Contains(room) != true)
            return null;
        var host = secondary ? SplitResourceEditor : DataEditor;
        var editor = FindVisualChild<UndertaleRoomEditor>(host);
        if (initializing != null)
            return ReferenceEquals(editor, initializing) && ReferenceEquals(initializing.DataContext, room) ? initializing : null;
        return editor?.IsLoaded == true && editor.IsVisible && ReferenceEquals(editor.DataContext, room) ? editor : null;
    }

    private void set_split_visible(bool visible)
    {
        bool wasSplit = SplitRightHost.Visibility == Visibility.Visible;
        SplitLeftColumn.MinWidth = visible ? 180 : 0;
        SplitDividerColumn.Width = new GridLength(visible ? 5 : 0);
        SplitRightColumn.MinWidth = visible ? 180 : 0;
        if (!visible)
        {
            SplitLeftColumn.Width = new GridLength(1, GridUnitType.Star);
            SplitRightColumn.Width = new GridLength(0);
        }
        else if (!wasSplit)
        {
            SplitLeftColumn.Width = new GridLength(1, GridUnitType.Star);
            SplitRightColumn.Width = new GridLength(1, GridUnitType.Star);
        }
        SplitDivider.Visibility = visible ? Visibility.Visible : Visibility.Collapsed;
        SplitRightHost.Visibility = visible ? Visibility.Visible : Visibility.Collapsed;
        SplitTabsGrid.Visibility = visible ? Visibility.Visible : Visibility.Collapsed;
        UpdateObjectLabel(ActiveEditorResource);
        refresh_split_history();
        queue_room_elements();
    }

    private void split_tabs_scroll(object sender, MouseWheelEventArgs args)
    {
        ScrollTabs(args.Delta < 0 ? ScrollDirection.Right : ScrollDirection.Left, SplitTabScroll, SplitTabBar);
        args.Handled = true;
    }

    private void sync_split_tabs()
    {
        if (SplitTabBar == null)
            return;
        split_selecting_tab = true;
        try
        {
            var active = split_tabs.find(split_resource);
            foreach (var item in SplitTabBar.Items.OfType<TabItem>().ToArray())
                if (item.Tag is SecondaryTab entry && !split_tabs.Entries.Contains(entry))
                    SplitTabBar.Items.Remove(item);
            foreach (var entry in split_tabs.Entries)
            {
                if (SplitTabBar.Items.OfType<TabItem>().Any(item => ReferenceEquals(item.Tag, entry)))
                    continue;
                var item = new TabItem { Tag = entry, MinHeight = 24, Margin = new Thickness(0), AllowDrop = true };
                item.MouseUp += TabItem_MouseUp;
                item.PreviewMouseMove += TabItem_PreviewMouseMove;
                item.Drop += TabItem_Drop;
                var menu = new ContextMenuDark { DataContext = entry };
                var close_item = new MenuItem { Header = "Close", InputGestureText = "Ctrl+W", DataContext = entry };
                close_item.Click += CloseTabMenuItem_Click;
                menu.Items.Add(close_item);
                var close_others = new MenuItem { Header = "Close other tabs", DataContext = entry };
                close_others.Click += CloseOtherTabsMenuItem_Click;
                menu.Items.Add(close_others);
                var close_all = new MenuItem { Header = "Close all tabs", InputGestureText = "Ctrl+Shift+W" };
                close_all.Click += async (_, _) => await close_secondary_tab(null, all: true);
                menu.Items.Add(close_all);
                menu.Opened += (_, _) => close_others.IsEnabled = split_tabs.Entries.Count > 1;
                item.ContextMenu = menu;
                item.Template = (ControlTemplate)FindResource("MewMewEditorTab");
                item.SetResourceReference(Control.PaddingProperty, "MewMew.EditorTab.HeaderPadding");
                var header = new StackPanel { Orientation = Orientation.Horizontal };
                var title = new TextBlock { TextTrimming = TextTrimming.CharacterEllipsis, VerticalAlignment = VerticalAlignment.Center };
                title.SetBinding(TextBlock.TextProperty, GmlDisplayNameConverter.GmlNameBinding(new Binding("Name.Content") { Source = entry.Resource }));
                header.Children.Add(title);
                var close = new ButtonDark
                {
                    Width = 16, Height = 16, MinHeight = 0, Padding = new Thickness(0), BorderThickness = new Thickness(0),
                    Margin = new Thickness(8, 0, 0, 0), VerticalAlignment = VerticalAlignment.Center, Focusable = false,
                    Background = System.Windows.Media.Brushes.Transparent, ToolTip = "Close tab",
                    Template = (ControlTemplate)FindResource("MewMewEditorTabClose")
                };
                close.Click += async (_, e) => { e.Handled = true; await close_secondary_tab(entry); };
                header.Children.Add(close);
                item.Header = header;
                SplitTabBar.Items.Add(item);
            }
            for (int i = 0; i < split_tabs.Entries.Count; i++)
            {
                var item = SplitTabBar.Items.OfType<TabItem>().First(item => ReferenceEquals(item.Tag, split_tabs.Entries[i]));
                if (SplitTabBar.Items.IndexOf(item) != i)
                {
                    SplitTabBar.Items.Remove(item);
                    SplitTabBar.Items.Insert(i, item);
                }
            }
            SplitTabBar.SelectedItem = SplitTabBar.Items.OfType<TabItem>().FirstOrDefault(item => ReferenceEquals(item.Tag, active));
            (SplitTabBar.SelectedItem as TabItem)?.BringIntoView();
        }
        finally
        {
            split_selecting_tab = false;
        }
    }

    private async void split_tab_selected(object sender, SelectionChangedEventArgs args)
    {
        if (split_selecting_tab || !ReferenceEquals(args.OriginalSource, SplitTabBar) ||
            SplitTabBar.SelectedItem is not TabItem { Tag: SecondaryTab requested })
            return;
        if (same_resource(split_resource, requested.Resource))
            return;
        sync_split_tabs();
        if (!split_busy && !navigation_pending && !IsSaving)
            await set_secondary(requested.Resource, restore_mode: true);
        sync_split_tabs();
    }

    private async Task close_secondary_tab(SecondaryTab entry, bool others = false, bool all = false)
    {
        if (split_busy || navigation_pending || IsSaving || (!all && !split_tabs.Entries.Contains(entry)))
            return;
        var data = Data;
        var primary = Selected;
        var tab = CurrentTab;
        SecondaryTab next = null;
        split_busy = true;
        try
        {
            if (await SaveCodeChanges() == SaveResult.Error || !ReferenceEquals(Data, data) ||
                !ReferenceEquals(Selected, primary) || !ReferenceEquals(CurrentTab, tab) ||
                (!all && !split_tabs.Entries.Contains(entry)))
                return;
            var active = split_tabs.find(split_resource);
            var closing = split_tabs.Entries.Where(candidate => all || (others ? !ReferenceEquals(candidate, entry) : ReferenceEquals(candidate, entry))).ToArray();
            if (closing.Length == 0)
                return;
            if (active != null && closing.Contains(active))
            {
                if (FindVisualChild<UndertaleSpriteEditor>(SplitResourceEditor)?.frame_view is NativeSpriteFrameView frames &&
                    !frames.load_sprite(leaving: true))
                    return;
                if (split_editor != null && active.Resource is UndertaleCode activeCode)
                    active.State = split_editor.capture_split_tab_state(activeCode);
                else
                {
                    var state = active.State;
                    Tab.SaveTabContentState(SplitResourceEditor, ref state, true);
                    active.State = state;
                }
            }
            if (all)
                split_closed_tabs.Clear();
            else
            {
                for (int i = split_tabs.Entries.Count - 1; i >= 0; i--)
                {
                    var candidate = split_tabs.Entries[i];
                    if (closing.Contains(candidate))
                        split_closed_tabs.Add((candidate, i));
                }
            }
            foreach (var candidate in closing)
            {
                var neighbor = split_tabs.remove(candidate);
                if (ReferenceEquals(candidate, active))
                    next = neighbor;
            }
            if (split_tabs.Entries.Count == 0)
            {
                reset_split();
                split_restore_pending = !all && split_closed_tabs.Count != 0;
                return;
            }
            if (active != null && closing.Contains(active))
            {
                clear_split_secondary();
                if (others)
                    next = entry;
            }
            else if (others && !ReferenceEquals(active, entry))
                next = entry;
            else
                next = null;
            sync_split_tabs();
        }
        finally
        {
            split_busy = false;
            refresh_split_history();
        }
        if (next != null && split_tabs.Entries.Contains(next))
            await set_secondary(next.Resource, restore_mode: true);
    }

    private void reset_split_ratio(object sender, MouseButtonEventArgs args)
    {
        if (args.ChangedButton != MouseButton.Left)
            return;
        SplitLeftColumn.Width = new GridLength(1, GridUnitType.Star);
        SplitRightColumn.Width = new GridLength(1, GridUnitType.Star);
        args.Handled = true;
    }

    private bool capture_split()
    {
        var active = split_tabs.find(split_resource);
        if (active == null)
            return true;
        try
        {
            if (FindVisualChild<UndertaleSpriteEditor>(SplitResourceEditor)?.frame_view is NativeSpriteFrameView frames &&
                !frames.load_sprite(leaving: true))
                return false;
            if (split_editor != null && active.Resource is UndertaleCode code)
                active.State = split_editor.capture_split_tab_state(code);
            else
            {
                var state = active.State;
                Tab.SaveTabContentState(SplitResourceEditor, ref state, true);
                active.State = state;
            }
            return true;
        }
        catch (Exception error)
        {
            error_log.Report(nameof(capture_split) + ": ", error, showInOutput: true);
            return false;
        }
    }

    private void clear_split_secondary(bool resume = true)
    {
        bool resumePrimary = split_editor != null && same_resource(Selected as UndertaleCode, split_editor.DataContext as UndertaleCode);
        if (split_editor != null)
        {
            var editor = split_editor;
            split_editor = null;
            SplitRightEditorHost.Content = null;
            editor.detach_split_secondary();
            unregister_code_editor(editor);
        }
        SplitResourceEditor.Content = null;
        SplitResourceEditor.ContentTemplate = null;
        SplitResourceScroll.Visibility = Visibility.Collapsed;
        SplitRightEditorHost.Visibility = Visibility.Visible;
        split_resource = null;
        UpdateObjectLabel(Selected);
        sync_split_tabs();
        SplitPrimaryScroll.IsEnabled = true;
        SplitPrimaryScroll.Visibility = Visibility.Visible;
        if (resume && resumePrimary && FindVisualChild<UndertaleCodeEditor>(DataEditor) is UndertaleCodeEditor primary &&
            ReferenceEquals(primary.DataContext, Selected))
            primary.resume_split_primary();
        refresh_split_history();
        queue_room_elements();
    }

    private void reset_split(bool resume = true)
    {
        split_tabs.clear();
        if (!resume)
            split_closed_tabs.Clear();
        split_restore_pending = false;
        clear_split_secondary(resume);
        split_data = null;
        empty_split_history.clear();
        split_history_active = false;
        set_split_visible(false);
    }

    internal bool split_primary_blocked(UndertaleCodeEditor editor, UndertaleCode code) =>
        split_editor != null && !ReferenceEquals(editor, split_editor) && same_resource(code, split_editor.DataContext as UndertaleCode);

    private async void sync_split_primary()
    {
        refresh_split_history();
        if (split_reconciling)
            return;
        var editor = split_editor;
        var primary = Selected;
        var data = Data;
        var resource = split_resource;
        var active = split_tabs.find(resource);
        if (split_busy || IsSaving)
        {
            if (resource != null && same_resource(primary as UndertaleNamedResource, resource))
            {
                SplitPrimaryScroll.IsEnabled = false;
                SplitPrimaryScroll.Visibility = Visibility.Collapsed;
            }
            return;
        }
        foreach (var entry in split_tabs.Entries.ToArray())
            if (!ReferenceEquals(entry, active) && (same_resource(primary as UndertaleNamedResource, entry.Resource) || data == null || data.IndexOf(entry.Resource, false) < 0))
                split_tabs.remove(entry);
        sync_split_tabs();
        if (resource == null)
            return;
        if (!same_resource(primary as UndertaleNamedResource, resource) && data != null && data.IndexOf(resource, false) >= 0)
        {
            SplitPrimaryScroll.IsEnabled = true;
            SplitPrimaryScroll.Visibility = Visibility.Visible;
            return;
        }
        SplitPrimaryScroll.IsEnabled = false;
        SplitPrimaryScroll.Visibility = Visibility.Collapsed;
        SecondaryTab next = null;
        split_reconciling = true;
        split_busy = true;
        try
        {
            if ((editor != null && (editor.DecompiledChanged || editor.DisassemblyChanged || editor.has_pending_work) &&
                await SaveCodeChanges() == SaveResult.Error) || !ReferenceEquals(split_resource, resource) ||
                !ReferenceEquals(Data, data))
                return;
            if (FindVisualChild<UndertaleSpriteEditor>(SplitResourceEditor)?.frame_view is NativeSpriteFrameView frames &&
                !frames.load_sprite(leaving: true))
                return;
            next = split_tabs.remove(active);
            if (split_tabs.Entries.Count == 0)
                reset_split();
            else
                clear_split_secondary();
        }
        finally
        {
            split_reconciling = false;
            split_busy = false;
            refresh_split_history();
        }
        if (next != null)
        {
            await Dispatcher.InvokeAsync(() => { }, DispatcherPriority.Background);
            if (ReferenceEquals(Data, data) && split_resource == null && split_tabs.Entries.Contains(next))
                await set_secondary(next.Resource, restore_mode: true);
        }
    }

    internal void open_asset_in_active_pane(object resource, bool isNewTab = false, bool replace_in_split = false)
    {
        if (active_resolve != null && !resolve_navigating)
            return;
        if (Data == null)
        {
            OpenInTab(resource, isNewTab);
            return;
        }
        _ = open_reference(Data, null, resource, isNewTab, secondary: secondary_history_active(),
            replace_in_split: replace_in_split);
    }

    internal async Task<bool> open_reference(UndertaleData data, UndertaleCodeEditor source, object resource, bool new_tab,
        bool respect_inspector = false, bool? secondary = null, bool replace_in_split = false)
    {
        if (data == null || resource == null || (active_resolve != null && !resolve_navigating))
            return false;
        var origin = source?.DataContext;
        bool in_split = secondary ?? (source != null &&
            (source.split_secondary || source.IsDescendantOf(SplitRightHost)));
        var origin_tab = CurrentTab;
        var origin_split = split_resource;
        bool current() => ReferenceEquals(Data, data) && ReferenceEquals(CurrentTab, origin_tab) &&
            ReferenceEquals(split_resource, origin_split) &&
            (source == null || source.IsLoaded && ReferenceEquals(source.DataContext, origin));
        if (!await finish_compile(data, current))
            return false;
        if (respect_inspector && show_code_in_inspector(resource))
            return true;
        var code = resource is UndertaleCode direct ? direct :
            (source != null || in_split) && resource is (UndertaleScript or UndertaleFunction) ? preview_code(data, resource) : null;
        object target = code ?? resource;
        if (target is UndertaleCode requested_code && data.Code?.Contains(requested_code.ParentEntry ?? requested_code) != true)
            return false;
        if (in_split && SplitRightHost.IsVisible && ReferenceEquals(split_data, data))
        {
            var root = code?.ParentEntry ?? code;
            var requested = (UndertaleNamedResource)root ?? target as UndertaleNamedResource;
            if (requested != null && data.IndexOf(requested, false) >= 0 && (root != null || HasEditorForAsset(requested)))
            {
                var existing = Tabs.FirstOrDefault(tab => same_resource(tab.CurrentObject as UndertaleNamedResource, requested));
                if (existing != null)
                {
                    int index = Tabs.IndexOf(existing);
                    CurrentTabIndex = index;
                    TabController.SetCurrentValue(TabControl.SelectedIndexProperty, index);
                    split_history_active = false;
                    refresh_split_history();
                    if (code?.ParentEntry != null)
                        _ = position_child_code(data, existing, code, ++child_navigation_generation);
                    else if (FindVisualChild<UndertaleCodeEditor>(DataEditor) is UndertaleCodeEditor existing_editor)
                    {
                        if (existing_editor.DisassemblyTab.IsSelected)
                            existing_editor.DisassemblyEditor.Focus();
                        else
                            existing_editor.DecompiledEditor.Focus();
                    }
                    else
                        SplitPrimaryScroll.Focus();
                    return true;
                }
                bool replace = replace_in_split || !new_tab;
                if (code != null)
                {
                    bool opened = await navigate_split_resource(data, code, replace: replace);
                    if (opened)
                        AssetCollections.RecordRecent(root);
                    return opened;
                }
                return await set_secondary(requested, replace: replace);
            }
        }
        if (!in_split && SplitRightHost.IsVisible && ReferenceEquals(split_data, data))
        {
            var other_code = code ?? asset_open_code(resource);
            var requested = (UndertaleNamedResource)(other_code?.ParentEntry ?? other_code) ?? target as UndertaleNamedResource;
            if (split_tabs.find(requested) is SecondaryTab existing)
            {
                if (other_code?.ParentEntry != null)
                    return await navigate_split_resource(data, other_code);
                return await set_secondary(existing.Resource, restore_mode: true);
            }
        }
        OpenInTab(target, new_tab);
        return true;
    }

    internal async Task<bool> set_secondary(UndertaleNamedResource resource, int history_position = -1, bool restore_mode = false, SecondaryTab restored = null, int restore_index = -1, bool replace = false, bool activate = true)
    {
        if (active_resolve != null && !resolve_navigating)
            return false;
        if (resource is UndertaleCode requestedCode)
            resource = requestedCode.ParentEntry ?? requestedCode;
        var code = resource as UndertaleCode;
        var data = Data;
        var tab = CurrentTab;
        var primary = Selected;
        if (split_busy || navigation_pending || IsSaving || primary == null || resource == null || data == null ||
            data.IndexOf(resource, false) < 0 || same_resource(primary as UndertaleNamedResource, resource) ||
            (code == null && !HasEditorForAsset(resource)))
            return false;
        var departing = split_tabs.find(split_resource);
        var history = departing?.History;
        if (history_position >= 0 && (history == null || !ReferenceEquals(history.at(history_position), resource)))
            return false;
        bool current() => ReferenceEquals(Data, data) && ReferenceEquals(CurrentTab, tab) && ReferenceEquals(Selected, primary) &&
            !same_resource(Selected as UndertaleNamedResource, resource) && data.IndexOf(resource, false) >= 0;
        split_busy = true;
        refresh_split_history();
        try
        {
            if (await SaveCodeChanges() == SaveResult.Error || !current())
                return false;
            if (code == null && same_resource(split_resource, resource) && restored == null)
            {
                departing?.History.record(data, resource, history_position);
                split_history_active = activate;
                if (activate)
                    SplitResourceScroll.Focus();
                return true;
            }
            if (FindVisualChild<UndertaleSpriteEditor>(SplitResourceEditor)?.frame_view is NativeSpriteFrameView frames &&
                !frames.load_sprite(leaving: true))
                return false;
            if (!current())
                return false;
            if (split_tabs.find(split_resource) is SecondaryTab previous)
            {
                if (split_editor != null && previous.Resource is UndertaleCode previousCode)
                    previous.State = split_editor.capture_split_tab_state(previousCode);
                else
                {
                    var state = previous.State;
                    Tab.SaveTabContentState(SplitResourceEditor, ref state, true);
                    previous.State = state;
                }
            }
            if (code == null || split_editor == null)
                clear_split_secondary();
            split_data = data;
            split_resource = resource;
            set_split_visible(true);
            var entry = restored != null ? split_tabs.open(restored, restore_index) :
                (replace || history_position >= 0) && departing != null ? split_tabs.replace(departing, resource) : split_tabs.open(resource);
            entry.History.init(data);
            entry.History.record(data, resource, ReferenceEquals(entry.History, history) ? history_position : -1);
            split_restore_pending = false;
            if (code == null)
            {
                SplitRightEditorHost.Visibility = Visibility.Collapsed;
                SplitResourceEditor.ContentTemplate = (DataTemplate)DataEditor.Resources[new DataTemplateKey(resource.GetType())];
                SplitResourceEditor.Content = resource;
                SplitResourceScroll.Visibility = Visibility.Visible;
                sync_split_tabs();
                await Dispatcher.InvokeAsync(() => { }, DispatcherPriority.ContextIdle);
                if (!current() || !ReferenceEquals(split_resource, resource))
                    return false;
                var state = entry.State;
                Tab.RestoreTabContentState(SplitResourceEditor, ref state);
                entry.State = state;
                AssetCollections.RecordRecent(resource);
                split_history_active = activate;
                if (activate)
                    SplitResourceScroll.Focus();
                return true;
            }
            if (split_editor == null)
            {
                split_editor = new UndertaleCodeEditor { DataContext = null, split_secondary = true };
                if (split_editor.Content is Grid metadataGrid && metadataGrid.ColumnDefinitions.Count == 2)
                {
                    metadataGrid.SetBinding(FrameworkElement.MaxHeightProperty, new Binding(nameof(ActualHeight)) { Source = SplitRightGrid });
                    metadataGrid.ColumnDefinitions[0].Width = new GridLength(0.875, GridUnitType.Star);
                    metadataGrid.ColumnDefinitions[1].Width = new GridLength(3.125, GridUnitType.Star);
                }
                SplitRightEditorHost.Content = split_editor;
            }
            var editor = split_editor;
            if (!same_resource(editor.DataContext as UndertaleCode, code))
                editor.DataContext = code;
            editor.CodeModeTabs.SelectedItem = editor.DecompiledTab;
            sync_split_tabs();
            await Dispatcher.InvokeAsync(() => { }, DispatcherPriority.ContextIdle);
            if (!current() || !ReferenceEquals(split_editor, editor))
                return false;
            await editor.pending_decompile;
            if (!current() || !ReferenceEquals(split_editor, editor) || !ReferenceEquals(editor.CurrentDecompiled, code))
                return false;
            editor.restore_split_tab_state(entry.State as CodeTabState, restore_mode);
            split_history_active = activate;
            if (activate)
            {
                if (editor.DisassemblyTab.IsSelected)
                    editor.DisassemblyEditor.Focus();
                else
                    editor.DecompiledEditor.Focus();
            }
            return true;
        }
        catch (Exception error)
        {
            error_log.Report(nameof(set_secondary) + ": ", error);
            return false;
        }
        finally
        {
            split_busy = false;
            sync_split_primary();
            sync_split_tabs();
            refresh_split_history();
            queue_room_elements();
        }
    }

    internal async Task<bool> navigate_split_resource(UndertaleData data, UndertaleCode requested, Func<bool> can_navigate = null, Func<UndertaleCodeEditor, bool> arrived = null, bool replace = false)
    {
        var tab = CurrentTab;
        var primary = Selected;
        var target = requested?.ParentEntry ?? requested;
        if (target == null || data?.Code?.Contains(target) != true || primary == null || split_busy || navigation_pending || IsSaving)
            return false;
        bool current() => ReferenceEquals(Data, data) && ReferenceEquals(CurrentTab, tab) && ReferenceEquals(Selected, primary) &&
            data.Code.Contains(target) && (can_navigate == null || can_navigate());
        if (!current())
            return false;
        bool inPrimary = same_resource(primary as UndertaleCode, target);
        UndertaleCodeEditor editor;
        if (inPrimary)
        {
            if (!await finish_compile(data, current))
                return false;
            editor = FindVisualChild<UndertaleCodeEditor>(DataEditor);
        }
        else
        {
            if (!await set_secondary(target, replace: replace) || !current())
                return false;
            editor = split_editor;
        }
        if (editor == null || !ReferenceEquals(editor.DataContext, target))
            return false;
        editor.CodeModeTabs.SelectedItem = editor.DecompiledTab;
        await Dispatcher.InvokeAsync(() => { }, DispatcherPriority.ContextIdle);
        await editor.pending_decompile;
        if (!current() || !editor.get_live_feather_src(data, target, out string source))
            return false;
        if (requested.ParentEntry != null)
        {
            var declaration = child_declaration(source, requested);
            if (declaration == null)
                return false;
            editor.DecompiledEditor.CaretOffset = declaration.Offset;
            editor.DecompiledEditor.SelectionLength = 0;
            editor.DecompiledEditor.ScrollToLine(declaration.Line);
        }
        if (arrived != null && !arrived(editor))
            return false;
        editor.DecompiledEditor.Focus();
        return true;
    }

}
