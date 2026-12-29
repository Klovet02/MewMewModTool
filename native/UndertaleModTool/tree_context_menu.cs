using System;
using System.Linq;
using System.Collections.Generic;
using System.Windows.Input;
using System.Runtime.CompilerServices;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using UndertaleModTool;
using UndertaleModLib;
using UndertaleModLib.Models;
using UndertaleModTool.Windows;

internal static class AssetBrowserContextMenuRouter
{
    private sealed class State
    {
        internal MainWindow Main;
        internal TreeView Tree;
        internal bool ImportingDrop;
    }

    private static readonly ConditionalWeakTable<TreeView, State> States = new();
    private static readonly object OwnedCreateTag = new();
    private static readonly object OwnedExportTag = new();
    private static readonly object OwnedSearchTag = new();
    private static readonly object OwnedObjectDescriptionTag = new();
    private static readonly Dictionary<Key, ResourceCreationCommands.Kind> AssetShortcuts = new()
    {
        [Key.C] = ResourceCreationCommands.Kind.Script,
        [Key.O] = ResourceCreationCommands.Kind.Object,
        [Key.R] = ResourceCreationCommands.Kind.Room,
        [Key.A] = ResourceCreationCommands.Kind.Shader,
        [Key.P] = ResourceCreationCommands.Kind.Path,
        [Key.T] = ResourceCreationCommands.Kind.Timeline,
        [Key.S] = ResourceCreationCommands.Kind.Sprite,
        [Key.U] = ResourceCreationCommands.Kind.Sound,
        [Key.F] = ResourceCreationCommands.Kind.Font,
        [Key.I] = ResourceCreationCommands.Kind.Code
    };

    private static string GestureFor(ResourceCreationCommands.Kind kind)
    {
        Key key = AssetShortcuts.FirstOrDefault(pair => pair.Value == kind).Key;
        return key == Key.None ? string.Empty : "Alt+" + key;
    }

    internal static void init(object mainWindow)
    {
        if (mainWindow is not MainWindow main ||
            main.FindName("MainTree") is not TreeView tree ||
            States.TryGetValue(tree, out _))
            return;

        var state = new State { Main = main, Tree = tree };
        States.Add(tree, state);
        tree.ContextMenu ??= new ContextMenuDark();
        tree.AddHandler(FrameworkElement.ContextMenuOpeningEvent,
            new ContextMenuEventHandler((_, e) => OnOpening(state, e)), true);
        main.PreviewKeyDown += (_, e) => handle_shortcut(tree, e);
        main.PreviewDragEnter += (_, e) => media_drag_over(state, e);
        main.PreviewDragOver += (_, e) => media_drag_over(state, e);
        main.PreviewDrop += async (_, e) => await media_drop_async(state, e);
        tree.PreviewDragEnter += (_, e) => media_drag_over(state, e);
        tree.PreviewDragOver += (_, e) => media_drag_over(state, e);
        tree.PreviewDrop += async (_, e) => await media_drop_async(state, e);
    }

    internal static bool handle_shortcut(TreeView tree, KeyEventArgs e)
    {
        if (e.Handled || Keyboard.Modifiers != ModifierKeys.Alt ||
            tree == null || !States.TryGetValue(tree, out State state) ||
            !AssetShortcuts.TryGetValue(e.Key == Key.System ? e.SystemKey : e.Key, out var kind) ||
            state.Main.Data == null)
            return false;
        e.Handled = true;
        if (!e.IsRepeat && !state.ImportingDrop && state.Main.IsEnabled)
        {
            var destination = get_drop_destination(state, tree.SelectedItem as TreeViewItem);
            if (kind == ResourceCreationCommands.Kind.Code
                ? ResourceCreationCommands.CanImportCode(state.Main, destination)
                : ResourceCreationCommands.CanUseDestination(state.Main, kind, destination))
                _ = RunAssetShortcutAsync(state, kind, destination);
        }
        return true;
    }

