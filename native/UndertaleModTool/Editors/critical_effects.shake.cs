using System;
using System.Collections.Generic;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Threading;
using System.Runtime.Versioning;

namespace UndertaleModTool;

[SupportedOSPlatform("windows7.0")]
internal static partial class CriticalEffects
{
    private sealed class GameMakerShakeTarget
    {
        internal UIElement Element;
        internal Transform Original;
        internal TransformGroup Wrapped;
        internal TranslateTransform Offset;
        internal double Amplitude;
    }

    private static readonly List<GameMakerShakeTarget> GameMakerShakeTargets = new();
    private static DispatcherTimer GameMakerShakeTimer;
    private static Window GameMakerShakeWindow;
    private static UIElement GameMakerShakeRoot;
    private static int GameMakerShakeTicks;
    private static int GameMakerShakeBurstTicks;
    private static bool GameMakerShakeOneShot;

    internal static void shake_set(bool active)
    {
        if (!active)
        {
            if (!GameMakerShakeOneShot)
                shake_stop();
            return;
        }

        GameMakerShakeOneShot = false;
        Window main = Application.Current?.MainWindow;
        if (main == null || !main.IsVisible)
            return;

        if (GameMakerShakeTimer == null)
        {
            GameMakerShakeTimer = new DispatcherTimer(DispatcherPriority.Render, main.Dispatcher)
            {
                Interval = TimeSpan.FromMilliseconds(48)
            };
            GameMakerShakeTimer.Tick += (_, _) => shake_step();
        }

        shake_init(main);
        if (!GameMakerShakeTimer.IsEnabled)
            GameMakerShakeTimer.Start();
    }

    private static void shake_once()
    {
        bool alreadyShaking = GameMakerShakeTimer?.IsEnabled == true && !GameMakerShakeOneShot;
        shake_set(true);
        GameMakerShakeOneShot = !alreadyShaking && GameMakerShakeTimer?.IsEnabled == true;
        shake_burst();
    }

    private static void shake_add(UIElement element, double amplitude)
    {
        if (element == null || GameMakerShakeTargets.Exists(t => ReferenceEquals(t.Element, element)))
            return;

        Transform original = element.RenderTransform;
        var offset = new TranslateTransform();
        var wrapped = new TransformGroup();
        if (original != null)
            wrapped.Children.Add(original);
        wrapped.Children.Add(offset);
        element.RenderTransform = wrapped;
        GameMakerShakeTargets.Add(new GameMakerShakeTarget
        {
            Element = element,
            Original = original,
            Wrapped = wrapped,
            Offset = offset,
            Amplitude = amplitude
        });
    }

    private static void shake_init(Window main)
    {
        UIElement root = main.Content as UIElement;
        if (!ReferenceEquals(GameMakerShakeWindow, main) ||
            !ReferenceEquals(GameMakerShakeRoot, root))
        {
            shake_restore();
            GameMakerShakeWindow = main;
            GameMakerShakeRoot = root;
            shake_add(root, 0.45);

            if (root is Panel rootPanel)
            {
                foreach (UIElement direct in rootPanel.Children)
                {
                    if (direct is not DockPanel dock)
                        continue;
                    foreach (UIElement region in dock.Children)
                        shake_add(region, region is Menu ? 1.0 : 0.85);
                }
            }

            if (root != null)
                shake_add_panels(root);
        }

        if (Application.Current == null)
            return;

        foreach (Window window in Application.Current.Windows)
        {
            if (ReferenceEquals(window, main) || !window.IsVisible || window.Owner != main)
                continue;

            string title = window.Title ?? string.Empty;
            if (title.IndexOf("Asset Browser", StringComparison.OrdinalIgnoreCase) >= 0 ||
                title.IndexOf("Resource Tree", StringComparison.OrdinalIgnoreCase) >= 0 ||
                title.IndexOf("Inspector", StringComparison.OrdinalIgnoreCase) >= 0 ||
                title.IndexOf("Output", StringComparison.OrdinalIgnoreCase) >= 0 ||
                title.IndexOf("Search", StringComparison.OrdinalIgnoreCase) >= 0)
                shake_add(window.Content as UIElement, 1.5);
        }
    }

