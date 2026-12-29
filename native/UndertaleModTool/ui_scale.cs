using System;
using System.Collections.Generic;
using System.Linq;
using System.Runtime.CompilerServices;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Media;
using System.Windows.Threading;

namespace UndertaleModTool;

internal static class ui_scale
{
    private sealed class State
    {
        public Transform Original = Transform.Identity;
        public Transform AppliedTransform;
        public double Applied = double.NaN;
    }

    private sealed class FontState
    {
        public double Original;
        public double Applied;
        public bool HadLocalValue;
    }

    private static readonly ConditionalWeakTable<FrameworkElement, State> States = new();
    private static readonly ConditionalWeakTable<FrameworkElement, State> Editors = new();
    private static readonly ConditionalWeakTable<DependencyObject, FontState> Fonts = new();
    private static readonly ConditionalWeakTable<Popup, object> PopupHooks = new();
    private static readonly DependencyProperty FontSizeProperty = System.Windows.Documents.TextElement.FontSizeProperty;
    private static bool hooksInstalled;
    private static bool refreshing;
    private static DispatcherTimer refresh_timer;

    internal static void queue_refresh()
    {
        refresh_timer ??= new DispatcherTimer(DispatcherPriority.Background)
        {
            Interval = TimeSpan.FromMilliseconds(180)
        };
        refresh_timer.Stop();
        refresh_timer.Tick -= refresh_tick;
        refresh_timer.Tick += refresh_tick;
        refresh_timer.Start();
    }

    private static void refresh_tick(object sender, EventArgs e)
    {
        refresh_timer.Stop();
        ApplyToOpenWindows(Application.Current, Settings.Instance.UiScale);
    }

    internal static void ApplyToOpenWindows(object applicationObject, double uiScale)
    {
        if (applicationObject is not Application application)
            return;
        InstallHooks();
        refreshing = true;
        try
        {
            foreach (var entry in Fonts.ToArray())
                RestoreFont(entry.Key, entry.Value);
            foreach (var entry in Editors.ToArray())
                if (!entry.Key.IsLoaded)
                    ApplyTransform(entry.Key, Editors, 1.0);
            foreach (Window window in application.Windows)
                Guard(() => Apply(window, uiScale));
        }
        finally
        {
            refreshing = false;
        }
    }

    private static void InstallHooks()
    {
        if (hooksInstalled)
            return;
        hooksInstalled = true;
        EventManager.RegisterClassHandler(typeof(Window), FrameworkElement.LoadedEvent,
            new RoutedEventHandler((sender, args) =>
            {
                if (sender is Window window)
                    Guard(() => Apply(window, Settings.Instance.UiScale));
            }), true);
        EventManager.RegisterClassHandler(typeof(FrameworkElement), FrameworkElement.LoadedEvent,
            new RoutedEventHandler((sender, args) =>
            {
                if (sender is Popup popup && !PopupHooks.TryGetValue(popup, out _))
                {
                    PopupHooks.Add(popup, new object());
                    popup.Opened += (_, _) =>
                    {
                        if (popup.Child is FrameworkElement child)
                            RefreshPopupText(child, popup.PlacementTarget);
                    };
                }
                if (!refreshing && sender is FrameworkElement element && element is not Window &&
                    (element is ICSharpCode.AvalonEdit.TextEditor ||
                     Settings.Instance.KeepUiTextUnscaled && Math.Abs(Settings.Instance.UiScale - 1.0) > 0.0001))
                    Guard(() => ApplyLoadedElement(element));
            }), true);
        EventManager.RegisterClassHandler(typeof(ToolTip), ToolTip.OpenedEvent,
            new RoutedEventHandler((sender, args) =>
            {
                if (sender is ToolTip tip)
                    RefreshPopupText(tip, tip.PlacementTarget);
            }), true);
        EventManager.RegisterClassHandler(typeof(ContextMenu), ContextMenu.OpenedEvent,
            new RoutedEventHandler((sender, args) =>
            {
                if (sender is ContextMenu menu)
                    RefreshPopupText(menu, menu.PlacementTarget);
            }), true);
    }

    private static void Guard(Action action)
    {
        try
        {
            action();
        }
        catch (Exception error)
        {
            error_log.Report(nameof(ui_scale) + ": ", error);
        }
    }

    private static void Apply(Window window, double uiScale)
    {
        if (window.Content is not FrameworkElement root)
            return;
        if (root is ICSharpCode.AvalonEdit.TextEditor)
        {
            ApplyTransform(root, States, 1.0);
            if (Editors.TryGetValue(root, out _))
                ApplyTransform(root, Editors, 1.0);
            return;
        }
        ApplyTransform(root, States, uiScale);
        ApplyTree(root, uiScale, Settings.Instance.KeepUiTextUnscaled, true);
    }