    private static async System.Threading.Tasks.Task RunAssetShortcutAsync(State state,
        ResourceCreationCommands.Kind kind, ResourceCreationCommands.FolderDestination destination)
    {
        state.ImportingDrop = true;
        try
        {
            switch (kind)
            {
                case ResourceCreationCommands.Kind.Code:
                    await ResourceCreationCommands.ImportCodeAsync(state.Main, destination);
                    break;
                case ResourceCreationCommands.Kind.Sprite:
                    await ResourceCreationCommands.ImportSpritesAsync(state.Main, destination);
                    break;
                case ResourceCreationCommands.Kind.Sound:
                    await ResourceCreationCommands.ImportSoundAsync(state.Main, destination);
                    break;
                case ResourceCreationCommands.Kind.Font:
                    await ResourceCreationCommands.ImportFontsAsync(state.Main, destination);
                    break;
                default:
                    ResourceCreationCommands.CreateNative(state.Main, state.Tree, kind, destination);
                    break;
            }
        }
        catch (Exception ex)
        {
            error_log.Report(nameof(RunAssetShortcutAsync) + ": ", ex, showInOutput: true);
        }
        finally
        {
            state.ImportingDrop = false;
        }
    }

    private static bool get_media_drop(DragEventArgs e, out string[] files)
    {
        files = null;
        if (!e.Data.GetDataPresent(DataFormats.FileDrop, true) ||
            e.Data.GetData(DataFormats.FileDrop, true) is not string[] paths ||
            paths.Length == 0 || !(paths.Length == 1 && ResourceCreationCommands.IsDroppedContainer(paths[0])) &&
            !paths.All(DroppedGmlFile.IsGml) &&
            paths.Any(path => ResourceCreationCommands.DroppedMediaKind(path) == null))
            return false;
        files = paths;
        return true;
    }

    private static ResourceCreationCommands.FolderDestination get_drop_destination(State state, TreeViewItem hit)
    {
        for (TreeViewItem row = hit; row != null; row = ItemsControl.ItemsControlFromItemContainer(row) as TreeViewItem)
        {
            var destination = AssetCollections.GetCreateDestination(state.Tree, row);
            if (destination != null)
                return destination;
        }
        return null;
    }

    private static bool can_drop_media(State state, DragEventArgs e, string[] files,
        out ResourceCreationCommands.FolderDestination destination)
    {
        TreeViewItem hit = HitItem(e.OriginalSource);
        destination = get_drop_destination(state, hit);
        return !state.ImportingDrop && !help_menu.IsHelpNode(hit) &&
            e.AllowedEffects.HasFlag(DragDropEffects.Copy) &&
            ResourceCreationCommands.CanImportDroppedAssets(state.Main, files, destination);
    }

    private static void media_drag_over(State state, DragEventArgs e)
    {
        if (!get_media_drop(e, out string[] files))
            return;
        e.Effects = can_drop_media(state, e, files, out _) ? DragDropEffects.Copy : DragDropEffects.None;
        e.Handled = true;
    }

    private static async System.Threading.Tasks.Task media_drop_async(State state, DragEventArgs e)
    {
        if (!get_media_drop(e, out string[] files))
            return;
        e.Handled = true;
        if (!can_drop_media(state, e, files, out var destination))
        {
            e.Effects = DragDropEffects.None;
            return;
        }
        e.Effects = DragDropEffects.Copy;
        state.ImportingDrop = true;
        var opened = state.Main.Data;
        try
        {
            await state.Main.Dispatcher.InvokeAsync(() => { }, System.Windows.Threading.DispatcherPriority.ApplicationIdle);
            if (ReferenceEquals(state.Main.Data, opened))
                await ResourceCreationCommands.ImportDroppedAssetsAsync(state.Main, files, destination);
        }
        catch (Exception ex)
        {
            error_log.Report(nameof(media_drop_async) + ": ", ex, showInOutput: true);
        }
        finally
        {
            state.ImportingDrop = false;
        }
    }

