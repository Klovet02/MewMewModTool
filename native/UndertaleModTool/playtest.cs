using System;
using System.Diagnostics;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.RegularExpressions;
using System.Runtime.InteropServices;
using System.Threading.Tasks;
using UndertaleModLib;
using UndertaleModLib.Compiler;
using UndertaleModLib.Decompiler;
using UndertaleModLib.Models;

namespace UndertaleModTool;

internal static partial class Playtest
{
    private const string ChapterSelectCodeName = "gml_Object_obj_CHAPTER_SELECT_Create_0";
    private const string NativeWindowsLaunchArgument = "\"-game data.win\" + parameters";
    private const string LoggedWindowsLaunchArgument = "\"-game data.win -debugoutput data.gamelog.txt\" + parameters";
    private const string DebugStringWindowsLaunchArgument = "\"-game data.win -debugoutput data.gamelog.txt -outputdebugstring\" + parameters";
    private const string DebugStringWindowsLaunchStatement = "game_change(\"/chapter\" + chapstring + \"_windows\", \"-game data.win -debugoutput data.gamelog.txt -outputdebugstring\" + parameters);";
    private const string DebugEventOutputOn = "debug_event(\"OutputDebugOn\");";
    private const string TemporaryChapterDataFile = TempRunFiles.FileName;

    private static readonly Regex DeltaruneChapterDirectory = TempRunFiles.ChapterDirectory;

    private static readonly object playtest_gate = new();
    private static readonly Dictionary<Process, (string Launcher, List<Process> Processes)> playtests = new();

    [StructLayout(LayoutKind.Sequential)]
    private struct ProcessBasicInformation
    {
        public IntPtr ExitStatus;
        public IntPtr PebBaseAddress;
        public IntPtr AffinityMask;
        public IntPtr BasePriority;
        public IntPtr UniqueProcessId;
        public IntPtr InheritedFromUniqueProcessId;
    }

    [DllImport("ntdll.dll")]
    private static extern int NtQueryInformationProcess(IntPtr process, int informationClass,
        out ProcessBasicInformation information, int informationLength, out int returnLength);

    internal static bool has_playtests
    {
        get
        {
            lock (playtest_gate)
                return playtests.Count != 0;
        }
    }

    private static void track_replacements(string launcher, List<Process> processes)
    {
        if (launcher == null || !OperatingSystem.IsWindows())
            return;

        HashSet<int> candidates;
        try
        {
            candidates = DebugOutput.GetMatchingProcessIds(launcher);
        }
        catch (Exception ex)
        {
            error_log.Report(nameof(track_replacements) + ": ", ex);
            return;
        }
        candidates.ExceptWith(processes.Select(process => process.Id));
        bool added;
        do
        {
            added = false;
            foreach (int pid in candidates.ToArray())
            {
                Process candidate = null;
                try
                {
                    candidate = Process.GetProcessById(pid);
                    if (candidate.HasExited || NtQueryInformationProcess(candidate.Handle, 0, out var information,
                        Marshal.SizeOf<ProcessBasicInformation>(), out _) != 0)
                        continue;
                    if (!processes.Any(parent => parent.Id == information.InheritedFromUniqueProcessId.ToInt64() &&
                        parent.StartTime <= candidate.StartTime))
                        continue;
                    processes.Add(candidate);
                    candidate = null;
                    candidates.Remove(pid);
                    added = true;
                }
                catch (ArgumentException)
                {
                }
                catch (InvalidOperationException)
                {
                }
                catch (Exception ex)
                {
                    error_log.Report(nameof(track_replacements) + ": ", ex);
                }
                finally
                {
                    candidate?.Dispose();
                }
            }
        }
        while (added && candidates.Count != 0);
    }

    internal static async Task<bool> close_playtests()
    {
        var requested = new HashSet<Process>();
        var timeout = Stopwatch.StartNew();
        while (timeout.Elapsed < TimeSpan.FromSeconds(30))
        {
            lock (playtest_gate)
            {
                if (playtests.Count == 0)
                    return true;

                foreach (var run in playtests.Values)
                {
                    track_replacements(run.Launcher, run.Processes);
                    foreach (Process process in run.Processes)
                    {
                        try
                        {
                            if (process.HasExited || requested.Contains(process))
                                continue;
                            process.Refresh();
                            if (process.CloseMainWindow())
                                requested.Add(process);
                        }
                        catch (InvalidOperationException)
                        {
                        }
                        catch (Exception ex)
                        {
                            error_log.Report(nameof(close_playtests) + ": ", ex, showInOutput: true);
                        }
                    }
                }
            }
            await Task.Delay(100);
        }
        if (!has_playtests)
            return true;
        error_log.Report(nameof(close_playtests) + ": ", new TimeoutException(), showInOutput: true);
        return false;
    }

