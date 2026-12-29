using System;
using System.Collections.Generic;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Security.Cryptography;
using System.Text.Json;

namespace UndertaleModTool;

internal static class AssetPluckBackup
{
    internal sealed record Identity(string Kind, int Index, string Name, string Sha256);
    internal sealed record Capture(Identity Original, Identity Plucked, string PayloadPath);
    internal sealed record Entry(Identity Original, Identity Plucked, long Length, string PayloadSha256);
    private sealed record Manifest(int Version, string Owner, Entry[] Entries);

    private static string Hash(Stream stream) => Convert.ToHexString(SHA256.HashData(stream));
    private static bool IsHash(string value) => value?.Length == 64 &&
        value.All(c => c is >= '0' and <= '9' or >= 'A' and <= 'F');
    private static bool Valid(Identity value) => value != null &&
        (value.Kind == "sprite" || value.Kind == "object") && value.Index >= 0 &&
        !string.IsNullOrWhiteSpace(value.Name) && IsHash(value.Sha256);
    private static string PayloadName(int index) => "payload/" + index.ToString(System.Globalization.CultureInfo.InvariantCulture);

    private static void Validate(Manifest manifest, string owner)
    {
        if (manifest == null || manifest.Version != 1 || string.IsNullOrWhiteSpace(owner) ||
            !string.Equals(manifest.Owner, owner, StringComparison.Ordinal) ||
            manifest.Entries == null || manifest.Entries.Length == 0)
            throw new InvalidDataException();
        var slots = new HashSet<(string Kind, int Index)>();
        var originalNames = new HashSet<(string Kind, string Name)>();
        var pluckedNames = new HashSet<(string Kind, string Name)>();
        foreach (Entry entry in manifest.Entries)
            if (entry == null || !Valid(entry.Original) || !Valid(entry.Plucked) ||
                entry.Original.Kind != entry.Plucked.Kind || entry.Original.Index != entry.Plucked.Index ||
                entry.Length <= 0 || !IsHash(entry.PayloadSha256) ||
                !slots.Add((entry.Original.Kind, entry.Original.Index)) ||
                !originalNames.Add((entry.Original.Kind, entry.Original.Name)) ||
                !pluckedNames.Add((entry.Plucked.Kind, entry.Plucked.Name)))
                throw new InvalidDataException();
    }

    internal static void Create(string path, string owner, IReadOnlyList<Capture> captures)
    {
        ArgumentNullException.ThrowIfNull(captures);
        var entries = captures.Select(c =>
        {
            using var source = File.OpenRead(c.PayloadPath);
            return new Entry(c.Original, c.Plucked, source.Length, Hash(source));
        }).ToArray();
        var manifest = new Manifest(1, owner, entries);
        Validate(manifest, owner);
        AtomicFileWrite.Write(path, stream =>
        {
            using var archive = new ZipArchive(stream, ZipArchiveMode.Create, leaveOpen: true);
            byte[] metadata = JsonSerializer.SerializeToUtf8Bytes(manifest);
            using (var output = archive.CreateEntry("manifest.json").Open())
                output.Write(metadata);
            using (var output = archive.CreateEntry("manifest.sha256").Open())
                output.Write(SHA256.HashData(metadata));
            for (int i = 0; i < entries.Length; i++)
            {
                using var source = File.OpenRead(captures[i].PayloadPath);
                using var output = archive.CreateEntry(PayloadName(i)).Open();
                source.CopyTo(output);
            }
        }, temporary =>
        {
            using var verified = Open(temporary, owner);
            if (!verified.Entries.SequenceEqual(entries))
                throw new InvalidDataException();
        }, overwrite: false);
    }

    internal static Reader Open(string path, string owner) => new Reader(path, owner);

    internal sealed class Reader : IDisposable
    {
        private readonly FileStream stream;
        private readonly ZipArchive archive;
        private readonly Entry[] entries;
        internal IReadOnlyList<Entry> Entries => Array.AsReadOnly(entries);

        internal Reader(string path, string owner)
        {
            stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read);
            try
            {
                archive = new ZipArchive(stream, ZipArchiveMode.Read, leaveOpen: true);
                var files = new Dictionary<string, ZipArchiveEntry>(StringComparer.Ordinal);
                foreach (var file in archive.Entries)
                    if (!files.TryAdd(file.FullName, file))
                        throw new InvalidDataException();
                if (!files.TryGetValue("manifest.json", out var metadata) ||
                    !files.TryGetValue("manifest.sha256", out var checksum) ||
                    checksum.Length != 32 || metadata.Length > 16 * 1024 * 1024)
                    throw new InvalidDataException();
                byte[] metadataBytes = new byte[checked((int)metadata.Length)];
                byte[] expectedHash = new byte[32];
                using (var input = metadata.Open())
                    input.ReadExactly(metadataBytes);
                using (var input = checksum.Open())
                    input.ReadExactly(expectedHash);
                if (!SHA256.HashData(metadataBytes).SequenceEqual(expectedHash))
                    throw new InvalidDataException();
                Manifest manifest = JsonSerializer.Deserialize<Manifest>(metadataBytes);
                Validate(manifest, owner);
                entries = manifest.Entries;
                if (files.Count != entries.Length + 2)
                    throw new InvalidDataException();
                for (int i = 0; i < entries.Length; i++)
                {
                    if (!files.TryGetValue(PayloadName(i), out var payload) || payload.Length != entries[i].Length)
                        throw new InvalidDataException();
                    using var input = payload.Open();
                    if (!string.Equals(Hash(input), entries[i].PayloadSha256, StringComparison.Ordinal))
                        throw new InvalidDataException();
                }
            }
            catch
            {
                archive?.Dispose();
                stream.Dispose();
                throw;
            }
        }

        internal void VerifyTargets(IEnumerable<Identity> current)
        {
            var slots = new Dictionary<(string Kind, int Index), Identity>();
            var names = new Dictionary<(string Kind, string Name), int>();
            foreach (Identity value in current)
                if (!Valid(value) || !slots.TryAdd((value.Kind, value.Index), value) ||
                    !names.TryAdd((value.Kind, value.Name), value.Index))
                    throw new InvalidDataException();
            foreach (Entry entry in entries)
                if (!slots.TryGetValue((entry.Plucked.Kind, entry.Plucked.Index), out Identity value) ||
                    value != entry.Plucked ||
                    (names.TryGetValue((entry.Original.Kind, entry.Original.Name), out int occupied) &&
                        occupied != entry.Original.Index))
                    throw new InvalidDataException();
        }

        internal void CopyPayload(int index, Stream destination)
        {
            if (index < 0 || index >= entries.Length)
                throw new ArgumentOutOfRangeException(nameof(index));
            using var input = archive.GetEntry(PayloadName(index)).Open();
            input.CopyTo(destination);
        }

        public void Dispose()
        {
            archive.Dispose();
            stream.Dispose();
        }
    }
}
