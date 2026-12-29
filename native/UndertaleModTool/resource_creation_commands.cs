using System;
using System.Collections;
using System.Collections.Generic;
using System.ComponentModel;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using UndertaleModLib;
using UndertaleModLib.Models;
using UndertaleModTool;

internal static class ResourceCreationCommands
{
    internal enum Kind { Object, Script, Room, Path, Shader, Timeline, ParticleSystem, Sprite, Sound, Font, Code }

    internal sealed class FolderDestination
    {
        internal Func<IList, bool> CanAccept { get; init; }
        internal Action<IList, IReadOnlyList<object>> Assign { get; init; }
    }

    internal static bool CanUseDestination(MainWindow main, Kind kind, FolderDestination destination)
    {
        IList resources = main?.Data is UndertaleData data ? ResourceList(data, kind) : null;
        return resources != null && (destination == null || destination.CanAccept(resources));
    }

    private static IList ResourceList(UndertaleData data, Kind kind)
        => kind switch
        {
            Kind.Object => data.GameObjects as IList,
            Kind.Script => data.Scripts as IList,
            Kind.Room => data.Rooms as IList,
            Kind.Path => data.Paths as IList,
            Kind.Shader => data.Shaders as IList,
            Kind.Timeline => data.Timelines as IList,
            Kind.Sprite => data.Sprites as IList,
            Kind.Sound => data.Sounds as IList,
            Kind.Font => data.Fonts as IList,
            Kind.ParticleSystem when data.IsVersionAtLeast(2023, 8)
                => data.ParticleSystems as IList,
            _ => null
        };

    internal static bool CanCreateNative(MainWindow main, Kind kind)
        => main?.Data is UndertaleData data && ResourceList(data, kind) != null;

    private static bool HasMatchingName(ResourceListTreeViewItem item, Kind kind)
    {
        string name = item.Header?.ToString()?.Trim();
        return kind switch
        {
            Kind.Object => string.Equals(name, "Game objects", StringComparison.OrdinalIgnoreCase) ||
                           string.Equals(name, "Objects", StringComparison.OrdinalIgnoreCase),
            Kind.Script => string.Equals(name, "Scripts", StringComparison.OrdinalIgnoreCase),
            Kind.Room => string.Equals(name, "Rooms", StringComparison.OrdinalIgnoreCase),
            Kind.Path => string.Equals(name, "Paths", StringComparison.OrdinalIgnoreCase),
            Kind.Shader => string.Equals(name, "Shaders", StringComparison.OrdinalIgnoreCase),
            Kind.Timeline => string.Equals(name, "Timelines", StringComparison.OrdinalIgnoreCase),
            Kind.ParticleSystem => string.Equals(name, "Particle systems", StringComparison.OrdinalIgnoreCase),
            _ => false
        };
    }

    internal static void CreateNative(MainWindow main, TreeView tree, Kind kind, FolderDestination destination = null)
    {
        UndertaleData opened = main?.Data;
        if (opened == null || tree == null)
            return;

        IList backingList = ResourceList(opened, kind);
        if (backingList == null)
        {
            MessageBox.Show(main, "This game does not contain the resource table required for " + kind + ".",
                "Create resource", MessageBoxButton.OK, MessageBoxImage.Warning);
            return;
        }

        if (destination != null && !destination.CanAccept(backingList))
            return;

        ResourceListTreeViewItem category = null;
        if (tree.Items.Count > 0 && tree.Items[0] is TreeViewItem root)
        {
            ResourceListTreeViewItem[] sections = root.Items.OfType<ResourceListTreeViewItem>().ToArray();
            category = sections.FirstOrDefault(section =>
            {
                object source = (section.ItemsSource as ICollectionView)?.SourceCollection ??
                    section.ItemsSource;
                return backingList != null && ReferenceEquals(source, backingList);
            }) ?? sections.FirstOrDefault(section => HasMatchingName(section, kind));
        }

        if (category == null)
        {
            string detail = "Could not locate the native " + kind + " category.";
            MessageBox.Show(main, detail,
                "Create resource", MessageBoxButton.OK, MessageBoxImage.Warning);
            return;
        }
        int previousCount = backingList.Count;
        if (InvokeNativeAdd(main, tree, category) && destination != null &&
            ReferenceEquals(main.Data, opened) && ReferenceEquals(ResourceList(opened, kind), backingList) &&
            NativeAssetFolderAssignment.GetSingleAppendedResource(backingList, previousCount) is object created)
        {
            try
            {
                destination.Assign(backingList, new[] { created });
                main.HighlightObject(created);
            }
            catch (Exception ex)
            {
                error_log.Report("Native folder resource assignment failed: ", ex, showInOutput: true);
            }
        }
    }

