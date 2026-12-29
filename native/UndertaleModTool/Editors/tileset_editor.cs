using System;
using System.Linq;
using UndertaleModTool;
using System.Runtime.CompilerServices;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Shapes;
using UndertaleModLib;
using UndertaleModLib.Models;

internal static class tileset_editor
{
    private static readonly ConditionalWeakTable<UserControl, State> States = new();

    internal static void init(FrameworkElement element, Func<UndertaleData> getData)
    {
        if (element is not UndertaleBackgroundEditor editor ||
            getData()?.IsVersionAtLeast(2, 0) != true ||
            editor.DataContext is not UndertaleBackground ||
            States.TryGetValue(editor, out _))
            return;
        if (editor.Content is not Grid root ||
            editor.FindName("BGTexture") is not Canvas canvas ||
            editor.FindName("TileIdList") is not DataGrid ids ||
            root.Children.OfType<Viewbox>().FirstOrDefault(v => ReferenceEquals(v.Child, canvas)) is not Viewbox box ||
            ids.Parent is not Grid properties)
            return;
        var label = properties.Children.OfType<TextBlock>().FirstOrDefault(t => Grid.GetRow(t) == Grid.GetRow(ids) && Grid.GetColumn(t) == 0);
        var hint = properties.Children.OfType<TextBlock>().FirstOrDefault(t => Grid.GetRow(t) > Grid.GetRow(ids));
        var state = new State(editor, root, properties, box, canvas, ids, label, hint, getData);
        States.Add(editor, state);
        state.Attach();
    }

    private sealed class State
    {
        private readonly UndertaleBackgroundEditor editor;
        private readonly Grid root, properties;
        private readonly Viewbox box;
        private readonly Canvas canvas;
        private readonly DataGrid ids;
        private readonly TextBlock label, hint;
        private readonly Func<UndertaleData> getData;
        private readonly ScrollViewer scroll = new()
        {
            HorizontalScrollBarVisibility = ScrollBarVisibility.Auto,
            VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
            CanContentScroll = false,
            HorizontalContentAlignment = HorizontalAlignment.Left,
            VerticalContentAlignment = VerticalAlignment.Top,
            Background = new SolidColorBrush(Color.FromRgb(32, 32, 36)),
            Height = 700,
            VerticalAlignment = VerticalAlignment.Top
        };
        private readonly DockPanel preview = new() { Margin = new Thickness(4), VerticalAlignment = VerticalAlignment.Top };
        private readonly StackPanel list = new() { Margin = new Thickness(4) };
        private readonly TextBlock heading = new() { Text = "Tile Properties", FontWeight = FontWeights.SemiBold, Margin = new Thickness(4) };
        private readonly TileGrid overlay = new();
        private readonly ScaleTransform scale = new(1, 1);
        private readonly Image fit_icon = new() { Width = 16, Height = 16, Stretch = Stretch.Uniform };
        private readonly Image reset_icon = new() { Width = 16, Height = 16, Stretch = Stretch.Uniform };
        private readonly TextBlock zoom_label = new() { VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(4, 0, 6, 2) };
        private readonly Rectangle selection = new()
        {
            Stroke = new SolidColorBrush(Color.FromRgb(255, 70, 175)),
            Fill = new SolidColorBrush(Color.FromArgb(40, 230, 0, 140)),
            StrokeThickness = 2,
            Visibility = Visibility.Hidden,
            IsHitTestVisible = false,
            SnapsToDevicePixels = true
        };
        private readonly Rectangle originalSelection;
        private readonly Border textureBorder;
        private readonly double originalSelectionOpacity;
        private readonly Thickness originalMargin;
        private readonly GridLength propertyLabelWidth, propertyValueWidth;
        private readonly Brush checker = room_tiles_panel.create_checker_brush(Color.FromRgb(56, 56, 62), Color.FromRgb(74, 74, 82));
        private bool panning;
        private Point pan_start;
        private readonly ColumnDefinition previewColumn = new();
        private Button animationButton;
        private readonly TextBox[] countFields;
        private readonly bool[] originalCountReadOnly;
        private readonly bool originalCanAdd, originalCanDelete;
        private bool? wide;
        private bool fitting = true;
        private bool applied;
        private bool hooks;
        private readonly (UIElement Child, int Row)[] originalRows;
        private readonly int listRow;
        private readonly int listColumn;
        private readonly int labelRow;
        private readonly int labelColumn;
        private readonly Visibility hintVisibility;
        private readonly GridLength leftWidth, rightWidth;
        private readonly Transform originalTransform;
        private readonly HorizontalAlignment originalHorizontalAlignment;
        private readonly VerticalAlignment originalVerticalAlignment;

