using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Diagnostics;
using System.Runtime.CompilerServices;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Media3D;
using ICSharpCode.AvalonEdit;

namespace UndertaleModTool;

internal static class smooth_scroll
{
    private sealed class scroll_state
    {
        internal Action stop;
        internal Action<MouseWheelEventArgs> wheel;
        internal Action<double> changed;
    }

    private sealed class scroll_unit
    {
        internal ScrollUnit original;
    }

    private static scroll_state init(FrameworkElement owner, Func<bool> enabled, Func<double> offset,
        Func<double> maximum, Func<double> viewport, Func<double> line_height, Action<double> apply,
        bool queued_offset)
    {
        var clock = new Stopwatch();
        double start = 0, target = 0, requested = 0;
        var pending_offsets = new Queue<double>();
        bool applying = false, animating = false;
        TimeSpan? last_frame = null;
        EventHandler render = null;
        void stop()
        {
            if (!animating)
                return;
            animating = false;
            CompositionTarget.Rendering -= render;
            clock.Stop();
            pending_offsets.Clear();
            last_frame = null;
        }
        render = (_, args) =>
        {
            if (!animating)
                return;
            if (args is RenderingEventArgs frame)
            {
                if (last_frame == frame.RenderingTime)
                    return;
                last_frame = frame.RenderingTime;
            }
            if (!enabled() || !owner.IsLoaded || !owner.IsVisible)
            {
                stop();
                return;
            }
            target = Math.Clamp(target, 0, maximum());
            double progress = Math.Min(clock.Elapsed.TotalMilliseconds / 120, 1);
            requested = start + (target - start) * (1 - Math.Pow(1 - progress, 3));
            requested = Math.Clamp(requested, 0, maximum());
            if (offset() != requested)
            {
                applying = true;
                try
                {
                    if (queued_offset)
                    {
                        pending_offsets.Enqueue(requested);
                        while (pending_offsets.Count > 12)
                            pending_offsets.Dequeue();
                    }
                    apply(requested);
                }
                finally
                {
                    applying = false;
                }
            }
            if (progress >= 1)
                stop();
        };
        owner.PreviewKeyDown += (_, _) => stop();
        owner.PreviewMouseDown += (_, _) => stop();
        owner.Unloaded += (_, _) => stop();
        owner.IsVisibleChanged += (_, _) => stop();
        owner.DataContextChanged += (_, _) => stop();
        return new scroll_state
        {
            stop = stop,
            changed = value =>
            {
                if (applying || !animating)
                    return;
                if (queued_offset)
                {
                    foreach (double pending in pending_offsets)
                    {
                        if (Math.Abs(value - pending) <= 1)
                            return;
                    }
                }
                stop();
            },
            wheel = e =>
            {
                if (e.Handled || !enabled() || Keyboard.Modifiers != ModifierKeys.None ||
                    Mouse.LeftButton == MouseButtonState.Pressed)
                {
                    stop();
                    return;
                }
                double limit = maximum();
                int lines = SystemParameters.WheelScrollLines;
                if (limit <= 0 || lines == 0 || e.Delta == 0)
                    return;
                double distance = (lines < 0 ? viewport() : lines * line_height()) * e.Delta / 120.0;
                start = offset();
                double next = Math.Clamp((animating ? target : start) - distance, 0, limit);
                if (!animating && Math.Abs(next - start) < 0.01)
                    return;
                target = next;
                requested = start;
                clock.Restart();
                if (!animating)
                {
                    animating = true;
                    last_frame = null;
                    CompositionTarget.Rendering += render;
                }
                e.Handled = true;
            }
        };
    }

    internal static void init_code(UndertaleCodeEditor owner, TextEditor editor)
    {
        var view = editor.TextArea.TextView;
        var info = (IScrollInfo)view;
        var state = init(editor, () => Settings.Instance.SmoothScrolling && editor.Document != null,
            () => info.VerticalOffset, () => Math.Max(0, info.ExtentHeight - info.ViewportHeight),
            () => info.ViewportHeight, () => view.DefaultLineHeight,
            value =>
            {
                info.SetVerticalOffset(value);
                info.ScrollOwner?.InvalidateScrollInfo();
            }, false);
        view.ScrollOffsetChanged += (_, _) => state.changed(info.VerticalOffset);
        view.DocumentChanged += (_, _) => state.stop();
        editor.TextChanged += (_, _) => state.stop();
        editor.TextArea.Caret.PositionChanged += (_, _) => state.stop();
        owner.DataContextChanged += (_, _) => state.stop();
        editor.PreviewMouseWheel += (_, e) =>
        {
            if (!view.IsMouseOver)
            {
                state.stop();
                return;
            }
            state.wheel(e);
        };
    }

