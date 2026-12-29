using System;
using System.Collections;
using System.Collections.Generic;
using System.ComponentModel;
using System.Linq;
using System.Runtime.CompilerServices;
using System.Text.Json;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Data;
using System.Windows.Input;
using System.Windows.Media;
using UndertaleModLib;
using UndertaleModLib.Models;
using UndertaleModLib.Util;

namespace UndertaleModTool;

internal static partial class AssetCollections
{
    internal static readonly AssetCollectionStore.Hooks StoreServices = new(GetOpenedGameFilePath, GetResourceName);
    private static readonly AssetBrowserThumbnails.Hooks ThumbnailServices = new(tag => (tag as AssetCollectionLeafTag)?.Resource, GetResourceSectionName);
    private static bool EnableNativeCategoryFolderPresentation => Settings.Instance.NativeCategoryFolders;
    private static bool AnyCategoryFolderPresentation => EnableNativeCategoryFolderPresentation || Settings.Instance.HierarchicalScripts;
    private static bool PresentNativeCategoryFolder(string category) => EnableNativeCategoryFolderPresentation ||
        (Settings.Instance.HierarchicalScripts && string.Equals(category, "Scripts", StringComparison.OrdinalIgnoreCase));

    private sealed class AssetCollectionNodeTag
    {
        public string CollectionName;
        public bool IsFavorites;
        public bool IsRecent;
        public bool IsCollectionsRoot;
    }
    private sealed class AssetCollectionLeafTag
    {
        public string CollectionName;
        public bool IsFavorites;
        public bool IsRecent;
        public object Resource;
        public AssetCollectionStore.Entry Entry;
    }
    private sealed class AssetCollectionTreeState
    {
        public UndertaleData Data;
        public TreeView Tree;
        public TreeViewItem Root;
        public TreeViewItem FavoritesSection;
        public TreeViewItem RecentSection;
        public TreeViewItem CollectionsSection;
        public string StoragePath;
        public AssetCollectionStore.Document Document;
        public bool DragHooked;
        public bool RecentSelectionHooked;
        public bool RecentRefreshQueued;
        public Dictionary<string, object> ResourceLookup;
        public Dictionary<string, UndertaleCode> FunctionCodeTargets;
        public Point DragStart;
        public object DragResource;
        public TreeViewItem DragCollectionItem;
        public AssetCollectionLeafTag ClipboardSource;
        public bool ClipboardCut;
        public HashSet<string> ExpandedCollectionPaths = new(StringComparer.OrdinalIgnoreCase);
        public NativeAssetCategoryMembershipCache NativeCategoryCache = new();
        public List<TreeViewItem> NativeFolderSections = new();
        public Dictionary<TreeViewItem, NativeCategoryView> NativeCategoryViews = new();
        public bool NativeFolderSourceRefreshQueued;
        public bool NativeAddInProgress;
        public bool ApplyingSearchExpansion;
    }
    private static readonly ConditionalWeakTable<TreeView, AssetCollectionTreeState> AssetCollectionTreeStates = new();
    private static readonly ConditionalWeakTable<TreeViewItem, object> NativeCategoryCollectionMenus = new();

    private static MainWindow GetMainWindow() => Application.Current?.MainWindow as MainWindow;
    private static string GetOpenedGameFilePath() => GetMainWindow()?.FilePath;
    private static string GetResourceName(object resource) => (resource as UndertaleNamedResource)?.Name?.Content;
    private static string GetResourceSectionName(TreeViewItem item) => item?.Header as string ?? "";
    private static MenuItem CreateMewMewContextMenuItem(string header) => new MenuItem { Header = header };

    private static void ShowMewMewMessage(Window owner, string message, string title, MessageBoxImage image)
    {
        if (owner != null)
        {
            if (image == MessageBoxImage.Error)
                owner.ShowError(message, title);
            else if (image == MessageBoxImage.Information)
                owner.ShowMessage(message, title);
            else
                owner.ShowWarning(message, title);
        }
    }

    private static MessageBoxResult ShowMewMewDialog(Window owner, string message, string title, MessageBoxButton buttons, MessageBoxImage image) =>
        owner == null ? MessageBoxResult.Cancel : buttons == MessageBoxButton.YesNoCancel
            ? owner.ShowQuestionWithCancel(message, image, title) : owner.ShowQuestion(message, image, title);

    private static AssetCollectionTreeState GetActiveAssetCollectionState() =>
        GetMainWindow()?.MainTree is TreeView tree && AssetCollectionTreeStates.TryGetValue(tree, out var state) ? state : null;

    internal static void RestoreNativeCategoryViews(MainWindow main)
    {
        if (main?.MainTree is TreeView tree && AssetCollectionTreeStates.TryGetValue(tree, out var state))
            RestoreNativeCategoryViews(state);
    }

    internal static void Remove(MainWindow main)
    {
        if (main?.MainTree is not TreeView tree || !AssetCollectionTreeStates.TryGetValue(tree, out var state))
            return;
        state.Document = null;
        RestoreNativeCategoryViews(state);
        if (state.Root != null)
        {
            foreach (var section in new[] { state.FavoritesSection, state.RecentSection, state.CollectionsSection })
                if (section != null)
                    state.Root.Items.Remove(section);
        }
        state.NativeCategoryCache.Clear();
        state.Data = null;
        state.StoragePath = null;
        state.Root = null;
        state.FavoritesSection = state.RecentSection = state.CollectionsSection = null;
        state.ResourceLookup = null;
        state.FunctionCodeTargets = null;
        state.DragResource = null;
        state.DragCollectionItem = null;
        state.ClipboardSource = null;
        state.ClipboardCut = false;
        state.ExpandedCollectionPaths.Clear();
    }

    internal static void init(MainWindow main)
    {
        if (main?.Data == null || main.MainTree.Items.Count == 0 || main.MainTree.Items[0] is not TreeViewItem root)
            return;
        var state = AssetCollectionTreeStates.GetValue(main.MainTree, _ => new AssetCollectionTreeState());
        string storagePath = AssetCollectionStore.GetStoragePath(StoreServices);
        if (!ReferenceEquals(state.Data, main.Data) || !ReferenceEquals(state.Root, root) ||
            !string.Equals(state.StoragePath, storagePath, StringComparison.OrdinalIgnoreCase))
        {
            Remove(main);
            state.Data = main.Data;
            state.Tree = main.MainTree;
            state.Root = root;
            state.StoragePath = storagePath;
            state.Document = AssetCollectionStore.Load(storagePath);
            state.FavoritesSection = new TreeViewItem
            {
                Header = "Favorites",
                Tag = new AssetCollectionNodeTag { IsFavorites = true, CollectionName = "Favorites" },
                IsExpanded = true,
                AllowDrop = true
            };
            state.RecentSection = new TreeViewItem
            {
                Header = "Recent",
                Tag = new AssetCollectionNodeTag { IsRecent = true, CollectionName = "Recent" },
                IsExpanded = true
            };
            state.CollectionsSection = new TreeViewItem
            {
                Header = "Collections",
                Tag = new AssetCollectionNodeTag { IsCollectionsRoot = true, CollectionName = "Collections" }
            };
            AssetBrowserTreeGuides.mark_folder(state.CollectionsSection);
            root.Items.Insert(0, state.FavoritesSection);
            root.Items.Insert(1, state.RecentSection);
            root.Items.Insert(2, state.CollectionsSection);
            init_tree_drag(state);
            init_recent_tracking(state);
        }
        foreach (var section in AssetBrowserOtherSection.sections(root).OfType<ResourceListTreeViewItem>())
            AssetBrowserThumbnails.apply_category(section, ThumbnailServices);
        RefreshAssetCollectionTree(state);
        AttachNativeCollectionActions(state);
        asset_browser_ui.ApplySectionIcons(root, GetResourceSectionName);
    }

    internal static bool IsCollectionsRoot(TreeViewItem item) => item?.Tag is AssetCollectionNodeTag { IsCollectionsRoot: true };

    internal static bool is_collection_section(TreeViewItem item) =>
        item?.Tag is AssetCollectionNodeTag;

    internal static bool is_native_folder_section(TreeView tree, TreeViewItem section) =>
        tree != null && section != null &&
        AssetCollectionTreeStates.TryGetValue(tree, out var state) &&
        state.NativeCategoryViews.ContainsKey(section);

    internal static void RecordRecent(object resource) =>
        RecordRecentAssetResource(GetActiveAssetCollectionState(), resource);

    internal static void apply_resource_renames(UndertaleData data,
        IEnumerable<(object Resource, string OldName, string NewName)> renames,
        IReadOnlyDictionary<string, object> previous_lookup = null, string committedWorkspace = null)
    {
        try
        {
            var application = Application.Current;
            if (application == null || data == null || renames == null)
                return;
            var snapshot = renames.ToArray();
            if (snapshot.Length == 0)
                return;
            if (!application.Dispatcher.CheckAccess())
            {
                application.Dispatcher.BeginInvoke(new Action(() => apply_resource_renames(data, snapshot, previous_lookup, committedWorkspace)));
                return;
            }

            var state = GetActiveAssetCollectionState();
            if (state?.Document == null || !ReferenceEquals(state.Data, data) ||
                !ReferenceEquals(GetMainWindow()?.Data, data) ||
                !string.Equals(state.StoragePath, AssetCollectionStore.GetStoragePath(StoreServices),
                    StringComparison.OrdinalIgnoreCase))
                return;

            var lookup = AssetCollectionStore.make_lookup(data, StoreServices);
            var replacements = new Dictionary<string, AssetCollectionStore.Entry>(StringComparer.OrdinalIgnoreCase);
            foreach (var rename in snapshot)
            {
                var entry = AssetCollectionStore.MakeEntry(rename.Resource, StoreServices);
                if (string.IsNullOrWhiteSpace(rename.OldName) || entry == null ||
                    !string.Equals(entry.Name, rename.NewName, StringComparison.Ordinal) ||
                    !ReferenceEquals(AssetCollectionStore.find_entry(lookup, entry), rename.Resource))
                {
                    if (previous_lookup != null)
                        throw new InvalidOperationException();
                    continue;
                }
                var old = new AssetCollectionStore.Entry { Type = entry.Type, Name = rename.OldName };
                string key = asset_folders.ResourceKey(old);
                if (previous_lookup != null)
                {
                    if (!previous_lookup.TryGetValue(key, out object previous) ||
                        !ReferenceEquals(previous, rename.Resource) || replacements.ContainsKey(key))
                        throw new InvalidOperationException();
                }
                else
                {
                    object occupant = AssetCollectionStore.find_entry(lookup, old);
                    if (occupant != null && !ReferenceEquals(occupant, rename.Resource))
                        continue;
                }
                replacements[key] = entry;
            }
            if (replacements.Count == 0)
                return;

            var candidate = JsonSerializer.Deserialize<AssetCollectionStore.Document>(
                JsonSerializer.Serialize(state.Document));
            bool changed = NativeAssetFolderAssignment.RemapEntries(candidate.Favorites, replacements);
            changed |= NativeAssetFolderAssignment.RemapEntries(candidate.Recent, replacements);
            foreach (var definition in candidate.Collections)
                changed |= NativeAssetFolderAssignment.RemapEntries(definition.Entries, replacements);
            if (changed)
            {
                NativeAssetFolderPortableIO.SaveLocalDocument(state.StoragePath, candidate);
                state.Document = candidate;
                state.NativeCategoryCache.Clear();
                RefreshAssetCollectionTree(state);
            }
            string winPath = GetOpenedGameFilePath();
            if (committedWorkspace != null && can_sync_folders(winPath, committedWorkspace) &&
                !Collaboration.CollaborationDraftStore.Read(committedWorkspace)
                    .Any(draft => draft.Resources.Any(Collaboration.ProjectState.IsNativeFolderLayoutPath)))
            {
                var expected = Collaboration.WinTracking.GetNativeFolderBaseline(winPath);
                if (FolderSync.RemapResourceNames(committedWorkspace, expected, replacements, out var updated))
                    Collaboration.WinTracking.MarkNativeFolderPublished(winPath, expected, updated, committedWorkspace);
            }
        }
        catch (Exception ex)
        {
            error_log.Report("Native folder resource assignment failed: ", ex, showInOutput: true);
        }
    }

    private static void SaveAssetCollectionChanges(AssetCollectionTreeState state, bool nativeFoldersChanged = true)
    {
        if (state?.Document == null || string.IsNullOrWhiteSpace(state.StoragePath))
            return;
        try
        {
            NativeAssetFolderPortableIO.SaveLocalDocument(state.StoragePath, state.Document);
        }
        catch (Exception ex)
        {
            ShowMewMewMessage(GetMainWindow(),
                asset_browser_text.format("The local Asset Browser folder metadata could not be saved.\n\n") +
                ex.Message, asset_browser_text.format("Asset Browser folder"), MessageBoxImage.Error);
        }
    }


