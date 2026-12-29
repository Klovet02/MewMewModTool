using System;
using System.IO;
using System.IO.Compression;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using System.Text;
using System.Text.Json;

namespace UndertaleModTool;

internal sealed class ThemePresetPalette
{
    public ThemePresetPalette()
    {
    }

    public string TransparencyGridColor1
    {
        get; set;
    }
    public string TransparencyGridColor2
    {
        get; set;
    }
    public string WelcomeTile1Color { get; set; } = ThemeColorDefaults.WelcomeTile1;
    public string WelcomeTile2Color { get; set; } = ThemeColorDefaults.WelcomeTile2;
    public string WindowColor
    {
        get; set;
    }
    public string ControlColor
    {
        get; set;
    }
    public string ControlLightColor
    {
        get; set;
    }
    public string BorderColor
    {
        get; set;
    }
    public string TextColor
    {
        get; set;
    }
    public string GrayTextColor
    {
        get; set;
    }
    public string TooltipTextMode { get; set; } = "Normal";
    public string TooltipTextColor { get; set; }
    public string InactiveSelectionColor
    {
        get; set;
    }
    public string HighlightColor
    {
        get; set;
    }
    public string HighlightTextColor
    {
        get; set;
    }
    public string RoomBackgroundColor { get; set; } = ThemeColorDefaults.RoomBackground;
    public string RoomGridColor { get; set; } = ThemeColorDefaults.RoomGrid;
    public string EditorBackgroundColor
    {
        get; set;
    }
    public string EditorTextColor
    {
        get; set;
    }
    public string EditorLineNumbersColor
    {
        get; set;
    }
    public string EditorSelectionColor
    {
        get; set;
    }
    public string EditorSelectionTextColor
    {
        get; set;
    }

    internal static ThemePresetPalette Capture(Settings settings)
    {
        if (settings == null)
            throw new ArgumentNullException(nameof(settings));
        return new ThemePresetPalette
        {
            TransparencyGridColor1 = settings.TransparencyGridColor1,
            TransparencyGridColor2 = settings.TransparencyGridColor2,
            WelcomeTile1Color = settings.ThemeWelcomeTile1Color,
            WelcomeTile2Color = settings.ThemeWelcomeTile2Color,
            WindowColor = settings.ThemeWindowColor,
            ControlColor = settings.ThemeControlColor,
            ControlLightColor = settings.ThemeControlLightColor,
            BorderColor = settings.ThemeBorderColor,
            TextColor = settings.ThemeTextColor,
            GrayTextColor = settings.ThemeGrayTextColor,
            TooltipTextMode = settings.ThemeTooltipTextMode,
            TooltipTextColor = settings.ThemeTooltipTextColor,
            InactiveSelectionColor = settings.ThemeInactiveSelectionColor,
            HighlightColor = settings.ThemeHighlightColor,
            HighlightTextColor = settings.ThemeHighlightTextColor,
            RoomBackgroundColor = settings.ThemeRoomBackgroundColor,
            RoomGridColor = settings.ThemeRoomGridColor,
            EditorBackgroundColor = settings.ThemeEditorBackgroundColor,
            EditorTextColor = settings.ThemeEditorTextColor,
            EditorLineNumbersColor = settings.ThemeEditorLineNumbersColor,
            EditorSelectionColor = settings.ThemeEditorSelectionColor,
            EditorSelectionTextColor = settings.ThemeEditorSelectionTextColor,
        };
    }

