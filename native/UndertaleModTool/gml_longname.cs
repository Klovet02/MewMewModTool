using System;
using System.Text.RegularExpressions;
using UndertaleModLib.Models;

internal static class GmlResourceNames
{
    private static readonly string[] Prefixes =
        { "gml_GlobalScript_", "gml_Script_", "gml_Object_", "gml_RoomCC_", "gml_Room_", "gml_Timeline_" };

    internal static string HiddenPrefix(string name, bool hide)
    {
        if (hide && name != null)
            foreach (string prefix in Prefixes)
                if (name.Length > prefix.Length && name.StartsWith(prefix, StringComparison.Ordinal))
                    return prefix;
        return string.Empty;
    }

    private static readonly Regex anonymous_event = new(
        @"\Agml_Script_(anon@[0-9]+)@gml_Object_(.+)_([A-Za-z]+)_([0-9]+)\z",
        RegexOptions.CultureInvariant);

    internal static string Display(string name, bool hide, bool simplify = false)
    {
        if (name == null)
            return string.Empty;
        if (simplify && name.StartsWith("gml_Script_anon@", StringComparison.Ordinal))
        {
            var match = anonymous_event.Match(name);
            if (match.Success && Enum.TryParse<EventType>(match.Groups[3].Value, out var type) &&
                type.ToString() == match.Groups[3].Value &&
                uint.TryParse(match.Groups[4].Value, out uint subtype))
            {
                string label = type.ToString();
                if (subtype != 0 || type is not (EventType.Create or EventType.Destroy or EventType.CleanUp or EventType.PreCreate or EventType.Step or EventType.Draw))
                    label += " " + match.Groups[4].Value;
                return match.Groups[1].Value + " - " + match.Groups[2].Value + " (" + label + ")";
            }
        }
        return name.Substring(HiddenPrefix(name, hide).Length);
    }

    internal static string Restore(string prefix, string editedName) =>
        (prefix ?? string.Empty) + (editedName ?? string.Empty);
}