    private static TreeViewItem HitItem(object original)
    {
        DependencyObject node = original as DependencyObject;
        while (node != null)
        {
            if (node is TreeViewItem item)
                return item;
            try
            {
                node = VisualTreeHelper.GetParent(node);
            }
            catch (InvalidOperationException)
            {
                return null;
            }
        }
        return null;
    }

    private static bool IsBrowserBackground(TreeViewItem item)
        => item == null ||
            (item is not ResourceListTreeViewItem &&
             string.Equals(item.Header?.ToString(), "Data", StringComparison.Ordinal));

    private static void OnOpening(State state, ContextMenuEventArgs e)
    {
        if (state?.Main == null)
            return;

        TreeViewItem hit = HitItem(e.OriginalSource);
        if (help_menu.IsHelpNode(hit))
        {
            e.Handled = true;
            return;
        }
        if (state.Main.Data == null)
        {
            if (IsBrowserBackground(hit) && state.Tree.ContextMenu?.Items.Count == 0)
                e.Handled = true;
            return;
        }
        ContextMenu resourceMenu = hit?.ContextMenu ?? state.Tree.ContextMenu;
        if (resourceMenu != null)
        {
            foreach (FrameworkElement previous in resourceMenu.Items.OfType<FrameworkElement>()
                .Where(item => ReferenceEquals(item.Tag, OwnedExportTag) || ReferenceEquals(item.Tag, OwnedObjectDescriptionTag) || ReferenceEquals(item.Tag, OwnedSearchTag)).ToArray())
                resourceMenu.Items.Remove(previous);

            object resource = AssetCollections.get_selected_resource(hit);
            foreach (var old in resourceMenu.Items.OfType<MenuItem>().Where(value => Equals(value.Tag, "MewMewAssetOpenSplitView")).ToArray())
                resourceMenu.Items.Remove(old);
            var splitData = state.Main.Data;
            var target = SplitCodeNavigation.code_for(resource);
            var definition = resource as UndertaleModLib.Models.UndertaleGameObject;
            var room = state.Main.get_active_room_editor();
            var roomContext = room?.DataContext;
            bool validCode = target != null && splitData?.Code?.Contains(target) == true;
            var splitResource = resource as UndertaleNamedResource;
            bool validResource = splitResource != null && (splitResource is not UndertaleModLib.Models.UndertaleScript || !validCode) &&
                state.Main.HasEditorForAsset(splitResource) &&
                splitData != null && splitData.IndexOf(splitResource, false) >= 0;
            if (validCode || validResource)
            {
                var open = new MenuItemDark
                {
                    Header = "Open in Split View",
                    Tag = "MewMewAssetOpenSplitView",
                    ToolTip = definition != null && room != null
                        ? "Open " + definition.Name?.Content + " in a Split Object companion while keeping the room open."
                        : room != null && validCode ? null : "Open " + (validResource ? splitResource.Name?.Content : target?.Name?.Content) + " in the right Split View pane without changing the left editor.",
                    IsEnabled = room != null && (definition != null || validCode) ||
                        ((validResource || validCode) && state.Main.Selected != null && !SplitCodeNavigation.same_resource(state.Main.Selected as UndertaleModLib.UndertaleNamedResource, validResource ? splitResource : target))
                };
                open.Click += async (_, _) =>
                {
                    if (!ReferenceEquals(state.Main.Data, splitData))
                        return;
                    if (room != null && (definition != null || validCode))
                    {
                        if (ReferenceEquals(room, state.Main.get_active_room_editor()) && ReferenceEquals(room.DataContext, roomContext))
                        {
                            if (definition != null)
                                await room.open_split_obj(definition);
                            else
                                await room.open_split_code(target);
                        }
                    }
                    else
                        await state.Main.set_secondary(validResource ? splitResource : target);
                };
                resourceMenu.Items.Insert(Math.Min(1, resourceMenu.Items.Count), open);
            }
            var nativeReferences = resourceMenu.Items.OfType<MenuItem>().FirstOrDefault(item => item.Name == "FindAllReferences");
            if (nativeReferences != null)
                nativeReferences.Visibility = Visibility.Visible;
            if (resource is UndertaleNamedResource named && !string.IsNullOrWhiteSpace(named.Name?.Content))
            {
                string resourceName = named.Name.Content;
                UndertaleData openedData = state.Main.Data;
                bool CurrentData() => openedData != null && ReferenceEquals(state.Main.Data, openedData);
                var search = new MenuItemDark { Header = "Search usages", Tag = OwnedSearchTag,
                    Icon = asset_browser_ui.CreateGameMakerMenuIcon("Search") };
                var searchCode = new MenuItemDark { Header = "Search in Code",
                    ToolTip = "Search all GML for references to " + resourceName + "." };
                searchCode.Click += (_, e) =>
                {
                    e.Handled = true;
                    if (CurrentData())
                        SearchInCodeWindow.OpenFindReferencesSearch(state.Main, openedData, resourceName, state.Main);
                };
                search.Items.Add(searchCode);
                if (resource is UndertaleGameObject roomObject)
                {
                    var findRooms = new MenuItemDark { Header = "Find Objects in Rooms" };
                    findRooms.Click += (_, e) =>
                    {
                        e.Handled = true;
                        if (CurrentData() && openedData.GameObjects.Contains(roomObject))
                            SearchInCodeWindow.OpenFindReferencesSearch(state.Main, openedData, roomObject.Name?.Content, state.Main, true);
                    };
                    search.Items.Add(findRooms);
                }
                if (UndertaleResourceReferenceMap.IsTypeReferenceable(resource.GetType()))
                {
                    var allReferences = new MenuItemDark { Header = "Find all references" };
                    allReferences.Click += (_, e) =>
                    {
                        e.Handled = true;
                        if (CurrentData() && (resource is not UndertaleGameObject obj || openedData.GameObjects.Contains(obj)))
                        {
                            var dialog = new FindReferencesTypesDialog(named, openedData) { Owner = state.Main };
                            dialog.ShowDialog();
                        }
                    };
                    search.Items.Add(allReferences);
                }
                if (nativeReferences != null)
                    nativeReferences.Visibility = Visibility.Collapsed;
                if (resourceMenu.Items.OfType<FrameworkElement>().LastOrDefault(item => item.Visibility == Visibility.Visible) is MenuItem)
                    resourceMenu.Items.Add(new Separator { Tag = OwnedSearchTag });
                resourceMenu.Items.Add(search);
            }
            if (resource is UndertaleModLib.Models.UndertaleGameObject gameObject &&
                state.Main.Data is UndertaleModLib.UndertaleData data && data.GameObjects.Contains(gameObject) &&
                !string.IsNullOrWhiteSpace(gameObject.Name?.Content))
            {
                string name = gameObject.Name.Content;
                resourceMenu.Items.Add(new Separator { Tag = OwnedObjectDescriptionTag });
                var description = new MenuItem
                {
                    Header = "Set Object Description…",
                    ToolTip = "Set the Code Tooltip description for " + name + ".",
                    IsEnabled = Settings.Instance.ObjectDescriptions,
                    Tag = OwnedObjectDescriptionTag
                };
                description.Click += (_, _) =>
                {
                    if (Settings.Instance.ObjectDescriptions && ReferenceEquals(state.Main.Data, data) &&
                        data.GameObjects.Contains(gameObject) && string.Equals(gameObject.Name?.Content, name, StringComparison.Ordinal))
                        ObjectDescriptionMetadata.Edit(gameObject, state.Main);
                };
                resourceMenu.Items.Add(description);
            }
            var action = AssetQuickExport.GetAssetQuickExportAction(state.Main, resource);
            if (action.Run != null && !resourceMenu.Items.OfType<MenuItem>().Any(item => Equals(item.Header, action.Title)))
            {
                resourceMenu.Items.Add(new Separator { Tag = OwnedExportTag });
                var export = new MenuItem
                {
                    Header = action.Title,
                    ToolTip = action.ToolTip,
                    IsEnabled = action.Enabled,
                    Tag = OwnedExportTag
                };
                export.Click += async (_, _) => await action.Run();
                resourceMenu.Items.Add(export);
            }
        }
        ResourceListTreeViewItem category = create_rules.FindNativeCategory(hit);
        var destination = AssetCollections.GetCreateDestination(state.Tree, hit);
        if (category == null && destination == null && !IsBrowserBackground(hit))
            return;

        ContextMenu menu = hit?.ContextMenu ?? state.Tree.ContextMenu;
        if (menu == null)
            return;
        foreach (MenuItem previous in menu.Items.OfType<MenuItem>()
            .Where(x => ReferenceEquals(x.Tag, OwnedCreateTag)).ToArray())
            menu.Items.Remove(previous);

        bool deny = category != null && create_rules.DeniesNativeAdd(hit);
        foreach (MenuItem nativeAdd in menu.Items.OfType<MenuItem>()
            .Where(x => string.Equals(x.Header?.ToString(), "Add",
                StringComparison.OrdinalIgnoreCase)))
            nativeAdd.Visibility = deny ? Visibility.Collapsed : Visibility.Visible;

        menu.Items.Add(make_create_menu(state, destination));
    }

