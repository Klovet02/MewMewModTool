using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json;

namespace MewMewDockCore;

public enum DockEdge { Left, Right, Top, Bottom, Center, Float }
public enum DockAxis { Horizontal, Vertical }

public abstract class DockNode
{
    internal DockNode()
    {
    }
}
public sealed class DockEditorNode : DockNode
{
    public static DockEditorNode Instance { get; } = new();
    private DockEditorNode()
    {
    }
}
public sealed class DockTabGroup : DockNode
{
    internal DockTabGroup(string id, IEnumerable<string> ids)
    {
        Id = id;
        Tools.AddRange(ids);
        SelectedTool = Tools.FirstOrDefault();
    }
    public string Id { get; }
    public List<string> Tools { get; } = new();
    public string? SelectedTool { get; internal set; }
    public double DefaultWidth { get; set; } = 280;
    public double DefaultHeight { get; set; } = 230;
    public double PreferredWidth { get; set; } = 280;
    public double PreferredHeight { get; set; } = 230;
    public bool IsCollapsed { get; set; }
    public override string ToString() => $"{Id}: {string.Join(',', Tools)}";
}
public sealed class DockSplit : DockNode
{
    internal DockSplit(DockAxis axis, DockNode first, DockNode second, double firstShare = .25,
        bool preferredFirst = true, double preferredPixels = 250, double? startingPixels = null)
    {
        Axis = axis;
        First = first;
        Second = second;
        FirstShare = Math.Clamp(firstShare, .05, .95);
        PreferredFirst = preferredFirst;
        DefaultPixels = Math.Max(40, preferredPixels);
        CurrentPixels = Math.Max(40, startingPixels ?? DefaultPixels);
    }
    public DockAxis Axis { get; }
    public DockNode First { get; internal set; }
    public DockNode Second { get; internal set; }
    public bool PreferredFirst { get; }
    public double DefaultPixels { get; }
    public double CurrentPixels { get; set; }
    public bool IsCollapsed { get; set; }
    public double FirstShare { get; set; }
    public void ResetDimension() => CurrentPixels = DefaultPixels;
}

public sealed partial class DockLayout
{
    public const string EditorId = "editor";
    private readonly HashSet<string> known = new(StringComparer.Ordinal);
    private readonly Dictionary<string, HiddenToolSize> hiddenToolSizes = new(StringComparer.Ordinal);
    private readonly record struct HiddenToolSize(
        double DefaultWidth, double DefaultHeight, double PreferredWidth, double PreferredHeight)
    {
        internal static HiddenToolSize Capture(DockTabGroup group) =>
            new(group.DefaultWidth, group.DefaultHeight, group.PreferredWidth, group.PreferredHeight);

        internal void Restore(DockTabGroup group)
        {
            group.DefaultWidth = DefaultWidth;
            group.DefaultHeight = DefaultHeight;
            group.PreferredWidth = PreferredWidth;
            group.PreferredHeight = PreferredHeight;
        }
    }
    private readonly Dictionary<string, HiddenToolPlacement> hiddenToolPlacements = new(StringComparer.Ordinal);
    private readonly Dictionary<string, DockWindowBounds> hiddenFloatingBounds = new(StringComparer.Ordinal);

    public void RememberHiddenFloatingBounds(IEnumerable<string> tools, DockWindowBounds bounds)
    {
        if (!bounds.IsValid)
            return;
        foreach (var tool in tools)
            if (hiddenToolPlacements.TryGetValue(tool, out var placement) && placement.WasFloating)
                hiddenFloatingBounds[tool] = bounds;
    }

    public bool get_hidden_float_bounds(string tool, out DockWindowBounds bounds)
        => hiddenFloatingBounds.TryGetValue(tool, out bounds);
    internal sealed record HiddenToolPlacement(
        string[] GroupTools, int TabIndex, DockEdge Edge,
        string? AnchorTool, bool BesideEditor, bool WasFloating);