    internal static bool highlight_resource(UndertaleModTool.MainWindow main, object resource)
    {
        if (main?.MainTree is not TreeView tree ||
            resource is not UndertaleResource ||
            !AssetCollectionTreeStates.TryGetValue(tree, out var state) ||
            !ReferenceEquals(state.Data, main.Data))
            return false;
        if (state.NativeAddInProgress)
            return true;

        foreach (var category in state.NativeCategoryViews.Values)
        {
            if (category.Section.Visibility != Visibility.Visible ||
                !ReferenceEquals(category.Section.ItemsSource, category.Display) ||
                category.OriginalSourceCollection is not IList source || !source.Contains(resource))
                continue;

            try
            {
                TreeViewItem parent = category.Section;
                var folder = category.Folders.FirstOrDefault(pair => pair.View.Contains(resource));
                if (folder.Item != null)
                    parent = folder.Item;
                else if (!category.Display.Contains(resource))
                    return true;

                state.Root.IsExpanded = true;
                TreeViewItem section = AssetBrowserOtherSection.reveal_section(tree, state.Root, category.Section);
                if (section == null)
                    return true;
                section.IsExpanded = true;

                if (parent != section && parent.Tag is AssetCollectionNodeTag tag)
                {
                    string[] parts = tag.CollectionName.Split('/');
                    string path = parts[0];
                    TreeViewItem current = section;
                    for (int i = 1; i < parts.Length; i++)
                    {
                        path += "/" + parts[i];
                        var child = category.Folders.FirstOrDefault(pair =>
                            pair.Item.Tag is AssetCollectionNodeTag node &&
                            string.Equals(node.CollectionName, path, StringComparison.OrdinalIgnoreCase)).Item;
                        if (child == null)
                            return true;
                        current = AssetBrowserResourceNavigation.RevealChild(tree, current, child);
                        if (current == null)
                            return true;
                        current.IsExpanded = true;
                    }
                    parent = current;
                }

                TreeViewItem item = AssetBrowserResourceNavigation.RevealChild(tree, parent, resource);
                if (item != null)
                {
                    item.IsSelected = true;
                    main.Highlighted = resource;
                    MainWindow.FindVisualChild<ScrollViewer>(tree)?.ScrollToHorizontalOffset(0);
                }
            }
            catch (Exception ex)
            {
                System.Diagnostics.Debug.WriteLine(ex);
            }
            return true;
        }
        return false;
    }

    private static void AttachNativeCollectionActions(AssetCollectionTreeState state)
    {
        if (state?.Root == null)
            return;
        foreach (var nativeSection in AssetBrowserOtherSection.sections(state.Root).OfType<UndertaleModTool.ResourceListTreeViewItem>())
        {
            TreeViewItem section = nativeSection;
            if (NativeCategoryCollectionMenus.TryGetValue(section, out _))
                continue;
            string category = GetResourceSectionName(nativeSection)?.Trim();
            if (string.IsNullOrEmpty(category) ||
                category is "Favorites" or "Recent" or "Collections" ||
                category.Contains('/') || category.Contains('\\') ||
                nativeSection.ItemsSource is not System.ComponentModel.ICollectionView ||
                (section.ContextMenu == null && !PresentNativeCategoryFolder(category)))
                continue;
            NativeCategoryCollectionMenus.Add(section, new object());
            string captured = category;
            section.ContextMenu ??= new ContextMenu();
            section.ContextMenuOpening += (_, args) =>
            {
                DependencyObject cursor = args.OriginalSource as DependencyObject;
                while (cursor != null)
                {
                    if (cursor is TreeViewItem found && !ReferenceEquals(found, section))
                        return;
                    if (ReferenceEquals(cursor, section))
                        break;
                    try
                    {
                        cursor = VisualTreeHelper.GetParent(cursor);
                    }
                    catch
                    {
                        break;
                    }
                }
                ContextMenu menu = section.ContextMenu ??= new ContextMenu();
                foreach (var previous in menu.Items.OfType<FrameworkElement>()
                    .Where(item => Equals(item.Tag, "MewMewNewFolderInCategory") ||
                        Equals(item.Tag, "MewMewNewFolderInCategorySeparator")).ToArray())
                    menu.Items.Remove(previous);
                bool deny = create_rules.DeniesNativeAdd(nativeSection);
                foreach (MenuItem nativeAdd in menu.Items.OfType<MenuItem>()
                    .Where(x => string.Equals(x.Header?.ToString(), "Add", StringComparison.Ordinal)))
                    nativeAdd.Visibility = deny ? Visibility.Collapsed : Visibility.Visible;
                if (state.Document == null || !PresentNativeCategoryFolder(GetResourceSectionName(nativeSection)))
                    return;
                var create = CreateMewMewContextMenuItem("New Folder…");
                create.Tag = "MewMewNewFolderInCategory";
                create.Click += (_, _) => CreateAssetCollectionFromPrompt(state, null, GetResourceSectionName(nativeSection));
                if (menu.Items.Count > 0)
                    menu.Items.Add(new Separator { Tag = "MewMewNewFolderInCategorySeparator" });
                menu.Items.Add(create);
            };
        }
    }

    internal static object get_selected_resource(object selected)
    {
        if (selected is UndertaleNamedResource named)
            return named;
        if (selected is TreeViewItem item)
        {
            if (item.Tag is AssetCollectionLeafTag leaf)
                return leaf.Resource as UndertaleNamedResource;
            if (item.DataContext is UndertaleNamedResource dataNamed)
                return dataNamed;
        }
        return null;
    }

    private static string GetAssetCollectionEntryKey(AssetCollectionStore.Entry entry)
        => entry == null ? string.Empty : (entry.Type ?? string.Empty) + "\0" + (entry.Name ?? string.Empty);

    private static void queue_recent_refresh(AssetCollectionTreeState state)
    {
        if (state?.RecentSection == null || state.RecentRefreshQueued)
            return;
        state.RecentRefreshQueued = true;
        var data = state.Data;
        state.RecentSection.Dispatcher.BeginInvoke(new Action(() =>
        {
            state.RecentRefreshQueued = false;
            if (ReferenceEquals(state.Data, data))
                refresh_recent(state);
        }), System.Windows.Threading.DispatcherPriority.Background);
    }

    private static void RecordRecentAssetResource(AssetCollectionTreeState state, object resource)
    {
        if (state?.Document == null || resource is not UndertaleNamedResource)
            return;
        AssetCollectionStore.Entry entry = AssetCollectionStore.MakeEntry(resource, StoreServices);
        if (entry == null)
            return;

        state.Document.Recent ??= new List<AssetCollectionStore.Entry>();
        bool alreadyFirst = state.Document.Recent.Count > 0 && AssetCollectionStore.EntryMatches(state.Document.Recent[0], resource, StoreServices);
        if (alreadyFirst)
        {
            state.ResourceLookup ??= new Dictionary<string, object>(StringComparer.OrdinalIgnoreCase);
            state.ResourceLookup[GetAssetCollectionEntryKey(entry)] = resource;
            return;
        }

        state.Document.Recent.RemoveAll(candidate => AssetCollectionStore.EntryMatches(candidate, resource, StoreServices));
        state.Document.Recent.Insert(0, entry);
        if (state.Document.Recent.Count > 20)
            state.Document.Recent.RemoveRange(20, state.Document.Recent.Count - 20);
        state.ResourceLookup ??= new Dictionary<string, object>(StringComparer.OrdinalIgnoreCase);
        state.ResourceLookup[GetAssetCollectionEntryKey(entry)] = resource;
        AssetCollectionStore.Save(state.StoragePath, state.Document);
        queue_recent_refresh(state);
    }

    private static void init_recent_tracking(AssetCollectionTreeState state)
    {
        if (state?.Tree == null || state.RecentSelectionHooked)
            return;
        state.RecentSelectionHooked = true;
        state.Tree.SelectedItemChanged += (_, e) =>
        {
            if (e.NewValue is TreeViewItem item &&
                item.Tag is AssetCollectionLeafTag shortcut)
            {
                if (shortcut.Resource is UndertaleNamedResource &&
                    GetMainWindow() is MainWindow main)
                    main.Highlighted = shortcut.Resource;
                return;
            }
            object resource = get_selected_resource(e.NewValue);
            if (resource != null)
                RecordRecentAssetResource(state, resource);
        };
    }

    private static DependencyObject GetCollectionInputParent(DependencyObject current)
    {
        if (current is FrameworkContentElement content)
            return content.Parent ?? ContentOperations.GetParent(content);
        if (current is ContentElement element)
            return ContentOperations.GetParent(element);
        try
        {
            return VisualTreeHelper.GetParent(current) ?? LogicalTreeHelper.GetParent(current);
        }
        catch
        {
            return LogicalTreeHelper.GetParent(current);
        }
    }

    private static bool get_drop_target(
        DependencyObject visual, out string folderPath, out bool favorites)
    {
        folderPath = null;
        favorites = false;
        for (DependencyObject current = visual; current != null;)
        {
            if (current is TreeViewItem item && item.Tag is AssetCollectionNodeTag node)
            {
                if (node.IsRecent || node.IsCollectionsRoot)
                    return false;
                if (node.IsFavorites)
                {
                    folderPath = "Favorites";
                    favorites = true;
                    return true;
                }
                if (!string.IsNullOrEmpty(node.CollectionName))
                {
                    folderPath = node.CollectionName;
                    return true;
                }
            }
            try
            {
                current = GetCollectionInputParent(current);
            }
            catch
            {
                break;
            }
        }
        return false;
    }

    private static TreeViewItem FindNearestCollectionRow(DependencyObject visual)
    {
        for (DependencyObject current = visual; current != null;)
        {
            if (current is TreeViewItem item)
                return item;
            try
            {
                current = GetCollectionInputParent(current);
            }
            catch
            {
                return null;
            }
        }
        return null;
    }

    private static bool get_virtual_node(
        DependencyObject visual, out TreeViewItem node)
    {
        node = FindNearestCollectionRow(visual);
        if (node?.Tag is AssetCollectionNodeTag or AssetCollectionLeafTag)
            return true;
        node = null;
        return false;
    }

    private static AssetCollectionLeafTag find_leaf(
        AssetCollectionTreeState state, TreeViewItem row)
    {
        if (row?.Tag is AssetCollectionLeafTag shortcut)
            return shortcut;
        if (row == null || state?.Document == null ||
            ItemsControl.ItemsControlFromItemContainer(row) is not TreeViewItem parent ||
            parent.Tag is not AssetCollectionNodeTag folder ||
            folder.IsFavorites || folder.IsRecent || folder.IsCollectionsRoot ||
            parent.ItemContainerGenerator.ItemFromContainer(row) is not UndertaleNamedResource resource)
            return null;

        if (!state.NativeCategoryViews.Values.Any(category =>
            category.Folders.Any(pair => ReferenceEquals(pair.Item, parent) &&
                ReferenceEquals(pair.View, parent.ItemsSource))))
            return null;

        var definition = state.Document.Collections.FirstOrDefault(candidate =>
            string.Equals(candidate.Name, folder.CollectionName, StringComparison.OrdinalIgnoreCase));
        var entry = definition?.Entries.FirstOrDefault(candidate =>
            AssetCollectionStore.EntryMatches(candidate, resource, StoreServices));
        return entry == null ? null : new AssetCollectionLeafTag
        {
            CollectionName = folder.CollectionName,
            Resource = resource,
            Entry = entry
        };
    }

    private static bool CanReturnToNativeCategory(AssetCollectionTreeState state,
        AssetCollectionLeafTag source, TreeViewItem target)
    {
        if (state?.Document == null || source == null || source.IsFavorites ||
            source.IsRecent || source.Entry == null || source.Resource is not UndertaleNamedResource ||
            target == null || !state.NativeCategoryViews.Values.Any(view =>
                ReferenceEquals(view.Section, target) && ReferenceEquals(target.ItemsSource, view.Display)))
            return false;

        string category = GetNativeCollectionCategory(state, source.CollectionName);
        return category != null &&
            string.Equals(category, GetResourceSectionName(target), StringComparison.OrdinalIgnoreCase) &&
            GetReorderableCollectionEntries(state, source)?.Any(entry =>
                AssetCollectionStore.EntryMatches(entry, source.Resource, StoreServices)) == true &&
            can_place_in_folder(state, source.Resource, source.CollectionName);
    }

    private static bool ReturnToNativeCategory(AssetCollectionTreeState state,
        AssetCollectionLeafTag source, TreeViewItem target)
    {
        if (!CanReturnToNativeCategory(state, source, target))
            return false;

        clear_old_folders(state, source.Resource, source.CollectionName);
        SaveAssetCollectionChanges(state);
        RefreshAssetCollectionTree(state);
        return true;
    }

    private const string CollectionOrderDragFormat = "MewMewCollectionOrderRow";

    private static string ParentCollectionPath(string path)
    {
        int slash = path?.LastIndexOf('/') ?? -1;
        return slash < 0 ? "" : path.Substring(0, slash);
    }

    private static List<AssetCollectionStore.Entry> GetReorderableCollectionEntries(
        AssetCollectionTreeState state, AssetCollectionLeafTag tag)
    {
        if (tag == null || tag.IsRecent || state?.Document == null)
            return null;
        if (tag.IsFavorites)
            return state.Document.Favorites;
        return state.Document.Collections.FirstOrDefault(definition =>
            string.Equals(definition.Name, tag.CollectionName, StringComparison.OrdinalIgnoreCase))?.Entries;
    }

