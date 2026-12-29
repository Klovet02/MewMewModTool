using System;
using System.IO;
using System.Collections.Generic;
using System.Linq;
using System.Security.Cryptography;
using System.Text;
using Underanalyzer.Decompiler;
using UndertaleModLib;
using UndertaleModLib.Compiler;
using UndertaleModLib.Decompiler;
using UndertaleModLib.Models;
using Xunit;

namespace UndertaleModLibTests;

public class MewsrcPresentationCompatibilityTest
{
    private const string name = "gml_Script_presentation_compatibility";
    private const string authored = "// authored source\nif (global.enabled)\n    global.result = 1;\nglobal.other = 2;";

    private static UndertaleCode create_code(UndertaleData data)
    {
        data.SetGMS2Version(2022, 0, 0, 0);
        data.Rooms.Clear();
        data.GeneralInfo.RoomOrder.Clear();
        var code = new UndertaleCode { Name = data.Strings.MakeString(name) };
        data.Code.Add(code);
        var group = new CompileGroup(data);
        group.QueueCodeReplace(code, authored, false);
        Assert.True(group.Compile().Successful);
        return code;
    }

    private static string decompile(UndertaleData data, UndertaleCode code, IDecompileSettings settings) =>
        new DecompileContext(new GlobalDecompileContext(data), code, settings).DecompileToString();

    [Theory]
    [InlineData(true, 1)]
    [InlineData(true, 2)]
    [InlineData(false, 2)]
    public void embedded_source_resolves_across_brace_preferences(bool original_braces, int version)
    {
        using var data = UndertaleData.CreateNew();
        var code = create_code(data);
        string original = decompile(data, code, new DecompileSettings { RemoveSingleLineBlockBraces = original_braces });
        var active = new DecompileSettings { RemoveSingleLineBlockBraces = !original_braces };
        data.ToolInfo.DecompilerSettings = active;
        string raw = decompile(data, code, active);
        Assert.NotEqual(Mewsrc.BuildCommentSourceSignature(original), Mewsrc.BuildCommentSourceSignature(raw));
        data.Strings.MakeString(Mewsrc.EncodeEmbeddedSourceRecord(name, Mewsrc.BuildCommentSourceSignature(original), authored, version));
        Mewsrc.remember_loaded_records(data);
        string[] before = Mewsrc.capture_records(data);
        Assert.Equal(authored, Mewsrc.ResolveDecompiled(name, raw, new Mewsrc.SourceIndex(data)).Source);
        Assert.Equal(authored, Mewsrc.resolve_for_editor(data, code, raw, promote_legacy: false).Source);
        Mewsrc.verify_protected_records(data);
        Assert.Equal(before, Mewsrc.capture_records(data));
        Assert.Same(active, data.ToolInfo.DecompilerSettings);
        Assert.Equal(!original_braces, active.RemoveSingleLineBlockBraces);
        using var stream = new MemoryStream();
        UndertaleIO.Write(stream, data);
        stream.Position = 0;
        Mewsrc.verify_serialized_records(stream, data, before);
    }

    [Fact]
    public void equivalent_literals_are_verified_against_actual_alternate_decompile()
    {
        using var data = UndertaleData.CreateNew();
        var code = create_code(data);
        string raw = decompile(data, code, data.ToolInfo.DecompilerSettings);
        string alternate = decompile(data, code, new DecompileSettings { RemoveSingleLineBlockBraces = true });
        string alternate_source = "// preserved comment\n" + alternate;
        string record = Mewsrc.EncodeEmbeddedSourceRecord(name, new string('0', 64), alternate_source);
        var stored = data.Strings.MakeString(record);
        Assert.Equal(alternate_source, Mewsrc.ResolveDecompiled(name, raw, new Mewsrc.SourceIndex(data)).Source);
        stored.Content = Mewsrc.EncodeEmbeddedSourceRecord(name, new string('0', 64), alternate_source.Replace("= 1;", "= 99;"));
        Assert.Equal("underanalyzer-decompiled", Mewsrc.ResolveDecompiled(name, raw, new Mewsrc.SourceIndex(data)).Provenance);
    }

