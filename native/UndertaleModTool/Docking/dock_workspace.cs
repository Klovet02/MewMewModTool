using UndertaleModLib.Compiler;
using UndertaleModLib.Models;
using UndertaleModLib;
using MewMewDockCore;
using System;
using System.Collections.Generic;
using System.Linq;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Collections.Specialized;
using System.Windows.Data;
using System.Windows.Input;
using System.Windows.Interop;
using UndertaleModTool.Windows;
using System.Windows.Media;
using System.Windows.Threading;
using System.Diagnostics;
using System.IO;

namespace UndertaleModTool;

internal sealed class DockingWorkspace
{
    private sealed class Tool
    {
        internal string Id = "";
        internal string Title = "";
        internal TabControl View = null!;
        internal TextBlock? NativeTitle;
        internal Point DragStart;
        internal bool DragArmed;
        internal bool Dragging;
        internal Action? UnhookNativeTitle;
        internal readonly List<UIElement> ConcealedButtons = new();
    }

    private sealed class Placement
    {
        internal UIElement Element = null!;
        internal int Row, Column, RowSpan, ColumnSpan;
        internal Visibility Visibility;
        internal static Placement Capture(UIElement element) => new()
        {
            Element = element,
            Row = Grid.GetRow(element),
            Column = Grid.GetColumn(element),
            RowSpan = Grid.GetRowSpan(element),
            ColumnSpan = Grid.GetColumnSpan(element),
            Visibility = element.Visibility
        };
        internal void Restore(Grid parent)
        {
            Detach(Element);
            Grid.SetRow(Element, Row);
            Grid.SetColumn(Element, Column);
            Grid.SetRowSpan(Element, RowSpan);
            Grid.SetColumnSpan(Element, ColumnSpan);
            Element.Visibility = Visibility;
            parent.Children.Add(Element);
        }
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct NativePoint { internal int X; internal int Y; }

    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool GetCursorPos(out NativePoint point);

    private const string DragFormat = "MMMT.TestDockTool.v061";
    private readonly record struct DockPayload(string Id, bool IsGroup)
    {
        internal string Wire => (IsGroup ? "group:" : "tool:") + Id;
        internal static DockPayload? Parse(IDataObject data)
        {
            if (!data.GetDataPresent(DragFormat) || data.GetData(DragFormat) is not string text)
                return null;
            if (text.StartsWith("group:", StringComparison.Ordinal))
                return new DockPayload(text.Substring(6), true);
            if (text.StartsWith("tool:", StringComparison.Ordinal))
                return new DockPayload(text.Substring(5), false);
            return null;
        }
    }
    private readonly Grid originalGrid;
    private readonly FrameworkElement searchHost;
    private readonly FrameworkElement editorHost;
    private readonly TabControl assetTabs;
    private readonly TabControl inspectorTabs;
    private readonly TextBox nativeOutputBox;
    private readonly Grid nativeOutputParent;
    private readonly int nativeOutputIndex;
    private readonly Thickness nativeOutputMargin;
    private readonly double nativeOutputHeight;
    private readonly double nativeOutputMinHeight;
    private readonly HorizontalAlignment nativeOutputHorizontalAlignment;
    private readonly VerticalAlignment nativeOutputVerticalAlignment;
    private readonly List<MenuItem> insertedPanelsItems = new();
    private MenuItem? panelsMenu;
    private RoutedEventHandler? panelsMenuOpenedHandler;
    private INotifyCollectionChanged? observedAssetTabs;
    private NotifyCollectionChangedEventHandler? assetTabsChangedHandler;
    private readonly TreeView? nativeAssetTree;
    private ScrollViewer? nativeAssetScroller;
    private ScrollBar? nativeAssetHorizontalBar;
    private double preservedAssetHorizontalOffset;
    private bool restoringAssetHorizontal;
    private readonly GridSplitter assetSplitter;
    private readonly Dictionary<string, Tool> tools = new(StringComparer.Ordinal);
    private readonly Dictionary<string, FrameworkElement> groupVisuals = new(StringComparer.Ordinal);
    private readonly Dictionary<string, DockGroupShape> dockedGroupShapes = new(StringComparer.Ordinal);
    private sealed class SplitShell
    {
        internal Grid Grid = null!;
        internal DockSplitShape Shape = null!;
        internal GridSplitter Separator = null!;
        internal FrameworkElement First = null!;
        internal FrameworkElement Second = null!;
        internal Border? Wall;
    }
    private readonly Dictionary<DockSplit, SplitShell> splitShells = new(ReferenceEqualityComparer.Instance);
    private readonly Dictionary<string, FrameworkElement> standaloneShells = new(StringComparer.Ordinal);
    private readonly Dictionary<string, Window> floatingWindows = new(StringComparer.Ordinal);
    private readonly Dictionary<string, (string[] Tools, bool Collapsed)> floatingSnapshots = new(StringComparer.Ordinal);
    private readonly Dictionary<string, Rect> floatingGeometry = new(StringComparer.Ordinal);
    private readonly Dictionary<string, Action> groupActionUpdates = new(StringComparer.Ordinal);
    private Point? pendingFloatLocation;
    private readonly Dictionary<string, Point> pendingFloatingGroups = new(StringComparer.Ordinal);
    private readonly Dictionary<DockEdge, Border> wallVisuals = new();
    private Border? groupPreviewVisual;
    private readonly List<Placement> placements = new();
    private readonly List<(string GroupId, TabItem Tab)> transientTabItems = new();
    private readonly List<(GridLength width, double minWidth, double maxWidth)> oldColumns = new();
    private ContextMenu? oldAssetContextMenu;
    private readonly ControlTemplate? originalAssetTemplate;
    private readonly ControlTemplate? originalInspectorTemplate;
    private readonly ControlTemplate flattenedTabTemplate = MakeContentOnlyTemplate();
    private readonly Button? nativeBrowserAdd;
    private readonly Button[] nativeInspectorActions;
    private DockLayout model;
    private Grid editorSurface = null!;
    private Border editorSlot = null!;
    private Canvas editorLayer = null!;
    private Grid workspace = null!;
    private Grid contentHost = null!;
    private Canvas overlay = null!;
    private DockTarget? hovered;
    private string[] temporarily_hidden_docks;
    private string f12_layout_snapshot;
    private string[] f12_layout_tools;

    private void toggle_docks(object sender, KeyEventArgs e)
    {
        if (e.RoutedEvent == Keyboard.KeyDownEvent)
        {
            if (!Active || closing || e.Handled || e.IsRepeat || e.Key != Key.Escape ||
                Keyboard.Modifiers != ModifierKeys.None || search_view?.Busy != false ||
                search_window == null)
                return;
            var groups = model.Nodes().OfType<DockTabGroup>().Where(group =>
                !group.IsCollapsed && is_search_tool(group.SelectedTool) &&
                groupVisuals.TryGetValue(group.Id, out var visual) && visual.IsVisible).ToArray();
            if (groups.Length == 0)
                return;
            e.Handled = true;
            var window = search_window;
            Owner.Dispatcher.BeginInvoke(new Action(() =>
            {
                if (!Active || closing || !ReferenceEquals(search_window, window) || search_view?.Busy != false)
                    return;
                var live = groups.Where(group => model.Nodes().Contains(group) &&
                    !group.IsCollapsed && is_search_tool(group.SelectedTool) &&
                    groupVisuals.TryGetValue(group.Id, out var visual) && visual.IsVisible).ToArray();
                if (live.Length == 0)
                    return;
                bool restoreFocus = tools["search"].View.IsKeyboardFocusWithin ||
                    tools["results"].View.IsKeyboardFocusWithin;
                var branch = model.Nodes().OfType<DockSplit>().FirstOrDefault(split =>
                    split.First is DockTabGroup first && split.Second is DockTabGroup second &&
                    live.Contains(first) && live.Contains(second));
                bool changed = branch != null && model.SetCollapsed(branch, true);
                if (!changed)
                    foreach (var group in live)
                        changed |= model.SetCollapsed(group.Id, true);
                if (changed)
                {
                    Render();
                    if (restoreFocus)
                    {
                        var editor = MainWindow.FindVisualChildren<UndertaleCodeEditor>(editorSurface)
                            .FirstOrDefault(editor => editor.IsVisible && ReferenceEquals(editor.DataContext, Owner.ActiveEditorResource));
                        if (editor?.DisassemblyTab?.IsSelected == true)
                            editor.DisassemblyEditor.Focus();
                        else if (editor?.DecompiledTab?.IsSelected == true)
                            editor.DecompiledEditor.Focus();
                        else
                            Owner.Focus();
                    }
                }
            }), DispatcherPriority.Input);
            return;
        }
        if (!Active || e.Key != Key.F12 || Keyboard.Modifiers != ModifierKeys.None)
            return;
        e.Handled = true;
        if (e.IsRepeat)
            return;
        if (temporarily_hidden_docks != null)
            unfold_docks();
        else
            fold_docks();
    }

    internal bool fold_docks(bool include_inspector = true)
    {
        if (!Active || temporarily_hidden_docks != null)
            return false;
        FlushLayoutSave();
        var rects = new Dictionary<string, DockWindowBounds>(StringComparer.Ordinal);
        foreach (var (id, rectangle) in floatingGeometry)
            if (model.Floating.Any(g => g.Id == id))
                rects[id] = new DockWindowBounds(rectangle.Left, rectangle.Top, rectangle.Width, rectangle.Height);
        foreach (var (id, window) in floatingWindows)
            if (window.WindowState == WindowState.Normal && window.IsVisible && model.Floating.Any(g => g.Id == id))
                rects[id] = new DockWindowBounds(window.Left, window.Top, window.Width, window.Height);
        f12_layout_tools = model.known_tools().Where(model.has_tool_state).ToArray();
        f12_layout_snapshot = model.ExportLayoutJson(f12_layout_tools, rects);
        var toHide = new HashSet<string>(StringComparer.Ordinal);
        foreach (string anchor in include_inspector ? new[] { "assets", "inspector" } : new[] { "assets" })
        {
            var group = model.FindGroupForTool(anchor);
            if (group == null)
                continue;
            foreach (string toolId in group.Tools)
                toHide.Add(toolId);
        }
        temporarily_hidden_docks = toHide.ToArray();
        foreach (string id in temporarily_hidden_docks)
        {
            var group = model.FindGroupForTool(id);
            DockWindowBounds? bounds = null;
            if (group != null && floatingWindows.TryGetValue(group.Id, out var window))
                bounds = new DockWindowBounds(window.Left, window.Top, window.Width, window.Height);
            if (model.HideTool(id) && bounds is { } remembered)
                model.RememberHiddenFloatingBounds(new[] { id }, remembered);
        }
        Render();
        return true;
    }

    internal void unfold_docks()
    {
        if (temporarily_hidden_docks != null)
            restore_temporary_docks();
    }

    private void restore_temporary_docks()
    {
        var hidden = temporarily_hidden_docks;
        string snapshot = f12_layout_snapshot;
        string[] snapshotTools = f12_layout_tools;
        if (hidden == null)
            return;
        temporarily_hidden_docks = null;
        f12_layout_snapshot = null;
        f12_layout_tools = null;
        if (!string.IsNullOrEmpty(snapshot) && snapshotTools != null &&
            DockLayout.restore_layout_json(snapshot, snapshotTools, out var restored, out var bounds))
        {
            foreach (string id in model.known_tools())
                restored.RegisterTool(id);
            model = restored;
            floatingGeometry.Clear();
            foreach (var (id, rect) in bounds)
                floatingGeometry[id] = new Rect(rect.Left, rect.Top, rect.Width, rect.Height);
            Render();
            sync_visibility_settings();
            return;
        }
        foreach (string id in hidden)
            SetToolVisible(id, true);
    }

    internal async System.Threading.Tasks.Task find_usages(UndertaleData data, string pattern, string namePattern)
    {
        if (show_search(null, false) && search_view != null)
            await search_view.find_usages(data, pattern, namePattern);
    }

    private bool rendering;
    private bool renderScheduled;
    private bool closing;
    private readonly DispatcherTimer layoutSaveTimer;
    private bool rejectedExistingLayout;
    private bool closingSnapshotSaved;
    private static readonly string[] PersistentToolIds = { "assets", "inspector", "output", "elements", "localization", "held_colors", "room_tiles" };
    private static readonly string[] old_held_colors_tools = { "assets", "inspector", "output", "elements", "localization", "held_colors" };
    private static readonly string[] old_localization_tools = { "assets", "inspector", "output", "elements", "localization" };
    private static readonly string[] old_persistent_tools = { "assets", "inspector", "output", "elements" };
    private static readonly string[] old_search_tools = { "assets", "inspector", "output", "elements", "search", "results" };
    private static readonly string[] old_localization_search_tools = { "assets", "inspector", "output", "elements", "search", "results", "localization" };
    private static readonly string[] old_held_colors_search_tools = { "assets", "inspector", "output", "elements", "search", "results", "localization", "held_colors" };
    private static readonly string[] persistent_search_tools = { "assets", "inspector", "output", "elements", "search", "results", "localization", "held_colors", "room_tiles" };
    private static readonly string[] LegacyPersistentToolIds = { "assets", "inspector", "output" };
    private const double WallTargetSize = 63;

    private readonly Grid assetBrowserHost;
    private readonly Placement treePlacement;
    private readonly Placement searchPlacement;
    private readonly Thickness searchMargin;
    private readonly gm_dock_layout inspector;
    private SearchInCodeView? search_view;
    private SearchInCodeWindow search_window;
    private HwndSource search_source;
    private HwndSourceHook search_hook;
    private EventHandler search_closed;
    private readonly Grid search_results_host = new();
    private DockSplit search_expanded_bottom;
    private double search_previous_bottom_height;
    private bool search_restore_pending;
    private DockLayout pending_search_layout;
    private string pending_search_baseline;
    private Dictionary<string, DockWindowBounds> pending_search_bounds;

    private static bool is_search_tool(string id) => id is "search" or "results";
    internal bool has_docked_search => Active && search_view != null;
    private GameMakerRoomElementsView? room_elements;
    private bool room_elements_queued;
    private bool syncing_room_elements;
    private UndertaleRoom prepared_room;
    private UndertaleRoomEditor prepared_editor;
    private readonly Dictionary<UndertaleRoomEditor, (RowDefinition Row, GridLength Height, double Minimum, UIElement[] Controls, Visibility[] Visibility)> inactive_room_controls = new();

    internal void invalidate_room_preview() => inspector.invalidate_room_preview();

    internal void queue_room_elements(UndertaleRoomEditor initializing = null)
    {
        if (initializing != null)
        {
            if (Active && !syncing_room_elements &&
                initializing.DataContext is UndertaleRoom room && ReferenceEquals(Owner.get_active_room_editor(initializing), initializing) &&
                (!ReferenceEquals(prepared_editor, initializing) || !ReferenceEquals(prepared_room, room)))
                sync_room_elements(initializing);
            return;
        }
        if (!Active || room_elements_queued)
            return;
        room_elements_queued = true;
        Owner.Dispatcher.BeginInvoke(new Action(() =>
        {
            room_elements_queued = false;
            if (!Active)
                return;
            sync_room_elements();
        }), DispatcherPriority.Loaded);
    }

