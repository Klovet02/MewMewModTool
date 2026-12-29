using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Threading;

namespace UndertaleModTool;

internal static class InstanceThemes
{
    internal const int AssignedSlots = 5;
    private static Mutex lease;
    internal static int Slot
    {
        get; private set;
    }
    internal static bool IsOverride
    {
        get; private set;
    }

    private static string AssignmentPath => Path.Combine(Settings.AppDataFolder, "instance-themes.json");
    private static string LegacyAssignmentPath => Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
        "MewMewModTool", "instance-themes.json");
    private static JsonObject initial_defaults;

    internal static void import_legacy()
    {
        if (!File.Exists(AssignmentPath) && File.Exists(LegacyAssignmentPath))
            SaveAssignments(ReadAssignments(LegacyAssignmentPath));
    }

    internal static Mutex Claim(string prefix, out int slot, int maxSlots = 64)
    {
        for (int i = 1; i <= maxSlots; i++)
        {
            var candidate = new Mutex(false, prefix + i, out bool created);
            if (created)
            {
                slot = i;
                return candidate;
            }
            candidate.Dispose();
        }
        slot = 0;
        return null;
    }

    internal static string[] ReadAssignments(string path = null)
    {
        path ??= AssignmentPath;
        string[] stored;
        try
        {
            stored = JsonSerializer.Deserialize<string[]>(File.ReadAllText(path));
        }
        catch (FileNotFoundException)
        {
            stored = null;
        }
        catch (DirectoryNotFoundException)
        {
            stored = null;
        }
        return clean(stored);
    }

    private static string[] clean(string[] values)
    {
        var result = new string[AssignedSlots];
        for (int i = 0; i < result.Length; i++)
        {
            string name = values != null && i < values.Length ? values[i] : null;
            result[i] = ThemePresetStore.IsValidName(name) ? name : "";
        }
        return result;
    }

    internal static void SaveAssignments(string[] values, string path = null) =>
        AtomicFileWrite.WriteText(path ?? AssignmentPath, JsonSerializer.Serialize(clean(values)));

    internal static WelcomeAppearanceProfile Apply(Settings theme)
    {
        if (lease == null)
        {
            lease = Claim(@"Local\MewMewModTool.Native.Instance.", out int slot);
            Slot = slot;
        }

        if (Slot < 1 || Slot > AssignedSlots)
            return null;
        string name = ReadAssignments()[Slot - 1];
        if (string.IsNullOrEmpty(name) || !ThemePresetStore.Contains(name))
            return null;

        var welcome = ThemePresetStore.LoadWelcome(name);
        initial_defaults = JsonSerializer.SerializeToNode(theme, Settings.JsonOptions).AsObject();
        ThemePresetStore.Apply(name, theme);
        theme.Theme = "Custom";
        theme.ThemeActivePresetName = name;
        IsOverride = true;
        return welcome;
    }

    private static bool IsThemeKey(string key) =>
        key.StartsWith("Theme", StringComparison.Ordinal) ||
        key is "GameMakerAppearancePreviousTheme" or "WelcomeAppearance" or "EnableDarkMode" or
            "TransparencyGridColor1" or "TransparencyGridColor2";

    internal static JsonObject PreserveDefault(JsonObject snapshot, string path)
    {
        JsonObject saved = null;
        if (File.Exists(path))
            saved = JsonNode.Parse(File.ReadAllText(path), documentOptions: new JsonDocumentOptions
            {
                AllowTrailingCommas = true,
                CommentHandling = JsonCommentHandling.Skip
            })?.AsObject();

        foreach (string key in snapshot.Select(pair => pair.Key).Where(IsThemeKey).ToArray())
        {
            if (saved != null && saved.ContainsKey(key))
                snapshot[key] = saved[key]?.DeepClone();
            else if (initial_defaults != null && initial_defaults.ContainsKey(key))
                snapshot[key] = initial_defaults[key]?.DeepClone();
        }
        return snapshot;
    }
}
