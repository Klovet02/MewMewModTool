using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.RegularExpressions;
using System.Text.Json;
using System.Threading.Tasks;
using System.Windows;
using ImageMagick;
using UndertaleModLib;
using UndertaleModLib.Models;
using UndertaleModLib.Util;

namespace UndertaleModTool;

internal static class AssetQuickExport
{
    internal static (string Title, string ToolTip, bool Enabled, Func<System.Threading.Tasks.Task> Run) GetAssetQuickExportAction(MainWindow owner, object resource)
    {
        if (owner?.Data is not UndertaleData data)
            return default;
        if (resource is UndertaleCode code)
        {
            UndertaleCode root = code.ParentEntry ?? code;
            resource = data.Scripts?.FirstOrDefault(script => ReferenceEquals(script?.Code, root)) ??
                (object)data.Scripts?.FirstOrDefault(script => ReferenceEquals(script?.Code, code));
        }
        if (resource is not UndertaleNamedResource named ||
            string.IsNullOrWhiteSpace(named.Name?.Content) || !contains(data, resource))
            return default;
        return resource switch
        {
            UndertaleRoom room => ("Export Room…", null, !data.IsYYC(), () => run(owner, data, room, async () =>
            {
                var picker = new Microsoft.Win32.OpenFolderDialog { Title = "Choose parent folder for " + room.Name.Content };
                if (picker.ShowDialog(owner) == true)
                {
                    string folder = picker.FolderName;
                    await Task.Run(() => UndertaleModLib.Project.room_package.export(data, room, folder));
                }
            })),
            UndertaleGameObject gameObject => ("Export Object…",
                "Export this object's GMLs, sprite, parent, mask, and other stuff. The importer will reapply the exported data.",
                true, () => run(owner, data, gameObject, () => export_object_async(owner, data, gameObject))),
            UndertaleScript script => ("Export Script…", null,
                script.Code != null && data.IsYYC() == false, () => run(owner, data, script, () => ExportSingleScriptAsync(owner, data, script))),
            UndertaleSprite sprite => ("Export Sprite…",
                "Export this sprite's frames, masks, origin, bounds, speed, and texture-group stuff.",
                true, () => run(owner, data, sprite, () => ExportSingleSpriteAsync(owner, data, sprite))),
            UndertaleSound sound => ("Export Sound…", "Export this sound as whatever file type it is.", true, () => run(owner, data, sound, () =>
            {
                ExportSingleSound(owner, data, sound);
                return System.Threading.Tasks.Task.CompletedTask;
            })),
            _ => default
        };
    }

    private static bool contains(UndertaleData data, object resource) => resource switch
    {
        UndertaleRoom room => data.Rooms?.Contains(room) == true,
        UndertaleGameObject obj => data.GameObjects?.Contains(obj) == true,
        UndertaleScript script => data.Scripts?.Contains(script) == true,
        UndertaleSprite sprite => data.Sprites?.Contains(sprite) == true,
        UndertaleSound sound => data.Sounds?.Contains(sound) == true,
        _ => false
    };

    private static bool current(MainWindow owner, UndertaleData data, object resource) =>
        ReferenceEquals(owner.Data, data) && contains(data, resource);

    private static async Task run(MainWindow owner, UndertaleData data, object resource, Func<Task> export)
    {
        if (!current(owner, data, resource) || !owner.IsEnabled ||
            await owner.SaveCodeChanges() == MainWindow.SaveResult.Error || !owner.IsEnabled || !current(owner, data, resource))
            return;
        try
        {
            owner.IsEnabled = false;
            await export();
        }
        catch (Exception error)
        {
            var action = GetAssetQuickExportAction(owner, resource);
            ShowMewMewMessage(owner, error.GetType().Name + ": " + error.Message,
                action.Title ?? "Export", MessageBoxImage.Error);
        }
        finally
        {
            owner.IsEnabled = true;
        }
    }

    private static void ShowMewMewMessage(Window owner, string text, string title, MessageBoxImage image) =>
        MessageBoxExtensions.ShowMewMewDialog(owner, text, title, MessageBoxButton.OK, image);


