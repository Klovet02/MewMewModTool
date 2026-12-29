using System;
using System.Collections.Generic;
using System.Linq;

internal static class NativeFunctionDeclarationGuard
{
    internal const string RequiresRenameMode =
        "This replacement renames a function. Enable \"Rename functions\" to update its compiled entries.";
    internal const string UnsafeRename =
        "This function rename could not be matched to its existing FUNC, CODE, and SCPT entries. No changes were made.";

    internal static void validate(
        IEnumerable<(string Before, string After)> sources,
        IReadOnlyDictionary<string, string> registeredRenames,
        bool renameFunctions)
    {
        ArgumentNullException.ThrowIfNull(sources);
        ArgumentNullException.ThrowIfNull(registeredRenames);
        var observed = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach (var (before, after) in sources)
        {
            if (before == null || after == null)
                throw new InvalidOperationException(UnsafeRename);
            string[] oldNames = named_functions(before).ToArray();
            string[] newNames = named_functions(after).ToArray();
            if (oldNames.SequenceEqual(newNames, StringComparer.Ordinal))
                continue;
            if (!renameFunctions)
                throw new InvalidOperationException(RequiresRenameMode);
            if (oldNames.Length != newNames.Length)
                throw new InvalidOperationException(UnsafeRename);
            for (int i = 0; i < oldNames.Length; i++)
            {
                string oldName = oldNames[i];
                string newName = newNames[i];
                if (string.Equals(oldName, newName, StringComparison.Ordinal))
                    continue;
                if (!registeredRenames.TryGetValue(oldName, out string? expected) ||
                    !string.Equals(expected, newName, StringComparison.Ordinal) ||
                    !observed.TryAdd(oldName, newName))
                    throw new InvalidOperationException(UnsafeRename);
            }
        }

        if (renameFunctions && (observed.Count != registeredRenames.Count ||
            registeredRenames.Any(entry =>
                !observed.TryGetValue(entry.Key, out string? actual) ||
                !string.Equals(actual, entry.Value, StringComparison.Ordinal))))
            throw new InvalidOperationException(UnsafeRename);
    }

    private static IEnumerable<string> named_functions(string source)
    {
        int position = 0;
        while (position < source.Length)
        {
            skip_trivia(source, ref position);
            if (position >= source.Length)
                yield break;
            if (is_quote(source[position]))
            {
                skip_string(source, ref position);
                continue;
            }
            if (!identifier_start(source[position]))
            {
                position++;
                continue;
            }
            string token = read_identifier(source, ref position);
            if (!string.Equals(token, "function", StringComparison.Ordinal))
                continue;

            int probe = position;
            skip_trivia(source, ref probe);
            if (probe >= source.Length || !identifier_start(source[probe]))
                continue;
            string name = read_identifier(source, ref probe);
            skip_trivia(source, ref probe);
            if (probe < source.Length && source[probe] == '(')
                yield return name;
        }
    }

    private static bool identifier_start(char c) =>
        c == '_' || char.IsLetter(c);

    private static bool identifier_part(char c) =>
        identifier_start(c) || char.IsDigit(c);

    private static string read_identifier(string source, ref int position)
    {
        int start = position++;
        while (position < source.Length && identifier_part(source[position]))
            position++;
        return source.Substring(start, position - start);
    }

    private static bool is_quote(char c) =>
        c == '"' || c == '\'' || c == (char)96;

    private static void skip_trivia(string source, ref int position)
    {
        while (position < source.Length)
        {
            if (char.IsWhiteSpace(source[position]))
            {
                position++;
                continue;
            }
            if (position + 1 < source.Length && source[position] == '/' &&
                source[position + 1] == '/')
            {
                position += 2;
                while (position < source.Length &&
                       source[position] != '\r' && source[position] != '\n')
                    position++;
                continue;
            }
            if (position + 1 < source.Length && source[position] == '/' &&
                source[position + 1] == '*')
            {
                position += 2;
                while (position + 1 < source.Length &&
                    !(source[position] == '*' && source[position + 1] == '/'))
                    position++;
                position = Math.Min(source.Length, position + 2);
                continue;
            }
            break;
        }
    }

    private static void skip_string(string source, ref int position)
    {
        char quote = source[position];
        bool verbatim = position > 0 && source[position - 1] == '@';
        position++;
        while (position < source.Length)
        {
            if (source[position] == '\\' && !verbatim)
            {
                position = Math.Min(source.Length, position + 2);
                continue;
            }
            if (source[position] == quote)
            {
                position++;
                if (verbatim && position < source.Length &&
                    source[position] == quote)
                {
                    position++;
                    continue;
                }
                return;
            }
            position++;
        }
    }
}