        internal State(UndertaleBackgroundEditor editor, Grid root, Grid properties, Viewbox box, Canvas canvas,
            DataGrid ids, TextBlock label, TextBlock hint, Func<UndertaleData> getData)
        {
            this.editor = editor;
            this.root = root;
            this.properties = properties;
            this.box = box;
            this.canvas = canvas;
            this.ids = ids;
            this.label = label;
            this.hint = hint;
            this.getData = getData;
            originalRows = root.Children.Cast<UIElement>().Select(child => (child, Grid.GetRow(child))).ToArray();
            listRow = Grid.GetRow(ids);
            listColumn = Grid.GetColumn(ids);
            labelRow = label == null ? 0 : Grid.GetRow(label);
            labelColumn = label == null ? 0 : Grid.GetColumn(label);
            hintVisibility = hint?.Visibility ?? Visibility.Visible;
            leftWidth = root.ColumnDefinitions[0].Width;
            rightWidth = root.ColumnDefinitions[1].Width;
            originalTransform = canvas.LayoutTransform;
            originalMargin = canvas.Margin;
            originalSelection = editor.FindName("TileRectangle") as Rectangle;
            originalSelectionOpacity = originalSelection?.Opacity ?? 1;
            textureBorder = canvas.Children.OfType<Border>().FirstOrDefault();
            propertyLabelWidth = properties.ColumnDefinitions[0].Width;
            propertyValueWidth = properties.ColumnDefinitions[1].Width;
            originalHorizontalAlignment = canvas.HorizontalAlignment;
            originalVerticalAlignment = canvas.VerticalAlignment;
            countFields = properties.Children.OfType<TextBox>()
                .Where(field =>
                {
                    string path = System.Windows.Data.BindingOperations.GetBinding(field, TextBox.TextProperty)?.Path?.Path;
                    return path == "GMS2ItemsPerTileCount" || path == "GMS2TileCount";
                }).ToArray();
            originalCountReadOnly = countFields.Select(field => field.IsReadOnly).ToArray();
            originalCanAdd = ids.CanUserAddRows;
            originalCanDelete = ids.CanUserDeleteRows;
        }

