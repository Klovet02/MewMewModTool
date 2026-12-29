using System;
using System.Collections.Generic;
using System.Runtime.CompilerServices;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Documents;
using System.Windows.Media;
using System.Windows.Threading;

namespace UndertaleModTool;

internal static class AssetBrowserTreeGuides
{
    private static readonly DependencyProperty MarkedFolderProperty =
        DependencyProperty.RegisterAttached("MarkedFolder", typeof(bool),
            typeof(AssetBrowserTreeGuides), new PropertyMetadata(false));

    private static readonly DependencyProperty MarkedScriptHierarchyProperty =
        DependencyProperty.RegisterAttached("MarkedScriptHierarchy", typeof(bool),
            typeof(AssetBrowserTreeGuides), new PropertyMetadata(false));

    private sealed class State
    {
        internal TreeView Tree;
        internal AdornerLayer Layer;
        internal ConnectorAdorner Overlay;
        internal bool Queued;
    }

    private static readonly ConditionalWeakTable<TreeView, State> States = new();

    internal static void mark_folder(TreeViewItem folder)
        => folder?.SetValue(MarkedFolderProperty, true);

    internal static void mark_script_hierarchy(TreeViewItem section, bool enabled)
        => section?.SetValue(MarkedScriptHierarchyProperty, enabled);

    internal static void refresh(TreeView tree)
    {
        if (tree != null && States.TryGetValue(tree, out State state))
            queue_refresh(state);
    }

    private static bool is_marked(TreeViewItem item)
        => item?.GetValue(MarkedFolderProperty) is true;

    private static bool is_script_hierarchy_marked(TreeViewItem item)
        => item?.GetValue(MarkedScriptHierarchyProperty) is true;

    internal static void init(TreeView tree)
    {
        if (tree == null || States.TryGetValue(tree, out _))
            return;

        var state = new State { Tree = tree };
        States.Add(tree, state);
        tree.Loaded += (_, _) => queue_refresh(state);
        tree.Unloaded += (_, _) => detach(state);
        tree.IsVisibleChanged += (_, _) =>
        {
            if (tree.IsVisible)
                queue_refresh(state);
            else
                detach(state);
        };
        tree.LayoutUpdated += (_, _) =>
        {
            if (!tree.IsLoaded || !tree.IsVisible)
                return;
            AdornerLayer layer = AdornerLayer.GetAdornerLayer(tree);
            if (layer == null)
                detach(state);
            else if (!is_attached(state, layer))
                queue_refresh(state);
        };
        tree.SizeChanged += (_, _) => queue_refresh(state);
        tree.AddHandler(TreeViewItem.ExpandedEvent,
            new RoutedEventHandler((_, _) => queue_refresh(state)), true);
        tree.AddHandler(TreeViewItem.CollapsedEvent,
            new RoutedEventHandler((_, _) => queue_refresh(state)), true);
        tree.AddHandler(ScrollViewer.ScrollChangedEvent,
            new ScrollChangedEventHandler((_, _) => queue_refresh(state)), true);
        queue_refresh(state);
    }

    private static bool is_attached(State state, AdornerLayer layer)
        => state.Overlay != null && ReferenceEquals(state.Layer, layer) &&
            Array.IndexOf(layer.GetAdorners(state.Tree) ?? Array.Empty<Adorner>(), state.Overlay) >= 0;

    private static void detach(State state)
    {
        if (state.Layer != null && state.Overlay != null)
            state.Layer.Remove(state.Overlay);
        state.Layer = null;
        state.Overlay = null;
    }

    private static void queue_refresh(State state)
    {
        if (state.Queued || state.Tree == null || !state.Tree.IsLoaded ||
            !state.Tree.IsVisible || state.Tree.Dispatcher.HasShutdownStarted)
            return;
        state.Queued = true;
        state.Tree.Dispatcher.BeginInvoke(new Action(() =>
        {
            state.Queued = false;
            if (!state.Tree.IsLoaded || !state.Tree.IsVisible)
            {
                detach(state);
                return;
            }
            AdornerLayer layer = AdornerLayer.GetAdornerLayer(state.Tree);
            if (layer == null)
            {
                detach(state);
                return;
            }
            if (!is_attached(state, layer))
            {
                detach(state);
                state.Layer = layer;
                state.Overlay = new ConnectorAdorner(state.Tree);
                layer.Add(state.Overlay);
            }
            state.Overlay?.InvalidateVisual();
        }), DispatcherPriority.Render);
    }

