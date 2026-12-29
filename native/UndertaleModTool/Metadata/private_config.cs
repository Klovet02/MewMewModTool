using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;

internal sealed class PrivateFeatherProfile
{
    public PrivateFeatherProfile()
    {
    }

    public Dictionary<string, string> FunctionDescriptions { get; set; } = new();
    public Dictionary<string, string> FunctionDescriptionOverrides { get; set; } = new();
    public Dictionary<int, string> Flags { get; set; } = new();
    public Dictionary<int, string> Tempflags { get; set; } = new();
    public Dictionary<string, string> FunctionSignatures { get; set; } = new();
    public Dictionary<string, Dictionary<int, string>> SemanticNames { get; set; } = new();
}

internal sealed class PrivateConfiguration
{
    public PrivateConfiguration()
    {
    }

    public Dictionary<string, PrivateFeatherProfile> Profiles { get; set; } = new();

    private static readonly string BaseDirectory =
        Path.GetDirectoryName(Environment.ProcessPath) ?? AppContext.BaseDirectory;

    private static readonly PrivateConfiguration Current = load(
        Path.Combine(BaseDirectory, "private.json"));

    internal static readonly bool PrivateMode = Current != null;
    internal static readonly bool IsOsmo = has_osmo_marker(BaseDirectory);

    internal static bool has_osmo_marker(string directory) =>
        File.Exists(Path.Combine(directory, "isOsmo"));

    internal static IEnumerable<string> ProfileNames =>
        Current?.Profiles.Keys ?? (IEnumerable<string>)Array.Empty<string>();

    internal static bool get_profile(string name, out PrivateFeatherProfile profile)
    {
        profile = null;
        return PrivateMode && !string.IsNullOrWhiteSpace(name) &&
            Current.Profiles.TryGetValue(name, out profile);
    }

    internal static PrivateConfiguration load(string path)
    {
        try
        {
            if (!File.Exists(path))
                return null;

            var configuration = JsonSerializer.Deserialize<PrivateConfiguration>(File.ReadAllText(path));
            if (configuration?.Profiles == null || configuration.Profiles.Count == 0)
                return null;

            var profiles = new Dictionary<string, PrivateFeatherProfile>(StringComparer.OrdinalIgnoreCase);
            bool hasMetadata = false;
            foreach (var entry in configuration.Profiles)
            {
                string name = entry.Key?.Trim();
                var profile = entry.Value;
                if (string.IsNullOrWhiteSpace(name) || name.Length > 120 ||
                    name.IndexOfAny(new[] { '\t', '\r', '\n' }) >= 0 ||
                    name.Equals("None", StringComparison.OrdinalIgnoreCase) ||
                    profile == null || profile.FunctionDescriptions == null ||
                    profile.FunctionDescriptionOverrides == null ||
                    profile.Flags == null || profile.Tempflags == null || profile.FunctionSignatures == null)
                    return null;

                if (profile.SemanticNames == null || profile.SemanticNames.Values.Contains(null))
                    return null;

                profile.SemanticNames = new Dictionary<string, Dictionary<int, string>>(
                    profile.SemanticNames, StringComparer.OrdinalIgnoreCase);

                hasMetadata |= profile.SemanticNames.Count > 0 || profile.FunctionDescriptions.Count + profile.FunctionDescriptionOverrides.Count +
                    profile.Flags.Count + profile.Tempflags.Count + profile.FunctionSignatures.Count > 0;

                profile.FunctionDescriptions = new Dictionary<string, string>(
                    profile.FunctionDescriptions, StringComparer.OrdinalIgnoreCase);
                profile.FunctionDescriptionOverrides = new Dictionary<string, string>(
                    profile.FunctionDescriptionOverrides, StringComparer.OrdinalIgnoreCase);
                profile.FunctionSignatures = new Dictionary<string, string>(
                    profile.FunctionSignatures, StringComparer.OrdinalIgnoreCase);
                profiles.Add(name, profile);
            }
            if (!hasMetadata)
                return null;
            configuration.Profiles = profiles;
            return configuration;
        }
        catch (Exception)
        {
            return null;
        }
    }
}
