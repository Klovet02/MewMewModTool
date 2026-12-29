using System.Collections.Generic;
using System.Linq;
using UndertaleModLib;
using UndertaleModLib.Compiler;
using UndertaleModLib.Models;
using Xunit;

namespace UndertaleModLibTests;

public class CompilerSafetyTest
{
    private static UndertaleData create_data()
    {
        var data = UndertaleData.CreateNew();
        data.SetGMS2Version(2022, 0, 0, 0);
        data.Rooms.Clear();
        data.GeneralInfo.RoomOrder.Clear();
        return data;
    }

    private static void assert_compiles(CompileGroup compiler)
    {
        CompileResult result = compiler.Compile();
        Assert.True(result.Successful, result.Successful ? null : result.PrintAllErrors(false));
    }

    [Fact]
    public void rejected_post_compile_verification_restores_source_and_resources()
    {
        using var data = create_data();
        var code = new UndertaleCode { Name = data.Strings.MakeString("gml_Script_verify") };
        data.Code.Add(code);
        var compiler = new CompileGroup(data);
        compiler.QueueCodeReplace(code, "return 1; // original", true);
        assert_compiles(compiler);
        var records = Mewsrc.capture_records(data);
        var instructions = code.Instructions.ToArray();
        var codes = data.Code.ToArray();
        var functions = data.Functions.ToArray();
        var scripts = data.Scripts.ToArray();
        int strings = data.Strings.Count;
        int variables = data.Variables.Count;
        bool reached = false;
        compiler.QueueCodeReplace(code, "global.verify_probe = 2; // replacement", true);
        var error = Assert.Throws<System.InvalidOperationException>(() =>
            compiler.compile_transactional(null, () =>
            {
                reached = true;
                Assert.False(records.SequenceEqual(Mewsrc.capture_records(data)));
                throw new System.InvalidOperationException("Rejected final structure");
            }));
        Assert.True(reached);
        Assert.False(data.ToolInfo.rollback_failed);
        Assert.Equal("Rejected final structure", error.Message);
        Assert.Equal(records, Mewsrc.capture_records(data));
        Assert.True(instructions.SequenceEqual(code.Instructions, ReferenceEqualityComparer.Instance));
        Assert.True(codes.SequenceEqual(data.Code, ReferenceEqualityComparer.Instance));
        Assert.True(functions.SequenceEqual(data.Functions, ReferenceEqualityComparer.Instance));
        Assert.True(scripts.SequenceEqual(data.Scripts, ReferenceEqualityComparer.Instance));
        Assert.Equal(strings, data.Strings.Count);
        Assert.Equal(variables, data.Variables.Count);
        Mewsrc.verify_protected_records(data);

        compiler.QueueCodeReplace(code, "return 3; // accepted", true);
        Assert.True(compiler.compile_transactional(null, () => { }).Successful);
        Mewsrc.verify_protected_records(data);

        var failed_transaction = CompilerResourceTransaction.capture(data, new[] { code });
        failed_transaction.Record(() => throw new System.InvalidOperationException());
        compiler.QueueCodeReplace(code, "return 4;", true);
        Assert.Throws<System.AggregateException>(() => compiler.compile_transactional(failed_transaction,
            () => throw new System.InvalidOperationException()));
        Assert.True(data.ToolInfo.rollback_failed);
        using var stream = new System.IO.MemoryStream();
        Assert.Throws<System.InvalidOperationException>(() => UndertaleIO.Write(stream, data));
        Assert.Equal(0L, stream.Length);
        using var fresh = create_data();
        Assert.False(fresh.ToolInfo.rollback_failed);
    }