    [Fact]
    public void canonical_source_with_omitted_condition_parentheses_survives_signature_drift()
    {
        using var data = UndertaleData.CreateNew();
        var code = create_code(data);
        string raw = decompile(data, code, data.ToolInfo.DecompilerSettings);
        string alternate = decompile(data, code, new DecompileSettings { RemoveSingleLineBlockBraces = true });
        string stored_source = "// keep authored comment\n" + GmlTernaryAnalysis.OmitConditionParentheses(alternate);
        Assert.NotEqual(alternate, GmlTernaryAnalysis.OmitConditionParentheses(alternate));
        string signature = new string('0', 64);
        var record = data.Strings.MakeString(Mewsrc.EncodeEmbeddedSourceRecord(name, signature, stored_source));
        Mewsrc.remember_loaded_records(data);
        string[] before = Mewsrc.capture_records(data);
        Assert.Equal(stored_source, Mewsrc.resolve_for_editor(data, code, raw, promote_legacy: false).Source);
        Assert.Equal(before, Mewsrc.capture_records(data));
        record.Content = Mewsrc.EncodeEmbeddedSourceRecord(name, signature, stored_source.Replace("= 1;", "= 99;"));
        Assert.Equal("underanalyzer-decompiled", Mewsrc.ResolveDecompiled(name, raw, new Mewsrc.SourceIndex(data)).Provenance);
    }

    [Fact]
    public void export_keeps_resource_names()
    {
        using var data = UndertaleData.CreateNew();
        data.GameObjects.Clear();
        data.GameObjects.Add(new UndertaleGameObject { Name = data.Strings.MakeString("obj_other") });
        data.GameObjects.Add(new UndertaleGameObject { Name = data.Strings.MakeString("obj_shake") });
        var code = create_code(data);
        const string source = "// preserved resource name\nglobal.target = obj_shake;";
        var group = new CompileGroup(data);
        group.QueueCodeReplace(code, "global.target = 1;", false);
        Assert.True(group.Compile().Successful);
        string raw = decompile(data, code, data.ToolInfo.DecompilerSettings);
        Assert.Contains("global.target = 1;", raw);
        string signature = Mewsrc.BuildCommentSourceSignature(source);
        Assert.NotEqual(signature, Mewsrc.BuildCommentSourceSignature(raw));
        var record = data.Strings.MakeString(Mewsrc.EncodeEmbeddedSourceRecord(name, signature, source));
        Mewsrc.remember_loaded_records(data);
        string[] before = Mewsrc.capture_records(data);
        var sourceIndex = new Mewsrc.SourceIndex(data);
        var exported = Mewsrc.ResolveDecompiled(name, raw, sourceIndex);
        Assert.Equal("mewsrc:2-verified", exported.Provenance);
        Assert.Equal(source, exported.Source);
        Assert.Equal(Mewsrc.resolve_for_editor(data, code, raw, promote_legacy: false).Source, exported.Source);
        Assert.Equal(before, Mewsrc.capture_records(data));
        record.Content = Mewsrc.EncodeEmbeddedSourceRecord(name, signature, source.Replace("obj_shake", "obj_other"));
        Assert.Equal(raw, Mewsrc.ResolveDecompiled(name, raw, new Mewsrc.SourceIndex(data)).Source);
    }

    [Fact]
    public void missing_record_keeps_names()
    {
        using var data = UndertaleData.CreateNew();
        data.GameObjects.Clear();
        data.Sprites.Clear();
        data.GameObjects.Add(new UndertaleGameObject { Name = data.Strings.MakeString("obj_unused") });
        data.GameObjects.Add(new UndertaleGameObject { Name = data.Strings.MakeString("obj_target") });
        data.Sprites.Add(new UndertaleSprite { Name = data.Strings.MakeString("spr_unused") });
        data.Sprites.Add(new UndertaleSprite { Name = data.Strings.MakeString("spr_target") });
        var index = new Mewsrc.SourceIndex(data);
        const string prior = """
            wrapper(0, spr_target);
            another_wrapper(obj_target);
            global.value = 7;
            global.literal = 1;
            """;
        const string raw = """
            wrapper(0, 1);
            another_wrapper(1);
            global.value = 8;
            global.literal = 1;
            """;
        string restored = index.restore_names(name, prior, raw);
        Assert.Equal(raw.Replace("wrapper(0, 1)", "wrapper(0, spr_target)")
            .Replace("another_wrapper(1)", "another_wrapper(obj_target)"), restored);
        Assert.False(index.has_record(name));
        Assert.Equal(raw, index.restore_names(name, prior.Replace("spr_target", "spr_unused")
            .Replace("obj_target", "obj_unused"), raw));
        Assert.Equal("wrapper(0, 2);", index.restore_names(name, "wrapper(0, spr_target);", "wrapper(0, 2);"));
        Assert.Equal("wrapper(0, 1); // new comment", index.restore_names(name,
            "wrapper(0, spr_unused); // old comment", "wrapper(0, 1); // new comment"));
        Assert.Equal("wrapper(0, spr_target); // new comment", index.restore_names(name,
            "wrapper(0, spr_target); // old comment", "wrapper(0, 1); // new comment"));
        Assert.Equal("wrapper(0, 1);\nwrapper(0, 1);", index.restore_names(name,
            "wrapper(0, spr_target);", "wrapper(0, 1);\nwrapper(0, 1);"));
        var record = data.Strings.MakeString(Mewsrc.EncodeEmbeddedSourceRecord(name, Mewsrc.BuildCommentSourceSignature(raw), raw));
        Assert.Equal(raw, new Mewsrc.SourceIndex(data).restore_names(name, prior, raw));
    }

