using Microsoft.Win32;
using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.Collections.Specialized;
using System.ComponentModel;
using System.IO;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using UndertaleModLib;
using UndertaleModLib.Models;
using UndertaleModLib.Util;
using static UndertaleModLib.Models.UndertaleSprite;

namespace UndertaleModTool
{
    /// <summary>
    /// Logika interakcji dla klasy UndertaleSpriteEditor.xaml
    /// </summary>
    public partial class UndertaleSpriteEditor : DataUserControl
    {
        private static readonly MainWindow mainWindow = Application.Current.MainWindow as MainWindow;

        internal NativeSpriteFrameView frame_view;
        private ScrollViewer sprite_scroll;
        private UndertaleSprite observed_sprite;

        public UndertaleSpriteEditor()
        {
            InitializeComponent();
            SpecialTypeCheckBox.Click += (_, _) =>
            {
                if (DataContext is UndertaleSprite sprite && !sprite.IsSpecialType && mainWindow.Data?.IsGameMaker2() == true)
                {
                    sprite.SVersion = mainWindow.Data.IsVersionAtLeast(2, 3, 2) ? 3u : mainWindow.Data.IsVersionAtLeast(2, 3) ? 2u : 1u;
                    sprite.IsSpecialType = true;
                    mark_sprite_changed(sprite);
                }
                SpecialTypeCheckBox.GetBindingExpression(CheckBox.IsCheckedProperty)?.UpdateTarget();
                refresh_sprite_buttons();
            };
            TextureDisplay.attach_adaptive_preview_border(TexturePreviewBox);
            DataContextChanged += OnDataContextChanged;
            Unloaded += OnUnloaded;
            Loaded += sprite_page_loaded;
            init_aseprite();
            TextureDisplay.DataContextChanged += (_, _) => refresh_sprite_preview();
            DataContextChanged += (_, _) => refresh_sprite_preview();
            Loaded += (_, _) => refresh_sprite_preview();
            PropertyChangedEventManager.AddHandler(Settings.Instance, sprite_preview_changed, nameof(Settings.EnhancedSpritePreview));
        }

        private void sprite_preview_changed(object sender, PropertyChangedEventArgs e) => refresh_sprite_preview();

        private void refresh_sprite_preview()
        {
            const double normalizedLargestDimension = 256.0;
            double nativePreviewWidth = double.NaN;
            double nativePreviewHeight = double.NaN;
            if (TextureDisplay.DataContext is UndertaleTexturePageItem pageItem &&
                pageItem.BoundingWidth > 0 && pageItem.BoundingHeight > 0)
            {
                nativePreviewWidth = pageItem.BoundingWidth;
                nativePreviewHeight = pageItem.BoundingHeight;
            }
            else if (DataContext is UndertaleSprite sprite && sprite.Width > 0 && sprite.Height > 0)
            {
                nativePreviewWidth = sprite.Width;
                nativePreviewHeight = sprite.Height;
            }
            double desiredDisplayWidth = double.NaN;
            double desiredDisplayHeight = double.NaN;
            if (Settings.Instance.EnhancedSpritePreview && !double.IsNaN(nativePreviewWidth) && !double.IsNaN(nativePreviewHeight))
            {
                double largestDimension = Math.Max(nativePreviewWidth, nativePreviewHeight);
                if (largestDimension < normalizedLargestDimension)
                {
                    double scale = Math.Max(1, Math.Ceiling(normalizedLargestDimension / largestDimension));
                    desiredDisplayWidth = nativePreviewWidth * scale;
                    desiredDisplayHeight = nativePreviewHeight * scale;
                }
            }
            if (!double.IsNaN(desiredDisplayWidth) && !double.IsNaN(desiredDisplayHeight))
            {
                TexturePreviewBox.Width = desiredDisplayWidth;
                TexturePreviewBox.Height = desiredDisplayHeight;
                TexturePreviewBox.HorizontalAlignment = HorizontalAlignment.Center;
                TexturePreviewBox.VerticalAlignment = VerticalAlignment.Center;
                TexturePreviewBox.StretchDirection = StretchDirection.Both;
            }
            else
            {
                TexturePreviewBox.ClearValue(FrameworkElement.WidthProperty);
                TexturePreviewBox.ClearValue(FrameworkElement.HeightProperty);
                TexturePreviewBox.ClearValue(FrameworkElement.HorizontalAlignmentProperty);
                TexturePreviewBox.ClearValue(FrameworkElement.VerticalAlignmentProperty);
                TexturePreviewBox.StretchDirection = StretchDirection.DownOnly;
            }
            RenderOptions.SetBitmapScalingMode(TexturePreviewBox, BitmapScalingMode.NearestNeighbor);
            TexturePreviewBox.SnapsToDevicePixels = true;
        }

