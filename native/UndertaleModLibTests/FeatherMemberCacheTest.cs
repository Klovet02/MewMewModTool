using UndertaleModLib;
using UndertaleModLib.Compiler;
using UndertaleModLib.Models;
using UndertaleModTool;
using Xunit;

namespace UndertaleModLibTests;

public class FeatherMemberCacheTest
{
    [Fact]
    public async Task cancelled_member_collection_never_caches_partial_definitions()
    {
        using var data = UndertaleData.CreateNew();
        var obj = new UndertaleGameObject { Name = data.Strings.MakeString("obj_cancel") };
        data.GameObjects.Add(obj);
        obj.EventHandlerFor(EventType.Create, 0u, data);
        obj.EventHandlerFor(EventType.Step, 0u, data);
        var cache = new FeatherResourceCache();
        int loads = 0;
        int checks = 0;
        string decompile(UndertaleData _, UndertaleCode __)
        {
            loads++;
            return "member_" + loads + " = 1;";
        }
        var cancelled = await cache.Members.get_members_async(cache, data, "obj_cancel", decompile, (_, _, _) => "Event",
            () => Task.FromResult(++checks == 1));
        Assert.Null(cancelled);
        Assert.Equal(1, loads);
        var complete = await cache.Members.get_members_async(cache, data, "obj_cancel", decompile, (_, _, _) => "Event",
            () => Task.FromResult(true));
        Assert.Equal(3, loads);
        Assert.DoesNotContain(complete, x => x.Name == "member_1");
        Assert.Contains(complete, x => x.Name == "member_2");
        Assert.Contains(complete, x => x.Name == "member_3");
        Assert.Same(complete, cache.Members.get_members(cache, data, "obj_cancel", decompile, (_, _, _) => "Event"));
        cache.init(null);
    }

    [Fact]
    public void members_follow_donor_inheritance_and_builtin_precedence()
    {
        using var data = UndertaleData.CreateNew();
        var parent = new UndertaleGameObject { Name = data.Strings.MakeString("obj_parent") };
        var child = new UndertaleGameObject { Name = data.Strings.MakeString("obj_child"), ParentId = parent };
        data.GameObjects.Add(parent);
        data.GameObjects.Add(child);
        var parentCode = parent.EventHandlerFor(EventType.Create, 0u, data);
        var childCode = child.EventHandlerFor(EventType.Create, 0u, data);
        var cache = new FeatherResourceCache();
        int loads = 0;
        string decompile(UndertaleData _, UndertaleCode code)
        {
            loads++;
            return code == parentCode ? "common = 1; inherited_member = 2;" : "common = 3; member_method = function(a) {}; X = 4;";
        }
        var members = cache.Members.get_members(cache, data, "obj_child", decompile, (_, _, _) => "Create");
        Assert.Equal(2, loads);
        Assert.Equal("obj_child", members.Single(m => m.Name == "common").Owner);
        Assert.Equal("inherited_member\nInherited from obj_parent", members.Single(m => m.Name == "inherited_member").Signature);
        Assert.Equal("member_method", members.First().Name);
        Assert.Equal("Member.Builtin", members.Single(m => m.Name == "x").Category);
        Assert.DoesNotContain(members, m => m.Name == "X");
        Assert.Same(members, cache.Members.get_members(cache, data, "obj_child", decompile, (_, _, _) => "Create"));
        Assert.Equal(2, loads);
        cache.init(null);
    }

    [Fact]
    public void successful_compile_invalidates_members_but_failed_compile_does_not()
    {
        using var data = UndertaleData.CreateNew();
        data.SetGMS2Version(2022, 0, 0, 0);
        var obj = new UndertaleGameObject { Name = data.Strings.MakeString("obj_cache") };
        data.GameObjects.Add(obj);
        var code = obj.EventHandlerFor(EventType.Create, 0u, data);
        var cache = new FeatherResourceCache();
        string source = "old_member = 1;";
        var first = cache.Members.get_members(cache, data, "obj_cache", (_, _) => source, (_, _, _) => "Create");
        long revision = data.compilation_revision;
        var group = new CompileGroup(data);
        group.QueueCodeReplace(code, "new_member = 2;");
        Assert.True(group.Compile().Successful);
        Assert.Equal(revision + 1, data.compilation_revision);
        Assert.Equal(data.compilation_revision, data.compilation_changes[code]);
        source = "new_member = 2;";
        var second = cache.Members.get_members(cache, data, "obj_cache", (_, _) => source, (_, _, _) => "Create");
        Assert.NotSame(first, second);
        Assert.Contains(second, m => m.Name == "new_member");
        Assert.DoesNotContain(second, m => m.Name == "old_member");
        revision = data.compilation_revision;
        group = new CompileGroup(data);
        group.QueueCodeReplace(code, "var = ;");
        Assert.False(group.Compile().Successful);
        Assert.Equal(revision, data.compilation_revision);
        Assert.Equal(revision, data.compilation_changes[code]);
        cache.init(null);
    }
}
