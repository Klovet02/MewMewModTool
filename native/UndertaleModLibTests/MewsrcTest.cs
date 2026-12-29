using System;
using System.IO;
using System.Linq;
using UndertaleModLib;
using UndertaleModLib.Models;
using UndertaleModLib.Decompiler;
using Underanalyzer.Decompiler;
using Xunit;

namespace UndertaleModLibTests;

public class MewsrcTest
{
    [Fact]
    public void TargetedSourceIndexMatchesOnlyTheRequestedCode()
    {
        using var data = UndertaleData.CreateNew();
        string first = Mewsrc.EncodeEmbeddedSourceRecord("gml_Script_a", Mewsrc.BuildCommentSourceSignature("return 1;"), "return 1; // a");
        string second = Mewsrc.EncodeEmbeddedSourceRecord("gml_Script_b", Mewsrc.BuildCommentSourceSignature("return 2;"), "return 2; // b");
        data.Strings.MakeString(first);
        data.Strings.MakeString(second);
        var index = new Mewsrc.SourceIndex(data, "gml_Script_b");
        Assert.False(index.has_record("gml_Script_a"));
        Assert.Equal("return 2; // b", Mewsrc.ResolveDecompiled("gml_Script_b", "return 2;", index).Source);
        Assert.Equal("return 1;", Mewsrc.ResolveDecompiled("gml_Script_a", "return 1;", index).Source);
    }

    [Theory]
    [InlineData(2022, 0)]
    [InlineData(2022, 5)]
    public void SerializedMewsrcValidationWithEmbeddedMedia(int major, int minor)
    {
        using var data = UndertaleData.CreateNew();
        data.SetGMS2Version((uint)major, (uint)minor, 0, 0);
        data.Rooms.Clear();
        data.GeneralInfo.RoomOrder.Clear();
        var sequences = new UndertaleChunkSEQN();
        data.FORM.Chunks["SEQN"] = sequences;
        data.FORM.ChunksTypeDict[sequences.GetType()] = sequences;
        var code = new UndertaleCode { Name = data.Strings.MakeString("gml_Script_mediafixture") };
        data.Code.Add(code);
        data.CodeLocals.Add(new UndertaleCodeLocals { Name = code.Name });
        var group = new UndertaleModLib.Compiler.CompileGroup(data);
        group.QueueCodeReplace(code, "return 7; // kept", true);
        Assert.True(group.Compile().Successful);
        data.EmbeddedAudio.Add(new UndertaleEmbeddedAudio { Data = new byte[1024 * 1024] });
        foreach (int size in new[] { 32, 64 })
            data.EmbeddedTextures.Add(new UndertaleEmbeddedTexture
            {
                TextureData = new UndertaleEmbeddedTexture.TexData
                {
                    Image = new UndertaleModLib.Util.GMImage(size, size).ConvertToPng()
                }
            });
        using var stream = new MemoryStream();
        UndertaleIO.Write(stream, data);
        stream.Position = 0;
        Mewsrc.verify_serialized_records(stream, data, Mewsrc.capture_records(data));
        stream.Position = 0;
        using var reopened = UndertaleIO.Read(stream);
        Assert.Equal(1024 * 1024, reopened.EmbeddedAudio[0].Data.Length);
        Assert.Equal(32, reopened.EmbeddedTextures[0].TextureData.Width);
        Assert.Equal(64, reopened.EmbeddedTextures[1].TextureData.Width);
    }

    [Fact]
    public void collaboration_export_aborts_on_failed_decompile_with_stale_record()
    {
        using var data = UndertaleData.CreateNew();
        data.SetGMS2Version(2022, 0, 0, 0);
        var code = new UndertaleCode { Name = data.Strings.MakeString("gml_Script_export_fixture") };
        data.Code.Add(code);
        var compiler = new UndertaleModLib.Compiler.CompileGroup(data);
        compiler.QueueCodeReplace(code, "return 2;", false);
        Assert.True(compiler.Compile().Successful);
        data.Strings.MakeString(Mewsrc.EncodeEmbeddedSourceRecord(code.Name.Content,
            Mewsrc.BuildCommentSourceSignature("return 1;"), "return 1; // stale"));
        string raw = Mewsrc.decompile_for_export(code.Name.Content, () =>
            new DecompileContext(new GlobalDecompileContext(data), code, data.ToolInfo.DecompilerSettings).DecompileToString());
        Assert.Equal("underanalyzer-decompiled", Mewsrc.ResolveDecompiled(code.Name.Content, raw, new Mewsrc.SourceIndex(data)).Provenance);
        var failure = new InvalidDataException("injected decompiler failure");
        var error = Assert.Throws<Mewsrc.ExportSourceUnavailableException>(() =>
            Mewsrc.decompile_for_export(code.Name.Content, () => throw failure));
        Assert.Contains(code.Name.Content, error.Message);
        Assert.Same(failure, error.InnerException);
    }

    [Theory]
    [InlineData(1, "25f8cb3baabdffbb95a2499cef920e653ac6d7add954637bb67f15d7deac67db")]
    [InlineData(1, "ed31e06200462fc2d4fddc91598ce67e0a6525834dd3fddd247ed8df1700abd6")]
    [InlineData(2, "ed31e06200462fc2d4fddc91598ce67e0a6525834dd3fddd247ed8df1700abd6")]
    public void legacy_embedded_record_fixture(int version, string signature)
    {
        using var data = UndertaleData.CreateNew();
        const string name = "gml_Script_legacy_fixture";
        string record = $"mewsrc:{version}:Z21sX1NjcmlwdF9sZWdhY3lfZml4dHVyZQ==:{signature}:H4sIAAAAAAAC/9PXV/BJTU9MrlRILC3JyC9KTVEoSa0o4eUqSi0pLcpTSI5PyilNteblAgAgI4CaKQAAAA==";
        data.Strings.MakeString(record);
        var index = new Mewsrc.SourceIndex(data);
        Assert.Equal("// Legacy authored text\r\nreturn c_blue;\r\n",
            Mewsrc.ResolveDecompiled(name, "return c_blue;\n", index).Source);
        Assert.Equal($"mewsrc:{version}-verified",
            Mewsrc.ResolveDecompiled(name, "return c_blue;\n", index).Provenance);
        Assert.Equal("underanalyzer-decompiled", Mewsrc.ResolveDecompiled(name, "return c_red;", index).Provenance);
    }

