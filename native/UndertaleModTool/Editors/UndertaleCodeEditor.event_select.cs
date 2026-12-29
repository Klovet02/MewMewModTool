using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Data;
using System.Windows.Threading;
using UndertaleModLib;
using UndertaleModLib.Models;
using static UndertaleModTool.SplitCodeNavigation;

namespace UndertaleModTool;

public partial class UndertaleCodeEditor
{
    internal Func<UndertaleCode, Task<bool>> route_room_selection;
    internal Func<bool> room_selection_current;
    internal UndertaleGameObject room_selection_owner;
    internal bool hide_event_selector;
    internal bool resolve_candidate;
    internal Action refresh_event_selector;
    private Dictionary<UIElement, Visibility> saved_resolve_chrome;

    internal void set_resolve_chrome_hidden(bool hidden)
    {
        if (Content is not Grid root)
            return;
        if (hidden)
        {
            if (saved_resolve_chrome != null)
                return;
            saved_resolve_chrome = new Dictionary<UIElement, Visibility>();
            foreach (UIElement child in root.Children)
            {
                if (Grid.GetRow(child) <= 1)
                {
                    saved_resolve_chrome[child] = child.Visibility;
                    child.Visibility = Visibility.Collapsed;
                }
            }
        }
        else if (saved_resolve_chrome != null)
        {
            foreach (var (child, vis) in saved_resolve_chrome)
                child.Visibility = vis;
            saved_resolve_chrome = null;
        }
    }

