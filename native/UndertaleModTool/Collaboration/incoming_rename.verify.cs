using System.Collections.Generic;
using System.IO;
using System.Linq;
using System;
using UndertaleModLib.Decompiler;
using UndertaleModLib.Models;
using UndertaleModLib;

namespace UndertaleModTool.Collaboration
{
    internal static partial class IncomingRename
    {
        internal static string[] VerifyGml(UndertaleData validated, string manifest,
            string? previousManifest, string workspace,
            IReadOnlyDictionary<string, string> incomingGml)
        {
            ArgumentNullException.ThrowIfNull(validated);
            ArgumentNullException.ThrowIfNull(incomingGml);
            var transactions = RenameJournal.Parse(manifest);
            var previous = string.IsNullOrEmpty(previousManifest)
                ? Array.Empty<RenameJournal.Transaction>()
                : RenameJournal.Parse(previousManifest);
            if (previous.Length >= transactions.Length ||
                previous.Where((entry, index) =>
                    !string.Equals(entry.Id, transactions[index].Id,
                        StringComparison.Ordinal)).Any())
                throw new InvalidDataException();

            var indices = transactions.Skip(previous.Length)
                .SelectMany(transaction => transaction.Roots)
                .Select(root => root.CodeIndex).Distinct().ToHashSet();
            var roots = FunctionRename.make_map(validated);
            var resources = GmlResourceInventory.Enumerate(validated);
            var context = new GlobalDecompileContext(validated);
            var sourceIndex = new Mewsrc.SourceIndex(validated);
            var bridge = gml_bridge_enums.Load(workspace);
            var checkedPaths = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            var codeIndices = validated.Code
                .Select((code, index) => (Code: code, Index: index))
                .ToDictionary(entry => entry.Code, entry => entry.Index,
                    ReferenceEqualityComparer.Instance);

            foreach (int rootIndex in indices)
            {
                if (!roots.TryGetValue(rootIndex, out string[]? paths) ||
                    paths.Length == 0)
                    throw new InvalidDataException();
                foreach (string path in paths)
                {
                    if (!incomingGml.TryGetValue(path, out string? incoming) ||
                        !checkedPaths.Add(path))
                        throw new InvalidDataException();
                    var resource = resources.SingleOrDefault(item =>
                        string.Equals(item.RelativePath, path,
                            StringComparison.OrdinalIgnoreCase));
                    if (resource == null)
                        throw new InvalidDataException();
                    UndertaleCode code = resource.Code;
                    var seen = new HashSet<UndertaleCode>(ReferenceEqualityComparer.Instance);
                    while (code.ParentEntry != null)
                    {
                        if (!seen.Add(code))
                            throw new InvalidDataException();
                        code = code.ParentEntry;
                    }
                    if (!codeIndices.TryGetValue(code, out int actualRoot) ||
                        actualRoot != rootIndex)
                        throw new InvalidDataException();
                    string raw = new Underanalyzer.Decompiler.DecompileContext(context, code, validated.ToolInfo.DecompilerSettings).DecompileToString();
                    Mewsrc.require_decompiled(raw, code.Name.Content);
                    string source = Mewsrc.ResolveDecompiled(code.Name.Content, raw, sourceIndex).Source;
                    if (!string.Equals(bridge.ProjectForWorkspace(source), incoming,
                        StringComparison.Ordinal))
                        throw new InvalidDataException();
                }
            }
            if (incomingGml.Keys.Any(path => !checkedPaths.Contains(path)))
                throw new InvalidDataException();
            return checkedPaths.Order(StringComparer.Ordinal).ToArray();
        }
    }
}
