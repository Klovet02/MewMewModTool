#pragma warning disable CA1416

using Microsoft.Win32;
using System;
using System.Buffers;
using System.Collections;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Runtime.CompilerServices;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Data;
using System.Windows.Documents;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Media.Imaging;
using System.Windows.Navigation;
using System.Windows.Shapes;
using System.Windows.Threading;
using UndertaleModLib;
using UndertaleModLib.Models;
using UndertaleModLib.Util;
using UndertaleModTool.Editors;
using static UndertaleModLib.Models.UndertaleRoom;

namespace UndertaleModTool
{
    /// <summary>
    /// Logika interakcji dla klasy UndertaleRoomEditor.xaml
    /// </summary>
    public partial class UndertaleRoomEditor : DataUserControl
    {
        public static DependencyProperty PreviewPathProperty =
            DependencyProperty.Register("PreviewPath", typeof(UndertalePath),
                typeof(UndertaleRoomEditor),
                new FrameworkPropertyMetadata(null));

        public static RoutedUICommand PasteShiftCommand = new("Alternate paste command", "PasteShift", typeof(UndertaleRoomEditor));

        public static readonly PropertyInfo visualOffProp = typeof(Canvas).GetProperty("VisualOffset", BindingFlags.NonPublic | BindingFlags.Instance);
        private static readonly MainWindow mainWindow = Application.Current.MainWindow as MainWindow;
        private static readonly Regex trailingNumberRegex = new(@"\d+$", RegexOptions.Compiled);
        private readonly Type[] movableTypes = { typeof(Layer), typeof(GameObject), typeof(Tile), typeof(SpriteInstance), typeof(SequenceInstance), typeof(ParticleSystemInstance) };

        // used for the flashing animation when a room object is selected
        public Dictionary<UndertaleObject, FrameworkElement> ObjElemDict
        {
            get
            {
                var elements = new Dictionary<UndertaleObject, FrameworkElement>();
                if (GetRoomCanvas() is not RoomCanvas canvas)
                    return elements;
                foreach (var presenter in canvas.Children.OfType<ContentPresenter>())
                {
                    if (presenter.DataContext is Layer layer)
                    {
                        var layerCanvas = MainWindow.FindVisualChild<LayerCanvas>(presenter);
                        if (layerCanvas == null)
                            continue;
                        elements[layer] = layerCanvas;
                        foreach (var child in layerCanvas.Children.OfType<ContentPresenter>())
                            if (child.DataContext is UndertaleObject obj)
                                elements[obj] = child;
                    }
                    else if (presenter.DataContext is UndertaleObject obj)
                        elements[obj] = presenter;
                }
                return elements;
            }
        }

        public UndertalePath PreviewPath
        {
            get => (UndertalePath)GetValue(PreviewPathProperty);
            set => SetValue(PreviewPathProperty, value);
        }

        private readonly Stack<(UndertaleRoom Room, UndertaleObject Instance, int X, int Y, float ScaleX, float ScaleY, float? Rotation)> undoStack = new();
        private (UndertaleRoom Room, UndertaleObject Instance, int X, int Y, float ScaleX, float ScaleY, float? Rotation)? pendingUndo;
        private RoomCanvas GetRoomCanvas() => MainWindow.FindVisualChild<Canvas>(RoomGraphics) as RoomCanvas;

        public static readonly DoubleAnimation flashAnim = new(1, 0, TimeSpan.FromSeconds(0.75))
        {
            AutoReverse = true,
            RepeatBehavior = RepeatBehavior.Forever,
            EasingFunction = new CubicEase() { EasingMode = EasingMode.EaseIn }
        };
        private Storyboard currStoryboard;

        private ConcurrentDictionary<uint, Layer> roomObjDict = new();
        private ConcurrentDictionary<SpriteInstance, Layer> sprInstDict = new();
        private ConcurrentDictionary<ParticleSystemInstance, Layer> partSysInstDict = new();

        private void room_playback_changed(object sender, RoutedEventArgs e)
        {
            if (sender is System.Windows.Controls.Primitives.ToggleButton button)
                RoomInstanceAppearance.set_playback(this, button.IsChecked == true, () => button.IsChecked = false);
        }

        private void creation_preview_click(object sender, RoutedEventArgs e)
        {
            RoomInstanceAppearance.set_enabled(CreationPreviewButton.IsChecked == true);
            refresh_selection_bounds();
        }

        private void appearance_rectangle_loaded(object sender, RoutedEventArgs e) => RoomInstanceAppearance.on_rectangle_loaded(sender, e);

        public UndertaleRoomEditor()
        {
            InitializeComponent();
            RoomGraphicsScroll.Opacity = 0;
            RoomGraphicsScroll.IsHitTestVisible = false;
            LayoutUpdated += (_, _) =>
            {
                if (roomFitPending && IsVisible)
                    set_room_zoom(true);
            };
            Loaded += (_, _) =>
            {
                if (roomFitPending)
                    set_room_zoom(true);
            };
            ((LayerZIndexConverter)Resources["LayerZIndexConverter"]).Owner = this;
            Loaded += (_, _) => init_mouse_up_hook();
            Unloaded += (_, _) => detach_host_mouse_up_finalizer();
            ObjectEditor.PreviewMouseLeftButtonDown += (s, e) => { if (!read_only_preview) handle_room_color_picker(s, e); };
            CreationPreviewButton.SetBinding(System.Windows.Controls.Primitives.ToggleButton.IsCheckedProperty,
                new Binding(nameof(RoomInstanceAppearance.RevisionState.Enabled)) { Source = RoomInstanceAppearance.Revision, Mode = BindingMode.OneWay });
            RoomGraphicsScroll.AddHandler(UIElement.MouseMoveEvent, new MouseEventHandler((_, _) => refresh_mouse_coordinates()), true);
            RoomGraphicsScroll.MouseLeave += (_, _) => MouseCoordinates.Text = string.Empty;
            RoomGraphicsScroll.ScrollChanged += (_, _) => refresh_mouse_coordinates();
            DataContextChanged += (_, _) => MouseCoordinates.Text = string.Empty;
            Loaded += (_, _) => update_selection_bounds_tracking();
            Unloaded += (_, _) =>
            {
                AnimationButton.IsChecked = false;
                stop_selection_bounds_tracking();
                definitionWindow?.Close();
                splitCode.Window?.Close();
                splitObject.Window?.Close();
            };
            IsVisibleChanged += (_, _) =>
            {
                if (!IsVisible)
                    AnimationButton.IsChecked = false;
            };
            IsVisibleChanged += (_, _) => update_selection_bounds_tracking();
            DataContextChanged += (_, _) =>
            {
                clear_selection_bounds();
                update_selection_bounds_tracking();
                if (splitCode.Window != null && !ReferenceEquals(splitCode.Room, DataContext))
                    splitCode.Window.Close();
                if (splitObject.Window != null && !ReferenceEquals(splitObject.Room, DataContext))
                    splitObject.Window.Close();
            };
            RoomToolbar.Children.Insert(2, create_grid_settings_button());
            Loaded += (_, _) =>
            {
                SnapGridButton.IsChecked = Settings.Instance.SnapToGrid;
                ShowGridButton.IsChecked = Settings.Instance.ShowGrid;
                apply_room_grid_visibility();
            };
            LayoutUpdated += (_, _) => apply_room_grid_visibility();
            Unloaded += (_, _) => clear_room_grid_overlay(restoreNative: true);
            IsVisibleChanged += (_, _) =>
            {
                if (IsVisible)
                {
                    SnapGridButton.IsChecked = Settings.Instance.SnapToGrid;
                    ShowGridButton.IsChecked = Settings.Instance.ShowGrid;
                    apply_room_grid_visibility();
                }
                else
                    clear_room_grid_overlay(restoreNative: true);
            };

            RoomGraphicsScroll.PreviewMouseLeftButtonDown += (_, e) =>
            {
                if (!read_only_preview && !begin_room_paint(e) && !begin_room_rot(e))
                {
                    handle_group_mouse_down(this, e);
                    handle_room_canvas_double_click(this, e);
                }
            };
            PreviewMouseMove += (sender, e) =>
            {
                if (read_only_preview)
                    return;
                if (paintCanvas != null)
                {
                    if (e.LeftButton != MouseButtonState.Pressed || !Keyboard.Modifiers.HasFlag(ModifierKeys.Alt))
                        end_room_paint();
                    else
                    {
                        if (GetRoomCanvas() is Canvas current_canvas)
                        {
                            paintCanvas = current_canvas;
                            paint_room_at(e.GetPosition(current_canvas));
                        }
                        else
                            end_room_paint();
                    }
                    e.Handled = true;
                    return;
                }
                if (update_room_rotation(e) || update_group_drag(e))
                    return;
                if (e.LeftButton != MouseButtonState.Pressed && get_rot_hit(e, out _, out _, out _))
                {
                    set_rotation_cursor();
                    return;
                }
                bool left = false, right = false, top = false, bottom = false;
                if (e.LeftButton == MouseButtonState.Pressed && movingObj != null && GetRoomCanvas() is RoomCanvas canvas)
                {
                    left = canvas.leftDrag;
                    right = canvas.rightDrag;
                    top = canvas.topDrag;
                    bottom = canvas.bottomDrag;
                }
                else if (e.LeftButton != MouseButtonState.Pressed && selectedObject is (GameObject or SpriteInstance))
                {
                    var node = e.OriginalSource as DependencyObject;
                    while (node != null && !ReferenceEquals(node, this))
                    {
                        if (node is Rectangle rectangle && ReferenceEquals(rectangle.DataContext, selectedObject))
                        {
                            Point point = e.GetPosition(rectangle);
                            Size size = rectangle.RenderSize;
                            const double edgeMargin = 4.0;
                            left = Math.Abs(point.X) < edgeMargin;
                            right = !left && Math.Abs(size.Width - point.X) < edgeMargin;
                            top = Math.Abs(point.Y) < edgeMargin;
                            bottom = !top && Math.Abs(size.Height - point.Y) < edgeMargin;
                            break;
                        }
                        node = node is Visual or System.Windows.Media.Media3D.Visual3D ? VisualTreeHelper.GetParent(node) : null;
                    }
                }
                Cursor resizeCursor = (left && top) || (right && bottom) ? Cursors.SizeNWSE :
                    (right && top) || (left && bottom) ? Cursors.SizeNESW :
                    left || right ? Cursors.SizeWE : top || bottom ? Cursors.SizeNS : null;
                if (resizeCursor == null)
                    restore_rotation_cursor();
                else
                    set_rotation_cursor(resizeCursor);
            };
            MouseLeave += (_, _) => restore_rotation_cursor();
            PreviewMouseLeftButtonUp += (_, e) =>
            {
                if (read_only_preview)
                    return;
                if (paintCanvas != null)
                {
                    if (GetRoomCanvas() is Canvas current_canvas && Keyboard.Modifiers.HasFlag(ModifierKeys.Alt))
                    {
                        paintCanvas = current_canvas;
                        paint_room_at(e.GetPosition(current_canvas));
                    }
                    end_room_paint();
                    e.Handled = true;
                    return;
                }
                if (rotationDrag != null)
                {
                    update_room_rotation(e);
                    finish_room_rotation();
                    e.Handled = true;
                    return;
                }
                if (groupDrag != null)
                {
                    update_group_drag(e);
                    finish_group_drag();
                    e.Handled = true;
                    return;
                }
                if (movingObj != null && GetRoomCanvas() is RoomCanvas canvas &&
                    (!Settings.Instance.SnapToGrid || canvas.leftDrag || canvas.rightDrag || canvas.topDrag || canvas.bottomDrag))
                {
                    Rectangle_MouseMove(this, e);
                    canvas.leftDrag = canvas.rightDrag = canvas.topDrag = canvas.bottomDrag = false;
                    movingObj = null;
                    pendingUndo = null;
                    OnAssetUpdated();
                    e.Handled = true;
                }
            };
            LostMouseCapture += (_, _) =>
            {
                if (paintCanvas != null && !ReferenceEquals(Mouse.Captured, RoomGraphicsScroll))
                    end_room_paint();
                if (rotationCanvas != null && !ReferenceEquals(Mouse.Captured, rotationCanvas))
                    finish_room_rotation();
                if (groupDragCanvas != null && !ReferenceEquals(Mouse.Captured, groupDragCanvas))
                    finish_group_drag();
            };
            PreviewKeyDown += (_, e) => { if (!read_only_preview) handle_elements_group_key(e); };
            RoomObjectsTree.PreviewKeyDown += (_, e) => { if (!read_only_preview) handle_elements_group_key(e); };
            RoomObjectsTree.SelectedItemChanged += (_, _) =>
            {
                if (!groupSelecting)
                    clear_group_selection();
            };
            LayoutUpdated += (_, _) => refresh_group_bounds();
            DataContextChanged += (_, _) =>
            {
                end_room_paint();
                clear_group_selection();
                movingObj = null;
                pendingUndo = null;
            };
            Unloaded += (_, _) =>
            {
                end_room_paint();
                clear_group_selection();
                movingObj = null;
                pendingUndo = null;
            };
            IsVisibleChanged += (_, _) =>
            {
                if (!IsVisible)
                {
                    end_room_paint();
                    clear_group_selection();
                    movingObj = null;
                    pendingUndo = null;
                }
            };

            Loaded += UndertaleRoomEditor_Loaded;
            Unloaded += UndertaleRoomEditor_Unloaded;
            DataContextChanged += UndertaleRoomEditor_DataContextChanged;
            DataContextChanged += (_, _) => update_active_layer();
            RoomObjectsTree.SelectedItemChanged += (_, _) => update_active_layer();
            Loaded += (_, _) => update_active_layer();
            IsVisibleChanged += (_, _) => update_active_layer();
            Unloaded += (_, _) => SoloLayerActive = false;
            Loaded += (_, _) => mainWindow.queue_room_elements();
            Unloaded += (_, _) => mainWindow.queue_room_elements();
            IsVisibleChanged += (_, _) => mainWindow.queue_room_elements();
            DataContextChanged += (_, _) => mainWindow.queue_room_elements();
        }

        protected override Size MeasureOverride(Size constraint)
        {
            if (!read_only_preview)
                mainWindow?.queue_room_elements(this);
            return base.MeasureOverride(constraint);
        }

        private void OnPropertyChanged(object sender, PropertyChangedEventArgs e)
        {
            // Filter out tool-specific attributes...
            if (sender is UndertaleRoom &&
                e.PropertyName is nameof(UndertaleRoom.GridWidth) or nameof(UndertaleRoom.GridHeight) or
                                  nameof(UndertaleRoom.GridThicknessPx))
            {
                return;
            }

            OnAssetUpdated();
        }

        private void OnAssetUpdated()
        {
            if (read_only_preview)
                return;
            if (mainWindow.Project == null || DataContext is not UndertaleRoom obj ||
                !obj.ProjectExportable || mainWindow.Data?.Rooms?.Contains(obj) != true)
                return;
            var project = mainWindow.Project;
            var data = mainWindow.Data;
            Dispatcher.BeginInvoke(() =>
            {
                if (ReferenceEquals(mainWindow.Project, project) && ReferenceEquals(mainWindow.Data, data) &&
                    data.Rooms.Contains(obj))
                    project.MarkAssetForExport(obj);
            });
        }

        public void SaveImagePNG(Stream outfile)
        {
            Canvas roomCanvas = GetRoomCanvas();

            object prevOffset = visualOffProp.GetValue(roomCanvas);
            try
            {
                visualOffProp.SetValue(roomCanvas, new Vector(0, 0));
                RenderTargetBitmap target = new((int)roomCanvas.RenderSize.Width, (int)roomCanvas.RenderSize.Height, 96, 96, PixelFormats.Pbgra32);
                target.Render(roomCanvas);

                PngBitmapEncoder encoder = new() { Interlace = PngInterlaceOption.Off };
                encoder.Frames.Add(BitmapFrame.Create(target));
                encoder.Save(outfile);
            }
            finally
            {
                visualOffProp.SetValue(roomCanvas, prevOffset);
            }
        }


        public RenderTargetBitmap GetTileEditorPreview(Layer tilemap)
        {
            Canvas roomCanvas = GetRoomCanvas();

            bool prevVisible = tilemap.IsVisible;
            object prevOffset = visualOffProp.GetValue(roomCanvas);
            Brush gridOpacMask = roomCanvas.OpacityMask;
            try
            {
                tilemap.IsVisible = false;
                visualOffProp.SetValue(roomCanvas, new Vector(0, 0));
                roomCanvas.SetCurrentValue(UIElement.OpacityMaskProperty, null);

                RenderTargetBitmap target = new((int)roomCanvas.RenderSize.Width, (int)roomCanvas.RenderSize.Height, 96, 96, PixelFormats.Pbgra32);
                target.Render(roomCanvas);
                return target;
            }
            finally
            {
                try
                {
                    tilemap.IsVisible = prevVisible;
                }
                finally
                {
                    try
                    {
                        visualOffProp.SetValue(roomCanvas, prevOffset);
                    }
                    finally
                    {
                        roomCanvas.SetCurrentValue(UIElement.OpacityMaskProperty, gridOpacMask);
                    }
                }
            }
        }

        private void ExportAsPNG_Click(object sender, RoutedEventArgs e)
        {
            SaveFileDialog dlg = new();

            dlg.FileName = (DataContext as UndertaleRoom).Name.Content + ".png";
            dlg.DefaultExt = ".png";
            dlg.Filter = "PNG files (.png)|*.png|All files|*";

            if (dlg.ShowDialog() == true)
            {
                try
                {
                    using (var file = File.OpenWrite(dlg.FileName))
                    {
                        SaveImagePNG(file);
                    }
                }
                catch (Exception ex)
                {
                    mainWindow.ShowError("Failed to export file: " + ex.Message, "Failed to export file");
                }
            }
        }