    private static bool CanReorderCollectionRows(
        AssetCollectionTreeState state, TreeViewItem source, TreeViewItem target)
    {
        if (state?.Document == null || source == null || target == null ||
            ReferenceEquals(source, target))
            return false;
        if (find_leaf(state, source) is AssetCollectionLeafTag sourceLeaf &&
            find_leaf(state, target) is AssetCollectionLeafTag targetLeaf)
        {
            if (sourceLeaf.IsRecent || targetLeaf.IsRecent ||
                sourceLeaf.IsFavorites != targetLeaf.IsFavorites ||
                !string.Equals(sourceLeaf.CollectionName, targetLeaf.CollectionName,
                    StringComparison.OrdinalIgnoreCase))
                return false;
            var entries = GetReorderableCollectionEntries(state, sourceLeaf);
            return AssetCollectionShortcutMove.CanReorder(entries, sourceLeaf.Entry, targetLeaf.Entry,
                EquivalentCollectionEntries);
        }
        if (source.Tag is AssetCollectionNodeTag sourceFolder &&
            target.Tag is AssetCollectionNodeTag targetFolder)
        {
            if (sourceFolder.IsFavorites || sourceFolder.IsRecent || sourceFolder.IsCollectionsRoot ||
                targetFolder.IsFavorites || targetFolder.IsRecent || targetFolder.IsCollectionsRoot ||
                string.IsNullOrWhiteSpace(sourceFolder.CollectionName) ||
                string.IsNullOrWhiteSpace(targetFolder.CollectionName) ||
                !string.Equals(ParentCollectionPath(sourceFolder.CollectionName),
                    ParentCollectionPath(targetFolder.CollectionName),
                    StringComparison.OrdinalIgnoreCase))
                return false;
            return state.Document.Collections.Any(definition =>
                string.Equals(definition.Name, sourceFolder.CollectionName, StringComparison.OrdinalIgnoreCase) ||
                definition.Name.StartsWith(sourceFolder.CollectionName + "/", StringComparison.OrdinalIgnoreCase)) &&
                state.Document.Collections.Any(definition =>
                    string.Equals(definition.Name, targetFolder.CollectionName, StringComparison.OrdinalIgnoreCase) ||
                    definition.Name.StartsWith(targetFolder.CollectionName + "/", StringComparison.OrdinalIgnoreCase));
        }
        return false;
    }

    private static bool CanNestCollectionRow(
        AssetCollectionTreeState state, TreeViewItem source, TreeViewItem target)
    {
        if (state?.Document?.Collections == null ||
            source?.Tag is not AssetCollectionNodeTag moving ||
            target?.Tag is not AssetCollectionNodeTag parent ||
            moving.IsFavorites || moving.IsRecent || moving.IsCollectionsRoot ||
            parent.IsFavorites || parent.IsRecent || parent.IsCollectionsRoot ||
            string.IsNullOrWhiteSpace(moving.CollectionName) ||
            string.IsNullOrWhiteSpace(parent.CollectionName))
            return false;

        return AssetCollectionHierarchyMove.plan(
            state.Document.Collections.Select(definition => definition.Name),
            moving.CollectionName, parent.CollectionName,
            path => GetNativeCollectionCategory(state, path),
            out _, out _);
    }

    private static bool NestCollectionRow(
        AssetCollectionTreeState state, TreeViewItem source, TreeViewItem target)
    {
        if (!CanNestCollectionRow(state, source, target))
            return false;
        var moving = (AssetCollectionNodeTag)source.Tag;
        var parent = (AssetCollectionNodeTag)target.Tag;
        var definitions = state.Document.Collections;
        if (!AssetCollectionHierarchyMove.plan(
                definitions.Select(definition => definition.Name),
                moving.CollectionName, parent.CollectionName,
                path => GetNativeCollectionCategory(state, path),
                out var replacements, out _))
            return false;

        string newRoot = parent.CollectionName + "/" +
            moving.CollectionName.Substring(moving.CollectionName.LastIndexOf('/') + 1);
        bool nativeFoldersChanged = replacements.Any(pair =>
            GetNativeCollectionCategory(state, pair.Key) != null ||
            GetNativeCollectionCategory(state, pair.Value) != null);

        var moved = definitions.Where(definition =>
            replacements.ContainsKey(definition.Name)).ToList();
        var remaining = definitions.Where(definition =>
            !replacements.ContainsKey(definition.Name)).ToList();
        int parentIndex = remaining.FindLastIndex(definition =>
            string.Equals(definition.Name, parent.CollectionName,
                StringComparison.OrdinalIgnoreCase) ||
            definition.Name.StartsWith(parent.CollectionName + "/",
                StringComparison.OrdinalIgnoreCase));
        if (parentIndex < 0)
            return false;

        foreach (var definition in moved)
            definition.Name = replacements[definition.Name];
        remaining.InsertRange(parentIndex + 1, moved);
        definitions.Clear();
        definitions.AddRange(remaining);

        string[] expanded = state.ExpandedCollectionPaths.ToArray();
        foreach (string path in expanded)
        {
            string remapped = AssetCollectionHierarchyMove.RemapExpandedPath(
                path, moving.CollectionName, newRoot);
            if (!string.Equals(path, remapped, StringComparison.Ordinal))
            {
                state.ExpandedCollectionPaths.Remove(path);
                state.ExpandedCollectionPaths.Add(remapped);
            }
        }
        ExpandAssetCollectionAncestors(state, newRoot);
        SaveAssetCollectionChanges(state, nativeFoldersChanged);
        RefreshAssetCollectionTree(state);
        return true;
    }

    private static bool IsInsideCollectionDropZone(TreeViewItem target, DragEventArgs args)
    {
        FrameworkElement header = target.Template?.FindName("PART_Header", target) as FrameworkElement;
        double height = header?.ActualHeight > 0 ? header.ActualHeight : 22.0;
        double y = args.GetPosition(target).Y;
        return y >= height * 0.25 && y <= height * 0.75;
    }

    private static bool CanDropCollectionRows(
        AssetCollectionTreeState state, TreeViewItem source,
        TreeViewItem target, DragEventArgs args)
    {
        if (source?.Tag is AssetCollectionNodeTag && target?.Tag is AssetCollectionNodeTag)
            return IsInsideCollectionDropZone(target, args)
                ? CanNestCollectionRow(state, source, target)
                : CanReorderCollectionRows(state, source, target);
        return CanReorderCollectionRows(state, source, target);
    }

    private static bool DropCollectionRows(
        AssetCollectionTreeState state, TreeViewItem source,
        TreeViewItem target, DragEventArgs args)
    {
        if (!CanDropCollectionRows(state, source, target, args))
            return false;
        if (source.Tag is AssetCollectionNodeTag && target.Tag is AssetCollectionNodeTag &&
            IsInsideCollectionDropZone(target, args))
            return NestCollectionRow(state, source, target);
        return ReorderCollectionRows(state, source, target,
            DropAfterCollectionRow(target, args));
    }

    private static bool ReorderCollectionRows(
        AssetCollectionTreeState state, TreeViewItem source, TreeViewItem target, bool after)
    {
        if (!CanReorderCollectionRows(state, source, target))
            return false;
        if (find_leaf(state, source) is AssetCollectionLeafTag sourceLeaf &&
            find_leaf(state, target) is AssetCollectionLeafTag targetLeaf)
        {
            var entries = GetReorderableCollectionEntries(state, sourceLeaf);
            if (!AssetCollectionShortcutMove.reorder(entries, sourceLeaf.Entry, targetLeaf.Entry,
                EquivalentCollectionEntries, after))
                return false;
            SaveAssetCollectionChanges(state,
                !sourceLeaf.IsFavorites &&
                GetNativeCollectionCategory(state, sourceLeaf.CollectionName) != null);
            RefreshAssetCollectionTree(state);
            return true;
        }
        var sourceFolder = (AssetCollectionNodeTag)source.Tag;
        var targetFolder = (AssetCollectionNodeTag)target.Tag;
        var definitions = state.Document.Collections;
        var moving = definitions.Where(definition =>
            string.Equals(definition.Name, sourceFolder.CollectionName, StringComparison.OrdinalIgnoreCase) ||
            definition.Name.StartsWith(sourceFolder.CollectionName + "/", StringComparison.OrdinalIgnoreCase)).ToList();
        if (moving.Count == 0)
            return false;
        var remaining = definitions.Where(definition => !moving.Contains(definition)).ToList();
        var targetIndices = remaining.Select((definition, index) => (definition, index))
            .Where(entry => string.Equals(entry.definition.Name, targetFolder.CollectionName,
                StringComparison.OrdinalIgnoreCase) ||
                entry.definition.Name.StartsWith(targetFolder.CollectionName + "/",
                    StringComparison.OrdinalIgnoreCase))
            .Select(entry => entry.index).ToArray();
        if (targetIndices.Length == 0)
            return false;
        int insertIndex = after ? targetIndices.Max() + 1 : targetIndices.Min();
        remaining.InsertRange(insertIndex, moving);
        definitions.Clear();
        definitions.AddRange(remaining);
        SaveAssetCollectionChanges(state,
            GetNativeCollectionCategory(state, sourceFolder.CollectionName) != null);
        RefreshAssetCollectionTree(state);
        return true;
    }

    private static bool EquivalentCollectionEntries(AssetCollectionStore.Entry left, AssetCollectionStore.Entry right) =>
        left != null && right != null &&
        string.Equals(left.Type, right.Type, StringComparison.OrdinalIgnoreCase) &&
        string.Equals(left.Name, right.Name, StringComparison.OrdinalIgnoreCase);

    private static bool CanMoveAssetCollectionShortcut(
        AssetCollectionTreeState state, AssetCollectionLeafTag source, string destinationPath)
    {
        if (state?.Document?.Collections == null || source?.IsRecent == true ||
            source?.IsFavorites == true || source?.Entry == null ||
            source?.Resource is not UndertaleNamedResource ||
            string.IsNullOrWhiteSpace(source.CollectionName) ||
            string.IsNullOrWhiteSpace(destinationPath) ||
            string.Equals(source.CollectionName, destinationPath, StringComparison.OrdinalIgnoreCase))
            return false;

        var original = state.Document.Collections.FirstOrDefault(definition =>
            string.Equals(definition.Name, source.CollectionName, StringComparison.OrdinalIgnoreCase));
        return original?.Entries != null &&
            AssetCollectionStore.ContainsEntry(original.Entries, source.Resource, StoreServices) &&
            can_place_in_folder(state, source.Resource, destinationPath);
    }

    private static bool MoveAssetCollectionShortcut(
        AssetCollectionTreeState state, AssetCollectionLeafTag source, string destinationPath)
    {
        if (!CanMoveAssetCollectionShortcut(state, source, destinationPath))
            return false;

        var original = state.Document.Collections.First(definition =>
            string.Equals(definition.Name, source.CollectionName, StringComparison.OrdinalIgnoreCase));
        var destination = state.Document.Collections.FirstOrDefault(definition =>
            string.Equals(definition.Name, destinationPath, StringComparison.OrdinalIgnoreCase));
        bool createdDestination = destination == null;
        if (createdDestination)
        {
            destination = new AssetCollectionStore.Definition { Name = destinationPath };
            state.Document.Collections.Add(destination);
        }

        bool targetNative = GetNativeCollectionCategory(state, destinationPath) != null;
        bool sourceNative = GetNativeCollectionCategory(state, source.CollectionName) != null;
        bool moved = AssetCollectionShortcutMove.move(
            original.Entries, destination.Entries,
            original.Entries.First(entry => AssetCollectionStore.EntryMatches(entry, source.Resource, StoreServices)),
            EquivalentCollectionEntries,
            targetNative
                ? () => clear_old_folders(state, source.Resource, destinationPath)
                : null);
        if (!moved)
        {
            if (createdDestination)
                state.Document.Collections.Remove(destination);
            return false;
        }

        ExpandAssetCollectionAncestors(state, destinationPath);
        SaveAssetCollectionChanges(state, sourceNative || targetNative);
        RefreshAssetCollectionTree(state);
        return true;
    }

    private static bool DropAfterCollectionRow(TreeViewItem target, DragEventArgs args)
    {
        FrameworkElement header = target.Template?.FindName("PART_Header", target) as FrameworkElement;
        double height = header?.ActualHeight > 0 ? header.ActualHeight : 22.0;
        return args.GetPosition(target).Y > height / 2;
    }