        private void OnUnloaded(object sender, RoutedEventArgs e)
        {
            aseprite_timer?.Stop();
            frame_view?.deactivate();
            if (sprite_scroll != null)
                sprite_scroll.SizeChanged -= sprite_page_size_changed;
            sprite_scroll = null;
            observe_sprite(null);
        }

        private void OnDataContextChanged(object sender, DependencyPropertyChangedEventArgs e)
        {
            observe_sprite(e.NewValue as UndertaleSprite);
            if (GenerateMask != null)
                GenerateMask.IsChecked = false;
            refresh_texture_groups();
            refresh_sprite_buttons();
            refresh_aseprite();
        }

        private void observe_sprite(UndertaleSprite sprite)
        {
            if (ReferenceEquals(observed_sprite, sprite))
                return;
            if (observed_sprite != null)
                observed_sprite.PropertyChanged -= OnPropertyChanged;
            observed_sprite = sprite;
            if (observed_sprite != null)
                observed_sprite.PropertyChanged += OnPropertyChanged;
        }

        private void sprite_page_loaded(object sender, RoutedEventArgs e)
        {
            observe_sprite(DataContext as UndertaleSprite);
            if (sprite_scroll != null)
                sprite_scroll.SizeChanged -= sprite_page_size_changed;
            DependencyObject parent = VisualTreeHelper.GetParent(this);
            while (parent != null && parent is not ScrollViewer)
                parent = VisualTreeHelper.GetParent(parent);
            sprite_scroll = parent as ScrollViewer;
            if (sprite_scroll != null)
                sprite_scroll.SizeChanged += sprite_page_size_changed;
            refresh_texture_groups();
            refresh_sprite_buttons();
            refresh_aseprite();
            aseprite_timer?.Start();
            if (SpriteFramesHost.Visibility == Visibility.Visible)
            {
                size_sprite_page();
                frame_view?.activate();
            }
        }

        private void sprite_page_size_changed(object sender, SizeChangedEventArgs e)
        {
            size_sprite_page();
        }

        private void size_sprite_page()
        {
            if (SpriteFramesHost == null || SpritePageBar == null || SpriteFramesHost.Visibility != Visibility.Visible)
                return;
            double available = sprite_scroll?.ViewportHeight ?? mainWindow.ActualHeight;
            if (!double.IsFinite(available) || available <= 0)
                available = mainWindow.ActualHeight;
            if (double.IsFinite(available))
                SpriteFramesHost.Height = Math.Max(280, available - SpritePageBar.ActualHeight - 30);
        }

        private void show_sprite_page(bool frames)
        {
            GenerateMask.Visibility = frames ? Visibility.Visible : Visibility.Collapsed;
            SpriteProperties.Visibility = frames ? Visibility.Collapsed : Visibility.Visible;
            SpriteFramesHost.Visibility = frames ? Visibility.Visible : Visibility.Collapsed;
            PropertiesButton.FontWeight = frames ? FontWeights.Normal : FontWeights.SemiBold;
            FramesButton.FontWeight = frames ? FontWeights.SemiBold : FontWeights.Normal;
            if (!frames)
            {
                frame_view?.deactivate();
                return;
            }
            if (frame_view == null)
            {
                frame_view = new NativeSpriteFrameView(
                    () => mainWindow.Data,
                    () => GenerateMask.IsChecked == true,
                    sprite =>
                    {
                        mark_sprite_changed(sprite);
                        if (ReferenceEquals(mainWindow.Selected, sprite) && ReferenceEquals(DataContext, sprite))
                            mainWindow.ChangeSelection(sprite);
                    },
                    mark_sprite_changed);
                SpriteFramesHost.Content = frame_view;
            }
            size_sprite_page();
            frame_view.activate();
        }

