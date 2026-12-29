using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using UndertaleModLib;
using UndertaleModLib.Compiler;
using UndertaleModLib.Decompiler;
using UndertaleModLib.Models;
using UndertaleModTool;

namespace UndertaleModTool.Collaboration
{
    internal static class ObjectEventExitAll
    {
        internal const string Source = "exit;";
        internal const string Failure =
            "Could not replace event code. No changes were applied.";

        private sealed record Plan(int ObjectIndex, string ObjectName,
            int EventCount, int[] CodeIndices, string[] CodeNames);

        internal static int CountEvents(UndertaleGameObject obj)
        {
            int count = 0;
            if (obj?.Events == null)
                return count;
            foreach (var list in obj.Events)
                if (list != null)
                    foreach (var evt in list)
                        if (evt != null)
                            count++;
            return count;
        }

        internal static async Task<int> ApplyAsync(MainWindow main,
            UndertaleGameObject selected)
        {
            if (main == null || !main.Dispatcher.CheckAccess() ||
                main.Data is not UndertaleData original || selected == null)
                throw new InvalidOperationException(Failure);
            string path = main.FilePath;
            if (string.IsNullOrWhiteSpace(path) || main.Project != null ||
                main.IsSaving || !main.CanSafelySave ||
                WinEditorSafety.has_pending_changes(main))
                throw new InvalidOperationException(Failure);

            int objectIndex = original.GameObjects.IndexOf(selected);
            if (objectIndex < 0)
                throw new InvalidOperationException(Failure);
            Plan plan = PlanFor(original, objectIndex);
            if (plan.EventCount == 0)
                throw new InvalidOperationException("The selected object has no events.");

            UndertaleData? validated = null;
            bool adopted = false;
            try
            {
                bool wasEnabled = main.IsEnabled;
                try
                {
                    main.IsEnabled = false;
                    validated = await Task.Run(() => Prepare(original, plan));
                }
                finally
                {
                    main.IsEnabled = wasEnabled;
                }
                using (var swap = CollaborationValidatedWinSwap.Begin(main,
                    original, validated, true, path, Failure, false))
                {
                    swap.Complete();
                    adopted = true;
                }
                return plan.EventCount;
            }
            finally
            {
                if (!adopted && validated != null &&
                    !ReferenceEquals(main.Data, validated))
                    validated.Dispose();
            }
        }

        private static Plan PlanFor(UndertaleData data, int objectIndex)
        {
            if (data == null || objectIndex < 0 ||
                objectIndex >= data.GameObjects.Count)
                throw new InvalidOperationException(Failure);
            var selected = data.GameObjects[objectIndex];
            string name = selected?.Name?.Content ?? "";
            if (name.Length == 0 || selected?.Events == null)
                throw new InvalidOperationException(Failure);

            var codeIndex = new Dictionary<UndertaleCode, int>(
                ReferenceEqualityComparer.Instance);
            for (int i = 0; i < data.Code.Count; i++)
                if (data.Code[i] != null)
                    codeIndex.Add(data.Code[i], i);
            var chosen = new HashSet<UndertaleCode>(ReferenceEqualityComparer.Instance);
            int events = 0;
            foreach (var list in selected.Events)
            {
                if (list == null)
                    continue;
                foreach (UndertaleGameObject.Event evt in list)
                {
                    if (evt == null || evt.Actions == null || evt.Actions.Count == 0)
                        throw new InvalidOperationException(Failure);
                    events++;
                    foreach (UndertaleGameObject.EventAction action in evt.Actions)
                    {
                        UndertaleCode? code = action?.CodeId;
                        if (code == null || code.ParentEntry != null ||
                            !codeIndex.ContainsKey(code) ||
                            string.IsNullOrWhiteSpace(code.Name?.Content))
                            throw new InvalidOperationException(Failure);
                        chosen.Add(code);
                    }
                }
            }
            if (events == 0 || chosen.Count == 0)
                throw new InvalidOperationException(Failure);

            foreach (var script in data.Scripts)
                if (script?.Code != null && chosen.Contains(script.Code))
                    throw new InvalidOperationException(Failure);
            foreach (var other in data.GameObjects)
            {
                if (other == null || ReferenceEquals(other, selected) ||
                    other.Events == null)
                    continue;
                foreach (var list in other.Events)
                {
                    if (list == null)
                        continue;
                    foreach (var evt in list)
                    {
                        if (evt?.Actions == null)
                            continue;
                        foreach (var action in evt.Actions)
                            if (action?.CodeId != null && chosen.Contains(action.CodeId))
                                throw new InvalidOperationException(Failure);
                    }
                }
            }

            UndertaleCode[] entries = chosen.OrderBy(code => codeIndex[code]).ToArray();
            string[] names = entries.Select(code => code.Name.Content).ToArray();
            if (names.Distinct(StringComparer.Ordinal).Count() != names.Length)
                throw new InvalidOperationException(Failure);
            return new Plan(objectIndex, name, events,
                entries.Select(code => codeIndex[code]).ToArray(), names);
        }

