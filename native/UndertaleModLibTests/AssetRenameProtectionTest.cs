using UndertaleModLib;
using UndertaleModLib.Compiler;
using UndertaleModLib.Models;
using UndertaleModTool.Collaboration;
using Xunit;

namespace UndertaleModLibTests;

public class AssetRenameProtectionTest
{
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void LocalObjectRenamePreservesEventIdentityAndAuthoredReferences(bool shared)
    {
        using var data = UndertaleData.CreateNew();
        data.SetGMS2Version(2022, 0, 0, 0);
        data.Rooms.Clear();
        data.GeneralInfo.RoomOrder.Clear();
        var obj = new UndertaleGameObject { Name = data.Strings.MakeString("obj_before") };
        data.GameObjects.Add(obj);
        var originalName = obj.Name;
        var code = obj.EventHandlerFor(EventType.Create, data);
        var compiler = new CompileGroup(data);
        compiler.QueueCodeReplace(code, "with (obj_before) x = 3; // authored", true);
        Assert.True(compiler.Compile().Successful);
        var events = AssetRename.ApplyLocalObjectRename(data, obj, "obj_after", shared);
        Assert.Single(events);
        Assert.Same(code, events[0].Code);
        Assert.Equal("gml_Object_obj_after_Create_0", code.Name.Content);
        Assert.Equal("obj_after", obj.Name.Content);
        Assert.Equal(shared ? "obj_after" : "obj_before", originalName.Content);
        Mewsrc.verify_protected_records(data);
        string raw = new Underanalyzer.Decompiler.DecompileContext(new UndertaleModLib.Decompiler.GlobalDecompileContext(data),
            code, data.ToolInfo.DecompilerSettings).DecompileToString();
        Assert.Equal("with (obj_after) x = 3; // authored", Mewsrc.resolve_for_editor(data, code, raw).Source);
    }

    [Fact]
    public void LocalObjectRenameDoesNotRewriteUnrelatedLocal()
    {
        using var data = UndertaleData.CreateNew();
        data.SetGMS2Version(2022, 0, 0, 0);
        var code = new UndertaleCode { Name = data.Strings.MakeString("gml_Script_unrelated") };
        data.Code.Add(code);
        const string source = "var obj_before = 3; return obj_before; // local";
        var compiler = new CompileGroup(data);
        compiler.QueueCodeReplace(code, source, true);
        Assert.True(compiler.Compile().Successful);
        var obj = new UndertaleGameObject { Name = data.Strings.MakeString("obj_before") };
        data.GameObjects.Add(obj);
        AssetRename.ApplyLocalObjectRename(data, obj, "obj_after");
        string raw = new Underanalyzer.Decompiler.DecompileContext(new UndertaleModLib.Decompiler.GlobalDecompileContext(data),
            code, data.ToolInfo.DecompilerSettings).DecompileToString();
        Assert.Equal(source, Mewsrc.resolve_for_editor(data, code, raw).Source);
        Mewsrc.verify_protected_records(data);
    }

    [Fact]
    public void LocalObjectRenameRollsBackIfRewrittenSourceChangesCompiledBehavior()
    {
        using var data = UndertaleData.CreateNew();
        data.SetGMS2Version(2022, 0, 0, 0);
        data.Rooms.Clear();
        data.GeneralInfo.RoomOrder.Clear();
        var obj = new UndertaleGameObject { Name = data.Strings.MakeString("obj_before") };
        data.GameObjects.Add(obj);
        var code = obj.EventHandlerFor(EventType.Create, data);
        var compiler = new CompileGroup(data);
        compiler.QueueCodeReplace(code, "var obj_after = 3; with (obj_before) x = 3; return obj_after;", true);
        Assert.True(compiler.Compile().Successful);
        var records = Mewsrc.capture_records(data);
        var strings = data.Strings.ToArray();
        Assert.ThrowsAny<Exception>(() => AssetRename.ApplyLocalObjectRename(data, obj, "obj_after"));
        Assert.Equal("obj_before", obj.Name.Content);
        Assert.Equal("gml_Object_obj_before_Create_0", code.Name.Content);
        Assert.Equal(records, Mewsrc.capture_records(data));
        Assert.Equal(strings, data.Strings.ToArray());
        Mewsrc.verify_protected_records(data);
    }

