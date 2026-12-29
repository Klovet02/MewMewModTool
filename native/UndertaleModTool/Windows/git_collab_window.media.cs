using System;
using System.IO;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using ImageMagick;
using UndertaleModLib.Models;
using UndertaleModLib.Util;

namespace UndertaleModTool
{
    public sealed partial class GitCollaborationWindow
    {
        private readonly StackPanel mediaPreviewPanel = new();
        private Action<int> stepImportFrame;
        private ComboBox importTextureGroup, importSpeedSelector;
        private int importPreviewSpeedIndex = 3;

        public static int[] review_graphics_import(string title, string folder, string[] names,
            string[] details, string[] actions, Func<string>[] previews, string[][] paths,
            int[] stripCounts, string[] textureGroups, string[] selectedGroups, int[][] selectedFrames,
            object[] existingResources = null) =>
            review_media_core(title, folder, names, details, actions, previews, paths,
                stripCounts, textureGroups, selectedGroups, selectedFrames, existingResources);

        public static int[] review_media_import(string title, string folder, string[] names,
            string[] details, string[] actions, Func<string>[] previews, string[][] paths,
            int[] stripCounts, string[] textureGroups, string[] selectedGroups) =>
            review_media_core(title, folder, names, details, actions, previews, paths,
                stripCounts, textureGroups, selectedGroups, null, null);

        private static int[] review_media_core(string title, string folder, string[] names,
            string[] details, string[] actions, Func<string>[] previews, string[][] paths,
            int[] stripCounts, string[] textureGroups, string[] selectedGroups, int[][] selectedFrames,
            object[] existingResources)
        {
            int count = names?.Length ?? 0;
            if (count == 0 || details?.Length != count || actions?.Length != count ||
                previews?.Length != count || paths?.Length != count || stripCounts?.Length != count ||
                previews.Any(preview => preview == null) || paths.Any(path => path == null || path.Length == 0) ||
                stripCounts.Any(stripCount => stripCount < 0) ||
                Enumerable.Range(0, count).Any(i => stripCounts[i] == 0 && paths[i].Length != 1) ||
                selectedGroups != null && selectedGroups.Length != count ||
                selectedFrames != null && selectedFrames.Length != count ||
                existingResources != null && existingResources.Length != count)
                throw new ArgumentException(nameof(names));
            var app = Application.Current ?? throw new InvalidOperationException();
            if (!app.Dispatcher.CheckAccess())
                return app.Dispatcher.Invoke(() => review_media_core(title, folder, names,
                    details, actions, previews, paths, stripCounts, textureGroups, selectedGroups, selectedFrames, existingResources));
            var rows = names.Select((name, i) => new LocalImportRow
            {
                DisplayName = name, Detail = details[i], Badge = actions[i], Preview = previews[i],
                MediaPaths = paths[i], StripCount = stripCounts[i],
                TextureGroups = textureGroups, TextureGroup = selectedGroups?[i],
                FrameSelection = selectedFrames?[i] is int[] frames ? frames.Select(_ => true).ToArray() : null,
                ExistingResource = existingResources?[i]
            }).ToArray();
            var dialog = new GitCollaborationWindow(app.MainWindow, rows, folder, title);
            if (ShowOwnedDialog(dialog) != true)
                return null;
            if (selectedGroups != null)
                for (int i = 0; i < count; i++)
                    selectedGroups[i] = rows[i].TextureGroup;
            if (selectedFrames != null)
                for (int i = 0; i < count; i++)
                    if (rows[i].FrameSelection is bool[] frames)
                        selectedFrames[i] = Enumerable.Range(0, frames.Length).Where(index => frames[index]).ToArray();
            return Enumerable.Range(0, count).Where(i => rows[i].IsIncluded).ToArray();
        }

        private static StackPanel make_comparison_column(TextBlock title, Image picture, TextBlock size)
        {
            var column = new StackPanel
            {
                HorizontalAlignment = HorizontalAlignment.Stretch,
                Margin = new Thickness(4, 0, 4, 0)
            };
            title.FontWeight = FontWeights.SemiBold;
            column.Children.Add(title);
            var border = new Border
            {
                BorderBrush = Brushes.Gray,
                BorderThickness = new Thickness(1),
                Padding = new Thickness(4),
                MinHeight = 195
            };
            picture.SetValue(RenderOptions.BitmapScalingModeProperty, BitmapScalingMode.NearestNeighbor);
            border.Child = picture;
            column.Children.Add(border);
            size.Margin = new Thickness(0, 4, 0, 0);
            column.Children.Add(size);
            return column;
        }

