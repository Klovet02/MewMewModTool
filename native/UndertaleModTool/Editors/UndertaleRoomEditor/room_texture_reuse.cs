using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using UndertaleModLib;
using UndertaleModLib.Models;
using static UndertaleModLib.Models.UndertaleRoom;
namespace UndertaleModTool;

internal static partial class NativeRoomTextureReuse
{
    private const long MaxCacheBytes = 160L * 1024 * 1024;
    private const long MaxRoomBytes = 100L * 1024 * 1024;
    private const int MaxRooms = 4;
    private static readonly object Gate = new();
    private static readonly LinkedList<RoomSnapshot> Lru = new();
    private static UndertaleData CurrentData;
    private static ConcurrentDictionary<string, ImageSource> NativeImages => UndertaleCachedImageLoader.room_images;
    private static ConcurrentDictionary<Tuple<string, Tuple<int, int, uint, uint>>, ImageSource> NativeTiles => UndertaleCachedImageLoader.room_tiles;

    private sealed class SourceStamp
    {
        internal UndertaleTexturePageItem Item;
        internal UndertaleEmbeddedTexture Page;
        internal object Image;
        internal string Key;
        internal ushort X, Y, W, H, TX, TY, TW, TH, BW, BH;

        internal bool Matches(SourceStamp other) =>
            other != null && ReferenceEquals(Item, other.Item) &&
            ReferenceEquals(Page, other.Page) && ReferenceEquals(Image, other.Image) &&
            string.Equals(Key, other.Key, StringComparison.Ordinal) &&
            X == other.X && Y == other.Y && W == other.W && H == other.H &&
            TX == other.TX && TY == other.TY && TW == other.TW && TH == other.TH &&
            BW == other.BW && BH == other.BH;
    }

    private readonly record struct TileStamp(
        UndertaleTexturePageItem Item, int X, int Y, uint Width, uint Height);

    private sealed class RoomInputs
    {
        internal List<SourceStamp> Sources = new();
        internal List<TileStamp> Tiles = new();
        internal bool Reusable = true;
        internal Dictionary<string, SourceStamp> UniqueKeys = new(StringComparer.Ordinal);
    }

    private sealed class RoomSnapshot
    {
        internal UndertaleRoom Room;
        internal List<SourceStamp> Sources;
        internal List<TileStamp> Tiles;
        internal Dictionary<string, ImageSource> Images;
        internal Dictionary<Tuple<string, Tuple<int, int, uint, uint>>, ImageSource> TileImages;
        internal long Bytes;
    }

    private sealed class Invocation
    {
        internal UndertaleRoom Room;
        internal RoomInputs Inputs;
        internal bool ReusedWholeRoom;
    }

    internal static void reset()
    {
        lock (Gate)
        {
            Lru.Clear();
            CurrentData = null;
        }
    }

    internal static void generate(UndertaleRoom room)
    {
        if (BeforeSpriteGeneration(room, out var state))
        {
            UndertaleRoomEditor.GenerateSpriteCache(room);
            AfterSpriteGeneration(room, state);
        }
    }

    private static UndertaleData GetData()
    {
        return UndertaleCachedImageLoader.room_owner?.Data;
    }

    private static void init_data(UndertaleData data)
    {
        if (ReferenceEquals(CurrentData, data))
            return;
        Lru.Clear();
        CurrentData = data;
    }

    private static SourceStamp Stamp(UndertaleTexturePageItem item)
    {
        if (item?.TexturePage?.TextureData?.Image == null)
            return null;
        return new SourceStamp
        {
            Item = item,
            Page = item.TexturePage,
            Image = item.TexturePage.TextureData.Image,
            Key = item.Name?.Content,
            X = item.SourceX,
            Y = item.SourceY,
            W = item.SourceWidth,
            H = item.SourceHeight,
            TX = item.TargetX,
            TY = item.TargetY,
            TW = item.TargetWidth,
            TH = item.TargetHeight,
            BW = item.BoundingWidth,
            BH = item.BoundingHeight
        };
    }

    private static UndertaleTexturePageItem Frame(UndertaleSprite sprite, int frame)
    {
        if (sprite?.Textures == null || frame < 0 || frame >= sprite.Textures.Count)
            return null;
        return sprite.Textures[frame]?.Texture;
    }