    private static void ApplyTransform(FrameworkElement element, ConditionalWeakTable<FrameworkElement, State> states, double factor)
    {
        State state = states.GetValue(element, item => new State { Original = item.LayoutTransform ?? Transform.Identity });
        if (state.AppliedTransform != null && !ReferenceEquals(element.LayoutTransform, state.AppliedTransform))
        {
            state.Original = element.LayoutTransform ?? Transform.Identity;
            state.Applied = double.NaN;
        }
        if (Math.Abs(state.Applied - factor) < 0.0001)
            return;
        Transform transform = state.Original;
        if (Math.Abs(factor - 1.0) > 0.0001)
        {
            var group = new TransformGroup();
            if (state.Original != Transform.Identity)
                group.Children.Add(state.Original);
            group.Children.Add(new ScaleTransform(factor, factor));
            transform = group;
        }
        element.SetCurrentValue(FrameworkElement.LayoutTransformProperty, transform);
        state.AppliedTransform = transform;
        state.Applied = factor;
    }

    private static DependencyObject Parent(DependencyObject element)
    {
        if (element is Visual || element is System.Windows.Media.Media3D.Visual3D)
        {
            var visualParent = VisualTreeHelper.GetParent(element);
            if (visualParent != null)
                return visualParent;
        }
        return LogicalTreeHelper.GetParent(element);
    }

    private static double CurrentFont(DependencyObject element) => (double)element.GetValue(FontSizeProperty);

    private static void RestoreFont(DependencyObject element, FontState state)
    {
        Fonts.Remove(element);
        if (Math.Abs(CurrentFont(element) - state.Applied) > 0.0001)
            return;
        if (!DependencyPropertyHelper.GetValueSource(element, FontSizeProperty).IsCurrent)
            return;
        element.InvalidateProperty(FontSizeProperty);
        if (Math.Abs(CurrentFont(element) - state.Applied) > 0.0001)
            return;
        if (state.HadLocalValue)
            element.SetCurrentValue(FontSizeProperty, state.Original);
        else if (element.ReadLocalValue(FontSizeProperty) != DependencyProperty.UnsetValue)
            element.ClearValue(FontSizeProperty);
    }

    private static void SetFont(DependencyObject element, double original, double desired)
    {
        if (Fonts.TryGetValue(element, out var previous))
        {
            if (Math.Abs(CurrentFont(element) - previous.Applied) < 0.0001 &&
                Math.Abs(previous.Applied - desired) < 0.0001)
                return;
            RestoreFont(element, previous);
        }
        if (Math.Abs(CurrentFont(element) - desired) < 0.0001)
            return;
        var state = new FontState
        {
            Original = original,
            Applied = desired,
            HadLocalValue = element.ReadLocalValue(FontSizeProperty) != DependencyProperty.UnsetValue
        };
        element.SetCurrentValue(FontSizeProperty, desired);
        Fonts.Add(element, state);
    }

    private static double OriginalFont(DependencyObject element)
    {
        for (var current = element; current != null; current = Parent(current))
        {
            if (Fonts.TryGetValue(current, out var font) && Math.Abs(CurrentFont(current) - font.Applied) < 0.0001)
                return font.Original;
            if (DependencyPropertyHelper.GetValueSource(current, FontSizeProperty).BaseValueSource != BaseValueSource.Inherited)
                return CurrentFont(current);
        }
        return CurrentFont(element);
    }

    private static void ApplyFont(DependencyObject element, double factor, bool root)
    {
        if (Math.Abs(factor - 1.0) < 0.0001)
            return;
        if (Fonts.TryGetValue(element, out var previous) && Math.Abs(CurrentFont(element) - previous.Applied) < 0.0001)
            return;
        if (element is not Control && element is not TextBlock && element is not System.Windows.Documents.TextElement &&
            !root && element.ReadLocalValue(FontSizeProperty) == DependencyProperty.UnsetValue)
            return;
        var source = DependencyPropertyHelper.GetValueSource(element, FontSizeProperty);
        if (!root && source.BaseValueSource == BaseValueSource.Inherited)
            return;
        if (!root && element is FrameworkElement child && child.TemplatedParent is Control control &&
            Math.Abs(CurrentFont(child) - control.FontSize) < 0.0001 &&
            (source.BaseValueSource == BaseValueSource.ParentTemplate || source.BaseValueSource == BaseValueSource.ParentTemplateTrigger))
            return;
        double original = CurrentFont(element);
        SetFont(element, original, original / factor);
    }

    private static void ApplyEditor(ICSharpCode.AvalonEdit.TextEditor editor, double factor, bool keepText)
    {
        ApplyTransform(editor, Editors, 1.0 / factor);
        if (keepText && DependencyPropertyHelper.GetValueSource(editor, FontSizeProperty).BaseValueSource == BaseValueSource.Inherited)
        {
            double original = OriginalFont(editor);
            SetFont(editor, original, original);
        }
    }