    internal void ApplyTo(Settings settings)
    {
        if (settings == null)
            throw new ArgumentNullException(nameof(settings));
        ThemePresetPalette valid = clean()
            ?? throw new InvalidDataException("Invalid theme colors.");
        if (valid.TransparencyGridColor1 != null)
            settings.TransparencyGridColor1 = valid.TransparencyGridColor1;
        if (valid.TransparencyGridColor2 != null)
            settings.TransparencyGridColor2 = valid.TransparencyGridColor2;
        settings.ThemeWelcomeTile1Color = valid.WelcomeTile1Color;
        settings.ThemeWelcomeTile2Color = valid.WelcomeTile2Color;
        settings.ThemeWindowColor = valid.WindowColor;
        settings.ThemeControlColor = valid.ControlColor;
        settings.ThemeControlLightColor = valid.ControlLightColor;
        settings.ThemeBorderColor = valid.BorderColor;
        settings.ThemeTextColor = valid.TextColor;
        settings.ThemeGrayTextColor = valid.GrayTextColor;
        settings.ThemeTooltipTextMode = valid.TooltipTextMode;
        settings.ThemeTooltipTextColor = valid.TooltipTextColor;
        settings.ThemeInactiveSelectionColor = valid.InactiveSelectionColor;
        settings.ThemeHighlightColor = valid.HighlightColor;
        settings.ThemeHighlightTextColor = valid.HighlightTextColor;
        settings.ThemeRoomBackgroundColor = valid.RoomBackgroundColor;
        settings.ThemeRoomGridColor = valid.RoomGridColor;
        settings.ThemeEditorBackgroundColor = valid.EditorBackgroundColor;
        settings.ThemeEditorTextColor = valid.EditorTextColor;
        settings.ThemeEditorLineNumbersColor = valid.EditorLineNumbersColor;
        settings.ThemeEditorSelectionColor = valid.EditorSelectionColor;
        settings.ThemeEditorSelectionTextColor = valid.EditorSelectionTextColor;
    }

    internal ThemePresetPalette clean()
    {
        string grid1 = null, grid2 = null;
        if (TransparencyGridColor1 != null && !SettingsValidation.parse_bg_color(TransparencyGridColor1, out grid1))
            return null;
        if (TransparencyGridColor2 != null && !SettingsValidation.parse_bg_color(TransparencyGridColor2, out grid2))
            return null;
        if (!SettingsValidation.parse_hex_color(WelcomeTile1Color ?? ThemeColorDefaults.WelcomeTile1, out string tile1))
            return null;
        if (!SettingsValidation.parse_hex_color(WelcomeTile2Color ?? ThemeColorDefaults.WelcomeTile2, out string tile2))
            return null;
        if (!SettingsValidation.parse_hex_color(WindowColor, out string windowcolor))
            return null;
        if (!SettingsValidation.parse_hex_color(ControlColor, out string controlcolor))
            return null;
        if (!SettingsValidation.parse_hex_color(ControlLightColor, out string controllightcolor))
            return null;
        if (!SettingsValidation.parse_hex_color(BorderColor, out string bordercolor))
            return null;
        if (!SettingsValidation.parse_hex_color(TextColor, out string textcolor))
            return null;
        if (!SettingsValidation.parse_hex_color(GrayTextColor, out string graytextcolor))
            return null;
        string tooltipMode = TooltipTextMode ?? "Normal";
        if (tooltipMode is not ("Normal" or "Dim" or "Custom") ||
            !SettingsValidation.parse_hex_color(TooltipTextColor ?? textcolor, out string tooltipTextColor))
            return null;
        if (!SettingsValidation.parse_hex_color(InactiveSelectionColor, out string inactiveselectioncolor))
            return null;
        if (!SettingsValidation.parse_hex_color(HighlightColor, out string highlightcolor))
            return null;
        if (!SettingsValidation.parse_hex_color(HighlightTextColor, out string highlighttextcolor))
            return null;
        if (!SettingsValidation.parse_hex_color(RoomBackgroundColor ?? ThemeColorDefaults.RoomBackground, out string roomBackgroundColor))
            return null;
        if (!SettingsValidation.parse_hex_color(RoomGridColor ?? ThemeColorDefaults.RoomGrid, out string roomGridColor))
            return null;
        if (!SettingsValidation.parse_hex_color(EditorBackgroundColor, out string editorbackgroundcolor))
            return null;
        if (!SettingsValidation.parse_hex_color(EditorTextColor, out string editortextcolor))
            return null;
        if (!SettingsValidation.parse_hex_color(EditorLineNumbersColor, out string editorlinenumberscolor))
            return null;
        if (!SettingsValidation.parse_hex_color(EditorSelectionColor, out string editorselectioncolor))
            return null;
        if (!SettingsValidation.parse_hex_color(EditorSelectionTextColor, out string editorselectiontextcolor))
            return null;
        return new ThemePresetPalette
        {
            TransparencyGridColor1 = grid1,
            TransparencyGridColor2 = grid2,
            WelcomeTile1Color = tile1,
            WelcomeTile2Color = tile2,
            WindowColor = windowcolor,
            ControlColor = controlcolor,
            ControlLightColor = controllightcolor,
            BorderColor = bordercolor,
            TextColor = textcolor,
            GrayTextColor = graytextcolor,
            TooltipTextMode = tooltipMode,
            TooltipTextColor = tooltipTextColor,
            InactiveSelectionColor = inactiveselectioncolor,
            HighlightColor = highlightcolor,
            HighlightTextColor = highlighttextcolor,
            RoomBackgroundColor = roomBackgroundColor,
            RoomGridColor = roomGridColor,
            EditorBackgroundColor = editorbackgroundcolor,
            EditorTextColor = editortextcolor,
            EditorLineNumbersColor = editorlinenumberscolor,
            EditorSelectionColor = editorselectioncolor,
            EditorSelectionTextColor = editorselectiontextcolor,
        };
    }
}

