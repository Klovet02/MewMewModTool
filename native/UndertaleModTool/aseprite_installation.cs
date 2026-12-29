using System;
using System.Collections.Generic;
using System.IO;
using System.Text.RegularExpressions;
using Microsoft.Win32;

internal static class AsepriteInstallation
{
    internal static string validate(string path) => LockOn.validate(path, "Aseprite.exe");

    internal static string find(string configuredPath) => LockOn.find(configuredPath, "Aseprite.exe", () =>
    {
        var visited = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (string root in steam_roots())
        {
            if (!visited.Add(root))
                continue;

            string found = find_in_library(root);
            if (found != null)
                return found;

            foreach (string library in steam_libraries(root))
            {
                if (!visited.Add(library))
                    continue;

                found = find_in_library(library);
                if (found != null)
                    return found;
            }
        }
        return null;
    });

    private static IEnumerable<string> steam_roots()
    {
        string[] roots =
        {
            read_reg(@"HKEY_CURRENT_USER\Software\Valve\Steam", "SteamPath"),
            read_reg(@"HKEY_LOCAL_MACHINE\SOFTWARE\WOW6432Node\Valve\Steam", "InstallPath"),
            read_reg(@"HKEY_LOCAL_MACHINE\SOFTWARE\Valve\Steam", "InstallPath"),
            default_steam_root(Environment.SpecialFolder.ProgramFilesX86),
            default_steam_root(Environment.SpecialFolder.ProgramFiles)
        };

        foreach (string root in roots)
            if (!string.IsNullOrWhiteSpace(root) && Path.IsPathFullyQualified(root) && Directory.Exists(root))
                yield return root;
    }

    private static string default_steam_root(Environment.SpecialFolder folder)
    {
        string path = Environment.GetFolderPath(folder);
        return string.IsNullOrEmpty(path) ? null : Path.Combine(path, "Steam");
    }

    private static string read_reg(string key, string name)
    {
        try
        {
            return Registry.GetValue(key, name, null) as string;
        }
        catch
        {
            return null;
        }
    }

    private static IEnumerable<string> steam_libraries(string root)
    {
        string content = read_file(Path.Combine(root, "steamapps", "libraryfolders.vdf"));
        if (content == null)
            yield break;

        foreach (Match match in Regex.Matches(content, @"^\s*""(?:path|\d+)""\s*""([^""\r\n]+)""", RegexOptions.Multiline | RegexOptions.IgnoreCase))
        {
            string library = match.Groups[1].Value.Replace(@"\\", @"\");
            if (Path.IsPathFullyQualified(library) && Directory.Exists(library))
                yield return library;
        }
    }

    private static string find_in_library(string library)
    {
        string apps = Path.Combine(library, "steamapps");
        string manifest = read_file(Path.Combine(apps, "appmanifest_431730.acf"));
        if (manifest != null)
        {
            Match match = Regex.Match(manifest, @"""installdir""\s*""([^""\r\n]+)""", RegexOptions.IgnoreCase);
            if (match.Success)
            {
                string directory = match.Groups[1].Value;
                if (directory.Length > 0 && directory != "." && directory != ".." &&
                    directory.IndexOfAny(Path.GetInvalidFileNameChars()) < 0 &&
                    directory.IndexOfAny(new[] { '/', '\\' }) < 0)
                {
                    string found = validate(Path.Combine(apps, "common", directory, "Aseprite.exe"));
                    if (found != null)
                        return found;
                }
            }
        }

        return validate(Path.Combine(apps, "common", "Aseprite", "Aseprite.exe"));
    }

    private static string read_file(string path)
    {
        try
        {
            return File.Exists(path) ? File.ReadAllText(path) : null;
        }
        catch
        {
            return null;
        }
    }
}
