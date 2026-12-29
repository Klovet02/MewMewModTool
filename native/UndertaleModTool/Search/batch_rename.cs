using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.RegularExpressions;

internal static class NativeBatchRenameRules
{
    internal sealed record Pair(string Input, string Output);

    internal static Pair[] validate(IReadOnlyList<Pair> requested)
    {
        if (requested == null || requested.Count < 1 || requested.Count > 10)
            throw new InvalidOperationException("Choose 1 to 10 renames.");
        var inputs = new HashSet<string>(StringComparer.Ordinal);
        var outputs = new HashSet<string>(StringComparer.Ordinal);
        var result = new Pair[requested.Count];
        for (int i = 0; i < requested.Count; i++)
        {
            Pair pair = requested[i] ?? throw new InvalidOperationException(
                $"Input {i + 1} and Replaced Output {i + 1} are required.");
            string input = (pair.Input ?? "").Trim();
            string output = (pair.Output ?? "").Trim();
            if (!Regex.IsMatch(input, @"\A[A-Za-z_][A-Za-z0-9_]*\z") ||
                !Regex.IsMatch(output, @"\A[A-Za-z_][A-Za-z0-9_]*\z") ||
                string.Equals(input, output, StringComparison.Ordinal) ||
                !inputs.Add(input) || !outputs.Add(output))
                throw new InvalidOperationException(
                    $"Invalid or duplicate function rename at Input {i + 1}.");
            result[i] = new Pair(input, output);
        }
        return result;
    }

    internal static Func<string, string> replacement(IReadOnlyList<Pair> pairs)
    {
        Pair[] rules = validate(pairs);
        var map = rules.ToDictionary(pair => pair.Input, pair => pair.Output,
            StringComparer.Ordinal);
        string alternation = string.Join("|", rules
            .OrderByDescending(pair => pair.Input.Length)
            .Select(pair => Regex.Escape(pair.Input)));
        var regex = new Regex(@"(?<![A-Za-z0-9_])(?:" + alternation +
            @")(?![A-Za-z0-9_])", RegexOptions.CultureInvariant,
            TimeSpan.FromSeconds(2));
        return source => regex.Replace(source ?? string.Empty,
            match => map[match.Value]);
    }
}
