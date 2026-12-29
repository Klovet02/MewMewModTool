using System;
using System.Collections.Generic;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using UndertaleModLib;
using UndertaleModLib.Models;

namespace UndertaleModTool;

internal sealed partial class gm_dock_layout
{
    private readonly Dictionary<string, bool> object_sections = new(StringComparer.Ordinal);

    private StackPanel add_object_section(string title, bool expanded)
    {
        var section_content = new StackPanel { Margin = new Thickness(5, 4, 5, 5) };
        var section = new Expander
        {
            Header = title,
            Content = section_content,
            IsExpanded = object_sections.TryGetValue(title, out bool previous) ? previous : expanded,
            Margin = new Thickness(0, 2, 0, 4)
        };
        section.Expanded += (_, e) => { if (ReferenceEquals(e.OriginalSource, section)) object_sections[title] = true; };
        section.Collapsed += (_, e) => { if (ReferenceEquals(e.OriginalSource, section)) object_sections[title] = false; };
        content.Children.Add(section);
        return section_content;
    }

    private Image object_preview(UndertaleSprite sprite)
    {
        var bitmap = sprite_preview.get_preview(sprite);
        if (bitmap == null) return null;
        double scale = Math.Min(2.0, Math.Min(216.0 / Math.Max(1, bitmap.PixelWidth),
                                             150.0 / Math.Max(1, bitmap.PixelHeight)));
        var image = new Image
        {
            Source = bitmap,
            Width = Math.Max(1, bitmap.PixelWidth * scale),
            Height = Math.Max(1, bitmap.PixelHeight * scale),
            Stretch = Stretch.Uniform,
            HorizontalAlignment = HorizontalAlignment.Left,
            Margin = new Thickness(0, 5, 0, 8),
            SnapsToDevicePixels = true
        };
        RenderOptions.SetBitmapScalingMode(image, BitmapScalingMode.NearestNeighbor);
        return image;
    }

