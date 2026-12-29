// Script by Jockeholm based off of a script by Kneesnap.
// Major help and edited by Samuel Roy

using System;
using System.IO;
using System.Threading.Tasks;
using System.Linq;
using System.Collections.Generic;
using System.Globalization;
using System.Reflection;
using System.Text.Json;
using UndertaleModLib.Util;
using UndertaleModLib.Models;

EnsureDataLoaded();
await MainWindow.PrepareNativeGmlImportAsync(Data);

string[] droppedFiles = NativeImporterScriptCache.get_dropped_files("ImportGML.csx");
string[] selectedFiles = droppedFiles == null ? null : DroppedGmlFile.find(droppedFiles, true);
string importFolder = selectedFiles is { Length: > 0 } ? Path.GetDirectoryName(selectedFiles[0]) :
    NativeImporterScriptCache.get_dropped_folder("ImportGML.csx") ?? PromptChooseDirectory();
if (importFolder is null)
    throw new ScriptCancelledException("The import folder was not set.");

string packageRoot = selectedFiles is null ? find_package_root(importFolder, "object") : null;
var packageRoots = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
var packageFiles = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
string[] dirFiles;
if (selectedFiles is not null)
    dirFiles = selectedFiles;
else
{
    if (packageRoot is not null)
        packageRoots.Add(Path.GetFullPath(packageRoot));
    else
    {
        foreach (string metadata in Directory.EnumerateFiles(importFolder, "metadata.json", SearchOption.AllDirectories))
        {
            string folder = find_package_root(Path.GetDirectoryName(metadata), "object");
            if (folder is not null)
                packageRoots.Add(Path.GetFullPath(folder));
        }
    }

    foreach (string folder in packageRoots)
    {
        string codeFolder = Path.Combine(folder, "Code");
        if (!Directory.Exists(codeFolder))
            codeFolder = folder;
        foreach (string file in Directory.EnumerateFiles(codeFolder, "*.gml", SearchOption.AllDirectories))
            packageFiles.Add(Path.GetFullPath(file));
    }

    var files = new HashSet<string>(packageFiles, StringComparer.OrdinalIgnoreCase);
    if (packageRoot is null)
    {
        foreach (string file in Directory.EnumerateFiles(importFolder, "*.gml", SearchOption.AllDirectories))
        {
            string fullPath = Path.GetFullPath(file);
            if (!packageRoots.Any(folder => fullPath.StartsWith(Path.TrimEndingDirectorySeparator(folder) + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase)))
                files.Add(fullPath);
        }
    }
    dirFiles = files.ToArray();
}
if (dirFiles.Length == 0 && packageRoots.Count == 0)
    throw new ScriptCancelledException("The selected folder doesn't contain any GML files" + (packageRoot is not null ? " in its Code folder." : "."));

