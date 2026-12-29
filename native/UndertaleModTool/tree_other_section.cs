using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Runtime.CompilerServices;
using System.Text.Json;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using UndertaleModLib;

namespace UndertaleModTool;

internal static class AssetBrowserOtherSection
{
    internal const string group_tag = "MewMewOtherNativeSections";
    private static readonly HashSet<string> categories = new(StringComparer.OrdinalIgnoreCase)
    {
        "Extensions", "Texture page items", "Variables", "Functions",
        "Code locals", "Strings", "Embedded textures", "Embedded audio",
        "Texture group information", "Embedded images"
    };

    private static readonly Dictionary<string, int> default_order = new(StringComparer.OrdinalIgnoreCase)
    {
        ["General info"] = 0,
        ["Global init"] = 1,
        ["Favorites"] = 2,
        ["Recent"] = 3,
        ["Collections"] = 4,
        ["Sounds"] = 5,
        ["Sprites"] = 6,
        ["Rooms"] = 7,
        ["Objects"] = 8,
        ["Game objects"] = 8,
        ["Scripts"] = 9,
        ["Code"] = 10,
        ["Shaders"] = 11,
        ["Tile sets"] = 12,
        ["Backgrounds & Tile sets"] = 12,
        ["Fonts"] = 13,
        ["Timelines"] = 14,
        ["Paths"] = 15,
        ["Audio groups"] = 16,
        ["Other"] = 17
    };

    private sealed class State
    {
        internal TreeView Tree;
        internal TreeViewItem Root;
        internal TreeViewItem Other;
        internal TreeViewItem DragSection;
        internal Point DragOrigin;
        internal bool Hooked;
        internal List<string> PreferredOrder;
    }

    private static readonly ConditionalWeakTable<TreeView, State> states = new();

    private sealed class DragInputState
    {
        internal bool SuppressUntilRelease;
        internal Action CancelPending;

        internal void cancel(bool suppress)
        {
            SuppressUntilRelease = suppress;
            CancelPending?.Invoke();
        }
    }

    private static readonly ConditionalWeakTable<TreeView, DragInputState> DragInputs = new();

    internal static void register_drag_cancellation(TreeView tree, Action cancel)
    {
        DragInputs.GetValue(tree, create_drag_input).CancelPending += cancel;
    }

    internal static bool is_drag_input_allowed(TreeView tree) =>
        (!DragInputs.TryGetValue(tree, out var input) || !input.SuppressUntilRelease) &&
        Mouse.RightButton != MouseButtonState.Pressed && Mouse.Captured is not ContextMenu;

    private static DragInputState create_drag_input(TreeView tree)
    {
        var input = new DragInputState();
        tree.AddHandler(UIElement.PreviewMouseRightButtonDownEvent,
            new MouseButtonEventHandler((_, _) => input.cancel(Mouse.LeftButton == MouseButtonState.Pressed)), true);
        tree.AddHandler(ContextMenuService.ContextMenuOpeningEvent,
            new ContextMenuEventHandler((_, _) => input.cancel(Mouse.LeftButton == MouseButtonState.Pressed)), true);
        tree.AddHandler(ContextMenuService.ContextMenuClosingEvent,
            new ContextMenuEventHandler((_, _) => input.cancel(Mouse.LeftButton == MouseButtonState.Pressed)), true);
        var weak = new WeakReference<DragInputState>(input);
        ProcessInputEventHandler release = null;
        release = (sender, e) =>
        {
            if (!weak.TryGetTarget(out var target))
            {
                ((InputManager)sender).PostProcessInput -= release;
                return;
            }
            if (e.StagingItem.Input is MouseButtonEventArgs args && args.ChangedButton == MouseButton.Left &&
                args.ButtonState == MouseButtonState.Released)
                target.cancel(false);
        };
        InputManager.Current.PostProcessInput += release;
        return input;
    }

