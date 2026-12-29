using System;
using System.Collections;
using System.Collections.Generic;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Runtime.CompilerServices;
using UndertaleModLib.Decompiler;
using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;
using UndertaleModLib.Models;
using UndertaleModLib.Compiler;
using Underanalyzer.Decompiler;
using System.Diagnostics.CodeAnalysis;

namespace UndertaleModLib;

public static class Mewsrc
{
    public sealed class ExportSourceUnavailableException : InvalidOperationException
    {
        internal ExportSourceUnavailableException(string code_name, Exception inner)
            : base("Collaboration export aborted: source cannot be verified for " + code_name + ". " + inner.Message, inner) { }
    }

    public static string decompile_for_export(string code_name, Func<string> decompile)
    {
        try { return decompile(); }
        catch (Exception ex) { throw new ExportSourceUnavailableException(code_name, ex); }
    }

    public sealed record Resolved(string Source, string Provenance, string CodeName);
    public sealed record SourceRecord(string CodeName, string Signature, string Source, int Version);
    private static readonly ConditionalWeakTable<UndertaleData, HashSet<string>> legacy_recovery_failures = new();
    private static readonly ConditionalWeakTable<UndertaleData, SourceProtection> protection = new();

    private sealed record SourceProtection(Dictionary<string, string[]> Records, HashSet<string> Roots,
        Dictionary<string, string> LoadedCode);

    public static string[] capture_records(UndertaleData data)
    {
        return data.Strings == null ? Array.Empty<string>() : data.Strings
            .Select(value => value?.Content)
            .Where(is_source_record)
            .OrderBy(value => value, StringComparer.Ordinal)
            .ToArray();
    }

    private static bool is_source_record(string text) =>
        text != null && (text.StartsWith("mewsrc:1:", StringComparison.Ordinal) ||
            text.StartsWith("mewsrc:2:", StringComparison.Ordinal));

    private static string record_key(string record)
    {
        int end = record.IndexOf(':', "mewsrc:2:".Length);
        return end < 0 ? record : record.Substring("mewsrc:2:".Length, end - "mewsrc:2:".Length);
    }

    private static Dictionary<string, string[]> group_records(IEnumerable<string> records) =>
        records.GroupBy(record_key, StringComparer.Ordinal).ToDictionary(group => group.Key,
            group => group.OrderBy(value => value, StringComparer.Ordinal).ToArray(), StringComparer.Ordinal);

    private static void track_written(UndertaleData data, string code_name, string[] records,
        ResourceTransaction transaction)
    {
        string key = Convert.ToBase64String(Encoding.UTF8.GetBytes(code_name));
        SourceProtection state = protection.GetValue(data, _ => new SourceProtection(
            new Dictionary<string, string[]>(StringComparer.Ordinal), new HashSet<string>(StringComparer.Ordinal),
            new Dictionary<string, string>(StringComparer.Ordinal)));
        bool had_record = state.Records.TryGetValue(key, out string[] original);
        bool had_root = state.Roots.Contains(code_name);
        bool had_loaded = state.LoadedCode.TryGetValue(code_name, out string loaded);
        transaction?.Record(() =>
        {
            if (had_record)
                state.Records[key] = original;
            else
                state.Records.Remove(key);
            if (!had_root)
                state.Roots.Remove(code_name);
            if (had_loaded)
                state.LoadedCode[code_name] = loaded;
        });
        state.LoadedCode.Remove(code_name);
        state.Records[key] = records.OrderBy(value => value, StringComparer.Ordinal).ToArray();
        if (data.Code != null && data.Code.Any(code => code != null && code.ParentEntry == null &&
            string.Equals(code.Name?.Content, code_name, StringComparison.Ordinal)))
            state.Roots.Add(code_name);
    }

    public static void remember_loaded_records(UndertaleData data, UndertaleData original = null)
    {
        if (data == null)
            return;

        if (original != null)
        {
            verify_protected_records(original, retain_unmodified_stale: true);
            if (!capture_records(original).SequenceEqual(capture_records(data), StringComparer.Ordinal))
                throw new InvalidDataException("Could not persist source text for the saved WIN.");
            if (protection.TryGetValue(original, out SourceProtection baseline))
            {
                protection.Remove(data);
                protection.Add(data, new SourceProtection(
                    new Dictionary<string, string[]>(baseline.Records, StringComparer.Ordinal),
                    new HashSet<string>(baseline.Roots, StringComparer.Ordinal),
                    new Dictionary<string, string>(baseline.LoadedCode, StringComparer.Ordinal)));
                verify_protected_records(data, retain_unmodified_stale: true);
                return;
            }
            verify_protected_records(data);
        }

        var keys = group_records(capture_records(data));
        var roots = new HashSet<string>(StringComparer.Ordinal);
        var loaded = new Dictionary<string, string>(StringComparer.Ordinal);
        if (data.Code != null)
        {
            foreach (UndertaleCode code in data.Code)
            {
                if (code == null || code.ParentEntry != null || code.Name?.Content is not string name ||
                    !keys.TryGetValue(Convert.ToBase64String(Encoding.UTF8.GetBytes(name)), out string[] records))
                    continue;
                if (!roots.Add(name))
                {
                    loaded.Remove(name);
                    continue;
                }
                if (records.Length == 1 && TryDecodeEmbeddedSourceRecord(records[0], out SourceRecord record) &&
                    record.Signature.Length == 64 && record.Signature.All(Uri.IsHexDigit))
                    loaded[name] = code_fingerprint(data, code);
            }
        }

        protection.Remove(data);
        protection.Add(data, new SourceProtection(keys, roots, loaded));
    }

    private static string code_fingerprint(UndertaleData data, UndertaleCode code)
    {
        using var stream = new MemoryStream();
        using var writer = new BinaryWriter(stream, Encoding.UTF8, true);
        void write_entry(UndertaleCode entry)
        {
            writer.Write(entry.Name?.Content ?? string.Empty);
            writer.Write(entry.Length);
            writer.Write(entry.Offset);
            writer.Write(entry.LocalsCount);
            writer.Write(entry.ArgumentsCount);
            writer.Write(entry.WeirdLocalFlag);
            var locals = data.CodeLocals?.For(entry);
            writer.Write(locals == null ? -1L : (long)locals.Locals.Count);
            if (locals != null)
                foreach (var local in locals.Locals)
                {
                    writer.Write(local.Index);
                    writer.Write(local.Name?.Content ?? string.Empty);
                }
        }
        writer.Write(data.GeneralInfo?.BytecodeVersion ?? 0);
        write_entry(code);
        writer.Write(code.ChildEntries.Count);
        foreach (var child in code.ChildEntries)
            write_entry(child);
        writer.Write(code.Instructions.Count);
        foreach (var instruction in code.Instructions)
        {
            writer.Write((byte)instruction.Kind);
            writer.Write(instruction.JumpOffset);
            if (instruction.ValueVariable is UndertaleVariable variable)
            {
                writer.Write((byte)1);
                writer.Write(variable.Name?.Content ?? string.Empty);
                writer.Write((short)variable.InstanceType);
                writer.Write(variable.VarID);
                writer.Write((byte)instruction.ReferenceType);
            }
            else if (instruction.ValueFunction is UndertaleFunction function)
            {
                writer.Write((byte)2);
                writer.Write(function.Name?.Content ?? string.Empty);
                writer.Write((byte)instruction.ReferenceType);
            }
            else if (instruction.ValueString is { } value)
            {
                writer.Write((byte)3);
                writer.Write(value.Resource?.Content ?? string.Empty);
            }
            else
            {
                writer.Write((byte)0);
                switch (UndertaleInstruction.GetInstructionType(instruction.Kind))
                {
                    case UndertaleInstruction.InstructionType.PushInstruction:
                        if (instruction.Type1 == UndertaleInstruction.DataType.Double)
                            writer.Write(BitConverter.DoubleToInt64Bits(instruction.ValueDouble));
                        else if (instruction.Type1 == UndertaleInstruction.DataType.Int64)
                            writer.Write(instruction.ValueLong);
                        else if (instruction.Type1 == UndertaleInstruction.DataType.Int32 ||
                            instruction.Type1 == UndertaleInstruction.DataType.Variable)
                            writer.Write(instruction.ValueInt);
                        break;
                    case UndertaleInstruction.InstructionType.BreakInstruction:
                        if (instruction.Type1 == UndertaleInstruction.DataType.Int32)
                            writer.Write(instruction.IntArgument);
                        break;
                    case UndertaleInstruction.InstructionType.CallInstruction:
                        writer.Write(instruction.ValueInt);
                        break;
                    case UndertaleInstruction.InstructionType.PopInstruction:
                        if (instruction.Type1 != UndertaleInstruction.DataType.Int16)
                            writer.Write(instruction.ValueInt);
                        break;
                }
            }
        }
        writer.Flush();
        return Convert.ToHexStringLower(SHA256.HashData(stream.GetBuffer().AsSpan(0, (int)stream.Length)));
    }

    private static string display_key(string key)
    {
        try
        {
            return Encoding.UTF8.GetString(Convert.FromBase64String(key));
        }
        catch (FormatException)
        {
            return key.Length <= 128 ? key : key.Substring(0, 128);
        }
    }

    public static void verify_protected_records(UndertaleData data, bool retain_unmodified_stale = false,
        ISet<string> required_current_roots = null, ISet<string> current_roots = null)
    {
        verify_legacy_recovery(data);
        string[] records = capture_records(data);
        var keys = group_records(records);
        if (protection.TryGetValue(data, out SourceProtection previous))
        {
            foreach (var item in previous.Records)
                if (!keys.TryGetValue(item.Key, out string[] current) ||
                    !item.Value.SequenceEqual(current, StringComparer.Ordinal))
                    throw new InvalidOperationException("Could not persist source text for " + display_key(item.Key));

            var roots = data.Code == null
                ? new HashSet<string>(StringComparer.Ordinal)
                : data.Code.Where(code => code != null && code.ParentEntry == null)
                    .Select(code => code.Name?.Content).ToHashSet(StringComparer.Ordinal);
            foreach (string name in previous.Roots)
                if (!roots.Contains(name))
                    throw new InvalidOperationException("Could not persist source text for " + name);
        }

        if (records.Length == 0 || data.Code == null)
            return;

        var index = new SourceIndex(data);
        var protected_roots = data.Code.Where(code => code != null && code.ParentEntry == null &&
            code.Name?.Content is string name && index.has_record(name)).ToArray();
        if (protected_roots.Length == 0)
            return;

        var names = new HashSet<string>(StringComparer.Ordinal);
        var context = new GlobalDecompileContext(data);
        foreach (UndertaleCode code in protected_roots)
        {
            string name = code.Name.Content;
            if (!names.Add(name))
                throw new InvalidOperationException("Could not persist source text for " + name);

            string raw = new Underanalyzer.Decompiler.DecompileContext(context, code,
                data.ToolInfo.DecompilerSettings).DecompileToString();
            require_decompiled(raw, name);
            bool current = ResolveDecompiled(name, raw, index).Provenance != "underanalyzer-decompiled";
            if (current)
                current_roots?.Add(name);
            if (!current &&
                (!retain_unmodified_stale || required_current_roots?.Contains(name) == true || previous == null ||
                    !previous.LoadedCode.TryGetValue(name, out string loaded) ||
                    !string.Equals(loaded, code_fingerprint(data, code), StringComparison.Ordinal)))
                throw new InvalidOperationException("Could not persist source text for " + name);
        }
    }

    public static void verify_serialized_records(Stream stream, UndertaleData expected, string[] records,
        bool retain_unmodified_stale = false, bool expected_verified = false)
    {
        if (records.Length == 0)
            return;

        var reader = new UndertaleReader(stream, (warning, important) =>
        {
            if (important)
                throw new InvalidDataException(warning);
        }) { skip_media = true };
        using UndertaleData reopened = reader.ReadUndertaleData();
        reader.ThrowIfUnreadObjects();
        if (!records.SequenceEqual(capture_records(reopened), StringComparer.Ordinal))
            throw new InvalidDataException("Could not persist source text for the saved WIN.");

        var index = new SourceIndex(expected);
        if (expected.Code != null)
        {
            var saved_roots = reopened.Code == null
                ? new HashSet<string>(StringComparer.Ordinal)
                : reopened.Code.Where(code => code != null && code.ParentEntry == null)
                    .Select(code => code.Name?.Content).ToHashSet(StringComparer.Ordinal);
            foreach (UndertaleCode code in expected.Code)
                if (code != null && code.ParentEntry == null && code.Name?.Content is string name &&
                    index.has_record(name) && !saved_roots.Contains(name))
                    throw new InvalidDataException("Could not persist source text for " + name);
        }

        reopened.ToolInfo.DecompilerSettings = expected.ToolInfo.DecompilerSettings;
        reopened.ToolInfo.InstanceIdPrefix = expected.ToolInfo.InstanceIdPrefix;
        reopened.ToolInfo.SourceFormatting = expected.ToolInfo.SourceFormatting;
        if (retain_unmodified_stale && protection.TryGetValue(expected, out SourceProtection baseline))
        {
            if (!expected_verified)
                verify_protected_records(expected, retain_unmodified_stale: true);
            protection.Add(reopened, baseline);
        }
        verify_protected_records(reopened, retain_unmodified_stale);
    }

    public sealed class SourceIndex
    {
        private readonly Dictionary<string, List<(string Signature, string Record, int PayloadOffset, int Version)>> records =
            new(StringComparer.Ordinal);

        internal UndertaleData Data { get; }
        private (Dictionary<string, string> Types, Dictionary<string, int> Ids)? resource_lookup;

        public SourceIndex(UndertaleData data, string code_name = null)
        {
            Data = data;
            if (data?.Strings == null)
                return;
            string wanted = code_name == null ? null : Convert.ToBase64String(Encoding.UTF8.GetBytes(code_name));
            foreach (UndertaleString value in data.Strings)
            {
                string text = value?.Content;
                string prefix;
                int version;
                if (!string.IsNullOrEmpty(text) &&
                    text.StartsWith("mewsrc:2:", StringComparison.Ordinal))
                {
                    prefix = "mewsrc:2:";
                    version = 2;
                }
                else if (!string.IsNullOrEmpty(text) &&
                         text.StartsWith("mewsrc:1:", StringComparison.Ordinal))
                {
                    prefix = "mewsrc:1:";
                    version = 1;
                }
                else
                {
                    continue;
                }

                int nameEnd = text.IndexOf(':', prefix.Length);
                if (nameEnd <= prefix.Length)
                    continue;
                if (wanted != null && !text.AsSpan(prefix.Length, nameEnd - prefix.Length).Equals(wanted, StringComparison.Ordinal))
                    continue;
                int signatureEnd = text.IndexOf(':', nameEnd + 1);
                string encodedName = wanted ?? text.Substring(prefix.Length, nameEnd - prefix.Length);
                if (!records.TryGetValue(encodedName, out var values))
                {
                    values = new List<(string Signature, string Record, int PayloadOffset, int Version)>();
                    records.Add(encodedName, values);
                }
                if (signatureEnd <= nameEnd + 1)
                    continue;
                values.Add((text.Substring(nameEnd + 1, signatureEnd - nameEnd - 1),
                    text, signatureEnd + 1, version));
            }
        }

        public bool has_record(string code_name)
        {
            return records.ContainsKey(Convert.ToBase64String(Encoding.UTF8.GetBytes(code_name)));
        }

        public string restore_names(string code_name, string prior, string raw)
        {
            if (Data == null || string.IsNullOrEmpty(code_name) || has_record(code_name) ||
                string.IsNullOrEmpty(prior) || string.IsNullOrEmpty(raw) || prior == raw ||
                prior.Contains("@\"", StringComparison.Ordinal) || raw.Contains("@\"", StringComparison.Ordinal) ||
                prior.Contains("@'", StringComparison.Ordinal) || raw.Contains("@'", StringComparison.Ordinal) ||
                prior.Contains("$\"", StringComparison.Ordinal) || raw.Contains("$\"", StringComparison.Ordinal) ||
                prior.Contains("$'", StringComparison.Ordinal) || raw.Contains("$'", StringComparison.Ordinal))
                return raw;

            var resources = resource_lookup ??= build_resource_lookup(Data);
            var left = TokenizeColorSource(Data, resources, prior, strictStructure: true);
            var right = TokenizeColorSource(Data, resources, raw, strictStructure: true);
            var replacements = new List<(int Offset, int Length, string Name)>();

            IEnumerable<(List<ColorSourceToken> Left, List<ColorSourceToken> Right)> matches;
            if (left.Count == right.Count &&
                left.Select(token => token.CanonicalText).SequenceEqual(right.Select(token => token.CanonicalText), StringComparer.Ordinal))
            {
                matches = new[] { (left, right) };
            }
            else
            {
                Dictionary<string, List<List<ColorSourceToken>>> line_tokens(string source, List<ColorSourceToken> tokens)
                {
                    var lines = new List<List<ColorSourceToken>>();
                    int newline = source.IndexOf('\n');
                    List<ColorSourceToken> line = null;
                    foreach (var token in tokens)
                    {
                        while (newline >= 0 && newline < token.Offset)
                        {
                            newline = source.IndexOf('\n', newline + 1);
                            line = null;
                        }
                        if (line == null)
                        {
                            line = new List<ColorSourceToken>();
                            lines.Add(line);
                        }
                        line.Add(token);
                    }
                    return lines.GroupBy(items => string.Concat(items.Select(token =>
                        token.CanonicalText.Length.ToString(System.Globalization.CultureInfo.InvariantCulture) + ":" + token.CanonicalText)),
                        StringComparer.Ordinal).ToDictionary(group => group.Key, group => group.ToList(), StringComparer.Ordinal);
                }

                var previous = line_tokens(prior, left);
                var current = line_tokens(raw, right);
                matches = previous.Where(pair => pair.Value.Count == 1 &&
                    current.TryGetValue(pair.Key, out var lines) && lines.Count == 1)
                    .Select(pair => (pair.Value[0], current[pair.Key][0]));
            }

            foreach (var match in matches)
            {
                if (match.Left.Count != match.Right.Count)
                    continue;
                bool compatible = true;
                for (int i = 0; i < match.Left.Count; i++)
                {
                    var a = match.Left[i];
                    var b = match.Right[i];
                    if (a.LiteralText == b.LiteralText)
                        continue;
                    if (!IsEquivalentLiteral(a.LiteralText, a.CanonicalText,
                        a.IsColorSpelling || a.IsBuiltinConstantSpelling || a.IsResourceSpelling, a.IsNumericSpelling,
                        b.LiteralText, b.CanonicalText,
                        b.IsColorSpelling || b.IsBuiltinConstantSpelling || b.IsResourceSpelling, b.IsNumericSpelling))
                    {
                        compatible = false;
                        break;
                    }
                }
                if (!compatible)
                    continue;
                for (int i = 0; i < match.Left.Count; i++)
                {
                    var a = match.Left[i];
                    var b = match.Right[i];
                    if (a.IsResourceSpelling && b.IsNumericSpelling &&
                        string.Equals(a.CanonicalText, b.CanonicalText, StringComparison.Ordinal) &&
                        resources.Types.TryGetValue(a.LiteralText, out string type) && type != "Asset.GMScript")
                        replacements.Add((b.Offset, b.Length, a.LiteralText));
                }
            }
            if (replacements.Count == 0)
                return raw;
            var result = new StringBuilder(raw);
            foreach (var replacement in replacements.OrderByDescending(item => item.Offset))
                result.Remove(replacement.Offset, replacement.Length).Insert(replacement.Offset, replacement.Name);
            string restored = result.ToString();
            return HasEquivalentStoredPresentation(Data, resources, restored, raw) ? restored : raw;
        }

        internal IEnumerable<(string Signature, string Payload, int Version)> Records(string encodedName) =>
            records.TryGetValue(encodedName, out var values)
                ? values.Select(value => (value.Signature, value.Record.Substring(value.PayloadOffset), value.Version))
                : Enumerable.Empty<(string Signature, string Payload, int Version)>();

        internal IEnumerable<(string Payload, int Version)> Matching(
            string encodedName, string legacySignature, string canonicalSignature)
        {
            if (!records.TryGetValue(encodedName, out var values))
                yield break;
            foreach (var value in values)
            {
                string expected = value.Version >= 2
                    ? canonicalSignature : legacySignature;
                if (expected.Equals(value.Signature, StringComparison.OrdinalIgnoreCase) ||
                    (value.Version == 1 && canonicalSignature.Equals(value.Signature, StringComparison.OrdinalIgnoreCase)))
                    yield return (value.Record.Substring(value.PayloadOffset), value.Version);
            }
        }
    }