    private HiddenToolPlacement CapturePlacement(DockTabGroup group, string tool)
    {
        var list = group.Tools.ToArray();
        int index = Array.IndexOf(list, tool);
        if (floating.Contains(group))
            return new HiddenToolPlacement(list, index, DockEdge.Float, null, false, true);

        var parent = Nodes().OfType<DockSplit>().FirstOrDefault(s =>
            ReferenceEquals(s.First, group) || ReferenceEquals(s.Second, group));
        if (parent == null)
            return new HiddenToolPlacement(list, index, DockEdge.Right, null, false, false);

        bool first = ReferenceEquals(parent.First, group);
        DockEdge edge = parent.Axis == DockAxis.Horizontal
            ? (first ? DockEdge.Left : DockEdge.Right)
            : (first ? DockEdge.Top : DockEdge.Bottom);
        DockNode sibling = first ? parent.Second : parent.First;
        bool besideEditor = ReferenceEquals(sibling, DockEditorNode.Instance);
        bool siblingContainsEditor = Traverse(sibling).Any(n => n is DockEditorNode);
        string? anchor = siblingContainsEditor ? null : Traverse(sibling)
            .OfType<DockTabGroup>().SelectMany(g => g.Tools).FirstOrDefault();
        return new HiddenToolPlacement(list, index, edge, anchor, besideEditor, false);
    }

    public bool RestoreHiddenTool(string tool)
    {
        if (!known.Contains(tool) || FindGroupForTool(tool) != null)
            return false;
        if (!hiddenToolPlacements.TryGetValue(tool, out var place))
            return false;
        var mate = place.GroupTools.Where(t => t != tool)
            .Select(FindGroupForTool).FirstOrDefault(g => g != null);
        if (mate != null)
        {
            mate.Tools.Insert(Math.Clamp(place.TabIndex, 0, mate.Tools.Count), tool);
            mate.SelectedTool = tool;
            hiddenToolPlacements.Remove(tool);
            hiddenToolSizes.Remove(tool);
            hiddenFloatingBounds.Remove(tool);
            Validate();
            return true;
        }
        if (place.WasFloating)
        {
            AddTool(tool, DockEdge.Float);
            hiddenToolPlacements.Remove(tool);
            hiddenFloatingBounds.Remove(tool);
            return true;
        }
        var anchor = place.AnchorTool is null ? null : FindGroupForTool(place.AnchorTool);
        if (anchor != null)
        {
            var group = NewGroup(tool);
            var branch = Split(anchor, group, place.Edge);
            if (!ReplaceNode(Root, anchor, branch))
            {
                if (ReferenceEquals(Root, anchor))
                    Root = branch;
                else
                    throw new InvalidOperationException("Restoration anchor disappeared.");
            }
            hiddenToolPlacements.Remove(tool);
            hiddenFloatingBounds.Remove(tool);
            Validate();
            return true;
        }
        if (place.BesideEditor)
            AddToolBesideEditor(tool, place.Edge);
        else
            AddTool(tool, place.Edge);
        hiddenToolPlacements.Remove(tool);
        return true;
    }

    private int nextGroup = 1;
    public DockNode Root { get; private set; } = DockEditorNode.Instance;
    public IReadOnlyList<DockTabGroup> Floating => floating;
    private readonly List<DockTabGroup> floating = new();

    public static DockLayout CreateDefault(double inspectorWidth = 260, double assetWidth = 300,
        bool assetsOnLeft = false)
    {
        var result = new DockLayout();
        result.RegisterTool("inspector");
        result.RegisterTool("assets");
        var left = result.NewGroup("inspector");
        var right = result.NewGroup("assets");
        left.DefaultWidth = left.PreferredWidth = Math.Max(80, inspectorWidth);
        right.DefaultWidth = right.PreferredWidth = Math.Max(80, assetWidth);
        DockTabGroup actualLeft = assetsOnLeft ? right : left;
        DockTabGroup actualRight = assetsOnLeft ? left : right;
        result.Root = new DockSplit(DockAxis.Horizontal, actualLeft,
            new DockSplit(DockAxis.Horizontal, DockEditorNode.Instance, actualRight, .72,
                preferredFirst: false, preferredPixels: actualRight.PreferredWidth), .24,
            preferredFirst: true, preferredPixels: actualLeft.PreferredWidth);
        result.Validate();
        return result;
    }

    public bool RegisterTool(string tool)
    {
        if (string.IsNullOrWhiteSpace(tool) || tool == EditorId)
            throw new ArgumentException("A tool requires a unique non-editor identifier.", nameof(tool));
        return known.Add(tool);
    }

    public string[] known_tools() => known.ToArray();

    public bool has_tool_state(string tool) => FindGroupForTool(tool) != null || hiddenToolSizes.ContainsKey(tool);

