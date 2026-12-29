using System;
using System.Runtime.CompilerServices;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Documents;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Threading;

namespace UndertaleModTool;

internal static class AssetBrowserScrolling
{
    private sealed class State
    {
        internal TreeView Tree;
        internal Button Button;
        internal ScrollViewer Scroller;
        internal AdornerLayer Layer;
        internal ScrollTopAdorner Overlay;
        internal ScrollChangedEventHandler ScrollHandler;
        internal Func<TreeViewItem, bool> IsSectionGroup;
        internal TreeViewItem Section;
        internal bool Queued;
    }

    private static readonly ConditionalWeakTable<TreeView, State> States = new();

    internal static ScrollViewer find_scroller(DependencyObject root)
    {
        if (root == null)
            return null;
        if (root is ScrollViewer scroll)
            return scroll;
        for (int i = 0; i < VisualTreeHelper.GetChildrenCount(root); i++)
        {
            ScrollViewer found = find_scroller(VisualTreeHelper.GetChild(root, i));
            if (found != null)
                return found;
        }
        return null;
    }

    internal static bool should_show(double offset, double scrollableHeight, double headerTop) =>
        scrollableHeight > 0 && offset > 0 && headerTop < -0.5;

    private static bool get_bounds(FrameworkElement element, Visual viewport, out Rect bounds)
    {
        bounds = Rect.Empty;
        if (element == null || !element.IsVisible || !element.IsArrangeValid ||
            !element.IsDescendantOf(viewport) || element.RenderSize.Height <= 0)
            return false;

        try
        {
            bounds = element.TransformToAncestor(viewport).TransformBounds(new Rect(element.RenderSize));
            return !bounds.IsEmpty && double.IsFinite(bounds.Top) && double.IsFinite(bounds.Bottom);
        }
        catch (InvalidOperationException)
        {
            return false;
        }
    }

    private static TreeViewItem find_section_at_top(ItemsControl parent, FrameworkElement viewport,
        Func<TreeViewItem, bool> isSectionGroup)
    {
        foreach (object entry in parent.Items)
        {
            if (entry is not TreeViewItem section ||
                !get_bounds(section, viewport, out Rect bounds) ||
                bounds.Bottom <= 0 || bounds.Top >= viewport.ActualHeight)
                continue;

            if (isSectionGroup?.Invoke(section) == true && section.IsExpanded &&
                bounds.Top < 0)
            {
                TreeViewItem nested = find_section_at_top(section, viewport, isSectionGroup);
                if (nested != null)
                    return nested;
            }

            return section;
        }

        return null;
    }

    internal static TreeViewItem find_scroll_target(TreeView tree, ScrollViewer scroll,
        Func<TreeViewItem, bool> isSectionGroup)
    {
        if (tree == null || scroll == null || scroll.VerticalOffset <= 0 || scroll.ScrollableHeight <= 0 ||
            scroll.Template?.FindName("PART_ScrollContentPresenter", scroll) is not ScrollContentPresenter viewport ||
            tree.Items.Count == 0 || tree.Items[0] is not TreeViewItem root ||
            !root.IsExpanded || !root.IsVisible)
            return null;

        TreeViewItem section = find_section_at_top(root, viewport, isSectionGroup);
        if (section == null)
            return null;

        FrameworkElement header = section.Template?.FindName("PART_Header", section) as FrameworkElement;
        double headerTop;
        if (get_bounds(header, viewport, out Rect headerBounds))
            headerTop = headerBounds.Top;
        else if (get_bounds(section, viewport, out Rect sectionBounds))
            headerTop = sectionBounds.Top;
        else
            return null;

        return should_show(scroll.VerticalOffset, scroll.ScrollableHeight, headerTop) ? section : null;
    }

    internal static void init(TreeView tree, Func<Button> createButton,
        Func<TreeViewItem, bool> isSectionGroup = null)
    {
        if (tree == null || createButton == null || States.TryGetValue(tree, out _))
            return;

        Button button = createButton();
        button.Width = 28;
        button.Height = 28;
        button.Padding = new Thickness(0);
        button.Focusable = false;
        button.IsTabStop = false;
        button.Visibility = Visibility.Collapsed;
        button.ToolTip = "Scroll to top";
        AutomationProperties.SetName(button, "Scroll to top");

        var state = new State { Tree = tree, Button = button, IsSectionGroup = isSectionGroup };
        state.ScrollHandler = (_, e) =>
        {
            if (!ReferenceEquals(e.OriginalSource, state.Scroller))
                return;
            update_visibility(state);
            if (e.ViewportWidthChange != 0 || e.ViewportHeightChange != 0 ||
                e.ExtentWidthChange != 0 || e.ExtentHeightChange != 0)
                state.Overlay?.InvalidateArrange();
        };
        States.Add(tree, state);
        button.Click += (_, _) =>
        {
            update_visibility(state);
            state.Section?.BringIntoView();
        };
        tree.Loaded += (_, _) => queue_attach(state);
        tree.Unloaded += (_, _) => detach(state);
        tree.IsVisibleChanged += (_, _) =>
        {
            if (tree.IsVisible)
                queue_attach(state);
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
                queue_attach(state);
            else
                update_visibility(state);
        };
        tree.PreviewKeyDown += (_, e) =>
        {
            if (e.Handled || e.Key != Key.Home || Keyboard.Modifiers != ModifierKeys.Control ||
                e.OriginalSource is TextBoxBase || e.OriginalSource is PasswordBox)
                return;

            ScrollViewer scroll = state.Scroller ?? find_scroller(tree);
            if (scroll == null)
                return;
            scroll.ScrollToTop();
            e.Handled = true;
        };
        queue_attach(state);
    }

