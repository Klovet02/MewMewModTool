using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;

namespace UndertaleModTool;

internal static class AssetPluckMarks
{
    internal sealed record Entry(string Kind, int Index, string Name);

    private sealed class Document
    {
        public int Version { get; set; } = 1;
        public List<Entry> Entries { get; set; } = new();
    }

    internal static string GetStoragePath(string collectionPath)
    {
        if (string.IsNullOrWhiteSpace(collectionPath))
            return null;
        return Path.Combine(Path.GetDirectoryName(Path.GetDirectoryName(collectionPath)),
            "asset_plucking", Path.GetFileName(collectionPath));
    }

    private static void Validate(IEnumerable<Entry> entries)
    {
        var slots = new HashSet<(string Kind, int Index)>();
        foreach (Entry entry in entries)
            if (entry == null || (entry.Kind != "sprite" && entry.Kind != "object") ||
                entry.Index < 0 || string.IsNullOrWhiteSpace(entry.Name) ||
                !slots.Add((entry.Kind, entry.Index)))
                throw new InvalidDataException();
    }

    internal static Entry[] Load(string path)
    {
        if (string.IsNullOrWhiteSpace(path))
            throw new ArgumentException(nameof(path));
        if (!File.Exists(path))
            return Array.Empty<Entry>();
        var document = JsonSerializer.Deserialize<Document>(File.ReadAllText(path));
        if (document == null || document.Version != 1 || document.Entries == null)
            throw new InvalidDataException();
        Validate(document.Entries);
        return document.Entries.ToArray();
    }

    internal static bool Contains(IEnumerable<Entry> marks, Entry entry) =>
        entry != null && marks.Contains(entry);

    internal static void Set(string path, Entry entry, bool marked)
    {
        Validate(new[] { entry });
        var marks = Load(path).ToList();
        if (marked)
        {
            marks.RemoveAll(value => value.Kind == entry.Kind && value.Index == entry.Index);
            marks.Add(entry);
        }
        else
            marks.RemoveAll(value => value == entry);
        Save(path, marks);
    }

    internal static void Remove(string path, IEnumerable<Entry> entries)
    {
        ArgumentNullException.ThrowIfNull(entries);
        var selected = entries.ToHashSet();
        Validate(selected);
        if (selected.Count == 0)
            return;
        var marks = Load(path).ToList();
        if (marks.RemoveAll(selected.Contains) > 0)
            Save(path, marks);
    }

    private static void Save(string path, List<Entry> marks)
    {
        Validate(marks);
        marks = marks.OrderBy(entry => entry.Kind, StringComparer.Ordinal)
            .ThenBy(entry => entry.Index).ToList();
        AtomicFileWrite.WriteText(path, JsonSerializer.Serialize(
            new Document { Entries = marks }, new JsonSerializerOptions { WriteIndented = true }));
    }
}
