using UndertaleModLib;
using UndertaleModLib.Models;
using UndertaleModLib.Compiler;
using UndertaleModTool;
using Xunit;

namespace UndertaleModLibTests;

public class FeatherIdentifierTest
{
    [Fact]
    public void resource_cache_preserves_donor_order_and_ids()
    {
        using var data = UndertaleData.CreateNew();
        var first = new UndertaleGameObject { Name = new UndertaleString("shared") };
        var last = new UndertaleGameObject { Name = new UndertaleString("shared") };
        var sprite = new UndertaleSprite { Name = new UndertaleString("shared") };
        data.GameObjects.Add(first);
        data.GameObjects.Add(last);
        data.Sprites.Add(sprite);
        var cache = new FeatherResourceCache();
        cache.init(data);
        Assert.Same(sprite, cache.ResourceObjectCache["shared"]);
        Assert.Equal("Asset.GMSprite", cache.ResourceTypeCache["shared"]);
        Assert.Equal(0, cache.ResourceIdCache["shared"]);
        Assert.False(cache.ResourceObjectCache.ContainsKey("Shared"));
        data.Sprites.Remove(sprite);
        cache.init(data);
        Assert.Same(last, cache.ResourceObjectCache["shared"]);
        Assert.Equal("Asset.GMObject", cache.ResourceTypeCache["shared"]);
        Assert.Equal(1, cache.ResourceIdCache["shared"]);
        data.GameObjects.Remove(first);
        cache.init(data);
        Assert.Equal(0, cache.ResourceIdCache["shared"]);
        cache.init(null);
    }

    [Fact]
    public void resource_cache_tracks_name_replacement_and_string_edits()
    {
        using var data = UndertaleData.CreateNew();
        var sprite = new UndertaleSprite { Name = new UndertaleString("original") };
        data.Sprites.Add(sprite);
        var cache = new FeatherResourceCache();
        cache.init(data);
        UndertaleString original = sprite.Name;
        original.Content = "edited";
        cache.init(data);
        Assert.False(cache.ResourceObjectCache.ContainsKey("original"));
        Assert.Same(sprite, cache.ResourceObjectCache["edited"]);
        sprite.Name = new UndertaleString("replacement");
        cache.init(data);
        Assert.False(cache.ResourceObjectCache.ContainsKey("edited"));
        Assert.Same(sprite, cache.ResourceObjectCache["replacement"]);
        int changes = 0;
        cache.Invalidated += _ => changes++;
        original.Content = "detached";
        Assert.Equal(0, changes);
        sprite.Name.Content = "again";
        Assert.Equal(1, changes);
        cache.init(data);
        Assert.False(cache.ResourceObjectCache.ContainsKey("replacement"));
        Assert.Same(sprite, cache.ResourceObjectCache["again"]);
        cache.init(null);
    }

    [Fact]
    public void resource_cache_unsubscribes_on_data_switch_and_watches_code_collections()
    {
        using var first = UndertaleData.CreateNew();
        using var second = UndertaleData.CreateNew();
        var cache = new FeatherResourceCache();
        cache.init(first);
        int changes = 0;
        cache.Invalidated += _ => changes++;
        first.Code.Add(new UndertaleCode { Name = new UndertaleString("gml_Script_example") });
        Assert.Equal(1, changes);
        cache.init(second);
        first.GameObjects.Add(new UndertaleGameObject { Name = new UndertaleString("old") });
        Assert.Equal(1, changes);
        second.GameObjects.Add(new UndertaleGameObject { Name = new UndertaleString("new") });
        Assert.Equal(2, changes);
        cache.init(second);
        Assert.False(cache.ResourceObjectCache.ContainsKey("old"));
        Assert.True(cache.ResourceObjectCache.ContainsKey("new"));
        cache.init(null);
        second.GameObjects.Clear();
        Assert.Equal(2, changes);
        Assert.Empty(cache.ResourceObjectCache);
    }

    [Fact]
    public void instance_inference_merges_lifecycle_and_current_source()
    {
        using var data = UndertaleData.CreateNew();
        foreach (string name in new[] { "obj_parent", "obj_parent_child", "obj_a", "obj_b" })
            data.GameObjects.Add(new UndertaleGameObject { Name = new UndertaleString(name) });
        var precreate = new UndertaleCode { Name = new UndertaleString("gml_Object_obj_parent_child_PreCreate_0") };
        var create = new UndertaleCode { Name = new UndertaleString("gml_Object_obj_parent_child_Create_0") };
        data.Code.Add(precreate);
        data.Code.Add(create);
        var cache = new FeatherResourceCache();
        var state = new FeatherInstanceInference();
        string createSource = "v = instance_create_depth(x, y, 0, obj_b);";
        string? decompile(UndertaleData _, UndertaleCode code) => code == precreate ? "v = i_cr(0, 0, obj_a);" : createSource;
        string codeName = "gml_Object_obj_parent_child_Step_0";
        string source = "var p = instance_create_layer(choose(1, 2), 0, \"Instances\", obj_a); v = instance_create(0, 0, obj_a); // fake = i_cr(0,0,obj_b);";
        Assert.Equal("obj_parent_child", cache.find_owner(data, codeName));
        var result = state.get_instance_inference(cache, data, codeName, source, decompile);
        Assert.Equal(new[] { "obj_a", "obj_b" }, result["v"].Objects.Order());
        Assert.Equal(new[] { "Create", "PreCreate", "Step" }, result["v"].Sources.Order());
        Assert.Equal("obj_a", Assert.Single(result["p"].Objects));
        Assert.False(result.ContainsKey("fake"));
        Assert.Same(result, state.get_instance_inference(cache, data, codeName, source, decompile));
        createSource = "v = i_cr(0,0,obj_a);";
        var updated = state.get_instance_inference(cache, data, codeName, source, decompile);
        Assert.Equal("obj_a", Assert.Single(updated["v"].Objects));
        Assert.Contains("p", FeatherInstanceInference.collect_local_names(source));
        Assert.DoesNotContain("v", FeatherInstanceInference.collect_local_names(source));
        cache.init(null);
    }

