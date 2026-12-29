using System;
using System.Collections;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using UndertaleModLib;
using UndertaleModLib.Models;
using UndertaleModTool;

internal static class AssetCollectionStore
{
    internal sealed class Entry
    {
        public string Type
        {
            get; set;
        }
        public string Name
        {
            get; set;
        }
    }

    internal sealed class Definition
    {
        public string Name
        {
            get; set;
        }
        public List<Entry> Entries { get; set; } = new();
    }

    internal sealed class Document
    {
        public int Version { get; set; } = 1;
        public List<Entry> Favorites { get; set; } = new();
        public List<Entry> Recent { get; set; } = new();
        public List<Definition> Collections { get; set; } = new();
    }

    internal sealed class Hooks
    {
        internal Func<string> GetOpenedGameFilePath
        {
            get;
        }
        internal Func<object, string> GetResourceName
        {
            get;
        }

        internal Hooks(Func<string> getOpenedGameFilePath, Func<object, string> getResourceName)
        {
            GetOpenedGameFilePath = getOpenedGameFilePath ?? throw new ArgumentNullException(nameof(getOpenedGameFilePath));
            GetResourceName = getResourceName ?? throw new ArgumentNullException(nameof(getResourceName));
        }
    }

    internal static string GetStoragePath(Hooks services)
    {
        string gamePath = services?.GetOpenedGameFilePath();
        if (string.IsNullOrWhiteSpace(gamePath))
            return null;
        try
        {
            gamePath = Path.GetFullPath(gamePath);
        }
        catch
        {
        }
        string normalized = gamePath.Trim().ToLowerInvariant();
        string hash = Convert.ToHexStringLower(System.Security.Cryptography.SHA256.HashData(
            Encoding.UTF8.GetBytes(normalized))).Substring(0, 20);
        string baseName = Regex.Replace(Path.GetFileNameWithoutExtension(gamePath) ?? "game", @"[^A-Za-z0-9_.-]+", "_");
        if (string.IsNullOrWhiteSpace(baseName))
            baseName = "game";
        string folder = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "MewMewModTool", "asset_collections");
        return Path.Combine(folder, baseName + "_" + hash + ".json");
    }

    internal static Document Load(string path, bool strict = false)
    {
        var document = new Document();
        if (string.IsNullOrWhiteSpace(path) || !File.Exists(path))
            return document;
        try
        {
            var loaded = JsonSerializer.Deserialize<Document>(File.ReadAllText(path), new JsonSerializerOptions
            {
                PropertyNameCaseInsensitive = true
            });
            if (loaded != null)
                document = loaded;
            else if (strict)
                throw new InvalidDataException();
        }
        catch when (!strict)
        {
        }
        clean(document);
        return document;
    }

    internal static void clean(Document document)
    {
        if (document == null)
            return;
        document.Version = 1;
        document.Favorites ??= new List<Entry>();
        document.Recent ??= new List<Entry>();
        document.Collections ??= new List<Definition>();
        clean_entries(document.Favorites);
        clean_recent(document.Recent);
        if (document.Recent.Count > 20)
            document.Recent.RemoveRange(20, document.Recent.Count - 20);

        var usedNames = new HashSet<string>(StringComparer.OrdinalIgnoreCase) { "Favorites", "★ Favorites", "Recent", "◷ Recent", "Collections" };
        for (int i = document.Collections.Count - 1; i >= 0; i--)
        {
            var collection = document.Collections[i];
            if (collection == null || string.IsNullOrWhiteSpace(collection.Name))
            {
                document.Collections.RemoveAt(i);
                continue;
            }
            collection.Name = collection.Name.Trim();
            if (!usedNames.Add(collection.Name))
            {
                document.Collections.RemoveAt(i);
                continue;
            }
            collection.Entries ??= new List<Entry>();
            clean_entries(collection.Entries);
        }
    }

    private static void clean_entries(List<Entry> entries)
    {
        if (entries == null)
            return;
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        for (int i = entries.Count - 1; i >= 0; i--)
        {
            var entry = entries[i];
            if (entry == null || string.IsNullOrWhiteSpace(entry.Type) || string.IsNullOrWhiteSpace(entry.Name))
            {
                entries.RemoveAt(i);
                continue;
            }
            entry.Type = entry.Type.Trim();
            entry.Name = entry.Name.Trim();
            if (!seen.Add(entry.Type + "\0" + entry.Name))
                entries.RemoveAt(i);
        }
    }

    private static void clean_recent(List<Entry> entries)
    {
        if (entries == null)
            return;
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        for (int i = 0; i < entries.Count;)
        {
            var entry = entries[i];
            if (entry == null || string.IsNullOrWhiteSpace(entry.Type) || string.IsNullOrWhiteSpace(entry.Name))
            {
                entries.RemoveAt(i);
                continue;
            }
            entry.Type = entry.Type.Trim();
            entry.Name = entry.Name.Trim();
            if (!seen.Add(entry.Type + "\0" + entry.Name))
            {
                entries.RemoveAt(i);
                continue;
            }
            i++;
        }
    }

    internal static void Save(string path, Document document)
    {
        if (document == null || string.IsNullOrWhiteSpace(path))
            return;
        try
        {
            clean(document);
            AtomicFileWrite.WriteText(path,
                JsonSerializer.Serialize(document, new JsonSerializerOptions { WriteIndented = true }),
                new UTF8Encoding(false));
        }
        catch
        {
        }
    }

    private static string GetResourceTypeKey(object resource)
    {
        return resource?.GetType().FullName ?? resource?.GetType().Name ?? string.Empty;
    }

    internal static Entry MakeEntry(object resource, Hooks services)
    {
        if (resource is not UndertaleNamedResource)
            return null;
        string name = services?.GetResourceName(resource);
        string type = GetResourceTypeKey(resource);
        if (string.IsNullOrWhiteSpace(name) || string.IsNullOrWhiteSpace(type))
            return null;
        return new Entry { Type = type, Name = name };
    }

    internal static bool EntryMatches(Entry entry, object resource, Hooks services)
    {
        if (entry == null || resource == null)
            return false;
        return string.Equals(entry.Type, GetResourceTypeKey(resource), StringComparison.OrdinalIgnoreCase) &&
               string.Equals(entry.Name, services?.GetResourceName(resource), StringComparison.OrdinalIgnoreCase);
    }

    internal static bool ContainsEntry(IEnumerable<Entry> entries, object resource, Hooks services)
    {
        return entries != null && entries.Any(entry => EntryMatches(entry, resource, services));
    }

    internal static Dictionary<string, object> make_lookup(UndertaleData data, Hooks services)
    {
        var result = new Dictionary<string, object>(StringComparer.OrdinalIgnoreCase);
        if (data == null)
            return result;
        var visited = new HashSet<object>(ReferenceEqualityComparer.Instance);
        foreach (var property in data.GetType().GetProperties(BindingFlags.Public | BindingFlags.Instance))
        {
            if (property.GetIndexParameters().Length != 0 || !property.CanRead)
                continue;
            object value;
            try
            {
                value = property.GetValue(data);
            }
            catch
            {
                continue;
            }
            if (value is string || value is not IEnumerable enumerable)
                continue;
            IEnumerator enumerator = null;
            try
            {
                enumerator = enumerable.GetEnumerator();
                while (enumerator.MoveNext())
                {
                    object item = enumerator.Current;
                    if (item is not UndertaleNamedResource || !visited.Add(item))
                        continue;
                    string name = services?.GetResourceName(item);
                    string type = GetResourceTypeKey(item);
                    if (!string.IsNullOrWhiteSpace(name) && !string.IsNullOrWhiteSpace(type))
                        result[type + "\0" + name] = item;
                }
            }
            catch
            {
            }
            finally
            {
                (enumerator as IDisposable)?.Dispose();
            }
        }
        return result;
    }

    internal static object find_entry(Dictionary<string, object> lookup, Entry entry)
    {
        if (lookup == null || entry == null)
            return null;
        lookup.TryGetValue((entry.Type ?? string.Empty) + "\0" + (entry.Name ?? string.Empty), out object resource);
        return resource;
    }
}
