using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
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
using UndertaleModLib.Util;
using ImageMagick;
using UndertaleModTool;

internal sealed class NativeSpriteFrameView : Grid
{
    private enum EditTool
    {
        Drag, SetOrigin, Pencil, Eraser, Eyedropper
    }
    private readonly Func<UndertaleData> getData;
    private readonly Func<bool> shouldGenerateMask;
    private readonly Action<UndertaleSprite> onSpriteCreated;
    private readonly Action<UndertaleSprite> onSpriteChanged;
    private readonly ScrollViewer scroll;
    private readonly Canvas viewport;
    private readonly Border targetBorder;
    private readonly Border areaBorder;
    private readonly DrawingBrush checkerboard;
    private readonly Image image;
    private readonly Image referenceImage;
    private readonly Canvas imageLayer;
    private readonly Border canvasBorder;
    private readonly System.Windows.Shapes.Rectangle originMarker;
    private readonly TextBox offsetXBox, offsetYBox;
    private readonly Popup offsetPopup;
    private readonly Dictionary<EditTool, ButtonDark> toolButtons = new();
    private bool updatingOffsetFields;
    private double cameraX, cameraY;
    private double checkerOffsetX, checkerOffsetY;
    private Point dragScreenStart;
    private double panStartX, panStartY;
    private double spriteDragOriginX, spriteDragOriginY;
    private readonly CheckBox showBorders;
    private readonly Border colorSwatch;
    private readonly TextBlock frameText, statusText;
    private readonly ButtonDark backButton, nextButton, playButton, undoButton, redoButton, saveAsNewButton, applyButton, discardButton;
    private readonly ButtonDark inkButton, referenceButton;
    private readonly DispatcherTimer animation;
    private readonly ComboBoxDark previewSpeedSelector;
    private NativeSpriteEditDocument doc;
    private UndertaleSprite sourceSprite;
    private UndertaleSprite referenceSprite;
    private WriteableBitmap editedBitmap;
    private double zoom = 1;
    private bool zoomInitialized;
    private bool isActive;
    private bool drawing;
    private bool draggingOrigin;
    private bool placingOrigin;
    private bool originPlacementUndoRecorded;
    private bool panning;
    private Point lastPanPosition;
    private int lastPaintX, lastPaintY;
    private EditTool currentTool = EditTool.Drag;
    private Color ink = Colors.White;
    private Popup colorPopup;
    private Popup referencePopup;
    private TextBox referenceFilter;
    private ListBox referenceList;
    private int referenceLoadVersion;
    private CancellationTokenSource referenceLoadCancellation;
    private bool initializedDocument;