        private static BitmapSource load_existing_frame(object resource, int frameIndex, out int totalFrames)
        {
            totalFrames = 0;
            if (resource is UndertaleSprite sprite)
            {
                totalFrames = sprite.Textures?.Count ?? 0;
                if (frameIndex < 0 || frameIndex >= totalFrames)
                    return null;
                return sprite_preview.get_preview(sprite, frameIndex);
            }
            if (resource is UndertaleBackground background && background.Texture != null)
            {
                totalFrames = 1;
                if (frameIndex != 0)
                    return null;
                try
                {
                    using var worker = new TextureWorker();
                    using var magick = new MagickImage(worker.GetTextureFor(background.Texture, background.Name?.Content ?? "background", false));
                    using var stream = new MemoryStream();
                    magick.Write(stream, MagickFormat.Png);
                    stream.Position = 0;
                    var bitmap = new BitmapImage();
                    bitmap.BeginInit();
                    bitmap.CacheOption = BitmapCacheOption.OnLoad;
                    bitmap.StreamSource = stream;
                    bitmap.EndInit();
                    bitmap.Freeze();
                    return bitmap;
                }
                catch
                {
                    return null;
                }
            }
            return null;
        }

        private static Button make_media_button(string content)
        {
            var button = new Button
            {
                Content = content,
                Margin = new Thickness(2, 1, 2, 1),
                Padding = new Thickness(8, 3, 8, 3)
            };
            ThemeButton(button);
            return button;
        }

        private void clear_media_preview()
        {
            stepImportFrame = null;
            importTextureGroup = importSpeedSelector = null;
            mediaPreviewPanel.Children.Clear();
        }

        private void graphics_key_down(object sender, System.Windows.Input.KeyEventArgs e)
        {
            if (System.Windows.Input.Keyboard.Modifiers != System.Windows.Input.ModifierKeys.None ||
                importTextureGroup?.IsDropDownOpen == true || importSpeedSelector?.IsDropDownOpen == true ||
                mine.SelectedItem is not LocalImportRow row)
                return;
            switch (e.Key)
            {
                case System.Windows.Input.Key.Left:
                case System.Windows.Input.Key.Right:
                    e.Handled = true;
                    stepImportFrame?.Invoke(e.Key == System.Windows.Input.Key.Left ? -1 : 1);
                    break;
                case System.Windows.Input.Key.Enter:
                    e.Handled = true;
                    if (!e.IsRepeat && row.IsAvailable)
                        row.IsIncluded = !row.IsIncluded;
                    break;
                default:
                    if ((int)e.Key < (int)System.Windows.Input.Key.A ||
                        (int)e.Key > (int)System.Windows.Input.Key.Z ||
                        importTextureGroup == null)
                        break;
                    e.Handled = true;
                    string prefix = e.Key.ToString();
                    string[] matches = importTextureGroup.Items.OfType<string>()
                        .Where(group => group.StartsWith(prefix, StringComparison.OrdinalIgnoreCase))
                        .ToArray();
                    if (matches.Length == 0)
                        break;
                    int currentIndex = importTextureGroup.SelectedItem is string selected
                        ? Array.FindIndex(matches, group => string.Equals(group, selected, StringComparison.OrdinalIgnoreCase))
                        : -1;
                    importTextureGroup.SelectedItem = matches[(currentIndex + 1) % matches.Length];
                    if (!mine.IsKeyboardFocusWithin)
                    {
                        if (mine.ItemContainerGenerator.ContainerFromItem(row) is ListBoxItem item)
                            item.Focus();
                        else
                            mine.Focus();
                    }
                    break;
            }
        }