    private sealed class CompatibleDecompileSettings(IDecompileSettings original,
        bool remove_braces, bool infer_for_loops) : IDecompileSettings
    {
        public string IndentString => original.IndentString;
        public bool InferForLoopsFromWhilePatterns => infer_for_loops;
        public bool UseSemicolon => original.UseSemicolon;
        public bool UseCSSColors => original.UseCSSColors;
        public bool PrintWarnings => original.PrintWarnings;
        public bool MacroDeclarationsAtTop => original.MacroDeclarationsAtTop;
        public bool EmptyLineAfterBlockLocals => original.EmptyLineAfterBlockLocals;
        public bool EmptyLineAroundEnums => original.EmptyLineAroundEnums;
        public bool EmptyLineAroundBranchStatements => original.EmptyLineAroundBranchStatements;
        public bool EmptyLineBeforeSwitchCases => original.EmptyLineBeforeSwitchCases;
        public bool EmptyLineAfterSwitchCases => original.EmptyLineAfterSwitchCases;
        public bool EmptyLineAroundFunctionDeclarations => original.EmptyLineAroundFunctionDeclarations;
        public bool EmptyLineAroundStaticInitialization => original.EmptyLineAroundStaticInitialization;
        public bool OpenBlockBraceOnSameLine => original.OpenBlockBraceOnSameLine;
        public bool RemoveSingleLineBlockBraces => remove_braces;
        public bool CleanupTry => original.CleanupTry;
        public bool CleanupElseToContinue => original.CleanupElseToContinue;
        public bool CleanupDefaultArgumentValues => original.CleanupDefaultArgumentValues;
        public bool CleanupBuiltinArrayVariables => original.CleanupBuiltinArrayVariables;
        public bool CleanupLocalVarDeclarations => original.CleanupLocalVarDeclarations;
        public bool CleanupTemplateStrings => original.CleanupTemplateStrings;
        public bool CreateEnumDeclarations => original.CreateEnumDeclarations;
        public string UnknownEnumName => original.UnknownEnumName;
        public string UnknownEnumValuePattern => original.UnknownEnumValuePattern;
        public string UnknownArgumentNamePattern => original.UnknownArgumentNamePattern;
        public bool AllowLeftoverDataOnStack => original.AllowLeftoverDataOnStack;
        public bool TryGetPredefinedDouble(double value, [MaybeNullWhen(false)] out string result, out bool isResultMultiPart) =>
            original.TryGetPredefinedDouble(value, out result, out isResultMultiPart);
    }

    private static IEnumerable<IDecompileSettings> compatible_decompile_settings(IDecompileSettings settings)
    {
        bool braces = settings.RemoveSingleLineBlockBraces;
        bool loops = settings.InferForLoopsFromWhilePatterns;
        yield return new CompatibleDecompileSettings(settings, !braces, loops);
        yield return new CompatibleDecompileSettings(settings, braces, !loops);
        yield return new CompatibleDecompileSettings(settings, !braces, !loops);
    }

    private static IEnumerable<string> compatible_decompiled_sources(
        string root_name, string raw, SourceIndex index)
    {
        UndertaleData data = index.Data;
        if (data?.Code == null || !index.has_record(root_name))
            yield break;
        var roots = data.Code.Where(code => code != null && code.ParentEntry == null &&
            string.Equals(code.Name?.Content, root_name, StringComparison.Ordinal)).Take(2).ToArray();
        if (roots.Length != 1)
            yield break;
        var settings = data.ToolInfo.DecompilerSettings;
        var context = new GlobalDecompileContext(data, data.GlobalFunctions);
        string current;
        try
        {
            current = new DecompileContext(context, roots[0], settings).DecompileToString();
            require_decompiled(current, root_name);
        }
        catch (Exception error) when (error is DecompilerException or InvalidOperationException)
        {
            yield break;
        }
        if (!string.Equals(BuildCommentSourceSignature(current), BuildCommentSourceSignature(raw), StringComparison.Ordinal))
            yield break;

        foreach (var variant in compatible_decompile_settings(settings))
        {
            string candidate;
            try
            {
                candidate = new DecompileContext(context, roots[0], variant).DecompileToString();
                require_decompiled(candidate, root_name);
            }
            catch (Exception error) when (error is DecompilerException or InvalidOperationException)
            {
                continue;
            }
            yield return candidate;
        }
    }

    public static Resolved ResolveDecompiled(string rootName, string raw, SourceIndex sourceIndex)
    {
        if (!sourceIndex.has_record(rootName))
            return new Resolved(raw, "underanalyzer-decompiled", rootName);
        string encodedName = Convert.ToBase64String(Encoding.UTF8.GetBytes(rootName));
        string legacySignature = BuildSignature(raw);
        string canonicalSignature = BuildCommentSourceSignature(raw);
        var matching = new Dictionary<string, int>(StringComparer.Ordinal);
        int preferredVersion = 0;
        void collect_exact_matches(IEnumerable<(string Payload, int Version)> candidates)
        {
            foreach (var candidate in candidates)
            {
                try
                {
                    string source = Decompress(candidate.Payload);
                    if (candidate.Version > preferredVersion)
                    {
                        matching.Clear();
                        preferredVersion = candidate.Version;
                    }
                    if (candidate.Version < preferredVersion)
                        continue;
                    matching[source] = candidate.Version;
                }
                catch (Exception ex) when (ex is FormatException || ex is InvalidDataException ||
                    ex is IOException || ex is ArgumentException)
                {
                }
            }
        }
        collect_exact_matches(sourceIndex.Matching(encodedName, legacySignature, canonicalSignature));
        string[] compatible_raw = Array.Empty<string>();
        if (preferredVersion < 2)
        {
            compatible_raw = compatible_decompiled_sources(rootName, raw, sourceIndex).ToArray();
            foreach (string candidate in compatible_raw)
                collect_exact_matches(sourceIndex.Matching(encodedName, BuildSignature(candidate), BuildCommentSourceSignature(candidate)));
        }
        if (preferredVersion < 2 && sourceIndex.Data != null && sourceIndex.has_record(rootName))
        {
            int exactVersion = preferredVersion;
            UndertaleData project = sourceIndex.Data;
            var resources = build_resource_lookup(project);
            var formatting = project.ToolInfo.SourceFormatting();
            foreach (var candidate in sourceIndex.Records(encodedName))
            {
                if (candidate.Version < preferredVersion || candidate.Version == exactVersion)
                    continue;
                try
                {
                    string authored = Decompress(candidate.Payload);
                    string source = authored;
                    bool verified = false;
                    foreach (string fresh in new[] { raw }.Concat(compatible_raw))
                    {
                        verified = candidate.Version >= 2
                            ? equivalent_canonical_presentation(project, resources, authored, fresh)
                            : TryResolveLegacySource(project, resources, formatting, authored, fresh, out source);
                        if (verified)
                            break;
                    }
                    if (!verified || candidate.Version < preferredVersion)
                        continue;
                    if (candidate.Version > preferredVersion)
                    {
                        matching.Clear();
                        preferredVersion = candidate.Version;
                    }
                    matching[source] = candidate.Version;
                }
                catch (Exception ex) when (ex is FormatException || ex is InvalidDataException ||
                    ex is IOException || ex is ArgumentException)
                {
                }
            }
        }
        if (matching.Count > 1)
            throw new InvalidOperationException("Conflicting matching authored-source records for " + rootName);
        if (matching.Count == 1)
        {
            var selected = matching.Single();
            return new Resolved(selected.Key,
                selected.Value >= 2 ? "mewsrc:2-verified" : "mewsrc:1-verified",
                rootName);
        }
        return new Resolved(raw, "underanalyzer-decompiled", rootName);
    }

    internal static void require_decompiled(string raw, string code_name)
    {
        if (raw == null || raw.StartsWith("/*\nDECOMPILER FAILED", StringComparison.Ordinal) ||
            raw.StartsWith("/*\r\nDECOMPILER FAILED", StringComparison.Ordinal))
            throw new InvalidOperationException("Could not decompile " + code_name + ". No file was saved.");
    }

    public static Resolved resolve_for_editor(UndertaleData data, UndertaleCode code, string raw, bool promote_legacy = true) =>
        resolve_for_editor(data, code, raw, promote_legacy, allow_unvalidated: false, out _);

    public static Resolved resolve_for_editor(UndertaleData data, UndertaleCode code, string raw,
        bool promote_legacy, bool allow_unvalidated, out bool unvalidated)
    {
        unvalidated = false;
        string code_name = code.Name.Content;
        verify_legacy_recovery(data, code_name);
        require_decompiled(raw, code_name);
        var index = new SourceIndex(data, code_name);
        if (!index.has_record(code_name))
            return new Resolved(raw, "underanalyzer-decompiled", code_name);

        if (data.Code.Count(entry => entry != null && entry.ParentEntry == null &&
                string.Equals(entry.Name?.Content, code_name, StringComparison.Ordinal)) != 1)
            throw new InvalidOperationException("Could not persist source text for " + code_name);

        Resolved resolved = ResolveDecompiled(code_name, raw, index);
        if (resolved.Provenance == "underanalyzer-decompiled")
        {
            if (!allow_unvalidated)
                throw new InvalidOperationException("Could not persist source text for " + code_name);
            unvalidated = true;
        }

        if (promote_legacy && resolved.Provenance == "mewsrc:1-verified")
            store(data, code_name, raw, resolved.Source);

        return resolved;
    }

    public static string EncodeEmbeddedSourceRecord(string code_name, string signature, string source, int version = 2)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(code_name);
        ArgumentException.ThrowIfNullOrWhiteSpace(signature);
        if (version != 1 && version != 2)
            throw new ArgumentOutOfRangeException(nameof(version));

        byte[] bytes = Encoding.UTF8.GetBytes(source ?? string.Empty);
        using var output = new MemoryStream();
        using (var gzip = new GZipStream(output, CompressionLevel.Optimal, true))
            gzip.Write(bytes, 0, bytes.Length);