    private static RoomInputs ReadInputs(UndertaleRoom room, Func<GameObject, UndertaleTexturePageItem> resolve = null)
    {
        if (room == null)
            return null;
        var result = new RoomInputs();
        var seen = new HashSet<UndertaleTexturePageItem>();
        var ambiguousKeys = new HashSet<string>(StringComparer.Ordinal);
        void Add(UndertaleTexturePageItem item)
        {
            if (item == null || !seen.Add(item))
                return;
            var stamp = Stamp(item);
            if (stamp == null)
            {
                result.Reusable = false;
                return;
            }
            result.Sources.Add(stamp);
            if (string.IsNullOrEmpty(stamp.Key) || stamp.Key == "PageItem Unknown Index" || ambiguousKeys.Contains(stamp.Key))
            {
                result.Reusable = false;
                return;
            }
            if (result.UniqueKeys.TryGetValue(stamp.Key, out SourceStamp prior))
            {
                if (!prior.Matches(stamp))
                {
                    result.Reusable = false;
                    result.UniqueKeys.Remove(stamp.Key);
                    ambiguousKeys.Add(stamp.Key);
                }
            }
            else
                result.UniqueKeys[stamp.Key] = stamp;
        }
        void AddTile(Tile tile)
        {
            if (tile == null)
                return;
            Add(tile.Tpag);
            result.Tiles.Add(new TileStamp(tile.Tpag, tile.SourceX, tile.SourceY,
                tile.Width, tile.Height));
        }

        if (room.Flags.HasFlag(RoomEntryFlags.IsGMS2) ||
            room.Flags.HasFlag(RoomEntryFlags.IsGM2024_13))
        {
            if (room.Layers == null)
                return result;
            foreach (UndertaleRoom.Layer layer in room.Layers)
            {
                if (layer == null)
                    continue;
                switch (layer.LayerType)
                {
                    case UndertaleRoom.LayerType.Assets:
                        if (layer.AssetsData == null)
                            break;
                        if (layer.AssetsData.LegacyTiles != null)
                            foreach (Tile tile in layer.AssetsData.LegacyTiles)
                                AddTile(tile);
                        if (layer.AssetsData.Sprites != null)
                            foreach (SpriteInstance spr in layer.AssetsData.Sprites)
                                if (spr != null)
                                    Add(Frame(spr.Sprite, spr.WrappedFrameIndex));
                        break;
                    case UndertaleRoom.LayerType.Background:
                        Add(Frame(layer.BackgroundData?.Sprite, 0));
                        break;
                    case UndertaleRoom.LayerType.Instances:
                        if (layer.InstancesData?.Instances == null)
                            break;
                        foreach (UndertaleRoom.GameObject gameObj in layer.InstancesData.Instances)
                            if (gameObj != null)
                            {
                                Add(Frame(gameObj.ObjectDefinition?.Sprite, gameObj.WrappedImageIndex));
                                Add(resolve != null ? resolve(gameObj) : RoomInstanceAppearance.find_texture(gameObj));
                            }
                        break;
                }
            }
        }
        else
        {
            if (room.Tiles != null)
                foreach (Tile tile in room.Tiles)
                    AddTile(tile);
            if (room.Backgrounds != null)
                foreach (UndertaleRoom.Background bg in room.Backgrounds)
                    Add(bg?.BackgroundDefinition?.Texture);
            if (room.GameObjects != null)
                foreach (UndertaleRoom.GameObject gameObj in room.GameObjects)
                    if (gameObj != null)
                    {
                        Add(Frame(gameObj.ObjectDefinition?.Sprite, gameObj.WrappedImageIndex));
                        Add(resolve != null ? resolve(gameObj) : RoomInstanceAppearance.find_texture(gameObj));
                    }
        }
        return result;
    }

    private static bool SameInputs(RoomSnapshot cached, RoomInputs current)
    {
        if (cached?.Sources == null || cached.Tiles == null || current == null || !current.Reusable ||
            cached.Sources.Count != current.Sources.Count ||
            cached.Tiles.Count != current.Tiles.Count)
            return false;
        for (int i = 0; i < cached.Sources.Count; i++)
            if (!cached.Sources[i].Matches(current.Sources[i]))
                return false;
        for (int i = 0; i < cached.Tiles.Count; i++)
            if (!cached.Tiles[i].Equals(current.Tiles[i]))
                return false;
        return true;
    }

