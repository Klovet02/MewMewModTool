using System;
using System.Collections;
using System.Collections.Generic;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Data;
using System.Windows.Input;
using System.Windows.Media;
using UndertaleModLib;
using UndertaleModLib.Models;

namespace UndertaleModTool;

internal static class ResourcePicker
{
    private sealed class ResourceChoice : System.ComponentModel.INotifyPropertyChanged
    {
        public string Name { get; set; }
        public object Resource { get; set; }
        private bool selected;
        public bool IsSelected
        {
            get => selected;
            set
            {
                if (selected == value)
                    return;
                selected = value;
                PropertyChanged?.Invoke(this, new System.ComponentModel.PropertyChangedEventArgs(nameof(IsSelected)));
            }
        }
        public event System.ComponentModel.PropertyChangedEventHandler PropertyChanged;
        public override string ToString() => Name ?? "";
    }

    private sealed class ResourcePickerSpritePreview : Image
    {
        private System.Windows.Threading.DispatcherOperation pending;

        public ResourcePickerSpritePreview()
        {
            Width = 64;
            Height = 64;
            Margin = new Thickness(0, 3, 0, 3);
            Stretch = Stretch.Uniform;
            SnapsToDevicePixels = true;
            RenderOptions.SetBitmapScalingMode(this, BitmapScalingMode.NearestNeighbor);
            Loaded += (_, _) => refresh();
            Unloaded += (_, _) => clear();
            DataContextChanged += (_, _) => refresh();
        }

        private void clear()
        {
            pending?.Abort();
            pending = null;
            Source = null;
        }

        private void refresh()
        {
            clear();
            var sprite = sprite_preview.associated_sprite((DataContext as ResourceChoice)?.Resource);
            Visibility = sprite == null ? Visibility.Hidden : Visibility.Visible;
            if (sprite == null || !IsLoaded)
                return;
            Source = sprite_preview.picker_thumbnail_cached(sprite);
            if (Source != null)
                return;
            pending = Dispatcher.BeginInvoke(new Action(() =>
            {
                pending = null;
                if (IsLoaded && ReferenceEquals(sprite_preview.associated_sprite((DataContext as ResourceChoice)?.Resource), sprite))
                    Source = sprite_preview.get_picker_thumbnail(sprite);
            }), System.Windows.Threading.DispatcherPriority.Background);
        }
    }