    private static string CreateMewMewAssetPackageFolder(string parentFolder, string assetName)
    {
        string safeName = Regex.Replace(assetName ?? "asset", @"[\\/:*?""<>|]+", "_");
        if (string.IsNullOrWhiteSpace(safeName))
            safeName = "asset";
        string packageFolder = Paths.JoinVerifyWithinDirectory(parentFolder, safeName);
        Directory.CreateDirectory(packageFolder);
        if ((File.GetAttributes(packageFolder) & FileAttributes.ReparsePoint) != 0)
            throw new IOException(packageFolder);
        return packageFolder;
    }

    private static void validate_package_destination(string folder, string assetType, string assetName)
    {
        if (!Directory.EnumerateFileSystemEntries(folder).Any())
            return;
        string metadata = Path.Combine(folder, "metadata.json");
        if (!File.Exists(metadata) || (File.GetAttributes(metadata) & FileAttributes.ReparsePoint) != 0)
            throw new IOException(folder);

        using var document = JsonDocument.Parse(File.ReadAllText(metadata));
        var root = document.RootElement;
        if (!root.TryGetProperty("format", out var format) || format.GetString() != "MewMewModTool.AssetPackage" ||
            !root.TryGetProperty("assetType", out var type) || type.GetString() != assetType ||
            !root.TryGetProperty("name", out var name) || name.GetString() != assetName)
            throw new IOException(folder);

        var pending = new Stack<string>();
        pending.Push(folder);
        while (pending.Count > 0)
        {
            foreach (string path in Directory.EnumerateFileSystemEntries(pending.Pop()))
            {
                var attributes = File.GetAttributes(path);
                if ((attributes & FileAttributes.ReparsePoint) != 0)
                    throw new IOException(path);
                if ((attributes & FileAttributes.Directory) != 0)
                    pending.Push(path);
            }
        }
    }

    private static string get_export_src(UndertaleCode code,
        UndertaleModLib.Decompiler.GlobalDecompileContext context, Underanalyzer.Decompiler.IDecompileSettings settings,
        Mewsrc.SourceIndex sourceIndex)
    {
        string name = code?.Name?.Content ?? "unnamed_code";
        if (code == null || code.ParentEntry != null)
            throw new InvalidOperationException("Sub-code entries cannot be decompiled individually.");
        string text = new Underanalyzer.Decompiler.DecompileContext(context, code, settings).DecompileToString();
        return Mewsrc.ResolveDecompiled(name, text ?? string.Empty, sourceIndex).Source;
    }

    private static async System.Threading.Tasks.Task ExportSingleScriptAsync(MainWindow owner, UndertaleData data, UndertaleScript script)
    {
        if (script?.Code == null || data == null || data.IsYYC())
            return;

        string scriptName = script.Name.Content;
        string title = "Export Script - " + scriptName;
        try
        {
            UndertaleCode code = script.Code;
            var seen = new HashSet<UndertaleCode>();
            while (code.ParentEntry != null)
            {
                if (!seen.Add(code))
                    throw new InvalidOperationException("Circular parent code entry.");
                code = code.ParentEntry;
            }

            var choice = owner.ShowQuestionWithCancel("Create a folder for this script?", MessageBoxImage.Question, title);
            if (choice != MessageBoxResult.Yes && choice != MessageBoxResult.No)
                return;

            string fileName = code.Name.Content + ".gml";
            string path = null;
            if (choice == MessageBoxResult.Yes)
            {
                var folderDialog = new Microsoft.Win32.OpenFolderDialog
                {
                    Title = "Choose parent folder for " + scriptName
                };
                if (folderDialog.ShowDialog(owner) != true)
                    return;
                string packageFolder = CreateMewMewAssetPackageFolder(folderDialog.FolderName, scriptName);
                path = Paths.JoinVerifyWithinDirectory(packageFolder, fileName);
            }

            if (path == null || File.Exists(path))
            {
                var dialog = new Microsoft.Win32.SaveFileDialog
                {
                    Title = title,
                    FileName = path ?? fileName,
                    DefaultExt = ".gml",
                    Filter = "GML (*.gml)|*.gml",
                    AddExtension = true,
                    OverwritePrompt = true
                };
                if (dialog.ShowDialog(owner) != true)
                    return;
                path = dialog.FileName;
            }

            if (!current(owner, data, script) || !data.Code.Contains(code))
                return;
            var context = new UndertaleModLib.Decompiler.GlobalDecompileContext(data);
            var settings = data.ToolInfo.DecompilerSettings;
            await System.Threading.Tasks.Task.Run(() =>
            {
                var sourceIndex = new Mewsrc.SourceIndex(data);
                string source = get_export_src(code, context, settings, sourceIndex);
                File.WriteAllText(path, source);
            });
        }
        catch (Exception ex)
        {
            ShowMewMewMessage(owner, ex.GetType().Name + ": " + ex.Message, title, MessageBoxImage.Error);
        }
    }