    private static bool BeforeSpriteGeneration(UndertaleRoom room, out Invocation __state)
    {
        __state = new Invocation { Room = room };
        try
        {
            UndertaleData data = GetData();
            if (data == null || room == null)
                return true;
            RoomInputs inputs = ReadInputs(room);
            __state.Inputs = inputs;
            if (inputs == null || !inputs.Reusable)
                return true;
            lock (Gate)
            {
                init_data(data);
                foreach (RoomSnapshot snapshot in Lru.ToArray())
                {
                    if (!ReferenceEquals(snapshot.Room, room) || !SameInputs(snapshot, inputs))
                        continue;
                    foreach (var pair in snapshot.Images)
                        NativeImages.TryAdd(pair.Key, pair.Value);
                    foreach (var pair in snapshot.TileImages)
                        NativeTiles.TryAdd(pair.Key, pair.Value);
                    Lru.Remove(snapshot);
                    Lru.AddFirst(snapshot);
                    __state.ReusedWholeRoom = true;
                    return false;
                }

                foreach (RoomSnapshot snapshot in Lru)
                {
                    foreach (var pair in snapshot.Images)
                    {
                        if (NativeImages.ContainsKey(pair.Key) ||
                            !inputs.UniqueKeys.TryGetValue(pair.Key, out var currentStamp))
                            continue;
                        SourceStamp original = snapshot.Sources.FirstOrDefault(
                            source => string.Equals(source.Key, pair.Key, StringComparison.Ordinal));
                        if (original?.Matches(currentStamp) == true)
                            NativeImages.TryAdd(pair.Key, pair.Value);
                    }
                }
            }
        }
        catch (Exception ex)
        {
            Debug.WriteLine("[MMMT room texture reuse] Prefix fell back to native: " + ex);
        }
        return true;
    }

    private static void AfterSpriteGeneration(UndertaleRoom room, Invocation __state)
    {
        if (__state?.Room == null)
            return;
        try
        {
            if (__state.ReusedWholeRoom)
                return;
            if (__state.Inputs == null || !__state.Inputs.Reusable)
                return;
            var images = new Dictionary<string, ImageSource>(NativeImages, StringComparer.Ordinal);
            var tiles = new Dictionary<Tuple<string, Tuple<int, int, uint, uint>>, ImageSource>(NativeTiles);
            if (images.Keys.Any(key => !__state.Inputs.UniqueKeys.ContainsKey(key)) ||
                tiles.Keys.Any(key => !__state.Inputs.UniqueKeys.ContainsKey(key.Item1)))
                return;
            if (!SameInputs(new RoomSnapshot { Sources = __state.Inputs.Sources, Tiles = __state.Inputs.Tiles }, ReadInputs(room)))
                return;
            long bytes = 0;
            foreach (ImageSource source in images.Values)
                bytes += EstimateBytes(source);
            foreach (ImageSource source in tiles.Values)
                bytes += EstimateBytes(source);
            if (images.Values.Any(image => image is not BitmapSource || !image.IsFrozen) ||
                tiles.Values.Any(image => image is not BitmapSource || !image.IsFrozen) ||
                bytes > MaxRoomBytes || bytes > MaxCacheBytes)
                return;

            lock (Gate)
            {
                if (!ReferenceEquals(CurrentData, GetData()))
                    return;
                for (var node = Lru.First; node != null;)
                {
                    var next = node.Next;
                    if (ReferenceEquals(node.Value.Room, room))
                        Lru.Remove(node);
                    node = next;
                }
                Lru.AddFirst(new RoomSnapshot
                {
                    Room = room,
                    Sources = __state.Inputs.Sources,
                    Tiles = __state.Inputs.Tiles,
                    Images = images,
                    TileImages = tiles,
                    Bytes = bytes
                });
                long total = Lru.Sum(item => item.Bytes);
                while (Lru.Count > MaxRooms || total > MaxCacheBytes)
                {
                    total -= Lru.Last.Value.Bytes;
                    Lru.RemoveLast();
                }
            }
        }
        catch (Exception ex)
        {
            Debug.WriteLine("[MMMT room texture reuse] Postfix failed safely: " + ex);
        }
    }

    private static long EstimateBytes(ImageSource source)
    {
        if (source is not BitmapSource bitmap)
            return 0;
        return Math.Max(0L, (long)bitmap.PixelWidth * bitmap.PixelHeight * 4);
    }
}