    internal static bool is_game_running()
    {
        try
        {
            Process[] processes = Process.GetProcessesByName("DELTARUNE");
            try
            {
                return processes.Length != 0;
            }
            finally
            {
                foreach (Process process in processes)
                    process.Dispose();
            }
        }
        catch (Exception ex)
        {
            error_log.Report(nameof(is_game_running) + ": ", ex);
            return true;
        }
    }


    internal static void clean_logs(string dataPath, string gameExePath)
    {
        lock (playtest_gate)
        {
            LogCursor.clean_logs(dataPath, () =>
            {
                if (playtests.Count != 0)
                    return true;

                using var current = Process.GetCurrentProcess();
                Process[] runners = Process.GetProcessesByName(Path.GetFileNameWithoutExtension(gameExePath));
                try
                {
                    if (runners.Length != 0)
                        return true;
                }
                finally
                {
                    foreach (Process runner in runners)
                        runner.Dispose();
                }

                Process[] editors = Process.GetProcessesByName(current.ProcessName);
                try
                {
                    return editors.Any(editor => editor.Id != current.Id);
                }
                finally
                {
                    foreach (Process editor in editors)
                        editor.Dispose();
                }
            });
        }
    }

    internal static (int ProcessId, Task Completion) start_game(ProcessStartInfo startInfo, TempRunFiles temporaryFiles, Func<int, Task, Task> runtimeOutput = null,
        Action runStarted = null, Action runEnded = null)
    {
        Process process = Process.Start(startInfo) ?? throw new InvalidOperationException(temporaryFiles != null
            ? "Process.Start returned null for the DELTARUNE launch." : "Save failed, cannot run.");
        int pid = process.Id;
        if (temporaryFiles != null)
        {
            try
            {
                _ = process.Handle;
                _ = process.StartTime;
            }
            catch (Exception ex)
            {
                error_log.Report(nameof(start_game) + ": ", ex);
            }
        }
        lock (playtest_gate)
            playtests.Add(process, (temporaryFiles != null ? Path.GetFullPath(startInfo.FileName) : null, new List<Process> { process }));
        try
        {
            runStarted?.Invoke();
        }
        catch (Exception ex)
        {
            error_log.Report(nameof(start_game) + ": ", ex);
        }
        var lifetime = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        return (pid, Task.Run(async () =>
        {
            bool exited = false;
            Task output = Task.CompletedTask;
            try
            {
                if (runtimeOutput != null)
                {
                    try
                    {
                        output = runtimeOutput(pid, lifetime.Task) ?? Task.CompletedTask;
                    }
                    catch (Exception ex)
                    {
                        error_log.Report(nameof(start_game) + ": ", ex);
                    }
                }
                try
                {
                    Task process_exit = process.WaitForExitAsync();
                    if (temporaryFiles != null)
                    {
                        while (!process_exit.IsCompleted)
                        {
                            lock (playtest_gate)
                            {
                                var run = playtests[process];
                                track_replacements(run.Launcher, run.Processes);
                            }
                            await Task.WhenAny(process_exit, Task.Delay(100)).ConfigureAwait(false);
                        }
                    }
                    await process_exit.ConfigureAwait(false);
                }
                catch (Exception ex)
                {
                    error_log.Report(nameof(start_game) + ": ", ex);
                }
                if (temporaryFiles != null)
                {
                    var quiet = Stopwatch.StartNew();
                    while (true)
                    {
                        lock (playtest_gate)
                        {
                            var run = playtests[process];
                            track_replacements(run.Launcher, run.Processes);
                        }
                        if (is_game_running())
                            quiet.Restart();
                        else if (quiet.Elapsed >= TimeSpan.FromSeconds(10))
                            break;
                        await Task.Delay(100).ConfigureAwait(false);
                    }
                }
                exited = true;
            }
            catch (Exception ex)
            {
                error_log.Report(nameof(start_game) + ": ", ex);
            }
            finally
            {
                lifetime.TrySetResult();
                try
                {
                    await output.ConfigureAwait(false);
                }
                catch (Exception ex)
                {
                    error_log.Report(nameof(start_game) + ": ", ex);
                }
                try
                {
                    temporaryFiles?.Complete(exited);
                }
                catch (Exception ex)
                {
                    error_log.Report(nameof(start_game) + ": ", ex);
                }
                finally
                {
                    try
                    {
                        lock (playtest_gate)
                        {
                            if (playtests.Remove(process, out var run))
                                foreach (Process tracked in run.Processes)
                                    tracked.Dispose();
                            else
                                process.Dispose();
                        }
                    }
                    finally
                    {
                        try
                        {
                            runEnded?.Invoke();
                        }
                        catch (Exception ex)
                        {
                            error_log.Report(nameof(start_game) + ": ", ex);
                        }
                    }
                }
            }
        }));
    }