    private static bool HandleCollectionClipboard(AssetCollectionTreeState state, KeyEventArgs e)
    {
        if (e.Handled || Keyboard.Modifiers != ModifierKeys.Control ||
            e.Key is not (Key.C or Key.X or Key.V) ||
            !state.Tree.IsKeyboardFocusWithin || GetMainWindow() is not MainWindow main ||
            !main.IsEnabled || !ReferenceEquals(state.Data, main.Data) || state.Document == null ||
            Keyboard.FocusedElement is System.Windows.Controls.Primitives.TextBoxBase or PasswordBox)
            return false;

        var row = FindNearestCollectionRow(e.OriginalSource as DependencyObject);
        if (e.Key is Key.C or Key.X)
        {
            var leaf = find_leaf(state, row);
            if (leaf == null || leaf.IsFavorites || leaf.IsRecent || leaf.Entry == null ||
                leaf.Resource is not UndertaleNamedResource || string.IsNullOrWhiteSpace(leaf.CollectionName))
                return false;
            if (!e.IsRepeat)
            {
                state.ClipboardSource = leaf;
                state.ClipboardCut = e.Key == Key.X;
            }
            return true;
        }

        var source = state.ClipboardSource;
        if (source == null || row?.Tag is not AssetCollectionNodeTag folder || folder.IsFavorites ||
            folder.IsRecent || folder.IsCollectionsRoot || string.IsNullOrWhiteSpace(folder.CollectionName))
            return false;
        if (e.IsRepeat)
            return true;

        string path = folder.CollectionName;
        var current = AssetCollectionStore.make_lookup(state.Data, StoreServices);
        var entry = AssetCollectionStore.MakeEntry(source.Resource, StoreServices);
        if (entry == null || !ReferenceEquals(AssetCollectionStore.find_entry(current, entry), source.Resource) ||
            !CanMoveAssetCollectionShortcut(state, source, path))
            return true;
        var destination = state.Document.Collections.FirstOrDefault(definition =>
            string.Equals(definition.Name, path, StringComparison.OrdinalIgnoreCase));
        if (AssetCollectionStore.ContainsEntry(destination?.Entries, source.Resource, StoreServices))
            return true;

        if (state.ClipboardCut)
        {
            if (MoveAssetCollectionShortcut(state, source, path))
            {
                state.ClipboardSource = null;
                state.ClipboardCut = false;
            }
        }
        else if (NativeAssetFolderAssignment.CanCopyToFolder(state.Document.Collections, entry, path,
            candidate => GetNativeCollectionCategory(state, candidate)))
        {
            AddResourceToAssetCollection(state, source.Resource, path, false);
        }
        else
        {
            ShowMewMewMessage(main, "This resource already has a native folder. Use Cut to move it.",
                asset_browser_text.format("Asset Browser folder"), MessageBoxImage.Information);
        }
        return true;
    }

    private static void init_tree_drag(AssetCollectionTreeState state)
    {
        if (state?.Tree == null || state.DragHooked)
            return;
        state.DragHooked = true;
        AssetBrowserOtherSection.register_drag_cancellation(state.Tree, () =>
        {
            state.DragResource = null;
            state.DragCollectionItem = null;
        });

        state.Tree.PreviewKeyDown += (sender, e) =>
        {
            if (HandleCollectionClipboard(state, e))
            {
                e.Handled = true;
                return;
            }
            if (e.Key == Key.Delete &&
                get_virtual_node(
                    e.OriginalSource as DependencyObject, out _))
                e.Handled = true;
        };
        state.Tree.PreviewKeyUp += (_, e) =>
        {
            if (!get_virtual_node(
                    e.OriginalSource as DependencyObject, out TreeViewItem item))
                return;
            if (e.Key == Key.Delete)
            {
                e.Handled = true;
                return;
            }
            if (e.Key != Key.Return)
                return;
            e.Handled = true;
            if (item.Tag is AssetCollectionLeafTag leaf)
            {
                if (leaf.Resource != null)
                    OpenAssetCollectionResource(state, leaf.Resource);
            }
            else if (item.Tag is AssetCollectionNodeTag)
                item.IsExpanded = !item.IsExpanded;
        };
        state.Tree.PreviewDragOver += (_, e) =>
        {
            if (e.Data.GetDataPresent(CollectionOrderDragFormat))
            {
                var sourceRow = e.Data.GetData(CollectionOrderDragFormat) as TreeViewItem;
                TreeViewItem targetRow = FindNearestCollectionRow(e.OriginalSource as DependencyObject);
                if (e.AllowedEffects.HasFlag(DragDropEffects.Move) &&
                    targetRow != null && CanDropCollectionRows(state, sourceRow, targetRow, e))
                {
                    e.Effects = DragDropEffects.Move;
                    e.Handled = true;
                    return;
                }
                if (sourceRow?.Tag is AssetCollectionNodeTag)
                {
                    e.Effects = DragDropEffects.None;
                    e.Handled = true;
                    return;
                }
                if (sourceRow?.Tag is AssetCollectionLeafTag assigned &&
                    CanReturnToNativeCategory(state, assigned, targetRow))
                {
                    e.Effects = e.AllowedEffects.HasFlag(DragDropEffects.Move)
                        ? DragDropEffects.Move : DragDropEffects.None;
                    e.Handled = true;
                    return;
                }
                if (sourceRow?.Tag is AssetCollectionLeafTag shortcut &&
                    !shortcut.IsFavorites && !shortcut.IsRecent &&
                    get_drop_target(
                        e.OriginalSource as DependencyObject,
                        out string destinationPath, out bool destinationFavorites) &&
                    !destinationFavorites)
                {
                    e.Effects = CanMoveAssetCollectionShortcut(state, shortcut, destinationPath) &&
                                e.AllowedEffects.HasFlag(DragDropEffects.Move)
                        ? DragDropEffects.Move : DragDropEffects.None;
                    e.Handled = true;
                    return;
                }
            }
            if (!get_drop_target(
                    e.OriginalSource as DependencyObject, out string path, out bool fav) ||
                !get_dragged_resource(e.Data, out object resource))
                return;
            bool allowed = fav || can_place_in_folder(state, resource, path);
            e.Effects = allowed
                ? e.AllowedEffects.HasFlag(DragDropEffects.Link)
                    ? DragDropEffects.Link : e.AllowedEffects.HasFlag(DragDropEffects.Copy)
                        ? DragDropEffects.Copy : DragDropEffects.None
                : DragDropEffects.None;
            e.Handled = true;
        };
        state.Tree.PreviewDrop += (_, e) =>
        {
            if (e.Data.GetDataPresent(CollectionOrderDragFormat))
            {
                var sourceRow = e.Data.GetData(CollectionOrderDragFormat) as TreeViewItem;
                TreeViewItem targetRow = FindNearestCollectionRow(e.OriginalSource as DependencyObject);
                if (e.AllowedEffects.HasFlag(DragDropEffects.Move) &&
                    targetRow != null && CanDropCollectionRows(state, sourceRow, targetRow, e))
                {
                    e.Handled = true;
                    DropCollectionRows(state, sourceRow, targetRow, e);
                    return;
                }
                if (sourceRow?.Tag is AssetCollectionNodeTag)
                {
                    e.Handled = true;
                    return;
                }
                if (sourceRow?.Tag is AssetCollectionLeafTag assigned &&
                    CanReturnToNativeCategory(state, assigned, targetRow))
                {
                    if (e.AllowedEffects.HasFlag(DragDropEffects.Move))
                        ReturnToNativeCategory(state, assigned, targetRow);
                    e.Handled = true;
                    return;
                }
                if (sourceRow?.Tag is AssetCollectionLeafTag shortcut &&
                    !shortcut.IsFavorites && !shortcut.IsRecent &&
                    get_drop_target(
                        e.OriginalSource as DependencyObject,
                        out string destinationPath, out bool destinationFavorites) &&
                    !destinationFavorites)
                {
                    if (e.AllowedEffects.HasFlag(DragDropEffects.Move))
                        MoveAssetCollectionShortcut(state, shortcut, destinationPath);
                    e.Handled = true;
                    return;
                }
            }
            if (!get_drop_target(
                    e.OriginalSource as DependencyObject, out string path, out bool fav) ||
                !get_dragged_resource(e.Data, out object resource))
                return;
            if (fav || can_place_in_folder(state, resource, path))
                AddResourceToAssetCollection(state, resource, path, fav);
            e.Handled = true;
        };
        state.Tree.PreviewMouseLeftButtonDown += (_, e) =>
        {
            state.DragStart = e.GetPosition(state.Tree);
            state.DragResource = null;
            state.DragCollectionItem = null;
            if (!AssetBrowserOtherSection.is_drag_input_allowed(state.Tree))
                return;
            if (e.ClickCount >= 2 &&
                get_virtual_node(
                    e.OriginalSource as DependencyObject, out TreeViewItem virtualItem))
            {
                if (virtualItem.Tag is AssetCollectionNodeTag)
                {
                    virtualItem.IsExpanded = !virtualItem.IsExpanded;
                    e.Handled = true;
                    return;
                }
                if (virtualItem.Tag is AssetCollectionLeafTag missing &&
                    missing.Resource == null)
                {
                    e.Handled = true;
                    return;
                }
            }
            if (e.ClickCount >= 2 &&
                get_virtual_node(
                    e.OriginalSource as DependencyObject, out TreeViewItem clicked) &&
                clicked.Tag is AssetCollectionLeafTag shortcutToOpen &&
                shortcutToOpen.Resource != null)
            {
                e.Handled = true;
                OpenAssetCollectionResource(state, shortcutToOpen.Resource);
                return;
            }
            for (DependencyObject current = e.OriginalSource as DependencyObject;
                current != null;)
            {
                if (current is TreeViewItem item)
                {
                    if (find_leaf(state, item) is AssetCollectionLeafTag shortcut &&
                        shortcut.Resource is UndertaleNamedResource)
                    {
                        state.DragResource = shortcut.Resource;
                        state.DragCollectionItem = new TreeViewItem { Tag = shortcut };
                    }
                    else if (item.Tag is AssetCollectionNodeTag folder &&
                        !folder.IsFavorites && !folder.IsRecent &&
                        !folder.IsCollectionsRoot &&
                        !string.IsNullOrWhiteSpace(folder.CollectionName))
                        state.DragCollectionItem = item;
                    if (state.DragCollectionItem == null &&
                        item.Tag is not AssetCollectionNodeTag &&
                        item.Tag is not AssetCollectionLeafTag &&
                        (ItemsControl.ItemsControlFromItemContainer(item)?.ItemContainerGenerator.ItemFromContainer(item)
                            as UndertaleObject ?? item.DataContext as UndertaleObject) is UndertaleObject originalResource)
                    {
                        state.DragResource = originalResource;
                        state.DragCollectionItem = item;
                    }
                    break;
                }
                try
                {
                    current = GetCollectionInputParent(current);
                }
                catch
                {
                    break;
                }
            }
        };
        state.Tree.PreviewMouseLeftButtonUp += (_, _) =>
        {
            state.DragResource = null;
            state.DragCollectionItem = null;
        };
        state.Tree.PreviewMouseMove += (_, e) =>
        {
            if (e.LeftButton != MouseButtonState.Pressed || !AssetBrowserOtherSection.is_drag_input_allowed(state.Tree))
            {
                state.DragResource = null;
                state.DragCollectionItem = null;
                return;
            }
            if (state.DragCollectionItem == null)
                return;
            e.Handled = true;
            Point current = e.GetPosition(state.Tree);
            if (Math.Abs(current.X - state.DragStart.X) < SystemParameters.MinimumHorizontalDragDistance &&
                Math.Abs(current.Y - state.DragStart.Y) < SystemParameters.MinimumVerticalDragDistance)
                return;
            object resource = state.DragResource;
            TreeViewItem row = state.DragCollectionItem;
            state.DragResource = null;
            state.DragCollectionItem = null;
            e.Handled = true;
            try
            {
                if (row.Tag is AssetCollectionNodeTag)
                {
                    var payload = new DataObject();
                    payload.SetData(CollectionOrderDragFormat, row);
                    DragDrop.DoDragDrop(state.Tree, payload, DragDropEffects.Move);
                }
                else if (resource is UndertaleObject)
                {
                    if (row.Tag is AssetCollectionLeafTag)
                    {
                        var payload = new DataObject();
                        payload.SetData(CollectionOrderDragFormat, row);
                        payload.SetData(resource.GetType(), resource);
                        payload.SetData("MewMewAssetResource", resource);
                        DragDrop.DoDragDrop(state.Tree, payload,
                            DragDropEffects.Copy | DragDropEffects.Move | DragDropEffects.Link);
                    }
                    else
                        DragDrop.DoDragDrop(state.Tree, new DataObject(resource),
                            DragDropEffects.Move | DragDropEffects.Link);
                }
                e.Handled = true;
            }
            catch
            {
            }
        };
    }

    private static UndertaleCode find_collection_code(
        AssetCollectionTreeState state, object resource)
    {
        if (resource is UndertaleCode code)
            return code;
        if (resource is UndertaleScript script)
            return script.Code;
        if (resource is not UndertaleFunction function ||
            state?.Data?.Code == null ||
            string.IsNullOrWhiteSpace(function.Name?.Content))
            return null;

        if (state.FunctionCodeTargets == null)
        {
            var codeByName = new Dictionary<string, UndertaleCode>(StringComparer.OrdinalIgnoreCase);
            var seen = new HashSet<UndertaleCode>(ReferenceEqualityComparer.Instance);
            void Include(UndertaleCode candidate)
            {
                if (candidate == null || !seen.Add(candidate) ||
                    string.IsNullOrWhiteSpace(candidate.Name?.Content))
                    return;
                string name = candidate.Name.Content;
                if (codeByName.TryGetValue(name, out UndertaleCode existing))
                {
                    if (!ReferenceEquals(existing, candidate))
                        codeByName[name] = null;
                }
                else
                    codeByName.Add(name, candidate);
            }
            foreach (UndertaleCode candidate in state.Data.Code)
            {
                Include(candidate);
                if (candidate?.ChildEntries != null)
                    foreach (UndertaleCode child in candidate.ChildEntries)
                        Include(child);
            }
            state.FunctionCodeTargets = codeByName;
        }
        return state.FunctionCodeTargets.TryGetValue(
            function.Name.Content, out UndertaleCode target) ? target : null;
    }

