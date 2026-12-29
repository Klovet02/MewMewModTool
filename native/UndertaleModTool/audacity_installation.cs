using System;
using System.Collections.Generic;
using System.IO;
using Microsoft.Win32;

namespace UndertaleModTool;

internal static class AudacityInstallation
{
    internal static string validate(string path) => LockOn.validate(path, "Audacity.exe");

    internal static string find(string configuredPath) => LockOn.find(configuredPath, "Audacity.exe", () =>
    {
        foreach (string candidate in candidates())
        {
            string found = validate(candidate);
            if (found != null)
                return found;
        }
        return null;
    });

    private static IEnumerable<string> candidates()
    {
        foreach (string key in new[]
        {
            @"HKEY_CURRENT_USER\Software\Microsoft\Windows\CurrentVersion\App Paths\Audacity.exe",
            @"HKEY_LOCAL_MACHINE\Software\Microsoft\Windows\CurrentVersion\App Paths\Audacity.exe",
            @"HKEY_LOCAL_MACHINE\Software\WOW6432Node\Microsoft\Windows\CurrentVersion\App Paths\Audacity.exe"
        })
            yield return read_reg(key);

        foreach (Environment.SpecialFolder folder in new[]
        {
            Environment.SpecialFolder.ProgramFiles,
            Environment.SpecialFolder.ProgramFilesX86,
            Environment.SpecialFolder.LocalApplicationData
        })
        {
            string root = Environment.GetFolderPath(folder);
            if (string.IsNullOrEmpty(root))
                continue;
            if (folder == Environment.SpecialFolder.LocalApplicationData)
                root = Path.Combine(root, "Programs");
            yield return Path.Combine(root, "Audacity", "Audacity.exe");
        }
    }

    private static string read_reg(string key)
    {
        try
        {
            return Registry.GetValue(key, "", null) as string;
        }
        catch
        {
            return null;
        }
    }

    internal static void open(string executable, string path)
    {
        using var process = LockOn.open(executable, path, "Audacity.exe");
    }
}
