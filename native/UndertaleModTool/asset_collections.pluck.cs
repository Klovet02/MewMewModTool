using System;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using UndertaleModLib;
using UndertaleModLib.Models;
using UndertaleModTool.Collaboration;

namespace UndertaleModTool;

internal static partial class AssetCollections
{
    private sealed record PluckReviewRow(AssetPluckMarks.Entry Entry, bool Present)
    {
        public string Label => Entry.Name + " [" + Entry.Index + "]" +
            (Present ? "" : " (missing)");
    }

    private static string GetPluckReviewPath() =>
        AssetPluckMarks.GetStoragePath(AssetCollectionStore.GetStoragePath(StoreServices));

    internal static bool CanReviewPluckMarks() =>
        PrivateConfiguration.IsOsmo && GetMainWindow()?.Data != null && !string.IsNullOrWhiteSpace(GetOpenedGameFilePath());

    private static bool IsPluckReviewEntryPresent(UndertaleData data, AssetPluckMarks.Entry entry)
    {
        if (entry.Kind == "sprite")
            return entry.Index < data.Sprites.Count &&
                string.Equals(data.Sprites[entry.Index]?.Name?.Content, entry.Name,
                    StringComparison.Ordinal);
        if (entry.Kind == "object")
            return entry.Index < data.GameObjects.Count &&
                string.Equals(data.GameObjects[entry.Index]?.Name?.Content, entry.Name,
                    StringComparison.Ordinal);
        return false;
    }

    internal static void ShowPluckAndRestoreWindow()
    {
        if (!CanReviewPluckMarks())
            return;
        var data = GetMainWindow()?.Data;
        string path = GetPluckReviewPath();
        var window = new MewWindow
        {
            Title = "Pluck and Restore",
            Owner = GetMainWindow() as Window,
            Width = 900,
            Height = 600,
            MinWidth = 550,
            MinHeight = 350,
            ShowInTaskbar = false,
            WindowStartupLocation = WindowStartupLocation.CenterOwner
        };

        var list = new ListBox
        {
            SelectionMode = SelectionMode.Extended,
            DisplayMemberPath = nameof(PluckReviewRow.Label)
        };
        GitCollaborationWindow.ThemeListBox(list);
        VirtualizingPanel.SetIsVirtualizing(list, true);
        VirtualizingPanel.SetVirtualizationMode(list, VirtualizationMode.Recycling);
        ScrollViewer.SetCanContentScroll(list, true);

        var unmark = new Button
        {
            Content = "Unmark for Plucking",
            Padding = new Thickness(10, 4, 10, 4),
            Margin = new Thickness(4),
            IsEnabled = false
        };
        GitCollaborationWindow.ThemeButton(unmark);

        var count = new TextBlock { VerticalAlignment = VerticalAlignment.Center };
        var search = new TextBox { Margin = new Thickness(0, 0, 8, 0) };
        GitCollaborationWindow.ThemeTextBox(search);
        var header = new DockPanel { Margin = new Thickness(0, 0, 0, 8) };
        DockPanel.SetDock(count, Dock.Right);
        header.Children.Add(count);
        header.Children.Add(search);
        var actions = new DockPanel { LastChildFill = false, Margin = new Thickness(0, 8, 0, 0) };
        DockPanel.SetDock(unmark, Dock.Right);
        actions.Children.Add(unmark);

        var root = new DockPanel { Margin = new Thickness(12) };
        DockPanel.SetDock(header, Dock.Top);
        root.Children.Add(header);
        DockPanel.SetDock(actions, Dock.Bottom);
        root.Children.Add(actions);
        root.Children.Add(list);
        window.Content = root;

        PluckReviewRow[] rows;
        try
        {
            rows = ReadRows();
        }
        catch (Exception ex)
        {
            ShowMewMewMessage(window.Owner, ex.Message, window.Title, MessageBoxImage.Error);
            return;
        }

        PluckReviewRow[] ReadRows() => AssetPluckMarks.Load(path)
            .Select(entry => new PluckReviewRow(entry, IsPluckReviewEntryPresent(data, entry)))
            .OrderBy(row => row.Entry.Kind, StringComparer.Ordinal)
            .ThenBy(row => row.Entry.Name, StringComparer.Ordinal).ToArray();

        void Refresh()
        {
            var selected = list.SelectedItems.OfType<PluckReviewRow>()
                .Select(row => row.Entry).ToHashSet();
            var visible = rows.Where(row =>
                selected.Contains(row.Entry) ||
                row.Entry.Name.Contains(search.Text.Trim(), StringComparison.OrdinalIgnoreCase))
                .ToArray();
            list.ItemsSource = visible;
            foreach (var row in visible)
                if (selected.Contains(row.Entry))
                    list.SelectedItems.Add(row);
            count.Text = rows.Length.ToString();
            unmark.IsEnabled = list.SelectedItems.Count > 0;
        }

        list.SelectionChanged += (_, _) => unmark.IsEnabled = list.SelectedItems.Count > 0;
        search.TextChanged += (_, _) => Refresh();
        unmark.Click += (_, _) =>
        {
            if (!ReferenceEquals(data, GetMainWindow()?.Data) ||
                !string.Equals(path, GetPluckReviewPath(), StringComparison.OrdinalIgnoreCase))
            {
                window.Close();
                return;
            }
            try
            {
                AssetPluckMarks.Remove(path, list.SelectedItems.OfType<PluckReviewRow>()
                    .Select(row => row.Entry).ToArray());
                rows = ReadRows();
                Refresh();
            }
            catch (Exception ex)
            {
                ShowMewMewMessage(window, ex.Message, window.Title, MessageBoxImage.Error);
            }
        };
        Refresh();
        window.ShowDialog();
    }

