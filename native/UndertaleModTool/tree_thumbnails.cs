using System;
using System.Collections;
using System.IO;
using System.Linq;
using System.Linq.Expressions;
using System.Reflection;
using System.Threading;
using System.Collections.Generic;
using System.Text.RegularExpressions;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using System.Text;
using System.Text.Json;
using System.Xml.Linq;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows;
using System.Windows.Media.Imaging;
using System.Windows.Data;
using System.Windows.Interop;
using UndertaleModLib;
using UndertaleModLib.Models;
using UndertaleModLib.Util;
using ImageMagick;


internal static class AssetBrowserThumbnails
{
    internal sealed class Hooks
    {
        internal Func<object, object> ResolveCollectionResource { get; }
        internal Func<TreeViewItem, string> GetSectionName { get; }

        internal Hooks(Func<object, object> resolveCollectionResource, Func<TreeViewItem, string> getSectionName)
        {
            ResolveCollectionResource = resolveCollectionResource ?? throw new ArgumentNullException(nameof(resolveCollectionResource));
            GetSectionName = getSectionName ?? throw new ArgumentNullException(nameof(getSectionName));
        }
    }

    private sealed class AssetBrowserThumbnailSectionState
    {
        public Style OriginalItemContainerStyle;
        public Style AppliedItemContainerStyle;
    }
    private sealed class AssetBrowserThumbnailAsyncState
    {
        public bool Queued;
        public bool Failed;
        public readonly List<WeakReference<Image>> Waiters = new();
    }
    private sealed class AssetBrowserFallbackGlyphConverter : IValueConverter
    {
        public object Convert(object value, Type targetType, object parameter, System.Globalization.CultureInfo culture)
        {
            UndertaleSprite sprite = sprite_preview.associated_sprite(value);
            bool hasTexture = sprite?.Textures != null && sprite.Textures.Count > 0 && sprite.Textures[0]?.Texture != null;
            if (hasTexture)
                return string.Empty;
            return value is UndertaleGameObject ? "◇" : "▧";
        }

        public object ConvertBack(object value, Type targetType, object parameter, System.Globalization.CultureInfo culture)
            => Binding.DoNothing;
    }
    private static readonly AssetBrowserFallbackGlyphConverter placeholder_icon = new(); // not that this should ever happen though...
    private static readonly ConditionalWeakTable<TreeViewItem, AssetBrowserThumbnailSectionState> thumb_section_states = new();
    private static ConditionalWeakTable<UndertaleSprite, AssetBrowserThumbnailAsyncState> AssetBrowserThumbnailAsyncStates = new();
    private static readonly object thumb_queue_lock = new();
    private static readonly ConditionalWeakTable<Image, Hooks> LoadedImages = new();
    private static readonly Queue<(UndertaleSprite Sprite, int Generation)> AssetBrowserThumbnailQueue = new();
    private static int ProjectGeneration;
    private static bool thumb_loading;
    private static DataTemplate thumb_template;

    internal static void clear_project_queue()
    {
        lock (thumb_queue_lock)
        {
            Interlocked.Increment(ref ProjectGeneration);
            AssetBrowserThumbnailQueue.Clear();
            Interlocked.Exchange(ref AssetBrowserThumbnailAsyncStates,
                new ConditionalWeakTable<UndertaleSprite, AssetBrowserThumbnailAsyncState>());
        }
        lock (sprite_preview.DecodeGate)
        {
        }
    }