    internal static void enable_debug(UndertaleData snapshot)
    {
        UndertaleCode[] candidates = snapshot.Code.Where(code =>
            code?.Name?.Content == TempDebug.InitializerName && code.ParentEntry == null).ToArray();
        if (candidates.Length != 1)
            throw new InvalidDataException(TempDebug.InitializerName);
        UndertaleCode initializer = candidates[0];
        string source = new Underanalyzer.Decompiler.DecompileContext(
            new GlobalDecompileContext(snapshot), initializer,
            snapshot.ToolInfo.DecompilerSettings).DecompileToString();
        var index = new Mewsrc.SourceIndex(snapshot);
        bool authored = index.has_record(TempDebug.InitializerName);
        if (authored)
        {
            var resolved = Mewsrc.ResolveDecompiled(TempDebug.InitializerName, source, index);
            if (resolved.Provenance == "underanalyzer-decompiled")
                throw new InvalidDataException("Could not persist source text for " + TempDebug.InitializerName);
            source = resolved.Source;
        }
        if (!TempDebug.enable(source, out string patched))
            throw new InvalidDataException(TempDebug.InitializerName + ": global.debug");
        if (patched == source)
            return;
        var group = new CompileGroup(snapshot) { MainThreadAction = action => action() };
        group.QueueCodeReplace(initializer, patched, authored);
        CompileResult result = group.Compile();
        if (!result.Successful)
            throw new InvalidOperationException(result.PrintAllErrors(false));
    }

