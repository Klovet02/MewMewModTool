using System;
using System.Linq;
using Underanalyzer.Decompiler;
using UndertaleModLib;
using UndertaleModLib.Compiler;
using UndertaleModLib.Decompiler;
using UndertaleModLib.Models;
using Xunit;

namespace UndertaleModLibTests;

public class ResourceCallerRecompileTest
{
    [Fact]
    public void RecompileOnlyAffectedCallerAndPreserveAuthoredSource()
    {
        using var data = UndertaleData.CreateNew();
        data.SetGMS2Version(2022, 0, 0, 0);
        var caller = new UndertaleCode { Name = data.Strings.MakeString("gml_Script_caller") };
        var local = new UndertaleCode { Name = data.Strings.MakeString("gml_Script_local") };
        var member = new UndertaleCode { Name = data.Strings.MakeString("gml_Script_member") };
        data.Code.Add(caller);
        data.Code.Add(local);
        data.Code.Add(member);
        const string source = "return spr_audit_probe; // authored caller";
        var compile = new CompileGroup(data);
        compile.QueueCodeReplace(caller, source, true);
        compile.QueueCodeReplace(local, "var spr_audit_probe = 2; return spr_audit_probe;", true);
        compile.QueueCodeReplace(member, "return self.spr_audit_probe;", true);
        var result = compile.Compile();
        Assert.True(result.Successful, result.Successful ? null : result.PrintAllErrors(false));
        Assert.Contains(caller.Instructions, i => i.ValueVariable?.Name?.Content == "spr_audit_probe");
        data.Sprites.Add(new UndertaleSprite { Name = data.Strings.MakeString("spr_audit_probe") });
        var replacements = ResourceCallerRecompile.prepare(data, new[] { new ResourceCallerRecompile.NewResourceSymbol("spr_audit_probe", false) });
        Assert.Same(caller, Assert.Single(replacements).Code);
        Assert.Equal(source, replacements[0].Source);
        result = AtomicSearchExecution.execute(data, replacements, Array.Empty<AtomicSearchExecution.RenameSlot>(), action => action(), () => { });
        Assert.True(result.Successful, result.Successful ? null : result.PrintAllErrors(false));
        Assert.DoesNotContain(caller.Instructions, i => i.ValueVariable?.Name?.Content == "spr_audit_probe");
        string raw = new DecompileContext(new GlobalDecompileContext(data), caller, data.ToolInfo.DecompilerSettings).DecompileToString();
        Assert.Equal(source, Mewsrc.resolve_for_editor(data, caller, raw).Source);
        Mewsrc.verify_protected_records(data);
    }
}