        private void properties_click(object sender, RoutedEventArgs e) => show_sprite_page(false);
        private void frames_click(object sender, RoutedEventArgs e) => show_sprite_page(true);
        private void generate_mask_changed(object sender, RoutedEventArgs e) => frame_view?.refresh_options();
        private void origin_box_loaded(object sender, RoutedEventArgs e) => aseprite_math_thing.attach_int(sender as TextBox);

        private void mark_sprite_changed(UndertaleSprite sprite)
        {
            if (mainWindow.Data?.Sprites?.Contains(sprite) != true)
                return;
            mainWindow.Project?.MarkAssetForExport(sprite);
            AssetBrowserThumbnails.refresh_visible(mainWindow.MainTree, sprite);
            mainWindow.UpdateTree();
            refresh_texture_groups();
            refresh_sprite_buttons();
            refresh_aseprite();
        }

        private static bool supports_texture_shell(UndertaleSprite sprite)
        {
            return sprite != null && (!sprite.IsSpecialType || sprite.SSpriteType == SpriteType.Normal);
        }

        private void refresh_sprite_buttons()
        {
            if (ClearTextureButton == null || CollisionMaskButton == null)
                return;
            var sprite = DataContext as UndertaleSprite;
            bool enabled = supports_texture_shell(sprite) && (sprite.Textures?.Count ?? 0) > 0;
            ClearTextureButton.IsEnabled = enabled;
            CollisionMaskButton.IsEnabled = enabled;
            if (SpecialTypeCheckBox != null)
                SpecialTypeCheckBox.IsEnabled = sprite != null && !sprite.IsSpecialType && mainWindow.Data?.IsGameMaker2() == true;
        }

        private void collision_mask_click(object sender, RoutedEventArgs e)
        {
            if (DataContext is not UndertaleSprite sprite || mainWindow.Data == null)
                return;
            Window owner = Window.GetWindow(this);
            try
            {
                if (has_pending_frame_edits(sprite))
                {
                    MessageBoxExtensions.ShowMewMewDialog(owner,
                        "Apply or discard the pending sprite frame edits before editing its collision mask.",
                        "Collision Mask", MessageBoxButton.OK, MessageBoxImage.Information);
                    return;
                }
                if (SpriteCollisionMaskEditor.show(owner, mainWindow.Data, sprite))
                    mark_sprite_changed(sprite);
            }
            catch (Exception ex)
            {
                MessageBoxExtensions.ShowMewMewDialog(owner, "Collision mask editing failed:\n" + ex.Message,
                    "Collision Mask", MessageBoxButton.OK, MessageBoxImage.Error);
            }
        }

        private void clear_texture_click(object sender, RoutedEventArgs e)
        {
            if (DataContext is not UndertaleSprite sprite || mainWindow.Data is not UndertaleData data ||
                !supports_texture_shell(sprite) || sprite.Textures == null || sprite.Textures.Count == 0)
                return;
            show_sprite_page(false);
            Window owner = Window.GetWindow(this);
            int spriteIndex = data.Sprites.IndexOf(sprite);
            if (spriteIndex < 0)
                return;
            int frameCount = sprite.Textures.Count;
            string spriteName = sprite.Name?.Content ?? "(unnamed sprite)";
            var answer = MessageBoxExtensions.ShowMewMewDialog(owner,
                "Are you sure you want to remove all " + frameCount + (frameCount == 1 ? " frame" : " frames") + " from " + spriteName + "?",
                "Clear Texture Data", MessageBoxButton.YesNo, MessageBoxImage.Warning);
            if (answer != MessageBoxResult.Yes || !ReferenceEquals(mainWindow.Data, data) ||
                !ReferenceEquals(DataContext, sprite) || data.Sprites.IndexOf(sprite) != spriteIndex ||
                sprite.Textures.Count != frameCount)
                return;

            HashSet<UndertaleTexturePageItem> pageCandidates = new();
            HashSet<UndertaleEmbeddedTexture> textureCandidates = new();
            foreach (TextureEntry entry in sprite.Textures)
            {
                UndertaleTexturePageItem pageItem = entry?.Texture;
                if (pageItem == null)
                    continue;
                pageCandidates.Add(pageItem);
                if (pageItem.TexturePage != null)
                    textureCandidates.Add(pageItem.TexturePage);
            }

            try
            {
                frame_view?.deactivate();
                SpriteFramesHost.Content = null;
                frame_view = null;
                lock (sprite_preview.DecodeGate)
                {
                    sprite.Textures.Clear();
                    TextureReferenceCleanup.remove_unused(data, pageCandidates, textureCandidates);
                }
                if (data.Sprites.IndexOf(sprite) != spriteIndex || !ReferenceEquals(data.Sprites[spriteIndex], sprite))
                    throw new InvalidOperationException("Sprite resource position changed while clearing texture data.");
                mark_sprite_changed(sprite);
                MessageBoxExtensions.ShowMewMewDialog(owner,
                    "Cleared " + frameCount + (frameCount == 1 ? " frame" : " frames") + " from " + spriteName + ".",
                    "Clear Texture Data", MessageBoxButton.OK, MessageBoxImage.Information);
            }
            catch (Exception ex)
            {
                MessageBoxExtensions.ShowMewMewDialog(owner, "Could not clear sprite texture data:\n" + ex.Message,
                    "Clear Texture Data", MessageBoxButton.OK, MessageBoxImage.Error);
            }
        }