    public DockTabGroup AddTool(string tool, DockEdge edge)
    {
        if (!known.Contains(tool))
            throw new ArgumentException("Tool is not registered", nameof(tool));
        if (FindGroupForTool(tool) != null)
            throw new InvalidOperationException("Tool already placed.");
        if (edge is DockEdge.Center)
            throw new ArgumentException("Use MoveTool to target an existing tab group.", nameof(edge));
        var group = NewGroup(tool);
        if (edge == DockEdge.Float)
            floating.Add(group);
        else
            Root = Split(DockEditorNode.Instance, group, edge, Root);
        hiddenToolPlacements.Remove(tool);
        hiddenFloatingBounds.Remove(tool);
        Validate();
        return group;
    }

    public DockTabGroup AddToolBesideEditor(string tool, DockEdge edge)
    {
        if (!known.Contains(tool) || FindGroupForTool(tool) != null)
            throw new InvalidOperationException("Tool must be registered and absent from the layout.");
        if (edge is not (DockEdge.Left or DockEdge.Right or DockEdge.Top or DockEdge.Bottom))
            throw new ArgumentException("Expected an edge around the editor.", nameof(edge));
        var group = NewGroup(tool);
        DockNode branch = Split(DockEditorNode.Instance, group, edge);
        if (ReferenceEquals(Root, DockEditorNode.Instance))
            Root = branch;
        else if (!ReplaceNode(Root, DockEditorNode.Instance, branch))
            throw new InvalidOperationException("Editor surface was not found in the layout tree.");
        hiddenToolPlacements.Remove(tool);
        hiddenFloatingBounds.Remove(tool);
        Validate();
        return group;
    }

    public bool MoveTool(string tool, string targetId, DockEdge edge)
        => MoveToolInternal(tool, targetId, edge, besideEditor: false);

    public bool MoveToolBesideEditor(string tool, DockEdge edge)
        => IsSide(edge) && MoveToolInternal(tool, EditorId, edge, besideEditor: true);

    private static void RemoveToolAndSelectNeighbor(DockTabGroup group, string tool)
    {
        int oldIndex = group.Tools.IndexOf(tool);
        if (oldIndex < 0)
            return;
        bool selected = group.SelectedTool == tool;
        group.Tools.RemoveAt(oldIndex);
        if (selected)
            group.SelectedTool = group.Tools.Count == 0 ? null
                : group.Tools[Math.Min(oldIndex, group.Tools.Count - 1)];
    }

    private bool MoveToolInternal(string tool, string targetId, DockEdge edge, bool besideEditor)
    {
        if (!known.Contains(tool) || edge == DockEdge.Float && targetId != EditorId)
            return false;
        var original = FindGroupForTool(tool);
        if (original == null)
            return false;
        var target = targetId == EditorId ? DockEditorNode.Instance as DockNode : FindGroup(targetId);
        if (target == null || targetId == EditorId && edge == DockEdge.Center)
            return false;
        if (edge == DockEdge.Center && ReferenceEquals(original, target))
            return true;
        if (edge != DockEdge.Center && ReferenceEquals(original, target) && original.Tools.Count == 1)
            return false;
        if (edge != DockEdge.Center && target is DockTabGroup floatingTarget && floating.Contains(floatingTarget))
            return false;
        if (edge == DockEdge.Float && original.Tools.Count == 1 && floating.Contains(original))
            return true;

        RemoveToolAndSelectNeighbor(original, tool);
        if (original.Tools.Count == 0)
        {
            Root = Prune(Root, original) ?? DockEditorNode.Instance;
            floating.Remove(original);
        }
        if (edge == DockEdge.Center)
        {
            ((DockTabGroup)target).Tools.Add(tool);
            ((DockTabGroup)target).SelectedTool = tool;
        }
        else
        {
            var created = NewGroup(tool);
            created.DefaultWidth = original.DefaultWidth;
            created.DefaultHeight = original.DefaultHeight;
            created.PreferredWidth = original.PreferredWidth;
            created.PreferredHeight = original.PreferredHeight;
            if (edge == DockEdge.Float)
                floating.Add(created);
            else if (targetId == EditorId)
            {
                if (!besideEditor)
                    Root = Split(DockEditorNode.Instance, created, edge, Root);
                else
                {
                    var editorBranch = Split(DockEditorNode.Instance, created, edge);
                    if (ReferenceEquals(Root, DockEditorNode.Instance))
                        Root = editorBranch;
                    else if (!ReplaceNode(Root, DockEditorNode.Instance, editorBranch))
                        throw new InvalidOperationException("Editor branch disappeared during local docking.");
                }
            }
            else
            {
                if (!ReplaceNode(Root, target, Split(target, created, edge)))
                {
                    if (ReferenceEquals(Root, target))
                        Root = Split(target, created, edge);
                    else
                        throw new InvalidOperationException("Dock target disappeared during pruning.");
                }
            }
        }
        Validate();
        return true;
    }

