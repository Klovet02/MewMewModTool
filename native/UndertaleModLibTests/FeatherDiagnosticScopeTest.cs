using UndertaleModLib;
using UndertaleModLib.Models;
using UndertaleModTool;
using Xunit;

namespace UndertaleModLibTests;

public class FeatherDiagnosticScopeTest
{
    [Fact]
    public void scopes_preserve_current_object_events_and_project_root_entries()
    {
        using var data = UndertaleData.CreateNew();
        var obj = new UndertaleGameObject { Name = data.Strings.MakeString("obj_scope") };
        data.GameObjects.Add(obj);
        var create = obj.EventHandlerFor(EventType.Create, 0u, data);
        var step = obj.EventHandlerFor(EventType.Step, 0u, data);
        var script = new UndertaleCode { Name = data.Strings.MakeString("gml_GlobalScript_scope") };
        var child = new UndertaleCode { Name = data.Strings.MakeString("gml_Script_child"), ParentEntry = script };
        data.Code.Add(script);
        data.Code.Add(child);
        var cache = new FeatherResourceCache();
        Assert.Same(create, Assert.Single(FeatherDiagnosticScope.codes(data, cache, create, 0)));
        Assert.Equal(new[] { create, step }, FeatherDiagnosticScope.codes(data, cache, create, 1));
        Assert.Same(script, Assert.Single(FeatherDiagnosticScope.codes(data, cache, script, 1)));
        var project = FeatherDiagnosticScope.codes(data, cache, create, 2);
        Assert.Contains(create, project);
        Assert.Contains(step, project);
        Assert.Contains(script, project);
        Assert.DoesNotContain(child, project);
        cache.init(null);
    }
}
