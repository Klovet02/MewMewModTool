using System;
using System.Diagnostics;
using System.Globalization;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using UndertaleModLib.Models;
using UndertaleModTool;

internal static class TileAnimationEditor
{
    internal static bool CanOpen(UndertaleBackground background) =>
        background?.Texture?.TexturePage != null && background.GMS2TileWidth > 0 &&
        background.GMS2TileHeight > 0 && background.GMS2TileColumns > 0 &&
        background.GMS2TileIds != null &&
        TileAnimationDocument.IsSupported(background.GMS2TileCount, background.GMS2ItemsPerTileCount, background.GMS2TileIds.Count);

    internal static bool Show(Window owner, UndertaleBackground background, int selectedIndex, Func<bool> isCurrent)
    {
        if (!CanOpen(background) || !isCurrent())
            return false;
        var document = TileAnimationDocument.create_anim(background.GMS2TileCount, background.GMS2ItemsPerTileCount,
            background.GMS2FrameLength, background.GMS2TileIds.Select(tile => tile.ID));
        if (document == null)
            return false;
        BitmapSource atlas;
        try
        {
            atlas = new UndertaleCachedImageLoader().Convert(background.Texture, typeof(ImageSource), "nocache", CultureInfo.InvariantCulture) as BitmapSource;
        }
        catch (Exception ex)
        {
            Debug.WriteLine(ex);
            return false;
        }
        if (atlas == null)
            return false;

        var window = new MewWindow
        {
            Title = "Tile Animation",
            Owner = owner,
            WindowStartupLocation = owner == null ? WindowStartupLocation.CenterScreen : WindowStartupLocation.CenterOwner,
            Width = 1000,
            Height = 690,
            MinWidth = 640,
            MinHeight = 460,
            ShowInTaskbar = false
        };
        window.SetResourceReference(Window.BackgroundProperty, SystemColors.WindowBrushKey);
        window.SetResourceReference(Window.ForegroundProperty, SystemColors.ControlTextBrushKey);

        var root = new DockPanel { Margin = new Thickness(10) };
        var footer = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right, Margin = new Thickness(0, 6, 0, 0) };
        var apply = MakeButton("Apply");
        var cancel = MakeButton("Cancel");
        apply.MinWidth = cancel.MinWidth = 90;
        footer.Children.Add(apply);
        footer.Children.Add(cancel);
        DockPanel.SetDock(footer, Dock.Bottom);
        root.Children.Add(footer);

        var framesPanel = new StackPanel();
        framesPanel.Children.Add(Label("Frames"));
        var frameList = new ListBox { Height = 108, SelectionMode = SelectionMode.Single };
        var items = new FrameworkElementFactory(typeof(StackPanel));
        items.SetValue(StackPanel.OrientationProperty, Orientation.Horizontal);
        frameList.ItemsPanel = new ItemsPanelTemplate(items);
        ScrollViewer.SetHorizontalScrollBarVisibility(frameList, ScrollBarVisibility.Auto);
        ScrollViewer.SetVerticalScrollBarVisibility(frameList, ScrollBarVisibility.Disabled);
        frameList.SetResourceReference(Control.BackgroundProperty, SystemColors.ControlBrushKey);
        frameList.SetResourceReference(Control.ForegroundProperty, SystemColors.ControlTextBrushKey);
        frameList.SetResourceReference(Control.BorderBrushProperty, SystemColors.ActiveBorderBrushKey);
        framesPanel.Children.Add(frameList);
        DockPanel.SetDock(framesPanel, Dock.Bottom);
        root.Children.Add(framesPanel);

