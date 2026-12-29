using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
#if WINDOWS
using System.Windows;
#endif

internal static class error_log
{
    private static readonly object Gate = new();
    private static readonly Dictionary<string, long> Recent = new(StringComparer.Ordinal);
    private const long MaximumBytes = 1024 * 1024;
    private const long RepeatInterval = 30_000;

    internal static void Report(string operation, Exception error, bool showInOutput = false)
    {
        try
        {
            Exception cause = error.GetBaseException();
            string summary = operation + cause.GetType().FullName;
            string trace = cause.StackTrace ?? string.Empty;
            string key = summary + "\n" + trace;
            long now = Environment.TickCount64;
            lock (Gate)
            {
                if (Recent.TryGetValue(key, out long previous) && now - previous < RepeatInterval)
                    return;
                if (Recent.Count >= 128)
                    Recent.Clear();
                Recent[key] = now;
            }

            string entry = summary + (trace.Length == 0 ? "" : Environment.NewLine + trace);
            string path = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
                "MewMewModTool", "diagnostics.log");
            if (!DurableLog.append_line(path, entry, MaximumBytes))
            {
                string fallback = Path.Combine(Path.GetTempPath(), "MewMewModTool", "diagnostics.log");
                if (!DurableLog.append_line(fallback, entry, MaximumBytes))
                    Debug.WriteLine(entry);
            }

#if WINDOWS
            if (!showInOutput)
                return;

            var dispatcher = Application.Current?.Dispatcher;
            if (dispatcher == null || dispatcher.HasShutdownStarted)
                return;
            dispatcher.BeginInvoke(new Action(() =>
            {
                try
                {
                    if (Application.Current?.MainWindow is UndertaleModTool.MainWindow window)
                        window.append_message(summary);
                }
                catch (Exception outputError)
                {
                    Report("[MMMT output] Dispatcher append failed: ", outputError);
                }
            }));
#endif
        }
        catch (Exception reportingError)
        {
            Debug.WriteLine(reportingError.GetType().FullName);
        }
    }
}