    private static async System.Threading.Tasks.Task export_object_async(MainWindow owner, UndertaleData data, UndertaleGameObject gameObject)
    {
        if (gameObject == null)
            return;
        if (data == null)
            return;
        if (data.IsYYC())
        {
            ShowMewMewMessage(owner, "The opened game uses YYC, so no GML code is available to export.", "Export Object", MessageBoxImage.Warning);
            return;
        }

        string objectName = gameObject.Name?.Content ?? "object";
        var folderDialog = new Microsoft.Win32.OpenFolderDialog
        {
            Title = "Choose parent folder for " + objectName
        };
        if (folderDialog.ShowDialog(owner) != true)
            return;

        if (!current(owner, data, gameObject))
            return;
        string packageFolder = CreateMewMewAssetPackageFolder(folderDialog.FolderName, objectName);
        validate_package_destination(packageFolder, "object", objectName);
        string codeFolder = Path.Combine(packageFolder, "Code");
        if (Directory.Exists(codeFolder))
            Directory.Delete(codeFolder, true);
        Directory.CreateDirectory(codeFolder);

        var result = await System.Threading.Tasks.Task.Run(() =>
        {
            var context = new UndertaleModLib.Decompiler.GlobalDecompileContext(data);
            var sourceIndex = new Mewsrc.SourceIndex(data);
            return ObjectAssetPackageWriter.Write(data, gameObject, packageFolder,
                code => (get_export_src(code, context, data.ToolInfo.DecompilerSettings, sourceIndex), null));
        });
        int failed = result.Failed;
        int exported = result.CodeCount - failed;

        ShowMewMewMessage(owner,
            "Exported object package to:\n" + packageFolder + "\n\n" +
            exported + " GML file" + (exported == 1 ? "" : "s") +
            (failed > 0 ? " (" + failed + " failed)" : "") + " plus metadata.json.",
            "Export Object - " + objectName, failed > 0 ? MessageBoxImage.Warning : MessageBoxImage.Information);
    }

    private static async System.Threading.Tasks.Task ExportSingleSpriteAsync(MainWindow main, UndertaleData data, UndertaleSprite sprite)
    {
        if (!current(main, data, sprite))
            return;
        if (sprite.IsSpineSprite || (sprite.IsSpecialType && sprite.SSpriteType != UndertaleSprite.SpriteType.Normal))
        {
            await ExportSingleSpritePackageAsync(main, data, sprite, true);
            return;
        }

        bool includeMetadata = main.ShowQuestion("Export Mew Mew data?", MessageBoxImage.Question, "Export Sprite - " + sprite.Name.Content) == MessageBoxResult.Yes;
        bool includePadding = main.ShowQuestion("Include padding?", MessageBoxImage.Question, "Export Sprite - " + sprite.Name.Content) == MessageBoxResult.Yes;
        try
        {
            if (includeMetadata)
                await ExportSingleSpritePackageAsync(main, data, sprite, includePadding);
            else
                ExportSingleSpriteFrames(main, data, sprite, includePadding);
        }
        catch (Exception ex)
        {
            ShowMewMewMessage(main, "Failed to export: " + ex.Message, "Failed to export sprite", MessageBoxImage.Error);
        }
    }

