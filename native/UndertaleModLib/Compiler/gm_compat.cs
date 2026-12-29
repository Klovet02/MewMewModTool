using System;
using System.Collections.Generic;
using System.Text.RegularExpressions;

namespace UndertaleModLib.Compiler;

public static class GameMakerVersionCompatibility
{
    private static readonly Dictionary<string, (uint Major, uint Minor)> builtin_versions =
        new(StringComparer.Ordinal)
        {
            ["time_source_create"] = (2022, 5),
            ["time_source_destroy"] = (2022, 5),
            ["time_source_pause"] = (2022, 5),
            ["time_source_reset"] = (2022, 5),
            ["time_source_resume"] = (2022, 5),
            ["time_source_start"] = (2022, 5),
            ["time_source_stop"] = (2022, 5),
            ["call_cancel"] = (2022, 8),
            ["call_later"] = (2022, 8),
            ["skeleton_animation_get_position"] = (2022, 8),
            ["skeleton_animation_is_finished"] = (2022, 8),
            ["skeleton_animation_is_looping"] = (2022, 8),
            ["skeleton_animation_set_position"] = (2022, 8),
            ["array_all"] = (2022, 11),
            ["array_any"] = (2022, 11),
            ["array_copy_while"] = (2022, 11),
            ["array_create_ext"] = (2022, 11),
            ["array_filter"] = (2022, 11),
            ["array_filter_ext"] = (2022, 11),
            ["array_find_index"] = (2022, 11),
            ["array_first"] = (2022, 11),
            ["array_foreach"] = (2022, 11),
            ["array_intersection"] = (2022, 11),
            ["array_last"] = (2022, 11),
            ["array_map"] = (2022, 11),
            ["array_map_ext"] = (2022, 11),
            ["array_reduce"] = (2022, 11),
            ["array_reverse_ext"] = (2022, 11),
            ["array_union"] = (2022, 11),
            ["array_unique"] = (2022, 11),
            ["array_unique_ext"] = (2022, 11),
            ["audio_bus_create"] = (2022, 11),
            ["audio_effect_create"] = (2022, 11),
            ["audio_emitter_bus"] = (2022, 11),
            ["audio_emitter_get_bus"] = (2022, 11),
            ["skeleton_attachment_destroy"] = (2022, 11),
            ["skeleton_attachment_exists"] = (2022, 11),
            ["skeleton_attachment_replace"] = (2022, 11),
            ["string_ext"] = (2022, 11),
            ["string_foreach"] = (2022, 11),
            ["string_join"] = (2022, 11),
            ["string_split"] = (2022, 11),
            ["array_contains"] = (2023, 1),
            ["array_contains_ext"] = (2023, 1),
            ["array_get_index"] = (2023, 1),
            ["audio_play_sound_ext"] = (2023, 1),
            ["font_enable_sdf"] = (2023, 1),
            ["is_instanceof"] = (2023, 1),
            ["move_and_collide"] = (2023, 1),
            ["static_get"] = (2023, 1),
            ["static_set"] = (2023, 1),
            ["audio_bus_clear_emitters"] = (2023, 2),
            ["audio_group_get_assets"] = (2023, 2),
            ["audio_sound_get_audio_group"] = (2023, 2),
            ["is_callable"] = (2023, 2),
            ["array_shift"] = (2023, 4),
            ["db_to_lin"] = (2023, 4),
            ["lin_to_db"] = (2023, 4),
            ["particle_get_info"] = (2023, 4),
            ["variable_clone"] = (2023, 4),
            ["asset_get_ids"] = (2023, 11)
        };

    private static readonly Regex GameMakerCallPattern =
        new(@"\b([A-Za-z_][A-Za-z0-9_]*)\s*\(", RegexOptions.Compiled | RegexOptions.CultureInvariant);

    public static bool is_deltarune(UndertaleData data)
    {
        var info = data?.GeneralInfo;
        if (info == null)
            return false;

        static bool has_deltarune(string value) =>
            value?.IndexOf("DELTARUNE", StringComparison.OrdinalIgnoreCase) >= 0;

        return has_deltarune(info.Name?.Content) ||
               has_deltarune(info.DisplayName?.Content) ||
               has_deltarune(info.FileName?.Content);
    }

    public static bool is_incompatible(string name, UndertaleData data)
    {
        if (string.IsNullOrEmpty(name) || data?.GeneralInfo == null ||
            !builtin_versions.TryGetValue(name, out var introduced))
            return false;

        if (is_deltarune(data))
        {
            // https://gamemaker.io/en/blog/release-2022-0
            // https://releases.gamemaker.io/release-notes/2022/0
            if (name == "string_split")
                return false;
            return introduced.Major > 2022 ||
                   (introduced.Major == 2022 && introduced.Minor > 9);
        }

        if (data.GeneralInfo.Major == 0)
            return false;

        return !data.IsVersionAtLeast(introduced.Major, introduced.Minor);
    }

    public static List<(string Name, int Offset)> find_incompatible(string source, UndertaleData data)
    {
        var found = new List<(string Name, int Offset)>();
        if (string.IsNullOrEmpty(source) || data?.GeneralInfo == null)
            return found;

        string clean = GmlLexicalText.MaskCommentsAndStrings(source, true);
        foreach (Match match in GameMakerCallPattern.Matches(clean))
        {
            Group identifier = match.Groups[1];
            string name = identifier.Value;
            if (!is_incompatible(name, data))
                continue;

            int previous = identifier.Index - 1;
            while (previous >= 0 && char.IsWhiteSpace(clean[previous]))
                previous--;

            if (previous >= 0 && clean[previous] == '.')
                continue;

            int wordEnd = previous + 1;
            int wordStart = wordEnd;
            while (wordStart > 0 && (char.IsLetterOrDigit(clean[wordStart - 1]) || clean[wordStart - 1] == '_'))
                wordStart--;

            if (wordEnd - wordStart == 8 &&
                string.CompareOrdinal(clean, wordStart, "function", 0, 8) == 0)
                continue;

            found.Add((name, identifier.Index));
        }

        return found;
    }
}
