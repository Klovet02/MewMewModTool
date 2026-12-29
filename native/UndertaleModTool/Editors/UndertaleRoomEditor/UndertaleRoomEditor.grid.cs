using System;
using System.Collections.Generic;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Data;
using System.Windows.Documents;
using System.Windows.Input;
using System.Windows.Media;
using UndertaleModLib.Models;

namespace UndertaleModTool;

public partial class UndertaleRoomEditor
{
    private Canvas gridCanvas;
    private Brush originalGridMask;
    private RoomGridOverlay gridOverlay;
    private AdornerLayer gridOverlayLayer;

    private void snap_grid_click(object sender, RoutedEventArgs e)
    {
        Settings.Instance.SnapToGrid = SnapGridButton.IsChecked == true;
        Settings.Save();
    }

    private void show_grid_click(object sender, RoutedEventArgs e)
    {
        Settings.Instance.ShowGrid = ShowGridButton.IsChecked == true;
        apply_room_grid_visibility();
        Settings.Save();
    }

    private bool toggle_grid_key(KeyEventArgs e)
    {
        if (DataContext is not UndertaleRoom || e.Key != Key.G || is_text_editing_focus(Keyboard.FocusedElement as DependencyObject))
            return false;
        var button = Keyboard.Modifiers switch
        {
            ModifierKeys.None => ShowGridButton,
            ModifierKeys.Control => SnapGridButton,
            _ => null
        };
        if (button == null || !button.IsEnabled)
            return false;
        if (!e.IsRepeat)
        {
            button.IsChecked = button.IsChecked != true;
            if (ReferenceEquals(button, ShowGridButton))
                show_grid_click(button, e);
            else
                snap_grid_click(button, e);
        }
        return true;
    }

    private sealed class RoomGridOverlay : Adorner
    {
        private static readonly DependencyProperty InkProperty = DependencyProperty.Register(
            "Ink", typeof(Brush), typeof(RoomGridOverlay), new FrameworkPropertyMetadata(Brushes.DimGray,
                FrameworkPropertyMetadataOptions.AffectsRender));
        private readonly DrawingBrush grid;

        internal RoomGridOverlay(Canvas canvas, IMultiValueConverter converter) : base(canvas)
        {
            IsHitTestVisible = false;
            Focusable = false;
            IsClipEnabled = true;
            SetResourceReference(InkProperty, "MewMewRoomGrid");
            MultiBinding Dimensions()
            {
                var binding = new MultiBinding { Converter = converter, Mode = BindingMode.OneWay };
                binding.Bindings.Add(new Binding("DataContext.GridWidth") { Source = canvas, Mode = BindingMode.OneWay });
                binding.Bindings.Add(new Binding("DataContext.GridHeight") { Source = canvas, Mode = BindingMode.OneWay });
                return binding;
            }
            var geometry = new RectangleGeometry();
            BindingOperations.SetBinding(geometry, RectangleGeometry.RectProperty, Dimensions());
            var pen = new Pen();
            BindingOperations.SetBinding(pen, Pen.ThicknessProperty,
                new Binding("DataContext.GridThicknessPx") { Source = canvas, Mode = BindingMode.OneWay });
            BindingOperations.SetBinding(pen, Pen.BrushProperty, new Binding { Source = this, Path = new PropertyPath(InkProperty), Mode = BindingMode.OneWay });
            grid = new DrawingBrush(new GeometryDrawing(Brushes.Transparent, pen, geometry))
            {
                TileMode = TileMode.Tile,
                ViewportUnits = BrushMappingMode.Absolute
            };
            BindingOperations.SetBinding(grid, TileBrush.ViewportProperty, Dimensions());
        }

        protected override void OnRender(DrawingContext drawing)
        {
            if (AdornedElement.RenderSize.Width > 0 && AdornedElement.RenderSize.Height > 0)
                drawing.DrawRectangle(grid, null, new Rect(AdornedElement.RenderSize));
        }
    }

    private void clear_room_grid_overlay(bool restoreNative)
    {
        if (gridOverlay != null)
            gridOverlayLayer?.Remove(gridOverlay);
        gridOverlay = null;
        gridOverlayLayer = null;
        if (restoreNative && gridCanvas != null)
        {
            gridCanvas.SetCurrentValue(UIElement.OpacityMaskProperty, originalGridMask);
            gridCanvas = null;
            originalGridMask = null;
        }
    }

