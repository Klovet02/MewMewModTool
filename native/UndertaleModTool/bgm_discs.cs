using System;
using System.IO;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;

namespace UndertaleModTool;

internal sealed class NowPlayingDiscOption
{
    public string Name { get; }
    public BitmapSource Preview { get; }

    internal NowPlayingDiscOption(string name, BitmapSource preview)
    {
        Name = name;
        Preview = preview;
    }
}

internal static class NowPlayingDiscImages
{
    private const int TileSize = 36;
    private static readonly Lazy<BitmapSource[]> Sprites = new(LoadSprites);
    private static BitmapSource cachedTheme;
    private static Color cachedAccent;
    private static Color cachedShade;
    private static Color cachedOutline;

    internal static int pick_style(int style) =>
        style >= 1 && style < Settings.BackgroundMusicDiscStyleCount
            ? style : Random.Shared.Next(2, Settings.BackgroundMusicDiscStyleCount);

    internal static BitmapSource Get(int style, NativeTheme.Palette theme)
    {
        var sprites = Sprites.Value;
        if (style >= 2 && style < Settings.BackgroundMusicDiscStyleCount)
            return sprites[style - 1];

        Color accent = theme.Highlight;
        Color shade = Blend(accent, theme.Window, 0.35);
        Color outline = theme.Text;
        if (cachedTheme != null && cachedAccent == accent && cachedShade == shade && cachedOutline == outline)
            return cachedTheme;

        var source = new FormatConvertedBitmap(sprites[0], PixelFormats.Bgra32, null, 0);
        byte[] pixels = new byte[TileSize * TileSize * 4];
        source.CopyPixels(pixels, TileSize * 4, 0);
        for (int i = 0; i < pixels.Length; i += 4)
        {
            if (pixels[i + 3] == 0)
                continue;
            Color color = pixels[i] == 0 ? outline : pixels[i] == 142 ? shade : accent;
            pixels[i] = color.B;
            pixels[i + 1] = color.G;
            pixels[i + 2] = color.R;
        }
        cachedTheme = BitmapSource.Create(TileSize, TileSize, 96, 96, PixelFormats.Bgra32, null, pixels, TileSize * 4);
        cachedTheme.Freeze();
        cachedAccent = accent;
        cachedShade = shade;
        cachedOutline = outline;
        return cachedTheme;
    }

    private static BitmapSource[] LoadSprites()
    {
        var atlas = LoadImage("MewMew.MusicDiscs.Atlas.png");
        var sprites = new BitmapSource[Settings.BackgroundMusicDiscStyleCount - 1];
        if (atlas.PixelWidth != TileSize * sprites.Length || atlas.PixelHeight != TileSize)
            throw new InvalidDataException("Invalid disc atlas dimensions.");
        for (int i = 0; i < sprites.Length; i++)
        {
            var sprite = new CroppedBitmap(atlas, new Int32Rect(i * TileSize, 0, TileSize, TileSize));
            sprite.Freeze();
            sprites[i] = sprite;
        }
        sprites[3] = LoadImage("MewMew.MusicDiscs.NoTruth.png");
        return sprites;
    }

    private static BitmapSource LoadImage(string resource)
    {
        using var stream = typeof(NowPlayingDiscImages).Assembly.GetManifestResourceStream(resource)
            ?? throw new InvalidDataException(resource);
        var frame = BitmapDecoder.Create(stream, BitmapCreateOptions.PreservePixelFormat, BitmapCacheOption.OnLoad).Frames[0];
        frame.Freeze();
        return frame;
    }

    private static Color Blend(Color a, Color b, double amount) =>
        Color.FromRgb((byte)Math.Round(a.R + (b.R - a.R) * amount),
            (byte)Math.Round(a.G + (b.G - a.G) * amount),
            (byte)Math.Round(a.B + (b.B - a.B) * amount));
}
