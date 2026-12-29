using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using System.Runtime.CompilerServices;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using UndertaleModLib;
using UndertaleModLib.Models;
using UndertaleModLib.Util;
using static UndertaleModLib.Models.UndertaleRoom;

namespace UndertaleModTool;

internal static partial class NativeRoomTextureReuse
{
    private const long warm_atlas_limit = 96L * 1024 * 1024;
    private const long warm_texture_limit = 160L * 1024 * 1024;
    private const long warm_layer_limit = 256L * 1024 * 1024;
    private const long warm_item_limit = 64L * 1024 * 1024;

    private sealed class warm_texture
    {
        internal SourceStamp source;
        internal ImageSource image;
        internal Dictionary<Tuple<int, int, uint, uint>, ImageSource> tiles = new();
    }

    private sealed class warm_layer
    {
        internal SourceStamp source;
        internal room_tile_signature signature;
        internal bool image_mode;
        internal object result;
    }

    private sealed class warm_cache
    {
        internal readonly Dictionary<UndertaleTexturePageItem, warm_texture> textures = new();
        internal readonly Dictionary<Layer.LayerTilesData, warm_layer> layers = new();
        internal readonly Dictionary<GMImage, BitmapSource> atlases = new();
        internal long atlas_bytes;
        internal long texture_bytes;
        internal long layer_bytes;
    }

    private static readonly ConditionalWeakTable<UndertaleData, warm_cache> warmed = new();

    internal static void release(UndertaleData data)
    {
        if (data != null)
            warmed.Remove(data);
    }

    internal static ImageSource get_warm_image(UndertaleTexturePageItem texture, Tuple<int, int, uint, uint> tile)
    {
        var data = GetData();
        if (data == null || texture == null || !warmed.TryGetValue(data, out var cache) ||
            !cache.textures.TryGetValue(texture, out var entry) || !entry.source.Matches(Stamp(texture)))
            return null;
        if (tile == null)
            return entry.image;
        return entry.tiles.TryGetValue(tile, out var image) ? image : null;
    }

    internal static object get_warm_layer(Layer.LayerTilesData layer, bool image_mode)
    {
        var data = GetData();
        if (data == null || layer == null || !warmed.TryGetValue(data, out var cache) ||
            !cache.layers.TryGetValue(layer, out var entry) || entry.image_mode != image_mode ||
            !entry.source.Matches(Stamp(layer.Background?.Texture)) || !entry.signature.matches(layer))
            return null;
        return entry.result;
    }

    private static void warm_atlas(warm_cache cache, SourceStamp source)
    {
        if (source?.Image is not GMImage image || image.Width <= 0 || image.Height <= 0 ||
            image.Format == GMImage.ImageFormat.Unknown || cache.atlases.ContainsKey(image))
            return;
        long bytes = (long)image.Width * image.Height * 4;
        if (bytes > warm_item_limit || bytes > warm_atlas_limit - cache.atlas_bytes)
            return;
        try
        {
            var bitmap = UndertaleCachedImageLoader.room_owner.GetBitmapSourceForImage(image);
            if (bitmap?.IsFrozen != true)
                return;
            cache.atlases[image] = bitmap;
            cache.atlas_bytes += bytes;
        }
        catch (Exception ex)
        {
            Debug.WriteLine(ex);
        }
    }

    private static void warm_image(warm_cache cache, SourceStamp source, Tuple<int, int, uint, uint> tile)
    {
        if (source == null)
            return;
        long width = tile?.Item3 ?? source.W;
        long height = tile?.Item4 ?? source.H;
        if (width == 0 || height == 0 || width > warm_item_limit / 4 / height)
            return;

        if (!cache.textures.TryGetValue(source.Item, out var entry))
            entry = new warm_texture { source = source };
        else if (tile == null ? entry.image != null : entry.tiles.ContainsKey(tile))
            return;

        long bytes = width * height * 4 + 128;
        if (bytes > warm_texture_limit - cache.texture_bytes)
            return;
        try
        {
            var image = UndertaleCachedImageLoader.render(source.Item, tile);
            if (image is not BitmapSource || !image.IsFrozen)
                return;
            if (tile == null)
                entry.image = image;
            else
                entry.tiles[tile] = image;
            cache.textures[source.Item] = entry;
            cache.texture_bytes += bytes;
        }
        catch (Exception ex)
        {
            Debug.WriteLine(ex);
        }
    }

