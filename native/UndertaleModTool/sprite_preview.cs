using System;
using System.Collections;
using System.IO;
using System.IO.Compression;
using System.Security.Cryptography;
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


internal static class sprite_preview
{
    internal static readonly object DecodeGate = new();
    private static readonly double[] PreviewSpeeds = { 0.125, 0.25, 0.5, 1, 2, 4, 8 };

    internal static UndertaleModTool.ComboBoxDark create_speed_selector()
    {
        var selector = new UndertaleModTool.ComboBoxDark
        {
            MinWidth = 76,
            Margin = new Thickness(2, 1, 2, 1),
            VerticalAlignment = VerticalAlignment.Center,
            ToolTip = "Preview speed",
            IsEnabled = false
        };
        foreach (double speed in PreviewSpeeds)
            selector.Items.Add(speed.ToString("0.###", System.Globalization.CultureInfo.InvariantCulture) + "×");
        selector.SelectedIndex = Array.IndexOf(PreviewSpeeds, 1.0);
        return selector;
    }

    internal static double speed_multiplier(int selectedIndex) =>
        selectedIndex >= 0 && selectedIndex < PreviewSpeeds.Length ? PreviewSpeeds[selectedIndex] : 1;

    internal static int adjust_speed_step(int step, int direction, int minimumStep = -3) =>
        Math.Clamp(step + direction, minimumStep, 3);

    internal static double speed_for_step(int step) =>
        speed_multiplier(step + Array.IndexOf(PreviewSpeeds, 1.0));

    internal static double playback_fps(double speed, int speedType, double gameFps)
    {
        if (!double.IsFinite(gameFps) || gameFps < 1)
            gameFps = 30;
        return speedType == 1 ? gameFps * speed : speed;
    }

    internal static TimeSpan preview_interval(double baseMilliseconds, double multiplier) =>
        TimeSpan.FromMilliseconds(Math.Max(16, baseMilliseconds / multiplier));

    private sealed class SpritePreviewCacheEntry
    {
        public object TextureItem;
        public object TexturePage;
        public object TextureImage;
        public int SourceX;
        public int SourceY;
        public int SourceWidth;
        public int SourceHeight;
        public int TargetX, TargetY, TargetWidth, TargetHeight, BoundingWidth, BoundingHeight;
        public BitmapImage Bitmap;
        public LinkedListNode<SpritePreviewCacheEntry> FullResolutionRecentNode;
        public long FullResolutionBytes;
    }
    private static readonly object FullResolutionMemoryGate = new();
    private static readonly LinkedList<SpritePreviewCacheEntry> FullResolutionRecent = new();
    private static long FullResolutionMemoryBytes;
    private const long MaxFullResolutionMemoryBytes = 64L * 1024 * 1024;

