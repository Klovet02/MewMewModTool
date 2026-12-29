using System;
using System.Collections.Generic;
using System.Linq;
using UndertaleModLib.Models;

namespace UndertaleModTool;

internal sealed class RoomGroupEdit
{
    internal UndertaleRoom Room;
    internal UndertaleRoom.Layer Layer;
    internal (UndertaleRoom.GameObject Instance, int X, int Y, float Rotation, int RoomIndex, int LayerIndex)[] Entries;
    internal bool Deleted;
    internal bool Rotated;

    internal static RoomGroupEdit capture_room_transform(UndertaleRoom room, IReadOnlyList<UndertaleRoom.GameObject> selection)
    {
        if (room == null || selection.Count == 0) return null;
        var layer = RoomLayerSelection.find_owner(room, selection[0]);
        var entries = selection.Select(instance => (Instance: instance, X: instance.X, Y: instance.Y, Rotation: instance.Rotation,
            RoomIndex: room.GameObjects.IndexOf(instance), LayerIndex: layer?.InstancesData?.Instances?.IndexOf(instance) ?? -1)).ToArray();
        var selectedIds = entries.Select(entry => entry.Instance.InstanceID).ToHashSet();
        if (selectedIds.Count != entries.Length || room.GameObjects.Count(instance => selectedIds.Contains(instance.InstanceID)) != entries.Length ||
            entries.Any(entry => entry.Instance.Nonexistent || entry.RoomIndex < 0 ||
                !ReferenceEquals(RoomLayerSelection.find_owner(room, entry.Instance), layer) || (layer != null && entry.LayerIndex < 0))) return null;
        if (layer == null && room.Layers.Any(candidate => candidate.InstancesData != null)) return null;
        if (layer != null && room.Layers.Where(candidate => candidate.InstancesData?.Instances != null)
            .SelectMany(candidate => candidate.InstancesData.Instances)
            .Count(instance => selectedIds.Contains(instance.InstanceID)) != entries.Length) return null;
        return new RoomGroupEdit { Room = room, Layer = layer, Entries = entries };
    }

    internal void restore_group_placements(IDictionary<uint, UndertaleRoom.Layer> index)
    {
        foreach (var entry in Entries.OrderBy(entry => entry.RoomIndex))
            if (!Room.GameObjects.Contains(entry.Instance))
                Room.GameObjects.Insert(Math.Min(entry.RoomIndex, Room.GameObjects.Count), entry.Instance);
        var instances = Layer?.InstancesData?.Instances;
        if (instances == null) return;
        foreach (var entry in Entries.OrderBy(entry => entry.LayerIndex))
        {
            if (!instances.Contains(entry.Instance)) instances.Insert(Math.Min(entry.LayerIndex, instances.Count), entry.Instance);
            if (index != null) index[entry.Instance.InstanceID] = Layer;
        }
    }
}