        internal void Attach()
        {
            if (!hooks)
            {
                hooks = true;
                editor.DataContextChanged += (_, _) =>
                {
                    editor.Dispatcher.BeginInvoke(new Action(() =>
                    {
                        if (getData()?.IsVersionAtLeast(2, 0) == true && editor.DataContext is UndertaleBackground)
                        {
                            Attach();
                            fitting = true;
                            reset_pan();
                            refresh_icons();
                            Refresh();
                        }
                        else
                            Restore();
                    }));
                };
                editor.Loaded += (_, _) =>
                {
                    if (applied)
                    {
                        refresh_icons();
                        Refresh();
                    }
                };
                editor.Unloaded += (_, _) => end_pan();
                root.SizeChanged += (_, _) =>
                {
                    if (applied)
                        Arrange();
                };
                scroll.SizeChanged += (_, _) =>
                {
                    if (applied && fitting)
                        Fit();
                };
                canvas.SizeChanged += (_, _) =>
                {
                    if (applied)
                        Refresh();
                };
                editor.LostKeyboardFocus += (_, _) =>
                {
                    if (applied)
                        Refresh();
                };
                ids.SelectionChanged += (_, _) =>
                {
                    if (applied)
                        sync_selection();
                };
                scroll.PreviewMouseDown += SelectTile;
                scroll.PreviewMouseDown += begin_pan;
                scroll.PreviewMouseMove += move_pan;
                scroll.PreviewMouseUp += finish_pan;
                scroll.LostMouseCapture += (_, _) => end_pan();
                scroll.Unloaded += (_, _) => end_pan();
                scroll.PreviewMouseWheel += on_wheel;
                var bar = new WrapPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(0, 0, 0, 3) };
                bar.Children.Add(room_tiles_panel.make_image_button(fit_icon, "Fit tileset width to panel", () =>
                {
                    fitting = true;
                    reset_pan();
                    Fit();
                }));
                bar.Children.Add(room_tiles_panel.make_image_button(reset_icon, "Reset tileset zoom (1:1, Ctrl+MMB)", () =>
                {
                    reset_zoom();
                }));
                zoom_label.Text = "100%";
                zoom_label.ToolTip = "Mouse wheel to zoom; middle mouse button to pan; Shift+wheel to scroll horizontally";
                bar.Children.Add(zoom_label);
                var gridToggle = new CheckBox
                {
                    Content = "Grid",
                    IsChecked = false,
                    VerticalAlignment = VerticalAlignment.Center,
                    Margin = new Thickness(4, 0, 6, 2),
                    ToolTip = "Show tile grid overlay"
                };
                gridToggle.Click += (_, _) =>
                {
                    overlay.Visibility = gridToggle.IsChecked == true ? Visibility.Visible : Visibility.Collapsed;
                    overlay.InvalidateVisual();
                };
                bar.Children.Add(gridToggle);
                animationButton = room_tiles_panel.make_compact_button("Tile Animation", "Edit tile animation frames", OpenAnimation);
                bar.Children.Add(animationButton);
                refresh_icons();
                DockPanel.SetDock(bar, Dock.Top);
                preview.Children.Add(bar);
                preview.Children.Add(scroll);
                RenderOptions.SetBitmapScalingMode(canvas, BitmapScalingMode.NearestNeighbor);
                canvas.SnapsToDevicePixels = true;
                overlay.IsHitTestVisible = false;
                overlay.Visibility = Visibility.Collapsed;
                Panel.SetZIndex(overlay, 40);
                Panel.SetZIndex(selection, 50);
            }
            if (applied)
                return;
            applied = true;
            root.Children.Remove(box);
            box.Child = null;
            foreach (var item in originalRows)
                if (!ReferenceEquals(item.Child, box))
                    Grid.SetRow(item.Child, item.Row + 1);
            root.RowDefinitions.Insert(0, new RowDefinition { Height = GridLength.Auto });
            root.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
            root.ColumnDefinitions.Add(previewColumn);
            Grid.SetColumnSpan(heading, 2);
            root.Children.Add(heading);
            canvas.LayoutTransform = scale;
            canvas.HorizontalAlignment = HorizontalAlignment.Left;
            canvas.VerticalAlignment = VerticalAlignment.Top;
            if (originalSelection != null)
                originalSelection.Opacity = 0;
            if (textureBorder != null)
                textureBorder.Background = checker;
            canvas.Children.Add(overlay);
            canvas.Children.Add(selection);
            scroll.Content = canvas;
            root.Children.Add(preview);
            properties.Children.Remove(ids);
            if (label != null)
            {
                properties.Children.Remove(label);
                list.Children.Add(label);
            }
            if (hint != null)
                hint.Visibility = Visibility.Collapsed;
            list.Children.Add(ids);
            root.Children.Add(list);
            Grid.SetColumnSpan(list, 2);
            wide = null;
            Arrange();
            editor.Dispatcher.BeginInvoke(new Action(Refresh));
        }

        private void Restore()
        {
            if (!applied)
                return;
            applied = false;
            end_pan();
            root.Children.Remove(preview);
            root.Children.Remove(list);
            root.Children.Remove(heading);
            scroll.Content = null;
            canvas.Children.Remove(overlay);
            canvas.Children.Remove(selection);
            if (originalSelection != null)
                originalSelection.Opacity = originalSelectionOpacity;
            if (textureBorder != null)
                textureBorder.SetResourceReference(Border.BackgroundProperty, "TransparencyGridBrushBrush");
            canvas.Margin = originalMargin;
            canvas.LayoutTransform = originalTransform;
            canvas.HorizontalAlignment = originalHorizontalAlignment;
            canvas.VerticalAlignment = originalVerticalAlignment;
            box.Child = canvas;
            list.Children.Remove(ids);
            properties.Children.Add(ids);
            Grid.SetRow(ids, listRow);
            Grid.SetColumn(ids, listColumn);
            if (label != null)
            {
                list.Children.Remove(label);
                properties.Children.Add(label);
                Grid.SetRow(label, labelRow);
                Grid.SetColumn(label, labelColumn);
            }
            if (hint != null)
                hint.Visibility = hintVisibility;
            for (int i = 0; i < countFields.Length; i++)
                countFields[i].IsReadOnly = originalCountReadOnly[i];
            ids.CanUserAddRows = originalCanAdd;
            ids.CanUserDeleteRows = originalCanDelete;
            root.RowDefinitions.RemoveAt(root.RowDefinitions.Count - 1);
            root.RowDefinitions.RemoveAt(0);
            root.ColumnDefinitions.Remove(previewColumn);
            root.ColumnDefinitions[0].Width = leftWidth;
            root.ColumnDefinitions[1].Width = rightWidth;
            properties.ColumnDefinitions[0].Width = propertyLabelWidth;
            properties.ColumnDefinitions[1].Width = propertyValueWidth;
            root.Children.Add(box);
            foreach (var item in originalRows)
                Grid.SetRow(item.Child, item.Row);
        }

