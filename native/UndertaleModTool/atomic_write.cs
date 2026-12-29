using System;
using System.Collections.Generic;
using System.IO;
using System.Text;

namespace UndertaleModTool;

internal static class AtomicFileWrite
{
    internal static void WriteText(string path, string text, Encoding encoding = null)
    {
        Write(path, stream => stream.Write((encoding ?? new UTF8Encoding(false, true)).GetBytes(text)));
    }

    internal static void WriteLines(string path, IEnumerable<string> lines)
    {
        Write(path, stream =>
        {
            using var writer = new StreamWriter(stream, new UTF8Encoding(false), 1024, leaveOpen: true);
            foreach (string line in lines)
                writer.WriteLine(line);
        });
    }

    internal static void Write(string path, Action<Stream> write, Action<string> verify = null, bool overwrite = true)
    {
        string destination = Path.GetFullPath(path);
        string directory = Path.GetDirectoryName(destination);
        Directory.CreateDirectory(directory);
        string temporary = Path.Combine(directory, Guid.NewGuid().ToString("N") + ".tmp");

        bool created = false;
        try
        {
            using (var stream = new FileStream(temporary, FileMode.CreateNew, FileAccess.Write, FileShare.None))
            {
                created = true;
                write(stream);
                stream.Flush(true);
            }

            verify?.Invoke(temporary);
            File.Move(temporary, destination, overwrite);
            created = false;
        }
        finally
        {
            if (created)
            {
                try
                {
                    File.Delete(temporary);
                }
                catch (IOException)
                {
                }
                catch (UnauthorizedAccessException)
                {
                }
            }
        }
    }
}