    [Fact]
    public void incoming_import_retains_untouched_history_and_rolls_back_record_writes()
    {
        using var data = create_data();
        var current = new UndertaleCode { Name = data.Strings.MakeString("gml_Script_incoming_current") };
        var stale = new UndertaleCode { Name = data.Strings.MakeString("gml_Script_incoming_stale") };
        data.Code.Add(current);
        data.Code.Add(stale);
        var group = new CompileGroup(data);
        group.QueueCodeReplace(current, "return 3; // original", true);
        group.QueueCodeReplace(stale, "return 2;", false);
        assert_compiles(group);
        string historical = Mewsrc.EncodeEmbeddedSourceRecord(stale.Name.Content,
            Mewsrc.BuildCommentSourceSignature("return 1;"), "return 1;");
        data.Strings.MakeString(historical);
        Mewsrc.remember_loaded_records(data);
        var records = Mewsrc.capture_records(data);
        using var stream = new System.IO.MemoryStream();
        UndertaleIO.Write(stream, data);
        stream.Position = 0;
        using var copy = UndertaleIO.Read(stream);
        copy.ToolInfo.DecompilerSettings = data.ToolInfo.DecompilerSettings;
        Mewsrc.remember_loaded_records(copy, data);
        var target = copy.Code.Single(code => code.Name.Content == current.Name.Content);
        var stale_target = copy.Code.Single(code => code.Name.Content == stale.Name.Content);
        Assert.Throws<System.InvalidOperationException>(() => Mewsrc.verify_protected_records(copy,
            retain_unmodified_stale: true, required_current_roots: new HashSet<string> { stale.Name.Content }));
        string raw(UndertaleData win, UndertaleCode code) => new Underanalyzer.Decompiler.DecompileContext(
            new UndertaleModLib.Decompiler.GlobalDecompileContext(win), code, win.ToolInfo.DecompilerSettings).DecompileToString();
        string stale_raw = raw(copy, stale_target);
        var instructions = target.Instructions.ToArray();
        const string source = "return 4; // incoming authored text";
        ResourceTransaction apply()
        {
            Mewsrc.verify_protected_records(copy, retain_unmodified_stale: true,
                required_current_roots: new HashSet<string> { target.Name.Content });
            var transaction = CompilerResourceTransaction.capture(copy, new[] { target });
            var import = new CodeImportGroup(copy) { AutoCreateAssets = false, PreserveAuthoredSource = false };
            import.QueueReplace(target, source);
            var result = import.Import();
            Assert.True(result.Successful, result.Successful ? null : result.PrintAllErrors(false));
            Mewsrc.store(copy, target.Name.Content, raw(copy, target), source, transaction);
            Mewsrc.verify_protected_records(copy, retain_unmodified_stale: true);
            return transaction;
        }
        var rejected = apply();
        var reason = new System.InvalidOperationException("rejected incoming change");
        Assert.Same(reason, rejected.Rollback(reason));
        Assert.Equal(records, Mewsrc.capture_records(copy));
        Assert.True(instructions.SequenceEqual(target.Instructions, ReferenceEqualityComparer.Instance));
        Mewsrc.verify_protected_records(copy, retain_unmodified_stale: true);
        var accepted = apply();
        accepted.Complete();
        using var saved = new System.IO.MemoryStream();
        UndertaleIO.Write(saved, copy);
        saved.Position = 0;
        using var reopened = UndertaleIO.Read(saved);
        reopened.ToolInfo.DecompilerSettings = copy.ToolInfo.DecompilerSettings;
        Mewsrc.remember_loaded_records(reopened, copy);
        Assert.Contains(historical, Mewsrc.capture_records(reopened));
        Assert.Equal(stale_raw, raw(reopened, reopened.Code.Single(code => code.Name.Content == stale.Name.Content)));
        var applied = reopened.Code.Single(code => code.Name.Content == current.Name.Content);
        Assert.Equal(source, Mewsrc.resolve_for_editor(reopened, applied, raw(reopened, applied)).Source);
        Assert.Equal(records, Mewsrc.capture_records(data));
        Mewsrc.verify_protected_records(data, retain_unmodified_stale: true);
    }

    [Fact]
    public void authored_record_relocation_swaps_keys_without_changing_string_slots()
    {
        using var data = create_data();
        var first = new UndertaleCode { Name = data.Strings.MakeString("gml_Script_alpha") };
        var second = new UndertaleCode { Name = data.Strings.MakeString("gml_Script_beta") };
        data.Code.Add(first);
        data.Code.Add(second);
        var compiler = new CompileGroup(data);
        compiler.QueueCodeReplace(first, "return 1; // alpha", true);
        compiler.QueueCodeReplace(second, "return 2; // beta", true);
        assert_compiles(compiler);
        var stale = new UndertaleCode { Name = data.Strings.MakeString("gml_Script_relocation_stale") };
        data.Code.Add(stale);
        compiler.QueueCodeReplace(stale, "return 2;", false);
        assert_compiles(compiler);
        string historical = Mewsrc.EncodeEmbeddedSourceRecord(stale.Name.Content,
            Mewsrc.BuildCommentSourceSignature("return 1;"), "return 1;");
        data.Strings.MakeString(historical);
        Mewsrc.remember_loaded_records(data);
        var records = Mewsrc.capture_records(data);
        var strings = data.Strings.ToArray();
        var transaction = CompilerResourceTransaction.capture(data, new[] { first, second });
        Mewsrc.rekey_records(data, new Dictionary<string, string>
        {
            ["gml_Script_alpha"] = "gml_Script_beta",
            ["gml_Script_beta"] = "gml_Script_alpha"
        }, transaction);
        Assert.True(strings.SequenceEqual(data.Strings, ReferenceEqualityComparer.Instance));
        var relocated = Mewsrc.capture_records(data).Select(record =>
        {
            Assert.True(Mewsrc.TryDecodeEmbeddedSourceRecord(record, out var decoded));
            return decoded;
        }).ToDictionary(record => record.CodeName);
        Assert.Equal("return 1; // alpha", relocated["gml_Script_beta"].Source);
        Assert.Equal("return 2; // beta", relocated["gml_Script_alpha"].Source);
        Assert.Contains(historical, Mewsrc.capture_records(data));
        var reason = new System.InvalidOperationException("test rollback");
        Assert.Same(reason, transaction.Rollback(reason));
        Assert.Equal(records, Mewsrc.capture_records(data));
        Assert.True(strings.SequenceEqual(data.Strings, ReferenceEqualityComparer.Instance));
        Mewsrc.verify_protected_records(data, retain_unmodified_stale: true);
    }