var loadedData = Data;
var decompileContext = new UndertaleModLib.Decompiler.GlobalDecompileContext(loadedData);
var sourceIndex = new Mewsrc.SourceIndex(loadedData);
string current_source(UndertaleCode code)
{
    if (code is null) return string.Empty;
    if (code.ParentEntry is not null)
        throw new InvalidOperationException("Could not persist source text for " + code.Name.Content);
    string raw = new Underanalyzer.Decompiler.DecompileContext(decompileContext, code,
        loadedData.ToolInfo.DecompilerSettings).DecompileToString() ?? string.Empty;
    if (System.Text.Encoding.UTF8.GetByteCount(raw) > 4 * 1024 * 1024)
        throw new InvalidOperationException("GML resource is too large to export: " + code.Name.Content);
    string source = Mewsrc.ResolveDecompiled(code.Name.Content, raw, sourceIndex).Source;
    if (source is null) throw new InvalidOperationException("Preview unavailable");
    return source;
}
string compare_source(string before, string after)
{
    if (string.IsNullOrEmpty(before) && !string.IsNullOrEmpty(after))
    {
        string normalized = after.Replace("\r\n", "\n").Replace('\r', '\n');
        string[] lines = normalized.Split('\n');
        if (lines.Length > 0 && lines[lines.Length - 1].Length == 0)
            lines = lines.Take(lines.Length - 1).ToArray();
        return "--- Current GML\n+++ Import\n@@ -0,0 +1," + lines.Length + " @@\n" +
            string.Join("\n", lines.Select(line => "+" + line));
    }
    string result = SourceRestore.history_diff(before, after, string.Empty);
    string[] output = result.Replace("\r\n", "\n").Split('\n');
    output[0] = "--- Current GML";
    output[1] = "+++ Import";
    return string.Join("\n", output);
}
string count_lines(string text)
{
    if (string.IsNullOrEmpty(text))
        return "0 lines";
    int lines = 1;
    for (int i = 0; i < text.Length; i++)
    {
        if (text[i] == '\r')
        {
            lines++;
            if (i + 1 < text.Length && text[i + 1] == '\n')
                i++;
        }
        else if (text[i] == '\n')
        {
            lines++;
        }
    }
    return lines == 1 ? "1 line" : lines + " lines";
}
List<MewMewImportItem> review = new List<MewMewImportItem>();
foreach (string file in dirFiles.OrderBy(x => x, StringComparer.OrdinalIgnoreCase))
{
    string codeName = Path.GetFileNameWithoutExtension(file);
    UndertaleCode existing = Data.Code.ByName(codeName);
    bool exists = existing is not null;
    string incoming = File.ReadAllText(file);
    review.Add(new MewMewImportItem
    {
        Name = codeName,
        Kind = codeName.StartsWith("gml_Object_", StringComparison.OrdinalIgnoreCase) ? "Object event" : "GML",
        Action = exists ? "Replace" : "Create",
        Details = count_lines(incoming),
        Source = file,
        Key = file,
        IncomingText = incoming,
        Preview = () => compare_source(current_source(existing), incoming)
    });
}
foreach (string folder in packageRoots.OrderBy(x => x, StringComparer.OrdinalIgnoreCase))
{
    string metadataPath = Path.Combine(folder, "metadata.json");
    string objectName = new DirectoryInfo(folder).Name;
    string metadataSource = File.ReadAllText(metadataPath);
    try
    {
        using JsonDocument nameDoc = JsonDocument.Parse(metadataSource);
        if (nameDoc.RootElement.TryGetProperty("name", out JsonElement nameValue) && nameValue.ValueKind == JsonValueKind.String)
            objectName = nameValue.GetString() ?? objectName;
    }
    catch { }
    review.Add(new MewMewImportItem
    {
        Name = objectName,
        Kind = "Object metadata",
        Action = "Restore",
        Details = "Properties, parent and references",
        Source = metadataPath,
        Key = metadataPath,
        IncomingText = metadataSource,
        Preview = () => compare_metadata(objectName, metadataSource)
    });
}
int[] checkedIndices = GitCollaborationWindow.review_gml_import(importFolder,
    review.Select(item => item.Name).ToArray(), review.Select(item => item.Kind + ": " + item.Details).ToArray(),
    review.Select(item => item.Action).ToArray(), review.Select(item => item.Preview).ToArray());
if (checkedIndices is null || checkedIndices.Length == 0)
    throw new ScriptCancelledException("Import cancelled.");
List<MewMewImportItem> selection = checkedIndices.Select(i => review[i]).ToList();
var metadataItems = selection.Where(x => x.Kind == "Object metadata").ToArray();
var metadataNames = new Dictionary<string, MewMewImportItem>(StringComparer.Ordinal);
foreach (var item in metadataItems)
{
    using JsonDocument doc = JsonDocument.Parse(item.IncomingText);
    if (doc.RootElement.TryGetProperty("name", out JsonElement name) && name.ValueKind == JsonValueKind.String && !string.IsNullOrWhiteSpace(name.GetString()))
        metadataNames.Add(name.GetString(), item);
}
dirFiles = selection.Where(x => x.Kind != "Object metadata").Select(x => x.Key).ToArray();
if (!ReferenceEquals(Data, loadedData))
    throw new InvalidOperationException("The loaded WIN or Code Editor resource has changed.");