    [Fact]
    public void other_resolution_preserves_donor_braced_scope_and_collision_rules()
    {
        using var data = UndertaleData.CreateNew();
        foreach (string name in new[] { "obj_owner", "obj_a", "obj_b", "obj_b_child" })
            data.GameObjects.Add(new UndertaleGameObject { Name = new UndertaleString(name) });
        var cache = new FeatherResourceCache();
        var state = new FeatherInstanceInference();
        string codeName = "gml_Object_obj_owner_Step_0";
        string source = "v = i_cr(0,0,obj_a); with (v) { with (obj_b) { other.x = 0; } other.y = 0; } with (obj_b) other.x = 0;";
        var inference = state.get_instance_inference(cache, data, codeName, source, (_, _) => null);
        Assert.True(FeatherInstanceInference.find_other_obj(cache, data, codeName, source, inference, source.IndexOf("other.x", StringComparison.Ordinal), out string nested));
        Assert.Equal("obj_a", nested);
        Assert.True(FeatherInstanceInference.find_other_obj(cache, data, codeName, source, inference, source.IndexOf("other.y", StringComparison.Ordinal), out string outer));
        Assert.Equal("obj_owner", outer);
        Assert.False(FeatherInstanceInference.find_other_obj(cache, data, codeName, source, inference, source.LastIndexOf("other.x", StringComparison.Ordinal), out _));
        Assert.True(FeatherInstanceInference.find_other_obj(cache, data, "gml_Object_obj_owner_Collision_obj_b_child_0", "other.x", inference, 0, out string collision));
        Assert.Equal("obj_b_child", collision);
        cache.init(null);
    }

    [Fact]
    public void inference_owner_cache_invalidates_after_object_rename()
    {
        using var data = UndertaleData.CreateNew();
        var parent = new UndertaleGameObject { Name = new UndertaleString("obj_parent") };
        var child = new UndertaleGameObject { Name = new UndertaleString("obj_parent_child") };
        data.GameObjects.Add(parent);
        data.GameObjects.Add(child);
        var cache = new FeatherResourceCache();
        string codeName = "gml_Object_obj_parent_child_Step_0";
        Assert.Equal("obj_parent_child", cache.find_owner(data, codeName));
        child.Name.Content = "obj_renamed";
        Assert.Equal("obj_parent", cache.find_owner(data, codeName));
        cache.init(null);
    }

    [Fact]
    public void project_jsdoc_preserves_parameters_and_returns()
    {
        string source = "/** Example.\n * @param {real} count Number of items.\n * @returns {bool} Whether successful.\n */\nfunction example(count) {}";
        Assert.True(FeatherFunctionDocs.parse_project_jsdoc(source, NativeIdentifierScope.strip_strings_and_comments(source), "example", out string type, out string description, out bool declared));
        Assert.True(declared);
        Assert.Equal("Bool", type);
        Assert.Equal("Example.\nParameters:\ncount : Real - Number of items.\nReturns: Whether successful.", description);
    }

    [Fact]
    public void undocumented_declaration_does_not_inherit_unrelated_jsdoc()
    {
        string source = "/// Unrelated\nvar x = 0;\nfunction example() {}";
        Assert.False(FeatherFunctionDocs.parse_project_jsdoc(source, NativeIdentifierScope.strip_strings_and_comments(source), "example", out _, out _, out bool declared));
        Assert.True(declared);
    }

    [Theory]
    [InlineData("irandom(2 * 5)", "irandom", "Picking through 0 and 10")]
    [InlineData("irandomx(5)", "irandomx", "Picking through 0 and 4")]
    [InlineData("irandom_range(-2, max(3, 4))", "irandom_range", "Picking through -2 and 4")]
    [InlineData("randint_range(first, max_value + 1)", "randint_range", "Picking through first and (max_value + 1) - 1")]
    [InlineData("irandom(choose(1, 2))", "irandom", "Picking through 0 and choose(1, 2)")]
    public void random_range_uses_donor_expression_rules(string source, string identifier, string expected)
    {
        Assert.True(FeatherRandomRange.get_range(source, identifier, 0, out string range));
        Assert.Equal(expected, range);
    }

    [Theory]
    [InlineData("irandom(1, 2)")]
    [InlineData("irandom(")]
    [InlineData("irandom()")]
    public void random_range_rejects_invalid_arguments(string source)
    {
        Assert.False(FeatherRandomRange.get_range(source, "irandom", 0, out _));
    }
}
