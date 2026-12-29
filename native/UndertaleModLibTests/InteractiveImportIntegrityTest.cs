using UndertaleModLib;
using UndertaleModLib.Compiler;
using UndertaleModLib.Decompiler;
using UndertaleModLib.Models;
using Xunit;

namespace UndertaleModLibTests;

public class InteractiveImportIntegrityTest
{
    private static UndertaleData create_data()
    {
        var data = UndertaleData.CreateNew();
        data.SetGMS2Version(2022, 0, 0, 0);
        return data;
    }

    [Theory]
    [InlineData("gml_Object_obj_new_Create_0", false)]
    [InlineData("gml_Object_obj_new_Bogus_0", true)]
    [InlineData("gml_GlobalScript_new", false)]
    [InlineData("gml_Script_new", false)]
    public void RejectedNewImportRestoresResources(string name, bool queueFailure)
    {
        using var data = create_data();
        var code = data.Code.ToArray();
        var strings = data.Strings.ToArray();
        var objects = data.GameObjects.ToArray();
        var scripts = data.Scripts.ToArray();
        var init = data.GlobalInitScripts.ToArray();
        var revision = data.compilation_revision;
        var group = new CodeImportGroup(data) { PreserveAuthoredSource = true };
        if (queueFailure)
            Assert.ThrowsAny<Exception>(() => group.ImportReplacementsAtomically(new[] { (name, "return (") }));
        else
            Assert.False(group.ImportReplacementsAtomically(new[] { (name, "return (") }).Successful);
        Assert.Equal(code, data.Code.ToArray());
        Assert.Equal(strings, data.Strings.ToArray());
        Assert.Equal(objects, data.GameObjects.ToArray());
        Assert.Equal(scripts, data.Scripts.ToArray());
        Assert.Equal(init, data.GlobalInitScripts.ToArray());
        Assert.Equal(revision, data.compilation_revision);
        Assert.False(data.ToolInfo.rollback_failed);
    }

    [Fact]
    public void RejectedMixedBatchRestoresExistingEventAndAuthoredSource()
    {
        using var data = create_data();
        const string name = "gml_Object_obj_existing_Create_0";
        var group = new CodeImportGroup(data) { PreserveAuthoredSource = true };
        Assert.True(group.ImportReplacementsAtomically(new[] { (name, "return 1; // seed") }).Successful);
        var code = data.Code.ByName(name);
        var obj = data.GameObjects.ByName("obj_existing");
        var action = Assert.Single(Assert.Single(obj.Events[(int)EventType.Create]).Actions);
        var records = Mewsrc.capture_records(data);
        var instructions = code.Instructions.ToArray();
        Assert.False(group.ImportReplacementsAtomically(new[] {
            (name, "return 2; // edited"), ("gml_Object_obj_existing_Step_0", "return (") }).Successful);
        Assert.Same(action, Assert.Single(Assert.Single(obj.Events[(int)EventType.Create]).Actions));
        Assert.Same(code, action.CodeId);
        Assert.Empty(obj.Events[(int)EventType.Step]);
        Assert.Equal(instructions, code.Instructions.ToArray());
        Assert.Equal(records, Mewsrc.capture_records(data));
        Mewsrc.verify_protected_records(data);
        Assert.True(group.ImportReplacementsAtomically(new[] {
            (name, "return 2; // edited"), ("gml_Object_obj_existing_Step_0", "return 3;") }).Successful);
        Assert.Single(obj.Events[(int)EventType.Step]);
        Mewsrc.verify_protected_records(data);
    }

    [Fact]
    public void FailedQueueRestoresExistingEventActionIdentityAndTarget()
    {
        using var data = create_data();
        var oldCode = new UndertaleCode { Name = data.Strings.MakeString("old_code") };
        data.Code.Add(oldCode);
        var obj = new UndertaleGameObject { Name = data.Strings.MakeString("obj_existing") };
        data.GameObjects.Add(obj);
        CodeImportGroup.LinkEvent(obj, oldCode, EventType.Create, 0, f => f());
        var action = Assert.Single(Assert.Single(obj.Events[(int)EventType.Create]).Actions);
        var group = new CodeImportGroup(data) { PreserveAuthoredSource = true };
        Assert.ThrowsAny<Exception>(() => group.ImportReplacementsAtomically(new[] {
            ("gml_Object_obj_existing_Create_0", "return 1;"), ("gml_Object_obj_existing_Bogus_0", "return 2;") }));
        Assert.Same(action, Assert.Single(Assert.Single(obj.Events[(int)EventType.Create]).Actions));
        Assert.Same(oldCode, action.CodeId);
        Assert.Same(oldCode.Name, action.ActionName);
        Assert.Single(data.Code);
    }

    [Fact]
    public void AssemblyCommitAdvancesRevisionButRejectedAssemblyRestoresStrings()
    {
        using var data = create_data();
        var code = new UndertaleCode { Name = data.Strings.MakeString("gml_Script_assembly") };
        data.Code.Add(code);
        var value = data.Strings.MakeString("old", out int id);
        var revision = data.compilation_revision;
        Assert.ThrowsAny<Exception>(() => Assembler.replace_editor_code(data, code,
            $"push.s \"changed\"@{id}\ninvalid_opcode", true));
        Assert.Equal("old", value.Content);
        Assert.Empty(code.Instructions);
        Assert.Equal(revision, data.compilation_revision);
        Assembler.replace_editor_code(data, code, "exit.i", true);
        Assert.Single(code.Instructions);
        Assert.True(data.compilation_revision > revision);
    }
}