    private static AssetPluckMarks.Entry GetPluckEntry(UndertaleData data, object resource)
    {
        if (data == null)
            return null;
        if (resource is UndertaleSprite sprite)
        {
            int index = data.Sprites.IndexOf(sprite);
            return index >= 0 && !string.IsNullOrWhiteSpace(sprite.Name?.Content)
                ? new AssetPluckMarks.Entry("sprite", index, sprite.Name.Content) : null;
        }
        if (resource is UndertaleGameObject gameObject)
        {
            int index = data.GameObjects.IndexOf(gameObject);
            return index >= 0 && !string.IsNullOrWhiteSpace(gameObject.Name?.Content)
                ? new AssetPluckMarks.Entry("object", index, gameObject.Name.Content) : null;
        }
        return null;
    }

    private static void AddPluckMarkAction(ItemsControl menu, AssetCollectionTreeState state, object resource)
    {
        if (!PrivateConfiguration.IsOsmo || state?.Data == null || !ReferenceEquals(state.Data, GetMainWindow()?.Data))
            return;
        var entry = GetPluckEntry(state.Data, resource);
        string path = AssetPluckMarks.GetStoragePath(state.StoragePath);
        if (entry == null || string.IsNullOrWhiteSpace(path))
            return;
        try
        {
            bool marked = AssetPluckMarks.Contains(AssetPluckMarks.Load(path), entry);
            var item = CreateMewMewContextMenuItem(marked ? "Unmark for Plucking" : "Mark for Plucking");
            item.Tag = "MewMewAssetCollections";
            item.Click += (_, _) =>
            {
                try
                {
                    if (!ReferenceEquals(state, GetActiveAssetCollectionState()) ||
                        !ReferenceEquals(state.Data, GetMainWindow()?.Data) ||
                        !string.Equals(state.StoragePath, AssetCollectionStore.GetStoragePath(StoreServices),
                            StringComparison.OrdinalIgnoreCase) ||
                        GetPluckEntry(state.Data, resource) != entry)
                        return;
                    AssetPluckMarks.Set(path, entry, !marked);
                }
                catch (Exception ex)
                {
                    error_log.Report(nameof(AssetPluckMarks) + ": ", ex, showInOutput: true);
                }
            };
            menu.Items.Add(item);
        }
        catch (Exception ex)
        {
            error_log.Report(nameof(AssetPluckMarks) + ": ", ex, showInOutput: true);
        }
    }
}
