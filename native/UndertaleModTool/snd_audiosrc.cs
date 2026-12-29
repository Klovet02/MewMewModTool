using System;
using System.IO;
using UndertaleModLib;
using UndertaleModLib.Models;
using UndertaleModLib.Util;

namespace UndertaleModTool;

internal sealed class SoundAudioSource
{
    internal byte[] Bytes
    {
        get;
    }
    internal string FilePath
    {
        get;
    }
    internal string Extension
    {
        get;
    }

    private SoundAudioSource(byte[] bytes, string filePath, string extension)
    {
        Bytes = bytes;
        FilePath = filePath;
        Extension = extension;
    }

    internal static string detect_extension(ReadOnlySpan<byte> bytes, string fallbackName)
    {
        if (bytes.Length >= 12 && bytes[..4].SequenceEqual("RIFF"u8) &&
            bytes.Slice(8, 4).SequenceEqual("WAVE"u8))
            return ".wav";
        if (bytes.Length >= 4 && bytes[..4].SequenceEqual("OggS"u8))
            return ".ogg";
        if (bytes.Length >= 3 && bytes[..3].SequenceEqual("ID3"u8))
            return ".mp3";
        string extension = Path.GetExtension(fallbackName ?? "").ToLowerInvariant();
        if (extension == ".mp3" && bytes.Length >= 2 && bytes[0] == 0xff && (bytes[1] & 0xe0) == 0xe0)
            return ".mp3";
        return extension == ".wav" || extension == ".ogg" || extension == ".mp3" ? extension : ".bin";
    }

    internal static NAudio.Wave.WaveStream open_reader(string path, string extension)
    {
        return extension switch
        {
            ".wav" => new NAudio.Wave.WaveFileReader(path),
            ".ogg" => new NAudio.Vorbis.VorbisWaveReader(path),
            ".mp3" => new NAudio.Wave.Mp3FileReader(path),
            _ => throw new NotSupportedException(Path.GetExtension(path))
        };
    }

    internal static SoundAudioSource from_file(string path)
    {
        path = Path.GetFullPath(path);
        using var input = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read);
        Span<byte> header = stackalloc byte[12];
        int count = input.ReadAtLeast(header, header.Length, false);
        return new SoundAudioSource(null, path, detect_extension(header[..count], path));
    }

    internal static SoundAudioSource from_bytes(byte[] bytes, string name)
    {
        if (bytes == null || bytes.Length == 0)
            throw new InvalidDataException(name);
        return new SoundAudioSource(bytes, null, detect_extension(bytes, name));
    }

    internal static bool is_streamed(UndertaleSound sound) =>
        (sound.Flags & (UndertaleSound.AudioEntryFlags.IsEmbedded |
                       UndertaleSound.AudioEntryFlags.IsCompressed)) == 0;

    internal sealed class Request
    {
        private readonly bool streamed;
        private readonly bool grouped;
        private readonly string openedGamePath;
        private readonly string fileName;
        private readonly string fallback;
        private readonly string relativeGroupPath;
        private readonly int audioId;
        private readonly byte[] embeddedBytes;

        internal Request(UndertaleSound sound, UndertaleData data, string openedGamePath)
        {
            ArgumentNullException.ThrowIfNull(sound);
            ArgumentNullException.ThrowIfNull(data);
            this.openedGamePath = openedGamePath;
            streamed = is_streamed(sound);
            fileName = sound.File?.Content;
            fallback = Path.HasExtension(fileName ?? "") ? fileName : sound.Type?.Content;
            int groupId = sound.GroupID;
            audioId = sound.AudioID;
            grouped = !streamed && groupId >= 0 && groupId != data.GetBuiltinSoundGroupID() &&
                (sound.AudioGroup != null || (data.AudioGroups != null && groupId < data.AudioGroups.Count));
            if (grouped)
            {
                relativeGroupPath = sound.AudioGroup?.Path?.Content;
                if (string.IsNullOrWhiteSpace(relativeGroupPath))
                    relativeGroupPath = "audiogroup" + groupId + ".dat";
            }
            else if (!streamed)
            {
                embeddedBytes = sound.AudioFile?.Data;
                if (embeddedBytes == null && data.EmbeddedAudio != null &&
                    audioId >= 0 && audioId < data.EmbeddedAudio.Count)
                    embeddedBytes = data.EmbeddedAudio[audioId]?.Data;
            }
        }

        private string game_folder()
        {
            if (string.IsNullOrWhiteSpace(openedGamePath))
                throw new FileNotFoundException("The opened game path could not be resolved.");
            return Path.GetDirectoryName(Path.GetFullPath(openedGamePath));
        }

        internal SoundAudioSource find()
        {
            if (streamed)
            {
                string name = fileName;
                if (string.IsNullOrWhiteSpace(name))
                    throw new FileNotFoundException("The external sound file path could not be resolved.");
                if (!Path.HasExtension(name))
                    name += ".ogg";
                string path = Paths.JoinVerifyWithinDirectory(game_folder(), name);
                if (!File.Exists(path))
                    throw new FileNotFoundException("The external sound file was not found.", path);
                return from_file(path);
            }

            byte[] bytes = embeddedBytes;
            if (grouped)
            {
                string path = Paths.JoinVerifyWithinDirectory(game_folder(), relativeGroupPath);
                if (!File.Exists(path))
                    throw new FileNotFoundException("Audio group file was not found.", path);
                using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read);
                using var groupData = UndertaleIO.Read(stream, (_, _) =>
                {
                });
                if (audioId < 0 || audioId >= groupData.EmbeddedAudio.Count)
                    throw new IndexOutOfRangeException("The sound's AudioID is outside the loaded audio group.");
                bytes = groupData.EmbeddedAudio[audioId]?.Data;
            }

            if (bytes == null || bytes.Length == 0)
                throw new InvalidOperationException("No audio data could be found for this sound.");
            return new SoundAudioSource(bytes, null, detect_extension(bytes, fallback));
        }
    }

    internal static SoundAudioSource find(UndertaleSound sound, UndertaleData data, string openedGamePath) =>
        new Request(sound, data, openedGamePath).find();

    internal void export(string path)
    {
        if (Bytes != null)
            File.WriteAllBytes(path, Bytes);
        else if (!string.Equals(Path.GetFullPath(FilePath), Path.GetFullPath(path), StringComparison.OrdinalIgnoreCase))
            File.Copy(FilePath, path, true);
    }

    internal string preview_path(string name, out bool temporary)
    {
        temporary = false;
        if (Bytes == null)
            return FilePath;
        string folder = Path.Combine(Path.GetTempPath(), "MewMewModTool", "SoundPreview");
        Directory.CreateDirectory(folder);
        string safeName = System.Text.RegularExpressions.Regex.Replace(name ?? "sound", @"[^A-Za-z0-9_.-]+", "_");
        string path = Path.Combine(folder, safeName + "_" + Guid.NewGuid().ToString("N") + Extension);
        try
        {
            File.WriteAllBytes(path, Bytes);
            temporary = true;
            return path;
        }
        catch
        {
            try
            {
                File.Delete(path);
            }
            catch
            {
            }
            throw;
        }
    }
}
