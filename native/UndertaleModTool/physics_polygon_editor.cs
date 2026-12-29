using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Shapes;
using UndertaleModLib.Models;
using UndertaleModTool;

internal static class GameObjectPhysicsPolygonEditor
{
    internal static void show(Window owner, UndertaleGameObject gameObject, Action changed, Func<bool> isCurrent)
    {
        if (gameObject?.PhysicsVertices == null || !isCurrent())
            return;

        var vertices = gameObject.PhysicsVertices
            .Select(vertex => (X: vertex.X, Y: vertex.Y)).ToList();
        UndertaleSprite sprite = gameObject.Sprite;
        var bitmap = sprite == null ? null : sprite_preview.get_preview(sprite);

        var window = new MewWindow
        {
            Title = "Modify Collision Shape",
            Owner = owner,
            WindowStartupLocation = owner == null
                ? WindowStartupLocation.CenterScreen : WindowStartupLocation.CenterOwner,
            Width = 1090,
            Height = 690,
            MinWidth = 785,
            MinHeight = 420,
            ShowInTaskbar = false
        };
        window.SetResourceReference(Window.BackgroundProperty, SystemColors.WindowBrushKey);

        var root = new DockPanel { Margin = new Thickness(12) };
        var buttons = new StackPanel
        {
            Orientation = Orientation.Horizontal,
            HorizontalAlignment = HorizontalAlignment.Right,
            Margin = new Thickness(0, 10, 0, 0)
        };
        DockPanel.SetDock(buttons, Dock.Bottom);
        root.Children.Add(buttons);

        var add = make_button("Add Vertex", 104);
        var fit = make_button("Fit All", 82);
        var apply = make_button("Apply", 82);
        var cancel = make_button("Cancel", 82);
        fit.Margin = new Thickness(8, 0, 0, 0);
        apply.Margin = new Thickness(22, 0, 0, 0);
        cancel.Margin = new Thickness(8, 0, 0, 0);
        buttons.Children.Add(add);
        buttons.Children.Add(fit);
        buttons.Children.Add(apply);
        buttons.Children.Add(cancel);

        var columns = new Grid();
        columns.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(360) });
        columns.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        root.Children.Add(columns);

        var left = new DockPanel { Margin = new Thickness(0, 0, 12, 0) };
        Grid.SetColumn(left, 0);
        columns.Children.Add(left);

        var labels = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(0, 0, 0, 8) };
        labels.Children.Add(new TextBlock { Width = 32 });
        labels.Children.Add(new TextBlock { Text = "X", Width = 119, FontWeight = FontWeights.SemiBold });
        labels.Children.Add(new TextBlock { Text = "Y", FontWeight = FontWeights.SemiBold });
        DockPanel.SetDock(labels, Dock.Top);
        left.Children.Add(labels);

        var rowHost = new StackPanel();
        left.Children.Add(new ScrollViewer
        {
            VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
            HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled,
            Content = rowHost
        });
        var inputs = new List<(TextBox X, TextBox Y)>();
        bool updatingFields = false;
        int draggingIndex = -1;
        int selectedIndex = -1;

        var right = new DockPanel();
        Grid.SetColumn(right, 1);
        columns.Children.Add(right);

        var toolbar = new WrapPanel { Margin = new Thickness(0, 0, 0, 9), Orientation = Orientation.Horizontal };
        double zoom = sprite != null && sprite.Width > 256 ? 2 : 5;

        var snap = new CheckBox
        {
            Content = "Snap to grid",
            Margin = new Thickness(0, 0, 8, 0),
            VerticalAlignment = VerticalAlignment.Center
        };
        toolbar.Children.Add(snap);
        toolbar.Children.Add(new TextBlock
        {
            Text = "Grid",
            VerticalAlignment = VerticalAlignment.Center,
            Margin = new Thickness(0, 0, 5, 0)
        });
        var gridSize = new TextBoxDark
        {
            Text = "8",
            Width = 44,
            VerticalContentAlignment = VerticalAlignment.Center
        };
        toolbar.Children.Add(gridSize);
        DockPanel.SetDock(toolbar, Dock.Top);
        right.Children.Add(toolbar);

        var hint = new TextBlock
        {
            Text = "Drag the numbered handles, or edit X/Y values directly.",
            TextWrapping = TextWrapping.Wrap,
            Opacity = 0.75,
            Margin = new Thickness(0, 8, 0, 0)
        };
        DockPanel.SetDock(hint, Dock.Bottom);
        right.Children.Add(hint);

        var polygonStatus = new TextBlock
        {
            TextWrapping = TextWrapping.Wrap,
            Margin = new Thickness(0, 7, 0, 0)
        };
        DockPanel.SetDock(polygonStatus, Dock.Bottom);
        right.Children.Add(polygonStatus);

        var viewport = new ScrollViewer
        {
            VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
            HorizontalScrollBarVisibility = ScrollBarVisibility.Auto
        };
        viewport.SetResourceReference(Control.BackgroundProperty, SystemColors.ControlBrushKey);
        right.Children.Add(viewport);

        var canvas = new Canvas
        {
            Background = Brushes.Transparent,
            ClipToBounds = true
        };
        viewport.Content = canvas;

        double worldLeft = -32;
        double worldTop = -32;
        double worldRight = 96;
        double worldBottom = 96;

        int GridSpacing()
        {
            if (int.TryParse(gridSize.Text?.Trim(), NumberStyles.Integer,
                CultureInfo.CurrentCulture, out int size) && size is >= 1 and <= 1024)
                return size;
            return 8;
        }

        void fit_bounds()
        {
            double spriteWidth = sprite?.Width > 0 ? sprite.Width : 64;
            double spriteHeight = sprite?.Height > 0 ? sprite.Height : 64;
            double minX = 0, minY = 0, maxX = spriteWidth, maxY = spriteHeight;
            foreach (var vertex in vertices)
            {
                minX = Math.Min(minX, vertex.X);
                minY = Math.Min(minY, vertex.Y);
                maxX = Math.Max(maxX, vertex.X);
                maxY = Math.Max(maxY, vertex.Y);
            }
            double padding = Math.Max(16, Math.Min(64, Math.Max(maxX - minX, maxY - minY) * 0.2));
            worldLeft = minX - padding;
            worldTop = minY - padding;
            worldRight = maxX + padding;
            worldBottom = maxY + padding;
        }

        void SetCanvasDimensions()
        {
            canvas.Width = Math.Max(1, worldRight - worldLeft);
            canvas.Height = Math.Max(1, worldBottom - worldTop);
        }

        void DrawLine(double x1, double y1, double x2, double y2,
            Brush stroke, double thickness)
        {
            canvas.Children.Add(new Line
            {
                X1 = x1 - worldLeft,
                Y1 = y1 - worldTop,
                X2 = x2 - worldLeft,
                Y2 = y2 - worldTop,
                Stroke = stroke,
                StrokeThickness = thickness,
                IsHitTestVisible = false
            });
        }

        void refresh_preview()
        {
            canvas.Children.Clear();
            SetCanvasDimensions();

            double signedArea = 0;
            for (int i = 0; i < vertices.Count; i++)
            {
                var a = vertices[i];
                var b = vertices[(i + 1) % vertices.Count];
                signedArea += (double)a.X * b.Y - (double)b.X * a.Y;
            }
            bool degenerate = vertices.Count < 3 || Math.Abs(signedArea) < 0.0001;
            polygonStatus.Text = degenerate
                ? "The polygon has zero area or fewer than three vertices."
                : vertices.Count.ToString(CultureInfo.InvariantCulture) + " vertices";
            polygonStatus.Foreground = degenerate ? Brushes.Orange : Brushes.LightGray;

            if (sprite != null && sprite.Width > 0 && sprite.Height > 0)
            {
                var spriteRect = new Rectangle
                {
                    Width = sprite.Width,
                    Height = sprite.Height,
                    Stroke = Brushes.DimGray,
                    StrokeThickness = 1 / zoom,
                    IsHitTestVisible = false
                };
                Canvas.SetLeft(spriteRect, -worldLeft);
                Canvas.SetTop(spriteRect, -worldTop);
                canvas.Children.Add(spriteRect);

                if (bitmap != null)
                {
                    var texture = sprite.Textures?.Count > 0 ? sprite.Textures[0]?.Texture : null;
                    var image = new Image
                    {
                        Source = bitmap,
                        Width = bitmap.PixelWidth,
                        Height = bitmap.PixelHeight,
                        Stretch = Stretch.None,
                        IsHitTestVisible = false
                    };
                    RenderOptions.SetBitmapScalingMode(image, BitmapScalingMode.NearestNeighbor);
                    Canvas.SetLeft(image, (texture?.TargetX ?? 0) - worldLeft);
                    Canvas.SetTop(image, (texture?.TargetY ?? 0) - worldTop);
                    canvas.Children.Add(image);
                }

                double originX = sprite.OriginX, originY = sprite.OriginY;
                DrawLine(originX - 4, originY, originX + 4, originY,
                    Brushes.Orange, 1 / zoom);
                DrawLine(originX, originY - 4, originX, originY + 4,
                    Brushes.Orange, 1 / zoom);
            }

            int step = GridSpacing();
            double spacing = step * zoom;
            if (spacing >= 6)
            {
                int countX = 0;
                for (double x = Math.Ceiling(worldLeft / step) * step;
                    x <= worldRight && countX++ < 160; x += step)
                    DrawLine(x, worldTop, x, worldBottom,
                        new SolidColorBrush(Color.FromArgb(32, 175, 175, 175)), 0.5 / zoom);

                int countY = 0;
                for (double y = Math.Ceiling(worldTop / step) * step;
                    y <= worldBottom && countY++ < 160; y += step)
                    DrawLine(worldLeft, y, worldRight, y,
                        new SolidColorBrush(Color.FromArgb(32, 175, 175, 175)), 0.5 / zoom);
            }

            if (vertices.Count >= 2)
            {
                var polygon = new Polygon
                {
                    Stroke = Brushes.LimeGreen,
                    StrokeThickness = 1.6 / zoom,
                    Fill = vertices.Count >= 3
                        ? new SolidColorBrush(Color.FromArgb(64, 64, 210, 120))
                        : Brushes.Transparent,
                    IsHitTestVisible = false
                };
                foreach (var vertex in vertices)
                    polygon.Points.Add(new Point(vertex.X - worldLeft, vertex.Y - worldTop));
                canvas.Children.Add(polygon);
            }

            double radius = 6 / zoom;
            for (int i = 0; i < vertices.Count; i++)
            {
                int index = i;
                var marker = new Ellipse
                {
                    Width = radius * 2,
                    Height = radius * 2,
                    Fill = index == selectedIndex ? Brushes.Gold : Brushes.White,
                    Stroke = Brushes.Black,
                    StrokeThickness = 1 / zoom,
                    Cursor = Cursors.SizeAll
                };
                Canvas.SetLeft(marker, vertices[i].X - worldLeft - radius);
                Canvas.SetTop(marker, vertices[i].Y - worldTop - radius);
                marker.MouseLeftButtonDown += (_, e) =>
                {
                    if (!capture_inputs())
                    {
                        e.Handled = true;
                        return;
                    }
                    draggingIndex = index;
                    selectedIndex = index;
                    canvas.CaptureMouse();
                    refresh_preview();
                    e.Handled = true;
                };
                canvas.Children.Add(marker);

                var indexLabel = new TextBlock
                {
                    Text = (i + 1).ToString(CultureInfo.InvariantCulture),
                    FontSize = Math.Max(1.8, 9 / zoom),
                    Foreground = Brushes.White,
                    IsHitTestVisible = false
                };
                Canvas.SetLeft(indexLabel, vertices[i].X - worldLeft + radius + 1 / zoom);
                Canvas.SetTop(indexLabel, vertices[i].Y - worldTop - radius);
                canvas.Children.Add(indexLabel);
            }
        }

        void UpdateInput(int index)
        {
            if (index < 0 || index >= inputs.Count || index >= vertices.Count)
                return;
            updatingFields = true;
            try
            {
                inputs[index].X.Text = vertices[index].X.ToString("G9", CultureInfo.CurrentCulture);
                inputs[index].Y.Text = vertices[index].Y.ToString("G9", CultureInfo.CurrentCulture);
            }
            finally
            {
                updatingFields = false;
            }
        }

        bool capture_inputs()
        {
            if (inputs.Count != vertices.Count)
                return false;
            var updates = new List<(float X, float Y)>(inputs.Count);
            foreach (var input in inputs)
            {
                if (!parse_float(input.X.Text, out float x))
                {
                    input.X.Focus();
                    input.X.SelectAll();
                    return false;
                }
                if (!parse_float(input.Y.Text, out float y))
                {
                    input.Y.Focus();
                    input.Y.SelectAll();
                    return false;
                }
                updates.Add((x, y));
            }
            vertices = updates;
            return true;
        }

        void render_rows()
        {
            rowHost.Children.Clear();
            inputs.Clear();
            for (int i = 0; i < vertices.Count; i++)
            {
                int index = i;
                var row = new StackPanel
                {
                    Orientation = Orientation.Horizontal,
                    Margin = new Thickness(0, 0, 0, 7)
                };
                row.Children.Add(new TextBlock
                {
                    Text = (i + 1).ToString(CultureInfo.InvariantCulture),
                    Width = 32,
                    VerticalAlignment = VerticalAlignment.Center
                });
                var x = make_input(vertices[i].X);
                var y = make_input(vertices[i].Y);
                x.Margin = new Thickness(0, 0, 8, 0);
                y.Margin = new Thickness(0, 0, 8, 0);
                inputs.Add((x, y));

                void OnTextChanged(object sender, TextChangedEventArgs e)
                {
                    if (updatingFields || index >= vertices.Count)
                        return;
                    if (!parse_float(x.Text, out float newX) ||
                        !parse_float(y.Text, out float newY))
                        return;
                    vertices[index] = (newX, newY);
                    selectedIndex = index;
                    refresh_preview();
                }
                x.TextChanged += OnTextChanged;
                y.TextChanged += OnTextChanged;
                row.Children.Add(x);
                row.Children.Add(y);

                var remove = make_button("Remove", 70);
                remove.Click += (_, _) =>
                {
                    if (!capture_inputs())
                        return;
                    vertices.RemoveAt(index);
                    if (selectedIndex >= vertices.Count)
                        selectedIndex = vertices.Count - 1;
                    else if (selectedIndex > index)
                        selectedIndex--;
                    render_rows();
                    refresh_preview();
                };
                row.Children.Add(remove);
                rowHost.Children.Add(row);
            }
        }

        void drag_to(Point point)
        {
            if (draggingIndex < 0 || draggingIndex >= vertices.Count)
                return;
            double x = point.X + worldLeft, y = point.Y + worldTop;
            if (snap.IsChecked == true)
            {
                int step = GridSpacing();
                x = Math.Round(x / step, MidpointRounding.AwayFromZero) * step;
                y = Math.Round(y / step, MidpointRounding.AwayFromZero) * step;
            }
            x = Math.Clamp(x, worldLeft, worldRight);
            y = Math.Clamp(y, worldTop, worldBottom);
            vertices[draggingIndex] = ((float)x, (float)y);
            UpdateInput(draggingIndex);
            refresh_preview();
        }

        canvas.MouseMove += (_, e) =>
        {
            if (draggingIndex < 0)
                return;
            if (e.LeftButton != MouseButtonState.Pressed)
            {
                draggingIndex = -1;
                canvas.ReleaseMouseCapture();
                return;
            }
            drag_to(e.GetPosition(canvas));
            e.Handled = true;
        };
        canvas.MouseLeftButtonUp += (_, e) =>
        {
            if (draggingIndex < 0)
                return;
            drag_to(e.GetPosition(canvas));
            draggingIndex = -1;
            canvas.ReleaseMouseCapture();
            e.Handled = true;
        };
        canvas.LostMouseCapture += (_, _) => draggingIndex = -1;

        Action fit_view = preview_zoom.init(viewport, canvas, zoom, value =>
        {
            zoom = value;
            refresh_preview();
        }, () => draggingIndex >= 0);
        smooth_scroll.init(left, () => Settings.Instance.smooth_scroll_resources, nameof(Settings.smooth_scroll_resources));
        gridSize.TextChanged += (_, _) => refresh_preview();
        fit.Click += (_, _) =>
        {
            if (!capture_inputs())
                return;
            fit_bounds();
            refresh_preview();
            fit_view();
        };
        add.Click += (_, _) =>
        {
            if (!capture_inputs())
                return;
            var next = vertices.Count == 0
                ? (X: 0f, Y: 0f)
                : (X: vertices[vertices.Count - 1].X + 8f,
                   Y: vertices[vertices.Count - 1].Y);
            vertices.Add(next);
            selectedIndex = vertices.Count - 1;
            render_rows();
            fit_bounds();
            refresh_preview();
        };
        apply.Click += (_, _) =>
        {
            if (!isCurrent() || !capture_inputs())
                return;
            bool different = vertices.Count != gameObject.PhysicsVertices.Count;
            if (!different)
                for (int i = 0; i < vertices.Count; i++)
                    if (vertices[i].X != gameObject.PhysicsVertices[i].X ||
                        vertices[i].Y != gameObject.PhysicsVertices[i].Y)
                    {
                        different = true;
                        break;
                    }
            if (different)
            {
                var replacements = vertices.Select(vertex =>
                    new UndertaleGameObject.UndertalePhysicsVertex
                    {
                        X = vertex.X,
                        Y = vertex.Y
                    }).ToList();
                gameObject.PhysicsVertices.Clear();
                foreach (var vertex in replacements)
                    gameObject.PhysicsVertices.Add(vertex);
                changed?.Invoke();
            }
            window.DialogResult = true;
        };
        cancel.Click += (_, _) => window.DialogResult = false;

        window.Content = root;
        fit_bounds();
        render_rows();
        refresh_preview();
        window.ShowDialog();
    }

    private static bool parse_float(string value, out float result)
    {
        string text = (value ?? "").Trim();
        return (float.TryParse(text, NumberStyles.Float, CultureInfo.CurrentCulture, out result) ||
            float.TryParse(text, NumberStyles.Float, CultureInfo.InvariantCulture, out result)) &&
            float.IsFinite(result);
    }

    private static TextBox make_input(float value)
    {
        var box = new TextBoxDark
        {
            Width = 110,
            MinHeight = 26,
            VerticalContentAlignment = VerticalAlignment.Center,
            Text = value.ToString("G9", CultureInfo.CurrentCulture)
        };
        return box;
    }

    private static ButtonDark make_button(string label, double width)
    {
        var button = new ButtonDark
        {
            Content = label,
            MinWidth = width,
            Padding = new Thickness(10, 4, 10, 4)
        };
        return button;
    }
}
