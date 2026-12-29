using System;
using System.Linq;
using System.IO;
using Underanalyzer.Decompiler;
using UndertaleModLib;
using UndertaleModLib.Compiler;
using UndertaleModLib.Decompiler;
using UndertaleModLib.Models;
using Xunit;

namespace UndertaleModLibTests;

public class GlobalMacroTest
{
    private static UndertaleData data()
    {
        var data = UndertaleData.CreateNew();
        data.SetGMS2Version(2022, 0, 0, 0);
        return data;
    }

    private static UndertaleCode entry(UndertaleData data, string name)
    {
        var code = new UndertaleCode { Name = data.Strings.MakeString(name) };
        data.Code.Add(code);
        return code;
    }

    private static string raw(UndertaleData data, UndertaleCode code) =>
        new DecompileContext(new GlobalDecompileContext(data), code, data.ToolInfo.DecompilerSettings).DecompileToString();

    private static string source(UndertaleData data, UndertaleCode code) =>
        Mewsrc.resolve_for_editor(data, code, raw(data, code), promote_legacy: false).Source;

    private static void success(CompileResult result) => Assert.True(result.Successful,
        result.Successful ? null : result.PrintAllErrors(true));

    [Fact]
    public void macros_expand_in_other_entries_and_preserve_references()
    {
        using var project = data();
        var definition = entry(project, "gml_GlobalScript_macros");
        var caller = entry(project, "gml_Object_test_Create_0");
        var compiler = new CompileGroup(project);
        compiler.QueueCodeReplace(definition, "#macro REMIX global.gameplay", false);
        success(compiler.Compile());
        compiler = new CompileGroup(project);
        compiler.QueueCodeReplace(caller, "if (REMIX)\n    game_end();", false, new CodeFormatting.Options(false, false, false));
        success(compiler.Compile());
        Assert.Contains("global.gameplay", raw(project, caller));
        Assert.DoesNotContain(caller.Instructions, instruction => instruction.ValueVariable?.Name?.Content == "REMIX");
        Assert.Contains("REMIX", source(project, caller));
        Assert.Contains("#macro REMIX global.gameplay", source(project, definition));
        Mewsrc.verify_protected_records(project);
    }

    [Fact]
    public void queued_macros_resolve_in_any_order_and_alias_changes_recompile_dependents()
    {
        using var project = data();
        var consumer = entry(project, "gml_Script_consumer");
        var alias = entry(project, "gml_GlobalScript_alias");
        var definition = entry(project, "gml_GlobalScript_macros");
        var untouched = entry(project, "gml_Script_untouched");
        var compiler = new CompileGroup(project);
        compiler.QueueCodeReplace(consumer, "return ALIAS;");
        compiler.QueueCodeReplace(alias, "#macro ALIAS VALUE");
        compiler.QueueCodeReplace(definition, "#macro VALUE 10");
        compiler.QueueCodeReplace(untouched, "show_debug_message(\"ALIAS VALUE\"); // VALUE\nreturn VALUE_suffix;", true);
        success(compiler.Compile());
        Assert.Contains("return 10;", raw(project, consumer));
        var old = untouched.Instructions.ToArray();
        compiler = new CompileGroup(project);
        compiler.QueueCodeReplace(definition, "#macro VALUE 20");
        success(compiler.Compile());
        Assert.Contains("return 20;", raw(project, consumer));
        Assert.Equal("return ALIAS;", source(project, consumer));
        Assert.Contains(consumer.Name.Content, compiler.RecompiledDependents);
        Assert.DoesNotContain(untouched.Name.Content, compiler.RecompiledDependents);
        Assert.Equal(old, untouched.Instructions);
        Mewsrc.verify_protected_records(project);
    }

    [Fact]
    public void deleting_a_macro_recompiles_consumers_as_variables()
    {
        using var project = data();
        var definition = entry(project, "gml_Script_macros");
        var caller = entry(project, "gml_Script_caller");
        var compiler = new CompileGroup(project);
        compiler.QueueCodeReplace(definition, "#macro VALUE 10");
        compiler.QueueCodeReplace(caller, "return VALUE;");
        success(compiler.Compile());
        compiler.QueueCodeReplace(definition, "");
        success(compiler.Compile());
        Assert.Contains(caller.Instructions, instruction => instruction.ValueVariable?.Name?.Content == "VALUE");
        Assert.Equal("return VALUE;", source(project, caller));
        Mewsrc.verify_protected_records(project);
        compiler.QueueCodeReplace(definition, "#macro VALUE 40");
        success(compiler.Compile());
        Assert.Contains("return 40;", raw(project, caller));
    }

    [Fact]
    public void identical_duplicates_work_and_conflicts_leave_previous_bytecode()
    {
        using var project = data();
        var first = entry(project, "gml_Script_macros");
        var second = entry(project, "gml_Script_macros2");
        var caller = entry(project, "gml_Script_caller");
        var compiler = new CompileGroup(project);
        compiler.QueueCodeReplace(first, "#macro VALUE 10");
        compiler.QueueCodeReplace(second, "#macro VALUE 10\nreturn VALUE;");
        compiler.QueueCodeReplace(caller, "return VALUE;");
        success(compiler.Compile());
        Assert.Contains("return 10;", raw(project, second));
        var records = Mewsrc.capture_records(project);
        compiler.QueueCodeReplace(first, "#macro VALUE 20");
        var result = compiler.Compile();
        Assert.False(result.Successful);
        Assert.Contains("Conflicting macro definitions", result.PrintAllErrors(true));
        Assert.Equal(records, Mewsrc.capture_records(project));
        Assert.Contains("return 10;", raw(project, caller));
    }

