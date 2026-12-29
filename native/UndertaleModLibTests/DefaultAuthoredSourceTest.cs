using System.Linq;
using Underanalyzer.Decompiler;
using UndertaleModLib;
using UndertaleModLib.Compiler;
using UndertaleModLib.Decompiler;
using UndertaleModLib.Models;
using Xunit;

namespace UndertaleModLibTests;

public class DefaultAuthoredSourceTest
{
    [Fact]
    public void OrdinaryLowLevelReplaceAndImportRetainExistingProtection()
    {
        using var data = UndertaleData.CreateNew();
        data.SetGMS2Version(2022, 0, 0, 0);
        var code = new UndertaleCode { Name = data.Strings.MakeString("gml_Script_protected") };
        data.Code.Add(code);
        var compiler = new CompileGroup(data);
        compiler.QueueCodeReplace(code, "return 1; // original", true);
        Assert.True(compiler.Compile().Successful);
        Mewsrc.remember_loaded_records(data);
        string restored() => Mewsrc.resolve_for_editor(data, code, new DecompileContext(new GlobalDecompileContext(data), code,
            data.ToolInfo.DecompilerSettings).DecompileToString()).Source;
        compiler.QueueCodeReplace(code, "return 2; // replacement");
        Assert.True(compiler.Compile().Successful);
        Assert.Equal("return 2; // replacement", restored());
        var import = new CodeImportGroup(data);
        import.QueueFindReplace(code, "return 2", "return 3");
        Assert.True(import.Import(false).Successful);
        Assert.Equal("return 3; // replacement", restored());
        var before = Mewsrc.capture_records(data);
        compiler.QueueCodeReplace(code, "return (");
        Assert.False(compiler.Compile().Successful);
        Assert.Equal(before, Mewsrc.capture_records(data));
        Assert.Equal("return 3; // replacement", restored());
        Mewsrc.verify_protected_records(data);
    }
}
