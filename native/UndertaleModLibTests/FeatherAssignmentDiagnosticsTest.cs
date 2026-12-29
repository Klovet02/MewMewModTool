using UndertaleModLib;
using UndertaleModLib.Compiler;
using UndertaleModLib.Models;
using UndertaleModTool;
using Xunit;

namespace UndertaleModLibTests;

public class FeatherAssignmentDiagnosticsTest
{
    [Fact]
    public void type_conflicts_preserve_donor_types_and_second_assignment_offset()
    {
        string source = "var sample = 1; sample = true; sample = noone;";
        var locals = NativeIdentifierScope.collect_gml_declarations(source).Where(x => x.Kind == "local").ToList();
        var warnings = new List<(string Message, int Offset)>();
        FeatherAssignmentDiagnostics.type_conflicts(source, NativeIdentifierScope.strip_strings_and_comments(source), locals,
            (message, offset) => warnings.Add((message, offset)));
        var warning = Assert.Single(warnings);
        Assert.Equal("Local 'sample' is assigned incompatible concrete value types: number, boolean.", warning.Message);
        Assert.Equal(source.IndexOf("sample = true", StringComparison.Ordinal), warning.Offset);
    }

    [Fact]
    public void noone_access_warns_until_instance_is_recreated()
    {
        using var data = UndertaleData.CreateNew();
        data.GameObjects.Add(new UndertaleGameObject { Name = data.Strings.MakeString("obj_sample") });
        var cache = new FeatherResourceCache();
        string source = "v = i_cr(0, 0, obj_sample); v = noone; v.x = 1; v = instance_create(0, 0, obj_sample); v.x = 2;";
        var inference = new FeatherInstanceInference().get_instance_inference(cache, data, "gml_Script_sample", source, (_, _) => null);
        var warnings = new List<(string Message, int Offset)>();
        FeatherAssignmentDiagnostics.invalid_instances(source, NativeIdentifierScope.strip_strings_and_comments(source), inference,
            (message, offset) => warnings.Add((message, offset)));
        var warning = Assert.Single(warnings);
        Assert.Equal("'v' may still be noone when this member is accessed.", warning.Message);
        Assert.Equal(source.IndexOf("v.x = 1", StringComparison.Ordinal), warning.Offset);
        cache.init(null);
    }
}