        private void show_media_preview(LocalImportRow row)
        {
            clear_media_preview();
            if (row.MediaPaths == null || row.MediaPaths.Length == 0)
                return;
            if (row.StripCount == 0)
            {
                string path = row.MediaPaths[0];
                mediaPreviewPanel.Children.Add(SoundViewer.create_preview(
                    () => SoundAudioSource.from_file(path), row.DisplayName,
                    (owner, message, title, image) => MessageBoxExtensions.ShowMewMewDialog(
                        owner, message, title, MessageBoxButton.OK, image)));
                return;
            }
            if (row.TextureGroups?.Length > 0)
            {
                var group = new ComboBoxDark();
                importTextureGroup = group;
                group.ItemsSource = new[] { "(none)" }.Concat(row.TextureGroups).ToArray();
                group.SelectedItem = row.TextureGroup ?? "(none)";
                group.SelectionChanged += (_, _) => row.TextureGroup =
                    group.SelectedItem is string value && value != "(none)" ? value : null;
                mediaPreviewPanel.Children.Add(new TextBlock { Text = "Texture group" });
                mediaPreviewPanel.Children.Add(group);
            }
            bool isReplace = row.Badge == "Replace" && row.ExistingResource != null;
            var image = new Image { MaxHeight = isReplace ? 185 : 225, Stretch = Stretch.Uniform };
            RenderOptions.SetBitmapScalingMode(image, BitmapScalingMode.NearestNeighbor);
            Image originalImage = null;
            TextBlock originalSize = null;
            TextBlock replaceSize = null;
            FrameworkElement visualHost = image;
            if (isReplace)
            {
                originalImage = new Image { MaxHeight = 185, Stretch = Stretch.Uniform };
                originalSize = new TextBlock();
                replaceSize = new TextBlock();
                var compareGrid = new Grid();
                compareGrid.ColumnDefinitions.Add(new ColumnDefinition());
                compareGrid.ColumnDefinitions.Add(new ColumnDefinition());
                var beforeColumn = make_comparison_column(new TextBlock { Text = "Original" }, originalImage, originalSize);
                var afterColumn = make_comparison_column(new TextBlock { Text = "Replace" }, image, replaceSize);
                Grid.SetColumn(afterColumn, 1);
                compareGrid.Children.Add(beforeColumn);
                compareGrid.Children.Add(afterColumn);
                visualHost = compareGrid;
            }
            var counter = new TextBlock { VerticalAlignment = VerticalAlignment.Center };
            var bar = new StackPanel { Orientation = Orientation.Horizontal };
            var previous = make_media_button("◀");
            var next = make_media_button("▶");
            var play = make_media_button("Play");
            bar.Children.Add(previous);
            bar.Children.Add(play);
            bar.Children.Add(next);
            var speed = sprite_preview.create_speed_selector();
            importSpeedSelector = speed;
            speed.SelectedIndex = importPreviewSpeedIndex;
            bar.Children.Add(speed);
            bar.Children.Add(counter);
            mediaPreviewPanel.Children.Add(bar);
            mediaPreviewPanel.Children.Add(visualHost);
            var timer = new System.Windows.Threading.DispatcherTimer(System.Windows.Threading.DispatcherPriority.Background)
            {
                Interval = sprite_preview.preview_interval(100, sprite_preview.speed_multiplier(speed.SelectedIndex))
            };
            speed.SelectionChanged += (_, _) =>
            {
                if (speed.SelectedIndex < 0)
                    return;
                importPreviewSpeedIndex = speed.SelectedIndex;
                timer.Interval = sprite_preview.preview_interval(100, sprite_preview.speed_multiplier(speed.SelectedIndex));
            };
            int index = 0, count = row.MediaPaths.Length;
            BitmapDecoder gif = null;
            BitmapSource strip = null;
            BitmapDecoder read_bitmap(string path)
            {
                using var stream = File.OpenRead(path);
                return BitmapDecoder.Create(stream, BitmapCreateOptions.PreservePixelFormat, BitmapCacheOption.OnLoad);
            }
            if (count == 1 && Path.GetExtension(row.MediaPaths[0]).Equals(".gif", StringComparison.OrdinalIgnoreCase))
            {
                gif = read_bitmap(row.MediaPaths[0]);
                count = gif.Frames.Count;
            }
            else if (count == 1 && row.StripCount > 1)
            {
                strip = read_bitmap(row.MediaPaths[0]).Frames[0];
                count = row.StripCount;
                if (strip.PixelWidth < count || strip.PixelWidth % count != 0)
                    throw new InvalidDataException(row.MediaPaths[0]);
            }
            int incomingCount = count;
            int existingCount = 0;
            if (isReplace)
            {
                load_existing_frame(row.ExistingResource, -1, out existingCount);
                count = Math.Max(incomingCount, existingCount);
            }
            CheckBox frameCheck = null;
            TextBlock selectionCount = null;
            bool refreshingFrameSelection = false;
            void refresh_frame_selection()
            {
                if (frameCheck == null)
                    return;
                refreshingFrameSelection = true;
                try
                {
                    frameCheck.Content = "Frame " + (index + 1) + " / " + count;
                    bool inRange = index < row.FrameSelection.Length;
                    frameCheck.IsEnabled = inRange;
                    frameCheck.IsChecked = inRange && row.FrameSelection[index];
                    selectionCount.Text = row.FrameSelection.Count(frame => frame) + " / " + row.FrameSelection.Length;
                }
                finally
                {
                    refreshingFrameSelection = false;
                }
            }
            if (row.FrameSelection?.Length == incomingCount && incomingCount > 1)
            {
                bar.Children.Remove(counter);
                frameCheck = new CheckBox { VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(8, 0, 8, 0) };
                ThemeCheckBox(frameCheck);
                bar.Children.Add(frameCheck);
                var frameActions = new WrapPanel { Margin = new Thickness(0, 2, 0, 4) };
                var allFrames = make_media_button("Select all");
                var noFrames = make_media_button("Select none");
                selectionCount = new TextBlock { VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(8, 0, 0, 0) };
                frameActions.Children.Add(allFrames);
                frameActions.Children.Add(noFrames);
                frameActions.Children.Add(selectionCount);
                mediaPreviewPanel.Children.Insert(mediaPreviewPanel.Children.IndexOf(visualHost), frameActions);
                allFrames.Click += (_, _) => row.set_frame_selection(-1, true);
                noFrames.Click += (_, _) => row.set_frame_selection(-1, false);
                frameCheck.Checked += (_, _) => { if (!refreshingFrameSelection && index < row.FrameSelection.Length) row.set_frame_selection(index, true); };
                frameCheck.Unchecked += (_, _) => { if (!refreshingFrameSelection && index < row.FrameSelection.Length) row.set_frame_selection(index, false); };
                System.ComponentModel.PropertyChangedEventHandler changed = (_, e) =>
                {
                    if (e.PropertyName == nameof(LocalImportRow.FrameSelection))
                        refresh_frame_selection();
                };
                row.PropertyChanged += changed;
                image.Unloaded += (_, _) => row.PropertyChanged -= changed;
            }
            void display_frame()
            {
                BitmapSource incomingFrame = null;
                if (index < incomingCount)
                {
                    if (gif != null)
                        incomingFrame = gif.Frames[index];
                    else if (strip != null)
                    {
                        int width = strip.PixelWidth / incomingCount;
                        incomingFrame = new CroppedBitmap(strip, new Int32Rect(index * width, 0, width, strip.PixelHeight));
                    }
                    else
                        incomingFrame = read_bitmap(row.MediaPaths[index]).Frames[0];
                }
                image.Source = incomingFrame;
                if (isReplace)
                {
                    BitmapSource existingFrame = load_existing_frame(row.ExistingResource, index, out _);
                    originalImage.Source = existingFrame;
                    originalSize.Text = existingFrame == null ? "No image" :
                        existingFrame.PixelWidth + "×" + existingFrame.PixelHeight;
                    replaceSize.Text = incomingFrame == null ? "No image" :
                        incomingFrame.PixelWidth + "×" + incomingFrame.PixelHeight;
                }
                counter.Text = "Frame " + (index + 1) + " / " + count;
                refresh_frame_selection();
            }
            void step_frame(int delta)
            {
                try
                {
                    index = (index + delta + count) % count;
                    display_frame();
                }
                catch (Exception ex)
                {
                    timer.Stop();
                    play.Content = "Play";
                    SetPreviewText("Resource preview unavailable: " + ex.Message);
                }
            }
            previous.Click += (_, _) => step_frame(-1);
            next.Click += (_, _) => step_frame(1);
            play.Click += (_, _) =>
            {
                if (timer.IsEnabled)
                {
                    timer.Stop();
                    play.Content = "Play";
                }
                else
                {
                    timer.Start();
                    play.Content = "Pause";
                }
            };
            timer.Tick += (_, _) => step_frame(1);
            image.Unloaded += (_, _) => timer.Stop();
            previous.IsEnabled = next.IsEnabled = play.IsEnabled = speed.IsEnabled = count > 1;
            display_frame();
            if (count > 1)
                stepImportFrame = step_frame;
        }
    }
}