if (dirFiles.Length > 0)
{
    var sources = selection.Where(item => item.Kind != "Object metadata")
        .Select(item => (Name: item.Name, Source: item.IncomingText)).ToArray();
    if (MainWindow.reject_gml_import(Data, sources.Select(source => source.Source).ToArray()))
        return;

    bool doLink = dirFiles.All(file => packageFiles.Contains(Path.GetFullPath(file))) || ScriptQuestion("Do you want to automatically attempt to link imported code?");

    foreach (var source in sources)
    {
        UndertaleCode existing = Data.Code.ByName(source.Name);
        if (existing?.ParentEntry is not null)
            throw new InvalidOperationException("Could not persist source text for " + source.Name);
    }

    SetProgressBar(null, "Files", 0, sources.Length);
    StartProgressBarUpdater();
    try
    {
        await Task.Run(async () =>
        {
            UndertaleModLib.Compiler.CodeImportGroup importGroup = new(Data)
            {
                AutoCreateAssets = doLink,
                PreserveAuthoredSource = true,
                MainThreadAction = MainThreadAction
            };
            SetProgressBar(null, "Performing final import...", sources.Length, sources.Length);
            var result = importGroup.ImportReplacementsAtomically(sources);
            if (!result.Successful)
                throw new InvalidOperationException(result.PrintAllErrors(true));

            Task refreshTask = Task.CompletedTask;
            MainThreadAction(() =>
            {
                foreach (var source in sources)
                {
                    UndertaleCode code = Data.Code.ByName(source.Name);
                    if (code is null || code.ParentEntry is not null)
                        throw new InvalidOperationException("Could not persist source text for " + source.Name);
                    Project?.MarkAssetForExport(code);
                }
                string[] codeNames = sources.Select(source => source.Name).ToArray();
                refreshTask = MainWindow.refresh_code_editors_async(Data, codeNames, false);
            });
            await refreshTask;
        });
    }
    finally
    {
        await StopProgressBarUpdater();
        HideProgressBar();
    }
}

List<string> metadataWarnings = new();
if (metadataItems.Length > 0)
{
    if (!ReferenceEquals(Data, loadedData))
        throw new InvalidOperationException("The loaded WIN or Code Editor resource has changed.");
    MainThreadAction(() =>
    {
        foreach (string name in metadataNames.Keys)
        {
            if (Data.GameObjects.ByName(name) is null)
            {
                UndertaleGameObject obj = new() { Name = Data.Strings.MakeString(name) };
                Data.GameObjects.Add(obj);
            }
        }
        foreach (var item in metadataItems)
            apply_metadata(item.IncomingText, metadataWarnings);
    });
}

string done = "All files successfully imported.";
if (metadataItems.Length > 0)
    done += "\nObject metadata was restored from metadata.json.";
if (metadataWarnings.Count > 0)
    done += "\n\nMetadata warnings:\n- " + string.Join("\n- ", metadataWarnings);
ScriptMessage(done);

string find_package_root(string selected, string wantedType)
{
    string try_folder(string folder)
    {
        if (string.IsNullOrWhiteSpace(folder)) return null;
        string path = Path.Combine(folder, "metadata.json");
        if (!File.Exists(path)) return null;
        try
        {
            using JsonDocument doc = JsonDocument.Parse(File.ReadAllText(path));
            JsonElement root = doc.RootElement;
            if (!root.TryGetProperty("format", out JsonElement fmt) || fmt.GetString() != "MewMewModTool.AssetPackage") return null;
            if (!root.TryGetProperty("assetType", out JsonElement type) || !string.Equals(type.GetString(), wantedType, StringComparison.OrdinalIgnoreCase)) return null;
            return folder;
        }
        catch { return null; }
    }

    string direct = try_folder(selected);
    if (direct is not null) return direct;
    DirectoryInfo parent = Directory.GetParent(selected);
    if (parent is not null && string.Equals(Path.GetFileName(selected), "Code", StringComparison.OrdinalIgnoreCase))
        return try_folder(parent.FullName);
    return null;
}