    internal static void patch_chapter_select(string sourcePath, string destinationPath, string chapterNumber)
    {
        if (!Regex.IsMatch(chapterNumber ?? "", @"\A[0-9]+\z", RegexOptions.CultureInvariant))
            throw new InvalidOperationException("Could not identify the selected DELTARUNE chapter.");
        if (string.Equals(Path.GetFullPath(sourcePath), Path.GetFullPath(destinationPath), StringComparison.OrdinalIgnoreCase) ||
            !TempRunFiles.IsOrdinaryOrMissingFile(destinationPath) ||
            !string.Equals(Path.GetFileName(destinationPath), TemporaryChapterDataFile, StringComparison.OrdinalIgnoreCase))
            throw new InvalidOperationException("The temporary Chapter Select could not start.");

        using var input = File.OpenRead(sourcePath);
        using var data = UndertaleIO.Read(input, (warning, important) =>
        {
            if (important)
                throw new InvalidDataException(warning);
        });
        UndertaleCode code = data.Code?.SingleOrDefault(candidate =>
            candidate?.ParentEntry == null && string.Equals(candidate?.Name?.Content, ChapterSelectCodeName, StringComparison.Ordinal));
        if (code == null)
            throw new InvalidOperationException("Chapter Select code entry was not found: " + ChapterSelectCodeName);

        Mewsrc.remember_loaded_records(data);
        Mewsrc.verify_protected_records(data, retain_unmodified_stale: true,
            required_current_roots: new System.Collections.Generic.HashSet<string>(StringComparer.Ordinal) { ChapterSelectCodeName });
        var context = new GlobalDecompileContext(data);
        string source = new Underanalyzer.Decompiler.DecompileContext(
            context, code, data.ToolInfo.DecompilerSettings).DecompileToString() ?? string.Empty;
        var statements = from argument in new[] { NativeWindowsLaunchArgument, LoggedWindowsLaunchArgument, DebugStringWindowsLaunchArgument }
                         from chapter in new[] { "chapstring", "self.chapstring" }
                         from parameters in new[] { "parameters", "self.parameters" }
                         select (Statement: DebugStringWindowsLaunchStatement.Replace(DebugStringWindowsLaunchArgument, argument, StringComparison.Ordinal)
                             .Replace("chapstring", chapter, StringComparison.Ordinal).Replace("parameters", parameters, StringComparison.Ordinal),
                             Chapter: chapter, Parameters: parameters);
        int statementMatches = statements.Sum(entry => CountOccurrences(source, entry.Statement));
        if (statementMatches != 1)
            throw new InvalidOperationException(
                "Expected exactly one Windows Chapter Select game_change statement for temporary chapter handoff, but found " +
                statementMatches + ".");

        string targetedStatement =
            "game_change(\"/chapter\" + chapstring + \"_windows\", \"-game \" + " +
            "(string(chapstring) == \"" + chapterNumber + "\" ? \"" +
            TemporaryChapterDataFile + "\" : \"data.win\") + " +
            "\" -debugoutput data.gamelog.txt -outputdebugstring\" + parameters);";
        var match = statements.Single(entry => source.Contains(entry.Statement, StringComparison.Ordinal));
        targetedStatement = targetedStatement.Replace("chapstring", match.Chapter, StringComparison.Ordinal)
            .Replace("parameters", match.Parameters, StringComparison.Ordinal);
        var index = new Mewsrc.SourceIndex(data);
        bool authored = index.has_record(ChapterSelectCodeName);
        int offset = source.IndexOf(match.Statement, StringComparison.Ordinal);
        int length = match.Statement.Length;
        if (authored)
        {
            var resolved = Mewsrc.ResolveDecompiled(ChapterSelectCodeName, source, index);
            if (resolved.Provenance == "underanalyzer-decompiled")
                throw new InvalidDataException("Could not persist source text for " + ChapterSelectCodeName);
            source = resolved.Source;
            string masked = GmlLexicalText.MaskCommentsAndStrings(source, preserveLineBreaks: true);
            var matches = Regex.Matches(source,
                @"(?<![\w.])game_change\s*\(\s*""/chapter""\s*\+\s*(?<chapter>(?:self\s*\.\s*)?chapstring)\s*\+\s*""_windows""\s*,\s*""-game data\.win(?: -debugoutput data\.gamelog\.txt(?: -outputdebugstring)?)?""\s*\+\s*(?<parameters>(?:self\s*\.\s*)?parameters)\s*\)\s*;",
                RegexOptions.CultureInvariant).Cast<Match>().Where(candidate =>
                    masked.AsSpan(candidate.Index, "game_change".Length).SequenceEqual("game_change".AsSpan())).ToArray();
            if (matches.Length != 1)
                throw new InvalidDataException("Could not persist source text for " + ChapterSelectCodeName);
            offset = matches[0].Index;
            length = matches[0].Length;
            targetedStatement = targetedStatement.Replace(match.Chapter, matches[0].Groups["chapter"].Value, StringComparison.Ordinal)
                .Replace(match.Parameters, matches[0].Groups["parameters"].Value, StringComparison.Ordinal);
        }
        string codeMask = GmlLexicalText.MaskCommentsAndStrings(source, preserveLineBreaks: true);
        bool hasOutputOn = Regex.Matches(source, Regex.Escape(DebugEventOutputOn)).Cast<Match>().Any(candidate =>
            codeMask.AsSpan(candidate.Index, "debug_event".Length).SequenceEqual("debug_event".AsSpan()));
        string replacement = hasOutputOn ? targetedStatement : DebugEventOutputOn + "\n                " + targetedStatement;
        string patched = source.Remove(offset, length).Insert(offset, replacement);

        var group = new CompileGroup(data) { MainThreadAction = action => action() };
        group.QueueCodeReplace(code, patched, authored);
        CompileResult result = group.Compile();
        if (!result.Successful)
            throw new InvalidOperationException(
                "Could not compile temporary Chapter Select for chapter " + chapterNumber +
                ":\n" + result.PrintAllErrors(false));

        string candidatePath = destinationPath + ".writing";
        bool created = false;
        try
        {
            using (var output = new FileStream(candidatePath, FileMode.CreateNew, FileAccess.Write, FileShare.None))
            {
                created = true;
                UndertaleIO.Write(output, data);
                output.Flush(true);
            }
            using (var check = File.OpenRead(candidatePath))
                Mewsrc.verify_serialized_records(check, data, Mewsrc.capture_records(data), retain_unmodified_stale: true);
            verify_chapter_select(candidatePath, chapterNumber);
            File.Move(candidatePath, destinationPath, false);
            created = false;
        }
        finally
        {
            if (created)
            {
                try
                {
                    File.Delete(candidatePath);
                }
                catch (Exception ex)
                {
                    error_log.Report(nameof(patch_chapter_select) + ": ", ex);
                }
            }
        }
    }

