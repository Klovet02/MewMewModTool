#nullable enable
using System;
using System.Collections.Generic;
using System.Globalization;

namespace UndertaleModTool;

internal static class welcome_palette
{
    internal static readonly string[] Names = { "Mew4Mew", "Swapped", "Magenta", "Teal and Ruby", "Custom" };

    internal static readonly (string Group, string Label, string Color)[] Slots =
    {
        ("Pink", "Main base", "#FF8A90"),
        ("Pink", "Main shadow", "#A73C5C"),
        ("Pink", "Skin base", "#FBD7C0"),
        ("Pink", "Skin shadow", "#E7657A"),
        ("Pink", "Necklace / bells", "#FFE84E"),
        ("Pink", "Expression", "#950231"),
        ("Maddie", "Main base", "#C0AEDB"),
        ("Maddie", "Main shadow", "#635D86"),
        ("Maddie", "Skin base", "#E6D2E9"),
        ("Maddie", "Skin shadow", "#9C8DBF"),
        ("Maddie", "Bells", "#C984B2"),
        ("Shared", "Light accents", "#FFEAE9"),
        ("Shared", "Highlights", "#FFFFFF"),
        ("Shared", "Outline", "#000000")
    };

    internal static string clean(string? name) => name != null && Array.IndexOf(Names, name) >= 0 ? name : Names[0];

    internal static Dictionary<string, string> custom_colors(IReadOnlyDictionary<string, string>? values)
    {
        var result = new Dictionary<string, string>(StringComparer.Ordinal);
        if (values == null)
            return result;

        foreach (var pair in values)
        {
            string key = pair.Key.ToUpperInvariant();
            string value = pair.Value?.Trim() ?? "";
            if (value.StartsWith('#'))
                value = value[1..];
            if (!Array.Exists(Slots, slot => slot.Color == key) || value.Length != 6 ||
                !int.TryParse(value, NumberStyles.AllowHexSpecifier, CultureInfo.InvariantCulture, out int rgb))
                continue;
            result[key] = $"#{rgb:X6}";
        }
        return result;
    }

    internal static Dictionary<string, string> from_preset(byte[] palette, string? name)
    {
        var result = new Dictionary<string, string>(StringComparer.Ordinal);
        if (clean(name) == "Custom")
            name = Names[0];
        foreach (var slot in Slots)
        {
            int color = Convert.ToInt32(slot.Color[1..], 16);
            byte[] pixel = { (byte)color, (byte)(color >> 8), (byte)(color >> 16), 255 };
            apply(pixel, palette, name);
            result[slot.Color] = $"#{rgb(pixel, 0):X6}";
        }
        return result;
    }

    internal static void apply(byte[] pixels, byte[] palette, string? name,
        IReadOnlyDictionary<string, string>? custom = null)
    {
        string selected = clean(name);
        if (selected == Names[0])
            return;
        if (pixels.Length % 4 != 0)
            throw new ArgumentException("Invalid palette pixels.");

        var colors = new Dictionary<int, int>();
        if (selected == "Custom")
        {
            foreach (var pair in custom_colors(custom))
                colors[Convert.ToInt32(pair.Key[1..], 16)] = Convert.ToInt32(pair.Value[1..], 16);
        }
        else
        {
            int column = Array.IndexOf(Names, selected);
            if (palette.Length == 0 || palette.Length % 16 != 0)
                throw new ArgumentException("Invalid palette pixels.");
            for (int row = 0; row < palette.Length; row += 16)
                colors.TryAdd(rgb(palette, row), rgb(palette, row + column * 4));
        }

        for (int i = 0; i < pixels.Length; i += 4)
        {
            if (pixels[i + 3] == 0 || !colors.TryGetValue(rgb(pixels, i), out int color))
                continue;
            pixels[i] = (byte)color;
            pixels[i + 1] = (byte)(color >> 8);
            pixels[i + 2] = (byte)(color >> 16);
        }
    }

    private static int rgb(byte[] pixels, int i) => pixels[i] | pixels[i + 1] << 8 | pixels[i + 2] << 16;
}
