using System;
using System.Collections.Generic;
using System.Linq;
using System.Runtime.CompilerServices;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Data;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Threading;

namespace UndertaleModTool;

internal static class NativeMenuTheme
{
    private sealed class MenuItemState
    {
        internal Style Original;
        internal Style Applied;
        internal bool PreferRightSubmenus;
    }

    private static readonly ConditionalWeakTable<MenuItem, MenuItemState> MainMenuHooks = new();
    private static readonly ConditionalWeakTable<Style, Dictionary<(MenuItemRole, bool), Style>> MenuStyles = new();
    private static readonly Dictionary<(MenuItemRole, bool), Style> DefaultMenuStyles = new();
    private static readonly List<WeakReference<Menu>> Menus = new();
    private static NativeTheme.Palette palette;
    private static bool gameMaker;
    private static Style separatorStyle;
    private static ControlTemplate contextTemplate;
    private static bool installed;

    internal static void RefreshMainMenuTheme(Settings settings)
    {
        var next = NativeTheme.current(settings);
        if (palette == next && gameMaker == settings.gm_appearance && installed)
            return;
        palette = next;
        gameMaker = settings.gm_appearance;
        MenuStyles.Clear();
        DefaultMenuStyles.Clear();
        separatorStyle = CreateMewMewSeparatorStyle(NativeTheme.brush(palette.Border));
        contextTemplate = CreateMewMewContextMenuTemplate(NativeTheme.brush(palette.Control), NativeTheme.brush(palette.Border));
        if (!installed)
        {
            installed = true;
            EventManager.RegisterClassHandler(typeof(Menu), FrameworkElement.LoadedEvent,
                new RoutedEventHandler((sender, _) =>
                {
                    if (sender is Menu menu)
                    {
                        if (!Menus.Any(entry => entry.TryGetTarget(out Menu existing) && ReferenceEquals(existing, menu)))
                            Menus.Add(new WeakReference<Menu>(menu));
                        ApplyMainMenuTheme(menu);
                    }
                }), true);
            EventManager.RegisterClassHandler(typeof(ContextMenu), ContextMenu.OpenedEvent,
                new RoutedEventHandler((sender, _) =>
                {
                    if (sender is ContextMenu menu)
                    {
                        ApplyMewMewContextMenuColors(menu);
                        menu.Dispatcher.BeginInvoke(new Action(() =>
                        {
                            if (menu.IsOpen)
                                ApplyGameMakerMenuStyleRecursive(menu.Items, false, false);
                        }), DispatcherPriority.Loaded);
                    }
                }), true);
            EventManager.RegisterClassHandler(typeof(MenuItem), MenuItem.SubmenuOpenedEvent,
                new RoutedEventHandler((sender, e) =>
                {
                    if (sender is MenuItem item && ReferenceEquals(e.Source, item))
                    {
                        ApplyMainMenuChildren(item);
                        item.Dispatcher.BeginInvoke(new Action(() =>
                        {
                            if (item.IsSubmenuOpen)
                                ApplyMainMenuChildren(item);
                        }), DispatcherPriority.Loaded);
                    }
                }), true);
            EventManager.RegisterClassHandler(typeof(MenuItem), FrameworkElement.LoadedEvent,
                new RoutedEventHandler((sender, _) =>
                {
                    if (sender is not MenuItem item || ItemsControl.ItemsControlFromItemContainer(item) is not (MenuBase or MenuItem))
                        return;
                    ItemsControl parent = ItemsControl.ItemsControlFromItemContainer(item);
                    while (parent is MenuItem parentItem)
                        parent = ItemsControl.ItemsControlFromItemContainer(parentItem);
                    bool preferRightSubmenus = parent is Menu || parent == null &&
                        MainMenuHooks.TryGetValue(item, out MenuItemState state) && state.PreferRightSubmenus;
                    ApplyMainMenuItemTheme(item, item.Role, preferRightSubmenus);
                }), true);
        }
        Menus.RemoveAll(entry => !entry.TryGetTarget(out _));
        foreach (var entry in Menus)
            if (entry.TryGetTarget(out Menu menu) && menu.IsLoaded)
                ApplyMainMenuTheme(menu);
    }

    private static void ApplyMainMenuTheme(Menu menu)
    {
        menu.Resources[typeof(Separator)] = separatorStyle;
        menu.Resources[MenuItem.SeparatorStyleKey] = separatorStyle;
        foreach (MenuItem item in menu.Items.OfType<MenuItem>())
        {
            ApplyMainMenuItemTheme(item, MenuItemRole.TopLevelHeader, true);
            ApplyMainMenuChildren(item);
        }
    }

