using System;
using System.Collections;
using System.Collections.Generic;
using System.ComponentModel;
using System.Linq;
using System.Reflection;
using System.Text.RegularExpressions;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Data;
using System.Windows.Threading;
using UndertaleModLib;
using UndertaleModLib.Models;

namespace UndertaleModTool;

internal sealed partial class gm_dock_layout
{
    private readonly MainWindow owner;
    private readonly StackPanel content;
    private object lastSelection;
    private INotifyPropertyChanged observedResource;
    private bool refreshQueued;
    private bool refresh_deferred;
    private UndertaleData inspected_data;
    private bool attached;
    internal FrameworkElement Body { get; }
    private static readonly string[] InspectorPropertyNames =
    {
        "Width", "Height", "OriginX", "OriginY", "Depth", "Speed",
        "Visible", "Solid", "Persistent", "UsesPhysics", "Volume", "Pitch",
        "Loop", "PlaybackSpeed", "Sprite", "TextureMaskId", "ParentId", "AudioGroup"
    };
    internal gm_dock_layout(MainWindow owner, gm_dock_layout pin_host = null)
    {
        this.owner = owner;
        this.pin_host = pin_host;
        active_body = CreateInspectorBody(out content);
        inspector_root.Children.Add(active_body);
        Body = inspector_root;
        PropertyChangedEventManager.AddHandler(Settings.Instance, room_preview_setting_changed, nameof(Settings.InspectorRoomPreview));
        content.IsKeyboardFocusWithinChanged += (_, _) =>
        {
            if (attached && !content.IsKeyboardFocusWithin && refresh_deferred)
            {
                refresh_deferred = false;
                resource_changed(lastSelection, null);
            }
        };
    }

    internal void Attach()
    {
        if (attached)
            return;
        attached = true;
        inspected_data = owner.Data;
        owner.MainTree.SelectedItemChanged += selection_changed;
        owner.PropertyChanged += owner_changed;
        owner.PreviewKeyDown += step_preview;
        refresh_inspector(true);
        restore_pin();
    }

    internal void Detach()
    {
        if (!attached)
            return;
        restore_room_inspector();
        suspend_pin();
        clear_pin();
        attached = false;
        refresh_deferred = false;
        inspected_data = null;
        owner.MainTree.SelectedItemChanged -= selection_changed;
        owner.PropertyChanged -= owner_changed;
        owner.PreviewKeyDown -= step_preview;
        preview_sprite = null;
        preview_frame = 0;
        preview_image = null;
        preview_frame_label = null;
        observe_resource(null);
        content.Children.Clear();
        lastSelection = null;
        refresh_pin_buttons();
    }

    private void selection_changed(object sender, RoutedPropertyChangedEventArgs<object> e)
    {
        if (!IsMewMewSourceSelection(e.NewValue))
        {
            active_override = null;
            if (room_editor != null && !room_in_pinned)
            {
                var selected = find_inspectable(e.NewValue, owner.MainTree);
                room_metadata_from_asset = selected is UndertaleResource && !ReferenceEquals(selected, room_editor.DataContext);
                room_metadata_selection = room_metadata_from_asset ? selected : room_selected_resource();
            }
            refresh_inspector(false);
        }
    }

