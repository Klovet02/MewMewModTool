using UndertaleModLib;
using UndertaleModLib.Decompiler;
using System.Linq;
using UndertaleModLib.Compiler;
using Xunit;

namespace UndertaleModLibTests;

public class EditorPresentationTest
{
    [Fact]
    public void source_symbol_analysis_preserves_function_scopes()
    {
        const string source = "var root = 1;\nfunction first(arg0) { var a = 2, b = 3; return a + arg0 + root; }\nfunction second() { return a; }";
        var symbols = GmlSourceSymbols.analyze(source);
        Assert.Equal(GmlSourceSymbols.SourceBindingKind.Local, GmlSourceSymbols.binding_at(symbols, "a", source.IndexOf("a +")));
        Assert.Equal(GmlSourceSymbols.SourceBindingKind.Parameter, GmlSourceSymbols.binding_at(symbols, "arg0", source.IndexOf("arg0 +")));
        Assert.Equal(GmlSourceSymbols.SourceBindingKind.Local, GmlSourceSymbols.binding_at(symbols, "root", source.LastIndexOf("root")));
        Assert.Equal(GmlSourceSymbols.SourceBindingKind.None, GmlSourceSymbols.binding_at(symbols, "a", source.LastIndexOf("a;")));
        Assert.Contains("b", symbols.AllNames);

        foreach (string prefix in new[] { "gml_GlobalScript_", "gml_Script_", "gml_Object_", "gml_RoomCC_", "gml_Room_", "gml_Timeline_" })
        {
            string name = prefix + "example";
            Assert.Equal(prefix, GmlResourceNames.HiddenPrefix(name, true));
            Assert.Equal("example", GmlResourceNames.Display(name, true));
            Assert.Equal(name, GmlResourceNames.Display(name, false));
            Assert.Equal(prefix + "other", GmlResourceNames.Restore(GmlResourceNames.HiddenPrefix(name, true), "other"));
            Assert.Equal("other", GmlResourceNames.Restore(GmlResourceNames.HiddenPrefix(name, false), "other"));
            Assert.Equal(prefix, GmlResourceNames.Display(prefix, true));
            Assert.Equal(prefix + "gml_Script_other", GmlResourceNames.Restore(GmlResourceNames.HiddenPrefix(name, true), "gml_Script_other"));
            Assert.Equal(prefix, GmlResourceNames.Restore(GmlResourceNames.HiddenPrefix(name, true), ""));
        }
        Assert.Equal("obj_example", GmlResourceNames.Display("obj_example", true));
        Assert.Equal("", GmlResourceNames.Display(null, true));
        Assert.Equal("GML_Object_example", GmlResourceNames.Display("GML_Object_example", true));
        const string anonymous = "gml_Script_anon@0@gml_Object_obj_closetjukebox_Create_0";
        Assert.Equal(anonymous, GmlResourceNames.Display(anonymous, false));
        Assert.Equal("anon@0@gml_Object_obj_closetjukebox_Create_0", GmlResourceNames.Display(anonymous, true));
        Assert.Equal("anon@0 - obj_closetjukebox (Create)", GmlResourceNames.Display(anonymous, true, true));
        Assert.Equal("anon@0 - obj_closetjukebox (Create)", GmlResourceNames.Display(anonymous, false, true));
        Assert.Equal("anon@12 - obj_example_with_underscores (Alarm 0)", GmlResourceNames.Display("gml_Script_anon@12@gml_Object_obj_example_with_underscores_Alarm_0", true, true));
        Assert.Equal("anon@3 - obj_example (Step 2)", GmlResourceNames.Display("gml_Script_anon@3@gml_Object_obj_example_Step_2", true, true));
        Assert.Equal("anon@3@gml_Object_obj_example_Unknown_0", GmlResourceNames.Display("gml_Script_anon@3@gml_Object_obj_example_Unknown_0", true, true));
        Assert.Equal("gml_Script_anon@3@gml_Script_example", GmlResourceNames.Display("gml_Script_anon@3@gml_Script_example", false, true));
        Assert.Equal("obj_example", GmlResourceNames.Display("obj_example", true, true));
    }