public sealed class WelcomeAppearanceProfile
{
    public WelcomeAppearanceProfile()
    {
    }

    public string BackgroundFirst { get; set; } = "";
    public string BackgroundSecond { get; set; } = "";
    public string CharacterCommon { get; set; } = "";
    public string CharacterRare { get; set; } = "";
    public string CharacterPalette { get; set; } = "Mew4Mew";
    public Dictionary<string, string> CharacterPaletteColors { get; set; } = new();
    public bool TileBackground { get; set; } = true;
    public string BackgroundFit { get; set; } = "Fill";

    internal WelcomeAppearanceProfile Copy() => new()
    {
        BackgroundFirst = BackgroundFirst,
        BackgroundSecond = BackgroundSecond,
        CharacterCommon = CharacterCommon,
        CharacterRare = CharacterRare,
        CharacterPalette = welcome_palette.clean(CharacterPalette),
        CharacterPaletteColors = welcome_palette.custom_colors(CharacterPaletteColors),
        TileBackground = TileBackground,
        BackgroundFit = BackgroundFit
    };

    internal static string ValidImageKey(string key)
    {
        if (string.IsNullOrWhiteSpace(key))
            return "";
        key = key.Replace('\\', '/');
        if (!key.StartsWith("images/", StringComparison.Ordinal) ||
            key.Contains("..", StringComparison.Ordinal) ||
            key.Split('/').Length != 2)
            return "";
        string filename = key.Substring("images/".Length);
        return filename.Length > 0 && filename.Length <= 100 &&
            filename.All(ch => char.IsAsciiLetterOrDigit(ch) || ch is '.' or '-' or '_') &&
            (filename.EndsWith(".png", StringComparison.OrdinalIgnoreCase) ||
             filename.EndsWith(".jpg", StringComparison.OrdinalIgnoreCase) ||
             filename.EndsWith(".jpeg", StringComparison.OrdinalIgnoreCase) ||
             filename.EndsWith(".bmp", StringComparison.OrdinalIgnoreCase))
            ? key : "";
    }

    internal WelcomeAppearanceProfile clean() => new()
    {
        BackgroundFirst = ValidImageKey(BackgroundFirst),
        BackgroundSecond = ValidImageKey(BackgroundSecond),
        CharacterCommon = ValidImageKey(CharacterCommon),
        CharacterRare = ValidImageKey(CharacterRare),
        CharacterPalette = welcome_palette.clean(CharacterPalette),
        CharacterPaletteColors = welcome_palette.custom_colors(CharacterPaletteColors),
        TileBackground = TileBackground,
        BackgroundFit = BackgroundFit is "Fit" or "Stretch" ? BackgroundFit : "Fill"
    };

