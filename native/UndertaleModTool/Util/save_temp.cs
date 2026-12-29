using System;
using System.IO;
using System.Runtime.InteropServices;
using System.Text;

namespace UndertaleModTool;

internal static class WinSaveStaging
{
    internal static string create_path(string destination)
    {
        try
        {
            string private_path = make_path(destination,
                Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData));
            if (private_path != null)
                return private_path;
        }
        catch (Exception error)
        {
            System.Diagnostics.Debug.WriteLine(error);
        }

        return Path.Combine(Path.GetDirectoryName(Path.GetFullPath(destination)),
            Guid.NewGuid().ToString("N") + ".wintemp");
    }

    internal static string make_path(string destination, string localAppData) =>
        make_path(destination, localAppData, GetVolumeId);

    internal static string make_path(string destination, string localAppData, Func<string, string> volumeId)
    {
        if (string.IsNullOrWhiteSpace(localAppData) || !Path.IsPathFullyQualified(localAppData))
            return null;
        string directory = Path.GetDirectoryName(Path.GetFullPath(destination));
        string targetVolume = volumeId(directory);
        if (string.IsNullOrEmpty(targetVolume) ||
            !string.Equals(targetVolume, volumeId(localAppData), StringComparison.OrdinalIgnoreCase))
            return null;
        string staging = Path.Combine(localAppData, "MewMewModTool", "TempSaves");
        Directory.CreateDirectory(staging);
        if (!string.Equals(targetVolume, volumeId(staging), StringComparison.OrdinalIgnoreCase))
            return null;
        return Path.Combine(staging, Guid.NewGuid().ToString("N") + ".wintemp");
    }

    private static string GetVolumeId(string directory)
    {
        var mount = new StringBuilder(32768);
        var volume = new StringBuilder(256);
        if (!GetVolumePathName(directory, mount, (uint)mount.Capacity) ||
            !GetVolumeNameForVolumeMountPoint(mount.ToString(), volume, (uint)volume.Capacity))
            return null;
        return volume.ToString();
    }

    [DllImport("kernel32.dll", EntryPoint = "GetVolumePathNameW", CharSet = CharSet.Unicode, ExactSpelling = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool GetVolumePathName(string fileName, StringBuilder volumePathName, uint bufferLength);

    [DllImport("kernel32.dll", EntryPoint = "GetVolumeNameForVolumeMountPointW", CharSet = CharSet.Unicode, ExactSpelling = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool GetVolumeNameForVolumeMountPoint(string volumeMountPoint, StringBuilder volumeName, uint bufferLength);
}
