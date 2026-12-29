using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace UndertaleModTool.Collaboration
{
    internal sealed class baseline_check
    {
        private readonly string root;
        private readonly string manifest;
        private readonly string[] paths;
        private readonly string[] fingerprints;
        private readonly int minimumVersion;
        private readonly Dictionary<string, string> hashes;

        internal baseline_check(string root, IEnumerable<string> paths, IEnumerable<string> fingerprints, int minimumVersion = 14)
        {
            this.root = Path.GetFullPath(root);
            this.minimumVersion = minimumVersion;
            this.paths = paths.Distinct(StringComparer.OrdinalIgnoreCase).ToArray();
            this.fingerprints = fingerprints.Distinct(StringComparer.Ordinal).ToArray();
            if (this.paths.Length == 0 || this.paths.Any(p => !ProjectState.IsReviewablePath(p)))
                throw new InvalidDataException();
            manifest = SafePath(this.root, ".mmmt-bridge/manifest.json");
            if (File.Exists(SafePath(this.root, ".mmmt-bridge/EXPORT_INCOMPLETE.txt")))
                throw new InvalidOperationException("The local Collaboration is marked incomplete.");
            if (!Directory.Exists(SafePath(this.root, ".mmmt-bridge/baseline")))
                throw new InvalidDataException("The local Collaboration baseline directory is missing: " + SafePath(this.root, ".mmmt-bridge/baseline"));
            ReadManifest();
            hashes = this.paths.Select(BaselinePath).Append(manifest).ToDictionary(p => p, Hash, StringComparer.OrdinalIgnoreCase);
        }

        internal void Verify()
        {
            if (File.Exists(SafePath(root, ".mmmt-bridge/EXPORT_INCOMPLETE.txt")) || hashes.Any(pair => Hash(SafePath(root, Path.GetRelativePath(root, pair.Key).Replace('\\', '/'))) != pair.Value))
                throw new InvalidOperationException("Git references, Bridge identity, or the loaded WIN changed during review. Retry.");
        }

        internal void Rebase(ResourceTransaction transaction)
        {
            Verify();
            var json = ReadManifest();
            var stored = (JsonObject)json["ResourceFingerprints"];
            foreach (string key in fingerprints) stored.Remove(key);
            foreach (string relative in paths)
            {
                string current = SafePath(root, relative);
                string target = BaselinePath(relative);
                Replace(target, File.Exists(current) ? File.ReadAllBytes(current) : null, transaction);
            }
            Replace(manifest, System.Text.Encoding.UTF8.GetBytes(json.ToJsonString(new JsonSerializerOptions { WriteIndented = true })), transaction);
        }

        private JsonObject ReadManifest()
        {
            if (!File.Exists(manifest))
                throw new InvalidDataException("The local Collaboration manifest is missing: " + manifest);
            JsonObject json;
            try
            {
                json = JsonNode.Parse(File.ReadAllText(manifest)) as JsonObject;
            }
            catch (JsonException ex)
            {
                throw new InvalidDataException("The local Collaboration manifest contains invalid JSON: " + manifest, ex);
            }
            if (json == null)
                throw new InvalidDataException("The local Collaboration manifest is not a JSON object: " + manifest);
            if (json["Version"] is not JsonValue versionValue || !versionValue.TryGetValue<int>(out int version))
                throw new InvalidDataException("The local Collaboration manifest has no valid version: " + manifest);
            if (version < minimumVersion)
                throw new InvalidDataException("The local Collaboration manifest is version " + version + ", but this review requires version " + minimumVersion + " or newer: " + manifest);
            if (json["ResourceFingerprints"] is not JsonObject)
                throw new InvalidDataException("The local Collaboration manifest has no resource fingerprint metadata: " + manifest);
            return json;
        }

        private string BaselinePath(string path) => SafePath(root, ".mmmt-bridge/baseline/" + path);

        private static void Replace(string path, byte[] bytes, ResourceTransaction transaction)
        {
            byte[] old = File.Exists(path) ? File.ReadAllBytes(path) : null;
            transaction.Record(() => Write(path, old));
            Write(path, bytes);
        }

        private static void Write(string path, byte[] bytes)
        {
            if (bytes == null) { if (File.Exists(path)) File.Delete(path); }
            else AtomicFileWrite.Write(path, stream => stream.Write(bytes));
        }

        internal static string Hash(string path)
        {
            if (Directory.Exists(path)) throw new InvalidDataException(path);
            if (!File.Exists(path)) return null;
            using var input = File.OpenRead(path);
            return Convert.ToHexString(SHA256.HashData(input));
        }

        internal static string SafePath(string root, string relative)
        {
            if (!ProjectState.SafeRelativePath(relative))
                throw new InvalidDataException(relative);
            string fullRoot = Path.GetFullPath(root).TrimEnd(Path.DirectorySeparatorChar);
            string full = Path.GetFullPath(Path.Combine(fullRoot, relative.Replace('/', Path.DirectorySeparatorChar)));
            if (!full.StartsWith(fullRoot + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase))
                throw new InvalidDataException(relative);
            for (string current = full; current != null; current = Path.GetDirectoryName(current))
            {
                try
                {
                    if ((File.GetAttributes(current) & FileAttributes.ReparsePoint) != 0)
                        throw new InvalidDataException(relative);
                }
                catch (FileNotFoundException) { }
                catch (DirectoryNotFoundException) { }
                if (string.Equals(current, fullRoot, StringComparison.OrdinalIgnoreCase)) break;
            }
            return full;
        }
    }
}
