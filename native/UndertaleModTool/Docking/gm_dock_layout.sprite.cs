using System;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Media;
using UndertaleModLib;
using UndertaleModLib.Models;

namespace UndertaleModTool;

internal sealed partial class gm_dock_layout
{
    private UndertaleSprite preview_sprite;
    private int preview_frame;
    private Image preview_image;
    private TextBlock preview_frame_label;

    private void step_preview(object sender, KeyEventArgs e)
    {
        if (e.Handled)
            return;
        if (pinned_view?.Body.IsKeyboardFocusWithin == true)
        {
            pinned_view.step_preview_core(e);
            return;
        }
        step_preview_core(e);
        if (!e.Handled && !content.IsKeyboardFocusWithin)
            pinned_view?.step_preview_core(e);
    }

    private void step_preview_core(KeyEventArgs e)
    {
        if (!attached || !Body.IsVisible || Keyboard.Modifiers != ModifierKeys.None ||
            (e.Key != Key.Left && e.Key != Key.Right) || preview_image?.IsVisible != true ||
            !shows_sprite(preview_sprite))
            return;

        DependencyObject current = Keyboard.FocusedElement as DependencyObject;
        for (int depth = 0; current != null && depth < 80; depth++)
        {
            if (current is TextBoxBase or PasswordBox or ComboBox or ComboBoxItem or ListBox or ListBoxItem or
                DataGrid or Slider or ScrollBar or MenuItem or ICSharpCode.AvalonEdit.Editing.TextArea or
                ICSharpCode.AvalonEdit.TextEditor || current.GetType().FullName is "UndertaleModTool.UndertaleCodeEditor" or "UndertaleModTool.UndertaleRoomEditor")
                return;
            current = current is Visual || current is System.Windows.Media.Media3D.Visual3D
                ? VisualTreeHelper.GetParent(current) : LogicalTreeHelper.GetParent(current);
        }

        int count = preview_sprite.Textures?.Count ?? 0;
        if (count < 2)
            return;
        int direction = e.Key == Key.Left ? -1 : 1;
        int index = Math.Clamp(preview_frame, 0, count - 1);
        for (int i = 1; i < count; i++)
        {
            index = (index + direction + count) % count;
            var preview = sprite_preview.get_preview(preview_sprite, index);
            if (preview == null)
                continue;
            preview_frame = index;
            preview_image.Source = preview;
            if (preview_frame_label != null)
                preview_frame_label.Text = $"{index + 1}/{count}";
            double scale = Math.Min(2.0, Math.Min(216.0 / Math.Max(1, preview.PixelWidth),
                                                 150.0 / Math.Max(1, preview.PixelHeight)));
            preview_image.Width = Math.Max(1, preview.PixelWidth * scale);
            preview_image.Height = Math.Max(1, preview.PixelHeight * scale);
            e.Handled = true;
            return;
        }
    }

    private void add_sprite_controls(UndertaleSprite sprite)
    {
        if (sprite == null)
            return;

        int count = sprite.Textures?.Count ?? 0;
        preview_frame = count > 0
            ? Math.Clamp(preview_frame, 0, count - 1)
            : 0;
        var preview = sprite_preview.get_preview(sprite, preview_frame);
        if (preview != null)
        {
            double scale = Math.Min(2.0, Math.Min(216.0 / Math.Max(1, preview.PixelWidth),
                                                 150.0 / Math.Max(1, preview.PixelHeight)));
            var image = new Image
            {
                Source = preview,
                Width = Math.Max(1, preview.PixelWidth * scale),
                Height = Math.Max(1, preview.PixelHeight * scale),
                Stretch = Stretch.Uniform,
                HorizontalAlignment = HorizontalAlignment.Left,
                Margin = new Thickness(0, 5, 0, 8),
                SnapsToDevicePixels = true
            };
            RenderOptions.SetBitmapScalingMode(image, BitmapScalingMode.NearestNeighbor);
            preview_image = image;
            content.Children.Add(image);
        }

        if (count > 0)
        {
            var frameLabel = new TextBlock
            {
                Text = $"{preview_frame + 1}/{count}",
                VerticalAlignment = VerticalAlignment.Center
            };
            frameLabel.SetResourceReference(TextBlock.ForegroundProperty, SystemColors.ControlTextBrushKey);
            preview_frame_label = frameLabel;
            content.Children.Add(sprite_field("Frame", frameLabel));
        }

        string summary = sprite.Width.ToString(System.Globalization.CultureInfo.InvariantCulture) +
            " × " + sprite.Height.ToString(System.Globalization.CultureInfo.InvariantCulture);
        AddInspectorRow(content, "Size", summary, labelWidth: 100);
        add_texture_group(sprite);
        add_origins(sprite);
        add_bbox_mode(sprite);
        add_speed_controls(sprite);
    }

