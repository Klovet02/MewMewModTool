using System;
using System.IO;

namespace UndertaleModTool
{
    internal static class CollaborationExportLog
    {
        internal static string LogPath => Path.Combine(
            Settings.AppDataFolder, "collaboration-export.log");

        internal static void Write(string phase)
        {
            try
            {
                DurableLog.append_line(LogPath, phase);
            }
            catch (Exception ex)
            {
                System.Diagnostics.Debug.WriteLine(ex.GetType().FullName);
            }
        }
    }
}