        private void UndertaleRoomEditor_Loaded(object sender, RoutedEventArgs e)
        {
            CutClipboard = mainWindow.Data is UndertaleData data ? copied.GetValue(data, _ => new RoomClipboard()) : null;
            if (ObjectEditor.Content is null)
                RoomRootItem.IsSelected = true;
        }
        private void UndertaleRoomEditor_Unloaded(object sender, RoutedEventArgs e)
        {
            CutClipboard = null;
            if (currStoryboard != null)
            {
                currStoryboard.Stop(this);
                currStoryboard.Remove(this);
                currStoryboard = null;
            }
            ((ParticleSystemRectConverter)Resources["ParticleSystemRectConverter"]).ClearDict();
        }

        private void UndertaleRoomEditor_DataContextChanged(object sender, DependencyPropertyChangedEventArgs e)
        {
            roomFitPending = true;
            RoomGraphicsScroll.Opacity = 0;
            RoomGraphicsScroll.IsHitTestVisible = false;
            CutClipboard = IsLoaded && mainWindow.Data is UndertaleData data ? copied.GetValue(data, _ => new RoomClipboard()) : null;
            // "DataContextChanged" raised before "Loaded"
            if (IsLoaded)
            {
                ViewItems.IsExpanded = false;
                RoomRootItem.IsSelected = false;
                RoomRootItem.IsSelected = true;

                RoomCanvas roomCanvas = GetRoomCanvas();
                roomCanvas?.ResetState();

                ScrollViewer viewer = MainWindow.FindVisualChild<ScrollViewer>(RoomObjectsTree);
                if (viewer is not null)
                {
                    viewer.ScrollToTop();
                    viewer.ScrollToLeftEnd();
                }

            }

            UndertaleCachedImageLoader.Reset(preserveRoomSnapshots: true);
            CachedTileDataLoader.Reset();
            ((ParticleSystemRectConverter)Resources["ParticleSystemRectConverter"]).ClearDict();
            if (DataContext is UndertaleRoom room)
            {
                GameObjItems.Header = (room.Flags.HasFlag(RoomEntryFlags.IsGMS2) || room.Flags.HasFlag(RoomEntryFlags.IsGM2024_13))
                                      ? "Game objects (from all layers)"
                                      : "Game objects";
                SetupRoomWithGrids(room);
                NativeRoomTextureReuse.generate(room);

                if (room.Layers.Count > 0) // if GMS 2+
                {
                    ((LayerZIndexConverter)Resources["LayerZIndexConverter"]).ProcessOnce = true;

                    if (!room.CheckLayersDepthOrder())
                        room.RearrangeLayers();

                    ((ParticleSystemRectConverter)Resources["ParticleSystemRectConverter"]).Initialize(
                        room.Layers.Where(layer => layer.AssetsData?.ParticleSystems != null)
                            .SelectMany(layer => layer.AssetsData.ParticleSystems).Select(instance => instance.ParticleSystem));
                }
            }
            refresh_layer_lookup(warn_unresolved: true);
        }

        internal void refresh_layer_lookup(bool warn_unresolved = false)
        {
            roomObjDict.Clear();
            sprInstDict.Clear();
            partSysInstDict.Clear();
            if (DataContext is not UndertaleRoom room || room.Layers == null)
                return;
            Parallel.ForEach(room.Layers, layer =>
            {
                if (layer?.AssetsData is { } assets)
                {
                    if (assets.Sprites != null)
                        foreach (SpriteInstance sprite in assets.Sprites)
                            if (sprite != null)
                                sprInstDict.TryAdd(sprite, layer);
                    if (assets.LegacyTiles != null)
                        foreach (Tile tile in assets.LegacyTiles)
                            if (tile != null)
                                roomObjDict.TryAdd(tile.InstanceID, layer);
                    if (assets.ParticleSystems != null)
                        foreach (ParticleSystemInstance particle in assets.ParticleSystems)
                            if (particle != null)
                                partSysInstDict.TryAdd(particle, layer);
                }
                else if (layer?.InstancesData is { } instances)
                {
                    if (warn_unresolved && instances.AreInstancesUnresolved())
                        _ = mainWindow.Dispatcher.InvokeAsync(() =>
                        {
                            mainWindow.ShowWarning($"The instances list of layer \"{layer.LayerName.Content}\" is empty, but the layer has the instances ID.");
                        }, DispatcherPriority.ContextIdle);
                    if (instances.Instances != null)
                        foreach (GameObject instance in instances.Instances)
                            if (instance != null)
                                roomObjDict.TryAdd(instance.InstanceID, layer);
                }
            });
        }

        private Layer get_layer(UndertaleRoom room, object selected)
        {
            Layer cached = null;
            switch (selected)
            {
                case IRoomObject instance:
                    roomObjDict.TryGetValue(instance.InstanceID, out cached);
                    break;
                case SpriteInstance sprite:
                    sprInstDict.TryGetValue(sprite, out cached);
                    break;
                case ParticleSystemInstance particle:
                    partSysInstDict.TryGetValue(particle, out cached);
                    break;
            }
            Layer layer = RoomLayerSelection.find_owner(room, selected, cached);
            if (ReferenceEquals(layer, cached))
                return layer;
            switch (selected)
            {
                case IRoomObject instance:
                    if (layer != null)
                        roomObjDict[instance.InstanceID] = layer;
                    else
                        roomObjDict.TryRemove(instance.InstanceID, out _);
                    break;
                case SpriteInstance sprite:
                    if (layer != null)
                        sprInstDict[sprite] = layer;
                    else
                        sprInstDict.TryRemove(sprite, out _);
                    break;
                case ParticleSystemInstance particle:
                    if (layer != null)
                        partSysInstDict[particle] = layer;
                    else
                        partSysInstDict.TryRemove(particle, out _);
                    break;
            }
            return layer;
        }

        private void UpdateObjectEditor(object newContent)
        {
            if (ObjectEditor.Content is INotifyPropertyChanged oldContent)
            {
                oldContent.PropertyChanged -= OnPropertyChanged;
                if (oldContent is Layer { Data: not null } layer)
                {
                    layer.Data.PropertyChanged -= OnPropertyChanged;
                }
            }
            if (newContent is INotifyPropertyChanged newContentPropChanged)
            {
                newContentPropChanged.PropertyChanged += OnPropertyChanged;
                if (newContentPropChanged is Layer { Data: not null } layer)
                {
                    layer.Data.PropertyChanged += OnPropertyChanged;
                }
            }
            ObjectEditor.Content = newContent;
            sync_active_tile_layer(newContent as Layer);
        }

        private void TreeView_SelectedItemChanged(object sender, RoutedPropertyChangedEventArgs<object> e)
        {
            if (currStoryboard is not null)
            {
                currStoryboard.Stop(this);
                currStoryboard.Remove(this);
                currStoryboard = null;
            }

            MoveButtonsPanel.IsEnabled = false;

            // I can't bind it directly because then clicking on the headers makes WPF explode because it tries to attach the header as child of ObjectEditor
            // TODO: find some better workaround
            if (e.NewValue == RoomRootItem)
            {
                sync_active_tile_layer(null);
                ObjectEditor.Content = DataContext;
            }
            else if (e.NewValue is UndertaleObject obj)
            {
                sync_active_tile_layer(obj as Layer);
                ObjectEditor.Content = obj;

                MoveButtonsPanel.IsEnabled = movableTypes.Contains(obj.GetType());

                try
                {
                    if (obj is View)
                        return;

                    DependencyObject obj1 = null;

                    if (!ObjElemDict.TryGetValue(obj, out var element))
                        return;
                    if (obj is Layer layer)
                    {
                        if (!layer.IsVisible)
                            return;
                        obj1 = element;
                    }
                    else if (VisualTreeHelper.GetChildrenCount(element) > 0)
                        obj1 = VisualTreeHelper.GetChild(element, 0);
                    if (obj1 == null)
                        return;
                    if (obj is not Layer)
                        (obj1 as FrameworkElement).BringIntoView();

                    if (ReferenceEquals(CutClipboard?.CutInstance, obj) ||
                        room_tiles_panel.active_tool != room_tile_tool.none && ReferenceEquals(get_active_inline_tile_layer(), obj))
                        return;

                    var animation = flashAnim.Clone();
                    Storyboard.SetTarget(animation, obj1);
                    Storyboard.SetTargetProperty(animation, new PropertyPath(OpacityProperty));

                    currStoryboard = new();
                    currStoryboard.Children.Add(animation);
                    currStoryboard.Begin(this, true);
                }
                catch (KeyNotFoundException ex)
                {
                    error_log.Report(nameof(TreeView_SelectedItemChanged) + ": ", ex);
                }
                catch (Exception ex)
                {
                    error_log.Report(nameof(TreeView_SelectedItemChanged) + ": ", ex);
                }
            }
            else if (e.NewValue is null && ObjectEditor.Content is Layer layer)
            {
                // if layers were rearranged and there was a layer selected
                if (DataContext is UndertaleRoom currentRoom && currentRoom.Layers.Contains(layer))
                {
                    TreeViewItem layerItem = LayerItems.ItemContainerGenerator.ContainerFromItem(layer) as TreeViewItem;
                    if (layerItem is not null)
                        layerItem.IsSelected = true;
                }
            }
        }

        private UndertaleObject movingObj;
        private double hotpointX, hotpointY;
        private Size resizeSize;
        private Vector resizeAnchor;
        private Matrix resizeRotation;
        private Vector resizeLayerOffset;

        private Point GetGridMouseCoordinates(Point mousePos, UndertaleRoom room)
        {
            int gridWidth = Math.Max(Convert.ToInt32(room.GridWidth), 1);
            int gridHeight = Math.Max(Convert.ToInt32(room.GridHeight), 1);

            if (Keyboard.Modifiers.HasFlag(ModifierKeys.Control))
            {
                if (gridWidth > 1)
                    gridWidth /= 2;
                if (gridHeight > 1)
                    gridHeight /= 2;
            }
            else if (Keyboard.Modifiers.HasFlag(ModifierKeys.Shift))
            {
                gridWidth *= 2;
                gridHeight *= 2;
            }

            return new Point(Math.Floor(mousePos.X / gridWidth) * gridWidth, Math.Floor(mousePos.Y / gridHeight) * gridHeight);
        }

        private void Rectangle_MouseDown(object sender, MouseButtonEventArgs e)
        {
            e.Handled = true;
            RoomCanvas roomCanvas = GetRoomCanvas();
            if (e.ChangedButton == MouseButton.Middle)
            {
                var sv = RoomGraphicsScroll;
                if (e.ButtonState == MouseButtonState.Pressed)
                {
                    if (!roomCanvas.isMoving)
                    {
                        roomCanvas.isMoving = true;
                        roomCanvas.startPosition = e.GetPosition(sv);
                    }
                }
                return;
            }
            UndertaleObject clickedObj = (sender as FrameworkElement)?.DataContext as UndertaleObject;
            if (clickedObj == null || DataContext is not UndertaleRoom room || roomCanvas == null)
                return;
            Layer layer = room.Layers.Count > 0 ? get_layer(room, clickedObj) : null;
            if (room.Layers.Count > 0 && clickedObj is (Tile or GameObject or SpriteInstance or ParticleSystemInstance) && layer == null)
                return;

            if (read_only_preview)
            {
                SelectObject(clickedObj);
                return;
            }

            if (Keyboard.Modifiers.HasFlag(ModifierKeys.Alt))
            {
                IList collection = clickedObj switch
                {
                    GameObject => layer is null ? room.GameObjects : layer.InstancesData.Instances,
                    Tile => layer is null ? room.Tiles : layer.AssetsData.LegacyTiles,
                    SpriteInstance => layer.AssetsData.Sprites,
                    ParticleSystemInstance => layer.AssetsData.ParticleSystems,
                    _ => null
                };
                if (collection is not null)
                {
                    int index = collection.IndexOf(clickedObj) + 1;
                    Point pos = clickedObj switch
                    {
                        IRoomObject roomObj => new(roomObj.X, roomObj.Y),
                        SpriteInstance sprInst => new(sprInst.X, sprInst.Y),
                        ParticleSystemInstance partSysInst => new(partSysInst.X, partSysInst.Y),
                        _ => new()
                    };
                    clickedObj = AddObjectCopy(room, layer, clickedObj, true, index, pos);
                }
            }
            if (clickedObj is null)
                return;

            roomCanvas.leftDrag = roomCanvas.rightDrag = roomCanvas.topDrag = roomCanvas.bottomDrag = false;
            if (e.ChangedButton == MouseButton.Left && ReferenceEquals(selectedObject, clickedObj) && sender is Rectangle objElement &&
                (clickedObj is GameObject gameObject && RoomInstanceAppearance.find_sprite_tex(gameObject) != null ||
                 clickedObj is SpriteInstance { Sprite: not null }))
            {
                var (origin, rotation, position) = clickedObj switch
                {
                    GameObject game => (new Point(-RoomInstanceAppearance.offset_x(game), -RoomInstanceAppearance.offset_y(game)),
                        game.Rotation, new Point(game.X, game.Y)),
                    SpriteInstance sprite => (new Point(-sprite.SpriteXOffset, -sprite.SpriteYOffset),
                        sprite.Rotation, new Point(sprite.X, sprite.Y)),
                    _ => (new Point(), 0f, new Point())
                };
                if (objElement.RenderTransform is TransformGroup transforms &&
                    transforms.Children.OfType<RotateTransform>().FirstOrDefault() is RotateTransform visualRotation)
                {
                    origin = new Point(visualRotation.CenterX, visualRotation.CenterY);
                    rotation = (float)-visualRotation.Angle;
                }
                Point relativeMousePos = e.GetPosition(objElement);
                Size objSize = objElement.RenderSize;
                const int edgeMargin = 4;
                if (objSize.Width > 0 && objSize.Height > 0 && float.IsFinite(rotation))
                {
                    roomCanvas.leftDrag = Math.Abs(relativeMousePos.X) < edgeMargin;
                    roomCanvas.rightDrag = !roomCanvas.leftDrag && Math.Abs(objSize.Width - relativeMousePos.X) < edgeMargin;
                    roomCanvas.topDrag = Math.Abs(relativeMousePos.Y) < edgeMargin;
                    roomCanvas.bottomDrag = !roomCanvas.topDrag && Math.Abs(objSize.Height - relativeMousePos.Y) < edgeMargin;
                    Point anchor = new(roomCanvas.leftDrag ? objSize.Width : roomCanvas.rightDrag ? 0 : origin.X,
                        roomCanvas.topDrag ? objSize.Height : roomCanvas.bottomDrag ? 0 : origin.Y);
                    var toCanvas = objElement.TransformToAncestor(roomCanvas);
                    roomCanvas.dragObjectOrigin = toCanvas.Transform(anchor);
                    resizeSize = objSize;
                    resizeAnchor = anchor - origin;
                    resizeLayerOffset = toCanvas.Transform(origin) - position;
                    resizeRotation = Matrix.Identity;
                    resizeRotation.Rotate(360 - rotation % 360);
                }
            }

            SelectObject(clickedObj);

            var mousePos = e.GetPosition(roomCanvas);
            pendingUndo = clickedObj switch
            {
                GameObject game => (room, clickedObj, game.X, game.Y, game.ScaleX, game.ScaleY, (float?)null),
                Tile tile => (room, clickedObj, tile.X, tile.Y, 0f, 0f, (float?)null),
                SpriteInstance sprite => (room, clickedObj, sprite.X, sprite.Y, sprite.ScaleX, sprite.ScaleY, (float?)null),
                ParticleSystemInstance particle => (room, clickedObj, particle.X, particle.Y, 0f, 0f, (float?)null),
                _ => null
            };
            movingObj = pendingUndo.HasValue ? clickedObj : null;
            if (pendingUndo is { } snapshot)
            {
                hotpointX = mousePos.X - snapshot.X;
                hotpointY = mousePos.Y - snapshot.Y;
            }
        }
        private void Rectangle_MouseUp(object sender, MouseButtonEventArgs e)
        {
            RoomCanvas roomCanvas = GetRoomCanvas();
            e.Handled = true;

            if (e.ChangedButton == MouseButton.Left && e.ButtonState == MouseButtonState.Released)
            {
                roomCanvas.leftDrag = false;
                roomCanvas.rightDrag = false;
                roomCanvas.topDrag = false;
                roomCanvas.bottomDrag = false;
            }

            if (e.ChangedButton == MouseButton.Middle && e.ButtonState == MouseButtonState.Released)
            {
                CancelScrolling();
                return;
            }
            
            movingObj = null;
            pendingUndo = null;
        }

        bool placingTiles = false;
        List<Point> placedTiles = new();

