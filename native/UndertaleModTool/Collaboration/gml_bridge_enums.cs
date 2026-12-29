using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using UndertaleModLib.Compiler;


namespace UndertaleModTool.Collaboration
{
    internal sealed class gml_bridge_enums
    {
        private sealed record Member(string Name, long Value);
        private sealed record EnumDef(string Name, IReadOnlyList<Member> Members);
        private sealed record EnumBlock(string Name, int Start, int End);

        private readonly Dictionary<string, EnumDef> helperEnums;

        private gml_bridge_enums(Dictionary<string, EnumDef> helperEnums)
        {
            this.helperEnums = helperEnums;
        }

        internal static gml_bridge_enums Load(string root)
        {
            string manifestPath = baseline_check.SafePath(root, ProjectState.BridgeDirectoryName + "/manifest.json");
            if (!File.Exists(manifestPath))
                throw new InvalidOperationException(
                    "This Collaboration workspace has no completed GameMaker Bridge manifest.");

            using var document = JsonDocument.Parse(File.ReadAllText(manifestPath, Encoding.UTF8));
            var output = new Dictionary<string, EnumDef>(StringComparer.Ordinal);
            if (!document.RootElement.TryGetProperty("HelperEnums", out JsonElement enumsElement) ||
                enumsElement.ValueKind == JsonValueKind.Null)
                return new gml_bridge_enums(output);
            if (enumsElement.ValueKind != JsonValueKind.Array)
                throw new InvalidOperationException("GameMaker Bridge helper-enum metadata is malformed.");

            foreach (JsonElement enumElement in enumsElement.EnumerateArray())
            {
                if (!enumElement.TryGetProperty("Name", out JsonElement nameElement))
                    throw new InvalidOperationException("GameMaker Bridge helper enum has no name.");
                string name = nameElement.GetString();
                if (!IsIdentifier(name) || output.ContainsKey(name))
                    throw new InvalidOperationException(
                        "GameMaker Bridge helper enum metadata has an invalid or duplicate name: " +
                        (name ?? "(null)"));

                var members = new List<Member>();
                var memberNames = new HashSet<string>(StringComparer.Ordinal);
                if (enumElement.TryGetProperty("Members", out JsonElement membersElement) &&
                    membersElement.ValueKind != JsonValueKind.Null)
                {
                    if (membersElement.ValueKind != JsonValueKind.Array)
                        throw new InvalidOperationException(
                            "GameMaker Bridge helper enum members are malformed: " + name);
                    foreach (JsonElement memberElement in membersElement.EnumerateArray())
                    {
                        string memberName = memberElement.TryGetProperty("Name", out JsonElement memberNameElement)
                            ? memberNameElement.GetString() : null;
                        if (!IsIdentifier(memberName) || !memberNames.Add(memberName))
                            throw new InvalidOperationException(
                                "GameMaker Bridge helper enum has an invalid or duplicate member: " +
                                name + "." + (memberName ?? "(null)"));
                        if (!memberElement.TryGetProperty("Value", out JsonElement valueElement) ||
                            !valueElement.TryGetInt64(out long value))
                            throw new InvalidOperationException(
                                "GameMaker Bridge helper enum member has no valid value: " +
                                name + "." + memberName);
                        members.Add(new Member(memberName, value));
                    }
                }
                output.Add(name, new EnumDef(name, members));
            }

            return new gml_bridge_enums(output);
        }

        internal string ProjectForWorkspace(string source)
        {
            source ??= string.Empty;
            if (helperEnums.Count == 0)
                return source;

            List<EnumBlock> blocks = FindEnumBlocks(source);
            bool removed = false;
            for (int i = blocks.Count - 1; i >= 0; i--)
            {
                if (!helperEnums.ContainsKey(blocks[i].Name))
                    continue;
                source = source.Remove(blocks[i].Start, blocks[i].End - blocks[i].Start);
                removed = true;
            }
            if (!removed)
                return source;

            string normalized = source.TrimEnd('\r', '\n');
            return normalized.Length == 0 ? string.Empty : normalized + "\n";
        }

