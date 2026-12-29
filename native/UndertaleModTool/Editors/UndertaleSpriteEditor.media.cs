using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Runtime.CompilerServices;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Threading;
using UndertaleModLib;
using UndertaleModLib.Models;

namespace UndertaleModTool;

public partial class UndertaleSpriteEditor
{
    private static readonly ConditionalWeakTable<UndertaleSpriteEditor, object> sprite_editors = new();
    internal static bool HasPendingFrameEdits => sprite_editors.Any(pair => pair.Key.frame_view?.HasPendingFrameEdits == true);
    private readonly List<UndertaleTextureGroupInfo> group_choices = new();
    private bool updating_group;
    private DispatcherTimer aseprite_timer;
    private ContextMenu aseprite_menu;
    private MenuItem aseprite_import;
    private MenuItem aseprite_cancel;
    private string configured_aseprite_path;
    private string aseprite_executable;
    private DateTime last_aseprite_resolve;

    private void refresh_texture_groups()
    {
        if (TextureGroupSelector == null)
            return;
        updating_group = true;
        try
        {
            TextureGroupSelector.Items.Clear();
            group_choices.Clear();
            TextureGroupSelector.Items.Add("(No texture group)");
            var data = mainWindow?.Data;
            var sprite = DataContext as UndertaleSprite;
            int selected = 0;
            if (data?.TextureGroupInfo != null)
            {
                foreach (var group in data.TextureGroupInfo)
                {
                    group_choices.Add(group);
                    TextureGroupSelector.Items.Add(group.Name?.Content ?? "(Unnamed group)");
                    if (sprite != null &&
                        ((group.Sprites?.Any(e => ReferenceEquals(e.Resource, sprite)) ?? false) ||
                         (group.SpineSprites?.Any(e => ReferenceEquals(e.Resource, sprite)) ?? false)))
                        selected = group_choices.Count;
                }
            }
            TextureGroupSelector.SelectedIndex = selected;
            TextureGroupSelector.IsEnabled = sprite != null && group_choices.Count > 0;
        }
        finally
        {
            updating_group = false;
        }
    }

    private void texture_group_changed(object sender, SelectionChangedEventArgs e)
    {
        if (updating_group || DataContext is not UndertaleSprite sprite || mainWindow?.Data is not UndertaleData data)
            return;
        int index = TextureGroupSelector.SelectedIndex;
        if (index < 0 || index > group_choices.Count || data.Sprites?.Contains(sprite) != true)
            return;
        try
        {
            SpriteTextureGroup.set(data, sprite, index == 0 ? null : group_choices[index - 1]);
            mainWindow.Project?.MarkAssetForExport(sprite);
        }
        catch (Exception ex)
        {
            MessageBoxExtensions.ShowMewMewDialog(Window.GetWindow(this), "Texture group could not be changed:\n" + ex.Message,
                "Mew Mew Sprite Properties", MessageBoxButton.OK, MessageBoxImage.Error);
            refresh_texture_groups();
        }
    }

    private void init_aseprite()
    {
        sprite_editors.GetValue(this, _ => new object());
        AsepriteSessions.init(mainWindow, () => mainWindow.Data);
        aseprite_menu = new ContextMenuDark();
        aseprite_import = new MenuItem { Header = "Import from Aseprite" };
        aseprite_cancel = new MenuItem { Header = "Cancel Aseprite edits" };
        aseprite_menu.Items.Add(aseprite_import);
        aseprite_menu.Items.Add(aseprite_cancel);
        ContextMenuService.SetShowOnDisabled(AsepriteButton, true);
        aseprite_import.Click += async (_, _) => await import_aseprite(aseprite_session());
        aseprite_cancel.Click += (_, _) =>
        {
            AsepriteSessions.cancel(aseprite_session());
            refresh_aseprite();
        };
        aseprite_menu.Opened += (_, _) => refresh_aseprite();
        aseprite_timer = new DispatcherTimer(DispatcherPriority.Background, Dispatcher)
        {
            Interval = TimeSpan.FromSeconds(1)
        };
        aseprite_timer.Tick += (_, _) => refresh_aseprite();
    }

    private AsepriteEditSession aseprite_session() => AsepriteSessions.find(mainWindow?.Data, DataContext as UndertaleSprite);

    private string find_aseprite(bool force = false)
    {
        string current = Settings.Instance.AsepritePath;
        if (force || current != configured_aseprite_path || DateTime.UtcNow - last_aseprite_resolve >= TimeSpan.FromSeconds(5))
        {
            configured_aseprite_path = current;
            aseprite_executable = AsepriteInstallation.find(current);
            last_aseprite_resolve = DateTime.UtcNow;
        }
        return aseprite_executable;
    }