    [Fact]
    public void metadata_rename_swaps_existing_slots_and_restores_names_on_rollback()
    {
        using var data = create_data();
        AtomicRenameMetadata.Slot add(string from, string to)
        {
            var name = data.Strings.MakeString("gml_Script_" + from);
            var code = new UndertaleCode { Name = name };
            var function = new UndertaleFunction { Name = name, NameStringID = data.Strings.IndexOf(name) };
            var script = new UndertaleScript { Name = name, Code = code };
            data.Code.Add(code);
            data.Functions.Add(function);
            data.Scripts.Add(script);
            return new AtomicRenameMetadata.Slot(code, function, script, name.Content, "gml_Script_" + to);
        }
        var first = add("alpha", "beta");
        var second = add("beta", "alpha");
        var third = add("gamma", "unused");
        var codes = data.Code.ToArray();
        var funcs = data.Functions.ToArray();
        var scripts = data.Scripts.ToArray();
        var strings = data.Strings.ToArray();
        var plan = AtomicRenameMetadata.prepare(data, new[] { first, second });
        var transaction = new ResourceTransaction();
        AtomicRenameMetadata.apply(data, plan, transaction);
        Assert.Equal(first.To, first.Code.Name.Content);
        Assert.Equal(second.To, second.Function.Name.Content);
        Assert.Equal(first.To, first.Script.Name.Content);
        Assert.Same(first.Code, first.Script.Code);
        Assert.Same(first.Function.Name, data.Strings[first.Function.NameStringID]);
        Assert.True(codes.SequenceEqual(data.Code, ReferenceEqualityComparer.Instance));
        Assert.True(funcs.SequenceEqual(data.Functions, ReferenceEqualityComparer.Instance));
        Assert.True(scripts.SequenceEqual(data.Scripts, ReferenceEqualityComparer.Instance));
        Assert.True(strings.SequenceEqual(data.Strings, ReferenceEqualityComparer.Instance));
        var reason = new System.InvalidOperationException("test rollback");
        Assert.Same(reason, transaction.Rollback(reason));
        Assert.Equal(first.From, first.Code.Name.Content);
        Assert.Equal(second.From, second.Function.Name.Content);
        Assert.Equal(first.From, first.Script.Name.Content);
        Assert.Same(first.Function.Name, data.Strings[first.Function.NameStringID]);
        Assert.Throws<System.InvalidOperationException>(() => AtomicRenameMetadata.prepare(data, new[] { first }));
        Assert.Throws<System.InvalidOperationException>(() => AtomicRenameMetadata.prepare(data,
            new[] { first with { Script = second.Script }, second }));
        int original_index = first.Function.NameStringID;
        first.Function.NameStringID = -1;
        Assert.Throws<System.InvalidOperationException>(() => AtomicRenameMetadata.prepare(data, new[] { first, second }));
        first.Function.NameStringID = original_index;

        var append = AtomicRenameMetadata.prepare(data, new[] { third });
        var append_transaction = new ResourceTransaction();
        AtomicRenameMetadata.apply(data, append, append_transaction);
        Assert.Equal(strings.Length + 1, data.Strings.Count);
        Assert.Same(reason, append_transaction.Rollback(reason));
        Assert.Equal(third.From, third.Code.Name.Content);
        Assert.True(strings.SequenceEqual(data.Strings, ReferenceEqualityComparer.Instance));
    }

