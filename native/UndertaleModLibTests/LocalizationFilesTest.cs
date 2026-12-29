using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using Underanalyzer.Compiler;
using UndertaleModLib;
using UndertaleModLib.Compiler;
using UndertaleModLib.Decompiler;
using UndertaleModLib.Models;
using UndertaleModTool;
using Xunit;

namespace UndertaleModLibTests;

public class LocalizationFilesTest
{
    [Fact]
    public void parse_quoted_localization_and_keep_line_breaks_on_one_line()
    {
        var values = localization_files.parse("""
            # fake = "ignored"
            lang = "en"
            custom_fonts = false
            caption = "Run!"
            multiline = "One\nTwo
            Three"
            quote = "She said \"yes\"." # comment
            path = "C:\\folder"
            empty = ""
            """);
        Assert.Equal("Run!", values["caption"]);
        Assert.Equal(@"One\nTwo\nThree", values["multiline"]);
        Assert.Equal("She said \"yes\".", values["quote"]);
        Assert.Equal(@"C:\folder", values["path"]);
        Assert.Equal("", values["empty"]);
        Assert.False(values.ContainsKey("fake"));
        Assert.False(values.ContainsKey("custom_fonts"));
    }

    [Fact]
    public void load_both_layouts_with_base_priority_and_only_english()
    {
        string root = Directory.CreateTempSubdirectory().FullName;
        try
        {
            string win = Path.Combine(root, "data.win");
            Assert.Null(localization_files.load_pizza_tower(win));
            string standard = Directory.CreateDirectory(Path.Combine(root, "lang")).FullName;
            File.WriteAllText(Path.Combine(standard, "english.txt"), "caption = \"Base\"");
            Assert.Equal("Base", localization_files.load_pizza_tower(win)["caption"]);
            string custom = Directory.CreateDirectory(Path.Combine(root, "data", "lang")).FullName;
            File.WriteAllText(Path.Combine(custom, "english.txt"), "caption = \"CU base\"");
            File.WriteAllText(Path.Combine(custom, "english-mod.txt"), "caption = \"Override\"\ncustom = \"Custom\"");
            File.WriteAllText(Path.Combine(custom, "english-extra.txt"), "extra = \"Extra\"");
            File.WriteAllText(Path.Combine(custom, "french.txt"), "foreign = \"French\"");
            var values = localization_files.load_pizza_tower(win);
            Assert.Equal("CU base", values["caption"]);
            Assert.Equal("Custom", values["custom"]);
            Assert.Equal("Extra", values["extra"]);
            Assert.False(values.ContainsKey("foreign"));
        }
        finally
        {
            Directory.Delete(root, true);
        }
    }

    [Fact]
    public void comments_are_rendered_and_stripped_without_touching_authored_comments()
    {
        var projection = new loc_comments();
        string lookup(string family, string key) => family == "lang_get_value" ?
            key == "caption" ? "Run! Pizza Tower!" : @"One\nTwo" : null;
        var aliases = new HashSet<string> { "lstr", "get_tip" };
        string source = """
            if REMIX
                global.caption = lang_get_value_newline("caption");
            x = lstr("caption");
            y = concat(lang_get_value("caption"), get_tip("multi"));
            // lstr("caption")
            z = @"lang_get_value(""caption"")";
            z = foo . lang_get_value("caption");
            z = lang_get_value_extra("caption");
            z = lstr(dynamic_key);
            z = lang_get_value("caption"); // authored
            """;
        string rendered = projection.Render(source, lookup, aliases);
        string normalized = rendered.Replace("\r\n", "\n");
        Assert.Contains("global.caption = lang_get_value_newline(\"caption\"); // Run! Pizza Tower!", normalized);
        Assert.Contains("x = lstr(\"caption\"); // Run! Pizza Tower!", normalized);
        Assert.Contains(@"// Run! Pizza Tower!; One\nTwo", normalized);
        Assert.Contains("z = foo . lang_get_value(\"caption\");\n", normalized);
        Assert.Contains("z = lang_get_value_extra(\"caption\");\n", normalized);
        Assert.Contains("z = lstr(dynamic_key);\n", normalized);
        Assert.Contains("// authored", normalized);
        string stripped = projection.Strip(rendered, lookup, aliases);
        Assert.DoesNotContain("Run! Pizza Tower!", stripped);
        Assert.DoesNotContain(@"One\nTwo", stripped);
        Assert.Contains("// authored", stripped);
        Assert.Contains("x = lstr(\"caption\");", stripped);
        Assert.Contains("z = @\"lang_get_value(\"\"caption\"\")\";", stripped);
        Assert.Equal(rendered, projection.Render(rendered, lookup, aliases));
    }