    private static DataTemplate tile_template()
    {
        var tile = new FrameworkElementFactory(typeof(StackPanel));
        tile.SetBinding(FrameworkElement.ToolTipProperty, new Binding(nameof(ResourceChoice.Name)));
        var preview = new FrameworkElementFactory(typeof(ResourcePickerSpritePreview));
        tile.AppendChild(preview);
        var name = new FrameworkElementFactory(typeof(TextBlock));
        name.SetBinding(TextBlock.TextProperty, new Binding(nameof(ResourceChoice.Name)));
        name.SetValue(TextBlock.TextAlignmentProperty, System.Windows.TextAlignment.Center);
        name.SetValue(TextBlock.TextWrappingProperty, TextWrapping.Wrap);
        name.SetValue(TextBlock.TextTrimmingProperty, TextTrimming.CharacterEllipsis);
        name.SetValue(FrameworkElement.MaxHeightProperty, 34.0);
        name.SetValue(FrameworkElement.MarginProperty, new Thickness(2, 0, 2, 0));
        tile.AppendChild(name);
        return new DataTemplate { VisualTree = tile };
    }
    private static DataTemplate row_template(Action<ResourceChoice> choose, Action<ResourceChoice> accept, bool multiple = false)
    {
        var buttonStyle = new Style(typeof(Button));
        buttonStyle.Setters.Add(new Setter(FrameworkElement.WidthProperty, 100.0));
        buttonStyle.Setters.Add(new Setter(FrameworkElement.HeightProperty, 108.0));
        buttonStyle.Setters.Add(new Setter(Control.PaddingProperty, new Thickness(2)));
        buttonStyle.Setters.Add(new Setter(Control.BackgroundProperty, Brushes.Transparent));
        buttonStyle.Setters.Add(new Setter(Control.ForegroundProperty,
            new DynamicResourceExtension(SystemColors.ControlTextBrushKey)));
        buttonStyle.Setters.Add(new Setter(Control.BorderBrushProperty, Brushes.Transparent));
        buttonStyle.Setters.Add(new Setter(Control.BorderThicknessProperty, new Thickness(1)));
        var border = new FrameworkElementFactory(typeof(Border));
        border.SetValue(Border.BackgroundProperty, new TemplateBindingExtension(Control.BackgroundProperty));
        border.SetValue(Border.BorderBrushProperty, new TemplateBindingExtension(Control.BorderBrushProperty));
        border.SetValue(Border.BorderThicknessProperty, new TemplateBindingExtension(Control.BorderThicknessProperty));
        border.SetValue(Border.PaddingProperty, new TemplateBindingExtension(Control.PaddingProperty));
        var content = new FrameworkElementFactory(typeof(ContentPresenter));
        content.SetValue(FrameworkElement.VerticalAlignmentProperty, VerticalAlignment.Center);
        border.AppendChild(content);
        buttonStyle.Setters.Add(new Setter(Control.TemplateProperty, new ControlTemplate(typeof(Button)) { VisualTree = border }));
        var hover = new Trigger { Property = UIElement.IsMouseOverProperty, Value = true };
        hover.Setters.Add(new Setter(Control.BackgroundProperty,
            new DynamicResourceExtension(SystemColors.ControlLightBrushKey)));
        buttonStyle.Triggers.Add(hover);
        var selected = new DataTrigger { Binding = new Binding(nameof(ResourceChoice.IsSelected)), Value = true };
        selected.Setters.Add(new Setter(Control.BackgroundProperty,
            new DynamicResourceExtension(SystemColors.HighlightBrushKey)));
        selected.Setters.Add(new Setter(Control.ForegroundProperty,
            new DynamicResourceExtension(SystemColors.HighlightTextBrushKey)));
        buttonStyle.Triggers.Add(selected);
        var focus = new Trigger { Property = UIElement.IsKeyboardFocusedProperty, Value = true };
        focus.Setters.Add(new Setter(Control.BorderBrushProperty,
            new DynamicResourceExtension(SystemColors.HighlightBrushKey)));
        buttonStyle.Triggers.Add(focus);

        var button = new FrameworkElementFactory(typeof(Button));
        button.SetValue(FrameworkElement.StyleProperty, buttonStyle);
        button.SetBinding(ContentControl.ContentProperty, new Binding());
        button.SetValue(ContentControl.ContentTemplateProperty, tile_template());
        button.AddHandler(Button.ClickEvent, new RoutedEventHandler((sender, _) =>
        {
            if (sender is Button control && control.DataContext is ResourceChoice choice)
                choose(choice);
        }));
        if (!multiple)
        {
            button.AddHandler(UIElement.GotKeyboardFocusEvent, new KeyboardFocusChangedEventHandler((sender, _) =>
            {
                if (sender is Button control && control.DataContext is ResourceChoice choice)
                    choose(choice);
            }));
        }
        button.AddHandler(UIElement.PreviewMouseLeftButtonDownEvent, new MouseButtonEventHandler((sender, e) =>
        {
            if (e.ClickCount == 2 && sender is Button control && control.DataContext is ResourceChoice choice)
            {
                if (!multiple)
                    accept(choice);
                e.Handled = true;
            }
        }));
        var row = new FrameworkElementFactory(typeof(ItemsControl));
        row.SetBinding(ItemsControl.ItemsSourceProperty, new Binding());
        var panel = new FrameworkElementFactory(typeof(StackPanel));
        panel.SetValue(StackPanel.OrientationProperty, Orientation.Horizontal);
        row.SetValue(ItemsControl.ItemsPanelProperty, new ItemsPanelTemplate(panel));
        row.SetValue(ItemsControl.ItemTemplateProperty, new DataTemplate { VisualTree = button });
        return new DataTemplate { VisualTree = row };
    }

