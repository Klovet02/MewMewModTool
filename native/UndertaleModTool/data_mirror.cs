using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Threading;

namespace UndertaleModTool;

internal static class data_mirror
{
    internal sealed record Plan(string Source, IReadOnlyList<string> Destinations);

    internal static Plan Capture(string source)
    {
        source = DataFileMirrorRules.clean_path(source);
        if (!string.Equals(Path.GetExtension(source), ".win", StringComparison.OrdinalIgnoreCase))
            return null;
        var destinations = new List<string>();
        if (Settings.Instance.save_win_backup)
            destinations.Add(Path.ChangeExtension(source, null) + "_win");
        var rules = DataFileMirrorRules.clean_list(Settings.Instance.WinMirrorRules);
        var configured = DataFileMirrorRules.FindForSource(rules, source);
        if (configured?.Enabled == true)
        {
            string destination = DataFileMirrorRules.GetDestinationPath(configured);
            if (!string.IsNullOrWhiteSpace(destination) && !DataFileMirrorRules.PathsEqual(source, destination) &&
                !rules.Any(rule => !DataFileMirrorRules.PathsEqual(rule.SourcePath, source) &&
                    (DataFileMirrorRules.PathsEqual(rule.SourcePath, destination) ||
                     DataFileMirrorRules.PathsEqual(DataFileMirrorRules.GetDestinationPath(rule), destination))))
                destinations.Add(destination);
        }
        return destinations.Count > 0 ? new Plan(source, destinations.ToArray()) : null;
    }

    internal static void MirrorSaved(Plan plan, string savedHash)
    {
        if (plan == null || string.IsNullOrWhiteSpace(savedHash))
            return;
        foreach (string destination in plan.Destinations)
        {
            Exception lastError = null;
            for (int attempt = 0; attempt < 8; attempt++)
            {
                try
                {
                    if (DataFileMirrorRules.PathsEqual(plan.Source, destination) ||
                        (File.Exists(destination) && (File.GetAttributes(destination) & FileAttributes.ReparsePoint) != 0))
                        throw new InvalidOperationException("The mirror location must be different from the source data file");
                    using var source = new FileStream(plan.Source, FileMode.Open, FileAccess.Read, FileShare.Read);
                    AtomicFileWrite.Write(destination, stream => source.CopyTo(stream), temporary =>
                    {
                        using var copy = File.OpenRead(temporary);
                        if (!string.Equals(Convert.ToHexStringLower(SHA256.HashData(copy)), savedHash, StringComparison.OrdinalIgnoreCase))
                            throw new InvalidDataException("The saved WIN changed before the mirror was created.");
                    });
                    lastError = null;
                    break;
                }
                catch (Exception error)
                {
                    lastError = error;
                    if (error is not (IOException or UnauthorizedAccessException) || error is InvalidDataException)
                        break;
                    Thread.Sleep(100);
                }
            }
            if (lastError != null)
                error_log.Report("[MMMT] Configured WIN mirror failed: ", lastError, showInOutput: true);
        }
    }
}