    private sealed class ConnectorAdorner : Adorner
    {
        private readonly TreeView tree;

        internal ConnectorAdorner(TreeView tree) : base(tree)
        {
            this.tree = tree;
            IsHitTestVisible = false;
            Focusable = false;
            SnapsToDevicePixels = true;
        }

        protected override void OnRender(DrawingContext dc)
        {
            base.OnRender(dc);
            if (!tree.IsLoaded || !tree.IsVisible || tree.Items.Count == 0 ||
                tree.Items[0] is not TreeViewItem root ||
                tree.ActualWidth <= 0 || tree.ActualHeight <= 0)
                return;

            Color gray = NativeTheme.current(Settings.Instance).GrayText;
            var ink = new SolidColorBrush(Color.FromArgb(110, gray.R, gray.G, gray.B));
            if (ink.CanFreeze)
                ink.Freeze();
            var pen = new Pen(ink, 1.0);
            if (pen.CanFreeze)
                pen.Freeze();

            dc.PushClip(new RectangleGeometry(new Rect(0, 0,
                tree.ActualWidth, tree.ActualHeight)));
            foreach (object raw in root.Items)
                if (raw is TreeViewItem section && section.IsVisible && section.IsExpanded)
                    draw_folder(dc, pen, section, 0);
            dc.Pop();
        }

        private void draw_folder(DrawingContext dc, Pen pen, TreeViewItem parent, int depth)
        {
            if (depth >= 24 || !parent.IsExpanded || !parent.IsVisible || !parent.HasItems)
                return;

            var rows = new List<(TreeViewItem Item, double X, double Y)>();
            foreach (TreeViewItem child in realized_children(parent))
                if (anchor(child, out double x, out double y))
                    rows.Add((child, x, y));

            if (rows.Count == 0 || !anchor(parent, out _, out double parentY))
                return;

            double branchX = Math.Round(rows[0].X + 8.0) + 0.5;
            double firstY = parentY + 9.0;
            double lastY = rows[rows.Count - 1].Y;
            if (lastY > firstY)
                dc.DrawLine(pen, new Point(branchX, firstY),
                    new Point(branchX, lastY));

            foreach (var row in rows)
            {
                double endX = Math.Max(branchX + 2.0, row.X + 17.0);
                dc.DrawLine(pen, new Point(branchX, row.Y),
                    new Point(endX, row.Y));
                if (row.Item.IsExpanded && row.Item.HasItems)
                    draw_folder(dc, pen, row.Item, depth + 1);
            }
        }

        private bool anchor(TreeViewItem item, out double x, out double y)
        {
            x = y = 0;
            if (!item.IsVisible || !item.IsLoaded)
                return false;
            try
            {
                Point origin = item.TranslatePoint(new Point(0, 0), tree);
                x = origin.X;
                FrameworkElement header =
                    item.Template?.FindName("PART_Header", item) as FrameworkElement;
                y = header != null && header.ActualHeight > 0
                    ? header.TranslatePoint(
                        new Point(0, header.ActualHeight / 2), tree).Y
                    : origin.Y + 11.0;
                return double.IsFinite(x) && double.IsFinite(y);
            }
            catch (InvalidOperationException)
            {
                return false;
            }
        }

        private static IEnumerable<TreeViewItem> realized_children(ItemsControl parent)
        {
            for (int i = 0; i < parent.Items.Count; i++)
            {
                TreeViewItem item = parent.ItemContainerGenerator.ContainerFromIndex(i)
                    as TreeViewItem ?? parent.Items[i] as TreeViewItem;
                if (item != null)
                    yield return item;
            }
        }
    }
}