    private const string section_drag_format = "MewMewAssetBrowserSectionOrder";
    private static readonly string order_path = Path.Combine(Settings.AppDataFolder, "asset_browser_order.json");
    private static readonly string legacy_order_path = Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
        "MewMewModTool", "asset_browser_order.json");

    private static List<string> load_order()
    {
        try
        {
            string path = File.Exists(order_path) ? order_path : legacy_order_path;
            if (File.Exists(path))
            {
                var order = JsonSerializer.Deserialize<List<string>>(File.ReadAllText(path))?
                    .Where(name => !string.IsNullOrWhiteSpace(name))
                    .Distinct(StringComparer.OrdinalIgnoreCase).ToList() ?? new List<string>();
                if (!File.Exists(order_path))
                    AtomicFileWrite.WriteText(order_path, JsonSerializer.Serialize(order));
                return order;
            }
        }
        catch (Exception ex)
        {
            System.Diagnostics.Debug.WriteLine(ex);
        }
        return new List<string>();
    }

    private static string section_identity(TreeViewItem section)
    {
        if (Equals(section?.Tag, group_tag))
            return "Other";
        if (Equals(section?.Tag, "MewMewAnonymousCode"))
            return "Anonymous Code...";
        if (Equals(section?.Tag, "MewMewCleanedResources"))
            return "Cleaned...";
        if (Equals(section?.Tag, "MewMewSourceStrings"))
            return "Mewsrc...";
        string name = section?.Header?.ToString()?.Trim() ?? string.Empty;
        if (name.Equals("Game objects", StringComparison.OrdinalIgnoreCase))
            return "Objects";
        if (name.Equals("Backgrounds & Tile sets", StringComparison.OrdinalIgnoreCase))
            return "Tile sets";
        return name;
    }

    internal static bool is_other_group(TreeViewItem item) => Equals(item?.Tag, group_tag);

    internal static bool is_technical_section(TreeViewItem item) =>
        item?.Tag is "MewMewAnonymousCode" or "MewMewCleanedResources" or "MewMewSourceStrings";

    internal static IEnumerable<TreeViewItem> sections(TreeViewItem root)
    {
        if (root == null)
            yield break;
        foreach (TreeViewItem item in root.Items.OfType<TreeViewItem>())
        {
            if (is_other_group(item))
            {
                foreach (TreeViewItem child in item.Items.OfType<TreeViewItem>())
                    yield return child;
            }
            else
                yield return item;
        }
    }

    internal static void remove_section(TreeViewItem root, TreeViewItem section)
    {
        if (root == null || section == null)
            return;
        if (root.Items.Contains(section))
            root.Items.Remove(section);
        else
        {
            var other = root.Items.OfType<TreeViewItem>().FirstOrDefault(is_other_group);
            if (other?.Items.Contains(section) == true)
                other.Items.Remove(section);
        }
    }

    internal static TreeViewItem category_parent(TreeViewItem root, TreeViewItem section)
    {
        if (root == null || section == null || root.Items.Contains(section))
            return root;
        return root.Items.OfType<TreeViewItem>().FirstOrDefault(item =>
            is_other_group(item) && item.Items.Contains(section)) ?? root;
    }

    internal static TreeViewItem reveal_section(TreeView tree, TreeViewItem root, TreeViewItem section)
    {
        if (tree == null || root == null || section == null)
            return null;
        root.IsExpanded = true;
        var parent = category_parent(root, section);
        if (!ReferenceEquals(parent, root))
        {
            if (AssetBrowserResourceNavigation.RevealChild(tree, root, parent) == null)
                return null;
            parent.IsExpanded = true;
        }
        return AssetBrowserResourceNavigation.RevealChild(tree, parent, section);
    }

    internal static bool highlight(MainWindow main, UndertaleResource resource)
    {
        if (main?.MainTree is not TreeView tree ||
            tree.Items.Count == 0 || tree.Items[0] is not TreeViewItem root)
            return false;
        var other = root.Items.OfType<TreeViewItem>().FirstOrDefault(is_other_group);
        if (other == null)
            return false;
        foreach (TreeViewItem section in other.Items.OfType<TreeViewItem>())
        {
            if (section.Visibility != Visibility.Visible)
                continue;
            TreeViewItem owner = section.ItemsSource != null && section.Items.Contains(resource)
                ? section : is_technical_section(section) && section.ItemsSource == null
                    ? section.Items.OfType<TreeViewItem>().FirstOrDefault(child =>
                        child.ItemsSource != null && child.Items.Contains(resource))
                    : null;
            if (owner == null)
                continue;
            if (reveal_section(tree, root, section) == null)
                return true;
            section.IsExpanded = true;
            if (!ReferenceEquals(owner, section))
            {
                if (AssetBrowserResourceNavigation.RevealChild(tree, section, owner) == null)
                    return true;
                owner.IsExpanded = true;
            }
            if (AssetBrowserResourceNavigation.RevealChild(tree, owner, resource) is TreeViewItem item)
            {
                item.IsSelected = true;
                main.Highlighted = resource;
                MainWindow.FindVisualChild<ScrollViewer>(tree)?.ScrollToHorizontalOffset(0);
            }
            return true;
        }
        return false;
    }

    internal static void attach(MainWindow main)
    {
        if (main?.MainTree is not TreeView tree)
            return;
        var state = states.GetValue(tree, _ => new State { Tree = tree, PreferredOrder = load_order() });
        if (state.Hooked)
            return;
        state.Hooked = true;
        register_drag_cancellation(tree, () => state.DragSection = null);
        tree.AddHandler(UIElement.PreviewMouseLeftButtonDownEvent,
            new MouseButtonEventHandler((_, e) =>
            {
                state.DragSection = is_drag_input_allowed(tree)
                    ? direct_section(state, e.OriginalSource as DependencyObject) : null;
                state.DragOrigin = e.GetPosition(tree);
            }), true);
        tree.AddHandler(UIElement.PreviewMouseLeftButtonUpEvent,
            new MouseButtonEventHandler((_, _) => state.DragSection = null), true);
        tree.AddHandler(UIElement.PreviewMouseMoveEvent,
            new MouseEventHandler((_, e) =>
            {
                TreeViewItem section = state.DragSection;
                if (e.LeftButton != MouseButtonState.Pressed || !is_drag_input_allowed(tree))
                {
                    state.DragSection = null;
                    return;
                }
                if (section == null)
                    return;
                Point point = e.GetPosition(tree);
                if (Math.Abs(point.X - state.DragOrigin.X) < SystemParameters.MinimumHorizontalDragDistance &&
                    Math.Abs(point.Y - state.DragOrigin.Y) < SystemParameters.MinimumVerticalDragDistance)
                    return;
                state.DragSection = null;
                var payload = new DataObject();
                payload.SetData(section_drag_format, section);
                e.Handled = true;
                try
                {
                    DragDrop.DoDragDrop(tree, payload, DragDropEffects.Move);
                }
                catch (Exception ex)
                {
                    System.Diagnostics.Debug.WriteLine(ex);
                }
            }), true);
        tree.AddHandler(UIElement.PreviewDragOverEvent,
            new DragEventHandler((_, e) =>
            {
                if (!e.Data.GetDataPresent(section_drag_format))
                    return;
                var target = direct_section(state, e.OriginalSource as DependencyObject);
                var source = e.Data.GetData(section_drag_format) as TreeViewItem;
                e.Effects = source != null && target != null && !ReferenceEquals(source, target) &&
                    state.Root?.Items.Contains(source) == true && e.AllowedEffects.HasFlag(DragDropEffects.Move)
                    ? DragDropEffects.Move : DragDropEffects.None;
                e.Handled = true;
            }), true);
        tree.AddHandler(UIElement.PreviewDropEvent,
            new DragEventHandler((_, e) =>
            {
                if (!e.Data.GetDataPresent(section_drag_format))
                    return;
                e.Handled = true;
                var source = e.Data.GetData(section_drag_format) as TreeViewItem;
                var target = direct_section(state, e.OriginalSource as DependencyObject);
                if (source == null || target == null || ReferenceEquals(source, target) ||
                    state.Root?.Items.Contains(source) != true || !e.AllowedEffects.HasFlag(DragDropEffects.Move))
                    return;
                var visible = state.Root.Items.OfType<TreeViewItem>().Where(item => item.IsVisible).ToList();
                if (!visible.Remove(source) || !visible.Contains(target))
                    return;
                var header = target.Template?.FindName("PART_Header", target) as FrameworkElement;
                double height = header?.ActualHeight > 0 ? header.ActualHeight : 22;
                bool after = e.GetPosition(target).Y >= height / 2;
                visible.Insert(visible.IndexOf(target) + (after ? 1 : 0), source);
                state.PreferredOrder = visible.Select(section_identity).Concat(state.PreferredOrder)
                    .Where(name => !string.IsNullOrWhiteSpace(name))
                    .Distinct(StringComparer.OrdinalIgnoreCase).ToList();
                try
                {
                    AtomicFileWrite.WriteText(order_path, JsonSerializer.Serialize(state.PreferredOrder));
                }
                catch (Exception ex)
                {
                    System.Diagnostics.Debug.WriteLine(ex);
                }
                apply_order(state);
                AssetBrowserTreeGuides.refresh(tree);
            }), true);
    }

    private static TreeViewItem direct_section(State state, DependencyObject visual)
    {
        for (DependencyObject current = visual; current != null;)
        {
            if (current is TreeViewItem section)
                return state.Root?.Items.Contains(section) == true && section.IsVisible && !help_menu.IsHelpNode(section) ? section : null;
            try
            {
                current = VisualTreeHelper.GetParent(current);
            }
            catch
            {
                return null;
            }
        }
        return null;
    }

    internal static void init(MainWindow main)
    {
        if (main?.Data == null || main.MainTree.Items.Count == 0 ||
            main.MainTree.Items[0] is not TreeViewItem root)
            return;
        attach(main);
        var state = states.GetValue(main.MainTree, _ => new State { Tree = main.MainTree, PreferredOrder = load_order() });
        if (!ReferenceEquals(state.Root, root))
        {
            restore(state);
            state.Root = root;
        }
        if (state.Other == null)
        {
            state.Other = new TreeViewItem
            {
                Header = "Other",
                Tag = group_tag,
                IsExpanded = false,
                HeaderTemplate = asset_browser_ui.make_collection_header()
            };
            AssetBrowserTreeGuides.mark_folder(state.Other);
            root.Items.Add(state.Other);
        }
        foreach (var section in root.Items.OfType<TreeViewItem>().Where(item =>
            (item is ResourceListTreeViewItem && categories.Contains(item.Header?.ToString() ?? "")) ||
            is_technical_section(item)).OrderBy(item => is_technical_section(item) ? rank(item) : 0).ToArray())
        {
            root.Items.Remove(section);
            int index = is_technical_section(section) ? state.Other.Items.Count :
                state.Other.Items.OfType<TreeViewItem>().TakeWhile(item => !is_technical_section(item)).Count();
            state.Other.Items.Insert(index, section);
        }
        apply_order(state);
        asset_browser_ui.ApplySectionIcons(root, item => item.Header?.ToString());
        AssetBrowserTreeGuides.refresh(main.MainTree);
    }

    internal static void remove(MainWindow main)
    {
        if (main?.MainTree is TreeView tree && states.TryGetValue(tree, out var state))
            restore(state);
    }

    private static void restore(State state)
    {
        if (state.Root != null && state.Other != null)
        {
            foreach (var section in state.Other.Items.OfType<TreeViewItem>().ToArray())
            {
                state.Other.Items.Remove(section);
                state.Root.Items.Add(section);
            }
            state.Root.Items.Remove(state.Other);
        }
        state.Other = null;
        state.Root = null;
        state.DragSection = null;
    }

    private static int rank(TreeViewItem item)
    {
        if (item.Tag is "MewMewAnonymousCode") return 180;
        if (item.Tag is "MewMewCleanedResources") return 190;
        if (item.Tag is "MewMewSourceStrings") return 200;
        return default_order.TryGetValue(section_identity(item), out int value) ? value * 10 : 165;
    }

    private static void apply_order(State state)
    {
        if (state.Root == null)
            return;
        var current = state.Root.Items.OfType<TreeViewItem>().ToArray();
        if (current.Length != state.Root.Items.Count)
            return;
        var preferred = state.PreferredOrder.Select((name, index) => (name, index))
            .ToDictionary(pair => pair.name, pair => pair.index, StringComparer.OrdinalIgnoreCase);
        var desired = current.OrderBy(item => help_menu.IsHelpNode(item) ? -1 : preferred.ContainsKey(section_identity(item)) ? 0 : 1)
            .ThenBy(item => preferred.TryGetValue(section_identity(item), out int value) ? value : rank(item))
            .ToArray();
        for (int i = 0; i < desired.Length; i++)
        {
            if (ReferenceEquals(state.Root.Items[i], desired[i]))
                continue;
            state.Root.Items.Remove(desired[i]);
            state.Root.Items.Insert(i, desired[i]);
        }
    }
}
