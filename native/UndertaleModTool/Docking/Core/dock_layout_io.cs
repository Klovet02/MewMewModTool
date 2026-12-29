using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json;

namespace MewMewDockCore;

public readonly record struct DockWindowBounds(double Left, double Top, double Width, double Height)
{
    public bool IsValid => double.IsFinite(Left) && double.IsFinite(Top) &&
        double.IsFinite(Width) && double.IsFinite(Height) &&
        Math.Abs(Left) <= 100_000 && Math.Abs(Top) <= 100_000 &&
        Width is >= 150 and <= 20_000 && Height is >= 130 and <= 20_000;
}

public sealed partial class DockLayout
{
    private const int CurrentLayoutVersion = 1;
    private const int MaxLayoutBytes = 256_000;

    private sealed class LayoutFile
    {
        public int Version { get; set; }
        public NodeFile? Root { get; set; }
        public List<NodeFile>? Floating { get; set; }
        public List<HiddenFile>? Hidden { get; set; }
        public Dictionary<string, DockWindowBounds>? Windows { get; set; }
        public int NextGroup { get; set; }
    }
    private sealed class NodeFile
    {
        public string? Kind { get; set; }
        public string? Id { get; set; }
        public List<string>? Tools { get; set; }
        public string? SelectedTool { get; set; }
        public double DefaultWidth { get; set; }
        public double DefaultHeight { get; set; }
        public double PreferredWidth { get; set; }
        public double PreferredHeight { get; set; }
        public bool IsCollapsed { get; set; }
        public DockAxis Axis { get; set; }
        public bool PreferredFirst { get; set; }
        public double FirstShare { get; set; }
        public double DefaultPixels { get; set; }
        public double CurrentPixels { get; set; }
        public NodeFile? First { get; set; }
        public NodeFile? Second { get; set; }
    }
    private sealed class HiddenFile
    {
        public string? Tool { get; set; }
        public double DefaultWidth { get; set; }
        public double DefaultHeight { get; set; }
        public double PreferredWidth { get; set; }
        public double PreferredHeight { get; set; }
        public List<string>? GroupTools { get; set; }
        public int TabIndex { get; set; }
        public DockEdge Edge { get; set; }
        public string? AnchorTool { get; set; }
        public bool BesideEditor { get; set; }
        public bool WasFloating { get; set; }
        public DockWindowBounds? WindowBounds { get; set; }
    }
    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        WriteIndented = true,
        MaxDepth = 32
    };

    public string ExportLayoutJson(IEnumerable<string>? persistentTools = null,
        IReadOnlyDictionary<string, DockWindowBounds>? floatingWindows = null)
    {
        var included = new HashSet<string>(persistentTools ?? known, StringComparer.Ordinal);
        included.IntersectWith(known);
        NodeFile? Pack(DockNode node)
        {
            if (node is DockEditorNode)
                return new NodeFile { Kind = "editor" };
            if (node is DockTabGroup group)
            {
                var ids = group.Tools.Where(included.Contains).ToList();
                if (ids.Count == 0)
                    return null;
                return new NodeFile
                {
                    Kind = "group",
                    Id = group.Id,
                    Tools = ids,
                    SelectedTool = ids.Contains(group.SelectedTool ?? "") ? group.SelectedTool : ids[0],
                    DefaultWidth = group.DefaultWidth,
                    DefaultHeight = group.DefaultHeight,
                    PreferredWidth = group.PreferredWidth,
                    PreferredHeight = group.PreferredHeight,
                    IsCollapsed = group.IsCollapsed
                };
            }
            var split = (DockSplit)node;
            var first = Pack(split.First);
            var second = Pack(split.Second);
            if (first == null)
                return second;
            if (second == null)
                return first;
            return new NodeFile
            {
                Kind = "split",
                Axis = split.Axis,
                PreferredFirst = split.PreferredFirst,
                FirstShare = split.FirstShare,
                DefaultPixels = split.DefaultPixels,
                CurrentPixels = split.CurrentPixels,
                IsCollapsed = split.IsCollapsed,
                First = first,
                Second = second
            };
        }
        var floatGroups = floating.Select(Pack).Where(g => g != null).Cast<NodeFile>().ToList();
        var floatIds = new HashSet<string>(floatGroups.Select(x => x.Id!), StringComparer.Ordinal);
        var hidden = new List<HiddenFile>();
        foreach (var (tool, size) in hiddenToolSizes)
        {
            if (!included.Contains(tool) || FindGroupForTool(tool) != null)
                continue;
            hiddenToolPlacements.TryGetValue(tool, out var place);
            var surviving = place?.GroupTools.Where(included.Contains).ToList()
                ?? new List<string> { tool };
            int survivingIndex = surviving.IndexOf(tool);
            if (survivingIndex < 0)
                survivingIndex = 0;
            hidden.Add(new HiddenFile
            {
                Tool = tool,
                DefaultWidth = size.DefaultWidth,
                DefaultHeight = size.DefaultHeight,
                PreferredWidth = size.PreferredWidth,
                PreferredHeight = size.PreferredHeight,
                GroupTools = surviving,
                TabIndex = survivingIndex,
                Edge = place?.Edge ?? DockEdge.Right,
                AnchorTool = place?.AnchorTool is string a && included.Contains(a) ? a : null,
                BesideEditor = place?.BesideEditor ?? false,
                WasFloating = place?.WasFloating ?? false,
                WindowBounds = hiddenFloatingBounds.TryGetValue(tool, out var remembered)
                    ? remembered : null
            });
        }
        var bounds = floatingWindows?.Where(p => floatIds.Contains(p.Key) && p.Value.IsValid)
            .ToDictionary(p => p.Key, p => p.Value, StringComparer.Ordinal)
            ?? new Dictionary<string, DockWindowBounds>(StringComparer.Ordinal);
        return JsonSerializer.Serialize(new LayoutFile
        {
            Version = CurrentLayoutVersion,
            Root = Pack(Root) ?? new NodeFile { Kind = "editor" },
            Floating = floatGroups,
            Hidden = hidden,
            Windows = bounds,
            NextGroup = nextGroup
        }, JsonOptions);
    }

    public static bool restore_layout_json(string? json, IEnumerable<string> registeredTools,
        out DockLayout restored, out Dictionary<string, DockWindowBounds> bounds)
    {
        restored = new DockLayout();
        bounds = new Dictionary<string, DockWindowBounds>(StringComparer.Ordinal);
        if (string.IsNullOrWhiteSpace(json) || json.Length > MaxLayoutBytes)
            return false;
        try
        {
            var file = JsonSerializer.Deserialize<LayoutFile>(json, JsonOptions);
            if (file?.Version != CurrentLayoutVersion || file.Root == null ||
                file.Floating == null || file.Hidden == null || file.Windows == null ||
                file.Floating.Count > 64 || file.Hidden.Count > 64 ||
                file.Windows.Count > 64 || file.NextGroup is < 1 or > 100_000)
                return false;

            var candidate = new DockLayout();
            foreach (var id in registeredTools)
                candidate.RegisterTool(id);
            if (candidate.known.Count > 64)
                return false;

            var seenGroups = new HashSet<string>(StringComparer.Ordinal);
            var seenTools = new HashSet<string>(StringComparer.Ordinal);
            int nodes = 0;
            static bool ValidSize(double value) => double.IsFinite(value) && value is >= 40 and <= 20_000;
            DockNode Unpack(NodeFile item, int depth)
            {
                if (++nodes > 128 || depth > 30)
                    throw new InvalidOperationException("Layout exceeds structural limits.");
                if (item.Kind == "editor")
                    return DockEditorNode.Instance;
                if (item.Kind == "group")
                {
                    if (string.IsNullOrWhiteSpace(item.Id) || item.Id.Length > 80 ||
                        !seenGroups.Add(item.Id) || item.Tools == null ||
                        item.Tools.Count is < 1 or > 64 ||
                        item.Tools.Any(t => !candidate.known.Contains(t) || !seenTools.Add(t)) ||
                        item.SelectedTool == null || !item.Tools.Contains(item.SelectedTool) ||
                        !ValidSize(item.DefaultWidth) || !ValidSize(item.DefaultHeight) ||
                        !ValidSize(item.PreferredWidth) || !ValidSize(item.PreferredHeight))
                        throw new InvalidOperationException("Invalid dock group.");
                    return new DockTabGroup(item.Id, item.Tools)
                    {
                        SelectedTool = item.SelectedTool,
                        DefaultWidth = item.DefaultWidth,
                        DefaultHeight = item.DefaultHeight,
                        PreferredWidth = item.PreferredWidth,
                        PreferredHeight = item.PreferredHeight,
                        IsCollapsed = item.IsCollapsed
                    };
                }
                if (item.Kind == "split" && item.First != null && item.Second != null &&
                    Enum.IsDefined(item.Axis) &&
                    double.IsFinite(item.FirstShare) && item.FirstShare is >= .05 and <= .95 &&
                    ValidSize(item.DefaultPixels) && ValidSize(item.CurrentPixels))
                {
                    var left = Unpack(item.First, depth + 1);
                    var right = Unpack(item.Second, depth + 1);
                    if (item.IsCollapsed &&
                        (Traverse(left).Any(node => node is DockEditorNode) ||
                         Traverse(right).Any(node => node is DockEditorNode)))
                        throw new InvalidOperationException("Editor subtree cannot be collapsed.");
                    return new DockSplit(item.Axis, left, right, item.FirstShare,
                        item.PreferredFirst, item.DefaultPixels, item.CurrentPixels)
                    {
                        IsCollapsed = item.IsCollapsed
                    };
                }
                throw new InvalidOperationException("Invalid layout node.");
            }

            candidate.Root = Unpack(file.Root, 0);
            foreach (var node in file.Floating)
            {
                if (Unpack(node, 0) is not DockTabGroup group)
                    throw new InvalidOperationException("Floating layouts require groups.");
                candidate.floating.Add(group);
            }
            if (candidate.Nodes().Count(n => n is DockEditorNode) != 1)
                throw new InvalidOperationException("Expected one editor.");
            foreach (var h in file.Hidden)
            {
                if (h.Tool == null || !candidate.known.Contains(h.Tool) ||
                    seenTools.Contains(h.Tool) || candidate.hiddenToolSizes.ContainsKey(h.Tool) ||
                    !ValidSize(h.DefaultWidth) || !ValidSize(h.DefaultHeight) ||
                    !ValidSize(h.PreferredWidth) || !ValidSize(h.PreferredHeight) ||
                    h.GroupTools == null || h.GroupTools.Count is < 1 or > 64 ||
                    !h.GroupTools.Contains(h.Tool) ||
                    h.GroupTools.Any(t => !candidate.known.Contains(t)) ||
                    h.GroupTools.Distinct(StringComparer.Ordinal).Count() != h.GroupTools.Count ||
                    h.TabIndex < 0 || h.TabIndex >= h.GroupTools.Count ||
                    !Enum.IsDefined(h.Edge) ||
                    h.AnchorTool != null && !candidate.known.Contains(h.AnchorTool) ||
                    h.WindowBounds is DockWindowBounds floatingRect &&
                        (!h.WasFloating || !floatingRect.IsValid))
                    throw new InvalidOperationException("Invalid hidden tool.");
                candidate.hiddenToolSizes.Add(h.Tool,
                    new HiddenToolSize(h.DefaultWidth, h.DefaultHeight, h.PreferredWidth, h.PreferredHeight));
                candidate.hiddenToolPlacements.Add(h.Tool,
                    new HiddenToolPlacement(h.GroupTools.ToArray(), h.TabIndex,
                        h.Edge, h.AnchorTool, h.BesideEditor, h.WasFloating));
                if (h.WindowBounds is DockWindowBounds hiddenRectangle)
                    candidate.hiddenFloatingBounds.Add(h.Tool, hiddenRectangle);
            }
            if (candidate.known.Any(t => !seenTools.Contains(t) &&
                    !candidate.hiddenToolSizes.ContainsKey(t)))
                throw new InvalidOperationException("Persistent tool missing from layout.");
            int maxGroup = 0;
            foreach (var group in candidate.AllGroups())
                if (group.Id.StartsWith("group-", StringComparison.Ordinal) &&
                    int.TryParse(group.Id.AsSpan(6), out var id) && id > maxGroup)
                    maxGroup = id;
            if (maxGroup >= 100_000)
                return false;
            candidate.nextGroup = Math.Max(file.NextGroup, maxGroup + 1);
            candidate.Validate();
            var newBounds = new Dictionary<string, DockWindowBounds>(StringComparer.Ordinal);
            foreach (var (id, rectangle) in file.Windows)
            {
                if (!rectangle.IsValid || !candidate.floating.Any(g => g.Id == id))
                    throw new InvalidOperationException("Invalid floating window geometry.");
                newBounds.Add(id, rectangle);
            }
            restored = candidate;
            bounds = newBounds;
            return true;
        }
        catch (Exception ex) when (ex is JsonException or NotSupportedException or
               InvalidOperationException or ArgumentException or OverflowException)
        {
            return false;
        }
    }
}
