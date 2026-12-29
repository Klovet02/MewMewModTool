using System;
using System.IO;
using System.Collections.Generic;
using System.Windows.Controls;
using Microsoft.Win32;
using static UndertaleModTool.NativeSettingsDialogs;
using System.Linq;
using System.Reflection;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;

namespace UndertaleModTool;

internal static class NativeWelcomeAppearance
{
    private static string root => Path.Combine(Settings.AppDataFolder, "welcome-appearance");
    private static string legacy_root => Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
        "MewMewModTool", "welcome-appearance");

    private static (string First, string Second, string Common, string Rare, bool Tile, string Fit, string FirstColor, string SecondColor, string Palette, string CustomColors)? last_appearance;
    private static byte[] palette_data;

    internal static void apply_resources(Settings settings)
    {
        var profile = (settings.WelcomeAppearance ?? new()).clean();
        string first_color = settings.Theme == "Custom" ? settings.ThemeWelcomeTile1Color : ThemeColorDefaults.WelcomeTile1;
        string second_color = settings.Theme == "Custom" ? settings.ThemeWelcomeTile2Color : ThemeColorDefaults.WelcomeTile2;
        var appearance = (profile.BackgroundFirst, profile.BackgroundSecond, profile.CharacterCommon, profile.CharacterRare,
            profile.TileBackground, profile.BackgroundFit, first_color, second_color, profile.CharacterPalette,
            profile.CharacterPalette == "Custom" ? string.Join(";", profile.CharacterPaletteColors.OrderBy(pair => pair.Key)
                .Select(pair => pair.Key + "=" + pair.Value)) : "");
        if (last_appearance == appearance)
            return;
        last_appearance = appearance;
        BitmapSource first = image(profile.BackgroundFirst, "MewMewWelcomeTile1.png",
            NativeTheme.color(first_color, ThemeColorDefaults.WelcomeTile1));
        BitmapSource second = image(profile.BackgroundSecond, "MewMewWelcomeTile2.png",
            NativeTheme.color(second_color, ThemeColorDefaults.WelcomeTile2));
        BitmapSource common = image(profile.CharacterCommon, "MewMewWelcomeBottom_alt.png", palette: profile);
        BitmapSource rare = image(profile.CharacterRare, "MewMewWelcomeBottom.png", palette: profile);
        Brush background = background_brush(profile, first, second);
        var resources = Application.Current.Resources;
        resources["MewMewWelcomeBackground"] = background;
        resources["MewMewWelcomeOpacity"] = profile.TileBackground ? 0.5 : 0.78;
        resources["MewMewWelcomeMask"] = BackgroundMask(profile);
        resources["MewMewWelcomeCommon"] = common;
        resources["MewMewWelcomeRare"] = rare;
        resources["MewMewWelcomeCommonWidth"] = common.PixelWidth * 4.0;
        resources["MewMewWelcomeCommonHeight"] = common.PixelHeight * 4.0;
        resources["MewMewWelcomeRareWidth"] = rare.PixelWidth * 4.0;
        resources["MewMewWelcomeRareHeight"] = rare.PixelHeight * 4.0;
    }

    private static Brush background_brush(WelcomeAppearanceProfile profile, BitmapSource first, BitmapSource second)
    {
        Brush background;
        if (profile.TileBackground)
            background = CreateTileBrush(first, second, 2.0, 0.35, 1.0);
        else
        {
            var brush = new ImageBrush(first)
            {
                Stretch = profile.BackgroundFit switch
                {
                    "Fit" => Stretch.Uniform,
                    "Stretch" => Stretch.Fill,
                    _ => Stretch.UniformToFill
                },
                AlignmentX = AlignmentX.Center,
                AlignmentY = AlignmentY.Center
            };
            brush.Freeze();
            background = brush;
        }
        return background;
    }

    private static BitmapSource image(string key, string fallback, Color? tint = null, WelcomeAppearanceProfile palette = null)
    {
        string path = image_path(key);
        if (path != null)
        {
            try
            {
                using var stream = File.OpenRead(path);
                var decoder = BitmapDecoder.Create(stream, BitmapCreateOptions.DelayCreation, BitmapCacheOption.OnDemand);
                var frame = decoder.Frames[0];
                if (frame.PixelWidth > 16384 || frame.PixelHeight > 16384 ||
                    (long)frame.PixelWidth * frame.PixelHeight > 64000000)
                    throw new InvalidDataException("The image is invalid or exceeds the 64-megapixel limit.");
                var bitmap = new WriteableBitmap(frame);
                bitmap.Freeze();
                return bitmap;
            }
            catch (Exception error)
            {
                System.Diagnostics.Debug.WriteLine(error);
            }
        }
        var result = new BitmapImage(new Uri("pack://application:,,,/Resources/" + fallback));
        result.Freeze();
        return tint.HasValue ? BitmapColorTint.Apply(result, tint.Value) : apply_palette(result, palette);
    }

    private static byte[] palette_pixels()
    {
        if (palette_data != null)
            return palette_data;
        var table = new BitmapImage(new Uri("pack://application:,,,/Resources/spr_pink_pal.png"));
        var colors = new FormatConvertedBitmap(table, PixelFormats.Bgra32, null, 0);
        if (colors.PixelWidth != 4)
            return Array.Empty<byte>();
        palette_data = new byte[colors.PixelHeight * 16];
        colors.CopyPixels(palette_data, 16, 0);
        return palette_data;
    }

    private static BitmapSource apply_palette(BitmapSource source, WelcomeAppearanceProfile palette)
    {
        string name = welcome_palette.clean(palette?.CharacterPalette);
        if (name == welcome_palette.Names[0])
            return source;
        byte[] data = palette_pixels();
        if (name != "Custom" && data.Length == 0)
            return source;
        var converted = new FormatConvertedBitmap(source, PixelFormats.Bgra32, null, 0);
        int stride = checked(source.PixelWidth * 4);
        byte[] pixels = new byte[checked(stride * source.PixelHeight)];
        converted.CopyPixels(pixels, stride, 0);
        welcome_palette.apply(pixels, data, name, palette?.CharacterPaletteColors);
        var result = BitmapSource.Create(source.PixelWidth, source.PixelHeight,
            source.DpiX > 0 ? source.DpiX : 96, source.DpiY > 0 ? source.DpiY : 96,
            PixelFormats.Bgra32, null, pixels, stride);
        result.Freeze();
        return result;
    }

    internal static BitmapSource missing_help_image() =>
        image(null, "MewMewHelpMissing.png", palette: Settings.Instance.WelcomeAppearance);

    internal static Brush help_background()
    {
        BitmapSource first = image(null, "MewMewWelcomeTile1.png", NativeTheme.color(ThemeColorDefaults.WelcomeTile1, ThemeColorDefaults.WelcomeTile1));
        BitmapSource second = image(null, "MewMewWelcomeTile2.png", NativeTheme.color(ThemeColorDefaults.WelcomeTile2, ThemeColorDefaults.WelcomeTile2));
        return CreateTileBrush(first, second, 3.0, 0.9, 0.075);
    }

    internal static Brush startup_background()
    {
        BitmapSource first = image(null, "MewMewWelcomeTile1.png", Colors.White);
        BitmapSource second = image(null, "MewMewWelcomeTile2.png", Colors.White);
        return CreateTileBrush(first, second, 3.0, 0.9, 0.075);
    }

    private static Brush CreateTileBrush(BitmapSource first, BitmapSource second, double scale, double spacing, double opacity)
    {
        double width = Math.Max(first.PixelWidth, second.PixelWidth) * scale;
        double height = Math.Max(first.PixelHeight, second.PixelHeight) * scale;
        double cellWidth = width + Math.Round(width * spacing);
        double cellHeight = height + Math.Round(height * spacing);
        var drawings = new DrawingGroup();
        drawings.Children.Add(new ImageDrawing(first, new Rect(0, 0, width, height)));
        drawings.Children.Add(new ImageDrawing(second, new Rect(cellWidth, 0, width, height)));
        drawings.Children.Add(new ImageDrawing(second, new Rect(0, cellHeight, width, height)));
        drawings.Children.Add(new ImageDrawing(first, new Rect(cellWidth, cellHeight, width, height)));
        if (drawings.CanFreeze)
            drawings.Freeze();
        var result = new DrawingBrush(drawings)
        {
            Opacity = opacity,
            TileMode = TileMode.Tile,
            ViewboxUnits = BrushMappingMode.Absolute,
            Viewbox = new Rect(0, 0, cellWidth * 2, cellHeight * 2),
            ViewportUnits = BrushMappingMode.Absolute,
            Viewport = new Rect(0, 0, cellWidth * 2, cellHeight * 2),
            Stretch = Stretch.Fill,
            AlignmentX = AlignmentX.Left,
            AlignmentY = AlignmentY.Top
        };
        if (result.CanFreeze)
            result.Freeze();
        return result;
    }

    internal static Brush BackgroundMask(WelcomeAppearanceProfile profile)
    {
        bool tiled = profile?.TileBackground != false;
        var mask = new LinearGradientBrush
        {
            StartPoint = new Point(0, 0),
            EndPoint = new Point(0, 1)
        };
        if (tiled)
        {
            mask.GradientStops.Add(new GradientStop(Color.FromArgb(48, 255, 255, 255), 0));
            mask.GradientStops.Add(new GradientStop(Color.FromArgb(48, 255, 255, 255), 0.46));
            mask.GradientStops.Add(new GradientStop(Color.FromArgb(150, 255, 255, 255), 0.62));
            mask.GradientStops.Add(new GradientStop(Color.FromArgb(255, 255, 255, 255), 0.78));
        }
        else
        {
            mask.GradientStops.Add(new GradientStop(Color.FromArgb(86, 255, 255, 255), 0));
            mask.GradientStops.Add(new GradientStop(Color.FromArgb(112, 255, 255, 255), 0.28));
            mask.GradientStops.Add(new GradientStop(Color.FromArgb(255, 255, 255, 255), 0.68));
        }
        if (mask.CanFreeze)
            mask.Freeze();
        return mask;
    }

    internal static void initialize()
    {
        var settings = Settings.Instance;
        if (settings.NativePresetsImported && settings.NativePresetRevision >= 1)
            return;
        try
        {
            if (!settings.NativePresetsImported)
            {
                ThemePresetStore.import_legacy();
                string path = Path.Combine(legacy_root, "current.json");
                if (File.Exists(path) && new FileInfo(path).Length <= 16384)
                    settings.WelcomeAppearance = JsonSerializer.Deserialize<WelcomeAppearanceProfile>(File.ReadAllText(path))?.clean() ?? new();
            }
            bool failed = false;
            ThemePresetStore.RegisterBundledPresets(typeof(NativeWelcomeAppearance).Assembly, import_image,
                (name, error) =>
                {
                    failed = true;
                    System.Diagnostics.Debug.WriteLine(name + ": " + error);
                }, settings.NativePresetsImported ? name => name == "MewMew.ThemePresets.DirectoryOpus.zip" : null);
            if (!failed)
            {
                settings.NativePresetsImported = true;
                settings.NativePresetRevision = 1;
                Settings.Save();
            }
        }
        catch (Exception error)
        {
            System.Diagnostics.Debug.WriteLine(error);
        }
    }

    internal static byte[] export_image(string key)
    {
        string path = image_path(key);
        if (path == null || new FileInfo(path).Length > 25 * 1024 * 1024)
            throw new InvalidDataException("Invalid theme preset.");
        return File.ReadAllBytes(path);
    }

    internal static string import_image(string key, byte[] data)
    {
        if (WelcomeAppearanceProfile.ValidImageKey(key) != key || data == null ||
            data.Length == 0 || data.Length > 25 * 1024 * 1024)
            throw new InvalidDataException("Invalid theme preset.");
        using (var input = new MemoryStream(data, false))
        {
            var decoder = BitmapDecoder.Create(input, BitmapCreateOptions.DelayCreation, BitmapCacheOption.OnDemand);
            var frame = decoder.Frames.FirstOrDefault();
            if (frame == null || frame.PixelWidth > 16384 || frame.PixelHeight > 16384 ||
                (long)frame.PixelWidth * frame.PixelHeight > 64000000)
                throw new InvalidDataException("The image is invalid or exceeds the 64-megapixel limit.");
        }
        string name = "images/" + Convert.ToHexStringLower(SHA256.HashData(data)) + Path.GetExtension(key).ToLowerInvariant();
        string path = Path.Combine(root, name.Replace('/', Path.DirectorySeparatorChar));
        if (!File.Exists(path))
            AtomicFileWrite.Write(path, stream => stream.Write(data), overwrite: false);
        return name;
    }

    internal static string image_path(string key)
    {
        if (string.IsNullOrEmpty(key) || WelcomeAppearanceProfile.ValidImageKey(key) != key)
            return null;
        foreach (string folder in new[] { root, legacy_root })
        {
            string path = Path.Combine(folder, key.Replace('/', Path.DirectorySeparatorChar));
            if (File.Exists(path) && (File.GetAttributes(path) & FileAttributes.ReparsePoint) == 0)
                return path;
        }
        return null;
    }

    internal static string GetSlot(WelcomeAppearanceProfile profile, int slot) => slot switch
    {
        0 => profile.BackgroundFirst,
        1 => profile.BackgroundSecond,
        2 => profile.CharacterCommon,
        _ => profile.CharacterRare
    };

    internal static void SetSlot(WelcomeAppearanceProfile profile, int slot, string key)
    {
        key = WelcomeAppearanceProfile.ValidImageKey(key);
        switch (slot)
        {
            case 0:
                profile.BackgroundFirst = key;
                break;
            case 1:
                profile.BackgroundSecond = key;
                break;
            case 2:
                profile.CharacterCommon = key;
                break;
            case 3:
                profile.CharacterRare = key;
                break;
        }
    }

    private static BitmapSource preview_image(WelcomeAppearanceProfile profile, int slot)
    {
        var palette = NativeTheme.capture(Settings.Instance);
        return slot switch
        {
            0 => image(profile.BackgroundFirst, "MewMewWelcomeTile1.png", NativeTheme.color(palette.WelcomeTile1Color, ThemeColorDefaults.WelcomeTile1)),
            1 => image(profile.BackgroundSecond, "MewMewWelcomeTile2.png", NativeTheme.color(palette.WelcomeTile2Color, ThemeColorDefaults.WelcomeTile2)),
            2 => image(profile.CharacterCommon, "MewMewWelcomeBottom_alt.png", palette: profile),
            _ => image(profile.CharacterRare, "MewMewWelcomeBottom.png", palette: profile)
        };
    }

    private static string import_image(string source)
    {
        string extension = Path.GetExtension(source).ToLowerInvariant();
        if (extension is not (".png" or ".jpg" or ".jpeg" or ".bmp"))
            throw new InvalidOperationException("Choose a PNG, JPG, or BMP image.");
        if (!File.Exists(source) || new FileInfo(source).Length > 25 * 1024 * 1024)
            throw new InvalidOperationException("The image must exist and be smaller than 25 MB.");
        return import_image("images/" + Guid.NewGuid().ToString("N") + extension, File.ReadAllBytes(source));
    }

    private static void apply_to_current_theme(WelcomeAppearanceProfile profile)
    {
        var settings = Settings.Instance;
        var safe = profile.clean();
        if (settings.Theme == "Custom" && !string.IsNullOrEmpty(settings.ThemeActivePresetName))
            ThemePresetStore.SaveWelcome(settings.ThemeActivePresetName, safe);
        else
            ThemePresetStore.SaveLegacy(settings, safe);
        settings.WelcomeAppearance = safe;
        Settings.Save();
        apply_resources(settings);
    }

    internal static void show(Window owner)
    {
        var window = new MewWindow
        {
            Title = "Mew Mew - Theme - Welcome Screen",
            Owner = owner,
            Width = 735,
            Height = 810,
            MinWidth = 600,
            MinHeight = 540,
            WindowStartupLocation = WindowStartupLocation.CenterOwner,
            ShowInTaskbar = false
        };
        fit_settings_window(window);

        WelcomeAppearanceProfile working = (Settings.Instance.WelcomeAppearance ?? new()).Copy();
        var root = new StackPanel { Margin = new Thickness(16) };
        var scroll = new ScrollViewer
        {
            VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
            HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled,
            Content = root
        };
        window.Content = scroll;
        smooth_scroll.init(window, () => Settings.Instance.smooth_scroll_resources, nameof(Settings.smooth_scroll_resources));
        root.Children.Add(new TextBlock
        {
            Text = "Welcome Screen",
            FontSize = 19,
            FontWeight = FontWeights.Bold,
            Margin = new Thickness(0, 0, 0, 8)
        });
        root.Children.Add(new TextBlock
        {
            Text = "Customize the Welcome Screen art. Images are copied into Mew Mew's settings folder.",
            TextWrapping = TextWrapping.Wrap,
            Margin = new Thickness(0, 0, 0, 12),
            Opacity = 0.8
        });

        var mainPreviewGroup = new GroupBox
        {
            Header = "Welcome Screen preview",
            HorizontalContentAlignment = HorizontalAlignment.Stretch,
            Padding = new Thickness(8),
            Margin = new Thickness(0, 0, 0, 12)
        };
        var stage = new Grid
        {
            Height = 200,
            HorizontalAlignment = HorizontalAlignment.Stretch,
            ClipToBounds = true
        };
        var stageBase = new Border { Background = new SolidColorBrush(Color.FromRgb(35, 35, 42)) };
        stage.Children.Add(stageBase);
        var stageBackground = new Border { IsHitTestVisible = false };
        stage.Children.Add(stageBackground);
        var heading = new TextBlock
        {
            Text = "Welcome to MewMewModTool, mew!",
            FontSize = 17,
            FontWeight = FontWeights.Bold,
            HorizontalAlignment = HorizontalAlignment.Center,
            VerticalAlignment = VerticalAlignment.Top,
            Margin = new Thickness(0, 19, 0, 0),
            Foreground = Brushes.White
        };
        Panel.SetZIndex(heading, 1);
        stage.Children.Add(heading);
        var stageForeground = new Image
        {
            Stretch = Stretch.Uniform,
            HorizontalAlignment = HorizontalAlignment.Center,
            VerticalAlignment = VerticalAlignment.Bottom,
            MaxHeight = 112,
            Margin = new Thickness(0, 0, 0, 2),
            SnapsToDevicePixels = true
        };
        RenderOptions.SetBitmapScalingMode(stageForeground, BitmapScalingMode.NearestNeighbor);
        Panel.SetZIndex(stageForeground, 2);
        stage.Children.Add(stageForeground);
        mainPreviewGroup.Content = stage;
        root.Children.Add(mainPreviewGroup);

        var layout = new GroupBox
        {
            Header = "Background layout",
            Padding = new Thickness(8),
            Margin = new Thickness(0, 0, 0, 10)
        };
        var layoutStack = new StackPanel();
        layout.Content = layoutStack;
        var tiled = make_check(
            "Tile the background",
            "On: alternate the two background images as a checkerboard.\nOff: show the first image as one background.",
            working.TileBackground);
        layoutStack.Children.Add(tiled);
        var fit = new ComboBoxDark { Width = 210 };
        fit.Items.Add("Fill area (crop to fit)");
        fit.Items.Add("Fit entire image");
        fit.Items.Add("Stretch to fill");
        layoutStack.Children.Add(make_labeled_row("Single image:", fit,
            "When tiling is off, the second background image is not used."));
        root.Children.Add(layout);

        var slotsGroup = new GroupBox
        {
            Header = "Art",
            Padding = new Thickness(8),
            Margin = new Thickness(0, 0, 0, 10)
        };
        var slots = new StackPanel();
        slotsGroup.Content = slots;
        root.Children.Add(slotsGroup);
        var characterPalette = new ComboBoxDark { Width = 210 };
        foreach (string name in welcome_palette.Names)
            characterPalette.Items.Add(name);
        slots.Children.Add(make_labeled_row("Pink and Maddie palette:", characterPalette,
            "Applies to the built-in character art, including the missing Help article illustration."));
        var thumbnails = new List<Image>();
        var defaults = new List<TextBlock>();
        var secondRow = new StackPanel();
        bool refreshing = false;
        var customGroup = new GroupBox { Header = "Custom palette", Padding = new Thickness(8), Margin = new Thickness(0, 6, 0, 8) };
        var customBody = new StackPanel();
        customGroup.Content = customBody;
        slots.Children.Add(customGroup);
        var baseRow = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(0, 0, 0, 6) };
        baseRow.Children.Add(new TextBlock { Text = "Copy from:", VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 0, 8, 0) });
        var paletteBase = new ComboBoxDark { Width = 150, ItemsSource = welcome_palette.Names.Take(4).ToArray(), SelectedIndex = 0 };
        baseRow.Children.Add(paletteBase);
        var copyColors = new ButtonDark { Content = "Copy colors", Margin = new Thickness(8, 0, 0, 0), Padding = new Thickness(8, 2, 8, 2) };
        baseRow.Children.Add(copyColors);
        customBody.Children.Add(baseRow);

        var customGrid = new Grid();
        customGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        customGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        var previews = new StackPanel { VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 0, 6, 0) };
        string[] previewNames = { "MewMewWelcomeBottom_alt.png", "MewMewWelcomeBottom.png", "MewMewHelpMissing.png" };
        var palettePreviews = new List<Image>();
        foreach (string _ in previewNames)
        {
            var preview = new Image { Stretch = Stretch.Uniform, MaxWidth = 180, Height = 88, Margin = new Thickness(0, 3, 0, 3) };
            RenderOptions.SetBitmapScalingMode(preview, BitmapScalingMode.NearestNeighbor);
            previews.Children.Add(preview);
            palettePreviews.Add(preview);
        }
        customGrid.Children.Add(previews);
        var customRows = new StackPanel();
        var customScroll = new ScrollViewer { Content = customRows, MaxHeight = 305,
            VerticalScrollBarVisibility = ScrollBarVisibility.Auto, HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled };
        Grid.SetColumn(customScroll, 1);
        customGrid.Children.Add(customScroll);
        customBody.Children.Add(customGrid);
        var paletteFields = new List<(string Key, TextBox Box)>();
        foreach (var group in welcome_palette.Slots.GroupBy(slot => slot.Group))
        {
            var section = new StackPanel();
            customRows.Children.Add(new GroupBox { Header = group.Key, Content = section, Margin = new Thickness(0, 0, 0, 6), Padding = new Thickness(4) });
            foreach (var slot in group)
            {
                TextBox field = add_color_row(section, slot.Label, slot.Color, value =>
                {
                    if (refreshing)
                        return;
                    working.CharacterPaletteColors[slot.Color] = value;
                    Refresh(false);
                });
                paletteFields.Add((slot.Color, field));
            }
        }
        string[] labels =
        {
            "Background - first tile / full image",
            "Background - second tile",
            "MewMews",
            "Noticing"
        };
        string[] hints =
        {
            "The first checkerboard tile, or the full background when tiling is off.",
            "The second background tile. Ignored when tiling is off.",
            "The image normally shown at the bottom of the Welcome Screen.",
            "The occasional alternate bottom image, shown about once in ten visits."
        };

        void AddSlot(int slot)
        {
            var row = new Grid { Margin = new Thickness(0, 3, 0, 8) };
            row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            row.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            row.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

            var left = new StackPanel { VerticalAlignment = VerticalAlignment.Center };
            left.Children.Add(new TextBlock { Text = labels[slot], FontWeight = FontWeights.SemiBold, TextWrapping = TextWrapping.Wrap });
            left.Children.Add(new TextBlock { Text = hints[slot], Opacity = 0.7, TextWrapping = TextWrapping.Wrap, MaxWidth = 320 });
            var imageLabel = new TextBlock { FontSize = 11, Opacity = 0.7 };
            defaults.Add(imageLabel);
            left.Children.Add(imageLabel);
            Grid.SetColumn(left, 0);
            row.Children.Add(left);

            var thumbnail = new Image
            {
                Width = 94,
                Height = 65,
                Margin = new Thickness(8, 0, 8, 0),
                Stretch = Stretch.Uniform,
                SnapsToDevicePixels = true
            };
            thumbnails.Add(thumbnail);
            RenderOptions.SetBitmapScalingMode(thumbnail, BitmapScalingMode.NearestNeighbor);
            Grid.SetColumn(thumbnail, 1);
            row.Children.Add(thumbnail);

            var buttons = new StackPanel { VerticalAlignment = VerticalAlignment.Center };
            var choose = new ButtonDark { Content = "Choose…" };
            choose.Padding = new Thickness(8, 3, 8, 3);
            choose.Margin = new Thickness(0, 0, 0, 4);
            choose.Click += (_, _) =>
            {
                var picker = new OpenFileDialog
                {
                    Title = "Choose " + labels[slot],
                    Filter = "Image files|*.png;*.jpg;*.jpeg;*.bmp|All files|*.*",
                    CheckFileExists = true,
                    Multiselect = false
                };
                if (picker.ShowDialog(window) != true)
                    return;
                try
                {
                    SetSlot(working, slot,
                        import_image(picker.FileName));
                    Refresh();
                }
                catch (Exception ex)
                {
                    MessageBoxExtensions.ShowMewMewDialog(window, ex.Message, "Image could not be imported",
                        MessageBoxButton.OK, MessageBoxImage.Warning);
                }
            };
            buttons.Children.Add(choose);
            var revert = new ButtonDark { Content = "Default" };
            revert.Padding = new Thickness(8, 3, 8, 3);
            revert.Click += (_, _) =>
            {
                SetSlot(working, slot, "");
                Refresh();
            };
            buttons.Children.Add(revert);
            Grid.SetColumn(buttons, 2);
            row.Children.Add(buttons);
            slots.Children.Add(row);
            if (slot == 1)
                secondRow = buttons;
        }
        for (int i = 0; i < 4; i++)
            AddSlot(i);

        var note = new TextBlock
        {
            Text = "Choose images and layout, then Apply to update the Welcome Screen.",
            TextWrapping = TextWrapping.Wrap,
            Opacity = 0.78,
            Margin = new Thickness(0, 0, 0, 12)
        };
        root.Children.Add(note);
        var footer = new DockPanel { LastChildFill = false };
        var restore = new ButtonDark { Content = "Restore defaults" };
        restore.Margin = new Thickness(0, 0, 8, 0);
        restore.Click += (_, _) =>
        {
            working = new WelcomeAppearanceProfile();
            Refresh();
        };
        DockPanel.SetDock(restore, Dock.Left);
        footer.Children.Add(restore);

        var close = new ButtonDark { Content = "Close" };
        close.Width = 88;
        close.Click += (_, _) => window.Close();
        DockPanel.SetDock(close, Dock.Right);
        footer.Children.Add(close);
        var apply = new ButtonDark { Content = "Apply" };
        apply.Width = 88;
        apply.Margin = new Thickness(0, 0, 7, 0);
        apply.Click += (_, _) =>
        {
            try
            {
                apply_to_current_theme(working);
            }
            catch (Exception ex)
            {
                MessageBoxExtensions.ShowMewMewDialog(window, ex.Message, "Could not apply Welcome Screen settings",
                    MessageBoxButton.OK, MessageBoxImage.Warning);
            }
        };
        DockPanel.SetDock(apply, Dock.Right);
        footer.Children.Add(apply);
        root.Children.Add(footer);

        void Refresh(bool fields = true)
        {
            refreshing = true;
            try
            {
                characterPalette.SelectedItem = welcome_palette.clean(working.CharacterPalette);
                bool custom = working.CharacterPalette == "Custom";
                customGroup.Visibility = custom ? Visibility.Visible : Visibility.Collapsed;
                if (custom)
                {
                    if (fields)
                        foreach (var field in paletteFields)
                            field.Box.Text = working.CharacterPaletteColors.GetValueOrDefault(field.Key, field.Key);
                    for (int i = 0; i < palettePreviews.Count; i++)
                        palettePreviews[i].Source = image(null, previewNames[i], palette: working);
                }
                tiled.IsChecked = working.TileBackground;
                fit.SelectedIndex = working.BackgroundFit switch { "Fit" => 1, "Stretch" => 2, _ => 0 };
                fit.IsEnabled = !working.TileBackground;
                secondRow.IsEnabled = working.TileBackground;
                for (int i = 0; i < 4; i++)
                {
                    thumbnails[i].Source = preview_image(working, i);
                    defaults[i].Text = string.IsNullOrEmpty(GetSlot(working, i))
                        ? "Default" : "Custom image";
                }
                stageBackground.Background = background_brush(working, preview_image(working, 0), preview_image(working, 1));
                stageBackground.Opacity = working.TileBackground ? 0.5 : 0.78;
                stageBackground.OpacityMask = BackgroundMask(working);
                stageForeground.Source = preview_image(working, 2);
            }
            finally
            {
                refreshing = false;
            }
        }
        characterPalette.SelectionChanged += (_, _) =>
        {
            if (!refreshing && characterPalette.SelectedItem is string name)
            {
                if (name == "Custom" && working.CharacterPaletteColors.Count == 0)
                    working.CharacterPaletteColors = welcome_palette.from_preset(palette_pixels(), working.CharacterPalette);
                if (name != "Custom")
                    paletteBase.SelectedItem = name;
                working.CharacterPalette = welcome_palette.clean(name);
                Refresh();
            }
        };
        copyColors.Click += (_, _) =>
        {
            if (paletteBase.SelectedItem is string name)
            {
                working.CharacterPaletteColors = welcome_palette.from_preset(palette_pixels(), name);
                Refresh();
            }
        };
        tiled.Checked += (_, _) =>
        {
            if (!refreshing)
            {
                working.TileBackground = true;
                Refresh();
            }
        };
        tiled.Unchecked += (_, _) =>
        {
            if (!refreshing)
            {
                working.TileBackground = false;
                Refresh();
            }
        };
        fit.SelectionChanged += (_, _) =>
        {
            if (refreshing)
                return;
            working.BackgroundFit = fit.SelectedIndex switch
            {
                1 => "Fit",
                2 => "Stretch",
                _ => "Fill"
            };
            Refresh();
        };
        if (working.CharacterPalette != "Custom")
            paletteBase.SelectedItem = welcome_palette.clean(working.CharacterPalette);
        Refresh();
        window.ShowDialog();
    }

    private static string Presets => Path.Combine(root, "presets");

    internal static void import_legacy_presets()
    {
        var settings = Settings.Instance;
        if (settings.NativeWelcomePresetsImported)
            return;
        string legacy = Path.Combine(legacy_root, "presets");
        if (Directory.Exists(legacy))
        {
            foreach (string path in Directory.EnumerateFiles(legacy, "*.json"))
            {
                if ((File.GetAttributes(path) & FileAttributes.ReparsePoint) != 0)
                    continue;
                var preset = ReadPreset(path);
                if (preset == null || FindPreset(preset.Name) != null)
                    continue;
                string destination = Path.Combine(Presets, "preset-" + Guid.NewGuid().ToString("N") + ".json");
                AtomicFileWrite.Write(destination, stream => JsonSerializer.Serialize(stream, preset), overwrite: false);
            }
        }
        settings.NativeWelcomePresetsImported = true;
        Settings.Save();
    }

    private sealed class NamedPreset
    {
        public NamedPreset()
        {
        }

        public string Name { get; set; } = "";
        public WelcomeAppearanceProfile Profile { get; set; } = new();
    }

    internal static string[] PresetNames()
    {
        try
        {
            if (!Directory.Exists(Presets))
                return Array.Empty<string>();
            return Directory.EnumerateFiles(Presets, "*.json").Where(path => (File.GetAttributes(path) & FileAttributes.ReparsePoint) == 0)
                .Select(ReadPreset).Where(p => p != null)
                .Select(p => p.Name).Distinct(StringComparer.OrdinalIgnoreCase)
                .OrderBy(n => n, StringComparer.OrdinalIgnoreCase).ToArray();
        }
        catch (Exception ex)
        {
            System.Diagnostics.Debug.WriteLine(ex);
            return Array.Empty<string>();
        }
    }

    private static NamedPreset ReadPreset(string path)
    {
        try
        {
            if (new FileInfo(path).Length > 16384)
                return null;
            var preset = JsonSerializer.Deserialize<NamedPreset>(File.ReadAllText(path));
            if (preset == null || !ValidPresetName(preset.Name))
                return null;
            preset.Profile = (preset.Profile ?? new()).clean();
            return preset;
        }
        catch (Exception ex)
        {
            System.Diagnostics.Debug.WriteLine(ex);
            return null;
        }
    }

    private static bool ValidPresetName(string name) =>
        !string.IsNullOrWhiteSpace(name) && name.Length <= 64 &&
        name.Trim() == name && !name.Any(char.IsControl);

    private static string FindPreset(string name)
    {
        if (!Directory.Exists(Presets))
            return null;
        foreach (string path in Directory.EnumerateFiles(Presets, "*.json").Where(path => (File.GetAttributes(path) & FileAttributes.ReparsePoint) == 0))
        {
            var preset = ReadPreset(path);
            if (preset != null && string.Equals(preset.Name, name, StringComparison.OrdinalIgnoreCase))
                return path;
        }
        return null;
    }

    internal static WelcomeAppearanceProfile LoadPreset(string name)
    {
        string path = FindPreset(name);
        return path == null ? null : ReadPreset(path)?.Profile.Copy();
    }

    internal static void DeletePreset(string name)
    {
        string path = FindPreset(name);
        if (path != null)
            File.Delete(path);
    }
}