    internal string[] ImageKeys() => new[] { BackgroundFirst, BackgroundSecond, CharacterCommon, CharacterRare }
        .Where(key => !string.IsNullOrEmpty(key)).Distinct(StringComparer.Ordinal).ToArray();

    internal WelcomeAppearanceProfile RemapImages(IReadOnlyDictionary<string, string> map)
    {
        string Map(string key) => string.IsNullOrEmpty(key) ? "" : map[key];
        var copy = Copy();
        copy.BackgroundFirst = Map(BackgroundFirst);
        copy.BackgroundSecond = Map(BackgroundSecond);
        copy.CharacterCommon = Map(CharacterCommon);
        copy.CharacterRare = Map(CharacterRare);
        return copy;
    }
}

internal sealed class ThemePresetDocument
{
    public ThemePresetDocument()
    {
    }

    public string Format
    {
        get; set;
    }
    public string Name
    {
        get; set;
    }
    public ThemePresetPalette Colors
    {
        get; set;
    }
    public WelcomeAppearanceProfile Welcome
    {
        get; set;
    }
    public Dictionary<string, byte[]> Images
    {
        get; set;
    }
}

internal static class ThemePresetStore
{
    private const string Format = "MMMT_THEME_PRESET_V1";
    private const int MaxDocumentBytes = 16384;
    private const int MaxPortableBytes = 140 * 1024 * 1024;
    private const int MaxImageBytes = 25 * 1024 * 1024;
    internal static string StorageRoot
    {
        get; set;
    } = Path.Combine(Settings.AppDataFolder, "theme_presets");
    private static string Root => StorageRoot;