        private void UndertaleObjectReference_SourceUpdated(object sender, System.Windows.Data.DataTransferEventArgs e)
        {
            OnAssetUpdated();
            queue_preview_refresh();
        }

        private void UndertaleObjectReference_ObjectReferenceChanged(object sender, UndertaleObjectReference.ObjectReferenceChangedEventArgs e)
        {
            OnAssetUpdated();
            queue_preview_refresh();
        }

        private void TextureList_Loaded(object sender, RoutedEventArgs e)
        {
            // Attach to collection changed events
            if (sender is not DataGrid dg || dg.ItemsSource is not ObservableCollection<TextureEntry> collection)
            {
                return;
            }
            collection.CollectionChanged += DataGrid_CollectionChanged;
        }

        private void TextureList_Unloaded(object sender, RoutedEventArgs e)
        {
            // Detach to collection changed events
            if (sender is not DataGrid dg || dg.ItemsSource is not ObservableCollection<TextureEntry> collection)
            {
                return;
            }
            collection.CollectionChanged -= DataGrid_CollectionChanged;
        }

        private void MaskList_Loaded(object sender, RoutedEventArgs e)
        {
            // Attach to collection changed events
            if (sender is not DataGrid dg || dg.ItemsSource is not ObservableCollection<MaskEntry> collection)
            {
                return;
            }
            collection.CollectionChanged += DataGrid_CollectionChanged;
        }

        private void MaskList_Unloaded(object sender, RoutedEventArgs e)
        {
            // Detach to collection changed events
            if (sender is not DataGrid dg || dg.ItemsSource is not ObservableCollection<MaskEntry> collection)
            {
                return;
            }
            collection.CollectionChanged -= DataGrid_CollectionChanged;
        }

        private void DataGrid_CollectionChanged(object sender, NotifyCollectionChangedEventArgs e)
        {
            OnAssetUpdated();
            if (DataContext is UndertaleSprite sprite && ReferenceEquals(sender, sprite.Textures))
                queue_preview_refresh();
        }

        private void OnPropertyChanged(object sender, PropertyChangedEventArgs e)
        {
            OnAssetUpdated();
            if (e.PropertyName == nameof(UndertaleSprite.IsSpecialType))
                refresh_sprite_buttons();
            if (e.PropertyName is nameof(UndertaleSprite.Textures) or nameof(UndertaleSprite.Width) or
                nameof(UndertaleSprite.Height) or nameof(UndertaleSprite.SSpriteType))
                queue_preview_refresh();
        }

        private UndertaleSprite pending_preview;

        private void queue_preview_refresh()
        {
            if (DataContext is not UndertaleSprite sprite || ReferenceEquals(pending_preview, sprite))
                return;
            pending_preview = sprite;
            var data = mainWindow.Data;
            Dispatcher.BeginInvoke(new Action(() =>
            {
                if (ReferenceEquals(pending_preview, sprite))
                    pending_preview = null;
                if (ReferenceEquals(mainWindow.Data, data) && data?.Sprites?.Contains(sprite) == true)
                {
                    AssetBrowserThumbnails.refresh_visible(mainWindow.MainTree, sprite);
                    if (ReferenceEquals(DataContext, sprite))
                    {
                        frame_view?.reload();
                        refresh_sprite_buttons();
                    }
                }
            }), System.Windows.Threading.DispatcherPriority.Background);
        }

