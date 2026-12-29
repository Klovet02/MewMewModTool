using System;
using System.Linq;
using System.Runtime.CompilerServices;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using UndertaleModLib;
using UndertaleModLib.Models;

namespace UndertaleModTool;

internal sealed partial class gm_dock_layout
{
    private sealed record SuspendedPin(object[] History, int Index, double Ratio);
    private static readonly ConditionalWeakTable<UndertaleData, SuspendedPin> suspended_pins = new();
    private readonly Grid inspector_root = new();
    private readonly gm_dock_layout pin_host;
    private readonly Border active_body;
    private readonly InspectorPinHistory pin_history = new();
    private UndertaleData pinned_data;
    private gm_dock_layout pinned_view;
    private object pinned_selection;
    private object active_override;
    private double split_ratio = 0.5;
    private Grid split_root;
    private ContentControl active_slot;
    private ContentControl pinned_slot;
    private Button pin_button;
    private Button swap_button;
    private Button back_button;
    private Button forward_button;

    internal void configure_pin_buttons(TabControl tabs)
    {
        if (tabs.Items.Count == 0 || tabs.Items[0] is not TabItem item || item.Header is not DockPanel header)
            return;
        Button add_button(string label, double width, string tooltip, Action action)
        {
            var button = CreateDockButton(label, width);
            button.Padding = new Thickness(4, 0, 4, 0);
            button.Margin = new Thickness(4, 0, 0, 0);
            button.ToolTip = tooltip;
            DockPanel.SetDock(button, Dock.Right);
            header.Children.Insert(Math.Max(0, header.Children.Count - 1), button);
            button.Click += (_, _) => action();
            return button;
        }
        pin_button = add_button("Pin", 36, "Keep inspecting this resource while selecting other assets.", () =>
        {
            if (pinned_view == null)
                pin_resource(lastSelection);
            else
                clear_pin();
            refresh_inspector(true);
        });
        swap_button = add_button("Swap", 44, "Swap pinned and active Inspectors, including Room controls.", swap_panes);
        back_button = add_button("←", 27, "Back to the previous pinned Inspector resource.", () => navigate_pin(-1));
        forward_button = add_button("→", 27, "Forward to the next pinned Inspector resource.", () => navigate_pin(1));
        header.Children.Remove(forward_button);
        header.Children.Insert(header.Children.IndexOf(back_button), forward_button);
        refresh_pin_buttons();
    }

    private void refresh_pin_buttons()
    {
        if (pin_button == null)
            return;
        bool pinned = pinned_view != null;
        pin_button.IsEnabled = pinned || lastSelection != null;
        pin_button.Content = pinned ? "Unpin" : "Pin";
        pin_button.ToolTip = pinned ? "Remove the pinned Inspector and return to one view." : "Pin this resource above the active Inspector.";
        swap_button.Visibility = back_button.Visibility = forward_button.Visibility = pinned ? Visibility.Visible : Visibility.Collapsed;
        swap_button.IsEnabled = pinned && lastSelection is UndertaleObject && !ReferenceEquals(lastSelection, pin_history.Current);
        back_button.IsEnabled = pinned && pin_history.Index > 0;
        forward_button.IsEnabled = pinned && pin_history.Index >= 0 && pin_history.Index < pin_history.Count - 1;
    }

    private void remember_ratio()
    {
        if (split_root?.RowDefinitions.Count != 3)
            return;
        double top = split_root.RowDefinitions[0].ActualHeight;
        double bottom = split_root.RowDefinitions[2].ActualHeight;
        if (top > 0 && bottom > 0 && double.IsFinite(top + bottom))
            split_ratio = Math.Clamp(top / (top + bottom), 0.1, 0.9);
    }