    [Fact]
    public void atomic_function_rename_keeps_existing_entries_and_reverts_on_rejection()
    {
        using var data = create_data();
        UndertaleString method = data.Strings.MakeString("method");
        data.Functions.Add(new UndertaleFunction { Name = method, NameStringID = data.Strings.IndexOf(method) });
        var root = new UndertaleCode { Name = data.Strings.MakeString("gml_GlobalScript_atomic_probe") };
        data.Code.Add(root);
        const string before = "function atomic_old() { return 1; }";
        const string after = "function atomic_new() { return 1; }";
        var compiler = new CompileGroup(data);
        compiler.QueueCodeReplace(root, before, true);
        assert_compiles(compiler);
        var child = Assert.Single(root.ChildEntries);
        Assert.Equal("gml_Script_atomic_old", child.Name.Content);
        var function = Assert.Single(data.Functions, entry => entry.Name.Content == child.Name.Content);
        var script = Assert.Single(data.Scripts, entry => ReferenceEquals(entry.Code, child));
        var slot = new AtomicRenameMetadata.Slot(child, function, script,
            "gml_Script_atomic_old", "gml_Script_atomic_new");
        var changes = new[] { new AtomicSearchExecution.Replacement(root, root.Name.Content, after) };
        var codes = data.Code.ToArray();
        var functions = data.Functions.ToArray();
        var scripts = data.Scripts.ToArray();
        var strings = data.Strings.ToArray();
        var records = Mewsrc.capture_records(data);
        var instructions = root.Instructions.ToArray();
        int old_index = function.NameStringID;
        void verify()
        {
            Assert.True(codes.SequenceEqual(data.Code, ReferenceEqualityComparer.Instance));
            Assert.True(functions.SequenceEqual(data.Functions, ReferenceEqualityComparer.Instance));
            Assert.True(scripts.SequenceEqual(data.Scripts, ReferenceEqualityComparer.Instance));
            Assert.Same(child, Assert.Single(root.ChildEntries));
            Assert.Same(root, child.ParentEntry);
            Assert.Same(child, script.Code);
            Assert.Equal(slot.To, child.Name.Content);
            Assert.Equal(slot.To, function.Name.Content);
            Assert.Equal(slot.To, script.Name.Content);
            Assert.Same(function.Name, data.Strings[function.NameStringID]);
        }

        bool verified = false;
        var rejected = Assert.Throws<System.InvalidOperationException>(() =>
            AtomicSearchExecution.apply(data, changes, new[] { slot }, action => action(), () =>
            {
                verify();
                verified = true;
                throw new System.InvalidOperationException("Reject commit");
            }));
        Assert.Equal("Reject commit", rejected.Message);
        Assert.True(verified);
        Assert.True(codes.SequenceEqual(data.Code, ReferenceEqualityComparer.Instance));
        Assert.True(functions.SequenceEqual(data.Functions, ReferenceEqualityComparer.Instance));
        Assert.True(scripts.SequenceEqual(data.Scripts, ReferenceEqualityComparer.Instance));
        Assert.True(strings.SequenceEqual(data.Strings, ReferenceEqualityComparer.Instance));
        Assert.True(instructions.SequenceEqual(root.Instructions, ReferenceEqualityComparer.Instance));
        Assert.Equal(records, Mewsrc.capture_records(data));
        Assert.Equal(slot.From, child.Name.Content);
        Assert.Equal(slot.From, function.Name.Content);
        Assert.Equal(slot.From, script.Name.Content);
        Assert.Equal(old_index, function.NameStringID);
        Mewsrc.verify_protected_records(data);

        var accepted = AtomicSearchExecution.apply(data, changes, new[] { slot }, action => action(), verify);
        Assert.True(accepted.Successful, accepted.Successful ? null : accepted.PrintAllErrors(false));
        verify();
        var raw = new Underanalyzer.Decompiler.DecompileContext(
            new UndertaleModLib.Decompiler.GlobalDecompileContext(data), root,
            data.ToolInfo.DecompilerSettings).DecompileToString();
        Assert.Equal(after, Mewsrc.resolve_for_editor(data, root, raw, promote_legacy: false).Source);
        Mewsrc.verify_protected_records(data);
    }