    private static string GetAssetCollectionShortcutLabel(
        AssetCollectionTreeState state, AssetCollectionStore.Entry entry, object resource)
    {
        string name = entry?.Name ?? "(unnamed)";
        if (resource is not UndertaleCode &&
            resource is not UndertaleFunction &&
            resource is not UndertaleScript)
            return name;

        UndertaleCode code = find_collection_code(state, resource);
        bool childCode = code?.ParentEntry != null;
        if (!childCode)
        {
            return resource is UndertaleScript rootScript
                ? AssetCollectionScriptShortcut.ScriptEntryLabel(
                    rootScript.Name?.Content ?? name, null, null, false)
                : AssetCollectionScriptShortcut.ReadableName(name);
        }

        UndertaleCode root = code;
        for (int depth = 0; root.ParentEntry != null && depth < 32; depth++)
            root = root.ParentEntry;
        string owner = FindScriptForCode(state.Data, root)?.Name?.Content ??
            GetFunctionSelectorName(root);
        return resource is UndertaleScript script
            ? AssetCollectionScriptShortcut.ScriptEntryLabel(
                script.Name?.Content ?? name, code.Name?.Content, owner, true)
            : AssetCollectionScriptShortcut.Label(name, owner);
    }

    private static bool OpenAssetCollectionResource(AssetCollectionTreeState state, object resource)
    {
        UndertaleCode target = find_collection_code(state, resource);
        object openTarget = AssetCollectionScriptShortcut.SelectOpenTarget(
            resource, target, resource is UndertaleScript,
            resource is UndertaleFunction,
            Settings.Instance.HierarchicalScripts,
            state?.Data?.IsYYC() == true);
        if (GetMainWindow() is not MainWindow main || !ReferenceEquals(state.Data, main.Data))
            return false;
        main.open_asset_in_active_pane(openTarget, true, replace_in_split: true);
        return true;
    }

    private static void AddAssetCollectionCopyName(ContextMenu menu, string name)
    {
        if (menu == null || string.IsNullOrWhiteSpace(name))
            return;
        var copy = CreateMewMewContextMenuItem("Copy name to clipboard");
        copy.Click += (_, _) =>
        {
            try
            {
                Clipboard.SetText(name);
            }
            catch (Exception ex)
            {
                ShowMewMewMessage(GetMainWindow(),
                    "Unable to copy the name to clipboard.\n\n" + ex.Message,
                    "Asset Collections", MessageBoxImage.Warning);
            }
        };
        menu.Items.Add(copy);
    }

    private static UndertaleScript FindScriptForCode(UndertaleData data, UndertaleCode code)
    {
        if (data?.Scripts == null || code == null)
            return null;
        string codeName = GetResourceName(code);
        return data.Scripts.FirstOrDefault(script =>
            script != null && script.Code != null &&
            (ReferenceEquals(script.Code, code) ||
             string.Equals(GetResourceName(script.Code), codeName, StringComparison.Ordinal)));
    }

    private static string GetFunctionSelectorName(UndertaleCode code)
    {
        string name = GetResourceName(code);
        if (string.IsNullOrEmpty(name))
            return "(unnamed function)";

        const string globalScriptPrefix = "gml_GlobalScript_";
        if (name.StartsWith(globalScriptPrefix, StringComparison.Ordinal))
            return name.Substring(globalScriptPrefix.Length);

        const string scriptPrefix = "gml_Script_";
        if (name.StartsWith(scriptPrefix, StringComparison.Ordinal))
            return name.Substring(scriptPrefix.Length);

        return name;
    }

    private static ContextMenu CreateAssetCollectionSectionMenu(AssetCollectionTreeState state, AssetCollectionNodeTag tag)
    {
        var menu = new ContextMenuDark();
        string copyPath = tag?.CollectionName;
        if (!string.IsNullOrWhiteSpace(copyPath))
        {
            string copyName = copyPath.Substring(copyPath.LastIndexOf('/') + 1);
            AddAssetCollectionCopyName(menu, copyName);
            menu.Items.Add(new Separator());
        }
        if (tag?.IsFavorites == true)
        {
            var clear = CreateMewMewContextMenuItem("Clear Favorites");
            clear.IsEnabled = state?.Document?.Favorites?.Count > 0;
            clear.Click += (_, _) =>
            {
                if (state?.Document?.Favorites == null)
                    return;
                state.Document.Favorites.Clear();
                AssetCollectionStore.Save(state.StoragePath, state.Document);
                RefreshAssetCollectionTree(state);
            };
            menu.Items.Add(clear);
        }
        else if (tag?.IsRecent == true)
        {
            var clear = CreateMewMewContextMenuItem("Clear Recent");
            clear.IsEnabled = state?.Document?.Recent?.Count > 0;
            clear.Click += (_, _) =>
            {
                if (state?.Document?.Recent == null)
                    return;
                state.Document.Recent.Clear();
                AssetCollectionStore.Save(state.StoragePath, state.Document);
                refresh_recent(state);
            };
            menu.Items.Add(clear);
        }
        else if (tag?.IsCollectionsRoot == true)
        {
            var create = CreateMewMewContextMenuItem("New Collection…");
            create.Click += (_, _) => CreateAssetCollectionFromPrompt(state, null);
            menu.Items.Add(create);
            menu.Items.Add(new Separator());
            void AddLayoutAction(string label, Action action)
            {
                var item = CreateMewMewContextMenuItem(label);
                item.Click += (_, _) => action();
                menu.Items.Add(item);
            }
            AddLayoutAction(asset_browser_text.format("Export Asset Browser Layout..."), () => ExportAssetBrowserLayout(state, false));
            AddLayoutAction(asset_browser_text.format("Import Asset Browser Layout..."), () => ImportAssetBrowserLayout(state, false));
            AddLayoutAction("Save Layout as Preset...", () => ExportAssetBrowserLayout(state, true));
            AddLayoutAction("Layout Presets...", () => ImportAssetBrowserLayout(state, true));
        }
        else if (state?.Document?.Collections != null && !string.IsNullOrWhiteSpace(tag?.CollectionName))
        {
            string parentPath = tag.CollectionName;
            var createChild = CreateMewMewContextMenuItem(
                GetNativeCollectionCategory(state, parentPath) != null
                    ? "New Folder…" : "New Subcollection…");
            createChild.Click += (_, _) => CreateAssetCollectionFromPrompt(state, null, parentPath);
            menu.Items.Add(createChild);

            var definition = state.Document.Collections.FirstOrDefault(x => string.Equals(x.Name, parentPath, StringComparison.OrdinalIgnoreCase));
            if (definition == null)
                return menu;
            menu.Items.Add(new Separator());
            int index = state.Document.Collections.IndexOf(definition);
            var rename = CreateMewMewContextMenuItem(
                GetNativeCollectionCategory(state, parentPath) != null
                    ? "Rename Folder…" : "Rename Collection…");
            rename.Click += (_, _) => RenameAssetCollectionFromPrompt(state, definition);
            menu.Items.Add(rename);

            var moveUp = CreateMewMewContextMenuItem("Move Up");
            moveUp.IsEnabled = index > 0;
            moveUp.Click += (_, _) => MoveAssetCollection(state, definition, -1);
            menu.Items.Add(moveUp);
            var moveDown = CreateMewMewContextMenuItem("Move Down");
            moveDown.IsEnabled = index >= 0 && index < state.Document.Collections.Count - 1;
            moveDown.Click += (_, _) => MoveAssetCollection(state, definition, 1);
            menu.Items.Add(moveDown);
            menu.Items.Add(new Separator());
            var delete = CreateMewMewContextMenuItem(
                GetNativeCollectionCategory(state, parentPath) != null
                    ? "Delete Folder" : "Delete Collection");
            delete.Click += (_, _) => DeleteAssetCollection(state, definition);
            menu.Items.Add(delete);
        }
        return menu;
    }

    private static TreeViewItem CreateAssetCollectionLeaf(AssetCollectionTreeState state, AssetCollectionStore.Entry entry, object resource, string collectionName, bool favorites, bool recent = false)
    {
        string display = entry?.Name ?? "(unnamed)";
        var leaf = new TreeViewItem
        {
            Header = resource != null
                ? GetAssetCollectionShortcutLabel(state, entry, resource)
                : "⚠ " + display + " (missing)",
            DataContext = resource,
            Tag = new AssetCollectionLeafTag { CollectionName = collectionName, IsFavorites = favorites, IsRecent = recent, Resource = resource, Entry = entry },
            IsEnabled = true
        };
        if (resource is UndertaleCode or UndertaleFunction or UndertaleScript)
            leaf.SetBinding(HeaderedItemsControl.HeaderProperty,
                GmlDisplayNameConverter.GmlNameBinding(new Binding { Source = leaf.Header }));
        var menu = new ContextMenuDark();
        AddAssetCollectionCopyName(menu, entry?.Name ?? GetResourceName(resource));
        if (resource != null)
        {
            var open = CreateMewMewContextMenuItem("Open");
            open.Click += (_, _) => OpenAssetCollectionResource(state, resource);
            menu.Items.Insert(0, open);
            if (GetMainWindow() is MainWindow main)
            {
                var export_action = AssetQuickExport.GetAssetQuickExportAction(main, resource);
                if (export_action.Run != null)
                {
                    var export = CreateMewMewContextMenuItem(export_action.Title);
                    export.ToolTip = export_action.ToolTip;
                    export.IsEnabled = export_action.Enabled;
                    export.Click += async (_, _) =>
                    {
                        var current = AssetQuickExport.GetAssetQuickExportAction(main, resource);
                        if (current.Enabled && current.Run != null)
                            await current.Run();
                    };
                    menu.Items.Add(export);
                }
            }
            leaf.Cursor = Cursors.Hand;
            var removeShortcut = CreateMewMewContextMenuItem(recent
                ? "Remove from Recent" : favorites
                    ? "Remove from Favorites" : "Remove from Folder");
            removeShortcut.Click += (_, _) => RemoveAssetCollectionEntry(
                state, entry, collectionName, favorites, recent);
            menu.Items.Add(removeShortcut);
        }
        else
        {
            var removeMissing = new MenuItem { Header = new TextBlock { Text = recent ? "Remove from Recent" : (favorites ? "Remove from Favorites" : "Remove from " + collectionName) } };
            removeMissing.Click += (_, _) =>
            {
                RemoveAssetCollectionEntry(state, entry, collectionName, favorites, recent);
            };
            menu.Items.Add(removeMissing);
        }
        leaf.ContextMenu = menu;
        AssetBrowserThumbnails.apply_collection(leaf, ThumbnailServices);
        return leaf;
    }

    private static void refresh_recent(AssetCollectionTreeState state)
    {
        if (state?.RecentSection == null || state.Document == null || state.Data == null)
            return;
        AssetCollectionStore.clean(state.Document);
        state.ResourceLookup ??= AssetCollectionStore.make_lookup(state.Data, StoreServices);
        state.RecentSection.Items.Clear();
        state.RecentSection.ContextMenu = CreateAssetCollectionSectionMenu(state, new AssetCollectionNodeTag { IsRecent = true, CollectionName = "Recent" });
        foreach (var entry in state.Document.Recent)
        {
            object resource = AssetCollectionStore.find_entry(state.ResourceLookup, entry);
            state.RecentSection.Items.Add(CreateAssetCollectionLeaf(state, entry, resource, "Recent", false, true));
        }
        if (state.Document.Recent.Count == 0)
            state.RecentSection.Items.Add(new TreeViewItem { Header = "(No recent resources yet)", IsEnabled = false, Opacity = 0.65 });
    }

    private sealed class NativeCategoryView
    {
        public TreeViewItem Section;
        public TreeViewItem NativeSection;
        public IEnumerable NativeItemsSource;
        public BindingBase OriginalBinding;
        public IEnumerable OriginalItemsSource;
        public IEnumerable OriginalSourceCollection;
        public int SourceCount;
        public System.Collections.Specialized.INotifyCollectionChanged ObservedSource;
        public System.Collections.Specialized.NotifyCollectionChangedEventHandler SourceChanged;
        public System.Windows.Data.ListCollectionView Display;
        public List<(TreeViewItem Item, System.Windows.Data.ListCollectionView View)> Folders = new();
        public string Search = "";
    }

    private static void RestoreNativeCategoryViews(AssetCollectionTreeState state)
    {
        if (state?.NativeCategoryViews == null)
            return;
        foreach (var view in state.NativeCategoryViews.Values)
        {
            try
            {
                if (view.ObservedSource != null && view.SourceChanged != null)
                    view.ObservedSource.CollectionChanged -= view.SourceChanged;
                if (ReferenceEquals(view.Section.ItemsSource, view.Display))
                {
                    if (view.OriginalBinding != null)
                        BindingOperations.SetBinding(view.Section,
                            ItemsControl.ItemsSourceProperty, view.OriginalBinding);
                    else
                        view.Section.ItemsSource = view.OriginalItemsSource;
                }
            }
            catch (Exception ex)
            {
                System.Diagnostics.Debug.WriteLine(ex);
            }
        }
        state.NativeCategoryViews.Clear();
    }

