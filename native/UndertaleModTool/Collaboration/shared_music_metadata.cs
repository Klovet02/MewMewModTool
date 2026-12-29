using System;
using System.IO;
using System.Linq;
using System.Text.Json;

namespace UndertaleModTool.Collaboration;

internal static class SharedMusicMetadata
{
    private const int MaximumBytes = 4096;
    internal sealed record TrackMetadata(string Contributor);

    internal static string SidecarPath(string trackPath) => trackPath + ".metadata.json";

    internal static string clean_contrib(string value)
    {
        string name = value?.Trim();
        return !string.IsNullOrWhiteSpace(name) && name.Length <= 128 && !name.Any(char.IsControl)
            ? name : null;
    }

    internal static void Write(Stream stream, string contributor)
    {
        string name = clean_contrib(contributor);
        if (name == null)
            throw new ArgumentException("Configure a Git user name before adding shared music.");
        JsonSerializer.Serialize(stream, new TrackMetadata(name));
    }

    internal static string Read(string trackPath)
    {
        string path = SidecarPath(trackPath);
        try
        {
            var info = new FileInfo(path);
            if (!info.Exists || info.Length > MaximumBytes ||
                (info.Attributes & FileAttributes.ReparsePoint) != 0)
                return null;
            using var stream = File.OpenRead(path);
            if (stream.Length > MaximumBytes)
                return null;
            return clean_contrib(JsonSerializer.Deserialize<TrackMetadata>(stream)?.Contributor);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException)
        {
            return null;
        }
    }
}