        private void Arrange()
        {
            bool next = root.ActualWidth >= 900;
            properties.ColumnDefinitions[0].Width = new GridLength(next ? 190 : Math.Clamp(root.ActualWidth * 0.40, 110, 190));
            properties.ColumnDefinitions[1].Width = new GridLength(1, GridUnitType.Star);
            if (wide == next)
                return;
            wide = next;
            root.ColumnDefinitions[0].Width = next ? new GridLength(190) : leftWidth;
            root.ColumnDefinitions[1].Width = next ? new GridLength(240) : rightWidth;
            previewColumn.Width = next ? new GridLength(1, GridUnitType.Star) : new GridLength(0);
            Grid.SetRow(preview, next ? 0 : 7);
            Grid.SetRowSpan(preview, next ? 9 : 1);
            Grid.SetColumn(preview, next ? 2 : 0);
            Grid.SetColumnSpan(preview, next ? 1 : 2);
            Grid.SetRow(list, 8);
            scroll.Height = next ? 700 : 300;
            canvas.HorizontalAlignment = HorizontalAlignment.Left;
            canvas.VerticalAlignment = VerticalAlignment.Top;
            if (fitting)
                editor.Dispatcher.BeginInvoke(new Action(Fit));
        }

        private void Refresh()
        {
            if (!applied)
                return;
            overlay.BackgroundData = editor.DataContext as UndertaleBackground;
            bool supported = TileAnimationEditor.CanOpen(overlay.BackgroundData);
            if (animationButton != null)
                animationButton.IsEnabled = supported;
            for (int i = 0; i < countFields.Length; i++)
                countFields[i].IsReadOnly = supported || originalCountReadOnly[i];
            ids.CanUserAddRows = !supported && originalCanAdd;
            ids.CanUserDeleteRows = !supported && originalCanDelete;
            overlay.Width = Math.Max(0, canvas.ActualWidth);
            overlay.Height = Math.Max(0, canvas.ActualHeight);
            overlay.InvalidateVisual();
            sync_selection();
            if (fitting)
                Fit();
        }

        private void refresh_icons()
        {
            var bg = NativeTheme.current(Settings.Instance).Control;
            fit_icon.Source = asset_browser_ui.GetGameMakerUiIcon("RoomFit", bg);
            reset_icon.Source = asset_browser_ui.GetGameMakerUiIcon("RoomZoomReset", bg);
        }

        private void Fit()
        {
            if (!applied || !fitting || canvas.ActualWidth <= 0 || scroll.ViewportWidth <= 0)
                return;
            SetScale(Math.Max(1, scroll.ViewportWidth - 8) / canvas.ActualWidth);
        }

        private void SetScale(double value, Point? anchor = null)
        {
            if (!double.IsFinite(value))
                return;
            value = Math.Clamp(value, 0.03125, 16);
            double old = scale.ScaleX;
            if (Math.Abs(old - value) < 0.0001)
                return;
            Thickness margin = canvas.Margin;
            double x = 0, y = 0;
            if (anchor is Point point)
            {
                x = (scroll.HorizontalOffset + point.X - margin.Left) / old;
                y = (scroll.VerticalOffset + point.Y - margin.Top) / old;
            }
            scale.ScaleX = scale.ScaleY = value;
            zoom_label.Text = value.ToString("P0");
            selection.StrokeThickness = 2 / value;
            if (anchor is Point p)
            {
                scroll.UpdateLayout();
                scroll.ScrollToHorizontalOffset(Math.Max(0, x * value + margin.Left - p.X));
                scroll.ScrollToVerticalOffset(Math.Max(0, y * value + margin.Top - p.Y));
            }
        }

