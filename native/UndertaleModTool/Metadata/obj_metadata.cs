using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using System.Windows;
using System.Windows.Controls;
using UndertaleModTool.Collaboration;
using UndertaleModLib.Models;

namespace UndertaleModTool;

internal static class ObjectDescriptionMetadata
{
    static ObjectDescriptionMetadata() => Load();
    private static readonly string StoragePath = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "MewMewModTool", "object_descriptions.txt");
    private static readonly Dictionary<string, string> Descriptions = new(StringComparer.OrdinalIgnoreCase);

    internal static void Load()
    {
        Descriptions.Clear();
        try
        {
            if (!File.Exists(StoragePath))
                return;
            foreach (string line in File.ReadAllLines(StoragePath))
            {
                int tab = line.IndexOf('\t');
                if (tab <= 0)
                    continue;
                string name = line.Substring(0, tab);
                string encoded = line.Substring(tab + 1);
                try
                {
                    string description = Encoding.UTF8.GetString(Convert.FromBase64String(encoded));
                    if (!string.IsNullOrWhiteSpace(name) && !string.IsNullOrWhiteSpace(description))
                        Descriptions[name] = description;
                }
                catch (FormatException error)
                {
                    error_log.Report(nameof(ObjectDescriptionMetadata) + ".Load: ", error);
                }
            }
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException)
        {
            error_log.Report(nameof(ObjectDescriptionMetadata) + ".Load: ", error);
        }
    }

    private static void Save()
    {
        AtomicFileWrite.WriteLines(StoragePath, Descriptions
            .Where(x => !string.IsNullOrWhiteSpace(x.Key) && !string.IsNullOrWhiteSpace(x.Value))
            .OrderBy(x => x.Key, StringComparer.OrdinalIgnoreCase)
            .Select(x => x.Key + "\t" + Convert.ToBase64String(Encoding.UTF8.GetBytes(x.Value))));
    }

    internal static IEnumerable<KeyValuePair<string, string>> ExistingForCollaboration()
    {
        return Descriptions
            .Where(entry => !string.IsNullOrWhiteSpace(entry.Key) &&
                !string.IsNullOrWhiteSpace(entry.Value))
            .ToArray();
    }

    internal static bool get(string objectName, out string description)
    {
        if (CollaborationTooltips.get_collab_tooltip("object", objectName, out description))
            return true;
        if (string.IsNullOrWhiteSpace(objectName))
        {
            description = null;
            return false;
        }
        return Descriptions.TryGetValue(objectName, out description) && !string.IsNullOrWhiteSpace(description);
    }

    internal static void Rename(string oldName, string newName)
    {
        if (string.IsNullOrWhiteSpace(oldName) || string.IsNullOrWhiteSpace(newName) ||
            string.Equals(oldName, newName, StringComparison.Ordinal))
            return;
        CollaborationTooltips.RenameCollaborativeCodeTooltip("object", oldName, newName);
        if (!Descriptions.TryGetValue(oldName, out string description) || string.IsNullOrWhiteSpace(description))
            return;
        bool hadDestination = Descriptions.TryGetValue(newName, out string destination);
        Descriptions.Remove(oldName);
        Descriptions[newName] = description;
        try
        {
            Save();
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException)
        {
            Descriptions.Remove(newName);
            if (hadDestination)
                Descriptions[newName] = destination;
            Descriptions[oldName] = description;
            error_log.Report(nameof(ObjectDescriptionMetadata) + ".Rename: ", error);
        }
    }

    internal static void Edit(UndertaleGameObject gameObject, Window owner = null)
    {
        if (gameObject == null)
            return;
        Edit(gameObject.Name?.Content, owner);
    }

    internal static void Edit(string objectName, Window owner = null)
    {
        if (string.IsNullOrWhiteSpace(objectName))
            return;
        try
        {
            owner ??= Application.Current.MainWindow;
            var box = new TextBoxDark();
            var save = new ButtonDark { Content = "Save" };
            var remove = new ButtonDark { Content = "Remove description" };
            var cancel = new ButtonDark { Content = "Cancel" };

            get(objectName, out string current);
            box.Text = current ?? string.Empty;
            box.AcceptsReturn = true;
            box.AcceptsTab = true;
            box.TextWrapping = TextWrapping.Wrap;
            box.VerticalScrollBarVisibility = ScrollBarVisibility.Auto;
            box.MinHeight = 120;

            save.MinWidth = 80;
            save.Margin = new Thickness(4, 0, 0, 0);
            remove.MinWidth = 120;
            remove.Margin = new Thickness(4, 0, 0, 0);
            remove.IsEnabled = Descriptions.ContainsKey(objectName) ||
                CollaborationTooltips.get_collab_tooltip("object", objectName, out _);
            cancel.MinWidth = 80;
            cancel.Margin = new Thickness(4, 0, 0, 0);

            var stack = new StackPanel { Margin = new Thickness(12) };
            stack.Children.Add(new TextBlock { Text = objectName, FontWeight = FontWeights.Bold, FontSize = 16, Margin = new Thickness(0, 0, 0, 6) });
            stack.Children.Add(box);

            var buttons = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right, Margin = new Thickness(0, 10, 0, 0) };
            buttons.Children.Add(remove);
            buttons.Children.Add(cancel);
            buttons.Children.Add(save);
            stack.Children.Add(buttons);

            var window = new MewWindow
            {
                Title = "Code Tooltip Description - " + objectName,
                Width = 600,
                Height = 350,
                MinWidth = 450,
                MinHeight = 280,
                WindowStartupLocation = WindowStartupLocation.CenterOwner,
                ResizeMode = ResizeMode.CanResizeWithGrip,
                Content = stack,
                Owner = owner,
                ShowInTaskbar = false
            };

            cancel.Click += (_, _) => window.Close();
            remove.Click += (_, _) =>
            {
                if (!FlagDescriptionMetadata.save_desc_override(Descriptions, objectName, null, Save, window))
                    return;
                CollaborationTooltips.SaveCollaborativeCodeTooltip("object", objectName, null);
                window.Close();
                FlagDescriptionMetadata.notify_changed();
            };
            save.Click += (_, _) =>
            {
                string value = box.Text.Trim();
                if (!FlagDescriptionMetadata.save_desc_override(Descriptions, objectName, value.Length == 0 ? null : value, Save, window))
                    return;
                CollaborationTooltips.SaveCollaborativeCodeTooltip("object", objectName, value);
                window.Close();
                FlagDescriptionMetadata.notify_changed();
            };
            window.ShowDialog();
        }
        catch
        {
        }
    }
}