        private void OnAssetUpdated()
        {
            if (mainWindow.Project == null || DataContext is not UndertaleSprite obj ||
                !obj.ProjectExportable || mainWindow.Data?.Sprites?.Contains(obj) != true)
                return;
            var project = mainWindow.Project;
            var data = mainWindow.Data;
            Dispatcher.BeginInvoke(() =>
            {
                if (ReferenceEquals(mainWindow.Project, project) && ReferenceEquals(mainWindow.Data, data) &&
                    data.Sprites.Contains(obj))
                    project.MarkAssetForExport(obj);
            });
        }

        private void ExportAllSpine(SaveFileDialog dlg, UndertaleSprite sprite)
        {
            mainWindow.ShowWarning("This seems to be a Spine sprite, .json and .atlas files will be exported together with the frames. " +
                                 "PLEASE EDIT THEM CAREFULLY! SOME MANUAL EDITING OF THE JSON MAY BE REQUIRED! THE DATA IS EXPORTED AS-IS.", "Spine warning");

            if (dlg.ShowDialog() == true)
            {
                try
                {
                    string dir = Path.GetDirectoryName(dlg.FileName);
                    string name = Path.GetFileNameWithoutExtension(dlg.FileName);
                    string path = Path.Join(dir, name);
                    string ext = Path.GetExtension(dlg.FileName);

                    if (sprite.SpineTextures.Count > 0)
                    {
                        Directory.CreateDirectory(path);

                        // textures
                        if (sprite.SpineHasTextureData)
                        {
                            foreach (var tex in sprite.SpineTextures.Select((tex, id) => new { id, tex }))
                            {
                                try
                                {
                                    File.WriteAllBytes(Paths.JoinVerifyWithinDirectory(path, tex.id + ext), tex.tex.TexBlob);
                                } 
                                catch (Exception ex) 
                                {
                                    mainWindow.ShowError("Failed to export file: " + ex.Message, "Failed to export file");
                                }
                            }
                        }

                        // json and atlas
                        File.WriteAllText(Path.Join(path, "spine.json"), sprite.SpineJSON);
                        File.WriteAllText(Path.Join(path, "spine.atlas"), sprite.SpineAtlas);
                    }
                }
                catch (Exception ex)
                {
                    mainWindow.ShowError("Failed to export: " + ex.Message, "Failed to export sprite");
                }
            }
        }

        private async void ExportAll_Click(object sender, RoutedEventArgs e)
        {
            UndertaleSprite sprite = this.DataContext as UndertaleSprite;
            if (sprite != null && !sprite.IsSpineSprite &&
                (!sprite.IsSpecialType || sprite.SSpriteType == UndertaleSprite.SpriteType.Normal))
            {
                var action = AssetQuickExport.GetAssetQuickExportAction(mainWindow, sprite);
                if (action.Enabled && action.Run != null)
                    await action.Run();
                return;
            }

            SaveFileDialog dlg = new SaveFileDialog();

            dlg.FileName = sprite.Name.Content + ".png";
            dlg.DefaultExt = ".png";
            dlg.Filter = "PNG files (.png)|*.png|All files|*";

            if (sprite.IsSpineSprite)
            {
                ExportAllSpine(dlg, sprite);
                if (sprite.SpineHasTextureData)
                    return;
            }

            if (dlg.ShowDialog() == true)
            {
                try
                {
                    bool includePadding = (mainWindow.ShowQuestion("Include padding?") == MessageBoxResult.Yes);

                    using TextureWorker worker = new();
                    if (sprite.Textures.Count > 1)
                    {
                        string dir = Path.GetDirectoryName(dlg.FileName);
                        string name = Path.GetFileNameWithoutExtension(dlg.FileName);
                        string path = Path.Join(dir, name);
                        string ext = Path.GetExtension(dlg.FileName);

                        Directory.CreateDirectory(path);
                        foreach (var tex in sprite.Textures.Select((tex, id) => new { id, tex }))
                        {
                            try
                            {
                                worker.ExportAsPNG(tex.tex.Texture, Paths.JoinVerifyWithinDirectory(path, sprite.Name.Content + "_" + tex.id + ext), null, includePadding);
                            }
                            catch (Exception ex)
                            {
                                mainWindow.ShowError("Failed to export file: " + ex.Message, "Failed to export file");
                            }
                        }
                    }
                    else if (sprite.Textures.Count == 1)
                    {
                        try
                        {
                            worker.ExportAsPNG(sprite.Textures[0].Texture, dlg.FileName, null, includePadding);
                        }
                        catch (Exception ex)
                        {
                            mainWindow.ShowError("Failed to export file: " + ex.Message, "Failed to export file");
                        }
                    }
                    else
                    {
                        mainWindow.ShowError("No frames to export", "Failed to export sprite");
                    }
                }
                catch (Exception ex)
                {
                    mainWindow.ShowError("Failed to export: " + ex.Message, "Failed to export sprite");
                }
            }
        }