    [Fact]
    public void wrapper_asset_names()
    {
        using var data = UndertaleData.CreateNew();
        data.SetGMS2Version(2022, 0, 0, 0);
        data.GeneralInfo.Name = data.Strings.MakeString("deltarune");
        GameSpecificResolver.Initialize(data);
        data.GameObjects.Clear();
        data.Sprites.Clear();
        data.Sounds.Clear();
        data.GameObjects.Add(new UndertaleGameObject { Name = data.Strings.MakeString("obj_unused") });
        data.GameObjects.Add(new UndertaleGameObject { Name = data.Strings.MakeString("obj_target") });
        data.Sprites.Add(new UndertaleSprite { Name = data.Strings.MakeString("spr_unused") });
        data.Sprites.Add(new UndertaleSprite { Name = data.Strings.MakeString("spr_target") });
        data.Sounds.Add(new UndertaleSound { Name = data.Strings.MakeString("snd_unused") });
        data.Sounds.Add(new UndertaleSound { Name = data.Strings.MakeString("snd_target") });
        var method = data.Strings.MakeString("method");
        data.Functions.Add(new UndertaleFunction { Name = method, NameStringID = data.Strings.IndexOf(method) });
        var wrapper = new UndertaleCode { Name = data.Strings.MakeString("gml_GlobalScript_wrappers") };
        data.Code.Add(wrapper);
        data.GlobalInitScripts.Add(new UndertaleGlobalInit { Code = wrapper });
        var group = new CompileGroup(data);
        group.QueueCodeReplace(wrapper, """
            function c_msgsprite(a, b) { return b; }
            function c_sprite_set(a, b, c, d) { return b; }
            function sprite_set(a, b) { return b; }
            function i_cr(a, b = 0, c = 0) { return c; }
            function snd_play_flowery(a) { return a; }
            function scr_delay_var(a, b, c) { return b; }
            """, true);
        var compiled = group.Compile();
        Assert.True(compiled.Successful, compiled.Successful ? null : compiled.PrintAllErrors(false));
        var code = create_code(data);
        group = new CompileGroup(data);
        group.QueueCodeReplace(code, """
            c_msgsprite(0, 1);
            c_sprite_set(0, 1, 1, 1);
            sprite_set(0, 1);
            i_cr(1);
            i_cr(1, 1, 1);
            snd_play_flowery(1);
            scr_delay_var("sprite_index", 1, 1);
            scr_delay_var("image_index", 1, 1);
            scr_delay_var(global.property, 1, 1);
            scr_delay_var(global.property + "", 1, 1);
            """, false);
        compiled = group.Compile();
        Assert.True(compiled.Successful, compiled.Successful ? null : compiled.PrintAllErrors(false));
        var index = new Mewsrc.SourceIndex(data);
        Assert.False(index.has_record(code.Name.Content));
        string raw = decompile(data, code, data.ToolInfo.DecompilerSettings);
        string source = Mewsrc.ResolveDecompiled(code.Name.Content, raw, index).Source;
        Assert.Contains("c_msgsprite(0, spr_target);", source);
        Assert.Contains("c_sprite_set(0, spr_target, 1, 1);", source);
        Assert.Contains("sprite_set(0, spr_target);", source);
        Assert.Contains("i_cr(obj_target);", source);
        Assert.Contains("i_cr(1, 1, obj_target);", source);
        Assert.Contains("snd_play_flowery(snd_target);", source);
        Assert.Contains("scr_delay_var(\"sprite_index\", spr_target, 1);", source);
        Assert.Contains("scr_delay_var(\"image_index\", 1, 1);", source);
        Assert.Contains("scr_delay_var(global.property, 1, 1);", source);
        Assert.Contains("scr_delay_var(global.property + \"\", 1, 1);", source);
    }

