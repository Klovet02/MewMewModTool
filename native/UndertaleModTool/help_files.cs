#nullable enable
using System;
using System.IO;

namespace UndertaleModTool;

internal static class help_files
{
    internal static string folder(string base_directory) => Path.Combine(base_directory, "assets", "help");

    internal static string? path(string base_directory, string? filename)
    {
        if (string.IsNullOrWhiteSpace(filename) || filename.IndexOfAny(new[] { '/', '\\', ':' }) >= 0 ||
            filename.IndexOfAny(Path.GetInvalidFileNameChars()) >= 0 ||
            Path.GetExtension(filename).ToLowerInvariant() is not (".md" or ".png"))
            return null;
        return Path.Combine(folder(base_directory), filename);
    }

    internal static string? read(string base_directory, string? id)
    {
        if (string.IsNullOrWhiteSpace(id))
            return null;
        string? file = path(base_directory, id + ".md");
        if (file == null)
            return null;
        try
        {
            return File.ReadAllText(file);
        }
        catch (IOException)
        {
            return null;
        }
        catch (UnauthorizedAccessException)
        {
            return null;
        }
    }
}