        private void MaskImport_Click(object sender, RoutedEventArgs e)
        {
            UndertaleSprite sprite = this.DataContext as UndertaleSprite;
            UndertaleSprite.MaskEntry target = (sender as Button).DataContext as UndertaleSprite.MaskEntry;

            OpenFileDialog dlg = new OpenFileDialog();
            dlg.DefaultExt = ".png";
            dlg.Filter = "PNG files (.png)|*.png|All files|*";

            if (dlg.ShowDialog() == true)
            {
                try
                {
                    (int maskWidth, int maskHeight) = sprite.CalculateMaskDimensions(mainWindow.Data);
                    target.Data = TextureWorker.ReadMaskData(dlg.FileName, maskWidth, maskHeight);
                    target.Width = maskWidth;
                    target.Height = maskHeight;

                    OnAssetUpdated();
                }
                catch (Exception ex)
                {
                    mainWindow.ShowError("Failed to import file: " + ex.Message, "Failed to import file");
                }
            }
        }

        private void MaskExport_Click(object sender, RoutedEventArgs e)
        {
            UndertaleSprite sprite = this.DataContext as UndertaleSprite;
            UndertaleSprite.MaskEntry target = (sender as Button).DataContext as UndertaleSprite.MaskEntry;

            SaveFileDialog dlg = new SaveFileDialog();

            dlg.DefaultExt = ".png";
            dlg.Filter = "PNG files (.png)|*.png|All files|*";

            if (dlg.ShowDialog() == true)
            {
                try
                {
                    (int maskWidth, int maskHeight) = sprite.CalculateMaskDimensions(mainWindow.Data);
                    TextureWorker.ExportCollisionMaskPNG(target, dlg.FileName, maskWidth, maskHeight);
                }
                catch (Exception ex)
                {
                    mainWindow.ShowError("Failed to export file: " + ex.Message, "Failed to export file");
                }
            }
        }

        private void UndertaleObjectReference_Loaded(object sender, RoutedEventArgs e)
        {
            var objRef = sender as UndertaleObjectReference;

            objRef.ClearRemoveClickHandler();
            objRef.RemoveButton.Click += Remove_Click_Override;
            objRef.RemoveButton.ToolTip = "Remove texture entry";
            objRef.RemoveButton.IsEnabled = true;
            objRef.DetailsButton.ToolTip = "Open texture entry";
            objRef.ObjectText.PreviewKeyDown += ObjectText_PreviewKeyDown;
        }
        private void ObjectText_PreviewKeyDown(object sender, KeyEventArgs e)
        {
            if (e.Key == Key.Delete)
                Remove_Click_Override(sender, null);
        }
        private void Remove_Click_Override(object sender, RoutedEventArgs e)
        {
            if (DataContext is UndertaleSprite sprite && (sender as FrameworkElement).DataContext is UndertaleSprite.TextureEntry entry)
                sprite.Textures.Remove(entry);
        }
        private void RemoveMask_Clicked(object sender, RoutedEventArgs e)
        {
            if (DataContext is UndertaleSprite sprite && (sender as FrameworkElement).DataContext is UndertaleSprite.MaskEntry entry)
                sprite.CollisionMasks.Remove(entry);
        }
    }
}