        // if "insertIndex" equals -1, then append
        private UndertaleObject AddObjectCopy(UndertaleRoom room, Layer layer, UndertaleObject obj, bool showErrors, int insertIndex = -1, Point pos = new())
        {
            if (read_only_preview || room is null || obj is null)
                return null;

            UndertaleObject newObj = null;

            if (obj is Tile tile)
            {
                if (layer != null && layer.AssetsData == null)
                {
                    mainWindow.ShowError("Please select an assets layer.");
                    return null;
                }

                var newTile = new Tile
                {
                    X = (int)pos.X,
                    Y = (int)pos.Y,
                    spriteMode = tile.spriteMode,
                    ObjectDefinition = tile.ObjectDefinition,
                    SpriteDefinition = tile.SpriteDefinition,
                    SourceX = tile.SourceX,
                    SourceY = tile.SourceY,
                    Width = tile.Width,
                    Height = tile.Height,
                    TileDepth = tile.TileDepth,
                    InstanceID = mainWindow.Data.GeneralInfo.LastTile++,
                    ScaleX = tile.ScaleX,
                    ScaleY = tile.ScaleY,
                    Color = tile.Color
                };

                newObj = newTile;

                int index;
                if (layer != null)
                {
                    layer.AssetsData.LegacyTiles ??= new UndertalePointerList<Tile>();
                    index = insertIndex > -1 ? insertIndex : layer.AssetsData.LegacyTiles.Count;
                    layer.AssetsData.LegacyTiles.Insert(index, newTile);
                    roomObjDict.TryAdd(newTile.InstanceID, layer);
                }
                else
                {
                    index = insertIndex > -1 ? insertIndex : room.Tiles.Count;
                    room.Tiles.Insert(index, newTile);
                }

                // recalculates room grid size
                SetupRoomWithGrids(room);
            }
            else if (obj is GameObject gameObj)
            {
                if (layer != null && layer.InstancesData == null)
                {
                    mainWindow.ShowError("Please select an instance layer.");
                    return null;
                }

                var newGameObj = new GameObject
                {
                    X = (int)pos.X,
                    Y = (int)pos.Y,
                    ObjectDefinition = gameObj.ObjectDefinition,
                    InstanceID = mainWindow.Data.GeneralInfo.LastObj++,
                    CreationCode = gameObj.CreationCode,
                    ScaleX = gameObj.ScaleX,
                    ScaleY = gameObj.ScaleY,
                    Color = gameObj.Color,
                    Rotation = gameObj.Rotation,
                    PreCreateCode = gameObj.PreCreateCode,
                    ImageSpeed = gameObj.ImageSpeed,
                    ImageIndex = gameObj.ImageIndex
                };

                newObj = newGameObj;

                int index = insertIndex > -1 ? insertIndex : room.GameObjects.Count;
                room.GameObjects.Insert(index, newGameObj);
                if (layer != null)
                {
                    index = insertIndex > -1 ? insertIndex : layer.InstancesData.Instances.Count;
                    layer.InstancesData.Instances.Insert(index, newGameObj);
                    roomObjDict.TryAdd(newGameObj.InstanceID, layer);
                }
            }
            else if (obj is SpriteInstance sprInst)
            {
                if (layer != null && layer.AssetsData == null)
                {
                    mainWindow.ShowError("Please select an assets layer.");
                    return null;
                }

                var newSprInst = new SpriteInstance
                {
                    Name = SpriteInstance.GenerateRandomName(mainWindow.Data),
                    Sprite = sprInst.Sprite,
                    X = (int)pos.X,
                    Y = (int)pos.Y,
                    ScaleX = sprInst.ScaleX,
                    ScaleY = sprInst.ScaleY,
                    Color = sprInst.Color,
                    AnimationSpeed = sprInst.AnimationSpeed,
                    AnimationSpeedType = sprInst.AnimationSpeedType,
                    FrameIndex = sprInst.FrameIndex,
                    Rotation = sprInst.Rotation
                };

                newObj = newSprInst;

                if (layer != null)
                {
                    layer.AssetsData.Sprites ??= new UndertalePointerList<SpriteInstance>();
                    int index = insertIndex > -1 ? insertIndex : layer.AssetsData.Sprites.Count;
                    layer.AssetsData.Sprites.Insert(index, newSprInst);
                    sprInstDict.TryAdd(newSprInst, layer);
                }
            }
            else if (obj is ParticleSystemInstance partSysInst)
            {
                if (layer != null && layer.AssetsData == null)
                {
                    mainWindow.ShowError("Please select an assets layer.");
                    return null;
                }

                var newPartSysInst = new ParticleSystemInstance
                {
                    Name = ParticleSystemInstance.GenerateRandomName(mainWindow.Data),
                    InstanceID = ++mainWindow.Data.LastParticleSystemInstanceID,
                    ParticleSystem = partSysInst.ParticleSystem,
                    X = (int)pos.X,
                    Y = (int)pos.Y,
                    ScaleX = partSysInst.ScaleX,
                    ScaleY = partSysInst.ScaleY,
                    Color = partSysInst.Color,
                    Rotation = partSysInst.Rotation
                };

                newObj = newPartSysInst;

                if (layer != null)
                {
                    layer.AssetsData.ParticleSystems ??= new UndertalePointerList<ParticleSystemInstance>();
                    int index = insertIndex > -1 ? insertIndex : layer.AssetsData.ParticleSystems.Count;
                    layer.AssetsData.ParticleSystems.Insert(index, newPartSysInst);
                    partSysInstDict.TryAdd(newPartSysInst, layer);
                }
            }

            return newObj;
        }
        private void PaintObjects(Point gridMouse, UndertaleObject other, UndertaleRoom room)
        {
            if (read_only_preview || (Mouse.LeftButton != MouseButtonState.Pressed) || !(Keyboard.Modifiers.HasFlag(ModifierKeys.Alt)))
            {
                placingTiles = false;
                return;
            }

            if (placedTiles.Contains(gridMouse))
                return;

            Layer layer = room.Layers.Count > 0 ? get_layer(room, other) : null;
            if (room.Layers.Count > 0 && other is (Tile or GameObject or SpriteInstance or ParticleSystemInstance) && layer == null)
                return;

            if (layer is not null && layer.AssetsData is null && layer.InstancesData is null)
            {
                return;
            }

            placedTiles.Add(gridMouse);
            placingTiles = true;

            UndertaleObject newObj = AddObjectCopy(room, layer, other, false, -1, gridMouse);

            if (newObj is not null)
                SelectObject(newObj);
        }

        private void RectangleBackground_MouseDown(object sender, MouseButtonEventArgs e)
        {
            RoomCanvas roomCanvas = GetRoomCanvas();
            UndertaleRoom room = DataContext as UndertaleRoom;
            if (e.ChangedButton == MouseButton.Middle)
            {
                var sv = RoomGraphicsScroll;
                if (e.ButtonState == MouseButtonState.Pressed)
                {
                    if (!roomCanvas.isMoving)
                    {
                        roomCanvas.isMoving = true;
                        roomCanvas.startPosition = e.GetPosition(sv);
                    }
                }
                return;
            }
            var other = selectedObject;

            var mousePos = e.GetPosition(roomCanvas);

            placedTiles.Clear();

            PaintObjects(GetGridMouseCoordinates(mousePos, room), other, room);
        }

        private void RectangleBackground_MouseUp(object sender, MouseButtonEventArgs e)
        {
            RoomCanvas roomCanvas = GetRoomCanvas();
            placingTiles = false;
            placedTiles.Clear();

            if (e.ChangedButton == MouseButton.Left && e.ButtonState == MouseButtonState.Released)
            {
                roomCanvas.leftDrag = false;
                roomCanvas.rightDrag = false;
                roomCanvas.topDrag = false;
                roomCanvas.bottomDrag = false;
            }

            if (e.ChangedButton == MouseButton.Middle && e.ButtonState == MouseButtonState.Released)
            {
                CancelScrolling();
                return;
            }
            
            movingObj = null;
            pendingUndo = null;
        }

        private void RectangleBackground_MouseMove(object sender, MouseEventArgs e)
        {
            if (!read_only_preview && placingTiles)
            {
                UndertaleRoom room = this.DataContext as UndertaleRoom;
                var other = selectedObject as UndertaleObject;

                var mousePos = e.GetPosition(GetRoomCanvas());

                PaintObjects(GetGridMouseCoordinates(mousePos, room), other, room);
                return;
            }
            Rectangle_MouseMove(sender, e);
        }

        private void Rectangle_MouseMove(object sender, MouseEventArgs e)
        {
            RoomCanvas roomCanvas = GetRoomCanvas();
            if (!read_only_preview && movingObj != null)
            {
                UndertaleRoom room = this.DataContext as UndertaleRoom;

                var mousePos = e.GetPosition(roomCanvas);

                int tgtX = (int)(mousePos.X - hotpointX);
                int tgtY = (int)(mousePos.Y - hotpointY);
                var modifierValue = 1;
                int gridWidth = Math.Max(Convert.ToInt32(room.GridWidth), 1);
                int gridHeight = Math.Max(Convert.ToInt32(room.GridHeight), 1);

                if (Keyboard.Modifiers.HasFlag(ModifierKeys.Control))
                {
                    gridWidth = 1;
                    gridHeight = 1;
                    modifierValue = 10;
                }
                else if (Keyboard.Modifiers.HasFlag(ModifierKeys.Shift))
                {
                    gridWidth /= 2;
                    gridHeight /= 2;
                    modifierValue = 2;
                }

                if (Settings.Instance.SnapToGrid)
                {
                    if (gridWidth > 0)
                        tgtX = ((tgtX + gridWidth / 2) / gridWidth) * gridWidth;
                    if (gridHeight > 0)
                        tgtY = ((tgtY + gridHeight / 2) / gridHeight) * gridHeight;
                }
                else
                {
                    tgtX = (int)Math.Round(mousePos.X - hotpointX, MidpointRounding.AwayFromZero);
                    tgtY = (int)Math.Round(mousePos.Y - hotpointY, MidpointRounding.AwayFromZero);
                }

                try
                {
                    if (movingObj is (GameObject or SpriteInstance) &&
                        (roomCanvas.leftDrag || roomCanvas.rightDrag || roomCanvas.topDrag || roomCanvas.bottomDrag))
                    {
                        var (scaleX, scaleY) = movingObj switch
                        {
                            GameObject game => (game.ScaleX, game.ScaleY),
                            SpriteInstance sprite => (sprite.ScaleX, sprite.ScaleY),
                            _ => (1f, 1f)
                        };
                        Matrix inverse = resizeRotation;
                        inverse.Invert();
                        Vector delta = inverse.Transform(mousePos - roomCanvas.dragObjectOrigin);
                        double newXScale = scaleX, newYScale = scaleY;
                        if (roomCanvas.leftDrag || roomCanvas.rightDrag)
                            newXScale = Math.Ceiling((roomCanvas.leftDrag ? -delta.X : delta.X) / resizeSize.Width * modifierValue - 1e-9) / modifierValue;
                        if (roomCanvas.topDrag || roomCanvas.bottomDrag)
                            newYScale = Math.Ceiling((roomCanvas.topDrag ? -delta.Y : delta.Y) / resizeSize.Height * modifierValue - 1e-9) / modifierValue;
                        if (newXScale == 0 || !float.IsFinite((float)newXScale))
                            newXScale = scaleX;
                        if (newYScale == 0 || !float.IsFinite((float)newYScale))
                            newYScale = scaleY;

                        Point position = roomCanvas.dragObjectOrigin - resizeRotation.Transform(
                            new Vector(resizeAnchor.X * newXScale, resizeAnchor.Y * newYScale)) - resizeLayerOffset;
                        if (!double.IsFinite(position.X) || !double.IsFinite(position.Y))
                            return;
                        int x = (int)Math.Clamp(Math.Round(position.X), int.MinValue, int.MaxValue);
                        int y = (int)Math.Clamp(Math.Round(position.Y), int.MinValue, int.MaxValue);
                        if (movingObj is GameObject gameObj)
                        {
                            gameObj.ScaleX = (float)newXScale;
                            gameObj.ScaleY = (float)newYScale;
                            gameObj.X = x;
                            gameObj.Y = y;
                        }
                        else if (movingObj is SpriteInstance sprite)
                        {
                            sprite.ScaleX = (float)newXScale;
                            sprite.ScaleY = (float)newYScale;
                            sprite.X = x;
                            sprite.Y = y;
                        }
                        return;
                    }

                    if (movingObj is GameObject gameToMove)
                    {
                        gameToMove.X = tgtX;
                        gameToMove.Y = tgtY;
                    }
                    else if (movingObj is Tile tile)
                    {
                        tile.X = tgtX;
                        tile.Y = tgtY;
                    }
                    else if (movingObj is SpriteInstance spr)
                    {
                        spr.X = tgtX;
                        spr.Y = tgtY;
                    }
                    else if (movingObj is ParticleSystemInstance partSys)
                    {
                        partSys.X = tgtX;
                        partSys.Y = tgtY;
                    }
                }
                finally
                {
                    if (pendingUndo is { } snapshot && ReferenceEquals(snapshot.Room, room) && ReferenceEquals(snapshot.Instance, movingObj))
                    {
                        bool changed = movingObj switch
                        {
                            GameObject game => game.X != snapshot.X || game.Y != snapshot.Y || !game.ScaleX.Equals(snapshot.ScaleX) || !game.ScaleY.Equals(snapshot.ScaleY),
                            Tile tile => tile.X != snapshot.X || tile.Y != snapshot.Y,
                            SpriteInstance sprite => sprite.X != snapshot.X || sprite.Y != snapshot.Y || !sprite.ScaleX.Equals(snapshot.ScaleX) || !sprite.ScaleY.Equals(snapshot.ScaleY),
                            ParticleSystemInstance particle => particle.X != snapshot.X || particle.Y != snapshot.Y,
                            _ => false
                        };
                        if (changed)
                        {
                            undoStack.Push(snapshot);
                            pendingUndo = null;
                        }
                    }
                }
            }
            if (roomCanvas.isMoving)
            {
                RoomViewDrag(e);
            }
        }

        double scaleOriginX, scaleOriginY;
        private void RectangleTile_MouseDown(object sender, MouseButtonEventArgs e)
        {
            RoomCanvas roomCanvas = GetRoomCanvas();
            if (roomCanvas.isMoving)
            {
                RoomViewDrag(e);
            }
            if (read_only_preview)
                return;

            var element = sender as Canvas;
            var tileSelector = element.FindName("TileSelector") as Rectangle;
            var mousePos = e.GetPosition(element);
            var clickedTile = tileSelector.DataContext as Tile;
            UndertaleRoom room = this.DataContext as UndertaleRoom;

            Point gridMouseCoordinates = GetGridMouseCoordinates(mousePos, room);
            scaleOriginX = gridMouseCoordinates.X;
            scaleOriginY = gridMouseCoordinates.Y;
            clickedTile.SourceX = (int)gridMouseCoordinates.X;
            clickedTile.SourceY = (int)gridMouseCoordinates.Y;
            clickedTile.Width = (uint)room.GridWidth;
            clickedTile.Height = (uint)room.GridHeight;
        }

        private void RectangleTile_MouseMove(object sender, MouseEventArgs e)
        {
            if (read_only_preview || e.LeftButton != MouseButtonState.Pressed) return;

            var element = sender as Canvas;
            var tileSelector = element.FindName("TileSelector") as Rectangle;
            var mousePos = e.GetPosition(element);

            var clickedTile = tileSelector.DataContext as Tile;

            UndertaleRoom room = this.DataContext as UndertaleRoom;

            Point gridMouseCoordinates = GetGridMouseCoordinates(mousePos, room);

            if (Keyboard.Modifiers.HasFlag(ModifierKeys.Alt))
            {
                double differenceX = gridMouseCoordinates.X - scaleOriginX;
                double differenceY = gridMouseCoordinates.Y - scaleOriginY;
                clickedTile.Width = (uint)Math.Clamp(Math.Abs(differenceX), 0, clickedTile.Tpag.BoundingWidth) + (uint)room.GridWidth;
                clickedTile.Height = (uint)Math.Clamp(Math.Abs(differenceY), 0, clickedTile.Tpag.BoundingHeight) + (uint)room.GridHeight;

                if (differenceX < 0)
                    clickedTile.SourceX = (int)gridMouseCoordinates.X;
                else
                    clickedTile.SourceX = (int)scaleOriginX;

                if (differenceY < 0)
                    clickedTile.SourceY = (int)gridMouseCoordinates.Y;
                else
                    clickedTile.SourceY = (int)scaleOriginY;
            }
            else
            {
                clickedTile.SourceX = (int)gridMouseCoordinates.X;
                clickedTile.SourceY = (int)gridMouseCoordinates.Y;
            }
        }

        private void Canvas_MouseWheel(object sender, MouseWheelEventArgs e)
        {
            if (Keyboard.Modifiers == ModifierKeys.Shift && RoomGraphicsScroll != null)
            {
                RoomGraphicsScroll.ScrollToHorizontalOffset(
                    Math.Clamp(RoomGraphicsScroll.HorizontalOffset - e.Delta, 0, RoomGraphicsScroll.ScrollableWidth));
                e.Handled = true;
                return;
            }
            if (Keyboard.Modifiers.HasFlag(ModifierKeys.Control) &&
                room_tiles_panel.is_panel_open &&
                room_tiles_panel.active_layer != null &&
                room_tiles_panel.active_tool != room_tile_tool.none)
            {
                room_tiles_panel.set_size(room_tiles_panel.brush_size + (e.Delta > 0 ? 1 : -1));
                e.Handled = true;
                return;
            }
            e.Handled = true;
            var mousePos = e.GetPosition(RoomGraphics);
            var transform = RoomGraphics.LayoutTransform as MatrixTransform;
            var matrix = transform.Matrix;
            var pow = Math.Pow(2, 1.0 / 8.0);
            var scale = e.Delta >= 0 ? pow : (1.0 / pow); // choose appropriate scaling factor

            if ((matrix.M11 > 0.001 || (matrix.M11 <= 0.001 && scale > 1)) && (matrix.M11 < 1000 || (matrix.M11 >= 1000 && scale < 1)))
            {
                matrix.ScaleAtPrepend(scale, scale, mousePos.X, mousePos.Y);
            }
            RoomGraphics.LayoutTransform = new MatrixTransform(matrix);
        }

