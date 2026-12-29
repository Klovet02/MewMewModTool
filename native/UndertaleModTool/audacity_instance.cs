using System;
using System.IO;
using System.Collections.Generic;
using System.Threading;
using System.Linq;
using NAudio.Wave;
using UndertaleModLib;
using UndertaleModLib.Models;

namespace UndertaleModTool;

internal sealed class AudacityEditSession : IDisposable
{
    internal enum ApplyResult
    {
        Changed, Unchanged, Stale
    }

    internal sealed record Replacement(byte[] Bytes, float Duration);

    internal UndertaleData Data
    {
        get;
    }
    internal UndertaleSound Sound
    {
        get;
    }
    internal string DirectoryPath
    {
        get;
    }
    internal string InputPath
    {
        get;
    }
    internal string ExportPath
    {
        get;
    }
    internal string Extension
    {
        get;
    }

    private readonly UndertaleEmbeddedAudio target;
    private byte[] original;
    private readonly List<string> reopenedInputs = new();
    internal bool Busy
    {
        get; set;
    }
    internal bool Launched
    {
        get; set;
    }
    private readonly UndertaleSound.AudioEntryFlags flags;
    private readonly int groupId;
    private readonly int audioId;
    private readonly string file;
    private readonly string type;
    private readonly UndertaleAudioGroup audioGroup;
    private bool disposed;

    private AudacityEditSession(UndertaleData data, UndertaleSound sound, UndertaleEmbeddedAudio target,
        string directory, string extension)
    {
        Data = data;
        Sound = sound;
        this.target = target;
        original = (byte[])target.Data.Clone();
        flags = sound.Flags;
        groupId = sound.GroupID;
        audioId = sound.AudioID;
        file = sound.File?.Content;
        type = sound.Type?.Content;
        audioGroup = sound.AudioGroup;
        DirectoryPath = directory;
        Extension = extension;
        string name = System.Text.RegularExpressions.Regex.Replace(sound.Name?.Content ?? "sound", @"[^A-Za-z0-9_-]+", "_");
        if (name.Length > 80)
            name = name[..80];
        InputPath = Path.Combine(directory, "source_" + name + extension);
        ExportPath = Path.Combine(directory, "edited" + extension);
    }

    internal static bool can_edit(UndertaleData data, UndertaleSound sound)
    {
        var audio = get_target(data, sound);
        return audio != null && SoundAudioSource.detect_extension(audio.Data, null) is ".wav" or ".ogg";
    }

    private static UndertaleEmbeddedAudio get_target(UndertaleData data, UndertaleSound sound)
    {
        if (data?.FORM == null || data.Sounds == null || data.EmbeddedAudio == null || sound == null ||
            SoundAudioSource.is_streamed(sound) || sound.GroupID != data.GetBuiltinSoundGroupID() ||
            !data.Sounds.Any(item => ReferenceEquals(item, sound)))
            return null;

        var audio = sound.AudioFile;
        if (audio?.Data == null || audio.Data.Length == 0)
            return null;
        int index = data.EmbeddedAudio.IndexOf(audio);
        if (index < 0)
            return null;
        if (data.Sounds.Any(item => !ReferenceEquals(item, sound) &&
            !SoundAudioSource.is_streamed(item) && item.GroupID == sound.GroupID &&
            (ReferenceEquals(item.AudioFile, audio) || (item.AudioFile == null && item.AudioID == index))))
            return null;
        return audio;
    }