    private static DataTemplate create_template(Hooks services)
    {
        var template = new DataTemplate();
        var row = new FrameworkElementFactory(typeof(StackPanel));
        row.SetValue(StackPanel.OrientationProperty, Orientation.Horizontal);
        row.SetValue(FrameworkElement.VerticalAlignmentProperty, VerticalAlignment.Center);

        var iconGrid = new FrameworkElementFactory(typeof(Grid));
        iconGrid.SetValue(FrameworkElement.WidthProperty, 18.0);
        iconGrid.SetValue(FrameworkElement.HeightProperty, 18.0);
        iconGrid.SetValue(FrameworkElement.MarginProperty, new Thickness(0, 0, 4, 0));

        var fallback = new FrameworkElementFactory(typeof(TextBlock));
        fallback.SetValue(TextBlock.TextAlignmentProperty, System.Windows.TextAlignment.Center);
        fallback.SetValue(TextBlock.VerticalAlignmentProperty, VerticalAlignment.Center);
        fallback.SetValue(TextBlock.OpacityProperty, 0.82);
        fallback.SetBinding(TextBlock.TextProperty, new Binding("DataContext")
        {
            RelativeSource = new RelativeSource(RelativeSourceMode.FindAncestor, typeof(TreeViewItem), 1),
            Converter = placeholder_icon
        });
        iconGrid.AppendChild(fallback);

        var image = new FrameworkElementFactory(typeof(Image));
        image.SetValue(FrameworkElement.WidthProperty, 16.0);
        image.SetValue(FrameworkElement.HeightProperty, 16.0);
        image.SetValue(Image.StretchProperty, Stretch.Uniform);
        image.SetValue(RenderOptions.BitmapScalingModeProperty, BitmapScalingMode.NearestNeighbor);
        image.SetValue(RenderOptions.EdgeModeProperty, EdgeMode.Aliased);
        image.SetValue(FrameworkElement.SnapsToDevicePixelsProperty, true);
        image.AddHandler(FrameworkElement.LoadedEvent, new RoutedEventHandler((sender, e) => image_loaded(sender, e, services)));
        iconGrid.AppendChild(image);
        row.AppendChild(iconGrid);

        var label = new FrameworkElementFactory(typeof(TextBlock));
        label.SetValue(TextBlock.VerticalAlignmentProperty, VerticalAlignment.Center);
        label.SetBinding(TextBlock.TextProperty, new Binding("DataContext.Name.Content")
        {
            RelativeSource = new RelativeSource(RelativeSourceMode.FindAncestor, typeof(TreeViewItem), 1)
        });
        row.AppendChild(label);

        template.VisualTree = row;
        return template;
    }

    private static bool is_thumbnail_section(string name)
    {
        return name.Equals("Sprites", StringComparison.OrdinalIgnoreCase) ||
               name.Equals("Objects", StringComparison.OrdinalIgnoreCase) ||
               name.Equals("Game objects", StringComparison.OrdinalIgnoreCase) ||
               name.Equals("Game Objects", StringComparison.OrdinalIgnoreCase);
    }

    private static object get_resource(TreeViewItem item, Hooks services)
    {
        if (item?.DataContext is UndertaleSprite dataSprite)
            return dataSprite;
        if (item?.DataContext is UndertaleGameObject dataObject)
            return dataObject;
        if (item?.Header is UndertaleSprite headerSprite)
            return headerSprite;
        if (item?.Header is UndertaleGameObject headerObject)
            return headerObject;
        object collectionResource = services?.ResolveCollectionResource(item?.Tag);
        if (collectionResource is UndertaleSprite || collectionResource is UndertaleGameObject)
            return collectionResource;
        return null;
    }

    private static TreeViewItem find_tree_item(DependencyObject start)
    {
        DependencyObject current = start;
        while (current != null)
        {
            if (current is TreeViewItem item)
                return item;
            current = VisualTreeHelper.GetParent(current);
        }
        return null;
    }



    private static void image_loaded(object sender, RoutedEventArgs e, Hooks services)
    {
        if (sender is not Image image)
            return;
        if (!LoadedImages.TryGetValue(image, out _))
        {
            LoadedImages.Add(image, services);
            image.DataContextChanged += (_, _) =>
            {
                image.Tag = null;
                image.Source = null;
                if (!image.IsLoaded)
                    return;
                image.Dispatcher.BeginInvoke(new Action(() =>
                {
                    if (image.IsLoaded)
                        load_image(find_tree_item(image), image, services);
                }), System.Windows.Threading.DispatcherPriority.Loaded);
            };
        }
        load_image(find_tree_item(image), image, services);
    }

    private static void load_image(TreeViewItem item, Image image, Hooks services)
    {
        if (item == null || image == null)
            return;
        object resource = get_resource(item, services);
        UndertaleSprite sprite = sprite_preview.associated_sprite(resource);
        image.Tag = sprite;
        if (sprite == null)
        {
            image.Source = null;
            return;
        }

        BitmapImage cached = sprite_preview.thumbnail_cached(sprite);
        if (cached != null)
        {
            image.Source = cached;
            return;
        }

        image.Source = null;
        queue_decode(sprite, image);
    }