    private void owner_changed(object sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName == nameof(MainWindow.Data))
        {
            if (!ReferenceEquals(inspected_data, owner.Data))
            {
                restore_room_inspector();
                inspected_data = owner.Data;
                clear_pin();
                observe_resource(null);
                lastSelection = null;
                preview_sprite = null;
                preview_frame = 0;
                preview_image = null;
                preview_frame_label = null;
                content.Children.Clear();
            }
            refresh_inspector(true);
        }
    }

    private void observe_resource(object selected)
    {
        if (ReferenceEquals(observedResource, selected))
            return;
        if (observedResource != null)
            observedResource.PropertyChanged -= resource_changed;
        refresh_deferred = false;
        observedResource = selected as INotifyPropertyChanged;
        if (observedResource != null)
            observedResource.PropertyChanged += resource_changed;
    }

    private void resource_changed(object sender, PropertyChangedEventArgs e)
    {
        if (!attached || refreshQueued)
            return;
        refreshQueued = true;
        owner.Dispatcher.BeginInvoke(new Action(() =>
        {
            refreshQueued = false;
            if (!attached || !ReferenceEquals(lastSelection, sender))
                return;
            if (content.IsKeyboardFocusWithin)
            {
                refresh_deferred = true;
                return;
            }
            refresh_deferred = false;
            refresh_inspector(true);
        }), DispatcherPriority.Background);
    }

    internal bool show_code_res(object resource, bool visible)
    {
        if (!attached || owner.Data == null || resource is not UndertaleObject ||
            (visible && (ReferenceEquals(resource, lastSelection) || ReferenceEquals(resource, pin_history.Current))))
            return false;
        active_override = resource;
        refresh_inspector(true);
        return true;
    }

    private void room_preview_setting_changed(object sender, PropertyChangedEventArgs e)
    {
        if (attached)
            refresh_inspector(true);
    }

    internal void invalidate_room_preview()
    {
        foreach (var preview in content.Children.OfType<InspectorRoomPreview>())
            preview.invalidate();
        pinned_view?.invalidate_room_preview();
    }

    private void refresh_inspector(bool force)
    {
        object selected = owner.Data == null ? null : pin_host != null
            ? pinned_selection
            : active_override ?? find_inspectable(owner.MainTree.SelectedItem, owner.MainTree);
        if (room_editor != null && !room_in_pinned)
        {
            selected = active_override ?? room_metadata_selection;
            update_room_details(selected);
            if (selected == null)
            {
                lastSelection = room_editor.DataContext;
                observe_resource(null);
                content.Children.Clear();
                refresh_pin_buttons();
                return;
            }
        }
        if (IsMewMewSourceSelection(selected))
            return;
        if (!force && ReferenceEquals(selected, lastSelection))
            return;
        lastSelection = selected;
        observe_resource(selected);
        refresh_pin_buttons();
        if (selected is UndertaleSound retainedSound &&
            content.Children.OfType<UndertaleSoundEditor>().Any(editor => ReferenceEquals(editor.DataContext, retainedSound)))
        {
            if (content.Children.OfType<TextBlock>().FirstOrDefault() is TextBlock heading)
                heading.Text = GetDisplayName(retainedSound);
            return;
        }
        if (selected is UndertaleBackground retainedTileSet &&
            content.Children.OfType<UndertaleBackgroundEditor>().Any(editor => ReferenceEquals(editor.DataContext, retainedTileSet)))
        {
            if (content.Children.OfType<TextBlock>().FirstOrDefault() is TextBlock heading)
                heading.Text = GetDisplayName(retainedTileSet);
            return;
        }
        var room_preview = content.Children.OfType<InspectorRoomPreview>()
            .FirstOrDefault(view => ReferenceEquals(view.Room, selected));
        if (!ReferenceEquals(preview_sprite, selected))
        {
            preview_sprite = selected as UndertaleSprite;
            preview_frame = 0;
        }
        preview_image = null;
        preview_frame_label = null;
        content.Children.Clear();
        if (selected == null)
            return;
        string displayName = GetDisplayName(selected);
        BindingBase nameBinding = selected is UndertaleCode
            ? GmlDisplayNameConverter.GmlNameBinding(new Binding("Name.Content") { Source = selected })
            : selected is UndertaleScript ? new Binding("Name.Content") { Source = selected } : null;
        AddInspectorHeading(content, string.IsNullOrWhiteSpace(displayName) ? selected.GetType().Name : displayName, nameBinding);
        AddOpenEditorButton(selected);
        AddExportButton(selected);
        double labelWidth = selected is UndertaleSprite ? 100 : 86;
        AddInspectorRow(content, "Type", GetFriendlyTypeName(selected.GetType()), labelWidth: labelWidth);
        if (selected is UndertaleResource resource && owner.Data is UndertaleData data)
        {
            int assetId = data.IndexOf(resource, panicIfInvalid: false);
            if (assetId >= 0)
                AddInspectorRow(content, "Asset ID", assetId.ToString(System.Globalization.CultureInfo.InvariantCulture), labelWidth: labelWidth);
        }
        if (selected is UndertaleSprite sprite)
            add_sprite_controls(sprite);
        if (selected is UndertaleSound sound)
        {
            var editor = new UndertaleSoundEditor { DataContext = sound, HorizontalAlignment = HorizontalAlignment.Stretch };
            SoundViewer.configure_inspector_layout(editor);
            content.Children.Add(editor);
            return;
        }
        if (selected is UndertaleBackground tileSet && owner.Data?.IsVersionAtLeast(2, 0) == true)
        {
            content.Children.Add(new UndertaleBackgroundEditor { DataContext = tileSet, HorizontalAlignment = HorizontalAlignment.Stretch });
            return;
        }
        if (selected is UndertaleGameObject gameObject)
        {
            add_object_controls(gameObject);
            return;
        }
        var seen = new HashSet<string>(StringComparer.Ordinal);
        foreach (string propertyName in InspectorPropertyNames)
        {
            if (selected is UndertaleSprite && propertyName is "OriginX" or "OriginY" or "Width" or "Height")
                continue;
            if (!read_prop(selected, propertyName, out object value) || value == null)
                continue;
            string formatted = FormatValue(value);
            if (string.IsNullOrWhiteSpace(formatted))
                continue;
            AddInspectorRow(content, FriendlyPropertyName(propertyName), formatted, labelWidth: labelWidth);
            seen.Add(propertyName);
        }
        if (seen.Count == 0 && selected is not UndertaleSprite)
            AddInspectorRow(content, "Value", FormatValue(selected), nameBinding);

        if (Settings.Instance.InspectorRoomPreview && selected is UndertaleRoom room)
            content.Children.Add(room_preview ?? new InspectorRoomPreview(room));

        if (selected is UndertaleCode event_code &&
            NativeObjectSearchScope.find_owner(owner.Data, event_code)?.Sprite is UndertaleSprite event_sprite)
        {
            var preview = object_preview(event_sprite);
            if (preview != null)
                content.Children.Add(preview);
        }
    }

    private void AddExportButton(object selected)
    {
        var action = AssetQuickExport.GetAssetQuickExportAction(owner, selected);
        if (action.Run == null || owner.Data is not UndertaleData data)
            return;
        var button = CreateDockButton(action.Title);
        button.ToolTip = action.ToolTip;
        button.IsEnabled = action.Enabled;
        button.HorizontalAlignment = HorizontalAlignment.Stretch;
        button.Margin = new Thickness(0, 0, 0, 8);
        button.Click += async (_, _) =>
        {
            if (!attached || !ReferenceEquals(lastSelection, selected) || !ReferenceEquals(owner.Data, data))
                return;
            var current = AssetQuickExport.GetAssetQuickExportAction(owner, selected);
            if (current.Enabled && current.Run != null)
                await current.Run();
        };
        content.Children.Add(button);
    }

    private void AddOpenEditorButton(object selected)
    {
        if (owner.has_active_resolve)
            return;
        var button = CreateDockButton("Open Editor");
        button.HorizontalAlignment = HorizontalAlignment.Stretch;
        button.Margin = new Thickness(0, 0, 0, 8);
        button.Click += (_, _) =>
        {
            try
            {
                owner.open_asset_in_active_pane(selected, false);
            }
            catch (Exception ex)
            {
                System.Diagnostics.Debug.WriteLine("[MMMT Inspector] Open Editor failed: " + ex);
                owner.ShowError("Could not open the editor for this resource.\n\n" + ex.Message, "Open Editor Failed");
            }
        };
        content.Children.Add(button);
    }

    internal static TabControl CreateDockTabs(string header, FrameworkElement content, Action closeAction)
    {
        var tabs = new TabControl
        {
            Margin = new Thickness(2),
            Padding = new Thickness(0),
            BorderThickness = new Thickness(1)
        };
        tabs.SetResourceReference(Control.BackgroundProperty, SystemColors.WindowBrushKey);
        tabs.SetResourceReference(Control.ForegroundProperty, SystemColors.ControlTextBrushKey);
        tabs.SetResourceReference(Control.BorderBrushProperty, SystemColors.ControlDarkBrushKey);
        tabs.Template = CreateDockTabControlTemplate();
        tabs.ItemContainerStyle = CreateDockTabItemStyle();

        var headerPanel = new DockPanel { LastChildFill = true };
        var close = CreateDockButton("×", 23, 23);
        close.Width = close.Height = 23;
        close.Padding = new Thickness(0);
        close.Margin = new Thickness(6, 0, 0, 0);
        close.ToolTip = "Hide " + header;
        if (header == "Asset Browser")
            asset_browser_text.bind(close, FrameworkElement.ToolTipProperty, "Hide " + header);
        close.Click += (_, e) =>
        {
            e.Handled = true;
            closeAction?.Invoke();
        };
        DockPanel.SetDock(close, Dock.Right);
        headerPanel.Children.Add(close);
        var title = new TextBlock
        {
            Text = header,
            VerticalAlignment = VerticalAlignment.Center,
            TextTrimming = TextTrimming.CharacterEllipsis
        };
        title.SetResourceReference(TextBlock.ForegroundProperty, SystemColors.ControlTextBrushKey);
        if (header == "Asset Browser")
            asset_browser_text.bind(title, TextBlock.TextProperty, header);
        headerPanel.Children.Add(title);

        var item = new TabItem
        {
            Header = headerPanel,
            Content = content,
            IsSelected = true,
            Padding = new Thickness(7, 2, 4, 2)
        };
        tabs.Items.Add(item);
        return tabs;
    }

    private static ControlTemplate CreateDockTabControlTemplate()
    {
        var template = new ControlTemplate(typeof(TabControl));
        var root = new FrameworkElementFactory(typeof(DockPanel));
        root.SetValue(DockPanel.LastChildFillProperty, true);
        root.SetValue(Panel.BackgroundProperty, new DynamicResourceExtension(SystemColors.WindowBrushKey));

        var headers = new FrameworkElementFactory(typeof(WrapPanel));
        headers.SetValue(WrapPanel.OrientationProperty, Orientation.Horizontal);
        headers.SetValue(DockPanel.DockProperty, Dock.Top);
        headers.SetValue(Panel.IsItemsHostProperty, true);
        headers.SetValue(Panel.BackgroundProperty, new DynamicResourceExtension(SystemColors.ControlBrushKey));
        root.AppendChild(headers);

        var body = new FrameworkElementFactory(typeof(Border));
        body.SetValue(Border.BackgroundProperty, new DynamicResourceExtension(SystemColors.WindowBrushKey));
        body.SetValue(Border.BorderBrushProperty, new DynamicResourceExtension(SystemColors.ControlDarkBrushKey));
        body.SetValue(Border.BorderThicknessProperty, new Thickness(1, 0, 1, 1));
        var presenter = new FrameworkElementFactory(typeof(ContentPresenter));
        presenter.SetBinding(ContentPresenter.ContentProperty, new Binding("SelectedContent") { RelativeSource = RelativeSource.TemplatedParent });
        presenter.SetBinding(ContentPresenter.ContentTemplateProperty, new Binding("SelectedContentTemplate") { RelativeSource = RelativeSource.TemplatedParent });
        body.AppendChild(presenter);
        root.AppendChild(body);
        template.VisualTree = root;
        return template;
    }

    private static Style CreateDockTabItemStyle()
    {
        var style = new Style(typeof(TabItem));
        style.Setters.Add(new Setter(Control.BackgroundProperty, new DynamicResourceExtension(SystemColors.ControlBrushKey)));
        style.Setters.Add(new Setter(Control.ForegroundProperty, new DynamicResourceExtension(SystemColors.ControlTextBrushKey)));
        style.Setters.Add(new Setter(Control.BorderBrushProperty, new DynamicResourceExtension(SystemColors.ControlDarkBrushKey)));
        var template = new ControlTemplate(typeof(TabItem));
        var border = new FrameworkElementFactory(typeof(Border));
        border.SetBinding(Border.BackgroundProperty, new Binding("Background") { RelativeSource = RelativeSource.TemplatedParent });
        border.SetBinding(Border.BorderBrushProperty, new Binding("BorderBrush") { RelativeSource = RelativeSource.TemplatedParent });
        border.SetValue(Border.BorderThicknessProperty, new Thickness(0, 0, 0, 2));
        var presenter = new FrameworkElementFactory(typeof(ContentPresenter));
        presenter.SetBinding(ContentPresenter.ContentProperty, new Binding("Header") { RelativeSource = RelativeSource.TemplatedParent });
        presenter.SetBinding(FrameworkElement.MarginProperty, new Binding("Padding") { RelativeSource = RelativeSource.TemplatedParent });
        border.AppendChild(presenter);
        template.VisualTree = border;
        var selected = new Trigger { Property = TabItem.IsSelectedProperty, Value = true };
        selected.Setters.Add(new Setter(Control.BackgroundProperty, new DynamicResourceExtension(SystemColors.ControlLightBrushKey)));
        selected.Setters.Add(new Setter(Control.BorderBrushProperty, new DynamicResourceExtension(SystemColors.HighlightBrushKey)));
        template.Triggers.Add(selected);
        var hover = new Trigger { Property = UIElement.IsMouseOverProperty, Value = true };
        hover.Setters.Add(new Setter(Control.BackgroundProperty, new DynamicResourceExtension(SystemColors.ControlLightBrushKey)));
        template.Triggers.Add(hover);
        style.Setters.Add(new Setter(Control.TemplateProperty, template));
        return style;
    }

    private static Border CreateInspectorBody(out StackPanel content)
    {
        content = new StackPanel { Margin = new Thickness(6) };
        var scroll = new ScrollViewer
        {
            VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
            HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled,
            Content = content
        };
        var body = new Border { Child = scroll };
        body.SetResourceReference(Border.BackgroundProperty, SystemColors.WindowBrushKey);
        body.SetResourceReference(Border.BorderBrushProperty, SystemColors.ControlDarkBrushKey);
        return body;
    }

    internal static Button CreateDockButton(string text, double minWidth = 0, double minHeight = 23)
    {
        var button = new Button
        {
            Content = text,
            BorderThickness = new Thickness(1),
            Padding = new Thickness(7, 3, 7, 3),
            MinHeight = minHeight,
            MinWidth = minWidth
        };
        button.SetResourceReference(Control.BackgroundProperty, SystemColors.ControlBrushKey);
        button.SetResourceReference(Control.ForegroundProperty, SystemColors.ControlTextBrushKey);
        button.SetResourceReference(Control.BorderBrushProperty, SystemColors.ControlDarkBrushKey);
        button.Template = NativeTheme.CreateMewMewButtonTemplate(dockChrome: true, disabledOpacity: null);
        return button;
    }

    private static bool IsMewMewSourceSelection(object selected)
    {
        if (selected is TreeViewItem item)
            selected = item.DataContext;
        if (selected is not UndertaleString value)
            return false;
        string content = value.Content;
        return content != null &&
            (content.StartsWith("mewsrc:1:", StringComparison.Ordinal) ||
             content.StartsWith("mewsrc:2:", StringComparison.Ordinal));
    }

    internal static UndertaleResource get_room_paint_resource(MainWindow window)
    {
        if (window?.MainTree == null)
            return null;
        return find_inspectable(window.MainTree.SelectedItem, window.MainTree) as UndertaleResource;
    }

    private static object find_inspectable(object selected, TreeView tree)
    {
        if (selected is TreeViewItem treeItem)
        {
            if (AssetCollections.get_selected_resource(treeItem) is UndertaleNamedResource resource)
                return resource;
            object context = treeItem.DataContext;
            if (context == null || ReferenceEquals(context, tree?.DataContext) || context is UndertaleData)
                return null;
            selected = context;
        }
        return selected is UndertaleObject ? selected : null;
    }

    private static void AddInspectorHeading(StackPanel content, string text, BindingBase nameBinding = null)
    {
        var heading = new TextBlock
        {
            Text = text,
            FontSize = 14,
            FontWeight = FontWeights.SemiBold,
            Margin = new Thickness(0, 0, 0, 8),
            TextWrapping = TextWrapping.Wrap
        };
        if (nameBinding != null)
            heading.SetBinding(TextBlock.TextProperty, nameBinding);
        heading.SetResourceReference(TextBlock.ForegroundProperty, SystemColors.ControlTextBrushKey);
        content.Children.Add(heading);
    }

    private static void AddInspectorRow(StackPanel content, string label, string value, BindingBase valueBinding = null, double labelWidth = 86)
    {
        var row = new Grid { Margin = new Thickness(0, 0, 0, 5) };
        row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(labelWidth) });
        row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        var name = new TextBlock
        {
            Text = label,
            FontWeight = FontWeights.SemiBold,
            Margin = new Thickness(0, 0, 7, 0),
            VerticalAlignment = VerticalAlignment.Top
        };
        var valueText = new TextBlock
        {
            Text = value,
            TextWrapping = TextWrapping.Wrap,
            VerticalAlignment = VerticalAlignment.Top
        };
        if (valueBinding != null)
            valueText.SetBinding(TextBlock.TextProperty, valueBinding);
        name.SetResourceReference(TextBlock.ForegroundProperty, SystemColors.ControlTextBrushKey);
        valueText.SetResourceReference(TextBlock.ForegroundProperty, SystemColors.ControlTextBrushKey);
        Grid.SetColumn(name, 0);
        Grid.SetColumn(valueText, 1);
        row.Children.Add(name);
        row.Children.Add(valueText);
        content.Children.Add(row);
    }

    private static bool read_prop(object target, string name, out object value)
    {
        value = null;
        try
        {
            PropertyInfo property = target?.GetType().GetProperty(name, BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance);
            if (property == null || property.GetIndexParameters().Length != 0)
                return false;
            value = property.GetValue(target);
            return true;
        }
        catch
        {
            return false;
        }
    }

    private static string GetDisplayName(object value)
    {
        if (value == null)
            return "";
        if (value is UndertaleString undertaleString)
            return undertaleString.Content ?? "";
        if (value is string text)
            return text;
        if (read_prop(value, "Name", out object name) && name != null && !ReferenceEquals(name, value))
        {
            string formatted = FormatValue(name);
            if (!string.IsNullOrWhiteSpace(formatted))
                return formatted;
        }
        return "";
    }

    private static string FormatValue(object value)
    {
        if (value == null)
            return "(none)";
        if (value is UndertaleString undertaleString)
            return undertaleString.Content ?? "";
        if (value is string text)
            return text;
        if (value is bool boolean)
            return boolean ? "True" : "False";
        if (value is Enum)
            return value.ToString();
        if (value is ICollection collection)
            return collection.Count + (collection.Count == 1 ? " item" : " items");
        if (value is IFormattable formattable && (value.GetType().IsPrimitive || value is decimal))
            return formattable.ToString(null, System.Globalization.CultureInfo.InvariantCulture);

        if (read_prop(value, "Resource", out object resource) && resource != null && !ReferenceEquals(resource, value))
            return FormatValue(resource);
        if (read_prop(value, "Content", out object content) && content is string contentText)
            return contentText;
        if (read_prop(value, "Name", out object name) && name != null && !ReferenceEquals(name, value))
        {
            string nestedName = FormatValue(name);
            if (!string.IsNullOrWhiteSpace(nestedName))
                return nestedName;
        }
        return value.ToString() ?? "";
    }

    private static string GetFriendlyTypeName(Type type)
    {
        string name = type?.Name ?? "Asset";
        if (name.StartsWith("Undertale", StringComparison.Ordinal))
            name = name.Substring("Undertale".Length);
        return Regex.Replace(name, "([a-z0-9])([A-Z])", "$1 $2");
    }

    private static string FriendlyPropertyName(string name)
    {
        return Regex.Replace(name, "([a-z0-9])([A-Z])", "$1 $2")
            .Replace("Id", "", StringComparison.Ordinal)
            .Trim();
    }
}

