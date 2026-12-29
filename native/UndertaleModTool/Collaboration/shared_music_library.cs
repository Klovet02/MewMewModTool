using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Text;
using System.Threading.Tasks;

namespace UndertaleModTool.Collaboration
{
    internal static class SharedMusicLibrary
    {
        private static string SharedRoot => Path.Combine(Program.GetExecutableDirectory(), "Music", "Shared");
        internal static bool Available => PrivateConfiguration.PrivateMode && WinTracking.Available;

        internal static string clean_repo(string value)
        {
            if (!Uri.TryCreate(value?.Trim(), UriKind.Absolute, out Uri uri) ||
                uri.Scheme != Uri.UriSchemeHttps || !string.IsNullOrEmpty(uri.UserInfo) ||
                !string.IsNullOrEmpty(uri.Query) || !string.IsNullOrEmpty(uri.Fragment) ||
                value.Any(char.IsControl))
                throw new ArgumentException("Enter an HTTPS Git repository URL without credentials.");
            string url = uri.AbsoluteUri.TrimEnd('/');
            if (uri.Host.Equals("github.com", StringComparison.OrdinalIgnoreCase) &&
                !url.EndsWith(".git", StringComparison.OrdinalIgnoreCase))
                url += ".git";
            return url;
        }

        internal static string Folder(string repository)
        {
            string key = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(
                clean_repo(repository)))).ToLowerInvariant();
            return Path.Combine(SharedRoot, key);
        }

        private static bool SafeDirectory(string directory) =>
            Directory.Exists(directory) && (File.GetAttributes(directory) & FileAttributes.ReparsePoint) == 0;

        internal static string[] Tracks(string repository)
        {
            if (string.IsNullOrWhiteSpace(repository))
                return Array.Empty<string>();
            string root = Folder(repository);
            if (!SafeDirectory(Path.GetDirectoryName(SharedRoot)) || !SafeDirectory(SharedRoot) ||
                !SafeDirectory(root) || !SafeDirectory(Path.Combine(root, ".git")))
                return Array.Empty<string>();
            return MusicPlaylist.order(Directory.EnumerateFiles(root).Where(path =>
                (File.GetAttributes(path) & FileAttributes.ReparsePoint) == 0));
        }

        internal static IEnumerable<string> PlayableTracks()
        {
            if (!Available)
                return Array.Empty<string>();
            try
            {
                return Tracks(Settings.Instance.SharedMusicRepository);
            }
            catch (Exception ex)
            {
                error_log.Report("Shared music playlist: ", ex);
                return Array.Empty<string>();
            }
        }

        internal static string ContributorForTrack(string path)
        {
            if (!Available || string.IsNullOrWhiteSpace(path))
                return null;
            try
            {
                string repository = Settings.Instance.SharedMusicRepository;
                if (string.IsNullOrWhiteSpace(repository))
                    return null;
                string root = Folder(repository);
                if (!string.Equals(Path.GetDirectoryName(Path.GetFullPath(path)), root,
                    StringComparison.OrdinalIgnoreCase) ||
                    !SafeDirectory(Path.GetDirectoryName(SharedRoot)) || !SafeDirectory(SharedRoot) ||
                    !SafeDirectory(root) || !SafeDirectory(Path.Combine(root, ".git")))
                    return null;
                return SharedMusicMetadata.Read(path);
            }
            catch (Exception ex)
            {
                error_log.Report("Shared music contributor: ", ex);
                return null;
            }
        }

        internal static void SyncOnStartup()
        {
            string repository = Settings.Instance.SharedMusicRepository;
            if (!Available || string.IsNullOrWhiteSpace(repository))
                return;
            _ = Task.Run(() =>
            {
                try
                {
                    Sync(repository, false);
                    BackgroundMusic.shared_library_changed();
                }
                catch (Exception ex)
                {
                    error_log.Report("Shared music synchronization: ", ex, showInOutput: true);
                }
            });
        }

        private static void WithRepository(string repository, bool interactive, Action<string> action)
        {
            if (!Available)
                throw new InvalidOperationException("Collaboration is unavailable.");
            repository = clean_repo(repository);
            Directory.CreateDirectory(SharedRoot);
            if (!SafeDirectory(SharedRoot) || !SafeDirectory(Path.GetDirectoryName(SharedRoot)))
                throw new IOException("The shared music folder cannot be a link.");
            using var lease = new FileStream(Path.Combine(SharedRoot, ".sync.lock"),
                FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.None);
            string root = Folder(repository);
            if (!Directory.Exists(root))
                Run(SharedRoot, interactive, "clone", "--no-tags", "--", repository, root);
            if (!SafeDirectory(root) || !SafeDirectory(Path.Combine(root, ".git")))
                throw new IOException("The shared music directory is not a standalone Git repository.");
            string actual = Run(root, false, "rev-parse", "--show-toplevel").Trim();
            if (!string.Equals(Path.GetFullPath(actual), Path.GetFullPath(root), StringComparison.OrdinalIgnoreCase) ||
                !string.Equals(clean_repo(Run(root, false, "remote", "get-url", "origin").Trim()),
                    repository, StringComparison.Ordinal))
                throw new InvalidOperationException("The shared music repository does not match its configuration.");
            action(root);
        }

        internal static void Sync(string repository, bool interactive = true) =>
            WithRepository(repository, interactive, root => Update(root, interactive));

        private static void Update(string root, bool interactive)
        {
            Run(root, interactive, "fetch", "--no-tags", "--prune", "origin");
            string remoteHead = Run(root, interactive, "ls-remote", "--symref", "origin", "HEAD");
            string reference = remoteHead.Split('\n')
                .Select(line => line.TrimEnd('\r'))
                .FirstOrDefault(line => line.StartsWith("ref: refs/heads/", StringComparison.Ordinal) &&
                    line.EndsWith("\tHEAD", StringComparison.Ordinal));
            if (reference == null)
            {
                if (Run(root, false, "for-each-ref", "--format=%(refname)", "refs/remotes/origin").Trim().Length != 0)
                    throw new InvalidOperationException("The music repository has no default branch.");
                return;
            }

            string remoteBranch = reference.Substring("ref: refs/heads/".Length,
                reference.Length - "ref: refs/heads/".Length - "\tHEAD".Length);
            string localBranch = Run(root, false, "symbolic-ref", "--short", "HEAD").Trim();
            bool unborn = Invoke(root, false, "rev-parse", "--verify", "HEAD").Exit != 0;
            if (!string.Equals(remoteBranch, localBranch, StringComparison.Ordinal))
            {
                if (!unborn)
                    throw new InvalidOperationException("The shared music default branch has changed.");
                Run(root, false, "symbolic-ref", "HEAD", "refs/heads/" + remoteBranch);
            }
            Run(root, false, "merge", "--ff-only", "refs/remotes/origin/" + remoteBranch);
        }

        internal static void AddTracks(string repository, string[] files) =>
            WithRepository(repository, true, root =>
            {
                if (files == null || files.Length == 0)
                    return;
                string contributor = SharedMusicMetadata.clean_contrib(
                    Run(root, false, "config", "--get", "user.name").Trim());
                if (contributor == null)
                    throw new InvalidOperationException("Configure a Git user name before adding shared music.");
                var names = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
                foreach (string file in files)
                {
                    var source = new FileInfo(file);
                    if (!source.Exists || !MusicPlaylist.is_supported(file) ||
                        source.Length > 100L * 1024 * 1024 || !names.Add(source.Name) ||
                        File.Exists(Path.Combine(root, source.Name)) || Directory.Exists(Path.Combine(root, source.Name)) ||
                        File.Exists(SharedMusicMetadata.SidecarPath(Path.Combine(root, source.Name))) ||
                        Directory.Exists(SharedMusicMetadata.SidecarPath(Path.Combine(root, source.Name))))
                        throw new IOException("Cannot add track: " + source.Name);
                }
                var created = new List<string>();
                try
                {
                    foreach (string file in files)
                    {
                        string destination = Path.Combine(root, Path.GetFileName(file));
                        using (var source = File.OpenRead(file))
                        using (var target = new FileStream(destination, FileMode.CreateNew, FileAccess.Write))
                        {
                            created.Add(destination);
                            source.CopyTo(target);
                        }
                        string sidecar = SharedMusicMetadata.SidecarPath(destination);
                        using var metadata = new FileStream(sidecar, FileMode.CreateNew, FileAccess.Write);
                        created.Add(sidecar);
                        SharedMusicMetadata.Write(metadata, contributor);
                    }
                }
                catch
                {
                    foreach (string path in created)
                    {
                        try { File.Delete(path); }
                        catch (Exception ex) { error_log.Report("Shared music import rollback: ", ex); }
                    }
                    throw;
                }
            });

        internal static void Push(string repository) =>
            WithRepository(repository, true, root =>
            {
                Update(root, true);
                string[] tracks = Tracks(repository);
                var publishPaths = new List<string>();
                foreach (string track in tracks)
                {
                    publishPaths.Add(Path.GetFileName(track));
                    string sidecar = SharedMusicMetadata.SidecarPath(track);
                    if (!File.Exists(sidecar) && !Directory.Exists(sidecar))
                        continue;
                    if (SharedMusicMetadata.Read(track) == null)
                        throw new InvalidDataException("Invalid contributor metadata: " + Path.GetFileName(sidecar));
                    publishPaths.Add(Path.GetFileName(sidecar));
                }
                string[] names = publishPaths.ToArray();
                string[] staged = Run(root, false, "diff", "--cached", "--name-only", "-z")
                    .Split('\0', StringSplitOptions.RemoveEmptyEntries);
                if (staged.Any(path => !names.Contains(path, StringComparer.Ordinal)))
                    throw new InvalidOperationException("The shared repository contains unrelated staged changes.");
                foreach (string[] batch in names.Chunk(40))
                    Run(root, false, new[] { "add", "--" }.Concat(batch).ToArray());
                var diff = Invoke(root, false, "diff", "--cached", "--quiet");
                if (diff.Exit == 1)
                    Run(root, false, "commit", "-m", "Update shared music");
                else if (diff.Exit != 0)
                    throw new IOException(diff.Error);
                if (Invoke(root, false, "rev-parse", "--verify", "HEAD").Exit != 0)
                    return;
                Run(root, true, "push", "--set-upstream", "origin", "HEAD");
            });

        private static GitProcess.Result Invoke(string root, bool interactive, params string[] args)
        {
            using var process = GitProcess.Create(root);
            if (interactive)
                process.StartInfo.Environment.Remove("GIT_TERMINAL_PROMPT");
            else
                process.StartInfo.Environment["GCM_INTERACTIVE"] = "Never";
            foreach (string option in new[] { "--literal-pathspecs", "-c", "core.quotepath=false", "-c", "core.longpaths=true",
                "-c", "protocol.file.allow=never", "-c", "protocol.ext.allow=never" })
                process.StartInfo.ArgumentList.Add(option);
            foreach (string arg in args)
                process.StartInfo.ArgumentList.Add(arg);
            return GitProcess.Run(process, 300000, "Could not start Git.", () => "Shared music Git operation timed out.");
        }

        private static string Run(string root, bool interactive, params string[] args)
        {
            var result = Invoke(root, interactive, args);
            if (result.Exit != 0)
                throw new IOException(string.IsNullOrWhiteSpace(result.Error) ? result.Output.Trim() : result.Error);
            return result.Output;
        }
    }
}
