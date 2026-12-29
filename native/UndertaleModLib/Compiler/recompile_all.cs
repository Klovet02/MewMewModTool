using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using UndertaleModLib;
using UndertaleModLib.Compiler;
using UndertaleModLib.Decompiler;
using UndertaleModLib.Models;
using Underanalyzer.Decompiler;

namespace UndertaleModLib.Compiler;

public static class FullWinRecompile
{
    public static UndertaleData BuildDetached(UndertaleData original, Action<string> progress = null)
    {
        if (original == null)
            throw new ArgumentNullException(nameof(original));
        if (original.UnsupportedBytecodeVersion || original.IsYYC())
            throw new InvalidOperationException("Full WIN GML recompilation is unsupported for this data-file format.");

        progress?.Invoke("Preparing detached WIN snapshot for full GML recompilation...");
        Mewsrc.verify_protected_records(original, retain_unmodified_stale: true);
        UndertaleData snapshot;
        using (var buffer = new MemoryStream())
        {
            UndertaleIO.Write(buffer, original);
            buffer.Position = 0;
            snapshot = UndertaleIO.Read(buffer, (warning, important) =>
            {
                if (important)
                    throw new InvalidDataException(warning);
            });
        }
        try
        {
            if (snapshot.Code == null || snapshot.Code.Count != original.Code.Count)
                throw new InvalidOperationException("Snapshot code entries do not match the loaded WIN.");
            snapshot.ToolInfo.DecompilerSettings = original.ToolInfo.DecompilerSettings;
            snapshot.ToolInfo.InstanceIdPrefix = original.ToolInfo.InstanceIdPrefix;
            snapshot.ToolInfo.SourceFormatting = original.ToolInfo.SourceFormatting;
            if (!Mewsrc.capture_records(original).SequenceEqual(Mewsrc.capture_records(snapshot), StringComparer.Ordinal))
                throw new InvalidOperationException("Could not persist source text for the saved WIN.");
            Mewsrc.remember_loaded_records(snapshot, original);

            var roots = snapshot.Code
                .Where(code => code != null && code.ParentEntry == null)
                .ToArray();

            progress?.Invoke("Decompiling " + roots.Length + " root GML entries...");
            var context = new GlobalDecompileContext(snapshot);
            var index = new Mewsrc.SourceIndex(snapshot);
            var sources = new List<(UndertaleCode Code, string Source, bool Authored)>(roots.Length);
            var historical = new List<UndertaleCode>();
            foreach (UndertaleCode code in roots)
            {
                string source;
                try
                {
                    source = new DecompileContext(context, code,
                        snapshot.ToolInfo.DecompilerSettings).DecompileToString();
                }
                catch (Exception ex)
                {
                    throw new InvalidOperationException(
                        "Could not decompile " + (code.Name?.Content ?? "(unnamed)") +
                        ". No file was saved.", ex);
                }
                if (source.StartsWith("/*\nDECOMPILER FAILED", StringComparison.Ordinal))
                    throw new InvalidOperationException(
                        "Decompiler returned a failure for " + (code.Name?.Content ?? "(unnamed)") +
                        ". No file was saved.");
                bool authored = code.Name?.Content is string name && index.has_record(name);
                if (authored)
                {
                    var resolved = Mewsrc.ResolveDecompiled(code.Name.Content, source, index);
                    if (resolved.Provenance == "underanalyzer-decompiled")
                    {
                        historical.Add(code);
                        authored = false;
                    }
                    else
                        source = resolved.Source;
                }
                sources.Add((code, source, authored));
            }

            progress?.Invoke("Recompiling " + sources.Count + " root GML entries together...");
            var group = new CompileGroup(snapshot);
            foreach (var (code, source, authored) in sources)
                group.QueueCodeReplace(code, source, authored);
            try
            {
                CompileResult result = group.Compile();
                if (!result.Successful)
                    throw new InvalidOperationException(result.PrintAllErrors(false));
            }
            catch (Exception ex)
            {
                string details = ex.ToString();
                string logPath = null;
                try
                {
                    string directory = Path.Combine(
                        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
                        "MewMewModTool", "logs");
                    Directory.CreateDirectory(directory);
                    logPath = Path.Combine(directory,
                        "full-win-recompile-" + DateTime.UtcNow.ToString("yyyyMMdd-HHmmss-fff") +
                        "-" + Guid.NewGuid().ToString("N").Substring(0, 8) + ".txt");
                    File.WriteAllText(logPath, details);
                }
                catch
                {
                    logPath = null;
                }

                string[] diagnostics = (ex.Message ?? string.Empty)
                    .Split(new[] { '\r', '\n' }, StringSplitOptions.RemoveEmptyEntries);
                string first = diagnostics.FirstOrDefault(line =>
                    line.Contains("gml_", StringComparison.OrdinalIgnoreCase) ||
                    line.Contains("error", StringComparison.OrdinalIgnoreCase)) ??
                    diagnostics.FirstOrDefault() ?? ex.GetType().Name;
                if (first.Length > 220)
                    first = first.Substring(0, 220) + "…";
                throw new InvalidOperationException(
                    "Full WIN recompilation failed. The loaded WIN and save destination " +
                    "were not replaced.\n" +
                    diagnostics.Length + " compiler diagnostic lines. First reported problem:\n" +
                    first + "\n" +
                    (logPath == null ? "Could not write a detailed diagnostic log." :
                        "Complete details saved to:\n" + logPath),
                    ex);
            }

            EnsureNamesUnchanged(original.Sprites, snapshot.Sprites, "sprites");
            EnsureNamesUnchanged(original.Sounds, snapshot.Sounds, "sounds");
            EnsureNamesUnchanged(original.Backgrounds, snapshot.Backgrounds, "backgrounds");
            EnsureNamesUnchanged(original.Paths, snapshot.Paths, "paths");
            EnsureNamesUnchanged(original.Shaders, snapshot.Shaders, "shaders");
            EnsureNamesUnchanged(original.Fonts, snapshot.Fonts, "fonts");
            EnsureNamesUnchanged(original.Timelines, snapshot.Timelines, "timelines");
            EnsureNamesUnchanged(original.GameObjects, snapshot.GameObjects, "objects");
            EnsureNamesUnchanged(original.Rooms, snapshot.Rooms, "rooms");
            EnsureNamesUnchanged(original.AudioGroups, snapshot.AudioGroups, "audio groups");
            EnsureNamesUnchanged(original.Extensions, snapshot.Extensions, "extensions");
            EnsureNamesUnchanged(original.AnimationCurves, snapshot.AnimationCurves, "animation curves");
            EnsureNamesUnchanged(original.Sequences, snapshot.Sequences, "sequences");
            EnsureNamesUnchanged(original.ParticleSystems, snapshot.ParticleSystems, "particle systems");
            var rebuiltContext = new GlobalDecompileContext(snapshot);
            var rebuiltIndex = new Mewsrc.SourceIndex(snapshot);
            foreach (var code in historical)
            {
                string raw = new DecompileContext(rebuiltContext, code,
                    snapshot.ToolInfo.DecompilerSettings).DecompileToString();
                if (Mewsrc.ResolveDecompiled(code.Name.Content, raw, rebuiltIndex).Provenance != "underanalyzer-decompiled")
                    throw new InvalidOperationException("Recompilation unexpectedly matched historical source text for " + code.Name.Content);
            }
            Mewsrc.verify_protected_records(snapshot, retain_unmodified_stale: true);
            return snapshot;
        }
        catch
        {
            snapshot.Dispose();
            throw;
        }
    }

    private static void EnsureNamesUnchanged<T>(
        IList<T> before, IList<T> after, string description)
        where T : UndertaleNamedResource
    {
        if (before == null && after == null)
            return;
        if (before == null || after == null || before.Count != after.Count)
            throw new InvalidOperationException(
                "Recompilation unexpectedly changed the number of " + description +
                ". No file was saved.");
        for (int i = 0; i < before.Count; i++)
            if (!string.Equals(before[i]?.Name?.Content, after[i]?.Name?.Content,
                StringComparison.Ordinal))
                throw new InvalidOperationException(
                    "Recompilation changed the ordering of " + description +
                    " near index " + i + ". No file was saved.");
    }
}