    private static void ApplyTree(DependencyObject root, double factor, bool keepText, bool codeEditors, bool forceRootFont = true)
    {
        var pending = new Stack<DependencyObject>();
        var visited = new HashSet<DependencyObject>();
        pending.Push(root);
        while (pending.Count > 0)
        {
            var current = pending.Pop();
            if (!visited.Add(current))
                continue;
            if (current is ICSharpCode.AvalonEdit.TextEditor editor && codeEditors && !ReferenceEquals(current, root))
            {
                ApplyEditor(editor, factor, keepText);
                continue;
            }
            if (keepText)
                ApplyFont(current, factor, forceRootFont && ReferenceEquals(root, current));
            if (current is Visual || current is System.Windows.Media.Media3D.Visual3D)
                for (int index = VisualTreeHelper.GetChildrenCount(current) - 1; index >= 0; index--)
                    pending.Push(VisualTreeHelper.GetChild(current, index));
            if (current is TextBlock || current is System.Windows.Documents.TextElement)
                foreach (var child in LogicalTreeHelper.GetChildren(current).OfType<DependencyObject>())
                    pending.Push(child);
        }
    }

    private static void ApplyLoadedElement(FrameworkElement element)
    {
        if (element is not Control && element is not TextBlock)
            return;
        FrameworkElement root = null;
        bool insideEditor = false;
        for (var parent = Parent(element); parent != null; parent = Parent(parent))
        {
            if (parent is ICSharpCode.AvalonEdit.TextEditor)
                insideEditor = true;
            if (parent is FrameworkElement candidate && States.TryGetValue(candidate, out _))
            {
                root = candidate;
                break;
            }
        }
        if (insideEditor)
            return;
        if (root == null || !States.TryGetValue(root, out var state))
        {
            if (element is ICSharpCode.AvalonEdit.TextEditor detached && Editors.TryGetValue(detached, out _))
                ApplyTransform(detached, Editors, 1.0);
            return;
        }
        if (element is ICSharpCode.AvalonEdit.TextEditor editor)
            ApplyEditor(editor, state.Applied, Settings.Instance.KeepUiTextUnscaled);
        else if (Settings.Instance.KeepUiTextUnscaled)
        {
            ApplyFont(element, state.Applied, false);
            if (element is TextBlock text)
                foreach (var child in LogicalTreeHelper.GetChildren(text).OfType<DependencyObject>())
                    ApplyTree(child, state.Applied, true, false, false);
        }
    }

    private static void RefreshPopupText(FrameworkElement popup, UIElement placementTarget)
    {
        if (!Settings.Instance.KeepUiTextUnscaled)
            return;
        popup.Dispatcher.BeginInvoke(new Action(() => Guard(() =>
        {
            if (!Settings.Instance.KeepUiTextUnscaled || !popup.IsVisible || PresentationSource.FromVisual(popup) == null)
                return;
            foreach (var current in EnumeratePopupFonts(popup))
                if (Fonts.TryGetValue(current, out var state))
                    RestoreFont(current, state);
            double factor = 1.0;
            try
            {
                Point first = popup.PointToScreen(new Point(0, 0));
                Point second = popup.PointToScreen(new Point(100, 0));
                factor = (second - first).Length / (100 * VisualTreeHelper.GetDpi(popup).DpiScaleX);
            }
            catch
            {
            }
            if (!double.IsFinite(factor) || factor <= 0)
                factor = 1.0;
            if (Math.Abs(factor - 1.0) < 0.01)
                factor = 1.0;
            double original = OriginalFont(popup);
            if (placementTarget != null &&
                DependencyPropertyHelper.GetValueSource(popup, FontSizeProperty).BaseValueSource == BaseValueSource.Inherited &&
                Math.Abs(CurrentFont(popup) - CurrentFont(placementTarget)) < 0.0001)
                original = OriginalFont(placementTarget);
            SetFont(popup, original, original / factor);
            for (int index = 0; index < VisualTreeHelper.GetChildrenCount(popup); index++)
                ApplyTree(VisualTreeHelper.GetChild(popup, index), factor, true, false, false);
        })), System.Windows.Threading.DispatcherPriority.Loaded);
    }

    private static IEnumerable<DependencyObject> EnumeratePopupFonts(DependencyObject root)
    {
        yield return root;
        if (root is TextBlock || root is System.Windows.Documents.TextElement)
            foreach (var child in LogicalTreeHelper.GetChildren(root).OfType<DependencyObject>())
                foreach (var descendant in EnumeratePopupFonts(child))
                    yield return descendant;
        if (root is Visual || root is System.Windows.Media.Media3D.Visual3D)
            for (int index = 0; index < VisualTreeHelper.GetChildrenCount(root); index++)
                foreach (var child in EnumeratePopupFonts(VisualTreeHelper.GetChild(root, index)))
                    yield return child;
    }
}