    internal static bool show(Window owner, string title, IEnumerable resources, object current, bool allowNone, out object selected, bool multiple = false)
    {
        selected = null;
        var choices = new List<ResourceChoice>();
        if (allowNone && !multiple)
            choices.Add(new ResourceChoice { Name = "(none)", Resource = null });
        if (resources != null)
        {
            foreach (object resource in resources)
            {
                if (resource == null)
                    continue;
                choices.Add(new ResourceChoice { Name = (resource as UndertaleNamedResource)?.Name?.Content ?? resource.ToString() ?? "", Resource = resource });
            }
        }
        choices = choices
            .OrderBy(choice => choice.Resource == null ? 0 : 1)
            .ThenBy(choice => choice.Name, StringComparer.OrdinalIgnoreCase)
            .ToList();

        if (multiple && current is IEnumerable selection)
        {
            var initial = new HashSet<object>(selection.Cast<object>(), ReferenceEqualityComparer.Instance);
            foreach (var choice in choices)
                choice.IsSelected = initial.Contains(choice.Resource);
        }

        bool showThumbnails = multiple || resources is IEnumerable<UndertaleSprite> ||
            resources is IEnumerable<UndertaleGameObject> ||
            choices.Any(choice => choice.Resource is UndertaleSprite || choice.Resource is UndertaleGameObject);
        var window = new MewWindow
        {
            Title = title,
            Width = showThumbnails ? 560 : 480,
            Height = 560,
            MinWidth = 360,
            MinHeight = 320,
            WindowStartupLocation = WindowStartupLocation.CenterOwner,
            Owner = owner
        };
        window.SetResourceReference(Window.BackgroundProperty, SystemColors.WindowBrushKey);

        var root = new DockPanel { Margin = new Thickness(10) };
        var search = new TextBoxDark { Padding = new Thickness(4, 2, 4, 2) };
        search.Margin = new Thickness(0, 0, 0, 8);
        search.ToolTip = "Filter resources by name";
        DockPanel.SetDock(search, Dock.Top);
        root.Children.Add(search);

        var buttons = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right, Margin = new Thickness(0, 8, 0, 0) };
        var ok = new ButtonDark { Content = "Select", Padding = new Thickness(8, 3, 8, 3) };
        ok.MinWidth = 80;
        var cancel = new ButtonDark { Content = "Cancel", Padding = new Thickness(8, 3, 8, 3) };
        cancel.MinWidth = 80;
        cancel.Margin = new Thickness(6, 0, 0, 0);
        buttons.Children.Add(ok);
        buttons.Children.Add(cancel);
        DockPanel.SetDock(buttons, Dock.Bottom);
        root.Children.Add(buttons);

        var list = new ListBox();
        list.SetResourceReference(Control.BackgroundProperty, SystemColors.ControlBrushKey);
        list.SetResourceReference(Control.ForegroundProperty, SystemColors.ControlTextBrushKey);
        list.SetResourceReference(Control.BorderBrushProperty, SystemColors.ActiveBorderBrushKey);
        bool accepted = false;
        object chosenResource = null;
        ResourceChoice spriteSelection = null;
        List<ResourceChoice> filtered = choices;
        List<ResourceChoice[]> rows = new();
        int columns = 0;
        bool initialized = false;

        void choose(ResourceChoice choice)
        {
            if (multiple)
            {
                if (choice != null)
                    choice.IsSelected = !choice.IsSelected;
                spriteSelection = choice;
                return;
            }
            if (ReferenceEquals(spriteSelection, choice))
                return;
            if (spriteSelection != null)
                spriteSelection.IsSelected = false;
            spriteSelection = choice;
            if (spriteSelection != null)
                spriteSelection.IsSelected = true;
        }