    private void room_selection_changed(object? sender, System.ComponentModel.PropertyChangedEventArgs args)
    {
        if (args.PropertyName is nameof(MainWindow.Selected) or nameof(MainWindow.Data))
            queue_room_elements();
    }

    private void clear_room_elements()
    {
        inspector.configure_room_elements(null);
        room_elements?.Dispose();
        room_elements = null;
        ((TabItem)tools["elements"].View.Items[0]).Content = null;
    }

    private void sync_room_elements(UndertaleRoomEditor initializing = null)
    {
        if (syncing_room_elements)
            return;
        syncing_room_elements = true;
        try
        {
            var editor = Owner.get_active_room_editor(initializing);
            var room = editor?.DataContext as UndertaleRoom;
            prepared_editor = editor;
            prepared_room = editor == null ? null : room;
            if (room_elements != null && !ReferenceEquals(room_elements.Editor, editor))
                clear_room_elements();
            var visibleRooms = new[]
            {
                MainWindow.FindVisualChild<UndertaleRoomEditor>(Owner.DataEditor),
                MainWindow.FindVisualChild<UndertaleRoomEditor>(Owner.SplitResourceEditor),
                Owner.get_resolve_preview_room_editor()
            }.Where(value => value?.IsVisible == true).Distinct().ToArray();
            foreach (var entry in inactive_room_controls.ToArray())
            {
                if (ReferenceEquals(entry.Key, editor) || !visibleRooms.Contains(entry.Key))
                {
                    entry.Value.Row.MinHeight = entry.Value.Minimum;
                    entry.Value.Row.Height = entry.Value.Height;
                    for (int i = 0; i < entry.Value.Controls.Length; i++)
                        entry.Value.Controls[i].Visibility = entry.Value.Visibility[i];
                    inactive_room_controls.Remove(entry.Key);
                }
            }
            inspector.activate_room_inspector(editor);
            foreach (var inactive in visibleRooms)
            {
                if (ReferenceEquals(inactive, editor) || inactive_room_controls.ContainsKey(inactive) ||
                    inactive.Content is not Grid root || root.RowDefinitions.Count < 2)
                    continue;
                var row = root.RowDefinitions[0];
                var controls = root.Children.Cast<UIElement>().Where(child => Grid.GetRow(child) <= 1).ToArray();
                inactive_room_controls.Add(inactive, (row, row.Height, row.MinHeight, controls, controls.Select(child => child.Visibility).ToArray()));
                row.MinHeight = 0;
                row.Height = new GridLength(0);
                foreach (var control in controls)
                    control.Visibility = Visibility.Collapsed;
            }
            if (room == null || !(room.Flags.HasFlag(UndertaleRoom.RoomEntryFlags.IsGMS2) || room.Flags.HasFlag(UndertaleRoom.RoomEntryFlags.IsGM2024_13)))
                editor = null;
            if (!ReferenceEquals(room_elements?.Editor, editor))
            {
                clear_room_elements();
                if (editor != null)
                    room_elements = new GameMakerRoomElementsView(editor);
            }
            if (room_elements == null)
            {
                if (HideRoomElementsTool())
                    Render();
                return;
            }
            var tab = (TabItem)tools["elements"].View.Items[0];
            room_elements.refresh();
            if (Settings.Instance.gm_embedded_elements)
            {
                tab.Content = null;
                inspector.configure_room_elements(room_elements);
                if (HideRoomElementsTool())
                    Render();
                return;
            }
            inspector.configure_room_elements(null);
            if (!ReferenceEquals(tab.Content, room_elements.Layout))
                tab.Content = room_elements.Layout;
            if (Settings.Instance.gm_room_elements && model.FindGroupForTool("elements") == null)
                SetToolVisible("elements", true);
            else if (!Settings.Instance.gm_room_elements && HideRoomElementsTool())
                Render();
        }
        finally
        {
            syncing_room_elements = false;
        }
    }
    private static string native_layout_path => Path.Combine(Settings.AppDataFolder, "DockingPreview-0.6.1", "layout-v1.json");
    private void QueueLayoutSave()
    {
        if (!Active || closing)
            return;
        layoutSaveTimer.Stop();
        layoutSaveTimer.Start();
    }

    private void SaveLayoutSnapshot()
    {
        if (!Active || temporarily_hidden_docks != null)
            return;
        try
        {
            if (rejectedExistingLayout)
            {
                if (!DockLayoutFileStore.archive_rejected(native_layout_path))
                {
                    Debug.WriteLine("Cannot archive rejected docking layout; refusing to overwrite it");
                    return;
                }
                rejectedExistingLayout = false;
            }
            var rectangles = new Dictionary<string, DockWindowBounds>(StringComparer.Ordinal);
            foreach (var (id, rectangle) in floatingGeometry)
                if (model.Floating.Any(group => group.Id == id))
                    rectangles[id] = new DockWindowBounds(
                        rectangle.Left, rectangle.Top, rectangle.Width, rectangle.Height);
            foreach (var (id, window) in floatingWindows)
                if (window.WindowState == WindowState.Normal && window.IsVisible &&
                    model.Floating.Any(group => group.Id == id))
                    rectangles[id] = new DockWindowBounds(
                        window.Left, window.Top, window.Width, window.Height);
            string json;
            if (search_restore_pending && pending_search_layout != null &&
                model.ExportLayoutJson(PersistentToolIds) == pending_search_baseline)
            {
                foreach (var entry in pending_search_bounds)
                    rectangles.TryAdd(entry.Key, entry.Value);
                json = pending_search_layout.ExportLayoutJson(persistent_search_tools, rectangles);
            }
            else
                json = model.ExportLayoutJson(search_view != null || search_restore_pending
                    ? persistent_search_tools : PersistentToolIds, rectangles);
            if (!DockLayoutFileStore.write_layout(native_layout_path, json))
                Debug.WriteLine("Cannot save preview docking layout (file left unchanged)");
        }
        catch (Exception ex)
        {
            Debug.WriteLine("Save preview docking layout: " + ex);
        }
    }

    private void FlushLayoutSave()
    {
        layoutSaveTimer.Stop();
        SaveLayoutSnapshot();
    }

    private void OnOwnerClosing(object? sender, System.ComponentModel.CancelEventArgs e)
    {
        restore_temporary_docks();
        FlushLayoutSave();
        closingSnapshotSaved = true;
    }

    private bool load_saved_layout()
    {
        string path = File.Exists(native_layout_path) ? native_layout_path : DockLayoutFileStore.PreviewLayoutPath;
        bool migrated = false;
        bool saved_search = DockLayoutFileStore.read_layout(path, persistent_search_tools, out var loaded, out var rectangles);
        if (!saved_search && !DockLayoutFileStore.read_layout(path, PersistentToolIds, out loaded, out rectangles))
        {
            saved_search = DockLayoutFileStore.read_layout(path, old_held_colors_search_tools, out loaded, out rectangles);
            if (!saved_search && !DockLayoutFileStore.read_layout(path, old_held_colors_tools, out loaded, out rectangles))
            {
                saved_search = DockLayoutFileStore.read_layout(path, old_localization_search_tools, out loaded, out rectangles);
                if (!saved_search && !DockLayoutFileStore.read_layout(path, old_localization_tools, out loaded, out rectangles))
                {
                    saved_search = DockLayoutFileStore.read_layout(path, old_search_tools, out loaded, out rectangles);
                    if (!saved_search && !DockLayoutFileStore.read_layout(path, old_persistent_tools, out loaded, out rectangles))
                    {
                        if (!DockLayoutFileStore.read_layout(path, LegacyPersistentToolIds, out loaded, out rectangles))
                        {
                            rejectedExistingLayout = File.Exists(native_layout_path);
                            return false;
                        }
                        migrated = true;
                    }
                }
            }
        }
        if (migrated)
            loaded.RegisterTool("elements");
        loaded.RegisterTool("search");
        loaded.RegisterTool("results");
        model = loaded;
        if (model.RegisterTool("localization"))
            seed_localization();
        else if (model.FindGroupForTool("localization") is { } localization_group)
        {
            bool floating = model.Floating.Contains(localization_group);
            model.HideTool("localization");
            if (floating && rectangles.TryGetValue(localization_group.Id, out var bounds))
                model.RememberHiddenFloatingBounds(new[] { "localization" }, bounds);
        }
        if (model.RegisterTool("held_colors"))
            seed_held_colors();
        else if (Settings.Instance?.show_held_colors != true)
            hide_held_colors(rectangles);
        if (model.RegisterTool("room_tiles"))
            seed_room_tiles();
        floatingGeometry.Clear();
        foreach (var (id, rect) in rectangles)
            floatingGeometry[id] = new Rect(rect.Left, rect.Top, rect.Width, rect.Height);
        if (migrated)
            SeedHiddenRoomElementsTool();
        else
            HideRoomElementsTool();

        if (saved_search)
        {
            search_restore_pending = true;
            if (model.FindGroupForTool("search") != null && model.FindGroupForTool("results") != null &&
                DockLayout.restore_layout_json(model.ExportLayoutJson(persistent_search_tools, rectangles),
                    persistent_search_tools, out var full_layout, out var full_bounds))
            {
                pending_search_layout = full_layout;
                pending_search_bounds = full_bounds;
            }
            foreach (string id in new[] { "results", "search" })
            {
                var group = model.FindGroupForTool(id);
                if (group == null)
                    continue;
                bool floating = model.Floating.Contains(group);
                model.HideTool(id);
                if (floating && rectangles.TryGetValue(group.Id, out var bounds))
                    model.RememberHiddenFloatingBounds(new[] { id }, bounds);
            }
            pending_search_baseline = model.ExportLayoutJson(PersistentToolIds);
        }
        return true;
    }

    private readonly record struct DockTarget(string TargetId, DockEdge Edge, Rect Bounds,
        bool BesideEditor = false);

