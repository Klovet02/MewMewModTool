using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text;

namespace UndertaleModTool;

internal sealed class PlotDescriptionStore
{
    private readonly string storagePath;
    private readonly Dictionary<string, Dictionary<int, Dictionary<decimal, string>>> overrides = new(StringComparer.OrdinalIgnoreCase);

    internal PlotDescriptionStore(string storagePath)
    {
        this.storagePath = storagePath;
    }

    internal static bool parse_val(string text, out decimal value)
        => decimal.TryParse(text, NumberStyles.AllowLeadingSign | NumberStyles.AllowDecimalPoint, CultureInfo.InvariantCulture, out value);

    internal static string FormatValue(decimal value)
        => value.ToString("0.############################", CultureInfo.InvariantCulture);

    internal static bool get_default(int chapter, decimal value, out string description)
    {
        if (chapter == 0)
            return UndertaleVanillaPlotDescriptions.Descriptions.TryGetValue(value, out description);
        description = null;
        return DeltaruneVanillaPlotDescriptions.Descriptions.TryGetValue(chapter, out var defaults) &&
            defaults.TryGetValue(value, out description);
    }

    internal Dictionary<decimal, string> GetOverrides(string profile, int chapter)
    {
        if (!overrides.TryGetValue(profile, out var chapters))
        {
            chapters = new Dictionary<int, Dictionary<decimal, string>>();
            overrides.Add(profile, chapters);
        }
        if (!chapters.TryGetValue(chapter, out var entries))
        {
            entries = new Dictionary<decimal, string>();
            chapters.Add(chapter, entries);
        }
        return entries;
    }

    internal bool get(string profile, int chapter, decimal value, out string description)
    {
        if (overrides.TryGetValue(profile, out var chapters) && chapters.TryGetValue(chapter, out var entries) &&
            entries.TryGetValue(value, out description))
            return true;
        return get_default(chapter, value, out description);
    }

    internal SortedDictionary<decimal, string> Snapshot(string profile, int chapter)
    {
        var result = new SortedDictionary<decimal, string>();
        var defaults = chapter == 0 ? UndertaleVanillaPlotDescriptions.Descriptions : DeltaruneVanillaPlotDescriptions.Descriptions.GetValueOrDefault(chapter);
        if (defaults != null)
            foreach (var entry in defaults)
                result[entry.Key] = entry.Value;
        if (overrides.TryGetValue(profile, out var chapters) && chapters.TryGetValue(chapter, out var entries))
            foreach (var entry in entries)
                result[entry.Key] = entry.Value;
        return result;
    }

    internal void WriteExport(TextWriter writer, string profile, bool undertale)
    {
        bool first = true;
        foreach (int chapter in undertale ? new[] { 0 } : Enumerable.Range(1, 7))
        {
            var entries = Snapshot(profile, chapter);
            if (entries.Count == 0)
                continue;
            if (!first)
                writer.WriteLine();
            first = false;
            string title = undertale ? "UNDERTALE" : "Chapter " + chapter.ToString(CultureInfo.InvariantCulture);
            writer.WriteLine(title);
            writer.WriteLine(new string('-', title.Length));
            foreach (var entry in entries)
                writer.WriteLine(FormatValue(entry.Key) + ": " + entry.Value);
        }
    }

    internal void Load(Action<Exception> report)
    {
        overrides.Clear();
        if (!File.Exists(storagePath))
            return;
        foreach (string line in File.ReadLines(storagePath))
        {
            string[] parts = line.Split('\t');
            if (parts.Length != 4 || !int.TryParse(parts[1], NumberStyles.None, CultureInfo.InvariantCulture, out int chapter) ||
                chapter < 0 || chapter > 7 || !parse_val(parts[2], out decimal value))
                continue;
            try
            {
                string profile = Encoding.UTF8.GetString(Convert.FromBase64String(parts[0]));
                string description = Encoding.UTF8.GetString(Convert.FromBase64String(parts[3]));
                if (!string.IsNullOrWhiteSpace(profile) && !string.IsNullOrWhiteSpace(description))
                    GetOverrides(profile, chapter)[value] = description;
            }
            catch (FormatException error)
            {
                report(error);
            }
        }
    }

    internal void Save()
    {
        var lines = new List<string>();
        foreach (var profile in overrides.OrderBy(x => x.Key, StringComparer.OrdinalIgnoreCase))
        {
            string encodedProfile = Convert.ToBase64String(Encoding.UTF8.GetBytes(profile.Key));
            foreach (var chapter in profile.Value.OrderBy(x => x.Key))
            {
                foreach (var entry in chapter.Value.OrderBy(x => x.Key))
                {
                    if (string.IsNullOrWhiteSpace(entry.Value) ||
                        (get_default(chapter.Key, entry.Key, out string defaultValue) && entry.Value == defaultValue))
                        continue;
                    lines.Add(encodedProfile + "\t" + chapter.Key.ToString(CultureInfo.InvariantCulture) + "\t" + FormatValue(entry.Key) + "\t" + Convert.ToBase64String(Encoding.UTF8.GetBytes(entry.Value)));
                }
            }
        }
        AtomicFileWrite.WriteLines(storagePath, lines);
    }
}