    private static bool is_attached(State state, AdornerLayer layer)
        => state.Overlay != null && ReferenceEquals(state.Layer, layer) &&
            Array.IndexOf(layer.GetAdorners(state.Tree) ?? Array.Empty<Adorner>(), state.Overlay) >= 0;

    private static void queue_attach(State state)
    {
        if (state.Queued || !state.Tree.IsLoaded || !state.Tree.IsVisible ||
            state.Tree.Dispatcher.HasShutdownStarted)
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
            ScrollViewer scroll = find_scroller(state.Tree);
            AdornerLayer layer = AdornerLayer.GetAdornerLayer(state.Tree);
            if (scroll == null || layer == null)
            {
                detach(state);
                return;
            }
            if (ReferenceEquals(state.Scroller, scroll) && is_attached(state, layer))
                return;

            detach(state);
            state.Scroller = scroll;
            state.Layer = layer;
            state.Overlay = new ScrollTopAdorner(state.Tree, scroll, state.Button);
            layer.Add(state.Overlay);
            scroll.ScrollChanged += state.ScrollHandler;
            update_visibility(state);
        }), DispatcherPriority.Loaded);
    }

    private static void update_visibility(State state)
    {
        state.Section = state.Tree.IsLoaded && state.Tree.IsVisible
            ? find_scroll_target(state.Tree, state.Scroller, state.IsSectionGroup) : null;
        Visibility visibility = state.Section != null ? Visibility.Visible : Visibility.Collapsed;
        if (state.Button.Visibility != visibility)
            state.Button.Visibility = visibility;
    }

    private static void detach(State state)
    {
        if (state.Scroller != null)
            state.Scroller.ScrollChanged -= state.ScrollHandler;
        if (state.Layer != null && state.Overlay != null)
        {
            state.Layer.Remove(state.Overlay);
            state.Overlay.release_button();
        }
        state.Button.Visibility = Visibility.Collapsed;
        state.Overlay = null;
        state.Layer = null;
        state.Scroller = null;
        state.Section = null;
    }

    private sealed class ScrollTopAdorner : Adorner
    {
        private readonly ScrollViewer scroll;
        private readonly Button button;
        private readonly VisualCollection children;

        internal ScrollTopAdorner(TreeView tree, ScrollViewer scroll, Button button) : base(tree)
        {
            this.scroll = scroll;
            this.button = button;
            children = new VisualCollection(this) { button };
            Focusable = false;
        }

        internal void release_button() => children.Clear();

        protected override int VisualChildrenCount => children.Count;

        protected override Visual GetVisualChild(int index) => children[index];

        protected override HitTestResult HitTestCore(PointHitTestParameters hitTestParameters) => null;

        protected override Size MeasureOverride(Size constraint)
        {
            if (children.Count != 0)
                button.Measure(new Size(28, 28));
            return AdornedElement.RenderSize;
        }

        protected override Size ArrangeOverride(Size finalSize)
        {
            if (children.Count == 0)
                return finalSize;

            Rect viewport = new Rect(finalSize);
            if (scroll.Template?.FindName("PART_ScrollContentPresenter", scroll) is ScrollContentPresenter presenter &&
                presenter.IsDescendantOf(AdornedElement))
                viewport = presenter.TransformToAncestor(AdornedElement).TransformBounds(new Rect(presenter.RenderSize));
            else
            {
                if (scroll.ComputedVerticalScrollBarVisibility == Visibility.Visible)
                    viewport.Width = Math.Max(0, viewport.Width - SystemParameters.VerticalScrollBarWidth);
                if (scroll.ComputedHorizontalScrollBarVisibility == Visibility.Visible)
                    viewport.Height = Math.Max(0, viewport.Height - SystemParameters.HorizontalScrollBarHeight);
            }

            viewport.Intersect(new Rect(finalSize));
            if (viewport.IsEmpty || viewport.Width < 36 || viewport.Height < 36)
                button.Arrange(new Rect(0, 0, 0, 0));
            else
                button.Arrange(new Rect(viewport.Right - 36, viewport.Bottom - 36, 28, 28));
            return finalSize;
        }
    }
}
