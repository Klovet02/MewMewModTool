using UndertaleModTool;
using Xunit;

namespace UndertaleModLibTests;

public class FeatherSyntaxDiagnosticsTest
{
    private static List<(string Code, string Message, int Offset)> analyze(string source)
    {
        var diagnostics = new List<(string Code, string Message, int Offset)>();
        FeatherSyntaxDiagnostics.analyze(source, (code, message, offset) => diagnostics.Add((code, message, offset)));
        return diagnostics;
    }

    [Fact]
    public void multiline_struct_assignment_is_valid()
    {
        string source = """
            var result =
            {
                type: 1,
                path: arg2,
                slot: arg1,
                mode: arg0,
                character: source_character,
                percent: ini_read_real("Game", "percent", 0),
                minutes: ini_read_real("Game", "minutes", 0),
                seconds: ini_read_real("Game", "seconds", 0),
                finalrank: ini_read_string("Game", "finalrank", "")
            };
            """;
        Assert.Empty(analyze(source));
        Assert.Empty(analyze(source.Replace("\n", "\r\n")));
    }

    [Theory]
    [InlineData("var result =\n{};")]
    [InlineData("var result = // comment\n{ value:\n    { nested: 1 } };")]
    [InlineData("var result = condition ?\n{ value: 1 } :\n{ value: 2 };")]
    [InlineData("var result =\n\"text with { and =\";")]
    [InlineData("var result =\n[1, 2];")]
    public void expression_can_start_on_next_line(string source)
    {
        Assert.Empty(analyze(source));
    }

    [Theory]
    [InlineData("var result =")]
    [InlineData("var result =\n;")]
    [InlineData("var result = // no value\n;")]
    [InlineData("function test() {\n    var result =\n}")]
    public void missing_expression_preserves_error_and_offset(string source)
    {
        var error = Assert.Single(analyze(source));
        Assert.Equal("MMF1003", error.Code);
        Assert.Equal("Expected an expression after '='.", error.Message);
        Assert.Equal(source.IndexOf('='), error.Offset);
    }

    [Theory]
    [InlineData("var result =\n{ value: 1;", "MMF1002")]
    [InlineData("var result =\n{ value: 1 }};", "MMF1001")]
    public void struct_delimiter_errors_are_still_reported(string source, string code)
    {
        Assert.Equal(code, Assert.Single(analyze(source)).Code);
    }
}
