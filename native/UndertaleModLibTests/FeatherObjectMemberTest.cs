using UndertaleModLib.Compiler;
using UndertaleModTool;
using Xunit;

namespace UndertaleModLibTests;

public class FeatherObjectMemberTest
{
    [Fact]
    public void scope_parser_preserves_braced_and_single_statement_targets()
    {
        string source = "with (obj_a) { with (other) { here = 1; } there = 2; } with (obj_b) one = f(1, 2); outside = 0;";
        var scope = new GmlWithAutocompleteScope.ScopeIndex(source);
        Assert.Equal(new[] { "obj_a", "other" }, scope.targets_at(source.IndexOf("here", StringComparison.Ordinal)));
        Assert.True(scope.belongs_to_owner(source.IndexOf("here", StringComparison.Ordinal), "obj_owner"));
        Assert.False(scope.belongs_to_owner(source.IndexOf("there", StringComparison.Ordinal), "obj_owner"));
        Assert.Equal(new[] { "obj_b" }, scope.targets_at(source.IndexOf("one", StringComparison.Ordinal) + 1));
        Assert.Empty(scope.targets_at(source.IndexOf("outside", StringComparison.Ordinal)));
    }

    [Fact]
    public void member_collector_preserves_local_exclusion_and_method_presentation()
    {
        var members = new Dictionary<string, FeatherObjectMembers.ObjectMemberCandidate>(StringComparer.Ordinal);
        string source = "var local = 1; local = 2; self.local = 3; x = 5; value = 4; method = function(a, b = 2) { a = 0; }; with (obj_other) { foreign = 1; }";
        FeatherObjectMembers.collect_members(new BuiltinList(), source, "obj_owner", "Create", false, members);
        Assert.Equal(new[] { "local", "method", "value" }, members.Keys.Order());
        Assert.Equal("Member.Method", members["method"].Category);
        Assert.Equal("method(a, b = 2)\nDefined by obj_owner", members["method"].Signature);
        FeatherObjectMembers.collect_members(new BuiltinList(), "value = 7; inherited_member = 9;", "obj_parent", "Create", true, members);
        Assert.Equal("obj_owner", members["value"].Owner);
        Assert.Equal("inherited_member\nInherited from obj_parent", members["inherited_member"].Signature);
    }

    [Fact]
    public void member_collector_preserves_donor_single_statement_boundary()
    {
        var members = new Dictionary<string, FeatherObjectMembers.ObjectMemberCandidate>(StringComparer.Ordinal);
        string source = "outside = 0; with (obj_a) { inside = 1; with (obj_b) nested = 2; here = 3; } with (obj_b) different = 4;";
        FeatherObjectMembers.collect_members(new BuiltinList(), source, "obj_owner", "current event (unsaved)", false, members, source.IndexOf("here", StringComparison.Ordinal));
        Assert.Equal(new[] { "here", "inside", "nested" }, members.Keys.Order());
        Assert.Empty(new GmlWithAutocompleteScope.ScopeIndex(source).targets_at(source.IndexOf("outside", StringComparison.Ordinal)));
    }
}