    private static void ExportSingleSpriteFrames(MainWindow main, UndertaleData data, UndertaleSprite sprite, bool includePadding)
    {
        var dialog = new Microsoft.Win32.SaveFileDialog
        {
            FileName = sprite.Name.Content + ".png",
            DefaultExt = ".png",
            Filter = "PNG files (.png)|*.png|All files|*"
        };
        if (dialog.ShowDialog(main) != true || !current(main, data, sprite))
            return;

        using var worker = new TextureWorker();
        if (sprite.Textures.Count == 0)
        {
            ShowMewMewMessage(main, "No frames to export", "Failed to export sprite", MessageBoxImage.Error);
            return;
        }

        string folder = sprite.Textures.Count > 1
            ? Path.Combine(Path.GetDirectoryName(dialog.FileName), Path.GetFileNameWithoutExtension(dialog.FileName))
            : Path.GetDirectoryName(dialog.FileName);
        Directory.CreateDirectory(folder);
        for (int i = 0; i < sprite.Textures.Count; i++)
        {
            string path = sprite.Textures.Count == 1 ? dialog.FileName :
                Paths.JoinVerifyWithinDirectory(folder, sprite.Name.Content + "_" + i + Path.GetExtension(dialog.FileName));
            try
            {
                var item = sprite.Textures[i]?.Texture;
                if (item != null)
                    worker.ExportAsPNG(item, path, null, includePadding);
                else
                {
                    using var blank = new MagickImage(MagickColors.Transparent,
                        Math.Max(1u, sprite.Width), Math.Max(1u, sprite.Height));
                    blank.Write(path, MagickFormat.Png);
                }
            }
            catch (Exception ex)
            {
                ShowMewMewMessage(main, "Failed to export file: " + ex.Message, "Failed to export file", MessageBoxImage.Error);
            }
        }
    }

    private static async System.Threading.Tasks.Task ExportSingleSpritePackageAsync(MainWindow main, UndertaleData data, UndertaleSprite sprite, bool includePadding)
    {
        if (sprite == null)
            return;
        if (data == null)
            return;
        string spriteName = sprite.Name?.Content ?? "sprite";

        var folderDialog = new Microsoft.Win32.OpenFolderDialog
        {
            Title = "Choose parent folder for " + spriteName
        };
        if (folderDialog.ShowDialog(main) != true)
            return;

        if (!current(main, data, sprite))
            return;
        string packageFolder = CreateMewMewAssetPackageFolder(folderDialog.FolderName, spriteName);
        validate_package_destination(packageFolder, "sprite", spriteName);
        string spritesFolder = Path.Combine(packageFolder, "Sprites");
        string masksFolder = Path.Combine(packageFolder, "Masks");
        if (Directory.Exists(spritesFolder))
            Directory.Delete(spritesFolder, true);
        if (Directory.Exists(masksFolder))
            Directory.Delete(masksFolder, true);
        Directory.CreateDirectory(spritesFolder);
        Directory.CreateDirectory(masksFolder);

        var result = await System.Threading.Tasks.Task.Run(() =>
            SpriteAssetPackageWriter.Write(data, sprite, packageFolder, includePadding));
        int exported = result.Frames;
        int failed = result.FailedFrames;
        int masksExported = result.Masks;
        int masksFailed = result.FailedMasks;

        ShowMewMewMessage(main,
            "Exported sprite package to:\n" + packageFolder + "\n\n" +
            exported + " frame" + (exported == 1 ? "" : "s") +
            (failed > 0 ? " (" + failed + " failed)" : "") + ", " +
            masksExported + " collision mask" + (masksExported == 1 ? "" : "s") +
            (masksFailed > 0 ? " (" + masksFailed + " failed)" : "") + " plus metadata.json.",
            "Export Sprite - " + spriteName, (failed > 0 || masksFailed > 0) ? MessageBoxImage.Warning : MessageBoxImage.Information);
    }

    private static void ExportSingleSound(MainWindow owner, UndertaleData data, UndertaleSound sound)
    {
        if (sound == null)
            return;
        if (data == null)
            return;
        try
        {
            SoundAudioSource source = SoundAudioSource.find(sound, data, owner.FilePath);
            string extension = source.Extension;
            string soundName = sound.Name?.Content ?? "sound";
            var dialog = new Microsoft.Win32.SaveFileDialog
            {
                Title = "Export " + soundName,
                FileName = soundName + extension,
                DefaultExt = extension,
                Filter = extension == ".wav" ? "WAV audio (*.wav)|*.wav|All files (*.*)|*.*" :
                    extension == ".ogg" ? "OGG audio (*.ogg)|*.ogg|All files (*.*)|*.*" : "All files (*.*)|*.*",
                AddExtension = true,
                OverwritePrompt = true
            };
            if (dialog.ShowDialog(owner) != true || !current(owner, data, sound))
                return;
            source.export(dialog.FileName);
        }
        catch (Exception ex)
        {
            ShowMewMewMessage(owner, ex.GetType().Name + ": " + ex.Message, "Export Sound Failed", MessageBoxImage.Error);
        }
    }
}
