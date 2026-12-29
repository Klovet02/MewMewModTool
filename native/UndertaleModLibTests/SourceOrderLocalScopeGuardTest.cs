using System.Linq;
using UndertaleModLib;
using UndertaleModLib.Compiler;
using UndertaleModLib.Models;
using Xunit;

namespace UndertaleModLibTests;

public class SourceOrderLocalScopeGuardTest
{
    [Fact]
    public void ObjectEventWithBeforeLocalPreservesInstanceBinding()
    {
        const string name = "gml_Object_obj_audit_Step_0";
        const string source = "with (all) { audit_value = 1; }\nvar audit_value = 2;";
        string guarded = SourceOrderLocalScopeGuard.apply(source, name, out int count);
        Assert.Equal(1, count);
        Assert.Equal("with (all) { self.audit_value = 1; }\nvar audit_value = 2;", guarded);
        using var data = UndertaleData.CreateNew();
        data.SetGMS2Version(2022, 0, 0, 0);
        var code = new UndertaleCode { Name = data.Strings.MakeString(name) };
        data.Code.Add(code);
        var compiler = new CompileGroup(data);
        compiler.QueueCodeReplace(code, guarded, true);
        var result = compiler.Compile();
        Assert.True(result.Successful, result.Successful ? null : result.PrintAllErrors(false));
        var types = code.Instructions.Where(i => i.Kind == UndertaleInstruction.Opcode.Pop &&
            i.ValueVariable?.Name?.Content == "audit_value").Select(i => i.TypeInst.ToString()).ToArray();
        Assert.Equal(new[] { "Self", "Local" }, types);
        Mewsrc.verify_protected_records(data);
    }

    [Fact]
    public void ExcludesFunctionsStringsCommentsQualifiedMembersAndLaterReferences()
    {
        const string name = "gml_Object_obj_audit_Step_0";
        const string source = "with (all) { x_probe = 1; self.x_probe = 2; other.x_probe = 3; show_debug_message(\"x_probe\"); /* x_probe */ function local_fn() { x_probe = 9; } }\nvar x_probe = 2;\nwith (all) { x_probe = 4; }";
        Assert.Equal(source.Replace("{ x_probe = 1;", "{ self.x_probe = 1;"),
            SourceOrderLocalScopeGuard.apply(source, name, out int count));
        Assert.Equal(1, count);
        Assert.Equal(source, SourceOrderLocalScopeGuard.apply(source, "gml_Script_example", out count));
        Assert.Equal(0, count);
    }
}
