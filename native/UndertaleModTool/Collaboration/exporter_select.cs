using System;
using System.IO;
using System.Linq;
using System.Text.RegularExpressions;

namespace UndertaleModTool.Collaboration
{
    internal static class ExporterSelection
    {
        internal const string DefaultVersion = "3.0.0";
        internal const string Chapter5Exporter = "Chapter 5";
        private const string LegacyChapter5Version = "2.7.1";
        private const string CollaborationPrefix = "Export to Collaboration ";
        private const string PreviewSuffix = " not yet";
        private static readonly Regex ExporterName = new(
            @"^Export to Collaboration v(?<version>\d+\.\d+\.\d+)(?<preview> not yet)?\.csx$",
            RegexOptions.CultureInvariant | RegexOptions.IgnoreCase);

        internal static string Validate(string version)
        {
            bool preview = version?.EndsWith(PreviewSuffix, StringComparison.OrdinalIgnoreCase) == true;
            string identity = preview ? version.Substring(0, version.Length - PreviewSuffix.Length) : version;
            string suffix = preview ? PreviewSuffix : "";
            if (string.Equals(identity, Chapter5Exporter, StringComparison.OrdinalIgnoreCase) ||
                identity == LegacyChapter5Version)
                return Chapter5Exporter + suffix;
            if (!string.IsNullOrWhiteSpace(identity) &&
                Regex.IsMatch(identity, @"^\d+\.\d+\.\d+$", RegexOptions.CultureInvariant) &&
                Version.TryParse(identity, out _))
                return identity + suffix;
            throw new InvalidOperationException(
                "Unsupported Collaboration exporter version: " + (version ?? "(none)"));
        }

        internal static bool IsCompatible(string version, int chapter)
        {
            bool specialized = IsChapter5(Validate(version));
            return chapter >= 0 && (chapter == 5 ? specialized : !specialized);
        }

        internal static string ValidateForChapter(string version, int chapter)
        {
            version = Validate(version);
            if (!IsCompatible(version, chapter))
                throw new InvalidOperationException(
                    "The selected Collaboration exporter is incompatible with the loaded data file: " + version);
            return version;
        }

        private static bool IsPreview(string version) => version.EndsWith(PreviewSuffix, StringComparison.Ordinal);

        private static string BaseIdentity(string version) => IsPreview(version)
            ? version.Substring(0, version.Length - PreviewSuffix.Length) : version;

        private static bool IsChapter5(string version) => BaseIdentity(version) == Chapter5Exporter;

        private static string InstalledIdentity(string path)
        {
            string name = Path.GetFileName(path);
            foreach (string prefix in new[] { CollaborationPrefix })
            {
                if (string.Equals(name, prefix + Chapter5Exporter + ".csx", StringComparison.OrdinalIgnoreCase))
                    return Chapter5Exporter;
                if (string.Equals(name, prefix + Chapter5Exporter + PreviewSuffix + ".csx", StringComparison.OrdinalIgnoreCase))
                    return Chapter5Exporter + PreviewSuffix;
            }
            Match match = ExporterName.Match(name);
            return match.Success && Version.TryParse(match.Groups["version"].Value, out _)
                ? Validate(match.Groups["version"].Value + match.Groups["preview"].Value) : null;
        }

        private static string[] InstalledPaths()
        {
            string baseDir = Program.GetExecutableDirectory();
            string directory = Path.Combine(baseDir, "Scripts", "Technical Scripts");
            if (!Directory.Exists(directory))
                return Array.Empty<string>();
            return Directory.EnumerateFiles(directory, "*.csx", SearchOption.TopDirectoryOnly)
                .Where(path => (string.Equals(Path.GetFileName(path), ScriptName(DefaultVersion), StringComparison.OrdinalIgnoreCase) ||
                    string.Equals(Path.GetFileName(path), ScriptName(Chapter5Exporter), StringComparison.OrdinalIgnoreCase)) &&
                    new FileInfo(path).Length > 0 && (File.GetAttributes(path) & FileAttributes.ReparsePoint) == 0)
                .ToArray();
        }

        internal static string[] InstalledVersions(int? chapter = null)
        {
            return InstalledPaths().Select(InstalledIdentity)
                .Where(version => version != null && (!chapter.HasValue || IsCompatible(version, chapter.Value)))
                .Distinct(StringComparer.Ordinal)
                .OrderBy(IsChapter5)
                .ThenBy(version => IsChapter5(version) ? null : Version.Parse(BaseIdentity(version)))
                .ThenBy(IsPreview)
                .ToArray();
        }

        private static string DefaultInstalledVersion(int? chapter)
        {
            string[] installed = InstalledVersions(chapter);
            return installed.Contains(DefaultVersion, StringComparer.Ordinal)
                ? DefaultVersion
                : installed.FirstOrDefault(version => !IsPreview(version) && !IsChapter5(version)) ??
                    (chapter == 5 ? installed.FirstOrDefault(version => !IsPreview(version)) : null);
        }

        private static string PreferencePath(string root)
        {
            using var process = GitProcess.Create(root);
            process.StartInfo.ArgumentList.Add("rev-parse");
            process.StartInfo.ArgumentList.Add("--absolute-git-dir");
            var result = GitProcess.Run(process, 30000, "Git unavailable.", () => "Git timed out.");
            if (result.Exit != 0 || string.IsNullOrWhiteSpace(result.Output))
                throw new InvalidOperationException(result.Error);
            string dotGit = result.Output.Trim();
            return Path.Combine(dotGit, "mmmt-collaboration", "exporter-version.txt");
        }

        internal static string Read(string root, int? chapter = null)
        {
            try
            {
                string file = PreferencePath(root);
                if (File.Exists(file) && new FileInfo(file).Length <= 32)
                {
                    string value = File.ReadAllText(file).Trim();
                    return Validate(value);
                }
            }
            catch (Exception error)
            {
                error_log.Report(nameof(Read) + ": ", error);
            }
            return DefaultInstalledVersion(chapter);
        }

        internal static void Save(string root, string version)
        {
            version = Validate(version);
            if (!InstalledVersions().Contains(version, StringComparer.Ordinal))
                throw new FileNotFoundException("The selected Collaboration script is not installed.",
                    ScriptName(version));
            string path = PreferencePath(root);
            AtomicFileWrite.WriteText(path, version + Environment.NewLine);
        }

        internal static string ScriptName(string version)
        {
            version = Validate(version);
            return ScriptNameWithPrefix(version, CollaborationPrefix);
        }

        private static string ScriptNameWithPrefix(string version, string prefix) =>
            prefix + (IsChapter5(version) ? version : "v" + version) + ".csx";

        internal static bool UsesCollaborationFormat(string path) =>
            !string.IsNullOrEmpty(path) && Path.GetFileName(path).StartsWith(CollaborationPrefix,
                StringComparison.OrdinalIgnoreCase);

        internal static bool UsesSeparateRoomCode(string path, string version)
        {
            if (!UsesCollaborationFormat(path))
                return false;
            version = Validate(version);
            return IsChapter5(version) || Version.Parse(BaseIdentity(version)).Major >= 3;
        }

        internal static string[] ScriptNames(string version)
        {
            version = Validate(version);
            return new[] { ScriptName(version) };
        }

        internal static string find_installed_path(string version)
        {
            string[] installed = InstalledPaths();
            foreach (string name in ScriptNames(version))
            {
                string path = installed.FirstOrDefault(candidate =>
                    string.Equals(Path.GetFileName(candidate), name, StringComparison.OrdinalIgnoreCase));
                if (path != null)
                    return path;
            }
            return null;
        }
    }
}
