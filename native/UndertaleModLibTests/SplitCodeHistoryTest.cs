using UndertaleModLib;
using UndertaleModLib.Models;
using UndertaleModTool;
using Xunit;

namespace UndertaleModLibTests;

public class SplitCodeHistoryTest
{
    [Fact]
    public void history_skips_primary_and_removed_entries_and_truncates_forward_branch()
    {
        using var data = UndertaleData.CreateNew();
        var codes = Enumerable.Range(0, 5).Select(i => new UndertaleCode { Name = data.Strings.MakeString("code_" + i) }).ToArray();
        foreach (var code in codes)
            data.Code.Add(code);
        var history = new SplitHistory<UndertaleCode>();
        foreach (var code in codes.Take(4))
            Assert.True(history.record(data, code));
        data.Code.Remove(codes[2]);
        Assert.Equal(1, history.target(data, null, codes[3], false));
        Assert.Equal(0, history.target(data, codes[1], codes[3], false));
        Assert.True(history.record(data, codes[0], 0));
        Assert.Equal(3, history.target(data, codes[1], codes[0], true));
        Assert.True(history.record(data, codes[4]));
        Assert.Null(history.at(2));
        Assert.Equal(-1, history.target(data, null, codes[4], true));
    }

    [Fact]
    public void secondary_tabs_reselect_existing_entries_and_keep_independent_state()
    {
        using var data = UndertaleData.CreateNew();
        var codes = Enumerable.Range(0, 3).Select(i => new UndertaleCode { Name = data.Strings.MakeString("tab_" + i) }).ToArray();
        foreach (var code in codes)
            data.Code.Add(code);
        var tabs = new SplitTabs<UndertaleCode, string>();
        var a = tabs.open(codes[0]);
        a.State = "first viewport";
        var b = tabs.open(codes[1]);
        b.State = "second viewport";
        var c = tabs.open(codes[2]);
        Assert.Same(a, tabs.open(codes[0]));
        Assert.Equal("first viewport", a.State);
        Assert.Equal("second viewport", b.State);
        Assert.Equal(new[] { a, b, c }, tabs.Entries);
        Assert.Same(a, tabs.open(a, 2));
        Assert.Equal(new[] { b, c, a }, tabs.Entries);
        Assert.Same(a, tabs.open(a, 0));
        Assert.Equal(new[] { a, b, c }, tabs.Entries);
        Assert.Same(c, tabs.remove(b));
        Assert.Same(b, tabs.open(b, 1));
        Assert.Equal("second viewport", b.State);
        Assert.Equal(new[] { a, b, c }, tabs.Entries);
        Assert.Same(c, tabs.remove(b));
        Assert.Same(a, tabs.remove(c));
        Assert.Null(tabs.remove(a));
        Assert.Empty(tabs.Entries);
        tabs.open(codes[0]);
        tabs.clear();
        Assert.Empty(tabs.Entries);
    }

    [Fact]
    public void history_caps_at_one_hundred_and_resets_on_project_switch()
    {
        using var data = UndertaleData.CreateNew();
        using var other = UndertaleData.CreateNew();
        var history = new SplitHistory<UndertaleCode>();
        for (int i = 0; i < 101; i++)
        {
            var code = new UndertaleCode { Name = data.Strings.MakeString("code_" + i) };
            data.Code.Add(code);
            Assert.True(history.record(data, code));
        }
        Assert.Equal(99, history.Position);
        Assert.Equal("code_1", history.at(0).Name.Content);
        Assert.Equal(-1, history.target(other, null, null, false));
        Assert.Equal(-1, history.Position);
        Assert.Null(history.at(0));
    }

