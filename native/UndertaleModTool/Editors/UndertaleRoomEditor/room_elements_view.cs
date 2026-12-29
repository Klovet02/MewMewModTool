using System;
using System.Collections;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.Collections.Specialized;
using System.Globalization;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Data;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Threading;
using UndertaleModLib;
using UndertaleModLib.Models;

namespace UndertaleModTool;

internal sealed class GameMakerRoomElementsView : IDisposable
{
    private sealed class ThumbnailConverter : IValueConverter
    {
        public object Convert(object value, Type targetType, object parameter, CultureInfo culture)
        {
            if (value is not UndertaleSprite sprite)
                return null;
            return sprite_preview.thumbnail_cached(sprite) ??
                sprite_preview.get_thumbnail(sprite);
        }

        public object ConvertBack(object value, Type targetType, object parameter, CultureInfo culture) =>
            Binding.DoNothing;
    }

    private sealed class GroupSelectionConverter : IMultiValueConverter
    {
        public object Convert(object[] values, Type targetType, object parameter, CultureInfo culture) =>
            values.Length == 2 && values[0] is UndertaleRoom.GameObject instance &&
            values[1] is UndertaleRoom.GameObject[] selection && selection.Length > 1 &&
            selection.Any(item => ReferenceEquals(item, instance));

        public object[] ConvertBack(object value, Type[] targetTypes, object parameter, CultureInfo culture) =>
            throw new NotSupportedException();
    }

    internal UndertaleRoomEditor Editor { get; }
    private readonly UndertaleRoomEditor editor;
    private readonly TreeView roomTree;
    private readonly TreeViewItem layerRoot;
    private readonly Dictionary<ColumnDefinition, (GridLength Width, double MinWidth)> compactColumns = new();
    private readonly HashSet<TreeViewItem> bringIntoViewRoots = new();
    private readonly Dictionary<ItemsPresenter, object> hiddenPresenters = new();
    private readonly Dictionary<ToggleButton, object> hiddenExpanders = new();
    private readonly RequestBringIntoViewEventHandler bringIntoViewHandler;
    private UndertaleRoom viewsRoom;
    private bool redirectingBringIntoView;
    private bool hideQueued;
    private readonly ListBox elements;
    private readonly TextBox search;
    private readonly TextBlock count;
    private readonly TextBlock layerName;
    private readonly TextBlock sectionTitle;
    private readonly ObservableCollection<object> rows = new();
    private readonly List<INotifyCollectionChanged> observedCollections = new();
    private UndertaleRoom currentRoom;
    private UndertaleRoom.Layer currentLayer;
    private bool updating;
    private bool selecting;
    private bool refreshQueued;
    private bool disposed;
    internal Grid Layout { get; }
    internal TextBlock SectionTitle => sectionTitle;