    private void add_object_controls(UndertaleGameObject gameObject)
    {
        var data = owner.Data;
        bool is_current() => attached && data != null && ReferenceEquals(owner.Data, data) &&
            ReferenceEquals(lastSelection, gameObject) && data.GameObjects.Contains(gameObject);
        void changed()
        {
            if (!is_current())
                return;
            owner.Project?.MarkAssetForExport(gameObject);
        }
        void reference_changed()
        {
            changed();
            owner.Dispatcher.BeginInvoke(new Action(() =>
            {
                if (is_current())
                {
                    AssetBrowserThumbnails.refresh_visible(owner.MainTree);
                    refresh_inspector(true);
                }
            }), System.Windows.Threading.DispatcherPriority.Background);
        }
        var general = add_object_section("General", true);
        var sprite = add_object_section("Sprite", true);
        var parent = add_object_section("Parent", false);
        var collision = add_object_section("Collision", false);
        var physics = add_object_section("Physics", false);
        var events = add_object_section("Events", false);
        if (gameObject.Sprite is UndertaleSprite assignedSprite)
        {
            var preview = object_preview(assignedSprite);
            if (preview != null) sprite.Children.Add(preview);
        }
        if ((gameObject.TextureMaskId ?? gameObject.Sprite) is UndertaleSprite maskSprite)
        {
            var preview = object_preview(maskSprite);
            if (preview != null) collision.Children.Add(preview);
        }

        var grid = new Grid { Margin = new Thickness(0, 0, 0, 8) };
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        grid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        grid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });

        void add_flag(string label, string propertyName, bool current, Action<bool> assign, int row, int column)
        {
            var check = new CheckBox
            {
                Content = label,
                IsChecked = current,
                Margin = new Thickness(0, 3, 4, 3),
                VerticalAlignment = VerticalAlignment.Center,
                ToolTip = "Change " + label + " for this game object."
            };
            void commit(bool value)
            {
                if (!is_current())
                    return;
                assign(value);
                changed();
            }
            check.Checked += (_, _) => commit(true);
            check.Unchecked += (_, _) => commit(false);
            Grid.SetRow(check, row);
            Grid.SetColumn(check, column);
            grid.Children.Add(check);
        }

        add_flag("Visible", nameof(UndertaleGameObject.Visible), gameObject.Visible, value => gameObject.Visible = value, 0, 0);
        add_flag("Solid", nameof(UndertaleGameObject.Solid), gameObject.Solid, value => gameObject.Solid = value, 0, 1);
        add_flag("Persistent", nameof(UndertaleGameObject.Persistent), gameObject.Persistent, value => gameObject.Persistent = value, 1, 0);
        add_flag("Uses Physics", nameof(UndertaleGameObject.UsesPhysics), gameObject.UsesPhysics, value => gameObject.UsesPhysics = value, 1, 1);
        general.Children.Add(grid);

        if (gameObject.Sprite != null)
        {
            var inspect_sprite = CreateDockButton("Inspect Sprite");
            inspect_sprite.Margin = new Thickness(0, 0, 0, 7);
            inspect_sprite.HorizontalAlignment = HorizontalAlignment.Stretch;
            inspect_sprite.ToolTip = "Pin this object's assigned sprite in the upper Inspector.";
            inspect_sprite.Click += (_, _) =>
            {
                if (is_current() && gameObject.Sprite != null && data.Sprites.Contains(gameObject.Sprite))
                    (pin_host ?? this).pin_resource(gameObject.Sprite);
            };
            sprite.Children.Add(inspect_sprite);
        }
        if (data != null)
        {
            sprite_mask_fields(gameObject, data, sprite, collision,
                is_current, value =>
                {
                    if (!is_current() || (value != null && !data.Sprites.Contains(value))) return;
                    gameObject.Sprite = value;
                    reference_changed();
                }, reference_changed, true);
            parent.Children.Add(parent_field(gameObject, data, is_current, reference_changed, true));
            physics.Children.Add(physics_fields(gameObject, is_current, changed, true));
            events.Children.Add(CreateInspectorEventLinks(gameObject, data, is_current, reference_changed));
        }
    }

    private StackPanel physics_fields(UndertaleGameObject gameObject, Func<bool> isCurrent, Action changed, bool compact)
    {
        var physicsContent = new StackPanel { Margin = new Thickness(8, 6, 8, 6) };

        void add_physics_field(string label, FrameworkElement input)
        {
            var row = new Grid { Margin = new Thickness(0, 2, 0, 3) };
            row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(compact ? 1 : 145, compact ? GridUnitType.Star : GridUnitType.Pixel) });
            row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(compact ? 1 : 180, compact ? GridUnitType.Star : GridUnitType.Pixel) });
            row.Children.Add(new TextBlock
            {
                Text = label,
                VerticalAlignment = VerticalAlignment.Center,
                Margin = new Thickness(0, 0, 8, 0)
            });
            input.VerticalAlignment = VerticalAlignment.Center;
            Grid.SetColumn(input, 1);
            row.Children.Add(input);
            physicsContent.Children.Add(row);
        }

        TextBox physics_float_input(Func<float> read, Action<float> write)
        {
            var box = new TextBoxDark { Padding = new Thickness(4, 2, 4, 2) };
            box.Text = read().ToString("G", System.Globalization.CultureInfo.CurrentCulture);
            box.MinWidth = compact ? 0 : 100;
            void commit()
            {
                bool valid = parse_physics_float(box.Text, out float parsed);
                if (isCurrent() && valid && parsed != read())
                {
                    write(parsed);
                    changed();
                }
                box.Text = read().ToString("G", System.Globalization.CultureInfo.CurrentCulture);
            }
            box.LostKeyboardFocus += (_, _) => commit();
            box.KeyDown += (_, e) =>
            {
                if (e.Key != Key.Enter)
                    return;
                commit();
                Keyboard.ClearFocus();
                e.Handled = true;
            };
            return box;
        }

        var modifyShape = object_button("Modify Collision Shape");
        modifyShape.MinWidth = compact ? 0 : 200;
        modifyShape.Margin = new Thickness(0, 8, 0, 4);
        modifyShape.Visibility = gameObject.CollisionShape == CollisionShapeFlags.Custom
            ? Visibility.Visible : Visibility.Collapsed;
        modifyShape.Click += (_, _) => { if (isCurrent()) GameObjectPhysicsPolygonEditor.show(owner, gameObject, changed, isCurrent); };

        var physicsShape = new ComboBoxDark { MinWidth = compact ? 80 : 180 };
        foreach (CollisionShapeFlags shape in Enum.GetValues<CollisionShapeFlags>())
            physicsShape.Items.Add(shape);
        physicsShape.SelectedItem = gameObject.CollisionShape;
        physicsShape.SelectionChanged += (_, _) =>
        {
            if (!isCurrent() || physicsShape.SelectedItem is not CollisionShapeFlags selected ||
                selected == gameObject.CollisionShape)
                return;
            gameObject.CollisionShape = selected;
            modifyShape.Visibility = selected == CollisionShapeFlags.Custom
                ? Visibility.Visible : Visibility.Collapsed;
            changed();
        };
        add_physics_field("Shape", physicsShape);

        add_physics_field("Density", physics_float_input(() => gameObject.Density, value => gameObject.Density = value));
        add_physics_field("Restitution", physics_float_input(() => gameObject.Restitution, value => gameObject.Restitution = value));

        var physicsGroup = new TextBoxDark { Padding = new Thickness(4, 2, 4, 2) };
        physicsGroup.Text = gameObject.Group.ToString(System.Globalization.CultureInfo.CurrentCulture);
        void commit_group()
        {
            string text = (physicsGroup.Text ?? "").Trim();
            bool valid = uint.TryParse(text, System.Globalization.NumberStyles.Integer,
                System.Globalization.CultureInfo.CurrentCulture, out uint parsed) ||
                uint.TryParse(text, System.Globalization.NumberStyles.Integer,
                    System.Globalization.CultureInfo.InvariantCulture, out parsed);
            if (isCurrent() && valid && parsed != gameObject.Group)
            {
                gameObject.Group = parsed;
                changed();
            }
            physicsGroup.Text = gameObject.Group.ToString(System.Globalization.CultureInfo.CurrentCulture);
        }
        physicsGroup.LostKeyboardFocus += (_, _) => commit_group();
        physicsGroup.KeyDown += (_, e) =>
        {
            if (e.Key != Key.Enter)
                return;
            commit_group();
            Keyboard.ClearFocus();
            e.Handled = true;
        };
        add_physics_field("Collision Group", physicsGroup);

        add_physics_field("Linear Damping", physics_float_input(() => gameObject.LinearDamping, value => gameObject.LinearDamping = value));
        add_physics_field("Angular Damping", physics_float_input(() => gameObject.AngularDamping, value => gameObject.AngularDamping = value));
        add_physics_field("Friction", physics_float_input(() => gameObject.Friction, value => gameObject.Friction = value));

        var physicsFlags = new WrapPanel { Margin = new Thickness(0, 8, 0, 4) };
        physicsFlags.Children.Add(object_checkbox("Sensor", gameObject.IsSensor,
            value =>
            {
                if (!isCurrent()) return;
                gameObject.IsSensor = value;
                changed();
            }));
        physicsFlags.Children.Add(object_checkbox("Start Awake", gameObject.Awake,
            value =>
            {
                if (!isCurrent()) return;
                gameObject.Awake = value;
                changed();
            }));
        physicsFlags.Children.Add(object_checkbox("Kinematic", gameObject.Kinematic,
            value =>
            {
                if (!isCurrent()) return;
                gameObject.Kinematic = value;
                changed();
            }));
        physicsContent.Children.Add(physicsFlags);
        physicsContent.Children.Add(modifyShape);

        return physicsContent;
    }

    private void sprite_mask_fields(UndertaleGameObject gameObject, UndertaleData data,
        Panel spriteContent, Panel maskContent, Func<bool> isCurrent, Action<UndertaleSprite> assign_sprite,
        Action changed, bool compact)
    {
        var spriteRow = reference_row("Sprite");
        var spriteName = new TextBlock
        {
            Text = gameObject.Sprite?.Name?.Content ?? "(none)",
            VerticalAlignment = VerticalAlignment.Center,
            Margin = new Thickness(0, 0, 8, 0)
        };
        if (gameObject.Sprite != null)
        {
            UndertaleSprite spriteToOpen = gameObject.Sprite;
            attach_navigation(spriteName, spriteToOpen, "Double-click to open the assigned sprite.");
        }
        Grid.SetColumn(spriteName, 1);
        spriteRow.Children.Add(spriteName);
        var spriteButtons = new StackPanel { Orientation = Orientation.Horizontal };
        var chooseSprite = object_button("Change...");
        chooseSprite.ToolTip = "Open a searchable list of sprites.";
        chooseSprite.MinWidth = 76;
        chooseSprite.Click += (_, _) =>
        {
            if (!isCurrent())
                return;
            if (ResourcePicker.show(owner, "Select Sprite", data.Sprites, gameObject.Sprite, true, out object selected))
                assign_sprite(selected as UndertaleSprite);
        };
        var clearSprite = object_button("Clear");
        clearSprite.ToolTip = "Remove the selected sprite.";
        clearSprite.MinWidth = 58;
        clearSprite.Margin = new Thickness(4, 0, 0, 0);
        clearSprite.Click += (_, _) => assign_sprite(null);
        spriteButtons.Children.Add(chooseSprite);
        spriteButtons.Children.Add(clearSprite);
        Grid.SetColumn(spriteButtons, 2);
        spriteRow.Children.Add(spriteButtons);
        if (compact) compact_reference(spriteRow, spriteButtons);
        spriteContent.Children.Add(spriteRow);

        var maskRow = reference_row("Mask");
        var maskName = new TextBlock
        {
            Text = gameObject.TextureMaskId?.Name?.Content ?? (gameObject.Sprite != null ? "Same as Sprite" : "(none)"),
            VerticalAlignment = VerticalAlignment.Center,
            Margin = new Thickness(0, 0, 8, 0)
        };
        UndertaleSprite headerMaskToOpen = gameObject.TextureMaskId ?? gameObject.Sprite;
        if (headerMaskToOpen != null)
            attach_navigation(maskName, headerMaskToOpen, "Double-click to open the effective collision-mask sprite.");
        Grid.SetColumn(maskName, 1);
        maskRow.Children.Add(maskName);
        var maskButtons = new StackPanel { Orientation = Orientation.Horizontal };
        var chooseMask = object_button("Change...");
        chooseMask.ToolTip = "Set a mask for this object.";
        chooseMask.MinWidth = 76;
        chooseMask.Click += (_, _) =>
        {
            if (!isCurrent())
                return;
            if (ResourcePicker.show(owner, "Select Collision Mask", data.Sprites, gameObject.TextureMaskId, true, out object selected) && isCurrent() &&
                (selected == null || selected is UndertaleSprite mask && data.Sprites.Contains(mask)))
            {
                gameObject.TextureMaskId = selected as UndertaleSprite;
                changed();
            }
        };
        var sameMask = object_button("Same as Sprite");
        sameMask.ToolTip = "Use the assigned sprite as the collision mask.";
        sameMask.MinWidth = 100;
        sameMask.Margin = new Thickness(4, 0, 0, 0);
        sameMask.Click += (_, _) =>
        {
            if (!isCurrent()) return;
            gameObject.TextureMaskId = null;
            changed();
        };
        maskButtons.Children.Add(chooseMask);
        maskButtons.Children.Add(sameMask);
        Grid.SetColumn(maskButtons, 2);
        maskRow.Children.Add(maskButtons);
        if (compact) compact_reference(maskRow, maskButtons);
        maskContent.Children.Add(maskRow);

    }

    private Grid parent_field(UndertaleGameObject gameObject, UndertaleData data,
        Func<bool> isCurrent, Action changed, bool compact)
    {
        var parentRow = reference_row("Parent");
        if (gameObject.ParentId != null)
        {
            UndertaleGameObject parentToOpen = gameObject.ParentId;
            var parentLink = object_button(parentToOpen.Name?.Content ?? "(unnamed object)");
            parentLink.MinWidth = compact ? 0 : 180;
            attach_navigation(parentLink, parentToOpen, "Double-click to open the direct parent object.");
            Grid.SetColumn(parentLink, 1);
            parentRow.Children.Add(parentLink);
        }
        else
        {
            var noParent = new TextBlock
            {
                Text = "(none)",
                FontStyle = FontStyles.Italic,
                VerticalAlignment = VerticalAlignment.Center,
                Opacity = 0.72
            };
            Grid.SetColumn(noParent, 1);
            parentRow.Children.Add(noParent);
        }

        var parentButtons = new StackPanel { Orientation = Orientation.Horizontal };
        var chooseParent = object_button("Change...");
        chooseParent.ToolTip = "Set a parent for this game object.";
        chooseParent.MinWidth = 76;
        chooseParent.Click += (_, _) =>
        {
            if (!isCurrent())
                return;
            var blocked = UndertaleObjectReference.get_descendants(gameObject, data);
            blocked.Add(gameObject);
            var candidates = data.GameObjects.Where(obj => obj != null && !blocked.Contains(obj)).ToList();
            if (ResourcePicker.show(owner, "Select Parent Object", candidates, gameObject.ParentId, true, out object selected) && isCurrent() &&
                (selected == null || selected is UndertaleGameObject candidate && data.GameObjects.Contains(candidate) &&
                !ReferenceEquals(candidate, gameObject) && !UndertaleObjectReference.get_descendants(gameObject, data).Contains(candidate)))
            {
                gameObject.ParentId = selected as UndertaleGameObject;
                changed();
            }
        };
        var clearParent = object_button("Clear");
        clearParent.ToolTip = "Divorce the parent from game object."; // lol
        clearParent.MinWidth = 58;
        clearParent.Margin = new Thickness(4, 0, 0, 0);
        clearParent.IsEnabled = gameObject.ParentId != null;
        clearParent.Click += (_, _) =>
        {
            if (!isCurrent()) return;
            gameObject.ParentId = null;
            changed();
        };
        parentButtons.Children.Add(chooseParent);
        parentButtons.Children.Add(clearParent);
        Grid.SetColumn(parentButtons, 2);
        parentRow.Children.Add(parentButtons);
        if (compact) compact_reference(parentRow, parentButtons);
        return parentRow;

    }

    private void compact_reference(Grid row, StackPanel buttons)
    {
        row.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        row.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        row.ColumnDefinitions[0].Width = GridLength.Auto;
        row.ColumnDefinitions[2].Width = new GridLength(0);
        Grid.SetColumn(buttons, 0);
        Grid.SetColumnSpan(buttons, 2);
        Grid.SetRow(buttons, 1);
        buttons.Margin = new Thickness(0, 3, 0, 0);
        foreach (var text in row.Children.OfType<TextBlock>())
            text.TextWrapping = TextWrapping.Wrap;
    }

    private bool parse_physics_float(string raw, out float value)
    {
        string text = (raw ?? "").Trim();
        return (float.TryParse(text, System.Globalization.NumberStyles.Float,
            System.Globalization.CultureInfo.CurrentCulture, out value) ||
            float.TryParse(text, System.Globalization.NumberStyles.Float,
                System.Globalization.CultureInfo.InvariantCulture, out value)) &&
            float.IsFinite(value);
    }

    private Grid reference_row(string label)
    {
        var row = new Grid { Margin = new Thickness(0, 1, 0, 3) };
        row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(80) });
        row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        row.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        row.Children.Add(new TextBlock
        {
            Text = label + ":",
            VerticalAlignment = VerticalAlignment.Center,
            Margin = new Thickness(0, 0, 8, 0)
        });
        return row;
    }

    private CheckBox object_checkbox(string text, bool value, Action<bool> setter)
    {
        var checkBox = new CheckBox
        {
            Content = text,
            IsChecked = value,
            Margin = new Thickness(0, 3, 12, 3)
        };
        checkBox.Checked += (_, _) => setter(true);
        checkBox.Unchecked += (_, _) => setter(false);
        return checkBox;
    }

    private Button object_button(string text)
    {
        var button = CreateDockButton(text, 150);
        button.Padding = new Thickness(8, 3, 8, 3);
        button.HorizontalAlignment = HorizontalAlignment.Left;
        return button;
    }

    private Func<bool> main_object_navigation_current;

    private void attach_navigation(UIElement element, object resource, string toolTip)
    {
        if (element == null || resource == null)
            return;
        var data = owner.Data;
        if (element is FrameworkElement framework)
        {
            framework.Cursor = Cursors.Hand;
            framework.ToolTip = toolTip;
        }
        element.PreviewMouseLeftButtonDown += (_, e) =>
        {
            if (e.ClickCount < 2 || (!attached && main_object_navigation_current?.Invoke() != true) || !ReferenceEquals(data, owner.Data))
                return;
            if (owner.SplitResourceEditor.IsAncestorOf(element))
                owner.open_asset_in_active_pane(resource, true);
            else
                owner.ChangeSelection(resource, true);
            e.Handled = true;
        };
    }
}