    private static MenuItem CreateResourceMenuItem(string title, string category, string iconKey = null)
    {
        var item = new MenuItem { Header = title };
        var sprite = iconKey == null
            ? asset_browser_ui.GetGameMakerResourceIcon(category)
            : asset_browser_ui.GetGameMakerUiIcon(iconKey);
        if (sprite != null)
        {
            item.Icon = new Image
            {
                Source = sprite,
                Width = 18,
                Height = 18,
                Stretch = Stretch.Uniform,
                SnapsToDevicePixels = true,
                IsHitTestVisible = false
            };
        }
        return item;
    }

    private static void AddNativeCreateMenuItem(State state, MenuItem parent,
        string title, string category, ResourceCreationCommands.Kind kind,
        ResourceCreationCommands.FolderDestination destination)
    {
        var item = CreateResourceMenuItem(title, category);
        item.InputGestureText = GestureFor(kind);
        item.IsEnabled = ResourceCreationCommands.CanUseDestination(state.Main, kind, destination);
        if (!ResourceCreationCommands.CanCreateNative(state.Main, kind))
            item.ToolTip = "This game does not support this resource type.";
        item.Click += (_, _) => ResourceCreationCommands.CreateNative(state.Main, state.Tree, kind, destination);
        parent.Items.Add(item);
    }