    [Fact]
    public void local_rename_preserves_sibling_and_nested_function_arguments()
    {
        const string source = "function first(arg0) { function inner(arg0) { return arg0; } return arg0 + other.arg0; }\nfunction second(arg0) { return arg0; }";
        var rename = GmlSourceSymbols.local_rename(source, source, "arg0", source.IndexOf("arg0"));
        Assert.NotNull(rename);
        Assert.Equal(2, rename.Offsets.Count);
        Assert.Equal("function first(_string) { function inner(arg0) { return arg0; } return _string + other.arg0; }\nfunction second(arg0) { return arg0; }", rename.replace(source, "_string"));
        Assert.Throws<System.InvalidOperationException>(() => rename.replace(source + " ", "_string"));
        Assert.Throws<System.InvalidOperationException>(() => rename.replace(source, "other"));
    }

    [Fact]
    public void local_rename_preserves_strings_comments_and_other_scopes()
    {
        const string source = "var value = 0;\n// value\nfunction inner(value) { return value; }\nvalue += 1;\nshow_debug_message(\"value\");";
        var rename = GmlSourceSymbols.local_rename(source, source, "value", source.IndexOf("value"));
        Assert.NotNull(rename);
        Assert.Equal("var count = 0;\n// value\nfunction inner(value) { return value; }\ncount += 1;\nshow_debug_message(\"value\");", rename.replace(source, "count"));
        Assert.Null(GmlSourceSymbols.local_rename(source, source, "value", source.IndexOf("// value") + 3));
        const string ambiguous = "function f(arg0) { return { arg0: arg0 }; }";
        Assert.Null(GmlSourceSymbols.local_rename(ambiguous, ambiguous, "arg0", ambiguous.IndexOf("arg0")));
    }

    [Fact]
    public void local_rename_refuses_static_and_predeclaration_bindings()
    {
        const string static_source = "function f() constructor {\nstatic value = 1;\nreturn value; }";
        Assert.Null(GmlSourceSymbols.local_rename(static_source, static_source, "value", static_source.IndexOf("value")));
        const string early = "value = 1; var value = 2; return value;";
        Assert.Null(GmlSourceSymbols.local_rename(early, early, "value", early.LastIndexOf("value")));
    }

    [Fact]
    public void local_rename_recompiles_only_selected_binding_and_preserves_authored_source()
    {
        using var data = UndertaleModLib.UndertaleData.CreateNew();
        data.SetGMS2Version(2022, 0, 0, 0);
        var method = data.Strings.MakeString("method");
        data.Functions.Add(new UndertaleModLib.Models.UndertaleFunction { Name = method, NameStringID = data.Strings.IndexOf(method) });
        const string name = "gml_Object_obj_rename_Create_0";
        const string source = "first = function(arg0) { return arg0 + 1; };\nsecond = function(arg0) { return arg0 * 2; }; // preserved";
        var import = new CodeImportGroup(data) { PreserveAuthoredSource = true };
        var initial = import.ImportReplacementsAtomically(new[] { (name, source) });
        Assert.True(initial.Successful, initial.Successful ? null : initial.PrintAllErrors(false));
        var code = data.Code.Single(entry => entry.Name.Content == name);
        var rename = GmlSourceSymbols.local_rename(source, source, "arg0", source.IndexOf("arg0"));
        Assert.NotNull(rename);
        string renamed = rename.replace(source, "_string");
        Assert.Equal("first = function(_string) { return _string + 1; };\nsecond = function(arg0) { return arg0 * 2; }; // preserved", renamed);
        var changes = new[] { new AtomicSearchExecution.Replacement(code, name, renamed) };
        var result = AtomicSearchExecution.execute(data, changes, System.Array.Empty<AtomicSearchExecution.RenameSlot>(), action => action(), () => { });
        Assert.True(result.Successful, result.Successful ? null : result.PrintAllErrors(false));
        string raw = new Underanalyzer.Decompiler.DecompileContext(new UndertaleModLib.Decompiler.GlobalDecompileContext(data), code, data.ToolInfo.DecompilerSettings).DecompileToString();
        Assert.Equal(renamed, UndertaleModLib.Mewsrc.resolve_for_editor(data, code, raw, promote_legacy: false).Source);
        UndertaleModLib.Mewsrc.verify_protected_records(data);
    }