string compare_metadata(string objectName, string incoming)
{
    using JsonDocument doc = JsonDocument.Parse(incoming);
    UndertaleGameObject obj = Data.GameObjects.ByName(objectName);
    var before = new Dictionary<string, object>();
    var after = new Dictionary<string, object>();
    JsonElement root = doc.RootElement;
    if (root.TryGetProperty("properties", out JsonElement props) && props.ValueKind == JsonValueKind.Object)
    {
        var oldProps = new Dictionary<string, object>();
        foreach (JsonProperty property in props.EnumerateObject())
        {
            PropertyInfo modelProperty = obj?.GetType().GetProperty(property.Name, BindingFlags.Public | BindingFlags.Instance);
            if (modelProperty?.CanRead == true && modelProperty.CanWrite)
            {
                object value = modelProperty.GetValue(obj);
                oldProps[property.Name] = value is Enum ? Convert.ToInt32(value) : value;
            }
        }
        if (obj is not null) before["properties"] = oldProps;
        after["properties"] = props;
    }
    if (root.TryGetProperty("references", out JsonElement refs) && refs.ValueKind == JsonValueKind.Object)
    {
        var oldRefs = new Dictionary<string, object>();
        var newRefs = new Dictionary<string, object>();
        foreach (string key in new[] { "Sprite", "ParentId", "TextureMaskId" })
        {
            if (!refs.TryGetProperty(key, out JsonElement value)) continue;
            oldRefs[key] = key == "Sprite" ? obj?.Sprite?.Name?.Content :
                key == "ParentId" ? obj?.ParentId?.Name?.Content : obj?.TextureMaskId?.Name?.Content;
            newRefs[key] = value;
        }
        if (obj is not null) before["references"] = oldRefs;
        after["references"] = newRefs;
    }
    if (root.TryGetProperty("physicsVertices", out JsonElement vertices) && vertices.ValueKind == JsonValueKind.Array)
    {
        if (obj is not null)
            before["physicsVertices"] = obj.PhysicsVertices.Select(vertex => new { vertex.X, vertex.Y }).ToArray();
        after["physicsVertices"] = vertices;
    }
    var options = new JsonSerializerOptions { WriteIndented = true };
    string diff = compare_source(obj is null ? string.Empty : JsonSerializer.Serialize(before, options), JsonSerializer.Serialize(after, options));
    return diff.Replace("--- Current GML\n", "--- Object metadata\n");
}