    [Theory]
    [InlineData("global.target = noone;", "global.target = -4;", true)]
    [InlineData("return other;", "return -2;", true)]
    [InlineData("global.target = [noone, other];", "global.target = [-4, -2];", true)]
    [InlineData("if (global.target == noone) exit;", "if (global.target == -4) exit;", true)]
    [InlineData("global.target = noone;", "global.target = -3;", false)]
    [InlineData("global.target = noone;", "global.target = +4;", false)]
    [InlineData("global.target = value + noone;", "global.target = value - 4;", false)]
    [InlineData("global.target = value - noone;", "global.target = value - 4;", false)]
    [InlineData("global.target = global.noone;", "global.target = -4;", false)]
    [InlineData("global.target = noone;", "global.target = -4 + 1;", false)]
    public void signed_builtins_keep_strict_structure(string source, string raw, bool equivalent)
    {
        using var data = UndertaleData.CreateNew();
        var resources = (new Dictionary<string, string>(StringComparer.Ordinal),
            new Dictionary<string, int>(StringComparer.Ordinal));
        Assert.Equal(equivalent, Mewsrc.HasEquivalentStoredPresentation(data, resources, source, raw));
        Assert.Equal(equivalent, Mewsrc.HasEquivalentStoredPresentation(data, resources, raw, source));
    }

    [Fact]
    public void signed_builtin_signature_drift_keeps_authored_source()
    {
        using var data = UndertaleData.CreateNew();
        var code = create_code(data);
        data.Sprites.Clear();
        data.Sprites.Add(new UndertaleSprite { Name = data.Strings.MakeString("spr_source_test") });
        const string source = "// authored source\nvar target = noone;\nglobal.target = target;\nglobal.sprite = spr_source_test;\nglobal.color = #FC93F5;";
        const string raw = "var target = -4;\nglobal.target = target;\nglobal.sprite = 0;\nglobal.color = 16094204;";
        var group = new CompileGroup(data);
        group.QueueCodeReplace(code, raw, false);
        Assert.True(group.Compile().Successful);
        string record = Mewsrc.EncodeEmbeddedSourceRecord(name, new string('0', 64), source);
        data.Strings.MakeString(record);
        Mewsrc.remember_loaded_records(data);
        var index = new Mewsrc.SourceIndex(data);
        Assert.Equal(source, Mewsrc.ResolveDecompiled(name, raw, index).Source);
        Assert.Equal("underanalyzer-decompiled",
            Mewsrc.ResolveDecompiled(name, raw.Replace("-4", "-3"), index).Provenance);
        Assert.Equal(new[] { record }, Mewsrc.capture_records(data));
    }

    [Fact]
    public void condition_presentation_does_not_equate_different_logical_grouping()
    {
        using var data = UndertaleData.CreateNew();
        var code = create_code(data);
        var group = new CompileGroup(data);
        group.QueueCodeReplace(code, "if ((global.a || global.b) && global.c) global.result = 1;", false);
        Assert.True(group.Compile().Successful);
        string raw = decompile(data, code, data.ToolInfo.DecompilerSettings);
        string alternate = decompile(data, code, new DecompileSettings { RemoveSingleLineBlockBraces = true });
        string equivalent = GmlTernaryAnalysis.OmitConditionParentheses(GmlTernaryAnalysis.SimplifyRedundantParentheses(alternate));
        var record = data.Strings.MakeString(Mewsrc.EncodeEmbeddedSourceRecord(name, new string('0', 64), equivalent));
        Assert.Equal(equivalent, Mewsrc.resolve_for_editor(data, code, raw, promote_legacy: false).Source);
        string wrong = equivalent.Replace("(global.a || global.b)", "global.a || global.b");
        Assert.NotEqual(equivalent, wrong);
        record.Content = Mewsrc.EncodeEmbeddedSourceRecord(name, new string('0', 64), wrong);
        Assert.Equal("underanalyzer-decompiled", Mewsrc.ResolveDecompiled(name, raw, new Mewsrc.SourceIndex(data)).Provenance);
    }