    [Fact]
    public void atomic_refactors_retain_unrelated_stale_records_only()
    {
        using var data = create_data();
        var sequences = new UndertaleChunkSEQN();
        data.FORM.Chunks.Add(sequences.Name, sequences);
        data.FORM.ChunksTypeDict.Add(sequences.GetType(), sequences);
        var stale = new UndertaleCode { Name = data.Strings.MakeString("gml_Script_stale") };
        var current = new UndertaleCode { Name = data.Strings.MakeString("gml_Script_current") };
        data.Code.Add(stale);
        data.Code.Add(current);
        var compiler = new CompileGroup(data);
        compiler.QueueCodeReplace(stale, "return 2;", false);
        compiler.QueueCodeReplace(current, "return 3;", true);
        assert_compiles(compiler);
        string historical = Mewsrc.EncodeEmbeddedSourceRecord(stale.Name.Content,
            Mewsrc.BuildCommentSourceSignature("return 1;"), "return 1;");
        data.Strings.MakeString(historical);
        Mewsrc.remember_loaded_records(data);
        var records = Mewsrc.capture_records(data);
        var instructions = current.Instructions.ToArray();
        var stale_instructions = stale.Instructions.ToArray();
        var changes = new[] { new AtomicSearchExecution.Replacement(current, current.Name.Content, "return 4;") };
        var renames = System.Array.Empty<AtomicSearchExecution.RenameSlot>();
        var error = Assert.Throws<System.InvalidOperationException>(() =>
            AtomicSearchExecution.execute(data, changes, renames, action => action(), () =>
                throw new System.InvalidOperationException("Reject commit")));
        Assert.Equal("Reject commit", error.Message);
        Assert.Equal(records, Mewsrc.capture_records(data));
        Assert.True(instructions.SequenceEqual(current.Instructions, ReferenceEqualityComparer.Instance));
        Assert.True(AtomicSearchExecution.execute(data, changes, renames, action => action(), () => { }).Successful);
        Assert.Contains(historical, Mewsrc.capture_records(data));
        var rejected = new[] { new AtomicSearchExecution.Replacement(stale, stale.Name.Content, "return 5;") };
        Assert.Throws<System.InvalidOperationException>(() =>
            AtomicSearchExecution.execute(data, rejected, renames, action => action(), () => { }));
        Assert.Throws<System.InvalidOperationException>(() =>
            NativeExtractFunction.execute(data, stale, "stale_extract", "function stale_extract() { return 5; }",
                "return stale_extract();", action => action(), () => { }));
        Assert.False(NativeExtractFunction.name_exists(data, "stale_extract"));
        var method = data.Strings.MakeString("method");
        data.Functions.Add(new UndertaleFunction { Name = method, NameStringID = data.Strings.IndexOf(method) });
        var extracted = NativeExtractFunction.execute(data, current, "valid_extract", "function valid_extract() { return 4; }",
            "return valid_extract();", action => action(), () => { });
        Assert.True(extracted.Compile.Successful, extracted.Compile.Successful ? null : extracted.Compile.PrintAllErrors(false));
        Assert.Contains(historical, Mewsrc.capture_records(data));
        Assert.True(stale_instructions.SequenceEqual(stale.Instructions, ReferenceEqualityComparer.Instance));
        Mewsrc.verify_protected_records(data, retain_unmodified_stale: true);
        using var stream = new System.IO.MemoryStream();
        UndertaleIO.Write(stream, data);
        stream.Position = 0;
        Mewsrc.verify_serialized_records(stream, data, Mewsrc.capture_records(data), retain_unmodified_stale: true);
        compiler.QueueCodeReplace(stale, "return 6;", false);
        assert_compiles(compiler);
        Assert.Throws<System.InvalidOperationException>(() =>
            AtomicSearchExecution.execute(data, changes, renames, action => action(), () => { }));
    }

    [Fact]
    public void failed_group_restores_code_and_resources()
    {
        using var data = create_data();
        var first = new UndertaleCode { Name = data.Strings.MakeString("gml_Script_first") };
        var second = new UndertaleCode { Name = data.Strings.MakeString("gml_Script_second") };
        data.Code.Add(first);
        data.Code.Add(second);
        var compiler = new CompileGroup(data) { PersistLinkingLookups = true };
        compiler.QueueCodeReplace(first, "return 1;");
        assert_compiles(compiler);

        var instructions = first.Instructions.ToArray();
        var codes = data.Code.ToArray();
        var scripts = data.Scripts.ToArray();
        var functions = data.Functions.ToArray();
        int strings = data.Strings.Count;
        int variables = data.Variables.Count;
        compiler.QueueCodeReplace(first, "global.new_variable = 1; return \"new string\";");
        compiler.QueueCodeReplace(second, "if ( ) { }");
        Assert.False(compiler.Compile().Successful);
        Assert.True(instructions.SequenceEqual(first.Instructions, ReferenceEqualityComparer.Instance));
        Assert.True(codes.SequenceEqual(data.Code, ReferenceEqualityComparer.Instance));
        Assert.True(scripts.SequenceEqual(data.Scripts, ReferenceEqualityComparer.Instance));
        Assert.True(functions.SequenceEqual(data.Functions, ReferenceEqualityComparer.Instance));
        Assert.Equal(strings, data.Strings.Count);
        Assert.Equal(variables, data.Variables.Count);

        compiler.QueueCodeReplace(first, "return 2;");
        assert_compiles(compiler);
    }