    internal static void RefreshNativeFolderSearch(TreeView tree, string query)
    {
        if (tree == null ||
            !AssetCollectionTreeStates.TryGetValue(tree, out var state) ||
            !ReferenceEquals(state.Data, GetMainWindow()?.Data) ||
            state.NativeAddInProgress)
            return;

        if (state.NativeCategoryViews.Values.Any(view =>
            view.ObservedSource == null &&
            view.OriginalSourceCollection is ICollection collection &&
            view.SourceCount != collection.Count))
            RefreshAssetCollectionTree(state);

        state.ApplyingSearchExpansion = true;
        try
        {
            foreach (NativeCategoryView view in state.NativeCategoryViews.Values.ToArray())
                RefreshNativeFolderFilter(state, view, query);
        }
        finally
        {
            state.ApplyingSearchExpansion = false;
        }
    }

    private static void RefreshNativeFolderFilter(AssetCollectionTreeState state,
        NativeCategoryView category, string search)
    {
        string query = (search ?? "").Trim();
        bool wasSearching = category.Search.Length != 0;
        category.Search = query;

        bool ShouldExpand(TreeViewItem node) =>
            node.Tag is AssetCollectionNodeTag folder &&
            state.ExpandedCollectionPaths.Contains(folder.CollectionName);

        if (query.Length == 0)
        {
            foreach (var folder in category.Folders)
            {
                folder.View.Filter = null;
                if (wasSearching)
                    folder.Item.IsExpanded = ShouldExpand(folder.Item);
            }
            category.Display.Filter = null;
            return;
        }

        bool matches(object resource)
        {
            if (resource is TreeViewItem folder)
                return folder.Tag is AssetCollectionNodeTag tag &&
                    (query.Contains('/') ? tag.CollectionName : folder.Header?.ToString() ?? "")
                        .Contains(query, StringComparison.OrdinalIgnoreCase);
            if (resource is UndertaleScript script &&
                tech_tree.MatchesHierarchicalScriptSearch(script, query))
                return true;
            if (resource is UndertaleNamedResource named)
                return named is ISearchable searchableNamed
                    ? searchableNamed.SearchMatches(query)
                    : (named.Name?.Content?.IndexOf(query, StringComparison.OrdinalIgnoreCase) ?? -1) >= 0;
            if (resource is UndertaleModLib.ISearchable searchable)
                return searchable.SearchMatches(query);
            return resource?.ToString()?.Contains(query, StringComparison.OrdinalIgnoreCase) == true;
        }

        var children = category.Folders.ToDictionary(pair => pair.Item,
            pair => pair.View.SourceCollection.Cast<object>());
        var result = asset_folders.Search(
            category.Display.SourceCollection.Cast<object>(),
            item => item is TreeViewItem folder && children.TryGetValue(folder, out var items)
                ? items : null,
            matches);
        bool expand = Settings.Instance.SmartResourceSearch ||
            (Settings.Instance.HierarchicalScripts &&
                string.Equals(GetResourceSectionName(category.NativeSection), "Scripts",
                    StringComparison.OrdinalIgnoreCase));

        foreach (var folder in category.Folders)
        {
            folder.View.Filter = result.Visible.Contains;
            folder.Item.IsExpanded = ShouldExpand(folder.Item) ||
                (expand && result.Expanded.Contains(folder.Item));
        }
        category.Display.Filter = result.Visible.Contains;
    }

    private static void InstallNativeCategoryView(
        AssetCollectionTreeState state,
        TreeViewItem nativeSection,
        asset_folders.Category plan,
        IEnumerable source,
        Dictionary<string, object> lookup)
    {
        TreeViewItem section = nativeSection;
        var category = new NativeCategoryView
        {
            Section = section,
            NativeSection = nativeSection,
            NativeItemsSource = nativeSection.ItemsSource,
            OriginalBinding = BindingOperations.GetBindingBase(
                section, ItemsControl.ItemsSourceProperty),
            OriginalItemsSource = section.ItemsSource,
            OriginalSourceCollection = source,
            SourceCount = source is ICollection list ? list.Count : -1
        };
        var contents = new ArrayList();
        TreeViewItem make_folder(asset_folders.Folder folder)
        {
            var node = new TreeViewItem
            {
                Header = folder.Name,
                Tag = new AssetCollectionNodeTag { CollectionName = folder.Path },
                IsExpanded = state.ExpandedCollectionPaths.Contains(folder.Path),
                AllowDrop = true,
                ItemTemplateSelector = section.ItemTemplateSelector,
                ItemContainerStyle = section.ItemContainerStyle
            };
            node.HeaderTemplate = asset_browser_ui.make_collection_header();
            AssetBrowserTreeGuides.mark_folder(node);
            node.ContextMenu = CreateAssetCollectionSectionMenu(state,
                (AssetCollectionNodeTag)node.Tag);
            node.Expanded += (_, e) =>
            {
                if (ReferenceEquals(e.OriginalSource, node) && !state.ApplyingSearchExpansion)
                    state.ExpandedCollectionPaths.Add(folder.Path);
            };
            node.Collapsed += (_, e) =>
            {
                if (ReferenceEquals(e.OriginalSource, node) && !state.ApplyingSearchExpansion)
                    state.ExpandedCollectionPaths.Remove(folder.Path);
            };
            var children = new ArrayList();
            foreach (var sub in folder.Children)
                children.Add(make_folder(sub));
            foreach (var entry in folder.Resources)
            {
                if (AssetCollectionStore.find_entry(lookup, entry)
                    is not UndertaleNamedResource resource)
                    continue;
                if (!tech_tree.ShowsNativeCategoryResource(resource))
                    continue;
                children.Add(resource);
            }
            var childView = new System.Windows.Data.ListCollectionView(children);
            node.ItemsSource = childView;
            category.Folders.Add((node, childView));
            return node;
        }
        foreach (var folder in plan.Folders)
            contents.Add(make_folder(folder));
        foreach (object resource in source)
        {
            if ((!Settings.Instance.ShowNullEntriesInResourceTree && resource == null) ||
                !tech_tree.ShowsNativeCategoryResource(resource))
                continue;
            if (resource is UndertaleNamedResource named &&
                plan.Contains(AssetCollectionStore.MakeEntry(named, StoreServices)))
                continue;
            contents.Add(resource);
        }
        category.Display = new System.Windows.Data.ListCollectionView(contents);
        state.NativeCategoryViews.Add(nativeSection, category);
        if (source is System.Collections.Specialized.INotifyCollectionChanged observed)
        {
            category.ObservedSource = observed;
            category.SourceChanged = (_, e) =>
            {
                if (e.Action == System.Collections.Specialized.NotifyCollectionChangedAction.Reset)
                    state.ResourceLookup = null;
                else
                {
                    if (e.OldItems != null)
                        foreach (object item in e.OldItems)
                            update_resource_lookup_entry(state, item, false);
                    if (e.NewItems != null)
                        foreach (object item in e.NewItems)
                            update_resource_lookup_entry(state, item, true);
                }
                if (state.NativeAddInProgress || state.NativeFolderSourceRefreshQueued)
                    return;
                state.NativeFolderSourceRefreshQueued = true;
                string categoryName = GetResourceSectionName(nativeSection);
                state.Tree?.Dispatcher.BeginInvoke(new Action(() =>
                {
                    state.NativeFolderSourceRefreshQueued = false;
                    if (state.NativeCategoryViews.TryGetValue(nativeSection, out var active) &&
                        ReferenceEquals(active, category))
                        RefreshAssetCollectionTree(state, categoryName);
                }), System.Windows.Threading.DispatcherPriority.Background);
            };
            observed.CollectionChanged += category.SourceChanged;
        }
        section.ItemsSource = category.Display;
    }

    private static void update_resource_lookup_entry(AssetCollectionTreeState state, object resource, bool added)
    {
        if (state?.ResourceLookup == null || resource is not UndertaleNamedResource)
            return;
        var entry = AssetCollectionStore.MakeEntry(resource, StoreServices);
        if (entry == null)
            return;
        string key = entry.Type + "\0" + entry.Name;
        if (added)
            state.ResourceLookup[key] = resource;
        else if (state.ResourceLookup.TryGetValue(key, out object existing) &&
                 ReferenceEquals(existing, resource))
            state.ResourceLookup.Remove(key);
    }

    private static void restore_native_category_view(AssetCollectionTreeState state, TreeViewItem section)
    {
        if (state?.NativeCategoryViews == null || section == null ||
            !state.NativeCategoryViews.TryGetValue(section, out var view))
            return;
        try
        {
            if (view.ObservedSource != null && view.SourceChanged != null)
                view.ObservedSource.CollectionChanged -= view.SourceChanged;
            if (ReferenceEquals(view.Section.ItemsSource, view.Display))
            {
                if (view.OriginalBinding != null)
                    BindingOperations.SetBinding(view.Section,
                        ItemsControl.ItemsSourceProperty, view.OriginalBinding);
                else
                    view.Section.ItemsSource = view.OriginalItemsSource;
            }
        }
        catch (Exception ex)
        {
            System.Diagnostics.Debug.WriteLine(ex);
        }
        state.NativeCategoryViews.Remove(section);
    }

    private static void RefreshAssetCollectionTree(AssetCollectionTreeState state, string only_category = null)
    {
        if (state?.Root == null || state.Document == null || state.Data == null ||
            state.NativeAddInProgress)
            return;
        if (!string.IsNullOrWhiteSpace(only_category))
        {
            var targetSection = AssetBrowserOtherSection.sections(state.Root)
                .OfType<ResourceListTreeViewItem>()
                .FirstOrDefault(section => string.Equals(GetResourceSectionName(section), only_category, StringComparison.OrdinalIgnoreCase));
            if (targetSection != null &&
                PresentNativeCategoryFolder(only_category) &&
                state.NativeCategoryViews.TryGetValue(targetSection, out var existingView))
            {
                string previousSearch = existingView.Search;
                IEnumerable targetSource = existingView.OriginalSourceCollection;
                var targetLookup = state.ResourceLookup ??= AssetCollectionStore.make_lookup(state.Data, StoreServices);
                var singlePlan = asset_folders.make(
                    new[] { only_category },
                    state.Document.Collections,
                    (category, entry) =>
                    {
                        if (targetSource == null)
                            return false;
                        object resource = AssetCollectionStore.find_entry(targetLookup, entry);
                        return resource is UndertaleNamedResource &&
                            tech_tree.ShowsNativeCategoryResource(resource) &&
                            state.NativeCategoryCache.Contains(category, targetSource, targetSource, resource);
                    });
                var singleCategoryPlan = singlePlan.GetCategory(only_category);
                restore_native_category_view(state, targetSection);
                if (singleCategoryPlan != null && singleCategoryPlan.Folders.Count > 0 && targetSource != null)
                {
                    InstallNativeCategoryView(state, targetSection, singleCategoryPlan, targetSource, targetLookup);
                    if (!string.IsNullOrEmpty(previousSearch) &&
                        state.NativeCategoryViews.TryGetValue(targetSection, out var rebuilt))
                        RefreshNativeFolderFilter(state, rebuilt, previousSearch);
                }
                return;
            }
        }
        AssetCollectionStore.clean(state.Document);
        var lookup = state.ResourceLookup ??= AssetCollectionStore.make_lookup(state.Data, StoreServices);
        state.FunctionCodeTargets = null;
        RestoreNativeCategoryViews(state);
        state.FavoritesSection.Items.Clear();
        state.CollectionsSection.Items.Clear();
        refresh_recent(state);
        state.FavoritesSection.ContextMenu = CreateAssetCollectionSectionMenu(state, new AssetCollectionNodeTag { IsFavorites = true, CollectionName = "Favorites" });
        state.CollectionsSection.ContextMenu = CreateAssetCollectionSectionMenu(state, new AssetCollectionNodeTag { IsCollectionsRoot = true, CollectionName = "Collections" });

        foreach (var entry in state.Document.Favorites)
        {
            object resource = AssetCollectionStore.find_entry(lookup, entry);
            state.FavoritesSection.Items.Add(CreateAssetCollectionLeaf(state, entry, resource, "Favorites", true));
        }
        if (state.Document.Favorites.Count == 0)
            state.FavoritesSection.Items.Add(new TreeViewItem { Header = "(No favorites yet)", IsEnabled = false, Opacity = 0.65 });


        var categorySections = AssetBrowserOtherSection.sections(state.Root).OfType<ResourceListTreeViewItem>().Cast<TreeViewItem>()
            .Where(section => section.ItemsSource is System.ComponentModel.ICollectionView &&
                              section is UndertaleModTool.ResourceListTreeViewItem)
            .ToArray();
        var categorySources = categorySections.ToDictionary(
            section => GetResourceSectionName(section),
            section => ((System.ComponentModel.ICollectionView)section.ItemsSource).SourceCollection as IEnumerable,
            StringComparer.OrdinalIgnoreCase);
        var plan = asset_folders.make(
            AnyCategoryFolderPresentation
                ? categorySources.Keys.Where(PresentNativeCategoryFolder)
                : Array.Empty<string>(),
            state.Document.Collections,
            (category, entry) =>
            {
                if (!categorySources.TryGetValue(category, out IEnumerable source) || source == null)
                    return false;
                object resource = AssetCollectionStore.find_entry(lookup, entry);
                return resource is UndertaleNamedResource &&
                    tech_tree.ShowsNativeCategoryResource(resource) &&
                    state.NativeCategoryCache.Contains(category, source, source, resource);
            });

        if (AnyCategoryFolderPresentation)
        {
            foreach (TreeViewItem section in categorySections)
            {
                string categoryName = GetResourceSectionName(section);
                var categoryPlan = plan.GetCategory(categoryName);
                if (!PresentNativeCategoryFolder(categoryName) ||
                    categoryPlan == null || categoryPlan.Folders.Count == 0 ||
                    !categorySources.TryGetValue(categoryName, out IEnumerable source) ||
                    source == null)
                    continue;
                InstallNativeCategoryView(state, section, categoryPlan, source, lookup);
            }
        }

        var folderItems = new Dictionary<string, TreeViewItem>(StringComparer.OrdinalIgnoreCase);
        var expandedPaths = state.ExpandedCollectionPaths ??
            new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        int collectionCount = 0;
        foreach (var definition in state.Document.Collections)
        {
            string nativeCategoryName = GetNativeCollectionCategory(state, definition.Name);
            var nativeCategory = nativeCategoryName == null
                ? null : plan.GetCategory(nativeCategoryName);
            var collectionEntries = nativeCategory == null
                ? definition.Entries.ToArray()
                : definition.Entries.Where(entry => !nativeCategory.Contains(entry)).ToArray();
            if (nativeCategory != null && collectionEntries.Length == 0)
                continue;
            collectionCount++;
            string path = "";
            ItemsControl parent = state.CollectionsSection;
            string[] segments = definition.Name.Split('/', StringSplitOptions.RemoveEmptyEntries);
            foreach (string segment in segments)
            {
                path = path.Length == 0 ? segment : path + "/" + segment;
                if (!folderItems.TryGetValue(path, out TreeViewItem folder))
                {
                    string folderPath = path;
                    folder = new TreeViewItem
                    {
                        Header = segment,
                        Tag = new AssetCollectionNodeTag { CollectionName = folderPath },
                        IsExpanded = expandedPaths.Contains(folderPath),
                        AllowDrop = true
                    };
                    folder.HeaderTemplate = asset_browser_ui.make_collection_header();
                    AssetBrowserTreeGuides.mark_folder(folder);
                    folder.ContextMenu = CreateAssetCollectionSectionMenu(state, (AssetCollectionNodeTag)folder.Tag);
                    folder.Expanded += (_, e) =>
                    {
                        if (ReferenceEquals(e.OriginalSource, folder) && !state.ApplyingSearchExpansion)
                            state.ExpandedCollectionPaths.Add(folderPath);
                    };
                    folder.Collapsed += (_, e) =>
                    {
                        if (ReferenceEquals(e.OriginalSource, folder) && !state.ApplyingSearchExpansion)
                            state.ExpandedCollectionPaths.Remove(folderPath);
                    };
                    parent.Items.Add(folder);
                    folderItems[folderPath] = folder;
                }
                parent = folder;
            }
            foreach (var entry in collectionEntries)
            {
                object resource = AssetCollectionStore.find_entry(lookup, entry);
                parent.Items.Add(CreateAssetCollectionLeaf(state, entry, resource,
                    definition.Name, false));
            }
        }
        if (collectionCount == 0)
            state.CollectionsSection.Items.Add(new TreeViewItem { Header = "(Right-click to create a collection)", IsEnabled = false, Opacity = 0.65 });
        RefreshNativeFolderSearch(state.Tree, GetMainWindow()?.SearchBox?.Text);
        AssetBrowserTreeGuides.refresh(state.Tree);
    }