        private static void VerifyStructure(UndertaleData data, Plan expected,
            int codeCount, int objectCount, int scriptCount)
        {
            Plan current = PlanFor(data, expected.ObjectIndex);
            if (data.Code.Count != codeCount ||
                data.GameObjects.Count != objectCount ||
                data.Scripts.Count != scriptCount ||
                current.EventCount != expected.EventCount ||
                !string.Equals(current.ObjectName, expected.ObjectName, StringComparison.Ordinal) ||
                !current.CodeIndices.SequenceEqual(expected.CodeIndices) ||
                !current.CodeNames.SequenceEqual(expected.CodeNames))
                throw new InvalidOperationException(Failure);
        }

        private static UndertaleData Prepare(UndertaleData original, Plan expected)
        {
            string temp = Path.Combine(Path.GetTempPath(),
                "MMMT_ObjectEventExit_" + Guid.NewGuid().ToString("N") + ".win");
            string validatedPath = temp + ".validated";
            int originalCodeCount = original.Code.Count;
            int originalObjectCount = original.GameObjects.Count;
            int originalScriptCount = original.Scripts.Count;
            try
            {
                using (var stream = new FileStream(temp, FileMode.CreateNew,
                    FileAccess.Write, FileShare.None))
                    UndertaleIO.Write(stream, original, _ =>
                    {
                    });

                UndertaleData copy;
                using (var stream = new FileStream(temp, FileMode.Open,
                    FileAccess.Read, FileShare.Read))
                    copy = UndertaleIO.Read(stream, (_, _) =>
                    {
                    });
                using (copy)
                {
                    VerifyStructure(copy, expected, originalCodeCount,
                        originalObjectCount, originalScriptCount);
                    var import = new CodeImportGroup(copy)
                    {
                        AutoCreateAssets = false,
                        PreserveAuthoredSource = false,
                        MainThreadAction = action => action()
                    };
                    foreach (string name in expected.CodeNames)
                        import.QueueReplace(name, Source);
                    CompileResult result = import.Import();
                    if (!result.Successful)
                        throw new InvalidOperationException(result.PrintAllErrors(false));

                    VerifyStructure(copy, expected, originalCodeCount,
                        originalObjectCount, originalScriptCount);
                    var context = new GlobalDecompileContext(copy);
                    foreach (int index in expected.CodeIndices)
                    {
                        UndertaleCode code = copy.Code[index];
                        string codeName = code.Name.Content;
                        string raw = new Underanalyzer.Decompiler.DecompileContext(context, code, copy.ToolInfo.DecompilerSettings).DecompileToString();
                        Mewsrc.store(copy, codeName, raw, Source);
                    }
                    using (var stream = new FileStream(validatedPath, FileMode.CreateNew,
                        FileAccess.Write, FileShare.None))
                        UndertaleIO.Write(stream, copy, _ =>
                        {
                        });
                }

                UndertaleData verified;
                using (var stream = new FileStream(validatedPath, FileMode.Open,
                    FileAccess.Read, FileShare.Read))
                    verified = UndertaleIO.Read(stream, (_, _) =>
                    {
                    });
                try
                {
                    VerifyStructure(verified, expected, originalCodeCount,
                        originalObjectCount, originalScriptCount);
                    var context = new GlobalDecompileContext(verified);
                    var index = new Mewsrc.SourceIndex(verified);
                    foreach (int codeIndex in expected.CodeIndices)
                    {
                        UndertaleCode code = verified.Code[codeIndex];
                        string name = code.Name.Content;
                        string raw = new Underanalyzer.Decompiler.DecompileContext(context, code, verified.ToolInfo.DecompilerSettings).DecompileToString();
                        var actual = Mewsrc.ResolveDecompiled(name, raw, index);
                        if (!string.Equals(actual.Source, Source, StringComparison.Ordinal) ||
                            !actual.Provenance.StartsWith("mewsrc:2", StringComparison.Ordinal))
                            throw new InvalidOperationException(Failure);
                    }
                    return verified;
                }
                catch
                {
                    verified.Dispose();
                    throw;
                }
            }
            finally
            {
                try
                {
                    if (File.Exists(temp))
                        File.Delete(temp);
                }
                catch
                {
                }
                try
                {
                    if (File.Exists(validatedPath))
                        File.Delete(validatedPath);
                }
                catch
                {
                }
            }
        }
    }
}
