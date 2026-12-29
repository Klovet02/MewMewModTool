using System;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Windows;
using UndertaleModLib;
using UndertaleModLib.Models;

internal static class AsepriteSessions
{
    private static readonly LockOn<UndertaleSprite, AsepriteEditSession> sessions = new(
        session => session.Sprite, (session, data, sprite) => session.matches(data, sprite),
        session => session.Busy, session => session.cleanup(), TimeSpan.FromSeconds(1), true,
        maintenance: initial =>
        {
            if (initial || DateTime.UtcNow - lastSweep >= TimeSpan.FromMinutes(1))
                sweep_abandoned();
        });
    private static DateTime lastSweep;

    internal static void init(Window window, Func<UndertaleData> getData) => sessions.init(window, getData);

    internal static AsepriteEditSession find(UndertaleData data, UndertaleSprite sprite) => sessions.find(data, sprite);

    internal static AsepriteEditSession open(UndertaleData data, UndertaleSprite sprite, string executable)
    {
        if (AsepriteInstallation.validate(executable) == null)
            throw new FileNotFoundException();

        var session = get_or_create(data, sprite);
        if (!session.Busy)
            session.reopen(executable);
        return session;
    }

    internal static AsepriteEditSession get_or_create(UndertaleData data, UndertaleSprite sprite, string root = null)
    {
        var existing = find(data, sprite);
        if (existing != null)
            return existing;
        if (data == null || sprite == null || !data.Sprites.Any(item => ReferenceEquals(item, sprite)))
            throw new InvalidOperationException();
        return sessions.open(data, sprite, () => AsepriteEditSession.create(data, sprite, root));
    }

    internal static void cancel(AsepriteEditSession session) => sessions.cancel(session);

    private static void sweep_abandoned()
    {
        lastSweep = DateTime.UtcNow;
        try
        {
            if (LockOn.find("Aseprite"))
                return;

            string root = AsepriteEditSession.SessionRoot;
            if (!Directory.Exists(root) || (File.GetAttributes(root) & FileAttributes.ReparsePoint) != 0)
                return;

            foreach (string directory in Directory.EnumerateDirectories(root))
            {
                if (!Guid.TryParseExact(Path.GetFileName(directory), "N", out _) ||
                    (File.GetAttributes(directory) & FileAttributes.ReparsePoint) != 0)
                    continue;
                try
                {
                    string marker = Path.Combine(directory, "session.owner");
                    if (!File.Exists(marker) || (File.GetAttributes(marker) & FileAttributes.ReparsePoint) != 0)
                        continue;

                    string[] record = File.ReadAllLines(marker);
                    if (record.Length != 3 || record[0] != "MewMewModTool.Aseprite/1" ||
                        !int.TryParse(record[1], out int pid) || pid <= 0 ||
                        !long.TryParse(record[2], out long started) || started <= 0)
                        continue;
                    if (owner_alive(pid, started))
                        continue;
                    delete_import_directory(directory);
                }
                catch (IOException)
                {
                }
                catch (UnauthorizedAccessException)
                {
                }
            }
        }
        catch (Exception ex)
        {
            Debug.WriteLine(ex);
        }
    }

    private static bool owner_alive(int pid, long started)
    {
        try
        {
            using var process = Process.GetProcessById(pid);
            return !process.HasExited && process.StartTime.ToUniversalTime().Ticks == started;
        }
        catch (ArgumentException)
        {
            return false;
        }
        catch
        {
            return true;
        }
    }

    internal static void delete_import_directory(string directory)
    {
        try
        {
            if (Directory.Exists(directory))
                Directory.Delete(directory, true);
        }
        catch (IOException)
        {
        }
        catch (UnauthorizedAccessException)
        {
        }
    }
}