    internal static bool get_dragged_resource(IDataObject dataObject, out object resource)
    {
        resource = null;
        if (dataObject == null)
            return false;
        try
        {
            foreach (string format in dataObject.GetFormats())
            {
                object value;
                try
                {
                    value = dataObject.GetData(format);
                }
                catch
                {
                    continue;
                }
                if (value is UndertaleNamedResource)
                {
                    resource = value;
                    return true;
                }
                if (value is TreeViewItem item && item.DataContext is UndertaleNamedResource named)
                {
                    resource = named;
                    return true;
                }
            }
        }
        catch
        {
        }
        return false;
    }

    private static string GetNativeCollectionCategory(AssetCollectionTreeState state, string path)
    {
        if (!AnyCategoryFolderPresentation ||
            state?.Root == null || string.IsNullOrWhiteSpace(path))
            return null;
        foreach (object raw in AssetBrowserOtherSection.sections(state.Root))
        {
            if (raw is not ResourceListTreeViewItem section ||
                section.ItemsSource is not System.ComponentModel.ICollectionView)
                continue;
            string category = GetResourceSectionName(section)?.Trim();
            if (string.IsNullOrEmpty(category) ||
                !PresentNativeCategoryFolder(category) ||
                !path.StartsWith(category + "/", StringComparison.OrdinalIgnoreCase))
                continue;
            return category;
        }
        return null;
    }

    private static bool can_place_in_folder(
        AssetCollectionTreeState state, object resource, string path)
    {
        string category = GetNativeCollectionCategory(state, path);
        if (category == null)
            return true;
        foreach (object raw in AssetBrowserOtherSection.sections(state.Root))
        {
            if (raw is not TreeViewItem section ||
                !string.Equals(GetResourceSectionName(section), category, StringComparison.OrdinalIgnoreCase) ||
                section.ItemsSource is not System.ComponentModel.ICollectionView view)
                continue;
            IEnumerable source = state.NativeCategoryViews.TryGetValue(section,
                out NativeCategoryView projected)
                ? projected.OriginalSourceCollection
                : view.SourceCollection as IEnumerable;
            return source != null &&
                state.NativeCategoryCache.Contains(category, source, source, resource);
        }
        return false;
    }

    private static void clear_old_folders(
        AssetCollectionTreeState state, object resource, string targetPath)
    {
        if (state?.Document?.Collections == null || resource == null)
            return;
        var entry = AssetCollectionStore.MakeEntry(resource, StoreServices);
        if (entry == null)
            return;
        NativeAssetFolderAssignment.ClearExistingHomes(
            state.Document.Collections, entry, targetPath,
            path => GetNativeCollectionCategory(state, path));
    }

    internal static ResourceCreationCommands.FolderDestination GetCreateDestination(TreeView tree, TreeViewItem row)
    {
        if (tree == null || row?.Tag is not AssetCollectionNodeTag folder ||
            folder.IsFavorites || folder.IsRecent || folder.IsCollectionsRoot ||
            string.IsNullOrWhiteSpace(folder.CollectionName) ||
            !AssetCollectionTreeStates.TryGetValue(tree, out var state) ||
            state.Document == null || state.Data == null)
            return null;

        string path = folder.CollectionName;
        string category = GetNativeCollectionCategory(state, path);
        UndertaleData data = state.Data;
        var document = state.Document;
        bool CanAccept(IList resources)
        {
            if (resources == null || !ReferenceEquals(state.Data, data) ||
                !ReferenceEquals(state.Document, document) ||
                !ReferenceEquals(GetMainWindow()?.Data, data) ||
                !document.Collections.Any(definition =>
                    string.Equals(definition.Name, path, StringComparison.OrdinalIgnoreCase) ||
                    definition.Name.StartsWith(path + "/", StringComparison.OrdinalIgnoreCase)) ||
                !string.Equals(category, GetNativeCollectionCategory(state, path),
                    StringComparison.OrdinalIgnoreCase))
                return false;

            if (category == null)
                return true;

            foreach (TreeViewItem section in AssetBrowserOtherSection.sections(state.Root))
            {
                if (!string.Equals(GetResourceSectionName(section), category, StringComparison.OrdinalIgnoreCase))
                    continue;
                IEnumerable source = state.NativeCategoryViews.TryGetValue(section, out var projected)
                    ? projected.OriginalSourceCollection
                    : (section.ItemsSource as System.ComponentModel.ICollectionView)?.SourceCollection as IEnumerable;
                if (ReferenceEquals(source, resources))
                    return true;
            }
            return false;
        }

        return new ResourceCreationCommands.FolderDestination
        {
            CanAccept = CanAccept,
            Assign = (resources, created) =>
            {
                if (created == null || created.Count == 0 || !CanAccept(resources))
                    return;

                var members = new HashSet<object>(resources.Cast<object>(), ReferenceEqualityComparer.Instance);
                bool changed = false;
                foreach (object resource in created)
                {
                    update_resource_lookup_entry(state, resource, true);
                    if (members.Contains(resource) && can_place_in_folder(state, resource, path))
                        changed |= AssignResourceToAssetCollection(state, resource, path, false);
                }

                if (changed)
                {
                    ExpandAssetCollectionAncestors(state, path);
                    SaveAssetCollectionChanges(state, category != null);
                    RefreshAssetCollectionTree(state, category);
                }
            }
        };
    }

    private static void AddResourceToAssetCollection(AssetCollectionTreeState state, object resource, string collectionName, bool favorites)
    {
        if (state?.Document == null || resource is not UndertaleNamedResource)
            return;
        if (!favorites && !can_place_in_folder(state, resource, collectionName))
        {
            ShowMewMewMessage(GetMainWindow(),
                "This resource does not belong to the native category for '" +
                collectionName + "'. No resources or asset IDs were changed.",
                asset_browser_text.format("Asset Browser folder"), MessageBoxImage.Warning);
            return;
        }
        if (!AssignResourceToAssetCollection(state, resource, collectionName, favorites))
            return;
        string nativeCategory = favorites ? null : GetNativeCollectionCategory(state, collectionName);
        SaveAssetCollectionChanges(state, nativeCategory != null);
        RefreshAssetCollectionTree(state, nativeCategory);
    }

    private static bool AssignResourceToAssetCollection(AssetCollectionTreeState state, object resource,
        string collectionName, bool favorites)
    {
        var entry = AssetCollectionStore.MakeEntry(resource, StoreServices);
        if (entry == null)
            return false;
        List<AssetCollectionStore.Entry> entries;
        if (favorites)
            entries = state.Document.Favorites;
        else
        {
            var definition = state.Document.Collections.FirstOrDefault(x => string.Equals(x.Name, collectionName, StringComparison.OrdinalIgnoreCase));
            if (definition == null)
            {
                definition = new AssetCollectionStore.Definition { Name = collectionName };
                state.Document.Collections.Add(definition);
            }
            entries = definition.Entries;
        }
        if (!favorites)
            clear_old_folders(state, resource, collectionName);
        if (!AssetCollectionStore.ContainsEntry(entries, resource, StoreServices))
            entries.Add(entry);
        return true;
    }

    private static void remove_from_collection(AssetCollectionTreeState state, object resource, string collectionName, bool favorites)
    {
        if (state?.Document == null || resource == null)
            return;
        List<AssetCollectionStore.Entry> entries;
        if (favorites)
            entries = state.Document.Favorites;
        else
        {
            var definition = state.Document.Collections.FirstOrDefault(x => string.Equals(x.Name, collectionName, StringComparison.OrdinalIgnoreCase));
            if (definition == null)
                return;
            entries = definition.Entries;
        }
        entries.RemoveAll(entry => AssetCollectionStore.EntryMatches(entry, resource, StoreServices));
        string nativeCategory = favorites ? null : GetNativeCollectionCategory(state, collectionName);
        SaveAssetCollectionChanges(state, nativeCategory != null);
        RefreshAssetCollectionTree(state, nativeCategory);
    }

    private static void RemoveAssetCollectionEntry(AssetCollectionTreeState state, AssetCollectionStore.Entry entry, string collectionName, bool favorites, bool recent = false)
    {
        if (state?.Document == null || entry == null)
            return;
        List<AssetCollectionStore.Entry> entries;
        if (favorites)
            entries = state.Document.Favorites;
        else if (recent)
            entries = state.Document.Recent;
        else
        {
            var definition = state.Document.Collections.FirstOrDefault(x => string.Equals(x.Name, collectionName, StringComparison.OrdinalIgnoreCase));
            if (definition == null)
                return;
            entries = definition.Entries;
        }
        entries.RemoveAll(candidate => string.Equals(candidate.Type, entry.Type, StringComparison.OrdinalIgnoreCase) && string.Equals(candidate.Name, entry.Name, StringComparison.OrdinalIgnoreCase));
        string nativeCategory = !favorites && !recent ? GetNativeCollectionCategory(state, collectionName) : null;
        SaveAssetCollectionChanges(state, nativeCategory != null);
        if (recent)
            refresh_recent(state);
        else
            RefreshAssetCollectionTree(state, nativeCategory);
    }