        private void on_wheel(object sender, MouseWheelEventArgs e)
        {
            if (!applied || panning)
                return;
            fitting = false;
            if (Keyboard.Modifiers.HasFlag(ModifierKeys.Shift))
                scroll.ScrollToHorizontalOffset(Math.Max(0, scroll.HorizontalOffset - e.Delta));
            else
                SetScale(scale.ScaleX * Math.Pow(2, e.Delta / 960.0), e.GetPosition(scroll));
            e.Handled = true;
        }

        private void reset_pan()
        {
            end_pan();
            canvas.Margin = new Thickness(0);
            scroll.ScrollToHorizontalOffset(0);
            scroll.ScrollToVerticalOffset(0);
        }

        private void reset_zoom()
        {
            fitting = false;
            reset_pan();
            SetScale(1);
        }

        private void begin_pan(object sender, MouseButtonEventArgs e)
        {
            if (!applied || e.ChangedButton != MouseButton.Middle)
                return;
            if (Keyboard.Modifiers == ModifierKeys.Control)
            {
                reset_zoom();
                e.Handled = true;
                return;
            }
            if (!scroll.CaptureMouse())
                return;
            fitting = false;
            panning = true;
            pan_start = e.GetPosition(scroll);
            scroll.Cursor = Cursors.SizeAll;
            e.Handled = true;
        }

        private void move_pan(object sender, MouseEventArgs e)
        {
            if (!panning)
                return;
            if (e.MiddleButton != MouseButtonState.Pressed)
            {
                end_pan();
                return;
            }
            Point current = e.GetPosition(scroll);
            Thickness margin = canvas.Margin;
            double left = margin.Left, right = margin.Right, top = margin.Top, bottom = margin.Bottom;
            room_tiles_panel.pan_axis(current.X - pan_start.X, scroll.HorizontalOffset, scroll.ScrollableWidth,
                ref left, ref right, out double x);
            room_tiles_panel.pan_axis(current.Y - pan_start.Y, scroll.VerticalOffset, scroll.ScrollableHeight,
                ref top, ref bottom, out double y);
            pan_start = current;
            if (left != margin.Left || right != margin.Right || top != margin.Top || bottom != margin.Bottom)
            {
                canvas.Margin = new Thickness(left, top, right, bottom);
                scroll.UpdateLayout();
            }
            scroll.ScrollToHorizontalOffset(Math.Max(0, x));
            scroll.ScrollToVerticalOffset(Math.Max(0, y));
            e.Handled = true;
        }

        private void finish_pan(object sender, MouseButtonEventArgs e)
        {
            if (!panning || e.ChangedButton != MouseButton.Middle)
                return;
            end_pan();
            e.Handled = true;
        }

        private void end_pan()
        {
            if (!panning)
                return;
            panning = false;
            scroll.ClearValue(FrameworkElement.CursorProperty);
            if (ReferenceEquals(Mouse.Captured, scroll))
                scroll.ReleaseMouseCapture();
        }

        private void sync_selection()
        {
            if (editor.DataContext is not UndertaleBackground bg || ids.SelectedItem is not UndertaleBackground.TileID tile ||
                bg.GMS2TileColumns == 0 || bg.GMS2TileWidth == 0 || bg.GMS2TileHeight == 0 ||
                tile.ID >= bg.GMS2TileCount)
            {
                selection.Visibility = Visibility.Hidden;
                return;
            }
            Canvas.SetLeft(selection, tile.ID % bg.GMS2TileColumns * (bg.GMS2TileWidth + 2.0 * bg.GMS2OutputBorderX) + bg.GMS2OutputBorderX);
            Canvas.SetTop(selection, tile.ID / bg.GMS2TileColumns * (bg.GMS2TileHeight + 2.0 * bg.GMS2OutputBorderY) + bg.GMS2OutputBorderY);
            selection.Width = bg.GMS2TileWidth;
            selection.Height = bg.GMS2TileHeight;
            selection.Visibility = Visibility.Visible;
        }