        void accept()
        {
            if (multiple)
            {
                chosenResource = choices.Where(choice => choice.IsSelected).Select(choice => choice.Resource).ToArray();
                accepted = true;
                window.DialogResult = true;
                return;
            }
            var choice = showThumbnails ? spriteSelection : list.SelectedItem as ResourceChoice;
            if (choice == null)
                return;
            chosenResource = choice.Resource;
            accepted = true;
            window.DialogResult = true;
        }

        if (showThumbnails)
        {
            var palette = NativeTheme.current(Settings.Instance);
            var selectedBackground = new SolidColorBrush(palette.EditorSelection);
            var selectedText = new SolidColorBrush(palette.EditorSelectionText);
            selectedBackground.Freeze();
            selectedText.Freeze();
            list.Resources[SystemColors.HighlightBrushKey] = selectedBackground;
            list.Resources[SystemColors.HighlightTextBrushKey] = selectedText;
            list.Resources[SystemColors.InactiveSelectionHighlightBrushKey] = selectedBackground;
            list.Resources[SystemColors.InactiveSelectionHighlightTextBrushKey] = selectedText;
            var rowStyle = new Style(typeof(ListBoxItem));
            rowStyle.Setters.Add(new Setter(UIElement.FocusableProperty, false));
            rowStyle.Setters.Add(new Setter(FrameworkElement.HeightProperty, 108.0));
            rowStyle.Setters.Add(new Setter(Control.PaddingProperty, new Thickness(0)));
            rowStyle.Setters.Add(new Setter(Control.HorizontalContentAlignmentProperty, HorizontalAlignment.Stretch));
            rowStyle.Setters.Add(new Setter(Control.TemplateProperty, new ControlTemplate(typeof(ListBoxItem))
            {
                VisualTree = new FrameworkElementFactory(typeof(ContentPresenter))
            }));
            list.ItemContainerStyle = rowStyle;
            list.ItemTemplate = row_template(choose, choice =>
            {
                choose(choice);
                accept();
            }, multiple);
            list.ItemsPanel = new ItemsPanelTemplate(new FrameworkElementFactory(typeof(VirtualizingStackPanel)));
            VirtualizingPanel.SetIsVirtualizing(list, true);
            VirtualizingPanel.SetVirtualizationMode(list, VirtualizationMode.Recycling);
            ScrollViewer.SetCanContentScroll(list, true);
            ScrollViewer.SetVerticalScrollBarVisibility(list, ScrollBarVisibility.Visible);
            ScrollViewer.SetHorizontalScrollBarVisibility(list, ScrollBarVisibility.Disabled);
            VirtualizingPanel.SetScrollUnit(list, ScrollUnit.Pixel);
        }
        root.Children.Add(list);

        int get_columns()
        {
            double width = list.ActualWidth > 0 ? list.ActualWidth : window.Width - 20;
            return Math.Max(1, (int)Math.Floor((width - SystemParameters.VerticalScrollBarWidth - 10) / 100));
        }

        void set_rows(int count)
        {
            columns = count;
            var nextRows = new List<ResourceChoice[]>((filtered.Count + columns - 1) / columns);
            for (int i = 0; i < filtered.Count; i += columns)
            {
                var row = new ResourceChoice[Math.Min(columns, filtered.Count - i)];
                filtered.CopyTo(i, row, 0, row.Length);
                nextRows.Add(row);
            }
            rows = nextRows;
            list.ItemsSource = rows;
        }

        void reveal(int index, bool focus)
        {
            if (index < 0 || index >= filtered.Count || columns <= 0)
                return;
            var row = rows[index / columns];
            var choice = filtered[index];
            if (focus)
                list.Focus();
            list.ScrollIntoView(row);
            if (focus)
                list.Dispatcher.BeginInvoke(new Action(() =>
                {
                    if ((!multiple && !ReferenceEquals(spriteSelection, choice)) || !list.IsKeyboardFocusWithin)
                        return;
                    if (list.ItemContainerGenerator.ContainerFromItem(row) is DependencyObject container)
                        find_visual_child<Button>(container, button => ReferenceEquals(button.DataContext, choice))?.Focus();
                }), System.Windows.Threading.DispatcherPriority.Loaded);
        }