    private static MenuItem make_create_menu(State state, ResourceCreationCommands.FolderDestination destination)
    {
        var create = new MenuItem { Header = "Create", Tag = OwnedCreateTag };
        AddNativeCreateMenuItem(state, create, "Create Object", "Objects", ResourceCreationCommands.Kind.Object, destination);
        AddNativeCreateMenuItem(state, create, "Create Room", "Rooms", ResourceCreationCommands.Kind.Room, destination);
        AddNativeCreateMenuItem(state, create, "Create Script", "Scripts", ResourceCreationCommands.Kind.Script, destination);
        AddNativeCreateMenuItem(state, create, "Create Shader", "Shaders", ResourceCreationCommands.Kind.Shader, destination);
        AddNativeCreateMenuItem(state, create, "Create Path", "Paths", ResourceCreationCommands.Kind.Path, destination);
        AddNativeCreateMenuItem(state, create, "Create Timeline", "Timelines", ResourceCreationCommands.Kind.Timeline, destination);

        if (ResourceCreationCommands.CanCreateNative(state.Main, ResourceCreationCommands.Kind.ParticleSystem))
            AddNativeCreateMenuItem(state, create, "Create Particle System", "Particle systems",
                ResourceCreationCommands.Kind.ParticleSystem, destination);

        create.Items.Add(new Separator());

        var room = CreateResourceMenuItem("Import Room…", "Rooms");
        room.IsEnabled = ResourceCreationCommands.CanUseDestination(state.Main, ResourceCreationCommands.Kind.Room, destination);
        room.Click += async (_, _) => await ResourceCreationCommands.ImportRoomsAsync(state.Main, destination);
        create.Items.Add(room);

        var code = CreateResourceMenuItem("Import Code", "Scripts");
        code.InputGestureText = GestureFor(ResourceCreationCommands.Kind.Code);
        code.IsEnabled = ResourceCreationCommands.CanImportCode(state.Main, destination);
        code.Click += async (_, _) => await ResourceCreationCommands.ImportCodeAsync(state.Main, destination);
        create.Items.Add(code);

        var sprite = CreateResourceMenuItem("Import Sprite(s)", "Sprites", "ImportSprite");
        sprite.InputGestureText = GestureFor(ResourceCreationCommands.Kind.Sprite);
        sprite.ToolTip = "Choose a folder to import sprites from";
        sprite.IsEnabled = destination == null || ResourceCreationCommands.CanUseDestination(state.Main, ResourceCreationCommands.Kind.Sprite, destination);
        sprite.Click += async (_, _) => await ResourceCreationCommands.ImportSpritesAsync(state.Main, destination);
        create.Items.Add(sprite);

        var audio = CreateResourceMenuItem("Import Audio", "Sounds");
        audio.IsEnabled = destination == null || ResourceCreationCommands.CanUseDestination(state.Main, ResourceCreationCommands.Kind.Sound, destination);
        var sound = CreateResourceMenuItem("Import Sound", "Sounds");
        sound.InputGestureText = GestureFor(ResourceCreationCommands.Kind.Sound);
        sound.ToolTip = "Choose a sound to import";
        sound.IsEnabled = destination == null || ResourceCreationCommands.CanUseDestination(state.Main, ResourceCreationCommands.Kind.Sound, destination);
        sound.Click += async (_, _) => await ResourceCreationCommands.ImportSoundAsync(state.Main, destination);
        audio.Items.Add(sound);
        var multipleSounds = CreateResourceMenuItem("Import multiple Sounds", "Sounds");
        multipleSounds.ToolTip = "Choose a folder to import sounds from";
        multipleSounds.IsEnabled = destination == null || ResourceCreationCommands.CanUseDestination(state.Main, ResourceCreationCommands.Kind.Sound, destination);
        multipleSounds.Click += async (_, _) =>
            await ResourceCreationCommands.ImportMultipleSoundsAsync(state.Main, destination);
        audio.Items.Add(multipleSounds);
        create.Items.Add(audio);

        var shaders = CreateResourceMenuItem("Import Shader(s)", "Shaders");
        shaders.ToolTip = "Choose a folder to import shaders from";
        shaders.IsEnabled = destination == null || ResourceCreationCommands.CanUseDestination(state.Main, ResourceCreationCommands.Kind.Shader, destination);
        shaders.Click += async (_, _) => await ResourceCreationCommands.ImportShadersAsync(state.Main, destination);
        create.Items.Add(shaders);

        var fonts = CreateResourceMenuItem("Import Font Atlases", "Fonts");
        fonts.InputGestureText = GestureFor(ResourceCreationCommands.Kind.Font);
        fonts.ToolTip = "Choose a folder to import font atlases from";
        fonts.IsEnabled = destination == null || ResourceCreationCommands.CanUseDestination(state.Main, ResourceCreationCommands.Kind.Font, destination);
        fonts.Click += async (_, _) => await ResourceCreationCommands.ImportFontsAsync(state.Main, destination);
        create.Items.Add(fonts);

        return create;
    }
}
