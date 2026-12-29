using UndertaleModLib;
using UndertaleModLib.Compiler;
using UndertaleModLib.Models;
using Xunit;

namespace UndertaleModLibTests;

public class GlobalFunctionCreationGuardTest
{
    [Fact]
    public void ModernGlobalScriptsRequireInitAndRegisteredFunctionsOnly()
    {
        using var data = UndertaleData.CreateNew();
        data.SetGMS2Version(2022, 0, 0, 0);
        var method = data.Strings.MakeString("method");
        data.Functions.Add(new UndertaleFunction { Name = method, NameStringID = data.Strings.IndexOf(method) });
        var code = new UndertaleCode { Name = data.Strings.MakeString("gml_GlobalScript_audit") };
        data.Code.Add(code);
        Assert.True(GlobalFunctionCreationGuard.applies(data, code));
        Assert.False(GlobalFunctionCreationGuard.has_init(data, code));
        const string source = "// function fake() {}\nfunction actual() { function nested() {} }";
        Assert.Equal(new[] { "actual" }, GlobalFunctionCreationGuard.top_level_names(source));
        Assert.Equal(new[] { "actual" }, GlobalFunctionCreationGuard.unregistered(data, code, new[] { "actual" }));
        data.GlobalInitScripts.Add(new UndertaleGlobalInit { Code = code });
        Assert.True(GlobalFunctionCreationGuard.has_init(data, code));
        var compile = new CompileGroup(data);
        compile.QueueCodeReplace(code, "function actual() { return 1; }", true);
        var result = compile.Compile();
        Assert.True(result.Successful, result.Successful ? null : result.PrintAllErrors(false));
        Assert.Empty(GlobalFunctionCreationGuard.unregistered(data, code, new[] { "actual" }));
        var obj = new UndertaleCode { Name = data.Strings.MakeString("gml_Object_obj_Step_0") };
        Assert.False(GlobalFunctionCreationGuard.applies(data, obj));
    }
}