        var content = new Grid();
        content.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(210) });
        content.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        root.Children.Add(content);
        var controls = new StackPanel { Margin = new Thickness(0, 0, 8, 0) };
        content.Children.Add(controls);
        controls.Children.Add(Label("Tile IDs"));
        var tilePicker = new ComboBoxDark
        {
            ItemsSource = Enumerable.Range(0, document.TileCount).Select(tile => document.Get(tile, 0)).ToArray(),
            IsTextSearchEnabled = true
        };
        controls.Children.Add(tilePicker);
        controls.Children.Add(Label("Frame Count"));
        var countBox = NumberBox(document.FrameCount.ToString(CultureInfo.InvariantCulture));
        controls.Children.Add(countBox);
        controls.Children.Add(Label("FPS"));
        string initialFps = document.FrameLength > 0
            ? (1000000.0 / document.FrameLength).ToString("0.##########", CultureInfo.InvariantCulture)
            : "0";
        var fpsBox = NumberBox(initialFps);
        controls.Children.Add(fpsBox);
        var play = MakeButton("▶");
        controls.Children.Add(play);
        var animation = new Image { Width = 176, Height = 176, Stretch = Stretch.Uniform, Margin = new Thickness(4, 12, 4, 4) };
        RenderOptions.SetBitmapScalingMode(animation, BitmapScalingMode.NearestNeighbor);
        controls.Children.Add(animation);

        var atlasPanel = new DockPanel();
        Grid.SetColumn(atlasPanel, 1);
        content.Children.Add(atlasPanel);
        var zoomBar = new WrapPanel();
        DockPanel.SetDock(zoomBar, Dock.Top);
        atlasPanel.Children.Add(zoomBar);
        var scroll = new ScrollViewer
        {
            HorizontalScrollBarVisibility = ScrollBarVisibility.Auto,
            VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
            CanContentScroll = false
        };
        var sourceImage = new Image
        {
            Source = atlas,
            Width = atlas.PixelWidth,
            Height = atlas.PixelHeight,
            HorizontalAlignment = HorizontalAlignment.Left,
            VerticalAlignment = VerticalAlignment.Top,
            Stretch = Stretch.Fill,
            SnapsToDevicePixels = true
        };
        RenderOptions.SetBitmapScalingMode(sourceImage, BitmapScalingMode.NearestNeighbor);
        var scale = new ScaleTransform(1, 1);
        sourceImage.LayoutTransform = scale;
        scroll.Content = sourceImage;
        atlasPanel.Children.Add(scroll);

        void SetScale(double factor)
        {
            scale.ScaleX = scale.ScaleY = Math.Clamp(factor, 0.03125, 32);
        }
        void Fit()
        {
            if (scroll.ViewportWidth <= 0 || scroll.ViewportHeight <= 0)
                return;
            double factor = Math.Min(scroll.ViewportWidth / atlas.PixelWidth, scroll.ViewportHeight / atlas.PixelHeight);
            SetScale(factor >= 1 ? Math.Floor(factor) : factor);
        }
        void Zoom(int direction) => SetScale(direction > 0 ? Math.Max(1, Math.Floor(scale.ScaleX) + 1)
            : scale.ScaleX > 1 ? Math.Max(1, Math.Ceiling(scale.ScaleX) - 1) : scale.ScaleX / 2);
        var minus = MakeButton("−", "Zoom Out");
        var plus = MakeButton("+", "Zoom In");
        var fit = MakeButton("Fit", "Fit to View");
        minus.Click += (_, _) => Zoom(-1);
        plus.Click += (_, _) => Zoom(1);
        fit.Click += (_, _) => Fit();
        zoomBar.Children.Add(minus);
        zoomBar.Children.Add(plus);
        zoomBar.Children.Add(fit);
        scroll.PreviewMouseWheel += (_, e) =>
        {
            if ((Keyboard.Modifiers & ModifierKeys.Control) == 0)
                return;
            Zoom(e.Delta > 0 ? 1 : -1);
            e.Handled = true;
        };

        var texture = background.Texture;
        uint tileWidth = background.GMS2TileWidth, tileHeight = background.GMS2TileHeight,
            columns = background.GMS2TileColumns, borderX = background.GMS2OutputBorderX,
            borderY = background.GMS2OutputBorderY;
        double strideX = background.GMS2TileWidth + 2.0 * background.GMS2OutputBorderX;
        double strideY = background.GMS2TileHeight + 2.0 * background.GMS2OutputBorderY;
        var crops = new System.Collections.Generic.Dictionary<uint, BitmapSource>();
        BitmapSource Crop(uint id)
        {
            if (id == 0 || id >= document.TileCount)
                return null;
            if (crops.TryGetValue(id, out BitmapSource cached))
                return cached;
            double x = id % background.GMS2TileColumns * strideX + background.GMS2OutputBorderX;
            double y = id / background.GMS2TileColumns * strideY + background.GMS2OutputBorderY;
            if (x < 0 || y < 0 || x + background.GMS2TileWidth > atlas.PixelWidth ||
                y + background.GMS2TileHeight > atlas.PixelHeight)
                return null;
            var crop = new CroppedBitmap(atlas, new Int32Rect((int)x, (int)y, (int)background.GMS2TileWidth, (int)background.GMS2TileHeight));
            crop.Freeze();
            if (crops.Count < 4096)
                crops[id] = crop;
            return crop;
        }

        var timer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(16) };
        var clock = new Stopwatch();
        bool rebuilding = false;
        int Row() => Math.Max(0, tilePicker.SelectedIndex);
        int Frame() => Math.Max(0, frameList.SelectedIndex);
        void Stop()
        {
            timer.Stop();
            clock.Reset();
            play.Content = "▶";
            animation.Source = Crop(document.Get(Row(), Math.Min(Frame(), document.FrameCount - 1)));
        }
        void RefreshFrames(int selection)
        {
            rebuilding = true;
            try
            {
                frameList.Items.Clear();
                for (int i = 0; i < document.FrameCount; i++)
                {
                    uint id = document.Get(Row(), i);
                    var card = new StackPanel { Width = 64, Margin = new Thickness(2) };
                    var image = new Image { Source = Crop(id), Width = 60, Height = 60, Stretch = Stretch.Uniform };
                    RenderOptions.SetBitmapScalingMode(image, BitmapScalingMode.NearestNeighbor);
                    card.Children.Add(image);
                    var number = new TextBlock { Text = (i + 1).ToString(CultureInfo.InvariantCulture) + ": " + id.ToString(CultureInfo.InvariantCulture), HorizontalAlignment = HorizontalAlignment.Center };
                    card.Children.Add(number);
                    frameList.Items.Add(card);
                }
                frameList.SelectedIndex = Math.Clamp(selection, 0, document.FrameCount - 1);
                frameList.ScrollIntoView(frameList.SelectedItem);
            }
            finally
            {
                rebuilding = false;
            }
            Stop();
        }

        string lastFps = initialFps;
        bool ReadFields()
        {
            if (!int.TryParse(countBox.Text, NumberStyles.Integer, CultureInfo.InvariantCulture, out int count))
                return false;
            string fps = fpsBox.Text.Trim();
            double parsed = 0;
            if (fps != lastFps && (!double.TryParse(fps, NumberStyles.Float, CultureInfo.InvariantCulture, out parsed) ||
                !double.IsFinite(parsed) || parsed <= 0 || Math.Round(1000000.0 / parsed) < 1 ||
                Math.Round(1000000.0 / parsed) >= long.MaxValue))
                return false;
            int previous = document.FrameCount;
            if (!document.Resize(count))
                return false;
            if (fps != lastFps)
            {
                if (!document.SetFps(parsed))
                    return false;
                lastFps = fps;
            }
            if (previous != document.FrameCount)
                RefreshFrames(Frame());
            return true;
        }
        void CommitFields()
        {
            if (!ReadFields())
            {
                countBox.Text = document.FrameCount.ToString(CultureInfo.InvariantCulture);
                fpsBox.Text = lastFps;
            }
            Stop();
        }
        foreach (var field in new[] { countBox, fpsBox })
        {
            field.LostKeyboardFocus += (_, _) => CommitFields();
            field.KeyDown += (_, e) =>
            {
                if (e.Key == Key.Enter)
                {
                    CommitFields();
                    e.Handled = true;
                }
            };
        }
        tilePicker.SelectionChanged += (_, _) => RefreshFrames(0);
        frameList.SelectionChanged += (_, _) =>
        {
            if (!rebuilding)
                Stop();
        };
        sourceImage.MouseLeftButtonDown += (_, e) =>
        {
            Point point = e.GetPosition(sourceImage);
            long x = (long)Math.Floor(point.X / strideX), y = (long)Math.Floor(point.Y / strideY);
            if (x < 0 || y < 0 || x >= background.GMS2TileColumns)
                return;
            long id = y * background.GMS2TileColumns + x;
            if (id < 0 || id >= document.TileCount)
                return;
            int frame = Frame();
            if (frame == 0)
            {
                int row = document.FindLogicalTile((uint)id);
                if (row >= 0)
                    tilePicker.SelectedIndex = row;
            }
            else if (document.Set(Row(), frame, (uint)id))
                RefreshFrames(frame);
        };
        timer.Tick += (_, _) =>
        {
            if (document.FrameLength <= 0)
                return;
            int frame = (int)(Math.Floor(clock.Elapsed.TotalMilliseconds * 1000 / document.FrameLength) % document.FrameCount);
            animation.Source = Crop(document.Get(Row(), frame));
        };
        play.Click += (_, _) =>
        {
            if (timer.IsEnabled)
                Stop();
            else if (document.FrameLength > 0)
            {
                clock.Restart();
                play.Content = "■";
                timer.Start();
            }
        };

        bool changed = false;
        apply.Click += (_, _) =>
        {
            if (!ReadFields())
                return;
            if (!isCurrent() || !ReferenceEquals(texture, background.Texture) ||
                tileWidth != background.GMS2TileWidth || tileHeight != background.GMS2TileHeight ||
                columns != background.GMS2TileColumns || borderX != background.GMS2OutputBorderX ||
                borderY != background.GMS2OutputBorderY || background.GMS2TileIds == null ||
                !document.Matches(background.GMS2TileCount, background.GMS2ItemsPerTileCount,
                background.GMS2FrameLength, background.GMS2TileIds.Select(tile => tile.ID)))
                return;
            if (document.Changed)
            {
                var replacement = document.ToArray().Select(id => new UndertaleBackground.TileID { ID = id }).ToList();
                var oldIds = background.GMS2TileIds;
                uint oldCount = background.GMS2ItemsPerTileCount;
                long oldLength = background.GMS2FrameLength;
                try
                {
                    background.GMS2TileIds = new(replacement);
                    background.GMS2ItemsPerTileCount = (uint)document.FrameCount;
                    background.GMS2FrameLength = document.FrameLength;
                    changed = true;
                }
                catch
                {
                    background.GMS2TileIds = oldIds;
                    background.GMS2ItemsPerTileCount = oldCount;
                    background.GMS2FrameLength = oldLength;
                    throw;
                }
            }
            window.DialogResult = true;
        };
        cancel.Click += (_, _) => window.DialogResult = false;
        cancel.IsCancel = true;
        window.Closed += (_, _) => timer.Stop();
        window.Content = root;
        tilePicker.SelectedIndex = Math.Clamp(selectedIndex < 0 ? 0 : selectedIndex / document.FrameCount, 0, document.TileCount - 1);
        RefreshFrames(selectedIndex < 0 ? 0 : selectedIndex % document.FrameCount);
        window.Loaded += (_, _) => window.Dispatcher.BeginInvoke(new Action(Fit), DispatcherPriority.Loaded);
        window.ShowDialog();
        return changed;
    }

    private static TextBlock Label(string text) => new()
    {
        Text = text,
        Margin = new Thickness(2, 6, 2, 3),
        FontWeight = FontWeights.SemiBold
    };

    private static TextBox NumberBox(string value)
    {
        var box = new TextBoxDark { Text = value, Margin = new Thickness(2), MinHeight = 24 };
        return box;
    }

    private static ButtonDark MakeButton(string text, string tooltip = null)
    {
        var button = new ButtonDark { Content = text, ToolTip = tooltip, Margin = new Thickness(2), Padding = new Thickness(8, 4, 8, 4) };
        return button;
    }
}
