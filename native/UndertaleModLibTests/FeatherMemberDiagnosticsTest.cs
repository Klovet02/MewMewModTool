using UndertaleModLib;
using UndertaleModLib.Compiler;
using UndertaleModLib.Models;
using UndertaleModTool;
using Xunit;

namespace UndertaleModLibTests;

public class FeatherMemberDiagnosticsTest
{
    [Fact]
    public void unknown_member_check_preserves_inferred_targets_and_live_definitions()
    {
        using var data = UndertaleData.CreateNew();
        var owner = new UndertaleGameObject { Name = data.Strings.MakeString("obj_owner") };
        var other = new UndertaleGameObject { Name = data.Strings.MakeString("obj_target") };
        data.GameObjects.Add(owner);
        data.GameObjects.Add(other);
        other.EventHandlerFor(EventType.Create, 0u, data);
        var cache = new FeatherResourceCache();
        string source = "fresh = 1; v = i_cr(0,0,obj_target); v.known = 1; v.missing = 2; self.fresh = 3; other.unknown = 4;";
        string codeName = "gml_Object_obj_owner_Step_0";
        var inference = new FeatherInstanceInference().get_instance_inference(cache, data, codeName, source, (_, _) => null);
        var warnings = new List<(string Message, int Offset)>();
        FeatherMemberDiagnostics.unknown_members(source, NativeIdentifierScope.strip_strings_and_comments(source), codeName, data, cache, inference,
            name => cache.Members.get_members(cache, data, name, (_, _) => "known = 0;", (_, _, _) => "Create"),
            (message, offset) => warnings.Add((message, offset)));
        var warning = Assert.Single(warnings);
        Assert.Equal("'missing' is not a known member of obj_target.", warning.Message);
        Assert.Equal(source.IndexOf("missing", StringComparison.Ordinal), warning.Offset);
        cache.init(null);
    }

    [Fact]
    public void shadowing_detects_locals_and_parameters_from_inherited_members()
    {
        using var data = UndertaleData.CreateNew();
        var parent = new UndertaleGameObject { Name = data.Strings.MakeString("obj_parent") };
        var child = new UndertaleGameObject { Name = data.Strings.MakeString("obj_child"), ParentId = parent };
        data.GameObjects.Add(parent);
        data.GameObjects.Add(child);
        parent.EventHandlerFor(EventType.Create, 0u, data);
        var cache = new FeatherResourceCache();
        string source = "var field = 0; function sample(parameter, unrelated) {}";
        var locals = NativeIdentifierScope.collect_gml_declarations(source).Where(x => x.Kind == "local").ToList();
        var warnings = new List<(string Message, int Offset)>();
        FeatherMemberDiagnostics.shadowing(source, NativeIdentifierScope.strip_strings_and_comments(source), "gml_Object_obj_child_Step_0", data, cache, locals,
            name => cache.Members.get_members(cache, data, name, (_, _) => "field = 1; parameter = 2;", (_, _, _) => "Create"),
            (message, offset) => warnings.Add((message, offset)));
        Assert.Equal(new[] { "Local 'field' shadows an instance member with the same name.", "Parameter 'parameter' shadows an instance member with the same name." }, warnings.Select(x => x.Message));
        cache.init(null);
    }
}