    private void apply_room_grid_visibility()
    {
        if (!IsLoaded || !IsVisible)
            return;
        try
        {
            if (GetRoomCanvas() is not Canvas canvas)
                return;
            if (!ReferenceEquals(canvas, gridCanvas))
            {
                clear_room_grid_overlay(restoreNative: true);
                gridCanvas = canvas;
                originalGridMask = canvas.OpacityMask;
            }
            AdornerLayer layer = AdornerLayer.GetAdornerLayer(canvas);
            bool attach = Settings.Instance.ShowGrid && layer != null &&
                TryFindResource("GridConverter") is IMultiValueConverter;
            if (gridOverlay != null && (!attach || !ReferenceEquals(layer, gridOverlayLayer) ||
                Array.IndexOf(layer.GetAdorners(canvas) ?? Array.Empty<Adorner>(), gridOverlay) < 0))
                clear_room_grid_overlay(restoreNative: false);
            if (attach && gridOverlay == null && TryFindResource("GridConverter") is IMultiValueConverter converter)
            {
                var overlay = new RoomGridOverlay(canvas, converter);
                layer.Add(overlay);
                gridOverlay = overlay;
                gridOverlayLayer = layer;
            }
            Brush mask = Settings.Instance.ShowGrid && gridOverlay == null ? originalGridMask : null;
            if (!ReferenceEquals(canvas.OpacityMask, mask))
                canvas.SetCurrentValue(UIElement.OpacityMaskProperty, mask);
        }
        catch (Exception ex)
        {
            error_log.Report(nameof(apply_room_grid_visibility) + ": ", ex);
        }
    }