    private static void queue_decode(UndertaleSprite sprite, Image image)
    {
        if (sprite == null || image == null)
            return;
        var state = AssetBrowserThumbnailAsyncStates.GetValue(sprite, _ => new AssetBrowserThumbnailAsyncState());
        bool startWorker = false;
        lock (state)
        {
            if (state.Failed)
                return;
            state.Waiters.Add(new WeakReference<Image>(image));
            if (!state.Queued)
            {
                state.Queued = true;
                lock (thumb_queue_lock)
                {
                    AssetBrowserThumbnailQueue.Enqueue((sprite, Volatile.Read(ref ProjectGeneration)));
                    if (!thumb_loading)
                    {
                        thumb_loading = true;
                        startWorker = true;
                    }
                }
            }
        }
        if (startWorker)
            ThreadPool.QueueUserWorkItem(_ => worker());
    }

    private static void worker()
    {
        while (true)
        {
            UndertaleSprite sprite;
            int generation;
            lock (thumb_queue_lock)
            {
                if (AssetBrowserThumbnailQueue.Count == 0)
                {
                    thumb_loading = false;
                    return;
                }
                (sprite, generation) = AssetBrowserThumbnailQueue.Dequeue();
            }
            if (generation != Volatile.Read(ref ProjectGeneration))
                continue;

            BitmapImage bitmap = null;
            lock (sprite_preview.DecodeGate)
            {
                if (generation != Volatile.Read(ref ProjectGeneration))
                    continue;
                try
                {
                    bitmap = sprite_preview.get_thumbnail(sprite);
                }
                catch
                {
                }
            }

            if (generation != Volatile.Read(ref ProjectGeneration))
                continue;
            var state = AssetBrowserThumbnailAsyncStates.GetValue(sprite, _ => new AssetBrowserThumbnailAsyncState());
            List<WeakReference<Image>> waiters;
            lock (state)
            {
                state.Queued = false;
                state.Failed = bitmap == null;
                waiters = state.Waiters.ToList();
                state.Waiters.Clear();
            }

            var dispatcher = Application.Current?.Dispatcher;
            if (dispatcher == null || dispatcher.HasShutdownStarted)
                continue;
            dispatcher.BeginInvoke(new Action(() =>
            {
                if (generation != Volatile.Read(ref ProjectGeneration))
                    return;
                foreach (var weak in waiters)
                {
                    if (!weak.TryGetTarget(out Image target) || target == null)
                        continue;
                    if (!ReferenceEquals(target.Tag, sprite))
                        continue;
                    target.Source = bitmap;
                }
            }), System.Windows.Threading.DispatcherPriority.Background);
        }
    }

    internal static void refresh_visible(TreeView tree, UndertaleSprite changed = null)
    {
        if (tree == null)
            return;
        clear_project_queue();
        if (changed != null)
            sprite_preview.invalidate(changed);
        var stack = new Stack<DependencyObject>();
        stack.Push(tree);
        while (stack.Count > 0)
        {
            var current = stack.Pop();
            if (current is Image image && image.IsLoaded && LoadedImages.TryGetValue(image, out var services))
                load_image(find_tree_item(image), image, services);
            int count = VisualTreeHelper.GetChildrenCount(current);
            for (int i = 0; i < count; i++)
                stack.Push(VisualTreeHelper.GetChild(current, i));
        }
    }

    internal static void apply_category(UndertaleModTool.ResourceListTreeViewItem section, Hooks services)
    {
        if (section == null || !is_thumbnail_section(services.GetSectionName(section)))
            return;
        var state = thumb_section_states.GetValue(section, key => new AssetBrowserThumbnailSectionState
        {
            OriginalItemContainerStyle = key.ItemContainerStyle
        });
        thumb_template ??= create_template(services);
        if (state.AppliedItemContainerStyle == null)
        {
            var style = new Style(typeof(TreeViewItem), state.OriginalItemContainerStyle);
            style.Setters.Add(new Setter(HeaderedItemsControl.HeaderTemplateProperty, thumb_template));
            state.AppliedItemContainerStyle = style;
        }
        if (!ReferenceEquals(section.ItemContainerStyle, state.AppliedItemContainerStyle))
            section.ItemContainerStyle = state.AppliedItemContainerStyle;
    }

    internal static void apply_collection(TreeViewItem item, Hooks services)
    {
        if (item == null ||
            item.DataContext is not UndertaleSprite && item.DataContext is not UndertaleGameObject)
            return;
        thumb_template ??= create_template(services);
        item.HeaderTemplate = thumb_template;
    }
}