    internal static void import_legacy()
    {
        string original = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
            "MewMewModTool", "theme_presets");
        if (!Directory.Exists(original))
            return;
        foreach (string path in Directory.EnumerateFiles(original, "*.json"))
        {
            try
            {
                string filename = Path.GetFileName(path);
                if (filename != "legacy_custom.json" && !filename.StartsWith("preset-", StringComparison.Ordinal))
                    continue;
                var document = Read(path);
                if (filename == "legacy_custom.json")
                {
                    if (!File.Exists(LegacyPath))
                        Write(LegacyPath, document);
                }
                else if (!Contains(document.Name))
                    Write(Path.Combine(Root, "preset-" + Guid.NewGuid().ToString("N") + ".json"), document);
            }
            catch (Exception error)
            {
                System.Diagnostics.Debug.WriteLine(error);
            }
        }
    }
    private static string LegacyPath => Path.Combine(Root, "legacy_custom.json");

    internal static bool IsValidName(string name) =>
        !string.IsNullOrWhiteSpace(name) &&
        name.Length <= 64 && name == name.Trim() &&
        !name.Any(char.IsControl);

    private static ThemePresetDocument Validate(ThemePresetDocument document)
    {
        if (document == null || document.Format != Format || !IsValidName(document.Name))
            throw new InvalidDataException("Invalid theme preset.");
        var colors = document.Colors?.clean();
        if (colors == null)
            throw new InvalidDataException("Invalid theme preset colors.");
        return new ThemePresetDocument
        {
            Format = Format,
            Name = document.Name,
            Colors = colors,
            Welcome = document.Welcome?.clean(),
            Images = document.Images
        };
    }

    private static ThemePresetDocument Read(string path, bool portable = false)
    {
        if (new FileInfo(path).Length > (portable ? MaxPortableBytes : MaxDocumentBytes))
            throw new InvalidDataException("Theme preset is too large.");
        var document = Validate(JsonSerializer.Deserialize<ThemePresetDocument>(File.ReadAllText(path)));
        if (portable)
            ValidateImages(document);
        else if (document.Images != null)
            throw new InvalidDataException("Invalid theme preset.");
        return document;
    }

    private static void ValidateImages(ThemePresetDocument document)
    {
        string[] keys = document.Welcome?.ImageKeys() ?? Array.Empty<string>();
        var images = document.Images ?? new Dictionary<string, byte[]>();
        if (images.Count != keys.Length || keys.Any(key => !images.TryGetValue(key, out byte[] data) ||
            data == null || data.Length == 0 || data.Length > MaxImageBytes))
            throw new InvalidDataException("Invalid theme preset.");
    }

    private static void Write(string path, ThemePresetDocument document)
    {
        var valid = Validate(document);
        string json = JsonSerializer.Serialize(valid,
            new JsonSerializerOptions { WriteIndented = true });
        AtomicFileWrite.Write(path, stream =>
        {
            using var writer = new StreamWriter(stream, Encoding.UTF8, leaveOpen: true);
            writer.Write(json);
        });
    }

    private static string Find(string name)
    {
        if (!IsValidName(name) || !Directory.Exists(Root))
            return null;
        foreach (string path in Directory.EnumerateFiles(Root, "preset-*.json"))
        {
            ThemePresetDocument document;
            try
            {
                document = Read(path);
            }
            catch
            {
                continue;
            }
            if (string.Equals(document.Name, name, StringComparison.OrdinalIgnoreCase))
                return path;
        }
        return null;
    }

    internal static string[] Names()
    {
        try
        {
            if (!Directory.Exists(Root))
                return Array.Empty<string>();
            return Directory.EnumerateFiles(Root, "preset-*.json")
                .Select(path =>
                {
                    try
                    {
                        return Read(path).Name;
                    }
                    catch
                    {
                        return null;
                    }
                })
                .Where(name => name != null)
                .Distinct(StringComparer.OrdinalIgnoreCase)
                .OrderBy(name => name, StringComparer.OrdinalIgnoreCase)
                .ToArray();
        }
        catch
        {
            return Array.Empty<string>();
        }
    }

    internal static bool Contains(string name) => Find(name) != null;

    internal static void Save(string name, Settings theme, bool overwrite = false,
        WelcomeAppearanceProfile welcome = null) =>
        Save(name, ThemePresetPalette.Capture(theme), overwrite, welcome);

    internal static void Save(string name, ThemePresetPalette colors, bool overwrite = false,
        WelcomeAppearanceProfile welcome = null)
    {
        if (!IsValidName(name))
            throw new ArgumentException("Invalid theme preset name.", nameof(name));
        string path = Find(name);
        if (path != null && !overwrite)
            throw new IOException("A theme preset with this name already exists.");
        welcome ??= path == null ? null : Read(path).Welcome;
        path ??= Path.Combine(Root, "preset-" + Guid.NewGuid().ToString("N") + ".json");
        Write(path, new ThemePresetDocument
        {
            Format = Format,
            Name = name,
            Colors = colors,
            Welcome = welcome
        });
    }

    internal static void Apply(string name, Settings theme)
    {
        string path = Find(name);
        if (path == null)
            throw new FileNotFoundException("Theme preset not found.");
        Read(path).Colors.ApplyTo(theme);
    }

    internal static WelcomeAppearanceProfile LoadWelcome(string name)
    {
        string path = Find(name);
        return path == null ? null : Read(path).Welcome?.Copy();
    }

    internal static void SaveWelcome(string name, WelcomeAppearanceProfile welcome)
    {
        string path = Find(name);
        if (path == null)
            throw new FileNotFoundException("Theme preset not found.");
        var document = Read(path);
        document.Welcome = welcome ?? throw new ArgumentNullException(nameof(welcome));
        Write(path, document);
    }

    internal static WelcomeAppearanceProfile LoadLegacyWelcome() =>
        File.Exists(LegacyPath) ? Read(LegacyPath).Welcome?.Copy() : null;

    internal static void Delete(string name)
    {
        string path = Find(name);
        if (path != null)
            File.Delete(path);
    }

    internal static void SaveLegacy(Settings theme, WelcomeAppearanceProfile welcome = null) =>
        SaveLegacy(ThemePresetPalette.Capture(theme), welcome);

    internal static void SaveLegacy(ThemePresetPalette colors, WelcomeAppearanceProfile welcome = null)
    {
        welcome ??= LoadLegacyWelcome();
        Write(LegacyPath, new ThemePresetDocument
        {
            Format = Format,
            Name = "Custom",
            Colors = colors,
            Welcome = welcome
        });
    }

    internal static bool RestoreLegacy(Settings theme)
    {
        if (!File.Exists(LegacyPath))
            return false;
        Read(LegacyPath).Colors.ApplyTo(theme);
        return true;
    }

    private static byte[] ReadArchiveEntry(ZipArchiveEntry entry, int limit)
    {
        if (entry.Length <= 0 || entry.Length > limit)
            throw new InvalidDataException("Invalid theme preset entry.");
        using var input = entry.Open();
        using var output = new MemoryStream((int)entry.Length);
        byte[] buffer = new byte[81920];
        int count;
        while ((count = input.Read(buffer, 0, buffer.Length)) != 0)
        {
            if (output.Length + count > entry.Length || output.Length + count > limit)
                throw new InvalidDataException("Invalid theme preset entry size.");
            output.Write(buffer, 0, count);
        }
        if (output.Length != entry.Length)
            throw new InvalidDataException("Invalid theme preset entry size.");
        return output.ToArray();
    }

    private static ThemePresetDocument ReadPortable(string path)
    {
        if (!string.Equals(Path.GetExtension(path), ".zip", StringComparison.OrdinalIgnoreCase))
            return Read(path, portable: true);
        using var stream = File.OpenRead(path);
        return ReadPortableArchive(stream);
    }

    private static ThemePresetDocument ReadPortableArchive(Stream stream)
    {
        if (stream.Length > MaxPortableBytes)
            throw new InvalidDataException("Theme preset is too large.");

        using var archive = new ZipArchive(stream, ZipArchiveMode.Read, leaveOpen: true);
        if (archive.Entries.Count < 1 || archive.Entries.Count > 5)
            throw new InvalidDataException("Invalid theme preset archive.");
        var entries = new Dictionary<string, ZipArchiveEntry>(StringComparer.Ordinal);
        foreach (var entry in archive.Entries)
        {
            if ((entry.FullName != "theme.json" &&
                (string.IsNullOrEmpty(entry.FullName) ||
                 WelcomeAppearanceProfile.ValidImageKey(entry.FullName) != entry.FullName)) ||
                !entries.TryAdd(entry.FullName, entry))
                throw new InvalidDataException("Invalid theme preset archive.");
        }

        if (!entries.TryGetValue("theme.json", out var manifest))
            throw new InvalidDataException("Theme preset archive is missing theme.json.");
        var raw = JsonSerializer.Deserialize<ThemePresetDocument>(
            ReadArchiveEntry(manifest, MaxDocumentBytes));
        if (raw == null || raw.Images != null ||
            (raw.Welcome != null && raw.Welcome.ImageKeys().Any(key =>
                WelcomeAppearanceProfile.ValidImageKey(key) != key)))
            throw new InvalidDataException("Invalid theme preset archive.");
        var document = Validate(raw);
        string[] keys = document.Welcome?.ImageKeys() ?? Array.Empty<string>();
        if (entries.Count != keys.Length + 1 ||
            keys.Any(key => !entries.ContainsKey(key)))
            throw new InvalidDataException("Theme preset archive has missing or unexpected images.");

        document.Images = keys.ToDictionary(key => key,
            key => ReadArchiveEntry(entries[key], MaxImageBytes), StringComparer.Ordinal);
        ValidateImages(document);
        return document;
    }

    internal static void Export(string name, string path, Func<string, byte[]> readImage = null)
    {
        string stored = Find(name);
        if (stored == null)
            throw new FileNotFoundException("Theme preset not found.");
        var document = Read(stored);
        string[] keys = document.Welcome?.ImageKeys() ?? Array.Empty<string>();
        if (keys.Length > 0)
        {
            if (readImage == null)
                throw new InvalidDataException("Invalid theme preset.");
            document.Images = keys.ToDictionary(key => key, readImage, StringComparer.Ordinal);
        }
        ValidateImages(document);
        var images = document.Images;
        document.Images = null;
        byte[] manifest = JsonSerializer.SerializeToUtf8Bytes(Validate(document),
            new JsonSerializerOptions { WriteIndented = true });
        AtomicFileWrite.Write(path, stream =>
        {
            using var archive = new ZipArchive(stream, ZipArchiveMode.Create, leaveOpen: true);
            void WriteEntry(string key, byte[] bytes)
            {
                var entry = archive.CreateEntry(key, CompressionLevel.Optimal);
                using var output = entry.Open();
                output.Write(bytes, 0, bytes.Length);
            }
            WriteEntry("theme.json", manifest);
            if (images != null)
                foreach (var pair in images)
                    WriteEntry(pair.Key, pair.Value);
        });
    }

    internal static string InspectImport(string path) => ReadPortable(path).Name;

    internal static string Import(string path, bool overwrite = false,
        Func<string, byte[], string> importImage = null)
    {
        return ImportDocument(ReadPortable(path), overwrite, importImage);
    }

    internal static void RegisterBundledPresets(Assembly assembly,
        Func<string, byte[], string> importImage, Action<string, Exception> reportFailure,
        Func<string, bool> filter = null)
    {
        foreach (string resource in assembly.GetManifestResourceNames()
            .Where(name => name.StartsWith("MewMew.ThemePresets.", StringComparison.Ordinal) &&
                name.EndsWith(".zip", StringComparison.OrdinalIgnoreCase) && (filter == null || filter(name))))
        {
            try
            {
                using var stream = assembly.GetManifestResourceStream(resource);
                var document = ReadPortableArchive(stream);
                if (!Contains(document.Name))
                    ImportDocument(document, false, importImage);
            }
            catch (Exception ex)
            {
                reportFailure(resource, ex);
            }
        }
    }

    private static string ImportDocument(ThemePresetDocument document, bool overwrite,
        Func<string, byte[], string> importImage)
    {
        string existing = Find(document.Name);
        if (existing != null && !overwrite)
            throw new IOException("A theme preset with this name already exists.");
        if (document.Images?.Count > 0)
        {
            if (importImage == null)
                throw new InvalidDataException("Invalid theme preset.");
            var map = document.Images.ToDictionary(pair => pair.Key,
                pair => importImage(pair.Key, pair.Value), StringComparer.Ordinal);
            if (map.Values.Any(key => string.IsNullOrEmpty(key) ||
                WelcomeAppearanceProfile.ValidImageKey(key) != key))
                throw new InvalidDataException("Invalid theme preset.");
            document.Welcome = document.Welcome.RemapImages(map);
        }
        else if (document.Welcome == null && existing != null)
            document.Welcome = Read(existing).Welcome;
        document.Images = null;
        Write(existing ?? Path.Combine(Root, "preset-" + Guid.NewGuid().ToString("N") + ".json"),
            document);
        return document.Name;
    }

    internal static void RestoreSelected(Settings theme)
    {
        if (theme?.Theme != "Custom" || string.IsNullOrEmpty(theme.ThemeActivePresetName))
            return;
        string active = theme.ThemeActivePresetName;
        try
        {
            Apply(active, theme);
        }
        catch
        {
            theme.ThemeActivePresetName = "";
            try
            {
                RestoreLegacy(theme);
            }
            catch
            {
            }
        }
    }
}
