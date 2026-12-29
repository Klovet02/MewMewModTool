using System;
using System.Collections;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Text.RegularExpressions;
using System.Windows;
using System.Windows.Controls;
using UndertaleModLib;
using UndertaleModLib.Models;

namespace UndertaleModTool;

internal static partial class AssetCollections
{
    private static string AssetBrowserLayoutPresetDirectory => Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
        "MewMewModTool", "asset_layout_presets");

    private static bool IsCurrentLayoutState(AssetCollectionTreeState state) =>
        state?.Document != null && state.Data != null &&
        ReferenceEquals(state, GetActiveAssetCollectionState()) &&
        ReferenceEquals(state.Data, GetMainWindow()?.Data) &&
        string.Equals(state.StoragePath, AssetCollectionStore.GetStoragePath(StoreServices),
            StringComparison.OrdinalIgnoreCase);

    private static NativeAssetFolderPortableLayout.Layout CaptureCompleteAssetLayout(AssetCollectionTreeState state)
    {
        var sources = GetSharedFolderCategorySources(state);
        var lookup = AssetCollectionStore.make_lookup(state.Data, StoreServices);
        state.NativeCategoryCache.Clear();
        bool Member(string category, AssetCollectionStore.Entry entry) =>
            sources.TryGetValue(category, out IEnumerable source) &&
            AssetCollectionStore.find_entry(lookup, entry) is object resource &&
            state.NativeCategoryCache.Contains(category, source, source, resource);
        var inventory = new List<NativeAssetFolderPortableLayout.Folder>();
        var included = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var source in sources)
        {
            var category = new NativeAssetFolderPortableLayout.Folder { Path = source.Key };
            var keys = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (object resource in source.Value)
            {
                var entry = AssetCollectionStore.MakeEntry(resource, StoreServices);
                if (entry == null)
                    continue;
                string key = asset_folders.ResourceKey(entry);
                if (keys.Add(key))
                    category.Entries.Add(entry);
                included.Add(key);
            }
            inventory.Add(category);
        }
        string remainingCategory = "Uncategorized";
        while (sources.ContainsKey(remainingCategory))
            remainingCategory += "_";
        var remaining = new NativeAssetFolderPortableLayout.Folder { Path = remainingCategory };
        foreach (object resource in lookup.Values)
        {
            var entry = AssetCollectionStore.MakeEntry(resource, StoreServices);
            if (entry != null && included.Add(asset_folders.ResourceKey(entry)))
                remaining.Entries.Add(entry);
        }
        if (remaining.Entries.Count != 0)
            inventory.Add(remaining);
        return NativeAssetFolderPortableLayout.ExportComplete(
            asset_folders.make(sources.Keys, state.Document.Collections, Member),
            state.Document, inventory, Member);
    }

    private static void ExportAssetBrowserLayout(AssetCollectionTreeState state, bool preset)
    {
        if (preset)
        {
            ShowAssetBrowserLayoutPresets(state, focusName: true);
            return;
        }
        string title = asset_browser_text.format("Export Asset Browser Layout");
        var owner = GetMainWindow() as Window;
        try
        {
            if (!IsCurrentLayoutState(state))
                return;
            ExportAssetBrowserLayoutFile(state, owner, () => CaptureCompleteAssetLayout(state), asset_browser_text.format("Asset Browser Layout"));
        }
        catch (Exception ex)
        {
            ShowMewMewMessage(owner, ex.Message, title, MessageBoxImage.Error);
        }
    }

    private static void ExportAssetBrowserLayoutFile(AssetCollectionTreeState state, Window owner,
        Func<NativeAssetFolderPortableLayout.Layout> capture, string name)
    {
        var dialog = new Microsoft.Win32.SaveFileDialog
        {
            Title = asset_browser_text.format("Export Asset Browser Layout"),
            Filter = "JSON (*.json)|*.json",
            DefaultExt = ".json",
            AddExtension = true,
            OverwritePrompt = true,
            FileName = name + ".json"
        };
        if (dialog.ShowDialog(owner) != true || !IsCurrentLayoutState(state))
            return;
        string path = Path.GetFullPath(dialog.FileName);
        string workspace = Collaboration.WinTracking.GetWorkspace(GetOpenedGameFilePath());
        if (string.Equals(path, Path.GetFullPath(state.StoragePath), StringComparison.OrdinalIgnoreCase) ||
            (!string.IsNullOrWhiteSpace(workspace) && string.Equals(path,
                Path.GetFullPath(Path.Combine(workspace, FolderSync.RelativePath)),
                StringComparison.OrdinalIgnoreCase)))
            throw new IOException(asset_browser_text.format("The layout cannot replace active Asset Browser metadata."));
        NativeAssetFolderPortableIO.Export(path, capture());
    }

    private static string PickAssetBrowserLayout(Window owner)
    {
        var dialog = new Microsoft.Win32.OpenFileDialog
        {
            Title = asset_browser_text.format("Import Asset Browser Layout"),
            Filter = "JSON (*.json)|*.json",
            CheckFileExists = true,
            Multiselect = false
        };
        return dialog.ShowDialog(owner) == true ? dialog.FileName : null;
    }

    private static void ImportAssetBrowserLayout(AssetCollectionTreeState state, bool preset)
    {
        if (preset)
        {
            ShowAssetBrowserLayoutPresets(state, focusName: false);
            return;
        }
        var owner = GetMainWindow() as Window;
        try
        {
            if (!IsCurrentLayoutState(state))
                return;
            string path = PickAssetBrowserLayout(owner);
            if (path != null && IsCurrentLayoutState(state))
                ApplyAssetBrowserLayout(state, owner, NativeAssetFolderPortableIO.ReadPortable(path));
        }
        catch (Exception ex)
        {
            ShowMewMewMessage(owner, ex.Message, asset_browser_text.format("Import Asset Browser Layout"), MessageBoxImage.Error);
        }
    }

    private static void ApplyAssetBrowserLayout(AssetCollectionTreeState state, Window owner,
        NativeAssetFolderPortableLayout.Layout incoming, bool loadPreset = false)
    {
        string title = asset_browser_text.format("Import Asset Browser Layout");
        try
        {
            if (!IsCurrentLayoutState(state))
                return;
            var local = state.Document;
            string reviewedLocal = JsonSerializer.Serialize(local);
            var localStamp = NativeAssetFolderPortableIO.Capture(state.StoragePath);
            var sources = GetSharedFolderCategorySources(state);
            state.NativeCategoryCache.Clear();
            var lookup = AssetCollectionStore.make_lookup(state.Data, StoreServices);
            bool Exists(AssetCollectionStore.Entry entry) =>
                AssetCollectionStore.find_entry(lookup, entry) is UndertaleNamedResource;
            bool Member(string category, AssetCollectionStore.Entry entry) =>
                sources.TryGetValue(category, out IEnumerable source) &&
                AssetCollectionStore.find_entry(lookup, entry) is object resource &&
                state.NativeCategoryCache.Contains(category, source, source, resource);
            bool complete = incoming.Version == NativeAssetFolderPortableLayout.CompleteFormatVersion;
            var mode = NativeAssetFolderPortableLayout.ImportMode.Replace;
            if (!loadPreset)
            {
                var choice = MessageBoxExtensions.ShowMewMewDialog(owner,
                    complete
                        ? "Merge with the current Collections, Favorites and native folders, or replace them?"
                        : "Merge with the current native folders, or replace them? Collections, Favorites and Recent history are preserved.",
                    title, MessageBoxButton.YesNoCancel, MessageBoxImage.Question,
                    yesText: "Merge", noText: "Replace");
                if (choice == MessageBoxResult.Cancel)
                    return;
                if (choice == MessageBoxResult.Yes)
                    mode = NativeAssetFolderPortableLayout.ImportMode.Merge;
            }
            var policy = NativeAssetFolderPortableLayout.ConflictMode.Stop;
            NativeAssetFolderPortableLayout.Preview Prepare() => NativeAssetFolderPortableLayout.PrepareImport(
                incoming, local, sources.Keys, Exists, Member, mode, policy);
            var preview = Prepare();
            string Describe(NativeAssetFolderPortableLayout.Issue issue) =>
                issue.Kind + ": " + (issue.Resource == null ? "" : issue.Resource.Name + " (") +
                (issue.ExistingPath == null ? "" : issue.ExistingPath + " → ") + issue.FolderPath +
                (issue.Resource == null ? "" : ")");
            if (preview.HasUnresolvedConflicts)
            {
                var conflicts = preview.Issues.Where(issue => issue.Kind ==
                    NativeAssetFolderPortableLayout.Problem.ConflictingAssignment).ToArray();
                var decision = MessageBoxExtensions.ShowMewMewDialog(owner,
                    conflicts.Length + " folder assignments need a decision.\n\n" +
                    string.Join("\n", conflicts.Select(Describe)), title, MessageBoxButton.YesNoCancel,
                    MessageBoxImage.Warning, yesText: "Keep local", noText: "Use imported");
                if (decision == MessageBoxResult.Cancel)
                    return;
                policy = decision == MessageBoxResult.Yes ? NativeAssetFolderPortableLayout.ConflictMode.KeepLocal :
                    NativeAssetFolderPortableLayout.ConflictMode.UseImported;
                preview = Prepare();
            }
            int skipped = preview.Issues.Count(issue => issue.Kind != NativeAssetFolderPortableLayout.Problem.ConflictingAssignment);
            string summary = "Native folders: " + preview.ImportedFolders +
                "\nNative assignments: " + preview.ImportedEntries;
            if (complete)
                summary += "\nCollections: " + preview.ImportedCollections + "\nFavorites: " + preview.ImportedFavorites;
            if (mode == NativeAssetFolderPortableLayout.ImportMode.Replace)
                summary += "\n\nThe existing " + (complete ? "layout" : "native folder layout") + " will be replaced.";
            if (skipped > 0)
                summary += "\n\n" + skipped + " entries or folders cannot be imported and will be skipped.";
            if (preview.Issues.Count != 0)
                summary += "\n\n" + string.Join("\n", preview.Issues.Select(Describe));
            if ((!loadPreset || preview.Issues.Count != 0) &&
                MessageBoxExtensions.ShowMewMewDialog(owner, summary, title, MessageBoxButton.OKCancel,
                skipped > 0 || mode == NativeAssetFolderPortableLayout.ImportMode.Replace
                    ? MessageBoxImage.Warning : MessageBoxImage.Question, okText: "Apply") != MessageBoxResult.OK)
                return;
            if (!IsCurrentLayoutState(state) || !ReferenceEquals(state.Document, local) ||
                !string.Equals(reviewedLocal, JsonSerializer.Serialize(state.Document), StringComparison.Ordinal))
                throw new IOException("Asset collection metadata changed after the import preview.");
            var refreshed = AssetCollectionStore.make_lookup(state.Data, StoreServices);
            if (refreshed.Count != lookup.Count || lookup.Any(pair =>
                !refreshed.TryGetValue(pair.Key, out object resource) || !ReferenceEquals(pair.Value, resource)))
                throw new IOException("The resource inventory changed during review. Refresh and try again.");
            NativeAssetFolderPortableIO.CommitImport(state.StoragePath, preview, localStamp,
                acceptSkippedEntries: true, confirmReplace: mode == NativeAssetFolderPortableLayout.ImportMode.Replace);
            state.Document = preview.Candidate;
            state.NativeCategoryCache.Clear();
            RefreshAssetCollectionTree(state);
        }
        catch (Exception ex)
        {
            ShowMewMewMessage(owner, ex.Message, title, MessageBoxImage.Error);
        }
    }

    private static void ShowAssetBrowserLayoutPresets(AssetCollectionTreeState state, bool focusName)
    {
        const string title = "Layout Presets";
        var owner = GetMainWindow() as Window;
        try
        {
            if (!IsCurrentLayoutState(state))
                return;
            Directory.CreateDirectory(AssetBrowserLayoutPresetDirectory);
            string[] Names() => Directory.EnumerateFiles(AssetBrowserLayoutPresetDirectory, "*.json")
                .Select(Path.GetFileNameWithoutExtension)
                .Distinct(StringComparer.OrdinalIgnoreCase)
                .OrderBy(name => name, StringComparer.OrdinalIgnoreCase).ToArray();
            string Find(string name) => Directory.EnumerateFiles(AssetBrowserLayoutPresetDirectory, "*.json")
                .FirstOrDefault(path => string.Equals(Path.GetFileNameWithoutExtension(path), name,
                    StringComparison.OrdinalIgnoreCase));

            var window = new MewWindow
            {
                Title = title,
                Owner = owner,
                Width = 460,
                SizeToContent = SizeToContent.Height,
                ResizeMode = ResizeMode.NoResize,
                WindowStartupLocation = WindowStartupLocation.CenterOwner,
                ShowInTaskbar = false
            };
            var root = new StackPanel { Margin = new Thickness(16) };
            var selector = new ThemeSettingsDialog.NamedPresetSelector(title, "Preset:", "Name", null, null, Names);
            root.Children.Add(selector.Group);
            window.Content = root;

            void Run(Action action)
            {
                try
                {
                    if (IsCurrentLayoutState(state))
                        action();
                }
                catch (Exception ex)
                {
                    ShowMewMewMessage(window, ex.Message, title, MessageBoxImage.Error);
                }
            }

            void Save(string name, NativeAssetFolderPortableLayout.Layout layout)
            {
                if (!ThemePresetStore.IsValidName(name))
                {
                    ShowMewMewMessage(window, "Enter a name containing 1-64 characters.", title, MessageBoxImage.Warning);
                    return;
                }
                if (name.IndexOfAny(Path.GetInvalidFileNameChars()) >= 0 || name.EndsWith(".", StringComparison.Ordinal) ||
                    Regex.IsMatch(name, @"^(CON|PRN|AUX|NUL|CONIN\$|CONOUT\$|COM[1-9¹²³]|LPT[1-9¹²³])(?:\.|$)",
                        RegexOptions.IgnoreCase | RegexOptions.CultureInvariant))
                {
                    ShowMewMewMessage(window, name, title, MessageBoxImage.Warning);
                    return;
                }
                string existing = Find(name);
                if (existing != null && MessageBoxExtensions.ShowMewMewDialog(window, name, "Replace",
                    MessageBoxButton.YesNo, MessageBoxImage.Question) != MessageBoxResult.Yes)
                    return;
                NativeAssetFolderPortableIO.Export(existing ?? Path.Combine(AssetBrowserLayoutPresetDirectory,
                    name + ".json"), layout);
                selector.Refresh(name);
            }

            selector.AddButton("Load").Click += (_, _) => Run(() =>
            {
                if (selector.Selection.SelectedItem is string name && Find(name) is string path)
                    ApplyAssetBrowserLayout(state, window, NativeAssetFolderPortableIO.ReadPortable(path), loadPreset: true);
            });
            selector.AddButton("Save as…").Click += (_, _) => Run(() =>
                Save(selector.Name.Text.Trim(), CaptureCompleteAssetLayout(state)));
            selector.AddButton("Delete").Click += (_, _) => Run(() =>
            {
                if (selector.Selection.SelectedItem is not string name || Find(name) is not string path)
                    return;
                if (MessageBoxExtensions.ShowMewMewDialog(window, name, "Delete", MessageBoxButton.YesNo,
                    MessageBoxImage.Question) != MessageBoxResult.Yes)
                    return;
                File.Delete(path);
                selector.Name.Clear();
                selector.Refresh();
            });
            selector.AddButton("Import…").Click += (_, _) => Run(() =>
            {
                string path = PickAssetBrowserLayout(window);
                if (path != null)
                    Save(Path.GetFileNameWithoutExtension(path), NativeAssetFolderPortableIO.ReadPortable(path));
            });
            selector.AddButton("Export…").Click += (_, _) => Run(() =>
            {
                if (selector.Selection.SelectedItem is string name && Find(name) is string path)
                    ExportAssetBrowserLayoutFile(state, window, () => NativeAssetFolderPortableIO.ReadPortable(path), name);
            });
            var close = new ButtonDark { Content = "Close" };
            close.Width = 90;
            close.HorizontalAlignment = HorizontalAlignment.Right;
            close.Click += (_, _) => window.Close();
            root.Children.Add(close);
            selector.Refresh(Settings.Instance.asset_layout_preset);
            window.Closed += (_, _) =>
            {
                string selected = selector.Selection.SelectedItem as string;
                if (!string.Equals(Settings.Instance.asset_layout_preset, selected, StringComparison.Ordinal))
                {
                    Settings.Instance.asset_layout_preset = selected;
                    Settings.Save();
                }
            };
            if (focusName)
                window.Loaded += (_, _) => selector.Name.Focus();
            window.ShowDialog();
        }
        catch (Exception ex)
        {
            ShowMewMewMessage(owner, ex.Message, title, MessageBoxImage.Error);
        }
    }

}
