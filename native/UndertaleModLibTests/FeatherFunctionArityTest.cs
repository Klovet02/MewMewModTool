using UndertaleModLib;
using UndertaleModLib.Compiler;
using UndertaleModLib.Models;
using UndertaleModTool;
using Xunit;

namespace UndertaleModLibTests;

public class FeatherFunctionArityTest
{
    [Fact]
    public void documented_signature_overrides_other_sources_including_variadic_maximum()
    {
        using var data = UndertaleData.CreateNew();
        var cache = new FeatherResourceCache();
        string source = "function sample(a, b) {}";
        Assert.True(FeatherFunctionArity.find(source, source, data, cache, "sample", true, 1, -1,
            () => throw new InvalidOperationException(), out int min, out int max));
        Assert.Equal((1, -1), (min, max));
    }

    [Fact]
    public void local_and_builtin_ranges_merge_without_using_project_fallback()
    {
        using var data = UndertaleData.CreateNew();
        data.BuiltinList.Functions["MMMT_TEST_FN"] = new FunctionInfo("MMMT_TEST_FN", 2, 5);
        var cache = new FeatherResourceCache();
        string source = "function mmmt_test_fn(a, b = 0, c = 0) {}";
        Assert.True(FeatherFunctionArity.find(source, source, data, cache, "mmmt_test_fn", false, -1, -1,
            () => throw new InvalidOperationException(), out int min, out int max));
        Assert.Equal((1, 5), (min, max));
        cache.init(null);
    }

    [Fact]
    public void compiled_script_precedes_project_source_and_unknown_arity_falls_back()
    {
        using var data = UndertaleData.CreateNew();
        var cache = new FeatherResourceCache();
        var code = new UndertaleCode { Name = new UndertaleString("gml_Script_mmmt_test_fn"), ArgumentsCount = 4 };
        var script = new UndertaleScript { Name = new UndertaleString("mmmt_test_fn"), Code = code };
        data.Code.Add(code);
        data.Scripts.Add(script);
        Assert.True(FeatherFunctionArity.find("", "", data, cache, "mmmt_test_fn", false, -1, -1,
            () => throw new InvalidOperationException(), out int min, out int max));
        Assert.Equal((4, 4), (min, max));
        code.ArgumentsCount = 0;
        Assert.True(FeatherFunctionArity.find("", "", data, cache, "mmmt_test_fn", false, -1, -1,
            () => "function mmmt_test_fn(a, b = 0) {}", out min, out max));
        Assert.Equal((1, 2), (min, max));
        Assert.False(FeatherFunctionArity.find("", "", data, cache, "mmmt_test_missing", false, -1, -1,
            () => null, out min, out max));
        Assert.Equal((-1, -1), (min, max));
        cache.init(null);
    }
}