    private static bool PromptAssetCollectionName(string title, string initial, out string value)
    {
        value = null;
        var window = new MewWindow
        {
            Title = title,
            Owner = GetMainWindow(),
            Width = 420,
            Height = 155,
            MinWidth = 340,
            MinHeight = 150,
            ResizeMode = ResizeMode.NoResize,
            ShowInTaskbar = false,
            WindowStartupLocation = WindowStartupLocation.CenterOwner
        };
        var root = new Grid { Margin = new Thickness(14) };
        root.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        root.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        root.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        var label = new TextBlock { Text = "Collection path (use / for subcollections)", TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 0, 0, 6) };
        Grid.SetRow(label, 0);
        root.Children.Add(label);
        var input = new TextBoxDark();
        input.Text = initial ?? string.Empty;
        input.Margin = new Thickness(0, 0, 0, 12);
        Grid.SetRow(input, 1);
        root.Children.Add(input);
        var buttons = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right };
        var ok = new ButtonDark { Content = "OK" };
        ok.MinWidth = 82;
        var cancel = new ButtonDark { Content = "Cancel" };
        cancel.MinWidth = 82;
        cancel.Margin = new Thickness(8, 0, 0, 0);
        buttons.Children.Add(ok);
        buttons.Children.Add(cancel);
        Grid.SetRow(buttons, 2);
        root.Children.Add(buttons);
        bool accepted = false;
        string acceptedValue = null;
        void Accept()
        {
            string candidate = (input.Text ?? string.Empty).Trim();
            if (candidate.Length == 0)
                return;
            acceptedValue = candidate;
            accepted = true;
            window.Close();
        }
        ok.Click += (_, _) => Accept();
        cancel.Click += (_, _) => window.Close();
        input.KeyDown += (_, e) =>
        {
            if (e.Key == Key.Enter)
            {
                e.Handled = true;
                Accept();
            }
        };
        window.PreviewKeyDown += (_, e) =>
        {
            if (e.Key == Key.Escape)
            {
                e.Handled = true;
                window.Close();
            }
        };
        window.Content = root;
        window.Loaded += (_, _) =>
        {
            input.Focus();
            if (!string.IsNullOrEmpty(initial) && initial.EndsWith("/", StringComparison.Ordinal))
                input.Select(input.Text.Length, 0);
            else
                input.SelectAll();
        };
        window.ShowDialog();
        value = acceptedValue;
        return accepted;
    }

    private static string clean_collection_path(string raw)
    {
        if (string.IsNullOrWhiteSpace(raw) || raw.Length > 240 || raw.Contains('\\'))
            return null;
        string[] parts = raw.Split('/');
        if (parts.Length > 12 || parts.Any(p => string.IsNullOrWhiteSpace(p) ||
            p.Trim() is "." or ".." || p.Any(char.IsControl)))
            return null;
        string normalized = string.Join("/", parts.Select(p => p.Trim()));
        return normalized.Length <= 240 ? normalized : null;
    }

    private static void ExpandAssetCollectionAncestors(AssetCollectionTreeState state, string path)
    {
        if (state == null || string.IsNullOrEmpty(path))
            return;
        string[] pieces = path.Split('/');
        string prefix = "";
        foreach (string piece in pieces)
        {
            prefix = prefix.Length == 0 ? piece : prefix + "/" + piece;
            state.ExpandedCollectionPaths.Add(prefix);
        }

        string category = GetNativeCollectionCategory(state, path);
        if (category != null && PresentNativeCategoryFolder(category))
        {
            foreach (object raw in AssetBrowserOtherSection.sections(state.Root))
                if (raw is TreeViewItem section &&
                    string.Equals(GetResourceSectionName(section), category, StringComparison.OrdinalIgnoreCase))
                {
                    state.Root.IsExpanded = true;
                    AssetBrowserOtherSection.category_parent(state.Root, section).IsExpanded = true;
                    section.IsExpanded = true;
                    return;
                }
        }
        else if (state.CollectionsSection != null)
            state.CollectionsSection.IsExpanded = true;
    }

    private static bool IsReservedAssetCollectionName(string name)
    {
        return string.Equals(name, "Favorites", StringComparison.OrdinalIgnoreCase) ||
               string.Equals(name, "★ Favorites", StringComparison.OrdinalIgnoreCase) ||
               string.Equals(name, "Recent", StringComparison.OrdinalIgnoreCase) ||
               string.Equals(name, "◷ Recent", StringComparison.OrdinalIgnoreCase) ||
               string.Equals(name, "Collections", StringComparison.OrdinalIgnoreCase);
    }

    private static AssetCollectionStore.Definition CreateAssetCollectionFromPrompt(AssetCollectionTreeState state, object resourceToAdd, string parentPath = null)
    {
        if (state?.Document == null)
            return null;
        string prefix = string.IsNullOrEmpty(parentPath) ? "" : parentPath.TrimEnd('/') + "/";
        string title = GetNativeCollectionCategory(state, prefix + "NewFolder") != null
            ? "New Folder" : "New Asset Collection";
        if (!PromptAssetCollectionName(title, prefix, out string name))
            return null;
        name = clean_collection_path(name);
        string warning = null;
        if (name == null)
            warning = "The collection path is invalid.";
        else if (!string.IsNullOrEmpty(parentPath) && !name.StartsWith(parentPath.TrimEnd('/') + "/", StringComparison.OrdinalIgnoreCase))
            warning = "The collection must stay inside the selected collection.";
        else if (IsReservedAssetCollectionName(name))
            warning = asset_browser_text.format("That name is reserved for an Asset Browser section.");
        else if (resourceToAdd is UndertaleNamedResource && !can_place_in_folder(state, resourceToAdd, name))
            warning = "This resource cannot be placed in that collection.";
        else if (state.Document.Collections.Any(x => string.Equals(x.Name, name, StringComparison.OrdinalIgnoreCase)))
            warning = "A collection named '" + name + "' already exists.";
        if (warning != null)
        {
            ShowMewMewMessage(GetMainWindow(), warning, "Asset Collections", MessageBoxImage.Warning);
            return null;
        }
        var definition = new AssetCollectionStore.Definition { Name = name };
        state.Document.Collections.Add(definition);
        if (resourceToAdd is UndertaleNamedResource)
        {
            var entry = AssetCollectionStore.MakeEntry(resourceToAdd, StoreServices);
            if (entry != null)
            {
                clear_old_folders(state, resourceToAdd, name);
                definition.Entries.Add(entry);
            }
        }
        SaveAssetCollectionChanges(state,
            GetNativeCollectionCategory(state, name) != null);
        ExpandAssetCollectionAncestors(state, name);
        RefreshAssetCollectionTree(state);
        return definition;
    }

    private static void RenameAssetCollectionFromPrompt(AssetCollectionTreeState state, AssetCollectionStore.Definition definition)
    {
        if (state?.Document == null || definition == null)
            return;
        if (!PromptAssetCollectionName("Rename Asset Collection", definition.Name, out string name))
            return;
        name = clean_collection_path(name);
        if (name == null || string.Equals(name, definition.Name, StringComparison.Ordinal))
            return;
        string old = definition.Name;
        var descendants = state.Document.Collections
            .Where(x => ReferenceEquals(x, definition) || x.Name.StartsWith(old + "/", StringComparison.OrdinalIgnoreCase))
            .ToArray();
        var owned = new HashSet<AssetCollectionStore.Definition>(descendants);
        var replacements = descendants.ToDictionary(x => x, x => name + x.Name.Substring(old.Length));
        string oldCategory = GetNativeCollectionCategory(state, old);
        string newCategory = GetNativeCollectionCategory(state, name);
        if ((oldCategory != null &&
                !string.Equals(oldCategory, newCategory, StringComparison.OrdinalIgnoreCase)) ||
            IsReservedAssetCollectionName(name) ||
            state.Document.Collections.Any(x => !owned.Contains(x) &&
                replacements.Values.Any(v => string.Equals(v, x.Name, StringComparison.OrdinalIgnoreCase))) ||
            replacements.Any(pair => pair.Key.Entries.Any(entry =>
                AssetCollectionStore.find_entry(state.ResourceLookup, entry) is object resource &&
                !can_place_in_folder(state, resource, pair.Value))))
        {
            ShowMewMewMessage(GetMainWindow(),
                "The new folder path conflicts with an existing folder or moves resources " +
                "outside their native category. No changes were made.",
                "Asset Collections", MessageBoxImage.Warning);
            return;
        }
        foreach (var pair in replacements)
            pair.Key.Name = pair.Value;
        var expanded = state.ExpandedCollectionPaths.ToArray();
        foreach (string path in expanded)
            if (path.Equals(old, StringComparison.OrdinalIgnoreCase) ||
                path.StartsWith(old + "/", StringComparison.OrdinalIgnoreCase))
            {
                state.ExpandedCollectionPaths.Remove(path);
                state.ExpandedCollectionPaths.Add(name + path.Substring(old.Length));
            }
        ExpandAssetCollectionAncestors(state, name);
        SaveAssetCollectionChanges(state, oldCategory != null || newCategory != null);
        RefreshAssetCollectionTree(state);
    }

    private static void DeleteAssetCollection(AssetCollectionTreeState state, AssetCollectionStore.Definition definition)
    {
        if (state?.Document?.Collections == null || definition == null)
            return;
        var owner = GetMainWindow();
        int descendants = state.Document.Collections.Count(x =>
            x.Name.StartsWith(definition.Name + "/", StringComparison.OrdinalIgnoreCase));
        string warning = "Delete the collection '" + definition.Name + "'?" +
            (descendants > 0 ? "\nThis also removes " + descendants + (descendants == 1 ? " subcollection." : " subcollections.") : "") +
            "\n\nThe resources inside will not be deleted.";
        var result = ShowMewMewDialog(owner, warning, "Delete Asset Collection", MessageBoxButton.YesNo, MessageBoxImage.Warning);
        if (result != MessageBoxResult.Yes)
            return;
        string deleted = definition.Name;
        state.Document.Collections.RemoveAll(x => string.Equals(x.Name, deleted, StringComparison.OrdinalIgnoreCase) ||
            x.Name.StartsWith(deleted + "/", StringComparison.OrdinalIgnoreCase));
        SaveAssetCollectionChanges(state,
            GetNativeCollectionCategory(state, deleted) != null);
        RefreshAssetCollectionTree(state);
    }

    private static void MoveAssetCollection(AssetCollectionTreeState state, AssetCollectionStore.Definition definition, int delta)
    {
        if (state?.Document?.Collections == null || definition == null)
            return;
        int index = state.Document.Collections.IndexOf(definition);
        int target = index + delta;
        if (index < 0 || target < 0 || target >= state.Document.Collections.Count)
            return;
        state.Document.Collections.RemoveAt(index);
        state.Document.Collections.Insert(target, definition);
        SaveAssetCollectionChanges(state,
            GetNativeCollectionCategory(state, definition.Name) != null);
        ExpandAssetCollectionAncestors(state, definition.Name);
        RefreshAssetCollectionTree(state);
    }

    internal static MenuItem make_resource_tools(ContextMenu menu, object resource)
    {
        for (int i = menu.Items.Count - 1; i >= 0; i--)
        {
            if (menu.Items[i] is FrameworkElement element &&
                (Equals(element.Tag, "MewMewAssetCollections") || Equals(element.Tag, "MewMewAssetCollectionsSeparator")))
                menu.Items.RemoveAt(i);
        }
        if (resource is not UndertaleNamedResource)
            return null;
        var state = GetActiveAssetCollectionState();
        if (state?.Document == null)
            return null;

        var organize = CreateMewMewContextMenuItem("Organize");
        organize.Tag = "MewMewAssetCollections";
        bool favorite = AssetCollectionStore.ContainsEntry(state.Document.Favorites, resource, StoreServices);
        var favoriteItem = CreateMewMewContextMenuItem(favorite ? "★ Remove from Favorites" : "☆ Add to Favorites");
        favoriteItem.Tag = "MewMewAssetCollections";
        favoriteItem.Click += (_, _) =>
        {
            if (favorite)
                remove_from_collection(state, resource, "Favorites", true);
            else
                AddResourceToAssetCollection(state, resource, "Favorites", true);
        };
        organize.Items.Add(favoriteItem);
        AddPluckMarkAction(organize, state, resource);

        if (AnyCategoryFolderPresentation)
        {
            var currentHomes = state.Document.Collections.Where(def =>
                GetNativeCollectionCategory(state, def.Name) != null &&
                AssetCollectionStore.ContainsEntry(def.Entries, resource, StoreServices))
                .ToArray();
            if (currentHomes.Length > 0)
            {
                var removeFolder = CreateMewMewContextMenuItem("Move to category root");
                removeFolder.Tag = "MewMewAssetCollections";
                removeFolder.Click += (_, _) =>
                {
                    foreach (var home in currentHomes)
                        home.Entries.RemoveAll(entry =>
                            AssetCollectionStore.EntryMatches(entry, resource, StoreServices));
                    SaveAssetCollectionChanges(state);
                    RefreshAssetCollectionTree(state);
                };
                organize.Items.Add(removeFolder);
            }
        }

        var collections = CreateMewMewContextMenuItem("Collections");
        collections.Tag = "MewMewAssetCollections";
        var newCollection = CreateMewMewContextMenuItem("New Collection…");
        newCollection.Click += (_, _) => CreateAssetCollectionFromPrompt(state, resource);
        collections.Items.Add(newCollection);
        if (state.Document.Collections.Count > 0)
            collections.Items.Add(new Separator());
        foreach (var definition in state.Document.Collections)
        {
            bool included = AssetCollectionStore.ContainsEntry(definition.Entries, resource, StoreServices);
            var toggle = new MenuItem { Header = new TextBlock { Text = definition.Name } };
            toggle.IsCheckable = true;
            toggle.IsChecked = included;
            toggle.StaysOpenOnClick = false;
            toggle.Click += (_, _) =>
            {
                if (included)
                    remove_from_collection(state, resource, definition.Name, false);
                else
                    AddResourceToAssetCollection(state, resource, definition.Name, false);
            };
            collections.Items.Add(toggle);
        }
        organize.Items.Add(collections);
        return organize;
    }
}