    [Fact]
    public void authored_import_keeps_source_across_repeated_operations()
    {
        using var data = create_data();
        var code = new UndertaleCode { Name = data.Strings.MakeString("gml_Script_import") };
        data.Code.Add(code);
        var import = new CodeImportGroup(data) { PreserveAuthoredSource = true };
        import.QueueReplace(code, "// authored\nglobal.probe =  1;");
        import.QueueFindReplace(code, "probe =  1", "probe =  2");
        import.QueuePrepend(code, "// first");
        import.QueueAppend(code, "// last");
        CompileResult result = import.Import(false);
        Assert.True(result.Successful, result.Successful ? null : result.PrintAllErrors(false));

        string raw = new Underanalyzer.Decompiler.DecompileContext(
            new UndertaleModLib.Decompiler.GlobalDecompileContext(data), code,
            data.ToolInfo.DecompilerSettings).DecompileToString();
        string restored = Mewsrc.resolve_for_editor(data, code, raw).Source;
        Assert.Equal("// first\n// authored\nglobal.probe =  2;\n// last", restored);
        Mewsrc.verify_protected_records(data);
    }

    [Fact]
    public void failed_authored_import_keeps_existing_code_and_source()
    {
        using var data = create_data();
        var first = new UndertaleCode { Name = data.Strings.MakeString("gml_Script_import_first") };
        var second = new UndertaleCode { Name = data.Strings.MakeString("gml_Script_import_second") };
        data.Code.Add(first);
        data.Code.Add(second);
        var compiler = new CompileGroup(data);
        compiler.QueueCodeReplace(first, "return 1; // original", true);
        assert_compiles(compiler);
        var records = Mewsrc.capture_records(data);
        var instructions = first.Instructions.ToArray();
        var import = new CodeImportGroup(data) { PreserveAuthoredSource = true };
        import.QueueReplace(first, "return 2; // edited");
        import.QueueReplace(second, "if ( ) { }");
        Assert.False(import.Import(false).Successful);
        Assert.Equal(records, Mewsrc.capture_records(data));
        Assert.True(instructions.SequenceEqual(first.Instructions, ReferenceEqualityComparer.Instance));
        Mewsrc.verify_protected_records(data);
    }

    [Fact]
    public void new_source_is_preserved()
    {
        using var data = UndertaleData.CreateNew();
        data.SetGMS2Version(2022, 0, 0, 0);
        data.GameObjects.Clear();
        data.GameObjects.Add(new UndertaleGameObject { Name = data.Strings.MakeString("obj_unused") });
        data.GameObjects.Add(new UndertaleGameObject { Name = data.Strings.MakeString("obj_target") });
        var code = new UndertaleCode { Name = data.Strings.MakeString("gml_Script_new_source") };
        var imported = new UndertaleCode { Name = data.Strings.MakeString("gml_Script_new_import") };
        var raw = new UndertaleCode { Name = data.Strings.MakeString("gml_Script_raw") };
        data.Code.Add(code);
        data.Code.Add(imported);
        data.Code.Add(raw);
        const string source = "global.target = obj_target; // keep name";
        var compiler = new CompileGroup(data);
        compiler.QueueCodeReplace(code, source);
        compiler.QueueCodeReplace(raw, source, false);
        Assert.True(compiler.Compile().Successful);
        var import = new CodeImportGroup(data);
        import.QueueReplace(imported, source);
        Assert.True(import.Import(false).Successful);
        var optOut = new CodeImportGroup(data) { PreserveAuthoredSource = false };
        optOut.QueueReplace(raw, source);
        Assert.True(optOut.Import(false).Successful);
        var index = new Mewsrc.SourceIndex(data);
        Assert.True(index.has_record(code.Name.Content));
        Assert.True(index.has_record(imported.Name.Content));
        Assert.False(index.has_record(raw.Name.Content));
        foreach (var entry in new[] { code, imported })
        {
            string fresh = new Underanalyzer.Decompiler.DecompileContext(new UndertaleModLib.Decompiler.GlobalDecompileContext(data), entry,
                data.ToolInfo.DecompilerSettings).DecompileToString();
            Assert.Equal(source, Mewsrc.ResolveDecompiled(entry.Name.Content, fresh, index).Source);
        }
    }