        private void ScrollViewer_ScrollChanged(object sender, ScrollChangedEventArgs e)
        {
            ScrollViewer scrollViewer = sender as ScrollViewer;

            if (scrollViewer.Opacity != 0 && (e.ExtentHeightChange != 0 || e.ExtentWidthChange != 0))
            {
                double xMousePositionOnScrollViewer = Mouse.GetPosition(scrollViewer).X;
                double yMousePositionOnScrollViewer = Mouse.GetPosition(scrollViewer).Y;
                double offsetX = e.HorizontalOffset + xMousePositionOnScrollViewer;
                double offsetY = e.VerticalOffset + yMousePositionOnScrollViewer;

                double oldExtentWidth = e.ExtentWidth - e.ExtentWidthChange;
                double oldExtentHeight = e.ExtentHeight - e.ExtentHeightChange;

                double relx = offsetX / oldExtentWidth;
                double rely = offsetY / oldExtentHeight;

                offsetX = Math.Max(relx * e.ExtentWidth - xMousePositionOnScrollViewer, 0);
                offsetY = Math.Max(rely * e.ExtentHeight - yMousePositionOnScrollViewer, 0);

                ScrollViewer scrollViewerTemp = sender as ScrollViewer;
                try
                {
                    scrollViewerTemp.ScrollToHorizontalOffset(offsetX);
                    scrollViewerTemp.ScrollToVerticalOffset(offsetY);
                }
                catch (Exception ex)
                {
                    error_log.Report(nameof(ScrollViewer_ScrollChanged) + ": ", ex);
                }
            }
        }

        private UndertaleObject selectedObject;

        /// <summary>
        /// Selects the given object inside the TreeView.
        /// </summary>
        /// <param name="obj">The object to select.</param>
        /// <param name="focus">Whether to focus on the object after selcting it.</param>
        /// <param name="isInAllGameObjectsList">Whether the object is in the "all game objects" list (room creation order).</param>
        private void SelectObject(UndertaleObject obj, bool focus = true, bool isInAllGameObjectsList = false)
        {
            // TODO: enable virtualizing of RoomObjectsTree and make this method work with it

            selectedObject = obj;

            try
            {
                ScrollViewer mainTreeViewer = MainWindow.FindVisualChild<ScrollViewer>(RoomObjectsTree);
                UndertaleRoom room = DataContext as UndertaleRoom;
                IList resList = null;
                TreeViewItem resListView = null;
                Layer resLayer = null;
                switch (obj)
                {
                    case UndertaleRoom.Background:
                        resList = room.Backgrounds;
                        resListView = BGItems;
                        break;

                    case View:
                        resList = room.Views;
                        resListView = ViewItems;
                        break;

                    case GameObject gameObj:
                        if ((room.Flags.HasFlag(RoomEntryFlags.IsGMS2) || room.Flags.HasFlag(RoomEntryFlags.IsGM2024_13)) && !isInAllGameObjectsList)
                        {
                            resLayer = room.Layers.FirstOrDefault(l => 
                                l.LayerType is LayerType.Instances && 
                                (l.InstancesData.Instances?.Any(x => x.InstanceID == gameObj.InstanceID) ?? false));
                            resList = resLayer.InstancesData.Instances;
                            resListView = LayerItems.ItemContainerGenerator.ContainerFromItem(resLayer) as TreeViewItem;
                        }
                        else
                        {
                            resList = room.GameObjects;
                            resListView = GameObjItems;
                        }

                        break;

                    case Tile tile:
                        if (room.Flags.HasFlag(RoomEntryFlags.IsGMS2) || room.Flags.HasFlag(RoomEntryFlags.IsGM2024_13))
                        {
                            resLayer = room.Layers.AsParallel()
                                                  .WithExecutionMode(ParallelExecutionMode.ForceParallelism)
                                                  .FirstOrDefault(l => l.LayerType is LayerType.Assets
                                                      && (l.AssetsData.LegacyTiles?.Any(x => x.InstanceID == tile.InstanceID) ?? false));
                            resList = resLayer.AssetsData.LegacyTiles;
                            resListView = LayerItems.ItemContainerGenerator.ContainerFromItem(resLayer) as TreeViewItem;
                        }
                        else
                        {
                            resList = room.Tiles;
                            resListView = TileItems;
                        }

                        break;

                    case Layer:
                    case Layer.LayerBackgroundData:
                    case Layer.LayerTilesData:
                        resList = room.Layers;
                        resListView = LayerItems;
                        break;

                    case SpriteInstance spr:
                        resLayer = room.Layers.AsParallel()
                                              .WithExecutionMode(ParallelExecutionMode.ForceParallelism)
                                              .FirstOrDefault(l => l.LayerType is LayerType.Assets
                                                  && (l.AssetsData.Sprites?.Any(x => x.Name == spr.Name) ?? false));
                        resList = resLayer.AssetsData.Sprites;
                        resListView = LayerItems.ItemContainerGenerator.ContainerFromItem(resLayer) as TreeViewItem;
                        break;

                    case ParticleSystemInstance partSys:
                        resLayer = room.Layers.AsParallel()
                                              .WithExecutionMode(ParallelExecutionMode.ForceParallelism)
                                              .FirstOrDefault(l => l.LayerType is LayerType.Assets
                                                  && (l.AssetsData.ParticleSystems?.Any(x => x.Name == partSys.Name) ?? false));
                        resList = resLayer.AssetsData.ParticleSystems;
                        resListView = LayerItems.ItemContainerGenerator.ContainerFromItem(resLayer) as TreeViewItem;
                        break;
                }

                if (resList is null || resListView is null)
                    return;

                resListView.IsExpanded = true;
                resListView.BringIntoView();
                resListView.UpdateLayout();

                StackPanel resPanel = MainWindow.FindVisualChild<StackPanel>(resListView);
                (resPanel.Children[0] as TreeViewItem).BringIntoView();
                mainTreeViewer.UpdateLayout();

                double firstElemOffset = mainTreeViewer.VerticalOffset + (resPanel.Children[0] as TreeViewItem).TransformToAncestor(mainTreeViewer).Transform(new Point(0, 0)).Y;

                mainTreeViewer.ScrollToVerticalOffset(firstElemOffset + ((resList.IndexOf(obj) + 1) * 16) - (mainTreeViewer.ViewportHeight / 2));
                mainTreeViewer.UpdateLayout();

                UndertaleObject obj1;
                obj1 = obj switch
                {
                    Layer.LayerBackgroundData bgData => bgData.ParentLayer,
                    Layer.LayerTilesData tileData => tileData.ParentLayer,
                    _ => obj
                };
                if (resListView.ItemContainerGenerator.ContainerFromItem(obj1) is TreeViewItem resItem)
                {
                    resItem.IsSelected = true;
                    if (focus)
                        resItem.Focus();

                    mainTreeViewer.UpdateLayout();

                }
            }
            catch (Exception ex)
            {
                error_log.Report(nameof(SelectObject) + ": ", ex);
            }
        }

        private void Canvas_DragOver(object sender, DragEventArgs e)
        {
            if (read_only_preview)
            {
                e.Effects = DragDropEffects.None;
                e.Handled = true;
                return;
            }
            UndertaleObject sourceItem = e.Data.GetData(e.Data.GetFormats()[^1]) as UndertaleObject; // TODO: make this more reliable

            e.Effects = e.AllowedEffects.HasFlag(DragDropEffects.Link) && sourceItem != null
                        && ((mainWindow.IsGMS2 == Visibility.Collapsed && sourceItem is UndertaleBackground)
                            || sourceItem is UndertaleGameObject
                            || sourceItem is UndertalePath
                            || (mainWindow.IsGMS2 == Visibility.Visible && sourceItem is UndertaleSprite))
                        ? DragDropEffects.Link
                        : DragDropEffects.None;

            e.Handled = true;
        }

        private void Canvas_Drop(object sender, DragEventArgs e)
        {
            if (read_only_preview)
            {
                e.Effects = DragDropEffects.None;
                e.Handled = true;
                return;
            }
            UndertaleObject sourceItem = e.Data.GetData(e.Data.GetFormats()[^1]) as UndertaleObject;

            e.Effects = e.AllowedEffects.HasFlag(DragDropEffects.Link) && sourceItem != null
                        && ((mainWindow.IsGMS2 == Visibility.Collapsed && sourceItem is UndertaleBackground)
                            || sourceItem is UndertaleGameObject
                            || sourceItem is UndertalePath
                            || (mainWindow.IsGMS2 == Visibility.Visible && sourceItem is UndertaleSprite))
                        ? DragDropEffects.Link
                        : DragDropEffects.None;

            if (e.Effects == DragDropEffects.Link)
                Canvas_Drop(sourceItem, sourceItem is UndertaleGameObject or UndertaleSprite ? e.GetPosition(GetRoomCanvas()) : default);
            e.Handled = true;
        }

        private UndertaleObject Canvas_Drop(UndertaleObject sourceItem, Point mousePos, bool painting = false, Layer paint_layer = null)
        {
            if (read_only_preview)
                return null;
            UndertaleRoom room = DataContext as UndertaleRoom;
            Layer layer = paint_layer;
            if (!painting && room.Layers.Count > 0)
            {
                object utObj = ObjectEditor.Content;
                layer = get_layer(room, utObj);
                if (utObj is (GameObject or SpriteInstance or Tile or ParticleSystemInstance or Layer) && layer == null)
                    return null;
            }

            if (sourceItem is UndertaleBackground droppedBG)
            {
                Background firstBG = room.Backgrounds.FirstOrDefault(x => x.BackgroundDefinition is null);
                if (firstBG is not null)
                {
                    OnAssetUpdated();

                    firstBG.Enabled = true;
                    firstBG.BackgroundDefinition = droppedBG;

                    SelectObject(firstBG);
                    return firstBG;
                }
                else
                    mainWindow.ShowError("No empty room backgrounds.");
            }
            else if (sourceItem is UndertaleGameObject droppedObj)
            {
                var snappedPos = painting ? mousePos : GetGridMouseCoordinates(mousePos, room);

                if (
                    !painting && mainWindow.IsGMS2 == Visibility.Visible &&
                    (layer == null || (layer != null && layer.InstancesData == null))
                )
                {
                    bool foundLayer = false;
                    foreach (Layer Layer in room.Layers)
                    {
                        if (Layer.InstancesData != null)
                        {
                            layer = Layer;
                            foundLayer = true;
                            break;
                        }
                    }
                    if (!foundLayer)
                    {
                        layer = AddLayer<Layer.LayerInstancesData>(LayerType.Instances, "Instances");
                    }
                }

                if (!painting)
                    OnAssetUpdated();

                GameObject obj = new()
                {
                    X = Convert.ToInt32(snappedPos.X),
                    Y = Convert.ToInt32(snappedPos.Y),
                    ObjectDefinition = droppedObj,
                    InstanceID = mainWindow.Data.GeneralInfo.LastObj++
                };
                room.GameObjects.Add(obj);
                roomObjDict.TryAdd(obj.InstanceID, layer);
                if (layer != null)
                    layer.InstancesData.Instances.Add(obj);

                if (!painting)
                    SelectObject(obj);
                return obj;
            }
            else if (sourceItem is UndertalePath)
            {
                PreviewPath = sourceItem as UndertalePath;
            }
            else if (sourceItem is UndertaleSprite droppedSprite)
            {

                if (mainWindow.IsGMS2 == Visibility.Visible && layer == null)
                {
                    mainWindow.ShowError("Please select a layer.");
                    return null;
                }
                if (layer != null && layer.AssetsData == null)
                {
                    mainWindow.ShowError("Please select an assets layer.");
                    return null;
                }

                if (!painting)
                    OnAssetUpdated();

                SpriteInstance sprInst = new()
                {
                    X = (int)mousePos.X,
                    Y = (int)mousePos.Y,
                    Name = SpriteInstance.GenerateRandomName(mainWindow.Data),
                    Sprite = droppedSprite
                };

                sprInstDict.TryAdd(sprInst, layer);
                layer.AssetsData.Sprites.Add(sprInst);

                if (!painting)
                    SelectObject(sprInst);
                return sprInst;
            }
            return null;
        }

        private void RoomObjectsTree_KeyDown(object sender, KeyEventArgs e)
        {
            if (read_only_preview)
                return;
            UndertaleObject selectedObj = ObjectEditor.Content as UndertaleObject;

            if (e.Key == Key.Delete)
                DeleteItem(selectedObj);
            else if (e.Key == Key.X && Keyboard.Modifiers == ModifierKeys.None && selectedObj is GameObject objx && RoomInstanceAppearance.find_sprite_tex(objx) is UndertaleSprite spriteX)
            {
                objx.ScaleX *= -1;
                objx.X -= (((int)spriteX.Width - spriteX.OriginX) * (int)objx.ScaleX);
            }
            else if (e.Key == Key.Y && selectedObj is GameObject objy && RoomInstanceAppearance.find_sprite_tex(objy) is UndertaleSprite spriteY)
            {
                objy.ScaleY *= -1;
                objy.Y -= (((int)spriteY.Height - spriteY.OriginY) * (int)objy.ScaleY);
            }
            else if (e.Key == Key.OemMinus)
                MoveItem(selectedObj, -1);
            else if (e.Key == Key.OemPlus)
                MoveItem(selectedObj, 1);
        }

        private void RoomObjectsTree_MouseDoubleClick(object sender, MouseButtonEventArgs e)
        {
            if (read_only_preview)
            {
                e.Handled = true;
                return;
            }
            object sel = (sender as TreeView).SelectedItem;
            if (sel is GameObject gameObj)
            {
                show_object_definition(gameObj);
                e.Handled = true;
            }
            if (sel is Layer layer && layer.TilesData != null)
            {
                sync_active_tile_layer(layer, activatePencil: true);
                mainWindow?.show_room_tiles();
                e.Handled = true;
            }
            if (sel is Background bg)
                mainWindow.ChangeSelection(bg.BackgroundDefinition);
            if (sel is Tile tile)
                mainWindow.ChangeSelection(tile.ObjectDefinition);
            if (sel is SpriteInstance sprInst)
                mainWindow.ChangeSelection(sprInst.Sprite);
            if (sel is ParticleSystemInstance partSys)
                mainWindow.ChangeSelection(partSys.ParticleSystem);
        }
        private async void RoomObjectsTree_MouseDown(object sender, MouseButtonEventArgs e)
        {
            if (e.ChangedButton != MouseButton.Middle)
                return;

            TreeViewItem treeViewItem = MainWindow.VisualUpwardSearch<TreeViewItem>(e.OriginalSource as DependencyObject);
            treeViewItem?.Focus();

            RoomObjectsTree.UpdateLayout();
            ObjectEditor.UpdateLayout();
            await Task.Run(async () =>
            {
                // Added a little delay in order to see that selection was changed
                await Task.Delay(25);

                Dispatcher.Invoke(() =>
                {
                    object sel = (sender as TreeView).SelectedItem;
                    if (sel is GameObject gameObj)
                        mainWindow.ChangeSelection(gameObj.ObjectDefinition, true);
                    if (sel is Background bg)
                        mainWindow.ChangeSelection(bg.BackgroundDefinition, true);
                    if (sel is Tile tile)
                        mainWindow.ChangeSelection(tile.ObjectDefinition, true);
                    if (sel is SpriteInstance sprInst)
                        mainWindow.ChangeSelection(sprInst.Sprite, true);
                    if (sel is ParticleSystemInstance partSys)
                        mainWindow.ChangeSelection(partSys.ParticleSystem, true);
                });
            });
        }

        private void TreeViewMoveUpButton_Click(object sender, RoutedEventArgs e)
        {
            if (RoomObjectsTree.SelectedItem is UndertaleObject selectedObj)
            {
                // If the button loses focus it cannot be held
                MoveItem(selectedObj, -1, false);
            }
        }

        private void TreeViewMoveDownButton_Click(object sender, RoutedEventArgs e)
        {
            if (RoomObjectsTree.SelectedItem is UndertaleObject selectedObj)
            {
                // If the button loses focus it cannot be held
                MoveItem(selectedObj, 1, false);
            }
        }

        public sealed class RoomClipboard : INotifyPropertyChanged
        {
            internal UndertaleObject Value;
            private UndertaleRoom cutRoom;

            internal UndertaleRoom CutRoom
            {
                get => cutRoom;
                set
                {
                    cutRoom = value;
                    PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(CutInstance)));
                }
            }