    private Button create_grid_settings_button()
    {
        var button = new ButtonDark
        {
            Content = "▾", ToolTip = "Grid Settings", Width = 19, Height = 25,
            Margin = new Thickness(-4, 0, 4, 0), Padding = new Thickness(0)
        };
        var popup = new Popup { PlacementTarget = button, Placement = PlacementMode.Bottom, StaysOpen = true };
        Window owner = null;
        bool ContainsPointer(FrameworkElement element)
        {
            if (element == null || PresentationSource.FromVisual(element) == null)
                return false;
            return new Rect(element.RenderSize).Contains(Mouse.GetPosition(element));
        }
        void OutsidePress(object sender, PreProcessInputEventArgs e)
        {
            if (popup.IsOpen && e.StagingItem.Input is MouseButtonEventArgs mouse &&
                mouse.RoutedEvent == Mouse.PreviewMouseDownEvent &&
                !ContainsPointer(button) && !ContainsPointer(popup.Child as FrameworkElement))
                popup.IsOpen = false;
        }
        void Deactivated(object sender, EventArgs e) => popup.IsOpen = false;
        popup.Opened += (_, _) =>
        {
            InputManager.Current.PreProcessInput += OutsidePress;
            owner = Window.GetWindow(button);
            if (owner != null)
                owner.Deactivated += Deactivated;
        };
        popup.Closed += (_, _) =>
        {
            InputManager.Current.PreProcessInput -= OutsidePress;
            if (owner != null)
                owner.Deactivated -= Deactivated;
            owner = null;
        };
        void Escape(object sender, KeyEventArgs e)
        {
            if (e.Key == Key.Escape && popup.IsOpen)
            {
                popup.IsOpen = false;
                e.Handled = true;
            }
        }
        button.PreviewKeyDown += Escape;
        button.Click += (_, _) =>
        {
            if (popup.IsOpen)
            {
                popup.IsOpen = false;
                return;
            }
            if (DataContext is not UndertaleRoom room)
                return;
            var native = Settings.Instance;
            var panel = new StackPanel { Margin = new Thickness(8) };
            var border = new Border { Child = panel, BorderThickness = new Thickness(1) };
            border.PreviewKeyDown += Escape;
            border.SetResourceReference(Border.BackgroundProperty, SystemColors.ControlBrushKey);
            border.SetResourceReference(Border.BorderBrushProperty, SystemColors.ActiveBorderBrushKey);
            var refresh = new List<Action>();
            var commit = new List<Action>();
            void AddRow(string localLabel, string globalLabel, Func<double> getLocal, Action<double> setLocal,
                Func<double> getGlobal, Action<double> setGlobal, Func<bool> getOverride, Action<bool> setOverride,
                double minimum, bool integral)
            {
                var row = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(0, 2, 0, 2) };
                var label = new TextBlock { Text = localLabel, Width = 105, VerticalAlignment = VerticalAlignment.Center };
                label.SetResourceReference(TextBlock.ForegroundProperty, SystemColors.ControlTextBrushKey);
                var local = new TextBoxDark { Width = 65 };
                local.Margin = new Thickness(0, 0, 10, 0);
                var check = new CheckBox { Content = globalLabel, Width = 145, VerticalAlignment = VerticalAlignment.Center, IsChecked = getOverride() };
                check.SetResourceReference(Control.ForegroundProperty, SystemColors.ControlTextBrushKey);
                var global = new TextBoxDark { Width = 65 };
                var culture = System.Globalization.CultureInfo.CurrentCulture;
                string Format(double value) => value.ToString(culture);
                bool Current() => ReferenceEquals(DataContext, room);
                bool get_val(string text, out double value) => double.TryParse(text, System.Globalization.NumberStyles.Float, culture, out value) &&
                    double.IsFinite(value) && value >= minimum && value <= int.MaxValue && (!integral || value == Math.Truncate(value));
                void Update()
                {
                    local.Text = Format(getLocal());
                    global.Text = Format(getGlobal());
                    local.IsEnabled = !getOverride();
                    global.IsEnabled = getOverride();
                }
                void CommitLocal()
                {
                    if (Current() && !getOverride() && get_val(local.Text, out double value) && getLocal() != value)
                        setLocal(value);
                    local.Text = Format(getLocal());
                }
                void CommitGlobal()
                {
                    if (Current() && getOverride() && get_val(global.Text, out double value) && getGlobal() != value)
                    {
                        setGlobal(value);
                        setLocal(value);
                        Settings.Save();
                    }
                    global.Text = Format(getGlobal());
                    local.Text = Format(getLocal());
                }
                commit.Add(() => { if (getOverride()) CommitGlobal(); else CommitLocal(); });
                local.LostKeyboardFocus += (_, _) => CommitLocal();
                global.LostKeyboardFocus += (_, _) => CommitGlobal();
                local.KeyDown += (_, e) => { if (e.Key == Key.Enter) { CommitLocal(); e.Handled = true; } };
                global.KeyDown += (_, e) => { if (e.Key == Key.Enter) { CommitGlobal(); e.Handled = true; } };
                check.Click += (_, _) =>
                {
                    if (!Current())
                        return;
                    double width = room.GridWidth, height = room.GridHeight, thickness = room.GridThicknessPx;
                    setOverride(check.IsChecked == true);
                    if (getOverride())
                        setLocal(getGlobal());
                    else
                    {
                        SetupRoomWithGrids(room);
                        double inferred = getLocal();
                        room.GridWidth = width;
                        room.GridHeight = height;
                        room.GridThicknessPx = thickness;
                        setLocal(inferred);
                    }
                    Settings.Save();
                    foreach (Action update in refresh)
                        update();
                };
                refresh.Add(Update);
                Update();
                row.Children.Add(label);
                row.Children.Add(local);
                row.Children.Add(check);
                row.Children.Add(global);
                panel.Children.Add(row);
            }
            AddRow("Grid Width", "Global grid width", () => room.GridWidth, value => room.GridWidth = value,
                () => native.GlobalGridWidth, value => native.GlobalGridWidth = value,
                () => native.GridWidthEnabled, value => native.GridWidthEnabled = value, 1, true);
            AddRow("Grid Height", "Global grid height", () => room.GridHeight, value => room.GridHeight = value,
                () => native.GlobalGridHeight, value => native.GlobalGridHeight = value,
                () => native.GridHeightEnabled, value => native.GridHeightEnabled = value, 1, true);
            AddRow("Grid Thickness", "Global grid thickness", () => room.GridThicknessPx, value => room.GridThicknessPx = value,
                () => native.GlobalGridThickness, value => native.GlobalGridThickness = value,
                () => native.GridThicknessEnabled, value => native.GridThicknessEnabled = value, 0, false);
            EventHandler closed = null;
            closed = (_, _) =>
            {
                popup.Closed -= closed;
                if (ReferenceEquals(DataContext, room))
                    foreach (Action apply in commit)
                        apply();
                popup.Child = null;
            };
            popup.Closed += closed;
            popup.Child = border;
            popup.IsOpen = true;
        };
        Unloaded += (_, _) => popup.IsOpen = false;
        button.IsVisibleChanged += (_, _) => { if (!button.IsVisible) popup.IsOpen = false; };
        DataContextChanged += (_, _) => popup.IsOpen = false;
        return button;
    }
}
