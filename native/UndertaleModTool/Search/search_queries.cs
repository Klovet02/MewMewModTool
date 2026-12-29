using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.RegularExpressions;
using System.Threading;
using UndertaleModLib;
using UndertaleModLib.Models;

internal sealed record NativeSearchResult(string Resource, string Location, string Match, UndertaleResource Target);

internal static class NativeSearchQueries
{
    internal static List<NativeSearchResult> find_rooms(UndertaleData data, string input, CancellationToken stop = default)
    {
        string[] names = terms(input);
        if (names.Length == 0)
            throw new ArgumentException("Search cannot be empty.");
        var matches_by_name = new Dictionary<string, List<NativeSearchResult>>(StringComparer.OrdinalIgnoreCase);
        foreach (string name in names)
            matches_by_name.TryAdd(name, new List<NativeSearchResult>());
        for (int room_id = 0; room_id < data.Rooms.Count; room_id++)
        {
            if (stop.IsCancellationRequested)
                break;
            var room = data.Rooms[room_id];
            if (room?.GameObjects == null)
                continue;
            int position = 0;
            foreach (var instance in room.GameObjects)
            {
                if ((position++ & 255) == 0 && stop.IsCancellationRequested)
                    break;
                if (instance == null)
                    continue;
                string? object_name = instance.ObjectDefinition?.Name?.Content;
                if (object_name != null && matches_by_name.TryGetValue(object_name, out var matches))
                    matches.Add(new NativeSearchResult(room.Name?.Content ?? "",
                        "Room " + room_id + ": Instance " + instance.InstanceID,
                        object_name + ": X: " + instance.X + ", Y: " + instance.Y, room));
            }
        }
        var results = new List<NativeSearchResult>();
        foreach (string name in names)
            results.AddRange(matches_by_name[name]);
        return results;
    }

    internal static List<NativeSearchResult> find_sprites(UndertaleData data, string input,
        bool use_regex, bool case_sensitive, CancellationToken stop = default)
    {
        string[] names = terms(input);
        if (names.Length == 0)
            throw new ArgumentException("Search cannot be empty.");
        Regex? regex = use_regex ? new Regex(input,
            case_sensitive ? RegexOptions.Compiled : RegexOptions.Compiled | RegexOptions.IgnoreCase,
            TimeSpan.FromSeconds(2)) : null;
        var exact_names = new HashSet<string>(names,
            case_sensitive ? StringComparer.Ordinal : StringComparer.OrdinalIgnoreCase);
        var results = new List<NativeSearchResult>();
        foreach (var obj in data.GameObjects)
        {
            if (stop.IsCancellationRequested)
                break;
            if (obj?.Sprite?.Name?.Content is not string sprite_name)
                continue;
            if (regex != null ? regex.IsMatch(sprite_name) : exact_names.Contains(sprite_name))
                results.Add(new NativeSearchResult(obj.Name?.Content ?? "", sprite_name, "Object uses sprite", obj));
        }
        return results;
    }

    internal static string flag_pattern(int id)
    {
        if (id < 0)
            throw new ArgumentOutOfRangeException(nameof(id));
        string n = id.ToString(System.Globalization.CultureInfo.InvariantCulture);
        return "(?:global\\s*\\.\\s*flag\\s*\\[\\s*" + n +
            "\\s*\\]|(?:scr_)?flag_(?:get|set)\\s*\\(\\s*" + n + "\\s*(?=[,\\)]))";
    }

    internal static string[] terms(string input) =>
        (input ?? "").Replace("\r\n", "\n")
            .Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
            .Where(s => s.Length > 0).ToArray();
}