    private static void shake_add_panels(UIElement root)
    {
        var pending = new Stack<DependencyObject>();
        pending.Push(root);
        int visited = 0;
        while (pending.Count > 0 && visited++ < 3200)
        {
            DependencyObject current = pending.Pop();
            if (current is FrameworkElement view)
            {
                if (view.Name is "MainTree" or "TabsGrid" or "CommandBox" or "SearchBox")
                    shake_add(view, view.Name == "MainTree" ? 1.7 : 1.0);
                else if (view is TabControl tabs)
                {
                    foreach (object item in tabs.Items)
                    {
                        if (item is not TabItem tab)
                            continue;
                        string header = tab.Header?.ToString() ?? string.Empty;
                        if (header.IndexOf("Asset Browser", StringComparison.OrdinalIgnoreCase) >= 0 ||
                            header.IndexOf("Resource Tree", StringComparison.OrdinalIgnoreCase) >= 0 ||
                            header.IndexOf("Inspector", StringComparison.OrdinalIgnoreCase) >= 0 ||
                            header.IndexOf("Output", StringComparison.OrdinalIgnoreCase) >= 0 ||
                            header.IndexOf("Search", StringComparison.OrdinalIgnoreCase) >= 0)
                        {
                            shake_add(view, 1.5);
                            break;
                        }
                    }
                }
            }

            int children;
            try
            {
                children = VisualTreeHelper.GetChildrenCount(current);
            }
            catch
            {
                continue;
            }
            for (int i = children - 1; i >= 0; i--)
                pending.Push(VisualTreeHelper.GetChild(current, i));
        }
    }

    private static void shake_burst()
    {
        if (GameMakerShakeTimer?.IsEnabled == true)
            GameMakerShakeBurstTicks = 10;
    }

    private static void shake_step()
    {
        Window main = Application.Current?.MainWindow;
        if (main == null || !main.IsVisible)
        {
            shake_stop();
            return;
        }

        if (++GameMakerShakeTicks % 22 == 0 ||
            !ReferenceEquals(main, GameMakerShakeWindow) ||
            !ReferenceEquals(main.Content, GameMakerShakeRoot))
            shake_init(main);

        double burst = GameMakerShakeBurstTicks > 0
            ? Math.Pow(GameMakerShakeBurstTicks / 10.0, 1.35)
            : 0;

        foreach (GameMakerShakeTarget target in GameMakerShakeTargets)
        {
            if (!target.Element.IsVisible ||
                !ReferenceEquals(target.Element.RenderTransform, target.Wrapped))
                continue;
            double amplitude = target.Amplitude + burst * (10.0 + target.Amplitude * 13.0);
            target.Offset.X = (Random.Shared.NextDouble() * 2 - 1) * amplitude;
            target.Offset.Y = (Random.Shared.NextDouble() * 2 - 1) * amplitude;
        }
        if (GameMakerShakeBurstTicks > 0)
            GameMakerShakeBurstTicks--;
        if (GameMakerShakeOneShot && GameMakerShakeBurstTicks == 0)
            shake_stop();
    }

    private static void shake_restore()
    {
        foreach (GameMakerShakeTarget target in GameMakerShakeTargets)
        {
            if (ReferenceEquals(target.Element.RenderTransform, target.Wrapped))
                target.Element.RenderTransform = target.Original;
        }
        GameMakerShakeTargets.Clear();
        GameMakerShakeWindow = null;
        GameMakerShakeRoot = null;
        GameMakerShakeTicks = 0;
        GameMakerShakeBurstTicks = 0;
    }

    internal static void shake_stop()
    {
        GameMakerShakeOneShot = false;
        GameMakerShakeTimer?.Stop();
        shake_restore();
    }
}