    [Fact]
    public void LocalObjectRenameRejectsOccupiedEventWithoutMutatingSource()
    {
        using var data = UndertaleData.CreateNew();
        data.SetGMS2Version(2022, 0, 0, 0);
        var obj = new UndertaleGameObject { Name = data.Strings.MakeString("obj_before") };
        data.GameObjects.Add(obj);
        var code = obj.EventHandlerFor(EventType.Create, data);
        data.Code.Add(new UndertaleCode { Name = data.Strings.MakeString("gml_Object_obj_after_Create_0") });
        var records = Mewsrc.capture_records(data);
        var strings = data.Strings.ToArray();
        Assert.ThrowsAny<Exception>(() => AssetRename.ApplyLocalObjectRename(data, obj, "obj_after"));
        Assert.Equal("obj_before", obj.Name.Content);
        Assert.Equal("gml_Object_obj_before_Create_0", code.Name.Content);
        Assert.Equal(records, Mewsrc.capture_records(data));
        Assert.Equal(strings, data.Strings.ToArray());
    }

    [Fact]
    public void object_event_rename_moves_protected_records_and_rolls_back_names()
    {
        using var data = UndertaleData.CreateNew();
        data.SetGMS2Version(2022, 0, 0, 0);
        data.Rooms.Clear();
        data.GeneralInfo.RoomOrder.Clear();
        var obj = new UndertaleGameObject { Name = data.Strings.MakeString("obj_before") };
        data.GameObjects.Add(obj);
        var code = obj.EventHandlerFor(EventType.Create, data);
        var stale = new UndertaleCode { Name = data.Strings.MakeString("gml_Script_unrelated") };
        data.Code.Add(stale);
        var compiler = new CompileGroup(data);
        compiler.QueueCodeReplace(code, "x = 3; // original event", true);
        compiler.QueueCodeReplace(stale, "return 2;", false);
        Assert.True(compiler.Compile().Successful);
        string historical = Mewsrc.EncodeEmbeddedSourceRecord(stale.Name.Content,
            Mewsrc.BuildCommentSourceSignature("return 1;"), "return 1;");
        data.Strings.MakeString(historical);
        Mewsrc.remember_loaded_records(data);
        var records = Mewsrc.capture_records(data);
        var strings = data.Strings.ToArray();
        Assert.True(AssetRename.make_plan(data, new[] { new AssetRename.Rename(AssetRename.Kind.Object, "obj_before", "obj_after") },
            out var plan, out _));
        var transaction = new UndertaleModTool.Collaboration.ResourceTransaction();
        AssetRename.Apply(data, plan, transaction);
        Assert.Equal("obj_after", obj.Name.Content);
        Assert.Equal("gml_Object_obj_after_Create_0", code.Name.Content);
        Assert.Contains(historical, Mewsrc.capture_records(data));
        Mewsrc.verify_protected_records(data, retain_unmodified_stale: true);
        var reason = new InvalidOperationException("rollback rename");
        Assert.Same(reason, transaction.Rollback(reason));
        Assert.Equal("obj_before", obj.Name.Content);
        Assert.Equal("gml_Object_obj_before_Create_0", code.Name.Content);
        Assert.Equal(records, Mewsrc.capture_records(data));
        Assert.True(strings.SequenceEqual(data.Strings, ReferenceEqualityComparer.Instance));
        Mewsrc.verify_protected_records(data, retain_unmodified_stale: true);
        AssetRename.Apply(data, plan);
        Mewsrc.verify_protected_records(data, retain_unmodified_stale: true);
        using var saved = new MemoryStream();
        UndertaleIO.Write(saved, data);
        saved.Position = 0;
        Mewsrc.verify_serialized_records(saved, data, Mewsrc.capture_records(data), retain_unmodified_stale: true);
    }