    private static void ApplyMainMenuItemTheme(MenuItem item, MenuItemRole role, bool preferRightSubmenus)
    {
        var state = MainMenuHooks.GetValue(item, _ => new MenuItemState());
        if (state.Applied == null || !ReferenceEquals(item.Style, state.Applied))
            state.Original = item.Style ?? item.TryFindResource(item.GetType()) as Style;
        state.PreferRightSubmenus = preferRightSubmenus;
        bool topLevel = role is MenuItemRole.TopLevelHeader or MenuItemRole.TopLevelItem;
        var key = (topLevel ? MenuItemRole.TopLevelHeader : MenuItemRole.SubmenuItem, preferRightSubmenus);
        var styles = state.Original == null ? DefaultMenuStyles :
            MenuStyles.GetValue(state.Original, _ => new Dictionary<(MenuItemRole, bool), Style>());
        if (!styles.TryGetValue(key, out Style style))
        {
            style = topLevel ? CreateMewMewMainMenuHeaderStyle(state.Original) :
                CreateGameMakerMenuItemStyle(false, preferRightSubmenus: preferRightSubmenus, basedOn: state.Original);
            styles.Add(key, style);
        }
        if (ReferenceEquals(item.Style, style))
            return;
        state.Applied = style;
        item.ClearValue(Control.TemplateProperty);
        item.ClearValue(Control.BackgroundProperty);
        item.ClearValue(Control.ForegroundProperty);
        item.ClearValue(Control.BorderBrushProperty);
        item.ClearValue(FrameworkElement.MinHeightProperty);
        item.ClearValue(Control.PaddingProperty);
        item.Style = style;
        item.Padding = topLevel ? new Thickness(9, 3, 9, 3) : new Thickness(8, 4, 18, 4);
        if (!topLevel)
            item.MinHeight = 26;
    }

    private static void ApplyMainMenuChildren(MenuItem parent) => ApplyGameMakerMenuStyleRecursive(parent.Items, false,
        MainMenuHooks.TryGetValue(parent, out MenuItemState state) && state.PreferRightSubmenus);

    private static void ApplyGameMakerMenuStyleRecursive(ItemCollection items, bool roomy, bool preferRightSubmenus)
    {
        foreach (object raw in items)
        {
            if (raw is MenuItem item)
            {
                ApplyMainMenuItemTheme(item, MenuItemRole.SubmenuItem, preferRightSubmenus);
                if (item.Items.Count > 0)
                    ApplyGameMakerMenuStyleRecursive(item.Items, roomy, preferRightSubmenus);
            }
            else if (raw is Separator separator)
                separator.Style = separatorStyle;
        }
    }

    private static void ApplyMewMewContextMenuColors(ContextMenu menu)
    {
        var background = NativeTheme.brush(palette.Control);
        var border = NativeTheme.brush(palette.Border);
        var text = NativeTheme.brush(palette.Text);
        var muted = NativeTheme.brush(palette.GrayText);
        var hover = NativeTheme.brush(gameMaker ? palette.EditorSelection : palette.ControlLight);
        menu.Background = background;
        menu.Foreground = text;
        menu.BorderBrush = border;
        menu.BorderThickness = new Thickness(1);
        menu.Padding = new Thickness(2);
        menu.Template = contextTemplate;
        menu.Resources[SystemColors.MenuBrushKey] = background;
        menu.Resources[SystemColors.MenuTextBrushKey] = text;
        menu.Resources[SystemColors.ControlBrushKey] = background;
        menu.Resources[SystemColors.ControlTextBrushKey] = text;
        menu.Resources[SystemColors.HighlightBrushKey] = hover;
        menu.Resources[SystemColors.HighlightTextBrushKey] = text;
        menu.Resources[SystemColors.GrayTextBrushKey] = muted;
        menu.Resources[SystemColors.InactiveSelectionHighlightBrushKey] = hover;
        menu.Resources[typeof(Separator)] = separatorStyle;
        menu.Resources[MenuItem.SeparatorStyleKey] = separatorStyle;
        ApplyGameMakerMenuStyleRecursive(menu.Items, false, false);
    }