    [Fact]
    public void source_symbol_analysis_recognizes_enums_macros_and_ignores_literals()
    {
        const string source = "#macro TEST 1\n// var hidden = 1;\nvar shown = \"var hidden2 = 1\";\nenum Mode { First, Second = 3 }\nvar selected = Mode.Second;";
        var symbols = GmlSourceSymbols.analyze(source);
        Assert.Contains("TEST", symbols.MacroNames);
        Assert.Contains("shown", symbols.AllNames);
        Assert.DoesNotContain("hidden", symbols.AllNames);
        Assert.DoesNotContain("hidden2", symbols.AllNames);
        Assert.True(GmlSourceSymbols.is_enum_member(symbols, source.LastIndexOf("Second"), "Second"));
        Assert.False(GmlSourceSymbols.is_enum_member(symbols, source.LastIndexOf("Second"), "Unknown"));
    }

    [Fact]
    public void rainbow_colors_pair_nested_brackets_and_ignore_literals()
    {
        const string source = "({[1]}) // {}\n\"(x)\"";
        var map = GmlRainbow.color_map(source, true, false, false);
        Assert.Equal(new[] { 0, 1, 2, 2, 1, 0 }, map.Select(value => value.Depth));
        Assert.Equal(new[] { 0, 1, 2, 4, 5, 6 }, map.Select(value => value.Offset));
        var curly = GmlRainbow.color_map(source, true, true, false);
        Assert.Equal(new[] { 1, 5 }, curly.Select(value => value.Offset));
        Assert.All(curly, value => Assert.True(value.CurlyOnly));
    }

    [Fact]
    public void rainbow_colors_ternary_pairs()
    {
        const string source = "return a ? b : c;";
        var map = GmlRainbow.color_map(source, false, false, true);
        Assert.Equal(new[] { source.IndexOf('?'), source.IndexOf(':') }, map.Select(value => value.Offset));
        Assert.All(map, value => Assert.Equal(0, value.Depth));

        var partners = new System.Collections.Generic.Dictionary<int, int>();
        const string nested = "({[1]}) + (a ? b : c) // {}\n\"(x)\"";
        Assert.Empty(GmlRainbow.color_map(nested, false, false, false, partners));
        Assert.Equal(6, partners[0]);
        Assert.Equal(5, partners[1]);
        Assert.Equal(4, partners[2]);
        Assert.Equal(0, partners[6]);
        Assert.Equal(nested.IndexOf(':'), partners[nested.IndexOf('?')]);
        Assert.Equal(nested.IndexOf('?'), partners[nested.IndexOf(':')]);
        Assert.All(partners.Keys, offset => Assert.True(offset < nested.IndexOf("//", System.StringComparison.Ordinal)));
        var curly = GmlRainbow.color_map(nested, true, true, false, partners);
        Assert.All(curly, value => Assert.True(value.CurlyOnly));
        Assert.Equal(4, partners[2]);
    }

    [Fact]
    public void history_diff_reports_changed_lines()
    {
        string diff = SourceRestore.history_diff("one\ntwo\nthree\n", "one\nnew\nthree\n", "test");
        Assert.Contains("@@ -1,3 +1,3 @@", diff);
        Assert.Contains("-two", diff);
        Assert.Contains("+new", diff);
        Assert.Contains("No differences.", SourceRestore.history_diff("same\r\n", "same\n", "test"));
    }

    [Fact]
    public void folding_recognizes_regions_cases_comments_and_braces()
    {
        const string source = "#region Test\nif (true)\n{\n/* hidden\ntext */\nswitch (x)\n{\ncase 1:\nshow_debug_message(\"}\");\nbreak;\ndefault:\nbreak;\n}\n}\n#endregion";
        var folds = GmlFolding.CreateGmlFoldings(source);
        Assert.Contains(folds, fold => fold.Name == "Test");
        Assert.Contains(folds, fold => fold.Name == "case 1:");
        Assert.Contains(folds, fold => fold.Name == "default:");
        Assert.Single(folds, fold => fold.DefaultClosed);
        Assert.All(folds, fold => Assert.True(fold.StartOffset < fold.EndOffset));
        Assert.Empty(GmlFolding.CreateGmlFoldings("show_debug_message(\"{\");\n// }"));
    }