    [Fact]
    public void original_version_guard_rejects_incompatible_builtin_at_queue_and_compile()
    {
        using var data = create_data();
        var code = new UndertaleCode { Name = data.Strings.MakeString("gml_Script_version_guard") };
        data.Code.Add(code);
        var compiler = new CompileGroup(data);
        compiler.QueueCodeReplace(code, "return 1; // original", true);
        assert_compiles(compiler);
        var instructions = code.Instructions.ToArray();
        var records = Mewsrc.capture_records(data);

        var error = Assert.Throws<System.InvalidOperationException>(() =>
            compiler.QueueCodeReplace(code, "array_filter([], function(value) { return true; });", true));
        Assert.Equal("THIS WILL BRICK THE DATA FILE", error.Message);
        Assert.True(instructions.SequenceEqual(code.Instructions, ReferenceEqualityComparer.Instance));
        Assert.Equal(records, Mewsrc.capture_records(data));

        data.SetGMS2Version(2023, 1, 0, 0);
        compiler.QueueCodeReplace(code, "array_filter([], function(value) { return true; });", true);
        data.SetGMS2Version(2022, 0, 0, 0);
        error = Assert.Throws<System.InvalidOperationException>(() => compiler.Compile());
        Assert.Equal("THIS WILL BRICK THE DATA FILE", error.Message);
        Assert.True(instructions.SequenceEqual(code.Instructions, ReferenceEqualityComparer.Instance));
        Assert.Equal(records, Mewsrc.capture_records(data));
    }

    [Fact]
    public void original_version_guard_preserves_deltarune_limit_and_lexical_exclusions()
    {
        using var data = create_data();
        const string source = "array_filter([], callback);";
        var match = Assert.Single(GameMakerVersionCompatibility.find_incompatible(source, data));
        Assert.Equal(("array_filter", 0), match);
        Assert.Empty(GameMakerVersionCompatibility.find_incompatible(
            "// array_filter([])\nvar text = \"array_filter([])\";\nobj.array_filter([]);\nfunction array_filter() {}", data));

        data.SetGMS2Version(2023, 1, 0, 0);
        Assert.Empty(GameMakerVersionCompatibility.find_incompatible(source, data));
        data.GeneralInfo.DisplayName = data.Strings.MakeString("DELTARUNE");
        Assert.Single(GameMakerVersionCompatibility.find_incompatible(source, data));
    }

    [Fact]
    public void deltarune_lts_guard_accepts_documented_baseline_and_existing_string_split()
    {
        using var data = create_data();
        data.GeneralInfo.DisplayName = data.Strings.MakeString("DELTARUNE");
        data.SetGMS2Version(2022, 0, 0, 0);
        string[] allowed =
        {
            "time_source_create", "time_source_destroy", "time_source_pause", "time_source_reset",
            "time_source_resume", "time_source_start", "time_source_stop", "call_cancel", "call_later",
            "skeleton_animation_get_position", "skeleton_animation_is_finished", "skeleton_animation_is_looping",
            "skeleton_animation_set_position", "string_split"
        };
        foreach (string name in allowed)
            Assert.False(GameMakerVersionCompatibility.is_incompatible(name, data), name);
        Assert.Empty(GameMakerVersionCompatibility.find_incompatible("string_split(\"a,b\", \",\");", data));
        foreach (string name in new[] { "array_filter", "array_map", "audio_effect_create", "audio_play_sound_ext", "move_and_collide", "variable_clone" })
            Assert.True(GameMakerVersionCompatibility.is_incompatible(name, data), name);
        data.SetGMS2Version(2023, 6, 0, 0);
        Assert.True(GameMakerVersionCompatibility.is_incompatible("array_filter", data));
        Assert.False(GameMakerVersionCompatibility.is_incompatible("string_split", data));
        data.GeneralInfo.DisplayName = data.Strings.MakeString("Other game");
        data.SetGMS2Version(2022, 0, 0, 0);
        Assert.True(GameMakerVersionCompatibility.is_incompatible("string_split", data));
        Assert.True(GameMakerVersionCompatibility.is_incompatible("time_source_create", data));
        data.SetGMS2Version(2022, 11, 0, 0);
        Assert.False(GameMakerVersionCompatibility.is_incompatible("string_split", data));
    }

