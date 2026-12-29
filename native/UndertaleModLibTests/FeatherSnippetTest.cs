using UndertaleModLib;
using UndertaleModTool;
using Xunit;

namespace UndertaleModLibTests;

public class FeatherSnippetTest
{
    [Fact]
    public void snippet_window_filter_uses_prefix_name_and_description()
    {
        var definitions = FeatherSnippets.definitions();
        Assert.Same(definitions, FeatherSnippets.filter(definitions, "  "));
        Assert.Equal("ifelse", Assert.Single(FeatherSnippets.filter(definitions, "else branch")).Prefix);
        Assert.Equal("repeat", Assert.Single(FeatherSnippets.filter(definitions, " REPEAT LOOP ")).Prefix);
        Assert.Empty(FeatherSnippets.filter(definitions, "not_a_snippet"));
    }

    [Fact]
    public void donor_template_expansion_preserves_indentation_and_placeholder_offsets()
    {
        var template = FeatherSnippets.definitions().Single(x => x.Prefix == "ifelse");
        FeatherSnippets.parse_and_indent(template.Body, "  ", "    ", out string text, out var stops);
        Assert.Equal(string.Join(Environment.NewLine, new[] { "if (condition)", "  {", "      ", "  }", "  else", "  {", "      ", "  }" }), text);
        Assert.Equal(new[] { 0, 1, 2 }, stops.Select(x => x.Number));
        Assert.Equal("condition", text.Substring(stops[0].Start, stops[0].Length));
        Assert.Equal(0, stops[1].Length);
    }

    [Fact]
    public void exact_snippet_prefix_is_not_filtered_out()
    {
        using var data = UndertaleData.CreateNew();
        var cache = new FeatherResourceCache();
        var candidates = cache.Completion.matches(cache, data, "if", false, new FeatherCompletionRanking());
        Assert.Equal("Snippet", candidates.First(x => x.Name == "if").Category);
        Assert.Equal(11, FeatherSnippets.definitions().Count);
        cache.init(null);
    }
}
