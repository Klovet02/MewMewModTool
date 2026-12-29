using UndertaleModLib;
using UndertaleModLib.Models;
using UndertaleModTool;
using Xunit;

namespace UndertaleModLibTests;

public class FeatherMemberCompletionTest
{
    [Fact]
    public void unqualified_completion_only_includes_variables_outside_with()
    {
        var candidates = new List<FeatherMemberCompletion.AutocompleteCandidate>
        {
            new() { Name = "field", Category = "Member.Variable" },
            new() { Name = "method", Category = "Member.Method" },
            new() { Name = "x", Category = "Member.Builtin" }
        };
        Assert.Equal("field", Assert.Single(FeatherMemberCompletion.scoped_candidates_for(candidates, false)).Name);
        Assert.Equal(3, FeatherMemberCompletion.scoped_candidates_for(candidates, true).Count);
    }

    [Fact]
    public void enum_completion_preserves_exact_matches_and_member_label()
    {
        var ranking = new FeatherCompletionRanking();
        var candidates = FeatherMemberCompletion.enum_candidates(new[] { "Ready", "Read", "Other" }, "Status", "Read", ranking);
        Assert.Equal(new[] { "Read", "Ready" }, candidates.Select(x => x.Name));
        Assert.All(candidates, x => { Assert.Equal("Enum.Member", x.Category); Assert.Equal("Status", x.Detail); });
    }

    [Fact]
    public void member_targets_preserve_nested_with_and_inferred_object_rules()
    {
        using var data = UndertaleData.CreateNew();
        foreach (string name in new[] { "obj_owner", "obj_a", "obj_b" })
            data.GameObjects.Add(new UndertaleGameObject { Name = data.Strings.MakeString(name) });
        var cache = new FeatherResourceCache();
        var state = new FeatherInstanceInference();
        string codeName = "gml_Object_obj_owner_Step_0";
        string source = "v = i_cr(0,0,obj_a); with (v) { with (other) { self.mem";
        var inference = state.get_instance_inference(cache, data, codeName, source, (_, _) => null);
        Assert.True(FeatherMemberCompletion.get_ctx(source, source.Length, out string expression, out string prefix));
        Assert.Equal("self", expression);
        Assert.Equal("mem", prefix);
        Assert.Equal(new[] { "obj_owner" }, FeatherMemberCompletion.find_objects(cache, data, codeName, source, source.Length, expression, inference));
        Assert.Equal(new[] { "obj_a" }, FeatherMemberCompletion.find_objects(cache, data, codeName, source, source.Length, "v", inference));
        Assert.Equal(new[] { "obj_b" }, FeatherMemberCompletion.find_objects(cache, data, codeName, source, source.Length, "obj_b", inference));
        Assert.False(FeatherMemberCompletion.get_ctx("1.25", 4, out _, out _));
        cache.init(null);
    }

    [Fact]
    public void unsaved_member_overlay_never_mutates_cached_base_and_only_overlays_owner()
    {
        using var data = UndertaleData.CreateNew();
        var obj = new UndertaleGameObject { Name = data.Strings.MakeString("obj_owner") };
        data.GameObjects.Add(obj);
        obj.EventHandlerFor(EventType.Create, 0u, data);
        var cache = new FeatherResourceCache();
        string decompile(UndertaleData _, UndertaleCode __) => "member = 1;";
        var candidates = FeatherMemberCompletion.make_candidates(cache, data, new[] { "obj_owner" }, "obj_owner",
            "member = function(a) {}; fresh = 1;", decompile, (_, _, _) => "Create");
        Assert.Equal("Member.Method", candidates.Single(x => x.Name == "member").Category);
        Assert.Contains(candidates, x => x.Name == "fresh");
        var cached = cache.Members.get_members(cache, data, "obj_owner", decompile, (_, _, _) => "Create");
        Assert.Equal("Member.Variable", cached.Single(x => x.Name == "member").Category);
        Assert.DoesNotContain(cached, x => x.Name == "fresh");
        var other = FeatherMemberCompletion.make_candidates(cache, data, new[] { "obj_owner" }, "obj_other",
            "fresh = 1;", decompile, (_, _, _) => "Create");
        Assert.DoesNotContain(other, x => x.Name == "fresh");
        cache.init(null);
    }

    [Theory]
    [InlineData("gml_GlobalScript_probe", "probe")]
    [InlineData("gml_Script_probe", "probe")]
    [InlineData("gml_Object_obj_probe_Create_0", null)]
    [InlineData("gml_RoomCC_room_probe_0", null)]
    public void script_names_only_use_script_roots(string name, string? expected)
    {
        var root = new UndertaleCode { Name = new UndertaleString(name) };
        var child = new UndertaleCode { Name = new UndertaleString("gml_Script_child"), ParentEntry = root };
        Assert.Equal(expected, FeatherMemberCompletion.script_name(root));
        Assert.Equal(expected, FeatherMemberCompletion.script_name(child));
    }

    [Fact]
    public void script_completion_collects_live_instance_variables_without_other_scope_leaks()
    {
        using var data = UndertaleData.CreateNew();
        const string source = """
            #macro SOME_MACRO 3
            enum Thing { enum_value = 1 }
            function first(parameter = 0)
            {
                var local = 1;
                local += 2;
                parameter = 3;
                static shared_static = 0;
                shared_static++;
                global . global_value = 4;
                globalvar legacy_global;
                legacy_global = 1;
                self.explicit_field = 5;
                instance_field = 7;
                with (obj_foreign) foreign_field = 2;
                // comment_field = 12;
                var text = "string_field = 1";
                var shared_name = 3;
            }
            function second()
            {
                shared_name = 4;
                instance_field++;
                fresh_field = 2;
            }
            """;
        var candidates = FeatherMemberCompletion.script_candidates(data, "scr_probe", source);
        Assert.Equal(new[] { "explicit_field", "fresh_field", "instance_field", "shared_name" },
            candidates.Select(x => x.Name).Order());
        Assert.All(candidates, x =>
        {
            Assert.Equal("Member.Variable", x.Category);
            Assert.Contains("Defined by scr_probe", x.Detail);
        });
        Assert.Equal("fresh_field", Assert.Single(FeatherMemberCompletion.filter(candidates, "fre", new FeatherCompletionRanking())).Name);
        Assert.Empty(FeatherMemberCompletion.script_candidates(data, null, source));
        Assert.Empty(FeatherMemberCompletion.script_candidates(data, "scr_other", ""));
    }

    [Fact]
    public void completion_order_and_exact_match_exclusion_preserve_donor_ranking()
    {
        var ranking = new FeatherCompletionRanking();
        var candidates = new List<FeatherMemberCompletion.AutocompleteCandidate>
        {
            new() { Name = "mem", Category = "Member.Method" },
            new() { Name = "member", Category = "Member.Variable" },
            new() { Name = "member_method", Category = "Member.Method" },
            new() { Name = "MEM_builtin", Category = "Member.Builtin" },
        };
        Assert.Equal(new[] { "member_method", "member", "MEM_builtin" }, FeatherMemberCompletion.filter(candidates, "mem", ranking).Select(x => x.Name));
        ranking.remember("member", "Member.Variable");
        Assert.Equal("member", FeatherMemberCompletion.filter(candidates, "mem", ranking).First().Name);
        Assert.Equal(96, FeatherMemberCompletion.filter(Enumerable.Range(0, 120).Select(i => new FeatherMemberCompletion.AutocompleteCandidate { Name = "mem" + i, Category = "Member.Variable" }), "mem", ranking).Count);
    }
}
