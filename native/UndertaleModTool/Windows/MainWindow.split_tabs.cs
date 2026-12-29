using System;
using System.Linq;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using UndertaleModLib;
using UndertaleModLib.Models;
using static UndertaleModTool.SplitCodeNavigation;
using SecondaryTab = UndertaleModTool.SplitTabs<UndertaleModLib.UndertaleNamedResource, UndertaleModTool.TabContentState>.Entry;

namespace UndertaleModTool;

public partial class MainWindow
{
    private Tab main_tab(SecondaryTab entry, int index)
    {
        var tab = new Tab(entry.Resource, index) { LastContentState = entry.State };
        foreach (var resource in entry.History.Entries)
            tab.History.Add(resource);
        int position = entry.History.Position;
        if (position < 0 || position >= tab.History.Count || !ReferenceEquals(tab.History[position], entry.Resource))
        {
            tab.History.Add(entry.Resource);
            position = tab.History.Count - 1;
        }
        tab.HistoryPosition = position;
        return tab;
    }

    private SecondaryTab secondary_tab(Tab tab)
    {
        var entry = new SecondaryTab((UndertaleNamedResource)tab.CurrentObject) { State = tab.LastContentState };
        entry.History.restore(Data, tab.History.Select(item => item as UndertaleNamedResource),
            entry.Resource, tab.HistoryPosition);
        return entry;
    }

    private void select_main_tab(Tab tab)
    {
        for (int i = 0; i < Tabs.Count; i++)
            Tabs[i].TabIndex = i;
        if (tab == null || !Tabs.Contains(tab))
        {
            CurrentTabIndex = -1;
            CurrentTab = null;
            return;
        }
        bool changed = !ReferenceEquals(CurrentTab, tab);
        split_history_active = false;
        tab_selection_rollback = true;
        try
        {
            if (changed)
                tab.PrepareCodeEditor();
            CurrentTabIndex = tab.TabIndex;
            TabController.SetCurrentValue(TabControl.SelectedIndexProperty, tab.TabIndex);
            CurrentTab = tab;
            UpdateObjectLabel(tab.CurrentObject);
            if (changed)
                tab.RestoreTabContentState();
        }
        finally
        {
            tab_selection_rollback = false;
        }
        (TabController.ItemContainerGenerator.ContainerFromItem(tab) as TabItem)?.BringIntoView();
        refresh_split_history();
        queue_room_elements();
    }

    private bool merge_split(SecondaryTab selected = null)
    {
        if (Tabs.Count != 0 || split_tabs.Entries.Count == 0)
            return false;
        var entries = split_tabs.Entries.ToArray();
        selected ??= split_tabs.find(split_resource) ?? entries[0];
        int active = Math.Max(0, Array.IndexOf(entries, selected));
        reset_split(false);
        tab_selection_rollback = true;
        try
        {
            foreach (var entry in entries)
                Tabs.Add(main_tab(entry, Tabs.Count));
        }
        finally
        {
            tab_selection_rollback = false;
        }
        select_main_tab(Tabs[active]);
        SplitPrimaryScroll.Focus();
        return true;
    }

