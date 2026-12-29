using System;
using System.Collections.Generic;
using System.Runtime.CompilerServices;
using System.Windows;
using System.Windows.Controls;

namespace UndertaleModTool;

internal static class AssetBrowserNavigationTabs
{
    private sealed class View
    {
        internal string Query = "";
        internal Dictionary<TreeViewItem, bool> Expansion = new();
        internal double VerticalOffset;
        internal double HorizontalOffset;
    }

    private sealed class State
    {
        internal MainWindow Owner;
        internal Action<double> RestoreHorizontalOffset;
        internal TabControl Tabs;
        internal Grid Host;
        internal TextBox Search;
        internal TreeView Tree;
        internal TabItem Active;
        internal object ProjectRoot;
        internal object ProjectData;
        internal int NextNumber = 2;
        internal bool Switching;
        internal int ProjectGeneration;
        internal readonly Dictionary<TabItem, View> Views = new();
    }

    private static readonly ConditionalWeakTable<TabControl, State> States = new();

    internal static void Install(MainWindow owner, TabControl tabs, Grid host, TextBox search, TreeView tree,
        Action<double> restoreHorizontalOffset)
    {
        if (tabs == null || host == null || search == null || tree == null ||
            tabs.Items.Count == 0 || tabs.Items[0] is not TabItem original ||
            original.Header is not DockPanel header)
            return;
        if (States.TryGetValue(tabs, out _))
            return;

        var state = new State
        {
            Owner = owner,
            RestoreHorizontalOffset = restoreHorizontalOffset,
            Tabs = tabs,
            Host = host,
            Search = search,
            Tree = tree,
            Active = original,
            ProjectRoot = tree.Items.Count > 0 ? tree.Items[0] : null,
            ProjectData = owner.Data
        };
        state.Views[original] = new View();
        States.Add(tabs, state);

        var add = gm_dock_layout.CreateDockButton("+", 23, 23);
        add.Width = add.Height = 23;
        add.Padding = new Thickness(0);
        add.Margin = new Thickness(5, 0, 0, 0);
        asset_browser_text.bind(add, FrameworkElement.ToolTipProperty, "Open another Asset Browser tab");
        DockPanel.SetDock(add, Dock.Right);
        header.Children.Insert(Math.Max(0, header.Children.Count - 1), add);
        add.Click += (_, e) =>
        {
            e.Handled = true;
            NewTab(state);
        };
        tabs.SelectionChanged += (_, e) =>
        {
            if (!ReferenceEquals(e.Source, tabs) || state.Switching)
                return;
            Switch(state, tabs.SelectedItem as TabItem);
        };
    }

    internal static void ProjectChanged(TabControl tabs)
    {
        if (States.TryGetValue(tabs, out var state))
            ResetProject(state);
    }

    private static void ResetProject(State state)
    {
        object root = state.Owner.Data != null && state.Tree.Items.Count > 0 ? state.Tree.Items[0] : null;
        if (ReferenceEquals(root, state.ProjectRoot) && ReferenceEquals(state.Owner.Data, state.ProjectData))
            return;
        state.ProjectRoot = root;
        state.ProjectData = state.Owner.Data;
        state.ProjectGeneration++;
        foreach (View view in state.Views.Values)
        {
            view.Query = "";
            view.Expansion.Clear();
            view.VerticalOffset = 0;
            view.HorizontalOffset = 0;
        }
        state.Search.Text = "";
        state.RestoreHorizontalOffset(0);
        var scroll = AssetBrowserScrolling.find_scroller(state.Tree);
        scroll?.ScrollToVerticalOffset(0);
        scroll?.ScrollToHorizontalOffset(0);
    }

    private static void NewTab(State state)
    {
        var header = new DockPanel { LastChildFill = false };
        var title = new TextBlock
        {
            Text = "Browser " + state.NextNumber++,
            VerticalAlignment = VerticalAlignment.Center,
            Margin = new Thickness(0, 0, 4, 0)
        };
        asset_browser_text.bind(title, TextBlock.TextProperty, title.Text);
        title.SetResourceReference(TextBlock.ForegroundProperty, SystemColors.ControlTextBrushKey);
        header.Children.Add(title);
        var close = gm_dock_layout.CreateDockButton("×", 23, 23);
        close.Width = close.Height = 23;
        close.Padding = new Thickness(0);
        asset_browser_text.bind(close, FrameworkElement.ToolTipProperty, "Close this browser tab");
        header.Children.Add(close);
        var item = new TabItem { Header = header, Padding = new Thickness(7, 2, 4, 2) };
        state.Views[item] = new View();
        close.Click += (_, e) =>
        {
            e.Handled = true;
            if (ReferenceEquals(state.Active, item))
                state.Tabs.SelectedItem = state.Tabs.Items[0];
            state.Views.Remove(item);
            state.Tabs.Items.Remove(item);
        };
        state.Tabs.Items.Add(item);
        state.Tabs.SelectedItem = item;
    }

    private static void Switch(State state, TabItem target)
    {
        if (target == null || ReferenceEquals(state.Active, target) ||
            !state.Views.TryGetValue(target, out var next))
            return;
        state.Switching = true;
        try
        {
            ResetProject(state);

            TabItem previous = state.Active;
            if (previous != null && state.Views.TryGetValue(previous, out var old))
                SaveView(state, old);
            if (previous != null && ReferenceEquals(previous.Content, state.Host))
                previous.Content = null;
            target.Content = state.Host;
            state.Active = target;
            RestoreView(state, next);
        }
        finally
        {
            state.Switching = false;
        }
    }

    private static void VisitSections(ItemsControl parent, Action<TreeViewItem> visit, int depth = 0)
    {
        if (depth > 20)
            return;
        foreach (object obj in parent.Items)
        {
            if (obj is not TreeViewItem item)
                continue;
            visit(item);
            VisitSections(item, visit, depth + 1);
        }
    }

    private static void SaveView(State state, View view)
    {
        view.Query = state.Search.Text ?? "";
        view.Expansion.Clear();
        VisitSections(state.Tree, item => view.Expansion[item] = item.IsExpanded);
        ScrollViewer scroll = AssetBrowserScrolling.find_scroller(state.Tree);
        if (scroll != null)
        {
            view.VerticalOffset = scroll.VerticalOffset;
            view.HorizontalOffset = scroll.HorizontalOffset;
        }
    }

    private static void RestoreView(State state, View view)
    {
        state.Search.Text = view.Query;
        state.Owner.refresh_asset_search();
        foreach (var pair in view.Expansion)
            pair.Key.IsExpanded = pair.Value;
        int generation = state.ProjectGeneration;
        state.Tree.Dispatcher.BeginInvoke(new Action(() =>
        {
            if (generation != state.ProjectGeneration || !ReferenceEquals(state.Owner.Data, state.ProjectData) ||
                !state.Views.TryGetValue(state.Active, out var current) ||
                !ReferenceEquals(current, view))
                return;
            ScrollViewer scroll = AssetBrowserScrolling.find_scroller(state.Tree);
            scroll?.ScrollToVerticalOffset(view.VerticalOffset);
            state.RestoreHorizontalOffset(view.HorizontalOffset);
            scroll?.ScrollToHorizontalOffset(view.HorizontalOffset);
        }), System.Windows.Threading.DispatcherPriority.Loaded);
    }
}
