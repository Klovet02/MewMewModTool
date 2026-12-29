using UndertaleModLib.Compiler;
using Xunit;

namespace UndertaleModLibTests;

public class FeatherVisibleNamesTest
{
    [Fact]
    public void visible_names_preserve_nested_function_and_declaration_boundaries()
    {
        string source = "var root = 1; function outer(arg) { var earlier = 0; function inner(inside) { var before = 1; target = before; var later = 2; } var after = 3; } var outside = 4;";
        var snapshot = GmlSourceSymbols.analyze(source);
        var names = GmlSourceSymbols.visible_names(snapshot, source.IndexOf("target", StringComparison.Ordinal));
        Assert.Equal(new[] { "arg", "before", "earlier", "inside", "root" }, names.Order());
        Assert.DoesNotContain("later", names);
        Assert.DoesNotContain("after", names);
        Assert.DoesNotContain("outside", names);
    }
}