    [Fact]
    public void deltarune_comments_still_round_trip()
    {
        var projection = new loc_comments();
        string source = "a = scr_gettext(\"old\");\nb = scr_84_get_lang_string_chapter2(\"new\");";
        string lookup(string family, string key) => family == "scr_gettext" ? "Old" :
            family == "scr_84_get_lang_string" ? "New" : null;
        string rendered = projection.Render(source, lookup);
        Assert.Equal("a = scr_gettext(\"old\"); // Old\nb = scr_84_get_lang_string_chapter2(\"new\"); // New", rendered);
        Assert.Equal(source, projection.Strip(rendered, lookup));
    }

    [Fact]
    public void resolve_macro_chains_but_not_cycles_conflicts_or_expressions()
    {
        using var data = UndertaleData.CreateNew();
        var context = new GlobalDecompileContext(data);
        var first = new CompileContext("""
            #macro lstr lang_get_value_newline
            #macro tip lstr
            #macro a b
            #macro b a
            #macro complex (lang_get_value)
            #macro ambiguous lang_get_value
            """, CompileScriptKind.Script, null, context).scan_macros();
        var second = new CompileContext("#macro ambiguous something_else", CompileScriptKind.Script, null, context).scan_macros();
        var aliases = localization_files.find_aliases(new[] { first, second });
        Assert.Equal(new[] { "lstr", "tip" }, aliases.OrderBy(name => name, StringComparer.Ordinal));
    }

    [Fact]
    public void persisted_mewsrc_macro_and_external_file_changes_refresh_snapshot()
    {
        using var data = UndertaleData.CreateNew();
        data.SetGMS2Version(2022, 0, 0, 0);
        var definition = new UndertaleCode { Name = data.Strings.MakeString("gml_GlobalScript_localization_macros") };
        data.Code.Add(definition);
        var compiler = new CompileGroup(data);
        compiler.QueueCodeReplace(definition, "#macro lstr lang_get_value_newline");
        var compiled = compiler.Compile();
        Assert.True(compiled.Successful, compiled.PrintAllErrors(true));
        string root = Directory.CreateTempSubdirectory().FullName;
        try
        {
            string file = Path.Combine(Directory.CreateDirectory(Path.Combine(root, "lang")).FullName, "english.txt");
            File.WriteAllText(file, "caption = \"First\"");
            string win = Path.Combine(root, "data.win");
            var initial = localization_files.get(data, win);
            Assert.Contains("lstr", initial.Aliases);
            Assert.Equal("First", initial.lookup("caption"));
            File.WriteAllText(file, "caption = \"Second value\"");
            var updated = localization_files.get(data, win);
            Assert.Equal("Second value", updated.lookup("caption"));
            Assert.Equal("First", initial.lookup("caption"));
            compiler = new CompileGroup(data);
            compiler.QueueCodeReplace(definition, "#macro lstr other_function");
            compiled = compiler.Compile();
            Assert.True(compiled.Successful, compiled.PrintAllErrors(true));
            Assert.DoesNotContain("lstr", localization_files.get(data, win).Aliases);
        }
        finally
        {
            Directory.Delete(root, true);
        }
    }
}
