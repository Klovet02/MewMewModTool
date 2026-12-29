using System;
using System.Collections.Generic;
using System.Linq;

internal enum FeatherFlagProfile
{
    None,
    DeltaruneTwistedRoute,
    AntonblastMesmerized,
    PeppinaMagicalTowerOfPizza
}

internal static class FeatherGameProfiles
{
    internal const string DeltaruneTwistedRoute = "DELTARUNE: Twisted Route";
    internal const string Deltarune = "DELTARUNE";
    internal const string Undertale = "UNDERTALE";
    internal const string AntonblastMesmerized = "ANTONBLAST: MESMERIZED!";
    internal const string PeppinaMagicalTowerOfPizza = "Peppina and the Magical Tower of Pizza";

    internal static readonly string[] Defaults =
    {
        Deltarune,
        Undertale
    };

    private static bool is_legacy_private_profile(string name)
    {
        return string.Equals(name, DeltaruneTwistedRoute, StringComparison.OrdinalIgnoreCase) ||
            string.Equals(name, AntonblastMesmerized, StringComparison.OrdinalIgnoreCase) ||
            string.Equals(name, PeppinaMagicalTowerOfPizza, StringComparison.OrdinalIgnoreCase);
    }

    internal static List<string> installed_profiles(IEnumerable<string> values)
    {
        var result = clean_list(values);
        result.RemoveAll(name => is_legacy_private_profile(name) &&
            !PrivateConfiguration.get_profile(name, out _));
        foreach (string profile in PrivateConfiguration.ProfileNames)
            if (!result.Contains(profile, StringComparer.OrdinalIgnoreCase))
                result.Add(profile);
        return result;
    }

    internal static (string Selected, string Pending) sync_selection(string selected, string pending,
        List<string> installed)
    {
        selected = clean_name(selected);
        pending = clean_name(pending);
        if (!is_legacy_private_profile(pending) || !string.Equals(selected, Deltarune, StringComparison.OrdinalIgnoreCase))
            pending = string.Empty;
        if (pending.Length > 0 && installed.Contains(pending, StringComparer.OrdinalIgnoreCase))
        {
            selected = pending;
            pending = string.Empty;
        }
        if (selected.Length > 0 && !installed.Contains(selected, StringComparer.OrdinalIgnoreCase))
        {
            if (is_legacy_private_profile(selected))
                pending = selected;
            selected = Deltarune;
            if (!installed.Contains(Deltarune, StringComparer.OrdinalIgnoreCase))
                installed.Insert(0, Deltarune);
        }
        return (selected, pending);
    }

    internal static List<string> persisted_profiles(IEnumerable<string> values)
    {
        return clean_list(values)
            .Where(name => !PrivateConfiguration.get_profile(name, out _)).ToList();
    }

    internal static string clean_name(string value)
    {
        value = value?.Trim() ?? string.Empty;
        if (value.Length == 0 || value.Equals("None", StringComparison.Ordinal))
            return string.Empty;
        if (Enum.TryParse(value, false, out FeatherFlagProfile legacy))
        {
            return legacy switch
            {
                FeatherFlagProfile.DeltaruneTwistedRoute => DeltaruneTwistedRoute,
                FeatherFlagProfile.AntonblastMesmerized => AntonblastMesmerized,
                FeatherFlagProfile.PeppinaMagicalTowerOfPizza => PeppinaMagicalTowerOfPizza,
                _ => string.Empty
            };
        }
        return value;
    }

    internal static List<string> clean_list(IEnumerable<string> values)
    {
        var result = new List<string>();
        if (values == null)
            return result;
        foreach (string raw in values)
        {
            string value = clean_name(raw);
            if (value.Length > 0 && !result.Contains(value, StringComparer.OrdinalIgnoreCase))
                result.Add(value);
        }
        return result;
    }
}