    private static Style CreateGameMakerMenuItemStyle(bool roomy, bool pinHeaderText = false, bool preferRightSubmenus = false, Style basedOn = null)
    {
        var palette = NativeTheme.current(Settings.Instance);
        var background = new SolidColorBrush(palette.Control);
        var text = new SolidColorBrush(palette.Text);
        var muted = new SolidColorBrush(palette.GrayText);
        var hover = new SolidColorBrush(Settings.Instance.gm_appearance ? palette.EditorSelection : palette.ControlLight);
        var borderBrush = new SolidColorBrush(palette.Border);
        foreach (var brush in new[] { background, text, muted, hover, borderBrush })
            if (brush.CanFreeze)
                brush.Freeze();

        var style = new Style(basedOn?.TargetType ?? typeof(MenuItem), basedOn);
        style.Setters.Add(new Setter(Control.BackgroundProperty, Brushes.Transparent));
        style.Setters.Add(new Setter(Control.ForegroundProperty, text));
        style.Setters.Add(new Setter(Control.PaddingProperty, roomy ? new Thickness(10, 6, 18, 6) : new Thickness(8, 4, 18, 4)));
        style.Setters.Add(new Setter(FrameworkElement.MinHeightProperty, roomy ? 30.0 : 26.0));
        style.Setters.Add(new Setter(Control.FocusVisualStyleProperty, null));
        style.Setters.Add(new Setter(Control.HorizontalContentAlignmentProperty, HorizontalAlignment.Stretch));

        var template = new ControlTemplate(typeof(MenuItem));
        var root = new FrameworkElementFactory(typeof(Grid));

        var surface = new FrameworkElementFactory(typeof(Border));
        surface.SetBinding(Border.BackgroundProperty, new Binding("Background") { RelativeSource = RelativeSource.TemplatedParent });
        surface.SetValue(Border.BorderBrushProperty, Brushes.Transparent);
        surface.SetValue(Border.BorderThicknessProperty, new Thickness(1));

        var contentGrid = new FrameworkElementFactory(typeof(DockPanel));
        contentGrid.SetValue(DockPanel.LastChildFillProperty, true);
        contentGrid.SetValue(System.Windows.Documents.TextElement.ForegroundProperty, text);
        contentGrid.SetValue(FrameworkElement.MarginProperty, new Thickness(1, 0, 1, 0));

        var check = new FrameworkElementFactory(typeof(TextBlock));
        check.Name = "CheckMark";
        check.SetValue(DockPanel.DockProperty, Dock.Left);
        check.SetValue(FrameworkElement.WidthProperty, 18.0);
        check.SetValue(TextBlock.TextProperty, "✓");
        check.SetValue(TextBlock.FontSizeProperty, 12.0);
        check.SetValue(TextBlock.ForegroundProperty, text);
        check.SetValue(FrameworkElement.HorizontalAlignmentProperty, HorizontalAlignment.Center);
        check.SetValue(FrameworkElement.VerticalAlignmentProperty, VerticalAlignment.Center);
        check.SetValue(UIElement.VisibilityProperty, Visibility.Collapsed);
        contentGrid.AppendChild(check);

        var icon = new FrameworkElementFactory(typeof(ContentPresenter));
        icon.Name = "IconPresenter";
        icon.SetValue(DockPanel.DockProperty, Dock.Left);
        icon.SetValue(ContentPresenter.ContentSourceProperty, "Icon");
        icon.SetValue(FrameworkElement.WidthProperty, 22.0);
        icon.SetValue(FrameworkElement.VerticalAlignmentProperty, VerticalAlignment.Center);
        icon.SetValue(FrameworkElement.HorizontalAlignmentProperty, HorizontalAlignment.Center);
        contentGrid.AppendChild(icon);

        var arrow = new FrameworkElementFactory(typeof(TextBlock));
        arrow.Name = "SubmenuArrow";
        arrow.SetValue(DockPanel.DockProperty, Dock.Right);
        arrow.SetValue(FrameworkElement.WidthProperty, 16.0);
        arrow.SetValue(TextBlock.TextProperty, "›");
        arrow.SetValue(TextBlock.FontSizeProperty, 15.0);
        arrow.SetValue(TextBlock.ForegroundProperty, muted);
        arrow.SetValue(FrameworkElement.HorizontalAlignmentProperty, HorizontalAlignment.Center);
        arrow.SetValue(FrameworkElement.VerticalAlignmentProperty, VerticalAlignment.Center);
        arrow.SetValue(UIElement.VisibilityProperty, Visibility.Collapsed);
        contentGrid.AppendChild(arrow);

        var gesture = new FrameworkElementFactory(typeof(TextBlock));
        gesture.Name = "GestureText";
        gesture.SetValue(DockPanel.DockProperty, Dock.Right);
        gesture.SetBinding(TextBlock.TextProperty, new Binding("InputGestureText") { RelativeSource = RelativeSource.TemplatedParent });
        gesture.SetValue(TextBlock.ForegroundProperty, muted);
        gesture.SetValue(FrameworkElement.VerticalAlignmentProperty, VerticalAlignment.Center);
        gesture.SetValue(FrameworkElement.MarginProperty, new Thickness(12, 0, 4, 0));
        contentGrid.AppendChild(gesture);

        FrameworkElementFactory header;
        if (pinHeaderText)
        {
            header = new FrameworkElementFactory(typeof(TextBlock));
            header.Name = "HeaderText";
            header.SetBinding(TextBlock.TextProperty, new Binding("Header") { RelativeSource = RelativeSource.TemplatedParent });
            header.SetValue(TextBlock.ForegroundProperty, text);
            header.SetValue(TextBlock.OpacityProperty, 1.0);
            header.SetValue(TextBlock.TextTrimmingProperty, TextTrimming.None);
        }
        else
        {
            header = new FrameworkElementFactory(typeof(ContentPresenter));
            header.Name = "HeaderPresenter";
            header.SetValue(ContentPresenter.ContentSourceProperty, "Header");
            header.SetValue(ContentPresenter.RecognizesAccessKeyProperty, true);
            header.SetBinding(System.Windows.Documents.TextElement.ForegroundProperty, new Binding("Foreground") { RelativeSource = RelativeSource.TemplatedParent });
            header.SetValue(UIElement.OpacityProperty, 1.0);
        }
        header.SetValue(FrameworkElement.VerticalAlignmentProperty, VerticalAlignment.Center);
        header.SetValue(FrameworkElement.MarginProperty, roomy ? new Thickness(5, 0, 8, 0) : new Thickness(4, 0, 8, 0));
        contentGrid.AppendChild(header);

        surface.AppendChild(contentGrid);
        root.AppendChild(surface);

        var popup = new FrameworkElementFactory(typeof(Popup));
        popup.Name = "PART_Popup";
        popup.SetValue(Popup.AllowsTransparencyProperty, true);
        popup.SetValue(Popup.FocusableProperty, false);
        if (preferRightSubmenus)
        {
            popup.SetValue(Popup.PlacementProperty, PlacementMode.Custom);
            popup.SetBinding(Popup.PlacementTargetProperty, new Binding
            {
                RelativeSource = RelativeSource.TemplatedParent
            });
            popup.SetValue(Popup.CustomPopupPlacementCallbackProperty,
                new CustomPopupPlacementCallback((popupSize, targetSize, offset) => new[]
                {
                    new CustomPopupPlacement(new Point(targetSize.Width + offset.X, offset.Y), PopupPrimaryAxis.Vertical),
                    new CustomPopupPlacement(new Point(-popupSize.Width + offset.X, offset.Y), PopupPrimaryAxis.Vertical)
                }));
        }
        else
            popup.SetValue(Popup.PlacementProperty, PlacementMode.Right);
        popup.SetBinding(Popup.IsOpenProperty, new Binding("IsSubmenuOpen")
        {
            RelativeSource = RelativeSource.TemplatedParent,
            Mode = BindingMode.TwoWay
        });

        var popupBorder = new FrameworkElementFactory(typeof(Border));
        popupBorder.SetValue(Border.BackgroundProperty, background);
        popupBorder.SetValue(Border.BorderBrushProperty, borderBrush);
        popupBorder.SetValue(Border.BorderThicknessProperty, new Thickness(1));
        popupBorder.SetValue(FrameworkElement.MarginProperty, new Thickness(1, 0, 0, 0));

        var scroll = new FrameworkElementFactory(typeof(ScrollViewer));
        scroll.SetValue(ScrollViewer.VerticalScrollBarVisibilityProperty, ScrollBarVisibility.Auto);
        scroll.SetValue(ScrollViewer.HorizontalScrollBarVisibilityProperty, ScrollBarVisibility.Disabled);
        scroll.SetValue(ScrollViewer.CanContentScrollProperty, true);
        var presenter = new FrameworkElementFactory(typeof(ItemsPresenter));
        scroll.AppendChild(presenter);
        popupBorder.AppendChild(scroll);
        var popupSurface = new FrameworkElementFactory(typeof(Grid));
        popupSurface.AppendChild(popupBorder);
        popup.AppendChild(popupSurface);
        root.AppendChild(popup);
        template.VisualTree = root;

        var checkedTrigger = new Trigger { Property = MenuItem.IsCheckedProperty, Value = true };
        checkedTrigger.Setters.Add(new Setter(UIElement.VisibilityProperty, Visibility.Visible, "CheckMark"));
        template.Triggers.Add(checkedTrigger);
        // oh my scrapped settings...
        var noIconTrigger = new Trigger { Property = MenuItem.IconProperty, Value = null };
        noIconTrigger.Setters.Add(new Setter(UIElement.VisibilityProperty, Visibility.Collapsed, "IconPresenter"));
        template.Triggers.Add(noIconTrigger);
        var submenuTrigger = new Trigger { Property = MenuItem.RoleProperty, Value = MenuItemRole.SubmenuHeader };
        submenuTrigger.Setters.Add(new Setter(UIElement.VisibilityProperty, Visibility.Visible, "SubmenuArrow"));
        template.Triggers.Add(submenuTrigger);
        style.Setters.Add(new Setter(Control.TemplateProperty, template));

        var highlighted = new Trigger { Property = MenuItem.IsHighlightedProperty, Value = true };
        highlighted.Setters.Add(new Setter(Control.BackgroundProperty, hover));
        highlighted.Setters.Add(new Setter(Control.ForegroundProperty, text));
        style.Triggers.Add(highlighted);
        var open = new Trigger { Property = MenuItem.IsSubmenuOpenProperty, Value = true };
        open.Setters.Add(new Setter(Control.BackgroundProperty, hover));
        open.Setters.Add(new Setter(Control.ForegroundProperty, text));
        style.Triggers.Add(open);
        var disabled = new Trigger { Property = UIElement.IsEnabledProperty, Value = false };
        disabled.Setters.Add(new Setter(Control.ForegroundProperty, muted));
        disabled.Setters.Add(new Setter(UIElement.OpacityProperty, 0.62));
        style.Triggers.Add(disabled);
        return style;
    }