void apply_metadata(string source, List<string> warnings)
{
    using JsonDocument doc = JsonDocument.Parse(source);
    JsonElement root = doc.RootElement;
    string objectName = root.TryGetProperty("name", out JsonElement nameEl) ? nameEl.GetString() : null;
    if (string.IsNullOrWhiteSpace(objectName))
    {
        warnings.Add("metadata.json has no object name.");
        return;
    }

    UndertaleGameObject obj = Data.GameObjects.ByName(objectName);
    if (obj is null)
    {
        warnings.Add("Object '" + objectName + "' was not created/found, so its metadata could not be restored.");
        return;
    }

    if (root.TryGetProperty("properties", out JsonElement props) && props.ValueKind == JsonValueKind.Object)
    {
        foreach (JsonProperty prop in props.EnumerateObject())
        {
            if (!try_set_property(obj, prop.Name, prop.Value, out string error) && error is not null)
                warnings.Add(objectName + "." + prop.Name + ": " + error);
        }
    }

    if (root.TryGetProperty("references", out JsonElement refs) && refs.ValueKind == JsonValueKind.Object)
    {
        restore_reference(refs, "Sprite", name => Data.Sprites.ByName(name), value => obj.Sprite = (UndertaleSprite)value, warnings);
        restore_reference(refs, "ParentId", name => Data.GameObjects.ByName(name), value => obj.ParentId = (UndertaleGameObject)value, warnings);
        restore_reference(refs, "TextureMaskId", name => Data.Sprites.ByName(name), value => obj.TextureMaskId = (UndertaleSprite)value, warnings);
    }

    if (root.TryGetProperty("physicsVertices", out JsonElement vertices) && vertices.ValueKind == JsonValueKind.Array)
    {
        obj.PhysicsVertices.Clear();
        foreach (JsonElement vertex in vertices.EnumerateArray())
        {
            if (!vertex.TryGetProperty("X", out JsonElement xEl) || !vertex.TryGetProperty("Y", out JsonElement yEl)) continue;
            obj.PhysicsVertices.Add(new UndertaleGameObject.UndertalePhysicsVertex
            {
                X = (float)xEl.GetDouble(),
                Y = (float)yEl.GetDouble()
            });
        }
    }

    Project?.MarkAssetForExport(obj);
}

void restore_reference(JsonElement refs, string propertyName, Func<string, object> lookup, Action<object> assign, List<string> warnings)
{
    if (!refs.TryGetProperty(propertyName, out JsonElement el)) return;
    if (el.ValueKind == JsonValueKind.Null)
    {
        assign(null);
        return;
    }
    string name = el.GetString();
    if (string.IsNullOrWhiteSpace(name))
    {
        assign(null);
        return;
    }
    object found = lookup(name);
    if (found is null)
    {
        warnings.Add(propertyName + " references missing asset '" + name + "'. Existing value was left unchanged.");
        return;
    }
    assign(found);
}

bool try_set_property(object target, string propertyName, JsonElement value, out string error)
{
    error = null;
    try
    {
        PropertyInfo prop = target.GetType().GetProperty(propertyName, BindingFlags.Public | BindingFlags.Instance);
        if (prop is null || !prop.CanWrite)
        {
            error = "property is not writable in this UTMT version";
            return false;
        }
        Type type = Nullable.GetUnderlyingType(prop.PropertyType) ?? prop.PropertyType;
        object converted;
        if (value.ValueKind == JsonValueKind.Null)
            converted = null;
        else if (type.IsEnum)
            converted = Enum.ToObject(type, value.GetInt32());
        else if (type == typeof(bool)) converted = value.GetBoolean();
        else if (type == typeof(string)) converted = value.GetString();
        else if (type == typeof(float)) converted = (float)value.GetDouble();
        else if (type == typeof(double)) converted = value.GetDouble();
        else if (type == typeof(decimal)) converted = value.GetDecimal();
        else if (type == typeof(int)) converted = value.GetInt32();
        else if (type == typeof(uint)) converted = value.GetUInt32();
        else if (type == typeof(short)) converted = value.GetInt16();
        else if (type == typeof(ushort)) converted = value.GetUInt16();
        else if (type == typeof(byte)) converted = value.GetByte();
        else if (type == typeof(sbyte)) converted = (sbyte)value.GetInt32();
        else if (type == typeof(long)) converted = value.GetInt64();
        else if (type == typeof(ulong)) converted = value.GetUInt64();
        else converted = Convert.ChangeType(value.ToString(), type, CultureInfo.InvariantCulture);
        prop.SetValue(target, converted);
        return true;
    }
    catch (Exception ex)
    {
        error = ex.Message;
        return false;
    }
}


public sealed class MewMewImportItem
{
    public string Name;
    public string Kind;
    public string Action;
    public string Details;
    public string Source;
    public string Key;
    public string IncomingText;
    public Func<string> Preview;
}