        private void SelectTile(object sender, MouseButtonEventArgs e)
        {
            if (!applied || panning || !canvas.IsMouseOver || (e.ChangedButton != MouseButton.Left && e.ChangedButton != MouseButton.Right))
                return;
            e.Handled = true;
            if (editor.DataContext is not UndertaleBackground bg || bg.GMS2TileColumns == 0 ||
                bg.GMS2TileWidth == 0 || bg.GMS2TileHeight == 0 || bg.GMS2TileIds == null)
                return;
            Point point = e.GetPosition(canvas);
            double strideX = bg.GMS2TileWidth + 2.0 * bg.GMS2OutputBorderX;
            double strideY = bg.GMS2TileHeight + 2.0 * bg.GMS2OutputBorderY;
            long x = (long)Math.Floor(point.X / strideX), y = (long)Math.Floor(point.Y / strideY);
            if (x < 0 || y < 0 || x >= bg.GMS2TileColumns)
                return;
            long id = y * bg.GMS2TileColumns + x;
            if (id >= bg.GMS2TileCount)
                return;
            int index = -1;
            long stride = Math.Max(1L, bg.GMS2ItemsPerTileCount);
            for (long i = 0; i < bg.GMS2TileIds.Count; i += stride)
                if (bg.GMS2TileIds[(int)i].ID == id)
                {
                    index = (int)i;
                    break;
                }
            if (index < 0)
                for (int i = 0; i < bg.GMS2TileIds.Count; i++)
                    if (bg.GMS2TileIds[i].ID == id)
                    {
                        index = i;
                        break;
                    }
            if (index < 0 || index >= ids.Items.Count)
                return;
            ids.SelectedIndex = index;
            ids.ScrollIntoView(ids.SelectedItem);
            if (e.ChangedButton == MouseButton.Right &&
                editor.TileContextMenu is ContextMenu menu)
            {
                menu.PlacementTarget = canvas;
                menu.Placement = System.Windows.Controls.Primitives.PlacementMode.MousePoint;
                menu.IsOpen = true;
            }
        }

        private void OpenAnimation()
        {
            if (editor.DataContext is not UndertaleBackground background)
                return;
            if (!ids.CommitEdit(DataGridEditingUnit.Cell, true) || !ids.CommitEdit(DataGridEditingUnit.Row, true))
                return;
            var data = getData();
            if (data?.Backgrounds?.Contains(background) != true)
                return;
            bool current() => ReferenceEquals(getData(), data) &&
                ReferenceEquals(editor.DataContext, background) && data.Backgrounds.Contains(background);
            if (TileAnimationEditor.Show(Window.GetWindow(editor), background, ids.SelectedIndex, current))
            {
                editor.MarkTileAnimationChanged(data, background);
                editor.Dispatcher.BeginInvoke(new Action(Refresh), System.Windows.Threading.DispatcherPriority.DataBind);
            }
        }

    }

    private sealed class TileGrid : FrameworkElement
    {
        internal UndertaleBackground BackgroundData
        {
            get; set;
        }
        protected override void OnRender(DrawingContext dc)
        {
            base.OnRender(dc);
            var bg = BackgroundData;
            if (bg == null || bg.GMS2TileWidth == 0 || bg.GMS2TileHeight == 0 || bg.GMS2TileColumns == 0)
                return;
            double sx = bg.GMS2TileWidth + 2.0 * bg.GMS2OutputBorderX;
            double sy = bg.GMS2TileHeight + 2.0 * bg.GMS2OutputBorderY;
            var pen = new Pen(new SolidColorBrush(Color.FromArgb(120, 190, 200, 220)), 1);
            int columns = (int)Math.Min(8192, Math.Min(bg.GMS2TileColumns, Math.Ceiling(ActualWidth / sx)));
            int rows = (int)Math.Min(8192, Math.Min(Math.Ceiling(bg.GMS2TileCount / (double)bg.GMS2TileColumns), Math.Ceiling(ActualHeight / sy)));
            for (int x = 0; x <= columns; x++)
                dc.DrawLine(pen, new Point(x * sx, 0), new Point(x * sx, Math.Min(ActualHeight, rows * sy)));
            for (int y = 0; y <= rows; y++)
                dc.DrawLine(pen, new Point(0, y * sy), new Point(Math.Min(ActualWidth, columns * sx), y * sy));
        }
    }
}