    private bool has_pending_frame_edits()
    {
        if (DataContext is not UndertaleSprite sprite)
            return false;
        return has_pending_frame_edits(sprite);
    }

    internal static bool has_pending_frame_edits(UndertaleSprite sprite)
    {
        return sprite_editors.Any(pair => ReferenceEquals(pair.Key.DataContext, sprite) && pair.Key.frame_view?.HasPendingFrameEdits == true);
    }

    private void refresh_aseprite()
    {
        if (aseprite_menu == null)
            return;
        var session = aseprite_session();
        bool isOpen = session?.IsOpen == true;
        bool pending = has_pending_frame_edits();
        bool installed = find_aseprite() != null;
        bool normal = DataContext is UndertaleSprite sprite &&
            sprite.SSpriteType == UndertaleSprite.SpriteType.Normal && (session != null || sprite.Textures?.Count > 0);
        AsepriteButton.Content = isOpen ? "Import from Aseprite" : "Open in Aseprite";
        AsepriteButton.Visibility = installed ? Visibility.Visible : Visibility.Collapsed;
        AsepriteButton.IsEnabled = normal && installed && !pending && session?.Busy != true;
        if (session != null)
            AsepriteButton.ContextMenu = aseprite_menu;
        else if (!aseprite_menu.IsOpen)
            AsepriteButton.ContextMenu = null;
        aseprite_import.Visibility = session != null && !isOpen ? Visibility.Visible : Visibility.Collapsed;
        aseprite_import.IsEnabled = installed && !pending && session?.Busy != true;
        aseprite_cancel.IsEnabled = session != null && session.Busy != true;
    }

    private async Task import_aseprite(AsepriteEditSession session)
    {
        if (session == null || session.Busy || has_pending_frame_edits())
            return;
        string executable = find_aseprite(true);
        if (executable == null)
        {
            refresh_aseprite();
            return;
        }
        string folder = Path.Combine(session.DirectoryPath, "import-" + Guid.NewGuid().ToString("N"));
        session.Busy = true;
        refresh_aseprite();
        try
        {
            string[] frames = await session.export_frames(executable, folder, CancellationToken.None);
            if (!session.matches(mainWindow.Data, DataContext as UndertaleSprite) ||
                !ReferenceEquals(aseprite_session(), session) || has_pending_frame_edits())
                return;

            bool changed;
            lock (sprite_preview.DecodeGate)
                changed = AsepriteSpriteImport.apply(session.Data, session.Sprite, frames, GenerateMask.IsChecked == true);
            if (!changed)
                return;
            mark_sprite_changed(session.Sprite);
            foreach (var pair in sprite_editors.ToArray())
            {
                if (!ReferenceEquals(pair.Key.DataContext, session.Sprite))
                    continue;
                pair.Key.frame_view?.reload();
                pair.Key.refresh_texture_groups();
                pair.Key.refresh_sprite_buttons();
            }
        }
        catch (Exception ex)
        {
            Debug.WriteLine(ex);
            MessageBoxExtensions.ShowMewMewDialog(Window.GetWindow(this), "Sprite edits could not be applied:\n" + ex.Message,
                "Import from Aseprite", MessageBoxButton.OK, MessageBoxImage.Error);
        }
        finally
        {
            AsepriteSessions.delete_import_directory(folder);
            session.Busy = false;
            refresh_aseprite();
        }
    }

    private async void aseprite_click(object sender, RoutedEventArgs e)
    {
        if (DataContext is not UndertaleSprite sprite || has_pending_frame_edits())
            return;
        var session = aseprite_session();
        if (session?.Busy == true)
            return;
        if (session?.IsOpen == true)
        {
            await import_aseprite(session);
            return;
        }
        string executable = find_aseprite(true);
        var data = mainWindow.Data;
        if (executable == null || data?.Sprites?.Contains(sprite) != true)
        {
            refresh_aseprite();
            return;
        }
        try
        {
            lock (sprite_preview.DecodeGate)
                AsepriteSessions.open(data, sprite, executable);
        }
        catch (Exception ex)
        {
            Debug.WriteLine(ex);
            MessageBoxExtensions.ShowMewMewDialog(Window.GetWindow(this), ex.Message,
                "Open in Aseprite", MessageBoxButton.OK, MessageBoxImage.Error);
        }
        refresh_aseprite();
    }
}
