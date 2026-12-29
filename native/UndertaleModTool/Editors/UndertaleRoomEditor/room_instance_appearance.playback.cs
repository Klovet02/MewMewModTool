using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using System.Runtime.CompilerServices;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Data;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Shapes;
using System.Windows.Threading;
using UndertaleModLib.Models;
using GameObject = UndertaleModLib.Models.UndertaleRoom.GameObject;
using SpriteInstance = UndertaleModLib.Models.UndertaleRoom.SpriteInstance;

namespace UndertaleModTool;

internal sealed partial class RoomInstanceAppearance
{
    private static readonly ConditionalWeakTable<FrameworkElement, RoomPlayback> Playbacks = new();

    internal static void set_playback(FrameworkElement editor, bool enabled, Action onFailure = null)
    {
        if (editor == null)
            return;
        if (enabled)
            Playbacks.GetValue(editor, key => new RoomPlayback(key)).start(onFailure);
        else if (Playbacks.TryGetValue(editor, out var playback))
            playback.stop();
    }

    private sealed class RoomPlayback
    {
        private readonly FrameworkElement editor;
        private readonly DispatcherTimer timer;
        private readonly Stopwatch elapsed = new();
        private readonly List<(Rectangle Rectangle, int Count, double Fps)> active = new();
        private readonly HashSet<Rectangle> known = new();
        private double nextDiscovery;
        private Action onFailure;

        internal RoomPlayback(FrameworkElement editor)
        {
            this.editor = editor;
            timer = new DispatcherTimer(DispatcherPriority.Background, editor.Dispatcher) { Interval = TimeSpan.FromMilliseconds(1000.0 / 30) };
            timer.Tick += (_, _) => tick();
            editor.Unloaded += (_, _) => stop();
            editor.IsVisibleChanged += (_, _) =>
            {
                if (!editor.IsVisible)
                    stop();
            };
            editor.DataContextChanged += (_, _) =>
            {
                reset_frames(restoreNative: true);
                known.Clear();
                active.Clear();
                nextDiscovery = 0;
                if (timer.IsEnabled) elapsed.Restart();
            };
            editor.PreviewMouseDown += (_, e) =>
            {
                if (timer.IsEnabled && e.ChangedButton == MouseButton.Left &&
                    editor.FindName("RoomGraphicsScroll") is ScrollViewer scroll && scroll.IsMouseOver)
                    reset_frames();
            };
        }

        internal void start(Action onFailure)
        {
            this.onFailure = onFailure;
            if (timer.IsEnabled || !editor.IsLoaded || !editor.IsVisible)
                return;
            elapsed.Restart();
            nextDiscovery = 0;
            timer.Start();
        }

        internal void stop()
        {
            timer.Stop();
            elapsed.Reset();
            reset_frames(restoreNative: true);
            active.Clear();
            known.Clear();
        }

        private static void reset_frame(Rectangle rectangle, bool restoreNative = false)
        {
            if (rectangle.ReadLocalValue(PlaybackFrameOffsetProperty) != DependencyProperty.UnsetValue)
                rectangle.ClearValue(PlaybackFrameOffsetProperty);
            if (restoreNative)
                restore_sprite_instance_bindings(rectangle);
        }

        private void reset_frames(bool restoreNative = false)
        {
            foreach (Rectangle rectangle in known)
                reset_frame(rectangle, restoreNative);
        }

        private void discover(DependencyObject root)
        {
            if (root is UIElement element && !element.IsVisible)
                return;
            if (root is Rectangle rectangle && (rectangle.DataContext is GameObject || rectangle.DataContext is SpriteInstance))
                known.Add(rectangle);
            for (int i = 0; i < VisualTreeHelper.GetChildrenCount(root); i++)
                discover(VisualTreeHelper.GetChild(root, i));
        }

        private void refresh_candidates(ScrollViewer scroll)
        {
            active.Clear();
            var previous = known.ToArray();
            known.Clear();
            discover(scroll);
            foreach (Rectangle rectangle in previous)
                if (!known.Contains(rectangle)) reset_frame(rectangle, restoreNative: true);
            var data = (Application.Current?.MainWindow as MainWindow)?.Data;
            double gameFps = data?.GeneralInfo?.GMS2FPS ?? 30;
            if (!double.IsFinite(gameFps) || gameFps < 1) gameFps = 30;
            bool hasInstanceSpeed = data?.IsVersionAtLeast(2, 2, 2, 302) == true;
            bool hasSpriteSpeed = data?.IsVersionAtLeast(2, 0) == true;
            var viewport = new Rect(0, 0, scroll.ViewportWidth, scroll.ViewportHeight);
            foreach (Rectangle rectangle in known)
            {
                if (!rectangle.IsVisible || !rectangle.IsLoaded || !scroll.IsAncestorOf(rectangle))
                {
                    reset_frame(rectangle);
                    continue;
                }
                Rect bounds = rectangle.TransformToAncestor(scroll).TransformBounds(new Rect(rectangle.RenderSize));
                if (!viewport.IntersectsWith(bounds))
                {
                    reset_frame(rectangle);
                    continue;
                }
                UndertaleSprite sprite;
                double fps;
                if (rectangle.DataContext is GameObject instance)
                {
                    sprite = find_sprite_tex(instance);
                    fps = sprite == null ? 0 : hasSpriteSpeed
                        ? sprite_preview.playback_fps(sprite.GMS2PlaybackSpeed, (int)sprite.GMS2PlaybackSpeedType, gameFps)
                        : 15;
                    if (hasInstanceSpeed) fps *= instance.ImageSpeed;
                }
                else if (rectangle.DataContext is SpriteInstance spriteInstance)
                {
                    sprite = spriteInstance.Sprite;
                    fps = sprite_preview.playback_fps(spriteInstance.AnimationSpeed, (int)spriteInstance.AnimationSpeedType, gameFps);
                }
                else continue;
                int count = sprite?.Textures?.Count ?? 0;
                if (count > 1 && double.IsFinite(fps) && fps != 0)
                {
                    attach(rectangle, includeSpriteInstances: true);
                    if (rectangle.Fill is ImageBrush brush && BindingOperations.GetMultiBinding(brush, ImageBrush.ImageSourceProperty)?.Converter is AppearanceConverter)
                        active.Add((rectangle, count, fps));
                }
                else
                    reset_frame(rectangle);
            }
        }

        private void tick()
        {
            if (!editor.IsLoaded || !editor.IsVisible || editor.FindName("RoomGraphicsScroll") is not ScrollViewer scroll)
            {
                stop();
                return;
            }
            if (Mouse.LeftButton == MouseButtonState.Pressed && scroll.IsMouseOver)
                return;
            try
            {
                double seconds = elapsed.Elapsed.TotalSeconds;
                if (seconds >= nextDiscovery)
                {
                    refresh_candidates(scroll);
                    nextDiscovery = seconds + 0.5;
                }
                foreach (var item in active)
                {
                    if (!item.Rectangle.IsLoaded || !item.Rectangle.IsVisible)
                        continue;
                    int offset = (int)(Math.Truncate(seconds * item.Fps) % item.Count);
                    if ((int)item.Rectangle.GetValue(PlaybackFrameOffsetProperty) != offset)
                        item.Rectangle.SetValue(PlaybackFrameOffsetProperty, offset);
                }
            }
            catch (Exception ex)
            {
                stop();
                error_log.Report(nameof(tick) + ": ", ex);
                onFailure?.Invoke();
            }
        }
    }
}
