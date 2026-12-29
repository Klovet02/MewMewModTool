using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using System.Text.RegularExpressions;

namespace UndertaleModTool;

internal static class FeatherSnippets
{
    internal sealed class MewMewSnippetDefinition
    {
        public string Prefix { get; set; }
        public string Name { get; set; }
        public string Body { get; set; }
        public string Description { get; set; }
        public override string ToString() => Prefix + " - " + Name;
    }

    internal sealed class ParsedSnippetStop
    {
        public int Number;
        public int Start;
        public int Length;
    }

    internal static List<MewMewSnippetDefinition> definitions()
    {
        return new List<MewMewSnippetDefinition>
        {
            new() { Prefix = "if", Name = "If Block", Body = "if ({$0:condition})\n{\n\t$1\n}", Description = "Conditional block." },
            new() { Prefix = "ifelse", Name = "If / Else", Body = "if ({$0:condition})\n{\n\t$1\n}\nelse\n{\n\t$2\n}", Description = "Conditional block with an else branch." },
            new() { Prefix = "for", Name = "For Loop", Body = "for (var {$0:i} = 0; {$1:i < count}; {$2:i++})\n{\n\t$3\n}", Description = "Counted for loop." },
            new() { Prefix = "repeat", Name = "Repeat Loop", Body = "repeat ({$0:count})\n{\n\t$1\n}", Description = "Repeat a block a fixed number of times." },
            new() { Prefix = "while", Name = "While Loop", Body = "while ({$0:condition})\n{\n\t$1\n}", Description = "While loop." },
            new() { Prefix = "do", Name = "Do / Until", Body = "do\n{\n\t$0\n}\nuntil ({$1:condition});", Description = "Do/until loop." },
            new() { Prefix = "switch", Name = "Switch", Body = "switch ({$0:value})\n{\n\tcase {$1:value}:\n\t\t$2\n\t\tbreak;\n}", Description = "Switch statement with one case." },
            new() { Prefix = "with", Name = "With", Body = "with ({$0:instance})\n{\n\t$1\n}", Description = "Run a block in another instance scope." },
            new() { Prefix = "function", Name = "Function", Body = "function {$0:name}({$1:arguments})\n{\n\t$2\n}", Description = "Named GML function." },
            new() { Prefix = "constructor", Name = "Constructor", Body = "function {$0:name}({$1:arguments}) constructor\n{\n\t$2\n}", Description = "GML constructor function." },
            new() { Prefix = "region", Name = "Region", Body = "#region {$0:name}\n$1\n#endregion", Description = "Foldable #region section." }
        };
    }

    internal static List<MewMewSnippetDefinition> filter(List<MewMewSnippetDefinition> snippets, string query)
    {
        string q = query?.Trim() ?? string.Empty;
        return q.Length == 0 ? snippets : snippets.Where(x =>
            x.Prefix.Contains(q, StringComparison.OrdinalIgnoreCase) ||
            x.Name.Contains(q, StringComparison.OrdinalIgnoreCase) ||
            x.Description.Contains(q, StringComparison.OrdinalIgnoreCase)).ToList();
    }

    internal static void parse_and_indent(string body, string baseIndent, string indentUnit, out string text, out List<ParsedSnippetStop> stops)
    {
        body = (body ?? string.Empty).Replace("\r\n", "\n").Replace('\r', '\n');
        baseIndent ??= string.Empty;
        indentUnit ??= "    ";
        var builder = new StringBuilder();
        stops = new List<ParsedSnippetStop>();
        string[] lines = body.Split('\n');
        var placeholderRegex = new Regex(@"\{\$(\d+):([^}]*)\}|\$(\d+)");
        for (int lineIndex = 0; lineIndex < lines.Length; lineIndex++)
        {
            if (lineIndex > 0)
            {
                builder.Append(Environment.NewLine);
                builder.Append(baseIndent);
            }
            string line = lines[lineIndex];
            int tabs = 0;
            while (tabs < line.Length && line[tabs] == '\t')
                tabs++;
            for (int t = 0; t < tabs; t++)
                builder.Append(indentUnit);
            int cursor = tabs;
            foreach (Match match in placeholderRegex.Matches(line, tabs))
            {
                builder.Append(line, cursor, match.Index - cursor);
                int number = int.Parse(match.Groups[1].Success ? match.Groups[1].Value : match.Groups[3].Value);
                string placeholder = match.Groups[1].Success ? match.Groups[2].Value : string.Empty;
                int start = builder.Length;
                builder.Append(placeholder);
                stops.Add(new ParsedSnippetStop { Number = number, Start = start, Length = placeholder.Length });
                cursor = match.Index + match.Length;
            }
            builder.Append(line, cursor, line.Length - cursor);
        }
        text = builder.ToString();
    }

}
