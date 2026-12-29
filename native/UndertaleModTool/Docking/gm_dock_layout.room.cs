using System;
using System.ComponentModel;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Data;
using System.Windows.Input;
using System.Windows.Threading;
using UndertaleModLib.Models;

namespace UndertaleModTool;

internal sealed partial class gm_dock_layout
{
    private UndertaleRoomEditor room_editor;
    private Grid room_host;
    private Panel room_tree_parent, room_properties_parent;
    private int room_tree_index, room_properties_index;
    private Thickness room_tree_margin, room_properties_margin;
    private RowDefinition room_top_row;
    private GridLength room_top_height;
    private double room_top_min;
    private Grid room_details;
    private Expander room_properties, room_metadata_slot, room_elements_slot;
    private UIElement room_asset_body;
    private DependencyPropertyDescriptor room_content_descriptor;
    private EventHandler room_content_changed;
    private object room_metadata_selection;
    private bool room_metadata_from_asset, room_showing_metadata, room_updating_details;
    private bool room_layer_expanded = true, room_instance_expanded, room_metadata_expanded;
    private bool room_in_pinned;

    internal void activate_room_inspector(UndertaleRoomEditor editor)
    {
        if (ReferenceEquals(room_editor, editor))
            return;
        restore_room_inspector();
        if (!attached || editor == null || editor.Content is not Grid root ||
            editor.RoomObjectsTree.Parent is not Panel treeParent || editor.ObjectEditor.Parent is not Panel propertiesParent)
        {
            if (attached)
                refresh_inspector(true);
            return;
        }

        room_editor = editor;
        room_tree_parent = treeParent;
        room_properties_parent = propertiesParent;
        room_tree_index = treeParent.Children.IndexOf(editor.RoomObjectsTree);
        room_properties_index = propertiesParent.Children.IndexOf(editor.ObjectEditor);
        room_tree_margin = editor.RoomObjectsTree.Margin;
        room_properties_margin = editor.ObjectEditor.Margin;
        room_top_row = root.RowDefinitions[0];
        room_top_height = room_top_row.Height;
        room_top_min = room_top_row.MinHeight;

        room_host = new Grid { Margin = new Thickness(4) };
        room_host.SetBinding(FrameworkElement.DataContextProperty, new Binding(nameof(FrameworkElement.DataContext)) { Source = editor });
        room_host.SetResourceReference(Panel.BackgroundProperty, SystemColors.WindowBrushKey);
        room_host.PreviewKeyDown += (_, e) =>
        {
            if (ReferenceEquals(room_editor, editor))
                editor.handle_elements_group_key(e);
        };
        foreach (CommandBinding binding in editor.CommandBindings)
            room_host.CommandBindings.Add(binding);
        foreach (KeyBinding binding in editor.InputBindings.OfType<KeyBinding>())
            room_host.InputBindings.Add(new KeyBinding(binding.Command, (KeyGesture)binding.Gesture));
        room_host.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        room_host.RowDefinitions.Add(new RowDefinition { Height = new GridLength(0.9, GridUnitType.Star), MinHeight = 90 });
        room_host.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        room_host.RowDefinitions.Add(new RowDefinition { Height = new GridLength(0) });
        room_host.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1.1, GridUnitType.Star) });
        bool supported = editor.DataContext is UndertaleRoom room &&
            (room.Flags.HasFlag(UndertaleRoom.RoomEntryFlags.IsGMS2) || room.Flags.HasFlag(UndertaleRoom.RoomEntryFlags.IsGM2024_13));
        var title = new TextBlock
        {
            Text = supported ? "Layers" : "Layers / Elements",
            FontWeight = FontWeights.SemiBold,
            Margin = new Thickness(2, 2, 2, 1)
        };
        title.SetResourceReference(TextBlock.ForegroundProperty, SystemColors.ControlTextBrushKey);
        room_host.Children.Add(title);
        treeParent.Children.Remove(editor.RoomObjectsTree);
        Grid.SetRow(editor.RoomObjectsTree, 1);
        editor.RoomObjectsTree.Margin = new Thickness(0, 3, 0, 3);
        room_host.Children.Add(editor.RoomObjectsTree);
        var splitter = new GridSplitter
        {
            Height = 3,
            HorizontalAlignment = HorizontalAlignment.Stretch,
            VerticalAlignment = VerticalAlignment.Center,
            ResizeDirection = GridResizeDirection.Rows,
            ResizeBehavior = GridResizeBehavior.PreviousAndNext,
            ShowsPreview = true
        };
        splitter.SetResourceReference(Control.BackgroundProperty, SystemColors.ControlDarkBrushKey);
        Grid.SetRow(splitter, 2);
        room_host.Children.Add(splitter);
        room_elements_slot = new Expander
        {
            Header = "Instances",
            IsExpanded = true,
            HorizontalContentAlignment = HorizontalAlignment.Stretch,
            VerticalContentAlignment = VerticalAlignment.Stretch,
            Visibility = Visibility.Collapsed
        };
        room_elements_slot.SetResourceReference(Control.ForegroundProperty, SystemColors.ControlTextBrushKey);
        Grid.SetRow(room_elements_slot, 3);
        room_host.Children.Add(room_elements_slot);
        room_elements_slot.Expanded += (_, e) => { if (ReferenceEquals(e.OriginalSource, room_elements_slot)) update_embedded_elements_row(); };
        room_elements_slot.Collapsed += (_, e) => { if (ReferenceEquals(e.OriginalSource, room_elements_slot)) update_embedded_elements_row(); };
        room_details = new Grid();
        room_details.RowDefinitions.Add(new RowDefinition());
        room_details.RowDefinitions.Add(new RowDefinition());
        propertiesParent.Children.Remove(editor.ObjectEditor);
        editor.ObjectEditor.Margin = new Thickness(0, 3, 0, 0);
        room_properties = new Expander
        {
            Header = "Properties",
            IsExpanded = room_layer_expanded,
            Content = editor.ObjectEditor,
            HorizontalContentAlignment = HorizontalAlignment.Stretch,
            VerticalContentAlignment = VerticalAlignment.Stretch
        };
        room_properties.SetResourceReference(Control.ForegroundProperty, SystemColors.ControlTextBrushKey);
        room_details.Children.Add(room_properties);
        room_metadata_slot = new Expander
        {
            IsExpanded = room_metadata_expanded,
            HorizontalContentAlignment = HorizontalAlignment.Stretch,
            VerticalContentAlignment = VerticalAlignment.Stretch,
            Visibility = Visibility.Collapsed
        };
        room_metadata_slot.SetResourceReference(Control.ForegroundProperty, SystemColors.ControlTextBrushKey);
        Grid.SetRow(room_metadata_slot, 1);
        room_details.Children.Add(room_metadata_slot);
        Grid.SetRow(room_details, 4);
        room_host.Children.Add(room_details);
        room_properties.Expanded += properties_changed;
        room_properties.Collapsed += properties_changed;
        room_metadata_slot.Expanded += metadata_changed;
        room_metadata_slot.Collapsed += metadata_changed;
        void properties_changed(object sender, RoutedEventArgs e)
        {
            if (!ReferenceEquals(e.OriginalSource, room_properties) || room_updating_details)
                return;
            if (room_showing_metadata)
                room_instance_expanded = room_properties.IsExpanded;
            else
                room_layer_expanded = room_properties.IsExpanded;
            update_room_details_rows();
            retarget_room_code_reference_bindings(editor);
        }
        void metadata_changed(object sender, RoutedEventArgs e)
        {
            if (!ReferenceEquals(e.OriginalSource, room_metadata_slot))
                return;
            room_metadata_expanded = room_metadata_slot.IsExpanded;
            update_room_details_rows();
        }
        room_content_descriptor = DependencyPropertyDescriptor.FromProperty(ContentControl.ContentProperty, typeof(ContentControl));
        room_content_changed = (_, _) =>
        {
            room_metadata_from_asset = false;
            room_metadata_selection = room_selected_resource();
            retarget_room_code_reference_bindings(editor);
            if (room_in_pinned)
            {
                update_room_details(null);
                return;
            }
            active_override = null;
            refresh_inspector(true);
        };
        room_content_descriptor?.AddValueChanged(editor.ObjectEditor, room_content_changed);
        room_top_row.MinHeight = 0;
        room_top_row.Height = new GridLength(0);
        room_asset_body = active_body.Child;
        active_body.Child = room_host;
        room_metadata_slot.Content = room_asset_body;
        active_override = null;
        room_metadata_from_asset = false;
        room_metadata_selection = room_selected_resource();
        retarget_room_code_reference_bindings(editor);
        refresh_inspector(true);
    }

    private void retarget_room_code_reference_bindings(UndertaleRoomEditor editor)
    {
        void apply()
        {
            if (!ReferenceEquals(room_editor, editor))
                return;
            foreach (var reference in MainWindow.FindVisualChildren<UndertaleObjectReference>(editor.ObjectEditor))
            {
                string path = reference.GetBindingExpression(UndertaleObjectReference.ObjectReferenceProperty)?.ParentBinding?.Path?.Path;
                if (path is "CreationCode" or "PreCreateCode")
                    reference.SetBinding(UndertaleObjectReference.RoomProperty, new Binding(nameof(FrameworkElement.DataContext))
                    {
                        Source = editor,
                        Mode = BindingMode.OneWay
                    });
            }
        }
        apply();
        editor.Dispatcher.BeginInvoke(new Action(apply), DispatcherPriority.Loaded);
    }

    private object room_selected_resource() => room_editor?.ObjectEditor.Content switch
    {
        UndertaleRoom.GameObject instance => instance.ObjectDefinition,
        UndertaleRoom.SpriteInstance sprite => sprite.Sprite,
        _ => null
    };

    private void update_room_details(object selected)
    {
        bool metadata = selected != null && !room_in_pinned;
        room_metadata_slot.Visibility = metadata ? Visibility.Visible : Visibility.Collapsed;
        room_properties.Visibility = metadata && (room_metadata_from_asset || active_override != null)
            ? Visibility.Collapsed : Visibility.Visible;
        room_updating_details = true;
        try
        {
            room_showing_metadata = metadata;
            room_properties.IsExpanded = metadata ? room_instance_expanded : room_layer_expanded;
            if (metadata)
                room_metadata_slot.Header = new TextBlock { Text = GetDisplayName(selected) };
        }
        finally
        {
            room_updating_details = false;
        }
        update_room_details_rows();
    }

    private void update_room_details_rows()
    {
        bool propertiesVisible = room_properties.Visibility == Visibility.Visible;
        bool metadataVisible = room_metadata_slot.Visibility == Visibility.Visible;
        bool propertiesExpanded = propertiesVisible && room_properties.IsExpanded;
        bool metadataExpanded = metadataVisible && room_metadata_slot.IsExpanded;
        room_details.RowDefinitions[0].Height = !propertiesVisible ? new GridLength(0) :
            propertiesExpanded ? new GridLength(1, GridUnitType.Star) : GridLength.Auto;
        room_details.RowDefinitions[1].Height = !metadataVisible ? new GridLength(0) :
            metadataExpanded ? new GridLength(1, GridUnitType.Star) : GridLength.Auto;
        room_host.RowDefinitions[4].Height = propertiesExpanded || metadataExpanded ? new GridLength(1.1, GridUnitType.Star) : GridLength.Auto;
    }

    internal void configure_room_elements(GameMakerRoomElementsView view)
    {
        if (room_elements_slot == null)
            return;
        bool embedded = view != null && Settings.Instance.gm_embedded_elements;
        if (embedded)
        {
            if (!ReferenceEquals(room_elements_slot.Content, view.Layout))
            {
                room_elements_slot.Content = view.Layout;
                room_elements_slot.SetBinding(HeaderedContentControl.HeaderProperty,
                    new Binding(nameof(TextBlock.Text)) { Source = view.SectionTitle });
            }
        }
        else
        {
            room_elements_slot.Content = null;
            BindingOperations.ClearBinding(room_elements_slot, HeaderedContentControl.HeaderProperty);
        }
        room_elements_slot.Visibility = embedded ? Visibility.Visible : Visibility.Collapsed;
        update_embedded_elements_row();
    }

    private void update_embedded_elements_row()
    {
        if (room_host == null || room_elements_slot == null)
            return;
        room_host.RowDefinitions[3].Height = room_elements_slot.Visibility != Visibility.Visible
            ? new GridLength(0) : room_elements_slot.IsExpanded ? new GridLength(0.85, GridUnitType.Star) : GridLength.Auto;
    }

    private void move_pinned_room_back_to_active()
    {
        if (!room_in_pinned)
            return;
        pinned_slot.Content = pinned_view.Body;
        active_body.Child = room_host;
        room_metadata_slot.Content = room_asset_body;
        room_in_pinned = false;
        active_override = null;
        refresh_inspector(true);
    }

    private void restore_room_inspector()
    {
        if (room_editor == null)
            return;
        move_pinned_room_back_to_active();
        room_content_descriptor?.RemoveValueChanged(room_editor.ObjectEditor, room_content_changed);
        room_properties.Content = null;
        room_metadata_slot.Content = null;
        room_elements_slot.Content = null;
        BindingOperations.ClearBinding(room_elements_slot, HeaderedContentControl.HeaderProperty);
        room_host.Children.Remove(room_editor.RoomObjectsTree);
        Grid.SetRow(room_editor.RoomObjectsTree, 0);
        room_editor.RoomObjectsTree.Margin = room_tree_margin;
        room_editor.ObjectEditor.Margin = room_properties_margin;
        room_tree_parent.Children.Insert(Math.Min(room_tree_index, room_tree_parent.Children.Count), room_editor.RoomObjectsTree);
        room_properties_parent.Children.Insert(Math.Min(room_properties_index, room_properties_parent.Children.Count), room_editor.ObjectEditor);
        room_top_row.Height = room_top_height;
        room_top_row.MinHeight = room_top_min;
        active_body.Child = room_asset_body;
        room_editor = null;
        room_host = room_details = null;
        room_properties = room_metadata_slot = room_elements_slot = null;
        room_tree_parent = room_properties_parent = null;
        room_top_row = null;
        room_asset_body = null;
        room_content_descriptor = null;
        room_content_changed = null;
        room_metadata_selection = null;
        room_metadata_from_asset = false;
        active_override = null;
    }
}