    [Fact]
    public void duplicate_script_names_keep_code_identity()
    {
        using var data = create_data();
        UndertaleString method = data.Strings.MakeString("method");
        data.Functions.Add(new UndertaleFunction
        {
            Name = method,
            NameStringID = data.Strings.IndexOf(method)
        });
        var first = new UndertaleCode { Name = data.Strings.MakeString("gml_GlobalScript_first") };
        var second = new UndertaleCode { Name = data.Strings.MakeString("gml_GlobalScript_second") };
        data.Code.Add(first);
        data.Code.Add(second);
        var compiler = new CompileGroup(data);
        const string source = "function duplicate_probe() { return 1; }";
        compiler.QueueCodeReplace(first, source);
        assert_compiles(compiler);
        UndertaleCode child = Assert.Single(first.ChildEntries);
        UndertaleScript original = Assert.Single(data.Scripts, script => ReferenceEquals(script.Code, child));

        var survivor = new UndertaleCode { Name = child.Name, ParentEntry = second };
        second.ChildEntries.Add(survivor);
        data.Code.Add(survivor);
        var survivor_script = new UndertaleScript { Name = original.Name, Code = survivor };
        data.Scripts.Insert(data.Scripts.IndexOf(original), survivor_script);

        compiler = new CompileGroup(data);
        compiler.QueueCodeReplace(first, source);
        assert_compiles(compiler);
        Assert.Contains(original, data.Scripts);
        Assert.Same(child, original.Code);
        Assert.Same(survivor, survivor_script.Code);

        var codes = data.Code.ToArray();
        var scripts = data.Scripts.ToArray();
        var functions = data.Functions.ToArray();
        var children = first.ChildEntries.ToArray();
        var surviving_children = second.ChildEntries.ToArray();
        var instructions = first.Instructions.ToArray();
        var surviving_instructions = second.Instructions.ToArray();
        var child_metadata = children.Select(code => (code.Offset, code.Length, code.LocalsCount,
            code.ArgumentsCount, code.ParentEntry)).ToArray();
        var script_codes = scripts.Select(script => script?.Code).ToArray();
        var constructors = scripts.Select(script => script?.IsConstructor).ToArray();
        var global_functions = data.GlobalFunctions.GetFunctionNames().ToDictionary(name => name, name =>
        {
            data.GlobalFunctions.TryGetFunction(name, out var function);
            return function;
        });
        int strings = data.Strings.Count;
        int variables = data.Variables.Count;

        bool injected = false;
        compiler.PersistLinkingLookups = true;
        compiler.MainThreadAction = action =>
        {
            if (!injected && !data.Code.Contains(child))
            {
                injected = true;
                data.Scripts.Add(new UndertaleScript
                {
                    Name = new UndertaleString("test_dangling"),
                    Code = new UndertaleCode { Name = new UndertaleString("test_missing") }
                });
            }
            action();
        };
        compiler.QueueCodeReplace(first, string.Empty);
        var error = Assert.Throws<System.InvalidOperationException>(() => compiler.Compile());
        Assert.True(injected);
        Assert.Equal("SCPT test_dangling: missing CODE test_missing.", error.Message);
        Assert.True(codes.SequenceEqual(data.Code, ReferenceEqualityComparer.Instance));
        Assert.True(scripts.SequenceEqual(data.Scripts, ReferenceEqualityComparer.Instance));
        Assert.True(functions.SequenceEqual(data.Functions, ReferenceEqualityComparer.Instance));
        Assert.True(children.SequenceEqual(first.ChildEntries, ReferenceEqualityComparer.Instance));
        Assert.True(surviving_children.SequenceEqual(second.ChildEntries, ReferenceEqualityComparer.Instance));
        Assert.True(instructions.SequenceEqual(first.Instructions, ReferenceEqualityComparer.Instance));
        Assert.True(surviving_instructions.SequenceEqual(second.Instructions, ReferenceEqualityComparer.Instance));
        Assert.Equal(child_metadata, first.ChildEntries.Select(code => (code.Offset, code.Length,
            code.LocalsCount, code.ArgumentsCount, code.ParentEntry)).ToArray());
        Assert.True(script_codes.SequenceEqual(data.Scripts.Select(script => script?.Code),
            ReferenceEqualityComparer.Instance));
        Assert.Equal(constructors, data.Scripts.Select(script => script?.IsConstructor).ToArray());
        Assert.Equal(strings, data.Strings.Count);
        Assert.Equal(variables, data.Variables.Count);
        Assert.Equal(global_functions.Count, data.GlobalFunctions.GetFunctionNames().Count());
        Assert.All(global_functions, entry =>
        {
            Assert.True(data.GlobalFunctions.TryGetFunction(entry.Key, out var function));
            Assert.Same(entry.Value, function);
        });

        compiler.MainThreadAction = action => action();
        compiler.QueueCodeReplace(first, string.Empty);
        assert_compiles(compiler);
        Assert.DoesNotContain(original, data.Scripts);
        Assert.DoesNotContain(child, data.Code);
        Assert.Contains(survivor_script, data.Scripts);
        Assert.Contains(survivor, data.Code);
        Assert.All(data.Scripts.Where(script => script.Code != null), script => Assert.Contains(script.Code, data.Code));
    }
}