    private sealed class SourceFrameBaseline
    {
        internal UndertaleTexturePageItem Item;
        internal object TextureImage;
        internal int SourceX, SourceY, SourceWidth, SourceHeight;
        internal int TargetX, TargetY, TargetWidth, TargetHeight;
        internal int BoundingWidth, BoundingHeight;
    }
    private sealed class SpriteFramesBaseline
    {
        internal string CacheStem;
        internal SourceFrameBaseline[] Frames;
        internal bool Dirty;
    }
    private static ConditionalWeakTable<UndertaleSprite, SpriteFramesBaseline> FirstFrameBaselines = new();
    private const string FullResolutionDiskVersion = "fullres-v2";
    private const string ThumbnailDiskVersion = "thumb-v1";
    private static readonly string ThumbnailDiskRoot = Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
        "MewMewModTool", "SpritePreviewCache", ThumbnailDiskVersion);
    private const long MaxFullResolutionDiskBytes = 256L * 1024 * 1024;
    private const long MaxFullResolutionPngBytes = 8L * 1024 * 1024;
    private const long MaxFullResolutionPixels = 4L * 1024 * 1024;
    private static readonly string FullResolutionDiskRoot = Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
        "MewMewModTool", "SpritePreviewCache", FullResolutionDiskVersion);
    private static int DiskWritesSinceCleanup;
    private static int DiskCleanupPending;
    private static long FullResolutionDiskHits;
    private static long FullResolutionDiskMisses;
    private static long FullResolutionDiskWrites;
    private static string FullResolutionSnapshotName;
    private static ConditionalWeakTable<UndertaleSprite, SpritePreviewCacheEntry> SpritePreviewBitmapCache = new();
    private static ConditionalWeakTable<UndertaleSprite, Dictionary<int, SpritePreviewCacheEntry>> SpriteFramePreviewBitmapCache = new();
    private static ConditionalWeakTable<UndertaleSprite, SpritePreviewCacheEntry> AssetBrowserThumbnailCache = new();
    private static ConditionalWeakTable<UndertaleSprite, SpritePreviewCacheEntry> PickerThumbnailCache = new();

    internal static void clear_project_caches()
    {
        Interlocked.Exchange(ref SpritePreviewBitmapCache, new ConditionalWeakTable<UndertaleSprite, SpritePreviewCacheEntry>());
        Interlocked.Exchange(ref SpriteFramePreviewBitmapCache, new ConditionalWeakTable<UndertaleSprite, Dictionary<int, SpritePreviewCacheEntry>>());
        Interlocked.Exchange(ref AssetBrowserThumbnailCache, new ConditionalWeakTable<UndertaleSprite, SpritePreviewCacheEntry>());
        Interlocked.Exchange(ref PickerThumbnailCache, new ConditionalWeakTable<UndertaleSprite, SpritePreviewCacheEntry>());
        Interlocked.Exchange(ref FirstFrameBaselines, new ConditionalWeakTable<UndertaleSprite, SpriteFramesBaseline>());
        lock (FullResolutionMemoryGate)
        {
            FullResolutionRecent.Clear();
            FullResolutionMemoryBytes = 0;
        }
        long diskHits = Interlocked.Exchange(ref FullResolutionDiskHits, 0);
        long diskMisses = Interlocked.Exchange(ref FullResolutionDiskMisses, 0);
        long writes = Interlocked.Exchange(ref FullResolutionDiskWrites, 0);
        if (diskHits + diskMisses > 0)
        {
            System.Diagnostics.Debug.WriteLine("[MMMT full-res preview cache] " +
                "disk hits=" + diskHits + ", misses=" + diskMisses + ", writes=" + writes);
            try
            {
                string logPath = Path.Combine(Environment.GetFolderPath(
                    Environment.SpecialFolder.LocalApplicationData), "MewMewModTool",
                    "preview-cache-timings.log");
                Directory.CreateDirectory(Path.GetDirectoryName(logPath));
                File.AppendAllText(logPath,
                    DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss") + "  " +
                    (FullResolutionSnapshotName ?? "(unnamed)") +
                    "  fullres_disk_hits=" + diskHits +
                    "  fullres_disk_misses=" + diskMisses +
                    "  fullres_disk_writes=" + writes + Environment.NewLine);
            }
            catch
            {
            }
        }
        FullResolutionSnapshotName = null;
    }

    internal static void prep_full_cache(UndertaleData data, string filePath)
    {
        if (data?.Sprites == null)
            return;
        string snapshot = thumbnail_cache_file(filePath);
        if (snapshot == null)
            return;
        FullResolutionSnapshotName = Path.GetFileName(filePath);
        string directory = Path.Combine(FullResolutionDiskRoot,
            Path.GetFileNameWithoutExtension(snapshot));
        for (int i = 0; i < data.Sprites.Count; i++)
        {
            UndertaleSprite sprite = data.Sprites[i];
            if (sprite?.Textures == null || sprite.Textures.Count == 0)
                continue;
            var frames = new SourceFrameBaseline[sprite.Textures.Count];
            bool hasFrame = false;
            for (int frame = 0; frame < frames.Length; frame++)
            {
                if (sprite.Textures[frame]?.Texture is not UndertaleTexturePageItem item ||
                    item.TexturePage?.TextureData?.Image == null)
                    continue;
                frames[frame] = new SourceFrameBaseline
                {
                    Item = item,
                    TextureImage = item.TexturePage.TextureData.Image,
                    SourceX = item.SourceX,
                    SourceY = item.SourceY,
                    SourceWidth = item.SourceWidth,
                    SourceHeight = item.SourceHeight,
                    TargetX = item.TargetX,
                    TargetY = item.TargetY,
                    TargetWidth = item.TargetWidth,
                    TargetHeight = item.TargetHeight,
                    BoundingWidth = item.BoundingWidth,
                    BoundingHeight = item.BoundingHeight
                };
                hasFrame = true;
            }
            if (!hasFrame)
                continue;
            FirstFrameBaselines.Remove(sprite);
            FirstFrameBaselines.Add(sprite, new SpriteFramesBaseline
            {
                CacheStem = Path.Combine(directory, i.ToString("D6",
                    System.Globalization.CultureInfo.InvariantCulture)),
                Frames = frames
            });
        }
    }

    private static string valid_fullres_path(UndertaleSprite sprite,
        int frameIndex, UndertaleTexturePageItem item)
    {
        if (!FirstFrameBaselines.TryGetValue(sprite, out SpriteFramesBaseline spriteBaseline) ||
            spriteBaseline.Dirty || frameIndex < 0 || frameIndex >= spriteBaseline.Frames.Length ||
            sprite?.Textures == null || sprite.Textures.Count != spriteBaseline.Frames.Length)
            return null;

        SourceFrameBaseline original = spriteBaseline.Frames[frameIndex];
        if (original == null || !ReferenceEquals(original.Item, item) ||
            !ReferenceEquals(original.TextureImage, item.TexturePage?.TextureData?.Image) ||
            original.SourceX != item.SourceX || original.SourceY != item.SourceY ||
            original.SourceWidth != item.SourceWidth || original.SourceHeight != item.SourceHeight ||
            original.TargetX != item.TargetX || original.TargetY != item.TargetY ||
            original.TargetWidth != item.TargetWidth || original.TargetHeight != item.TargetHeight ||
            original.BoundingWidth != item.BoundingWidth ||
            original.BoundingHeight != item.BoundingHeight)
            return null;
        return spriteBaseline.CacheStem + "-" + frameIndex.ToString("D6",
            System.Globalization.CultureInfo.InvariantCulture) + ".png";
    }

    private static BitmapImage read_fullres_disk(string cachePath,
        UndertaleTexturePageItem item)
    {
        if (cachePath == null)
            return null;
        try
        {
            var file = new FileInfo(cachePath);
            if (!file.Exists || file.Length <= 0 || file.Length > MaxFullResolutionPngBytes)
            {
                Interlocked.Increment(ref FullResolutionDiskMisses);
                return null;
            }
            using var stream = new FileStream(cachePath, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
            var bitmap = decode_thumbnail(stream);
            if (bitmap.PixelWidth != item.BoundingWidth ||
                bitmap.PixelHeight != item.BoundingHeight)
                throw new InvalidDataException("Stale full-resolution preview dimensions");
            Interlocked.Increment(ref FullResolutionDiskHits);
            return bitmap;
        }
        catch
        {
            Interlocked.Increment(ref FullResolutionDiskMisses);
            return null;
        }
    }

    private static void store_fullres_disk(string cachePath, UndertaleTexturePageItem item,
        byte[] encoded, BitmapImage bitmap)
    {
        if (cachePath == null || encoded == null || encoded.Length == 0 ||
            encoded.LongLength > MaxFullResolutionPngBytes ||
            (long)bitmap.PixelWidth * bitmap.PixelHeight > MaxFullResolutionPixels ||
            bitmap.PixelWidth != item.BoundingWidth || bitmap.PixelHeight != item.BoundingHeight)
            return;
        string tempPath = null;
        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(cachePath));
            tempPath = cachePath + "." + Guid.NewGuid().ToString("N") + ".tmp";
            File.WriteAllBytes(tempPath, encoded);
            File.Move(tempPath, cachePath, true);
            Interlocked.Increment(ref FullResolutionDiskWrites);
            int writes = Interlocked.Increment(ref DiskWritesSinceCleanup);
            if ((writes == 1 || writes % 32 == 0) &&
                Interlocked.CompareExchange(ref DiskCleanupPending, 1, 0) == 0)
                ThreadPool.QueueUserWorkItem(_ =>
                {
                    try
                    {
                        trim_fullres_disk();
                    }
                    finally
                    {
                        Interlocked.Exchange(ref DiskCleanupPending, 0);
                    }
                });
        }
        catch (Exception ex)
        {
            System.Diagnostics.Debug.WriteLine("[MMMT full-res preview cache] Disk write: " + ex.Message);
        }
        finally
        {
            if (tempPath != null)
                try
                {
                    File.Delete(tempPath);
                }
                catch
                {
                }
        }
    }

    private static void trim_fullres_disk()
    {
        try
        {
            if (!Directory.Exists(FullResolutionDiskRoot))
                return;
            var files = Directory.EnumerateFiles(FullResolutionDiskRoot, "*.png",
                SearchOption.AllDirectories).Select(path => new FileInfo(path)).ToList();
            long total = files.Sum(file => file.Length);
            if (total <= MaxFullResolutionDiskBytes)
                return;
            foreach (var file in files.OrderBy(file => file.LastWriteTimeUtc))
            {
                if (total <= MaxFullResolutionDiskBytes)
                    break;
                try
                {
                    long length = file.Length;
                    file.Delete();
                    total -= length;
                }
                catch
                {
                }
            }
        }
        catch (Exception ex)
        {
            System.Diagnostics.Debug.WriteLine("[MMMT full-res preview cache] Cleanup: " + ex.Message);
        }
    }

    private static bool cache_is_current(SpritePreviewCacheEntry cache,
        UndertaleTexturePageItem item, object page)
    {
        return ReferenceEquals(cache.TextureItem, item) &&
            ReferenceEquals(cache.TexturePage, page) &&
            ReferenceEquals(cache.TextureImage, item.TexturePage?.TextureData?.Image) &&
            cache.SourceX == item.SourceX && cache.SourceY == item.SourceY &&
            cache.SourceWidth == item.SourceWidth && cache.SourceHeight == item.SourceHeight &&
            cache.TargetX == item.TargetX && cache.TargetY == item.TargetY &&
            cache.TargetWidth == item.TargetWidth && cache.TargetHeight == item.TargetHeight &&
            cache.BoundingWidth == item.BoundingWidth && cache.BoundingHeight == item.BoundingHeight;
    }

    private static void drop_fullres_preview(SpritePreviewCacheEntry cache)
    {
        lock (FullResolutionMemoryGate)
        {
            if (cache.FullResolutionRecentNode != null)
            {
                FullResolutionRecent.Remove(cache.FullResolutionRecentNode);
                FullResolutionMemoryBytes -= cache.FullResolutionBytes;
                cache.FullResolutionRecentNode = null;
                cache.FullResolutionBytes = 0;
            }
            cache.Bitmap = null;
        }
    }

    private static void touch_fullres_preview(SpritePreviewCacheEntry cache, BitmapImage bitmap)
    {
        long imageBytes = (long)bitmap.PixelWidth * bitmap.PixelHeight * 4;
        if (imageBytes > MaxFullResolutionMemoryBytes)
        {
            drop_fullres_preview(cache);
            return;
        }
        lock (FullResolutionMemoryGate)
        {
            if (cache.FullResolutionRecentNode != null)
            {
                FullResolutionRecent.Remove(cache.FullResolutionRecentNode);
                FullResolutionMemoryBytes -= cache.FullResolutionBytes;
            }
            cache.Bitmap = bitmap;
            cache.FullResolutionBytes = imageBytes;
            cache.FullResolutionRecentNode = FullResolutionRecent.AddLast(cache);
            FullResolutionMemoryBytes += cache.FullResolutionBytes;
            while (FullResolutionMemoryBytes > MaxFullResolutionMemoryBytes &&
                   FullResolutionRecent.Count > 1)
            {
                SpritePreviewCacheEntry oldest = FullResolutionRecent.First.Value;
                FullResolutionRecent.RemoveFirst();
                FullResolutionMemoryBytes -= oldest.FullResolutionBytes;
                oldest.FullResolutionRecentNode = null;
                oldest.FullResolutionBytes = 0;
                Volatile.Write(ref oldest.Bitmap, null);
            }
        }
    }

    internal static void invalidate(UndertaleSprite sprite)
    {
        if (sprite == null)
            return;
        if (SpritePreviewBitmapCache.TryGetValue(sprite, out SpritePreviewCacheEntry firstFrame))
            lock (firstFrame)
                drop_fullres_preview(firstFrame);
        if (SpriteFramePreviewBitmapCache.TryGetValue(sprite, out Dictionary<int, SpritePreviewCacheEntry> frames))
            lock (frames)
                foreach (SpritePreviewCacheEntry frame in frames.Values)
                    drop_fullres_preview(frame);
        SpritePreviewBitmapCache.Remove(sprite);
        SpriteFramePreviewBitmapCache.Remove(sprite);
        AssetBrowserThumbnailCache.Remove(sprite);
        PickerThumbnailCache.Remove(sprite);
        if (FirstFrameBaselines.TryGetValue(sprite, out SpriteFramesBaseline original))
            original.Dirty = true;
    }

    internal static BitmapImage thumbnail_cached(UndertaleSprite sprite) =>
        sized_thumbnail_cached(sprite, AssetBrowserThumbnailCache);

    internal static BitmapImage picker_thumbnail_cached(UndertaleSprite sprite) =>
        sized_thumbnail_cached(sprite, PickerThumbnailCache);

    private static BitmapImage sized_thumbnail_cached(UndertaleSprite sprite,
        ConditionalWeakTable<UndertaleSprite, SpritePreviewCacheEntry> table)
    {
        if (sprite?.Textures == null || sprite.Textures.Count == 0 || sprite.Textures[0]?.Texture == null ||
            !table.TryGetValue(sprite, out var cache))
            return null;

        var item = sprite.Textures[0].Texture;
        lock (cache)
        {
            if (cache.Bitmap != null && cache_is_current(cache, item, item.TexturePage))
                return cache.Bitmap;
        }
        return null;
    }

    internal static BitmapImage get_thumbnail(UndertaleSprite sprite)
    {
        using var worker = new TextureWorker();
        return get_thumbnail(sprite, worker);
    }

    internal static BitmapImage get_picker_thumbnail(UndertaleSprite sprite)
    {
        using var worker = new TextureWorker();
        return get_sized_thumbnail(sprite, worker, PickerThumbnailCache, 64);
    }

    private static BitmapImage get_thumbnail(UndertaleSprite sprite, TextureWorker worker) =>
        get_sized_thumbnail(sprite, worker, AssetBrowserThumbnailCache, 16);

    private static string valid_thumb_path(UndertaleSprite sprite, UndertaleTexturePageItem item, int size)
    {
        if (!FirstFrameBaselines.TryGetValue(sprite, out SpriteFramesBaseline spriteBaseline) ||
            spriteBaseline.Dirty || spriteBaseline.Frames.Length == 0 ||
            sprite?.Textures == null || sprite.Textures.Count == 0)
            return null;
        SourceFrameBaseline original = spriteBaseline.Frames[0];
        if (original == null || !ReferenceEquals(original.Item, item) ||
            !ReferenceEquals(original.TextureImage, item.TexturePage?.TextureData?.Image) ||
            original.SourceX != item.SourceX || original.SourceY != item.SourceY ||
            original.SourceWidth != item.SourceWidth || original.SourceHeight != item.SourceHeight ||
            original.TargetX != item.TargetX || original.TargetY != item.TargetY ||
            original.TargetWidth != item.TargetWidth || original.TargetHeight != item.TargetHeight ||
            original.BoundingWidth != item.BoundingWidth || original.BoundingHeight != item.BoundingHeight)
            return null;
        string relative = Path.GetRelativePath(FullResolutionDiskRoot, spriteBaseline.CacheStem);
        return Path.Combine(ThumbnailDiskRoot, relative + "-" + size + ".png");
    }

    private static BitmapImage read_thumb_disk(string cachePath)
    {
        if (cachePath == null)
            return null;
        try
        {
            var file = new FileInfo(cachePath);
            if (!file.Exists || file.Length <= 0 || file.Length > 2L * 1024 * 1024)
                return null;
            using var stream = new FileStream(cachePath, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
            return decode_thumbnail(stream);
        }
        catch
        {
            return null;
        }
    }

    private static void store_thumb_disk(string cachePath, byte[] encoded)
    {
        if (cachePath == null || encoded == null || encoded.Length == 0 || encoded.LongLength > 2L * 1024 * 1024)
            return;
        string tempPath = null;
        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(cachePath));
            tempPath = cachePath + "." + Guid.NewGuid().ToString("N") + ".tmp";
            File.WriteAllBytes(tempPath, encoded);
            File.Move(tempPath, cachePath, true);
        }
        catch
        {
            try
            {
                if (tempPath != null && File.Exists(tempPath))
                    File.Delete(tempPath);
            }
            catch
            {
            }
        }
    }

    private static BitmapImage get_sized_thumbnail(UndertaleSprite sprite, TextureWorker worker,
        ConditionalWeakTable<UndertaleSprite, SpritePreviewCacheEntry> table, int size)
    {
        try
        {
            if (sprite?.Textures == null || sprite.Textures.Count == 0 || sprite.Textures[0]?.Texture == null)
                return null;

            var item = sprite.Textures[0].Texture;
            var cache = table.GetOrCreateValue(sprite);
            lock (cache)
            {
                if (cache.Bitmap != null && cache_is_current(cache, item, item.TexturePage))
                    return cache.Bitmap;

                string cachePath = valid_thumb_path(sprite, item, size);
                BitmapImage bitmap = read_thumb_disk(cachePath);
                if (bitmap == null)
                {
                    using var image = new MagickImage(worker.GetTextureFor(item, sprite.Name?.Content ?? "sprite", false));
                    image.FilterType = FilterType.Point;
                    if (size == 16 || image.Width > size || image.Height > size)
                        image.Resize(new MagickGeometry((uint)size, (uint)size));
                    using var stream = new MemoryStream();
                    image.Write(stream, MagickFormat.Png);
                    byte[] encoded = stream.ToArray();
                    stream.Position = 0;
                    bitmap = decode_thumbnail(stream);
                    store_thumb_disk(cachePath, encoded);
                }
                assign_thumbnail(sprite, bitmap, table);
                return bitmap;
            }
        }
        catch
        {
            return null;
        }
    }

    private sealed class ThumbnailSnapshot
    {
        internal string Key;
        internal BitmapImage[] Images;
        internal BitmapImage[] PickerImages;
        internal long Bytes;
    }
    private static readonly object ThumbnailSnapshotLock = new();
    private static readonly LinkedList<ThumbnailSnapshot> RecentThumbnailSnapshots = new();
    private const int MaxRecentThumbnailSnapshots = 2;
    private const int MaxRetainedThumbnails = 24000;
    private const long MaxRetainedThumbnailBytes = 128L * 1024 * 1024;

    private static bool restore_snapshot(string key, IList<UndertaleSprite> sprites)
    {
        if (key == null || sprites == null)
            return false;
        BitmapImage[] images = null;
        BitmapImage[] pickerImages = null;
        lock (ThumbnailSnapshotLock)
        {
            LinkedListNode<ThumbnailSnapshot> current = RecentThumbnailSnapshots.First;
            while (current != null)
            {
                if (current.Value.Key == key && current.Value.Images.Length == sprites.Count)
                {
                    images = current.Value.Images;
                    pickerImages = current.Value.PickerImages;
                    RecentThumbnailSnapshots.Remove(current);
                    RecentThumbnailSnapshots.AddFirst(current);
                    break;
                }
                current = current.Next;
            }
        }
        if (images == null || pickerImages == null || pickerImages.Length != images.Length)
            return false;
        for (int i = 0; i < images.Length; i++)
        {
            assign_thumbnail(sprites[i], images[i], AssetBrowserThumbnailCache);
            assign_thumbnail(sprites[i], pickerImages[i], PickerThumbnailCache);
        }
        return true;
    }

    private static void retain_snapshot(string key, IList<UndertaleSprite> sprites,
        BitmapImage[] images, BitmapImage[] pickerImages, string filePath)
    {
        if (key == null || images == null || images.Length == 0 ||
            images.Length > MaxRetainedThumbnails || images.Length != sprites.Count ||
            images.Any(bitmap => bitmap == null || !bitmap.IsFrozen) ||
            pickerImages == null || pickerImages.Length != images.Length ||
            pickerImages.Any(bitmap => bitmap == null || !bitmap.IsFrozen) ||
            !string.Equals(key, thumbnail_cache_file(filePath), StringComparison.Ordinal))
            return;
        long bytes = images.Concat(pickerImages).Sum(bitmap => (long)bitmap.PixelWidth * bitmap.PixelHeight * 4);
        if (bytes > MaxRetainedThumbnailBytes)
            return;
        lock (ThumbnailSnapshotLock)
        {
            LinkedListNode<ThumbnailSnapshot> current = RecentThumbnailSnapshots.First;
            while (current != null)
            {
                var next = current.Next;
                if (current.Value.Key == key)
                    RecentThumbnailSnapshots.Remove(current);
                current = next;
            }
            RecentThumbnailSnapshots.AddFirst(new ThumbnailSnapshot { Key = key, Images = images, PickerImages = pickerImages, Bytes = bytes });
            int thumbnails = RecentThumbnailSnapshots.Sum(snapshot => snapshot.Images.Length);
            long retainedBytes = RecentThumbnailSnapshots.Sum(snapshot => snapshot.Bytes);
            while (RecentThumbnailSnapshots.Count > MaxRecentThumbnailSnapshots ||
                   thumbnails > MaxRetainedThumbnails || retainedBytes > MaxRetainedThumbnailBytes)
            {
                thumbnails -= RecentThumbnailSnapshots.Last.Value.Images.Length;
                retainedBytes -= RecentThumbnailSnapshots.Last.Value.Bytes;
                RecentThumbnailSnapshots.RemoveLast();
            }
        }
    }

    private const string ThumbnailCacheVersion = "thumb-v1";
    private const string ThumbnailArchiveVersion = "thumb-v2";

    private static string thumbnail_cache_file(string filePath)
    {
        try
        {
            if (string.IsNullOrWhiteSpace(filePath))
                return null;
            var info = new FileInfo(filePath);
            if (!info.Exists)
                return null;
            string identity = ThumbnailCacheVersion + "|" + Path.GetFullPath(filePath).ToUpperInvariant() +
                "|" + info.Length.ToString(System.Globalization.CultureInfo.InvariantCulture) +
                "|" + info.LastWriteTimeUtc.Ticks.ToString(System.Globalization.CultureInfo.InvariantCulture);
            byte[] digest = SHA256.HashData(Encoding.UTF8.GetBytes(identity));
            string folder = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
                "MewMewModTool", "SpriteThumbCache");
            return Path.Combine(folder, Convert.ToHexString(digest) + ".zip");
        }
        catch
        {
            return null;
        }
    }

    private static BitmapImage decode_thumbnail(Stream source)
    {
        var bitmap = new BitmapImage();
        bitmap.BeginInit();
        bitmap.StreamSource = source;
        bitmap.CacheOption = BitmapCacheOption.OnLoad;
        bitmap.EndInit();
        bitmap.Freeze();
        return bitmap;
    }

    private static void assign_thumbnail(UndertaleSprite sprite, BitmapImage bitmap,
        ConditionalWeakTable<UndertaleSprite, SpritePreviewCacheEntry> table)
    {
        var item = sprite.Textures[0].Texture;
        var cache = table.GetOrCreateValue(sprite);
        lock (cache)
        {
            cache.TextureItem = item;
            cache.TexturePage = item.TexturePage;
            cache.TextureImage = item.TexturePage?.TextureData?.Image;
            cache.SourceX = item.SourceX;
            cache.SourceY = item.SourceY;
            cache.SourceWidth = item.SourceWidth;
            cache.SourceHeight = item.SourceHeight;
            cache.TargetX = item.TargetX;
            cache.TargetY = item.TargetY;
            cache.TargetWidth = item.TargetWidth;
            cache.TargetHeight = item.TargetHeight;
            cache.BoundingWidth = item.BoundingWidth;
            cache.BoundingHeight = item.BoundingHeight;
            cache.Bitmap = bitmap;
        }
    }

    private static BitmapImage read_thumbnail_entry(ZipArchive archive, string name, int size)
    {
        var entry = archive.GetEntry(name);
        if (entry == null)
            throw new InvalidDataException("Missing thumbnail " + name);
        using var imageStream = entry.Open();
        using var seekablePng = new MemoryStream();
        imageStream.CopyTo(seekablePng);
        seekablePng.Position = 0;
        var bitmap = decode_thumbnail(seekablePng);
        if (bitmap.PixelWidth > size || bitmap.PixelHeight > size)
            throw new InvalidDataException();
        return bitmap;
    }

    private static void write_thumbnail_entry(ZipArchive archive, string name, BitmapImage bitmap)
    {
        var entry = archive.CreateEntry(name, CompressionLevel.NoCompression);
        var encoder = new PngBitmapEncoder();
        encoder.Frames.Add(BitmapFrame.Create(bitmap));
        using var stream = entry.Open();
        encoder.Save(stream);
    }

    private const string PerSpriteDiskVersion = "per-sprite-v1";

    private static string per_sprite_cache_dir(string filePath)
    {
        try
        {
            if (string.IsNullOrWhiteSpace(filePath))
                return null;
            byte[] digest = SHA256.HashData(Encoding.UTF8.GetBytes(Path.GetFullPath(filePath).ToUpperInvariant()));
            return Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
                "MewMewModTool", "SpriteThumbCache", PerSpriteDiskVersion, Convert.ToHexString(digest));
        }
        catch
        {
            return null;
        }
    }

    private static string sprite_thumb_key(UndertaleTexturePageItem item,
        Dictionary<UndertaleEmbeddedTexture, string> pageHashes)
    {
        var page = item?.TexturePage;
        if (page?.TextureData?.Image == null)
            return null;
        if (!pageHashes.TryGetValue(page, out string pageHash))
        {
            try
            {
                var span = page.TextureData.Image.ToSpan();
                pageHash = Convert.ToHexString(SHA256.HashData(span)).Substring(0, 16);
            }
            catch
            {
                return null;
            }
            pageHashes[page] = pageHash;
        }
        string raw = pageHash + "|" + item.SourceX + "," + item.SourceY + "," + item.SourceWidth + "," + item.SourceHeight +
            "|" + item.TargetX + "," + item.TargetY + "," + item.TargetWidth + "," + item.TargetHeight +
            "|" + item.BoundingWidth + "," + item.BoundingHeight;
        return Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(raw))).Substring(0, 24);
    }

    internal static bool has_thumbnail_cache(string filePath)
    {
        string cacheFile = thumbnail_cache_file(filePath);
        if (cacheFile != null && File.Exists(cacheFile))
            return true;
        string dir = per_sprite_cache_dir(filePath);
        return dir != null && Directory.Exists(dir);
    }

    internal static (int Prepared, int Failed, bool DiskHit, bool MemoryHit) prewarm_thumbnails(
        UndertaleData data, string filePath, Action<int, int> reportProgress = null)
    {
        if (data?.Sprites == null)
            return (0, 0, false, false);
        var sprites = data.Sprites
            .Where(sprite => sprite?.Textures != null && sprite.Textures.Count > 0 &&
                             sprite.Textures[0]?.Texture != null)
            .ToList();
        int total = sprites.Count;
        int prepared = 0, failed = 0;
        reportProgress?.Invoke(0, total);

        string cacheFile = thumbnail_cache_file(filePath);
        if (restore_snapshot(cacheFile, sprites))
        {
            reportProgress?.Invoke(total, total);
            return (total, 0, false, true);
        }

        if (cacheFile != null && File.Exists(cacheFile))
        {
            try
            {
                using var input = new FileStream(cacheFile, FileMode.Open, FileAccess.Read, FileShare.Read);
                using var archive = new ZipArchive(input, ZipArchiveMode.Read);
                if (archive.GetEntry("version.txt") != null)
                {
                    using var reader = new StreamReader(archive.GetEntry("version.txt").Open());
                    string version = reader.ReadToEnd();
                    if (version == ThumbnailArchiveVersion + "|" + total)
                    {
                        var decoded = new BitmapImage[total];
                        var pickerDecoded = new BitmapImage[total];
                        for (int i = 0; i < total; i++)
                        {
                            string name = i.ToString("D6", System.Globalization.CultureInfo.InvariantCulture) + ".png";
                            decoded[i] = read_thumbnail_entry(archive, name, 16);
                            pickerDecoded[i] = read_thumbnail_entry(archive, "picker/" + name, 64);
                        }
                        for (int i = 0; i < total; i++)
                        {
                            assign_thumbnail(sprites[i], decoded[i], AssetBrowserThumbnailCache);
                            assign_thumbnail(sprites[i], pickerDecoded[i], PickerThumbnailCache);
                            prepared++;
                            if (prepared % 64 == 0 || prepared == total)
                                reportProgress?.Invoke(prepared, total);
                        }
                        retain_snapshot(cacheFile, sprites, decoded, pickerDecoded, filePath);
                        return (prepared, 0, true, false);
                    }
                }
            }
            catch (Exception ex)
            {
                System.Diagnostics.Debug.WriteLine("[MMMT sprite cache] Rebuilding unreadable cache: " + ex.Message);
            }
        }

        string tempFile = null;
        ZipArchive output = null;
        bool archiveValid = false;
        try
        {
            if (cacheFile != null)
            {
                Directory.CreateDirectory(Path.GetDirectoryName(cacheFile));
                tempFile = cacheFile + "." + Guid.NewGuid().ToString("N") + ".tmp";
                output = new ZipArchive(new FileStream(tempFile, FileMode.CreateNew, FileAccess.Write,
                    FileShare.None), ZipArchiveMode.Create);
                var versionEntry = output.CreateEntry("version.txt", CompressionLevel.NoCompression);
                using (var writer = new StreamWriter(versionEntry.Open()))
                    writer.Write(ThumbnailArchiveVersion + "|" + total);
                archiveValid = true;
            }
        }
        catch (Exception ex)
        {
            archiveValid = false;
            System.Diagnostics.Debug.WriteLine("[MMMT sprite cache] Disk write unavailable: " + ex.Message);
        }

        var decodedForMemory = new BitmapImage[total];
        var pickerForMemory = new BitmapImage[total];
        string perSpriteDir = per_sprite_cache_dir(filePath);
        var pageHashes = new Dictionary<UndertaleEmbeddedTexture, string>();
        int perSpriteHits = 0;

        try
        {
            foreach (var group in sprites.Select((sprite, index) => (sprite, index))
                         .GroupBy(pair => pair.sprite.Textures[0].Texture.TexturePage))
            {
                using var worker = new TextureWorker();
                foreach (var (sprite, index) in group)
                {
                    var item = sprite.Textures[0].Texture;
                    string key = perSpriteDir != null ? sprite_thumb_key(item, pageHashes) : null;
                    string path16 = key != null ? Path.Combine(perSpriteDir, key + "_16.png") : null;
                    string path64 = key != null ? Path.Combine(perSpriteDir, key + "_64.png") : null;
                    BitmapImage bitmap = read_thumb_disk(path16);
                    BitmapImage picker = bitmap != null ? read_thumb_disk(path64) : null;
                    if (bitmap != null && picker != null)
                    {
                        perSpriteHits++;
                        assign_thumbnail(sprite, bitmap, AssetBrowserThumbnailCache);
                        assign_thumbnail(sprite, picker, PickerThumbnailCache);
                    }
                    else
                    {
                        bitmap = get_thumbnail(sprite, worker);
                        picker = get_sized_thumbnail(sprite, worker, PickerThumbnailCache, 64);
                        if (bitmap != null && picker != null && key != null)
                        {
                            try
                            {
                                Directory.CreateDirectory(perSpriteDir);
                                using (var ms = new MemoryStream())
                                {
                                    var enc = new PngBitmapEncoder();
                                    enc.Frames.Add(BitmapFrame.Create(bitmap));
                                    enc.Save(ms);
                                    store_thumb_disk(path16, ms.ToArray());
                                }
                                using (var ms = new MemoryStream())
                                {
                                    var enc = new PngBitmapEncoder();
                                    enc.Frames.Add(BitmapFrame.Create(picker));
                                    enc.Save(ms);
                                    store_thumb_disk(path64, ms.ToArray());
                                }
                            }
                            catch
                            {
                            }
                        }
                    }
                    if (bitmap == null || picker == null)
                        failed++;
                    else
                    {
                        prepared++;
                        decodedForMemory[index] = bitmap;
                        pickerForMemory[index] = picker;
                        if (archiveValid)
                        {
                            try
                            {
                                string name = index.ToString("D6", System.Globalization.CultureInfo.InvariantCulture) + ".png";
                                write_thumbnail_entry(output, name, bitmap);
                                write_thumbnail_entry(output, "picker/" + name, picker);
                            }
                            catch (Exception ex)
                            {
                                archiveValid = false;
                                System.Diagnostics.Debug.WriteLine("[MMMT sprite cache] Disk write failed: " + ex.Message);
                            }
                        }
                    }
                    int done = prepared + failed;
                    if (done % 64 == 0 || done == total)
                        reportProgress?.Invoke(done, total);
                }
            }
        }
        finally
        {
            try
            {
                output?.Dispose();
            }
            catch
            {
                archiveValid = false;
            }
        }

        if (tempFile != null)
        {
            try
            {
                if (archiveValid && failed == 0 && prepared == total)
                    File.Move(tempFile, cacheFile, true);
                else
                    File.Delete(tempFile);
            }
            catch
            {
                try
                {
                    File.Delete(tempFile);
                }
                catch
                {
                }
            }
        }
        if (failed == 0 && prepared == total)
            retain_snapshot(cacheFile, sprites, decodedForMemory, pickerForMemory, filePath);
        return (prepared, failed, false, false);
    }

    internal static (int Prepared, int Failed) prewarm_thumbnails(UndertaleData data, Action<int, int> reportProgress = null)
    {
        int prepared = 0, failed = 0;
        if (data?.Sprites == null)
            return (0, 0);

        var sprites = data.Sprites
            .Where(sprite => sprite?.Textures != null && sprite.Textures.Count > 0 &&
                             sprite.Textures[0]?.Texture != null)
            .ToList();
        int total = sprites.Count;
        int processed = 0;
        reportProgress?.Invoke(0, total);

        var groups = sprites.GroupBy(sprite => sprite.Textures[0].Texture.TexturePage);
        foreach (var group in groups)
        {
            using var worker = new TextureWorker();
            foreach (var sprite in group)
            {
                var thumbnail = get_thumbnail(sprite, worker);
                var picker = get_sized_thumbnail(sprite, worker, PickerThumbnailCache, 64);
                if (thumbnail != null && picker != null)
                    prepared++;
                else
                    failed++;
                processed++;
                if (processed % 64 == 0 || processed == total)
                    reportProgress?.Invoke(processed, total);
            }
        }
        return (prepared, failed);
    }

    internal static BitmapImage get_cached(UndertaleSprite sprite)
    {
        try
        {
            if (sprite?.Textures == null || sprite.Textures.Count == 0 || sprite.Textures[0]?.Texture == null)
                return null;
            if (!SpritePreviewBitmapCache.TryGetValue(sprite, out var cache))
                return null;
            var item = sprite.Textures[0].Texture;
            object page = item.TexturePage;
            lock (cache)
            {
                if (cache.Bitmap != null &&
                    cache_is_current(cache, item, page))
                    return cache.Bitmap;
            }
        }
        catch
        {
        }
        return null;
    }

    internal static BitmapImage get_cached(UndertaleSprite sprite, int frameIndex)
    {
        if (frameIndex <= 0)
            return get_cached(sprite);
        try
        {
            if (sprite?.Textures == null || frameIndex < 0 || frameIndex >= sprite.Textures.Count || sprite.Textures[frameIndex]?.Texture == null)
                return null;
            if (!SpriteFramePreviewBitmapCache.TryGetValue(sprite, out var frames))
                return null;
            var item = sprite.Textures[frameIndex].Texture;
            object page = item.TexturePage;
            lock (frames)
            {
                if (!frames.TryGetValue(frameIndex, out var cache))
                    return null;
                if (cache.Bitmap != null &&
                    cache_is_current(cache, item, page))
                    return cache.Bitmap;
            }
        }
        catch
        {
        }
        return null;
    }

    internal static UndertaleSprite associated_sprite(object resource)
    {
        if (resource is UndertaleSprite sprite)
            return sprite;
        if (resource is UndertaleGameObject gameObject)
            return gameObject.Sprite;
        return null;
    }

    internal static BitmapImage get_preview(UndertaleSprite sprite)
    {
        try
        {
            if (sprite?.Textures == null || sprite.Textures.Count == 0 || sprite.Textures[0]?.Texture == null)
                return null;

            var item = sprite.Textures[0].Texture;
            object page = item.TexturePage;
            var cache = SpritePreviewBitmapCache.GetOrCreateValue(sprite);
            lock (cache)
            {
                if (cache.Bitmap != null &&
                    cache_is_current(cache, item, page))
                {
                    touch_fullres_preview(cache, cache.Bitmap);
                    return cache.Bitmap;
                }

                string cachePath = valid_fullres_path(sprite, 0, item);
                BitmapImage bitmap = read_fullres_disk(cachePath, item);
                if (bitmap == null)
                {
                    using var worker = new TextureWorker();
                    using var image = new MagickImage(worker.GetTextureFor(item, sprite.Name?.Content ?? "sprite", false));
                    using var stream = new MemoryStream();
                    image.Write(stream, MagickFormat.Png);
                    stream.Position = 0;
                    bitmap = decode_thumbnail(stream);
                    store_fullres_disk(cachePath, item, stream.ToArray(), bitmap);
                }

                cache.TextureItem = item;
                cache.TexturePage = page;
                cache.TextureImage = item.TexturePage?.TextureData?.Image;
                cache.SourceX = item.SourceX;
                cache.SourceY = item.SourceY;
                cache.SourceWidth = item.SourceWidth;
                cache.SourceHeight = item.SourceHeight;
                cache.TargetX = item.TargetX;
                cache.TargetY = item.TargetY;
                cache.TargetWidth = item.TargetWidth;
                cache.TargetHeight = item.TargetHeight;
                cache.BoundingWidth = item.BoundingWidth;
                cache.BoundingHeight = item.BoundingHeight;
                touch_fullres_preview(cache, bitmap);
                return bitmap;
            }
        }
        catch
        {
            return null;
        }
    }

    internal static BitmapImage get_preview(UndertaleSprite sprite, int frameIndex)
    {
        if (frameIndex <= 0)
            return get_preview(sprite);
        try
        {
            if (sprite?.Textures == null || sprite.Textures.Count == 0)
                return null;
            int index = Math.Max(0, Math.Min(frameIndex, sprite.Textures.Count - 1));
            if (sprite.Textures[index]?.Texture == null)
                return null;
            var item = sprite.Textures[index].Texture;
            object page = item.TexturePage;
            var frames = SpriteFramePreviewBitmapCache.GetValue(sprite, _ => new Dictionary<int, SpritePreviewCacheEntry>());
            lock (frames)
            {
                if (!frames.TryGetValue(index, out var cache))
                {
                    cache = new SpritePreviewCacheEntry();
                    frames[index] = cache;
                }
                if (cache.Bitmap != null &&
                    cache_is_current(cache, item, page))
                {
                    touch_fullres_preview(cache, cache.Bitmap);
                    return cache.Bitmap;
                }

                string cachePath = valid_fullres_path(sprite, index, item);
                BitmapImage bitmap = read_fullres_disk(cachePath, item);
                if (bitmap == null)
                {
                    using var worker = new TextureWorker();
                    using var image = new MagickImage(worker.GetTextureFor(item, sprite.Name?.Content ?? "sprite", false));
                    using var stream = new MemoryStream();
                    image.Write(stream, MagickFormat.Png);
                    stream.Position = 0;
                    bitmap = decode_thumbnail(stream);
                    store_fullres_disk(cachePath, item, stream.ToArray(), bitmap);
                }
                cache.TextureItem = item;
                cache.TexturePage = page;
                cache.TextureImage = item.TexturePage?.TextureData?.Image;
                cache.SourceX = item.SourceX;
                cache.SourceY = item.SourceY;
                cache.SourceWidth = item.SourceWidth;
                cache.SourceHeight = item.SourceHeight;
                cache.TargetX = item.TargetX;
                cache.TargetY = item.TargetY;
                cache.TargetWidth = item.TargetWidth;
                cache.TargetHeight = item.TargetHeight;
                cache.BoundingWidth = item.BoundingWidth;
                cache.BoundingHeight = item.BoundingHeight;
                touch_fullres_preview(cache, bitmap);
                return bitmap;
            }
        }
        catch
        {
            return null;
        }
    }
}