    [Fact]
    public void failed_dependent_compile_rolls_back_macro_and_other_consumers()
    {
        using var project = data();
        var definition = entry(project, "gml_Script_macros");
        var first = entry(project, "gml_Script_first");
        var caller = entry(project, "gml_Script_caller");
        var compiler = new CompileGroup(project);
        compiler.QueueCodeReplace(definition, "#macro VALUE global.x");
        compiler.QueueCodeReplace(first, "return VALUE;");
        compiler.QueueCodeReplace(caller, "VALUE = 1;");
        success(compiler.Compile());
        var records = Mewsrc.capture_records(project);
        var old = raw(project, first);
        compiler.QueueCodeReplace(definition, "#macro VALUE 10");
        Assert.False(compiler.Compile().Successful);
        Assert.Equal(records, Mewsrc.capture_records(project));
        Assert.Equal(old, raw(project, first));
        Assert.Contains("global.x", raw(project, caller));
    }

    [Fact]
    public void new_macro_recompiles_existing_unprotected_variable_reference()
    {
        using var project = data();
        var definition = entry(project, "gml_Script_macros");
        var caller = entry(project, "gml_Script_caller");
        var compiler = new CompileGroup(project);
        compiler.QueueCodeReplace(caller, "return VALUE;");
        success(compiler.Compile());
        compiler.QueueCodeReplace(definition, "#macro VALUE 30");
        success(compiler.Compile());
        Assert.Contains("return 30;", raw(project, caller));
        Assert.Equal("return VALUE;", source(project, caller).Trim());
    }
    [Fact]
    public void macros_survive_win_roundtrip()
    {
        using var project = data();
        project.Rooms.Clear();
        project.GeneralInfo.RoomOrder.Clear();
        var sequences = new UndertaleChunkSEQN();
        project.FORM.Chunks["SEQN"] = sequences;
        project.FORM.ChunksTypeDict[sequences.GetType()] = sequences;
        var definition = entry(project, "gml_Script_macros");
        var caller = entry(project, "gml_Script_caller");
        var compiler = new CompileGroup(project);
        compiler.QueueCodeReplace(definition, "#macro VALUE 10");
        compiler.QueueCodeReplace(caller, "return VALUE;");
        success(compiler.Compile());
        using var file = new MemoryStream();
        UndertaleIO.Write(file, project);
        file.Position = 0;
        using var reopened = UndertaleIO.Read(file);
        Mewsrc.remember_loaded_records(reopened);
        definition = reopened.Code.Single(code => code.Name.Content == definition.Name.Content);
        caller = reopened.Code.Single(code => code.Name.Content == caller.Name.Content);
        Assert.Equal("return VALUE;", source(reopened, caller));
        compiler = new CompileGroup(reopened);
        compiler.QueueCodeReplace(definition, "#macro VALUE 25");
        success(compiler.Compile());
        Assert.Contains("return 25;", raw(reopened, caller));
        Mewsrc.verify_protected_records(reopened);
    }

    [Fact]
    public void repairs_legacy_unexpanded_references_on_first_compile()
    {
        using var project = data();
        project.Rooms.Clear();
        project.GeneralInfo.RoomOrder.Clear();
        var sequences = new UndertaleChunkSEQN();
        project.FORM.Chunks["SEQN"] = sequences;
        project.FORM.ChunksTypeDict[sequences.GetType()] = sequences;
        var definition = entry(project, "gml_Script_macros");
        var caller = entry(project, "gml_Script_caller");
        var other = entry(project, "gml_Script_other");
        var compiler = new CompileGroup(project);
        compiler.QueueCodeReplace(definition, "");
        compiler.QueueCodeReplace(caller, "return VALUE;");
        compiler.QueueCodeReplace(other, "return 1;");
        success(compiler.Compile());
        using var file = new MemoryStream();
        UndertaleIO.Write(file, project);
        file.Position = 0;
        using var reopened = UndertaleIO.Read(file);
        definition = reopened.Code.Single(code => code.Name.Content == definition.Name.Content);
        caller = reopened.Code.Single(code => code.Name.Content == caller.Name.Content);
        other = reopened.Code.Single(code => code.Name.Content == other.Name.Content);
        Mewsrc.store(reopened, definition.Name.Content, raw(reopened, definition), "#macro VALUE 10");
        Mewsrc.store(reopened, caller.Name.Content, raw(reopened, caller), "return VALUE;");
        Mewsrc.remember_loaded_records(reopened);
        Assert.Contains(caller.Instructions, instruction => instruction.ValueVariable?.Name?.Content == "VALUE");
        compiler = new CompileGroup(reopened);
        compiler.QueueCodeReplace(other, "return 7;");
        success(compiler.Compile());
        Assert.Contains("return 10;", raw(reopened, caller));
        Assert.Equal("return VALUE;", source(reopened, caller));
        Mewsrc.verify_protected_records(reopened);
    }
}
