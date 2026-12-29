using UndertaleModLib.Compiler;
using Xunit;

namespace UndertaleModLibTests;

public class FeatherHoverTest
{
    [Theory]
    [InlineData("merge_color(c_red, 255, 0.5)", "255", "merge_color", 1)]
    [InlineData("merge_colour(make_colour_rgb(1, 2, 3), c_blue, 0.5)", "2", "make_colour_rgb", 1)]
    [InlineData("draw_text_color(x, y, \"(,)\", 0x112233, c_red, c_white, c_blue, 1)", "0x112233", "draw_text_color", 3)]
    [InlineData("draw_text_color(x, y, values[1, 2], 255)", "255", "draw_text_color", 3)]
    [InlineData("draw_text_color(x, y, /* , ) */ msg, 255)", "255", "draw_text_color", 3)]
    public void call_context_preserves_argument_index(string source, string token, string name, int argument)
    {
        int caret = source.IndexOf(token, System.StringComparison.Ordinal);
        string clean = NativeIdentifierScope.strip_strings_and_comments(source);
        Assert.True(FeatherCallContext.find_call_at_caret(source, clean, caret, out string function, out int open, out int close, out int index));
        Assert.Equal(name, function);
        Assert.Equal(argument, index);
        Assert.Equal('(', source[open]);
        Assert.Equal(')', source[close]);
    }

    [Theory]
    [InlineData("scr_weaponcheck_equipped", 26)]
    [InlineData("scr_armorcheck_equipped", 12)]
    public void semantic_call_context_survives_long_strings_and_function_blocks(string name, int item)
    {
        string source = "function sample()\n{\n    var prefix = \"" + new string('x', 2000) +
            "\";\n    if (" + name + "(1, /* ignored, ) */ " + item + "))\n    {\n        game_end();\n    }\n}";
        string clean = GmlLexicalText.MaskCommentsAndStrings(source, true, true);
        int first = source.IndexOf(name + "(1", System.StringComparison.Ordinal) + name.Length + 1;
        int second = source.IndexOf(" " + item + "))", first, System.StringComparison.Ordinal) + 1;
        Assert.True(GmlLexicalText.get_call(source, clean, first, out string function, out _, out _, out int argument));
        Assert.Equal(name, function);
        Assert.Equal(0, argument);
        Assert.True(GmlLexicalText.get_call(source, clean, second, out function, out _, out _, out argument));
        Assert.Equal(name, function);
        Assert.Equal(1, argument);
    }

    [Fact]
    public void parameter_help_retains_donor_detail_and_nested_argument_names()
    {
        Assert.Equal("Argument 2 · accepts 1-3 arguments · b = choose(1, 2)",
            FeatherCallContext.parameter_detail("sample(a, b = choose(1, 2), c = 0)", 1, 1, 3));
        Assert.Equal("Argument 1 · accepts 1 argument · value", FeatherCallContext.parameter_detail("sample(value)", 0, 1, 1));
        Assert.Equal("Argument 4 · accepts 2+ arguments", FeatherCallContext.parameter_detail("sample(...)", 3, 2, -1));
        Assert.Equal("Argument 1 · accepts argument count unknown", FeatherCallContext.parameter_detail("sample(...)", 0, -1, -1));
    }

    [Fact]
    public void call_context_excludes_control_statements_and_finished_calls()
    {
        foreach (string source in new[] { "if (255)", "draw_set_color(c_red); 255" })
        {
            int caret = source.IndexOf("255", System.StringComparison.Ordinal);
            Assert.False(FeatherCallContext.find_call_at_caret(source, source, caret, out _, out _, out _, out _));
        }
    }

    [Theory]
    [InlineData("0x112233", 0x112233)]
    [InlineData("0Xff0000", 0xff0000)]
    [InlineData("16777215", 16777215)]
    [InlineData("0", 0)]
    public void packed_color_values_are_preserved(string token, int expected)
    {
        Assert.True(GmlPackedColorLiteral.find_packed("color = " + token, 9, out string value, out int start, out int packed));
        Assert.Equal(token, value);
        Assert.Equal(8, start);
        Assert.Equal(expected, packed);
    }

    [Theory]
    [InlineData("0x1234567")]
    [InlineData("16777216")]
    [InlineData("1.5")]
    [InlineData("1e3")]
    [InlineData("obj_255")]
    [InlineData("$112233")]
    public void packed_color_rejects_nonmatching_tokens(string token)
    {
        Assert.False(GmlPackedColorLiteral.find_packed(token, 1, out _, out _, out _));
    }
}
