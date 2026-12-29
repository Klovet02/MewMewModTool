using System;
using System.Threading;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Globalization;
using System.Windows.Media.Imaging;
using UndertaleModLib.Models;

namespace UndertaleModTool;

public partial class UndertaleCodeEditor
{
    private const int min_hover_sprite_speed_step = -3;
    private const int max_hover_sprite_speed_step = 3;
    private Action refresh_hover_sprite_speed;

    private static int hover_speed_step()
        => Math.Clamp(Settings.Instance.TooltipSpriteSpeedStep, min_hover_sprite_speed_step, max_hover_sprite_speed_step);

    private static double hover_speed_value(int step)
        => step <= min_hover_sprite_speed_step ? 0.0 : sprite_preview.speed_for_step(step);

    private bool adjust_hover_speed(int direction)
    {
        if (direction == 0 || feather_tooltip?.IsOpen != true || refresh_hover_sprite_speed == null ||
            !DecompiledEditor.TextArea.TextView.IsMouseOver || !Settings.Instance.tooltip_hover ||
            !Settings.Instance.tooltip_sprite_preview || !Settings.Instance.tooltip_sprite_animate)
            return false;
        int current = hover_speed_step();
        int next = sprite_preview.adjust_speed_step(current, direction, min_hover_sprite_speed_step);
        if (next != current)
        {
            Settings.Instance.TooltipSpriteSpeedStep = next;
            Settings.Save();
        }
        refresh_hover_sprite_speed();
        return true;
    }

    private FrameworkElement make_hover_sprite(UndertaleSprite sprite, int frame = 0, bool showFrame = false, double previewScale = 1.0, bool showName = true)
    {
        if (sprite == null)
            return null;
        var bitmap = showFrame ? sprite_preview.get_preview(sprite, frame) : sprite_preview.get_preview(sprite);
        if (bitmap == null)
            return null;
        var panel = new StackPanel();
        if (showName)
        {
            panel.Children.Add(new TextBlock
            {
                Text = (sprite.Name?.Content ?? "") + (showFrame ? ": subimage " + frame : ""),
                Margin = new Thickness(0, 0, 0, 2),
                FontSize = 11,
            });
        }
        var image = new Image
        {
            Source = bitmap,
            MaxWidth = previewScale > 1.0 ? 192 : 128,
            MaxHeight = previewScale > 1.0 ? 192 : 128,
            Stretch = Stretch.Uniform,
            HorizontalAlignment = HorizontalAlignment.Left,
            SnapsToDevicePixels = true
        };
        if (previewScale > 0.0 && Math.Abs(previewScale - 1.0) > 0.000001)
        {
            image.Width = bitmap.PixelWidth * previewScale;
            image.Height = bitmap.PixelHeight * previewScale;
        }
        RenderOptions.SetBitmapScalingMode(image, BitmapScalingMode.NearestNeighbor);
        panel.Children.Add(image);
        if (!showFrame && Settings.Instance.tooltip_sprite_animate)
            enable_hover_sprite_animation(image, sprite, panel);
        return panel;
    }

    private void enable_hover_sprite_animation(Image image, UndertaleSprite sprite, StackPanel panel)
    {
        int frameCount = sprite?.Textures?.Count ?? 0;
        if (image == null || frameCount <= 1)
            return;

        double delayMs = Math.Clamp(4800.0 / frameCount, 180.0, 900.0);
        var timer = new System.Windows.Threading.DispatcherTimer(
            System.Windows.Threading.DispatcherPriority.Background, image.Dispatcher)
        {
            Interval = TimeSpan.FromMilliseconds(delayMs)
        };
        var speedHint = new TextBlock
        {
            FontSize = 11,
            Margin = new Thickness(0, 3, 0, 0),
        };
        panel.Children.Add(speedHint);
        void RefreshSpeed()
        {
            double speed = hover_speed_value(hover_speed_step());
            speedHint.Text = "[ − ]    " + speed.ToString("0.0#", CultureInfo.InvariantCulture) + "×    [ + ]\nShift + Scroll";
            if (speed <= 0.0)
            {
                timer.Stop();
                return;
            }
            timer.Interval = sprite_preview.preview_interval(delayMs, speed);
            if (image.IsLoaded && image.IsVisible && Settings.Instance.tooltip_sprite_animate && !timer.IsEnabled)
                timer.Start();
        }
        refresh_hover_sprite_speed += RefreshSpeed;
        RefreshSpeed();

        int currentFrame = 0;
        int generation = 0;
        bool decoding = false;
        timer.Tick += (_, _) =>
        {
            if (!image.IsLoaded || !image.IsVisible ||
                !Settings.Instance.tooltip_hover ||
                !Settings.Instance.tooltip_sprite_preview ||
                !Settings.Instance.tooltip_sprite_animate ||
                hover_speed_step() <= min_hover_sprite_speed_step)
            {
                timer.Stop();
                return;
            }
            if (decoding)
                return;

            int nextFrame = (currentFrame + 1) % frameCount;
            if (sprite.Textures == null || sprite.Textures.Count != frameCount ||
                sprite.Textures[nextFrame]?.Texture == null)
            {
                currentFrame = nextFrame;
                return;
            }

            BitmapImage cached = sprite_preview.get_cached(sprite, nextFrame);
            if (cached != null)
            {
                image.Source = cached;
                currentFrame = nextFrame;
                return;
            }

            decoding = true;
            int requestGeneration = generation;
            ThreadPool.QueueUserWorkItem(_ =>
            {
                BitmapImage decoded = null;
                try
                {
                    decoded = sprite_preview.get_preview(sprite, nextFrame);
                }
                catch
                {
                }
                try
                {
                    image.Dispatcher.BeginInvoke(new Action(() =>
                    {
                        if (generation != requestGeneration)
                            return;
                        decoding = false;
                        if (!timer.IsEnabled || !image.IsLoaded || !image.IsVisible ||
                            !Settings.Instance.tooltip_sprite_animate)
                            return;
                        currentFrame = nextFrame;
                        if (decoded != null)
                            image.Source = decoded;
                    }), System.Windows.Threading.DispatcherPriority.Background);
                }
                catch
                {
                }
            });
        };

        image.Loaded += (_, _) =>
        {
            if (Settings.Instance.tooltip_sprite_animate && hover_speed_step() > min_hover_sprite_speed_step)
                timer.Start();
        };
        image.Unloaded += (_, _) =>
        {
            generation++;
            decoding = false;
            timer.Stop();
        };
    }

}
