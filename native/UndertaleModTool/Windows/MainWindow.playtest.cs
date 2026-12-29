using System;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Windows;
using System.Text;
using System.Threading.Tasks;
using UndertaleModLib;

namespace UndertaleModTool;

public partial class MainWindow
{
    private bool preparing_run;

    private bool can_debug() => Data?.Code != null && !Data.UnsupportedBytecodeVersion &&
        Playtest.find_launcher(FilePath, out _, out _, out _) &&
        Data.Code.Any(code => code?.Name?.Content == TempDebug.InitializerName && code.ParentEntry == null);

    private void can_debug(object sender, RoutedEventArgs e)
    {
        if (ReferenceEquals(sender, e.OriginalSource))
            PlaytestDebugItem.IsEnabled = !preparing_run && !IsSaving && !navigation_pending && !split_busy && can_debug();
    }

    private async void run_debug(object sender, RoutedEventArgs e)
    {
        await prepare_run(true);
    }

    private async Task<bool> run_deltarune(bool enableDebug)
    {
        string winPath = FilePath;
        if (!Playtest.find_launcher(winPath, out string launcherPath, out string rootDirectory, out bool recognizedChapter))
        {
            if (!recognizedChapter)
                return false;
            string failedChapterDirectory = Path.GetDirectoryName(winPath) ?? "";
            string siblingPath = Path.Combine(failedChapterDirectory, "DELTARUNE.exe");
            string expectedRootPath = Path.Combine(rootDirectory ?? "", "DELTARUNE.exe");
            this.ShowError(
                "This .win is inside a DELTARUNE chapter folder, so it must be launched through the Chapter Select executable.\n\n" +
                "Expected root launcher:\n" + expectedRootPath + "\n\n" +
                "The chapter-local executable is intentionally not used:\n" + siblingPath,
                "Cannot find DELTARUNE launcher");
            return true;
        }

        try
        {
            string chapterDirectory = Path.GetDirectoryName(Path.GetFullPath(winPath));
            string chapterSelectPath = Path.Combine(rootDirectory, "data.win");
            if (!File.Exists(chapterSelectPath))
            {
                this.ShowError("The DELTARUNE executable was found, but the Chapter Select data.win was not.\n\nExpected:\n" + chapterSelectPath,
                    "Cannot find Chapter Select");
                return true;
            }
            var chapterMatch = TempRunFiles.ChapterDirectory.Match(Path.GetFileName(chapterDirectory));
            if (!chapterMatch.Success)
                throw new InvalidOperationException("Could not identify the selected DELTARUNE chapter.");
            if (Data == null || Data.UnsupportedBytecodeVersion)
                throw new InvalidOperationException("The currently opened chapter has no supported in-memory data.");

            await run_chapter(Data, winPath, launcherPath, rootDirectory, chapterDirectory,
                chapterMatch.Groups["chapter"].Value, chapterSelectPath, enableDebug);
        }
        catch (Exception ex)
        {
            error_log.Report(nameof(run_deltarune) + ": ", ex, showInOutput: true);
            this.ShowError("Could not prepare or launch DELTARUNE through Chapter Select.\n\n" + ex.Message, "Playtest");
        }
        return true;
    }

    private async Task run_chapter(UndertaleData data, string winPath, string launcherPath,
        string rootDirectory, string chapterDirectory, string chapterNumber, string chapterSelectPath, bool enableDebug)
    {
        var project = Project;
        TempRunFiles temporaryFiles = null;
        try
        {
            temporaryFiles = TempRunFiles.Acquire(rootDirectory, chapterDirectory, winPath,
                Playtest.is_game_running, ex => error_log.Report(nameof(run_chapter) + ": ", ex));
            if (temporaryFiles == null)
            {
                this.ShowError("Save failed, cannot run.", "Playtest");
                return;
            }
            string temporaryChapterPath = Path.Combine(chapterDirectory, TempRunFiles.FileName);
            string temporaryChapterSelect = Path.Combine(rootDirectory, TempRunFiles.FileName);
            string rootLogPath = Path.ChangeExtension(temporaryChapterSelect, ".gamelog.txt");
            string chapterLogPath = Path.Combine(chapterDirectory, "data.gamelog.txt");
            if (!TempRunFiles.IsOrdinaryOrMissingFile(rootLogPath) || !TempRunFiles.IsOrdinaryOrMissingFile(chapterLogPath))
                throw new InvalidOperationException("The temporary Chapter Select could not start.");

            append_message("Preparing temporary chapter from loaded data...");
            if (!await SaveFile(temporaryChapterPath, true, false, temporary_run: true, enable_debug: enableDebug))
                return;
            if (!ReferenceEquals(Data, data) || !ReferenceEquals(Project, project) ||
                !string.Equals(FilePath, winPath, StringComparison.OrdinalIgnoreCase) || IsSaving)
                return;

            IsSaving = true;
            try
            {
                append_message("Preparing temporary Chapter Select...");
                await Task.Run(() => Playtest.patch_chapter_select(chapterSelectPath, temporaryChapterSelect, chapterNumber));
                if (!ReferenceEquals(Data, data) || !ReferenceEquals(Project, project) ||
                    !string.Equals(FilePath, winPath, StringComparison.OrdinalIgnoreCase) || Playtest.is_game_running())
                    return;
                if (!TempRunFiles.IsOrdinaryOrMissingFile(rootLogPath) || !TempRunFiles.IsOrdinaryOrMissingFile(chapterLogPath))
                    throw new InvalidOperationException("The temporary Chapter Select could not start.");
                File.WriteAllText(rootLogPath, string.Empty, new UTF8Encoding(false));
                File.WriteAllText(chapterLogPath, string.Empty, new UTF8Encoding(false));

                var startInfo = new ProcessStartInfo
                {
                    FileName = launcherPath,
                    WorkingDirectory = rootDirectory,
                    UseShellExecute = false
                };
                startInfo.ArgumentList.Add("-game");
                startInfo.ArgumentList.Add(temporaryChapterSelect);
                startInfo.ArgumentList.Add("-debugoutput");
                startInfo.ArgumentList.Add(rootLogPath);
                startInfo.ArgumentList.Add("-outputdebugstring");
                var liveSession = gmlive_mailbox.active_session_info(data);
                Playtest.start_game(startInfo, temporaryFiles, (pid, lifetime) =>
                {
                    append_message("[MewMew] DELTARUNE launched as PID " + pid + "; attaching Windows debugger...");
                    var logTask = LogCursor.start_log(rootLogPath, chapterLogPath, lifetime, text => append_message(text, raw: true));
                    var debugTask = DebugOutput.follow_chain(pid, launcherPath, lifetime, text => append_message(text, raw: true));
                    return liveSession is { } live
                        ? Task.WhenAll(logTask, debugTask, gmlive_mailbox.watch_status(live.Session, live.Directory, lifetime, text => append_message(text)))
                        : Task.WhenAll(logTask, debugTask);
                }, BackgroundMusic.temp_run_started, BackgroundMusic.temp_run_ended);
                temporaryFiles = null;
                append_message("Temporary Chapter Select: " + temporaryChapterSelect);
                append_message("Temporary chapter: " + temporaryChapterPath);
                append_message("Chapter Select log: " + rootLogPath);
                append_message("Chapter log: " + chapterLogPath);
            }
            finally
            {
                IsSaving = false;
            }
        }
        finally
        {
            try
            {
                temporaryFiles?.Complete(true);
            }
            catch (Exception ex)
            {
                error_log.Report(nameof(run_chapter) + ": ", ex);
            }
        }
    }
}
