using UndertaleModLib;
using UndertaleModLib.Compiler;
using UndertaleModTool;
using Xunit;

namespace UndertaleModLibTests;

public class FeatherEmbeddedDeclarationsTest
{
    [Fact]
    public void embedded_member_coloring_respects_local_enum_definition()
    {
        var embedded = FeatherEmbeddedDeclarations.make(new[]
        {
            Mewsrc.EncodeEmbeddedSourceRecord("other", "sig", "enum Shared { Remote } enum Project { Value }")
        });
        string source = "enum Shared { Local } var a = Shared.Remote; var b = Project.Value; var c = Shared.Local;";
        var snapshot = GmlSourceSymbols.analyze(source);
        Assert.False(GmlSourceSymbols.is_enum_member(snapshot, source.IndexOf("Remote", StringComparison.Ordinal), "Remote", embedded.Members));
        Assert.True(GmlSourceSymbols.is_enum_member(snapshot, source.IndexOf("Value", StringComparison.Ordinal), "Value", embedded.Members));
        Assert.True(GmlSourceSymbols.is_enum_member(snapshot, source.LastIndexOf("Local", StringComparison.Ordinal), "Local", embedded.Members));
    }

    [Fact]
    public void canonical_declarations_merge_identical_enums_and_reject_ambiguous_ones()
    {
        string first = Mewsrc.EncodeEmbeddedSourceRecord("first", "sig", "enum Shared { A, B } enum Conflict { X }\n#macro FIRST 1");
        string second = Mewsrc.EncodeEmbeddedSourceRecord("second", "sig", "enum Shared { B, A } enum Conflict { Y }\n#macro SECOND 2");
        string legacy = Mewsrc.EncodeEmbeddedSourceRecord("legacy", "sig", "enum Legacy { A }", 1);
        var index = FeatherEmbeddedDeclarations.make(new[] { first, second, legacy, "mewsrc:2:invalid" });
        Assert.Equal(new[] { "A", "B" }, index.Members["Shared"].Order());
        Assert.False(index.Members.ContainsKey("Conflict"));
        Assert.False(index.Members.ContainsKey("Legacy"));
        Assert.Equal(new[] { "FIRST", "SECOND" }, index.Macros.Order());
    }

    [Fact]
    public void later_record_without_declarations_removes_previous_per_code_symbols()
    {
        string first = Mewsrc.EncodeEmbeddedSourceRecord("same", "sig", "enum Previous { A }\n#macro OLD 1");
        string next = Mewsrc.EncodeEmbeddedSourceRecord("same", "sig", "x = 1;");
        var index = FeatherEmbeddedDeclarations.make(new[] { first, next });
        Assert.Empty(index.Members);
        Assert.Empty(index.Macros);
    }

    [Fact]
    public void hover_reads_global_macros_and_follows_aliases()
    {
        var index = FeatherEmbeddedDeclarations.make(new[]
        {
            Mewsrc.EncodeEmbeddedSourceRecord("first", "sig", "#macro REMIX global.gameplay\n#macro A B"),
            Mewsrc.EncodeEmbeddedSourceRecord("second", "sig", "#macro B 26\n#macro REMIX global.gameplay")
        });
        Assert.Equal("global.gameplay", FeatherEmbeddedDeclarations.get_macro(index, "consumer", "if REMIX {}", "REMIX").Source);
        var alias = FeatherEmbeddedDeclarations.get_macro(index, "consumer", "x = A;", "A");
        Assert.Equal("B", alias.Source);
        Assert.Equal("26", alias.Expansion);
    }

    [Fact]
    public void hover_ignores_comments_strings_conflicts_and_replaced_declarations()
    {
        var index = FeatherEmbeddedDeclarations.make(new[]
        {
            Mewsrc.EncodeEmbeddedSourceRecord("first", "sig", "#macro OLD 1\n#macro DUP 3"),
            Mewsrc.EncodeEmbeddedSourceRecord("second", "sig", "#macro DUP 4")
        });
        Assert.Null(FeatherEmbeddedDeclarations.get_macro(index, "first", "// #macro OLD 2\nx = OLD;", "OLD"));
        Assert.Null(FeatherEmbeddedDeclarations.get_macro(index, "other", "x = DUP;", "DUP"));
        var definition = FeatherEmbeddedDeclarations.get_macro(index, "first", "#macro OLD \"hello\" // comment", "OLD");
        Assert.Equal("\"hello\"", definition.Source);
        Assert.Null(FeatherEmbeddedDeclarations.get_macro(index, "first", "/*\n#macro FAKE 1\n*/", "FAKE"));
    }

    [Fact]
    public void hover_handles_multiline_definitions_and_alias_cycles()
    {
        string source = "#macro MULTI 1 + \\\r\n  2\n#macro X Y\n#macro Y X";
        Assert.Equal("1 +   2", FeatherEmbeddedDeclarations.get_macro(null, "local", source, "MULTI").Source);
        Assert.Null(FeatherEmbeddedDeclarations.get_macro(null, "local", source, "X").Expansion);
    }
}