    internal static bool InvokeNativeAdd(MainWindow main, TreeView tree, TreeViewItem target)
    {
        UndertaleData opened = main?.Data;
        if (opened == null || tree == null || target is not ResourceListTreeViewItem section ||
            create_rules.DeniesNativeAdd(target))
            return false;
        try
        {
            target.IsSelected = true;
            if (!ReferenceEquals(tree.SelectedItem, target) ||
                !ReferenceEquals(main.Data, opened))
                throw new InvalidOperationException("The selected resource category changed.");
            main.MenuItem_Add_Click(section, new RoutedEventArgs());
            return true;
        }
        catch (Exception ex)
        {
            MessageBox.Show(main, ex.Message,
                "The resource could not be created.", MessageBoxButton.OK, MessageBoxImage.Error);
            return false;
        }
    }

    internal static bool CanImportCode(MainWindow main, FolderDestination destination)
        => main?.Data?.Code != null && (destination == null ||
            CanUseDestination(main, Kind.Script, destination) || CanUseDestination(main, Kind.Object, destination));

    internal static Task ImportCodeAsync(MainWindow main, FolderDestination destination = null)
        => ImportUsingScriptAsync(main, "ImportGML.csx", "Import Code", Kind.Script, destination, Kind.Object);

    internal static Task ImportRoomsAsync(MainWindow main, FolderDestination destination = null)
        => ImportUsingScriptAsync(main, "ImportRooms.csx", "Import Room", Kind.Room, destination);

    internal static Task ImportSpritesAsync(MainWindow main, FolderDestination destination = null)
        => ImportUsingScriptAsync(main, "ImportGraphics.csx", "Import sprites", Kind.Sprite, destination);

    internal static Task ImportSoundAsync(MainWindow main, FolderDestination destination = null)
        => ImportUsingScriptAsync(main, "ImportSingleSound.csx", "Import sound", Kind.Sound, destination);

    internal static Task ImportMultipleSoundsAsync(MainWindow main, FolderDestination destination = null)
        => ImportUsingScriptAsync(main, "ImportSounds.csx", "Import multiple sounds", Kind.Sound, destination);

    internal static Task ImportShadersAsync(MainWindow main, FolderDestination destination = null)
        => ImportUsingScriptAsync(main, "ImportShaders.csx", "Import shaders", Kind.Shader, destination);

    internal static Task ImportFontsAsync(MainWindow main, FolderDestination destination = null)
        => ImportUsingScriptAsync(main, "ImportFonts.csx", "Import font atlases", Kind.Font, destination);

    internal static bool IsDroppedContainer(string path)
        => Directory.Exists(path) || string.Equals(Path.GetExtension(path), ".zip", StringComparison.OrdinalIgnoreCase);

    internal static bool CanImportDroppedAssets(MainWindow main, string[] paths, FolderDestination destination)
        => main?.Data != null && main.IsEnabled && paths?.Length > 0 &&
            (paths.Length == 1 && IsDroppedContainer(paths[0]) ||
                paths.All(path => DroppedGmlFile.IsGml(path) && !Directory.Exists(path)) && CanImportCode(main, destination) ||
                CanImportDroppedMedia(main, paths, destination));