    [Fact]
    public void legacy_sidecar_import_preserves_valid_source_without_changing_sidecar()
    {
        using var data = UndertaleData.CreateNew();
        data.SetGMS2Version(2022, 0, 0, 0);
        var code = new UndertaleCode { Name = data.Strings.MakeString("gml_Script_sidecar") };
        data.Code.Add(code);
        var compiler = new UndertaleModLib.Compiler.CompileGroup(data);
        compiler.QueueCodeReplace(code, "return 1;", false);
        Assert.True(compiler.Compile().Successful);
        string raw = new DecompileContext(new GlobalDecompileContext(data), code,
            data.ToolInfo.DecompilerSettings).DecompileToString();
        string directory = Path.Combine(Path.GetTempPath(), "mewsrc-test-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(directory);
        try
        {
            string win = Path.Combine(directory, "test.win");
            string key = Path.GetFullPath(win) + "\n" + code.Name.Content;
            string sidecar = Path.Combine(directory, Convert.ToHexStringLower(System.Security.Cryptography.SHA256.HashData(
                System.Text.Encoding.UTF8.GetBytes(key))) + ".txt");
            const string source = "return 1; // legacy sidecar";
            string encode(string text) => Convert.ToBase64String(System.Text.Encoding.UTF8.GetBytes(text));
            string[] record = ["MMMT_COMMENTED_SOURCE_V1", encode(key), Mewsrc.BuildCommentSourceSignature("return 2;"), encode("return 2;")];
            File.WriteAllLines(sidecar, record);
            Assert.Equal(0, Mewsrc.import_legacy_sidecars(data, win, directory));
            Assert.False(new Mewsrc.SourceIndex(data).has_record(code.Name.Content));
            var recovery = Assert.Throws<InvalidOperationException>(() => Mewsrc.verify_legacy_recovery(data));
            Assert.Contains(code.Name.Content, recovery.Message);
            Mewsrc.verify_legacy_recovery(data, "unrelated_code");
            Assert.Throws<InvalidOperationException>(() => Mewsrc.verify_protected_records(data));
            Assert.Throws<InvalidOperationException>(() => Mewsrc.resolve_for_editor(data, code, raw));
            record[2] = Mewsrc.BuildCommentSourceSignature(raw);
            record[3] = encode(source);
            File.WriteAllLines(sidecar, record.Concat(new[] { "" }));
            byte[] original = File.ReadAllBytes(sidecar);
            Assert.Equal(1, Mewsrc.import_legacy_sidecars(data, win, directory));
            Mewsrc.verify_legacy_recovery(data);
            Assert.Equal(source, Mewsrc.resolve_for_editor(data, code, raw).Source);
            Assert.Equal(original, File.ReadAllBytes(sidecar));
            Assert.Equal(0, Mewsrc.import_legacy_sidecars(data, win, directory));
        }
        finally
        {
            Directory.Delete(directory, true);
        }
    }

    [Fact]
    public void canonical_record_recovers_verified_legacy_presentation()
    {
        using var data = UndertaleData.CreateNew();
        const string name = "gml_Script_presentation";
        const string source = "return c_red; // authored";
        data.Strings.MakeString(Mewsrc.EncodeEmbeddedSourceRecord(name, Mewsrc.BuildSignature("return 7;"), source));
        Assert.Equal(source, Mewsrc.ResolveDecompiled(name, "return 255;", new Mewsrc.SourceIndex(data)).Source);
        Assert.Equal("underanalyzer-decompiled", Mewsrc.ResolveDecompiled(name, "return 256;", new Mewsrc.SourceIndex(data)).Provenance);
        Assert.Equal("underanalyzer-decompiled", Mewsrc.ResolveDecompiled(name, "return (255);", new Mewsrc.SourceIndex(data)).Provenance);
        data.Strings.MakeString(Mewsrc.EncodeEmbeddedSourceRecord(name, Mewsrc.BuildSignature("return 255;"), "return 255; // older", 1));
        Assert.Equal(source, Mewsrc.ResolveDecompiled(name, "return 255;", new Mewsrc.SourceIndex(data)).Source);
        data.Strings.MakeString(Mewsrc.EncodeEmbeddedSourceRecord(name, Mewsrc.BuildSignature("return 8;"), "return c_red; // conflicting"));
        Assert.Throws<InvalidOperationException>(() =>
            Mewsrc.ResolveDecompiled(name, "return 255;", new Mewsrc.SourceIndex(data)));
    }

    [Fact]
    public void legacy_record_recovers_presentation_without_replacing_fresh_structure()
    {
        using var data = UndertaleData.CreateNew();
        const string name = "gml_Script_legacy_presentation";
        const string source = "return c_red; // authored";
        data.Strings.MakeString(Mewsrc.EncodeEmbeddedSourceRecord(name, Mewsrc.BuildSignature("return 7;"), source, 1));
        var resolved = Mewsrc.ResolveDecompiled(name, "return (255);", new Mewsrc.SourceIndex(data));
        Assert.Equal("mewsrc:1-verified", resolved.Provenance);
        Assert.Contains("(c_red)", resolved.Source);
        Assert.Contains("// authored", resolved.Source);
        Assert.Equal("underanalyzer-decompiled", Mewsrc.ResolveDecompiled(name, "return (256);", new Mewsrc.SourceIndex(data)).Provenance);
    }

    [Fact]
    public void editor_promotes_verified_v1_record_without_replacing_string_identity()
    {
        using var data = UndertaleData.CreateNew();
        data.SetGMS2Version(2022, 0, 0, 0);
        const string name = "gml_Script_promotion";
        var code = new UndertaleCode { Name = data.Strings.MakeString(name) };
        data.Code.Add(code);
        var compiler = new UndertaleModLib.Compiler.CompileGroup(data);
        compiler.QueueCodeReplace(code, "return 1;", false);
        Assert.True(compiler.Compile().Successful);
        string raw = new DecompileContext(new GlobalDecompileContext(data), code,
            data.ToolInfo.DecompilerSettings).DecompileToString();
        const string authored = "return 1; // original source";
        var record = data.Strings.MakeString(Mewsrc.EncodeEmbeddedSourceRecord(name, Mewsrc.BuildSignature(raw), authored, 1));
        int index = data.Strings.IndexOf(record);
        Mewsrc.remember_loaded_records(data);

        Assert.Equal(authored, Mewsrc.resolve_for_editor(data, code, raw).Source);
        Assert.Same(record, data.Strings[index]);
        Assert.True(Mewsrc.TryDecodeEmbeddedSourceRecord(record.Content, out var decoded));
        Assert.Equal(2, decoded.Version);
        Assert.Equal(authored, decoded.Source);
        Assert.Equal(Mewsrc.BuildCommentSourceSignature(raw), decoded.Signature);
        Assert.Equal("mewsrc:2-verified", Mewsrc.resolve_for_editor(data, code, raw).Provenance);
        Mewsrc.verify_protected_records(data);
    }

    [Fact]
    public void preview_does_not_promote_legacy_records_and_projects_remain_isolated()
    {
        using var first = UndertaleData.CreateNew();
        using var second = UndertaleData.CreateNew();
        const string name = "gml_Script_shared_name";
        const string raw = "return 1;";
        const string first_source = "return 1; // first WIN";
        const string second_source = "return 1; // second WIN";
        var first_code = new UndertaleCode { Name = first.Strings.MakeString(name) };
        var second_code = new UndertaleCode { Name = second.Strings.MakeString(name) };
        first.Code.Add(first_code);
        second.Code.Add(second_code);
        var first_record = first.Strings.MakeString(Mewsrc.EncodeEmbeddedSourceRecord(name,
            Mewsrc.BuildSignature(raw), first_source, 1));
        var second_record = second.Strings.MakeString(Mewsrc.EncodeEmbeddedSourceRecord(name,
            Mewsrc.BuildCommentSourceSignature(raw), second_source));
        Mewsrc.remember_loaded_records(first);
        Mewsrc.remember_loaded_records(second);
        string[] first_before = Mewsrc.capture_records(first);
        string[] second_before = Mewsrc.capture_records(second);
        int first_index = first.Strings.IndexOf(first_record);
        int second_index = second.Strings.IndexOf(second_record);

        Assert.Equal(first_source, Mewsrc.resolve_for_editor(first, first_code, raw, promote_legacy: false).Source);
        Assert.Equal(second_source, Mewsrc.resolve_for_editor(second, second_code, raw, promote_legacy: false).Source);
        Assert.Equal(first_before, Mewsrc.capture_records(first));
        Assert.Equal(second_before, Mewsrc.capture_records(second));

        Assert.Equal(first_source, Mewsrc.resolve_for_editor(first, first_code, raw).Source);
        Assert.Same(first_record, first.Strings[first_index]);
        Assert.True(Mewsrc.TryDecodeEmbeddedSourceRecord(first_record.Content, out var promoted));
        Assert.Equal(2, promoted.Version);
        Assert.Equal(first_source, promoted.Source);
        Assert.Equal(second_before, Mewsrc.capture_records(second));
        Assert.Same(second_record, second.Strings[second_index]);
        Assert.Equal(second_source, Mewsrc.resolve_for_editor(second, second_code, raw).Source);
    }

    [Fact]
    public void unreadable_embedded_record_blocks_editor_without_mutating_strings()
    {
        using var data = UndertaleData.CreateNew();
        const string name = "gml_Script_unreadable_record";
        const string raw = "return 1;";
        var code = new UndertaleCode { Name = data.Strings.MakeString(name) };
        data.Code.Add(code);
        string encoded_name = Convert.ToBase64String(System.Text.Encoding.UTF8.GetBytes(name));
        var record = data.Strings.MakeString("mewsrc:2:" + encoded_name + ":" +
            Mewsrc.BuildCommentSourceSignature(raw) + ":invalid");
        Mewsrc.remember_loaded_records(data);
        string[] before = data.Strings.Select(value => value.Content).ToArray();
        int index = data.Strings.IndexOf(record);

        Assert.True(new Mewsrc.SourceIndex(data).has_record(name));
        Assert.Throws<InvalidOperationException>(() => Mewsrc.resolve_for_editor(data, code, raw, promote_legacy: false));
        Assert.Throws<InvalidOperationException>(() => Mewsrc.resolve_for_editor(data, code, raw));
        Assert.Equal(raw, Mewsrc.resolve_for_editor(data, code, raw, promote_legacy: false,
            allow_unvalidated: true, out bool unvalidated).Source);
        Assert.True(unvalidated);
        Assert.Throws<InvalidOperationException>(() => Mewsrc.store(data, name, raw, raw));
        Assert.Equal(before, data.Strings.Select(value => value.Content));
        Assert.Same(record, data.Strings[index]);
    }

    [Fact]
    public void legacy_parameter_restoration_requires_matching_reliable_bindings()
    {
        using var data = UndertaleData.CreateNew();
        const string name = "gml_Script_parameter_fixture";
        const string authored = "function f(amount) { return amount; }";
        data.Strings.MakeString(Mewsrc.EncodeEmbeddedSourceRecord(name, Mewsrc.BuildSignature("return 7;"), authored, 1));
        var index = new Mewsrc.SourceIndex(data);
        var restored = Mewsrc.ResolveDecompiled(name, "function f(argument0) { return argument0; }", index);
        Assert.Equal("mewsrc:1-verified", restored.Provenance);
        Assert.Contains("f(amount)", restored.Source);
        Assert.Contains("return amount;", restored.Source);
        Assert.Equal("underanalyzer-decompiled", Mewsrc.ResolveDecompiled(name,
            "function f(argument0) { return argument1; }", index).Provenance);

        const string nested = "gml_Script_nested_parameter_fixture";
        data.Strings.MakeString(Mewsrc.EncodeEmbeddedSourceRecord(nested, Mewsrc.BuildSignature("return 7;"),
            "function f(amount) { with (self) { return amount; } }", 1));
        Assert.Equal("underanalyzer-decompiled", Mewsrc.ResolveDecompiled(nested,
            "function f(argument0) { with (self) { return argument0; } }", new Mewsrc.SourceIndex(data)).Provenance);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void compile_presentation_respects_keep_comments(bool keep_comments)
    {
        using var data = UndertaleData.CreateNew();
        data.SetGMS2Version(2022, 0, 0, 0);
        var code = new UndertaleCode { Name = data.Strings.MakeString("gml_Script_comments_setting") };
        data.Code.Add(code);
        var compiler = new UndertaleModLib.Compiler.CompileGroup(data);
        compiler.QueueCodeReplace(code, "return 1; // authored", true,
            new UndertaleModLib.Compiler.CodeFormatting.Options(false, false, true) { KeepComments = keep_comments });
        Assert.True(compiler.Compile().Successful);
        string raw = new DecompileContext(new GlobalDecompileContext(data), code, data.ToolInfo.DecompilerSettings).DecompileToString();
        string source = Mewsrc.resolve_for_editor(data, code, raw).Source;
        Assert.Equal(keep_comments, source.Contains("// authored", StringComparison.Ordinal));
        Mewsrc.verify_protected_records(data);
    }

    [Fact]
    public void large_legacy_source_round_trips_without_an_artificial_limit()
    {
        string source = "// " + new string('a', 4 * 1024 * 1024) + "\nreturn 1;";
        string record = Mewsrc.EncodeEmbeddedSourceRecord("gml_Script_large", Mewsrc.BuildCommentSourceSignature("return 1;"), source);
        Assert.True(Mewsrc.TryDecodeEmbeddedSourceRecord(record, out var decoded));
        Assert.Equal(source, decoded.Source);
    }

    [Theory]
    [InlineData(false, false, false)]
    [InlineData(true, false, false)]
    [InlineData(false, true, false)]
    [InlineData(true, true, false)]
    [InlineData(true, false, true)]
    [InlineData(true, true, true)]
    public void legacy_asset_sidecar_recovers_symbolic_resource_name(bool v2, bool with_comments, bool changed_signature)
    {
        using var data = UndertaleData.CreateNew();
        data.SetGMS2Version(2022, 0, 0, 0);
        data.Sprites.Add(new UndertaleSprite { Name = data.Strings.MakeString("spr_legacy_fixture") });
        var code = new UndertaleCode { Name = data.Strings.MakeString("gml_Script_asset_sidecar") };
        data.Code.Add(code);
        var compiler = new UndertaleModLib.Compiler.CompileGroup(data);
        compiler.QueueCodeReplace(code, "return [0, 0];", false);
        Assert.True(compiler.Compile().Successful);
        string raw = new DecompileContext(new GlobalDecompileContext(data), code,
            data.ToolInfo.DecompilerSettings).DecompileToString();
        string directory = Path.Combine(Path.GetTempPath(), "mewsrc-test-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(directory);
        try
        {
            string win = Path.Combine(directory, "test.win");
            string key = Path.GetFullPath(win) + "\n" + code.Name.Content;
            string sidecar = Path.Combine(directory, Convert.ToHexStringLower(System.Security.Cryptography.SHA256.HashData(
                System.Text.Encoding.UTF8.GetBytes(key))) + ".txt");
            string encode(string text) => Convert.ToBase64String(System.Text.Encoding.UTF8.GetBytes(text));
            string anchor = "9\t0\t" + encode("spr_legacy_fixture") + "\t" + encode("Asset.GMSprite");
            if (v2)
                anchor += "\t0\t" + encode("return\u001F0") + "\t" + encode("");
            string[] record = { v2 ? "MMMT_ASSET_NAMES_V2" : "MMMT_ASSET_NAMES_V1",
                encode(key), changed_signature ? "177cef0119b3934fe0acd64019db2ca7f25c78e744a6b1470bcde4cfa40b69b8" :
                "c605f8a2fe2277a7c28e684e731bdd3ac8e47d8426f4d4a7eb14670fe2a1ae90", "1", anchor };
            File.WriteAllLines(sidecar, record);
            byte[] original = File.ReadAllBytes(sidecar);
            string? comments = null;
            if (with_comments)
            {
                comments = Path.Combine(directory, "commented_code");
                Directory.CreateDirectory(comments);
                File.WriteAllLines(Path.Combine(comments, Path.GetFileName(sidecar)), new[] {
                    "MMMT_COMMENTED_SOURCE_V1", encode(key), Mewsrc.BuildCommentSourceSignature(raw),
                    encode("return [0, 0]; // legacy authored comment") });
            }
            Assert.Equal(1, Mewsrc.import_legacy_sidecars(data, win, comments, asset_directory: directory));
            string source = Mewsrc.resolve_for_editor(data, code, raw).Source;
            Assert.Matches(@"return\s*\[\s*0\s*,\s*spr_legacy_fixture\s*\]", source);
            if (with_comments)
                Assert.Contains("// legacy authored comment", source);
            Assert.Equal(original, File.ReadAllBytes(sidecar));
            Mewsrc.verify_protected_records(data);

            if (v2 && !with_comments && !changed_signature)
            {
                data.Sprites.Add(new UndertaleSprite { Name = data.Strings.MakeString("spr_legacy_second") });
                var resources = (
                    Types: new System.Collections.Generic.Dictionary<string, string>(StringComparer.Ordinal)
                    {
                        ["spr_legacy_fixture"] = "Asset.GMSprite",
                        ["spr_legacy_second"] = "Asset.GMSprite"
                    },
                    Ids: new System.Collections.Generic.Dictionary<string, int>(StringComparer.Ordinal)
                    {
                        ["spr_legacy_fixture"] = 0,
                        ["spr_legacy_second"] = 1
                    });
                string first = "7\t0\t" + encode("spr_legacy_fixture") + "\t" + encode("Asset.GMSprite") +
                    "\t0\t" + encode("return") + "\t" + encode("1");
                string second = "9\t1\t" + encode("spr_legacy_second") + "\t" + encode("Asset.GMSprite") +
                    "\t0\t" + encode("return\u001F0") + "\t" + encode("");
                File.WriteAllLines(sidecar, new[] { "MMMT_ASSET_NAMES_V2", encode(key), record[2], "2", first, second });
                byte[] adjacent = File.ReadAllBytes(sidecar);
                const string named = "return [spr_legacy_fixture, spr_legacy_second];";
                Assert.True(Mewsrc.TryRestoreAssetSidecar(data, resources, sidecar, key, named, out string restored));
                Assert.Equal(named, restored);
                Assert.False(Mewsrc.TryRestoreAssetSidecar(data, resources, sidecar, key, "return [spr_legacy_fixture];", out _));
                Assert.Equal(adjacent, File.ReadAllBytes(sidecar));
                File.WriteAllLines(sidecar, new[] { "MMMT_ASSET_NAMES_V2", encode(key), record[2], "3", first, first, second });
                Assert.False(Mewsrc.TryRestoreAssetSidecar(data, resources, sidecar, key, named, out _));
            }
        }
        finally
        {
            Directory.Delete(directory, true);
        }
    }

    [Fact]
    public void signature_compatibility()
    {
        const string named = "o.flashcolor = c_blue; // authored source comment\n";
        const string numeric = "o.flashcolor = 16711680;\n";
        Assert.Equal(Mewsrc.BuildCommentSourceSignature(numeric), Mewsrc.BuildCommentSourceSignature(named));
        Assert.Equal(Mewsrc.BuildCommentSourceSignature(numeric), Mewsrc.BuildCommentSourceSignature("o.flashcolor = #0000FF;"));
        Assert.NotEqual(Mewsrc.BuildSignature(numeric), Mewsrc.BuildSignature(named));
        Assert.NotEqual(Mewsrc.BuildCommentSourceSignature("return \"// a\";"), Mewsrc.BuildCommentSourceSignature("return \"// b\";"));
    }

    [Theory]
    [InlineData(1)]
    [InlineData(2)]
    public void record_round_trip(int version)
    {
        const string name = "gml_Script_test";
        const string source = "return \"モモ\";\r\n// comment\r\n";
        string signature = version == 1 ? Mewsrc.BuildSignature(source) : Mewsrc.BuildCommentSourceSignature(source);
        string encoded = Mewsrc.EncodeEmbeddedSourceRecord(name, signature, source, version);
        Assert.True(Mewsrc.TryDecodeEmbeddedSourceRecord(encoded, out var record));
        Assert.Equal(new Mewsrc.SourceRecord(name, signature, source, version), record);
        Assert.False(Mewsrc.TryDecodeEmbeddedSourceRecord("mewsrc:2:invalid:signature:invalid", out _));
    }

    [Fact]
    public void prefers_verified_version_and_rejects_conflict()
    {
        using var data = UndertaleData.CreateNew();
        const string name = "gml_Script_test";
        const string raw = "return 1;";
        string signature = Mewsrc.BuildCommentSourceSignature(raw);
        data.Strings.MakeString(Mewsrc.EncodeEmbeddedSourceRecord(name, Mewsrc.BuildSignature(raw), "return 1; // legacy", 1));
        data.Strings.MakeString(Mewsrc.EncodeEmbeddedSourceRecord(name, signature, "return 1; // current"));
        data.Strings.MakeString(Mewsrc.EncodeEmbeddedSourceRecord(name, Mewsrc.BuildCommentSourceSignature("return 2;"), "return 2;"));
        var resolved = Mewsrc.ResolveDecompiled(name, raw, new Mewsrc.SourceIndex(data));
        Assert.Equal("return 1; // current", resolved.Source);
        Assert.Equal("mewsrc:2-verified", resolved.Provenance);
        Assert.Equal("underanalyzer-decompiled", Mewsrc.ResolveDecompiled(name, "return 3;", new Mewsrc.SourceIndex(data)).Provenance);
        data.Strings.MakeString(Mewsrc.EncodeEmbeddedSourceRecord(name, signature, "return 1; // conflicting"));
        Assert.Throws<InvalidOperationException>(() => Mewsrc.ResolveDecompiled(name, raw, new Mewsrc.SourceIndex(data)));
        var before = data.Strings.Select(value => value.Content).ToArray();
        Assert.Throws<InvalidOperationException>(() => Mewsrc.store(data, name, raw, "return 1; // replacement"));
        Assert.Equal(before, data.Strings.Select(value => value.Content));
    }

    [Fact]
    public void native_compile_persists_exact_authored_source_and_rolls_back_on_conflict()
    {
        using var data = UndertaleData.CreateNew();
        data.SetGMS2Version(2022, 0, 0, 0);
        const string name = "gml_Script_test";
        var code = new UndertaleCode { Name = data.Strings.MakeString(name) };
        data.Code.Add(code);
        const string authored = "return 1; // authored";
        var group = new UndertaleModLib.Compiler.CompileGroup(data);
        group.QueueCodeReplace(code, authored, true);
        Assert.True(group.Compile().Successful);
        string raw = new DecompileContext(new GlobalDecompileContext(data), code,
            data.ToolInfo.DecompilerSettings).DecompileToString();
        Assert.Equal(authored, Mewsrc.resolve_for_editor(data, code, raw).Source);
        Assert.Equal(authored, Mewsrc.resolve_for_editor(data, code, raw, promote_legacy: false,
            allow_unvalidated: true, out bool unvalidated).Source);
        Assert.False(unvalidated);
        Assert.Throws<InvalidOperationException>(() => Mewsrc.resolve_for_editor(data, code, "return 7;"));

        data.Strings.MakeString(Mewsrc.EncodeEmbeddedSourceRecord(name,
            Mewsrc.BuildCommentSourceSignature(raw), "return 1; // conflicting"));
        var before = data.Strings.Select(value => value.Content).ToArray();
        var instructions = code.Instructions.ToArray();
        group = new UndertaleModLib.Compiler.CompileGroup(data);
        group.QueueCodeReplace(code, "return 2;", true);
        Assert.Throws<InvalidOperationException>(() => group.Compile());
        Assert.Equal(before, data.Strings.Select(value => value.Content));
        Assert.True(instructions.SequenceEqual(code.Instructions, System.Collections.Generic.ReferenceEqualityComparer.Instance));
    }

    [Fact]
    public void later_source_failure_restores_an_earlier_record_update()
    {
        using var data = UndertaleData.CreateNew();
        data.SetGMS2Version(2022, 0, 0, 0);
        var first = new UndertaleCode { Name = data.Strings.MakeString("gml_Script_first") };
        var second = new UndertaleCode { Name = data.Strings.MakeString("gml_Script_second") };
        data.Code.Add(first);
        data.Code.Add(second);
        var group = new UndertaleModLib.Compiler.CompileGroup(data);
        group.QueueCodeReplace(first, "return 1; // first", true);
        group.QueueCodeReplace(second, "return 2; // second", true);
        Assert.True(group.Compile().Successful);

        string raw = new DecompileContext(new GlobalDecompileContext(data), second,
            data.ToolInfo.DecompilerSettings).DecompileToString();
        data.Strings.MakeString(Mewsrc.EncodeEmbeddedSourceRecord(second.Name.Content,
            Mewsrc.BuildCommentSourceSignature(raw), "return 2; // conflict"));
        var before = data.Strings.Select(value => value.Content).ToArray();
        var instructions = first.Instructions.ToArray();

        group = new UndertaleModLib.Compiler.CompileGroup(data);
        group.QueueCodeReplace(first, "return 3; // changed", true);
        group.QueueCodeReplace(second, "return 4;", true);
        Assert.Throws<InvalidOperationException>(() => group.Compile());

        Assert.Equal(before, data.Strings.Select(value => value.Content));
        Assert.True(instructions.SequenceEqual(first.Instructions, System.Collections.Generic.ReferenceEqualityComparer.Instance));
    }

    [Fact]
    public void compile_returns_the_same_formatted_source_that_it_persisted()
    {
        using var data = UndertaleData.CreateNew();
        data.SetGMS2Version(2022, 0, 0, 0);
        var code = new UndertaleCode { Name = data.Strings.MakeString("gml_Script_format") };
        data.Code.Add(code);
        var group = new UndertaleModLib.Compiler.CompileGroup(data);
        group.QueueCodeReplace(code, "return  1; // authored", true,
            new UndertaleModLib.Compiler.CodeFormatting.Options(false, false, true));
        Assert.True(group.Compile().Successful);
        string raw = new DecompileContext(new GlobalDecompileContext(data), code,
            data.ToolInfo.DecompilerSettings).DecompileToString();
        Assert.Equal(group.AuthoredSources[code], Mewsrc.resolve_for_editor(data, code, raw).Source);
        Assert.Contains("// authored", group.AuthoredSources[code]);

        var formatting = new UndertaleModLib.Compiler.CodeFormatting.Options(false, false, true);
        const string repeated = "x=1 // repeated\n// repeated\n// another\nx+=1\n";
        const string repeated_raw = "x = 1;\nx += 1;\n";
        string merged = Mewsrc.merge_compiled_source(data, repeated, repeated_raw, formatting);
        Assert.Equal(Mewsrc.BuildCommentSourceSignature(repeated_raw), Mewsrc.BuildCommentSourceSignature(merged));
        Assert.Equal(3, merged.Split("// repeated", StringSplitOptions.None).Length);
        Assert.Contains("// another", merged);

        const string compound = "if a and then b\n{\n    x=1 // keep\n}\ny=2\n";
        const string compound_raw = "if (a && b)\n{\n    x = 1;\n}\ny = 2;\n";
        merged = Mewsrc.merge_compiled_source(data, compound, compound_raw,
            formatting with { PreserveAndThenOperator = true });
        Assert.Contains("and then", merged);
        Assert.Contains("x = 1; // keep", merged);
        Assert.Contains("y = 2;", merged);

        const string enum_source = "enum Test\n{\n    A=1\n}\nx=1\n";
        merged = Mewsrc.merge_compiled_source(data, enum_source, "x = 1;\n", formatting);
        Assert.Contains("enum Test", merged);
        Assert.Contains("A=1\n", merged);
        Assert.Contains("x = 1;", merged);

        const string grouped = "if ((lightfragment1 || lightfragment2 || lightfragment3 || lightfragment4) || lightfragment5)\n{\n    scr_keyitemget(2763);\n}\n";
        const string simplified = "if (lightfragment1 || lightfragment2 || lightfragment3 || lightfragment4 || lightfragment5)\n{\n    scr_keyitemget(2763);\n}\n";
        merged = Mewsrc.merge_compiled_source(data, simplified, grouped, formatting);
        Assert.Contains("if (lightfragment1 || lightfragment2 || lightfragment3 || lightfragment4 || lightfragment5)", merged);
        Assert.Equal(merged, Mewsrc.merge_compiled_source(data, merged, grouped, formatting));

        const string required = "if ((a || b) && c) f();";
        Assert.Contains("((a || b) && c)", Mewsrc.merge_compiled_source(data, required, required, formatting));
        string omitted = simplified.Replace("if (lightfragment1 || lightfragment2 || lightfragment3 || lightfragment4 || lightfragment5)",
            "if lightfragment1 || lightfragment2 || lightfragment3 || lightfragment4 || lightfragment5");
        merged = Mewsrc.merge_compiled_source(data, omitted, grouped,
            formatting with { OmitConditionParentheses = true });
        Assert.Contains("if lightfragment1 || lightfragment2 || lightfragment3 || lightfragment4 || lightfragment5", merged);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void compile_preserves_macro_source_and_brace_preference(bool remove_braces)
    {
        using var data = UndertaleData.CreateNew();
        data.SetGMS2Version(2022, 0, 0, 0);
        data.Rooms.Clear();
        data.GeneralInfo.RoomOrder.Clear();
        var sequences = new UndertaleChunkSEQN();
        data.FORM.Chunks["SEQN"] = sequences;
        data.FORM.ChunksTypeDict[sequences.GetType()] = sequences;
        data.ToolInfo.DecompilerSettings = new DecompileSettings { RemoveSingleLineBlockBraces = remove_braces };
        foreach (string name in new[] { "method", "game_end" })
        {
            UndertaleString function_name = data.Strings.MakeString(name);
            data.Functions.Add(new UndertaleFunction { Name = function_name, NameStringID = data.Strings.IndexOf(function_name) });
        }
        var root = new UndertaleCode { Name = data.Strings.MakeString("gml_GlobalScript_scr_debugmode") };
        data.Code.Add(root);
        data.GlobalInitScripts.Add(new UndertaleGlobalInit { Code = root });
        var group = new UndertaleModLib.Compiler.CompileGroup(data);
        group.QueueCodeReplace(root, "function scr_debugmode() { return true; }", true);
        var compiled = group.Compile();
        Assert.True(compiled.Successful, compiled.Successful ? null : compiled.PrintAllErrors(false));
        var code = new UndertaleCode { Name = data.Strings.MakeString("gml_Object_obj_debug_Create_0") };
        data.Code.Add(code);
        const string source = "#macro DEBUG scr_debugmode()\n\nif !DEBUG\n{\n    game_end();\n}";
        string expected = remove_braces ? "#macro DEBUG scr_debugmode()\n\nif !DEBUG\n    game_end();" : source;
        var formatting = new UndertaleModLib.Compiler.CodeFormatting.Options(false, false, true)
        {
            OmitConditionParentheses = true
        };
        group = new UndertaleModLib.Compiler.CompileGroup(data);
        group.QueueCodeReplace(code, source, true, formatting);
        compiled = group.Compile();
        Assert.True(compiled.Successful, compiled.Successful ? null : compiled.PrintAllErrors(false));
        string raw = new DecompileContext(new GlobalDecompileContext(data), code,
            data.ToolInfo.DecompilerSettings).DecompileToString();
        Assert.Contains("scr_debugmode()", raw);
        Assert.DoesNotContain("#macro", raw);
        Assert.Equal(expected, group.AuthoredSources[code].Replace("\r\n", "\n").TrimEnd());
        Assert.Equal(group.AuthoredSources[code], Mewsrc.resolve_for_editor(data, code, raw).Source);
        Mewsrc.verify_protected_records(data);
        using var stream = new MemoryStream();
        UndertaleIO.Write(stream, data);
        stream.Position = 0;
        Mewsrc.verify_serialized_records(stream, data, Mewsrc.capture_records(data));
        group = new UndertaleModLib.Compiler.CompileGroup(data);
        group.QueueCodeReplace(code, expected, true, formatting);
        compiled = group.Compile();
        Assert.True(compiled.Successful, compiled.Successful ? null : compiled.PrintAllErrors(false));
        string recompiled = new DecompileContext(new GlobalDecompileContext(data), code,
            data.ToolInfo.DecompilerSettings).DecompileToString();
        Assert.Equal(raw, recompiled);
        Assert.Equal(expected, group.AuthoredSources[code].Replace("\r\n", "\n").TrimEnd());
    }

    [Fact]
    public void macro_formatting_keeps_aliases_unused_macros_and_literal_spellings()
    {
        using var data = UndertaleData.CreateNew();
        var formatting = new UndertaleModLib.Compiler.CodeFormatting.Options(false, false, true)
        {
            OmitConditionParentheses = true
        };
        const string authored = "#macro DEBUG CHECK\n#macro CHECK scr_debugmode()\n#macro UNUSED 5\n\nif (!DEBUG)\n{\n    game_end();\n}\nshow_debug_message(\"DEBUG\"); // DEBUG\n";
        const string raw = "if (!scr_debugmode())\n    game_end();\nshow_debug_message(\"DEBUG\");\n";
        string result = Mewsrc.merge_compiled_source(data, authored, raw, formatting);
        Assert.Equal("#macro DEBUG CHECK\n#macro CHECK scr_debugmode()\n#macro UNUSED 5\n\nif !DEBUG\n    game_end();\nshow_debug_message(\"DEBUG\"); // DEBUG\n", result);
        Assert.Equal(result, Mewsrc.merge_compiled_source(data, result, raw, formatting));

        const string multi = "#macro VALUE 1\\\n    + 2\nreturn VALUE;\n";
        Assert.Equal(multi, Mewsrc.merge_compiled_source(data, multi, "return 3;\n", formatting));
        const string complex = "#macro ACTION game_end(); game_end()\nACTION;\n";
        Assert.Equal(complex, Mewsrc.merge_compiled_source(data, complex, "game_end();\ngame_end();\n", formatting));
        const string unused = "#macro UNUSED 5\n";
        Assert.Equal(unused, Mewsrc.merge_compiled_source(data, unused, "", formatting));
        Assert.False(UndertaleModLib.Compiler.CodeFormatting.ContainsMacro("// #macro DEBUG 1\nshow_debug_message(\"#macro DEBUG 1\");"));
    }

    [Fact]
    public void macro_formatting_applies_to_member_access_and_indexed_aliases()
    {
        using var data = UndertaleData.CreateNew();
        var formatting = new UndertaleModLib.Compiler.CodeFormatting.Options(false, false, false)
        {
            OmitConditionParentheses = true
        };
        const string definitions = "#macro REMIX global.gameplay\n#macro CHECK global.flag[3]\n#macro LSTR lang_get_value_newline\n#macro UNUSED 1 + 2\n\n";
        const string authored = definitions + "if (REMIX)\n{\n    result=CHECK;\n}\n\nshow_debug_message(LSTR(\"test\"));\n";
        const string raw = "if (global.gameplay)\n    result = global.flag[3];\nshow_debug_message(lang_get_value_newline(\"test\"));\n";
        const string expected = definitions + "if REMIX\n    result = CHECK;\nshow_debug_message(LSTR(\"test\"));\n";
        string result = Mewsrc.merge_compiled_source(data, authored, raw, formatting);
        Assert.Equal(expected, result);
        Assert.Equal(result, Mewsrc.merge_compiled_source(data, result, raw, formatting));
    }

    [Fact]
    public void macro_formatting_inserts_requested_single_statement_braces()
    {
        using var data = UndertaleData.CreateNew();
        var formatting = new UndertaleModLib.Compiler.CodeFormatting.Options(false, false, true)
        {
            OmitConditionParentheses = true
        };
        const string definition = "#macro REMIX global.gameplay\n";
        const string authored = definition + "if REMIX\n    game_end();\n";
        const string raw = "if (global.gameplay)\n{\n    game_end();\n}\n";
        const string expected = definition + "if REMIX\n{\n    game_end();\n}\n";
        Assert.Equal(expected, Mewsrc.merge_compiled_source(data, authored, raw, formatting));
    }

    [Fact]
    public void ambiguous_macro_does_not_disable_unrelated_formatting()
    {
        using var data = UndertaleData.CreateNew();
        var formatting = new UndertaleModLib.Compiler.CodeFormatting.Options(false, false, false)
        {
            OmitConditionParentheses = true
        };
        const string authored = "#macro VALUE 1 + 2\nresult=VALUE;\nif (ready)\n{\n    game_end();\n}\n";
        const string raw = "result = 3;\nif (ready)\n    game_end();\n";
        const string expected = "#macro VALUE 1 + 2\nresult=VALUE;\nif ready\n    game_end();\n";
        Assert.Equal(expected, Mewsrc.merge_compiled_source(data, authored, raw, formatting));
    }

    [Theory]
    [InlineData("#macro UNUSED 42\nreturn 1;", "return 1;")]
    [InlineData("#macro VALUE 1\\\n    + 2\nreturn VALUE;", "return 3;")]
    [InlineData("#macro VALUE 1 + 2\nreturn 2 * (VALUE);", "return 6;")]
    public void compile_retains_macro_directives_even_when_expanded_to_constants(string source, string expected_raw)
    {
        using var data = UndertaleData.CreateNew();
        data.SetGMS2Version(2022, 0, 0, 0);
        data.Rooms.Clear();
        data.GeneralInfo.RoomOrder.Clear();
        var code = new UndertaleCode { Name = data.Strings.MakeString("gml_Script_macro_constant") };
        data.Code.Add(code);
        var group = new UndertaleModLib.Compiler.CompileGroup(data);
        group.QueueCodeReplace(code, source, true, new UndertaleModLib.Compiler.CodeFormatting.Options(false, false, false));
        var compiled = group.Compile();
        Assert.True(compiled.Successful, compiled.Successful ? null : compiled.PrintAllErrors(false));
        string raw = new DecompileContext(new GlobalDecompileContext(data), code,
            data.ToolInfo.DecompilerSettings).DecompileToString();
        Assert.Equal(expected_raw, raw.Trim());
        Assert.Equal(source, group.AuthoredSources[code]);
        Assert.Equal(source, Mewsrc.resolve_for_editor(data, code, raw).Source);
        using var stream = new MemoryStream();
        UndertaleIO.Write(stream, data);
        stream.Position = 0;
        Mewsrc.verify_serialized_records(stream, data, Mewsrc.capture_records(data));
    }

    [Fact]
    public void save_guard_blocks_removed_or_invalidated_source_records()
    {
        using var data = UndertaleData.CreateNew();
        data.SetGMS2Version(2022, 0, 0, 0);
        var code = new UndertaleCode { Name = data.Strings.MakeString("gml_Script_guard") };
        data.Code.Add(code);
        var group = new UndertaleModLib.Compiler.CompileGroup(data);
        group.QueueCodeReplace(code, "return 1; // protected", true);
        Assert.True(group.Compile().Successful);
        Mewsrc.verify_protected_records(data);

        UndertaleString record = data.Strings.Last(value => value.Content.StartsWith("mewsrc:2:", StringComparison.Ordinal));
        string original = record.Content;
        record.Content = "";
        Assert.Throws<InvalidOperationException>(() => Mewsrc.verify_protected_records(data));
        record.Content = Mewsrc.EncodeEmbeddedSourceRecord(code.Name.Content,
            Mewsrc.BuildCommentSourceSignature("return 1;"), "return 1; // unauthorized replacement");
        Assert.Throws<InvalidOperationException>(() => Mewsrc.verify_protected_records(data));
        record.Content = original;
        Mewsrc.remember_loaded_records(data);
        group.QueueCodeReplace(code, "return 2;", false);
        Assert.True(group.Compile().Successful);
        Assert.Throws<InvalidOperationException>(() => Mewsrc.verify_protected_records(data));
    }

    [Fact]
    public void ordinary_save_retains_unchanged_stale_embedded_records_only()
    {
        using var data = UndertaleData.CreateNew();
        data.SetGMS2Version(2022, 0, 0, 0);
        data.Rooms.Clear();
        data.GeneralInfo.RoomOrder.Clear();
        var code = new UndertaleCode { Name = data.Strings.MakeString("gml_Script_stale_loaded") };
        data.Code.Add(code);
        var group = new UndertaleModLib.Compiler.CompileGroup(data);
        group.QueueCodeReplace(code, "return 2;", false);
        Assert.True(group.Compile().Successful);
        string record = Mewsrc.EncodeEmbeddedSourceRecord(code.Name.Content,
            Mewsrc.BuildCommentSourceSignature("return 1;"), "return 1;");
        var embedded = data.Strings.MakeString(record);
        Mewsrc.remember_loaded_records(data);
        Assert.Throws<InvalidOperationException>(() => Mewsrc.verify_protected_records(data));
        Mewsrc.verify_protected_records(data, retain_unmodified_stale: true);
        string raw = new DecompileContext(new GlobalDecompileContext(data), code,
            data.ToolInfo.DecompilerSettings).DecompileToString();
        Assert.Throws<InvalidOperationException>(() => Mewsrc.resolve_for_editor(data, code, raw));
        string[] records_before = Mewsrc.capture_records(data);
        var fallback = Mewsrc.resolve_for_editor(data, code, raw, promote_legacy: false, allow_unvalidated: true, out bool unvalidated);
        Assert.True(unvalidated);
        Assert.Equal(raw, fallback.Source);
        Assert.Equal("underanalyzer-decompiled", fallback.Provenance);
        Assert.Equal(records_before, Mewsrc.capture_records(data));
        Assert.Throws<InvalidOperationException>(() => Mewsrc.resolve_for_editor(data, code, raw, promote_legacy: false));
        using var stream = new MemoryStream();
        UndertaleIO.Write(stream, data);
        stream.Position = 0;
        Mewsrc.verify_serialized_records(stream, data, Mewsrc.capture_records(data), retain_unmodified_stale: true);
        embedded.Content = Mewsrc.EncodeEmbeddedSourceRecord(code.Name.Content,
            Mewsrc.BuildCommentSourceSignature("return 1;"), "return 0;");
        Assert.Throws<InvalidOperationException>(() => Mewsrc.verify_protected_records(data, retain_unmodified_stale: true));
        embedded.Content = record;
        group.QueueCodeReplace(code, "return 3;", false);
        Assert.True(group.Compile().Successful);
        Assert.Throws<InvalidOperationException>(() => Mewsrc.verify_protected_records(data, retain_unmodified_stale: true));

        group = new UndertaleModLib.Compiler.CompileGroup(data);
        group.QueueCodeReplace(code, "return 4;", true);
        Assert.True(group.Compile().Successful);
        string current = new DecompileContext(new GlobalDecompileContext(data), code,
            data.ToolInfo.DecompilerSettings).DecompileToString();
        var restored = Mewsrc.resolve_for_editor(data, code, current, promote_legacy: false,
            allow_unvalidated: true, out unvalidated);
        Assert.False(unvalidated);
        Assert.Equal("return 4;", restored.Source);
        Assert.Equal("mewsrc:2-verified", restored.Provenance);
        Mewsrc.verify_protected_records(data);
    }

    [Fact]
    public void detached_snapshot_retains_only_original_source_protection()
    {
        using var data = UndertaleData.CreateNew();
        data.SetGMS2Version(2022, 0, 0, 0);
        data.Rooms.Clear();
        data.GeneralInfo.RoomOrder.Clear();
        var stale = new UndertaleCode { Name = data.Strings.MakeString("gml_Script_snapshot_stale") };
        var current = new UndertaleCode { Name = data.Strings.MakeString("gml_Script_snapshot_current") };
        data.Code.Add(stale);
        data.Code.Add(current);
        var group = new UndertaleModLib.Compiler.CompileGroup(data);
        group.QueueCodeReplace(stale, "return 2;", false);
        group.QueueCodeReplace(current, "return 3;", true);
        Assert.True(group.Compile().Successful);
        string historical = Mewsrc.EncodeEmbeddedSourceRecord(stale.Name.Content,
            Mewsrc.BuildCommentSourceSignature("return 1;"), "return 1;");
        data.Strings.MakeString(historical);
        Mewsrc.remember_loaded_records(data);
        var records = Mewsrc.capture_records(data);
        using var stream = new MemoryStream();
        UndertaleIO.Write(stream, data);
        stream.Position = 0;
        using var snapshot = UndertaleIO.Read(stream);
        snapshot.ToolInfo.DecompilerSettings = data.ToolInfo.DecompilerSettings;
        Mewsrc.remember_loaded_records(snapshot, data);
        var snapshot_current = snapshot.Code.Single(code => code.Name.Content == current.Name.Content);
        var snapshot_stale = snapshot.Code.Single(code => code.Name.Content == stale.Name.Content);
        var compiler = new UndertaleModLib.Compiler.CompileGroup(snapshot);
        compiler.QueueCodeReplace(snapshot_current, "return 4;", true);
        Assert.True(compiler.Compile().Successful);
        Assert.Equal(records, Mewsrc.capture_records(data));
        Mewsrc.verify_protected_records(data, retain_unmodified_stale: true);
        Mewsrc.verify_protected_records(snapshot, retain_unmodified_stale: true);
        using var saved = new MemoryStream();
        UndertaleIO.Write(saved, snapshot);
        saved.Position = 0;
        Mewsrc.verify_serialized_records(saved, snapshot, Mewsrc.capture_records(snapshot), retain_unmodified_stale: true);
        stream.Position = 0;
        using var changed = UndertaleIO.Read(stream);
        var changed_stale = changed.Code.Single(code => code.Name.Content == stale.Name.Content);
        var changed_compiler = new UndertaleModLib.Compiler.CompileGroup(changed);
        changed_compiler.QueueCodeReplace(changed_stale, "return 5;", false);
        Assert.True(changed_compiler.Compile().Successful);
        Assert.Throws<InvalidOperationException>(() => Mewsrc.remember_loaded_records(changed, data));
        compiler.QueueCodeReplace(snapshot_stale, "return 6;", false);
        Assert.True(compiler.Compile().Successful);
        Assert.Throws<InvalidOperationException>(() => Mewsrc.verify_protected_records(snapshot, retain_unmodified_stale: true));
        Mewsrc.verify_protected_records(data, retain_unmodified_stale: true);
    }

    [Fact]
    public void ordinary_save_does_not_accept_corrupt_loaded_embedded_records()
    {
        using var data = UndertaleData.CreateNew();
        data.SetGMS2Version(2022, 0, 0, 0);
        var code = new UndertaleCode { Name = data.Strings.MakeString("gml_Script_corrupt_loaded") };
        data.Code.Add(code);
        var group = new UndertaleModLib.Compiler.CompileGroup(data);
        group.QueueCodeReplace(code, "return 2;", false);
        Assert.True(group.Compile().Successful);
        string key = Convert.ToBase64String(System.Text.Encoding.UTF8.GetBytes(code.Name.Content));
        data.Strings.MakeString("mewsrc:2:" + key + ":" + Mewsrc.BuildCommentSourceSignature("return 1;") + ":invalid");
        Mewsrc.remember_loaded_records(data);
        Assert.Throws<InvalidOperationException>(() => Mewsrc.verify_protected_records(data, retain_unmodified_stale: true));
    }

    [Fact]
    public void obsolete_asset_anchors_do_not_block_unmodified_compiled_code()
    {
        using var data = UndertaleData.CreateNew();
        data.SetGMS2Version(2022, 0, 0, 0);
        data.Sprites.Add(new UndertaleSprite { Name = data.Strings.MakeString("spr_current") });
        var code = new UndertaleCode { Name = data.Strings.MakeString("gml_Script_stale_asset") };
        data.Code.Add(code);
        var compiler = new UndertaleModLib.Compiler.CompileGroup(data);
        compiler.QueueCodeReplace(code, "return [0, 0];", false);
        Assert.True(compiler.Compile().Successful);
        string directory = Path.Combine(Path.GetTempPath(), "mewsrc-test-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(directory);
        try
        {
            string win = Path.Combine(directory, "test.win");
            string key = Path.GetFullPath(win) + "\n" + code.Name.Content;
            string encode(string text) => Convert.ToBase64String(System.Text.Encoding.UTF8.GetBytes(text));
            string sidecar = Path.Combine(directory, Convert.ToHexStringLower(System.Security.Cryptography.SHA256.HashData(
                System.Text.Encoding.UTF8.GetBytes(key))) + ".txt");
            string anchor = "9\t0\t" + encode("spr_current") + "\t" + encode("Asset.GMSprite") +
                "\t0\t" + encode("return\u001F0") + "\t" + encode("");
            string obsolete = "10\t1\t" + encode("spr_obsolete") + "\t" + encode("Asset.GMSprite") +
                "\t0\t" + encode("return\u001F0\u001F0") + "\t" + encode("");
            string signature = Mewsrc.BuildCommentSourceSignature("return [0, 0, 1];");
            File.WriteAllLines(sidecar, new[] { "MMMT_ASSET_NAMES_V2", encode(key), signature, "2", anchor, obsolete });
            byte[] original = File.ReadAllBytes(sidecar);
            Assert.Equal(1, Mewsrc.import_legacy_sidecars(data, win, null, asset_directory: directory));
            string raw = new DecompileContext(new GlobalDecompileContext(data), code,
                data.ToolInfo.DecompilerSettings).DecompileToString();
            string restored = Mewsrc.resolve_for_editor(data, code, raw).Source;
            Assert.Matches(@"return\s*\[\s*0\s*,\s*spr_current\s*\]", restored);
            Assert.DoesNotContain("spr_obsolete", restored);
            Assert.Equal(original, File.ReadAllBytes(sidecar));
            Mewsrc.verify_protected_records(data);
        }
        finally
        {
            Directory.Delete(directory, true);
        }
    }

    [Fact]
    public void detached_recompile_keeps_authored_source_and_original_records()
    {
        using var data = UndertaleData.CreateNew();
        data.SetGMS2Version(2022, 0, 0, 0);
        data.Rooms.Clear();
        data.GeneralInfo.RoomOrder.Clear();
        const string name = "gml_Script_detached";
        const string authored = "return 1; // keep this";
        var code = new UndertaleCode { Name = data.Strings.MakeString(name) };
        data.Code.Add(code);
        var group = new UndertaleModLib.Compiler.CompileGroup(data);
        group.QueueCodeReplace(code, authored, true);
        Assert.True(group.Compile().Successful);
        Mewsrc.remember_loaded_records(data);
        string[] before = Mewsrc.capture_records(data);

        using var rebuilt = UndertaleModLib.Compiler.FullWinRecompile.BuildDetached(data);
        Assert.NotSame(data, rebuilt);
        Assert.Equal(before, Mewsrc.capture_records(data));
        UndertaleCode root = rebuilt.Code.Single(entry => entry.Name.Content == name);
        string raw = new DecompileContext(new GlobalDecompileContext(rebuilt), root,
            rebuilt.ToolInfo.DecompilerSettings).DecompileToString();
        Assert.Equal(authored, Mewsrc.resolve_for_editor(rebuilt, root, raw).Source);

        using var stream = new MemoryStream();
        string[] expected = Mewsrc.capture_records(rebuilt);
        UndertaleIO.Write(stream, rebuilt);
        stream.Position = 0;
        Mewsrc.verify_serialized_records(stream, rebuilt, expected);
    }

    [Fact]
    public void detached_recompile_retains_historical_records_without_compiling_their_payload()
    {
        using var data = UndertaleData.CreateNew();
        data.SetGMS2Version(2022, 0, 0, 0);
        data.Rooms.Clear();
        data.GeneralInfo.RoomOrder.Clear();
        var stale = new UndertaleCode { Name = data.Strings.MakeString("gml_Script_recompile_stale") };
        var current = new UndertaleCode { Name = data.Strings.MakeString("gml_Script_recompile_current") };
        data.Code.Add(stale);
        data.Code.Add(current);
        var group = new UndertaleModLib.Compiler.CompileGroup(data);
        group.QueueCodeReplace(stale, "return 2;", false);
        group.QueueCodeReplace(current, "return 3; // keep", true);
        Assert.True(group.Compile().Successful);
        string historical = Mewsrc.EncodeEmbeddedSourceRecord(stale.Name.Content,
            Mewsrc.BuildCommentSourceSignature("return 1;"), "return 1; // historical");
        data.Strings.MakeString(historical);
        Mewsrc.remember_loaded_records(data);
        var before = Mewsrc.capture_records(data);
        using var rebuilt = UndertaleModLib.Compiler.FullWinRecompile.BuildDetached(data);
        Assert.Equal(before, Mewsrc.capture_records(data));
        Assert.Contains(historical, Mewsrc.capture_records(rebuilt));
        var root = rebuilt.Code.Single(code => code.Name.Content == stale.Name.Content);
        string raw = new DecompileContext(new GlobalDecompileContext(rebuilt), root,
            rebuilt.ToolInfo.DecompilerSettings).DecompileToString();
        Assert.Equal("return 2;", raw.Trim());
        Assert.Throws<InvalidOperationException>(() => Mewsrc.resolve_for_editor(rebuilt, root, raw));
        using var saved = new MemoryStream();
        UndertaleIO.Write(saved, rebuilt);
        saved.Position = 0;
        Mewsrc.verify_serialized_records(saved, rebuilt, Mewsrc.capture_records(rebuilt), retain_unmodified_stale: true);
        group.QueueCodeReplace(stale, "return 4;", false);
        Assert.True(group.Compile().Successful);
        Assert.Throws<InvalidOperationException>(() => UndertaleModLib.Compiler.FullWinRecompile.BuildDetached(data));
    }

    [Fact]
    public void serialized_guard_rejects_changed_authored_payload()
    {
        using var data = UndertaleData.CreateNew();
        data.SetGMS2Version(2022, 0, 0, 0);
        data.Rooms.Clear();
        data.GeneralInfo.RoomOrder.Clear();
        const string name = "gml_Script_serialized_guard";
        var code = new UndertaleCode { Name = data.Strings.MakeString(name) };
        data.Code.Add(code);
        var group = new UndertaleModLib.Compiler.CompileGroup(data);
        group.QueueCodeReplace(code, "return 1; // authored", true);
        Assert.True(group.Compile().Successful);
        string[] expected = Mewsrc.capture_records(data);
        UndertaleString record = data.Strings.Single(value => value.Content.StartsWith("mewsrc:2:", StringComparison.Ordinal));
        Assert.True(Mewsrc.TryDecodeEmbeddedSourceRecord(record.Content, out var decoded));
        string original = record.Content;
        using var stream = new MemoryStream();
        try
        {
            record.Content = Mewsrc.EncodeEmbeddedSourceRecord(name, decoded.Signature, "return 1;");
            UndertaleIO.Write(stream, data);
        }
        finally
        {
            record.Content = original;
        }
        stream.Position = 0;
        Assert.Throws<InvalidDataException>(() => Mewsrc.verify_serialized_records(stream, data, expected));
        Mewsrc.verify_protected_records(data);
    }

    [Fact]
    public void mixed_records_survive_save_reopen_and_detached_recompile()
    {
        using var data = UndertaleData.CreateNew();
        data.SetGMS2Version(2022, 0, 0, 0);
        data.Rooms.Clear();
        data.GeneralInfo.RoomOrder.Clear();
        var first = new UndertaleCode { Name = data.Strings.MakeString("gml_Script_mixed_first") };
        var second = new UndertaleCode { Name = data.Strings.MakeString("gml_Script_mixed_second") };
        data.Code.Add(first);
        data.Code.Add(second);
        const string first_source = "// first\nreturn  c_red;";
        const string second_source = "return 2; // second";
        var group = new UndertaleModLib.Compiler.CompileGroup(data);
        group.QueueCodeReplace(first, first_source, false);
        group.QueueCodeReplace(second, second_source, true);
        Assert.True(group.Compile().Successful);
        string first_raw = new DecompileContext(new GlobalDecompileContext(data), first,
            data.ToolInfo.DecompilerSettings).DecompileToString();
        data.Strings.MakeString(Mewsrc.EncodeEmbeddedSourceRecord(first.Name.Content, Mewsrc.BuildSignature(first_raw), first_source, 1));
        Mewsrc.remember_loaded_records(data);
        string[] before = Mewsrc.capture_records(data);

        using var stream = new MemoryStream();
        UndertaleIO.Write(stream, data);
        stream.Position = 0;
        using var reopened = UndertaleIO.Read(stream);
        Mewsrc.remember_loaded_records(reopened);
        Assert.Equal(before, Mewsrc.capture_records(reopened));
        using var rebuilt = UndertaleModLib.Compiler.FullWinRecompile.BuildDetached(reopened);
        Assert.Equal(before, Mewsrc.capture_records(reopened));
        var context = new GlobalDecompileContext(rebuilt);
        foreach (var (name, source) in new[] { (first.Name.Content, first_source), (second.Name.Content, second_source) })
        {
            var code = rebuilt.Code.Single(entry => entry.Name.Content == name);
            string raw = new DecompileContext(context, code, rebuilt.ToolInfo.DecompilerSettings).DecompileToString();
            Assert.Equal(source, Mewsrc.resolve_for_editor(rebuilt, code, raw).Source);
        }
        Mewsrc.verify_protected_records(rebuilt);
        using var saved = new MemoryStream();
        UndertaleIO.Write(saved, rebuilt);
        saved.Position = 0;
        Mewsrc.verify_serialized_records(saved, rebuilt, Mewsrc.capture_records(rebuilt));
    }

    [Fact]
    public void store_preserves_record_identity_and_serializes()
    {
        using var data = UndertaleData.CreateNew();
        data.SetGMS2Version(2022, 0, 0, 0);
        data.Rooms.Clear();
        data.GeneralInfo.RoomOrder.Clear();
        const string name = "gml_Script_test";
        const string raw = "return 1;";
        var code = new UndertaleCode { Name = data.Strings.MakeString(name) };
        data.Code.Add(code);
        var group = new UndertaleModLib.Compiler.CompileGroup(data);
        group.QueueCodeReplace(code, raw, false);
        Assert.True(group.Compile().Successful);
        string decompiled = new DecompileContext(new GlobalDecompileContext(data), code,
            data.ToolInfo.DecompilerSettings).DecompileToString();
        Mewsrc.store(data, name, decompiled, "return 1; // first");
        UndertaleString record = data.Strings.Last();
        int count = data.Strings.Count;
        Mewsrc.store(data, name, decompiled, "return 1; // second");
        Assert.Equal(count, data.Strings.Count);
        Assert.Same(record, data.Strings.Last());
        using var output = new MemoryStream();
        UndertaleIO.Write(output, data);
        output.Position = 0;
        using var reopened = UndertaleIO.Read(output);
        UndertaleCode reopened_code = reopened.Code.Single(entry => entry.Name.Content == name);
        string reopened_raw = new DecompileContext(new GlobalDecompileContext(reopened), reopened_code,
            reopened.ToolInfo.DecompilerSettings).DecompileToString();
        var restored = Mewsrc.ResolveDecompiled(name, reopened_raw, new Mewsrc.SourceIndex(reopened));
        Assert.Equal("return 1; // second", restored.Source);
        Assert.Equal("mewsrc:2-verified", restored.Provenance);
    }

    [Fact]
    public void keep_multiline_arrays_preserves_authored_layout()
    {
        using var data = UndertaleData.CreateNew();
        const string authored = "genmsg = [\n    \"\",\n    \"first\",\n    \"second\"\n];";
        const string fresh = "genmsg = [\"\", \"first\", \"second\"];";
        var off = new UndertaleModLib.Compiler.CodeFormatting.Options(false, false, true);
        var on = off with { KeepMultilineArrays = true };
        Assert.Equal(fresh, Mewsrc.merge_compiled_source(data, authored, fresh, off));
        Assert.Equal(authored, Mewsrc.merge_compiled_source(data, authored, fresh, on));
    }
}