    private static void warm_tiles(warm_cache cache, UndertaleData data, Layer.LayerTilesData layer)
    {
        var bg = layer?.Background;
        var source = Stamp(bg?.Texture);
        warm_atlas(cache, source);
        if (source == null || string.IsNullOrEmpty(source.Key) || source.Key == "PageItem Unknown Index" ||
            layer.TileData == null || bg.GMS2TileIds == null || bg.GMS2TileIds.Count == 0 ||
            bg.GMS2TileColumns == 0 || bg.GMS2TileCount == 0 || bg.GMS2TileWidth == 0 || bg.GMS2TileHeight == 0 ||
            layer.TilesX == 0 || layer.TilesY == 0 || cache.layers.ContainsKey(layer))
            return;

        try
        {
            long cells = checked((long)layer.TilesX * layer.TilesY);
            long tile_bytes = checked((long)bg.GMS2TileWidth * bg.GMS2TileHeight * 4);
            long tileset_bytes = checked(tile_bytes * bg.GMS2TileCount);
            if (tileset_bytes > warm_item_limit || cells > warm_item_limit / 4 ||
                (long)source.W * source.H * 4 > warm_item_limit)
                return;
            if (layer.TileData.Length != layer.TilesY || layer.TileData.Any(row => row == null || row.Length != layer.TilesX))
                return;

            bool image_mode = TileLayerTemplateSelector.use_image(layer);
            long bytes;
            if (image_mode)
                bytes = checked(cells * tile_bytes);
            else
            {
                var ids = new HashSet<uint>();
                long count = 0;
                foreach (uint[] row in layer.TileData)
                    foreach (uint tile in row)
                        if (tile != 0)
                        {
                            count++;
                            ids.Add(tile & 0x0FFFFFFF);
                        }
                bytes = checked(count * 96 + ids.Count * tile_bytes);
            }
            bytes = checked(bytes + cells * 4 + bg.GMS2TileIds.Count * 4L + layer.TileData.Length * 32L + 512);
            if (bytes > warm_item_limit || bytes > warm_layer_limit - cache.layer_bytes)
                return;

            CachedTileDataLoader.Reset();
            try
            {
                object result = image_mode
                    ? new CachedTileDataLoader().convert(new object[] { layer }, null, true, data)
                    : new TileRectanglesConverter().convert(new object[] { layer }, true, data);
                if (result is BitmapSource bitmap)
                {
                    if (!bitmap.IsFrozen)
                        bitmap.Freeze();
                }
                else if (result is TileRectangle[] rectangles)
                {
                    if (rectangles.Any(rect => rect != null && (rect.ImageSrc == null || !rect.ImageSrc.IsFrozen)))
                        return;
                }
                else
                    return;
                cache.layers[layer] = new warm_layer
                {
                    source = source,
                    signature = new room_tile_signature(layer),
                    result = result,
                    image_mode = image_mode
                };
                cache.layer_bytes += bytes;
            }
            finally
            {
                CachedTileDataLoader.Reset();
            }
        }
        catch (Exception ex)
        {
            Debug.WriteLine(ex);
        }
    }

    internal static void prewarm(UndertaleData data, Action<int, int> progress)
    {
        if (data?.Rooms == null)
            return;
        var cache = new warm_cache();
        var appearance = RoomInstanceAppearance.for_data(data);
        bool creation_preview = Settings.Instance.PreviewCreationCode && data.Code != null && !data.IsYYC();
        int total = data.Rooms.Count;
        int done = 0;
        progress?.Invoke(done, total);
        foreach (UndertaleRoom room in data.Rooms)
        {
            try
            {
                if (room == null)
                    continue;
                var inputs = ReadInputs(room, instance => appearance.find(instance, creation_preview).Texture);
                foreach (var source in inputs.Sources)
                {
                    warm_atlas(cache, source);
                    warm_image(cache, source, null);
                }
                foreach (var tile in inputs.Tiles.Distinct())
                    warm_image(cache, Stamp(tile.Item), new(tile.X, tile.Y, tile.Width, tile.Height));
                if (room.Layers != null)
                    foreach (var layer in room.Layers)
                        if (layer?.TilesData is Layer.LayerTilesData tiles)
                            warm_tiles(cache, data, tiles);
            }
            catch (Exception ex)
            {
                Debug.WriteLine(ex);
            }
            finally
            {
                done++;
                if (done % 8 == 0 || done == total)
                    progress?.Invoke(done, total);
            }
        }
        warmed.Remove(data);
        warmed.Add(data, cache);
        Debug.WriteLine($"[MMMT room warmup] {done} rooms, {cache.textures.Count} textures, {cache.layers.Count} tile layers, {cache.atlas_bytes + cache.texture_bytes + cache.layer_bytes} bytes");
    }
}