    private async Task move_tab(TabItem source, bool to_secondary, int index)
    {
        var data = Data;
        var main = source?.DataContext as Tab;
        var secondary = source?.Tag as SecondaryTab;
        bool from_secondary = secondary != null && SplitTabBar.Items.Contains(source) && split_tabs.Entries.Contains(secondary);
        if (source == null || split_busy || navigation_pending || IsSaving ||
            (!from_secondary && (main == null || !Tabs.Contains(main) || TabController.ItemContainerGenerator.ContainerFromItem(main) != source)))
            return;
        if (from_secondary == to_secondary)
        {
            if (from_secondary)
            {
                split_tabs.open(secondary, index);
                sync_split_tabs();
            }
            else
            {
                var active = CurrentTab;
                tab_selection_rollback = true;
                try
                {
                    Tabs.Move(Tabs.IndexOf(main), Math.Clamp(index, 0, Tabs.Count - 1));
                    for (int i = 0; i < Tabs.Count; i++)
                        Tabs[i].TabIndex = i;
                    CurrentTabIndex = active != null ? Tabs.IndexOf(active) : 0;
                    TabController.SetCurrentValue(TabControl.SelectedIndexProperty, CurrentTabIndex);
                }
                finally
                {
                    tab_selection_rollback = false;
                }
            }
            return;
        }

        if (data == null || !SplitRightHost.IsVisible)
            return;
        var resource = from_secondary ? secondary.Resource : main.CurrentObject as UndertaleNamedResource;
        if (resource == null || data.IndexOf(resource, false) < 0 || !HasEditorForAsset(resource))
            return;
        if (!await finish_compile(data, () => SplitRightHost.IsVisible && ReferenceEquals(Data, data) &&
            (from_secondary ? split_tabs.Entries.Contains(secondary) :
                Tabs.Contains(main) && ReferenceEquals(main.CurrentObject, resource))))
            return;

        if (from_secondary)
        {
            var duplicate = Tabs.FirstOrDefault(tab => same_resource(tab.CurrentObject as UndertaleNamedResource, resource));
            if (duplicate != null)
            {
                CurrentTabIndex = Tabs.IndexOf(duplicate);
                TabController.SetCurrentValue(TabControl.SelectedIndexProperty, CurrentTabIndex);
                SplitPrimaryScroll.Focus();
                return;
            }
        }
        else
        {
            if (Tabs.Any(tab => !ReferenceEquals(tab, main) && same_resource(tab.CurrentObject as UndertaleNamedResource, resource)))
                return;
            if (split_tabs.find(resource) is SecondaryTab existing)
            {
                await set_secondary(existing.Resource, restore_mode: true);
                return;
            }
        }

        var right_active = split_tabs.find(split_resource);
        if (!capture_split())
            return;
        CurrentTab?.SaveTabContentState(true);
        SecondaryTab next = null;
        Tab selected_main = null;
        split_busy = true;
        try
        {
            tab_selection_rollback = true;
            if (from_secondary)
            {
                var old_neighbor = split_tabs.remove(secondary);
                if (ReferenceEquals(right_active, secondary))
                {
                    clear_split_secondary(false);
                    next = old_neighbor;
                }
                if (split_tabs.Entries.Count == 0)
                    reset_split();
                selected_main = main_tab(secondary, Math.Clamp(index, 0, Tabs.Count));
                Tabs.Insert(selected_main.TabIndex, selected_main);
            }
            else
            {
                var moved = secondary_tab(main);
                int old_index = Tabs.IndexOf(main);
                bool was_active = ReferenceEquals(CurrentTab, main);
                Tabs.RemoveAt(old_index);
                split_tabs.open(moved, index);
                if (Tabs.Count == 0)
                {
                    CurrentTabIndex = -1;
                    CurrentTab = null;
                    merge_split(moved);
                    return;
                }
                selected_main = was_active ? Tabs[Math.Min(old_index, Tabs.Count - 1)] : CurrentTab;
                next = moved;
                select_main_tab(selected_main);
            }
        }
        finally
        {
            tab_selection_rollback = false;
            split_busy = false;
        }

        if (from_secondary)
            select_main_tab(selected_main);
        sync_split_tabs();
        if (next != null && split_tabs.Entries.Contains(next))
            await set_secondary(next.Resource, restore_mode: true, activate: !from_secondary);
        if (from_secondary)
        {
            split_history_active = false;
            SplitPrimaryScroll.Focus();
            refresh_split_history();
        }
    }

    private async void TabStrip_Drop(object sender, DragEventArgs e)
    {
        if (e.Handled || !SplitRightHost.IsVisible || e.Data.GetData(typeof(TabItem)) is not TabItem source)
            return;
        bool secondary = ReferenceEquals(sender, SplitTabsGrid);
        e.Handled = true;
        try
        {
            await move_tab(source, secondary, secondary ? split_tabs.Entries.Count : Tabs.Count);
        }
        catch (Exception error)
        {
            error_log.Report(nameof(move_tab) + ": ", error, showInOutput: true);
        }
    }
}
