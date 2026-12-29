using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Text.RegularExpressions;
using UndertaleModLib.Compiler;
using UndertaleModLib.Decompiler;
using UndertaleModLib.Models;
using UndertaleModLib.Project.SerializableAssets;

namespace UndertaleModLib.Project;

public static class room_package
{
    private sealed record Package(string format, string assetType, string name, int version, uint[] runtime,
        SerializableRoom room, uint[] instances, uint[] tiles, uint[][] layerTiles, string[] code);
    private static readonly JsonSerializerOptions options = new() { WriteIndented = true };

    private const int max_file_size = 16 * 1024 * 1024;

    private static string read_file(string path)
    {
        var file = new FileInfo(path);
        if ((file.Attributes & FileAttributes.ReparsePoint) != 0 || file.Length > max_file_size)
            throw new InvalidDataException("Invalid room package file: " + path);
        return File.ReadAllText(path);
    }

    private static void write_file(string path, string content)
    {
        if (System.Text.Encoding.UTF8.GetByteCount(content) > max_file_size)
            throw new InvalidDataException("Room package file is too large: " + path);
        File.WriteAllText(path, content);
    }

    private static bool valid_name(string name) => name != null && Regex.IsMatch(name, @"^[A-Za-z_][A-Za-z0-9_]*$");

    private static uint[] runtime(UndertaleData data) => [data.GeneralInfo.Major, data.GeneralInfo.Minor,
        data.GeneralInfo.Release, data.GeneralInfo.Build, data.GeneralInfo.BytecodeVersion];

    private static void validate_game(UndertaleData data)
    {
        if (data == null || data.IsYYC() || data.UnsupportedBytecodeVersion || data.ToolInfo.rollback_failed ||
            !data.IsGameMaker2() || data.IsVersionAtLeast(2024, 13))
            throw new NotSupportedException("Room packages require a supported GMS2 VM game older than 2024.13.");
    }

    private static IEnumerable<UndertaleCode> room_codes(UndertaleRoom room) =>
        room == null ? [] : room.GameObjects.SelectMany(i => new[] { i.CreationCode, i.PreCreateCode })
            .Prepend(room.CreationCodeId).Where(c => c != null);

    private static IEnumerable<UndertaleRoom.Tile> room_tiles(UndertaleRoom room) =>
        room.Tiles.Concat((room.Layers ?? []).Where(l => l.AssetsData?.LegacyTiles != null)
            .SelectMany(l => l.AssetsData.LegacyTiles));

    private static void validate_room(UndertaleRoom room)
    {
        if (!valid_name(room.Name?.Content) || room.Layers == null ||
            !room.Flags.HasFlag(UndertaleRoom.RoomEntryFlags.IsGMS2) ||
            room.Backgrounds.Any(b => b.BackgroundDefinition != null || b.Enabled) ||
            room.InstanceCreationOrderIDs != null ||
            room_tiles(room).Any(t => t == null || t.ObjectDefinition == null) ||
            room.GameObjects.Any(i => i == null || i.Nonexistent || i.ObjectDefinition == null) ||
            room.GameObjects.Select(i => i.InstanceID).Distinct().Count() != room.GameObjects.Count ||
            room.Layers.Any(l => l == null || l.EffectEnabled || l.EffectProperties?.Count > 0 ||
                !string.IsNullOrEmpty(l.EffectType?.Content) ||
                l.LayerType is not (UndertaleRoom.LayerType.Instances or UndertaleRoom.LayerType.Background or
                    UndertaleRoom.LayerType.Tiles or UndertaleRoom.LayerType.Assets) || l.Data == null ||
                (l.TilesData != null && l.TilesData.Background == null) ||
                (l.AssetsData != null && ((l.AssetsData.ParticleSystems?.Count ?? 0) != 0 ||
                    (l.AssetsData.TextItems?.Count ?? 0) != 0))))
            throw new InvalidDataException("Unsupported room data: " + room.Name?.Content);
        foreach (var layer in room.Layers.Where(l => l.InstancesData != null))
            if (layer.InstancesData.Instances.Any(i => i == null || !room.GameObjects.Contains(i)))
                throw new InvalidDataException("Unsupported instance reference: " + room.Name.Content);
    }

