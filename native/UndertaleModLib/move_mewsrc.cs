using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;

namespace UndertaleModLib;

internal static class MewsrcRecordRelocation
{
    internal static Dictionary<string, string> keys(IReadOnlyDictionary<string, string> names)
    {
        var result = new Dictionary<string, string>(StringComparer.Ordinal);
        var destinations = new HashSet<string>(StringComparer.Ordinal);
        foreach (var pair in names)
        {
            if (string.IsNullOrEmpty(pair.Key) || string.IsNullOrEmpty(pair.Value) ||
                string.Equals(pair.Key, pair.Value, StringComparison.Ordinal) || !destinations.Add(pair.Value))
                throw new InvalidOperationException("Conflicting authored-source rename.");
            result.Add(Convert.ToBase64String(Encoding.UTF8.GetBytes(pair.Key)),
                Convert.ToBase64String(Encoding.UTF8.GetBytes(pair.Value)));
        }
        return result;
    }

    internal static string key(string record)
    {
        if (record == null || (!record.StartsWith("mewsrc:1:", StringComparison.Ordinal) &&
            !record.StartsWith("mewsrc:2:", StringComparison.Ordinal)))
            return null;
        int end = record.IndexOf(':', 9);
        return end < 0 ? null : record.Substring(9, end - 9);
    }

    internal static string[] relocate(IReadOnlyList<string> records, IReadOnlyDictionary<string, string> mapping)
    {
        var targets = mapping.Values.ToHashSet(StringComparer.Ordinal);
        foreach (string record in records)
        {
            string encoded = key(record);
            if (encoded != null && targets.Contains(encoded) && !mapping.ContainsKey(encoded))
                throw new InvalidOperationException("Conflicting authored-source rename.");
        }
        return records.Select(record =>
        {
            string encoded = key(record);
            return encoded != null && mapping.TryGetValue(encoded, out string destination)
                ? record.Substring(0, 9) + destination + record.Substring(9 + encoded.Length)
                : record;
        }).ToArray();
    }
}