    internal MainWindow Owner { get; }
    internal bool Active { get; private set; }
    internal DockingWorkspace(MainWindow owner)
    {
        Owner = owner;
        layoutSaveTimer = new DispatcherTimer(DispatcherPriority.Background, Owner.Dispatcher)
        {
            Interval = TimeSpan.FromMilliseconds(850)
        };
        layoutSaveTimer.Tick += (_, _) =>
        {
            layoutSaveTimer.Stop();
            SaveLayoutSnapshot();
        };
        originalGrid = owner.DockLayoutGrid;
        searchHost = owner.DockSearchHost;
        editorHost = owner.DockEditorHost;
        assetSplitter = owner.DockAssetSplitter;
        nativeAssetTree = owner.MainTree;
        treePlacement = Placement.Capture(nativeAssetTree);
        searchPlacement = Placement.Capture(owner.SearchBox);
        searchMargin = owner.SearchBox.Margin;
        nativeOutputBox = owner.CommandBox;
        nativeOutputParent = (Grid)nativeOutputBox.Parent;
        nativeOutputIndex = nativeOutputParent.Children.IndexOf(nativeOutputBox);
        nativeOutputMargin = nativeOutputBox.Margin;
        nativeOutputHeight = nativeOutputBox.Height;
        nativeOutputMinHeight = nativeOutputBox.MinHeight;
        nativeOutputHorizontalAlignment = nativeOutputBox.HorizontalAlignment;
        nativeOutputVerticalAlignment = nativeOutputBox.VerticalAlignment;

        assetBrowserHost = new Grid();
        assetBrowserHost.SetResourceReference(Panel.BackgroundProperty, SystemColors.WindowBrushKey);
        assetBrowserHost.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        assetBrowserHost.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });
        assetTabs = gm_dock_layout.CreateDockTabs("Asset Browser", assetBrowserHost, () => SetToolVisible("assets", false));
        AssetBrowserNavigationTabs.Install(owner, assetTabs, assetBrowserHost, owner.SearchBox, nativeAssetTree,
            offset => preservedAssetHorizontalOffset = offset);
        inspector = new gm_dock_layout(owner);
        inspectorTabs = gm_dock_layout.CreateDockTabs("Inspector", inspector.Body, () => SetToolVisible("inspector", false));
        inspector.configure_pin_buttons(inspectorTabs);
        originalAssetTemplate = assetTabs.Template;
        originalInspectorTemplate = inspectorTabs.Template;
        nativeBrowserAdd = FindNativeButtons(assetTabs).FirstOrDefault(b => string.Equals(b.Content?.ToString(), "+", StringComparison.Ordinal));
        nativeInspectorActions = FindNativeButtons(inspectorTabs)
            .Where(b => !string.Equals(b.Content?.ToString(), "×", StringComparison.Ordinal)).ToArray();
        RegisterTool("assets", "Assets", assetTabs);
        RegisterTool("inspector", "Inspector", inspectorTabs);
        RegisterTool("output", "Output", CreateAuxiliaryTabs("Output", new Grid()));
        RegisterTool("elements", "Elements", gm_dock_layout.CreateDockTabs("Elements", new Grid(), () => SetToolVisible("elements", false)));
        RegisterTool("search", "Search", CreateAuxiliaryTabs("Search", new Grid(), "search"));
        RegisterTool("results", "Search Results", CreateAuxiliaryTabs("Search Results", search_results_host, "results"));
        RegisterTool("localization", "Localization Editor", CreateAuxiliaryTabs("Localization Editor", new Grid(), "localization"));
        RegisterTool("held_colors", "Held Colors", CreateAuxiliaryTabs("Held Colors", new color_util.held_colors_panel(owner), "held_colors"));
        RegisterTool("room_tiles", "Tiles", CreateAuxiliaryTabs("Tiles", new room_tiles_panel(owner), "room_tiles"));
        model = DockLayout.CreateDefault(260, 300, assetsOnLeft: GetAssetPositionLeft());
        model.RegisterTool("output");
        model.RegisterTool("elements");
        model.RegisterTool("search");
        model.RegisterTool("results");
        model.RegisterTool("localization");
        model.RegisterTool("held_colors");
        model.RegisterTool("room_tiles");
        seed_localization();
        seed_held_colors();
        seed_room_tiles();
        model.AddToolBesideEditor("output", DockEdge.Bottom);
        SeedHiddenRoomElementsTool();
        if (Settings.Instance.asset_dock_pos == "Floating")
            model.MoveTool("assets", DockLayout.EditorId, DockEdge.Float);
    }

    private bool GetAssetPositionLeft() => Settings.Instance.asset_dock_pos == "Left";

    private static IEnumerable<Button> FindNativeButtons(TabControl tabs)
    {
        if (tabs.Items.Count > 0 && tabs.Items[0] is TabItem first && first.Header is DockPanel header)
            return header.Children.OfType<Button>();
        return Enumerable.Empty<Button>();
    }

    private static ControlTemplate MakeContentOnlyTemplate()
    {
        var template = new ControlTemplate(typeof(TabControl));
        var presenter = new FrameworkElementFactory(typeof(ContentPresenter));
        presenter.SetBinding(ContentPresenter.ContentProperty, new Binding("SelectedContent")
        { RelativeSource = RelativeSource.TemplatedParent });
        presenter.SetBinding(ContentPresenter.ContentTemplateProperty, new Binding("SelectedContentTemplate")
        { RelativeSource = RelativeSource.TemplatedParent });
        template.VisualTree = presenter;
        return template;
    }

    private static Button MakeActionProxy(Button native)
    {
        var proxy = gm_dock_layout.CreateDockButton("", native.MinWidth, 23);
        proxy.Padding = native.Padding;
        proxy.Height = 23;
        proxy.Margin = new Thickness(4, 0, 0, 0);
        proxy.Focusable = false;
        if (!double.IsNaN(native.Width))
            proxy.Width = native.Width;
        proxy.SetBinding(ContentControl.ContentProperty, new Binding("Content") { Source = native });
        proxy.SetBinding(UIElement.IsEnabledProperty, new Binding("IsEnabled") { Source = native });
        proxy.SetBinding(UIElement.VisibilityProperty, new Binding("Visibility") { Source = native });
        proxy.SetBinding(FrameworkElement.ToolTipProperty, new Binding("ToolTip") { Source = native });
        proxy.Click += (_, _) => native.RaiseEvent(new RoutedEventArgs(ButtonBase.ClickEvent, native));
        return proxy;
    }

    private TabControl CreateAuxiliaryTabs(string title, UIElement content, string id = "output")
    {
        var tabs = new TabControl
        {
            Template = originalInspectorTemplate,
            ItemContainerStyle = inspectorTabs.ItemContainerStyle
        };
        tabs.SetResourceReference(Control.BackgroundProperty, SystemColors.WindowBrushKey);
        tabs.SetResourceReference(Control.ForegroundProperty, SystemColors.ControlTextBrushKey);
        var header = new DockPanel { LastChildFill = true };
        var close = gm_dock_layout.CreateDockButton("×", 23, 23);
        close.Width = close.Height = 23;
        close.Padding = new Thickness(0);
        close.Margin = new Thickness(5, 0, 1, 0);
        close.Focusable = false;
        DockPanel.SetDock(close, Dock.Right);
        header.Children.Add(close);
        var label = new TextBlock { Text = title, Margin = new Thickness(5, 0, 0, 0), VerticalAlignment = VerticalAlignment.Center };
        header.Children.Add(label);
        var tab = new TabItem { Header = header, Content = content, IsSelected = true };
        tabs.Items.Add(tab);
        close.Click += (_, e) =>
        {
            e.Handled = true;
            SetToolVisible(id, false);
        };
        return tabs;
    }

    private void ConfigureNativeHeaders()
    {
        bool mergeInspector = model.FindGroupForTool("inspector")?.Tools.Count > 1;
        bool mergeAssets = model.FindGroupForTool("assets")?.Tools.Count > 1;
        var desiredInspector = mergeInspector ? flattenedTabTemplate : originalInspectorTemplate;
        var desiredAssets = mergeAssets && assetTabs.Items.Count == 1
            ? flattenedTabTemplate : originalAssetTemplate;
        if (!ReferenceEquals(inspectorTabs.Template, desiredInspector))
            inspectorTabs.Template = desiredInspector;
        if (!ReferenceEquals(assetTabs.Template, desiredAssets))
            assetTabs.Template = desiredAssets;
        foreach (string id in new[] { "output", "search", "results", "localization", "held_colors", "room_tiles" })
        {
            var view = tools[id].View;
            var desired = model.FindGroupForTool(id)?.Tools.Count > 1
                ? flattenedTabTemplate : originalInspectorTemplate;
            if (!ReferenceEquals(view.Template, desired))
                view.Template = desired;
        }
    }

    private void RegisterTool(string id, string display, TabControl view)
    {
        var tool = new Tool { Id = id, Title = display, View = view };
        tools.Add(id, tool);
        if (view.Items.Count > 0 && view.Items[0] is TabItem item && item.Header is DockPanel header)
        {
            tool.NativeTitle = header.Children.OfType<TextBlock>().FirstOrDefault();
            if (!string.IsNullOrWhiteSpace(tool.NativeTitle?.Text))
                tool.Title = tool.NativeTitle.Text;
            if (id == "assets")
            {
                tool.Title = "Asset Browser";
                foreach (var button in header.Children.OfType<Button>())
                {
                    string? tip = button.ToolTip as string;
                    if (tip != null && (tip.StartsWith("Dock Asset Browser", StringComparison.Ordinal) ||
                        tip == "Pop out Asset Browser"))
                        tool.ConcealedButtons.Add(button);
                }
            }
        }
    }

    internal void Install()
    {
        if (Active)
            return;

        foreach (var child in new UIElement[] { searchHost, editorHost, assetSplitter })
            placements.Add(Placement.Capture(child));
        foreach (ColumnDefinition col in originalGrid.ColumnDefinitions)
            oldColumns.Add((col.Width, col.MinWidth, col.MaxWidth));

        try
        {
            Detach(Owner.SearchBox);
            Detach(nativeAssetTree);
            Grid.SetRow(Owner.SearchBox, 0);
            Grid.SetColumn(Owner.SearchBox, 0);
            Grid.SetRowSpan(Owner.SearchBox, 1);
            Grid.SetColumnSpan(Owner.SearchBox, 1);
            Owner.SearchBox.Margin = new Thickness(4, 4, 4, 3);
            Grid.SetRow(nativeAssetTree, 1);
            Grid.SetColumn(nativeAssetTree, 0);
            Grid.SetRowSpan(nativeAssetTree, 1);
            Grid.SetColumnSpan(nativeAssetTree, 1);
            BindingOperations.SetBinding(nativeAssetTree, FrameworkElement.DataContextProperty,
                new Binding(nameof(MainWindow.Data)) { Source = Owner, Mode = BindingMode.OneWay });
            assetBrowserHost.Children.Add(Owner.SearchBox);
            assetBrowserHost.Children.Add(nativeAssetTree);
            editorSurface = new Grid();
            editorSurface.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
            editorSurface.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });
            Detach(searchHost);
            Detach(editorHost);
            Grid.SetColumn(searchHost, 0);
            Grid.SetRow(searchHost, 0);
            Grid.SetColumnSpan(searchHost, 1);
            Grid.SetRowSpan(searchHost, 1);
            Grid.SetColumn(editorHost, 0);
            Grid.SetRow(editorHost, 1);
            Grid.SetColumnSpan(editorHost, 1);
            Grid.SetRowSpan(editorHost, 1);
            editorSurface.Children.Add(searchHost);
            editorSurface.Children.Add(editorHost);
            editorSlot = new Border
            {
                Background = Brushes.Transparent,
                IsHitTestVisible = false
            };
            editorSlot.LayoutUpdated += OnEditorSlotLayoutUpdated;

            foreach (var view in tools.Values)
                Detach(view.View);
            Detach(nativeOutputBox);
            nativeOutputBox.Margin = new Thickness(4);
            nativeOutputBox.Height = double.NaN;
            nativeOutputBox.MinHeight = 0;
            nativeOutputBox.HorizontalAlignment = HorizontalAlignment.Stretch;
            nativeOutputBox.VerticalAlignment = VerticalAlignment.Stretch;
            ((TabItem)tools["output"].View.Items[0]).Content = nativeOutputBox;
            Detach(assetSplitter);

            workspace = new Grid { AllowDrop = true, Background = Brushes.Transparent };
            contentHost = new Grid { Background = Brushes.Transparent };
            editorLayer = new Canvas { ClipToBounds = true };
            editorSurface.Width = 0;
            editorSurface.Height = 0;
            editorSurface.ClipToBounds = true;
            editorLayer.Children.Add(editorSurface);
            Panel.SetZIndex(editorLayer, 10);
            overlay = new Canvas { IsHitTestVisible = false, Visibility = Visibility.Collapsed };
            Panel.SetZIndex(overlay, 1000);
            workspace.Children.Add(contentHost);
            workspace.Children.Add(editorLayer);
            workspace.Children.Add(overlay);
            workspace.AddHandler(UIElement.DragOverEvent, new DragEventHandler(OnDragOver), true);
            workspace.AddHandler(UIElement.DropEvent, new DragEventHandler(OnDrop), true);
            workspace.AddHandler(UIElement.DragLeaveEvent, new DragEventHandler(OnDragLeave), true);
            workspace.SizeChanged += (_, _) =>
            {
                if (overlay.Visibility == Visibility.Visible)
                    DrawOverlay();
            };

            originalGrid.ColumnDefinitions.Clear();
            originalGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            originalGrid.Children.Add(workspace);
            Grid.SetRow(workspace, 0);
            Grid.SetColumn(workspace, 0);
            Grid.SetColumnSpan(workspace, 1);
            Grid.SetRowSpan(workspace, Math.Max(1, originalGrid.RowDefinitions.Count));

            foreach (var tool in tools.Values)
            {
                foreach (var button in tool.ConcealedButtons)
                    button.Visibility = Visibility.Collapsed;
                HookNativeDrag(tool);
            }
            if (assetTabs.Items.Count > 0 && assetTabs.Items[0] is TabItem browserItem)
            {
                oldAssetContextMenu = browserItem.ContextMenu;
                browserItem.ContextMenu = null;
            }
            if (assetTabs.Items is INotifyCollectionChanged notifier)
            {
                observedAssetTabs = notifier;
                assetTabsChangedHandler = (_, _) =>
                {
                    if (!Active)
                        return;
                    RenumberAssetBrowserViews();
                    ConfigureNativeHeaders();
                    foreach (var refresh in groupActionUpdates.Values.ToArray())
                        refresh();
                };
                notifier.CollectionChanged += assetTabsChangedHandler;
            }
            RenumberAssetBrowserViews();
            if (nativeAssetTree != null)
                nativeAssetTree.Loaded += OnAssetTreeLoaded;
            if (!load_saved_layout())
            {
                if (!Settings.Instance.gm_inspector)
                    model.HideTool("inspector");
                if (!Settings.Instance.gm_asset_browser)
                    model.HideTool("assets");
            }
            Render();
            Active = true;
            inspector.Attach();
            Owner.PropertyChanged += room_selection_changed;
            Owner.Dispatcher.BeginInvoke(new Action(SyncEditorSurfacePlacement), DispatcherPriority.Loaded);
            Owner.PreviewKeyDown += toggle_docks;
            Owner.KeyDown += toggle_docks;
            Owner.Closing += OnOwnerClosing;
            Owner.Closed += OnOwnerClosed;
            if (!Owner.IsLoaded)
                Owner.Loaded += OnOwnerLoaded;
            InstallDockToolsMenu();
            QueueLayoutSave();
        }
        catch
        {
            Active = false;
            Owner.PreviewKeyDown -= toggle_docks;
            Owner.KeyDown -= toggle_docks;
            Owner.Closing -= OnOwnerClosing;
            layoutSaveTimer.Stop();
            nativeAssetTree.Loaded -= OnAssetTreeLoaded;
            if (nativeAssetScroller != null)
                nativeAssetScroller.ScrollChanged -= OnAssetScrollChanged;
            RestoreOriginalLayout();
            throw;
        }
    }

    private void OnOwnerLoaded(object sender, RoutedEventArgs e)
    {
        Owner.Loaded -= OnOwnerLoaded;
        if (Active)
            Render();
    }

    private void OnOwnerClosed(object sender, EventArgs e) => Close();

    internal void InstallDockToolsMenu()
    {
        if (insertedPanelsItems.Count > 0)
            return;
        panelsMenu = Owner.DockPanelsMenu;
        MenuItem AddPanel(string label, string id)
        {
            var item = new MenuItemDark { Header = label, IsCheckable = true };
            item.Click += (_, _) => SetToolVisible(id, item.IsChecked);
            panelsMenu.Items.Add(item);
            insertedPanelsItems.Add(item);
            return item;
        }

        var assets = AddPanel("Asset Browser", "assets");
        asset_browser_text.bind(assets, HeaderedItemsControl.HeaderProperty, "Asset Browser");
        var inspectorItem = AddPanel("Inspector", "inspector");
        var output = AddPanel("Output", "output");
        var elements = AddPanel("Elements", "elements");
        elements.Visibility = Settings.Instance.gm_embedded_elements ? Visibility.Collapsed : Visibility.Visible;
        var reset = new MenuItemDark { Header = "Reset docking layout" };
        reset.Click += (_, _) => ResetLayout();
        panelsMenu.Items.Add(reset);
        insertedPanelsItems.Add(reset);
        panelsMenuOpenedHandler = (_, _) =>
        {
            assets.IsChecked = model.FindGroupForTool("assets") != null;
            inspectorItem.IsChecked = model.FindGroupForTool("inspector") != null;
            output.IsChecked = model.FindGroupForTool("output") != null;
            elements.Visibility = Settings.Instance.gm_embedded_elements ? Visibility.Collapsed : Visibility.Visible;
            elements.IsEnabled = room_elements != null && !Settings.Instance.gm_embedded_elements;
            elements.IsChecked = model.FindGroupForTool("elements") != null;
        };
        panelsMenu.SubmenuOpened += panelsMenuOpenedHandler;
    }

    private static ScrollViewer? FindAssetScroller(DependencyObject root, int depth = 0)
    {
        if (root is ScrollViewer viewer)
            return viewer;
        if (depth > 12)
            return null;
        int childCount;
        try
        {
            childCount = VisualTreeHelper.GetChildrenCount(root);
        }
        catch
        {
            return null;
        }
        for (int i = 0; i < childCount; i++)
        {
            var found = FindAssetScroller(VisualTreeHelper.GetChild(root, i), depth + 1);
            if (found != null)
                return found;
        }
        return null;
    }

    private void OnAssetTreeLoaded(object sender, RoutedEventArgs e)
        => BindAssetHorizontalScroller();

    private static ScrollBar? FindHorizontalScrollBar(DependencyObject root)
    {
        if (root is ScrollBar bar && bar.Orientation == Orientation.Horizontal)
            return bar;
        int count;
        try
        {
            count = VisualTreeHelper.GetChildrenCount(root);
        }
        catch
        {
            return null;
        }
        for (int i = 0; i < count; i++)
        {
            var match = FindHorizontalScrollBar(VisualTreeHelper.GetChild(root, i));
            if (match != null)
                return match;
        }
        return null;
    }

    private void BindAssetHorizontalScroller()
    {
        if (nativeAssetTree == null)
            return;
        var scroller = FindAssetScroller(nativeAssetTree);
        if (scroller == null || ReferenceEquals(scroller, nativeAssetScroller))
            return;
        if (nativeAssetScroller != null)
            nativeAssetScroller.ScrollChanged -= OnAssetScrollChanged;
        nativeAssetScroller = scroller;
        preservedAssetHorizontalOffset = scroller.HorizontalOffset;
        nativeAssetHorizontalBar = FindHorizontalScrollBar(scroller);
        scroller.ScrollChanged += OnAssetScrollChanged;
    }

    private void OnAssetScrollChanged(object sender, ScrollChangedEventArgs e)
    {
        if (!Active || restoringAssetHorizontal || nativeAssetScroller == null ||
            Math.Abs(e.HorizontalChange) < .01)
            return;
        var scroller = nativeAssetScroller;
        bool manual = nativeAssetHorizontalBar != null &&
            (nativeAssetHorizontalBar.IsMouseCaptureWithin ||
             nativeAssetHorizontalBar.IsKeyboardFocusWithin ||
             nativeAssetHorizontalBar.IsMouseOver && Mouse.LeftButton == MouseButtonState.Pressed);
        manual |= Keyboard.IsKeyDown(Key.LeftShift) || Keyboard.IsKeyDown(Key.RightShift);
        if (manual)
        {
            preservedAssetHorizontalOffset = scroller.HorizontalOffset;
            return;
        }
        try
        {
            restoringAssetHorizontal = true;
            scroller.ScrollToHorizontalOffset(preservedAssetHorizontalOffset);
        }
        finally
        {
            restoringAssetHorizontal = false;
        }
    }

    private void RenumberAssetBrowserViews()
    {
        for (int i = 1; i < assetTabs.Items.Count; i++)
        {
            if (assetTabs.Items[i] is TabItem tab && tab.Header is DockPanel panel)
            {
                var label = panel.Children.OfType<TextBlock>().FirstOrDefault();
                if (label != null)
                    label.Text = "Browser " + (i + 1);
            }
        }
    }

    private static void Detach(UIElement element)
    {
        switch (element)
        {
            case FrameworkElement fe when fe.Parent is Panel parent:
                parent.Children.Remove(fe);
                break;
            case FrameworkElement fe when fe.Parent is ContentControl control && ReferenceEquals(control.Content, fe):
                control.Content = null;
                break;
            case FrameworkElement fe when fe.Parent is Decorator decorator && ReferenceEquals(decorator.Child, fe):
                decorator.Child = null;
                break;
            case FrameworkElement fe when fe.Parent is Window window && ReferenceEquals(window.Content, fe):
                window.Content = null;
                break;
        }
    }

    private void HookNativeDrag(Tool tool)
    {
        tool.UnhookNativeTitle?.Invoke();
        tool.UnhookNativeTitle = tool.NativeTitle == null ? null : HookHeaderDrag(tool.NativeTitle, tool);
    }

    private Action HookHeaderDrag(TextBlock text, Tool tool)
    {
        MouseButtonEventHandler down = (_, e) =>
        {
            if (!Active)
                return;
            if (e.ClickCount > 1)
            {
                e.Handled = true;
                return;
            }
            tool.DragStart = e.GetPosition(Owner);
            tool.DragArmed = true;
        };
        MouseButtonEventHandler up = (_, _) => tool.DragArmed = false;
        MouseEventHandler move = (_, e) =>
        {
            if (!Active || !tool.DragArmed || tool.Dragging || e.LeftButton != MouseButtonState.Pressed)
                return;
            var current = e.GetPosition(Owner);
            if (Math.Abs(current.X - tool.DragStart.X) < SystemParameters.MinimumHorizontalDragDistance &&
                Math.Abs(current.Y - tool.DragStart.Y) < SystemParameters.MinimumVerticalDragDistance)
                return;
            tool.DragArmed = false;
            tool.Dragging = true;
            try
            {
                BeginDrag(new DockPayload(tool.Id, false), text);
            }
            finally
            {
                tool.Dragging = false;
            }
        };
        text.PreviewMouseLeftButtonDown += down;
        text.PreviewMouseLeftButtonUp += up;
        text.PreviewMouseMove += move;
        return () =>
        {
            text.PreviewMouseLeftButtonDown -= down;
            text.PreviewMouseLeftButtonUp -= up;
            text.PreviewMouseMove -= move;
        };
    }

    private void HookGroupDrag(TextBlock text, DockTabGroup group)
    {
        bool armed = false;
        bool dragging = false;
        Point start = default;
        text.PreviewMouseLeftButtonDown += (_, e) =>
        {
            if (e.ClickCount != 1)
                return;
            armed = true;
            start = e.GetPosition(Owner);
        };
        text.PreviewMouseLeftButtonUp += (_, _) => armed = false;
        text.PreviewMouseMove += (_, e) =>
        {
            if (!Active || !armed || dragging || e.LeftButton != MouseButtonState.Pressed)
                return;
            Point current = e.GetPosition(Owner);
            if (Math.Abs(current.X - start.X) < SystemParameters.MinimumHorizontalDragDistance &&
                Math.Abs(current.Y - start.Y) < SystemParameters.MinimumVerticalDragDistance)
                return;
            armed = false;
            dragging = true;
            try
            {
                BeginDrag(new DockPayload(group.Id, true), text);
            }
            finally
            {
                dragging = false;
            }
        };
    }

    private void BeginDrag(DockPayload payload, UIElement source)
    {
        bool escaped = false;
        try
        {
            hovered = null;
            overlay.Visibility = Visibility.Visible;
            DrawOverlay();
            QueryContinueDragEventHandler cancel = (_, e) =>
            {
                if (e.EscapePressed)
                    escaped = true;
            };
            source.QueryContinueDrag += cancel;
            try
            {
                if (!ValidPayload(payload))
                    return;
                var data = new DataObject(DragFormat, payload.Wire);
                var effect = DragDrop.DoDragDrop(source, data, DragDropEffects.Move);
                if (effect == DragDropEffects.None && !escaped && GetCursorPos(out var native))
                {
                    Point physical = new(native.X, native.Y);
                    Point ownerRelative = Owner.PointFromScreen(physical);
                    bool outsideOwner = !new Rect(0, 0, Owner.ActualWidth, Owner.ActualHeight)
                        .Contains(ownerRelative);
                    Point workspacePoint = workspace.PointFromScreen(physical);
                    bool emptyEditorCenter = GetBounds(editorSlot).Contains(workspacePoint) &&
                        !FindTarget(workspacePoint, payload).HasValue;
                    if (outsideOwner || emptyEditorCenter)
                    {
                        var sourceInfo = PresentationSource.FromVisual(Owner);
                        pendingFloatLocation = sourceInfo?.CompositionTarget?.TransformFromDevice.Transform(physical)
                            ?? new Point(Owner.Left + ownerRelative.X, Owner.Top + ownerRelative.Y);
                        if (payload.IsGroup)
                            FloatGroup(payload.Id);
                        else
                            FloatTool(payload.Id);
                    }
                }
            }
            finally
            {
                source.QueryContinueDrag -= cancel;
            }
        }
        catch (Exception ex)
        {
            Debug.WriteLine("Dock drag failed: " + ex);
        }
        finally
        {
            overlay.Visibility = Visibility.Collapsed;
            hovered = null;
        }
    }

    private void OnDragOver(object sender, DragEventArgs e)
    {
        DockPayload? payload = DockPayload.Parse(e.Data);
        if (payload == null || !ValidPayload(payload.Value))
            return;
        var next = FindTarget(e.GetPosition(workspace), payload.Value);
        e.Effects = next.HasValue ? DragDropEffects.Move : DragDropEffects.None;
        e.Handled = true;
        if (!Nullable.Equals(hovered, next))
        {
            hovered = next;
            DrawOverlay();
        }
    }

    private bool ValidPayload(DockPayload payload)
    {
        var group = payload.IsGroup ? model.FindGroup(payload.Id) : model.FindGroupForTool(payload.Id);
        return group != null && !group.IsCollapsed;
    }

    private void OnDragLeave(object sender, DragEventArgs e)
    {
        if (DockPayload.Parse(e.Data) == null)
            return;
        Point p = e.GetPosition(workspace);
        if (p.X >= 0 && p.Y >= 0 && p.X <= workspace.ActualWidth && p.Y <= workspace.ActualHeight)
            return;
        hovered = null;
        DrawOverlay();
    }

    private void OnDrop(object sender, DragEventArgs e)
    {
        DockPayload? payload = DockPayload.Parse(e.Data);
        if (payload == null || !ValidPayload(payload.Value))
            return;
        var drop = FindTarget(e.GetPosition(workspace), payload.Value);
        if (drop is DockTarget target && CommitDrop(payload.Value, target))
        {
            e.Effects = DragDropEffects.Move;
            Debug.WriteLine($"Docked {payload.Value.Wire}: {target.Edge} of {target.TargetId}");
        }
        else
            e.Effects = DragDropEffects.None;
        e.Handled = true;
        hovered = null;
        overlay.Visibility = Visibility.Collapsed;
    }

    private bool CommitDrop(DockPayload payload, DockTarget target)
    {
        if (!ValidPayload(payload))
            return false;
        bool success = target.BesideEditor
            ? payload.IsGroup
                ? model.MoveGroupBesideEditor(payload.Id, target.Edge)
                : model.MoveToolBesideEditor(payload.Id, target.Edge)
            : payload.IsGroup
                ? model.MoveGroup(payload.Id, target.TargetId, target.Edge)
                : model.MoveTool(payload.Id, target.TargetId, target.Edge);
        if (success)
            QueueRenderAfterDrop();
        return success;
    }

    private void QueueRenderAfterDrop()
    {
        if (renderScheduled)
            return;
        renderScheduled = true;
        Owner.Dispatcher.BeginInvoke(new Action(() =>
        {
            renderScheduled = false;
            if (Active && !closing)
                Render();
        }), DispatcherPriority.Loaded);
    }

    private DockTarget? FindTarget(Point p, DockPayload payload)
    {
        foreach (var (groupId, visual) in groupVisuals)
        {
            if (model.FindGroup(groupId) is not DockTabGroup group || group.IsCollapsed ||
                !visual.IsVisible || (payload.IsGroup && group.Id == payload.Id))
                continue;
            Rect bounds = GetBounds(visual);
            if (DockDropGeometry.TabStripMergeZone(
                new DockDropRect(bounds.Left, bounds.Top, bounds.Width, bounds.Height), p.X, p.Y))
                return new DockTarget(groupId, DockEdge.Center, bounds);
        }
        foreach (var spot in WallTargets())
            if (spot.Bounds.Contains(p))
                return spot;
        foreach (var group in groupVisuals)
        {
            if (model.FindGroup(group.Key) is not DockTabGroup g || g.IsCollapsed ||
                !group.Value.IsVisible)
                continue;
            if (payload.IsGroup ? g.Id == payload.Id : g.Tools.Count == 1 && g.Tools.Contains(payload.Id))
                continue;
            Rect bounds = GetBounds(group.Value);
            if (!bounds.Contains(p))
                continue;
            var zone = DockDropGeometry.GroupZone(
                new DockDropRect(bounds.Left, bounds.Top, bounds.Width, bounds.Height), p.X, p.Y);
            if (zone is DockEdge edge)
                return new DockTarget(group.Key, edge, bounds);
        }
        Rect editorBounds = GetBounds(editorSlot);
        var editorZone = DockDropGeometry.EditorLocalZone(
            new DockDropRect(editorBounds.Left, editorBounds.Top,
                editorBounds.Width, editorBounds.Height), p.X, p.Y);
        return editorZone is DockEdge localEdge
            ? new DockTarget(DockLayout.EditorId, localEdge, editorBounds, BesideEditor: true)
            : null;
    }

    private void OnEditorSlotLayoutUpdated(object? sender, EventArgs e)
        => SyncEditorSurfacePlacement();

    private void SyncEditorSurfacePlacement()
    {
        if (!Active || editorSlot == null || editorLayer == null ||
            workspace == null || !editorSlot.IsVisible)
            return;
        try
        {
            var point = editorSlot.TranslatePoint(new Point(0, 0), workspace);
            double width = editorSlot.ActualWidth;
            double height = editorSlot.ActualHeight;
            if (!double.IsFinite(point.X) || !double.IsFinite(point.Y) ||
                !double.IsFinite(width) || !double.IsFinite(height) ||
                width <= 0 || height <= 0)
                return;
            if (Math.Abs(editorSurface.Width - width) > .25)
                editorSurface.Width = width;
            if (Math.Abs(editorSurface.Height - height) > .25)
                editorSurface.Height = height;
            double left = Canvas.GetLeft(editorSurface);
            double top = Canvas.GetTop(editorSurface);
            if (!double.IsFinite(left) || Math.Abs(left - point.X) > .25)
                Canvas.SetLeft(editorSurface, point.X);
            if (!double.IsFinite(top) || Math.Abs(top - point.Y) > .25)
                Canvas.SetTop(editorSurface, point.Y);
        }
        catch (InvalidOperationException)
        {
        }
    }

    private Rect GetBounds(FrameworkElement child)
    {
        try
        {
            var matrix = child.TransformToAncestor(workspace);
            var point = matrix.Transform(new Point(0, 0));
            return new Rect(point, new Size(child.ActualWidth, child.ActualHeight));
        }
        catch
        {
            return Rect.Empty;
        }
    }

    private IEnumerable<DockTarget> WallTargets()
    {
        double w = workspace.ActualWidth, h = workspace.ActualHeight;
        if (!double.IsFinite(w) || !double.IsFinite(h) || w < 180 || h < 180)
            yield break;
        double s = WallTargetSize;
        yield return new DockTarget(DockLayout.EditorId, DockEdge.Left, new Rect(13, (h - s) / 2, s, s));
        yield return new DockTarget(DockLayout.EditorId, DockEdge.Right, new Rect(w - 13 - s, (h - s) / 2, s, s));
        yield return new DockTarget(DockLayout.EditorId, DockEdge.Top, new Rect((w - s) / 2, 13, s, s));
        yield return new DockTarget(DockLayout.EditorId, DockEdge.Bottom, new Rect((w - s) / 2, h - 13 - s, s, s));
    }

    private void DrawOverlay()
    {
        if (overlay == null || overlay.Visibility != Visibility.Visible)
            return;
        foreach (var spot in WallTargets())
        {
            if (!wallVisuals.TryGetValue(spot.Edge, out var border))
            {
                border = ZoneVisual(false);
                wallVisuals[spot.Edge] = border;
                overlay.Children.Add(border);
            }
            bool selected = hovered is DockTarget current && current.TargetId == spot.TargetId && current.Edge == spot.Edge;
            border.Visibility = Visibility.Visible;
            border.Background = SystemColors.ControlDarkBrush;
            border.Opacity = selected ? .55 : .30;
            border.BorderThickness = new Thickness(selected ? 2 : 1);
            Place(border, spot.Bounds);
        }
        groupPreviewVisual ??= ZoneVisual(true);
        if (!overlay.Children.Contains(groupPreviewVisual))
            overlay.Children.Add(groupPreviewVisual);
        if (hovered is DockTarget target)
        {
            Rect destination = target.TargetId == DockLayout.EditorId && !target.BesideEditor
                ? new Rect(0, 0, workspace.ActualWidth, workspace.ActualHeight)
                : target.Bounds;
            groupPreviewVisual.Visibility = Visibility.Visible;
            groupPreviewVisual.Opacity = .14;
            Place(groupPreviewVisual, PreviewRect(target with { Bounds = destination }));
        }
        else
            groupPreviewVisual.Visibility = Visibility.Collapsed;
    }

    private static Rect PreviewRect(DockTarget target)
    {
        var r = target.Bounds;
        return target.Edge switch
        {
            DockEdge.Left => new Rect(r.X, r.Y, r.Width * .35, r.Height),
            DockEdge.Right => new Rect(r.Right - r.Width * .35, r.Y, r.Width * .35, r.Height),
            DockEdge.Top => new Rect(r.X, r.Y, r.Width, r.Height * .35),
            DockEdge.Bottom => new Rect(r.X, r.Bottom - r.Height * .35, r.Width, r.Height * .35),
            _ => r
        };
    }

    private static Border ZoneVisual(bool selected)
    {
        return new Border
        {
            Background = SystemColors.ControlDarkBrush,
            Opacity = selected ? .20 : .30,
            CornerRadius = new CornerRadius(3),
            BorderBrush = SystemColors.ControlTextBrush,
            BorderThickness = new Thickness(selected ? 2 : 1)
        };
    }

    private void Place(FrameworkElement element, Rect bounds)
    {
        element.Width = Math.Max(0, bounds.Width);
        element.Height = Math.Max(0, bounds.Height);
        Canvas.SetLeft(element, bounds.Left);
        Canvas.SetTop(element, bounds.Top);
        if (!overlay.Children.Contains(element))
            overlay.Children.Add(element);
    }

    private bool HasReusableGroup(DockTabGroup group)
    {
        if (!dockedGroupShapes.TryGetValue(group.Id, out var shape) ||
            !shape.Matches(group) || !groupVisuals.TryGetValue(group.Id, out var shell))
            return false;
        if (group.IsCollapsed)
            return true;
        if (group.Tools.Count == 1)
            return tools.TryGetValue(group.Tools[0], out var tool) &&
                ReferenceEquals(tool.View.Parent, shell);
        if (shell is not Grid grid ||
            grid.Children.OfType<TabControl>().FirstOrDefault() is not TabControl tabs ||
            tabs.Items.Count != group.Tools.Count)
            return false;
        for (int i = 0; i < group.Tools.Count; i++)
            if (!tools.TryGetValue(group.Tools[i], out var tool) ||
                tabs.Items[i] is not TabItem tab ||
                !ReferenceEquals(tab.Content, tool.View))
                return false;
        return true;
    }

    private void Render()
    {
        if (rendering)
            return;
        rendering = true;
        try
        {
            var reusableGroups = new HashSet<string>(StringComparer.Ordinal);
            foreach (var group in model.AllGroups())
                if (HasReusableGroup(group))
                    reusableGroups.Add(group.Id);

            var stableFloating = new HashSet<string>(StringComparer.Ordinal);
            foreach (var group in model.Floating)
            {
                if (reusableGroups.Contains(group.Id) &&
                    floatingWindows.TryGetValue(group.Id, out var current) &&
                    current.IsLoaded && current.Content is FrameworkElement &&
                    floatingSnapshots.TryGetValue(group.Id, out var snapshot) &&
                    snapshot.Collapsed == group.IsCollapsed &&
                    snapshot.Tools.SequenceEqual(group.Tools))
                    stableFloating.Add(group.Id);
            }

            var retained = new HashSet<string>(StringComparer.Ordinal);
            foreach (var group in model.AllGroups())
            {
                if (group.Tools.Count == 1 &&
                    standaloneShells.TryGetValue(group.Id, out var shell) &&
                    ReferenceEquals(tools[group.Tools[0]].View.Parent, shell))
                    retained.Add(group.Tools[0]);
                if (reusableGroups.Contains(group.Id))
                    foreach (string id in group.Tools)
                        retained.Add(id);
            }

            foreach (var (groupId, tab) in transientTabItems)
                if (!reusableGroups.Contains(groupId))
                    tab.Content = null;
            transientTabItems.RemoveAll(item => !reusableGroups.Contains(item.GroupId));
            ConfigureNativeHeaders();
            foreach (var view in tools.Values)
                if (!retained.Contains(view.Id))
                    Detach(view.View);

            foreach (var pair in floatingWindows.ToArray())
            {
                if (stableFloating.Contains(pair.Key))
                    continue;
                Window window = pair.Value;
                if (window.WindowState == WindowState.Normal && window.IsVisible)
                {
                    var rectangle = new Rect(window.Left, window.Top, window.Width, window.Height);
                    floatingGeometry[pair.Key] = rectangle;
                    if (floatingSnapshots.TryGetValue(pair.Key, out var previous))
                    {
                        var missing = previous.Tools.Where(t => model.FindGroupForTool(t) == null);
                        model.RememberHiddenFloatingBounds(missing,
                            new DockWindowBounds(rectangle.Left, rectangle.Top,
                                rectangle.Width, rectangle.Height));
                    }
                }
                window.Content = null;
                window.Close();
                floatingWindows.Remove(pair.Key);
                floatingSnapshots.Remove(pair.Key);
            }
            foreach (var id in standaloneShells.Keys.ToArray())
                if (model.FindGroup(id) == null)
                    standaloneShells.Remove(id);
            foreach (var id in floatingGeometry.Keys.ToArray())
                if (model.FindGroup(id) == null)
                    floatingGeometry.Remove(id);
            foreach (var id in pendingFloatingGroups.Keys.ToArray())
                if (model.FindGroup(id) == null)
                    pendingFloatingGroups.Remove(id);
            foreach (var id in groupVisuals.Keys.ToArray())
                if (model.FindGroup(id) == null)
                {
                    groupVisuals.Remove(id);
                    dockedGroupShapes.Remove(id);
                    groupActionUpdates.Remove(id);
                }
            foreach (var id in groupActionUpdates.Keys.ToArray())
                if (!reusableGroups.Contains(id))
                    groupActionUpdates.Remove(id);

            FrameworkElement child = make(model.Root);
            if (contentHost.Children.Count != 1 || !ReferenceEquals(contentHost.Children[0], child))
            {
                Detach(child);
                contentHost.Children.Clear();
                contentHost.Children.Add(child);
            }
            foreach (var group in model.Floating)
                if (!stableFloating.Contains(group.Id))
                    ShowFloating(group);
            SyncEditorSurfacePlacement();
            room_tiles_panel.notify_panel_open(model.FindGroupForTool("room_tiles") != null);

            var liveSplits = new HashSet<DockSplit>(model.Nodes().OfType<DockSplit>(),
                ReferenceEqualityComparer.Instance);
            foreach (var split in splitShells.Keys.ToArray())
                if (!liveSplits.Contains(split))
                    splitShells.Remove(split);
        }
        finally
        {
            rendering = false;
            QueueLayoutSave();
        }
    }

    private void TrackGroup(DockTabGroup group, FrameworkElement visual)
    {
        groupVisuals[group.Id] = visual;
        dockedGroupShapes[group.Id] = new DockGroupShape(group);
    }

    private static void SyncSplitExtent(Grid grid, DockAxis axis, DockSplitExtent extent)
    {
        if (axis == DockAxis.Horizontal)
        {
            var column = grid.ColumnDefinitions[extent.DefinitionIndex];
            column.MinWidth = extent.Collapsed ? 0 : 22;
            if (column.Width.GridUnitType != GridUnitType.Pixel ||
                Math.Abs(column.Width.Value - extent.Pixels) > .01)
                column.Width = new GridLength(extent.Pixels);
        }
        else
        {
            var row = grid.RowDefinitions[extent.DefinitionIndex];
            row.MinHeight = extent.Collapsed ? 0 : 22;
            if (row.Height.GridUnitType != GridUnitType.Pixel ||
                Math.Abs(row.Height.Value - extent.Pixels) > .01)
                row.Height = new GridLength(extent.Pixels);
        }
    }

    private static void ReplaceSplitChild(Grid parent, FrameworkElement previous,
        FrameworkElement current, int row, int column)
    {
        if (ReferenceEquals(previous, current) && ReferenceEquals(current.Parent, parent))
            return;
        parent.Children.Remove(previous);
        Detach(current);
        Grid.SetRow(current, row);
        Grid.SetColumn(current, column);
        parent.Children.Add(current);
    }

    private FrameworkElement make(DockNode node)
    {
        if (node is DockEditorNode)
            return editorSlot;
        if (node is DockTabGroup group)
        {
            if (HasReusableGroup(group))
                return groupVisuals[group.Id];
            if (group.IsCollapsed)
            {
                if (group.Tools.Contains("output"))
                {
                    var restore = CreateDockWallEdge(DockAxis.Vertical, false, true);
                    restore.HorizontalAlignment = HorizontalAlignment.Stretch;
                    restore.Width = double.NaN;
                    restore.PreviewMouseLeftButtonDown += (_, e) =>
                    {
                        e.Handled = true;
                        if (model.SetCollapsed(group.Id, false))
                            Render();
                    };
                    TrackGroup(group, restore);
                    return restore;
                }
                if (group.Tools.Count == 1 && standaloneShells.TryGetValue(group.Id, out var retainedShell))
                {
                    Detach(retainedShell);
                    retainedShell.Visibility = Visibility.Collapsed;
                    TrackGroup(group, retainedShell);
                    return retainedShell;
                }
                var blank = new Border { Background = Brushes.Transparent };
                TrackGroup(group, blank);
                return blank;
            }

            var views = group.Tools.Where(tools.ContainsKey).ToArray();
            if (views.Length == 1 && standaloneShells.TryGetValue(group.Id, out var previous) &&
                ReferenceEquals(tools[views[0]].View.Parent, previous))
            {
                Detach(previous);
                previous.Visibility = Visibility.Visible;
                TrackGroup(group, previous);
                return previous;
            }
            FrameworkElement inner;
            Action updateGroupActions = () =>
            {
            };
            Button assetsAdd = null;
            if (views.Length == 1)
            {
                inner = tools[views[0]].View;
                inner.Visibility = Visibility.Visible;
            }
            else
            {
                var tabs = new TabControl { Margin = new Thickness(0) };
                tabs.SetResourceReference(Control.BackgroundProperty, SystemColors.WindowBrushKey);
                tabs.SetResourceReference(Control.ForegroundProperty, SystemColors.ControlTextBrushKey);
                tabs.SetResourceReference(Control.BorderBrushProperty, SystemColors.ControlDarkBrushKey);
                tabs.Template = originalInspectorTemplate;
                tabs.ItemContainerStyle = inspectorTabs.ItemContainerStyle;
                foreach (var id in views)
                {
                    var title = new TextBlock
                    {
                        Text = tools[id].Title,
                        Cursor = Cursors.Hand,
                        VerticalAlignment = VerticalAlignment.Center
                    };
                    if (id == "assets")
                        asset_browser_text.bind(title, TextBlock.TextProperty, tools[id].Title);
                    HookHeaderDrag(title, tools[id]);
                    var header = new StackPanel { Orientation = Orientation.Horizontal };
                    header.Children.Add(title);
                    if (id == "inspector")
                        foreach (var native in nativeInspectorActions.Reverse())
                            header.Children.Add(MakeActionProxy(native));
                    if (id == "assets" && nativeBrowserAdd != null)
                    {
                        assetsAdd = MakeActionProxy(nativeBrowserAdd);
                        header.Children.Add(assetsAdd);
                    }
                    var close = gm_dock_layout.CreateDockButton("×", 23, 23);
                    close.Width = close.Height = 23;
                    close.Padding = new Thickness(0);
                    close.Margin = new Thickness(5, 0, 0, 0);
                    close.Focusable = false;
                    close.Click += (_, e) =>
                    {
                        e.Handled = true;
                        SetToolVisible(id, false);
                    };
                    header.Children.Add(close);
                    var tab = new TabItem { Header = header, Content = tools[id].View };
                    tabs.Items.Add(tab);
                    transientTabItems.Add((group.Id, tab));
                }
                tabs.SelectedIndex = Math.Max(0, Array.IndexOf(views, group.SelectedTool));
                tabs.SelectionChanged += (_, e) =>
                {
                    if (!ReferenceEquals(e.Source, tabs) || tabs.SelectedIndex < 0 || tabs.SelectedIndex >= views.Length)
                        return;
                    group.SelectedTool = views[tabs.SelectedIndex];
                    updateGroupActions();
                    QueueLayoutSave();
                };
                inner = tabs;
            }
            var shell = new Grid { Background = Brushes.Transparent };
            shell.Children.Add(inner);
            var chrome = new StackPanel
            {
                Orientation = Orientation.Horizontal,
                HorizontalAlignment = HorizontalAlignment.Right,
                VerticalAlignment = VerticalAlignment.Top,
                Margin = new Thickness(0, 1, 3, 0)
            };
            var handle = new TextBlock
            {
                Text = "⠿",
                Width = 23,
                Height = 23,
                FontSize = 15,
                TextAlignment = TextAlignment.Center,
                VerticalAlignment = VerticalAlignment.Center,
                Cursor = Cursors.SizeAll,
                ToolTip = "Drag dock"
            };
            handle.SetResourceReference(TextBlock.ForegroundProperty, SystemColors.ControlTextBrushKey);
            HookGroupDrag(handle, group);
            chrome.Children.Add(handle);
            if (views.Length > 1)
            {
                updateGroupActions = () =>
                {
                    if (assetsAdd != null)
                        assetsAdd.Visibility = assetTabs.Items.Count == 1 ? Visibility.Visible : Visibility.Collapsed;
                };
                updateGroupActions();
                groupActionUpdates[group.Id] = updateGroupActions;
            }
            Panel.SetZIndex(chrome, 20);
            shell.Children.Add(chrome);
            TrackGroup(group, shell);
            if (views.Length == 1)
                standaloneShells[group.Id] = shell;
            else
                standaloneShells.Remove(group.Id);
            return shell;
        }
        if (node is DockSplit split)
        {
            if (splitShells.TryGetValue(split, out var cached) && cached.Shape.Matches(split))
            {
                var liveExtent = DockSplitExtent.From(split);
                SyncSplitExtent(cached.Grid, split.Axis, liveExtent);
                cached.Separator.IsEnabled = !liveExtent.Collapsed;
                if (cached.Wall != null)
                {
                    UpdateDockWallEdge(cached.Wall, split.Axis, liveExtent.FixedFirst,
                        liveExtent.Collapsed);
                    if (split.Axis == DockAxis.Vertical && !liveExtent.FixedFirst)
                        Grid.SetRow(cached.Wall, !liveExtent.Collapsed &&
                            split.Second is DockTabGroup outputGroup && outputGroup.Tools.Contains("output") ? 3 : 2);
                }
                FrameworkElement firstChild = make(split.First);
                FrameworkElement secondChild = make(split.Second);
                ReplaceSplitChild(cached.Grid, cached.First, firstChild, 0, 0);
                ReplaceSplitChild(cached.Grid, cached.Second, secondChild,
                    split.Axis == DockAxis.Vertical ? 2 : 0,
                    split.Axis == DockAxis.Horizontal ? 2 : 0);
                if (split.First is DockSplit cachedFirstBranch)
                    firstChild.Visibility = cachedFirstBranch.IsCollapsed ? Visibility.Collapsed : Visibility.Visible;
                if (split.Second is DockSplit cachedSecondBranch)
                    secondChild.Visibility = cachedSecondBranch.IsCollapsed ? Visibility.Collapsed : Visibility.Visible;
                cached.First = firstChild;
                cached.Second = secondChild;
                return cached.Grid;
            }
            var grid = new Grid();
            DockNode preferredNode = split.PreferredFirst ? split.First : split.Second;
            var extent = DockSplitExtent.From(split);
            bool collapsed = extent.Collapsed;
            DockNode? boundaryNode = split.First is DockTabGroup { IsCollapsed: true }
                or DockSplit { IsCollapsed: true }
                ? split.First : split.Second is DockTabGroup { IsCollapsed: true }
                    or DockSplit { IsCollapsed: true }
                    ? split.Second : preferredNode is DockTabGroup
                        ? preferredNode : preferredNode is DockSplit preferredBranch &&
                            !ContainsEditorNode(preferredBranch) ? preferredNode : null;
            bool firstIsFixed = extent.FixedFirst;
            double preferred = extent.Pixels;
            const double dividerThickness = 6;
            if (split.Axis == DockAxis.Horizontal)
            {
                grid.ColumnDefinitions.Add(new ColumnDefinition
                {
                    Width = firstIsFixed ? new GridLength(preferred) : new GridLength(1, GridUnitType.Star),
                    MinWidth = firstIsFixed && collapsed ? 0 : 22
                });
                grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(dividerThickness) });
                grid.ColumnDefinitions.Add(new ColumnDefinition
                {
                    Width = firstIsFixed ? new GridLength(1, GridUnitType.Star) : new GridLength(preferred),
                    MinWidth = !firstIsFixed && collapsed ? 0 : 22
                });
            }
            else
            {
                grid.RowDefinitions.Add(new RowDefinition
                {
                    Height = firstIsFixed ? new GridLength(preferred) : new GridLength(1, GridUnitType.Star),
                    MinHeight = firstIsFixed && collapsed ? 0 : 22
                });
                grid.RowDefinitions.Add(new RowDefinition { Height = new GridLength(dividerThickness) });
                grid.RowDefinitions.Add(new RowDefinition
                {
                    Height = firstIsFixed ? new GridLength(1, GridUnitType.Star) : new GridLength(preferred),
                    MinHeight = !firstIsFixed && collapsed ? 0 : 22
                });
                grid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
            }
            var first = make(split.First);
            var second = make(split.Second);
            if (split.First is DockSplit firstBranch)
                first.Visibility = firstBranch.IsCollapsed ? Visibility.Collapsed : Visibility.Visible;
            if (split.Second is DockSplit secondBranch)
                second.Visibility = secondBranch.IsCollapsed ? Visibility.Collapsed : Visibility.Visible;
            Grid.SetColumn(first, 0);
            Grid.SetRow(first, 0);
            Grid.SetColumn(second, split.Axis == DockAxis.Horizontal ? 2 : 0);
            Grid.SetRow(second, split.Axis == DockAxis.Vertical ? 2 : 0);
            Detach(first);
            Detach(second);
            grid.Children.Add(first);
            grid.Children.Add(second);

            var separator = CreateDockResizeThumb(split.Axis);
            Grid.SetColumn(separator, split.Axis == DockAxis.Horizontal ? 1 : 0);
            Grid.SetRow(separator, split.Axis == DockAxis.Vertical ? 1 : 0);
            Panel.SetZIndex(separator, 9);
            grid.Children.Add(separator);
            bool doubleClickReset = false;
            int dimensionIndex = firstIsFixed ? 0 : 2;
            separator.IsEnabled = !collapsed;
            separator.PreviewMouseLeftButtonDown += (_, e) =>
            {
                if (DockSplitExtent.From(split).Collapsed || e.ClickCount != 2)
                    return;
                doubleClickReset = true;
                split.ResetDimension();
                if (preferredNode is DockTabGroup target)
                {
                    if (split.Axis == DockAxis.Horizontal)
                        target.PreferredWidth = split.DefaultPixels;
                    else
                        target.PreferredHeight = split.DefaultPixels;
                }
                if (split.Axis == DockAxis.Horizontal)
                    grid.ColumnDefinitions[dimensionIndex].Width = new GridLength(split.DefaultPixels);
                else
                    grid.RowDefinitions[dimensionIndex].Height = new GridLength(split.DefaultPixels);
                e.Handled = true;
                QueueLayoutSave();
                Owner.Dispatcher.BeginInvoke(new Action(() => doubleClickReset = false), DispatcherPriority.Input);
            };
            separator.DragCompleted += (_, e) =>
            {
                if (doubleClickReset || e.Canceled || DockSplitExtent.From(split).Collapsed)
                    return;
                var dimension = split.Axis == DockAxis.Horizontal
                    ? grid.ColumnDefinitions[dimensionIndex].Width
                    : grid.RowDefinitions[dimensionIndex].Height;
                double measured = dimension.GridUnitType == GridUnitType.Pixel
                    ? dimension.Value
                    : split.Axis == DockAxis.Horizontal
                        ? grid.ColumnDefinitions[dimensionIndex].ActualWidth
                        : grid.RowDefinitions[dimensionIndex].ActualHeight;
                if (!double.IsFinite(measured) || measured < 32 ||
                    Math.Abs(measured - split.CurrentPixels) < .01)
                    return;
                split.CurrentPixels = measured;
                if (preferredNode is DockTabGroup target)
                {
                    if (split.Axis == DockAxis.Horizontal)
                        target.PreferredWidth = measured;
                    else
                        target.PreferredHeight = measured;
                }
                QueueLayoutSave();
            };
            Border? wallEdge = null;
            if (boundaryNode != null)
            {
                var wall = CreateDockWallEdge(split.Axis, firstIsFixed, collapsed);
                wallEdge = wall;
                if (split.Axis == DockAxis.Horizontal)
                {
                    Grid.SetColumn(wall, firstIsFixed ? 0 : 2);
                    wall.HorizontalAlignment = firstIsFixed ? HorizontalAlignment.Left : HorizontalAlignment.Right;
                    wall.VerticalAlignment = VerticalAlignment.Stretch;
                    wall.Height = double.NaN;
                    wall.Margin = new Thickness(0, collapsed ? 0 : 30, 0, 0);
                    wall.CornerRadius = new CornerRadius(0);
                }
                else
                {
                    Grid.SetRow(wall, firstIsFixed ? 0 : !collapsed &&
                        split.Second is DockTabGroup outputGroup && outputGroup.Tools.Contains("output") ? 3 : 2);
                    wall.VerticalAlignment = firstIsFixed ? VerticalAlignment.Top : VerticalAlignment.Bottom;
                    if (firstIsFixed)
                    {
                        wall.HorizontalAlignment = HorizontalAlignment.Right;
                        wall.Width = 18;
                        wall.Margin = new Thickness(0, 0, 40, 0);
                    }
                    else
                    {
                        wall.HorizontalAlignment = HorizontalAlignment.Stretch;
                        wall.Width = double.NaN;
                        wall.Margin = new Thickness(0);
                    }
                }
                wall.PreviewMouseLeftButtonDown += (_, e) =>
                {
                    e.Handled = true;
                    if (e.ClickCount != 1)
                        return;
                    Owner.Dispatcher.BeginInvoke(new Action(() =>
                    {
                        if (!Active)
                            return;
                        bool updated = boundaryNode switch
                        {
                            DockTabGroup group => model.SetCollapsed(group.Id, !group.IsCollapsed),
                            DockSplit branch => model.SetCollapsed(branch, !branch.IsCollapsed),
                            _ => false
                        };
                        if (updated)
                            Render();
                    }), DispatcherPriority.Input);
                };
                Panel.SetZIndex(wall, 99);
                grid.Children.Add(wall);
            }
            splitShells[split] = new SplitShell
            {
                Grid = grid,
                Shape = new DockSplitShape(split),
                Separator = separator,
                First = first,
                Second = second,
                Wall = wallEdge
            };
            return grid;
        }
        throw new InvalidOperationException("Unknown docking node.");
    }

    private static bool ContainsEditorNode(DockNode node)
    {
        if (node is DockEditorNode)
            return true;
        return node is DockSplit split &&
            (ContainsEditorNode(split.First) || ContainsEditorNode(split.Second));
    }

    private static GridSplitter CreateDockResizeThumb(DockAxis axis)
    {
        var splitter = new GridSplitter
        {
            Cursor = axis == DockAxis.Horizontal ? Cursors.SizeWE : Cursors.SizeNS,
            HorizontalAlignment = HorizontalAlignment.Stretch,
            VerticalAlignment = VerticalAlignment.Stretch,
            ResizeDirection = axis == DockAxis.Horizontal
                ? GridResizeDirection.Columns : GridResizeDirection.Rows,
            ResizeBehavior = GridResizeBehavior.PreviousAndNext,
            ShowsPreview = false,
            Focusable = false,
            ToolTip = "Drag to resize. Double-click to reset"
        };
        var template = new ControlTemplate(typeof(GridSplitter));
        var border = new FrameworkElementFactory(typeof(Border));
        border.SetValue(Border.BackgroundProperty,
            new DynamicResourceExtension(SystemColors.ControlDarkBrushKey));
        border.SetValue(Border.OpacityProperty, .65);
        template.VisualTree = border;
        splitter.Template = template;
        return splitter;
    }

    private static void UpdateDockWallEdge(Border edge, DockAxis axis,
        bool onFirstSide, bool collapsed)
    {
        string arrow = axis == DockAxis.Horizontal
            ? collapsed ? (onFirstSide ? "»" : "«") : onFirstSide ? "«" : "»"
            : collapsed ? (onFirstSide ? "⌄" : "⌃") : onFirstSide ? "⌃" : "⌄";
        if (axis == DockAxis.Horizontal)
        {
            edge.Width = collapsed ? 11 : 16;
            edge.Height = double.NaN;
            edge.VerticalAlignment = VerticalAlignment.Stretch;
            edge.Margin = new Thickness(0, collapsed ? 0 : 30, 0, 0);
            edge.CornerRadius = new CornerRadius(0);
            edge.Background = Brushes.Transparent;
        }
        else
            edge.Height = collapsed ? 11 : 16;
        if (edge.Child is TextBlock label)
        {
            label.Text = arrow;
            label.FontSize = collapsed ? 10 : 14;
            if (!edge.IsMouseOver)
                label.Opacity = 0;
        }
        edge.ToolTip = collapsed ? "Restore dock" : "Collapse dock";
    }

    private static Border CreateDockWallEdge(DockAxis axis, bool onFirstSide, bool collapsed)
    {
        string arrow = axis == DockAxis.Horizontal
            ? collapsed ? (onFirstSide ? "»" : "«") : onFirstSide ? "«" : "»"
            : collapsed ? (onFirstSide ? "⌄" : "⌃") : onFirstSide ? "⌃" : "⌄";
        var edge = new Border
        {
            Width = axis == DockAxis.Horizontal ? (collapsed ? 11 : 16) : double.NaN,
            Height = axis == DockAxis.Vertical ? (collapsed ? 11 : 16) : double.NaN,
            VerticalAlignment = VerticalAlignment.Stretch,
            Margin = axis == DockAxis.Horizontal ? new Thickness(0, collapsed ? 0 : 30, 0, 0) : new Thickness(0),
            CornerRadius = new CornerRadius(0),
            Background = Brushes.Transparent,
            Cursor = Cursors.Hand,
            ToolTip = collapsed ? "Restore dock" : "Collapse dock"
        };
        var glyph = new TextBlock
        {
            Text = arrow,
            FontSize = collapsed ? 10 : 14,
            TextAlignment = TextAlignment.Center,
            HorizontalAlignment = HorizontalAlignment.Center,
            VerticalAlignment = VerticalAlignment.Center,
            IsHitTestVisible = false,
            Opacity = 0,
            TextTrimming = TextTrimming.None
        };
        glyph.SetResourceReference(TextBlock.ForegroundProperty, SystemColors.ControlTextBrushKey);
        edge.Child = glyph;
        edge.MouseEnter += (_, _) =>
        {
            glyph.Opacity = .72;
            edge.Background = new SolidColorBrush(Color.FromArgb(35, 150, 150, 150));
        };
        edge.MouseLeave += (_, _) =>
        {
            glyph.Opacity = 0;
            edge.Background = Brushes.Transparent;
        };
        return edge;
    }

    private void ResetLayout()
    {
        if (model.FindGroupForTool("localization") != null && !Owner.confirm_localization())
            return;
        close_localization_view();
        bool assetsVisible = model.FindGroupForTool("assets") != null;
        bool inspectorVisible = model.FindGroupForTool("inspector") != null;
        bool outputVisible = model.FindGroupForTool("output") != null;
        search_restore_pending = false;
        pending_search_layout = null;
        pending_search_baseline = null;
        pending_search_bounds = null;
        return_search_window(show: true);
        model = DockLayout.CreateDefault(260, 300, GetAssetPositionLeft());
        model.RegisterTool("output");
        model.RegisterTool("elements");
        model.RegisterTool("search");
        model.RegisterTool("results");
        model.RegisterTool("localization");
        model.RegisterTool("held_colors");
        model.RegisterTool("room_tiles");
        seed_localization();
        seed_held_colors();
        seed_room_tiles();
        model.AddToolBesideEditor("output", DockEdge.Bottom);
        SeedHiddenRoomElementsTool();
        if (!assetsVisible)
            model.HideTool("assets");
        if (!inspectorVisible)
            model.HideTool("inspector");
        if (!outputVisible)
            model.HideTool("output");
        pendingFloatLocation = null;
        pendingFloatingGroups.Clear();
        floatingGeometry.Clear();
        standaloneShells.Clear();
        dockedGroupShapes.Clear();
        groupVisuals.Clear();
        splitShells.Clear();
        Render();
        queue_room_elements();
    }

    private void seed_held_colors()
    {
        var group = model.AddTool("held_colors", DockEdge.Float);
        group.DefaultWidth = group.PreferredWidth = 280;
        group.DefaultHeight = group.PreferredHeight = 320;
        model.HideTool("held_colors");
    }

    private void seed_room_tiles()
    {
        var assetsGroup = model.FindGroupForTool("assets");
        if (assetsGroup != null)
        {
            model.AddTool("room_tiles", DockEdge.Float);
            model.MoveTool("room_tiles", assetsGroup.Id, DockEdge.Center);
            assetsGroup.SelectedTool = "assets";
        }
        else
        {
            var group = model.AddTool("room_tiles", GetAssetPositionLeft() ? DockEdge.Left : DockEdge.Right);
            group.DefaultWidth = group.PreferredWidth = 300;
            group.DefaultHeight = group.PreferredHeight = 460;
        }
        model.HideTool("room_tiles");
    }

    internal bool show_room_tiles() => focus_tool("room_tiles");

    internal bool show_held_colors() => Settings.Instance?.show_held_colors == true && focus_tool("held_colors");

    internal void refresh_held_colors_visibility()
    {
        if (!Active || closing)
            return;
        if (Settings.Instance?.show_held_colors != true)
        {
            if (hide_held_colors(null))
                Render();
        }
    }

    private bool hide_held_colors(IReadOnlyDictionary<string, DockWindowBounds> loaded_bounds)
    {
        var group = model.FindGroupForTool("held_colors");
        if (group == null)
            return false;
        DockWindowBounds? bounds = null;
        if (floatingWindows.TryGetValue(group.Id, out var window) && window.WindowState == WindowState.Normal)
            bounds = new DockWindowBounds(window.Left, window.Top, window.Width, window.Height);
        else if (loaded_bounds != null && model.Floating.Contains(group) && loaded_bounds.TryGetValue(group.Id, out var loaded))
            bounds = loaded;
        if (!model.HideTool("held_colors"))
            return false;
        if (bounds is { } remembered)
            model.RememberHiddenFloatingBounds(new[] { "held_colors" }, remembered);
        return true;
    }

    private bool focus_tool(string id)
    {
        if (!Active || closing)
            return false;
        SetToolVisible(id, true);
        var group = model.FindGroupForTool(id);
        if (group == null)
            return false;
        bool changed = model.SetCollapsed(group.Id, false);
        DockNode node = group;
        var splits = model.Nodes().OfType<DockSplit>().ToArray();
        while (splits.FirstOrDefault(split => ReferenceEquals(split.First, node) || ReferenceEquals(split.Second, node)) is { } parent)
        {
            changed |= model.SetCollapsed(parent, false);
            node = parent;
        }
        if (changed)
            Render();
        if (group.SelectedTool != id)
        {
            var group_tab = transientTabItems.FirstOrDefault(item =>
                item.GroupId == group.Id && ReferenceEquals(item.Tab.Content, tools[id].View)).Tab;
            if (group_tab != null)
                group_tab.IsSelected = true;
        }
        if (floatingWindows.TryGetValue(group.Id, out var floating))
            floating.Activate();
        return true;
    }

    private void seed_localization()
    {
        var group = model.AddTool("localization", DockEdge.Float);
        group.DefaultWidth = group.PreferredWidth = 720;
        group.DefaultHeight = group.PreferredHeight = 520;
        model.HideTool("localization");
    }

    private void close_localization_view()
    {
        var tab = (TabItem)tools["localization"].View.Items[0];
        if (tab.Content is loc_edit)
        {
            tab.Content = null;
            Owner.close_localization();
        }
    }

    internal bool show_localization()
    {
        if (!Active || closing)
            return false;
        var tab = (TabItem)tools["localization"].View.Items[0];
        tab.Content = Owner.get_loc_edit();
        SetToolVisible("localization", true);
        var group = model.FindGroupForTool("localization");
        if (group == null)
            return false;
        bool changed = model.SetCollapsed(group.Id, false);
        DockNode node = group;
        var splits = model.Nodes().OfType<DockSplit>().ToArray();
        while (splits.FirstOrDefault(split => ReferenceEquals(split.First, node) || ReferenceEquals(split.Second, node)) is { } parent)
        {
            changed |= model.SetCollapsed(parent, false);
            node = parent;
        }
        if (changed)
            Render();
        if (group.SelectedTool != "localization")
        {
            var group_tab = transientTabItems.FirstOrDefault(item =>
                item.GroupId == group.Id && ReferenceEquals(item.Tab.Content, tools["localization"].View)).Tab;
            if (group_tab != null)
                group_tab.IsSelected = true;
        }
        if (floatingWindows.TryGetValue(group.Id, out var floating))
            floating.Activate();
        return true;
    }

    private void SeedHiddenRoomElementsTool()
    {
        if (model.FindGroupForTool("elements") != null)
            return;
        var group = model.AddToolBesideEditor("elements",
            GetAssetPositionLeft() ? DockEdge.Right : DockEdge.Left);
        group.DefaultWidth = group.PreferredWidth = 300;
        model.HideTool("elements");
    }

    private bool HideRoomElementsTool()
    {
        var group = model.FindGroupForTool("elements");
        if (group == null)
            return false;
        DockWindowBounds? bounds = null;
        if (model.Floating.Contains(group))
        {
            if (floatingWindows.TryGetValue(group.Id, out var window) &&
                window.WindowState == WindowState.Normal)
                bounds = new DockWindowBounds(window.Left, window.Top,
                    window.Width, window.Height);
            else if (floatingGeometry.TryGetValue(group.Id, out var rectangle))
                bounds = new DockWindowBounds(rectangle.Left, rectangle.Top,
                    rectangle.Width, rectangle.Height);
        }
        if (!model.HideTool("elements"))
            return false;
        if (bounds is DockWindowBounds remembered)
            model.RememberHiddenFloatingBounds(new[] { "elements" }, remembered);
        return true;
    }

    internal bool show_code_in_inspector(object resource)
    {
        if (!Active)
            return false;
        bool visible = Settings.Instance.gm_inspector && inspector.Body.IsVisible;
        if (!inspector.show_code_res(resource, visible))
            return false;
        if (model.FindGroupForTool("inspector") == null)
            SetToolVisible("inspector", true);
        var group = model.FindGroupForTool("inspector");
        if (group == null)
            return false;
        if (group.SelectedTool != "inspector")
        {
            var tab = transientTabItems.FirstOrDefault(item =>
                item.GroupId == group.Id && ReferenceEquals(item.Tab.Content, inspectorTabs)).Tab;
            if (tab != null)
                tab.IsSelected = true;
        }
        return true;
    }

    internal void observe_search_window(SearchInCodeWindow window)
    {
        if (!Active || closing || (search_window != null && !ReferenceEquals(search_window, window)) ||
            search_source != null || PresentationSource.FromVisual(window) is not HwndSource source)
            return;
        search_window = window;
        search_source = source;
        Point initial = new(window.Left, window.Top);
        search_hook = (IntPtr handle, int msg, IntPtr wp, IntPtr lp, ref bool handled) =>
        {
            if (msg == 0x0231)
                initial = new Point(window.Left, window.Top);
            if (msg == 0x0216 && Active && !closing && search_view == null && !window.View.Busy)
                show_search_target();
            if (msg == 0x0232)
            {
                DockTarget? target = search_target_hit();
                clear_search_target();
                if (Active && !closing && search_view == null && !window.View.Busy &&
                    Math.Abs(window.Left - initial.X) + Math.Abs(window.Top - initial.Y) > 20 && target.HasValue)
                    Owner.Dispatcher.BeginInvoke(new Action(() => dock_search_window(window, target.Value)), DispatcherPriority.Background);
            }
            return IntPtr.Zero;
        };
        source.AddHook(search_hook);
        if (search_closed == null)
        {
            search_closed = (_, _) => forget_search_window();
            window.Closed += search_closed;
        }
    }

    private DockTarget? search_target_hit() => window_target_hit(new DockPayload("search", false));

    private DockTarget? window_target_hit(DockPayload payload)
    {
        try
        {
            if (!workspace.IsVisible || !GetCursorPos(out var cursor))
                return null;
            Point point = workspace.PointFromScreen(new Point(cursor.X, cursor.Y));
            if (!new Rect(0, 0, workspace.ActualWidth, workspace.ActualHeight).Contains(point))
                return null;
            return FindTarget(point, payload);
        }
        catch (InvalidOperationException)
        {
            return null;
        }
    }

    private void show_search_target()
    {
        hovered = search_target_hit();
        overlay.Visibility = Visibility.Visible;
        DrawOverlay();
    }

    private void clear_search_target()
    {
        hovered = null;
        if (overlay != null)
            overlay.Visibility = Visibility.Collapsed;
    }

    private void dock_search_window(SearchInCodeWindow window, DockTarget target)
    {
        if (!Active || closing || !ReferenceEquals(search_window, window) || search_view != null ||
            !window.IsVisible || window.View.Busy || !ReferenceEquals(window.Content, window.View))
            return;
        try
        {
            init_search(window);
            model.AddToolBesideEditor("search", DockEdge.Right);
            bool moved = target.BesideEditor
                ? model.MoveToolBesideEditor("search", target.Edge)
                : model.MoveTool("search", target.TargetId, target.Edge);
            if (!moved)
            {
                return_search_window(show: true);
                return;
            }
            model.AddToolBesideEditor("results", DockEdge.Bottom);
            var output = model.FindGroupForTool("output");
            if (output != null && !output.Tools.Contains("search") && !model.Floating.Contains(output) &&
                model.Nodes().OfType<DockSplit>().Any(split => split.Axis == DockAxis.Vertical && ReferenceEquals(split.Second, output)))
            {
                model.MoveTool("results", output.Id, DockEdge.Center);
                output.SelectedTool = "results";
                if (output.IsCollapsed)
                    model.SetCollapsed(output.Id, false);
                foreach (var split in model.Nodes().OfType<DockSplit>())
                {
                    if (split.Axis != DockAxis.Vertical || !ReferenceEquals(split.Second, output) || split.CurrentPixels > 105)
                        continue;
                    search_expanded_bottom = split;
                    search_previous_bottom_height = split.CurrentPixels;
                    split.CurrentPixels = 220;
                    break;
                }
            }
            window.Hide();
            search_restore_pending = false;
            pending_search_layout = null;
            pending_search_baseline = null;
            pending_search_bounds = null;
            Render();
            search_view.focus_query(null, false);
        }
        catch (Exception error)
        {
            Debug.WriteLine(error);
            return_search_window(show: true);
        }
    }

    private void init_search(SearchInCodeWindow window)
    {
        search_window = window;
        if (search_closed == null)
        {
            search_closed = (_, _) => forget_search_window();
            window.Closed += search_closed;
        }
        search_view = window.View;
        window.Content = null;
        search_view.dock_results(search_results_host);
        ((TabItem)tools["search"].View.Items[0]).Content = search_view;
    }

    private bool restore_search()
    {
        if (!search_restore_pending || search_window != null)
            return false;
        var previous = model;
        var previous_geometry = new Dictionary<string, Rect>(floatingGeometry);
        SearchInCodeWindow window = null;
        try
        {
            if (pending_search_layout != null && model.ExportLayoutJson(PersistentToolIds) == pending_search_baseline)
            {
                model = pending_search_layout;
                foreach (var (id, bounds) in pending_search_bounds)
                    floatingGeometry.TryAdd(id, new Rect(bounds.Left, bounds.Top, bounds.Width, bounds.Height));
            }
            else
            {
                if (!DockLayout.restore_layout_json(model.ExportLayoutJson(persistent_search_tools),
                    persistent_search_tools, out var restored, out _))
                    return false;
                model = restored;
                foreach (string id in new[] { "search", "results" })
                {
                    bool had_bounds = model.get_hidden_float_bounds(id, out var bounds);
                    if (!model.RestoreHiddenTool(id))
                        model.AddToolBesideEditor(id, id == "search" ? DockEdge.Right : DockEdge.Bottom);
                    var group = model.FindGroupForTool(id);
                    if (had_bounds && group != null && model.Floating.Contains(group))
                        floatingGeometry[group.Id] = new Rect(bounds.Left, bounds.Top, bounds.Width, bounds.Height);
                }
            }
            window = new SearchInCodeWindow();
            init_search(window);
            search_restore_pending = false;
            Render();
            pending_search_layout = null;
            pending_search_baseline = null;
            pending_search_bounds = null;
            return true;
        }
        catch (Exception error)
        {
            Debug.WriteLine(error);
            if (search_view != null)
            {
                ((TabItem)tools["search"].View.Items[0]).Content = null;
                search_view.restore_results(search_results_host);
                window.Content = search_view;
                search_view = null;
            }
            window?.Close();
            model = previous;
            floatingGeometry.Clear();
            foreach (var entry in previous_geometry)
                floatingGeometry.Add(entry.Key, entry.Value);
            search_restore_pending = true;
            Render();
            return false;
        }
    }

    private void return_search_window(bool show)
    {
        var window = search_window;
        var view = search_view;
        if (window == null || view == null)
            return;
        search_view = null;
        ((TabItem)tools["search"].View.Items[0]).Content = null;
        view.restore_results(search_results_host);
        window.Content = view;
        model.HideTool("search");
        model.HideTool("results");
        if (search_expanded_bottom != null && Math.Abs(search_expanded_bottom.CurrentPixels - 220) < .01)
            search_expanded_bottom.CurrentPixels = search_previous_bottom_height;
        search_expanded_bottom = null;
        if (Active && !closing)
            Render();
        if (show && !window.IsVisible)
            window.Show();
    }

    private void forget_search_window()
    {
        if (search_source != null && search_hook != null && !search_source.IsDisposed)
            search_source.RemoveHook(search_hook);
        if (search_window != null && search_closed != null)
            search_window.Closed -= search_closed;
        clear_search_target();
        search_source = null;
        search_hook = null;
        search_closed = null;
        search_window = null;
        if (search_view != null)
        {
            search_view = null;
            ((TabItem)tools["search"].View.Items[0]).Content = null;
            search_results_host.Children.Clear();
            model.HideTool("search");
            model.HideTool("results");
            if (search_expanded_bottom != null && Math.Abs(search_expanded_bottom.CurrentPixels - 220) < .01)
                search_expanded_bottom.CurrentPixels = search_previous_bottom_height;
            search_expanded_bottom = null;
            if (Active && !closing)
                Render();
        }
    }

    internal bool show_search(string query, bool in_assembly)
    {
        if (!Active || (search_view == null && !restore_search()))
            return false;
        var group = model.FindGroupForTool("search");
        var results = model.FindGroupForTool("results");
        bool changed = false;
        var parents = new Dictionary<DockNode, DockSplit>();
        foreach (var split in model.Nodes().OfType<DockSplit>())
        {
            parents[split.First] = split;
            parents[split.Second] = split;
        }
        foreach (var target in new[] { group, results }.Where(target => target != null).Distinct())
        {
            changed |= model.SetCollapsed(target.Id, false);
            DockNode node = target;
            while (parents.TryGetValue(node, out var parent))
            {
                changed |= model.SetCollapsed(parent, false);
                node = parent;
            }
        }
        if (changed)
            Render();
        if (group != null)
        {
            if (group.SelectedTool != "search")
            {
                var tab = transientTabItems.FirstOrDefault(item =>
                    item.GroupId == group.Id && ReferenceEquals(item.Tab.Content, tools["search"].View)).Tab;
                if (tab != null)
                    tab.IsSelected = true;
            }
            if (floatingWindows.TryGetValue(group.Id, out var floating))
                floating.Activate();
        }
        search_view.focus_query(query, in_assembly);
        return true;
    }

    internal bool show_scoped_rename(UndertaleData data, UndertaleGameObject owner, UndertaleCode root, string identifier, UndertaleCode local_root = null, GmlSourceSymbols.LocalRename local = null)
    {
        if (!show_search(null, false))
            return false;
        return search_view?.find_scoped_replacements(data, owner, root, identifier, local_root, local) == true;
    }

    internal void SetToolVisible(string id, bool visible)
    {
        if (!Active || !tools.ContainsKey(id))
            return;
        if (id == "held_colors" && visible && Settings.Instance?.show_held_colors != true)
            return;
        if (id == "elements")
        {
            if (room_elements == null || Settings.Instance.gm_embedded_elements)
                return;
            Settings.Instance.gm_room_elements = visible;
        }
        if (is_search_tool(id))
        {
            if (!visible && search_view?.Busy == false)
                Owner.Dispatcher.BeginInvoke(new Action(() =>
                {
                    if (Active && !closing && search_view?.Busy == false)
                        return_search_window(show: true);
                }), DispatcherPriority.Loaded);
            return;
        }
        if (!visible && id == "localization")
        {
            if (!Owner.confirm_localization())
                return;
            var group = model.FindGroupForTool(id);
            DockWindowBounds? bounds = null;
            if (group != null && floatingWindows.TryGetValue(group.Id, out var window) && window.WindowState == WindowState.Normal)
                bounds = new DockWindowBounds(window.Left, window.Top, window.Width, window.Height);
            if (model.HideTool(id))
            {
                if (bounds is { } remembered)
                    model.RememberHiddenFloatingBounds(new[] { id }, remembered);
                close_localization_view();
                Render();
            }
            return;
        }
        if (!visible && model.HideTool(id))
            Render();
        else if (visible && model.FindGroupForTool(id) == null)
        {
            bool hadHiddenBounds = model.get_hidden_float_bounds(id, out var rememberedBounds);
            if (!model.RestoreHiddenTool(id))
            {
                if (id == "output")
                    model.AddToolBesideEditor(id, DockEdge.Bottom);
                else if (id == "localization")
                {
                    var group = model.AddTool(id, DockEdge.Float);
                    group.DefaultWidth = group.PreferredWidth = 720;
                    group.DefaultHeight = group.PreferredHeight = 520;
                }
                else if (id == "held_colors")
                {
                    var group = model.AddTool(id, DockEdge.Float);
                    group.DefaultWidth = group.PreferredWidth = 280;
                    group.DefaultHeight = group.PreferredHeight = 320;
                }
                else if (id == "room_tiles")
                {
                    var assetsGroup = model.FindGroupForTool("assets");
                    if (assetsGroup != null)
                    {
                        model.AddTool(id, DockEdge.Float);
                        model.MoveTool(id, assetsGroup.Id, DockEdge.Center);
                    }
                    else
                    {
                        var group = model.AddTool(id, GetAssetPositionLeft() ? DockEdge.Left : DockEdge.Right);
                        group.DefaultWidth = group.PreferredWidth = 300;
                        group.DefaultHeight = group.PreferredHeight = 460;
                    }
                }
                else if (id == "elements")
                    model.AddToolBesideEditor(id, GetAssetPositionLeft() ? DockEdge.Right : DockEdge.Left);
                else
                    model.AddTool(id, id == "assets" ? (GetAssetPositionLeft() ? DockEdge.Left : DockEdge.Right) : (GetAssetPositionLeft() ? DockEdge.Right : DockEdge.Left));
            }
            var restoredGroup = model.FindGroupForTool(id);
            if (hadHiddenBounds && restoredGroup != null && model.Floating.Contains(restoredGroup))
                floatingGeometry[restoredGroup.Id] = new Rect(rememberedBounds.Left,
                    rememberedBounds.Top, rememberedBounds.Width, rememberedBounds.Height);
            Render();
        }
        sync_visibility_settings();
    }

    private void sync_visibility_settings()
    {
        if (temporarily_hidden_docks != null)
            return;
        Settings.Instance.gm_asset_browser = model.FindGroupForTool("assets") != null;
        Settings.Instance.gm_inspector = model.FindGroupForTool("inspector") != null;
        if (room_elements != null && !Settings.Instance.gm_embedded_elements)
            Settings.Instance.gm_room_elements = model.FindGroupForTool("elements") != null;
        Settings.Save();
    }

    private void FloatTool(string id)
    {
        if (id == "search" && search_view != null && !search_view.Busy)
        {
            pendingFloatLocation = null;
            return_search_window(show: true);
            return;
        }
        if (!model.MoveTool(id, DockLayout.EditorId, DockEdge.Float))
            return;
        var moved = model.FindGroupForTool(id);
        if (moved != null && pendingFloatLocation.HasValue)
            pendingFloatingGroups[moved.Id] = pendingFloatLocation.Value;
        pendingFloatLocation = null;
        Render();
    }

    private void FloatGroup(string groupId)
    {
        var group = model.FindGroup(groupId);
        if (search_view != null && !search_view.Busy && group?.Tools.Count == 1 && group.Tools.Contains("search"))
        {
            pendingFloatLocation = null;
            return_search_window(show: true);
            return;
        }
        if (!model.MoveGroup(groupId, DockLayout.EditorId, DockEdge.Float))
            return;
        if (pendingFloatLocation.HasValue)
            pendingFloatingGroups[groupId] = pendingFloatLocation.Value;
        pendingFloatLocation = null;
        Render();
    }

    private void init_localization_drag(Window window, string group_id)
    {
        if (PresentationSource.FromVisual(window) is not HwndSource source)
            return;
        var payload = new DockPayload(group_id, true);
        bool moving = false;
        NativePoint initial = default;
        HwndSourceHook hook = (IntPtr handle, int msg, IntPtr wp, IntPtr lp, ref bool handled) =>
        {
            if (msg == 0x0231)
            {
                GetCursorPos(out initial);
                moving = false;
            }
            if (msg == 0x0216 && Active && !closing && ValidPayload(payload))
            {
                moving = true;
                hovered = window_target_hit(payload);
                overlay.Visibility = Visibility.Visible;
                DrawOverlay();
            }
            if (msg == 0x0232 && moving)
            {
                moving = false;
                DockTarget? target = window_target_hit(payload);
                clear_search_target();
                if (Active && !closing && target.HasValue && GetCursorPos(out var current) &&
                    Math.Abs(current.X - initial.X) + Math.Abs(current.Y - initial.Y) > 20)
                    Owner.Dispatcher.BeginInvoke(new Action(() =>
                    {
                        if (Active && !closing && ValidPayload(payload))
                            CommitDrop(payload, target.Value);
                    }), DispatcherPriority.Background);
            }
            return IntPtr.Zero;
        };
        source.AddHook(hook);
        window.Closed += (_, _) =>
        {
            if (!source.IsDisposed)
                source.RemoveHook(hook);
            if (moving)
                clear_search_target();
        };
    }

    private void ShowFloating(DockTabGroup group)
    {
        if (!Owner.IsLoaded)
            return;
        var window = new MewWindow
        {
            Title = string.Join(", ", group.Tools.Select(id => tools[id].Title)),
            Owner = Owner,
            Width = Math.Max(260, group.PreferredWidth),
            Height = Math.Max(240, group.PreferredHeight),
            MinWidth = 150,
            MinHeight = 130,
            ShowInTaskbar = false,
            WindowStartupLocation = WindowStartupLocation.CenterOwner
        };
        if (group.Tools.Contains("assets"))
            asset_browser_text.bind(window, Window.TitleProperty, window.Title);
        if (pendingFloatingGroups.Remove(group.Id, out Point location))
        {
            window.WindowStartupLocation = WindowStartupLocation.Manual;
            window.Left = location.X - 80;
            window.Top = location.Y - 26;
        }
        else if (floatingGeometry.TryGetValue(group.Id, out Rect saved))
        {
            window.WindowStartupLocation = WindowStartupLocation.Manual;
            window.Left = saved.Left;
            window.Top = saved.Top;
            window.Width = saved.Width;
            window.Height = saved.Height;
        }
        if (window.WindowStartupLocation == WindowStartupLocation.Manual)
        {
            double left = SystemParameters.VirtualScreenLeft;
            double top = SystemParameters.VirtualScreenTop;
            double width = Math.Max(280, SystemParameters.VirtualScreenWidth);
            double height = Math.Max(180, SystemParameters.VirtualScreenHeight);
            window.Left = Math.Clamp(window.Left, left, left + width - Math.Min(140, window.Width));
            window.Top = Math.Clamp(window.Top, top, top + height - 48);
        }
        var element = make(group);
        Detach(element);
        window.Content = element;
        floatingWindows[group.Id] = window;
        floatingSnapshots[group.Id] = (group.Tools.ToArray(), group.IsCollapsed);
        window.SizeChanged += (_, _) =>
        {
            if (!closing && !rendering && window.IsLoaded &&
                window.WindowState == WindowState.Normal &&
                floatingWindows.TryGetValue(group.Id, out var current) &&
                ReferenceEquals(current, window))
                QueueLayoutSave();
        };
        window.LocationChanged += (_, _) =>
        {
            if (Active && !closing && !rendering)
                QueueLayoutSave();
        };
        window.Closing += (_, e) =>
        {
            if (closing || rendering)
                return;
            e.Cancel = true;
            Owner.Dispatcher.BeginInvoke(new Action(() =>
            {
                if (!Active || closing)
                    return;
                var live = model.FindGroup(group.Id);
                if (live == null || !model.Floating.Contains(live))
                    return;
                if (live.Tools.Any(is_search_tool) && search_view != null)
                {
                    if (search_view.Busy)
                        return;
                    return_search_window(show: true);
                    live = model.FindGroup(group.Id);
                    if (live == null || !model.Floating.Contains(live))
                        return;
                }
                bool localization = live.Tools.Contains("localization");
                if (localization && !Owner.confirm_localization())
                    return;
                if (model.HideGroup(group.Id))
                {
                    if (localization)
                        close_localization_view();
                    model.RememberHiddenFloatingBounds(live.Tools,
                        new DockWindowBounds(window.Left, window.Top, window.Width, window.Height));
                    Render();
                    sync_visibility_settings();
                }
            }), DispatcherPriority.Loaded);
        };
        window.AllowDrop = true;
        window.DragOver += (_, e) =>
        {
            DockPayload? payload = DockPayload.Parse(e.Data);
            if (payload == null || !ValidPayload(payload.Value))
                return;
            e.Effects = payload.Value.IsGroup && payload.Value.Id == group.Id
                ? DragDropEffects.None : DragDropEffects.Move;
            e.Handled = true;
        };
        window.Drop += (_, e) =>
        {
            DockPayload? payload = DockPayload.Parse(e.Data);
            if (payload == null || !ValidPayload(payload.Value))
                return;
            bool accepted = CommitDrop(payload.Value, new DockTarget(group.Id, DockEdge.Center, Rect.Empty));
            e.Effects = accepted ? DragDropEffects.Move : DragDropEffects.None;
            e.Handled = true;
        };
        window.Show();
        if (group.Tools.Contains("localization"))
            init_localization_drag(window, group.Id);
    }

    private void UnhookNativeWorkspaceEvents()
    {
        Owner.Loaded -= OnOwnerLoaded;
        Owner.Closed -= OnOwnerClosed;
        inspector.Detach();
        foreach (var entry in inactive_room_controls.Values)
        {
            entry.Row.MinHeight = entry.Minimum;
            entry.Row.Height = entry.Height;
            for (int i = 0; i < entry.Controls.Length; i++)
                entry.Controls[i].Visibility = entry.Visibility[i];
        }
        inactive_room_controls.Clear();
        Owner.PropertyChanged -= room_selection_changed;
        clear_room_elements();
        close_localization_view();
        forget_search_window();
        foreach (var tool in tools.Values)
        {
            tool.UnhookNativeTitle?.Invoke();
            tool.UnhookNativeTitle = null;
        }
        if (observedAssetTabs != null && assetTabsChangedHandler != null)
            observedAssetTabs.CollectionChanged -= assetTabsChangedHandler;
        observedAssetTabs = null;
        assetTabsChangedHandler = null;
        if (panelsMenu != null && panelsMenuOpenedHandler != null)
            panelsMenu.SubmenuOpened -= panelsMenuOpenedHandler;
        panelsMenuOpenedHandler = null;
    }

    private void RestoreOriginalLayout()
    {
        closing = true;
        return_search_window(show: true);
        UnhookNativeWorkspaceEvents();
        try
        {
            foreach (var window in floatingWindows.Values.ToArray())
            {
                window.Content = null;
                window.Close();
            }
            floatingWindows.Clear();
            floatingSnapshots.Clear();
            splitShells.Clear();
            dockedGroupShapes.Clear();
            groupVisuals.Clear();
            standaloneShells.Clear();
            groupActionUpdates.Clear();
            transientTabItems.Clear();
            foreach (var tool in tools.Values)
            {
                Detach(tool.View);
                foreach (var button in tool.ConcealedButtons)
                    button.Visibility = Visibility.Visible;
            }
            if (assetTabs.Items.Count > 0 && assetTabs.Items[0] is TabItem browserItem)
                browserItem.ContextMenu = oldAssetContextMenu;
            inspectorTabs.Template = originalInspectorTemplate;
            assetTabs.Template = originalAssetTemplate;
            if (panelsMenu != null)
                foreach (var item in insertedPanelsItems)
                    panelsMenu.Items.Remove(item);
            insertedPanelsItems.Clear();
            panelsMenu = null;
            ((TabItem)tools["output"].View.Items[0]).Content = null;
            Detach(nativeOutputBox);
            nativeOutputBox.Margin = nativeOutputMargin;
            nativeOutputBox.Height = nativeOutputHeight;
            nativeOutputBox.MinHeight = nativeOutputMinHeight;
            nativeOutputBox.HorizontalAlignment = nativeOutputHorizontalAlignment;
            nativeOutputBox.VerticalAlignment = nativeOutputVerticalAlignment;
            nativeOutputParent.Children.Insert(Math.Clamp(nativeOutputIndex, 0, nativeOutputParent.Children.Count), nativeOutputBox);
            tools["output"].View.Template = originalInspectorTemplate;
            Detach(searchHost);
            Detach(editorHost);
            if (editorSlot != null)
                editorSlot.LayoutUpdated -= OnEditorSlotLayoutUpdated;
            if (editorSurface != null)
                Detach(editorSurface);
            if (workspace != null)
                Detach(workspace);
            originalGrid.ColumnDefinitions.Clear();
            foreach (var (width, min, max) in oldColumns)
                originalGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = width, MinWidth = min, MaxWidth = max });
            foreach (var placement in placements)
                placement.Restore(originalGrid);
            treePlacement.Restore(originalGrid);
            searchPlacement.Restore((Grid)searchHost);
            Owner.SearchBox.Margin = searchMargin;
        }
        finally
        {
            closing = false;
        }
    }

    internal void reset_asset_browser_project() => AssetBrowserNavigationTabs.ProjectChanged(assetTabs);

    internal void Uninstall()
    {
        if (!Active)
            return;
        restore_temporary_docks();
        FlushLayoutSave();
        Owner.PreviewKeyDown -= toggle_docks;
        Owner.KeyDown -= toggle_docks;
        Owner.Closing -= OnOwnerClosing;
        layoutSaveTimer.Stop();
        Active = false;
        if (nativeAssetTree != null)
            nativeAssetTree.Loaded -= OnAssetTreeLoaded;
        if (nativeAssetScroller != null)
            nativeAssetScroller.ScrollChanged -= OnAssetScrollChanged;
        RestoreOriginalLayout();
    }

    internal void Close()
    {
        if (!closingSnapshotSaved)
            FlushLayoutSave();
        Owner.PreviewKeyDown -= toggle_docks;
        Owner.KeyDown -= toggle_docks;
        Owner.Closing -= OnOwnerClosing;
        layoutSaveTimer.Stop();
        Active = false;
        var standalone = search_window;
        if (search_view != null)
        {
            return_search_window(show: false);
            standalone?.Close();
        }
        UnhookNativeWorkspaceEvents();
        if (nativeAssetTree != null)
            nativeAssetTree.Loaded -= OnAssetTreeLoaded;
        if (nativeAssetScroller != null)
            nativeAssetScroller.ScrollChanged -= OnAssetScrollChanged;
        closing = true;
        foreach (var window in floatingWindows.Values.ToArray())
            window.Close();
        floatingWindows.Clear();
        floatingSnapshots.Clear();
        splitShells.Clear();
        dockedGroupShapes.Clear();
        groupVisuals.Clear();
        standaloneShells.Clear();
        groupActionUpdates.Clear();
        transientTabItems.Clear();
    }
}