    public bool MoveGroup(string sourceId, string targetId, DockEdge edge)
        => MoveGroupInternal(sourceId, targetId, edge, besideEditor: false);

    public bool MoveGroupBesideEditor(string sourceId, DockEdge edge)
        => IsSide(edge) && MoveGroupInternal(sourceId, EditorId, edge, besideEditor: true);

    private static bool IsSide(DockEdge edge)
        => edge is DockEdge.Left or DockEdge.Right or DockEdge.Top or DockEdge.Bottom;

    private bool MoveGroupInternal(string sourceId, string targetId, DockEdge edge, bool besideEditor)
    {
        var source = FindGroup(sourceId);
        var target = targetId == EditorId ? (DockNode)DockEditorNode.Instance : FindGroup(targetId);
        if (source == null || target == null || edge == DockEdge.Center && targetId == EditorId ||
            edge == DockEdge.Float && targetId != EditorId)
            return false;
        if (ReferenceEquals(source, target))
            return edge == DockEdge.Center || edge == DockEdge.Float && floating.Contains(source);
        if (edge != DockEdge.Center && edge != DockEdge.Float &&
            target is DockTabGroup groupTarget && floating.Contains(groupTarget))
            return false;

        Root = Prune(Root, source) ?? DockEditorNode.Instance;
        floating.Remove(source);
        if (edge == DockEdge.Center)
        {
            var destination = (DockTabGroup)target;
            destination.Tools.AddRange(source.Tools);
            destination.SelectedTool = source.SelectedTool ?? source.Tools[0];
        }
        else if (edge == DockEdge.Float)
        {
            floating.Add(source);
        }
        else if (targetId == EditorId)
        {
            if (!besideEditor)
                Root = Split(DockEditorNode.Instance, source, edge, Root);
            else
            {
                var editorBranch = Split(DockEditorNode.Instance, source, edge);
                if (ReferenceEquals(Root, DockEditorNode.Instance))
                    Root = editorBranch;
                else if (!ReplaceNode(Root, DockEditorNode.Instance, editorBranch))
                    throw new InvalidOperationException("Editor branch disappeared during local group docking.");
            }
        }
        else
        {
            var branch = Split(target, source, edge);
            if (!ReplaceNode(Root, target, branch))
            {
                if (ReferenceEquals(Root, target))
                    Root = branch;
                else
                    throw new InvalidOperationException("Dock group target vanished during pruning.");
            }
        }
        Validate();
        return true;
    }

    public bool SelectTool(string groupId, string tool)
    {
        var group = FindGroup(groupId);
        if (group == null || !group.Tools.Contains(tool))
            return false;
        group.SelectedTool = tool;
        return true;
    }

    public bool SetCollapsed(string groupId, bool collapsed)
    {
        var group = FindGroup(groupId);
        if (group == null || group.IsCollapsed == collapsed)
            return false;
        group.IsCollapsed = collapsed;
        return true;
    }

    public bool SetCollapsed(DockSplit branch, bool collapsed)
    {
        if (branch == null || branch.IsCollapsed == collapsed ||
            !Nodes().Any(node => ReferenceEquals(node, branch)) ||
            Traverse(branch).Any(node => node is DockEditorNode))
            return false;
        branch.IsCollapsed = collapsed;
        return true;
    }

    public bool HideGroup(string groupId)
    {
        var group = FindGroup(groupId);
        if (group == null)
            return false;
        foreach (var tool in group.Tools)
        {
            hiddenToolSizes[tool] = HiddenToolSize.Capture(group);
            hiddenToolPlacements[tool] = CapturePlacement(group, tool);
        }
        Root = Prune(Root, group) ?? DockEditorNode.Instance;
        floating.Remove(group);
        Validate();
        return true;
    }

    public bool HideTool(string tool)
    {
        var original = FindGroupForTool(tool);
        if (original == null)
            return false;
        hiddenToolSizes[tool] = HiddenToolSize.Capture(original);
        hiddenToolPlacements[tool] = CapturePlacement(original, tool);
        RemoveToolAndSelectNeighbor(original, tool);
        if (original.Tools.Count == 0)
        {
            Root = Prune(Root, original) ?? DockEditorNode.Instance;
            floating.Remove(original);
        }
        Validate();
        return true;
    }

