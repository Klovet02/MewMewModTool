using System;
using System.Collections.Generic;
using System.IO;
using System.Text;

namespace MewMewDockCore;

public static class DockLayoutFileStore
{
    public static string PreviewLayoutPath => Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
        "MewMewModTool", "DockingPreview-0.6.1", "layout-v1.json");

    public static bool read_layout(string path, IEnumerable<string> persistentTools,
        out DockLayout restored, out Dictionary<string, DockWindowBounds> bounds)
    {
        restored = new DockLayout();
        bounds = new Dictionary<string, DockWindowBounds>(StringComparer.Ordinal);
        try
        {
            if (!File.Exists(path) || new FileInfo(path).Length > 1_024_000)
                return false;
            string text = File.ReadAllText(path, Encoding.UTF8);
            return DockLayout.restore_layout_json(text, persistentTools, out restored, out bounds);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or
               ArgumentException or NotSupportedException or System.Security.SecurityException)
        {
            return false;
        }
    }

    public static bool archive_rejected(string path)
    {
        try
        {
            if (!File.Exists(path))
                return true;
            string archive = path + ".rejected-" + DateTime.UtcNow.ToString("yyyyMMdd-HHmmss") +
                "-" + Guid.NewGuid().ToString("N") + ".bak";
            File.Copy(path, archive, overwrite: false);
            return true;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or
               ArgumentException or NotSupportedException or System.Security.SecurityException)
        {
            return false;
        }
    }

    public static bool write_layout(string path, string json)
    {
        if (string.IsNullOrWhiteSpace(json) || json.Length > 256_000)
            return false;
        try
        {
            UndertaleModTool.AtomicFileWrite.WriteText(path, json, new UTF8Encoding(false));
            return true;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or
               ArgumentException or NotSupportedException or System.Security.SecurityException)
        {
            return false;
        }
    }
}