    internal GameMakerRoomElementsView(UndertaleRoomEditor roomEditor)
    {
        Editor = editor = roomEditor;
        roomTree = editor.RoomObjectsTree;
        layerRoot = editor.LayerItems;
        bringIntoViewHandler = on_tree_bring_into_view;
        elements = new ListBox
        {
            HorizontalContentAlignment = HorizontalAlignment.Stretch,
            Margin = new Thickness(3, 2, 3, 3)
        };
        foreach (CommandBinding binding in editor.CommandBindings)
            elements.CommandBindings.Add(binding);
        foreach (KeyBinding binding in editor.InputBindings.OfType<KeyBinding>())
            elements.InputBindings.Add(new KeyBinding(binding.Command, (KeyGesture)binding.Gesture));
        VirtualizingPanel.SetIsVirtualizing(elements, true);
        VirtualizingPanel.SetVirtualizationMode(elements, VirtualizationMode.Recycling);
        ScrollViewer.SetCanContentScroll(elements, true);
        GitCollaborationWindow.ThemeListBox(elements);
        var elementItemStyle = new Style(typeof(ListBoxItem), elements.ItemContainerStyle);
        var elementSelected = new Trigger { Property = ListBoxItem.IsSelectedProperty, Value = true };
        elementSelected.Setters.Add(new Setter(Control.BackgroundProperty,
            new DynamicResourceExtension(SystemColors.InactiveSelectionHighlightBrushKey)));
        elementSelected.Setters.Add(new Setter(Control.ForegroundProperty,
            new DynamicResourceExtension(SystemColors.ControlTextBrushKey)));
        elementItemStyle.Triggers.Add(elementSelected);
        var groupBinding = new MultiBinding { Converter = new GroupSelectionConverter(), Mode = BindingMode.OneWay };
        groupBinding.Bindings.Add(new Binding(nameof(FrameworkElement.DataContext)) { RelativeSource = RelativeSource.Self });
        groupBinding.Bindings.Add(new Binding { Source = editor, Path = new PropertyPath("(0)", UndertaleRoomEditor.GroupSelectionSnapshotProperty) });
        var groupSelected = new DataTrigger { Binding = groupBinding, Value = true };
        groupSelected.Setters.Add(new Setter(Control.BackgroundProperty,
            new DynamicResourceExtension(SystemColors.InactiveSelectionHighlightBrushKey)));
        groupSelected.Setters.Add(new Setter(Control.ForegroundProperty,
            new DynamicResourceExtension(SystemColors.ControlTextBrushKey)));
        elementItemStyle.Triggers.Add(groupSelected);
        elements.ItemContainerStyle = elementItemStyle;

        foreach (DictionaryEntry entry in roomTree.Resources)
            if (entry.Key is DataTemplateKey && entry.Value is DataTemplate)
                elements.Resources[entry.Key] = entry.Value;
        elements.Resources[new DataTemplateKey(typeof(UndertaleRoom.GameObject))] =
            create_instance_template();

        elements.ItemsSource = rows;
        search = new TextBoxDark { Margin = new Thickness(3, 3, 3, 2) };
        asset_browser_ui.ApplyGameMakerSearchBox(search, "Search...");
        search.ToolTip = "Search elements in the selected layer";
        search.TextChanged += search_changed;

        count = new TextBlock { Margin = new Thickness(4, 2, 4, 2) };
        count.SetResourceReference(TextBlock.ForegroundProperty, SystemColors.ControlTextBrushKey);

        Layout = new Grid();
        Layout.SetResourceReference(Panel.BackgroundProperty, SystemColors.WindowBrushKey);
        Layout.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        Layout.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        Layout.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });
        Layout.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        var title = sectionTitle = new TextBlock
        {
            Text = "Elements",
            FontWeight = FontWeights.SemiBold,
            Margin = new Thickness(6, 7, 6, 4)
        };
        title.SetResourceReference(TextBlock.ForegroundProperty, SystemColors.ControlTextBrushKey);
        var header = new Grid();
        header.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        header.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        layerName = new TextBlock
        {
            Margin = new Thickness(6, 7, 6, 4),
            VerticalAlignment = VerticalAlignment.Center,
            TextAlignment = TextAlignment.Right,
            TextTrimming = TextTrimming.CharacterEllipsis
        };
        layerName.SetResourceReference(TextBlock.ForegroundProperty, SystemColors.ControlTextBrushKey);
        layerName.SetBinding(TextBlock.TextProperty, new Binding("LayerName.Content")
        {
            Mode = BindingMode.OneWay,
            FallbackValue = string.Empty,
            TargetNullValue = string.Empty
        });
        layerName.SetBinding(FrameworkElement.ToolTipProperty, new Binding(nameof(TextBlock.Text))
        {
            Source = layerName
        });
        Grid.SetColumn(layerName, 1);
        header.Children.Add(title);
        header.Children.Add(layerName);
        Grid.SetRow(header, 0);
        Grid.SetRow(search, 1);
        Grid.SetRow(elements, 2);
        Grid.SetRow(count, 3);
        Layout.Children.Add(header);
        Layout.Children.Add(search);
        Layout.Children.Add(elements);
        Layout.Children.Add(count);

        roomTree.SelectedItemChanged += native_selection_changed;
        editor.DataContextChanged += room_changed;
        elements.SelectionChanged += element_selected;
        elements.KeyDown += on_element_key_down;
        elements.MouseDoubleClick += on_element_double_click;
        roomTree.AddHandler(TreeViewItem.ExpandedEvent, (RoutedEventHandler)on_layer_expanded, true);
        layerRoot.ItemContainerGenerator.StatusChanged += on_layer_containers_changed;
        refresh();
    }

    internal void set_embedded(bool embedded)
    {
        sectionTitle.Text = embedded && currentLayer?.InstancesData != null ? "Instances" : "Elements";
        Layout.RowDefinitions[0].Height = embedded ? new GridLength(0) : GridLength.Auto;
    }

    private static DataTemplate create_instance_template()
    {
        var template = new DataTemplate(typeof(UndertaleRoom.GameObject));
        var panel = new FrameworkElementFactory(typeof(StackPanel));
        panel.SetValue(StackPanel.OrientationProperty, Orientation.Horizontal);
        panel.SetValue(FrameworkElement.VerticalAlignmentProperty, VerticalAlignment.Center);

        var icon = new FrameworkElementFactory(typeof(Image));
        icon.SetValue(FrameworkElement.WidthProperty, 18d);
        icon.SetValue(FrameworkElement.HeightProperty, 18d);
        icon.SetValue(FrameworkElement.MarginProperty, new Thickness(2, 0, 6, 0));
        icon.SetValue(Image.StretchProperty, Stretch.Uniform);
        icon.SetValue(RenderOptions.BitmapScalingModeProperty, BitmapScalingMode.NearestNeighbor);
        icon.SetBinding(Image.SourceProperty,
            new Binding("ObjectDefinition.Sprite") { Converter = new ThumbnailConverter() });
        panel.AppendChild(icon);

        var label = new FrameworkElementFactory(typeof(TextBlock));
        label.SetValue(TextBlock.TextTrimmingProperty, TextTrimming.CharacterEllipsis);
        label.SetValue(FrameworkElement.VerticalAlignmentProperty, VerticalAlignment.Center);
        var text = new MultiBinding { StringFormat = "{0} [{1}]" };
        text.Bindings.Add(new Binding("ObjectDefinition.Name.Content") { TargetNullValue = "?" });
        text.Bindings.Add(new Binding("InstanceID"));
        label.SetBinding(TextBlock.TextProperty, text);
        panel.AppendChild(label);
        template.VisualTree = panel;
        return template;
    }

    private void observe(IEnumerable collection)
    {
        if (collection == null)
            return;
        foreach (object item in collection)
            rows.Add(item);
        if (collection is INotifyCollectionChanged changes)
        {
            changes.CollectionChanged += source_changed;
            observedCollections.Add(changes);
        }
    }

    private void clear_sources()
    {
        foreach (INotifyCollectionChanged collection in observedCollections)
            collection.CollectionChanged -= source_changed;
        observedCollections.Clear();
    }

    private void populate(UndertaleRoom.Layer layer)
    {
        clear_sources();
        rows.Clear();
        foreach (var source in RoomElementRows.sources(layer))
            observe(source);
        apply_filter();
    }

    private void source_changed(object sender, NotifyCollectionChangedEventArgs e)
    {
        if (refreshQueued || disposed)
            return;
        refreshQueued = true;
        editor.Dispatcher.BeginInvoke(new Action(() =>
        {
            refreshQueued = false;
            if (disposed)
                return;
            updating = true;
            try
            {
                populate(currentLayer);
                sync_native_selection();
            }
            finally
            {
                updating = false;
            }
        }), DispatcherPriority.Background);
    }

    private void apply_filter()
    {
        var view = CollectionViewSource.GetDefaultView(rows);
        if (view == null)
            return;
        string query = search.Text.Trim();
        view.Filter = string.IsNullOrEmpty(query) ? null :
            item => RoomElementRows.matches(item, query);
        count.Text = view.Cast<object>().Count().ToString(CultureInfo.InvariantCulture) +
            " / " + rows.Count.ToString(CultureInfo.InvariantCulture);
    }

    private void search_changed(object sender, TextChangedEventArgs e)
    {
        updating = true;
        try
        {
            apply_filter();
            sync_native_selection();
        }
        finally
        {
            updating = false;
        }
    }

    internal void refresh()
    {
        if (disposed)
            return;
        UndertaleRoom room = editor.DataContext as UndertaleRoom;
        object selected = roomTree.SelectedItem;
        UndertaleRoom.Layer layer = RoomLayerSelection.find_owner(room, selected);
        if (layer == null && !Settings.Instance.gm_embedded_elements)
            layer = ReferenceEquals(room, currentRoom) && currentLayer != null &&
                room?.Layers?.Contains(currentLayer) == true ?
                currentLayer : room?.Layers?.FirstOrDefault();
        updating = true;
        try
        {
            if (!ReferenceEquals(room, currentRoom) || !ReferenceEquals(layer, currentLayer))
            {
                currentRoom = room;
                currentLayer = layer;
                layerName.DataContext = layer;
                populate(layer);
            }
            set_embedded(Settings.Instance.gm_embedded_elements);
            sync_native_selection();
        }
        finally
        {
            updating = false;
        }
        queue_hide_native_children();
    }

    private void sync_native_selection()
    {
        object selection = roomTree.SelectedItem;
        if (selection is UndertaleRoom.Layer || selection == null || !elements.Items.Contains(selection))
        {
            if (!selecting)
                elements.SelectedItem = null;
        }
        else
        {
            bool changed = !ReferenceEquals(elements.SelectedItem, selection);
            elements.SelectedItem = selection;
            if (changed)
                elements.ScrollIntoView(selection);
        }
    }

    private void native_selection_changed(object sender, RoutedPropertyChangedEventArgs<object> e)
    {
        if (!selecting)
            refresh();
    }

    private void room_changed(object sender, DependencyPropertyChangedEventArgs e) => refresh();
    private void element_selected(object sender, SelectionChangedEventArgs e)
    {
        if (disposed || updating || elements.SelectedItem is not UndertaleObject element)
            return;
        selecting = true;
        try
        {
            editor.select_room_element(element);
        }
        finally
        {
            selecting = false;
        }
        queue_hide_native_children();
    }

    private void on_element_double_click(object sender, MouseButtonEventArgs e)
    {
        if (!disposed && e.ChangedButton == MouseButton.Left && elements.SelectedItem is UndertaleRoom.GameObject instance && instance.ObjectDefinition != null)
        {
            editor.show_object_definition(instance);
            e.Handled = true;
        }
    }

    private void on_element_key_down(object sender, KeyEventArgs e)
    {
        if (disposed || updating || e.Handled || editor.handle_elements_group_key(e) || e.Key != Key.Delete ||
            elements.SelectedItem is not UndertaleObject element || currentLayer == null ||
            editor.DataContext is not UndertaleRoom room || !ReferenceEquals(room, currentRoom) ||
            !ReferenceEquals(RoomLayerSelection.find_owner(room, element), currentLayer))
            return;
        try
        {
            editor.DeleteItem(element);
            refresh();
            e.Handled = true;
        }
        catch (Exception ex)
        {
            error_log.Report(nameof(on_element_key_down) + ": ", ex);
        }
    }

    private void on_layer_containers_changed(object sender, EventArgs e) => queue_hide_native_children();
    private void on_layer_expanded(object sender, RoutedEventArgs e)
    {
        queue_hide_native_children();
    }

    private static ItemsPresenter find_items_presenter(DependencyObject item)
    {
        if (item is ItemsPresenter presenter)
            return presenter;
        int childCount;
        try
        {
            childCount = VisualTreeHelper.GetChildrenCount(item);
        }
        catch
        {
            return null;
        }
        for (int i = 0; i < childCount; i++)
        {
            ItemsPresenter found = find_items_presenter(VisualTreeHelper.GetChild(item, i));
            if (found != null)
                return found;
        }
        return null;
    }

    private void queue_hide_native_children()
    {
        if (disposed || hideQueued || layerRoot == null)
            return;
        hideQueued = true;
        editor.Dispatcher.BeginInvoke(new Action(() =>
        {
            hideQueued = false;
            if (disposed)
                return;
            if (currentRoom == null || !(currentRoom.Flags.HasFlag(UndertaleRoom.RoomEntryFlags.IsGMS2) ||
                currentRoom.Flags.HasFlag(UndertaleRoom.RoomEntryFlags.IsGM2024_13)))
            {
                restore_native_tree_layout();
                viewsRoom = null;
                return;
            }
            if (!ReferenceEquals(viewsRoom, currentRoom))
            {
                restore_native_tree_layout();
                viewsRoom = currentRoom;
            }
            compact_native_tree(roomTree, true);
            foreach (UndertaleRoom.Layer layer in currentRoom.Layers)
            {
                if (layerRoot.ItemContainerGenerator.ContainerFromItem(layer) is not TreeViewItem item)
                    continue;
                item.ApplyTemplate();
                if (item.Template?.FindName("Expander", item) is ToggleButton expander)
                {
                    if (!hiddenExpanders.ContainsKey(expander))
                        hiddenExpanders[expander] = expander.ReadLocalValue(UIElement.VisibilityProperty);
                    expander.SetCurrentValue(UIElement.VisibilityProperty, Visibility.Collapsed);
                }
                ItemsPresenter presenter = find_items_presenter(item);
                if (presenter == null)
                    continue;
                if (!hiddenPresenters.ContainsKey(presenter))
                    hiddenPresenters[presenter] = presenter.ReadLocalValue(FrameworkElement.MaxHeightProperty);
                presenter.SetCurrentValue(FrameworkElement.MaxHeightProperty, 0d);
            }
        }), DispatcherPriority.Loaded);
    }

    private void compact_native_tree(ItemsControl parent, bool root = false)
    {
        for (int i = 0; i < parent.Items.Count; i++)
        {
            if (parent.ItemContainerGenerator.ContainerFromIndex(i) is not TreeViewItem item)
                continue;
            if (root && bringIntoViewRoots.Add(item))
                item.AddHandler(FrameworkElement.RequestBringIntoViewEvent, bringIntoViewHandler, true);
            item.ApplyTemplate();
            bool isLayer = item.DataContext is UndertaleRoom.Layer;
            if (item.Template?.FindName("Expander", item) is ToggleButton expander &&
                VisualTreeHelper.GetParent(expander) is Grid grid && Grid.GetColumn(expander) == 0 &&
                grid.ColumnDefinitions.Count >= 2)
            {
                ColumnDefinition column = grid.ColumnDefinitions[0];
                if (!compactColumns.ContainsKey(column))
                    compactColumns[column] = (column.Width, column.MinWidth);
                double width = isLayer ? 0d : 12d;
                if (column.MinWidth != 0d)
                    column.SetCurrentValue(ColumnDefinition.MinWidthProperty, 0d);
                var length = new GridLength(width);
                if (column.Width != length)
                    column.SetCurrentValue(ColumnDefinition.WidthProperty, length);
            }
            if (!isLayer && item.IsExpanded)
                compact_native_tree(item);
        }
    }

    private void on_tree_bring_into_view(object sender, RequestBringIntoViewEventArgs e)
    {
        if (disposed || redirectingBringIntoView || e.Handled || e.TargetObject is not FrameworkElement target)
            return;
        var viewport = UndertaleModTool.MainWindow.FindVisualChildren<ScrollContentPresenter>(roomTree).FirstOrDefault();
        if (viewport == null || viewport.ActualWidth <= 2d)
            return;
        Rect rect = e.TargetRect;
        if (rect.IsEmpty)
            rect = new Rect(new Point(), target.RenderSize);
        Point visiblePoint;
        try
        {
            visiblePoint = viewport.TranslatePoint(new Point(1d, 0d), target);
        }
        catch (InvalidOperationException)
        {
            return;
        }
        if (double.IsNaN(visiblePoint.X) || double.IsInfinity(visiblePoint.X))
            return;
        rect.X = visiblePoint.X;
        rect.Width = 1d;
        redirectingBringIntoView = true;
        try
        {
            e.Handled = true;
            target.BringIntoView(rect);
        }
        finally
        {
            redirectingBringIntoView = false;
        }
    }

    private void restore_native_tree_layout()
    {
        foreach (TreeViewItem item in bringIntoViewRoots)
            item.RemoveHandler(FrameworkElement.RequestBringIntoViewEvent, bringIntoViewHandler);
        bringIntoViewRoots.Clear();
        foreach (var entry in compactColumns)
        {
            entry.Key.SetCurrentValue(ColumnDefinition.WidthProperty, entry.Value.Width);
            entry.Key.SetCurrentValue(ColumnDefinition.MinWidthProperty, entry.Value.MinWidth);
        }
        compactColumns.Clear();
        foreach (var entry in hiddenPresenters)
        {
            if (entry.Value == DependencyProperty.UnsetValue)
                entry.Key.ClearValue(FrameworkElement.MaxHeightProperty);
            else if (entry.Value is double height)
                entry.Key.SetCurrentValue(FrameworkElement.MaxHeightProperty, height);
        }
        hiddenPresenters.Clear();
        foreach (var entry in hiddenExpanders)
        {
            if (entry.Value == DependencyProperty.UnsetValue)
                entry.Key.ClearValue(UIElement.VisibilityProperty);
            else if (entry.Value is Visibility value)
                entry.Key.SetCurrentValue(UIElement.VisibilityProperty, value);
        }
        hiddenExpanders.Clear();
    }

    public void Dispose()
    {
        if (disposed)
            return;
        disposed = true;
        roomTree.SelectedItemChanged -= native_selection_changed;
        editor.DataContextChanged -= room_changed;
        elements.SelectionChanged -= element_selected;
        elements.KeyDown -= on_element_key_down;
        elements.MouseDoubleClick -= on_element_double_click;
        search.TextChanged -= search_changed;
        roomTree.RemoveHandler(TreeViewItem.ExpandedEvent, (RoutedEventHandler)on_layer_expanded);
        layerRoot.ItemContainerGenerator.StatusChanged -= on_layer_containers_changed;
        restore_native_tree_layout();
        clear_sources();
        elements.ItemsSource = null;
        layerName.DataContext = null;
        rows.Clear();
    }
}