    public DockTabGroup? FindGroup(string id)
    {
        foreach (var group in Groups(Root).Concat(floating))
            if (group.Id == id)
                return group;
        return null;
    }
    public DockTabGroup? FindGroupForTool(string tool)
        => Groups(Root).Concat(floating).FirstOrDefault(g => g.Tools.Contains(tool));

    public IEnumerable<DockTabGroup> AllGroups() => Groups(Root).Concat(floating);
    public IEnumerable<DockNode> Nodes() => Traverse(Root);
    private DockTabGroup NewGroup(string tool)
    {
        var group = new DockTabGroup($"group-{nextGroup++}", new[] { tool });
        group.DefaultWidth = group.PreferredWidth = tool == "inspector" ? 260 : tool == "assets" ? 300 : 280;
        group.DefaultHeight = group.PreferredHeight = tool == "output" ? 86 : 230;
        if (hiddenToolSizes.Remove(tool, out var oldSize))
            oldSize.Restore(group);
        return group;
    }

    private static DockNode Split(DockNode target, DockNode incoming, DockEdge edge, DockNode? editorSubtree = null)
    {
        var original = editorSubtree ?? target;
        return edge switch
        {
            DockEdge.Left => new DockSplit(DockAxis.Horizontal, incoming, original, .23,
                true, (incoming as DockTabGroup)?.DefaultWidth ?? 280,
                (incoming as DockTabGroup)?.PreferredWidth),
            DockEdge.Right => new DockSplit(DockAxis.Horizontal, original, incoming, .77,
                false, (incoming as DockTabGroup)?.DefaultWidth ?? 280,
                (incoming as DockTabGroup)?.PreferredWidth),
            DockEdge.Top => new DockSplit(DockAxis.Vertical, incoming, original, .23,
                true, (incoming as DockTabGroup)?.DefaultHeight ?? 230,
                (incoming as DockTabGroup)?.PreferredHeight),
            DockEdge.Bottom => new DockSplit(DockAxis.Vertical, original, incoming, .77,
                false, (incoming as DockTabGroup)?.DefaultHeight ?? 230,
                (incoming as DockTabGroup)?.PreferredHeight),
            _ => throw new ArgumentException("Invalid split edge", nameof(edge))
        };
    }

    private static bool ReplaceNode(DockNode parent, DockNode node, DockNode replacement)
    {
        if (parent is not DockSplit split)
            return false;
        if (ReferenceEquals(split.First, node))
        {
            split.First = replacement;
            return true;
        }
        if (ReferenceEquals(split.Second, node))
        {
            split.Second = replacement;
            return true;
        }
        return ReplaceNode(split.First, node, replacement) || ReplaceNode(split.Second, node, replacement);
    }
    private static DockNode? Prune(DockNode node, DockNode target)
    {
        if (ReferenceEquals(node, target))
            return null;
        if (node is not DockSplit split)
            return node;
        var first = Prune(split.First, target);
        var second = Prune(split.Second, target);
        if (first == null)
            return second;
        if (second == null)
            return first;
        split.First = first;
        split.Second = second;
        return split;
    }
    private static IEnumerable<DockNode> Traverse(DockNode n)
    {
        yield return n;
        if (n is DockSplit s)
        {
            foreach (var child in Traverse(s.First))
                yield return child;
            foreach (var child in Traverse(s.Second))
                yield return child;
        }
    }
    private static IEnumerable<DockTabGroup> Groups(DockNode n) => Traverse(n).OfType<DockTabGroup>();

    public void Validate()
    {
        if (Nodes().Count(n => n is DockEditorNode) != 1)
            throw new InvalidOperationException("Expected exactly one editor surface.");
        var groups = AllGroups().ToArray();
        if (groups.Any(g => g.Tools.Count == 0))
            throw new InvalidOperationException("Empty dock group.");
        if (Nodes().OfType<DockSplit>().Any(s => !double.IsFinite(s.CurrentPixels) || s.CurrentPixels < 0))
            throw new InvalidOperationException("Invalid split dimension.");
        if (groups.SelectMany(g => g.Tools).GroupBy(t => t).Any(g => g.Count() > 1))
            throw new InvalidOperationException("A tool cannot be in multiple groups.");
        if (groups.SelectMany(g => g.Tools).Any(t => !known.Contains(t)))
            throw new InvalidOperationException("Layout contains unregistered tools.");
    }
}