    [Fact]
    public void mixed_resources_keep_independent_history_and_tab_state()
    {
        using var data = UndertaleData.CreateNew();
        var code = new UndertaleCode { Name = data.Strings.MakeString("shared") };
        var sprite = new UndertaleSprite { Name = data.Strings.MakeString("shared") };
        var sound = new UndertaleSound { Name = data.Strings.MakeString("sound") };
        data.Code.Add(code);
        data.Sprites.Add(sprite);
        data.Sounds.Add(sound);
        var history = new SplitHistory<UndertaleNamedResource>();
        Assert.True(history.record(data, code));
        Assert.True(history.record(data, sprite));
        Assert.True(history.record(data, sound));
        Assert.Equal(1, history.target(data, code, sound, false));
        Assert.Same(sprite, history.at(1));
        var tabs = new SplitTabs<UndertaleNamedResource, string>();
        var codeTab = tabs.open(code);
        var spriteTab = tabs.open(sprite);
        spriteTab.State = "sprite viewport";
        Assert.NotSame(codeTab, spriteTab);
        Assert.Same(spriteTab, tabs.open(sprite));
        Assert.Equal("sprite viewport", spriteTab.State);
        Assert.Same(sprite, spriteTab.Resource);
        data.Sprites.Remove(sprite);
        Assert.Equal(0, history.target(data, null, sound, false));
        Assert.False(history.record(data, sprite));
    }


    [Fact]
    public void replacing_split_resources_preserves_position_and_independent_tab_history()
    {
        using var data = UndertaleData.CreateNew();
        var codes = Enumerable.Range(0, 4).Select(i => new UndertaleCode { Name = data.Strings.MakeString("code_" + i) }).ToArray();
        foreach (var code in codes)
            data.Code.Add(code);
        var tabs = new SplitTabs<UndertaleCode, string>();
        var a = tabs.open(codes[0]);
        a.History.record(data, codes[0]);
        a.State = "old viewport";
        var b = tabs.open(codes[1]);
        b.History.record(data, codes[1]);
        b.State = "other viewport";
        var replacement = tabs.replace(a, codes[2]);
        replacement.History.record(data, codes[2]);
        Assert.Equal(new[] { replacement, b }, tabs.Entries);
        Assert.Same(a.History, replacement.History);
        Assert.Null(replacement.State);
        Assert.Same(codes[0], replacement.History.at(replacement.History.target(data, null, codes[2], false)));
        Assert.Equal("other viewport", b.State);
        Assert.Equal(0, b.History.Position);
        var back = tabs.replace(replacement, codes[0]);
        Assert.True(back.History.record(data, codes[0], 0));
        Assert.Equal(2, tabs.Entries.Count);
        Assert.Same(codes[2], back.History.at(back.History.target(data, null, codes[0], true)));
    }

    [Fact]
    public void moved_tab_imports_history_and_retains_current_position()
    {
        using var data = UndertaleData.CreateNew();
        var codes = Enumerable.Range(0, 4).Select(i => new UndertaleCode { Name = data.Strings.MakeString("code_" + i) }).ToArray();
        foreach (var code in codes)
            data.Code.Add(code);
        var tabs = new SplitTabs<UndertaleCode, string>();
        var moved = new SplitTabs<UndertaleCode, string>.Entry(codes[1]) { State = "viewport" };
        moved.History.restore(data, new[] { codes[0], codes[1], codes[2] }, codes[1], 1);
        tabs.open(codes[3]);
        tabs.open(moved, 0);
        Assert.Same(moved, tabs.Entries[0]);
        Assert.Equal("viewport", moved.State);
        Assert.Equal(1, moved.History.Position);
        Assert.Equal(codes.Take(3), moved.History.Entries);
        Assert.Equal(2, moved.History.target(data, null, codes[1], true));
    }

    [Fact]
    public void replacing_with_existing_split_resource_selects_without_duplicate()
    {
        using var data = UndertaleData.CreateNew();
        var a = new UndertaleCode { Name = data.Strings.MakeString("a") };
        var b = new UndertaleCode { Name = data.Strings.MakeString("b") };
        data.Code.Add(a);
        data.Code.Add(b);
        var tabs = new SplitTabs<UndertaleCode, string>();
        var first = tabs.open(a);
        var second = tabs.open(b);
        Assert.Same(second, tabs.replace(first, b));
        Assert.Equal(new[] { first, second }, tabs.Entries);
    }
}
