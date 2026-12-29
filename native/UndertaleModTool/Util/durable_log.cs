using System;
using System.IO;
using System.Text;

internal static class DurableLog
{
    private static readonly object Gate = new();

    internal static bool append_line(string path, string message, long maximumBytes = 0)
    {
        try
        {
            lock (Gate)
            {
                Directory.CreateDirectory(Path.GetDirectoryName(path)!);
                if (maximumBytes > 0 && File.Exists(path) && new FileInfo(path).Length >= maximumBytes)
                    File.Move(path, path + ".1", true);

                using var stream = new FileStream(path, FileMode.Append, FileAccess.Write,
                    FileShare.ReadWrite, 4096, FileOptions.WriteThrough);
                using var writer = new StreamWriter(stream, new UTF8Encoding(false))
                {
                    AutoFlush = true
                };
                writer.WriteLine(DateTimeOffset.Now.ToString("O") + " " + (message ?? ""));
                writer.Flush();
                stream.Flush(true);
            }
            return true;
        }
        catch
        {
            return false;
        }
    }
}