    [Fact]
    public void loop_reconstruction_setting_does_not_invalidate_an_exact_record()
    {
        using var data = UndertaleData.CreateNew();
        var code = create_code(data);
        const string loop_source = "// authored loop\nvar i = 0;\nwhile (i < 10)\n{\n    global.result += i;\n    i++;\n}";
        var group = new CompileGroup(data);
        group.QueueCodeReplace(code, loop_source, false);
        Assert.True(group.Compile().Successful);
        var old = new DecompileSettings { InferForLoopsFromWhilePatterns = false };
        var active = new DecompileSettings { InferForLoopsFromWhilePatterns = true };
        data.ToolInfo.DecompilerSettings = active;
        string original = decompile(data, code, old);
        string raw = decompile(data, code, active);
        Assert.NotEqual(Mewsrc.BuildCommentSourceSignature(original), Mewsrc.BuildCommentSourceSignature(raw));
        data.Strings.MakeString(Mewsrc.EncodeEmbeddedSourceRecord(name, Mewsrc.BuildCommentSourceSignature(original), loop_source));
        Assert.Equal(loop_source, Mewsrc.ResolveDecompiled(name, raw, new Mewsrc.SourceIndex(data)).Source);
    }

    [Fact]
    public void alternate_presentation_does_not_authorize_stale_or_hypothetical_code()
    {
        using var data = UndertaleData.CreateNew();
        var code = create_code(data);
        string original = decompile(data, code, new DecompileSettings { RemoveSingleLineBlockBraces = true });
        string raw = decompile(data, code, data.ToolInfo.DecompilerSettings);
        string record = Mewsrc.EncodeEmbeddedSourceRecord(name, Mewsrc.BuildCommentSourceSignature(original), authored);
        data.Strings.MakeString(record);
        Assert.Equal(authored, Mewsrc.ResolveDecompiled(name, raw, new Mewsrc.SourceIndex(data)).Source);
        Assert.Equal("underanalyzer-decompiled", Mewsrc.ResolveDecompiled(name, raw.Replace("= 1;", "= 99;"), new Mewsrc.SourceIndex(data)).Provenance);
        data.Strings.Single(s => s.Content == record).Content = "";
        var group = new CompileGroup(data);
        group.QueueCodeReplace(code, authored.Replace("= 1;", "= 99;"), false);
        Assert.True(group.Compile().Successful);
        data.Strings.MakeString(record);
        string changed = decompile(data, code, data.ToolInfo.DecompilerSettings);
        Assert.Equal("underanalyzer-decompiled", Mewsrc.ResolveDecompiled(name, changed, new Mewsrc.SourceIndex(data)).Provenance);
        Assert.Throws<InvalidOperationException>(() => Mewsrc.verify_protected_records(data));
    }

    [Fact]
    public void legacy_sidecar_recovery_accepts_verified_alternate_braces_without_rewriting_sidecar()
    {
        using var data = UndertaleData.CreateNew();
        var code = create_code(data);
        string original = decompile(data, code, new DecompileSettings { RemoveSingleLineBlockBraces = true });
        string raw = decompile(data, code, data.ToolInfo.DecompilerSettings);
        string directory = Path.Combine(Path.GetTempPath(), "mewsrc-profile-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(directory);
        try
        {
            string win = Path.Combine(directory, "test.win");
            string key = Path.GetFullPath(win) + "\n" + name;
            string sidecar = Path.Combine(directory, Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(key))) + ".txt");
            static string encode(string text) => Convert.ToBase64String(Encoding.UTF8.GetBytes(text));
            File.WriteAllLines(sidecar, ["MMMT_COMMENTED_SOURCE_V1", encode(key), Mewsrc.BuildCommentSourceSignature(original), encode(authored)]);
            byte[] before = File.ReadAllBytes(sidecar);
            Assert.Equal(1, Mewsrc.import_legacy_sidecars(data, win, directory));
            Assert.Equal(authored, Mewsrc.resolve_for_editor(data, code, raw).Source);
            Assert.Equal(before, File.ReadAllBytes(sidecar));
            Mewsrc.verify_protected_records(data);
        }
        finally
        {
            Directory.Delete(directory, true);
        }
    }
}
