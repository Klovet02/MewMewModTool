using System;
using System.Globalization;
using System.Reflection;
using System.Runtime.CompilerServices;
using System.Windows;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Media3D;
using UndertaleModLib;
using UndertaleModLib.Models;

namespace UndertaleModTool;

public partial class UndertaleRoomEditor
{
    private Window hostWindow;

    private bool numericExpressionsHooked;
    private readonly ConditionalWeakTable<UndertaleObject, RoomPropertyEdit> propertyUndo = new();

    private sealed record RoomPropertyEdit(UndertaleRoom Room, object Target, PropertyInfo Property, object OldValue);

    private void push_property_undo(object target, string propertyName, object oldValue)
    {
        if (DataContext is not UndertaleRoom room || target == null || string.IsNullOrEmpty(propertyName))
            return;
        PropertyInfo prop = target.GetType().GetProperty(propertyName, BindingFlags.Instance | BindingFlags.Public);
        if (prop == null || !prop.CanWrite)
            return;
        var marker = new UndertaleRoom.GameObject();
        propertyUndo.Add(marker, new RoomPropertyEdit(room, target, prop, oldValue));
        undoStack.Push((room, marker, 0, 0, 0f, 0f, null));
    }

    private bool is_property_target_in_room(UndertaleRoom room, object target)
    {
        if (ReferenceEquals(target, room))
            return true;
        if (target is UndertaleRoom.Layer layer)
            return room.Layers?.Contains(layer) == true;
        if (target is UndertaleRoom.View view)
            return room.Views?.Contains(view) == true;
        if (target is UndertaleRoom.Background background)
            return room.Backgrounds?.Contains(background) == true;
        if (target is UndertaleRoom.Tile tile)
            return room.Tiles?.Contains(tile) == true || RoomLayerSelection.find_owner(room, tile) != null;
        if (target is UndertaleRoom.GameObject game && room.GameObjects?.Contains(game) == true)
            return true;
        return RoomLayerSelection.find_owner(room, target) != null;
    }

    private bool undo_prop()
    {
        while (undoStack.TryPeek(out var snapshot) && propertyUndo.TryGetValue(snapshot.Instance, out var edit))
        {
            undoStack.Pop();
            propertyUndo.Remove(snapshot.Instance);
            if (DataContext is not UndertaleRoom room || !ReferenceEquals(room, edit.Room) ||
                !edit.Property.CanWrite || !is_property_target_in_room(room, edit.Target))
                continue;
            object current = edit.Property.GetValue(edit.Target);
            if (Equals(current, edit.OldValue))
                continue;
            edit.Property.SetValue(edit.Target, edit.OldValue);
            room.SetupRoom(false, false);
            OnAssetUpdated();
            return true;
        }
        return false;
    }

    private void attach_if_numeric(object source)
    {
        if (source is not System.Windows.Controls.TextBox box)
            return;
        string path = System.Windows.Data.BindingOperations.GetBinding(box, System.Windows.Controls.TextBox.TextProperty)?.Path?.Path;
        if (path is "X" or "Y" or "Width" or "Height" or "GridWidth" or "GridHeight" or "XOffset" or "YOffset" or "Depth")
            aseprite_math_thing.attach_int(box, (target, prop, oldVal, _) => push_property_undo(target, prop, oldVal));
        else if (path is "ScaleX" or "ScaleY" or "Rotation" or "ImageSpeed" or "Speed" or "SpeedX" or "SpeedY")
            aseprite_math_thing.attach_float(box, (target, prop, oldVal, _) => push_property_undo(target, prop, oldVal));
    }

    private void init_mouse_up_hook()
    {
        if (!numericExpressionsHooked)
        {
            numericExpressionsHooked = true;
            PreviewGotKeyboardFocus += (_, e) => attach_if_numeric(e.OriginalSource);
            ObjectEditor.PreviewGotKeyboardFocus += (_, e) => attach_if_numeric(e.OriginalSource);
        }
        var host = Window.GetWindow(this);
        if (host == null || ReferenceEquals(host, hostWindow))
            return;
        detach_host_mouse_up_finalizer();
        hostWindow = host;
        hostWindow.PreviewMouseLeftButtonUp += handle_host_preview_mouse_left_button_up;
    }

    private void detach_host_mouse_up_finalizer()
    {
        if (hostWindow == null)
            return;
        hostWindow.PreviewMouseLeftButtonUp -= handle_host_preview_mouse_left_button_up;
        hostWindow = null;
    }

    private void handle_host_preview_mouse_left_button_up(object sender, MouseButtonEventArgs e)
    {
        if (!IsLoaded || e.ChangedButton != MouseButton.Left || IsMouseOver || movingObj == null || GetRoomCanvas() is not RoomCanvas canvas)
            return;
        canvas.leftDrag = canvas.rightDrag = canvas.topDrag = canvas.bottomDrag = false;
        movingObj = null;
        pendingUndo = null;
        OnAssetUpdated();
    }

    private static void handle_room_color_picker(object sender, MouseButtonEventArgs e)
    {
        if (e.Handled || e.ChangedButton != MouseButton.Left || e.ClickCount != 1)
            return;
        DependencyObject node = e.OriginalSource as DependencyObject;
        while (node != null)
        {
            if (node is TextBoxBase)
                return;
            if (node is ColorPicker picker)
            {
                e.Handled = true;
                uint original = picker.Color;
                string rgb = $"#{original & 255:X2}{(original >> 8) & 255:X2}{(original >> 16) & 255:X2}";
                if (NativeSettingsDialogs.show_color_picker(rgb, out string picked) &&
                    uint.TryParse(picked.TrimStart('#'), NumberStyles.HexNumber, CultureInfo.InvariantCulture, out uint color))
                {
                    uint packed = (original & 0xFF000000u) | ((color & 255u) << 16) |
                        (color & 0xFF00u) | ((color >> 16) & 255u);
                    picker.SetCurrentValue(ColorPicker.ColorProperty, packed);
                    picker.GetBindingExpression(ColorPicker.ColorProperty)?.UpdateSource();
                }
                return;
            }
            node = node is Visual or Visual3D ? VisualTreeHelper.GetParent(node) : LogicalTreeHelper.GetParent(node);
        }
    }
}