    [Fact]
    public void validated_source_rewrite_tracks_exact_records_and_preserves_history()
    {
        using var data = UndertaleData.CreateNew();
        data.SetGMS2Version(2022, 0, 0, 0);
        data.Rooms.Clear();
        data.GeneralInfo.RoomOrder.Clear();
        var obj = new UndertaleGameObject { Name = data.Strings.MakeString("obj_before") };
        data.GameObjects.Add(obj);
        var code = obj.EventHandlerFor(EventType.Create, data);
        var stale = new UndertaleCode { Name = data.Strings.MakeString("gml_Script_historical") };
        data.Code.Add(stale);
        var compiler = new CompileGroup(data);
        compiler.QueueCodeReplace(code, "with (obj_before) x = 3; // authored", true);
        compiler.QueueCodeReplace(stale, "return 2;", false);
        var compiled = compiler.Compile();
        Assert.True(compiled.Successful, compiled.Successful ? null : compiled.PrintAllErrors(false));
        string historical = Mewsrc.EncodeEmbeddedSourceRecord(stale.Name.Content,
            Mewsrc.BuildCommentSourceSignature("return 1;"), "return 1;");
        data.Strings.MakeString(historical);
        Mewsrc.remember_loaded_records(data);
        var current = new HashSet<string>(StringComparer.Ordinal);
        Mewsrc.verify_protected_records(data, retain_unmodified_stale: true, current_roots: current);
        Assert.Contains(code.Name.Content, current);
        Assert.DoesNotContain(stale.Name.Content, current);
        Assert.True(AssetRename.make_plan(data, new[] { new AssetRename.Rename(AssetRename.Kind.Object, "obj_before", "obj_after") },
            out var plan, out _));
        AssetRename.Apply(data, plan);
        Assert.True(current.Remove("gml_Object_obj_before_Create_0"));
        current.Add(code.Name.Content);
        Assert.Throws<InvalidOperationException>(() => Mewsrc.verify_protected_records(data,
            retain_unmodified_stale: true, required_current_roots: current));
        var before = Mewsrc.capture_records(data);
        string raw = new Underanalyzer.Decompiler.DecompileContext(new UndertaleModLib.Decompiler.GlobalDecompileContext(data),
            code, data.ToolInfo.DecompilerSettings).DecompileToString();
        var value = data.Strings.Single(value => Mewsrc.TryDecodeEmbeddedSourceRecord(value.Content, out var record) &&
            record.CodeName == code.Name.Content);
        string original = value.Content;
        const string authored = "with (obj_after) x = 3; // authored";
        string updated = Mewsrc.EncodeEmbeddedSourceRecord(code.Name.Content, Mewsrc.BuildCommentSourceSignature(raw), authored);
        var transaction = new UndertaleModLib.Compiler.ResourceTransaction();
        Assert.Throws<InvalidOperationException>(() => Mewsrc.rewrite_validated_rename_records(data, code.Name.Content,
            new[] { (value, original + "tampered", updated) }, transaction));
        Mewsrc.rewrite_validated_rename_records(data, code.Name.Content, new[] { (value, original, updated) }, transaction);
        Mewsrc.verify_protected_records(data, retain_unmodified_stale: true, required_current_roots: current);
        Assert.Equal(authored, Mewsrc.resolve_for_editor(data, code, raw).Source);
        Assert.Contains(historical, Mewsrc.capture_records(data));
        using var stream = new MemoryStream();
        UndertaleIO.Write(stream, data);
        stream.Position = 0;
        using var reopened = UndertaleIO.Read(stream, (warning, important) =>
        {
            if (important)
                throw new InvalidDataException(warning);
        });
        reopened.ToolInfo.DecompilerSettings = data.ToolInfo.DecompilerSettings;
        Mewsrc.remember_loaded_records(reopened, data);
        Mewsrc.verify_protected_records(reopened, retain_unmodified_stale: true, required_current_roots: current);
        var reason = new InvalidOperationException("restore export source scope");
        Assert.Same(reason, transaction.Rollback(reason));
        Assert.Equal(before, Mewsrc.capture_records(data));
        Assert.Throws<InvalidOperationException>(() => Mewsrc.verify_protected_records(data,
            retain_unmodified_stale: true, required_current_roots: current));
        Assert.Contains(historical, Mewsrc.capture_records(reopened));
        Mewsrc.verify_protected_records(reopened, retain_unmodified_stale: true, required_current_roots: current);
    }
    [Fact]
    public void rename_transaction_rolls_back()
    {
        using var data = UndertaleData.CreateNew();
        data.SetGMS2Version(2022, 0, 0, 0);
        data.Rooms.Clear();
        data.GeneralInfo.RoomOrder.Clear();
        var obj = new UndertaleGameObject { Name = data.Strings.MakeString("obj_before") };
        var sprite = new UndertaleSprite { Name = data.Strings.MakeString("spr_before") };
        data.GameObjects.Add(obj);
        data.Sprites.Add(sprite);
        var code = obj.EventHandlerFor(EventType.Create, data);
        var compiler = new CompileGroup(data);
        const string oldSource = "with (obj_before) x = spr_before; // authored";
        const string newSource = "with (obj_after) x = spr_after; // authored";
        compiler.QueueCodeReplace(code, oldSource, true);
        Assert.True(compiler.Compile().Successful);
        Mewsrc.verify_protected_records(data);
        var strings = data.Strings.ToArray();
        var records = Mewsrc.capture_records(data);
        var instructions = code.Instructions.ToArray();
        var originalName = code.Name;
        Assert.True(AssetRename.make_plan(data, new[]
        {
            new AssetRename.Rename(AssetRename.Kind.Object, "obj_before", "obj_after"),
            new AssetRename.Rename(AssetRename.Kind.Sprite, "spr_before", "spr_after")
        }, out var plan, out _));
        var transaction = new UndertaleModTool.Collaboration.ResourceTransaction();
        var events = AssetRename.apply_rename(data, plan, transaction);
        Assert.Single(events);
        Assert.Same(code, events[0].Code);
        Assert.Same(obj, data.GameObjects[0]);
        Assert.Same(sprite, data.Sprites[0]);
        Assert.Equal("obj_after", obj.Name.Content);
        Assert.Equal("spr_after", sprite.Name.Content);
        Assert.Equal("gml_Object_obj_after_Create_0", code.Name.Content);
        Assert.Equal(instructions, code.Instructions);
        string raw = new Underanalyzer.Decompiler.DecompileContext(new UndertaleModLib.Decompiler.GlobalDecompileContext(data),
            code, data.ToolInfo.DecompilerSettings).DecompileToString();
        Assert.Equal(newSource, Mewsrc.resolve_for_editor(data, code, raw).Source);
        var failure = new InvalidOperationException();
        Assert.Same(failure, transaction.Rollback(failure));
        Assert.Equal("obj_before", obj.Name.Content);
        Assert.Equal("spr_before", sprite.Name.Content);
        Assert.Same(originalName, code.Name);
        Assert.Equal(strings, data.Strings.ToArray());
        Assert.Equal(records, Mewsrc.capture_records(data));
        Assert.Equal(instructions, code.Instructions);
        Mewsrc.verify_protected_records(data);
        var completed = new UndertaleModTool.Collaboration.ResourceTransaction();
        AssetRename.apply_rename(data, plan, completed);
        completed.Complete();
        Assert.Equal("obj_after", obj.Name.Content);
        Assert.Equal("spr_after", sprite.Name.Content);
        Mewsrc.verify_protected_records(data);
    }
}