    private static Grid inspector_pane(string title, out ContentControl slot)
    {
        var pane = new Grid();
        pane.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        pane.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });
        var label = new TextBlock { Text = title, FontWeight = FontWeights.SemiBold, Margin = new Thickness(8, 4, 4, 2) };
        label.SetResourceReference(TextBlock.ForegroundProperty, SystemColors.ControlTextBrushKey);
        pane.Children.Add(label);
        slot = new ContentControl
        {
            Focusable = false,
            HorizontalContentAlignment = HorizontalAlignment.Stretch,
            VerticalContentAlignment = VerticalAlignment.Stretch
        };
        Grid.SetRow(slot, 1);
        pane.Children.Add(slot);
        return pane;
    }

    private void pin_resource(object resource)
    {
        if (!attached || owner.Data == null || resource is not UndertaleObject)
            return;
        if (pinned_view != null)
        {
            replace_pin(resource);
            return;
        }
        pinned_data = owner.Data;
        pin_history.clear();
        pin_history.replace(resource);
        pinned_view = new gm_dock_layout(owner, this);
        pinned_view.attached = true;
        pinned_view.pinned_selection = resource;
        inspector_root.Children.Clear();
        split_root = new Grid();
        double ratio = Math.Clamp(split_ratio, 0.1, 0.9);
        split_root.RowDefinitions.Add(new RowDefinition { Height = new GridLength(ratio, GridUnitType.Star), MinHeight = 100 });
        split_root.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        split_root.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1 - ratio, GridUnitType.Star), MinHeight = 140 });
        var pinned_pane = inspector_pane("Pinned Inspector", out pinned_slot);
        pinned_slot.Content = pinned_view.Body;
        split_root.Children.Add(pinned_pane);
        var separator = new GridSplitter
        {
            Height = 5,
            ResizeDirection = GridResizeDirection.Rows,
            ResizeBehavior = GridResizeBehavior.PreviousAndNext,
            HorizontalAlignment = HorizontalAlignment.Stretch,
            VerticalAlignment = VerticalAlignment.Center,
            ShowsPreview = true,
            Cursor = Cursors.SizeNS,
            ToolTip = "Drag to resize the two Inspectors. Double-click to reset."
        };
        separator.DragCompleted += (_, _) => remember_ratio();
        separator.MouseDoubleClick += (_, e) =>
        {
            split_ratio = 0.5;
            split_root.RowDefinitions[0].Height = new GridLength(1, GridUnitType.Star);
            split_root.RowDefinitions[2].Height = new GridLength(1, GridUnitType.Star);
            e.Handled = true;
        };
        separator.SetResourceReference(Control.BackgroundProperty, SystemColors.ControlDarkBrushKey);
        Grid.SetRow(separator, 1);
        split_root.Children.Add(separator);
        var active_pane = inspector_pane("Active Inspector", out active_slot);
        active_slot.Content = active_body;
        Grid.SetRow(active_pane, 2);
        split_root.Children.Add(active_pane);
        inspector_root.Children.Add(split_root);
        pinned_view.refresh_inspector(true);
        refresh_pin_buttons();
    }

    private void replace_pin(object resource, bool navigating = false)
    {
        if (pinned_view == null || resource is not UndertaleObject || !ReferenceEquals(pinned_data, owner.Data))
            return;
        if (room_in_pinned && !ReferenceEquals(resource, room_editor?.DataContext))
            move_pinned_room_back_to_active();
        if (!navigating)
            pin_history.replace(resource);
        pinned_view.pinned_selection = pin_history.Current;
        pinned_view.refresh_inspector(true);
        refresh_pin_buttons();
    }

    private void navigate_pin(int direction)
    {
        if (pinned_view == null || !ReferenceEquals(pinned_data, owner.Data))
            return;
        object resource = pin_history.navigate(direction);
        if (resource != null)
            replace_pin(resource, true);
    }

    private void swap_panes()
    {
        if (pinned_view == null || !ReferenceEquals(pinned_data, owner.Data) ||
            lastSelection is not UndertaleObject || ReferenceEquals(lastSelection, pin_history.Current))
            return;
        object previous = lastSelection;
        if (room_in_pinned)
        {
            move_pinned_room_back_to_active();
            replace_pin(previous);
        }
        else if (room_editor?.DataContext is UndertaleRoom room && ReferenceEquals(previous, room))
        {
            object oldPinned = pin_history.Current;
            room_metadata_slot.Content = null;
            active_body.Child = room_asset_body;
            pinned_slot.Content = room_host;
            room_in_pinned = true;
            update_room_details(null);
            active_override = oldPinned;
            replace_pin(previous);
        }
        else
        {
            active_override = pin_history.Current;
            replace_pin(previous);
        }
        refresh_inspector(true);
    }

    private void clear_pin()
    {
        move_pinned_room_back_to_active();
        active_override = null;
        if (pinned_view != null)
        {
            remember_ratio();
            pinned_view.attached = false;
            pinned_view.observe_resource(null);
            pinned_view.content.Children.Clear();
            active_slot.Content = null;
            pinned_slot.Content = null;
            inspector_root.Children.Clear();
            inspector_root.Children.Add(active_body);
        }
        pinned_view = null;
        pinned_data = null;
        split_root = null;
        active_slot = pinned_slot = null;
        pin_history.clear();
        refresh_pin_buttons();
    }

    private void suspend_pin()
    {
        if (pinned_view == null || pinned_data == null || !ReferenceEquals(pinned_data, owner.Data))
            return;
        remember_ratio();
        suspended_pins.Remove(pinned_data);
        suspended_pins.Add(pinned_data, new SuspendedPin(pin_history.capture(), pin_history.Index, split_ratio));
    }

    private void restore_pin()
    {
        if (owner.Data is not UndertaleData data || !suspended_pins.TryGetValue(data, out var snapshot))
            return;
        suspended_pins.Remove(data);
        if (snapshot.History.Length == 0 || snapshot.Index < 0 || snapshot.Index >= snapshot.History.Length)
            return;
        split_ratio = snapshot.Ratio;
        pin_resource(snapshot.History[snapshot.Index]);
        if (pinned_view != null)
        {
            pin_history.restore(snapshot.History, snapshot.Index);
            refresh_pin_buttons();
        }
    }
}
