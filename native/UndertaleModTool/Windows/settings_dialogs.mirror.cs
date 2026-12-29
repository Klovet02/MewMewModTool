using System;
using System.IO;
using System.Linq;
using System.Collections.Generic;
using System.Windows;
using System.Windows.Controls;

namespace UndertaleModTool;

internal static partial class NativeSettingsDialogs
{
    internal static void show_mirror_settings(Window owner)
    {
        string source = DataFileMirrorRules.clean_path((Application.Current?.MainWindow as MainWindow)?.FilePath);
        if (string.IsNullOrWhiteSpace(source) ||
            !string.Equals(Path.GetExtension(source), ".win", StringComparison.OrdinalIgnoreCase))
        {
            ShowMewMewMessage(owner, "Open the data file you want to configure first.", "Mew Mew - Mirror", MessageBoxImage.Information);
            return;
        }

        DataFileMirrorRule existing = DataFileMirrorRules.FindForSource(Settings.Instance.WinMirrorRules, source);
        string parentName = Path.GetFileName(Path.GetDirectoryName(source)) ?? string.Empty;
        string defaultProfile = existing?.GameProfile;
        if (string.IsNullOrWhiteSpace(defaultProfile))
            defaultProfile = string.IsNullOrWhiteSpace(parentName) ? Path.GetFileNameWithoutExtension(source) : parentName;

        string defaultFileName = existing?.MirrorFileName;
        if (string.IsNullOrWhiteSpace(defaultFileName))
            defaultFileName = MakeDefaultMirrorFileName(defaultProfile);

        var window = new MewWindow
        {
            Title = "Mew Mew - Mirror",
            Owner = owner ?? Application.Current?.MainWindow,
            Width = 720,
            MinWidth = 620,
            SizeToContent = SizeToContent.Height,
            WindowStartupLocation = WindowStartupLocation.CenterOwner,
            ShowInTaskbar = false,
            ResizeMode = ResizeMode.NoResize
        };

        var root = new StackPanel { Margin = new Thickness(16) };
        root.Children.Add(new TextBlock
        {
            Text = "Mirrored data file copy",
            FontSize = 18,
            FontWeight = FontWeights.Bold,
            Margin = new Thickness(0, 0, 0, 6)
        });
        root.Children.Add(new TextBlock
        {
            Text = "Save a copy of the data file to the chosen folder and filename.",
            TextWrapping = TextWrapping.Wrap,
            Opacity = 0.78,
            Margin = new Thickness(0, 0, 0, 12)
        });

        TextBox sourceBox = AddMirrorTextRow(root, "Source data file:", source, true);
        sourceBox.ToolTip = source;

        var profileRow = new Grid { Margin = new Thickness(0, 3, 0, 6) };
        profileRow.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(150) });
        profileRow.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        profileRow.Children.Add(new TextBlock
        {
            Text = "Game profile:",
            VerticalAlignment = VerticalAlignment.Center
        });
        var profile = new ComboBoxDark { Width = 430 };
        profile.IsEditable = true;
        foreach (string item in FeatherGameProfiles.clean_list(Settings.Instance.FeatherGameProfiles))
            profile.Items.Add(item);
        if (!profile.Items.Cast<object>().Any(item => string.Equals(item?.ToString(), defaultProfile, StringComparison.OrdinalIgnoreCase)))
            profile.Items.Add(defaultProfile);
        profile.Text = defaultProfile;
        profile.ToolTip = "Choose a game profile. New profiles are added to Code Tooltips.";
        Grid.SetColumn(profile, 1);
        profileRow.Children.Add(profile);
        root.Children.Add(profileRow);

        var folderRow = new Grid { Margin = new Thickness(0, 3, 0, 6) };
        folderRow.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(150) });
        folderRow.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        folderRow.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        folderRow.Children.Add(new TextBlock
        {
            Text = "Mirror folder:",
            VerticalAlignment = VerticalAlignment.Center
        });
        var folder = new TextBoxDark
        {
            Text = existing?.DestinationFolder ?? string.Empty,
            MinWidth = 340,
            VerticalContentAlignment = VerticalAlignment.Center
        };
        Grid.SetColumn(folder, 1);
        folderRow.Children.Add(folder);
        var browse = new ButtonDark { Content = "Browse…" };
        browse.Margin = new Thickness(6, 0, 0, 0);
        browse.Click += (_, _) =>
        {
            try
            {
                var picker = new Microsoft.Win32.OpenFolderDialog
                {
                    Title = "Choose the folder to save the mirrored data file to"
                };
                if (!string.IsNullOrWhiteSpace(folder.Text) && Directory.Exists(folder.Text))
                    picker.InitialDirectory = folder.Text;
                if (picker.ShowDialog(window) == true)
                    folder.Text = picker.FolderName;
            }
            catch (Exception ex)
            {
                ShowMewMewMessage(window, ex.GetType().Name + ": " + ex.Message, "Choose Mirror Folder Failed", MessageBoxImage.Error);
            }
        };
        Grid.SetColumn(browse, 2);
        folderRow.Children.Add(browse);
        root.Children.Add(folderRow);

        TextBox fileName = AddMirrorTextRow(root, "Mirror filename:", defaultFileName, false);
        fileName.ToolTip = "Example: CH5.win or MT.win";

        var enabled = make_check(
            "Enable mirroring this game's data.",
            "After saving, a copy of the file is saved to the given location.",
            existing?.Enabled ?? true);
        enabled.Margin = new Thickness(0, 8, 0, 10);
        root.Children.Add(enabled);

        var buttons = new StackPanel
        {
            Orientation = Orientation.Horizontal,
            HorizontalAlignment = HorizontalAlignment.Right
        };

        var remove = new ButtonDark { Content = "Remove mapping" };
        remove.IsEnabled = existing != null;
        remove.Margin = new Thickness(0, 0, 6, 0);
        remove.Click += (_, _) =>
        {
            var rules = DataFileMirrorRules.clean_list(Settings.Instance.WinMirrorRules);
            rules.RemoveAll(rule => DataFileMirrorRules.PathsEqual(rule.SourcePath, source));
            Settings.Instance.WinMirrorRules = rules;
            Settings.Save();
            window.Close();
        };
        buttons.Children.Add(remove);

        var cancel = new ButtonDark { Content = "Cancel" };
        cancel.Width = 88;
        cancel.Margin = new Thickness(0, 0, 6, 0);
        cancel.Click += (_, _) => window.Close();
        buttons.Children.Add(cancel);

        var save = new ButtonDark { Content = "Save" };
        save.Width = 88;
        save.Click += (_, _) =>
        {
            string profileName = FeatherGameProfiles.clean_name(profile.Text);
            if (string.IsNullOrWhiteSpace(profileName))
            {
                ShowMewMewMessage(window, "Enter a game profile first.", "Mew Mew - Mirror", MessageBoxImage.Warning);
                return;
            }

            string destinationFolder = DataFileMirrorRules.clean_path(folder.Text);
            if (string.IsNullOrWhiteSpace(destinationFolder))
            {
                ShowMewMewMessage(window, "Choose the location for the mirrored data file", "Mew Mew - Mirror", MessageBoxImage.Warning);
                return;
            }

            string mirrorName = fileName.Text?.Trim() ?? string.Empty;
            if (mirrorName.Length == 0)
            {
                ShowMewMewMessage(window, "Enter a mirror filename.", "Mew Mew - Mirror", MessageBoxImage.Warning);
                return;
            }

            if (Path.GetFileName(mirrorName) != mirrorName ||
                mirrorName.IndexOfAny(Path.GetInvalidFileNameChars()) >= 0)
            {
                ShowMewMewMessage(window, "The mirror filename must be a filename only, not a path.", "Mew Mew - Mirror", MessageBoxImage.Warning);
                return;
            }

            if (Path.GetExtension(mirrorName).Length == 0)
                mirrorName += ".win";

            if (!string.Equals(Path.GetExtension(mirrorName), ".win", StringComparison.OrdinalIgnoreCase))
            {
                ShowMewMewMessage(window, "The mirror filename must use the .win extension.", "Mew Mew - Mirror", MessageBoxImage.Warning);
                return;
            }

            try
            {
                Directory.CreateDirectory(destinationFolder);
            }
            catch (Exception ex)
            {
                ShowMewMewMessage(window, ex.GetType().Name + ": " + ex.Message, "Could Not Create Mirror Folder", MessageBoxImage.Error);
                return;
            }

            var replacement = new DataFileMirrorRule
            {
                SourcePath = source,
                GameProfile = profileName,
                DestinationFolder = destinationFolder,
                MirrorFileName = mirrorName,
                Enabled = enabled.IsChecked == true
            };

            string destination = DataFileMirrorRules.GetDestinationPath(replacement);
            if (string.IsNullOrWhiteSpace(destination) || DataFileMirrorRules.PathsEqual(source, destination))
            {
                ShowMewMewMessage(window, "The mirror location must be different from the source data file", "Mew Mew - Mirror", MessageBoxImage.Warning);
                return;
            }

            var rules = DataFileMirrorRules.clean_list(Settings.Instance.WinMirrorRules);
            DataFileMirrorRule conflict = rules.FirstOrDefault(rule =>
                !DataFileMirrorRules.PathsEqual(rule.SourcePath, source) &&
                DataFileMirrorRules.PathsEqual(DataFileMirrorRules.GetDestinationPath(rule), destination));
            if (conflict != null)
            {
                string name = string.IsNullOrWhiteSpace(conflict.GameProfile) ? conflict.SourcePath : conflict.GameProfile;
                ShowMewMewMessage(window, "The mirror location is already assigned to " + name + ".", "Mew Mew - Mirror", MessageBoxImage.Warning);
                return;
            }

            string previousDestination = DataFileMirrorRules.GetDestinationPath(existing);
            if (File.Exists(destination) &&
                !DataFileMirrorRules.PathsEqual(previousDestination, destination))
            {
                ShowMewMewMessage(window, "A file already exists at that location. Choose a different mirror filename or folder.", "Mew Mew - Mirror", MessageBoxImage.Warning);
                return;
            }

            rules.RemoveAll(rule => DataFileMirrorRules.PathsEqual(rule.SourcePath, source));
            rules.Add(replacement);
            Settings.Instance.WinMirrorRules = DataFileMirrorRules.clean_list(rules);

            var profiles = FeatherGameProfiles.clean_list(Settings.Instance.FeatherGameProfiles);
            if (!profiles.Contains(profileName, StringComparer.OrdinalIgnoreCase))
            {
                profiles.Add(profileName);
                Settings.Instance.FeatherGameProfiles = profiles;
            }

            Settings.Save();
            window.Close();
        };
        buttons.Children.Add(save);

        root.Children.Add(buttons);
        window.Content = root;
        window.ShowDialog();
    }

    private static void ShowMewMewMessage(Window owner, string text, string title, MessageBoxImage image) =>
        MessageBoxExtensions.ShowMewMewDialog(owner, text, title, MessageBoxButton.OK, image);

    private static TextBox AddMirrorTextRow(Panel root, string label, string value, bool readOnly)
    {
        var row = new Grid { Margin = new Thickness(0, 3, 0, 6) };
        row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(150) });
        row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        row.Children.Add(new TextBlock
        {
            Text = label,
            VerticalAlignment = VerticalAlignment.Center
        });
        var box = new TextBoxDark
        {
            Text = value ?? string.Empty,
            IsReadOnly = readOnly,
            MinWidth = 430,
            VerticalContentAlignment = VerticalAlignment.Center
        };
        Grid.SetColumn(box, 1);
        row.Children.Add(box);
        root.Children.Add(row);
        return box;
    }

    private static string MakeDefaultMirrorFileName(string profileName)
    {
        string value = profileName?.Trim() ?? string.Empty;
        foreach (char invalid in Path.GetInvalidFileNameChars())
            value = value.Replace(invalid, '_');
        if (value.Length == 0)
            value = "mirror";
        return value + ".win";
    }
}
