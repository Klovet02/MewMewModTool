using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;

namespace UndertaleModTool;

public enum BackgroundMusicMode
{
    LoopTrack,
    Sequential,
    Random
}

internal static class MusicPlaylist
{
    internal static bool is_supported(string path) =>
        Path.GetExtension(path).ToLowerInvariant() is ".wav" or ".ogg" or ".mp3" or ".m4a";

    private static long prefix(string path)
    {
        string name = Path.GetFileNameWithoutExtension(path);
        int separator = name.IndexOf(" - ", StringComparison.Ordinal);
        return separator > 0 &&
            long.TryParse(name.AsSpan(0, separator), NumberStyles.None, CultureInfo.InvariantCulture, out long value)
            ? value : long.MaxValue;
    }

    internal static string[] order(IEnumerable<string> paths) => paths
        .Where(is_supported)
        .Distinct(StringComparer.OrdinalIgnoreCase)
        .OrderBy(prefix)
        .ThenBy(path => Path.GetFileName(path), StringComparer.OrdinalIgnoreCase)
        .ToArray();

    internal static string[] candidates(string[] ordered, string previous, BackgroundMusicMode mode, Random random,
        string requested = null)
    {
        string[] normal = default_candidates(ordered, previous, mode, random);
        string selected = ordered.FirstOrDefault(path => string.Equals(path, requested, StringComparison.OrdinalIgnoreCase));
        return selected == null ? normal : normal.Where(path =>
            !string.Equals(path, selected, StringComparison.OrdinalIgnoreCase)).Prepend(selected).ToArray();
    }

    private static string[] default_candidates(string[] ordered, string previous, BackgroundMusicMode mode, Random random)
    {
        if (ordered.Length < 2)
            return ordered.ToArray();
        if (mode == BackgroundMusicMode.Random)
        {
            var choices = ordered.Where(path => !string.Equals(path, previous, StringComparison.OrdinalIgnoreCase)).ToArray();
            random.Shuffle(choices);
            return ordered.Any(path => string.Equals(path, previous, StringComparison.OrdinalIgnoreCase))
                ? choices.Append(previous).ToArray() : choices;
        }
        int index = Array.FindIndex(ordered, path => string.Equals(path, previous, StringComparison.OrdinalIgnoreCase));
        return Enumerable.Range(1, ordered.Length).Select(i => ordered[(index + i) % ordered.Length]).ToArray();
    }
}

public sealed record BackgroundMusicUserPlaylist(string Id, string Name, string[] Tracks);

public sealed record PlaylistState(string SelectedId, BackgroundMusicUserPlaylist[] Playlists)
{
    internal static PlaylistState Empty => new(string.Empty, Array.Empty<BackgroundMusicUserPlaylist>());

    internal static PlaylistState clean(PlaylistState state)
    {
        var ids = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var names = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var playlists = new List<BackgroundMusicUserPlaylist>();
        foreach (var playlist in state?.Playlists ?? Array.Empty<BackgroundMusicUserPlaylist>())
        {
            if (playlist == null || !Guid.TryParse(playlist.Id, out var id))
                continue;
            string name = playlist.Name?.Trim();
            if (string.IsNullOrEmpty(name) || name.Any(char.IsControl) || ids.Contains(id.ToString("N")) || !names.Add(name))
                continue;
            string key = id.ToString("N");
            ids.Add(key);
            string[] tracks = (playlist.Tracks ?? Array.Empty<string>()).Where(track => !string.IsNullOrWhiteSpace(track))
                .Select(track => track.Replace('\\', '/')).Distinct(StringComparer.OrdinalIgnoreCase).ToArray();
            playlists.Add(new BackgroundMusicUserPlaylist(key, name, tracks));
        }
        string selected = Guid.TryParse(state?.SelectedId, out var selectedId) && ids.Contains(selectedId.ToString("N"))
            ? selectedId.ToString("N") : string.Empty;
        return new PlaylistState(selected, playlists.ToArray());
    }

    internal static string track_key(string libraryRoot, string path) =>
        Path.GetRelativePath(libraryRoot, path).Replace('\\', '/');

    internal string[] filter(string libraryRoot, string[] available)
    {
        if (string.IsNullOrEmpty(SelectedId))
            return available;
        var selected = Playlists.FirstOrDefault(playlist => string.Equals(playlist.Id, SelectedId, StringComparison.OrdinalIgnoreCase));
        if (selected == null)
            return Array.Empty<string>();
        var keys = new HashSet<string>(selected.Tracks, StringComparer.OrdinalIgnoreCase);
        return available.Where(path => keys.Contains(track_key(libraryRoot, path))).ToArray();
    }
}
