using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using UndertaleModLib;
using UndertaleModLib.Models;

internal sealed class AsepriteEditSession
{
    internal UndertaleData Data
    {
        get;
    }
    internal UndertaleSprite Sprite
    {
        get;
    }
    internal string DocumentPath
    {
        get;
    }
    internal bool Busy
    {
        get; set;
    }
    private Process editorProcess;
    internal bool IsOpen
    {
        get
        {
            try
            {
                return editorProcess != null && !editorProcess.HasExited;
            }
            catch (InvalidOperationException)
            {
                return false;
            }
        }
    }
    internal string DirectoryPath => Path.GetDirectoryName(DocumentPath);
    internal static string SessionRoot => Path.Combine(Path.GetTempPath(), "MewMewModTool", "Aseprite");

    private AsepriteEditSession(UndertaleData data, UndertaleSprite sprite, string documentPath)
    {
        Data = data;
        Sprite = sprite;
        DocumentPath = documentPath;
    }

    internal static AsepriteEditSession create(UndertaleData data, UndertaleSprite sprite, string root = null)
    {
        var document = NativeSpriteEditDocument.load(data, sprite);
        if (document.Frames.Count == 0 || document.Width > 2048 || document.Height > 2048)
            throw new InvalidOperationException();

        string directory = Path.Combine(root ?? SessionRoot, Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(directory);
        string name = sprite.Name.Content;
        string fileName = new string(name.Select(c => Path.GetInvalidFileNameChars().Contains(c) ? '_' : c).ToArray()).TrimEnd(' ', '.');
        if (string.IsNullOrEmpty(fileName))
            fileName = "sprite";
        string path = Path.Combine(directory, fileName + ".aseprite");

        double gameFps = data.GeneralInfo?.GMS2FPS ?? 30;
        if (!double.IsFinite(gameFps) || gameFps < 1)
            gameFps = 30;
        double fps = (int)sprite.GMS2PlaybackSpeedType == 1 ? gameFps * sprite.GMS2PlaybackSpeed : sprite.GMS2PlaybackSpeed;
        ushort duration = double.IsFinite(fps) && fps > 0
            ? (ushort)Math.Clamp(Math.Round(1000 / fps), 1, ushort.MaxValue)
            : (ushort)100;

        var session = new AsepriteEditSession(data, sprite, path);
        try
        {
            using (var owner = Process.GetCurrentProcess())
                File.WriteAllLines(Path.Combine(directory, "session.owner"), new[] {
                    "MewMewModTool.Aseprite/1", owner.Id.ToString(System.Globalization.CultureInfo.InvariantCulture),
                    owner.StartTime.ToUniversalTime().Ticks.ToString(System.Globalization.CultureInfo.InvariantCulture) });
            AsepriteDocumentWriter.write(path, document.Width, document.Height,
                document.Frames.Select(frame => frame.Rgba).ToArray(), name, duration);
            return session;
        }
        catch
        {
            session.cleanup();
            throw;
        }
    }

    internal void reopen(string executable)
    {
        if (IsOpen)
            return;
        if (AsepriteInstallation.validate(executable) == null || !File.Exists(DocumentPath))
            throw new FileNotFoundException();
        editorProcess?.Dispose();
        editorProcess = null;
        editorProcess = LockOn.open(executable, DocumentPath, "Aseprite.exe");
    }

    internal bool cleanup()
    {
        if (Busy || IsOpen)
            return false;
        if (editorProcess != null && LockOn.find("Aseprite"))
            return false;
        editorProcess?.Dispose();
        editorProcess = null;
        try
        {
            if (Directory.Exists(DirectoryPath))
                Directory.Delete(DirectoryPath, true);
            return true;
        }
        catch (IOException)
        {
            return false;
        }
        catch (UnauthorizedAccessException)
        {
            return false;
        }
    }

    internal bool matches(UndertaleData data, UndertaleSprite sprite)
        => data?.FORM != null && ReferenceEquals(Data, data) && ReferenceEquals(Sprite, sprite) &&
            data.Sprites?.Any(candidate => ReferenceEquals(candidate, sprite)) == true;

    internal async Task<string[]> export_frames(string executable, string destination, CancellationToken cancellationToken)
    {
        if (AsepriteInstallation.validate(executable) == null)
            throw new FileNotFoundException();

        Directory.CreateDirectory(destination);
        if (Directory.EnumerateFileSystemEntries(destination).Any())
            throw new InvalidOperationException();

        string snapshot = Path.Combine(destination, "snapshot.aseprite");
        File.Copy(DocumentPath, snapshot);
        int count;
        int width;
        int height;
        using (var reader = new BinaryReader(File.OpenRead(snapshot)))
        {
            if (reader.BaseStream.Length < 128 || reader.ReadUInt32() != reader.BaseStream.Length || reader.ReadUInt16() != 0xA5E0)
                throw new InvalidDataException();
            count = reader.ReadUInt16();
            width = reader.ReadUInt16();
            height = reader.ReadUInt16();
            if (count < 1 || width < 1 || height < 1 || width > 2048 || height > 2048 ||
                (long)width * height * count * 4 > 512L * 1024 * 1024)
                throw new InvalidDataException();
        }

        var start = new ProcessStartInfo(executable)
        {
            UseShellExecute = false,
            WorkingDirectory = Path.GetDirectoryName(executable),
            CreateNoWindow = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true
        };
        start.ArgumentList.Add("--batch");
        start.ArgumentList.Add("--noinapp");
        start.ArgumentList.Add(snapshot);
        start.ArgumentList.Add("--save-as");
        start.ArgumentList.Add(Path.Combine(destination, "frame0001.png"));

        using var process = Process.Start(start) ?? throw new InvalidOperationException();
        var output = process.StandardOutput.ReadToEndAsync();
        var errors = process.StandardError.ReadToEndAsync();
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        timeout.CancelAfter(TimeSpan.FromMinutes(2));
        try
        {
            await process.WaitForExitAsync(timeout.Token);
        }
        catch (OperationCanceledException)
        {
            if (!process.HasExited)
                process.Kill();
            await process.WaitForExitAsync();
            throw;
        }
        await output;
        await errors;
        if (process.ExitCode != 0)
            throw new InvalidDataException();

        string[] frames = Directory.GetFiles(destination, "frame*.png");
        if (frames.Length != count)
            throw new InvalidDataException();

        var ordered = new SortedDictionary<int, string>();
        foreach (string frame in frames)
        {
            string stem = Path.GetFileNameWithoutExtension(frame);
            if (!int.TryParse(stem.AsSpan(5), out int index) || index < 0 || !ordered.TryAdd(index, frame))
                throw new InvalidDataException();

            using var reader = new BinaryReader(File.OpenRead(frame));
            if (reader.BaseStream.Length < 24 || !reader.ReadBytes(8).SequenceEqual(new byte[] { 137, 80, 78, 71, 13, 10, 26, 10 }))
                throw new InvalidDataException();
            reader.BaseStream.Position = 16;
            int ReadDimension() => System.Buffers.Binary.BinaryPrimitives.ReadInt32BigEndian(reader.ReadBytes(4));
            if (ReadDimension() != width || ReadDimension() != height)
                throw new InvalidDataException();
        }
        int first = ordered.Keys.First();
        if (first > 1 || !ordered.Keys.SequenceEqual(Enumerable.Range(first, count)))
            throw new InvalidDataException();

        return ordered.Values.ToArray();
    }
}

internal static class AsepriteDocumentWriter
{
    internal static void write(string path, int width, int height, IReadOnlyList<byte[]> frames, string layerName, ushort duration)
    {
        if (width < 1 || height < 1 || width > 4096 || height > 4096 ||
            frames.Count < 1 || frames.Count > ushort.MaxValue)
            throw new ArgumentOutOfRangeException();

        int bytes = checked(width * height * 4);
        if (frames.Any(frame => frame == null || frame.Length != bytes))
            throw new InvalidDataException();

        byte[] name = Encoding.UTF8.GetBytes(layerName);
        if (name.Length > ushort.MaxValue)
            throw new ArgumentOutOfRangeException();

        using var writer = new BinaryWriter(File.Create(path));
        writer.Write(0u);
        writer.Write((ushort)0xA5E0);
        writer.Write((ushort)frames.Count);
        writer.Write((ushort)width);
        writer.Write((ushort)height);
        writer.Write((ushort)32);
        writer.Write(1u);
        writer.Write(duration);
        writer.Write(new byte[12]);
        writer.Write((ushort)0);
        writer.Write((byte)1);
        writer.Write((byte)1);
        writer.Write(new byte[92]);

        for (int index = 0; index < frames.Count; index++)
        {
            long frameStart = writer.BaseStream.Position;
            writer.Write(0u);
            writer.Write((ushort)0xF1FA);
            writer.Write((ushort)(index == 0 ? 2 : 1));
            writer.Write(duration);
            writer.Write((ushort)0);
            writer.Write(0u);

            if (index == 0)
            {
                write_chunk(writer, 0x2004, () =>
                {
                    writer.Write((ushort)3);
                    writer.Write((ushort)0);
                    writer.Write((ushort)0);
                    writer.Write((ushort)0);
                    writer.Write((ushort)0);
                    writer.Write((ushort)0);
                    writer.Write((byte)255);
                    writer.Write(new byte[3]);
                    writer.Write((ushort)name.Length);
                    writer.Write(name);
                });
            }

            write_chunk(writer, 0x2005, () =>
            {
                writer.Write((ushort)0);
                writer.Write((short)0);
                writer.Write((short)0);
                writer.Write((byte)255);
                writer.Write((ushort)2);
                writer.Write((short)0);
                writer.Write(new byte[5]);
                writer.Write((ushort)width);
                writer.Write((ushort)height);
                writer.Flush();
                using var compressed = new ZLibStream(writer.BaseStream, CompressionLevel.Fastest, leaveOpen: true);
                compressed.Write(frames[index]);
            });
            finish_length(writer, frameStart);
        }

        finish_length(writer, 0);
    }

    private static void write_chunk(BinaryWriter writer, ushort type, Action write)
    {
        long start = writer.BaseStream.Position;
        writer.Write(0u);
        writer.Write(type);
        write();
        finish_length(writer, start);
    }

    private static void finish_length(BinaryWriter writer, long start)
    {
        long end = writer.BaseStream.Position;
        writer.BaseStream.Position = start;
        writer.Write(checked((uint)(end - start)));
        writer.BaseStream.Position = end;
    }
}
