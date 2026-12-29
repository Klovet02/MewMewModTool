using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Windows;
using Newtonsoft.Json;
using UndertaleModLib;

namespace UndertaleModTool;

public partial class MainWindow
{
    private loc_edit localization_view;
    private MewWindow localization_window;

    private bool has_localization_files()
    {
        try { return Data != null && loc_doc.files(FilePath).Length > 0; }
        catch (Exception error) { System.Diagnostics.Debug.WriteLine(error); return false; }
    }

    internal loc_edit get_loc_edit()
    {
        localization_view ??= new loc_edit(this);
        localization_view.bind();
        return localization_view;
    }

    internal bool confirm_localization() => localization_view?.confirm_leave() != false;

    internal bool show_held_colors() => Settings.Instance?.show_held_colors == true && dock_workspace?.show_held_colors() == true;

    private void show_held_colors_menu(object sender, RoutedEventArgs e) => show_held_colors();

    internal void refresh_held_colors_setting()
    {
        if (HeldColorsMenu != null)
            HeldColorsMenu.Visibility = Settings.Instance?.show_held_colors == true ? Visibility.Visible : Visibility.Collapsed;
        dock_workspace?.refresh_held_colors_visibility();
    }

    internal bool show_room_tiles() => dock_workspace?.show_room_tiles() == true;

    private void show_room_tiles_menu(object sender, RoutedEventArgs e) => show_room_tiles();

    internal void close_localization()
    {
        localization_view?.Dispose();
        localization_view = null;
    }

    private void show_localization_editor(object sender, RoutedEventArgs e)
    {
        if (!can_read_editor_metadata || !has_localization_files())
            return;
        if (localization_window != null)
        {
            localization_window.Activate();
            return;
        }
        if (dock_workspace?.show_localization() == true)
            return;
        var window = new MewWindow
        {
            Title = "Localization Editor",
            Owner = this,
            Width = 720,
            Height = 520,
            MinWidth = 290,
            MinHeight = 260,
            ShowInTaskbar = false,
            WindowStartupLocation = WindowStartupLocation.CenterOwner,
            Content = get_loc_edit()
        };
        localization_window = window;
        window.Closing += (_, args) => { if (!confirm_localization()) args.Cancel = true; };
        window.Closed += (_, _) =>
        {
            window.Content = null;
            localization_window = null;
            close_localization();
        };
        window.Show();
    }

    internal void localization_changed(UndertaleData data, string win, string path)
    {
        if (!ReferenceEquals(Data, data) || !string.Equals(Path.GetDirectoryName(FilePath),
            Path.GetDirectoryName(win), StringComparison.OrdinalIgnoreCase))
            return;
        try
        {
            string name = Path.GetFileNameWithoutExtension(path);
            string ext = Path.GetExtension(path);
            string game_root = Path.GetDirectoryName(win);
            if ((ext.Equals(".txt", StringComparison.OrdinalIgnoreCase) &&
                (name.Equals("english", StringComparison.OrdinalIgnoreCase) || name.StartsWith("english-", StringComparison.OrdinalIgnoreCase))) ||
                (ext.Equals(".csv", StringComparison.OrdinalIgnoreCase) &&
                 path.StartsWith(Path.Combine(game_root, "localization") + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase)))
                localization_files.invalidate(data);
            else if (ext.Equals(".json", StringComparison.OrdinalIgnoreCase))
            {
                string mindwave = Path.Combine(game_root, "loc", "en", "lang.json");
                string mesmalie = Path.Combine(game_root, "languages", "en", "text.json");
                if (string.Equals(mindwave, path, StringComparison.OrdinalIgnoreCase) ||
                    string.Equals(mesmalie, path, StringComparison.OrdinalIgnoreCase))
                    localization_files.invalidate(data);
                else
                {
                    string lang = Path.Combine(game_root, "lang");
                    string english = Path.Combine(lang, "lang_en.json");
                    if (!File.Exists(english))
                        english = Path.Combine(lang, "lang_en_ch1.json");
                    if (!string.Equals(english, path, StringComparison.OrdinalIgnoreCase))
                        return;
                    UndertaleCodeEditor.gettextJSON = JsonConvert.DeserializeObject<Dictionary<string, string>>(File.ReadAllText(english));
                }
            }
            else
                return;
            var pizza = localization_files.get(data, win);
            foreach (var editor in code_editors.ToArray())
                editor.refresh_localization(data, pizza);
        }
        catch (Exception error)
        {
            append_message("Localization Editor: " + error.Message);
        }
    }
}
