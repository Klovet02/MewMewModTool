using System;
using System.IO;
using System.Text;
using System.Threading.Tasks;

namespace UndertaleModTool;

internal sealed class LogCursor(string path, string label)
{
    internal readonly string Path = path;
    internal readonly string Label = label;
    internal long Position;
    internal readonly Decoder Decoder = Encoding.UTF8.GetDecoder();
    internal readonly StringBuilder Pending = new();
    internal bool Announced;

    internal static void clean_logs(string dataPath, Func<bool> cleanupBlocked)
    {
        try
        {
            string directory = System.IO.Path.GetDirectoryName(System.IO.Path.GetFullPath(dataPath));
            if (!Directory.Exists(directory) ||
                (File.GetAttributes(directory) & FileAttributes.ReparsePoint) != 0)
                return;
            string prefix = System.IO.Path.GetFileNameWithoutExtension(dataPath) + ".";
            const string suffix = ".gamelog.txt";
            string[] candidates = Directory.GetFiles(directory, "*.gamelog.txt", SearchOption.TopDirectoryOnly);
            if (cleanupBlocked())
                return;
            foreach (string candidate in candidates)
            {
                string name = System.IO.Path.GetFileName(candidate);
                if (name.Length != prefix.Length + 32 + suffix.Length ||
                    !name.StartsWith(prefix, StringComparison.OrdinalIgnoreCase) ||
                    !name.EndsWith(suffix, StringComparison.OrdinalIgnoreCase) ||
                    !Guid.TryParseExact(name.AsSpan(prefix.Length, 32), "N", out _))
                    continue;
                try
                {
                    if ((File.GetAttributes(candidate) & (FileAttributes.ReparsePoint | FileAttributes.Directory)) != 0)
                        continue;
                    using var lease = new FileStream(candidate, FileMode.Open, FileAccess.ReadWrite, FileShare.None,
                        1, FileOptions.DeleteOnClose);
                }
                catch (FileNotFoundException)
                {
                }
                catch (Exception ex)
                {
                    error_log.Report(nameof(clean_logs) + ": ", ex);
                }
            }
        }
        catch (Exception ex)
        {
            error_log.Report(nameof(clean_logs) + ": ", ex);
        }
    }

    internal static Task start_log(string launcherLogPath, string chapterLogPath, Task lifetime, Action<string> append)
    {
        return start_log(new[]
        {
            new LogCursor(launcherLogPath, "Chapter Select"),
            new LogCursor(chapterLogPath, "Chapter runtime")
        }, lifetime, append);
    }

    internal static Task start_log(LogCursor[] logs, Task lifetime, Action<string> append)
    {
        return Task.Run(() => tail_logs(logs, lifetime, append));
    }

    private static async Task tail_logs(LogCursor[] logs, Task lifetime, Action<string> append)
    {
        while (!lifetime.IsCompleted)
        {
            foreach (var log in logs)
                log.read_log(append);
            await Task.WhenAny(lifetime, Task.Delay(120)).ConfigureAwait(false);
        }
        foreach (var log in logs)
        {
            log.read_log(append);
            char[] tail = new char[Encoding.UTF8.GetMaxCharCount(0)];
            int count = log.Decoder.GetChars(Array.Empty<byte>(), 0, 0, tail, 0, true);
            log.Pending.Append(tail, 0, count);
            log.flush_lines(append);
            string remainder = log.Pending.ToString().TrimEnd('\r', '\n');
            if (remainder.Length > 0)
                append(remainder + Environment.NewLine);
        }
    }

    internal void read_log(Action<string> append)
    {
        try
        {
            if (!File.Exists(Path))
                return;
            using var stream = new FileStream(Path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
            long end = stream.Length;
            if (end < Position)
            {
                Position = 0;
                Decoder.Reset();
                Pending.Clear();
            }
            if (end <= Position)
                return;
            if (!Announced)
            {
                append("--- " + Label + " output started ---" + Environment.NewLine);
                Announced = true;
            }
            stream.Position = Position;
            byte[] bytes = new byte[65536];
            char[] chars = new char[Encoding.UTF8.GetMaxCharCount(bytes.Length)];
            while (stream.Position < end)
            {
                int read = stream.Read(bytes, 0, (int)Math.Min(bytes.Length, end - stream.Position));
                if (read == 0)
                    break;
                int count = Decoder.GetChars(bytes, 0, read, chars, 0, false);
                Position += read;
                Pending.Append(chars, 0, count);
                flush_lines(append);
                if (Pending.Length > 1_000_000)
                {
                    append(Pending.ToString());
                    Pending.Clear();
                }
            }
        }
        catch (Exception ex)
        {
            error_log.Report(nameof(read_log) + ": ", ex);
        }
    }

    private void flush_lines(Action<string> append)
    {
        int start = 0;
        var complete = new StringBuilder();
        for (int i = 0; i < Pending.Length; i++)
        {
            if (Pending[i] != '\n')
                continue;
            int length = i - start;
            if (length > 0 && Pending[start + length - 1] == '\r')
                length--;
            complete.Append(Pending.ToString(start, length)).Append(Environment.NewLine);
            start = i + 1;
        }
        if (start > 0)
        {
            append(complete.ToString());
            Pending.Remove(0, start);
        }
    }
}
