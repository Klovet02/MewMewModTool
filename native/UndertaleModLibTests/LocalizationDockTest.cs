using MewMewDockCore;
using Xunit;

namespace UndertaleModLibTests;

public class LocalizationDockTest
{
    private static readonly string[] persistent = ["assets", "inspector", "output", "elements", "localization", "search", "results"];

    [Theory]
    [InlineData("assets", DockEdge.Center)]
    [InlineData("inspector", DockEdge.Bottom)]
    [InlineData("output", DockEdge.Center)]
    [InlineData("editor", DockEdge.Left)]
    [InlineData("editor", DockEdge.Float)]
    public void hidden_localization_restores_with_search_layout(string target, DockEdge edge)
    {
        var model = DockLayout.CreateDefault();
        foreach (string id in persistent)
            model.RegisterTool(id);
        model.AddToolBesideEditor("output", DockEdge.Bottom);
        model.AddToolBesideEditor("elements", DockEdge.Right);
        model.HideTool("elements");
        model.AddToolBesideEditor("search", DockEdge.Right);
        model.AddToolBesideEditor("results", DockEdge.Bottom);
        var group = model.AddTool("localization", DockEdge.Float);
        group.DefaultWidth = group.PreferredWidth = 720;
        group.DefaultHeight = group.PreferredHeight = 520;
        var target_id = target == "editor" ? DockLayout.EditorId : model.FindGroupForTool(target)!.Id;
        Assert.True(model.MoveTool("localization", target_id, edge));
        group = model.FindGroupForTool("localization")!;
        Assert.True(model.HideTool("localization"));
        if (edge == DockEdge.Float)
            model.RememberHiddenFloatingBounds(["localization"], new(45, 60, 720, 520));
        Assert.True(DockLayout.restore_layout_json(model.ExportLayoutJson(persistent), persistent, out var restored, out _));
        Assert.Null(restored.FindGroupForTool("localization"));
        Assert.NotNull(restored.FindGroupForTool("search"));
        Assert.NotNull(restored.FindGroupForTool("results"));
        Assert.True(restored.RestoreHiddenTool("localization"));
        var actual = restored.FindGroupForTool("localization");
        Assert.NotNull(actual);
        if (edge == DockEdge.Center)
            Assert.Same(restored.FindGroupForTool(target), actual);
        if (edge == DockEdge.Float)
            Assert.Contains(actual, restored.Floating);
        restored.Validate();
    }
}
