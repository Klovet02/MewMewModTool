using System;
using System.IO;
using System.Text.RegularExpressions;
using System.Threading;

namespace UndertaleModTool;

internal sealed class TempRunFiles : IDisposable
{
    internal const string FileName = "mod_temprun.temp";
    internal static readonly Regex ChapterDirectory = new(
        @"^chapter(?<chapter>\d+)_windows$",
        RegexOptions.IgnoreCase | RegexOptions.CultureInvariant | RegexOptions.Compiled);

    private readonly string root;
    private readonly string chapter;
    private readonly Func<bool> gameRunning;
    private readonly Action<Exception> report;
    private FileStream lease;

    private TempRunFiles(string root, string chapter, FileStream lease,
        Func<bool> gameRunning, Action<Exception> report)
    {
        this.root = root;
        this.chapter = chapter;
        this.lease = lease;
        this.gameRunning = gameRunning;
        this.report = report;
    }

    internal static TempRunFiles Acquire(string root, string chapter, string source,
        Func<bool> gameRunning, Action<Exception> report)
    {
        if (!IsOrdinaryDirectory(root) ||
            (chapter != null && (!IsOrdinaryDirectory(chapter) ||
                !ChapterDirectory.IsMatch(Path.GetFileName(chapter)) ||
                !string.Equals(Path.GetDirectoryName(chapter), root, StringComparison.OrdinalIgnoreCase))) ||
            IsTemporaryName(Path.GetFileName(source)) || gameRunning())
            return null;

        string lockPath = Path.Combine(root, FileName + ".lock");
        if (!IsOrdinaryOrMissingFile(lockPath))
            return null;
        var stream = new FileStream(lockPath, FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.None,
            1, FileOptions.DeleteOnClose);
        var run = new TempRunFiles(root, chapter, stream, gameRunning, report);
        bool acquired = false;
        try
        {
            if (gameRunning())
                return null;
            run.CleanDirectory(root, preserveSnapshot: chapter == null);
            if (chapter != null)
                run.CleanDirectory(chapter, preserveSnapshot: true);
            string snapshotDirectory = chapter ?? root;
            if (gameRunning() || (chapter != null && !TargetsAbsent(root)) ||
                !IsOrdinaryOrMissingFile(Path.Combine(snapshotDirectory, FileName)) ||
                !IsAbsent(Path.Combine(snapshotDirectory, FileName + ".writing")))
                return null;
            acquired = true;
            return run;
        }
        finally
        {
            if (!acquired)
                run.Dispose();
        }
    }

    private static bool IsTemporaryName(string name) =>
        string.Equals(name, FileName, StringComparison.OrdinalIgnoreCase) ||
        string.Equals(name, FileName + ".writing", StringComparison.OrdinalIgnoreCase);

    private static bool IsOrdinaryDirectory(string path) => Directory.Exists(path) &&
        (File.GetAttributes(path) & FileAttributes.ReparsePoint) == 0;

    internal static bool IsOrdinaryOrMissingFile(string path)
    {
        try
        {
            return (File.GetAttributes(path) & (FileAttributes.ReparsePoint | FileAttributes.Directory)) == 0;
        }
        catch (FileNotFoundException)
        {
            return true;
        }
        catch (DirectoryNotFoundException)
        {
            return false;
        }
    }

    private static bool IsAbsent(string path)
    {
        try
        {
            File.GetAttributes(path);
            return false;
        }
        catch (FileNotFoundException)
        {
            return true;
        }
        catch (DirectoryNotFoundException)
        {
            return false;
        }
    }

    private static bool TargetsAbsent(string directory) =>
        IsAbsent(Path.Combine(directory, FileName)) && IsAbsent(Path.Combine(directory, FileName + ".writing"));

    private void CleanDirectory(string directory, bool preserveSnapshot = false)
    {
        try
        {
            if (!IsOrdinaryDirectory(directory) || gameRunning())
                return;
            foreach (string name in preserveSnapshot ? new[] { FileName + ".writing" } : new[] { FileName, FileName + ".writing" })
            {
                string path = Path.Combine(directory, name);
                try
                {
                    if (!gameRunning() && IsOrdinaryOrMissingFile(path))
                        File.Delete(path);
                }
                catch (Exception ex)
                {
                    report(ex);
                }
            }
        }
        catch (Exception ex)
        {
            report(ex);
        }
    }

    internal void Complete(bool processChainExited)
    {
        try
        {
            if (processChainExited && lease != null)
            {
                if (chapter != null)
                    CleanDirectory(chapter, preserveSnapshot: true);
                CleanDirectory(root, preserveSnapshot: chapter == null);
            }
        }
        finally
        {
            Dispose();
        }
    }

    public void Dispose()
    {
        Interlocked.Exchange(ref lease, null)?.Dispose();
    }
}