    internal static AudacityEditSession create(UndertaleData data, UndertaleSound sound, string root = null)
    {
        var target = get_target(data, sound);
        string extension = target == null ? null : SoundAudioSource.detect_extension(target.Data, null);
        if (extension is not (".wav" or ".ogg"))
            throw new InvalidOperationException();
        root ??= Path.Combine(Path.GetTempPath(), "MewMewModTool", "Audacity");
        string directory = Path.Combine(root, Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(directory);
        var session = new AudacityEditSession(data, sound, target, directory, extension);
        try
        {
            File.WriteAllBytes(session.InputPath, session.original);
            return session;
        }
        catch
        {
            session.Dispose();
            throw;
        }
    }

    internal bool is_current_resource(UndertaleData data, UndertaleSound sound) =>
        !disposed && data?.FORM != null && ReferenceEquals(data, Data) &&
        ReferenceEquals(sound, Sound) &&
        data.Sounds?.Any(item => ReferenceEquals(item, sound)) == true;

    internal bool matches(UndertaleData data, UndertaleSound sound)
    {
        return is_current_resource(data, sound) &&
            ReferenceEquals(get_target(data, sound), target) &&
            sound.Flags == flags && sound.GroupID == groupId && sound.AudioID == audioId &&
            ReferenceEquals(sound.AudioGroup, audioGroup) && sound.File?.Content == file &&
            sound.Type?.Content == type && target.Data.AsSpan().SequenceEqual(original);
    }

    internal Replacement read_replacement(Func<string, string, WaveStream> openReader,
        string exportPath = null, CancellationToken cancellationToken = default)
    {
        if (disposed)
            throw new ObjectDisposedException(nameof(AudacityEditSession));
        cancellationToken.ThrowIfCancellationRequested();
        exportPath ??= ExportPath;
        using var input = new FileStream(exportPath, FileMode.Open, FileAccess.Read, FileShare.Read);
        if (input.Length <= 0 || input.Length > 128L * 1024 * 1024)
            throw new InvalidDataException();
        byte[] bytes = new byte[(int)input.Length];
        input.ReadExactly(bytes);
        if (SoundAudioSource.detect_extension(bytes, null) != Extension)
            throw new InvalidDataException();

        using WaveStream reader = openReader(exportPath, Extension);
        WaveFormat format = reader.WaveFormat;
        if (format.Channels is < 1 or > 2 || format.SampleRate <= 0 ||
            (Extension == ".wav" && (format.Encoding != WaveFormatEncoding.Pcm || format.BitsPerSample != 16)))
            throw new InvalidDataException();

        ISampleProvider samples = reader.ToSampleProvider();
        float[] buffer = new float[4096 * format.Channels];
        long count = 0;
        int read;
        while ((read = samples.Read(buffer, 0, buffer.Length)) > 0)
        {
            cancellationToken.ThrowIfCancellationRequested();
            for (int i = 0; i < read; i++)
                if (!float.IsFinite(buffer[i]))
                    throw new InvalidDataException();
            count += read;
        }
        if (count == 0 || count % format.Channels != 0)
            throw new InvalidDataException();
        float duration = (float)(count / (double)format.Channels / format.SampleRate);
        return new Replacement(bytes, duration);
    }

    internal ApplyResult apply(UndertaleData data, UndertaleSound sound, Replacement replacement)
    {
        if (!matches(data, sound))
            return ApplyResult.Stale;
        if (replacement == null || replacement.Bytes == null || replacement.Duration <= 0 ||
            !float.IsFinite(replacement.Duration) ||
            SoundAudioSource.detect_extension(replacement.Bytes, null) != Extension)
            throw new InvalidDataException();
        if (replacement.Bytes.AsSpan().SequenceEqual(original))
            return ApplyResult.Unchanged;

        byte[] next = (byte[])replacement.Bytes.Clone();
        byte[] baseline = (byte[])next.Clone();
        byte[] previous = target.Data;
        bool updateLength = data.IsVersionAtLeast(2024, 6);
        var previousLength = sound.AudioLength;
        try
        {
            if (updateLength)
                sound.AudioLength = replacement.Duration;
            target.Data = next;
            original = baseline;
        }
        catch
        {
            target.Data = previous;
            if (updateLength)
                sound.AudioLength = previousLength;
            throw;
        }
        return ApplyResult.Changed;
    }

    internal string reopen_input()
    {
        if (disposed || Busy)
            throw new InvalidOperationException();
        string path = Path.Combine(DirectoryPath, "source_" + Guid.NewGuid().ToString("N") + Extension);
        File.WriteAllBytes(path, original);
        reopenedInputs.Add(path);
        return path;
    }

    public void Dispose()
    {
        if (disposed)
            return;
        disposed = true;
        delete_quiet(InputPath);
        delete_quiet(ExportPath);
        foreach (string path in reopenedInputs)
            delete_quiet(path);
        delete_quiet(DirectoryPath, true);
    }

    private static void delete_quiet(string path, bool directory = false)
    {
        try
        {
            if (directory)
                Directory.Delete(path, false);
            else
                File.Delete(path);
        }
        catch (IOException)
        {
        }
        catch (UnauthorizedAccessException)
        {
        }
    }
}