    private Grid sprite_field(string title, UIElement control)
    {
        var row = new Grid { Margin = new Thickness(0, 0, 0, 5) };
        row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(100) });
        row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        var label = new TextBlock
        {
            Text = title,
            FontWeight = FontWeights.SemiBold,
            Margin = new Thickness(0, 0, 6, 0),
            VerticalAlignment = VerticalAlignment.Center,
            TextWrapping = TextWrapping.Wrap
        };
        label.SetResourceReference(TextBlock.ForegroundProperty, SystemColors.ControlTextBrushKey);
        Grid.SetColumn(label, 0);
        Grid.SetColumn(control, 1);
        row.Children.Add(label);
        row.Children.Add(control);
        return row;
    }

    private bool shows_sprite(UndertaleSprite sprite) =>
        attached && ReferenceEquals(lastSelection, sprite) && owner.Data?.Sprites?.Contains(sprite) == true;

    private void add_texture_group(UndertaleSprite sprite)
    {
        UndertaleData data = owner.Data;
        if (data?.TextureGroupInfo == null)
            return;

        var groups = data.TextureGroupInfo.ToList();
        var selector = new ComboBoxDark();
        selector.MinWidth = 0;
        selector.HorizontalAlignment = HorizontalAlignment.Stretch;
        selector.SetResourceReference(Control.ForegroundProperty, SystemColors.ControlTextBrushKey);
        selector.SetResourceReference(Control.BackgroundProperty, SystemColors.ControlBrushKey);
        selector.ToolTip = "Move this sprite to a different GameMaker texture group.";
        selector.Items.Add("(No texture group)");
        foreach (var group in groups)
            selector.Items.Add(group.Name?.Content ?? "(Unnamed group)");

        bool updating = false;
        void refresh_selection()
        {
            updating = true;
            try
            {
                UndertaleTextureGroupInfo current = SpriteTextureGroup.get(data, sprite);
                int index = current == null ? 0 : groups.FindIndex(group => ReferenceEquals(group, current)) + 1;
                selector.SelectedIndex = Math.Max(0, index);
                selector.IsEnabled = groups.Count > 0;
            }
            finally
            {
                updating = false;
            }
        }

        selector.SelectionChanged += (_, _) =>
        {
            if (updating || !shows_sprite(sprite) || selector.SelectedIndex < 0)
                return;
            UndertaleTextureGroupInfo destination = selector.SelectedIndex == 0
                ? null
                : groups[selector.SelectedIndex - 1];
            try
            {
                SpriteTextureGroup.set(data, sprite, destination);
                owner.Project?.MarkAssetForExport(sprite);
            }
            catch (Exception ex)
            {
                MessageBoxExtensions.ShowMewMewDialog(owner,
                    "Texture group could not be changed:\n" + ex.Message,
                    "Mew Mew Sprite Inspector", MessageBoxButton.OK, MessageBoxImage.Error);
                refresh_selection();
            }
        };

        refresh_selection();
        content.Children.Add(sprite_field("Texture group", selector));
    }

    private void add_bbox_mode(UndertaleSprite sprite)
    {
        var choices = new ComboBoxDark();
        choices.MinWidth = 0;
        choices.HorizontalAlignment = HorizontalAlignment.Stretch;
        choices.SetResourceReference(Control.ForegroundProperty, SystemColors.ControlTextBrushKey);
        choices.SetResourceReference(Control.BackgroundProperty, SystemColors.ControlBrushKey);
        choices.Items.Add(new ComboBoxItem { Content = "Automatic", Tag = (uint)0 });
        choices.Items.Add(new ComboBoxItem { Content = "Full Image", Tag = (uint)1 });
        choices.Items.Add(new ComboBoxItem { Content = "Manual", Tag = (uint)2 });
        if (sprite.BBoxMode > 2)
            choices.Items.Add(new ComboBoxItem { Content = "Unknown (" + sprite.BBoxMode + ")", Tag = sprite.BBoxMode });
        foreach (ComboBoxItem option in choices.Items)
            if (option.Tag is uint mode && mode == sprite.BBoxMode)
            {
                choices.SelectedItem = option;
                break;
            }
        choices.ToolTip = "Choose the collision bounding box mode.";
        choices.SelectionChanged += (_, _) =>
        {
            if (shows_sprite(sprite) && choices.SelectedItem is ComboBoxItem option &&
                option.Tag is uint value && value <= 2 && value != sprite.BBoxMode)
            {
                sprite.BBoxMode = value;
                owner.Project?.MarkAssetForExport(sprite);
            }
        };
        content.Children.Add(sprite_field("BBox mode", choices));
    }

    private void add_speed_controls(UndertaleSprite sprite)
    {
        var special = new CheckBox
        {
            IsChecked = sprite.IsSpecialType,
            IsEnabled = !sprite.IsSpecialType && owner.Data?.IsGameMaker2() == true,
            VerticalAlignment = VerticalAlignment.Center,
            ToolTip = "Enable special sprite metadata and playback speed."
        };
        content.Children.Add(sprite_field("Is animated?", special));

        var version = new TextBoxDark
        {
            Text = sprite.SVersion.ToString(System.Globalization.CultureInfo.InvariantCulture),
            VerticalContentAlignment = VerticalAlignment.Center,
            HorizontalAlignment = HorizontalAlignment.Stretch
        };
        version.SetResourceReference(Control.ForegroundProperty, SystemColors.ControlTextBrushKey);
        version.SetResourceReference(Control.BackgroundProperty, SystemColors.ControlBrushKey);
        var versionRow = sprite_field("Version", version);
        content.Children.Add(versionRow);
        var spriteType = new ComboBoxDark();
        spriteType.MinWidth = 0;
        spriteType.HorizontalAlignment = HorizontalAlignment.Stretch;
        spriteType.SetResourceReference(Control.ForegroundProperty, SystemColors.ControlTextBrushKey);
        spriteType.SetResourceReference(Control.BackgroundProperty, SystemColors.ControlBrushKey);
        foreach (UndertaleSprite.SpriteType option in Enum.GetValues<UndertaleSprite.SpriteType>())
            spriteType.Items.Add(option);
        spriteType.SelectedItem = sprite.SSpriteType;
        spriteType.ToolTip = "Special sprite format (Normal, SWF, Spine, Vector).";
        spriteType.SelectionChanged += (_, _) =>
        {
            if (shows_sprite(sprite) && spriteType.SelectedItem is UndertaleSprite.SpriteType value)
            {
                sprite.SSpriteType = value;
                owner.Project?.MarkAssetForExport(sprite);
            }
        };
        version.LostKeyboardFocus += (_, _) =>
        {
            if (shows_sprite(sprite) && uint.TryParse(version.Text, out uint value))
            {
                sprite.SVersion = value;
                owner.Project?.MarkAssetForExport(sprite);
            }
            version.Text = sprite.SVersion.ToString(System.Globalization.CultureInfo.InvariantCulture);
        };
        var spriteTypeRow = sprite_field("Type", spriteType);
        content.Children.Add(spriteTypeRow);

        var speed = new TextBoxDark
        {
            Text = sprite.GMS2PlaybackSpeed.ToString("G9", System.Globalization.CultureInfo.InvariantCulture),
            VerticalContentAlignment = VerticalAlignment.Center,
            HorizontalAlignment = HorizontalAlignment.Stretch,
            ToolTip = "Animation playback speed."
        };
        speed.SetResourceReference(Control.ForegroundProperty, SystemColors.ControlTextBrushKey);
        speed.SetResourceReference(Control.BackgroundProperty, SystemColors.ControlBrushKey);
        var speedRow = sprite_field("Speed", speed);
        content.Children.Add(speedRow);

        var speedType = new ComboBoxDark();
        speedType.MinWidth = 0;
        speedType.HorizontalAlignment = HorizontalAlignment.Stretch;
        speedType.SetResourceReference(Control.ForegroundProperty, SystemColors.ControlTextBrushKey);
        speedType.SetResourceReference(Control.BackgroundProperty, SystemColors.ControlBrushKey);
        foreach (AnimSpeedType option in Enum.GetValues<AnimSpeedType>())
            speedType.Items.Add(option);
        speedType.SelectedItem = sprite.GMS2PlaybackSpeedType;
        speedType.ToolTip = "Frames per second or frames per game frame.";
        speedType.SelectionChanged += (_, _) =>
        {
            if (shows_sprite(sprite) && speedType.SelectedItem is AnimSpeedType value)
            {
                sprite.GMS2PlaybackSpeedType = value;
                owner.Project?.MarkAssetForExport(sprite);
            }
        };
        var typeRow = sprite_field("Speed type", speedType);
        content.Children.Add(typeRow);

        bool supportsSpeed = owner.Data?.GeneralInfo?.Major >= 2;
        void refresh_speed_visibility()
        {
            bool enabled = special.IsChecked == true;
            versionRow.Visibility = enabled ? Visibility.Visible : Visibility.Collapsed;
            spriteTypeRow.Visibility = enabled ? Visibility.Visible : Visibility.Collapsed;
            speedRow.Visibility = supportsSpeed && enabled ? Visibility.Visible : Visibility.Collapsed;
            typeRow.Visibility = speedRow.Visibility;
        }
        special.Checked += (_, _) =>
        {
            if (shows_sprite(sprite))
            {
                if (owner.Data?.IsGameMaker2() == true && !sprite.IsSpecialType)
                {
                    sprite.SVersion = owner.Data.IsVersionAtLeast(2, 3, 2) ? 3u : owner.Data.IsVersionAtLeast(2, 3) ? 2u : 1u;
                    sprite.IsSpecialType = true;
                    version.Text = sprite.SVersion.ToString(System.Globalization.CultureInfo.InvariantCulture);
                    special.IsEnabled = false;
                    owner.Project?.MarkAssetForExport(sprite);
                }
            }
            refresh_speed_visibility();
        };
        refresh_speed_visibility();

        void save_speed()
        {
            if (!shows_sprite(sprite))
                return;
            if (float.TryParse(speed.Text, System.Globalization.NumberStyles.Float,
                System.Globalization.CultureInfo.InvariantCulture, out float value) && float.IsFinite(value))
            {
                sprite.GMS2PlaybackSpeed = value;
                owner.Project?.MarkAssetForExport(sprite);
            }
            speed.Text = sprite.GMS2PlaybackSpeed.ToString("G9", System.Globalization.CultureInfo.InvariantCulture);
        }
        speed.LostKeyboardFocus += (_, _) => save_speed();
        speed.KeyDown += (_, e) =>
        {
            if (e.Key != Key.Enter)
                return;
            save_speed();
            Keyboard.ClearFocus();
            e.Handled = true;
        };
    }

    private void add_origins(UndertaleSprite sprite)
    {
        var fields = new Grid { HorizontalAlignment = HorizontalAlignment.Stretch };
        fields.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        fields.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(8) });
        fields.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });

        void add_coordinate(string axis, Func<int> read, Action<int> write)
        {
            var group = new Grid { VerticalAlignment = VerticalAlignment.Center };
            group.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            group.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            var caption = new TextBlock
            {
                Text = axis,
                VerticalAlignment = VerticalAlignment.Center,
                Margin = new Thickness(0, 0, 4, 0),
                FontWeight = FontWeights.SemiBold
            };
            caption.SetResourceReference(TextBlock.ForegroundProperty, SystemColors.ControlTextBrushKey);
            var input = new TextBoxDark
            {
                Text = read().ToString(System.Globalization.CultureInfo.InvariantCulture),
                HorizontalAlignment = HorizontalAlignment.Stretch,
                VerticalContentAlignment = VerticalAlignment.Center,
                ToolTip = "Origin " + axis + ". Enter a whole number."
            };
            input.SetResourceReference(Control.BackgroundProperty, SystemColors.ControlBrushKey);
            input.SetResourceReference(Control.ForegroundProperty, SystemColors.ControlTextBrushKey);
            void save()
            {
                if (!shows_sprite(sprite))
                    return;
                if (int.TryParse(input.Text, System.Globalization.NumberStyles.Integer,
                    System.Globalization.CultureInfo.InvariantCulture, out int value) && read() != value)
                {
                    write(value);
                    owner.Project?.MarkAssetForExport(sprite);
                }
                input.Text = read().ToString(System.Globalization.CultureInfo.InvariantCulture);
            }
            input.LostKeyboardFocus += (_, _) => save();
            input.KeyDown += (_, e) =>
            {
                if (e.Key != Key.Enter)
                    return;
                save();
                Keyboard.ClearFocus();
                e.Handled = true;
            };

            Grid.SetColumn(input, 1);
            group.Children.Add(caption);
            group.Children.Add(input);
            Grid.SetColumn(group, fields.Children.Count * 2);
            fields.Children.Add(group);
        }

        add_coordinate("X", () => sprite.OriginXWrapper, value => sprite.OriginXWrapper = value);
        add_coordinate("Y", () => sprite.OriginYWrapper, value => sprite.OriginYWrapper = value);

        content.Children.Add(sprite_field("Origin", fields));
    }

}
