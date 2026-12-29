using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Runtime.CompilerServices;
using UndertaleModLib;
using UndertaleModLib.Compiler;
using UndertaleModLib.Models;

namespace UndertaleModTool;

internal static class after_load
{
    private sealed class global_index
    {
        internal long revision = -1;
        internal int count = -1;
        internal UndertaleVariable[] variables = Array.Empty<UndertaleVariable>();
    }

    private static readonly ConditionalWeakTable<UndertaleData, global_index> globals = new();

    internal static void load(UndertaleData data, string filename, LoaderDialog dialog)
    {
        load_sprpreviews(data, filename, dialog);
        load_itemnames(data, dialog);
        if (Settings.Instance.autocomplete_global_variables)
        {
            try
            {
                load_globalvar(data, dialog);
            }
            catch (Exception ex)
            {
                Debug.WriteLine(ex);
            }
        }
        if (Settings.Instance.load_rooms)
            load_rooms(data, dialog);
    }

    private static void load_rooms(UndertaleData data, LoaderDialog dialog)
    {
        if (data.Rooms == null || data.Rooms.Count == 0)
            return;
        try
        {
            dialog.Dispatcher.Invoke(() => UndertaleCachedImageLoader.Reset());
            NativeRoomTextureReuse.prewarm(data, (processed, total) =>
            {
                dialog.Dispatcher.Invoke(() =>
                {
                    if (!dialog.IsClosed)
                    {
                        dialog.Maximum = total;
                        dialog.ReportProgress("Preparing rooms", processed);
                    }
                });
            });
        }
        catch (Exception ex)
        {
            Debug.WriteLine(ex);
        }
    }

    private static void load_sprpreviews(UndertaleData data, string filename, LoaderDialog dialog)
    {
        var previewWatch = Stopwatch.StartNew();
        try
        {
            sprite_preview.prep_full_cache(data, filename);
            string progressLabel = sprite_preview.has_thumbnail_cache(filename)
                ? "Loading cached sprite previews"
                : "Preparing sprite previews";
            var thumbnails = sprite_preview.prewarm_thumbnails(data, filename, (processed, total) =>
            {
                dialog.Dispatcher.Invoke(() =>
                {
                    if (dialog.IsClosed)
                        return;
                    if (total > 0)
                    {
                        dialog.Maximum = total;
                        dialog.ReportProgress(progressLabel, processed);
                    }
                    else
                        dialog.ReportProgress(progressLabel);
                });
            });
            string cacheSource = thumbnails.MemoryHit ? "memory" : thumbnails.DiskHit ? "disk" : "miss";
            Debug.WriteLine("[MMMT .win warmup] " + thumbnails.Prepared +
                " browser thumbnails ready (" + thumbnails.Failed + " failed, snapshot cache " +
                cacheSource + ") in " + previewWatch.ElapsedMilliseconds + " ms");
            try
            {
                string folder = Path.Combine(Environment.GetFolderPath(
                    Environment.SpecialFolder.LocalApplicationData), "MewMewModTool");
                Directory.CreateDirectory(folder);
                string record = DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss") +
                    "  " + (Path.GetFileName(filename) ?? "(unnamed)") +
                    "  thumbnails=" + thumbnails.Prepared +
                    "  failed=" + thumbnails.Failed +
                    "  cache=" + cacheSource +
                    "  preparation_ms=" + previewWatch.ElapsedMilliseconds + Environment.NewLine;
                File.AppendAllText(Path.Combine(folder, "warmup-timings.log"), record);
            }
            catch
            {
            }
        }
        catch (Exception ex)
        {
            Debug.WriteLine("[MMMT .win warmup] Editor data deferred: " + ex);
        }
    }

    private static void load_itemnames(UndertaleData data, LoaderDialog dialog)
    {
        if (data.Code == null || data.IsYYC() || !GameMakerVersionCompatibility.is_deltarune(data))
            return;

        try
        {
            dialog.Dispatcher.Invoke(() =>
            {
                if (!dialog.IsClosed)
                {
                    dialog.Maximum = null;
                    dialog.ReportProgress("Preparing DELTARUNE item names");
                }
            });
            FeatherSemanticNames.GetGmlSemanticIdTable(data, FeatherSemanticNames.GmlSemanticIdKind.Item);
        }
        catch (Exception ex)
        {
            Debug.WriteLine(ex);
        }
    }

    internal static IReadOnlyList<UndertaleVariable> load_globalvar(UndertaleData data, LoaderDialog dialog = null)
    {
        if (data?.Variables == null || data.UnsupportedBytecodeVersion || data.IsYYC() ||
            !Settings.Instance.autocomplete_global_variables)
            return Array.Empty<UndertaleVariable>();

        var index = globals.GetValue(data, _ => new global_index());
        long revision = data.compilation_revision;
        int count = data.Variables.Count;
        if (index.revision == revision && index.count == count)
            return index.variables;

        if (dialog != null)
        {
            dialog.Dispatcher.Invoke(() =>
            {
                if (!dialog.IsClosed)
                {
                    dialog.Maximum = null;
                    dialog.ReportProgress("Preparing global variables");
                }
            });
        }

        if (data.GeneralInfo?.BytecodeVersion is < 15 && data.Code != null)
        {
            var variables = new HashSet<UndertaleVariable>(ReferenceEqualityComparer.Instance);
            foreach (var code in data.Code)
            {
                if (code == null || code.ParentEntry != null)
                    continue;
                foreach (var instruction in code.Instructions)
                {
                    if (instruction.ValueVariable is UndertaleVariable variable &&
                        (instruction.TypeInst == UndertaleInstruction.InstanceType.Global ||
                         instruction.Kind == UndertaleInstruction.Opcode.PushGlb))
                        variables.Add(variable);
                }
            }
            index.variables = variables.ToArray();
        }
        else
        {
            index.variables = data.Variables
                .Where(variable => variable?.InstanceType == UndertaleInstruction.InstanceType.Global)
                .ToArray();
        }

        index.revision = revision;
        index.count = count;
        return index.variables;
    }
}