    [Fact]
    public void operator_normalization_preserves_literals_and_comments()
    {
        const string source = "if (a and b)\n{\n    show_debug_message(\"a and b\"); // a and b\n}";
        string result = GmlWordOperatorNormalization.ToSymbolic(source);
        Assert.Contains("a && b", result);
        Assert.Contains("\"a and b\"", result);
        Assert.Contains("// a and b", result);
    }

    [Theory]
    [InlineData("if (a is b)", "if (a == b)")]
    [InlineData("if (a isnot b)", "if (a != b)")]
    [InlineData("if (a is not b)", "if (a != b)")]
    [InlineData("if (not a)", "if (!a)")]
    [InlineData("if (not   a)", "if (!a)")]
    [InlineData("if (not\t(a))", "if (!(a))")]
    [InlineData("if (not not a)", "if (!!a)")]
    [InlineData("not /* x */ a", "! /* x */ a")]
    [InlineData("not // x\n a", "! // x\n a")]
    [InlineData("not\n a", "!\n a")]
    [InlineData("not = a", "! = a")]
    [InlineData("not", "!")]
    [InlineData("\"is not\" // not", "\"is not\" // not")]
    public void comparison_word_normalization_uses_explicit_equality(string source, string expected)
    {
        Assert.Equal(expected, GmlWordOperatorNormalization.ToSymbolic(source));
    }

    [Fact]
    public void formatting_respects_protected_source_and_spacing_options()
    {
        const string authored = "    x  =  1; // keep\n";
        const string fresh = "x = 1;\n";
        Assert.Equal(authored, CodeFormatting.normalize_compiled(authored, fresh,
            new CodeFormatting.Options(true, true, true)));

        string formatted = CodeFormatting.normalize_compiled(authored, fresh,
            new CodeFormatting.Options(false, false, true));
        Assert.Contains("x = 1;", formatted);
        Assert.Contains("// keep", formatted);

        const string macro = "#macro foo 1\\\n    + 2\n";
        Assert.Equal(macro, CodeFormatting.normalize_compiled(macro, "#macro foo 1 + 2\n",
            new CodeFormatting.Options(false, false, false)));
    }

    [Theory]
    [InlineData("", "a")]
    [InlineData("a", "")]
    [InlineData("a\nb\nc", "A\nb\nC")]
    [InlineData("a\r\nb\r\nc", "a\r\n\r\nb\r\nc\r\n")]
    [InlineData("a\nb\na\nc\n", "a\na\nc\n")]
    public void changed_spans_reconstruct_exact_text(string before, string after)
    {
        string result = before;
        foreach (var span in SourceRestore.changed_spans(before, after).Reverse())
            result = result.Remove(span.Offset, span.Length).Insert(span.Offset, span.Text);
        Assert.Equal(after, result);
    }

    [Fact]
    public void distant_formatting_changes_do_not_replace_the_fold_between_them()
    {
        const string before = "x  =  1;\n{\n    show_debug_message(\"untouched\");\n}\ny  =  2;";
        const string after = "x = 1;\n{\n    show_debug_message(\"untouched\");\n}\ny = 2;";
        var spans = SourceRestore.changed_spans(before, after);
        Assert.Equal(2, spans.Count);
        int start = before.IndexOf('{');
        int end = before.IndexOf('}');
        Assert.All(spans, span => Assert.True(span.Offset + span.Length <= start || span.Offset > end));
    }

    [Fact]
    public void ternary_grouping_is_idempotent()
    {
        string normalized = GmlTernaryAnalysis.Normalize("return a ? b : c ? d : e;");
        Assert.Equal(normalized, GmlTernaryAnalysis.Normalize(normalized));
    }
}