    internal static void init(FrameworkElement root, Func<bool> enabled, string setting)
    {
        var states = new ConditionalWeakTable<ScrollViewer, scroll_state>();
        var units = new ConditionalWeakTable<ItemsControl, scroll_unit>();
        var changed_units = new List<WeakReference<ItemsControl>>();
        scroll_state active = null;

        void pixel_scroll(ItemsControl items)
        {
            if (items == null || VirtualizingPanel.GetScrollUnit(items) == ScrollUnit.Pixel)
                return;
            if (!units.TryGetValue(items, out _))
            {
                units.Add(items, new scroll_unit { original = VirtualizingPanel.GetScrollUnit(items) });
                changed_units.Add(new WeakReference<ItemsControl>(items));
            }
            items.SetCurrentValue(VirtualizingPanel.ScrollUnitProperty, ScrollUnit.Pixel);
            items.UpdateLayout();
        }
        void reset_units()
        {
            foreach (var weak in changed_units)
            {
                if (weak.TryGetTarget(out var items) && units.TryGetValue(items, out var unit))
                {
                    items.SetCurrentValue(VirtualizingPanel.ScrollUnitProperty, unit.original);
                    units.Remove(items);
                }
            }
            changed_units.Clear();
        }
        void refresh()
        {
            active?.stop();
            if (enabled())
            {
                if (root is ItemsControl items)
                    pixel_scroll(items);
            }
            else
                reset_units();
        }
        PropertyChangedEventManager.AddHandler(Settings.Instance, (_, _) => refresh(), setting);
        root.Loaded += (_, _) => refresh();
        root.Unloaded += (_, _) =>
        {
            active?.stop();
            reset_units();
        };
        root.PreviewKeyDown += (_, _) => active?.stop();
        root.PreviewMouseDown += (_, _) => active?.stop();
        root.DataContextChanged += (_, _) => active?.stop();
        if (root is ScrollViewer { Content: ContentControl content_host })
        {
            object displayed = content_host.Content;
            root.LayoutUpdated += (_, _) =>
            {
                if (ReferenceEquals(displayed, content_host.Content))
                    return;
                displayed = content_host.Content;
                active?.stop();
            };
        }
        root.PreviewMouseWheel += (_, e) =>
        {
            if (!enabled() || e.Handled || Keyboard.Modifiers != ModifierKeys.None ||
                Mouse.LeftButton == MouseButtonState.Pressed || Mouse.MiddleButton == MouseButtonState.Pressed ||
                Mouse.RightButton == MouseButtonState.Pressed)
            {
                active?.stop();
                return;
            }

            ScrollViewer viewer = null;
            ItemsControl items = null;
            bool reached_root = false;
            for (DependencyObject node = e.OriginalSource as DependencyObject; node != null;
                node = node is Visual or Visual3D ? VisualTreeHelper.GetParent(node) :
                    node is FrameworkContentElement content ? content.Parent : null)
            {
                if (node is UndertaleCodeEditor or TextEditor or NativeSpriteFrameView or ComboBox or Slider or ScrollBar or TextBoxBase)
                {
                    active?.stop();
                    return;
                }
                if (node is ScrollViewer scroll)
                {
                    if (scroll.Name is "RoomGraphicsScroll" or "TextureScroll")
                    {
                        active?.stop();
                        return;
                    }
                    if (viewer == null && scroll.ScrollableHeight > 0)
                        viewer = scroll;
                }
                if (viewer != null && items == null && node is ItemsControl control)
                    items = control;
                if (ReferenceEquals(node, root))
                {
                    reached_root = true;
                    break;
                }
            }
            if (!reached_root || viewer == null)
            {
                active?.stop();
                return;
            }
            if (viewer.CanContentScroll)
            {
                items = viewer.TemplatedParent as ItemsControl ?? items;
                if (items == null)
                    return;
                pixel_scroll(items);
            }

            var state = states.GetValue(viewer, scroll =>
            {
                var result = init(scroll, enabled, () => scroll.VerticalOffset, () => scroll.ScrollableHeight,
                    () => scroll.ViewportHeight, () => 16, scroll.ScrollToVerticalOffset, true);
                scroll.ScrollChanged += (_, args) =>
                {
                    if (ReferenceEquals(args.OriginalSource, scroll) && args.VerticalChange != 0)
                        result.changed(scroll.VerticalOffset);
                };
                return result;
            });
            if (!ReferenceEquals(active, state))
                active?.stop();
            active = state;
            state.wheel(e);
        };
        refresh();
    }
}