            public UndertaleObject CutInstance => CutRoom == null ? null : Value;
            public event PropertyChangedEventHandler PropertyChanged;
        }

        public static readonly DependencyProperty CutClipboardProperty = DependencyProperty.Register(
            nameof(CutClipboard), typeof(RoomClipboard), typeof(UndertaleRoomEditor), new PropertyMetadata(null));

        public RoomClipboard CutClipboard
        {
            get => (RoomClipboard)GetValue(CutClipboardProperty);
            private set => SetValue(CutClipboardProperty, value);
        }

        private sealed class RoomTransfer
        {
            internal RoomGroupEdit Source;
            internal GameObject Destination;
            internal Layer DestinationLayer;
            internal UndertaleObservableList<uint> SourceOrder;
            internal UndertaleObservableList<uint> DestinationOrder;
            internal int SourceOrderIndex;
            internal bool AddedDestinationOrder;
        }

        private static readonly ConditionalWeakTable<UndertaleData, RoomClipboard> copied = new();
        private readonly ConditionalWeakTable<UndertaleObject, RoomTransfer> transferUndo = new();

        public void Command_Copy(object sender, ExecutedRoutedEventArgs e)
        {
            if (mainWindow.Data is not UndertaleData data || DataContext is not UndertaleRoom room || !data.Rooms.Contains(room) ||
                ObjectEditor.Content is not UndertaleObject selectedObj || selectedObj is not (GameObject or Tile or SpriteInstance or ParticleSystemInstance))
                return;
            bool cut = e?.Command == ApplicationCommands.Cut;
            if (cut && (is_text_editing_focus(Keyboard.FocusedElement as DependencyObject) || groupSelection.Count > 1 ||
                selectedObj is not GameObject game || RoomGroupEdit.capture_room_transform(room, new[] { game }) == null))
                return;
            var clipboard = copied.GetValue(data, _ => new RoomClipboard());
            clipboard.Value = selectedObj;
            clipboard.CutRoom = cut ? room : null;
            if (cut && currStoryboard != null)
            {
                currStoryboard.Stop(this);
                currStoryboard.Remove(this);
                currStoryboard = null;
            }
        }

        public void Command_Undo(object sender, ExecutedRoutedEventArgs e)
        {
            if (read_only_preview)
                return;
            end_room_paint();
            movingObj = null;
            pendingUndo = null;
            while (true)
            {
                if (undo_tile_edit() || undo_paint() || undo_group() || undo_prop()) return;
                if (undoStack.TryPeek(out var transferSnapshot) && transferUndo.TryGetValue(transferSnapshot.Instance, out var transfer))
                {
                    if (DataContext is not UndertaleRoom destination || !ReferenceEquals(destination, transferSnapshot.Room) ||
                        mainWindow.Data is not UndertaleData data || !data.Rooms.Contains(destination) || !data.Rooms.Contains(transfer.Source.Room))
                    {
                        undoStack.Pop();
                        transferUndo.Remove(transferSnapshot.Instance);
                        continue;
                    }
                    var sourceEditor = new[] { MainWindow.FindVisualChild<UndertaleRoomEditor>(mainWindow.DataEditor),
                        MainWindow.FindVisualChild<UndertaleRoomEditor>(mainWindow.SplitResourceEditor) }
                        .FirstOrDefault(editor => editor?.IsLoaded == true && editor.IsVisible && ReferenceEquals(editor.DataContext, transfer.Source.Room));
                    if (sourceEditor == null)
                        return;
                    var original = transfer.Source.Entries[0].Instance;
                    if (transfer.Source.Layer != null && (!transfer.Source.Room.Layers.Contains(transfer.Source.Layer) || transfer.Source.Layer.InstancesData?.Instances == null) ||
                        data.Rooms.Any(candidate => candidate.GameObjects.Any(item => item.InstanceID == original.InstanceID) ||
                            candidate.Layers.Any(layer => layer.InstancesData?.Instances?.Any(item => item.InstanceID == original.InstanceID) == true)) ||
                        !ReferenceEquals(transfer.Source.Room.InstanceCreationOrderIDs?.InstanceIDs, transfer.SourceOrder) ||
                        !ReferenceEquals(destination.InstanceCreationOrderIDs?.InstanceIDs, transfer.DestinationOrder) ||
                        (transfer.SourceOrder?.Contains(original.InstanceID) == true) ||
                        !destination.GameObjects.Contains(transfer.Destination) ||
                        !ReferenceEquals(RoomLayerSelection.find_owner(destination, transfer.Destination), transfer.DestinationLayer) ||
                        (transfer.AddedDestinationOrder && transfer.DestinationOrder.Count(id => id == transfer.Destination.InstanceID) != 1))
                        return;
                    var destinationEdit = RoomGroupEdit.capture_room_transform(destination, new[] { transfer.Destination });
                    if (destinationEdit == null)
                        return;
                    int destinationOrderIndex = transfer.DestinationOrder?.IndexOf(transfer.Destination.InstanceID) ?? -1;
                    try
                    {
                        transfer.Source.restore_group_placements(sourceEditor.roomObjDict);
                        if (transfer.SourceOrderIndex >= 0)
                            transfer.SourceOrder.Insert(Math.Min(transfer.SourceOrderIndex, transfer.SourceOrder.Count), original.InstanceID);
                        clear_group_selection();
                        DeleteItem(transfer.Destination);
                        if (destinationOrderIndex >= 0)
                            transfer.DestinationOrder.Remove(transfer.Destination.InstanceID);
                        undoStack.Pop();
                        transferUndo.Remove(transferSnapshot.Instance);
                    }
                    catch (Exception ex)
                    {
                        destinationEdit.restore_group_placements(roomObjDict);
                        if (destinationOrderIndex >= 0 && !transfer.DestinationOrder.Contains(transfer.Destination.InstanceID))
                            transfer.DestinationOrder.Insert(Math.Min(destinationOrderIndex, transfer.DestinationOrder.Count), transfer.Destination.InstanceID);
                        sourceEditor.DeleteItem(original);
                        transfer.SourceOrder?.Remove(original.InstanceID);
                        error_log.Report(nameof(Command_Undo) + ": ", ex);
                    }
                    sourceEditor.OnAssetUpdated();
                    OnAssetUpdated();
                    return;
                }
                if (!undoStack.TryPop(out var snapshot)) return;
                if (DataContext is not UndertaleRoom room || !ReferenceEquals(room, snapshot.Room))
                    continue;

                var instance = snapshot.Instance;
                var layer = RoomLayerSelection.find_owner(room, instance);
                bool restored = false;
                switch (instance)
                {
                    case GameObject game when !game.Nonexistent && room.GameObjects.Any(item => ReferenceEquals(item, game)):
                        if (game.X == snapshot.X && game.Y == snapshot.Y && game.ScaleX.Equals(snapshot.ScaleX) && game.ScaleY.Equals(snapshot.ScaleY))
                            break;
                        game.X = snapshot.X;
                        game.Y = snapshot.Y;
                        game.ScaleX = snapshot.ScaleX;
                        game.ScaleY = snapshot.ScaleY;
                        restored = true;
                        break;
                    case Tile tile when room.Tiles?.Any(item => ReferenceEquals(item, tile)) == true || layer?.AssetsData?.LegacyTiles?.Any(item => ReferenceEquals(item, tile)) == true:
                        if (tile.X == snapshot.X && tile.Y == snapshot.Y)
                            break;
                        tile.X = snapshot.X;
                        tile.Y = snapshot.Y;
                        restored = true;
                        break;
                    case SpriteInstance sprite when layer?.AssetsData?.Sprites?.Any(item => ReferenceEquals(item, sprite)) == true:
                        if (sprite.X == snapshot.X && sprite.Y == snapshot.Y && sprite.ScaleX.Equals(snapshot.ScaleX) &&
                            sprite.ScaleY.Equals(snapshot.ScaleY) && (!snapshot.Rotation.HasValue || sprite.Rotation.Equals(snapshot.Rotation.Value)))
                            break;
                        sprite.X = snapshot.X;
                        sprite.Y = snapshot.Y;
                        sprite.ScaleX = snapshot.ScaleX;
                        sprite.ScaleY = snapshot.ScaleY;
                        if (snapshot.Rotation.HasValue)
                            sprite.Rotation = snapshot.Rotation.Value;
                        restored = true;
                        break;
                    case ParticleSystemInstance particle when layer?.AssetsData?.ParticleSystems?.Any(item => ReferenceEquals(item, particle)) == true:
                        if (particle.X == snapshot.X && particle.Y == snapshot.Y)
                            break;
                        particle.X = snapshot.X;
                        particle.Y = snapshot.Y;
                        restored = true;
                        break;
                }
                if (!restored)
                    continue;
                room.SetupRoom(false, false);
                OnAssetUpdated();
                return;
            }
        }

        public void Command_Paste(object sender, ExecutedRoutedEventArgs e)
        {
            Paste();
        }
        public void Command_PasteShift(object sender, ExecutedRoutedEventArgs e)
        {
            Paste(true);
        }
        public void Paste(bool shiftPressed = false)
        {
            if (read_only_preview)
                return;
            /*IDataObject data = Clipboard.GetDataObject();
            UndertaleObject obj = data.GetData(data.GetFormats()[0]) as UndertaleObject;
            if (obj != null)
            {
                Debug.WriteLine("Paste");
                Debug.WriteLine(obj);
            }*/

            if (mainWindow.Data is UndertaleData data && DataContext is UndertaleRoom room && data.Rooms.Contains(room) &&
                copied.TryGetValue(data, out var clipboard) && clipboard.Value != null)
            {
                Layer layer = null;
                if (room.Layers.Count > 0)
                {
                    object utObj = ObjectEditor.Content;
                    layer = utObj switch
                    {
                        Tile or GameObject or SpriteInstance or ParticleSystemInstance or Layer => RoomLayerSelection.find_owner(room, utObj),
                        _ => null
                    };
                }

                if (mainWindow.IsGMS2 == Visibility.Visible && layer == null)
                {
                    mainWindow.ShowError("Please select a layer.");
                    return;
                }

                RoomCanvas roomCanvas = GetRoomCanvas();
                if (roomCanvas == null)
                    return;
                Point mousePos = roomCanvas.IsMouseOver ? Mouse.GetPosition(roomCanvas) : new();
                if (!shiftPressed)
                {
                    int gridWidth = Math.Max(Convert.ToInt32(room.GridWidth), 1);
                    int gridHeight = Math.Max(Convert.ToInt32(room.GridHeight), 1);
                    mousePos = new Point(Math.Floor(mousePos.X / gridWidth) * gridWidth, Math.Floor(mousePos.Y / gridHeight) * gridHeight);
                }
                Paste(data, room, layer, mousePos, clipboard);
            }
        }

        private void Paste(UndertaleData data, UndertaleRoom room, Layer layer, Point position, RoomClipboard clipboard)
        {
            if (clipboard.CutRoom == null)
            {
                UndertaleObject copy = AddObjectCopy(room, layer, clipboard.Value, true, -1, position);
                if (copy != null)
                {
                    OnAssetUpdated();
                    SelectObject(copy);
                }
                return;
            }
            if (ReferenceEquals(room, clipboard.CutRoom) || !data.Rooms.Contains(clipboard.CutRoom) ||
                clipboard.Value is not GameObject original ||
                (layer != null && (!room.Layers.Contains(layer) || layer.InstancesData?.Instances == null)) ||
                (data.IsGameMaker2() && layer == null) || data.GeneralInfo == null)
                return;
            var sourceEditor = new[] { MainWindow.FindVisualChild<UndertaleRoomEditor>(mainWindow.DataEditor),
                MainWindow.FindVisualChild<UndertaleRoomEditor>(mainWindow.SplitResourceEditor) }
                .FirstOrDefault(editor => editor?.IsLoaded == true && editor.IsVisible && ReferenceEquals(editor.DataContext, clipboard.CutRoom));
            if (sourceEditor == null)
                return;
            var source = RoomGroupEdit.capture_room_transform(clipboard.CutRoom, new[] { original });
            if (source == null || (data.IsGameMaker2() && source.Layer == null))
                return;
            uint newId = data.GeneralInfo.LastObj;
            if (newId == uint.MaxValue || data.Rooms.Any(candidate => candidate.GameObjects.Any(item => item.InstanceID == newId ||
                    (!ReferenceEquals(candidate, source.Room) && item.InstanceID == original.InstanceID)) ||
                candidate.Layers.Any(candidateLayer => candidateLayer.InstancesData?.Instances?.Any(item => item.InstanceID == newId ||
                    (!ReferenceEquals(candidate, source.Room) && item.InstanceID == original.InstanceID)) == true) ||
                candidate.InstanceCreationOrderIDs?.InstanceIDs?.Contains(newId) == true))
                return;
            var sourceOrder = source.Room.InstanceCreationOrderIDs?.InstanceIDs;
            var destinationOrder = room.InstanceCreationOrderIDs?.InstanceIDs;
            int sourceOrderIndex = sourceOrder?.IndexOf(original.InstanceID) ?? -1;
            if (sourceOrder?.Count(id => id == original.InstanceID) > 1)
                return;
            bool addDestinationOrder = destinationOrder?.Count > 0;
            GameObject replacement = null;
            try
            {
                replacement = AddObjectCopy(room, layer, original, true, -1, position) as GameObject;
                if (replacement == null)
                    return;
                if (addDestinationOrder)
                    destinationOrder.Add(replacement.InstanceID);
                sourceEditor.clear_group_selection();
                sourceEditor.DeleteItem(original);
                if (sourceOrderIndex >= 0)
                    sourceOrder.RemoveAt(sourceOrderIndex);
                var marker = new GameObject();
                transferUndo.Add(marker, new RoomTransfer
                {
                    Source = source,
                    Destination = replacement,
                    DestinationLayer = layer,
                    SourceOrder = sourceOrder,
                    DestinationOrder = destinationOrder,
                    SourceOrderIndex = sourceOrderIndex,
                    AddedDestinationOrder = addDestinationOrder
                });
                undoStack.Push((room, marker, 0, 0, 0f, 0f, null));
                clipboard.CutRoom = null;
                clipboard.Value = null;
            }
            catch (Exception ex)
            {
                source.restore_group_placements(sourceEditor.roomObjDict);
                if (sourceOrderIndex >= 0 && !sourceOrder.Contains(original.InstanceID))
                    sourceOrder.Insert(Math.Min(sourceOrderIndex, sourceOrder.Count), original.InstanceID);
                replacement ??= room.GameObjects.FirstOrDefault(item => item.InstanceID == newId);
                if (replacement != null)
                {
                    DeleteItem(replacement);
                    destinationOrder?.Remove(replacement.InstanceID);
                }
                sourceEditor.OnAssetUpdated();
                OnAssetUpdated();
                error_log.Report(nameof(Paste) + ": ", ex);
                return;
            }
            sourceEditor.OnAssetUpdated();
            OnAssetUpdated();
            SelectObject(replacement);
        }

        private Layer AddLayer<T>(LayerType type, string name) where T : Layer.LayerData, new()
        {
            if (read_only_preview)
                return null;
            UndertaleRoom room = this.DataContext as UndertaleRoom;
            if (room is null)
            {
                // (not sure if it's possible)
                mainWindow.ShowError("Room is null.");
                return null;
            }

            OnAssetUpdated();

            var data = mainWindow.Data;
            uint largest_layerid = 0;

            // Find the largest layer id
            // See #355
            foreach (UndertaleRoom Room in data.Rooms)
            {
                if (Room is null)
                    continue;
                foreach (Layer Layer in Room.Layers)
                {
                    if (Layer.LayerId > largest_layerid)
                        largest_layerid = Layer.LayerId;
                }
            }

            // "layerDepth" is "long", because otherwise one can't check if the incremented value is larger than "Int32.MaxValue",
            // because then it would overflow.
            long layerDepth = 0;
            if (room.Layers.Count > 0)
            {
                layerDepth = room.Layers.Select(l => l.LayerDepth).Max();
                if (layerDepth + 100 > Int32.MaxValue)
                {
                    if (layerDepth + 1 > Int32.MaxValue)
                    {
                        layerDepth -= 1;
                        mainWindow.ShowWarning("Warning - the maximum layer depth is reached.\nYou probably should change the depth of the new layer.");
                    }
                    else
                        layerDepth += 1;
                }
                else
                    layerDepth += 100;
            }

            string baseName = null;
            int nameNum = 0;
            while (room.Layers.Any(l => l.LayerName.Content == name))
            {
                if (baseName is null)
                {
                    // Get the trailing number from the name ("name123" => "123")
                    Match numMatch = trailingNumberRegex.Match(name);

                    // Name has a trailing number, so we parse the basename and number, increment the number and
                    // set the new name to the basename and incremented number ("name123" -> "name124")
                    if (numMatch.Success)
                    {
                        baseName = name[..^numMatch.Length];
                        nameNum = Int32.Parse(numMatch.Groups[0].Value) + 1;
                    }
                    // Name doesn't have a trailing number, so it's the first duplicate.
                    // Thus we set baseName and nameNum to produce "name1" on the next loop.
                    else
                    {
                        baseName = name;
                        nameNum = 1;
                    }
                }
                // If base name is already extracted, increment "nameNum" and append it to the base name
                else
                    nameNum++;
                // Update name using baseName and nameNum
                name = baseName + nameNum;
            }

            Layer layer = new()
            {
                LayerName = data.Strings.MakeString(name),
                LayerId = largest_layerid + 1,
                LayerType = type,
                LayerDepth = (int)layerDepth,
                Data = new T()
            };
            room.Layers.Add(layer);
            room.UpdateBGColorLayer();

            if (room.Layers.Count > 1)
            {
                ((LayerZIndexConverter)Resources["LayerZIndexConverter"]).ProcessOnce = true;
                foreach (Layer l in room.Layers)
                    l.UpdateZIndex();
            }
            layer.ParentRoom = room;

            if (layer.LayerType == LayerType.Assets)
            {
                // "??=" - assign if null
                layer.AssetsData.LegacyTiles ??= new UndertalePointerList<Tile>();
                layer.AssetsData.Sprites ??= new UndertalePointerList<SpriteInstance>();
                layer.AssetsData.Sequences ??= new UndertalePointerList<SequenceInstance>();

                // if it's needed to set "NineSlices"
                if (!data.IsVersionAtLeast(2, 3, 2))
                    layer.AssetsData.NineSlices ??= new UndertalePointerList<SpriteInstance>();
                // likewise
                if (data.IsNonLTSVersionAtLeast(2023, 2))
                    layer.AssetsData.ParticleSystems ??= new UndertalePointerList<ParticleSystemInstance>();
                // and likewise again
                if (data.IsVersionAtLeast(2024, 6))
                    layer.AssetsData.TextItems ??= new UndertalePointerList<TextItemInstance>();
            }
            else if (layer.LayerType == LayerType.Tiles)
            {
                // create new tile data (if null)
                layer.TilesData.TileData ??= Array.Empty<uint[]>();
            }

            SelectObject(layer);
            return layer;
        }

        private void AddObjectInstance(UndertaleRoom room)
        {
            if (read_only_preview)
                return;
            OnAssetUpdated();

            var newObject = new GameObject { InstanceID = mainWindow.Data.GeneralInfo.LastObj++ };
            room.GameObjects.Add(newObject);

            SelectObject(newObject);
        }

        private void AddGMS2ObjectInstance(Layer layer)
        {
            if (read_only_preview)
                return;
            OnAssetUpdated();

            UndertaleRoom room = this.DataContext as UndertaleRoom;

            GameObject newObject = new() { InstanceID = mainWindow.Data.GeneralInfo.LastObj++ };
            room.GameObjects.Add(newObject);

            if (layer is not null)
            {
                layer.InstancesData.Instances.Add(newObject);
                roomObjDict.TryAdd(newObject.InstanceID, layer);
                SelectObject(newObject);
            }
        }

        private void AddLegacyTile(Layer layer)
        {
            if (read_only_preview)
                return;
            if (layer is not null)
            {
                OnAssetUpdated();

                // add pointer list if one doesn't already exist
                layer.AssetsData.LegacyTiles ??= new UndertalePointerList<Tile>();

                // add sprite pointer list if one doesn't already exist
                layer.AssetsData.Sprites ??= new UndertalePointerList<SpriteInstance>();

                // add tile to list
                var tile = new Tile { InstanceID = mainWindow.Data.GeneralInfo.LastTile++ };
                tile.spriteMode = true;
                layer.AssetsData.LegacyTiles.Add(tile);
                roomObjDict.TryAdd(tile.InstanceID, layer);

                SelectObject(tile);
            }
        }

        private void AddSprite(Layer layer)
        {
            if (read_only_preview)
                return;
            if (layer is not null)
            {
                OnAssetUpdated();

                // add pointer list if one doesn't already exist
                layer.AssetsData.Sprites ??= new UndertalePointerList<SpriteInstance>();

                SpriteInstance spriteInstance = new()
                {
                    Name = SpriteInstance.GenerateRandomName(mainWindow.Data)
                };

                layer.AssetsData.Sprites.Add(spriteInstance);
                sprInstDict.TryAdd(spriteInstance, layer);

                SelectObject(spriteInstance);
            }
        }

        private void AddGMS1Tile(UndertaleRoom room)
        {
            if (read_only_preview)
                return;
            OnAssetUpdated();

            // add tile to list
            var tile = new Tile { InstanceID = mainWindow.Data.GeneralInfo.LastTile++ };
            room.Tiles.Add(tile);
            SelectObject(tile);
        }

        /// <summary>
        /// Deletes the given object from the room.
        /// </summary>
        /// <param name="obj">The object to delete.</param>
        internal void DeleteItem(UndertaleObject obj)
        {
            if (read_only_preview)
                return;
            UndertaleRoom room = this.DataContext as UndertaleRoom;

            // We need to check before deleting the object but can only clear the editor after deleting the object
            bool clearEditor = (obj == (ObjectEditor.Content as UndertaleObject));

            if (obj is Background bg)
            {
                OnAssetUpdated();

                bg.Enabled = false;
                bg.BackgroundDefinition = null;
            }
            else if (obj is View view)
            {
                OnAssetUpdated();

                view.Enabled = false;
            }
            else if (obj is Tile tile)
            {
                OnAssetUpdated();

                if (mainWindow.IsGMS2 == Visibility.Visible)
                {
                    foreach (var layer in room.Layers)
                        if (layer.AssetsData != null)
                            layer.AssetsData.LegacyTiles.Remove(tile);
                    roomObjDict.Remove(tile.InstanceID, out _);
                }

                room.Tiles.Remove(tile);
            }
            else if (obj is GameObject gameObj)
            {
                OnAssetUpdated();

                if (mainWindow.IsGMS2 == Visibility.Visible)
                {
                    foreach (var layer in room.Layers)
                        if (layer.InstancesData != null)
                            layer.InstancesData.Instances.Remove(gameObj);
                    roomObjDict.Remove(gameObj.InstanceID, out _);
                }

                room.GameObjects.Remove(gameObj);
            }
            else if (obj is SpriteInstance sprInst)
            {
                OnAssetUpdated();

                foreach (var layer in room.Layers)
                    if (layer.AssetsData != null)
                        layer.AssetsData.Sprites.Remove(sprInst);

                sprInstDict.Remove(sprInst, out _);
            }
            else if (obj is ParticleSystemInstance partSysInst)
            {
                OnAssetUpdated();

                foreach (var layer in room.Layers)
                    if (layer.AssetsData != null)
                        layer.AssetsData.ParticleSystems?.Remove(partSysInst);
                partSysInstDict.TryRemove(partSysInst, out _);
            }
            else if (obj is Layer layer)
            {
                OnAssetUpdated();

                if (layer.InstancesData != null)
                    foreach (var go in layer.InstancesData.Instances)
                        room.GameObjects.Remove(go);

                foreach (var pair in roomObjDict)
                    if (pair.Value == layer)
                        roomObjDict.Remove(pair.Key, out _);

                foreach (var pair in sprInstDict)
                    if (pair.Value == layer)
                        sprInstDict.Remove(pair.Key, out _);

                foreach (var pair in partSysInstDict)
                    if (pair.Value == layer)
                        partSysInstDict.TryRemove(pair.Key, out _);

                room.Layers.Remove(layer);

                if (layer.LayerType == LayerType.Background)
                    room.UpdateBGColorLayer();
            }

            if (clearEditor)
                ObjectEditor.Content = null;
        }

        /// <summary>
        /// Moves the given object up and down the list in the <see cref="TreeView"/>.
        /// </summary>
        /// <param name="obj">The object to move.</param>
        /// <param name="dist">Distance to move it. Positive - down, negative - up.</param>
        /// <param name="focus">Whether to focus on the element after moving it.</param>
        private void MoveItem(UndertaleObject obj, int dist, bool focus = true)
        {
            if (read_only_preview)
                return;
            if (obj is Layer)
            {
                mainWindow.ShowError("Layers don't support this feature currently, change the layer depths instead.");
                return;
            }
            if (obj is View)
            {
                mainWindow.ShowError("Views don't support this feature.");
                return;
            }
            if (obj is Background)
            {
                mainWindow.ShowError("Backgrounds don't support this feature.");
                return;
            }

            if (this.DataContext is not UndertaleRoom room)
                return;

            bool isInAllGameObjectsList = false;

            if (obj is GameObject)
            {
                if (room.Flags.HasFlag(RoomEntryFlags.IsGMS2) || room.Flags.HasFlag(RoomEntryFlags.IsGM2024_13))
                {
                    // Check if the selected game object is in the "Game objects (from all layers)" list
                    var objectItem = GameObjItems.ItemContainerGenerator.ContainerFromItem(obj) as TreeViewItem;
                    if (objectItem?.IsSelected == true)
                    {
                        isInAllGameObjectsList = true;
                    }
                }
            }

            Layer layer = room.Layers.Count > 0 ? get_layer(room, obj) : null;
            if (room.Layers.Count > 0 && obj is (Tile or GameObject or SpriteInstance or ParticleSystemInstance) && layer == null)
                return;

            IList list = obj switch
            {
                Tile => layer is null ? room.Tiles : layer.AssetsData.LegacyTiles,
                GameObject => isInAllGameObjectsList ? room.GameObjects : (layer is null ? room.GameObjects : layer.InstancesData.Instances),
                SpriteInstance => layer?.AssetsData?.Sprites,
                ParticleSystemInstance => layer?.AssetsData?.ParticleSystems,
                _ => null
            };
            if (list is null)
            {
                mainWindow.ShowError("Can't change the object position - no list for the selected object was found.");
                return;
            }

            int index = list.IndexOf(obj);
            if (index < 0)
                return;
            OnAssetUpdated();
            int newIndex = Math.Clamp(index + dist, 0, list.Count - 1);
            if (newIndex != index)
            {
                var prevObj = list[newIndex];
                list[newIndex] = obj;
                list[index] = prevObj;


            }

            SelectObject(obj, focus, isInAllGameObjectsList);
        }

        private void MenuItem_NewLayerInstances_Click(object sender, RoutedEventArgs e)
        {
            AddLayer<Layer.LayerInstancesData>(LayerType.Instances, "NewInstancesLayer");
        }

        private void MenuItem_NewLayerTiles_Click(object sender, RoutedEventArgs e)
        {
            AddLayer<Layer.LayerTilesData>(LayerType.Tiles, "NewTilesLayer");
        }

        private void MenuItem_NewLayerBackground_Click(object sender, RoutedEventArgs e)
        {
            AddLayer<Layer.LayerBackgroundData>(LayerType.Background, "NewBackgroundLayer");
        }

        private void MenuItem_NewLayerAssets_Click(object sender, RoutedEventArgs e)
        {
            AddLayer<Layer.LayerAssetsData>(LayerType.Assets, "NewAssetsLayer");
        }

        private void MenuItem_NewGMS2ObjectInstance_Click(object sender, RoutedEventArgs e)
        {
            MenuItem menuitem = sender as MenuItem;
            AddGMS2ObjectInstance(menuitem.DataContext as Layer);
        }

        private void MenuItem_NewLegacyTile_Click(object sender, RoutedEventArgs e)
        {
            MenuItem menuitem = sender as MenuItem;
            AddLegacyTile(menuitem.DataContext as Layer);
        }

        private void MenuItem_NewSprite_Click(object sender, RoutedEventArgs e)
        {
            MenuItem menuitem = sender as MenuItem;
            AddSprite(menuitem.DataContext as Layer);
        }

        private void MenuItem_NewObjectInstance_Click(object sender, RoutedEventArgs e)
        {
            AddObjectInstance(this.DataContext as UndertaleRoom);
        }
        private void MenuItem_NewGMS1Tile_Click(object sender, RoutedEventArgs e)
        {
            AddGMS1Tile(this.DataContext as UndertaleRoom);
        }
        private void MenuItem_Delete_Click(object sender, RoutedEventArgs e)
        {
            MenuItem menuitem = sender as MenuItem;
            DeleteItem(menuitem.DataContext as UndertaleObject);
        }

        private void MenuItem_Copy_Click(object sender, RoutedEventArgs e)
        {
            MenuItem menuitem = sender as MenuItem;
            if (mainWindow.Data is UndertaleData data && DataContext is UndertaleRoom room && data.Rooms.Contains(room) &&
                menuitem?.DataContext is UndertaleObject selected && selected is GameObject or Tile or SpriteInstance or ParticleSystemInstance)
            {
                var clipboard = copied.GetValue(data, _ => new RoomClipboard());
                clipboard.Value = selected;
                clipboard.CutRoom = null;
            }
        }

        private void MenuItem_Paste_Click(object sender, RoutedEventArgs e)
        {
            if (mainWindow.Data is not UndertaleData data || DataContext is not UndertaleRoom room ||
                !data.Rooms.Contains(room) || !copied.TryGetValue(data, out var clipboard) || clipboard.Value == null)
                return;
            MenuItem menuitem = sender as MenuItem;
            Layer layer = mainWindow.IsGMS2 == Visibility.Visible ? menuitem?.DataContext as Layer : null;
            if (mainWindow.IsGMS2 == Visibility.Visible && (layer == null || !room.Layers.Contains(layer)))
            {
                mainWindow.ShowError("Please select a layer.");
                return;
            }
            Paste(data, room, layer, new Point(), clipboard);
        }

        public static void GenerateSpriteCache(UndertaleRoom room)
        {
            if (room is null)
                return;

            ConcurrentDictionary<string, ConcurrentBag<UndertaleTexturePageItem>> textPages = new(); // text. page name - text. page item list
            UndertaleCachedImageLoader loader = new();

            List<Tile> tiles = null;
            List<Tuple<UndertaleTexturePageItem, List<Tuple<int, int, uint, uint>>>> tileTextures = null;
            List<object> allObjects = new();
            if (room.Flags.HasFlag(RoomEntryFlags.IsGMS2) || room.Flags.HasFlag(RoomEntryFlags.IsGM2024_13))
            {
                foreach (Layer layer in room.Layers)
                {
                    switch (layer.LayerType)
                    {
                        case LayerType.Assets:
                            if (tiles is null)
                                tiles = layer.AssetsData.LegacyTiles.ToList();
                            else
                                tiles.AddRange(layer.AssetsData.LegacyTiles);

                            allObjects.AddRange(layer.AssetsData.Sprites.Where(s => s.Sprite?.Textures.Count > 0));
                            break;

                        case LayerType.Background:
                            if (layer.BackgroundData.Sprite?.Textures.Count > 0)
                                allObjects.Add(layer.BackgroundData);
                            break;

                        case LayerType.Instances:
                            var instances = layer.InstancesData.Instances
                                            .Where(g => g.ObjectDefinition?.Sprite?.Textures.Count > 0);
                            allObjects.AddRange(instances);
                            break;
                    }
                }
            }
            else
            {
                tiles = room.Tiles.ToList();

                allObjects.AddRange(room.Backgrounds);
                allObjects.AddRange(room.GameObjects.Where(g => g.ObjectDefinition?.Sprite?.Textures.Count > 0));
            }

            tileTextures = tiles?.AsParallel()
                                 .WithExecutionMode(ParallelExecutionMode.ForceParallelism)
                                 .GroupBy(x => x.Tpag?.Name?.Content ?? (mainWindow.Data.TexturePageItems.IndexOf(x.Tpag) + 1).ToString())
                                 .Where(x => x.Key != "0")
                                 .Select(x =>
                                 {
                                     return new Tuple<UndertaleTexturePageItem, List<Tuple<int, int, uint, uint>>>(
                                         x.First().Tpag,
                                         x.Select(tile => new Tuple<int, int, uint, uint>(tile.SourceX, tile.SourceY, tile.Width, tile.Height))
                                          .Distinct()
                                          .ToList());
                                 })
                                 .ToList();

            _ = Parallel.ForEach(allObjects, (obj) =>
            {
                UndertaleTexturePageItem texture = obj switch
                {
                    Background bg => bg.BackgroundDefinition?.Texture,
                    GameObject gameObj => gameObj.ObjectDefinition?.Sprite?.Textures[gameObj.WrappedImageIndex].Texture,

                    // GMS 2+
                    Layer.LayerBackgroundData bgData => bgData.Sprite?.Textures[0].Texture,
                    SpriteInstance sprite => sprite.Sprite?.Textures[sprite.WrappedFrameIndex].Texture,
                    _ => null
                };

                if (texture is not null && texture.TexturePage is not null)
                {
                    string textPageName = texture.TexturePage.Name?.Content;
                    if (textPageName is null)
                    {
                        textPageName = (mainWindow.Data.TexturePageItems.IndexOf(texture) + 1).ToString();
                        if (textPageName == "0")
                            return;
                    }

                    _ = textPages.AddOrUpdate(textPageName, new ConcurrentBag<UndertaleTexturePageItem>() { texture }, (_, list) =>
                    {
                        list.Add(texture);
                        return list;
                    });
                }
            });

            foreach (string key in textPages.Keys)
            {
                ConcurrentBag<UndertaleTexturePageItem> bag = textPages[key];
                textPages[key] = new(bag.Distinct());
            }

            List<UndertaleTexturePageItem> list = new();
            foreach (var text in textPages.Values)
                list.AddRange(text);

            if (tileTextures is not null)
                foreach (var tileTexture in tileTextures)
                {
                    loader.Convert(tileTexture.Item1, null, tileTexture.Item2, null); // it's parallel itself
                }
            _ = Parallel.ForEach(list, (texture) =>
            {
                loader.Convert(texture, null, "generate", null);
            });
        }

        private void TileDataExport_Click(object sender, RoutedEventArgs e)
        {
            if (RoomObjectsTree.SelectedItem is not Layer layer)
                return;

            if (layer.TilesData.TileData.Length == 0)
            {
                mainWindow.ShowError("Tile data is empty.");
                return;
            }

            StringBuilder sb = new();
            foreach (uint[] dataRow in layer.TilesData.TileData)
                sb.AppendLine(String.Join(";", dataRow.Select(x => x.ToString())));

            string dataFolder = System.IO.Path.GetDirectoryName((Application.Current.MainWindow as MainWindow).FilePath);
            string filePath = Paths.JoinVerifyWithinDirectory(dataFolder, $"{layer.LayerName.Content}_tiledata.csv");

            try
            {
                File.WriteAllText(filePath, sb.ToString());
            }
            catch (Exception ex)
            {
                mainWindow.ShowError($"Error while saving the file - \"{ex.Message}\".");
                return;
            }

            mainWindow.ShowMessage("Exported file path: " + filePath);
        }
        private void TileDataImport_Click(object sender, RoutedEventArgs e)
        {
            if (RoomObjectsTree.SelectedItem is not Layer layer)
                return;

            if (layer.TilesData.TilesX == 0 || layer.TilesData.TilesY == 0)
            {
                mainWindow.ShowError("Tile data size can't be zero.");
                return;
            }

            OpenFileDialog dlg = new()
            {
                DefaultExt = "csv",
                Filter = "CSV table|*.csv|All files|*"
            };

            if (dlg.ShowDialog() == true)
            {
                uint[][] tileDataNew = (uint[][])layer.TilesData.TileData.Clone();
                string[] tileDataLines = null;
                try
                {
                    tileDataLines = File.ReadAllLines(dlg.FileName);
                }
                catch (Exception ex)
                {
                    mainWindow.ShowError($"Error while opening file - \"{ex.Message}\".");
                    return;
                }

                if (tileDataLines?.Length != tileDataNew.Length)
                {
                    mainWindow.ShowError("Error - selected file line count doesn't match tile layer height.");
                    return;
                }

                char delimChar = ';';
                Func<string, uint> numParseFunc = (x) => UInt32.Parse(x);
                if (tileDataLines[0].Count(x => x == ',') > 1)
                {
                    var res = mainWindow.ShowQuestion("Was the data exported from \"Tiled\"?");
                    if (res == MessageBoxResult.Yes)
                    {
                        delimChar = ',';
                        numParseFunc = (x) =>
                        {
                            uint val;
                            unchecked { val = (uint)Int32.Parse(x); }
                            if (val == uint.MaxValue)
                                return 0;

                            uint id = val & 0x0FFFFFFF;
                            uint flags = val & 0xF0000000;
                            flags = flags switch
                            {
                                0 => 0,
                                2147483648 => 1, // RotateNoneFlipX
                                1073741824 => 2, // RotateNoneFlipY
                                3221225472 => 3, // RotateNoneFlipXY
                                2684354560 => 4, // Rotate90FlipNone
                                3758096384 => 5, // Rotate270FlipY
                                536870912 => 6,  // Rotate90FlipY
                                1610612736 => 7, // Rotate270FlipNone
                                _ => throw new InvalidDataException($"{flags} is not a valid tile flag value.")
                            };
                            flags <<= 28;

                            return (id | flags);
                        };
                    }
                    else
                    {
                        mainWindow.ShowError("The file has invalid data.");
                        return;
                    }
                }

                for (int i = 0; i < tileDataLines.Length; i++)
                {
                    uint[] dataRow;
                    try
                    {
                        dataRow = tileDataLines[i].Split(delimChar).Select(numParseFunc).ToArray();
                    }
                    catch (Exception ex)
                    {
                        mainWindow.ShowError($"Error while parsing line {i + 1} - \"{ex.Message}\".");
                        return;
                    }

                    if (dataRow.Length != layer.TilesData.TilesX)
                    {
                        mainWindow.ShowError($"Length of line {i + 1} is not equal to the tile data width.");
                        return;
                    }

                    tileDataNew[i] = dataRow;
                }

                layer.TilesData.TileData = tileDataNew;

                mainWindow.ShowMessage("Imported successfully.");
            }
        }

        private void LayerCanvas_DataContextChanged(object sender, DependencyPropertyChangedEventArgs e)
        {
            // raised on layers rearrange
            if (e.NewValue is not Layer layer)
                return;

            LayerCanvas canvas = sender as LayerCanvas;

            canvas.CurrentLayer = layer;

        }
        private void LayerCanvas_Initialized(object sender, EventArgs e)
        {
            LayerCanvas canvas = sender as LayerCanvas;

            if (canvas?.DataContext is not Layer layer)
                return;

            canvas.CurrentLayer = layer;

        }

        private void LayerCanvas_Unloaded(object sender, RoutedEventArgs e)
        {
            LayerCanvas canvas = sender as LayerCanvas;

            canvas.CurrentLayer = null;
        }

        public static void SetupRoomWithGrids(UndertaleRoom room)
        {
            if (Settings.Instance.GridWidthEnabled)
                room.GridWidth = Settings.Instance.GlobalGridWidth;
            if (Settings.Instance.GridHeightEnabled)
                room.GridHeight = Settings.Instance.GlobalGridHeight;

            // SetupRoom already overrides GridWidth and GridHeight if the global setting is disabled, but does
            // not do that for the thickness. Hence why we're overriding it here manually to the default value should
            // the setting be disabled.
            if (Settings.Instance.GridThicknessEnabled)
                room.GridThicknessPx = Settings.Instance.GlobalGridThickness;
            else
                room.GridThicknessPx = 1;
            room.SetupRoom(!Settings.Instance.GridWidthEnabled, !Settings.Instance.GridHeightEnabled);
        }

        private void EditTiles_Click(object sender, RoutedEventArgs e)
        {
            if (read_only_preview)
                return;
            if (ObjectEditor.Content is Layer lay)
            {
                Layer.LayerTilesData data = lay.TilesData;

                if (data.Background is null)
                {
                    mainWindow.ShowMessage("The layer must have a tileset set!");
                    return;
                }
                if (data.TilesX <= 0 && data.TilesY <= 0)
                {
                    mainWindow.ShowMessage("The layer's horizontal and vertical size must be larger than 0 tiles!\n(Use the Auto button to set the tilemap size based on the room size.)");
                    return;
                }
                else if (data.TilesX <= 0)
                {
                    mainWindow.ShowMessage("The layer's horizontal size must be larger than 0 tiles!\n(Use the Auto button to set the tilemap size based on the room size.)");
                    return;
                } else if (data.TilesY <= 0)
                {
                    mainWindow.ShowMessage("The layer's vertical size must be larger than 0 tiles!\n(Use the Auto button to set the tilemap size based on the room size.)");
                    return;
                }

                sync_active_tile_layer(lay, activatePencil: true);
                mainWindow?.show_room_tiles();
            }
        }

        private void AutoSizeTile_Click(object sender, RoutedEventArgs e)
        {
            if (read_only_preview)
                return;
            if (ObjectEditor.Content is Layer lay && this.DataContext is UndertaleRoom room)
            {
                Layer.LayerTilesData data = lay.TilesData;

                if (data.Background is null)
                {
                    mainWindow.ShowMessage("The layer must have a tileset set!");
                    return;
                }
                data.TilesX = (uint)Math.Ceiling(
                    Convert.ToDouble(room.Width) / Convert.ToDouble(data.Background.GMS2TileWidth)
                );
                data.TilesY = (uint)Math.Ceiling(
                    Convert.ToDouble(room.Height) / Convert.ToDouble(data.Background.GMS2TileHeight)
                );
            }
        }

        public void CancelScrolling()
        {
            RoomCanvas roomCanvas = GetRoomCanvas();
            roomCanvas.isMoving = false;
            roomCanvas.startPosition = default;
        }

        private void RoomGraphicsScroll_MouseUp(object sender, MouseButtonEventArgs e)
        {
            if (e.ChangedButton == MouseButton.Left && e.ButtonState == MouseButtonState.Released)
            {
                RoomCanvas roomCanvas = GetRoomCanvas();
                roomCanvas.leftDrag = false;
                roomCanvas.rightDrag = false;
                roomCanvas.topDrag = false;
                roomCanvas.bottomDrag = false;
            }
            if (e.ChangedButton == MouseButton.Middle)
                CancelScrolling();

        }

        private void RoomGraphicsScroll_MouseDown(object sender, MouseButtonEventArgs e)
        {
            RoomCanvas roomCanvas = GetRoomCanvas();
            if (e.ChangedButton == MouseButton.Middle && e.ButtonState == MouseButtonState.Pressed)
            {
                if (!roomCanvas.isMoving) // Pressing mouse middle for the first time.
                {
                    roomCanvas.isMoving = true;
                    roomCanvas.startPosition = e.GetPosition(RoomGraphicsScroll);
                }
            }
        }

        private void RoomGraphicsScroll_MouseLeave(object sender, MouseEventArgs e)
        {
            RoomCanvas roomCanvas = GetRoomCanvas();
            roomCanvas.isMoving = false;
        }

        private void RoomGraphicsScroll_MouseMove(object sender, MouseEventArgs e)
        {
            RoomCanvas roomCanvas = GetRoomCanvas();
            if (roomCanvas.isMoving)
            {
                roomCanvas.scrollHandled = false;
                RoomViewDrag(e);
            }
        }

        public void RoomViewDrag(MouseEventArgs e)
        {
            RoomCanvas roomCanvas = GetRoomCanvas();
            ScrollViewer scrollViewer = RoomGraphicsScroll;
            if (roomCanvas is not null && roomCanvas.isMoving && scrollViewer is not null && !roomCanvas.scrollHandled)
            {
                // Prevent buggy duplicate scrolling
                roomCanvas.scrollHandled = true;
                Thickness canvasOffset = roomCanvas.Margin;
                var currentPosition = e.GetPosition(scrollViewer);
                var offset = roomCanvas.startPosition - currentPosition;

                var transform = RoomGraphics.LayoutTransform as MatrixTransform;

                var scrollX = scrollViewer.HorizontalOffset + offset.X;
                var scrollY = scrollViewer.VerticalOffset + offset.Y;
                var multX = (scrollViewer.ScrollableWidth == 0 ? 2.0 : 1.0) / transform.Matrix.M11;
                var multY = (scrollViewer.ScrollableHeight == 0 ? 2.0 : 1.0) / transform.Matrix.M22;

                roomCanvas.startPosition = currentPosition;
                // Change margins if outside view
                if (offset.X < 0 && scrollX <= 0)
                {
                    canvasOffset.Left -= offset.X * multX;
                }
                else if (offset.X > 0 && scrollX >= scrollViewer.ScrollableWidth)
                {
                    canvasOffset.Right += offset.X * multX;
                }
                if (offset.Y < 0 && scrollY <= 0)
                {
                    canvasOffset.Top -= offset.Y * multY;
                }
                else if (offset.Y > 0 && scrollY >= scrollViewer.ScrollableHeight)
                {
                    canvasOffset.Bottom += offset.Y * multY;
                }
                roomCanvas.Margin = canvasOffset;

                scrollViewer.ScrollToVerticalOffset(scrollY);
                scrollViewer.ScrollToHorizontalOffset(scrollX);
            }
        }
    }

    public partial class RoomCanvas : Canvas
    {
        // True when middle click is held, scrolling the canvas
        public bool isMoving;
        // Disallows movement from multiple elements
        public bool scrollHandled;
        // Start point when middle-click dragging the room canvas
        public Point startPosition;

        // Start position of object being dragged - pushed to opposite side of drag
        public Point dragObjectOrigin;

        // Resizing object by dragging edge horizontally, vertically, or diagonally.
        public bool leftDrag;
        public bool rightDrag;
        public bool topDrag;
        public bool bottomDrag;

        public RoomCanvas() : base()
        {
            ResetState();
        }

        /// <summary>
        /// Resets canvas state back to its initial state.
        /// </summary>
        public void ResetState()
        {
            Margin = new Thickness(0, 0, 0, 0);
            isMoving = false;
            scrollHandled = false;
            startPosition = default;
            leftDrag = false;
            rightDrag = false;
            topDrag = false;
            bottomDrag = false;
        }

    }
    public partial class LayerCanvas : Canvas
    {
        public UndertaleObject CurrentLayer { get; set; }
    }

    public class LayerDataTemplateSelector : DataTemplateSelector
    {
        public DataTemplate PathDataTemplate { get; set; }
        public DataTemplate InstancesDataTemplate { get; set; }
        public DataTemplate TilesDataTemplate { get; set; }
        public DataTemplate AssetsDataTemplate { get; set; }
        public DataTemplate BackgroundDataTemplate { get; set; }
        public DataTemplate EffectDataTemplate { get; set; }

        public override DataTemplate SelectTemplate(object item, DependencyObject container)
        {
            if (container is FrameworkElement && item != null && item is Layer)
            {
                switch ((item as Layer).LayerType)
                {
                    case LayerType.Path:
                    case LayerType.Path2:
                        return PathDataTemplate;
                    case LayerType.Instances:
                        return InstancesDataTemplate;
                    case LayerType.Tiles:
                        return TilesDataTemplate;
                    case LayerType.Assets:
                        return AssetsDataTemplate;
                    case LayerType.Background:
                        return BackgroundDataTemplate;
                    case LayerType.Effect:
                        return EffectDataTemplate;
                }
            }

            return null;
        }
    }

    public class BGColorConverter : IMultiValueConverter
    {
        private static readonly ColorConverter colorConv = new();

        public object Convert(object[] values, Type targetType, object parameter, CultureInfo culture)
        {
            if (values.Any(x => x is null || x == DependencyProperty.UnsetValue))
                return null;

            RoomEntryFlags flags = (RoomEntryFlags)values[1];
            bool isGMS2 = flags.HasFlag(RoomEntryFlags.IsGMS2) || flags.HasFlag(RoomEntryFlags.IsGM2024_13);

            (values[0] as GeometryDrawing).Brush = new SolidColorBrush(Colors.Black);
            BindingOperations.SetBinding((values[0] as GeometryDrawing).Brush, SolidColorBrush.ColorProperty, new Binding(isGMS2 ? "BGColorLayer.BackgroundData.Color" : "BackgroundColor")
            {
                Converter = colorConv,
                Mode = BindingMode.OneWay
            });

            return null;
        }

        public object[] ConvertBack(object value, Type[] targetTypes, object parameter, CultureInfo culture)
        {
            throw new NotSupportedException();
        }
    }

    public class MultiCollectionBinding : IMultiValueConverter
    {
        public object Convert(object[] values, Type targetType, object parameter, CultureInfo culture)
        {
            CompositeCollection collection = new();
            foreach (var v in values)
                if (v is IEnumerable)
                    collection.Add(new CollectionContainer() { Collection = (IEnumerable)v });
            return collection;
        }

        public object[] ConvertBack(object value, Type[] targetType, object parameter, CultureInfo culture)
        {
            throw new NotSupportedException();
        }
    }

    public class LayerItemsSourceConverter : IValueConverter
    {
        public object Convert(object value, Type targetType, object parameter, CultureInfo culture)
        {
            if (value is Layer layer)
            {
                return layer.LayerType switch
                {
                    // TODO: implement "LayerType.Effects"
                    LayerType.Assets => new CompositeCollection(3)
                                        {
                                          new CollectionContainer() { Collection = layer.AssetsData.LegacyTiles },
                                          new CollectionContainer() { Collection = layer.AssetsData.Sprites },
                                          new CollectionContainer() { Collection = layer.AssetsData.ParticleSystems }
                                        },
                    LayerType.Background => new List<Layer.LayerBackgroundData>() { layer.BackgroundData },
                    LayerType.Instances => layer.InstancesData.Instances,
                    LayerType.Tiles => new List<Layer.LayerTilesData>() { layer.TilesData },
                    _ => null
                };
            }
            else
                return null;
        }

        public object ConvertBack(object value, Type targetType, object parameter, CultureInfo culture)
        {
            throw new NotImplementedException();
        }
    }
    public class LayerZIndexConverter : IMultiValueConverter
    {
        internal UndertaleRoomEditor Owner { get; set; }
        public bool ProcessOnce
        {
            get => processOnce;
            set
            {
                processOnce = value;
                remainingCount = -1;
            }
        }

        private bool processOnce;
        private bool suspended;
        private int remainingCount = -1;
        private Layer selectedLayer;
        private int selectedLayerIndex = -1;

        public object Convert(object[] values, Type targetType, object parameter, CultureInfo culture)
        {
            if (values[0] is Layer layer && layer.ParentRoom is UndertaleRoom room)
            {
                int layerZIndex, layerIndex;
                if (layer == selectedLayer && selectedLayerIndex != -1)
                    layerIndex = selectedLayerIndex;
                else
                    layerIndex = room.Layers.IndexOf(layer);

                layerZIndex = room.Layers.Count - layerIndex - 1;

                if (ProcessOnce)
                {
                    if (remainingCount == -1 && room.Layers.Count > 1)
                        remainingCount = room.Layers.Count - 1;
                    else if (remainingCount == -1)
                        ProcessOnce = false;
                    else if (remainingCount > 0)
                    {
                        remainingCount--;

                        if (remainingCount == 0)
                        {
                            ProcessOnce = false;
                            remainingCount = -1;
                        }
                    }
                }
                else if (!suspended && room.Layers.Count > 1)
                {
                    if (!room.CheckLayersDepthOrder())
                    {
                        suspended = true;

                        selectedLayer = ReferenceEquals(Owner?.DataContext, room) ? Owner.RoomObjectsTree.SelectedItem as Layer : null;

                        if (selectedLayer is not null && room.Layers.Contains(selectedLayer))
                        {
                            Layer[] orderedLayers = room.Layers.OrderBy(l => l.LayerDepth).ToArray();
                            selectedLayerIndex = Array.IndexOf(orderedLayers, selectedLayer);
                            room.RearrangeLayers(new(selectedLayer, orderedLayers, selectedLayerIndex));
                            selectedLayerIndex = -1;
                        }

                        suspended = false;
                    }
                }

                return layerZIndex;
            }
            else
                return -1;
        }

        public object[] ConvertBack(object value, Type[] targetTypes, object parameter, CultureInfo culture)
        {
            throw new NotImplementedException();
        }
    }

    public class IsGMS2Converter : IValueConverter
    {
        public object Convert(object value, Type targetType, object parameter, CultureInfo culture)
        {
            string par = null;
            if (parameter is string)
                par = parameter as string;

            bool invert = par == "invert";
            bool isGMS2 = false;

            if (value is RoomEntryFlags flags)
            {
                if (par == "flags")
                {
                    MainWindow mainWindow = Application.Current.MainWindow as MainWindow;
                    if (mainWindow?.Data is UndertaleData data && data.IsGameMaker2())
                    {
                        if (data.IsVersionAtLeast(2024, 13))
                        {
                            if (!flags.HasFlag(RoomEntryFlags.IsGM2024_13))
                            {
                                try
                                {
                                    mainWindow.Dispatcher.BeginInvoke(() => mainWindow.ShowError("Room flags of GM 2024.13+ games must contain the \"IsGM2024_13\" flag, otherwise the game will crash when loading that room."));
                                }
                                catch (Exception ex)
                                {
                                    error_log.Report(nameof(IsGMS2Converter) + ": ", ex);
                                }
                            }

                            flags |= RoomEntryFlags.IsGM2024_13;
                        }
                        else
                        {
                            if (!flags.HasFlag(RoomEntryFlags.IsGMS2))
                            {
                                try
                                {
                                    mainWindow.Dispatcher.BeginInvoke(() => mainWindow.ShowError("Room flags of GMS 2+ games must contain the \"IsGMS2\" flag, otherwise the game will crash when loading that room."));
                                }
                                catch (Exception ex)
                                {
                                    error_log.Report(nameof(IsGMS2Converter) + ": ", ex);
                                }
                            }

                            flags |= RoomEntryFlags.IsGMS2;
                        }
                    }

                    return flags;
                }
                else
                {
                    isGMS2 = (flags.HasFlag(RoomEntryFlags.IsGMS2) || flags.HasFlag(RoomEntryFlags.IsGM2024_13)) ^ invert;
                }
            }
            else if (value is Visibility vis)
            {
                return vis == Visibility.Visible ? Visibility.Collapsed : Visibility.Visible;
            }

            return targetType.Name switch
            {
                "Boolean" => !isGMS2,
                "Object" => !isGMS2,
                "Visibility" => isGMS2 ? Visibility.Collapsed : Visibility.Visible,
                _ => null,
            };
        }
        public object ConvertBack(object value, Type targetType, object parameter, CultureInfo culture)
        {
            if (parameter is string par && par == "flags")
                return value;
            else
                throw new NotSupportedException();
        }
    }

    public class BGViewportConverter : IMultiValueConverter
    {
        public object Convert(object[] values, Type targetType, object parameter, CultureInfo culture)
        {
            Rectangle rect = values[0] as Rectangle;
            bool tiledV = (bool)values[1];
            bool tiledH = (bool)values[2];
            bool stretch = (bool)values[3];

            if (tiledV || tiledH)
                (rect.Fill as ImageBrush).TileMode = TileMode.Tile;
            else
                (rect.Fill as ImageBrush).TileMode = TileMode.None;

            TranslateTransform translateT = (rect.RenderTransform as TransformGroup).Children.FirstOrDefault(t => t is TranslateTransform) as TranslateTransform;

            UndertaleTexturePageItem texture = null;
            double offsetV = 0;
            double offsetH = 0;
            double roomWidth = 0;
            double roomHeight = 0;
            double xOffset = 0;
            double yOffset = 0;

            if (rect.DataContext is Background bg)
            {
                if (bg.BackgroundDefinition?.Texture is null)
                    return new Rect(0, 0, 0, 0);

                texture = bg.BackgroundDefinition.Texture;

                bg.UpdateStretch();
                offsetV = bg.YOffset * (1 / bg.CalcScaleY);
                offsetH = bg.XOffset * (1 / bg.CalcScaleX);
                xOffset = bg.XOffset;
                yOffset = bg.YOffset;
                roomWidth = System.Convert.ToDouble(bg.ParentRoom.Width);
                roomHeight = System.Convert.ToDouble(bg.ParentRoom.Height);
            }
            else if (rect.DataContext is Layer.LayerBackgroundData bgData)
            {
                if (bgData.Sprite is null)
                    return new Rect(0, 0, 0, 0);

                Layer bgLayer = bgData.ParentLayer;
                texture = bgLayer.BackgroundData.Sprite.Textures[0].Texture;

                bgData.UpdateScale();
                offsetV = bgLayer.YOffset * (1 / bgData.CalcScaleY);
                offsetH = bgLayer.XOffset * (1 / bgData.CalcScaleX);
                xOffset = bgLayer.XOffset;
                yOffset = bgLayer.YOffset;
                roomWidth = System.Convert.ToDouble(bgLayer.ParentRoom.Width);
                roomHeight = System.Convert.ToDouble(bgLayer.ParentRoom.Height);
            }
            else
                return new Rect(0, 0, 0, 0);

            if (texture is null)
                return new Rect(0, 0, 0, 0);

            if (tiledV)
            {
                if (!stretch)
                    rect.SetCurrentValue(Rectangle.HeightProperty, roomHeight);         // changing value without losing its binding
                else
                    rect.GetBindingExpression(Rectangle.HeightProperty).UpdateTarget(); // restoring value from its source

                translateT.SetCurrentValue(TranslateTransform.YProperty, (double)0);
            }
            else
            {
                if (!stretch)
                    rect.GetBindingExpression(Rectangle.HeightProperty).UpdateTarget();
                else
                    rect.SetCurrentValue(Rectangle.HeightProperty, texture.SourceHeight - offsetV);

                BindingOperations.GetBindingExpression(translateT, TranslateTransform.YProperty).UpdateTarget();
            }

            if (tiledH)
            {
                if (!stretch)
                    rect.SetCurrentValue(Rectangle.WidthProperty, roomWidth);
                else
                    rect.GetBindingExpression(Rectangle.WidthProperty).UpdateTarget();

                translateT.SetCurrentValue(TranslateTransform.XProperty, (double)0);
            }
            else
            {
                if (!stretch)
                    rect.GetBindingExpression(Rectangle.WidthProperty).UpdateTarget();
                else
                    rect.SetCurrentValue(Rectangle.WidthProperty, texture.SourceWidth - offsetH);

                BindingOperations.GetBindingExpression(translateT, TranslateTransform.XProperty).UpdateTarget();
            }

            return new Rect(tiledH ? (stretch ? offsetH : xOffset) : 0,
                            tiledV ? (stretch ? offsetV : yOffset) : 0,
                            texture.SourceWidth, texture.SourceHeight);
        }

        public object[] ConvertBack(object value, Type[] targetTypes, object parameter, CultureInfo culture)
        {
            throw new NotImplementedException();
        }
    }

    [ValueConversion(typeof(LayerType), typeof(Visibility))]
    public class LayerTypeConverter : IValueConverter
    {
        public object Convert(object value, Type targetType, object parameter, CultureInfo culture)
        {
            bool includeBGLayer = parameter is string par && par == "Canvas";
            return value is LayerType.Instances || (includeBGLayer && value is LayerType.Background) ? Visibility.Collapsed : Visibility.Visible;
        }

        public object ConvertBack(object value, Type targetType, object parameter, CultureInfo culture)
        {
            throw new NotImplementedException();
        }
    }

    [ValueConversion(typeof(RoomEntryFlags), typeof(string))]
    public class GridSizeGroupConverter : IValueConverter
    {
        public object Convert(object value, Type targetType, object parameter, CultureInfo culture)
        {
            bool invert = false;
            if (parameter is string par)
                invert = par == "invert";

            bool res = value switch
            {
                RoomEntryFlags flags => !(flags.HasFlag(RoomEntryFlags.IsGMS2) || flags.HasFlag(RoomEntryFlags.IsGM2024_13)),
                LayerType type => type is not LayerType.Instances,
                _ => false
            };
            return (res ^ invert) ? "s22" : "s00";
        }

        public object ConvertBack(object value, Type targetType, object parameter, CultureInfo culture)
        {
            throw new NotImplementedException();
        }
    }

    [ValueConversion(typeof(ContentControl), typeof(GridLength))]
    public class GridColumnSizeConverter : IMultiValueConverter
    {
        public object Convert(object[] values, Type targetType, object parameter, CultureInfo culture)
        {
            if (values[0] is ContentControl cont)
            {
                cont.UpdateLayout(); // calculate content elements size

                DependencyObject obj = VisualTreeHelper.GetChild(cont, 0);
                if (obj is not null && VisualTreeHelper.GetChild(obj, 0) is Grid childGrid)
                {
                    double columnMaxWidth = (cont.Parent as Grid).Children.Cast<FrameworkElement>()
                                                                          .Where(x => x is TextBlock && Grid.GetColumn(x) == 0)
                                                                          .Select(x => x.DesiredSize.Width)
                                                                          .Max();
                    double childColumnWidth = childGrid.ColumnDefinitions[0].ActualWidth;
                    if (childColumnWidth < columnMaxWidth)
                    {
                        childGrid.ColumnDefinitions[0].Width = new GridLength(columnMaxWidth);

                        return new GridLength(columnMaxWidth);
                    }
                    else
                        return new GridLength(childColumnWidth);
                }
            }

            return GridLength.Auto;
        }

        public object[] ConvertBack(object value, Type[] targetTypes, object parameter, CultureInfo culture)
        {
            throw new NotImplementedException();
        }
    }

    [ValueConversion(typeof(uint), typeof(double))]
    public class ColorToOpacityConverter : IValueConverter
    {
        public object Convert(object value, Type targetType, object parameter, CultureInfo culture)
        {
            return ((uint)value >> 24) / 255.0;
        }

        public object ConvertBack(object value, Type targetType, object parameter, CultureInfo culture)
        {
            throw new NotImplementedException();
        }
    }

    public class TileLayerTemplateSelector : DataTemplateSelector
    {
        public static byte ForcedMode { get; set; }
        public override DataTemplate SelectTemplate(object item, DependencyObject container)
        {
            Layer.LayerTilesData tilesData = item as Layer.LayerTilesData;

            string name = use_image(tilesData) ? "TileLayerImage" : "TileLayerRectangles";
            return (DataTemplate)(container as FrameworkElement).FindResource(name + "Template");
        }

        internal static bool use_image(Layer.LayerTilesData tilesData)
        {
            if (ForcedMode != 0)
                return ForcedMode == 1;
            return tilesData?.TileData != null;
        }
    }

    public class TileRectangle
    {
        public ImageSource ImageSrc { get; set; }
        public uint X { get; set; }
        public uint Y { get; set; }
        public uint Width { get; set; }
        public uint Height { get; set; }
        public double ScaleX { get; set; }
        public double ScaleY { get; set; }
        public double Angle { get; set; }

        public TileRectangle(ImageSource imageSrc, uint x, uint y, uint width, uint height, double scaleX, double scaleY, double angle)
        {
            ImageSrc = imageSrc;
            X = x;
            Y = y;
            Width = width;
            Height = height;
            ScaleX = scaleX;
            ScaleY = scaleY;
            Angle = angle;
        }
    }
    public class TileRectanglesConverter : IMultiValueConverter
    {
        [DllImport("gdi32.dll", EntryPoint = "DeleteObject")]
        [return: MarshalAs(UnmanagedType.Bool)]
        private static extern bool DeleteObject([In] IntPtr hObject);

        public static ConcurrentDictionary<Tuple<string, uint>, ImageSource> TileCache { get; set; } = new();
        private static CachedTileDataLoader loader = new();

        public object Convert(object[] values, Type targetType, object parameter, CultureInfo culture)
            => convert(values, false, null);

        internal object convert(object[] values, bool warming, UndertaleData data)
        {
            if (values[0] is Layer.LayerTilesData tilesData)
            {
                UndertaleBackground tilesBG = tilesData.Background;

                if (tilesBG is null)
                    return null;
                if (tilesBG.Texture is null)
                    return null;

                if (!warming && NativeRoomTextureReuse.get_warm_layer(tilesData, false) is TileRectangle[] warmed)
                    return warmed;

                if ((loader.convert(new object[] { tilesData }, "cache", warming, data) as string) == "Error")
                    return null;

                try
                {
                    HashSet<uint> usedIDs = new();
                    List<Tuple<uint, uint, uint>> tileList = new();
                    for (uint y = 0; y < tilesData.TilesY; y++)
                        for (uint x = 0; x < tilesData.TilesX; x++)
                        {
                            uint tileID = tilesData.TileData[y][x];
                            if (tileID != 0)
                                tileList.Add(new(tileID, x, y));

                            usedIDs.Add(tileID & 0x0FFFFFFF); // removed tile flag
                        }

                    // convert Bitmaps to ImageSources (only used IDs)
                    _ = Parallel.ForEach(usedIDs, (id) =>
                    {
                        Tuple<string, uint> tileKey = new(tilesBG.Texture.Name.Content, id);

                        IntPtr bmpPtr = CachedTileDataLoader.TileCache[tileKey].GetHbitmap();
                        ImageSource spriteSrc = System.Windows.Interop.Imaging.CreateBitmapSourceFromHBitmap(bmpPtr, IntPtr.Zero, Int32Rect.Empty, BitmapSizeOptions.FromEmptyOptions());
                        DeleteObject(bmpPtr);
                        spriteSrc.Freeze(); // allow UI thread access

                        TileCache.TryAdd(tileKey, spriteSrc);
                    });

                    var tileArr = new TileRectangle[tileList.Count];
                    uint w = tilesBG.GMS2TileWidth;
                    uint h = tilesBG.GMS2TileHeight;
                    uint maxID = tilesData.Background.GMS2TileIds.Select(x => x.ID).Max();
                    _ = Parallel.For(0, tileList.Count, (i) =>
                    {
                        var tile = tileList[i];
                        uint id = tile.Item1;
                        uint realID;
                        double scaleX = 1;
                        double scaleY = 1;
                        double angle = 0;

                        if (id > maxID)
                        {
                            realID = id & 0x0FFFFFFF; // remove tile flag
                            if (realID > maxID)
                            {
                                Debug.WriteLine("Tileset \"" + tilesData.Background.Name.Content + "\" doesn't contain tile ID " + realID);
                                return;
                            }

                            switch (id >> 28)
                            {
                                case 1:
                                    scaleX = -1;
                                    break;
                                case 2:
                                    scaleY = -1;
                                    break;
                                case 3:
                                    scaleX = scaleY = -1;
                                    break;
                                case 4:
                                    angle = 90;
                                    break;
                                case 5:
                                    angle = 270;
                                    scaleY = -1;
                                    break;
                                case 6:
                                    angle = 90;
                                    scaleY = -1;
                                    break;
                                case 7:
                                    angle = 270;
                                    break;

                                default:
                                    Debug.WriteLine("Tile of " + tilesData.ParentLayer.LayerName + " located at (" + tile.Item2 + ", " + tile.Item3 + ") has unknown flag.");
                                    break;
                            }
                        }
                        else
                            realID = id;

                        tileArr[i] = new(TileCache[new(tilesBG.Texture.Name.Content, realID)], tile.Item2 * w, tile.Item3 * h, w, h, scaleX, scaleY, angle);
                    });

                    return tileArr;
                }
                catch (Exception ex)
                {
                    if (warming)
                    {
                        Debug.WriteLine(ex);
                        return null;
                    }
                    error_log.Report(nameof(TileRectanglesConverter) + ": ", ex);
                    Window mainWindow = Application.Current?.MainWindow;
                    try
                    {
                        mainWindow.Dispatcher.BeginInvoke(() => mainWindow.ShowError($"An error occurred while generating \"Rectangles\" for tile layer {tilesData.ParentLayer.LayerName}.\n\n{ex}"));
                    }
                    catch (Exception reportingError)
                    {
                        error_log.Report(nameof(TileRectanglesConverter) + ": ", reportingError);
                    }
                    return null;
                }
            }
            else
                return null;
        }

        public object[] ConvertBack(object value, Type[] targetTypes, object parameter, CultureInfo culture)
        {
            throw new NotImplementedException();
        }
    }

    public class ParentGridHeightConverter : IValueConverter
    {
        public object Convert(object value, Type targetType, object parameter, CultureInfo culture)
        {
            if (value is double h)
                return h - 22; // "TabController" has predefined height
            else
                return 0;
        }

        public object ConvertBack(object value, Type targetType, object parameter, CultureInfo culture)
        {
            throw new NotImplementedException();
        }
    }

    public class ParticleSystemRectConverter : IValueConverter
    {
        private Dictionary<UndertaleParticleSystem, Rect> partSystemsDict = new();

        public void Initialize(IEnumerable<UndertaleParticleSystem> particleSystems)
        {
            partSystemsDict = new();

            foreach (var partSys in particleSystems)
            {
                if (partSys is null)
                    continue;

                _ = AddNewSystem(partSys);
            }
        }
        public void ClearDict() => partSystemsDict.Clear();

        private Rect AddNewSystem(UndertaleParticleSystem partSys)
        {
            Rect rect;
            if (partSys.Emitters.Count == 0)
            {
                partSystemsDict[partSys] = rect;
                return rect;
            }

            rect = new();
            var emitters = partSys.Emitters.Select(x => x.Resource);

            float minX = emitters.Select(x => x.RegionX).Min();
            float maxX = emitters.Select(x => x.RegionX + x.RegionWidth).Max();
            rect.Width = Math.Abs(minX - maxX);

            float minY = emitters.Select(x => x.RegionY).Min();
            float maxY = emitters.Select(x => x.RegionY + x.RegionHeight).Max();
            rect.Height = Math.Abs(minY - maxY);

            rect.X = emitters.Select(x => x.RegionX - x.RegionWidth * 0.5f).Min();
            rect.Y = emitters.Select(x => x.RegionY - x.RegionHeight * 0.5f).Min();

            partSystemsDict[partSys] = rect;

            return rect;
        }

        public object Convert(object value, Type targetType, object parameter, CultureInfo culture)
        {
            if (value is not UndertaleParticleSystem partSys)
                return 0;
            if ((partSys.Emitters?.Count ?? 0) == 0)
                return 0;
            if (parameter is not string mode)
                return 0;

            if (!partSystemsDict.TryGetValue(partSys, out Rect sysRect))
                sysRect = AddNewSystem(partSys);

            return mode switch
            {
                "width" => sysRect.Width,
                "height" => sysRect.Height,
                "x" => sysRect.X + 8,
                "y" => sysRect.Y + 8,
                _ => 0
            };
        }

        public object ConvertBack(object value, Type targetType, object parameter, CultureInfo culture)
        {
            throw new NotImplementedException();
        }
    }
}

#pragma warning restore CA1416 // Validate platform compatibility
