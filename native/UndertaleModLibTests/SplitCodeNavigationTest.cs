using UndertaleModLib;
using UndertaleModLib.Models;
using UndertaleModTool;
using Xunit;

namespace UndertaleModLibTests;

public class SplitCodeNavigationTest
{
    [Fact]
    public void definition_preview_preserves_child_and_prefers_create_event()
    {
        using var data = UndertaleData.CreateNew();
        var obj = new UndertaleGameObject { Name = data.Strings.MakeString("obj_sample") };
        data.GameObjects.Add(obj);
        obj.EventHandlerFor(EventType.Step, 0u, data);
        var create = obj.EventHandlerFor(EventType.Create, 0u, data);
        var root = new UndertaleCode { Name = data.Strings.MakeString("gml_GlobalScript_root") };
        var child = new UndertaleCode { Name = data.Strings.MakeString("gml_Script_child"), ParentEntry = root };
        data.Code.Add(root);
        data.Code.Add(child);
        var script = new UndertaleScript { Name = data.Strings.MakeString("child"), Code = child };
        Assert.Same(create, SplitCodeNavigation.preview_code(data, obj));
        Assert.Same(child, SplitCodeNavigation.preview_code(data, script));
        Assert.Same(child, SplitCodeNavigation.preview_code(data, new UndertaleFunction { Name = data.Strings.MakeString("child") }));
        Assert.Null(SplitCodeNavigation.preview_code(data, new UndertaleSprite { Name = data.Strings.MakeString("child") }));
    }

    [Fact]
    public void function_family_keeps_child_order_and_item_info_order()
    {
        using var data = UndertaleData.CreateNew();
        var root = new UndertaleCode { Name = data.Strings.MakeString("gml_GlobalScript_root") };
        var child = new UndertaleCode { Name = data.Strings.MakeString("gml_Script_child"), ParentEntry = root, Offset = 12 };
        root.ChildEntries.Add(child);
        var family = SplitCodeNavigation.function_family(data, root);
        Assert.Equal(new[] { "root", "child" }, family.Select(entry => entry.Name));
        Assert.Equal("child", SplitCodeNavigation.child_declaration("function child() {}", child).Name);
        foreach (string name in new[] { "scr_iteminfo", "scr_armorinfo" })
        {
            var code = new UndertaleCode { Name = data.Strings.MakeString("gml_Script_" + name) };
            data.Scripts.Add(new UndertaleScript { Name = data.Strings.MakeString(name), Code = code });
        }
        Assert.Equal(new[] { "scr_armorinfo", "scr_iteminfo" }, SplitCodeNavigation.function_family(data, data.Scripts[0].Code).Select(entry => entry.Name));
    }

    [Fact]
    public void split_identity_normalizes_child_code_and_compares_names_ordinally()
    {
        var root = new UndertaleCode { Name = new UndertaleString("gml_Script_root") };
        var child = new UndertaleCode { Name = new UndertaleString("gml_Script_child"), ParentEntry = root };
        Assert.True(SplitCodeNavigation.same_resource(root, child));
        Assert.Same(root, SplitCodeNavigation.code_for(child));
        Assert.True(SplitCodeNavigation.same_resource(root, new UndertaleCode { Name = new UndertaleString("gml_Script_root") }));
        Assert.False(SplitCodeNavigation.same_resource(root, new UndertaleCode { Name = new UndertaleString("GML_Script_root") }));
        Assert.False(SplitCodeNavigation.same_resource(root, null));
    }
}