        if (showThumbnails)
        {
            list.SizeChanged += (_, _) =>
            {
                int count = get_columns();
                if (!initialized || count == columns)
                    return;
                set_rows(count);
                reveal(filtered.IndexOf(spriteSelection), false);
            };
            list.PreviewKeyDown += (_, e) =>
            {
                if (e.Key == Key.Enter)
                {
                    accept();
                    e.Handled = true;
                    return;
                }
                int step = e.Key switch
                {
                    Key.Left => -1,
                    Key.Right => 1,
                    Key.Up => -columns,
                    Key.Down => columns,
                    _ => 0
                };
                if (step == 0 || filtered.Count == 0)
                    return;
                int currentIndex = filtered.IndexOf(multiple && Keyboard.FocusedElement is FrameworkElement focused && focused.DataContext is ResourceChoice focusedChoice ? focusedChoice : spriteSelection);
                int index = currentIndex < 0 ? 0 : currentIndex + step;
                if (index >= 0 && index < filtered.Count)
                {
                    if (multiple)
                        spriteSelection = filtered[index];
                    else
                        choose(filtered[index]);
                    reveal(index, true);
                }
                e.Handled = true;
            };
        }

        void apply_filter()
        {
            string query = (search.Text ?? "").Trim();
            filtered = string.IsNullOrEmpty(query)
                ? choices
                : choices.Where(choice => choice.Name?.IndexOf(query, StringComparison.OrdinalIgnoreCase) >= 0).ToList();
            var currentChoice = current == null ? null :
                filtered.FirstOrDefault(choice => ReferenceEquals(choice.Resource, current));
            if (showThumbnails)
            {
                if (multiple)
                    spriteSelection = filtered.FirstOrDefault(choice => choice.IsSelected) ?? filtered.FirstOrDefault();
                else
                    choose(currentChoice ?? filtered.FirstOrDefault());
                set_rows(get_columns());
                reveal(filtered.IndexOf(spriteSelection), false);
            }
            else
            {
                list.ItemsSource = filtered;
                if (currentChoice != null)
                    list.SelectedItem = currentChoice;
                if (list.SelectedItem == null && filtered.Count > 0)
                    list.SelectedIndex = 0;
            }
        }
        search.TextChanged += (_, _) =>
        {
            if (!showThumbnails || initialized)
                apply_filter();
        };
        if (!showThumbnails)
            apply_filter();

        ok.Click += (_, _) => accept();
        cancel.Click += (_, _) =>
        {
            window.DialogResult = false;
        };
        if (!showThumbnails)
        {
            list.MouseDoubleClick += (_, _) => accept();
            list.KeyDown += (_, e) =>
            {
                if (e.Key == Key.Enter)
                {
                    accept();
                    e.Handled = true;
                }
            };
        }
        window.Content = root;
        window.Loaded += (_, _) =>
        {
            if (showThumbnails)
            {
                initialized = true;
                apply_filter();
            }
            search.Focus();
            search.SelectAll();
        };
        window.ShowDialog();
        if (accepted)
            selected = chosenResource;
        return accepted;
    }

    private static T find_visual_child<T>(DependencyObject root, Func<T, bool> predicate) where T : DependencyObject
    {
        int count = VisualTreeHelper.GetChildrenCount(root);
        for (int i = 0; i < count; i++)
        {
            var child = VisualTreeHelper.GetChild(root, i);
            if (child is T typed && predicate(typed))
                return typed;
            var nested = find_visual_child(child, predicate);
            if (nested != null)
                return nested;
        }
        return null;
    }
}