        internal string PrepareStandalone(string source, string relativePath)
        {
            source ??= string.Empty;
            string searchable = MaskCommentsAndStrings(source);
            var localDeclarations = new HashSet<string>(
                FindEnumBlocks(source).Select(block => block.Name), StringComparer.Ordinal);
            var required = new List<EnumDef>();

            foreach (EnumDef helper in helperEnums.Values.OrderBy(x => x.Name, StringComparer.Ordinal))
            {
                MatchCollection references = Regex.Matches(searchable,
                    @"\b" + Regex.Escape(helper.Name) + @"\s*\.\s*([A-Za-z_][A-Za-z0-9_]*)\b");
                if (references.Count == 0 || localDeclarations.Contains(helper.Name))
                    continue;

                var knownMembers = new HashSet<string>(helper.Members.Select(x => x.Name),
                    StringComparer.Ordinal);
                foreach (Match reference in references)
                {
                    string member = reference.Groups[1].Value;
                    if (!knownMembers.Contains(member))
                        throw new InvalidOperationException(
                            "Collaboration GML references a Bridge helper enum member that is not " +
                            "present in the local Bridge manifest: " + helper.Name + "." + member +
                            " (" + relativePath + "). Refresh/export the workspace before applying it.");
                }
                required.Add(helper);
            }

            if (!localDeclarations.Contains("UnknownEnum") &&
                Regex.IsMatch(searchable, @"\bUnknownEnum\s*\.\s*[A-Za-z_][A-Za-z0-9_]*\b") &&
                !helperEnums.ContainsKey("UnknownEnum"))
                throw new InvalidOperationException(
                    "Collaboration GML references UnknownEnum, but this workspace has no Bridge " +
                    "helper-enum metadata to restore it (" + relativePath + "). Apply was refused " +
                    "before compiling the WIN.");

            if (required.Count == 0)
                return source;

            var builder = new StringBuilder(source.TrimEnd('\r', '\n'));
            if (builder.Length > 0)
                builder.AppendLine().AppendLine();
            for (int i = 0; i < required.Count; i++)
            {
                AppendEnum(builder, required[i]);
                if (i + 1 < required.Count)
                    builder.AppendLine();
            }
            return builder.ToString();
        }

        private static void AppendEnum(StringBuilder builder, EnumDef helper)
        {
            builder.Append("enum ").Append(helper.Name).AppendLine();
            builder.AppendLine("{");
            for (int i = 0; i < helper.Members.Count; i++)
            {
                Member member = helper.Members[i];
                builder.Append("    ").Append(member.Name).Append(" = ").Append(member.Value);
                if (i + 1 < helper.Members.Count)
                    builder.Append(',');
                builder.AppendLine();
            }
            builder.AppendLine("}");
        }

        private static List<EnumBlock> FindEnumBlocks(string source)
        {
            var blocks = new List<EnumBlock>();
            if (string.IsNullOrEmpty(source))
                return blocks;

            MatchCollection starts = Regex.Matches(source,
                @"(?m)^[ \t]*enum\s+([A-Za-z_][A-Za-z0-9_]*)\s*\{");
            foreach (Match start in starts)
            {
                int open = source.IndexOf('{', start.Index);
                if (open < 0)
                    continue;

                int depth = 0;
                bool lineComment = false, blockComment = false, escaped = false;
                char quote = '\0';
                int close = -1;
                for (int i = open; i < source.Length; i++)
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
                        continue;
                    }
                    if (c == '{')
                        depth++;
                    else if (c == '}')
                    {
                        depth--;
                        if (depth == 0)
                        {
                            close = i;
                            break;
                        }
                    }
                }
                if (close < 0)
                    continue;

                int end = close + 1;
                while (end < source.Length && (source[end] == ' ' || source[end] == '\t'))
                    end++;
                if (end < source.Length && source[end] == ';')
                    end++;
                while (end < source.Length && (source[end] == '\r' || source[end] == '\n'))
                    end++;
                blocks.Add(new EnumBlock(start.Groups[1].Value, start.Index, end));
            }
            return blocks;
        }

        private static string MaskCommentsAndStrings(string source) =>
            GmlLexicalText.MaskCommentsAndStrings(source, false);

        private static bool IsIdentifier(string value)
        {
            if (string.IsNullOrEmpty(value) ||
                !(char.IsLetter(value[0]) || value[0] == '_'))
                return false;
            for (int i = 1; i < value.Length; i++)
                if (!(char.IsLetterOrDigit(value[i]) || value[i] == '_'))
                    return false;
            return true;
        }
    }
}