    internal NativeSpriteFrameView(Func<UndertaleData> dataProvider, Func<bool> generateMaskEnabled, Action<UndertaleSprite> spriteCreated, Action<UndertaleSprite> spriteChanged)
    {
        getData = dataProvider ?? throw new ArgumentNullException(nameof(dataProvider));
        shouldGenerateMask = generateMaskEnabled ?? throw new ArgumentNullException(nameof(generateMaskEnabled));
        onSpriteCreated = spriteCreated;
        onSpriteChanged = spriteChanged;
        RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });
        RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });

        var controls = new StackPanel { Margin = new Thickness(7, 5, 7, 5) };
        var originRow = new WrapPanel
        {
            Orientation = Orientation.Horizontal,
            Margin = new Thickness(0, 0, 0, 5)
        };
        originRow.Children.Add(new TextBlock
        {
            Text = "Offset (X, Y):",
            VerticalAlignment = VerticalAlignment.Center,
            Margin = new Thickness(3, 0, 9, 0)
        });
        offsetXBox = new TextBoxDark
        {
            Width = 48,
            Height = 21,
            MinHeight = 0,
            Margin = new Thickness(1, 0, 0, 0),
        };
        offsetYBox = new TextBoxDark
        {
            Width = 48,
            Height = 21,
            MinHeight = 0,
            Margin = new Thickness(1, 0, 1, 0),
        };


        originRow.Children.Add(offsetXBox);
        originRow.Children.Add(offsetYBox);
        var originPresets = make_button("...", "Choose one of the nine origin presets",
            () =>
            {
                offsetPopup.IsOpen = !offsetPopup.IsOpen;
            });
        originPresets.MinWidth = 46;
        originPresets.Width = 46;
        originPresets.Height = 23;
        originPresets.Padding = new Thickness(2, 0, 2, 0);
        originPresets.VerticalContentAlignment = VerticalAlignment.Center;
        originRow.Children.Add(originPresets);
        string[] presets =
        {
            "Top Left", "Top Center", "Top Right",
            "Middle Left", "Middle Center", "Middle Right",
            "Bottom Left", "Bottom Center", "Bottom Right"
        };
        var presetList = new ListBox
        {
            Background = new SolidColorBrush(Color.FromRgb(44, 41, 49)),
            Width = 150,
            Height = 195
        };

        presetList.SetResourceReference(Control.BackgroundProperty, SystemColors.ControlBrushKey);
        presetList.SetResourceReference(Control.ForegroundProperty, SystemColors.ControlTextBrushKey);
        foreach (string name in presets)
            presetList.Items.Add(name);
        offsetPopup = new Popup
        {
            PlacementTarget = originPresets,
            Placement = PlacementMode.Bottom,
            StaysOpen = false,
            Child = presetList
        };
        presetList.SelectionChanged += (_, _) =>
        {
            if (!offsetPopup.IsOpen || presetList.SelectedIndex < 0 || doc == null)
                return;
            int n = presetList.SelectedIndex;
            doc.push_undo();
            doc.set_origin(n % 3 == 0 ? 0 : n % 3 == 1 ? doc.LogicalWidth / 2 : doc.LogicalWidth,
                n / 3 == 0 ? 0 : n / 3 == 1 ? doc.LogicalHeight / 2 : doc.LogicalHeight);
            offsetPopup.IsOpen = false;
            presetList.SelectedIndex = -1;
            refresh_canvas();
        };
        void CommitOffsets()
        {
            if (doc == null || updatingOffsetFields)
                return;
            if (!aseprite_math_thing.eval_int(offsetXBox.Text, out int x) ||
                !aseprite_math_thing.eval_int(offsetYBox.Text, out int y))
            {
                update_offsets();
                return;
            }
            offsetXBox.Text = x.ToString(CultureInfo.InvariantCulture);
            offsetYBox.Text = y.ToString(CultureInfo.InvariantCulture);
            if (x == doc.OriginX && y == doc.OriginY)
                return;
            doc.push_undo();
            doc.set_origin(x, y);
            refresh_canvas();
        }
        offsetXBox.LostKeyboardFocus += (_, _) => CommitOffsets();
        offsetYBox.LostKeyboardFocus += (_, _) => CommitOffsets();
        offsetXBox.KeyDown += (_, e) =>
        {
            if (e.Key == Key.Enter)
            {
                CommitOffsets();
                e.Handled = true;
            }
        };
        offsetYBox.KeyDown += (_, e) =>
        {
            if (e.Key == Key.Enter)
            {
                CommitOffsets();
                e.Handled = true;
            }
        };
        controls.Children.Add(originRow);

        var row = new WrapPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(0, 0, 0, 5) };
        foreach (var (label, action) in new (string, EditTool)[]
        {
            ("Drag", EditTool.Drag), ("Set Origin", EditTool.SetOrigin),
            ("Pencil", EditTool.Pencil), ("Eraser", EditTool.Eraser), ("Eyedropper", EditTool.Eyedropper)
        })
        {
            var button = make_button(label, action switch
            {
                EditTool.Drag => "Drag the sprite around the fixed origin marker. Use middle click to pan.",
                EditTool.SetOrigin => "Click a sprite pixel to place the origin.",
                EditTool.Pencil => "Draw with the selected color.",
                EditTool.Eraser => "Erase pixels from the sprite.",
                EditTool.Eyedropper => "Set your drawing color to the selected pixel.",
                _ => label
            }, () => select_tool(action));
            toolButtons[action] = button;
            row.Children.Add(button);
        }

        inkButton = make_button("Color", "Current color #FFFFFFFF: Choose a new drawing color", toggle_color_popup);
        colorSwatch = new Border
        {
            Width = 17,
            Height = 17,
            Margin = new Thickness(0, 0, 5, 0),
            Background = new SolidColorBrush(ink),
            BorderThickness = new Thickness(1),
            BorderBrush = Brushes.LightGray
        };
        inkButton.Content = new StackPanel
        {
            Orientation = Orientation.Horizontal,
            Children = { colorSwatch, new TextBlock { Text = "Color", VerticalAlignment = VerticalAlignment.Center } }
        };
        row.Children.Add(inkButton);
        row.Children.Add(flip_button(true));
        row.Children.Add(flip_button(false));
        undoButton = make_button("Undo", "Undo edit", undo_edit);
        redoButton = make_button("Redo", "Redo edit", redo_edit);
        row.Children.Add(undoButton);
        row.Children.Add(redoButton);
        referenceButton = make_button("Reference Sprite", "Search for a reference sprite overlay", toggle_reference_picker);
        row.Children.Add(referenceButton);
        controls.Children.Add(row);
        showBorders = new CheckBox
        {
            Content = "Show Borders",
            IsChecked = true,
            VerticalAlignment = VerticalAlignment.Center,
            Margin = new Thickness(9, 1, 4, 1),
            ToolTip = "Show sprite bounds"
        };

        showBorders.Checked += (_, _) => update_borders();
        showBorders.Unchecked += (_, _) => update_borders();
        row.Children.Add(showBorders);

        var playback = new WrapPanel { Orientation = Orientation.Horizontal };
        backButton = make_button("◀", "Previous frame", () => step(-1));
        nextButton = make_button("▶", "Next frame", () => step(1));
        playButton = make_button("Play", "Play/pause animation", toggle_playback);
        playback.Children.Add(backButton);
        playback.Children.Add(playButton);
        playback.Children.Add(nextButton);
        previewSpeedSelector = sprite_preview.create_speed_selector();
        playback.Children.Add(previewSpeedSelector);
        frameText = new TextBlock { VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(8, 0, 10, 0) };
        playback.Children.Add(frameText);
        saveAsNewButton = make_button("Save As New", "Create a new sprite resource from the current edits", save_as_new);
        applyButton = make_button("Apply", "Apply changes to the current sprite", apply_edits);
        discardButton = make_button("Discard", "Discard unsaved frame changes", discard_edits);
        playback.Children.Add(saveAsNewButton);
        playback.Children.Add(applyButton);
        playback.Children.Add(discardButton);
        controls.Children.Add(playback);
        Grid.SetRow(controls, 0);
        Children.Add(controls);

        checkerboard = checkerboard_brush();
        scroll = new ScrollViewer
        {
            HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled,
            VerticalScrollBarVisibility = ScrollBarVisibility.Disabled,
            Focusable = true
        };
        viewport = new Canvas
        {
            Background = checkerboard,
            ClipToBounds = true,
            MinHeight = 100,
            MinWidth = 100
        };
        canvasBorder = new Border
        {
            BorderThickness = new Thickness(0),
            BorderBrush = Brushes.Transparent,
            Background = Brushes.Transparent,
            LayoutTransform = new ScaleTransform(1, 1),
            SnapsToDevicePixels = true
        };
        imageLayer = new Canvas { ClipToBounds = false };
        image = new Image { Stretch = Stretch.Fill, SnapsToDevicePixels = true };
        RenderOptions.SetBitmapScalingMode(image, BitmapScalingMode.NearestNeighbor);
        imageLayer.Children.Add(image);
        referenceImage = new Image
        {
            Stretch = Stretch.Fill,
            Opacity = 0.5,
            IsHitTestVisible = false,
            Visibility = Visibility.Collapsed
        };
        RenderOptions.SetBitmapScalingMode(referenceImage, BitmapScalingMode.NearestNeighbor);
        viewport.Children.Add(referenceImage);
        canvasBorder.Child = imageLayer;
        viewport.Children.Add(canvasBorder);
        Canvas.SetZIndex(canvasBorder, 3);
        areaBorder = new Border
        {
            BorderBrush = Brushes.DarkRed,
            BorderThickness = new Thickness(3),
            Opacity = 0.75,
            IsHitTestVisible = false
        };
        viewport.Children.Add(areaBorder);
        Canvas.SetZIndex(areaBorder, 4);
        targetBorder = new Border
        {
            BorderBrush = Brushes.DarkCyan,
            BorderThickness = new Thickness(3),
            Opacity = 0.75,
            IsHitTestVisible = false
        };
        viewport.Children.Add(targetBorder);
        Canvas.SetZIndex(targetBorder, 5);
        var cross = new GeometryGroup();
        cross.Children.Add(new RectangleGeometry(new Rect(6, 0, 4, 16)));
        cross.Children.Add(new RectangleGeometry(new Rect(0, 6, 16, 4)));
        originMarker = new System.Windows.Shapes.Rectangle
        {
            Width = 16,
            Height = 16,
            Fill = new DrawingBrush(new GeometryDrawing(Brushes.Blue, null, cross))
            {
                Viewport = new Rect(0, 0, 16, 16),
                ViewportUnits = BrushMappingMode.Absolute,
                Viewbox = new Rect(0, 0, 16, 16),
                ViewboxUnits = BrushMappingMode.Absolute,
                Stretch = Stretch.None
            },
            IsHitTestVisible = false
        };
        viewport.Children.Add(originMarker);
        Canvas.SetZIndex(originMarker, 10);
        scroll.Content = viewport;
        scroll.SizeChanged += (_, _) =>
        {
            viewport.Width = Math.Max(1, scroll.ActualWidth);
            viewport.Height = Math.Max(1, scroll.ActualHeight);
            update_view();
        };
        Grid.SetRow(scroll, 1);
        Children.Add(scroll);

        statusText = new TextBlock
        {
            Margin = new Thickness(8, 5, 8, 7),
            Opacity = 0.82,
            TextWrapping = TextWrapping.Wrap
        };
        Grid.SetRow(statusText, 2);
        Children.Add(statusText);

        animation = new DispatcherTimer(DispatcherPriority.Background) { Interval = TimeSpan.FromMilliseconds(100) };
        previewSpeedSelector.SelectionChanged += (_, _) =>
        {
            if (animation.IsEnabled)
                update_playback_interval();
        };
        animation.Tick += (_, _) =>
        {
            if (doc == null || doc.Frames.Count < 2)
                stop_playback();
            else
                step(1);
        };

        PreviewKeyDown += (_, e) =>
        {
            if (e.Handled || !isActive || doc == null || !IsKeyboardFocusWithin ||
                Keyboard.FocusedElement is TextBoxBase or PasswordBox or ComboBox ||
                drawing || draggingOrigin || placingOrigin || panning || offsetPopup.IsOpen ||
                colorPopup?.IsOpen == true || referencePopup?.IsOpen == true)
                return;
            if (Keyboard.Modifiers == ModifierKeys.Control && e.Key == Key.Z)
            {
                e.Handled = true;
                undo_edit();
            }
            else if ((Keyboard.Modifiers == ModifierKeys.Control && e.Key == Key.Y) ||
                     (Keyboard.Modifiers == (ModifierKeys.Control | ModifierKeys.Shift) && e.Key == Key.Z))
            {
                e.Handled = true;
                redo_edit();
            }
        };
        scroll.PreviewMouseWheel += (_, e) =>
        {
            set_zoom(Math.Max(0.25, zoom + e.Delta / 240.0));
            e.Handled = true;
        };
        viewport.MouseLeftButtonDown += canvas_down;
        viewport.MouseMove += canvas_move;
        viewport.MouseLeftButtonUp += canvas_up;
        viewport.LostMouseCapture += (_, _) =>
        {
            drawing = false;
            draggingOrigin = false;
            placingOrigin = false;
            originPlacementUndoRecorded = false;
        };
        select_tool(EditTool.Drag);
        scroll.PreviewMouseDown += (_, e) =>
        {
            if (e.ChangedButton is MouseButton.Left or MouseButton.Middle)
                scroll.Focus();
            if (e.ChangedButton != MouseButton.Middle)
                return;
            if (Keyboard.Modifiers == ModifierKeys.Control)
            {
                cameraX = 0;
                cameraY = 0;
                set_zoom(1);
                e.Handled = true;
                return;
            }
            panning = true;
            lastPanPosition = e.GetPosition(viewport);
            panStartX = cameraX;
            panStartY = cameraY;
            viewport.CaptureMouse();
            e.Handled = true;
        };
        scroll.PreviewMouseMove += (_, e) =>
        {
            if (!panning)
                return;
            Point now = e.GetPosition(viewport);
            cameraX = panStartX + (now.X - lastPanPosition.X) / zoom;
            cameraY = panStartY + (now.Y - lastPanPosition.Y) / zoom;
            update_view();
            e.Handled = true;
        };
        scroll.PreviewMouseUp += (_, e) =>
        {
            if (e.ChangedButton != MouseButton.Middle)
                return;
            panning = false;
            viewport.ReleaseMouseCapture();
            e.Handled = true;
        };
        viewport.LostMouseCapture += (_, _) => panning = false;
        DataContextChanged += (_, _) => load_sprite();
        Unloaded += (_, _) => deactivate();
        update_status();
    }

    internal void activate()
    {
        isActive = true;
        load_sprite();
        update_reference();
        if (!zoomInitialized)
            set_zoom(1);
    }
    internal bool HasPendingFrameEdits => doc?.HasChanges == true;

    internal void refresh_options() => update_buttons();

    internal void reload()
    {
        if (HasPendingFrameEdits)
            return;
        initializedDocument = false;
        load_sprite();
    }

    internal void deactivate()
    {
        isActive = false;
        stop_playback();
        colorPopup?.SetCurrentValue(Popup.IsOpenProperty, false);
        referencePopup?.SetCurrentValue(Popup.IsOpenProperty, false);
        referenceLoadCancellation?.Cancel();
    }

    private static ButtonDark make_button(string name, string tip, Action onClick)
    {
        var b = new ButtonDark
        {
            Content = name,
            ToolTip = tip,
            MinWidth = 38,
            MinHeight = 0,
            Padding = new Thickness(7, 4, 7, 4),
            Margin = new Thickness(2, 1, 2, 1)
        };

        b.Click += (_, _) => onClick();
        return b;
    }
    private DrawingBrush checkerboard_brush()
    {
        var dictionary = new ResourceDictionary
        {
            Source = new Uri("pack://application:,,,/MewMewModTool;component/Controls/TransparencyGridBrush.xaml",
                UriKind.Absolute)
        };
        Resources.MergedDictionaries.Add(dictionary);
        var brush = (DrawingBrush)dictionary["TransparencyGridBrushBrush"];
        brush.Viewbox = new Rect(0, 0, 16, 16);
        brush.ViewboxUnits = BrushMappingMode.Absolute;
        brush.Stretch = Stretch.Fill;
        return brush;
    }

    internal bool load_sprite(bool leaving = false, bool retain = false)
    {
        if (leaving && doc?.HasChanges != true)
            return true;
        var requested = leaving ? null : DataContext as UndertaleSprite;
        if (ReferenceEquals(requested, sourceSprite) && initializedDocument)
            return true;
        if (doc?.HasChanges == true && !ReferenceEquals(requested, sourceSprite))
        {
            var answer = MessageBoxExtensions.ShowMewMewDialog(Window.GetWindow(this),
                "Apply pending changes to the previous sprite before switching?\n" +
                "Choose No to discard those changes.",
                "Mew Mew Sprite Editor", MessageBoxButton.YesNo, MessageBoxImage.Question);
            if (leaving && answer != MessageBoxResult.Yes && answer != MessageBoxResult.No)
                return false;
            if (leaving && answer == MessageBoxResult.Yes &&
                (!ReferenceEquals(getData(), doc.Data) || doc.Data?.Sprites?.Contains(doc.Sprite) != true))
                return false;
            if (answer == MessageBoxResult.Yes && ReferenceEquals(getData(), doc.Data))
            {
                try
                {
                    doc.apply();
                    onSpriteChanged?.Invoke(doc.Sprite);
                }
                catch (Exception ex)
                {
                    MessageBoxExtensions.ShowMewMewDialog(Window.GetWindow(this), "Could not apply changes to the previous sprite:\n" + ex.Message,
                        "Mew Mew Sprite Editor", MessageBoxButton.OK, MessageBoxImage.Error);
                    if (leaving)
                        return false;
                }
            }
        }
        if (leaving && retain)
            requested = DataContext as UndertaleSprite;
        stop_playback();
        sourceSprite = requested;
        initializedDocument = true;
        doc = null;
        image.Source = null;
        editedBitmap = null;
        zoomInitialized = false;
        cameraX = 0;
        cameraY = 0;
        checkerOffsetX = checkerOffsetY = 0;
        if (requested != null)
        {
            try
            {
                doc = NativeSpriteEditDocument.load(getData(), requested);
            }
            catch (Exception error)
            {
                statusText.Text = "Unable to load editable frames: " + error.Message;
            }
        }
        refresh_canvas();
        return true;
    }

    private void refresh_canvas()
    {
        if (doc == null || doc.Current == null)
        {
            canvasBorder.Visibility = Visibility.Collapsed;
            frameText.Text = "No editable frames";
            update_buttons();
            return;
        }
        canvasBorder.Visibility = Visibility.Visible;
        canvasBorder.Width = doc.Width;
        canvasBorder.Height = doc.Height;
        imageLayer.Width = doc.Width;
        imageLayer.Height = doc.Height;
        image.Width = doc.Width;
        image.Height = doc.Height;
        if (editedBitmap == null || editedBitmap.PixelWidth != doc.Width || editedBitmap.PixelHeight != doc.Height)
        {
            editedBitmap = new WriteableBitmap(doc.Width, doc.Height, 96, 96,
                PixelFormats.Bgra32, null);
            image.Source = editedBitmap;
        }
        write_pixels();
        update_reference();
        update_offsets();
        update_view();
        frameText.Text = $"Frame {doc.FrameIndex + 1} / {doc.Frames.Count}";
        update_buttons();
        update_status();
    }

    private void write_pixels()
    {
        if (doc?.Current == null || editedBitmap == null)
            return;
        byte[] rgba = doc.Current.Rgba;
        byte[] bgra = new byte[rgba.Length];
        for (int i = 0; i < rgba.Length; i += 4)
        {
            bgra[i] = rgba[i + 2];
            bgra[i + 1] = rgba[i + 1];
            bgra[i + 2] = rgba[i];
            bgra[i + 3] = rgba[i + 3];
        }
        editedBitmap.WritePixels(new Int32Rect(0, 0, doc.Width, doc.Height),
            bgra, checked(doc.Width * 4), 0);
    }

    private void update_buttons()
    {
        bool hasFrames = doc?.Current != null;
        backButton.IsEnabled = nextButton.IsEnabled = playButton.IsEnabled = previewSpeedSelector.IsEnabled = hasFrames && doc.Frames.Count > 1;
        undoButton.IsEnabled = doc?.CanUndo == true;
        redoButton.IsEnabled = doc?.CanRedo == true;
        saveAsNewButton.IsEnabled = doc?.Current != null;
        applyButton.IsEnabled = doc?.Current != null && (doc.HasChanges || shouldGenerateMask());
        discardButton.IsEnabled = doc?.HasChanges == true;
    }
    private void update_status()
    {
        if (doc == null)
        {
            if (string.IsNullOrWhiteSpace(statusText.Text))
                statusText.Text = "No editable sprite is selected.";
            return;
        }
        statusText.Text = $"{currentTool}: Wheel zoom: Middle-drag pan: " +
            (doc.HasChanges ? "Pending edits" : "No pending edits");
    }
    private void step(int step)
    {
        if (doc == null)
            return;
        doc.step(step);
        refresh_canvas();
    }
    private void toggle_playback()
    {
        if (animation.IsEnabled)
            stop_playback();
        else if (doc?.Frames.Count > 1)
        {
            update_playback_interval();
            animation.Start();
            playButton.Content = "Pause";
        }
    }
    private void update_playback_interval()
    {
        float speed = sourceSprite.GMS2PlaybackSpeed;
        double gameFps = getData()?.GeneralInfo?.GMS2FPS ?? 30;
        double fps = sprite_preview.playback_fps(speed, (int)sourceSprite.GMS2PlaybackSpeedType, gameFps);
        if (!double.IsFinite(fps) || fps < 0.1)
            fps = 15;
        double multiplier = sprite_preview.speed_multiplier(previewSpeedSelector.SelectedIndex);
        double nativeInterval = Math.Clamp(1000 / fps, 16, 10000);
        animation.Interval = sprite_preview.preview_interval(nativeInterval, multiplier);
    }
    private void stop_playback()
    {
        animation.Stop();
        playButton.Content = "Play";
    }

    private void set_zoom(double value)
    {
        zoom = Math.Clamp(value, 0.25, 128);
        zoomInitialized = true;
        if (canvasBorder.LayoutTransform is ScaleTransform transform)
        {
            transform.ScaleX = zoom;
            transform.ScaleY = zoom;
        }
        update_view();
    }

    private void select_tool(EditTool tool)
    {
        currentTool = tool;
        foreach (var item in toolButtons)
            item.Value.Content = (item.Key == tool ? "● " : "") +
                (item.Key == EditTool.SetOrigin ? "Set Origin" : item.Key.ToString());
        update_status();
    }

    private void update_offsets()
    {
        if (doc == null)
            return;
        updatingOffsetFields = true;
        try
        {
            offsetXBox.Text = doc.OriginX.ToString();
            offsetYBox.Text = doc.OriginY.ToString();
        }
        finally
        {
            updatingOffsetFields = false;
        }
    }

    private void update_view()
    {
        if (doc == null || viewport == null || canvasBorder == null)
            return;
        double cx = (viewport.ActualWidth * 0.5) + cameraX * zoom;
        double cy = (viewport.ActualHeight * 0.5) + cameraY * zoom;
        Canvas.SetLeft(originMarker, cx - 6);
        Canvas.SetTop(originMarker, cy - 6);
        double x = cx - doc.OriginX * zoom;
        double y = cy - doc.OriginY * zoom;
        Canvas.SetLeft(canvasBorder, x);
        Canvas.SetTop(canvasBorder, y);
        areaBorder.Width = doc.LogicalWidth * zoom;
        areaBorder.Height = doc.LogicalHeight * zoom;
        Canvas.SetLeft(areaBorder, x);
        Canvas.SetTop(areaBorder, y);
        Canvas.SetZIndex(referenceImage, 2);

        var item = doc.Current?.Source?.Texture;
        double tx = item?.TargetX ?? 0, ty = item?.TargetY ?? 0;
        double tw = item?.TargetWidth ?? doc.Width;
        double th = item?.TargetHeight ?? doc.Height;
        targetBorder.Width = tw * zoom;
        targetBorder.Height = th * zoom;
        Canvas.SetLeft(targetBorder, x + tx * zoom);
        Canvas.SetTop(targetBorder, y + ty * zoom);

        if (referenceImage.Source is BitmapSource refBitmap && referenceSprite != null)
        {
            referenceImage.Width = refBitmap.PixelWidth * zoom;
            referenceImage.Height = refBitmap.PixelHeight * zoom;
            Canvas.SetLeft(referenceImage, cx - referenceSprite.OriginXWrapper * zoom);
            Canvas.SetTop(referenceImage, cy - referenceSprite.OriginYWrapper * zoom);
        }
        checkerboard.Viewport = new Rect(cx + checkerOffsetX * zoom, cy + checkerOffsetY * zoom, 16 * zoom, 16 * zoom);
        update_borders();
    }

    private bool get_cell(MouseEventArgs e, out int x, out int y)
    {
        Point point = e.GetPosition(imageLayer);
        x = (int)Math.Floor(point.X);
        y = (int)Math.Floor(point.Y);
        return doc != null && x >= 0 && y >= 0 && x < doc.Width && y < doc.Height;
    }
    private void canvas_down(object sender, MouseButtonEventArgs e)
    {
        if (e.ChangedButton != MouseButton.Left || doc == null)
            return;
        stop_playback();
        Point screen = e.GetPosition(viewport);

        if (currentTool == EditTool.Drag)
        {
            doc.push_undo();
            draggingOrigin = true;
            dragScreenStart = screen;
            spriteDragOriginX = doc.OriginX;
            spriteDragOriginY = doc.OriginY;
            viewport.CaptureMouse();
            e.Handled = true;
            return;
        }

        Point pixelPoint = e.GetPosition(imageLayer);
        int x = (int)Math.Floor(pixelPoint.X);
        int y = (int)Math.Floor(pixelPoint.Y);
        if (currentTool == EditTool.SetOrigin)
        {
            placingOrigin = true;
            originPlacementUndoRecorded = false;
            viewport.CaptureMouse();
            place_origin(x, y);
            e.Handled = true;
            return;
        }

        if (!get_cell(e, out x, out y))
            return;
        if (currentTool == EditTool.Eyedropper)
        {
            if (doc.get_pixel(x, y, out Color sampled))
            {
                ink = sampled;
                update_color();
            }
            e.Handled = true;
            return;
        }

        doc.push_undo();
        drawing = true;
        lastPaintX = x;
        lastPaintY = y;
        doc.paint_line(x, y, x, y, currentTool == EditTool.Eraser ? Colors.Transparent : ink);
        write_pixels();
        viewport.CaptureMouse();
        update_buttons();
        e.Handled = true;
    }

    private void place_origin(int x, int y)
    {
        if (x == doc.OriginX && y == doc.OriginY)
            return;
        if (!originPlacementUndoRecorded)
        {
            doc.push_undo();
            originPlacementUndoRecorded = true;
        }
        checkerOffsetX -= (double)x - doc.OriginX;
        checkerOffsetY -= (double)y - doc.OriginY;
        cameraX += (double)x - doc.OriginX;
        cameraY += (double)y - doc.OriginY;
        doc.set_origin(x, y);
        update_offsets();
        update_view();
        update_buttons();
        update_status();
    }

    private void canvas_move(object sender, MouseEventArgs e)
    {
        if (!drawing && !draggingOrigin && !placingOrigin)
            return;
        if (e.LeftButton != MouseButtonState.Pressed)
        {
            canvas_up(sender, null);
            return;
        }

        if (placingOrigin)
        {
            Point p = e.GetPosition(imageLayer);
            place_origin((int)Math.Floor(p.X), (int)Math.Floor(p.Y));
            return;
        }

        if (draggingOrigin)
        {
            Point p = e.GetPosition(viewport);
            int x = (int)Math.Round(spriteDragOriginX + (dragScreenStart.X - p.X) / zoom);
            int y = (int)Math.Round(spriteDragOriginY + (dragScreenStart.Y - p.Y) / zoom);
            doc.set_origin(x, y);
            update_offsets();
            update_view();
        }
        else
        {
            Point p = e.GetPosition(imageLayer);
            int x = Math.Clamp((int)Math.Floor(p.X), -1, doc.Width);
            int y = Math.Clamp((int)Math.Floor(p.Y), -1, doc.Height);
            doc.paint_line(lastPaintX, lastPaintY, x, y,
                currentTool == EditTool.Eraser ? Colors.Transparent : ink);
            lastPaintX = x;
            lastPaintY = y;
            write_pixels();
        }
        update_buttons();
        update_status();
    }

    private void canvas_up(object sender, MouseButtonEventArgs e)
    {
        if (!drawing && !draggingOrigin && !placingOrigin)
            return;
        drawing = false;
        draggingOrigin = false;
        placingOrigin = false;
        originPlacementUndoRecorded = false;
        if (viewport.IsMouseCaptured)
            viewport.ReleaseMouseCapture();
        refresh_canvas();
    }

    private ButtonDark flip_button(bool horizontal)
    {
        var button = make_button(horizontal ? "Flip H" : "Flip V",
            horizontal ? "Flip current frame horizontally" : "Flip current frame vertically",
            () => flip(horizontal));
        HoldMenu.attach(button, () =>
        {
            if (doc?.Current == null)
                return null;
            stop_playback();
            var document = doc;
            int start = document.FrameIndex;
            var menu = new ContextMenuDark();
            var item = new MenuItem { Header = "Flip Current and Remaining Frames" };
            item.Click += (_, _) =>
            {
                if (isActive && ReferenceEquals(doc, document) && doc.FrameIndex == start)
                    flip(horizontal, true);
            };
            menu.Items.Add(item);

            return menu;
        });
        return button;
    }

    private void flip(bool horizontal, bool remaining = false)
    {
        if (doc?.Current == null)
            return;
        stop_playback();
        doc.push_undo();
        doc.flip(horizontal, remaining);
        refresh_canvas();
    }
    private void undo_edit()
    {
        if (doc?.undo_edit() == true)
            refresh_canvas();
    }
    private void redo_edit()
    {
        if (doc?.redo_edit() == true)
            refresh_canvas();
    }
    private string prompt_name()
    {
        var owner = Window.GetWindow(this);
        var window = new MewWindow
        {
            Title = "Save As New Sprite",
            Owner = owner,
            WindowStartupLocation = owner == null ? WindowStartupLocation.CenterScreen : WindowStartupLocation.CenterOwner,
            SizeToContent = SizeToContent.WidthAndHeight,
            ResizeMode = ResizeMode.NoResize,
            ShowInTaskbar = false,
            Background = new SolidColorBrush(Color.FromRgb(38, 36, 43)),
            Foreground = Brushes.White
        };
        var root = new StackPanel { Margin = new Thickness(12), MinWidth = 330 };
        root.Children.Add(new TextBlock
        {
            Text = "New sprite name:",
            Margin = new Thickness(0, 0, 0, 5)
        });
        var nameBox = new TextBoxDark
        {
            Text = (sourceSprite?.Name?.Content ?? "sprite") + "_copy",
            MinWidth = 300,
            Margin = new Thickness(0, 0, 0, 10),
        };
        root.Children.Add(nameBox);
        var buttons = new StackPanel
        {
            Orientation = Orientation.Horizontal,
            HorizontalAlignment = HorizontalAlignment.Right
        };
        var create = new ButtonDark { Content = "Create", MinWidth = 82, Margin = new Thickness(2) };
        var cancel = new ButtonDark { Content = "Cancel", MinWidth = 82, Margin = new Thickness(2) };



        buttons.Children.Add(create);
        buttons.Children.Add(cancel);
        root.Children.Add(buttons);
        window.Content = root;


        string result = null;
        void Submit()
        {
            string candidate = nameBox.Text?.Trim() ?? "";
            if (candidate.Length == 0)
            {
                MessageBoxExtensions.ShowMewMewDialog(window, "Sprite name cannot be empty.", "Mew Mew Sprite Editor",
                    MessageBoxButton.OK, MessageBoxImage.Warning);
                return;
            }
            var data = getData();
            if (data?.Sprites?.Any(sprite => sprite != null &&
                string.Equals(sprite.Name?.Content, candidate, StringComparison.OrdinalIgnoreCase)) == true)
            {
                MessageBoxExtensions.ShowMewMewDialog(window, $"A sprite named \"{candidate}\" already exists.",
                    "Mew Mew Sprite Editor", MessageBoxButton.OK, MessageBoxImage.Warning);
                return;
            }
            result = candidate;
            window.DialogResult = true;
        }

        create.Click += (_, _) => Submit();
        cancel.Click += (_, _) => window.DialogResult = false;
        nameBox.KeyDown += (_, e) =>
        {
            if (e.Key == Key.Enter)
            {
                Submit();
                e.Handled = true;
            }
            else if (e.Key == Key.Escape)
            {
                window.DialogResult = false;
                e.Handled = true;
            }
        };
        window.Loaded += (_, _) =>
        {
            nameBox.Focus();
            nameBox.SelectAll();
        };
        window.ShowDialog();
        return result;
    }

    private void save_as_new()
    {
        if (doc?.Current == null || sourceSprite == null)
            return;
        string newName = prompt_name();
        if (string.IsNullOrEmpty(newName))
            return;
        try
        {
            stop_playback();
            if (!ReferenceEquals(getData(), doc.Data) ||
                !ReferenceEquals(DataContext, sourceSprite))
                throw new InvalidOperationException("Save As New failed because the sprite or loaded game changed.");

            UndertaleSprite clone = doc.save_as_new(newName, shouldGenerateMask());
            sourceSprite = clone;
            initializedDocument = true;
            onSpriteCreated?.Invoke(clone);
            refresh_canvas();
            MessageBoxExtensions.ShowMewMewDialog(Window.GetWindow(this), $"{newName} was created.", "Mew Mew Sprite Editor",
                MessageBoxButton.OK, MessageBoxImage.Information);
        }
        catch (Exception error)
        {
            MessageBoxExtensions.ShowMewMewDialog(Window.GetWindow(this), "Unable to create " + newName + "\n" + error.Message,
                "Mew Mew Sprite Editor", MessageBoxButton.OK, MessageBoxImage.Error);
        }
    }

    private void apply_edits()
    {
        if (doc == null || (!doc.HasChanges && !shouldGenerateMask()))
            return;
        try
        {
            stop_playback();
            if (!ReferenceEquals(getData(), doc.Data) ||
                !ReferenceEquals(DataContext, sourceSprite))
                throw new InvalidOperationException("The sprite or loaded game changed. Apply was blocked.");
            doc.apply(shouldGenerateMask());
            onSpriteChanged?.Invoke(doc.Sprite);
            refresh_canvas();
        }
        catch (Exception error)
        {
            MessageBoxExtensions.ShowMewMewDialog(Window.GetWindow(this), "Sprite edits could not be applied:\n" + error.Message,
                "Mew Mew Sprite Editor", MessageBoxButton.OK, MessageBoxImage.Error);
        }
    }
    private void discard_edits()
    {
        if (doc?.HasChanges != true || sourceSprite == null)
            return;
        var result = MessageBoxExtensions.ShowMewMewDialog(Window.GetWindow(this), "Discard pending changes?", "Mew Mew Sprite Editor",
            MessageBoxButton.YesNo, MessageBoxImage.Question);
        if (result != MessageBoxResult.Yes)
            return;
        initializedDocument = false;
        load_sprite();
    }

    private void update_borders()
    {
        bool visible = showBorders?.IsChecked == true;
        areaBorder.BorderThickness = new Thickness(3);
        targetBorder.BorderThickness = new Thickness(3);
        areaBorder.Visibility = visible ? Visibility.Visible : Visibility.Collapsed;
        targetBorder.Visibility = visible ? Visibility.Visible : Visibility.Collapsed;
    }

    private void update_color()
    {
        colorSwatch.Background = new SolidColorBrush(ink);
        inkButton.ToolTip = $"Current color #{ink.R:X2}{ink.G:X2}{ink.B:X2}{ink.A:X2}: Click to change";
    }

    private void toggle_color_popup()
    {
        if (colorPopup == null)
        {
            var fields = new StackPanel { Background = new SolidColorBrush(Color.FromRgb(50, 50, 50)), Width = 220, Margin = new Thickness(3) };
            var preview = new Border { Height = 24, Background = new SolidColorBrush(ink), Margin = new Thickness(3) };
            fields.Children.Add(preview);
            var sliders = new Slider[4];
            string[] names = { "Red", "Green", "Blue", "Alpha" };
            byte[] initial = { ink.R, ink.G, ink.B, ink.A };
            for (int i = 0; i < 4; i++)
            {
                fields.Children.Add(new TextBlock { Text = names[i], Margin = new Thickness(3, 2, 3, 0) });
                sliders[i] = new Slider { Minimum = 0, Maximum = 255, Value = initial[i], Margin = new Thickness(5, 0, 5, 3) };
                fields.Children.Add(sliders[i]);
            }
            foreach (var slider in sliders)
                slider.ValueChanged += (_, _) =>
                {
                    ink = Color.FromArgb((byte)sliders[3].Value,
                        (byte)sliders[0].Value, (byte)sliders[1].Value, (byte)sliders[2].Value);
                    preview.Background = new SolidColorBrush(ink);
                    update_color();
                };
            fields.SetResourceReference(Panel.BackgroundProperty, SystemColors.ControlBrushKey);
            colorPopup = new Popup
            {
                PlacementTarget = inkButton,
                Placement = PlacementMode.Bottom,
                AllowsTransparency = true,
                StaysOpen = false,
                Child = new Border { Child = fields, Padding = new Thickness(5) }
            };
            ((Border)colorPopup.Child).SetResourceReference(Border.BackgroundProperty, SystemColors.ControlBrushKey);
            ((Border)colorPopup.Child).SetResourceReference(Border.BorderBrushProperty, SystemColors.ActiveBorderBrushKey);
            ((Border)colorPopup.Child).BorderThickness = new Thickness(1);
        }
        colorPopup.IsOpen = !colorPopup.IsOpen;
    }

    private void toggle_reference_picker()
    {
        if (referencePopup == null)
        {
            var panel = new DockPanel
            {
                Width = 300,
                Height = 290
            };
            panel.SetResourceReference(Panel.BackgroundProperty, SystemColors.ControlBrushKey);
            var top = new StackPanel { Margin = new Thickness(5) };
            referenceFilter = new TextBoxDark
            {
                Margin = new Thickness(0, 0, 0, 4),
                Background = new SolidColorBrush(Color.FromRgb(45, 41, 52)),
                Foreground = Brushes.White,
                BorderBrush = new SolidColorBrush(Color.FromRgb(105, 97, 122)),
                ToolTip = "Search sprite names. Only the first 40 matches are shown."
            };

            referenceFilter.SetResourceReference(Control.BackgroundProperty, SystemColors.ControlBrushKey);
            referenceFilter.SetResourceReference(Control.ForegroundProperty, SystemColors.ControlTextBrushKey);
            referenceFilter.SetResourceReference(Control.BorderBrushProperty, SystemColors.ActiveBorderBrushKey);
            top.Children.Add(referenceFilter);
            top.Children.Add(make_button("No reference", "Remove reference sprite overlay", () =>
            {
                referenceSprite = null;
                referenceButton.Content = "Reference Sprite";
                referencePopup.IsOpen = false;
                update_reference();
            }));
            DockPanel.SetDock(top, Dock.Top);
            panel.Children.Add(top);
            referenceList = new ListBox
            {
                Background = new SolidColorBrush(Color.FromRgb(45, 41, 52)),
                Foreground = Brushes.White,
                BorderBrush = new SolidColorBrush(Color.FromRgb(105, 97, 122)),
                Margin = new Thickness(5)
            };

            referenceList.SetResourceReference(Control.BackgroundProperty, SystemColors.ControlBrushKey);
            referenceList.SetResourceReference(Control.ForegroundProperty, SystemColors.ControlTextBrushKey);
            referenceList.SetResourceReference(Control.BorderBrushProperty, SystemColors.ActiveBorderBrushKey);
            var itemStyle = new Style(typeof(ListBoxItem));
            itemStyle.Setters.Add(new Setter(Control.ForegroundProperty,
                new DynamicResourceExtension(SystemColors.ControlTextBrushKey)));
            itemStyle.Setters.Add(new Setter(Control.BackgroundProperty,
                new DynamicResourceExtension(SystemColors.ControlBrushKey)));
            var highlight = new Trigger { Property = ListBoxItem.IsSelectedProperty, Value = true };
            highlight.Setters.Add(new Setter(Control.BackgroundProperty,
                new DynamicResourceExtension(SystemColors.HighlightBrushKey)));
            highlight.Setters.Add(new Setter(Control.ForegroundProperty,
                new DynamicResourceExtension(SystemColors.HighlightTextBrushKey)));
            itemStyle.Triggers.Add(highlight);
            referenceList.ItemContainerStyle = itemStyle;
            panel.Children.Add(referenceList);

            void Refilter()
            {
                referenceList.Items.Clear();
                string query = referenceFilter.Text?.Trim() ?? "";
                var sprites = getData()?.Sprites;
                if (sprites == null)
                    return;
                int added = 0;
                foreach (var candidate in sprites)
                {
                    string name = candidate?.Name?.Content;
                    if (string.IsNullOrEmpty(name) ||
                        name.IndexOf(query, StringComparison.OrdinalIgnoreCase) < 0)
                        continue;
                    referenceList.Items.Add(new ListBoxItem { Content = name, Tag = candidate });
                    if (++added >= 40)
                        break;
                }
            }
            void Choose()
            {
                if (referenceList.SelectedItem is not ListBoxItem item ||
                    item.Tag is not UndertaleSprite selected)
                    return;
                referenceSprite = selected;
                referenceButton.Content = new TextBlock { Text = "Reference: " + (selected.Name?.Content ?? "sprite") };
                referencePopup.IsOpen = false;
                update_reference();
            }
            referenceFilter.TextChanged += (_, _) => Refilter();
            referenceFilter.KeyDown += (_, e) =>
            {
                if (e.Key == Key.Escape)
                {
                    referencePopup.IsOpen = false;
                    e.Handled = true;
                }
                else if (e.Key == Key.Enter)
                {
                    if (referenceList.SelectedIndex < 0 && referenceList.Items.Count > 0)
                        referenceList.SelectedIndex = 0;
                    Choose();
                    e.Handled = true;
                }
            };
            referenceList.MouseDoubleClick += (_, _) => Choose();
            referenceList.PreviewMouseLeftButtonUp += (_, _) =>
            {
                if (referenceList.SelectedItem is ListBoxItem)
                    Choose();
            };
            referencePopup = new Popup
            {
                PlacementTarget = referenceButton,
                Placement = PlacementMode.Bottom,
                StaysOpen = false,
                AllowsTransparency = true,
                Child = new Border
                {
                    Child = panel,
                    BorderThickness = new Thickness(1)
                }
            };
            ((Border)referencePopup.Child).SetResourceReference(Border.BackgroundProperty, SystemColors.ControlBrushKey);
            ((Border)referencePopup.Child).SetResourceReference(Border.BorderBrushProperty, SystemColors.ActiveBorderBrushKey);
        }
        referencePopup.IsOpen = !referencePopup.IsOpen;
        if (referencePopup.IsOpen)
        {
            referenceFilter.Text = "";
            referenceFilter.Focus();
        }
    }

    private void update_reference()
    {
        int version = ++referenceLoadVersion;
        referenceLoadCancellation?.Cancel();
        referenceLoadCancellation = null;
        referenceImage.Source = null;
        referenceImage.Visibility = Visibility.Collapsed;
        if (referenceSprite?.Textures == null || referenceSprite.Textures.Count == 0 ||
            doc == null || getData()?.Sprites?.Contains(referenceSprite) != true)
            return;
        var sprite = referenceSprite;
        int frameIndex = Math.Min(doc.FrameIndex, sprite.Textures.Count - 1);
        var frame = sprite.Textures[frameIndex]?.Texture;
        if (frame == null)
            return;
        var cancel = new CancellationTokenSource();
        referenceLoadCancellation = cancel;
        var token = cancel.Token;
        Task.Run(() =>
        {
            token.ThrowIfCancellationRequested();
            lock (sprite_preview.DecodeGate)
            {
                token.ThrowIfCancellationRequested();
                if (frame.TargetWidth > 8192 || frame.TargetHeight > 8192)
                    throw new InvalidOperationException("Reference sprite frame is too large.");
                return sprite_preview.get_preview(sprite, frameIndex);
            }
        }, token).ContinueWith(t =>
        {
            try
            {
                Dispatcher.BeginInvoke(new Action(() =>
                {
                    if (version != referenceLoadVersion ||
                        !ReferenceEquals(referenceSprite, sprite) ||
                        token.IsCancellationRequested)
                        return;
                    if (t.IsCompletedSuccessfully && t.Result != null && doc != null)
                    {
                        referenceImage.Source = t.Result;
                        referenceImage.Width = t.Result.PixelWidth * zoom;
                        referenceImage.Height = t.Result.PixelHeight * zoom;
                        update_view();
                        referenceImage.Visibility = Visibility.Visible;
                    }
                    else if (t.IsFaulted)
                    {
                        statusText.Text = "Reference preview failed: " +
                            t.Exception?.GetBaseException().Message;
                    }
                }), DispatcherPriority.Background);
            }
            catch (InvalidOperationException)
            {
            }
        }, TaskScheduler.Default);
    }
}