    internal static void verify_chapter_select(string path, string chapterNumber)
    {
        using var input = File.OpenRead(path);
        using var verifyData = UndertaleIO.Read(input, (warning, important) =>
        {
            if (important)
                throw new InvalidDataException(warning);
        });
        UndertaleCode verifyCode = verifyData.Code?.SingleOrDefault(candidate =>
            candidate?.ParentEntry == null && string.Equals(candidate?.Name?.Content, ChapterSelectCodeName, StringComparison.Ordinal));
        if (verifyCode == null)
            throw new InvalidOperationException("Temporary Chapter Select verification could not find the patched code entry.");

        var context = new GlobalDecompileContext(verifyData);
        string source = new Underanalyzer.Decompiler.DecompileContext(
            context, verifyCode, verifyData.ToolInfo.DecompilerSettings).DecompileToString() ?? string.Empty;
        string targetedStatement =
            "game_change(\"/chapter\" + chapstring + \"_windows\", \"-game \" + " +
            "(string(chapstring) == \"" + chapterNumber + "\" ? \"" +
            TemporaryChapterDataFile + "\" : \"data.win\") + " +
            "\" -debugoutput data.gamelog.txt -outputdebugstring\" + parameters);";
        var statements = from expression in new[] { targetedStatement, targetedStatement.Replace(
                             "(string(chapstring) == \"" + chapterNumber + "\" ?",
                             "((string(chapstring) == \"" + chapterNumber + "\") ?", StringComparison.Ordinal) }
                         from chapter in new[] { "chapstring", "self.chapstring" }
                         from parameters in new[] { "parameters", "self.parameters" }
                         select expression.Replace("chapstring", chapter, StringComparison.Ordinal)
                             .Replace("parameters", parameters, StringComparison.Ordinal);
        if (statements.Sum(statement => CountOccurrences(source, statement)) != 1 || !source.Contains(DebugEventOutputOn, StringComparison.Ordinal))
            throw new InvalidOperationException("The temporary Chapter Select could not start.");
    }

    private static int CountOccurrences(string text, string value)
    {
        if (string.IsNullOrEmpty(text) || string.IsNullOrEmpty(value))
            return 0;

        int count = 0;
        int offset = 0;
        while ((offset = text.IndexOf(value, offset, StringComparison.Ordinal)) >= 0)
        {
            count++;
            offset += value.Length;
        }
        return count;
    }


    internal static bool find_launcher(string winPath, out string launcherPath, out string rootDirectory, out bool recognizedChapter)
    {
        launcherPath = null;
        rootDirectory = null;
        recognizedChapter = false;

        if (string.IsNullOrWhiteSpace(winPath))
            return false;

        string chapterDirectory;
        try
        {
            chapterDirectory = Path.GetDirectoryName(Path.GetFullPath(winPath));
        }
        catch (Exception ex)
        {
            error_log.Report(nameof(find_launcher) + ": ", ex);
            return false;
        }
        if (string.IsNullOrWhiteSpace(chapterDirectory))
            return false;

        string chapterName = Path.GetFileName(chapterDirectory.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar));
        if (!DeltaruneChapterDirectory.IsMatch(chapterName ?? ""))
            return false;

        recognizedChapter = true;
        try
        {
            rootDirectory = Directory.GetParent(chapterDirectory)?.FullName;
        }
        catch (Exception ex)
        {
            error_log.Report(nameof(find_launcher) + ": ", ex);
            rootDirectory = null;
        }
        if (string.IsNullOrWhiteSpace(rootDirectory))
            return false;

        string candidate = Path.Combine(rootDirectory, "DELTARUNE.exe");
        if (!File.Exists(candidate))
            return false;

        launcherPath = candidate;
        return true;
    }
}
