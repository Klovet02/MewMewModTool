using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Shapes;
using System.Windows.Threading;
using UndertaleModLib;
using UndertaleModLib.Models;
using UndertaleModTool;

internal static class SpriteCollisionMaskEditor
{
    internal static bool show(Window owner, UndertaleData data, UndertaleSprite sprite)
    {
        if (data == null || sprite == null)
            return false;
        var document = new SpriteCollisionMaskDocument(data, sprite);
        List<byte[]> framePixels = null;
        try
        {
            var frames = NativeSpriteEditDocument.load(data, sprite);
            framePixels = frames.Frames.Select(frame => frame.Rgba).ToList();
        }
        catch (Exception ex)
        {
            System.Diagnostics.Debug.WriteLine("[MMMT] Collision mask preview: " + ex);
        }

        var window = new MewWindow
        {
            Title = "Collision Mask",
            Owner = owner,
            WindowStartupLocation = owner == null ? WindowStartupLocation.CenterScreen : WindowStartupLocation.CenterOwner,
            Width = 975,
            Height = 675,
            MinWidth = 740,
            MinHeight = 470,
            ShowInTaskbar = false
        };
        window.SetResourceReference(Window.BackgroundProperty, SystemColors.WindowBrushKey);


        var root = new DockPanel { Margin = new Thickness(10) };
        var footer = new StackPanel
        {
            Orientation = Orientation.Horizontal,
            HorizontalAlignment = HorizontalAlignment.Right,
            Margin = new Thickness(0, 10, 0, 0)
        };
        DockPanel.SetDock(footer, Dock.Bottom);
        root.Children.Add(footer);

        var apply = button("Apply");
        var cancel = button("Cancel");
        apply.MinWidth = 92;
        cancel.MinWidth = 92;
        cancel.Margin = new Thickness(8, 0, 0, 0);
        footer.Children.Add(apply);
        footer.Children.Add(cancel);

        var columns = new Grid();
        columns.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(255) });
        columns.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        root.Children.Add(columns);

        var settingsScroll = new ScrollViewer
        {
            VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
            HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled,
            Margin = new Thickness(0, 0, 10, 0)
        };
        var settings = new StackPanel();
        settingsScroll.Content = settings;
        Grid.SetColumn(settingsScroll, 0);
        columns.Children.Add(settingsScroll);

        TextBlock heading(string label)
        {
            return new TextBlock
            {
                Text = label,
                FontWeight = FontWeights.SemiBold,
                Margin = new Thickness(0, 8, 0, 5)
            };
        }

        TextBox number_box(int number)
        {
            var box = new TextBoxDark
            {
                Text = number.ToString(CultureInfo.CurrentCulture),
                Width = 90,
                MinHeight = 25,
                Margin = new Thickness(3, 2, 3, 2)
            };

            return box;
        }

        var mode = new ComboBoxDark { MinWidth = 195 };

        mode.Items.Add("Automatic");
        mode.Items.Add("Full Image");
        mode.Items.Add("Manual");
        mode.SelectedIndex = document.BoundingMode <= 2 ? (int)document.BoundingMode : 2;
        settings.Children.Add(heading("Mode"));
        settings.Children.Add(mode);

        var type = new ComboBoxDark { MinWidth = 195 };

        type.Items.Add("Rectangle");
        type.Items.Add("Precise");
        type.Items.Add("Rotated Rectangle");
        int maskTypeIndex = (int)document.MaskType;
        type.SelectedIndex = maskTypeIndex >= 0 && maskTypeIndex <= 2
            ? maskTypeIndex : 1;
        settings.Children.Add(heading("Type"));
        settings.Children.Add(type);

        var bounds = new Grid { Margin = new Thickness(0, 8, 0, 5) };
        bounds.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        bounds.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        bounds.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        bounds.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        bounds.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        bounds.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });

        TextBox BoundBox(string label, int row, int column, int value)
        {
            var slot = new StackPanel { Margin = new Thickness(0, 2, 0, 2) };
            slot.Children.Add(new TextBlock { Text = label });
            var box = number_box(value);
            slot.Children.Add(box);
            Grid.SetRow(slot, row);
            Grid.SetColumn(slot, column);
            bounds.Children.Add(slot);
            return box;
        }

        var left = BoundBox("Left", 0, 0, document.Left);
        var right = BoundBox("Right", 0, 1, document.Right);
        var top = BoundBox("Top", 1, 0, document.Top);
        var bottom = BoundBox("Bottom", 1, 1, document.Bottom);
        settings.Children.Add(bounds);

        var separate = new CheckBox
        {
            Content = "Per-frame masks",
            IsChecked = document.PerFrame,
            Margin = new Thickness(0, 10, 0, 5),
            IsEnabled = document.FrameCount > 1
        };

        settings.Children.Add(separate);

        settings.Children.Add(heading("Frame"));
        var playback = new WrapPanel { Orientation = Orientation.Horizontal };
        var previous = button("◀");
        previous.ToolTip = "Previous frame";
        var play = button("Play");
        play.ToolTip = "Play/pause animation";
        var next = button("▶");
        next.ToolTip = "Next frame";
        var speed = sprite_preview.create_speed_selector();
        var frameText = new TextBlock { VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(8, 0, 10, 0) };
        playback.Children.Add(previous);
        playback.Children.Add(play);
        playback.Children.Add(next);
        playback.Children.Add(speed);
        playback.Children.Add(frameText);
        settings.Children.Add(playback);
        previous.IsEnabled = play.IsEnabled = next.IsEnabled = speed.IsEnabled = document.FrameCount > 1;
        var animation = new DispatcherTimer(DispatcherPriority.Background);

        settings.Children.Add(heading("Tools"));
        var tools = new WrapPanel { Margin = new Thickness(0, 0, 0, 6) };
        var pencil = button("Pencil");
        var eraser = button("Eraser");
        pencil.MinWidth = 95;
        eraser.MinWidth = 95;
        eraser.Margin = new Thickness(6, 0, 0, 0);
        tools.Children.Add(pencil);
        tools.Children.Add(eraser);
        settings.Children.Add(tools);

        var generate = button("Generate Mask");
        generate.MinWidth = 196;
        generate.Margin = new Thickness(0, 4, 0, 4);
        generate.IsEnabled = framePixels != null && framePixels.Count == document.FrameCount &&
            document.MaskType != UndertaleSprite.SepMaskType.RotatedRect;
        settings.Children.Add(generate);

        var clear = button("Clear Mask");
        clear.MinWidth = 196;
        clear.Margin = new Thickness(0, 3, 0, 4);
        settings.Children.Add(clear);

        var previewPanel = new DockPanel();
        Grid.SetColumn(previewPanel, 1);
        columns.Children.Add(previewPanel);

        var view = new ScrollViewer
        {
            HorizontalScrollBarVisibility = ScrollBarVisibility.Auto,
            VerticalScrollBarVisibility = ScrollBarVisibility.Auto
        };
        view.SetResourceReference(Control.BackgroundProperty, SystemColors.ControlBrushKey);
        previewPanel.Children.Add(view);

        var canvas = new Canvas
        {
            Width = document.Width,
            Height = document.Height,
            Background = Brushes.Transparent,
            ClipToBounds = true
        };
        var background = new Image
        {
            Width = document.Width,
            Height = document.Height,
            Stretch = Stretch.None,
            IsHitTestVisible = false
        };
        RenderOptions.SetBitmapScalingMode(background, BitmapScalingMode.NearestNeighbor);
        canvas.Children.Add(background);

        var overlayPixels = new WriteableBitmap(document.Width, document.Height, 96, 96,
            PixelFormats.Bgra32, null);
        var overlay = new Image
        {
            Source = overlayPixels,
            Width = document.Width,
            Height = document.Height,
            Stretch = Stretch.None,
            IsHitTestVisible = false
        };
        RenderOptions.SetBitmapScalingMode(overlay, BitmapScalingMode.NearestNeighbor);
        canvas.Children.Add(overlay);

        var bounding = new System.Windows.Shapes.Rectangle
        {
            Stroke = Brushes.LimeGreen,
            StrokeThickness = 0.16,
            IsHitTestVisible = false
        };
        canvas.Children.Add(bounding);
        view.Content = canvas;

        bool maskEdited = false;
        bool painting = false;
        bool erase = false;
        int lastX = -1, lastY = -1;
        int currentFrame = 0;
        preview_zoom.init(view, canvas, 7, value => bounding.StrokeThickness = 1.1 / value, () => painting);
        smooth_scroll.init(settingsScroll, () => Settings.Instance.smooth_scroll_resources, nameof(Settings.smooth_scroll_resources));

        void refresh_bounds()
        {
            left.Text = document.Left.ToString(CultureInfo.CurrentCulture);
            right.Text = document.Right.ToString(CultureInfo.CurrentCulture);
            top.Text = document.Top.ToString(CultureInfo.CurrentCulture);
            bottom.Text = document.Bottom.ToString(CultureInfo.CurrentCulture);
            bounds.IsEnabled = mode.SelectedIndex == 2;
            bounding.Width = document.Right - document.Left + 1;
            bounding.Height = document.Bottom - document.Top + 1;
            Canvas.SetLeft(bounding, document.Left);
            Canvas.SetTop(bounding, document.Top);
        }

        void RefreshMaskRegion(int x0, int y0, int x1, int y1)
        {
            x0 = Math.Clamp(x0, 0, document.Width - 1);
            y0 = Math.Clamp(y0, 0, document.Height - 1);
            x1 = Math.Clamp(x1, 0, document.Width - 1);
            y1 = Math.Clamp(y1, 0, document.Height - 1);
            if (x0 > x1 || y0 > y1)
                return;
            int width = x1 - x0 + 1, height = y1 - y0 + 1;
            byte[] colors = new byte[checked(width * height * 4)];
            for (int y = 0; y < height; y++)
                for (int x = 0; x < width; x++)
                {
                    if (!document.get_pixel(currentFrame, x0 + x, y0 + y))
                        continue;
                    int pixel = (y * width + x) * 4;
                    colors[pixel] = 165;
                    colors[pixel + 1] = 200;
                    colors[pixel + 2] = 40;
                    colors[pixel + 3] = 158;
                }
            overlayPixels.WritePixels(new Int32Rect(x0, y0, width, height),
                colors, width * 4, 0);
        }

        void refresh_mask()
            => RefreshMaskRegion(0, 0, document.Width - 1, document.Height - 1);

        void refresh_frame()
        {
            if (framePixels == null || currentFrame >= framePixels.Count)
            {
                background.Source = null;
            }
            else
            {
                byte[] rgba = framePixels[currentFrame];
                byte[] bgra = new byte[rgba.Length];
                for (int i = 0; i < rgba.Length; i += 4)
                {
                    bgra[i] = rgba[i + 2];
                    bgra[i + 1] = rgba[i + 1];
                    bgra[i + 2] = rgba[i];
                    bgra[i + 3] = rgba[i + 3];
                }
                var image = BitmapSource.Create(document.Width, document.Height, 96, 96,
                    PixelFormats.Bgra32, null, bgra, document.Width * 4);
                image.Freeze();
                background.Source = image;
            }
            refresh_mask();
            frameText.Text = $"Frame {currentFrame + 1} / {document.FrameCount}";
        }

        bool commit_bounds()
        {
            if (mode.SelectedIndex != 2)
                return true;
            if (!int.TryParse(left.Text, NumberStyles.Integer, CultureInfo.CurrentCulture, out int l) ||
                !int.TryParse(top.Text, NumberStyles.Integer, CultureInfo.CurrentCulture, out int t) ||
                !int.TryParse(right.Text, NumberStyles.Integer, CultureInfo.CurrentCulture, out int r) ||
                !int.TryParse(bottom.Text, NumberStyles.Integer, CultureInfo.CurrentCulture, out int b) ||
                !document.set_bounds(l, t, r, b))
            {
                refresh_bounds();
                return false;
            }
            refresh_bounds();
            refresh_mask();
            return true;
        }

        foreach (TextBox input in new[] { left, top, right, bottom })
        {
            input.LostKeyboardFocus += (_, _) => commit_bounds();
            input.KeyDown += (_, e) =>
            {
                if (e.Key != Key.Enter)
                    return;
                commit_bounds();
                Keyboard.ClearFocus();
                e.Handled = true;
            };
        }

        mode.SelectionChanged += (_, _) =>
        {
            if (mode.SelectedIndex < 0)
                return;
            if (mode.SelectedIndex == 0 && framePixels == null && document.BoundingMode != 0)
            {
                mode.SelectedIndex = (int)document.BoundingMode;
                return;
            }
            document.BoundingMode = (uint)mode.SelectedIndex;
            if (mode.SelectedIndex == 1)
                document.set_bounds(0, 0, document.Width - 1, document.Height - 1);
            else if (mode.SelectedIndex == 0 && framePixels != null)
                document.auto_bounds(framePixels);
            refresh_bounds();
            refresh_mask();
        };

        type.SelectionChanged += (_, _) =>
        {
            if (type.SelectedIndex < 0)
                return;
            document.MaskType = (UndertaleSprite.SepMaskType)type.SelectedIndex;
            generate.IsEnabled = framePixels != null && framePixels.Count == document.FrameCount &&
                document.MaskType != UndertaleSprite.SepMaskType.RotatedRect;
        };

        separate.Checked += (_, _) =>
        {
            maskEdited = true;
            document.set_per_frame(true);
            refresh_mask();
        };
        separate.Unchecked += (_, _) =>
        {
            maskEdited = true;
            document.set_per_frame(false);
            refresh_mask();
        };

        void step(int amount)
        {
            if (document.FrameCount <= 1 || painting)
                return;
            currentFrame = (currentFrame + amount + document.FrameCount) % document.FrameCount;
            refresh_frame();
        }

        void stop_playback()
        {
            animation.Stop();
            play.Content = "Play";
        }

        void update_playback_interval()
        {
            double fps = sprite_preview.playback_fps(sprite.GMS2PlaybackSpeed,
                (int)sprite.GMS2PlaybackSpeedType, data.GeneralInfo?.GMS2FPS ?? 30);
            if (!double.IsFinite(fps) || fps < 0.1)
                fps = 15;
            animation.Interval = sprite_preview.preview_interval(Math.Clamp(1000 / fps, 16, 10000),
                sprite_preview.speed_multiplier(speed.SelectedIndex));
        }

        previous.Click += (_, _) => step(-1);
        next.Click += (_, _) => step(1);
        play.Click += (_, _) =>
        {
            if (animation.IsEnabled)
                stop_playback();
            else if (document.FrameCount > 1 && !painting)
            {
                update_playback_interval();
                animation.Start();
                play.Content = "Pause";
            }
        };
        speed.SelectionChanged += (_, _) =>
        {
            if (animation.IsEnabled)
                update_playback_interval();
        };
        animation.Tick += (_, _) => step(1);
        window.Closed += (_, _) => stop_playback();

        void select_tool(bool eraseTool)
        {
            erase = eraseTool;
            pencil.FontWeight = eraseTool ? FontWeights.Normal : FontWeights.SemiBold;
            eraser.FontWeight = eraseTool ? FontWeights.SemiBold : FontWeights.Normal;
        }

        pencil.Click += (_, _) => select_tool(false);
        eraser.Click += (_, _) => select_tool(true);

        void DrawLine(int x, int y)
        {
            if (document.MaskType != UndertaleSprite.SepMaskType.Precise)
            {
                document.MaskType = UndertaleSprite.SepMaskType.Precise;
                type.SelectedIndex = (int)UndertaleSprite.SepMaskType.Precise;
            }
            if (lastX < 0 || lastY < 0)
            {
                document.set_pixel(currentFrame, x, y, !erase);
                lastX = x;
                lastY = y;
                return;
            }
            int px = lastX, py = lastY;
            int dx = Math.Abs(x - px), dy = Math.Abs(y - py);
            int sx = px < x ? 1 : -1, sy = py < y ? 1 : -1;
            int err = dx - dy;
            while (true)
            {
                document.set_pixel(currentFrame, px, py, !erase);
                if (px == x && py == y)
                    break;
                int e2 = err * 2;
                if (e2 > -dy)
                {
                    err -= dy;
                    px += sx;
                }
                if (e2 < dx)
                {
                    err += dx;
                    py += sy;
                }
            }
            lastX = x;
            lastY = y;
        }

        void Paint(Point point)
        {
            int x = (int)Math.Floor(point.X);
            int y = (int)Math.Floor(point.Y);
            if (x < 0 || x >= document.Width || y < 0 || y >= document.Height)
                return;
            int priorX = lastX < 0 ? x : lastX;
            int priorY = lastY < 0 ? y : lastY;
            maskEdited = true;
            DrawLine(x, y);
            RefreshMaskRegion(Math.Min(priorX, x), Math.Min(priorY, y),
                Math.Max(priorX, x), Math.Max(priorY, y));
        }

        canvas.MouseLeftButtonDown += (_, e) =>
        {
            stop_playback();
            painting = true;
            lastX = lastY = -1;
            canvas.CaptureMouse();
            Paint(e.GetPosition(canvas));
            e.Handled = true;
        };
        canvas.MouseMove += (_, e) =>
        {
            if (!painting || e.LeftButton != MouseButtonState.Pressed)
                return;
            Paint(e.GetPosition(canvas));
            e.Handled = true;
        };
        canvas.MouseLeftButtonUp += (_, e) =>
        {
            painting = false;
            lastX = lastY = -1;
            canvas.ReleaseMouseCapture();
            e.Handled = true;
        };
        canvas.LostMouseCapture += (_, _) =>
        {
            painting = false;
            lastX = lastY = -1;
        };

        generate.Click += (_, _) =>
        {
            stop_playback();
            if (!commit_bounds() || framePixels == null || currentFrame >= framePixels.Count)
                return;
            if (document.BoundingMode == 0)
            {
                document.auto_bounds(framePixels);
                refresh_bounds();
            }
            maskEdited |= document.generate(currentFrame, framePixels[currentFrame]);
            refresh_mask();
        };
        clear.Click += (_, _) =>
        {
            stop_playback();
            document.MaskType = UndertaleSprite.SepMaskType.Precise;
            type.SelectedIndex = (int)UndertaleSprite.SepMaskType.Precise;
            maskEdited = true;
            document.clear(currentFrame);
            refresh_mask();
        };

        apply.Click += (_, _) =>
        {
            if (!commit_bounds())
                return;
            try
            {
                document.apply(preserveEmpty: !maskEdited && document.MaskType != UndertaleSprite.SepMaskType.Precise);
                window.DialogResult = true;
            }
            catch (Exception ex)
            {
                MessageBoxExtensions.ShowMewMewDialog(window, ex.Message,
                    "Collision Mask", MessageBoxButton.OK, MessageBoxImage.Error);
            }
        };
        cancel.Click += (_, _) => window.DialogResult = false;

        select_tool(false);
        refresh_bounds();
        refresh_frame();
        window.Content = root;
        return window.ShowDialog() == true;
    }

    private static ButtonDark button(string label)
    {
        var button = new ButtonDark
        {
            Content = label,
            Padding = new Thickness(10, 4, 10, 4),
            Margin = new Thickness(1, 1, 1, 1)
        };

        return button;
    }
}