    internal static async Task ImportDroppedAssetsAsync(MainWindow main, string[] paths, FolderDestination destination)
    {
        if (!CanImportDroppedAssets(main, paths, destination))
            return;
        if (paths.All(path => DroppedGmlFile.IsGml(path) && !Directory.Exists(path)))
        {
            await ImportUsingScriptAsync(main, "ImportGML.csx", "Import Code", Kind.Script,
                destination, Kind.Object, droppedFiles: paths);
            return;
        }
        if (paths.Length != 1 || !IsDroppedContainer(paths[0]))
        {
            await ImportDroppedMediaAsync(main, paths, destination);
            return;
        }

        string temporary = null;
        UndertaleData opened = main.Data;
        try
        {
            var plan = await Task.Run(() =>
            {
                string root = Path.GetFullPath(paths[0]);
                if (!Directory.Exists(root))
                {
                    temporary = Directory.CreateTempSubdirectory("mewmew-import-").FullName;
                    DroppedAssetFolder.Extract(root, temporary);
                    root = temporary;
                }
                return DroppedAssetFolder.Detect(root);
            });
            if (!ReferenceEquals(main.Data, opened))
                return;

            switch (plan.Type)
            {
                case DroppedAssetFolder.Kind.Object:
                    if (!CanUseDestination(main, Kind.Object, destination) || !CanImportCode(main, destination))
                        throw new InvalidDataException("The selected folder cannot accept imported objects.");
                    await ImportUsingScriptAsync(main, "ImportGML.csx", "Import Code", Kind.Script,
                        destination, Kind.Object, droppedFolder: plan.Folder);
                    break;
                case DroppedAssetFolder.Kind.Code:
                    if (!CanImportCode(main, destination))
                        throw new InvalidDataException("The selected folder cannot accept imported code.");
                    await ImportUsingScriptAsync(main, "ImportGML.csx", "Import Code", Kind.Script,
                        destination, Kind.Object, droppedFolder: plan.Folder);
                    break;
                case DroppedAssetFolder.Kind.RoomPackage:
                    if (!CanUseDestination(main, Kind.Room, destination))
                        throw new InvalidDataException("The selected folder cannot accept imported rooms.");
                    await ImportUsingScriptAsync(main, "ImportRooms.csx", "Import Room", Kind.Room,
                        destination, droppedFolder: plan.Folder);
                    break;
                case DroppedAssetFolder.Kind.SpritePackage:
                    if (!CanUseDestination(main, Kind.Sprite, destination))
                        throw new InvalidDataException("The selected folder cannot accept imported sprites.");
                    await ImportUsingScriptAsync(main, "ImportGraphics.csx", "Import sprites", Kind.Sprite,
                        destination, droppedFolder: plan.Folder);
                    break;
                case DroppedAssetFolder.Kind.Media:
                    if (!CanImportDroppedMedia(main, plan.Files, destination))
                        throw new InvalidDataException("The selected folder cannot accept the imported assets.");
                    await ImportDroppedMediaAsync(main, plan.Files, destination);
                    break;
            }
        }
        catch (Exception ex)
        {
            MessageBox.Show(main, ex.Message, "Import dropped assets", MessageBoxButton.OK, MessageBoxImage.Error);
        }
        finally
        {
            if (temporary != null)
                try { Directory.Delete(temporary, true); }
                catch (Exception ex) { error_log.Report("Import temporary directory cleanup: ", ex); }
        }
    }

    internal static Kind? DroppedMediaKind(string file)
    {
        return Path.GetExtension(file)?.ToLowerInvariant() switch
        {
            ".png" or ".gif" => Kind.Sprite,
            ".wav" or ".ogg" => Kind.Sound,
            _ => null
        };
    }

    internal static bool CanImportDroppedMedia(MainWindow main, string[] files, FolderDestination destination)
    {
        return main?.Data != null && main.IsEnabled && files?.Length > 0 &&
            files.All(file => DroppedMediaKind(file) is Kind kind && CanUseDestination(main, kind, destination));
    }