        return "mewsrc:" + version + ":" +
            Convert.ToBase64String(Encoding.UTF8.GetBytes(code_name)) + ":" +
            signature + ":" + Convert.ToBase64String(output.ToArray());
    }

    public static bool TryDecodeEmbeddedSourceRecord(string text, out SourceRecord record)
    {
        record = null;
        if (text == null || (!text.StartsWith("mewsrc:1:", StringComparison.Ordinal) &&
            !text.StartsWith("mewsrc:2:", StringComparison.Ordinal)))
            return false;

        string[] parts = text.Split(':', 5);
        if (parts.Length != 5 || parts[2].Length == 0 || parts[3].Length == 0)
            return false;

        try
        {
            string code_name = new UTF8Encoding(false, true).GetString(Convert.FromBase64String(parts[2]));
            if (string.IsNullOrWhiteSpace(code_name))
                return false;

            record = new SourceRecord(code_name, parts[3], Decompress(parts[4]), parts[1] == "2" ? 2 : 1);
            return true;
        }
        catch (Exception ex) when (ex is FormatException || ex is InvalidDataException ||
            ex is IOException || ex is ArgumentException)
        {
            return false;
        }
    }

    public static void verify_legacy_recovery(UndertaleData data, string code_name = null)
    {
        if (!legacy_recovery_failures.TryGetValue(data, out var failures))
            return;
        string failure = code_name == null ? failures.OrderBy(name => name, StringComparer.Ordinal).FirstOrDefault()
            : failures.Contains(code_name) ? code_name : failures.Contains(string.Empty) ? string.Empty : null;
        if (failure != null)
            throw new InvalidOperationException("Could not persist source text for " +
                (failure.Length == 0 ? "the saved WIN." : failure));
    }

    public static int import_legacy_sidecars(UndertaleData data, string win_path, string directory,
        Action<string> report = null, string asset_directory = null)
    {
        if (data?.Code == null || data.Strings == null)
            return 0;
        var failures = legacy_recovery_failures.GetValue(data, _ => new HashSet<string>(StringComparer.Ordinal));
        HashSet<string> filenames(string path)
        {
            if (string.IsNullOrEmpty(path))
                return new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            try
            {
                if ((File.GetAttributes(path) & FileAttributes.ReparsePoint) != 0)
                    throw new InvalidDataException("Could not persist source text for the saved WIN.");
                return Directory.EnumerateFiles(path, "*.txt").Select(Path.GetFileName)
                    .ToHashSet(StringComparer.OrdinalIgnoreCase);
            }
            catch (DirectoryNotFoundException)
            {
                return new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            }
            catch (FileNotFoundException)
            {
                return new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            }
        }

        try
        {
            var names = filenames(directory);
            var asset_names = filenames(asset_directory);
            failures.Remove(string.Empty);
            if (names.Count == 0 && asset_names.Count == 0)
                return 0;

            string path = Path.GetFullPath(win_path);
            var index = new SourceIndex(data);
            GlobalDecompileContext context = null;
            UndertaleData project = data;
            var resources = build_resource_lookup(project);
            var formatting = project.ToolInfo.SourceFormatting();
            int imported = 0;
            var utf8 = new UTF8Encoding(false, true);
            foreach (var group in data.Code.Where(code => code != null && code.ParentEntry == null &&
                         !string.IsNullOrEmpty(code.Name?.Content)).GroupBy(code => code.Name.Content, StringComparer.Ordinal))
            {
                string name = group.Key;
                if (index.has_record(name))
                    continue;
                string key = path + "\n" + name;
                string filename = Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(key))) + ".txt";
                bool has_comments = names.Contains(filename);
                bool has_assets = asset_names.Contains(filename);
                if (!has_comments && !has_assets)
                    continue;

                try
                {
                    if (group.Count() != 1)
                        throw new InvalidDataException("Could not persist source text for " + name);
                    context ??= new GlobalDecompileContext(data);
                    string raw = new Underanalyzer.Decompiler.DecompileContext(context, group.Single(),
                        data.ToolInfo.DecompilerSettings).DecompileToString();
                    require_decompiled(raw, name);
                    bool recover(string candidate, bool exact_only, out string source, out bool obsolete_assets)
                    {
                        source = candidate;
                        obsolete_assets = false;
                        if (has_assets)
                        {
                            string asset_path = Path.Combine(asset_directory, filename);
                            if ((File.GetAttributes(asset_path) & FileAttributes.ReparsePoint) != 0 ||
                                !TryRestoreAssetSidecar(project, resources, asset_path, key, candidate, out source, out obsolete_assets, allow_obsolete_anchors: !has_comments))
                                return false;
                        }
                        if (has_comments)
                        {
                            string sidecar = Path.Combine(directory, filename);
                            if ((File.GetAttributes(sidecar) & FileAttributes.ReparsePoint) != 0)
                                return false;
                            string[] lines = File.ReadAllLines(sidecar, utf8);
                            if (lines.Length < 4 || lines[0] != "MMMT_COMMENTED_SOURCE_V1" ||
                                !string.Equals(utf8.GetString(Convert.FromBase64String(lines[1])), key, StringComparison.OrdinalIgnoreCase))
                                return false;
                            string authored = utf8.GetString(Convert.FromBase64String(lines[3]));
                            bool exact = string.Equals(lines[2], BuildCommentSourceSignature(candidate), StringComparison.OrdinalIgnoreCase) ||
                                string.Equals(lines[2], BuildSignature(candidate), StringComparison.OrdinalIgnoreCase) ||
                                string.Equals(lines[2], BuildCommentSourceSignature(source), StringComparison.OrdinalIgnoreCase);
                            if (exact_only && !exact)
                                return false;
                            if (exact && !has_assets)
                                source = authored;
                            else if (!TryResolveLegacySource(project, resources, formatting, authored, source, out source))
                                return false;
                        }
                        if (has_assets && has_comments &&
                            !TryRestoreAssetSidecar(project, resources, Path.Combine(asset_directory, filename), key, source, out source))
                            return false;
                        return true;
                    }

                    bool recovered = recover(raw, exact_only: has_comments, out string source, out bool obsolete_assets);
                    if (!recovered)
                    {
                        var candidates = new List<string> { raw };
                        foreach (var variant in compatible_decompile_settings(data.ToolInfo.DecompilerSettings))
                        {
                            string candidate;
                            try
                            {
                                candidate = new DecompileContext(context, group.Single(), variant).DecompileToString();
                                require_decompiled(candidate, name);
                            }
                            catch (Exception error) when (error is DecompilerException or InvalidOperationException)
                            {
                                continue;
                            }
                            candidates.Add(candidate);
                            if (recover(candidate, exact_only: has_comments, out source, out obsolete_assets))
                            {
                                if (obsolete_assets && !has_comments && string.Equals(source, candidate, StringComparison.Ordinal))
                                    source = raw;
                                recovered = true;
                                break;
                            }
                        }
                        if (!recovered && has_comments)
                        {
                            foreach (string candidate in candidates)
                            {
                                if (recover(candidate, exact_only: false, out source, out obsolete_assets))
                                {
                                    recovered = true;
                                    break;
                                }
                            }
                        }
                    }
                    if (!recovered)
                        throw new InvalidDataException("Legacy sidecar does not match the current compiled code under supported presentation settings.");
                    failures.Remove(name);
                    if (obsolete_assets && !has_comments && string.Equals(source, raw, StringComparison.Ordinal))
                        continue;
                    store(data, name, raw, source);
                    imported++;
                }
                catch (Exception error)
                {
                    failures.Add(name);
                    report?.Invoke("Could not persist source text for " + name + "\n" + error.Message);
                }
            }
            return imported;
        }
        catch
        {
            failures.Add(string.Empty);
            throw;
        }
    }

    internal static void rekey_records(UndertaleData data, IReadOnlyDictionary<string, string> names,
        ResourceTransaction transaction)
    {
        ArgumentNullException.ThrowIfNull(transaction);
        if (names.Count == 0)
            return;
        verify_protected_records(data, retain_unmodified_stale: true,
            required_current_roots: names.Keys.ToHashSet(StringComparer.Ordinal));
        var mapping = MewsrcRecordRelocation.keys(names);
        var originals = data.Strings.Select(value => value?.Content).ToArray();
        var relocated = MewsrcRecordRelocation.relocate(originals, mapping);
        for (int i = 0; i < originals.Length; i++)
        {
            if (!string.Equals(originals[i], relocated[i], StringComparison.Ordinal) &&
                !TryDecodeEmbeddedSourceRecord(originals[i], out _))
                throw new InvalidOperationException("Conflicting authored-source rename.");
        }

        var records = group_records(relocated.Where(is_source_record));
        var roots = new HashSet<string>(StringComparer.Ordinal);
        foreach (var code in data.Code)
        {
            if (code == null || code.ParentEntry != null || code.Name?.Content is not string name)
                continue;
            string destination = names.TryGetValue(name, out string next) ? next : name;
            if (records.ContainsKey(Convert.ToBase64String(Encoding.UTF8.GetBytes(destination))))
                roots.Add(destination);
        }

        protection.TryGetValue(data, out var previous);
        transaction.Record(() =>
        {
            protection.Remove(data);
            if (previous != null)
                protection.Add(data, previous);
        });
        for (int i = 0; i < originals.Length; i++)
        {
            if (string.Equals(originals[i], relocated[i], StringComparison.Ordinal))
                continue;
            UndertaleString value = data.Strings[i];
            string original = originals[i];
            transaction.Record(() => value.Content = original);
            value.Content = relocated[i];
        }
        protection.Remove(data);
        var loaded = previous?.LoadedCode.Where(item => !names.ContainsKey(item.Key))
            .ToDictionary(item => item.Key, item => item.Value, StringComparer.Ordinal) ??
            new Dictionary<string, string>(StringComparer.Ordinal);
        protection.Add(data, new SourceProtection(records, roots, loaded));
    }

    internal static void rewrite_validated_rename_records(UndertaleData data, string code_name,
        IReadOnlyList<(UndertaleString Value, string Original, string Updated)> records,
        ResourceTransaction transaction)
    {
        ArgumentNullException.ThrowIfNull(transaction);
        verify_legacy_recovery(data, code_name);
        string key = Convert.ToBase64String(Encoding.UTF8.GetBytes(code_name));
        var originals = records.Select(item => item.Original).OrderBy(value => value, StringComparer.Ordinal).ToArray();
        var live = data.Strings.Where(value => is_source_record(value?.Content) && record_key(value.Content) == key).ToArray();
        if (records.Count == 0 || live.Length != records.Count ||
            !live.Select(value => value.Content).OrderBy(value => value, StringComparer.Ordinal).SequenceEqual(originals, StringComparer.Ordinal) ||
            records.Select(item => item.Value).Distinct(ReferenceEqualityComparer.Instance).Count() != records.Count ||
            records.Any(item => !live.Any(value => ReferenceEquals(value, item.Value)) || item.Value.Content != item.Original ||
                !TryDecodeEmbeddedSourceRecord(item.Original, out SourceRecord before) || before.CodeName != code_name ||
                !TryDecodeEmbeddedSourceRecord(item.Updated, out SourceRecord after) || after.CodeName != code_name))
            throw new InvalidOperationException("Could not persist source text for " + code_name);
        if (protection.TryGetValue(data, out SourceProtection state) &&
            state.Records.TryGetValue(key, out string[] previous) && !previous.SequenceEqual(originals, StringComparer.Ordinal))
            throw new InvalidOperationException("Could not persist source text for " + code_name);
        foreach (var item in records)
        {
            transaction.Record(() => item.Value.Content = item.Original);
            item.Value.Content = item.Updated;
        }
        track_written(data, code_name, records.Select(item => item.Updated).ToArray(), transaction);
    }

    public static void store(UndertaleData data, string code_name, string raw, string source) =>
        store(data, code_name, raw, source, null);

    internal static void store(UndertaleData data, string code_name, string raw, string source,
        ResourceTransaction transaction)
    {
        ArgumentNullException.ThrowIfNull(data);
        verify_legacy_recovery(data, code_name);
        if (data.Strings == null)
            throw new InvalidOperationException("Could not persist source text for " + code_name);

        string encoded = EncodeEmbeddedSourceRecord(code_name, BuildCommentSourceSignature(raw), source);
        string name_key = Convert.ToBase64String(Encoding.UTF8.GetBytes(code_name)) + ":";
        var current = new List<UndertaleString>();
        var legacy = new List<UndertaleString>();
        foreach (UndertaleString value in data.Strings)
        {
            string text = value?.Content;
            if (text == null)
                continue;

            if (text.StartsWith("mewsrc:2:" + name_key, StringComparison.Ordinal))
                current.Add(value);
            else if (text.StartsWith("mewsrc:1:" + name_key, StringComparison.Ordinal))
                legacy.Add(value);
        }

        string key = name_key.TrimEnd(':');
        string[] before = current.Concat(legacy).Select(value => value.Content)
            .OrderBy(value => value, StringComparer.Ordinal).ToArray();
        if (protection.TryGetValue(data, out SourceProtection state) &&
            state.Records.TryGetValue(key, out string[] previous_records) &&
            !previous_records.SequenceEqual(before, StringComparer.Ordinal))
            throw new InvalidOperationException("Could not persist source text for " + code_name);

        var targets = current.Count != 0 ? current : legacy;
        if (targets.Count == 0)
        {
            data.Strings.MakeString(encoded);
            track_written(data, code_name, new[] { encoded }, transaction);
            return;
        }

        SourceRecord previous = null;
        foreach (UndertaleString target in targets)
        {
            if (!TryDecodeEmbeddedSourceRecord(target.Content, out SourceRecord existing) ||
                (previous != null && existing != previous))
                throw new InvalidOperationException("Conflicting matching authored-source records for " + code_name);
            previous = existing;
        }

        foreach (UndertaleString target in targets)
        {
            string original = target.Content;
            transaction?.Record(() => target.Content = original);
            target.Content = encoded;
        }

        track_written(data, code_name, current.Concat(legacy).Select(value => value.Content).ToArray(), transaction);
    }

    private static string Decompress(string encoded)
    {
        byte[] input = Convert.FromBase64String(encoded);
        using var compressed = new MemoryStream(input);
        using var gzip = new GZipStream(compressed, CompressionMode.Decompress);
        using var result = new MemoryStream();
        byte[] buffer = new byte[16384];
        int n;
        while ((n = gzip.Read(buffer, 0, buffer.Length)) > 0)
        {
            result.Write(buffer, 0, n);
        }
        return new UTF8Encoding(false, true).GetString(result.ToArray());
    }

    private static bool IsGmlIdentifierStart(char c)
    {
        return char.IsLetter(c) || c == '_';
    }

    private static bool IsGmlIdentifierPart(char c)
    {
        return char.IsLetterOrDigit(c) || c == '_';
    }

    private static bool IsHexDigit(char c)
    {
        return (c >= '0' && c <= '9') || (c >= 'a' && c <= 'f') || (c >= 'A' && c <= 'F');
    }

    private static bool TryParseGmlColorLiteral(string source, int index, out int length, out int compiledValue)
    {
        length = 0;
        compiledValue = 0;
        if (string.IsNullOrEmpty(source) || index < 0 || index + 7 > source.Length || source[index] != '#')
            return false;
        for (int i = 1; i <= 6; i++)
            if (!IsHexDigit(source[index + i]))
                return false;
        if (index + 7 < source.Length && IsGmlIdentifierPart(source[index + 7]))
            return false;
        if (!int.TryParse(source.Substring(index + 1, 6), System.Globalization.NumberStyles.HexNumber, System.Globalization.CultureInfo.InvariantCulture, out int rgb))
            return false;

        int r = (rgb >> 16) & 0xFF;
        int g = (rgb >> 8) & 0xFF;
        int b = rgb & 0xFF;
        compiledValue = (b << 16) | (g << 8) | r;
        length = 7;
        return true;
    }

    private static bool TryGetNamedGmlColorValue(string identifier, out int compiledValue)
    {
        compiledValue = 0;
        switch (identifier)
        {
            case "c_aqua":
                compiledValue = 16776960;
                return true;
            case "c_black":
                compiledValue = 0;
                return true;
            case "c_blue":
                compiledValue = 16711680;
                return true;
            case "c_dkgray":
            case "c_dkgrey":
                compiledValue = 4210752;
                return true;
            case "c_fuchsia":
                compiledValue = 16711935;
                return true;
            case "c_gray":
            case "c_grey":
                compiledValue = 8421504;
                return true;
            case "c_green":
                compiledValue = 32768;
                return true;
            case "c_lime":
                compiledValue = 65280;
                return true;
            case "c_ltgray":
            case "c_ltgrey":
                compiledValue = 12632256;
                return true;
            case "c_maroon":
                compiledValue = 128;
                return true;
            case "c_navy":
                compiledValue = 8388608;
                return true;
            case "c_olive":
                compiledValue = 32896;
                return true;
            case "c_orange":
                compiledValue = 4235519;
                return true;
            case "c_purple":
                compiledValue = 8388736;
                return true;
            case "c_red":
                compiledValue = 255;
                return true;
            case "c_silver":
                compiledValue = 12632256;
                return true;
            case "c_teal":
                compiledValue = 8421376;
                return true;
            case "c_white":
                compiledValue = 16777215;
                return true;
            case "c_yellow":
                compiledValue = 65535;
                return true;
            default:
                return false;
        }
    }

    public static string BuildCommentSourceSignature(string source)
    {
        if (source == null)
            source = string.Empty;
        var normalized = new StringBuilder(source.Length);
        bool lineComment = false, blockComment = false, escaped = false;
        char quote = '\0';
        for (int i = 0; i < source.Length; i++)
        {
            char c = source[i];
            char next = i + 1 < source.Length ? source[i + 1] : '\0';
            if (lineComment)
            {
                if (c == '\r' || c == '\n')
                    lineComment = false;
                continue;
            }
            if (blockComment)
            {
                if (c == '*' && next == '/')
                {
                    blockComment = false;
                    i++;
                }
                continue;
            }
            if (quote != '\0')
            {
                normalized.Append(c);
                if (escaped)
                    escaped = false;
                else if (c == '\\')
                    escaped = true;
                else if (c == quote)
                    quote = '\0';
                continue;
            }
            if (c == '/' && next == '/')
            {
                lineComment = true;
                i++;
                continue;
            }
            if (c == '/' && next == '*')
            {
                blockComment = true;
                i++;
                continue;
            }
            if (c == '"' || c == '\'')
            {
                quote = c;
                normalized.Append(c);
                continue;
            }
            if (TryParseGmlColorLiteral(source, i, out int colorLength, out int compiledColor))
            {
                normalized.Append(compiledColor.ToString(System.Globalization.CultureInfo.InvariantCulture));
                i += colorLength - 1;
                continue;
            }
            if (IsGmlIdentifierStart(c))
            {
                int start = i;
                int end = i + 1;
                while (end < source.Length && IsGmlIdentifierPart(source[end]))
                    end++;
                string identifier = source.Substring(start, end - start);
                if (TryGetNamedGmlColorValue(identifier, out int namedColor))
                {
                    normalized.Append(namedColor.ToString(System.Globalization.CultureInfo.InvariantCulture));
                    i = end - 1;
                    continue;
                }
            }
            if (!char.IsWhiteSpace(c))
                normalized.Append(c);
        }
        return Convert.ToHexStringLower(System.Security.Cryptography.SHA256.HashData(
            Encoding.UTF8.GetBytes(normalized.ToString())));
    }

    public static string BuildSignature(string source)
    {
        source ??= "";
        var normalized = new StringBuilder(source.Length);
        bool lineComment = false, blockComment = false, escaped = false;
        char quote = '\0';
        for (int i = 0; i < source.Length; i++)
        {
            char c = source[i];
            char next = i + 1 < source.Length ? source[i + 1] : '\0';
            if (lineComment)
            {
                if (c == '\r' || c == '\n')
                    lineComment = false;
                continue;
            }
            if (blockComment)
            {
                if (c == '*' && next == '/')
                {
                    blockComment = false;
                    i++;
                }
                continue;
            }
            if (quote != '\0')
            {
                normalized.Append(c);
                if (escaped)
                    escaped = false;
                else if (c == '\\')
                    escaped = true;
                else if (c == quote)
                    quote = '\0';
                continue;
            }
            if (c == '/' && next == '/')
            {
                lineComment = true;
                i++;
                continue;
            }
            if (c == '/' && next == '*')
            {
                blockComment = true;
                i++;
                continue;
            }
            if (c == '"' || c == '\'')
            {
                quote = c;
                normalized.Append(c);
                continue;
            }
            if (!char.IsWhiteSpace(c))
                normalized.Append(c);
        }
        return Convert.ToHexString(SHA256.HashData(
            Encoding.UTF8.GetBytes(normalized.ToString()))).ToLowerInvariant();
    }


    private static (Dictionary<string, string> Types, Dictionary<string, int> Ids) build_resource_lookup(UndertaleData data)
    {
        var ResourceTypeCache = new Dictionary<string, string>(StringComparer.Ordinal);
        var ResourceIdCache = new Dictionary<string, int>(StringComparer.Ordinal);
        foreach (var pair in new (IEnumerable Collection, string Type)[]
        {
            (data.GameObjects, "Asset.GMObject"),
            (data.Sprites, "Asset.GMSprite"),
            (data.Sounds, "Asset.GMSound"),
            (data.Rooms, "Asset.GMRoom"),
            (data.Shaders, "Asset.GMShader"),
            (data.Scripts, "Asset.GMScript"),
            (data.Fonts, "Asset.GMFont"),
            (data.Paths, "Asset.GMPath"),
            (data.Timelines, "Asset.GMTimeline"),
            (data.Sequences, "Asset.GMSequence"),
            (data.AnimationCurves, "Asset.GMAnimCurve")
        })
        {
            if (pair.Collection == null)
                continue;
            int assetId = 0;
            foreach (var item in pair.Collection)
            {
                if (item is UndertaleNamedResource resource && !string.IsNullOrEmpty(resource.Name?.Content))
                {
                    ResourceTypeCache[resource.Name.Content] = pair.Type;
                    ResourceIdCache[resource.Name.Content] = assetId;
                }
                assetId++;
            }
        }
        return (ResourceTypeCache, ResourceIdCache);
    }

    internal static bool TryResolveLegacySource(UndertaleData project, (Dictionary<string, string> Types, Dictionary<string, int> Ids) resources, CodeFormatting.Options formatting, string preservedSource, string freshSource, out string source)
    {
        source = null;
        if (HasEquivalentStoredPresentation(project, resources, preservedSource, freshSource))
        {
            source = preservedSource;
            return true;
        }
        if (!string.Equals(BuildPresentationSourceSignature(project, resources, preservedSource),
            BuildPresentationSourceSignature(project, resources, freshSource), StringComparison.Ordinal))
            return false;
        string restored = MergePreservedPresentationIntoFreshSource(project, resources, formatting with { KeepComments = true }, preservedSource, freshSource);
        if (!HasEquivalentStoredPresentation(project, resources, restored, freshSource, allow_parameter_renaming: true) ||
            FindMissingCompiledComments(preservedSource, restored).Count != 0)
            return false;
        source = restored;
        return true;
    }

    internal static bool TryRestoreAssetSidecar(UndertaleData project, (Dictionary<string, string> Types, Dictionary<string, int> Ids) resources, string path, string key, string raw, out string source) =>
        TryRestoreAssetSidecar(project, resources, path, key, raw, out source, out _, false);

    private static bool TryRestoreAssetSidecar(UndertaleData project, (Dictionary<string, string> Types, Dictionary<string, int> Ids) resources, string path, string key, string raw, out string source, out bool obsolete, bool allow_obsolete_anchors)
    {
        source = raw;
        obsolete = false;
        PreservedAssetNameSource record = LoadPreservedAssetNameSource(path, key);
        if (record == null)
            return false;
        obsolete = record.Anchors.Any(anchor => !AssetAnchorStillMatchesProject(resources, anchor, project));
        if (obsolete)
        {
            if (!allow_obsolete_anchors || !record.HasContext || record.Signature.Length != 64 ||
                !record.Signature.All(Uri.IsHexDigit) || record.Anchors.Any(anchor =>
                    anchor.SemanticOffset < 0 || anchor.AssetId < 0 || string.IsNullOrEmpty(anchor.Name) ||
                    !resources.Types.Values.Contains(anchor.Type, StringComparer.Ordinal) ||
                    (string.IsNullOrEmpty(anchor.LeftContext) && string.IsNullOrEmpty(anchor.RightContext))))
                return false;
            record.Anchors.RemoveAll(anchor => !AssetAnchorStillMatchesProject(resources, anchor, project));
            if (record.Anchors.Count == 0)
                return true;
        }
        if (record.HasContext && record.Anchors.All(anchor =>
                !string.IsNullOrEmpty(anchor.LeftContext) || !string.IsNullOrEmpty(anchor.RightContext)))
        {
            var current = asset_names_build(project, resources, raw);
            if (current != null)
            {
                var available = current.Anchors
                    .GroupBy(anchor => (anchor.Name, anchor.Type, anchor.AssetId, anchor.LeftContext, anchor.RightContext))
                    .ToDictionary(group => group.Key, group => group.Count());
                if (record.Anchors
                    .GroupBy(anchor => (anchor.Name, anchor.Type, anchor.AssetId, anchor.LeftContext, anchor.RightContext))
                    .All(group => available.TryGetValue(group.Key, out int count) && count >= group.Count()))
                    return true;
            }
        }

        string numeric = raw;
        if (TryBuildNumericSourceFromRestoredAssetNames(resources, raw, record, project, out string numericized))
            numeric = numericized;
        bool exact = string.Equals(record.Signature, BuildPresentationSourceSignature(project, resources, numeric), StringComparison.Ordinal);
        if (!exact && (!record.HasContext || record.Anchors.Any(anchor =>
            string.IsNullOrEmpty(anchor.LeftContext) && string.IsNullOrEmpty(anchor.RightContext))))
            return false;
        string restored = asset_names_restore(resources, numeric, record, project, out int restored_count);
        if (restored_count != record.Anchors.Count ||
            !HasEquivalentStoredPresentation(project, resources, restored, raw))
        {
            if (!obsolete)
                return false;
            restored = asset_names_restore(resources, raw, record, project, out restored_count);
            if (!string.Equals(restored, raw, StringComparison.Ordinal) &&
                !HasEquivalentStoredPresentation(project, resources, restored, raw))
                return false;
        }
        source = restored;
        return true;
    }

    private static PreservedAssetNameSource LoadPreservedAssetNameSource(string path, string key)
    {
        string[] lines = File.ReadAllLines(path);
        if (lines.Length < 4 || (lines[0] != "MMMT_ASSET_NAMES_V1" && lines[0] != "MMMT_ASSET_NAMES_V2"))
            return null;
        bool v2 = lines[0] == "MMMT_ASSET_NAMES_V2";
        string storedKey = Encoding.UTF8.GetString(Convert.FromBase64String(lines[1]));
        if (!storedKey.Equals(key, StringComparison.OrdinalIgnoreCase) || !int.TryParse(lines[3], out int count) || count < 1 || lines.Length != count + 4)
            return null;
        var record = new PreservedAssetNameSource { Signature = lines[2], HasContext = v2 };
        for (int i = 0; i < count; i++)
        {
            string[] parts = lines[i + 4].Split('\t');
            if ((!v2 && parts.Length != 4) || (v2 && parts.Length != 7) ||
                !int.TryParse(parts[0], out int semanticOffset) || !int.TryParse(parts[1], out int assetId))
                return null;
            var anchor = new PreservedAssetNameAnchor
            {
                SemanticOffset = semanticOffset,
                AssetId = assetId,
                Name = Encoding.UTF8.GetString(Convert.FromBase64String(parts[2])),
                Type = Encoding.UTF8.GetString(Convert.FromBase64String(parts[3]))
            };
            if (v2)
            {
                if (!int.TryParse(parts[4], out int ordinal))
                    return null;
                anchor.ContextOrdinal = Math.Max(0, ordinal);
                anchor.LeftContext = Encoding.UTF8.GetString(Convert.FromBase64String(parts[5]));
                anchor.RightContext = Encoding.UTF8.GetString(Convert.FromBase64String(parts[6]));
            }
            record.Anchors.Add(anchor);
        }
        return record;
    }

    private sealed class PreservedAssetNameSource
    {
        public string Signature;
        public bool HasContext;
        public readonly List<PreservedAssetNameAnchor> Anchors = new();
    }
    private sealed class PreservedAssetNameAnchor
    {
        public int SemanticOffset;
        public int AssetId;
        public string Name;
        public string Type;
        public string LeftContext;
        public string RightContext;
        public int ContextOrdinal;
    }
    private sealed class AssetNameToken
    {
        public string Text;
        public int Offset;
        public int Length;
    }
    private sealed class ColorSourceToken
    {
        public string CanonicalText;
        public string LiteralText;
        public int Offset;
        public int Length;
        public bool IsColorSpelling;
        public bool IsBuiltinConstantSpelling;
        public bool IsResourceSpelling;
        public bool IsNumericSpelling;
        public bool IsFunctionParameterSpelling;
    }
    private sealed class PreservedCommentAnchor
    {
        public int SemanticOffset;
        public int SourceOffset;
        public int SourceEnd;
        public string Text;
        public bool HasCodeBeforeOnLine;
        public bool HasCodeAfterOnLine;
        public bool IsLineComment;
        public int Ordinal;
    }

    private static bool IsEquivalentLiteral(string leftLiteral, string leftCanonical, bool leftSymbol, bool leftNumber,
        string rightLiteral, string rightCanonical, bool rightSymbol, bool rightNumber)
    {
        if (string.Equals(leftLiteral, rightLiteral, StringComparison.Ordinal))
            return true;
        if (!string.Equals(leftCanonical, rightCanonical, StringComparison.Ordinal))
            return false;
        return (leftSymbol && !leftNumber && rightNumber && !rightSymbol && rightLiteral == rightCanonical) ||
            (rightSymbol && !rightNumber && leftNumber && !leftSymbol && leftLiteral == leftCanonical);
    }

    private sealed class CommentCounter
    {
        private readonly Dictionary<(string Text, int Previous, int Next), int> counts = new();

        internal void Add(string text, int previous, int next)
        {
            var key = (text ?? string.Empty, previous, next);
            counts.TryGetValue(key, out int count);
            counts[key] = checked(count + 1);
        }

        internal bool Consume(string text, int previous, int next)
        {
            var key = (text ?? string.Empty, previous, next);
            if (!counts.TryGetValue(key, out int count) || count == 0)
                return false;
            if (count == 1)
                counts.Remove(key);
            else
                counts[key] = count - 1;
            return true;
        }
    }

    private static bool IsSourceReconstructionPunctuation(char c)
    {
        return c == '(' || c == ')' || c == '{' || c == '}' || c == ';';
    }

    private static bool IsPresentationWhitespaceAnchor(char c)
    {
        return c == '{' || c == '}';
    }

    private static bool TryGetNamedGmlBuiltinConstantValue(UndertaleData project, string identifier, out double value)
    {
        value = 0;
        if (string.IsNullOrEmpty(identifier))
            return false;

        switch (identifier)
        {
            case "self":
                value = -1;
                return true;
            case "other":
                value = -2;
                return true;
            case "all":
                value = -3;
                return true;
            case "noone":
                value = -4;
                return true;
            case "global":
                value = -5;
                return true;
        }

        try
        {
            UndertaleData data = project;
            return data?.BuiltinList?.Constants != null &&
                   data.BuiltinList.Constants.TryGetValue(identifier, out value);
        }
        catch
        {
            return false;
        }
    }

    private static string FormatBuiltinConstantValue(double value)
    {
        return value.ToString("R", System.Globalization.CultureInfo.InvariantCulture);
    }

    private static bool TryGetNamedGmlResourceValue((Dictionary<string, string> Types, Dictionary<string, int> Ids) resources, string source, int start, int length, string identifier, out int assetId)
    {
        assetId = 0;
        if (string.IsNullOrEmpty(identifier) || string.IsNullOrEmpty(source) ||
            start < 0 || length <= 0 || start + length > source.Length ||
            !IsAssetNamePreservationEligible(source, start, length))
            return false;

        return resources.Ids.TryGetValue(identifier, out assetId) &&
               resources.Types.TryGetValue(identifier, out string type) &&
               type != "Asset.GMScript";
    }

    private static bool TryParseGmlNumericLiteral(string source, int index, out int length, out string canonical)
    {
        length = 0;
        canonical = null;
        if (string.IsNullOrEmpty(source) || index < 0 || index >= source.Length)
            return false;

        int start = index;
        bool negative = false;
        if (source[index] == '+' || source[index] == '-')
        {
            negative = source[index] == '-';
            index++;
            if (index >= source.Length ||
                (!char.IsDigit(source[index]) && source[index] != '$'))
                return false;
        }

        int numberStart = index;
        bool hex = false;
        if (source[index] == '$')
        {
            hex = true;
            index++;
        }
        else if (source[index] == '0' && index + 1 < source.Length &&
                 (source[index + 1] == 'x' || source[index + 1] == 'X'))
        {
            hex = true;
            index += 2;
        }

        if (hex)
        {
            int digitsStart = index;
            while (index < source.Length && (IsHexDigit(source[index]) || source[index] == '_'))
                index++;
            if (index == digitsStart)
                return false;
            string digits = source.Substring(digitsStart, index - digitsStart).Replace("_", string.Empty, StringComparison.Ordinal);
            if (!ulong.TryParse(digits, System.Globalization.NumberStyles.HexNumber,
                    System.Globalization.CultureInfo.InvariantCulture, out ulong value))
                return false;
            canonical = (negative ? "-" : string.Empty) +
                        value.ToString(System.Globalization.CultureInfo.InvariantCulture);
            length = index - start;
            return true;
        }

        bool sawDigit = false;
        while (index < source.Length && (char.IsDigit(source[index]) || source[index] == '_'))
        {
            if (char.IsDigit(source[index]))
                sawDigit = true;
            index++;
        }
        if (index < source.Length && source[index] == '.')
        {
            index++;
            while (index < source.Length && (char.IsDigit(source[index]) || source[index] == '_'))
            {
                if (char.IsDigit(source[index]))
                    sawDigit = true;
                index++;
            }
        }
        if (!sawDigit)
            return false;
        if (index < source.Length && (source[index] == 'e' || source[index] == 'E'))
        {
            int exponentStart = index++;
            if (index < source.Length && (source[index] == '+' || source[index] == '-'))
                index++;
            int exponentDigits = index;
            while (index < source.Length && (char.IsDigit(source[index]) || source[index] == '_'))
                index++;
            if (index == exponentDigits)
                index = exponentStart;
        }

        string literal = source.Substring(numberStart, index - numberStart).Replace("_", string.Empty, StringComparison.Ordinal);
        if (!double.TryParse(literal, System.Globalization.NumberStyles.Float,
                System.Globalization.CultureInfo.InvariantCulture, out double numeric))
            return false;
        if (negative)
            numeric = -numeric;
        if (numeric == 0)
            numeric = 0;
        canonical = numeric.ToString("R", System.Globalization.CultureInfo.InvariantCulture);
        length = index - start;
        return true;
    }

    private sealed class PresentationLexToken
    {
        public string Text;
        public int Offset;
        public int Length;
        public bool Identifier;
    }

    private sealed class PresentationFunctionScope
    {
        public int Ordinal;
        public string Name;
        public int BodyStart;
        public bool Reliable = true;
        public int ParameterStart;
        public int BodyEnd;
        public readonly Dictionary<string, string> Parameters = new(StringComparer.Ordinal);
        public readonly Dictionary<int, string> DeclarationCanonicalNames = new();
    }

    private static List<PresentationLexToken> TokenizePresentationStructure(string source)
    {
        source ??= string.Empty;
        var result = new List<PresentationLexToken>();
        bool lineComment = false, blockComment = false, escaped = false;
        char quote = '\0';
        for (int i = 0; i < source.Length;)
        {
            char c = source[i];
            char next = i + 1 < source.Length ? source[i + 1] : '\0';
            if (lineComment)
            {
                if (c == '\r' || c == '\n')
                    lineComment = false;
                i++;
                continue;
            }
            if (blockComment)
            {
                if (c == '*' && next == '/')
                {
                    blockComment = false;
                    i += 2;
                }
                else
                    i++;
                continue;
            }
            if (quote != '\0')
            {
                if (escaped)
                    escaped = false;
                else if (c == '\\')
                    escaped = true;
                else if (c == quote)
                    quote = '\0';
                i++;
                continue;
            }
            if (c == '/' && next == '/')
            {
                lineComment = true;
                i += 2;
                continue;
            }
            if (c == '/' && next == '*')
            {
                blockComment = true;
                i += 2;
                continue;
            }
            if (c == '"' || c == '\'')
            {
                quote = c;
                i++;
                continue;
            }
            if (char.IsWhiteSpace(c))
            {
                i++;
                continue;
            }
            if (IsGmlIdentifierStart(c))
            {
                int start = i++;
                while (i < source.Length && IsGmlIdentifierPart(source[i]))
                    i++;
                result.Add(new PresentationLexToken
                {
                    Text = source.Substring(start, i - start),
                    Offset = start,
                    Length = i - start,
                    Identifier = true
                });
                continue;
            }
            result.Add(new PresentationLexToken
            {
                Text = c.ToString(),
                Offset = i,
                Length = 1,
                Identifier = false
            });
            i++;
        }
        return result;
    }

    private static int FindMatchingPresentationToken(List<PresentationLexToken> tokens, int openIndex,
        string openText, string closeText)
    {
        int depth = 0;
        for (int i = openIndex; i < tokens.Count; i++)
        {
            string text = tokens[i].Text;
            if (text == openText)
                depth++;
            else if (text == closeText && --depth == 0)
                return i;
        }
        return -1;
    }

    private static Dictionary<int, string> BuildPresentationFunctionParameterMap(string source) =>
        BuildPresentationFunctionParameterMap(source, out _);

    private static Dictionary<int, string> BuildPresentationFunctionParameterMap(string source, out bool reliable,
        List<PresentationFunctionScope> collectedScopes = null)
    {
        source ??= string.Empty;
        reliable = !source.Contains("@\"", StringComparison.Ordinal) &&
                   !source.Contains("@'", StringComparison.Ordinal) &&
                   !source.Contains("$\"", StringComparison.Ordinal) &&
                   !source.Contains("$'", StringComparison.Ordinal);
        var output = new Dictionary<int, string>();
        List<PresentationLexToken> tokens = TokenizePresentationStructure(source);
        var scopes = new List<PresentationFunctionScope>();
        int functionOrdinal = 0;

        for (int i = 0; i < tokens.Count; i++)
        {
            if (!tokens[i].Identifier || !tokens[i].Text.Equals("function", StringComparison.Ordinal))
                continue;

            int openParen = i + 1;
            if (openParen < tokens.Count && tokens[openParen].Identifier)
                openParen++;
            if (openParen >= tokens.Count || tokens[openParen].Text != "(")
                continue;

            int closeParen = FindMatchingPresentationToken(tokens, openParen, "(", ")");
            if (closeParen < 0)
                continue;

            int bodyOpen = closeParen + 1;
            while (bodyOpen < tokens.Count && tokens[bodyOpen].Text != "{" && tokens[bodyOpen].Text != ";")
                bodyOpen++;
            if (bodyOpen >= tokens.Count || tokens[bodyOpen].Text != "{")
                continue;
            int bodyClose = FindMatchingPresentationToken(tokens, bodyOpen, "{", "}");
            if (bodyClose < 0)
                continue;

            var scope = new PresentationFunctionScope
            {
                Ordinal = functionOrdinal++,
                Name = openParen == i + 2 ? tokens[i + 1].Text : null,
                BodyStart = tokens[bodyOpen].Offset,
                ParameterStart = tokens[openParen].Offset,
                BodyEnd = tokens[bodyClose].Offset + tokens[bodyClose].Length
            };

            int slot = 0;
            int segmentStart = openParen + 1;
            int parenDepth = 0, bracketDepth = 0, braceDepth = 0;
            for (int t = openParen + 1; t <= closeParen; t++)
            {
                bool atEnd = t == closeParen;
                string text = atEnd ? "," : tokens[t].Text;
                if (!atEnd)
                {
                    if (text == "(")
                        parenDepth++;
                    else if (text == ")" && parenDepth > 0)
                        parenDepth--;
                    else if (text == "[")
                        bracketDepth++;
                    else if (text == "]" && bracketDepth > 0)
                        bracketDepth--;
                    else if (text == "{")
                        braceDepth++;
                    else if (text == "}" && braceDepth > 0)
                        braceDepth--;
                }

                if (text != "," || parenDepth != 0 || bracketDepth != 0 || braceDepth != 0)
                    continue;

                int parameterToken = -1;
                for (int q = segmentStart; q < t; q++)
                {
                    if (tokens[q].Identifier)
                    {
                        parameterToken = q;
                        break;
                    }
                }
                if (parameterToken >= 0)
                {
                    string canonical = "<parameter:" + scope.Ordinal.ToString(System.Globalization.CultureInfo.InvariantCulture) +
                                       ":" + slot.ToString(System.Globalization.CultureInfo.InvariantCulture) + ">";
                    string name = tokens[parameterToken].Text;
                    scope.Parameters[name] = canonical;
                    scope.DeclarationCanonicalNames[tokens[parameterToken].Offset] = canonical;
                    slot++;
                }
                segmentStart = t + 1;
            }
            foreach (var parent in scopes.Where(parent => scope.ParameterStart > parent.ParameterStart && scope.ParameterStart < parent.BodyEnd))
            {
                parent.Reliable = false;
                scope.Reliable = false;
                reliable = false;
            }
            if (bodyOpen != closeParen + 1)
            {
                scope.Reliable = false;
                reliable = false;
            }
            scopes.Add(scope);
        }

        collectedScopes?.AddRange(scopes);
        if (scopes.Count == 0)
            return output;

        for (int i = 0; i < tokens.Count; i++)
        {
            PresentationLexToken token = tokens[i];
            if (!token.Identifier)
                continue;

            PresentationFunctionScope declarationScope = null;
            string declarationCanonical = null;
            foreach (PresentationFunctionScope scope in scopes)
            {
                if (scope.DeclarationCanonicalNames.TryGetValue(token.Offset, out string canonical))
                {
                    declarationScope = scope;
                    declarationCanonical = canonical;
                    break;
                }
            }
            if (declarationScope != null)
            {
                output[token.Offset] = declarationCanonical;
                continue;
            }

            string previous = i > 0 ? tokens[i - 1].Text : string.Empty;
            string next = i + 1 < tokens.Count ? tokens[i + 1].Text : string.Empty;
            if (previous == "." || previous == "function" ||
                (previous is "{" or "," && next == ":"))
                continue;

            PresentationFunctionScope owner = scopes
                .Where(x => token.Offset > x.ParameterStart && token.Offset < x.BodyEnd)
                .OrderByDescending(x => x.ParameterStart).FirstOrDefault();
            if (owner == null)
            {
                if (previous == "#" && token.Text == "macro")
                    reliable = false;
                continue;
            }
            if (token.Text is "with" or "enum" || previous == "#" && token.Text == "macro")
            {
                owner.Reliable = false;
                reliable = false;
            }
            if (owner.Parameters.TryGetValue(token.Text, out string parameter))
            {
                if (previous is "var" or "static")
                {
                    owner.Reliable = false;
                    reliable = false;
                }
                output[token.Offset] = parameter;
            }
        }

        return output;
    }

    public static List<(string Name, int Offset)> find_abandoned_parameter_references(string previous, string current)
    {
        var result = new List<(string Name, int Offset)>();
        if (string.IsNullOrEmpty(previous) || string.IsNullOrEmpty(current) || previous == current)
            return result;

        var oldScopes = new List<PresentationFunctionScope>();
        var newScopes = new List<PresentationFunctionScope>();
        bool uncertain_lexing(string text) => text.Contains("@\"", StringComparison.Ordinal) ||
            text.Contains("@'", StringComparison.Ordinal) || text.Contains("$\"", StringComparison.Ordinal) ||
            text.Contains("$'", StringComparison.Ordinal) ||
            Regex.IsMatch(NativeIdentifierScope.strip_strings_and_comments(text), @"#\s*macro\b");
        if (uncertain_lexing(previous) || uncertain_lexing(current))
            return result;
        var oldBindings = BuildPresentationFunctionParameterMap(previous, out _, oldScopes);
        BuildPresentationFunctionParameterMap(current, out _, newScopes);
        var tokens = TokenizePresentationStructure(current);
        var declarations = NativeIdentifierScope.collect_gml_declarations(current);
        foreach (var scope in newScopes)
        {
            if (scope.Name == null || newScopes.Count(x => x.Name == scope.Name) != 1)
                continue;
            var matches = oldScopes.Where(x => x.Name == scope.Name).ToList();
            if (matches.Count != 1)
                continue;
            var old = matches[0];
            if (!old.Reliable || !scope.Reliable || old.Parameters.Count != scope.Parameters.Count || old.Parameters.Count != old.DeclarationCanonicalNames.Count ||
                scope.Parameters.Count != scope.DeclarationCanonicalNames.Count)
                continue;

            var oldNames = old.Parameters.OrderBy(x => old.DeclarationCanonicalNames.First(d => d.Value == x.Value).Key).ToList();
            var newNames = scope.Parameters.OrderBy(x => scope.DeclarationCanonicalNames.First(d => d.Value == x.Value).Key).ToList();
            for (int slot = 0; slot < oldNames.Count; slot++)
            {
                string name = oldNames[slot].Key;
                if (name == newNames[slot].Key || scope.Parameters.ContainsKey(name) ||
                    old.Parameters.ContainsKey(newNames[slot].Key) ||
                    !oldBindings.Any(x => x.Key > old.BodyStart && x.Key < old.BodyEnd && x.Value == oldNames[slot].Value) ||
                    declarations.Any(x => x.Name == name && (x.Kind == "global" || x.Kind == "macro" || x.Kind == "enum" ||
                        x.Offset > scope.BodyStart && x.Offset < scope.BodyEnd)))
                    continue;

                bool declaration = false;
                for (int i = 0; i < tokens.Count && !declaration; i++)
                {
                    if (tokens[i].Offset <= scope.BodyStart || tokens[i].Offset >= scope.BodyEnd ||
                        tokens[i].Text is not ("var" or "static" or "globalvar"))
                        continue;
                    int depth = 0;
                    bool expectName = true;
                    for (int j = i + 1; j < tokens.Count && tokens[j].Offset < scope.BodyEnd; j++)
                    {
                        string text = tokens[j].Text;
                        if (depth == 0 && text is (";" or ")" or "}"))
                            break;
                        if (expectName)
                        {
                            if (text == name)
                            {
                                declaration = true;
                                break;
                            }
                            expectName = false;
                        }
                        if (text is "(" or "[" or "{")
                            depth++;
                        else if (text is ")" or "]" or "}")
                            depth--;
                        else if (depth == 0 && text == ",")
                            expectName = true;
                    }
                }
                if (declaration)
                    continue;

                for (int i = 0; i < tokens.Count; i++)
                {
                    var token = tokens[i];
                    if (token.Offset <= scope.BodyStart || token.Offset >= scope.BodyEnd || token.Text != name)
                        continue;
                    string preceding = i > 0 ? tokens[i - 1].Text : string.Empty;
                    string following = i + 1 < tokens.Count ? tokens[i + 1].Text : string.Empty;
                    if (preceding == "." || preceding == "function" ||
                        (preceding is "{" or "," && following == ":"))
                        continue;
                    result.Add((name, token.Offset));
                }
            }
        }
        return result.OrderBy(x => x.Offset).ToList();
    }

    private static bool IsUnaryNumericSign(string source, int index)
    {
        if (string.IsNullOrEmpty(source) || index < 0 || index >= source.Length ||
            (source[index] != '-' && source[index] != '+'))
            return false;
        int p = index - 1;
        while (p >= 0 && char.IsWhiteSpace(source[p]))
            p--;
        if (p < 0)
            return true;
        return "=([{,:;!?<>+-*/%&|^~".IndexOf(source[p]) >= 0;
    }

    private static List<ColorSourceToken> TokenizeColorSource(UndertaleData project, (Dictionary<string, string> Types, Dictionary<string, int> Ids) resources, string source, bool strictStructure = false)
    {
        source ??= string.Empty;
        var result = new List<ColorSourceToken>();
        Dictionary<int, string> functionParameters = strictStructure ? new() : BuildPresentationFunctionParameterMap(source);
        bool lineComment = false, blockComment = false, escaped = false;
        char quote = '\0';
        int quoteStart = -1;
        for (int i = 0; i < source.Length;)
        {
            char c = source[i];
            char next = i + 1 < source.Length ? source[i + 1] : '\0';
            if (lineComment)
            {
                if (c == '\r' || c == '\n')
                    lineComment = false;
                i++;
                continue;
            }
            if (blockComment)
            {
                if (c == '*' && next == '/')
                {
                    blockComment = false;
                    i += 2;
                }
                else
                    i++;
                continue;
            }
            if (quote != '\0')
            {
                if (escaped)
                    escaped = false;
                else if (c == '\\')
                    escaped = true;
                else if (c == quote)
                {
                    string literal = source.Substring(quoteStart, i - quoteStart + 1);
                    result.Add(new ColorSourceToken
                    {
                        CanonicalText = "<string>:" + literal,
                        LiteralText = literal,
                        Offset = quoteStart,
                        Length = i - quoteStart + 1
                    });
                    quote = '\0';
                    quoteStart = -1;
                }
                i++;
                continue;
            }
            if (c == '/' && next == '/')
            {
                lineComment = true;
                i += 2;
                continue;
            }
            if (c == '/' && next == '*')
            {
                blockComment = true;
                i += 2;
                continue;
            }
            if (c == '"' || c == '\'')
            {
                quote = c;
                quoteStart = i;
                i++;
                continue;
            }
            if (TryParseGmlColorLiteral(source, i, out int colorLength, out int compiledColor))
            {
                string literal = source.Substring(i, colorLength);
                result.Add(new ColorSourceToken
                {
                    CanonicalText = compiledColor.ToString(System.Globalization.CultureInfo.InvariantCulture),
                    LiteralText = literal,
                    Offset = i,
                    Length = colorLength,
                    IsColorSpelling = true
                });
                i += colorLength;
                continue;
            }
            if (char.IsWhiteSpace(c) || (!strictStructure && IsSourceReconstructionPunctuation(c)))
            {
                i++;
                continue;
            }
            if (IsGmlIdentifierStart(c))
            {
                int start = i++;
                while (i < source.Length && IsGmlIdentifierPart(source[i]))
                    i++;
                string text = source.Substring(start, i - start);
                if (functionParameters.TryGetValue(start, out string parameterCanonical))
                {
                    result.Add(new ColorSourceToken
                    {
                        CanonicalText = parameterCanonical,
                        LiteralText = text,
                        Offset = start,
                        Length = i - start,
                        IsFunctionParameterSpelling = true
                    });
                }
                else if ((!strictStructure || IsAssetNamePreservationEligible(source, start, i - start)) &&
                    TryGetNamedGmlColorValue(text, out int namedColor))
                {
                    result.Add(new ColorSourceToken
                    {
                        CanonicalText = namedColor.ToString(System.Globalization.CultureInfo.InvariantCulture),
                        LiteralText = text,
                        Offset = start,
                        Length = i - start,
                        IsColorSpelling = true
                    });
                }
                else if ((!strictStructure || IsAssetNamePreservationEligible(source, start, i - start)) &&
                    TryGetNamedGmlBuiltinConstantValue(project, text, out double builtinValue))
                {
                    result.Add(new ColorSourceToken
                    {
                        CanonicalText = FormatBuiltinConstantValue(builtinValue),
                        LiteralText = text,
                        Offset = start,
                        Length = i - start,
                        IsBuiltinConstantSpelling = true
                    });
                }
                else if (TryGetNamedGmlResourceValue(resources, source, start, i - start, text, out int assetId))
                {
                    result.Add(new ColorSourceToken
                    {
                        CanonicalText = assetId.ToString(System.Globalization.CultureInfo.InvariantCulture),
                        LiteralText = text,
                        Offset = start,
                        Length = i - start,
                        IsResourceSpelling = true
                    });
                }
                else
                {
                    result.Add(new ColorSourceToken { CanonicalText = text, LiteralText = text, Offset = start, Length = i - start });
                }
                continue;
            }
            if ((!strictStructure || c != '+' && c != '-') &&
                TryParseGmlNumericLiteral(source, i, out int numericLength, out string numericCanonical))
            {
                string text = source.Substring(i, numericLength);
                result.Add(new ColorSourceToken
                {
                    CanonicalText = numericCanonical,
                    LiteralText = text,
                    Offset = i,
                    Length = numericLength,
                    IsNumericSpelling = true
                });
                i += numericLength;
                continue;
            }
            if (strictStructure)
            {
                int start = i++;
                const string operators = "+-*/%&|^~=!<>?:";
                if (operators.IndexOf(c) >= 0)
                {
                    while (i < source.Length && operators.IndexOf(source[i]) >= 0 &&
                           !(source[i] == '/' && i + 1 < source.Length && source[i + 1] is '/' or '*'))
                        i++;
                }
                string text = source.Substring(start, i - start);
                result.Add(new ColorSourceToken { CanonicalText = text, LiteralText = text, Offset = start, Length = i - start });
            }
            else
                i++;
        }
        if (strictStructure && (quote != '\0' || blockComment))
            return null;
        return result;
    }

    private static bool equivalent_canonical_presentation(UndertaleData project,
        (Dictionary<string, string> Types, Dictionary<string, int> Ids) resources,
        string authored, string fresh)
    {
        if (HasEquivalentStoredPresentation(project, resources, authored, fresh))
            return true;
        string simplified = GmlTernaryAnalysis.SimplifyRedundantParentheses(fresh);
        if (!string.Equals(simplified, fresh, StringComparison.Ordinal) &&
            HasEquivalentStoredPresentation(project, resources, authored, simplified))
            return true;
        string unwrapped = GmlTernaryAnalysis.OmitConditionParentheses(simplified);
        return !string.Equals(unwrapped, simplified, StringComparison.Ordinal) &&
            HasEquivalentStoredPresentation(project, resources, authored, unwrapped);
    }

    internal static bool HasEquivalentStoredPresentation(UndertaleData project, (Dictionary<string, string> Types, Dictionary<string, int> Ids) resources, string authored, string fresh, bool allow_parameter_renaming = false)
    {
        if (authored == null || fresh == null ||
            authored.Contains("@\"", StringComparison.Ordinal) || fresh.Contains("@\"", StringComparison.Ordinal) ||
            authored.Contains("@'", StringComparison.Ordinal) || fresh.Contains("@'", StringComparison.Ordinal) ||
            authored.Contains("$\"", StringComparison.Ordinal) || fresh.Contains("$\"", StringComparison.Ordinal) ||
            authored.Contains("$'", StringComparison.Ordinal) || fresh.Contains("$'", StringComparison.Ordinal))
            return false;
        var left = TokenizeColorSource(project, resources, authored, strictStructure: true);
        var right = TokenizeColorSource(project, resources, fresh, strictStructure: true);
        if (left == null || right == null)
            return false;

        Dictionary<int, string> leftParameters = null, rightParameters = null;
        if (allow_parameter_renaming)
        {
            var authoredParameters = BuildPresentationFunctionParameterMap(authored, out bool authoredReliable);
            var freshParameters = BuildPresentationFunctionParameterMap(fresh, out bool freshReliable);
            if (authoredReliable && freshReliable && authoredParameters.Count == freshParameters.Count)
            {
                leftParameters = authoredParameters;
                rightParameters = freshParameters;
            }
        }

        static bool signed_builtin(ColorSourceToken symbol, List<ColorSourceToken> numeric, int index)
        {
            if (!symbol.IsBuiltinConstantSpelling || index + 1 >= numeric.Count ||
                !symbol.CanonicalText.StartsWith("-", StringComparison.Ordinal))
                return false;
            var sign = numeric[index];
            var magnitude = numeric[index + 1];
            if (sign.LiteralText != "-" || !magnitude.IsNumericSpelling ||
                sign.Offset + sign.Length != magnitude.Offset ||
                !string.Equals("-" + magnitude.LiteralText, symbol.CanonicalText, StringComparison.Ordinal) ||
                !string.Equals("-" + magnitude.CanonicalText, symbol.CanonicalText, StringComparison.Ordinal))
                return false;

            return index == 0 || numeric[index - 1].LiteralText is
                "(" or "[" or "{" or "," or ":" or ";" or "?" or
                "=" or "+=" or "-=" or "*=" or "/=" or "%=" or "&=" or "|=" or "^=" or
                "==" or "!=" or "<" or ">" or "<=" or ">=" or
                "+" or "-" or "*" or "/" or "%" or "!" or "~" or "&" or "|" or "^" or "&&" or "||" or "^^" or
                "return" or "case" or "throw" or "if" or "while" or "until" or "repeat" or "with" or "switch" or
                "not" or "and" or "or" or "xor" or "mod" or "div" or "is" or "isnot";
        }

        int i = 0, j = 0;
        while (i < left.Count && j < right.Count)
        {
            var a = left[i];
            var b = right[j];
            if (string.Equals(a.LiteralText, b.LiteralText, StringComparison.Ordinal) ||
                (leftParameters != null && rightParameters != null &&
                    leftParameters.TryGetValue(a.Offset, out string authoredBinding) &&
                    rightParameters.TryGetValue(b.Offset, out string freshBinding) &&
                    string.Equals(authoredBinding, freshBinding, StringComparison.Ordinal)) ||
                IsEquivalentLiteral(a.LiteralText, a.CanonicalText,
                    a.IsColorSpelling || a.IsBuiltinConstantSpelling || a.IsResourceSpelling, a.IsNumericSpelling,
                    b.LiteralText, b.CanonicalText,
                    b.IsColorSpelling || b.IsBuiltinConstantSpelling || b.IsResourceSpelling, b.IsNumericSpelling))
            {
                i++;
                j++;
            }
            else if (signed_builtin(a, right, j))
            {
                i++;
                j += 2;
            }
            else if (signed_builtin(b, left, i))
            {
                i += 2;
                j++;
            }
            else
                return false;
        }
        return i == left.Count && j == right.Count;
    }

    private static bool ValidateParameterRestoration(string preservedSource, string freshSource,
        List<ColorSourceToken> sourceTokens, List<ColorSourceToken> freshTokens,
        List<(int SourceIndex, int FreshIndex)> alignment,
        List<(int Offset, int Length, string Text)> replacements, string candidate)
    {
        int sourceCount = sourceTokens.Count(token => token.IsFunctionParameterSpelling);
        int freshCount = freshTokens.Count(token => token.IsFunctionParameterSpelling);
        if (sourceCount == 0 && freshCount == 0)
            return true;

        int matched = 0;
        bool rename = false;
        foreach (var pair in alignment)
        {
            var source = sourceTokens[pair.SourceIndex];
            var fresh = freshTokens[pair.FreshIndex];
            if (!source.IsFunctionParameterSpelling && !fresh.IsFunctionParameterSpelling)
                continue;
            if (!source.IsFunctionParameterSpelling || !fresh.IsFunctionParameterSpelling ||
                source.CanonicalText != fresh.CanonicalText)
                return false;
            matched++;
            rename |= source.LiteralText != fresh.LiteralText;
        }
        if (matched != sourceCount || matched != freshCount)
            return false;

        var sourceMap = BuildPresentationFunctionParameterMap(preservedSource, out bool sourceReliable);
        var freshMap = BuildPresentationFunctionParameterMap(freshSource, out bool freshReliable);
        if (sourceMap.Count != sourceCount || freshMap.Count != freshCount ||
            rename && (!sourceReliable || !freshReliable))
            return false;

        var candidateMap = BuildPresentationFunctionParameterMap(candidate, out bool candidateReliable);
        if (candidateMap.Count != freshMap.Count || rename && !candidateReliable)
            return false;

        var ordered = replacements.OrderBy(item => item.Offset).ToArray();
        int shift = 0, index = 0;
        foreach (var entry in freshMap.OrderBy(item => item.Key))
        {
            while (index < ordered.Length && ordered[index].Offset < entry.Key)
            {
                shift += ordered[index].Text.Length - ordered[index].Length;
                index++;
            }
            if (!candidateMap.TryGetValue(entry.Key + shift, out string binding) || binding != entry.Value)
                return false;
        }
        return true;
    }

    private static bool TryRestorePreservedColorSpellingsIntoFresh(UndertaleData project, (Dictionary<string, string> Types, Dictionary<string, int> Ids) resources, string preservedSource, string freshSource, out string restoredSource)
    {
        preservedSource ??= string.Empty;
        freshSource ??= string.Empty;
        restoredSource = freshSource;
        List<ColorSourceToken> sourceTokens = TokenizeColorSource(project, resources, preservedSource);
        if (!sourceTokens.Any(x => x.IsColorSpelling || x.IsBuiltinConstantSpelling ||
                                  x.IsResourceSpelling || x.IsNumericSpelling || x.IsFunctionParameterSpelling))
            return true;

        List<ColorSourceToken> freshTokens = TokenizeColorSource(project, resources, freshSource);
        if (sourceTokens.Count != freshTokens.Count)
            return false;
        for (int i = 0; i < sourceTokens.Count; i++)
            if (!string.Equals(sourceTokens[i].CanonicalText, freshTokens[i].CanonicalText, StringComparison.Ordinal))
                return false;

        var replacements = new List<(int Offset, int Length, string Text)>();
        for (int i = 0; i < sourceTokens.Count; i++)
        {
            if (!sourceTokens[i].IsColorSpelling && !sourceTokens[i].IsBuiltinConstantSpelling &&
                !sourceTokens[i].IsResourceSpelling && !sourceTokens[i].IsNumericSpelling &&
                !sourceTokens[i].IsFunctionParameterSpelling)
                continue;
            string current = freshSource.Substring(freshTokens[i].Offset, freshTokens[i].Length);
            if (!string.Equals(current, sourceTokens[i].LiteralText, StringComparison.Ordinal))
                replacements.Add((freshTokens[i].Offset, freshTokens[i].Length, sourceTokens[i].LiteralText));
        }
        var builder = new StringBuilder(freshSource);
        foreach (var replacement in replacements.OrderByDescending(x => x.Offset))
            builder.Remove(replacement.Offset, replacement.Length).Insert(replacement.Offset, replacement.Text);
        string candidate = builder.ToString();
        if (sourceTokens.Any(token => token.IsFunctionParameterSpelling) ||
            freshTokens.Any(token => token.IsFunctionParameterSpelling))
        {
            var alignment = Enumerable.Range(0, sourceTokens.Count).Select(i => (SourceIndex: i, FreshIndex: i)).ToList();
            if (!ValidateParameterRestoration(preservedSource, freshSource, sourceTokens, freshTokens,
                    alignment, replacements, candidate))
                return false;
        }
        restoredSource = candidate;
        return true;
    }

    private static string BuildPresentationSourceSignature(UndertaleData project, (Dictionary<string, string> Types, Dictionary<string, int> Ids) resources, string source)
    {
        source ??= string.Empty;
        var normalized = new StringBuilder(source.Length);
        Dictionary<int, string> functionParameters = BuildPresentationFunctionParameterMap(source);
        bool lineComment = false;
        bool blockComment = false;
        bool escaped = false;
        char quote = '\0';
        for (int i = 0; i < source.Length; i++)
        {
            char c = source[i];
            char next = i + 1 < source.Length ? source[i + 1] : '\0';
            if (lineComment)
            {
                if (c == '\r' || c == '\n')
                    lineComment = false;
                continue;
            }
            if (blockComment)
            {
                if (c == '*' && next == '/')
                {
                    blockComment = false;
                    i++;
                }
                continue;
            }
            if (quote != '\0')
            {
                normalized.Append(c);
                if (escaped)
                    escaped = false;
                else if (c == '\\')
                    escaped = true;
                else if (c == quote)
                    quote = '\0';
                continue;
            }
            if (c == '/' && next == '/')
            {
                lineComment = true;
                i++;
                continue;
            }
            if (c == '/' && next == '*')
            {
                blockComment = true;
                i++;
                continue;
            }
            if (c == '"' || c == '\'')
            {
                quote = c;
                normalized.Append(c);
                continue;
            }
            if (TryParseGmlColorLiteral(source, i, out int colorLength, out int compiledColor))
            {
                normalized.Append(compiledColor.ToString(System.Globalization.CultureInfo.InvariantCulture));
                i += colorLength - 1;
                continue;
            }
            if (IsGmlIdentifierStart(c))
            {
                int start = i;
                int end = i + 1;
                while (end < source.Length && IsGmlIdentifierPart(source[end]))
                    end++;
                string identifier = source.Substring(start, end - start);
                if (functionParameters.TryGetValue(start, out string parameterCanonical))
                {
                    normalized.Append(parameterCanonical);
                    i = end - 1;
                    continue;
                }
                if (TryGetNamedGmlColorValue(identifier, out int namedColor))
                {
                    normalized.Append(namedColor.ToString(System.Globalization.CultureInfo.InvariantCulture));
                    i = end - 1;
                    continue;
                }
                if (TryGetNamedGmlBuiltinConstantValue(project, identifier, out double builtinValue))
                {
                    normalized.Append(FormatBuiltinConstantValue(builtinValue));
                    i = end - 1;
                    continue;
                }
                if (TryGetNamedGmlResourceValue(resources, source, start, end - start, identifier, out int assetId))
                {
                    normalized.Append(assetId.ToString(System.Globalization.CultureInfo.InvariantCulture));
                    i = end - 1;
                    continue;
                }
            }
            if (TryParseGmlNumericLiteral(source, i, out int numericLength, out string numericCanonical))
            {
                normalized.Append(numericCanonical);
                i += numericLength - 1;
                continue;
            }
            if (char.IsWhiteSpace(c) || IsSourceReconstructionPunctuation(c))
                continue;
            normalized.Append(c);
        }
        return Convert.ToHexStringLower(System.Security.Cryptography.SHA256.HashData(
            Encoding.UTF8.GetBytes(normalized.ToString())));
    }

    private static string MergePreservedPresentationIntoFreshSource(UndertaleData project, (Dictionary<string, string> Types, Dictionary<string, int> Ids) resources, CodeFormatting.Options formatting, string preservedSource, string freshSource)
    {
        preservedSource ??= string.Empty;
        freshSource ??= string.Empty;
        if (!string.Equals(BuildPresentationSourceSignature(project, resources, preservedSource), BuildPresentationSourceSignature(project, resources, freshSource), StringComparison.Ordinal))
            return preservedSource;

        if (!TryRestorePreservedColorSpellingsIntoFresh(project, resources, preservedSource, freshSource, out string result))
            return preservedSource;
        if (formatting.KeepComments)
            result = MergePreservedCommentsIntoFreshSource(project, resources, formatting, preservedSource, result);
        if (formatting.KeepLines || formatting.KeepIndent || formatting.KeepHorizontal || formatting.KeepMultilineArrays)
            result = MergePreservedWhitespaceIntoFreshSource(project, resources, formatting, preservedSource, result);
        return result;
    }

    private static string CommentComparisonText(PreservedCommentAnchor anchor)
    {
        string text = anchor.Text.Replace("\r\n", "\n", StringComparison.Ordinal).Replace('\r', '\n');
        if (!anchor.IsLineComment)
            text = NormalizeStandaloneCommentIndent(text, string.Empty, "\n");
        return text;
    }

    private static List<PreservedCommentAnchor> FindMissingCompiledComments(string authoredSource, string reconstructedSource)
    {
        var counts = CollectPreservedCommentAnchors(reconstructedSource)
            .GroupBy(CommentComparisonText)
            .ToDictionary(group => group.Key, group => group.Count(), StringComparer.Ordinal);
        var missing = new List<PreservedCommentAnchor>();
        foreach (PreservedCommentAnchor comment in CollectPreservedCommentAnchors(authoredSource))
        {
            string text = CommentComparisonText(comment);
            if (!counts.TryGetValue(text, out int remaining) || remaining == 0)
                missing.Add(comment);
            else
                counts[text] = remaining - 1;
        }
        return missing;
    }

    private static string BuildPresentationWhitespaceAnchorSignature(CodeFormatting.Options formatting, string source)
    {
        source ??= string.Empty;
        var anchors = new StringBuilder();
        bool escaped = false;
        char quote = '\0';
        bool commentsAsAnchors = formatting.KeepComments;
        for (int i = 0; i < source.Length; i++)
        {
            char c = source[i];
            char next = i + 1 < source.Length ? source[i + 1] : '\0';
            if (quote != '\0')
            {
                if (escaped)
                    escaped = false;
                else if (c == '\\')
                    escaped = true;
                else if (c == quote)
                    quote = '\0';
                continue;
            }
            if (c == '"' || c == '\'')
            {
                quote = c;
                continue;
            }
            if (c == '/' && next == '/')
            {
                if (commentsAsAnchors)
                    anchors.Append('L');
                int end = i + 2;
                while (end < source.Length && source[end] != '\r' && source[end] != '\n')
                    end++;
                i = Math.Max(i, end - 1);
                continue;
            }
            if (c == '/' && next == '*')
            {
                if (commentsAsAnchors)
                    anchors.Append('B');
                int end = i + 2;
                while (end + 1 < source.Length && !(source[end] == '*' && source[end + 1] == '/'))
                    end++;
                if (end + 1 < source.Length)
                    end += 2;
                else
                    end = source.Length;
                i = Math.Max(i, end - 1);
                continue;
            }
            if (IsPresentationWhitespaceAnchor(c))
                anchors.Append(c);
        }
        return anchors.ToString();
    }


    private static Dictionary<int, string> CollectPresentationWhitespaceGaps(CodeFormatting.Options formatting, string source)
    {
        var result = new Dictionary<int, string>();
        source ??= string.Empty;
        var gap = new StringBuilder();
        int semantic = 0;
        bool escaped = false;
        char quote = '\0';
        bool commentsAsAnchors = formatting.KeepComments;


        void FlushGap()
        {
            if (gap.Length == 0)
                return;
            if (result.TryGetValue(semantic, out string existing))
                result[semantic] = existing + gap.ToString();
            else
                result[semantic] = gap.ToString();
            gap.Clear();
        }


        for (int i = 0; i < source.Length; i++)
        {
            char c = source[i];
            char next = i + 1 < source.Length ? source[i + 1] : '\0';
            if (quote != '\0')
            {
                FlushGap();
                semantic++;
                if (escaped)
                    escaped = false;
                else if (c == '\\')
                    escaped = true;
                else if (c == quote)
                    quote = '\0';
                continue;
            }
            if (c == '/' && next == '/')
            {
                if (commentsAsAnchors)
                {
                    FlushGap();
                    semantic++;
                }
                int end = i + 2;
                while (end < source.Length && source[end] != '\r' && source[end] != '\n')
                    end++;
                i = Math.Max(i, end - 1);
                continue;
            }
            if (c == '/' && next == '*')
            {
                if (commentsAsAnchors)
                {
                    FlushGap();
                    semantic++;
                }
                int end = i + 2;
                while (end + 1 < source.Length && !(source[end] == '*' && source[end + 1] == '/'))
                    end++;
                if (end + 1 < source.Length)
                    end += 2;
                else
                    end = source.Length;
                i = Math.Max(i, end - 1);
                continue;
            }
            if (c == '"' || c == '\'')
            {
                FlushGap();
                quote = c;
                semantic++;
                continue;
            }
            if (char.IsWhiteSpace(c))
            {
                gap.Append(c);
                continue;
            }
            if (IsPresentationWhitespaceAnchor(c))
            {
                FlushGap();
                semantic++;
                continue;
            }
            if (IsSourceReconstructionPunctuation(c))
                continue;
            FlushGap();
            semantic++;
        }
        FlushGap();
        return result;
    }


    private static void BuildPresentationWhitespaceOffsetMaps(CodeFormatting.Options formatting, string source, out List<int> beforeSemantic, out List<int> afterSemantic)
    {
        beforeSemantic = new List<int>();
        afterSemantic = new List<int> { 0 };
        source ??= string.Empty;
        bool escaped = false;
        char quote = '\0';
        bool commentsAsAnchors = formatting.KeepComments;
        for (int i = 0; i < source.Length; i++)
        {
            char c = source[i];
            char next = i + 1 < source.Length ? source[i + 1] : '\0';
            if (quote != '\0')
            {
                beforeSemantic.Add(i);
                afterSemantic.Add(i + 1);
                if (escaped)
                    escaped = false;
                else if (c == '\\')
                    escaped = true;
                else if (c == quote)
                    quote = '\0';
                continue;
            }
            if (c == '/' && next == '/')
            {
                int end = i + 2;
                while (end < source.Length && source[end] != '\r' && source[end] != '\n')
                    end++;
                if (commentsAsAnchors)
                {
                    beforeSemantic.Add(i);
                    afterSemantic.Add(end);
                }
                i = Math.Max(i, end - 1);
                continue;
            }
            if (c == '/' && next == '*')
            {
                int end = i + 2;
                while (end + 1 < source.Length && !(source[end] == '*' && source[end + 1] == '/'))
                    end++;
                if (end + 1 < source.Length)
                    end += 2;
                else
                    end = source.Length;
                if (commentsAsAnchors)
                {
                    beforeSemantic.Add(i);
                    afterSemantic.Add(end);
                }
                i = Math.Max(i, end - 1);
                continue;
            }
            if (c == '"' || c == '\'')
            {
                beforeSemantic.Add(i);
                afterSemantic.Add(i + 1);
                quote = c;
                continue;
            }
            if (char.IsWhiteSpace(c))
                continue;
            if (IsPresentationWhitespaceAnchor(c))
            {
                beforeSemantic.Add(i);
                afterSemantic.Add(i + 1);
                continue;
            }
            if (IsSourceReconstructionPunctuation(c))
                continue;
            beforeSemantic.Add(i);
            afterSemantic.Add(i + 1);
        }
        beforeSemantic.Add(source.Length);
    }


    private static void BuildPresentationOffsetMaps(CodeFormatting.Options formatting, string source, out List<int> beforeSemantic, out List<int> afterSemantic)
    {
        beforeSemantic = new List<int>();
        afterSemantic = new List<int> { 0 };
        source ??= string.Empty;
        bool escaped = false;
        char quote = '\0';
        bool lineComment = false;
        bool blockComment = false;
        for (int i = 0; i < source.Length; i++)
        {
            char c = source[i];
            char next = i + 1 < source.Length ? source[i + 1] : '\0';
            if (lineComment)
            {
                if (c == '\r' || c == '\n')
                    lineComment = false;
                continue;
            }
            if (blockComment)
            {
                if (c == '*' && next == '/')
                {
                    blockComment = false;
                    i++;
                }
                continue;
            }
            if (quote != '\0')
            {
                beforeSemantic.Add(i);
                afterSemantic.Add(i + 1);
                if (escaped)
                    escaped = false;
                else if (c == '\\')
                    escaped = true;
                else if (c == quote)
                    quote = '\0';
                continue;
            }
            if (c == '/' && next == '/')
            {
                lineComment = true;
                i++;
                continue;
            }
            if (c == '/' && next == '*')
            {
                blockComment = true;
                i++;
                continue;
            }
            if (c == '"' || c == '\'')
            {
                beforeSemantic.Add(i);
                afterSemantic.Add(i + 1);
                quote = c;
                continue;
            }
            if (char.IsWhiteSpace(c) || IsSourceReconstructionPunctuation(c))
                continue;
            beforeSemantic.Add(i);
            afterSemantic.Add(i + 1);
        }
        beforeSemantic.Add(source.Length);
    }


    private static int CountPresentationLineBreaks(string text)
    {
        if (string.IsNullOrEmpty(text))
            return 0;
        int count = 0;
        for (int i = 0; i < text.Length; i++)
        {
            if (text[i] == '\r')
            {
                count++;
                if (i + 1 < text.Length && text[i + 1] == '\n')
                    i++;
            }
            else if (text[i] == '\n')
            {
                count++;
            }
        }
        return count;
    }


    private static string GetPresentationIndent(string text)
    {
        if (string.IsNullOrEmpty(text))
            return string.Empty;
        int lastLf = text.LastIndexOf('\n');
        int lastCr = text.LastIndexOf('\r');
        int start = Math.Max(lastLf, lastCr) + 1;
        int end = start;
        while (end < text.Length && (text[end] == ' ' || text[end] == '\t'))
            end++;
        return text.Substring(start, end - start);
    }


    private static bool SegmentContainsReconstructionPunctuation(string text)
    {
        if (string.IsNullOrEmpty(text))
            return false;
        foreach (char c in text)
            if (IsSourceReconstructionPunctuation(c))
                return true;
        return false;
    }


    private static string CollapsePresentationNewlines(string segment)
    {
        if (string.IsNullOrEmpty(segment) || (segment.IndexOf('\r') < 0 && segment.IndexOf('\n') < 0))
            return segment ?? string.Empty;
        var builder = new StringBuilder(segment.Length);
        bool pendingSpace = false;
        foreach (char c in segment)
        {
            if (char.IsWhiteSpace(c))
            {
                pendingSpace = true;
                continue;
            }
            if (pendingSpace && builder.Length > 0 && !char.IsWhiteSpace(builder[builder.Length - 1]))
                builder.Append(' ');
            pendingSpace = false;
            builder.Append(c);
        }
        if (pendingSpace && builder.Length > 0)
            builder.Append(' ');
        return builder.ToString();
    }


    private static void SplitPresentationGap(string gap, out string syntax, out List<string> whitespaceSlots)
    {
        gap ??= string.Empty;
        var syntaxBuilder = new StringBuilder();
        var whitespace = new List<string>();
        var current = new StringBuilder();
        foreach (char c in gap)
        {
            if (char.IsWhiteSpace(c))
            {
                current.Append(c);
                continue;
            }

            whitespace.Add(current.ToString());
            current.Clear();
            syntaxBuilder.Append(c);
        }
        whitespace.Add(current.ToString());
        syntax = syntaxBuilder.ToString();
        whitespaceSlots = whitespace;
    }


    private static int FirstPresentationLineBreak(string text)
    {
        if (string.IsNullOrEmpty(text))
            return -1;
        for (int i = 0; i < text.Length; i++)
            if (text[i] == '\r' || text[i] == '\n')
                return i;
        return -1;
    }


    private static List<(int Start, int End)> array_literal_ranges(string source)
    {
        var ranges = new List<(int Start, int End)>();
        if (string.IsNullOrEmpty(source))
            return ranges;
        var stack = new Stack<(int Open, bool IsLiteral, bool HasBreak)>();
        char quote = '\0';
        bool verbatim = false;
        bool escaped = false;
        bool blockComment = false;
        bool lineComment = false;
        char lastNonSpace = '\0';
        for (int i = 0; i < source.Length; i++)
        {
            char c = source[i];
            char next = i + 1 < source.Length ? source[i + 1] : '\0';
            bool isBreak = c == '\r' || c == '\n';
            if (isBreak && stack.Count > 0)
            {
                var updated = new List<(int Open, bool IsLiteral, bool HasBreak)>(stack.Count);
                while (stack.Count > 0)
                {
                    var frame = stack.Pop();
                    updated.Add((frame.Open, frame.IsLiteral, true));
                }
                for (int k = updated.Count - 1; k >= 0; k--)
                    stack.Push(updated[k]);
            }
            if (lineComment)
            {
                if (isBreak)
                    lineComment = false;
                continue;
            }
            if (blockComment)
            {
                if (c == '*' && next == '/')
                {
                    blockComment = false;
                    i++;
                }
                continue;
            }
            if (quote != '\0')
            {
                if (verbatim)
                {
                    if (c == quote)
                    {
                        quote = '\0';
                        verbatim = false;
                        lastNonSpace = '"';
                    }
                }
                else if (escaped)
                    escaped = false;
                else if (c == '\\')
                    escaped = true;
                else if (c == quote)
                {
                    quote = '\0';
                    lastNonSpace = '"';
                }
                continue;
            }
            if (c == '/' && next == '/')
            {
                lineComment = true;
                i++;
                continue;
            }
            if (c == '/' && next == '*')
            {
                blockComment = true;
                i++;
                continue;
            }
            if (c == '@' && (next == '"' || next == '\''))
            {
                verbatim = true;
                quote = next;
                i++;
                continue;
            }
            if (c == '"' || c == '\'')
            {
                quote = c;
                escaped = false;
                continue;
            }
            if (c == '[')
            {
                bool isIndexer = char.IsLetterOrDigit(lastNonSpace) || lastNonSpace is '_' or ')' or ']';
                stack.Push((i + 1, !isIndexer, false));
                lastNonSpace = c;
                continue;
            }
            if (c == ']' && stack.Count > 0)
            {
                var frame = stack.Pop();
                if (frame.IsLiteral && frame.HasBreak)
                    ranges.Add((frame.Open, i));
                lastNonSpace = c;
                continue;
            }
            if (!char.IsWhiteSpace(c))
                lastNonSpace = c;
        }
        return ranges;
    }

    private static bool in_ranges(List<(int Start, int End)> ranges, int start, int end)
    {
        if (ranges == null || ranges.Count == 0)
            return false;
        for (int i = 0; i < ranges.Count; i++)
        {
            if (start >= ranges[i].Start && end <= ranges[i].End)
                return true;
        }
        return false;
    }

    private static string RestorePresentationLineSpacingOnly(string freshWhitespace, string preservedWhitespace, string newline, bool allow_inserted_breaks = false)
    {
        freshWhitespace ??= string.Empty;
        preservedWhitespace ??= string.Empty;
        int preservedBreaks = CountPresentationLineBreaks(preservedWhitespace);
        int freshBreaks = CountPresentationLineBreaks(freshWhitespace);
        if (preservedBreaks == freshBreaks || preservedBreaks == 0 || (!allow_inserted_breaks && freshBreaks == 0))
            return freshWhitespace;

        string prefix = string.Empty;
        string indent = string.Empty;
        if (freshBreaks > 0)
        {
            int firstBreak = FirstPresentationLineBreak(freshWhitespace);
            if (firstBreak > 0)
                prefix = freshWhitespace.Substring(0, firstBreak);
            indent = GetPresentationIndent(freshWhitespace);
        }
        else
            indent = GetPresentationIndent(preservedWhitespace);

        return prefix + string.Concat(Enumerable.Repeat(newline, preservedBreaks)) + indent;
    }


    private static string RestorePresentationIndentationOnly(string freshWhitespace, string preservedWhitespace)
    {
        freshWhitespace ??= string.Empty;
        preservedWhitespace ??= string.Empty;
        if (CountPresentationLineBreaks(freshWhitespace) == 0 ||
            CountPresentationLineBreaks(preservedWhitespace) == 0)
            return freshWhitespace;

        int lastLf = freshWhitespace.LastIndexOf('\n');
        int lastCr = freshWhitespace.LastIndexOf('\r');
        int start = Math.Max(lastLf, lastCr) + 1;
        int end = start;
        while (end < freshWhitespace.Length &&
               (freshWhitespace[end] == ' ' || freshWhitespace[end] == '\t'))
            end++;
        return freshWhitespace.Substring(0, start) +
               GetPresentationIndent(preservedWhitespace) +
               freshWhitespace.Substring(end);
    }


    private static string RestorePresentationHorizontalSpacingOnly(string freshWhitespace, string preservedWhitespace)
    {
        freshWhitespace ??= string.Empty;
        preservedWhitespace ??= string.Empty;
        if (CountPresentationLineBreaks(freshWhitespace) != 0 ||
            CountPresentationLineBreaks(preservedWhitespace) != 0)
            return freshWhitespace;
        return preservedWhitespace;
    }


    private static string RewritePresentationGap(CodeFormatting.Options formatting, string freshGap, string preservedGap, string newline, bool allowIndentation, bool keep_array_breaks = false)
    {
        freshGap ??= string.Empty;
        preservedGap ??= string.Empty;

        SplitPresentationGap(freshGap, out string freshSyntax, out List<string> freshWhitespace);
        SplitPresentationGap(preservedGap, out string preservedSyntax, out List<string> preservedWhitespace);

        if (!string.Equals(freshSyntax, preservedSyntax, StringComparison.Ordinal) ||
            freshWhitespace.Count != preservedWhitespace.Count)
            return freshGap;

        for (int i = 0; i < freshWhitespace.Count; i++)
        {
            string slot = freshWhitespace[i];
            string authored = preservedWhitespace[i];

            if (formatting.KeepLines || keep_array_breaks)
                slot = RestorePresentationLineSpacingOnly(slot, authored, newline, keep_array_breaks);
            if ((allowIndentation && formatting.KeepIndent) || keep_array_breaks)
                slot = RestorePresentationIndentationOnly(slot, authored);
            if (formatting.KeepHorizontal)
                slot = RestorePresentationHorizontalSpacingOnly(slot, authored);

            freshWhitespace[i] = slot;
        }

        var builder = new StringBuilder(freshGap.Length + 16);
        for (int i = 0; i < freshSyntax.Length; i++)
        {
            builder.Append(freshWhitespace[i]);
            builder.Append(freshSyntax[i]);
        }
        builder.Append(freshWhitespace[freshWhitespace.Count - 1]);
        return builder.ToString();
    }


    private static bool TryGetLeadingIndentAt(string source, int offset, out string indent)
    {
        indent = string.Empty;
        if (offset < 0 || offset >= source.Length)
            return false;
        int start = offset;
        while (start > 0 && (source[start - 1] == ' ' || source[start - 1] == '\t'))
            start--;
        if (start != 0 && source[start - 1] != '\r' && source[start - 1] != '\n')
            return false;
        indent = source.Substring(start, offset - start);
        return true;
    }

    private static int PresentationIndentWidth(CodeFormatting.Options formatting, string indent)
    {
        int width = 0;
        int tabSize = Math.Max(1, formatting.TabSize);
        foreach (char c in indent)
            width += c == '\t' ? tabSize - (width % tabSize) : 1;
        return width;
    }

    private static bool HasCompatiblePresentationIndentation(CodeFormatting.Options formatting, 
        string preservedSource, string freshSource,
        List<int> preservedBefore, List<int> preservedAfter,
        List<int> freshBefore, List<int> freshAfter)
    {
        if (preservedBefore.Count != freshBefore.Count ||
            preservedAfter.Count != freshAfter.Count)
            return false;

        var widths = new SortedDictionary<int, int>();
        for (int i = 0; i + 1 < freshBefore.Count; i++)
        {
            int oldStart = preservedBefore[i];
            int newStart = freshBefore[i];
            int oldEnd = preservedAfter[i + 1];
            int newEnd = freshAfter[i + 1];
            if (oldEnd - oldStart != newEnd - newStart ||
                !preservedSource.AsSpan(oldStart, oldEnd - oldStart)
                    .SequenceEqual(freshSource.AsSpan(newStart, newEnd - newStart)))
                return false;
            if (!TryGetLeadingIndentAt(freshSource, newStart, out string nativeIndent))
                continue;
            if (!TryGetLeadingIndentAt(preservedSource, oldStart, out string authoredIndent))
                return false;

            int nativeWidth = PresentationIndentWidth(formatting, nativeIndent);
            int authoredWidth = PresentationIndentWidth(formatting, authoredIndent);
            if (widths.TryGetValue(nativeWidth, out int previous))
            {
                if (previous != authoredWidth)
                    return false;
            }
            else
                widths[nativeWidth] = authoredWidth;
        }

        int lastAuthored = -1;
        foreach (int width in widths.Values)
        {
            if (width <= lastAuthored)
                return false;
            lastAuthored = width;
        }
        return widths.Count > 0;
    }

    private static string MergePreservedWhitespaceIntoFreshSource(UndertaleData project, (Dictionary<string, string> Types, Dictionary<string, int> Ids) resources, CodeFormatting.Options formatting, string preservedSource, string freshSource)
    {
        preservedSource ??= string.Empty;
        freshSource ??= string.Empty;
        if (!string.Equals(BuildPresentationSourceSignature(project, resources, preservedSource), BuildPresentationSourceSignature(project, resources, freshSource), StringComparison.Ordinal))
            return freshSource;
        if (!string.Equals(BuildPresentationWhitespaceAnchorSignature(formatting, preservedSource), BuildPresentationWhitespaceAnchorSignature(formatting, freshSource), StringComparison.Ordinal))
            return freshSource;

        BuildPresentationWhitespaceOffsetMaps(formatting, preservedSource,
            out List<int> preservedBeforeSemantic, out List<int> preservedAfterSemantic);
        BuildPresentationWhitespaceOffsetMaps(formatting, freshSource,
            out List<int> freshBeforeSemantic, out List<int> freshAfterSemantic);

        int preservedSemanticLength = Math.Max(0, preservedBeforeSemantic.Count - 1);
        int freshSemanticLength = Math.Max(0, freshBeforeSemantic.Count - 1);
        if (preservedSemanticLength != freshSemanticLength)
            return freshSource;
        bool allowIndentation = HasCompatiblePresentationIndentation(formatting, 
            preservedSource, freshSource, preservedBeforeSemantic, preservedAfterSemantic,
            freshBeforeSemantic, freshAfterSemantic);

        string newline = freshSource.Contains("\r\n", StringComparison.Ordinal) ? "\r\n" : "\n";
        var arrayRanges = formatting.KeepMultilineArrays ? array_literal_ranges(preservedSource) : null;
        var replacements = new List<(int Start, int Length, string Text)>();

        for (int semantic = 0; semantic <= freshSemanticLength; semantic++)
        {
            if (semantic >= preservedAfterSemantic.Count || semantic >= preservedBeforeSemantic.Count ||
                semantic >= freshAfterSemantic.Count || semantic >= freshBeforeSemantic.Count)
                continue;

            int preservedStart = Math.Max(0, Math.Min(preservedAfterSemantic[semantic], preservedSource.Length));
            int preservedEnd = Math.Max(preservedStart, Math.Min(preservedBeforeSemantic[semantic], preservedSource.Length));
            int freshStart = Math.Max(0, Math.Min(freshAfterSemantic[semantic], freshSource.Length));
            int freshEnd = Math.Max(freshStart, Math.Min(freshBeforeSemantic[semantic], freshSource.Length));

            string preservedGap = preservedSource.Substring(preservedStart, preservedEnd - preservedStart);
            string freshGap = freshSource.Substring(freshStart, freshEnd - freshStart);
            bool keepArrayBreaks = arrayRanges != null && in_ranges(arrayRanges, preservedStart, preservedEnd);
            string rewritten = RewritePresentationGap(formatting, freshGap, preservedGap, newline, allowIndentation, keepArrayBreaks);
            if (!string.Equals(rewritten, freshGap, StringComparison.Ordinal))
                replacements.Add((freshStart, freshEnd - freshStart, rewritten));
        }

        var builder = new StringBuilder(freshSource);
        foreach (var replacement in replacements.OrderByDescending(x => x.Start))
            builder.Remove(replacement.Start, replacement.Length).Insert(replacement.Start, replacement.Text);
        return builder.ToString();
    }


    private static int AdvanceInlineCommentInsertion(string source, int after, int before)
    {
        int limit = Math.Max(after, Math.Min(before, source?.Length ?? 0));
        int i = Math.Max(0, Math.Min(after, limit));
        while (i < limit)
        {
            char c = source[i];
            if (c == '\r' || c == '\n')
                break;
            if (char.IsWhiteSpace(c) || IsSourceReconstructionPunctuation(c))
            {
                i++;
                continue;
            }
            break;
        }
        return i;
    }

    private static (int Offset, string Text) BuildInlineCommentInsertion(string source, int after, int before,
        string text, bool isLineComment, bool hasCodeAfter, string newline)
    {
        int offset = AdvanceInlineCommentInsertion(source, after, before);
        if (!isLineComment)
            return (offset, " " + text + (hasCodeAfter ? " " : ""));
        int remaining = offset;
        while (remaining < source.Length && (source[remaining] == ' ' || source[remaining] == '\t'))
            remaining++;
        if (remaining >= source.Length || source[remaining] == '\r' || source[remaining] == '\n')
            return (offset, " " + text);
        int lineStart = offset > 0 ? source.LastIndexOf('\n', offset - 1) + 1 : 0;
        int indentEnd = lineStart;
        while (indentEnd < source.Length && (source[indentEnd] == ' ' || source[indentEnd] == '\t'))
            indentEnd++;
        return (lineStart, source.Substring(lineStart, indentEnd - lineStart) + text + newline);
    }

    private static string MergePreservedCommentsIntoFreshSource(UndertaleData project, (Dictionary<string, string> Types, Dictionary<string, int> Ids) resources, CodeFormatting.Options formatting, string preservedSource, string freshSource)
    {
        preservedSource ??= string.Empty;
        freshSource ??= string.Empty;
        if (!ContainsGmlComment(preservedSource))
            return freshSource;

        if (!string.Equals(BuildPresentationSourceSignature(project, resources, preservedSource), BuildPresentationSourceSignature(project, resources, freshSource), StringComparison.Ordinal))
            return freshSource;

        List<PreservedCommentAnchor> anchors = CollectPreservedCommentAnchors(preservedSource);
        if (anchors.Count == 0)
            return freshSource;

        BuildPresentationOffsetMaps(formatting, freshSource, out List<int> beforeSemantic, out List<int> afterSemantic);
        int semanticLength = Math.Max(0, beforeSemantic.Count - 1);
        var existingComments = new CommentCounter();
        foreach (PreservedCommentAnchor existing in CollectPreservedCommentAnchors(freshSource))
            existingComments.Add(existing.Text, existing.SemanticOffset, -1);
        var insertions = new List<(int Offset, string Text, int Ordinal)>();
        string newline = freshSource.Contains("\r\n", StringComparison.Ordinal) ? "\r\n" : "\n";

        foreach (PreservedCommentAnchor anchor in anchors)
        {
            if (existingComments.Consume(anchor.Text, anchor.SemanticOffset, -1))
                continue;
            int semantic = Math.Max(0, Math.Min(anchor.SemanticOffset, semanticLength));
            int before = semantic < semanticLength ? beforeSemantic[semantic] : freshSource.Length;
            int after = semantic > 0 && semantic < afterSemantic.Count ? afterSemantic[semantic] : 0;
            int insertionOffset;
            string insertionText;

            if (anchor.HasCodeBeforeOnLine)
            {
                (insertionOffset, insertionText) = BuildInlineCommentInsertion(freshSource,
                    Math.Max(0, Math.Min(after, freshSource.Length)), Math.Max(0, Math.Min(before, freshSource.Length)),
                    anchor.Text, anchor.IsLineComment, anchor.HasCodeAfterOnLine, newline);
            }
            else if (anchor.HasCodeAfterOnLine)
            {
                insertionOffset = Math.Max(0, Math.Min(before, freshSource.Length));
                insertionText = anchor.Text + " ";
            }
            else
            {
                insertionOffset = Math.Max(0, Math.Min(before, freshSource.Length));
                int lineStart = insertionOffset > 0 ? freshSource.LastIndexOf('\n', Math.Max(0, insertionOffset - 1)) + 1 : 0;
                string indent = string.Empty;
                int q = lineStart;
                while (q < freshSource.Length && q < insertionOffset && (freshSource[q] == ' ' || freshSource[q] == '\t'))
                    q++;
                if (q > lineStart)
                    indent = freshSource.Substring(lineStart, q - lineStart);

                insertionOffset = lineStart;
                string commentText = NormalizeStandaloneCommentIndent(anchor.Text, indent, newline);
                insertionText = indent + commentText + newline;
            }

            insertions.Add((insertionOffset, insertionText, anchor.Ordinal));
        }

        var builder = new StringBuilder(freshSource);
        foreach (var insertion in insertions.OrderByDescending(x => x.Offset).ThenByDescending(x => x.Ordinal))
            builder.Insert(insertion.Offset, insertion.Text);
        string merged = builder.ToString();
        return BuildCommentSourceSignature(merged) == BuildCommentSourceSignature(freshSource)
            ? merged : freshSource;
    }

    private static string NormalizeStandaloneCommentIndent(string commentText, string indent, string newline)
    {
        if (string.IsNullOrEmpty(commentText))
            return commentText ?? string.Empty;
        string normalized = commentText.Replace("\r\n", "\n", StringComparison.Ordinal).Replace('\r', '\n');
        string[] lines = normalized.Split('\n');
        if (lines.Length <= 1)
            return normalized;

        string commonIndent = null;
        for (int i = 1; i < lines.Length; i++)
        {
            if (string.IsNullOrWhiteSpace(lines[i]))
                continue;
            int length = 0;
            while (length < lines[i].Length && (lines[i][length] == ' ' || lines[i][length] == '\t'))
                length++;
            string lineIndent = lines[i].Substring(0, length);
            if (commonIndent == null)
            {
                commonIndent = lineIndent;
                continue;
            }
            int shared = 0;
            int max = Math.Min(commonIndent.Length, lineIndent.Length);
            while (shared < max && commonIndent[shared] == lineIndent[shared])
                shared++;
            commonIndent = commonIndent.Substring(0, shared);
            if (commonIndent.Length == 0)
                break;
        }
        commonIndent ??= string.Empty;

        var builder = new StringBuilder();
        builder.Append(lines[0]);
        for (int i = 1; i < lines.Length; i++)
        {
            builder.Append(newline);
            string line = lines[i];
            if (line.Length == 0)
                continue;
            if (commonIndent.Length > 0 && line.StartsWith(commonIndent, StringComparison.Ordinal))
                line = line.Substring(commonIndent.Length);
            if (line.Length > 0)
                builder.Append(indent);
            builder.Append(line);
        }
        return builder.ToString();
    }

    private static List<PreservedCommentAnchor> CollectPreservedCommentAnchors(string source)
    {
        var result = new List<PreservedCommentAnchor>();
        if (string.IsNullOrEmpty(source))
            return result;

        int semantic = 0;
        bool escaped = false;
        char quote = '\0';
        int ordinal = 0;
        for (int i = 0; i < source.Length; i++)
        {
            char c = source[i];
            char next = i + 1 < source.Length ? source[i + 1] : '\0';
            if (quote != '\0')
            {
                semantic++;
                if (escaped)
                    escaped = false;
                else if (c == '\\')
                    escaped = true;
                else if (c == quote)
                    quote = '\0';
                continue;
            }
            if (c == '"' || c == '\'')
            {
                quote = c;
                semantic++;
                continue;
            }
            if (c == '/' && (next == '/' || next == '*'))
            {
                int start = i;
                bool lineComment = next == '/';
                int end;
                if (lineComment)
                {
                    end = i + 2;
                    while (end < source.Length && source[end] != '\r' && source[end] != '\n')
                        end++;
                }
                else
                {
                    end = i + 2;
                    while (end + 1 < source.Length && !(source[end] == '*' && source[end + 1] == '/'))
                        end++;
                    if (end + 1 < source.Length)
                        end += 2;
                    else
                        end = source.Length;
                }

                int lineStart = source.LastIndexOf('\n', Math.Max(0, start - 1));
                lineStart = lineStart < 0 ? 0 : lineStart + 1;
                bool beforeCode = false;
                for (int p = lineStart; p < start; p++)
                {
                    if (!char.IsWhiteSpace(source[p]))
                    {
                        beforeCode = true;
                        break;
                    }
                }

                int lineEnd = source.IndexOf('\n', end);
                if (lineEnd < 0)
                    lineEnd = source.Length;
                bool afterCode = false;
                if (!lineComment)
                {
                    for (int p = end; p < lineEnd; p++)
                    {
                        if (!char.IsWhiteSpace(source[p]))
                        {
                            afterCode = true;
                            break;
                        }
                    }
                }

                result.Add(new PreservedCommentAnchor
                {
                    SemanticOffset = semantic,
                    SourceOffset = start,
                    SourceEnd = end,
                    Text = source.Substring(start, Math.Max(0, end - start)),
                    HasCodeBeforeOnLine = beforeCode,
                    HasCodeAfterOnLine = afterCode,
                    IsLineComment = lineComment,
                    Ordinal = ordinal++
                });
                i = Math.Max(i, end - 1);
                continue;
            }
            if (!char.IsWhiteSpace(c) && !IsSourceReconstructionPunctuation(c))
                semantic++;
        }
        return result;
    }

    private static void BuildSemanticOffsetMaps(string source, out List<int> beforeSemantic, out List<int> afterSemantic)
    {
        beforeSemantic = new List<int>();
        afterSemantic = new List<int> { 0 };
        source ??= string.Empty;
        bool escaped = false;
        char quote = '\0';
        bool lineComment = false;
        bool blockComment = false;
        for (int i = 0; i < source.Length; i++)
        {
            char c = source[i];
            char next = i + 1 < source.Length ? source[i + 1] : '\0';
            if (lineComment)
            {
                if (c == '\r' || c == '\n')
                    lineComment = false;
                continue;
            }
            if (blockComment)
            {
                if (c == '*' && next == '/')
                {
                    blockComment = false;
                    i++;
                }
                continue;
            }
            if (quote != '\0')
            {
                beforeSemantic.Add(i);
                afterSemantic.Add(i + 1);
                if (escaped)
                    escaped = false;
                else if (c == '\\')
                    escaped = true;
                else if (c == quote)
                    quote = '\0';
                continue;
            }
            if (c == '/' && next == '/')
            {
                lineComment = true;
                i++;
                continue;
            }
            if (c == '/' && next == '*')
            {
                blockComment = true;
                i++;
                continue;
            }
            if (c == '"' || c == '\'')
            {
                beforeSemantic.Add(i);
                afterSemantic.Add(i + 1);
                quote = c;
                continue;
            }
            if (!char.IsWhiteSpace(c))
            {
                beforeSemantic.Add(i);
                afterSemantic.Add(i + 1);
            }
        }
        beforeSemantic.Add(source.Length);
    }

    private static void BuildAssetSemanticOffsetMap(string source, out List<int> beforeSemantic)
    {
        beforeSemantic = new List<int>();
        source ??= string.Empty;
        bool lineComment = false, blockComment = false, escaped = false;
        char quote = '\0';
        for (int i = 0; i < source.Length; i++)
        {
            char c = source[i];
            char next = i + 1 < source.Length ? source[i + 1] : '\0';
            if (lineComment)
            {
                if (c == '\r' || c == '\n')
                    lineComment = false;
                continue;
            }
            if (blockComment)
            {
                if (c == '*' && next == '/')
                {
                    blockComment = false;
                    i++;
                }
                continue;
            }
            if (quote != '\0')
            {
                beforeSemantic.Add(i);
                if (escaped)
                    escaped = false;
                else if (c == '\\')
                    escaped = true;
                else if (c == quote)
                    quote = '\0';
                continue;
            }
            if (c == '/' && next == '/')
            {
                lineComment = true;
                i++;
                continue;
            }
            if (c == '/' && next == '*')
            {
                blockComment = true;
                i++;
                continue;
            }
            if (c == '"' || c == '\'')
            {
                beforeSemantic.Add(i);
                quote = c;
                continue;
            }
            if (!char.IsWhiteSpace(c) && !IsSourceReconstructionPunctuation(c))
                beforeSemantic.Add(i);
        }
        beforeSemantic.Add(source.Length);
    }

    private static List<AssetNameToken> TokenizeAssetNameSource(string source)
    {
        source ??= string.Empty;
        var result = new List<AssetNameToken>();
        bool lineComment = false, blockComment = false, escaped = false;
        char quote = '\0';
        int quoteStart = -1;
        for (int i = 0; i < source.Length;)
        {
            char c = source[i];
            char next = i + 1 < source.Length ? source[i + 1] : '\0';
            if (lineComment)
            {
                if (c == '\r' || c == '\n')
                    lineComment = false;
                i++;
                continue;
            }
            if (blockComment)
            {
                if (c == '*' && next == '/')
                {
                    blockComment = false;
                    i += 2;
                }
                else
                    i++;
                continue;
            }
            if (quote != '\0')
            {
                if (escaped)
                    escaped = false;
                else if (c == '\\')
                    escaped = true;
                else if (c == quote)
                {
                    int length = i - quoteStart + 1;
                    result.Add(new AssetNameToken { Text = "<string>", Offset = quoteStart, Length = length });
                    quote = '\0';
                    quoteStart = -1;
                }
                i++;
                continue;
            }
            if (c == '/' && next == '/')
            {
                lineComment = true;
                i += 2;
                continue;
            }
            if (c == '/' && next == '*')
            {
                blockComment = true;
                i += 2;
                continue;
            }
            if (c == '"' || c == '\'')
            {
                quote = c;
                quoteStart = i;
                i++;
                continue;
            }
            if (char.IsWhiteSpace(c) || IsSourceReconstructionPunctuation(c))
            {
                i++;
                continue;
            }
            if (IsGmlIdentifierStart(c))
            {
                int start = i++;
                while (i < source.Length && IsGmlIdentifierPart(source[i]))
                    i++;
                result.Add(new AssetNameToken { Text = source.Substring(start, i - start), Offset = start, Length = i - start });
                continue;
            }
            if (char.IsDigit(c))
            {
                int start = i++;
                while (i < source.Length && (char.IsLetterOrDigit(source[i]) || source[i] == '.' || source[i] == '_'))
                    i++;
                result.Add(new AssetNameToken { Text = source.Substring(start, i - start), Offset = start, Length = i - start });
                continue;
            }
            i++;
        }
        return result;
    }

    private static string BuildAssetAnchorContext(List<AssetNameToken> tokens, int tokenIndex, bool left)
    {
        const int ContextTokenCount = 4;
        if (tokens == null || tokenIndex < 0 || tokenIndex >= tokens.Count)
            return string.Empty;
        var parts = new List<string>();
        if (left)
        {
            int start = Math.Max(0, tokenIndex - ContextTokenCount);
            for (int i = start; i < tokenIndex; i++)
                parts.Add(tokens[i].Text ?? string.Empty);
        }
        else
        {
            int end = Math.Min(tokens.Count, tokenIndex + 1 + ContextTokenCount);
            for (int i = tokenIndex + 1; i < end; i++)
                parts.Add(tokens[i].Text ?? string.Empty);
        }
        return string.Join("\u001F", parts);
    }

    private static int FindAssetAnchorTokenIndex(List<AssetNameToken> tokens, PreservedAssetNameAnchor anchor,
        HashSet<int> usedTokenOffsets, Dictionary<string, List<int>> tokenIndicesByText)
    {
        if (tokens == null || anchor == null || tokenIndicesByText == null)
            return -1;
        string idText = anchor.AssetId.ToString(System.Globalization.CultureInfo.InvariantCulture);
        if (!tokenIndicesByText.TryGetValue(idText, out var candidates))
            return -1;

        int firstExact = -1, firstLeft = -1, firstRight = -1;
        int leftCount = 0, rightCount = 0;
        foreach (int i in candidates)
        {
            AssetNameToken token = tokens[i];
            if (usedTokenOffsets != null && usedTokenOffsets.Contains(token.Offset))
                continue;
            string left = BuildAssetAnchorContext(tokens, i, true);
            string right = BuildAssetAnchorContext(tokens, i, false);
            bool leftMatch = string.IsNullOrEmpty(anchor.LeftContext) || string.Equals(left, anchor.LeftContext, StringComparison.Ordinal);
            bool rightMatch = string.IsNullOrEmpty(anchor.RightContext) || string.Equals(right, anchor.RightContext, StringComparison.Ordinal);
            if (leftMatch && rightMatch && firstExact < 0)
                firstExact = i;
            if (!string.IsNullOrEmpty(anchor.LeftContext) && leftMatch)
            {
                if (firstLeft < 0)
                    firstLeft = i;
                leftCount++;
            }
            if (!string.IsNullOrEmpty(anchor.RightContext) && rightMatch)
            {
                if (firstRight < 0)
                    firstRight = i;
                rightCount++;
            }
        }
        if (firstExact >= 0)
            return firstExact;
        if (leftCount == 1)
            return firstLeft;
        if (rightCount == 1)
            return firstRight;
        return -1;
    }

    private static bool IsAssetNamePreservationEligible(string cleanSource, int start, int length)
    {
        if (string.IsNullOrEmpty(cleanSource) || start < 0 || length <= 0 || start + length > cleanSource.Length)
            return false;

        int previous = PreviousNonWhitespace(cleanSource, start - 1);
        return previous < 0 || cleanSource[previous] != '.';
    }

    private static int PreviousNonWhitespace(string text, int index)
    {
        while (index >= 0 && char.IsWhiteSpace(text[index]))
            index--;
        return index;
    }

    private static bool AssetAnchorStillMatchesProject((Dictionary<string, string> Types, Dictionary<string, int> Ids) resources, PreservedAssetNameAnchor anchor, UndertaleData data)
    {
        if (anchor == null || data == null || string.IsNullOrEmpty(anchor.Name) || string.IsNullOrEmpty(anchor.Type))
            return false;

        return resources.Types.TryGetValue(anchor.Name, out string type) &&
               string.Equals(type, anchor.Type, StringComparison.Ordinal) &&
               resources.Ids.TryGetValue(anchor.Name, out int id) && id == anchor.AssetId;
    }

    private static string asset_names_restore((Dictionary<string, string> Types, Dictionary<string, int> Ids) resources, string freshSource, PreservedAssetNameSource record, UndertaleData data, out int restored_count)
    {
        restored_count = 0;
        freshSource ??= string.Empty;
        if (record == null || data == null || record.Anchors.Count == 0)
            return freshSource;

        List<AssetNameToken> tokens = TokenizeAssetNameSource(freshSource);
        var tokenIndicesByText = new Dictionary<string, List<int>>(StringComparer.Ordinal);
        for (int i = 0; i < tokens.Count; i++)
        {
            string text = tokens[i].Text;
            if (!tokenIndicesByText.TryGetValue(text, out var positions))
            {
                positions = new List<int>();
                tokenIndicesByText[text] = positions;
            }
            positions.Add(i);
        }
        var usedOffsets = new HashSet<int>();
        var replacements = new List<(int Offset, int Length, string Name)>();
        List<int> legacySemanticOffsets = null;
        foreach (var anchor in record.Anchors)
        {
            if (!AssetAnchorStillMatchesProject(resources, anchor, data))
                continue;

            int tokenIndex = record.HasContext ? FindAssetAnchorTokenIndex(tokens, anchor, usedOffsets, tokenIndicesByText) : -1;
            if (tokenIndex < 0)
            {
                if (!string.IsNullOrEmpty(anchor.LeftContext) || !string.IsNullOrEmpty(anchor.RightContext))
                    continue;
                if (legacySemanticOffsets == null)
                    BuildAssetSemanticOffsetMap(freshSource, out legacySemanticOffsets);
                if (anchor.SemanticOffset < 0 || anchor.SemanticOffset >= legacySemanticOffsets.Count - 1)
                    continue;
                int legacyOffset = legacySemanticOffsets[anchor.SemanticOffset];
                string legacyId = anchor.AssetId.ToString(System.Globalization.CultureInfo.InvariantCulture);
                if (legacyOffset < 0 || usedOffsets.Contains(legacyOffset) ||
                    !tokenIndicesByText.TryGetValue(legacyId, out var legacyCandidates) ||
                    !legacyCandidates.Any(index => tokens[index].Offset == legacyOffset))
                    continue;
                replacements.Add((legacyOffset, legacyId.Length, anchor.Name));
                usedOffsets.Add(legacyOffset);
                continue;
            }

            AssetNameToken token = tokens[tokenIndex];
            replacements.Add((token.Offset, token.Length, anchor.Name));
            usedOffsets.Add(token.Offset);
        }

        restored_count = replacements.Count;
        if (replacements.Count == 0)
            return freshSource;
        var builder = new StringBuilder(freshSource);
        foreach (var replacement in replacements.OrderByDescending(x => x.Offset))
            builder.Remove(replacement.Offset, replacement.Length).Insert(replacement.Offset, replacement.Name);
        return builder.ToString();
    }

    private static bool TryBuildNumericSourceFromRestoredAssetNames((Dictionary<string, string> Types, Dictionary<string, int> Ids) resources, string source, PreservedAssetNameSource record, UndertaleData data, out string numericized)
    {
        numericized = source ?? string.Empty;
        if (record == null || data == null || record.Anchors.Count == 0)
            return false;

        List<AssetNameToken> tokens = TokenizeAssetNameSource(numericized);
        var replacements = new List<(int Offset, int Length, string Text)>();
        var usedOffsets = new HashSet<int>();
        foreach (var anchor in record.Anchors)
        {
            if (!AssetAnchorStillMatchesProject(resources, anchor, data))
                continue;
            for (int i = 0; i < tokens.Count; i++)
            {
                AssetNameToken token = tokens[i];
                if (usedOffsets.Contains(token.Offset) || !string.Equals(token.Text, anchor.Name, StringComparison.Ordinal))
                    continue;
                string left = BuildAssetAnchorContext(tokens, i, true);
                string right = BuildAssetAnchorContext(tokens, i, false);
                if ((!string.IsNullOrEmpty(anchor.LeftContext) && !string.Equals(left, anchor.LeftContext, StringComparison.Ordinal)) ||
                    (!string.IsNullOrEmpty(anchor.RightContext) && !string.Equals(right, anchor.RightContext, StringComparison.Ordinal)))
                    continue;
                replacements.Add((token.Offset, token.Length, anchor.AssetId.ToString(System.Globalization.CultureInfo.InvariantCulture)));
                usedOffsets.Add(token.Offset);
                break;
            }
        }
        if (replacements.Count == 0)
            return false;
        var builder = new StringBuilder(numericized);
        foreach (var replacement in replacements.OrderByDescending(x => x.Offset))
            builder.Remove(replacement.Offset, replacement.Length).Insert(replacement.Offset, replacement.Text);
        numericized = builder.ToString();
        return true;
    }

    private static bool ContainsGmlComment(string source)
    {
        if (string.IsNullOrEmpty(source))
            return false;
        bool escaped = false;
        char quote = '\0';
        for (int i = 0; i < source.Length - 1; i++)
        {
            char c = source[i];
            char next = source[i + 1];
            if (quote != '\0')
            {
                if (escaped)
                    escaped = false;
                else if (c == '\\')
                    escaped = true;
                else if (c == quote)
                    quote = '\0';
                continue;
            }
            if (c == '"' || c == '\'')
            {
                quote = c;
                continue;
            }
            if (c == '/' && (next == '/' || next == '*'))
                return true;
        }
        return false;
    }

    internal static string merge_compiled_source(UndertaleData project, string authored, string fresh, CodeFormatting.Options formatting,
        IReadOnlyDictionary<string, string> macros = null)
    {
        if (CodeFormatting.ContainsMacro(authored) || macros != null)
            return CodeFormatting.NormalizeMacroSource(authored, fresh, formatting, macros);

        var resources = build_resource_lookup(project);
        string source = GmlTernaryAnalysis.Normalize(authored);
        if (formatting.KeepNames)
        {
            var record = asset_names_build(project, resources, source);
            if (record != null)
                fresh = asset_names_restore(resources, fresh, record, project, out _);
        }

        string result = MergeCanonicalPlaintextCore(project, resources, formatting, source, fresh, trustedSameCompiledCode: true);
        result = GmlTernaryAnalysis.SimplifyRedundantParentheses(result);
        if (formatting.OmitConditionParentheses)
            result = GmlTernaryAnalysis.OmitConditionParentheses(result);
        return result;
    }

    private static List<(int SourceIndex, int FreshIndex)> BuildPresentationTokenAlignment(
        List<ColorSourceToken> sourceTokens, List<ColorSourceToken> freshTokens)
    {
        var result = new List<(int SourceIndex, int FreshIndex)>();
        int n = sourceTokens?.Count ?? 0;
        int m = freshTokens?.Count ?? 0;
        if (n == 0 || m == 0)
            return result;

        int max = n + m;
        int editLimit = Math.Min(max, 2048);
        int offset = editLimit + 2;
        int width = (editLimit * 2) + 5;
        var v = Enumerable.Repeat(-1, width).ToArray();
        v[offset + 1] = 0;
        var trace = new List<int[]>();
        int completedDepth = -1;

        bool EqualAt(int a, int b) =>
            string.Equals(sourceTokens[a].CanonicalText, freshTokens[b].CanonicalText,
                StringComparison.Ordinal);

        for (int d = 0; d <= editLimit; d++)
        {
            trace.Add((int[])v.Clone());
            for (int k = -d; k <= d; k += 2)
            {
                int index = offset + k;
                int x;
                if (k == -d || (k != d && v[index - 1] < v[index + 1]))
                    x = v[index + 1];
                else
                    x = v[index - 1] + 1;
                if (x < 0)
                    x = 0;
                int y = x - k;
                while (x < n && y < m && y >= 0 && EqualAt(x, y))
                {
                    x++;
                    y++;
                }
                v[index] = x;
                if (x >= n && y >= m)
                {
                    completedDepth = d;
                    break;
                }
            }
            if (completedDepth >= 0)
                break;
        }

        if (completedDepth < 0)
            return result;

        int bx = n;
        int by = m;
        for (int d = completedDepth; d > 0; d--)
        {
            int[] previous = trace[d];
            int k = bx - by;
            int index = offset + k;
            int previousK;
            if (k == -d || (k != d && previous[index - 1] < previous[index + 1]))
                previousK = k + 1;
            else
                previousK = k - 1;
            int previousX = previous[offset + previousK];
            if (previousX < 0)
                previousX = 0;
            int previousY = previousX - previousK;

            while (bx > previousX && by > previousY)
            {
                result.Add((bx - 1, by - 1));
                bx--;
                by--;
            }
            bx = previousX;
            by = previousY;
        }
        while (bx > 0 && by > 0 &&
               string.Equals(sourceTokens[bx - 1].CanonicalText,
                   freshTokens[by - 1].CanonicalText, StringComparison.Ordinal))
        {
            result.Add((bx - 1, by - 1));
            bx--;
            by--;
        }

        result.Reverse();
        return result;
    }

    private static string RestorePreservedSpellingsIntoFreshAligned(UndertaleData project, (Dictionary<string, string> Types, Dictionary<string, int> Ids) resources, string preservedSource, string freshSource)
    {
        preservedSource ??= string.Empty;
        freshSource ??= string.Empty;
        List<ColorSourceToken> sourceTokens = TokenizeColorSource(project, resources, preservedSource);
        List<ColorSourceToken> freshTokens = TokenizeColorSource(project, resources, freshSource);
        List<(int SourceIndex, int FreshIndex)> alignment =
            BuildPresentationTokenAlignment(sourceTokens, freshTokens);
        if (alignment.Count == 0)
            return sourceTokens.Any(token => token.IsFunctionParameterSpelling) ||
                   freshTokens.Any(token => token.IsFunctionParameterSpelling) ? preservedSource : freshSource;

        var replacements = new List<(int Offset, int Length, string Text)>();
        foreach (var pair in alignment)
        {
            ColorSourceToken source = sourceTokens[pair.SourceIndex];
            ColorSourceToken fresh = freshTokens[pair.FreshIndex];
            if (!source.IsColorSpelling && !source.IsBuiltinConstantSpelling &&
                !source.IsResourceSpelling && !source.IsNumericSpelling &&
                !source.IsFunctionParameterSpelling)
                continue;
            if (!string.Equals(source.CanonicalText, fresh.CanonicalText, StringComparison.Ordinal))
                continue;
            string current = freshSource.Substring(fresh.Offset, fresh.Length);
            if (!string.Equals(current, source.LiteralText, StringComparison.Ordinal))
                replacements.Add((fresh.Offset, fresh.Length, source.LiteralText));
        }

        var builder = new StringBuilder(freshSource);
        foreach (var replacement in replacements.OrderByDescending(x => x.Offset))
            builder.Remove(replacement.Offset, replacement.Length).Insert(replacement.Offset, replacement.Text);
        string candidate = builder.ToString();
        return ValidateParameterRestoration(preservedSource, freshSource, sourceTokens, freshTokens,
            alignment, replacements, candidate) ? candidate : preservedSource;
    }

    private static string MergePreservedWhitespaceIntoFreshAligned(UndertaleData project, (Dictionary<string, string> Types, Dictionary<string, int> Ids) resources, CodeFormatting.Options formatting, string preservedSource, string freshSource)
    {
        if (!formatting.KeepLines &&
            !formatting.KeepIndent &&
            !formatting.KeepHorizontal &&
            !formatting.KeepMultilineArrays)
            return freshSource ?? string.Empty;

        preservedSource ??= string.Empty;
        freshSource ??= string.Empty;
        List<ColorSourceToken> sourceTokens = TokenizeColorSource(project, resources, preservedSource);
        List<ColorSourceToken> freshTokens = TokenizeColorSource(project, resources, freshSource);
        List<(int SourceIndex, int FreshIndex)> alignment =
            BuildPresentationTokenAlignment(sourceTokens, freshTokens);
        if (alignment.Count == 0)
            return freshSource;

        string newline = freshSource.Contains("\r\n", StringComparison.Ordinal) ? "\r\n" : "\n";
        var arrayRanges = formatting.KeepMultilineArrays ? array_literal_ranges(preservedSource) : null;
        var replacements = new List<(int Start, int Length, string Text)>();

        void AddGap(int sourceStart, int sourceEnd, int freshStart, int freshEnd)
        {
            if (sourceStart < 0 || sourceEnd < sourceStart || sourceEnd > preservedSource.Length ||
                freshStart < 0 || freshEnd < freshStart || freshEnd > freshSource.Length)
                return;
            string sourceGap = preservedSource.Substring(sourceStart, sourceEnd - sourceStart);
            string freshGap = freshSource.Substring(freshStart, freshEnd - freshStart);
            if (ContainsGmlComment(sourceGap) || ContainsGmlComment(freshGap))
                return;
            bool keepArrayBreaks = arrayRanges != null && in_ranges(arrayRanges, sourceStart, sourceEnd);
            string rewritten = RewritePresentationGap(formatting, freshGap, sourceGap, newline, allowIndentation: false, keepArrayBreaks);
            if (!string.Equals(rewritten, freshGap, StringComparison.Ordinal))
                replacements.Add((freshStart, freshEnd - freshStart, rewritten));
        }

        var first = alignment[0];
        if (first.SourceIndex == 0 && first.FreshIndex == 0)
            AddGap(0, sourceTokens[0].Offset, 0, freshTokens[0].Offset);

        for (int i = 0; i + 1 < alignment.Count; i++)
        {
            var left = alignment[i];
            var right = alignment[i + 1];
            if (right.SourceIndex != left.SourceIndex + 1 ||
                right.FreshIndex != left.FreshIndex + 1)
                continue;
            ColorSourceToken sourceLeft = sourceTokens[left.SourceIndex];
            ColorSourceToken sourceRight = sourceTokens[right.SourceIndex];
            ColorSourceToken freshLeft = freshTokens[left.FreshIndex];
            ColorSourceToken freshRight = freshTokens[right.FreshIndex];
            AddGap(sourceLeft.Offset + sourceLeft.Length, sourceRight.Offset,
                freshLeft.Offset + freshLeft.Length, freshRight.Offset);
        }

        var last = alignment[alignment.Count - 1];
        if (last.SourceIndex == sourceTokens.Count - 1 &&
            last.FreshIndex == freshTokens.Count - 1)
        {
            ColorSourceToken sourceLast = sourceTokens[last.SourceIndex];
            ColorSourceToken freshLast = freshTokens[last.FreshIndex];
            AddGap(sourceLast.Offset + sourceLast.Length, preservedSource.Length,
                freshLast.Offset + freshLast.Length, freshSource.Length);
        }

        if (replacements.Count == 0)
            return freshSource;
        var builder = new StringBuilder(freshSource);
        foreach (var replacement in replacements.OrderByDescending(x => x.Start))
            builder.Remove(replacement.Start, replacement.Length).Insert(replacement.Start, replacement.Text);
        return builder.ToString();
    }

    private static (int Previous, int Next) FindCommentNeighborTokens(
        List<ColorSourceToken> tokens, PreservedCommentAnchor comment)
    {
        int low = 0, high = tokens.Count;
        while (low < high)
        {
            int middle = low + ((high - low) / 2);
            if (tokens[middle].Offset < comment.SourceEnd)
                low = middle + 1;
            else
                high = middle;
        }
        int previous = low - 1;
        if (previous >= 0 &&
            tokens[previous].Offset + tokens[previous].Length > comment.SourceOffset)
            previous = -1;
        return (previous, low < tokens.Count ? low : -1);
    }

    private static string MergePreservedCommentsIntoFreshAligned(UndertaleData project, (Dictionary<string, string> Types, Dictionary<string, int> Ids) resources, CodeFormatting.Options formatting, string preservedSource, string freshSource)
    {
        preservedSource ??= string.Empty;
        freshSource ??= string.Empty;
        if (!formatting.KeepComments || !ContainsGmlComment(preservedSource))
            return freshSource;

        List<PreservedCommentAnchor> comments = CollectPreservedCommentAnchors(preservedSource);
        List<ColorSourceToken> sourceTokens = TokenizeColorSource(project, resources, preservedSource);
        List<ColorSourceToken> freshTokens = TokenizeColorSource(project, resources, freshSource);
        List<(int SourceIndex, int FreshIndex)> alignment =
            BuildPresentationTokenAlignment(sourceTokens, freshTokens);
        if (comments.Count == 0 || alignment.Count == 0)
            return freshSource;

        var sourceToFresh = alignment.ToDictionary(x => x.SourceIndex, x => x.FreshIndex);
        var existingComments = new CommentCounter();
        foreach (PreservedCommentAnchor existing in CollectPreservedCommentAnchors(freshSource))
        {
            var (previous, next) = FindCommentNeighborTokens(freshTokens, existing);
            existingComments.Add(existing.Text, previous, next);
        }
        var insertions = new List<(int Offset, string Text, int Ordinal)>();
        string newline = freshSource.Contains("\r\n", StringComparison.Ordinal) ? "\r\n" : "\n";

        foreach (PreservedCommentAnchor comment in comments)
        {
            var (previousSource, nextSource) = FindCommentNeighborTokens(sourceTokens, comment);
            int previousFresh = previousSource >= 0 && sourceToFresh.TryGetValue(previousSource, out int pf) ? pf : -1;
            int nextFresh = nextSource >= 0 && sourceToFresh.TryGetValue(nextSource, out int nf) ? nf : -1;
            if (previousFresh < 0 && nextFresh < 0)
                continue;
            if (previousFresh >= 0 && nextFresh >= 0 && previousFresh >= nextFresh)
                continue;
            if (existingComments.Consume(comment.Text, previousFresh, nextFresh))
                continue;

            int insertionOffset;
            string insertionText;
            if (comment.HasCodeBeforeOnLine && previousFresh >= 0)
            {
                ColorSourceToken previous = freshTokens[previousFresh];
                int after = previous.Offset + previous.Length;
                int before = nextFresh >= 0 ? freshTokens[nextFresh].Offset : freshSource.Length;
                (insertionOffset, insertionText) = BuildInlineCommentInsertion(freshSource, after, before,
                    comment.Text, comment.IsLineComment, comment.HasCodeAfterOnLine, newline);
            }
            else if (comment.HasCodeAfterOnLine && nextFresh >= 0)
            {
                insertionOffset = freshTokens[nextFresh].Offset;
                insertionText = comment.Text + " ";
            }
            else
            {
                int anchorOffset = nextFresh >= 0
                    ? freshTokens[nextFresh].Offset
                    : freshTokens[previousFresh].Offset + freshTokens[previousFresh].Length;
                int lineStart = anchorOffset > 0
                    ? freshSource.LastIndexOf('\n', Math.Max(0, anchorOffset - 1)) + 1
                    : 0;
                string indent = string.Empty;
                int q = lineStart;
                while (q < freshSource.Length && q < anchorOffset &&
                       (freshSource[q] == ' ' || freshSource[q] == '\t'))
                    q++;
                if (q > lineStart)
                    indent = freshSource.Substring(lineStart, q - lineStart);
                insertionOffset = lineStart;
                insertionText = indent + NormalizeStandaloneCommentIndent(comment.Text, indent, newline) + newline;
            }

            insertions.Add((insertionOffset, insertionText, comment.Ordinal));
        }

        if (insertions.Count == 0)
            return freshSource;
        var builder = new StringBuilder(freshSource);
        foreach (var insertion in insertions.OrderByDescending(x => x.Offset).ThenByDescending(x => x.Ordinal))
            builder.Insert(insertion.Offset, insertion.Text);
        string merged = builder.ToString();
        return BuildCommentSourceSignature(merged) == BuildCommentSourceSignature(freshSource)
            ? merged : freshSource;
    }

    private static string MergeTrustedCompiledPresentationIntoFreshSource(UndertaleData project, (Dictionary<string, string> Types, Dictionary<string, int> Ids) resources, CodeFormatting.Options formatting, string preservedSource, string freshSource)
    {
        string result = freshSource ?? string.Empty;
        result = MergePreservedWhitespaceIntoFreshAligned(project, resources, formatting, preservedSource, result);
        result = RestorePreservedSpellingsIntoFreshAligned(project, resources, preservedSource, result);
        if (string.Equals(result, preservedSource, StringComparison.Ordinal))
            return result;
        result = MergePreservedCommentsIntoFreshAligned(project, resources, formatting, preservedSource, result);
        return result;
    }

    private static string RetainCompiledAuthoredComments(UndertaleData project, (Dictionary<string, string> Types, Dictionary<string, int> Ids) resources, CodeFormatting.Options formatting, string authoredSource, string reconstructedSource)
    {
        if (!formatting.KeepComments || !ContainsGmlComment(authoredSource))
            return reconstructedSource;

        var missing = FindMissingCompiledComments(authoredSource, reconstructedSource);
        if (missing.Count == 0)
            return reconstructedSource;

        List<ColorSourceToken> authoredTokens = TokenizeColorSource(project, resources, authoredSource);
        List<ColorSourceToken> freshTokens = TokenizeColorSource(project, resources, reconstructedSource);
        var alignment = BuildPresentationTokenAlignment(authoredTokens, freshTokens);
        string newline = reconstructedSource.Contains("\r\n", StringComparison.Ordinal) ? "\r\n" : "\n";
        string signature = BuildCommentSourceSignature(reconstructedSource);
        var insertions = new List<(int Offset, string Text, int Ordinal)>();
        foreach (var comment in missing)
        {
            var (previous, next) = FindCommentNeighborTokens(authoredTokens, comment);
            int anchor = -1;
            foreach (var match in alignment)
            {
                if (match.SourceIndex <= previous)
                    anchor = match.FreshIndex;
                if (next >= 0 && match.SourceIndex >= next)
                {
                    anchor = match.FreshIndex;
                    break;
                }
            }

            int offset = reconstructedSource.Length;
            string indent = string.Empty;
            if (anchor >= 0 && anchor < freshTokens.Count)
            {
                int tokenOffset = freshTokens[anchor].Offset;
                offset = tokenOffset == 0 ? 0 : reconstructedSource.LastIndexOf('\n', tokenOffset - 1) + 1;
                int indentEnd = offset;
                while (indentEnd < reconstructedSource.Length &&
                       (reconstructedSource[indentEnd] == ' ' || reconstructedSource[indentEnd] == '\t'))
                    indentEnd++;
                indent = reconstructedSource.Substring(offset, indentEnd - offset);
            }
            string prefix = offset > 0 && reconstructedSource[offset - 1] != '\n' ? newline : string.Empty;
            insertions.Add((offset, prefix + indent + NormalizeStandaloneCommentIndent(comment.Text, indent, newline) + newline, comment.Ordinal));
        }

        var result = new StringBuilder(reconstructedSource);
        foreach (var insertion in insertions.OrderByDescending(x => x.Offset).ThenByDescending(x => x.Ordinal))
            result.Insert(insertion.Offset, insertion.Text);
        string candidate = result.ToString();
        if (BuildCommentSourceSignature(candidate) == signature &&
            FindMissingCompiledComments(authoredSource, candidate).Count == 0)
            return candidate;

        result = new StringBuilder(reconstructedSource);
        if (result.Length > 0 && result[result.Length - 1] != '\n')
            result.Append(newline);
        foreach (var comment in missing)
            result.Append(comment.Text).Append(newline);
        candidate = result.ToString();
        if (BuildCommentSourceSignature(candidate) == signature &&
            FindMissingCompiledComments(authoredSource, candidate).Count == 0)
            return candidate;

        System.Diagnostics.Debug.WriteLine("[MMMT compile formatting] Could not preserve comments safely.");
        return authoredSource;
    }

    private static string MergeCanonicalPlaintextCore(UndertaleData project, (Dictionary<string, string> Types, Dictionary<string, int> Ids) resources, CodeFormatting.Options formatting, string preservedSource, string freshSource, bool trustedSameCompiledCode)
    {
        preservedSource ??= string.Empty;
        freshSource ??= string.Empty;
        bool containsEnum = trustedSameCompiledCode &&
            Regex.IsMatch(GmlLexicalText.MaskCommentsAndStrings(preservedSource, true),
                @"(?<![A-Za-z0-9_])enum\s+[A-Za-z_][A-Za-z0-9_]*\s*\{");
        bool containsCompound = trustedSameCompiledCode && formatting.NormalizeWordOperators &&
            formatting.PreserveAndThenOperator &&
            GmlAndThenNormalization.ContainsCompoundOperator(preservedSource);
        bool samePresentation = string.Equals(BuildPresentationSourceSignature(project, resources, preservedSource),
            BuildPresentationSourceSignature(project, resources, freshSource), StringComparison.Ordinal);
        if (containsCompound || (containsEnum && !samePresentation))
            return CodeFormatting.NormalizeProtectedSource(preservedSource, freshSource,
                formatting.KeepHorizontal, formatting.KeepIndent,
                formatting.KeepLines);
        if (!samePresentation)
            return trustedSameCompiledCode
                ? RetainCompiledAuthoredComments(project, resources, formatting, preservedSource,
                    MergeTrustedCompiledPresentationIntoFreshSource(project, resources, formatting, preservedSource, freshSource))
                : preservedSource;


        if (!TryRestorePreservedColorSpellingsIntoFresh(project, resources, preservedSource, freshSource, out string result))
            return trustedSameCompiledCode
                ? RetainCompiledAuthoredComments(project, resources, formatting, preservedSource,
                    MergeTrustedCompiledPresentationIntoFreshSource(project, resources, formatting, preservedSource, freshSource))
                : preservedSource;
        if (formatting.KeepComments)
            result = MergePreservedCommentsIntoFreshSource(project, resources, formatting, preservedSource, result);
        if (formatting.KeepLines || formatting.KeepIndent || formatting.KeepHorizontal || formatting.KeepMultilineArrays)
            result = MergePreservedWhitespaceIntoFreshSource(project, resources, formatting, preservedSource, result);
        if (!trustedSameCompiledCode)
            return result;
        string verified = RetainCompiledAuthoredComments(project, resources, formatting, preservedSource, result);
        if (string.Equals(verified, preservedSource, StringComparison.Ordinal) &&
            !string.Equals(result, preservedSource, StringComparison.Ordinal))
            return RetainCompiledAuthoredComments(project, resources, formatting, preservedSource,
                MergeTrustedCompiledPresentationIntoFreshSource(project, resources, formatting, preservedSource, freshSource));
        return verified;
    }


    private static PreservedAssetNameSource asset_names_build(UndertaleData project, (Dictionary<string, string> Types, Dictionary<string, int> Ids) resources, string source)
    {
        if (string.IsNullOrEmpty(source) || project == null)
            return null;
        string clean = GmlLexicalText.MaskCommentsAndStrings(source, true);
        var matches = new List<(int Start, int Length, string Name, string Type, int AssetId)>();
        foreach (Match match in Regex.Matches(clean, @"\b[A-Za-z_][A-Za-z0-9_]*\b"))
        {
            string name = match.Value;
            if (!resources.Types.TryGetValue(name, out string type) ||
                !resources.Ids.TryGetValue(name, out int assetId) ||
                type == "Asset.GMScript" ||
                !IsAssetNamePreservationEligible(clean, match.Index, match.Length))
                continue;
            matches.Add((match.Index, match.Length, name, type, assetId));
        }
        if (matches.Count == 0)
            return null;

        var builder = new StringBuilder(source.Length);
        var placed = new List<(int SourceOffset, string Name, string Type, int AssetId)>();
        int cursor = 0;
        foreach (var match in matches.OrderBy(x => x.Start))
        {
            builder.Append(source, cursor, match.Start - cursor);
            int placedOffset = builder.Length;
            builder.Append(match.AssetId.ToString(System.Globalization.CultureInfo.InvariantCulture));
            placed.Add((placedOffset, match.Name, match.Type, match.AssetId));
            cursor = match.Start + match.Length;
        }
        builder.Append(source, cursor, source.Length - cursor);
        string numericSource = builder.ToString();
        List<AssetNameToken> tokens = TokenizeAssetNameSource(numericSource);
        var tokenIndicesByOffset = new Dictionary<int, int>(tokens.Count);
        for (int i = 0; i < tokens.Count; i++)
            tokenIndicesByOffset[tokens[i].Offset] = i;
        BuildAssetSemanticOffsetMap(numericSource, out List<int> semanticOffsets);
        int semanticCursor = 0;

        var record = new PreservedAssetNameSource
        {
            Signature = BuildPresentationSourceSignature(project, resources, numericSource),
            HasContext = true
        };
        var ordinals = new Dictionary<string, int>(StringComparer.Ordinal);
        foreach (var item in placed)
        {
            string idText = item.AssetId.ToString(System.Globalization.CultureInfo.InvariantCulture);
            if (!tokenIndicesByOffset.TryGetValue(item.SourceOffset, out int tokenIndex) ||
                !string.Equals(tokens[tokenIndex].Text, idText, StringComparison.Ordinal))
                continue;
            while (semanticCursor < semanticOffsets.Count - 1 &&
                   semanticOffsets[semanticCursor] < item.SourceOffset)
                semanticCursor++;
            string left = BuildAssetAnchorContext(tokens, tokenIndex, true);
            string right = BuildAssetAnchorContext(tokens, tokenIndex, false);
            string ordinalKey = item.AssetId.ToString(System.Globalization.CultureInfo.InvariantCulture) + "\u001E" + left + "\u001E" + right;
            int ordinal = ordinals.TryGetValue(ordinalKey, out int seen) ? seen : 0;
            ordinals[ordinalKey] = ordinal + 1;
            record.Anchors.Add(new PreservedAssetNameAnchor
            {
                SemanticOffset = semanticCursor,
                AssetId = item.AssetId,
                Name = item.Name,
                Type = item.Type,
                LeftContext = left,
                RightContext = right,
                ContextOrdinal = ordinal
            });
        }
        return record.Anchors.Count > 0 ? record : null;
    }

}
