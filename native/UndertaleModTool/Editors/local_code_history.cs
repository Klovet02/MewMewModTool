using System;
using System.IO;
using System.Collections.Generic;
using UndertaleModLib;
using System.Linq;
using System.Text;
using System.Security.Cryptography;
using UndertaleModLib.Compiler;

namespace UndertaleModTool;

internal static class LocalCodeHistory
{
    private static readonly object gate = new();

    internal sealed record Entry(string Path, DateTime Time, string CodeName, bool Legacy)
    {
        public string DisplayTime => Time.ToString("yyyy-MM-dd HH:mm:ss");
    }

    private static string history_root => Path.Combine(Settings.AppDataFolder, "code_history");

    private static string legacy_history_root => Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
        "MewMewModTool", "code_history");

    internal static string win_root(string win_path) => win_root(win_path, history_root);

    private static string win_root(string win_path, string root)
    {
        if (string.IsNullOrWhiteSpace(win_path))
            return null;
        string path = Path.GetFullPath(win_path).ToUpperInvariant();
        string hash = Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(path)));
        return Path.Combine(root, "wins", hash.Substring(0, 24));
    }

    internal static List<Entry> read_entries(string win_path, UndertaleData data, string code_name)
    {
        var entries = new List<Entry>();
        string root = win_root(win_path);
        if (root == null || data?.Code == null)
            return entries;
        var names = data.Code.Where(code => code?.ParentEntry == null && !string.IsNullOrWhiteSpace(code?.Name?.Content))
            .Select(code => code.Name.Content).GroupBy(SafeHistoryName, StringComparer.OrdinalIgnoreCase)
            .Where(group => group.Count() == 1).ToDictionary(group => group.Key, group => group.Single(), StringComparer.OrdinalIgnoreCase);

        void read_root(string path, bool legacy)
        {
            if (!Directory.Exists(path) || (File.GetAttributes(path) & FileAttributes.ReparsePoint) != 0)
                return;
            foreach (var directory in new DirectoryInfo(path).EnumerateDirectories())
            {
                if ((directory.Attributes & FileAttributes.ReparsePoint) != 0 ||
                    !names.TryGetValue(directory.Name, out string name) ||
                    (code_name != null && !string.Equals(name, code_name, StringComparison.Ordinal)))
                    continue;
                foreach (var file in directory.EnumerateFiles("*.gml"))
                    if ((file.Attributes & FileAttributes.ReparsePoint) == 0)
                        entries.Add(new Entry(file.FullName, file.LastWriteTime, name, legacy));
            }
        }

        lock (gate)
        {
            read_root(root, false);
            read_root(win_root(win_path, legacy_history_root), false);
            read_root(legacy_history_root, true);
        }
        var sorted = entries.OrderByDescending(entry => entry.Time).ThenBy(entry => entry.CodeName, StringComparer.Ordinal)
            .ThenBy(entry => entry.Path, StringComparer.Ordinal);
        var seen_raw = new HashSet<string>(StringComparer.Ordinal);
        var raw_deduped = new List<Entry>();
        foreach (var entry in sorted)
        {
            string name = Path.GetFileNameWithoutExtension(entry.Path);
            int us = name.LastIndexOf('_');
            if (us >= 0 && us + 13 == name.Length)
            {
                string raw_key = entry.CodeName + "\0" + name.Substring(us + 1);
                if (!seen_raw.Add(raw_key))
                    continue;
            }
            raw_deduped.Add(entry);
        }
        var multi_names = raw_deduped.GroupBy(e => e.CodeName, StringComparer.Ordinal)
            .Where(g => g.Count() > 1).Select(g => g.Key).ToHashSet(StringComparer.Ordinal);
        if (multi_names.Count == 0)
            return raw_deduped;
        var seen_norm = new HashSet<string>(StringComparer.Ordinal);
        var deduped = new List<Entry>(raw_deduped.Count);
        foreach (var entry in raw_deduped)
        {
            if (multi_names.Contains(entry.CodeName))
            {
                string norm;
                try
                {
                    norm = CodeFormatting.NormalizeHistoryComparison(File.ReadAllText(entry.Path));
                }
                catch
                {
                    continue;
                }
                string hash = Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(norm)));
                if (!seen_norm.Add(entry.CodeName + "\0" + hash))
                    continue;
            }
            deduped.Add(entry);
        }
        return deduped;
    }

    private static string SafeHistoryName(string value)
    {
        if (string.IsNullOrWhiteSpace(value))
            return "GML";
        var invalid = Path.GetInvalidFileNameChars();
        var builder = new StringBuilder(value.Length);
        foreach (char c in value)
            builder.Append(invalid.Contains(c) || c == '/' || c == '\\' ? '_' : c);
        string result = builder.ToString().Trim();
        return result.Length == 0 ? "GML" : result;
    }

    internal static void write_snapshot(string win_path, string code_name, string source, IEnumerable<string> records)
    {
        string key = Convert.ToBase64String(Encoding.UTF8.GetBytes(code_name)) + ":";
        string[] old_sources = records
            .Where(record => record.StartsWith("mewsrc:1:" + key, StringComparison.Ordinal) ||
                record.StartsWith("mewsrc:2:" + key, StringComparison.Ordinal))
            .Select(record => Mewsrc.TryDecodeEmbeddedSourceRecord(record, out var stored) ? stored.Source : null)
            .Where(stored => stored != null && !string.Equals(stored, source, StringComparison.Ordinal))
            .Distinct(StringComparer.Ordinal).ToArray();

        if (old_sources.Length != 0 && string.IsNullOrWhiteSpace(win_path))
            throw new InvalidOperationException("Could not persist source text for " + code_name);

        foreach (string old_source in old_sources)
            write_snapshot(win_path, code_name, old_source, required: true);
    }

    internal static void write_snapshot(string win_path, string code_name, string source, bool required)
    {
        if (string.IsNullOrWhiteSpace(win_path) || string.IsNullOrWhiteSpace(code_name) || source == null)
            return;

        try
        {
            string directory = Path.Combine(win_root(win_path), SafeHistoryName(code_name));
            lock (gate)
            {
                Directory.CreateDirectory(directory);
                if ((File.GetAttributes(directory) & FileAttributes.ReparsePoint) != 0)
                    throw new IOException(directory);
                var files = new DirectoryInfo(directory).GetFiles("*.gml")
                    .Where(value => (value.Attributes & FileAttributes.ReparsePoint) == 0)
                    .OrderByDescending(value => value.LastWriteTimeUtc)
                    .ThenByDescending(value => value.Name, StringComparer.Ordinal).ToArray();
                if (files.Length != 0)
                {
                    string previous = File.ReadAllText(files[0].FullName);
                    if (string.Equals(previous, source, StringComparison.Ordinal) ||
                        string.Equals(CodeFormatting.NormalizeHistoryComparison(previous),
                            CodeFormatting.NormalizeHistoryComparison(source), StringComparison.Ordinal))
                        return;
                }

                string source_hash = Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(source))).Substring(0, 12);
                string filename = DateTime.Now.ToString("yyyyMMdd_HHmmss_fff") + "_" + source_hash + ".gml";
                using (var stream = new FileStream(Path.Combine(directory, filename), FileMode.CreateNew, FileAccess.Write))
                using (var writer = new StreamWriter(stream, new UTF8Encoding(false)))
                    writer.Write(source);

                foreach (FileInfo stale in files.Skip(59))
                {
                    try
                    {
                        stale.Delete();
                    }
                    catch
                    {
                    }
                }
            }
        }
        catch
        {
            if (required)
                throw;
        }
    }
}
