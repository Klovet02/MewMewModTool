using UndertaleModLib;
using UndertaleModLib.Models;
using UndertaleModTool;
using Xunit;

namespace UndertaleModLibTests;

public class FeatherProjectFunctionsTest
{
    [Fact]
    public void sibling_signatures_use_their_original_source_and_refresh_after_edit()
    {
        using var data = UndertaleData.CreateNew();
        var code = new UndertaleCode { Name = new UndertaleString("gml_GlobalScript_primary") };
        data.Code.Add(code);
        var cache = new FeatherResourceCache();
        string source = "function primary(a) {} function sibling(a, b = 0) {}";
        string decompile(UndertaleData _, UndertaleCode __) => source;
        var functions = cache.ProjectFunctions;
        Assert.Equal(source, functions.find_source(cache, data, "primary", null, decompile));
        Assert.Contains("sibling", functions.GlobalFunctionNames);
        Assert.Equal(source, functions.find_source(cache, data, "sibling", null, decompile));
        source = "function primary(a) {}";
        Assert.Null(functions.find_source(cache, data, "sibling", null, decompile));
        cache.init(null);
        Assert.Empty(functions.GlobalFunctionNames);
    }

    [Fact]
    public void global_script_resolution_precedes_legacy_script_and_resource_changes_clear_cache()
    {
        using var data = UndertaleData.CreateNew();
        var primary = new UndertaleCode { Name = new UndertaleString("gml_GlobalScript_primary") };
        var legacy = new UndertaleCode { Name = new UndertaleString("gml_Script_primary") };
        data.Code.Add(primary);
        data.Code.Add(legacy);
        var cache = new FeatherResourceCache();
        var functions = cache.ProjectFunctions;
        string decompile(UndertaleData _, UndertaleCode code) => code == primary ? "function primary() {} function sibling() {}" : "function primary(a) {}";
        Assert.Equal(decompile(data, primary), functions.find_source(cache, data, "primary", null, decompile));
        data.Code.Remove(primary);
        Assert.Null(functions.find_source(cache, data, "sibling", null, decompile));
        Assert.Equal(decompile(data, legacy), functions.find_source(cache, data, "primary", null, decompile));
        cache.init(null);
    }
}