    public static void export(UndertaleData data, UndertaleRoom room, string parent)
    {
        validate_game(data);
        if (room == null || !data.Rooms.Contains(room))
            throw new InvalidDataException("Select a room.");
        validate_room(room);
        Mewsrc.verify_protected_records(data, retain_unmodified_stale: true);
        var model = new SerializableRoom();
        model.PopulateFromData(null, room);
        model.Backgrounds.Clear();
        var codes = room_codes(room).Distinct().ToArray();
        if (codes.Any(c => !valid_name(c.Name?.Content) || c.ParentEntry != null) ||
            codes.Select(c => c.Name.Content).Distinct(StringComparer.OrdinalIgnoreCase).Count() != codes.Length)
            throw new InvalidDataException("Unsupported room creation code.");
        var package = new Package("MewMewModTool.AssetPackage", "room", room.Name.Content, 1, runtime(data),
            model, room.GameObjects.Select(i => i.InstanceID).ToArray(), room.Tiles.Select(t => t.InstanceID).ToArray(),
            room.Layers.Select(l => l.AssetsData?.LegacyTiles?.Select(t => t.InstanceID).ToArray() ?? []).ToArray(),
            codes.Select(c => c.Name.Content).ToArray());
        string destination = Path.Combine(parent, package.name);
        if (Directory.Exists(destination) || File.Exists(destination))
            throw new IOException("Export folder already exists: " + destination);
        string temporary = Path.Combine(parent, ".room-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(temporary);
        try
        {
            var context = new GlobalDecompileContext(data);
            var index = new Mewsrc.SourceIndex(data);
            Directory.CreateDirectory(Path.Combine(temporary, "Code"));
            foreach (var code in codes)
            {
                string raw = new Underanalyzer.Decompiler.DecompileContext(context, code, data.ToolInfo.DecompilerSettings).DecompileToString();
                Mewsrc.require_decompiled(raw, code.Name.Content);
                write_file(Path.Combine(temporary, "Code", code.Name.Content + ".gml"),
                    Mewsrc.ResolveDecompiled(code.Name.Content, raw, index).Source);
            }
            write_file(Path.Combine(temporary, "metadata.json"), JsonSerializer.Serialize(package, options));
            Directory.Move(temporary, destination);
        }
        finally
        {
            if (Directory.Exists(temporary))
                Directory.Delete(temporary, true);
        }
    }

    public static UndertaleRoom import(UndertaleData data, string folder, Func<string, bool> confirm_replace)
    {
        validate_game(data);
        string metadata = Path.Combine(folder, "metadata.json");
        if ((File.GetAttributes(folder) & FileAttributes.ReparsePoint) != 0)
            throw new InvalidDataException("Invalid room package folder.");
        var package = JsonSerializer.Deserialize<Package>(read_file(metadata), options);
        var model = package?.room;
        if (package == null || package.format != "MewMewModTool.AssetPackage" || package.assetType != "room" ||
            package.version != 1 || !valid_name(package.name) || model?.DataName != package.name ||
            package.runtime == null || !package.runtime.SequenceEqual(runtime(data)) ||
            model.Backgrounds == null || model.Backgrounds.Count != 0 || model.Views == null ||
            model.GameObjects == null || model.Tiles == null || model.Layers == null ||
            model.InstanceCreationOrderIDs != null || package.instances?.Length != model.GameObjects.Count ||
            package.tiles?.Length != model.Tiles.Count || package.layerTiles?.Length != model.Layers.Count ||
            package.code == null || package.code.Any(n => !valid_name(n)) ||
            package.code.Distinct(StringComparer.OrdinalIgnoreCase).Count() != package.code.Length)
            throw new InvalidDataException("Invalid or incompatible room package.");
        if (model.GameObjects.Any(i => i == null || string.IsNullOrWhiteSpace(i.ObjectName)) ||
            model.Layers.Any(l => l == null || l is not (SerializableRoom.InstancesLayer or SerializableRoom.BackgroundLayer or
                SerializableRoom.TilesLayer or SerializableRoom.AssetsLayer)))
            throw new InvalidDataException("Unsupported room data.");
        foreach (var l in model.Layers)
        {
            if (l is SerializableRoom.InstancesLayer instances && (instances.InstanceIndices == null ||
                instances.InstanceIndices.Any(i => i < 0 || i >= model.GameObjects.Count)))
                throw new InvalidDataException("Invalid instance layer.");
            if (l is SerializableRoom.TilesLayer tiles && (tiles.TileData == null || tiles.TilesX == 0 || tiles.TilesY == 0 ||
                (ulong)tiles.TilesX * tiles.TilesY != (ulong)tiles.TileData.Count))
                throw new InvalidDataException("Invalid tile layer.");
            if (l is SerializableRoom.AssetsLayer assets && (assets.LegacyTiles == null || assets.Sprites == null ||
                (assets.ParticleSystems?.Count ?? 0) != 0 || (assets.TextItems?.Count ?? 0) != 0))
                throw new InvalidDataException("Unsupported asset layer.");
        }

        var referenced = model.GameObjects.SelectMany(i => new[] { i.CreationCodeEntry, i.PreCreateCodeEntry })
            .Prepend(model.CreationCodeEntry).Where(n => n != null).ToHashSet(StringComparer.Ordinal);
        if (!referenced.SetEquals(package.code))
            throw new InvalidDataException("Room creation code entries do not match the package.");
        if (package.code.Length != 0 && (File.GetAttributes(Path.Combine(folder, "Code")) & FileAttributes.ReparsePoint) != 0)
            throw new InvalidDataException("Invalid room package code folder.");
        var sources = package.code.ToDictionary(n => n, n => read_file(Path.Combine(folder, "Code", n + ".gml")),
            StringComparer.Ordinal);
        var previous = data.Rooms.ByName(package.name);
        if (previous != null && (confirm_replace == null || !confirm_replace(package.name)))
            return null;
        if (previous != null)
            validate_room(previous);

        var outside = data.Rooms.Where(r => !ReferenceEquals(r, previous)).ToArray();
        var instanceIds = outside.SelectMany(r => r.GameObjects).Select(i => i.InstanceID).ToHashSet();
        var layerIds = outside.SelectMany(r => r.Layers ?? []).Select(l => l.LayerId).ToHashSet();
        var tileIds = outside.SelectMany(room_tiles).Select(t => t.InstanceID).ToHashSet();
        var importedTiles = package.tiles.Concat(package.layerTiles.SelectMany(t => t ?? throw new InvalidDataException("Invalid tile IDs."))).ToArray();
        if (package.instances.Any(id => id >= uint.MaxValue - 1 || !instanceIds.Add(id)) ||
            model.Layers.Any(l => l.ID == uint.MaxValue || !layerIds.Add(l.ID)) ||
            importedTiles.Any(id => id >= uint.MaxValue - 1 || !tileIds.Add(id)))
            throw new InvalidDataException("Room instance, layer or tile ID conflicts with another room.");
        for (int i = 0; i < model.Layers.Count; i++)
            if (package.layerTiles[i].Length != (model.Layers[i] is SerializableRoom.AssetsLayer a ? a.LegacyTiles.Count : 0))
                throw new InvalidDataException("Invalid layer tile IDs.");

        var previousCodes = room_codes(previous).ToHashSet(ReferenceEqualityComparer.Instance);
        var otherCodes = outside.SelectMany(room_codes).Concat(data.GameObjects.Where(o => o?.Events != null)
            .SelectMany(o => o.Events.Where(e => e != null).SelectMany(e => e))
            .Where(e => e?.Actions != null).SelectMany(e => e.Actions).Select(a => a?.CodeId))
            .Concat(data.Scripts?.Select(s => s?.Code) ?? [])
            .Concat(data.GlobalInitScripts?.Select(s => s?.Code) ?? []).Where(c => c != null)
            .ToHashSet(ReferenceEqualityComparer.Instance);
        var replaced = package.code.Select(n => data.Code.ByName(n)).Where(c => c != null).ToArray();
        if (replaced.Any(c => c.ParentEntry != null || !previousCodes.Contains(c) || otherCodes.Contains(c)))
            throw new InvalidDataException("Room creation code conflicts with existing code.");

        Mewsrc.verify_protected_records(data, retain_unmodified_stale: true,
            current_roots: replaced.Select(c => c.Name.Content).ToHashSet(StringComparer.Ordinal));
        var transaction = CompilerResourceTransaction.capture(data, replaced);
        transaction.RecordList(data.Rooms);
        transaction.RecordList(data.GeneralInfo.RoomOrder);
        uint oldObj = data.GeneralInfo.LastObj, oldTile = data.GeneralInfo.LastTile;
        transaction.Record(() => { data.GeneralInfo.LastObj = oldObj; data.GeneralInfo.LastTile = oldTile; });
        try
        {
            var compiler = new CompileGroup(data);
            foreach (var pair in sources)
                compiler.QueueCodeReplace(data.Code.ByName(pair.Key) ?? UndertaleCode.CreateEmptyEntry(data, pair.Key), pair.Value, true);
            var fresh = new UndertaleRoom { Name = data.Strings.MakeString(package.name) };
            model.import_into(new ProjectContext(data), fresh);
            for (int i = 0; i < fresh.GameObjects.Count; i++)
                fresh.GameObjects[i].InstanceID = package.instances[i];
            for (int i = 0; i < fresh.Tiles.Count; i++)
                fresh.Tiles[i].InstanceID = package.tiles[i];
            for (int i = 0; i < fresh.Layers.Count; i++)
            {
                var assets = fresh.Layers[i].AssetsData;
                if (assets == null)
                    continue;
                if (data.IsVersionAtLeast(2, 3))
                {
                    assets.Sequences ??= new();
                    if (!data.IsVersionAtLeast(2, 3, 2))
                        assets.NineSlices ??= new();
                    if (data.IsNonLTSVersionAtLeast(2023, 2))
                        assets.ParticleSystems ??= new();
                    if (data.IsVersionAtLeast(2024, 6))
                        assets.TextItems ??= new();
                }
                for (int j = 0; j < package.layerTiles[i].Length; j++)
                    assets.LegacyTiles[j].InstanceID = package.layerTiles[i][j];
            }
            fresh.Backgrounds.Clear();
            validate_room(fresh);
            data.GeneralInfo.LastObj = Math.Max(oldObj, package.instances.DefaultIfEmpty(0u).Max() + 1);
            data.GeneralInfo.LastTile = Math.Max(oldTile, importedTiles.DefaultIfEmpty(0u).Max() + 1);
            var result = previous ?? fresh;
            if (previous == null)
            {
                data.Rooms.Add(fresh);
                data.GeneralInfo.RoomOrder.Add(new(fresh));
            }
            else
            {
                foreach (string name in new[] { "Caption", "Width", "Height", "Speed", "Persistent", "BackgroundColor",
                    "DrawBackgroundColor", "CreationCodeId", "Flags", "World", "Top", "Left", "Right", "Bottom",
                    "GravityX", "GravityY", "MetersPerPixel", "Backgrounds", "Views", "GameObjects", "Tiles", "Layers", "Sequences" })
                {
                    var property = typeof(UndertaleRoom).GetProperty(name);
                    object original = property.GetValue(previous);
                    transaction.Record(() => property.SetValue(previous, original));
                    property.SetValue(previous, property.GetValue(fresh));
                }
            }
            result.SetupRoom(false, false);
            if (sources.Count != 0)
            {
                var compiled = compiler.compile_transactional(transaction, null);
                if (!compiled.Successful)
                    throw new InvalidOperationException(compiled.PrintAllErrors(true));
            }
            else
                transaction.Complete();
            return result;
        }
        catch (Exception error)
        {
            throw transaction.Rollback(error);
        }
    }
}