    private void attach_event_selector()
    {
        if (Content is not Grid grid)
            return;
        var row = new RowDefinition { Height = new GridLength(0) };
        grid.RowDefinitions.Insert(2, row);
        foreach (UIElement child in grid.Children)
            if (Grid.GetRow(child) >= 2)
                Grid.SetRow(child, Grid.GetRow(child) + 1);
        var label = new TextBlock { Text = "Event", Margin = new Thickness(3), VerticalAlignment = VerticalAlignment.Center };
        var selector = new ComboBox { Margin = new Thickness(3), Focusable = false, IsSynchronizedWithCurrentItem = false };
        selector.ItemContainerStyle = new Style(typeof(ComboBoxItem), (Style)FindResource("MewMewComboBoxItemStyle"));
        selector.ItemContainerStyle.Setters.Add(new Setter(FocusableProperty, false));
        Grid.SetRow(label, 2);
        Grid.SetRow(selector, 2);
        Grid.SetColumn(selector, 1);
        grid.Children.Add(label);
        grid.Children.Add(selector);
        UndertaleGameObject owner = null;
        UndertaleCode listed = null;
        bool updating = false, switching = false, queued = false;
        void refresh()
        {
            if (updating || switching)
                return;
            updating = true;
            try
            {
                selector.Items.Clear();
                listed = null;
                owner = null;
                row.Height = new GridLength(0);
                label.Visibility = selector.Visibility = Visibility.Collapsed;
                var data = mainWindow.Data;
                var code = DataContext as UndertaleCode;
                if (hide_event_selector || (room_mini && route_room_selection == null) || room_selection_current?.Invoke() == false || !IsLoaded || !mainWindow.can_read_editor_metadata || data == null || code == null || !get_live_feather_src(data, code, out string source))
                    return;
                if (room_selection_owner != null && data.GameObjects?.Contains(room_selection_owner) != true)
                    return;
                owner = room_selection_owner ?? attached_owner(data, code) ?? data.GameObjects?.FirstOrDefault(obj => obj?.Name?.Content == mainWindow.feather_resources.find_owner(data, code.Name?.Content));
                var entries = owner == null ? function_family(data, code) : object_entries(owner, data, gm_dock_layout.event_label);
                if (entries.Count == 0 || (owner == null && entries.Count <= 1))
                    return;
                label.Text = owner == null ? "Function" : "Event";
                selector.ToolTip = owner == null ? "Switch to another function in this family" : "Switch to another event on this object";
                var logical = code;
                if (owner == null && code.ChildEntries?.Count > 0)
                {
                    var snapshot = UndertaleModLib.Compiler.GmlSourceSymbols.analyze(source);
                    foreach (var entry in entries.Where(entry => entry.Target.ParentEntry == code))
                    {
                        var declaration = child_declaration(source, entry.Target);
                        if (declaration != null && snapshot.Ranges.Any(range => range.Start <= declaration.Offset && declaration.Offset < range.End && range.Start <= DecompiledEditor.CaretOffset && DecompiledEditor.CaretOffset < range.End))
                            logical = entry.Target;
                    }
                }
                foreach (var entry in entries)
                {
                    var item = new ComboBoxItem { Content = entry.Name, Tag = entry.Target, Focusable = false };
                    if (owner != null)
                    {
                        var slot = FeatherObjectMembers.enumerate_event_code(owner).FirstOrDefault(item => ReferenceEquals(item.Code, entry.Target));
                        if (slot.Code != null)
                            item.ContentTemplate = gm_dock_layout.event_dropdown_template(slot.EventType);
                    }
                    selector.Items.Add(item);
                    if (ReferenceEquals(logical, entry.Target))
                        selector.SelectedItem = item;
                }
                if (owner != null && !data.IsYYC())
                    selector.Items.Add(new ComboBoxItem { Content = "Create new...", Focusable = false });
                row.Height = GridLength.Auto;
                label.Visibility = selector.Visibility = Visibility.Visible;
                listed = code;
            }
            finally
            {
                updating = false;
            }
        }
        async void queue_refresh()
        {
            if (queued)
                return;
            queued = true;
            try
            {
                await Dispatcher.Yield(DispatcherPriority.ContextIdle);
                await pending_decompile;
                refresh();
            }
            catch (Exception error)
            {
                error_log.Report(nameof(queue_refresh) + ": ", error);
            }
            finally
            {
                queued = false;
            }
        }
        refresh_event_selector = refresh;
        selector.DropDownOpened += (_, _) => refresh();
        DataContextChanged += (_, _) => queue_refresh();
        Loaded += (_, _) => queue_refresh();
        DecompiledEditor.TextChanged += (_, _) =>
        {
            if (!ReferenceEquals(listed, DataContext) || presenting_source)
                queue_refresh();
        };
        selector.SelectionChanged += async (_, _) =>
        {
            if (updating || switching || selector.SelectedItem is not ComboBoxItem item)
                return;
            var data = mainWindow.Data;
            var code = listed;
            var target = item.Tag as UndertaleCode;
            var eventOwner = owner;
            if (code == null || room_selection_current?.Invoke() == false || !ReferenceEquals(DataContext, code))
                return;
            switching = true;
            try
            {
                if (!await mainWindow.finish_compile(data, () => room_selection_current?.Invoke() != false &&
                    ReferenceEquals(DataContext, code)) || !get_live_feather_src(data, code, out string _))
                    return;
                var departure = location_busy ? null : capture_location(data);
                if (target == null && eventOwner != null && data.GameObjects.Contains(eventOwner) && (room_selection_owner == null || ReferenceEquals(room_selection_owner, eventOwner)))
                {
                    var selection = gm_dock_layout.select_event_to_add(mainWindow, data, eventOwner);
                    if (selection == null || room_selection_current?.Invoke() == false || !ReferenceEquals(mainWindow.Data, data) || !ReferenceEquals(DataContext, code) || !data.GameObjects.Contains(eventOwner) || (room_selection_owner != null && !ReferenceEquals(room_selection_owner, eventOwner)))
                        return;
                    target = eventOwner.CreateOrOpenObjectDocument(selection.Type, selection.HasSubtype ? selection.Subtype : 0u, data);
                    if (target == null)
                        return;
                    mainWindow.Project?.MarkAssetForExport(eventOwner);
                    mainWindow.Project?.MarkAssetForExport(target);
                    FillObjectDicts();
                    mainWindow.UpdateTree();
                }
                if (target == null || !data.Code.Contains(target))
                    return;
                var root = target.ParentEntry ?? target;
                if (ReferenceEquals(root, code))
                {
                    var declaration = child_declaration(DecompiledEditor.Document.Text, target);
                    if (target.ParentEntry != null && declaration == null)
                        return;
                    DecompiledEditor.CaretOffset = declaration?.Offset ?? 0;
                    DecompiledEditor.SelectionLength = 0;
                    DecompiledEditor.ScrollToLine(declaration?.Line ?? 1);
                    DecompiledEditor.Focus();
                    if (!location_busy && !SameLocation(departure, capture_location(data)))
                        record_departure(data, departure);
                }
                else
                {
                    bool navigated = route_room_selection != null
                        ? await route_room_selection(target)
                        : split_secondary
                            ? await mainWindow.navigate_split_resource(data, target)
                            : await mainWindow.open_search_code(data, root, 1, CodeEditorTab.Decompiled, false, () => ReferenceEquals(mainWindow.Data, data), highlight_asset: false);
                    if (navigated && !location_busy)
                        record_departure(data, departure);
                }
            }
            catch (Exception error)
            {
                if (error is AggregateException)
                    mainWindow.CanSafelySave = false;
                error_log.Report(nameof(attach_event_selector) + ": ", error);
            }
            finally
            {
                switching = false;
                refresh();
            }
        };
    }
}