    private static Style CreateMewMewMainMenuHeaderStyle(Style basedOn = null)
    {
        var palette = NativeTheme.current(Settings.Instance);
        var background = new SolidColorBrush(palette.Control);
        var text = new SolidColorBrush(palette.Text);
        var hover = new SolidColorBrush(Settings.Instance.gm_appearance ? palette.EditorSelection : palette.ControlLight);
        var border = new SolidColorBrush(palette.Border);
        foreach (var brush in new[] { background, text, hover, border })
            if (brush.CanFreeze)
                brush.Freeze();

        var style = new Style(basedOn?.TargetType ?? typeof(MenuItem), basedOn);
        style.Setters.Add(new Setter(Control.BackgroundProperty, Brushes.Transparent));
        style.Setters.Add(new Setter(Control.ForegroundProperty, text));
        style.Setters.Add(new Setter(Control.PaddingProperty, new Thickness(9, 3, 9, 3)));
        style.Setters.Add(new Setter(Control.FocusVisualStyleProperty, null));

        var template = new ControlTemplate(typeof(MenuItem));
        var root = new FrameworkElementFactory(typeof(Grid));

        var headerSurface = new FrameworkElementFactory(typeof(Border));
        headerSurface.Name = "HeaderSurface";
        headerSurface.SetBinding(Border.BackgroundProperty, new Binding("Background") { RelativeSource = RelativeSource.TemplatedParent });
        headerSurface.SetBinding(Border.PaddingProperty, new Binding("Padding") { RelativeSource = RelativeSource.TemplatedParent });
        var header = new FrameworkElementFactory(typeof(ContentPresenter));
        header.SetValue(ContentPresenter.ContentSourceProperty, "Header");
        header.SetValue(ContentPresenter.RecognizesAccessKeyProperty, true);
        header.SetValue(FrameworkElement.VerticalAlignmentProperty, VerticalAlignment.Center);
        headerSurface.AppendChild(header);
        root.AppendChild(headerSurface);

        var popup = new FrameworkElementFactory(typeof(Popup));
        popup.Name = "PART_Popup";
        popup.SetValue(Popup.AllowsTransparencyProperty, true);
        popup.SetValue(Popup.FocusableProperty, false);
        popup.SetValue(Popup.PlacementProperty, PlacementMode.Bottom);
        popup.SetBinding(Popup.IsOpenProperty, new Binding("IsSubmenuOpen")
        {
            RelativeSource = RelativeSource.TemplatedParent,
            Mode = BindingMode.TwoWay
        });

        var popupBorder = new FrameworkElementFactory(typeof(Border));
        popupBorder.SetValue(Border.BackgroundProperty, background);
        popupBorder.SetValue(Border.BorderBrushProperty, border);
        popupBorder.SetValue(Border.BorderThicknessProperty, new Thickness(1));
        popupBorder.SetValue(UIElement.SnapsToDevicePixelsProperty, true);

        var scroll = new FrameworkElementFactory(typeof(ScrollViewer));
        scroll.SetValue(ScrollViewer.VerticalScrollBarVisibilityProperty, ScrollBarVisibility.Auto);
        scroll.SetValue(ScrollViewer.HorizontalScrollBarVisibilityProperty, ScrollBarVisibility.Disabled);
        scroll.SetValue(ScrollViewer.CanContentScrollProperty, true);
        var presenter = new FrameworkElementFactory(typeof(ItemsPresenter));
        scroll.AppendChild(presenter);
        popupBorder.AppendChild(scroll);
        var popupSurface = new FrameworkElementFactory(typeof(Grid));
        popupSurface.AppendChild(popupBorder);
        popup.AppendChild(popupSurface);
        root.AppendChild(popup);
        template.VisualTree = root;
        style.Setters.Add(new Setter(Control.TemplateProperty, template));

        var highlighted = new Trigger { Property = MenuItem.IsHighlightedProperty, Value = true };
        highlighted.Setters.Add(new Setter(Border.BackgroundProperty, hover, "HeaderSurface"));
        template.Triggers.Add(highlighted);
        var open = new Trigger { Property = MenuItem.IsSubmenuOpenProperty, Value = true };
        open.Setters.Add(new Setter(Border.BackgroundProperty, hover, "HeaderSurface"));
        template.Triggers.Add(open);
        return style;
    }