    internal static async Task ImportDroppedMediaAsync(MainWindow main, string[] files, FolderDestination destination)
    {
        if (!CanImportDroppedMedia(main, files, destination))
            return;
        UndertaleData opened = main.Data;
        string[] paths;
        try
        {
            paths = files.Select(Path.GetFullPath).Distinct(StringComparer.OrdinalIgnoreCase).ToArray();
            foreach (string path in paths)
                if (!File.Exists(path))
                    throw new FileNotFoundException(null, path);
            var duplicateSound = paths.Where(file => DroppedMediaKind(file) == Kind.Sound)
                .GroupBy(Path.GetFileNameWithoutExtension, StringComparer.OrdinalIgnoreCase)
                .FirstOrDefault(group => group.Count() > 1);
            if (duplicateSound != null)
                throw new InvalidDataException("Multiple selected files have the same sound name: " + duplicateSound.Key);
        }
        catch (Exception ex)
        {
            MessageBox.Show(main, ex.Message,
                files.All(file => DroppedMediaKind(file) == Kind.Sound) ? "Import sound" : "Import sprites",
                MessageBoxButton.OK, MessageBoxImage.Error);
            return;
        }

        string[] graphics = paths.Where(file => DroppedMediaKind(file) == Kind.Sprite).ToArray();
        if (graphics.Length != 0 &&
            !await ImportUsingScriptAsync(main, "ImportGraphics.csx", "Import sprites", Kind.Sprite,
                destination, droppedFiles: graphics))
            return;

        foreach (var group in paths.Where(file => DroppedMediaKind(file) == Kind.Sound)
            .GroupBy(file => Path.GetDirectoryName(file), StringComparer.OrdinalIgnoreCase))
        {
            string[] sounds = group.ToArray();
            if (!ReferenceEquals(main.Data, opened) || !CanImportDroppedMedia(main, sounds, destination) ||
                !await ImportUsingScriptAsync(main,
                    sounds.Length == 1 ? "ImportSingleSound.csx" : "ImportSounds.csx",
                    sounds.Length == 1 ? "Import sound" : "Import multiple sounds", Kind.Sound,
                    destination, droppedFiles: sounds))
                return;
        }
    }

    private static async Task<bool> ImportUsingScriptAsync(MainWindow main, string scriptName, string actionLabel,
        Kind kind, FolderDestination destination, Kind? additionalKind = null, string[] droppedFiles = null, string droppedFolder = null)
    {
        UndertaleData opened = main?.Data;
        if (opened == null)
            return false;
        string scriptsRoot = Path.GetFullPath(Path.Combine(main.ExePath, "Scripts"));
        string importPath = Path.GetFullPath(Path.Combine(
            scriptsRoot, "Resource Importers", scriptName));
        if (!importPath.StartsWith(scriptsRoot + Path.DirectorySeparatorChar,
                StringComparison.OrdinalIgnoreCase) || !File.Exists(importPath))
        {
            MessageBox.Show(main, "The installed " + scriptName + " script was not found.",
                actionLabel, MessageBoxButton.OK, MessageBoxImage.Warning);
            return false;
        }
        try
        {
            if (!ReferenceEquals(main.Data, opened))
                return false;
            var targets = new List<(Kind Kind, IList Resources, HashSet<object> Before)>();
            if (destination != null)
            {
                foreach (Kind targetKind in additionalKind.HasValue ? new[] { kind, additionalKind.Value } : new[] { kind })
                {
                    IList resources = ResourceList(opened, targetKind);
                    if (resources != null && destination.CanAccept(resources))
                        targets.Add((targetKind, resources, new HashSet<object>(resources.Cast<object>(), ReferenceEqualityComparer.Instance)));
                }
                if (targets.Count == 0)
                    return false;
            }
            if (droppedFiles != null &&
                !File.ReadAllText(importPath).Contains(nameof(NativeImporterScriptCache.get_dropped_files), StringComparison.Ordinal))
                throw new MissingMethodException(scriptName, nameof(NativeImporterScriptCache.get_dropped_files));
            if (droppedFolder != null &&
                !File.ReadAllText(importPath).Contains(nameof(NativeImporterScriptCache.get_dropped_folder), StringComparison.Ordinal))
                throw new MissingMethodException(scriptName, nameof(NativeImporterScriptCache.get_dropped_folder));
            await NativeImporterScriptCache.run_async(main, importPath, droppedFiles, droppedFolder);
            if (ReferenceEquals(main.Data, opened))
                main.UpdateTree();
            if (destination != null && main.ScriptExecutionSuccess && ReferenceEquals(main.Data, opened))
                foreach (var target in targets)
                    if (ReferenceEquals(ResourceList(opened, target.Kind), target.Resources))
                        destination.Assign(target.Resources, NativeAssetFolderAssignment.GetNewResources(target.Resources, target.Before));
            return main.ScriptExecutionSuccess && ReferenceEquals(main.Data, opened);
        }
        catch (Exception ex)
        {
            MessageBox.Show(main, ex.Message,
                actionLabel + " failed", MessageBoxButton.OK, MessageBoxImage.Error);
            return false;
        }
    }

}