    private static ControlTemplate CreateMewMewContextMenuTemplate(Brush background, Brush border)
    {
        var template = new ControlTemplate(typeof(ContextMenu));
        var shell = new FrameworkElementFactory(typeof(Border));
        shell.SetBinding(Border.BackgroundProperty, new Binding("Background") { RelativeSource = RelativeSource.TemplatedParent });
        shell.SetBinding(Border.BorderBrushProperty, new Binding("BorderBrush") { RelativeSource = RelativeSource.TemplatedParent });
        shell.SetBinding(Border.BorderThicknessProperty, new Binding("BorderThickness") { RelativeSource = RelativeSource.TemplatedParent });
        shell.SetBinding(Border.PaddingProperty, new Binding("Padding") { RelativeSource = RelativeSource.TemplatedParent });
        shell.SetValue(UIElement.SnapsToDevicePixelsProperty, true);

        var scroll = new FrameworkElementFactory(typeof(ScrollViewer));
        scroll.SetValue(ScrollViewer.VerticalScrollBarVisibilityProperty, ScrollBarVisibility.Auto);
        scroll.SetValue(ScrollViewer.HorizontalScrollBarVisibilityProperty, ScrollBarVisibility.Disabled);
        scroll.SetValue(ScrollViewer.CanContentScrollProperty, true);
        scroll.SetValue(Control.FocusableProperty, false);

        var presenter = new FrameworkElementFactory(typeof(ItemsPresenter));
        presenter.SetValue(KeyboardNavigation.DirectionalNavigationProperty, KeyboardNavigationMode.Cycle);
        scroll.AppendChild(presenter);
        shell.AppendChild(scroll);
        template.VisualTree = shell;
        return template;
    }

    private static Style CreateMewMewSeparatorStyle(Brush border)
    {
        var style = new Style(typeof(Separator));
        style.Setters.Add(new Setter(Control.MarginProperty, new Thickness(4, 3, 4, 3)));
        style.Setters.Add(new Setter(FrameworkElement.HeightProperty, 1.0));
        style.Setters.Add(new Setter(Control.BackgroundProperty, border));
        style.Setters.Add(new Setter(Control.FocusableProperty, false));

        var template = new ControlTemplate(typeof(Separator));
        var line = new FrameworkElementFactory(typeof(Border));
        line.SetBinding(Border.BackgroundProperty, new Binding("Background") { RelativeSource = RelativeSource.TemplatedParent });
        line.SetValue(FrameworkElement.HeightProperty, 1.0);
        line.SetValue(UIElement.SnapsToDevicePixelsProperty, true);
        template.VisualTree = line;
        style.Setters.Add(new Setter(Control.TemplateProperty, template));
        return style;
    }

}
