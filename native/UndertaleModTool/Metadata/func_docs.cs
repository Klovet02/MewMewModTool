using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Text.RegularExpressions;
using System.Xml.Linq;
using UndertaleModLib;

namespace UndertaleModTool;

internal static class FeatherFunctionDocs
{
    internal sealed class FeatherBuiltinDoc
    {
        public string Type;
        public string Description;
    }
    private static readonly Dictionary<string, FeatherBuiltinDoc> GameMakerBuiltinDocs = new(StringComparer.OrdinalIgnoreCase);
    private static bool GameMakerBuiltinDocsLoaded;
    private static string GameMakerBuiltinDocsSource;
    private static readonly Dictionary<string, FunctionArityInfo> FunctionArityCache = new(StringComparer.OrdinalIgnoreCase);
    private static bool FunctionMetadataLoaded;
    private static readonly Dictionary<string, string> GameMakerManualKeywordMap = new(StringComparer.OrdinalIgnoreCase);
    private static bool GameMakerManualKeywordMapLoaded;
    private const string GameMakerOnlineManualBase = "https://manual.gamemaker.io/monthly/en";

    internal static FeatherBuiltinDoc get(string name)
    {
        init_builtin_docs();
        return GameMakerBuiltinDocs.GetValueOrDefault(name);
    }

    private static void load_manual_keywords()
    {
        if (GameMakerManualKeywordMapLoaded)
            return;

        GameMakerManualKeywordMapLoaded = true;
        GameMakerManualKeywordMap.Clear();

        try
        {
            string path = find_manual_keywords();
            if (string.IsNullOrWhiteSpace(path) || !File.Exists(path))
                return;

            using JsonDocument document = JsonDocument.Parse(File.ReadAllText(path));
            if (document.RootElement.ValueKind != JsonValueKind.Object)
                return;

            foreach (JsonProperty property in document.RootElement.EnumerateObject())
            {
                if (property.Value.ValueKind != JsonValueKind.String)
                    continue;
                string keyword = property.Name?.Trim();
                string manualPath = property.Value.GetString()?.Trim();
                if (string.IsNullOrWhiteSpace(keyword) || string.IsNullOrWhiteSpace(manualPath))
                    continue;
                GameMakerManualKeywordMap[keyword] = manualPath.Replace('\\', '/').TrimStart('/');
            }

        }
        catch
        {
        }
    }

    private static string find_manual_keywords()
    {
        try
        {
            var candidates = new List<string>();
            var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

            void AddRoot(string root)
            {
                if (string.IsNullOrWhiteSpace(root))
                    return;
                try
                {
                    string full = Path.GetFullPath(root);
                    if (!seen.Add(full))
                        return;
                    candidates.Add(Path.Combine(full, "RoboHelp", "helpdocs_keywords.json"));
                }
                catch
                {
                }
            }

            AddRoot(Path.GetDirectoryName(Environment.ProcessPath) ?? AppContext.BaseDirectory);

            foreach (Environment.SpecialFolder folder in new[]
            {
                Environment.SpecialFolder.ProgramFiles,
                Environment.SpecialFolder.ProgramFilesX86,
                Environment.SpecialFolder.LocalApplicationData
            })
            {
                string basePath = Environment.GetFolderPath(folder);
                if (string.IsNullOrWhiteSpace(basePath) || !Directory.Exists(basePath))
                    continue;

                AddRoot(Path.Combine(basePath, "GameMaker"));
                AddRoot(Path.Combine(basePath, "GameMaker Studio 2"));

                try
                {
                    foreach (string directory in Directory.EnumerateDirectories(basePath, "GameMaker*", SearchOption.TopDirectoryOnly))
                        AddRoot(directory);
                }
                catch
                {
                }

                try
                {
                    string steamCommon = Path.Combine(basePath, "Steam", "steamapps", "common");
                    if (Directory.Exists(steamCommon))
                    {
                        foreach (string directory in Directory.EnumerateDirectories(steamCommon, "GameMaker*", SearchOption.TopDirectoryOnly))
                            AddRoot(directory);
                    }
                }
                catch
                {
                }
            }

            try
            {
                foreach (var process in System.Diagnostics.Process.GetProcessesByName("GameMaker"))
                {
                    using (process)
                    {
                        try
                        {
                            string executable = process.MainModule?.FileName;
                            if (!string.IsNullOrWhiteSpace(executable))
                                AddRoot(Path.GetDirectoryName(executable));
                        }
                        catch
                        {
                        }
                    }
                }
            }
            catch
            {
            }

            foreach (string candidate in candidates)
                if (File.Exists(candidate))
                    return candidate;
        }
        catch
        {
        }

        return null;
    }

    private static bool get_manual_url(UndertaleData data, string identifier, out string url)
    {
        url = null;
        if (data == null || string.IsNullOrWhiteSpace(identifier))
            return false;

        bool builtIn = data.BuiltinList?.LookupBuiltinFunction(identifier) != null ||
            data.BuiltinList?.LookupBuiltinVariable(identifier) != null;
        if (!builtIn)
            return false;

        load_manual_keywords();
        if (!GameMakerManualKeywordMap.TryGetValue(identifier, out string manualPath) || string.IsNullOrWhiteSpace(manualPath))
            return false;

        manualPath = manualPath.Replace('\\', '/').Trim();
        if (!manualPath.EndsWith(".htm", StringComparison.OrdinalIgnoreCase))
            manualPath += ".htm";
        url = GameMakerOnlineManualBase.TrimEnd('/') + "/" + manualPath.TrimStart('/');
        return true;
    }

    internal static bool open_manual(UndertaleData data, string identifier)
    {
        if (!get_manual_url(data, identifier, out string url))
            return false;

        try
        {
            System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo
            {
                FileName = url,
                UseShellExecute = true
            });
            return true;
        }
        catch
        {
            return false;
        }
    }

    internal static IEnumerable<string> function_names()
    {
        init_fn_meta();
        return FunctionArityCache.Keys;
    }

    internal static bool get_arity(string name, out int min, out int max)
    {
        init_fn_meta();
        min = max = -1;
        if (!FunctionArityCache.TryGetValue(name, out var info) || !info.IsValid)
            return false;
        min = info.Min;
        max = info.Max;
        return true;
    }

    private sealed class FunctionArityInfo
    {
        public int Min = int.MaxValue;
        public int Max = -1;
        public void Add(int arity)
        {
            if (arity < 0)
                return;
            Min = Math.Min(Min, arity);
            Max = Math.Max(Max, arity);
        }
        public bool IsValid => Max >= 0;
    }
    private static void init_builtin_docs()
    {
        if (GameMakerBuiltinDocsLoaded)
            return;
        GameMakerBuiltinDocsLoaded = true;
        GameMakerBuiltinDocs.Clear();
        seed_fallback_docs();

        try
        {
            string path = find_gml_spec();
            if (string.IsNullOrWhiteSpace(path) || !File.Exists(path))
                return;

            var xml = XDocument.Load(path, LoadOptions.None);
            int loaded = 0;
            foreach (var element in xml.Descendants())
            {
                string localName = element.Name.LocalName;
                bool looksFunction = localName.Equals("Function", StringComparison.OrdinalIgnoreCase) ||
                                     localName.Equals("Routine", StringComparison.OrdinalIgnoreCase);
                bool looksVariable = localName.Equals("Variable", StringComparison.OrdinalIgnoreCase) ||
                                     localName.EndsWith("Variable", StringComparison.OrdinalIgnoreCase);
                if (!looksFunction && !looksVariable)
                    continue;

                string name = get_xml_field(element, false, "Name", "Identifier");
                if (string.IsNullOrWhiteSpace(name))
                    continue;

                string description = get_xml_field(element, true, "Description", "Summary", "Documentation", "Doc", "Help");
                string type;
                if (looksFunction)
                {
                    type = get_xml_field(element, false, "ReturnType", "Returns", "Return", "ResultType");
                    if (string.IsNullOrWhiteSpace(type))
                    {
                        var returns = element.Descendants().FirstOrDefault(x =>
                            x.Name.LocalName.Equals("Returns", StringComparison.OrdinalIgnoreCase) ||
                            x.Name.LocalName.Equals("Return", StringComparison.OrdinalIgnoreCase));
                        if (returns != null)
                            type = get_xml_field(returns, false, "Type", "DataType", "Name");
                    }
                }
                else
                {
                    type = get_xml_field(element, false, "Type", "DataType", "ValueType");
                }

                type = clean_type(type);
                description = clean_doc_text(description);
                if (looksFunction)
                {
                    string parameterDocs = parameter_docs(element);
                    string returnDocs = return_docs(element);
                    description = join_sections(description, parameterDocs, returnDocs);
                }
                if (string.IsNullOrWhiteSpace(type) && string.IsNullOrWhiteSpace(description))
                    continue;

                if (!GameMakerBuiltinDocs.TryGetValue(name, out var existing))
                {
                    existing = new FeatherBuiltinDoc();
                    GameMakerBuiltinDocs[name] = existing;
                }
                if (!string.IsNullOrWhiteSpace(type))
                    existing.Type = type;
                if (!string.IsNullOrWhiteSpace(description))
                    existing.Description = description;
                loaded++;
            }
            if (loaded > 0)
                GameMakerBuiltinDocsSource = path;
        }
        catch
        {
        }
    }

    internal static string join_sections(params string[] sections)
    {
        return string.Join("\n", sections.Where(section => !string.IsNullOrWhiteSpace(section)).Select(section => section.Trim()));
    }

    private static string parameter_docs(XElement functionElement)
    {
        if (functionElement == null)
            return null;

        var lines = new List<string>();
        foreach (var parameter in functionElement.Descendants().Where(element =>
                     element.Name.LocalName.Equals("Parameter", StringComparison.OrdinalIgnoreCase) ||
                     element.Name.LocalName.Equals("Argument", StringComparison.OrdinalIgnoreCase) ||
                     element.Name.LocalName.Equals("Param", StringComparison.OrdinalIgnoreCase)))
        {
            string name = get_xml_field(parameter, false, "Name", "Identifier");
            if (string.IsNullOrWhiteSpace(name))
                continue;

            string type = clean_type(get_xml_field(parameter, false, "Type", "DataType", "ValueType"));
            string description = clean_doc_text(get_xml_field(parameter, true, "Description", "Summary", "Documentation", "Doc", "Help"));
            string line = name;
            if (!string.IsNullOrWhiteSpace(type))
                line += " : " + type;
            if (!string.IsNullOrWhiteSpace(description))
                line += " - " + description;
            lines.Add(line);
        }

        return lines.Count == 0 ? null : "Parameters:\n" + string.Join("\n", lines);
    }

    private static string return_docs(XElement functionElement)
    {
        if (functionElement == null)
            return null;

        var returns = functionElement.Descendants().FirstOrDefault(element =>
            element.Name.LocalName.Equals("Returns", StringComparison.OrdinalIgnoreCase) ||
            element.Name.LocalName.Equals("Return", StringComparison.OrdinalIgnoreCase));
        if (returns == null)
            return null;

        string description = clean_doc_text(get_xml_field(returns, true, "Description", "Summary", "Documentation", "Doc", "Help"));
        return string.IsNullOrWhiteSpace(description) ? null : "Returns: " + description;
    }

    internal static bool parse_project_jsdoc(string source, string clean, string identifier,
        out string returnType, out string description, out bool hasDeclaration)
    {
        returnType = null;
        description = null;
        hasDeclaration = false;
        if (string.IsNullOrWhiteSpace(source) || string.IsNullOrEmpty(clean) || string.IsNullOrWhiteSpace(identifier))
            return false;

        string escapedName = Regex.Escape(identifier);
        Match function = Regex.Match(clean, @"\bfunction\s+" + escapedName + @"\s*\(", RegexOptions.CultureInvariant);
        if (!function.Success)
            return false;
        hasDeclaration = true;

        string before = source.Substring(0, function.Index);
        Match blockComment = Regex.Match(before, @"/\*\*(?<body>(?:(?!\*/)[\s\S])*)\*/\s*$", RegexOptions.CultureInvariant);
        Match lineComments = Regex.Match(before, @"(?<body>(?:^[ \t]*///[^\r\n]*(?:\r?\n|\z))+)[ \t]*\z", RegexOptions.Multiline | RegexOptions.CultureInvariant);
        string jsDocBody = blockComment.Success ? blockComment.Groups["body"].Value :
                           lineComments.Success ? Regex.Replace(lineComments.Groups["body"].Value, @"^[ \t]*///[ ]?", "", RegexOptions.Multiline) :
                           null;
        if (string.IsNullOrWhiteSpace(jsDocBody))
            return false;

        var summaryLines = new List<string>();
        var parameterLines = new List<string>();
        string returnDescription = null;

        foreach (string rawLine in jsDocBody.Replace("\r\n", "\n").Replace('\r', '\n').Split('\n'))
        {
            string line = Regex.Replace(rawLine, @"^\s*\*?\s?", "").Trim();
            if (line.Length == 0)
                continue;

            Match parameter = Regex.Match(line, @"^@param(?:eter)?\s+(?:\{(?<type>[^}]+)\}\s*)?(?<name>[^\s]+)(?:\s+(?<description>.*))?$", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);
            if (parameter.Success)
            {
                string parameterName = parameter.Groups["name"].Value.Trim();
                string parameterType = clean_type(parameter.Groups["type"].Value.Trim());
                string parameterDescription = parameter.Groups["description"].Value.Trim();
                string parameterLine = parameterName;
                if (!string.IsNullOrWhiteSpace(parameterType))
                    parameterLine += " : " + parameterType;
                if (!string.IsNullOrWhiteSpace(parameterDescription))
                    parameterLine += " - " + parameterDescription;
                parameterLines.Add(parameterLine);
                continue;
            }

            Match returns = Regex.Match(line, @"^@returns?\s*(?:\{(?<type>[^}]+)\})?\s*(?<description>.*)$", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);
            if (returns.Success)
            {
                string parsedType = clean_type(returns.Groups["type"].Value.Trim());
                if (!string.IsNullOrWhiteSpace(parsedType))
                    returnType = parsedType;
                returnDescription = returns.Groups["description"].Value.Trim();
                continue;
            }

            Match summaryTag = Regex.Match(line, @"^@description(?:\s+(?<description>.*))?$", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);
            if (summaryTag.Success)
            {
                string summaryText = summaryTag.Groups["description"].Value.Trim();
                if (summaryText.Length > 0)
                    summaryLines.Add(summaryText);
                continue;
            }

            if (!line.StartsWith("@", StringComparison.Ordinal))
                summaryLines.Add(line);
        }

        string summary = summaryLines.Count == 0 ? null : string.Join(" ", summaryLines);
        string parameters = parameterLines.Count == 0 ? null : "Parameters:\n" + string.Join("\n", parameterLines);
        string returnsText = string.IsNullOrWhiteSpace(returnDescription) ? null : "Returns: " + returnDescription;
        description = join_sections(summary, parameters, returnsText);
        return !string.IsNullOrWhiteSpace(returnType) || !string.IsNullOrWhiteSpace(description);
    }

    private static string find_gml_spec()
    {
        try
        {
            string programData = Environment.GetFolderPath(Environment.SpecialFolder.CommonApplicationData);
            if (string.IsNullOrWhiteSpace(programData) || !Directory.Exists(programData))
                return null;

            var roots = new List<string>();
            string normal = Path.Combine(programData, "GameMakerStudio2", "Cache", "runtimes");
            if (Directory.Exists(normal))
                roots.Add(normal);
            foreach (string directory in Directory.EnumerateDirectories(programData, "GameMakerStudio2*", SearchOption.TopDirectoryOnly))
            {
                string runtimeRoot = Path.Combine(directory, "Cache", "runtimes");
                if (Directory.Exists(runtimeRoot) && !roots.Contains(runtimeRoot, StringComparer.OrdinalIgnoreCase))
                    roots.Add(runtimeRoot);
            }

            return roots.SelectMany(root =>
                    Directory.EnumerateFiles(root, "GmlSpec.xml", SearchOption.AllDirectories))
                .Select(path => new { Path = path, Time = File.GetLastWriteTimeUtc(path) })
                .OrderByDescending(x => x.Time)
                .Select(x => x.Path)
                .FirstOrDefault();
        }
        catch
        {
            return null;
        }
    }

    private static string get_xml_field(XElement element, bool descend, params string[] names)
    {
        if (element == null)
            return null;
        foreach (var attribute in element.Attributes())
            if (names.Any(name => attribute.Name.LocalName.Equals(name, StringComparison.OrdinalIgnoreCase)))
                return attribute.Value;

        var elements = descend ? element.Descendants() : element.Elements();
        foreach (var child in elements)
            if (names.Any(name => child.Name.LocalName.Equals(name, StringComparison.OrdinalIgnoreCase)))
            {
                string attrValue = child.Attribute("Value")?.Value ?? child.Attribute("value")?.Value;
                if (!string.IsNullOrWhiteSpace(attrValue))
                    return attrValue;
                if (!string.IsNullOrWhiteSpace(child.Value))
                    return child.Value;
            }
        return null;
    }

    private static string clean_doc_text(string text)
    {
        if (string.IsNullOrWhiteSpace(text))
            return null;
        return Regex.Replace(text, @"\s+", " ").Trim();
    }

    private static string clean_type(string type)
    {
        if (string.IsNullOrWhiteSpace(type))
            return null;
        type = Regex.Replace(type.Trim(), @"\s+", " ");
        return type.ToLowerInvariant() switch
        {
            "real" => "Real",
            "number" => "Real",
            "int" => "Real",
            "integer" => "Real",
            "bool" => "Bool",
            "boolean" => "Bool",
            "string" => "String",
            "array" => "Array",
            "struct" => "Struct",
            "method" => "Function",
            "function" => "Function",
            "undefined" => "Undefined",
            "void" => "Undefined",
            "colour" => "Constant.Colour",
            "color" => "Constant.Colour",
            _ => type
        };
    }

    internal static string fallback_variable_type(string name)
    {
        if (string.IsNullOrEmpty(name))
            return null;
        return name switch
        {
            "id" => "Id.Instance",
            "object_index" => "Asset.GMObject",
            "sprite_index" => "Asset.GMSprite",
            "mask_index" => "Asset.GMSprite",
            "room" => "Asset.GMRoom",
            "room_first" => "Asset.GMRoom",
            "room_last" => "Asset.GMRoom",
            "path_index" => "Asset.GMPath",
            "timeline_index" => "Asset.GMTimeline",
            "image_blend" => "Constant.Colour",
            "visible" => "Bool",
            "persistent" => "Bool",
            "timeline_running" => "Bool",
            "timeline_loop" => "Bool",
            "phy_bullet" => "Bool",
            "phy_fixed_rotation" => "Bool",
            "phy_active" => "Bool",
            "phy_dynamic" => "Bool",
            "phy_kinematic" => "Bool",
            "phy_sleeping" => "Bool",
            "argument" => "Array",
            _ when name.StartsWith("argument", StringComparison.Ordinal) && name.Length > 8 => "Any",
            _ => "Real"
        };
    }

    private static void set_fallback_doc(string name, string type, string description)
    {
        GameMakerBuiltinDocs[name] = new FeatherBuiltinDoc { Type = type, Description = description };
    }

    private static void seed_fallback_docs()
    {
        set_fallback_doc("x", "Real", "The instance's horizontal position in the current room, measured in pixels.");
        set_fallback_doc("y", "Real", "The instance's vertical position in the current room, measured in pixels.");
        set_fallback_doc("xprevious", "Real", "The instance's horizontal position from the previous step.");
        set_fallback_doc("yprevious", "Real", "The instance's vertical position from the previous step.");
        set_fallback_doc("xstart", "Real", "The horizontal position where the instance was created.");
        set_fallback_doc("ystart", "Real", "The vertical position where the instance was created.");
        set_fallback_doc("hspeed", "Real", "The instance's horizontal movement speed in pixels per step.");
        set_fallback_doc("vspeed", "Real", "The instance's vertical movement speed in pixels per step.");
        set_fallback_doc("speed", "Real", "The instance's movement speed in pixels per step.");
        set_fallback_doc("direction", "Real", "The direction of the instance's movement in degrees.");
        set_fallback_doc("id", "Id.Instance", "The unique instance ID of the instance running the current code.");
        set_fallback_doc("object_index", "Asset.GMObject", "The object asset that this instance was created from.");
        set_fallback_doc("sprite_index", "Asset.GMSprite", "The sprite asset currently assigned to this instance.");
        set_fallback_doc("mask_index", "Asset.GMSprite", "The sprite asset used as this instance's collision mask, or the instance sprite when unset.");
        set_fallback_doc("image_index", "Real", "The current sub-image (animation frame) of the instance sprite.");
        set_fallback_doc("image_number", "Real", "The number of sub-images in the instance's current sprite.");
        set_fallback_doc("image_speed", "Real", "The rate at which the instance advances through its sprite sub-images.");
        set_fallback_doc("image_xscale", "Real", "The horizontal scale applied to the instance sprite.");
        set_fallback_doc("image_yscale", "Real", "The vertical scale applied to the instance sprite.");
        set_fallback_doc("image_angle", "Real", "The rotation angle of the instance sprite in degrees.");
        set_fallback_doc("image_alpha", "Real", "The alpha applied when drawing the instance sprite, from 0 to 1.");
        set_fallback_doc("image_blend", "Constant.Colour", "The colour blended with the instance sprite when it is drawn.");
        set_fallback_doc("visible", "Bool", "Controls whether the instance's Draw events are run automatically.");
        set_fallback_doc("persistent", "Bool", "Controls whether the instance persists when changing rooms.");
        set_fallback_doc("depth", "Real", "Drawing depth. Lower values appear in front of higher values.");
        set_fallback_doc("room", "Asset.GMRoom", "The asset ID of the room that is currently running.");
        set_fallback_doc("instance_count", "Real", "The number of active instances currently in the room.");
        set_fallback_doc("current_time", "Real", "The number of milliseconds since the game started.");
        set_fallback_doc("delta_time", "Real", "The time elapsed since the previous step, measured in microseconds.");
        set_fallback_doc("fps", "Real", "The current game speed measured as frames per second.");
        set_fallback_doc("fps_real", "Real", "The measured number of frames actually drawn per second.");
        set_fallback_doc("mouse_x", "Real", "The mouse's horizontal position in room coordinates.");
        set_fallback_doc("mouse_y", "Real", "The mouse's vertical position in room coordinates.");

        set_fallback_doc("instance_exists", "Bool", "Returns whether a matching active object instance or a specific active instance exists in the current room.");
        set_fallback_doc("variable_instance_exists", "Bool", "Returns whether the specified instance has a variable with the given name.");
        set_fallback_doc("instance_create_layer", "Id.Instance", "Creates an instance of an object on a specified layer and returns the new instance ID.");
        set_fallback_doc("instance_create_depth", "Id.Instance", "Creates an instance of an object at a specified depth and returns the new instance ID.");
        set_fallback_doc("instance_destroy", "Undefined", "Destroys an instance, optionally running its Destroy and Clean Up events.");
        set_fallback_doc("irandom", "Real", "Returns a random integer from 0 up to the supplied maximum, inclusive.");
        set_fallback_doc("random", "Real", "Returns a random real value from 0 up to, but not including, the supplied maximum.");
        set_fallback_doc("choose", "Any", "Returns one randomly selected value from the supplied arguments.");
        set_fallback_doc("point_distance", "Real", "Returns the distance between two points.");
        set_fallback_doc("point_direction", "Real", "Returns the direction in degrees from one point to another.");
        set_fallback_doc("lengthdir_x", "Real", "Returns the horizontal component of a vector from a length and direction.");
        set_fallback_doc("lengthdir_y", "Real", "Returns the vertical component of a vector from a length and direction.");
        set_fallback_doc("keyboard_check", "Bool", "Returns whether the supplied keyboard key is currently held down.");
        set_fallback_doc("keyboard_check_pressed", "Bool", "Returns whether the supplied keyboard key was pressed this step.");
        set_fallback_doc("keyboard_check_released", "Bool", "Returns whether the supplied keyboard key was released this step.");
        set_fallback_doc("place_meeting", "Bool", "Checks whether moving the calling instance to a position would collide with an instance of the supplied object.");
        set_fallback_doc("draw_sprite", "Undefined", "Draws a sprite sub-image at the specified position.");
        set_fallback_doc("draw_sprite_ext", "Undefined", "Draws a sprite sub-image with explicit scale, rotation, colour blend and alpha.");
        set_fallback_doc("draw_self", "Undefined", "Draws the calling instance's sprite using its current sprite drawing variables.");
        set_fallback_doc("show_debug_message", "Undefined", "Writes a value to the compiler output or debug console.");
        set_fallback_doc("string", "String", "Converts a value to a string.");
        set_fallback_doc("array_length", "Real", "Returns the number of elements in an array.");
        set_fallback_doc("ds_list_create", "Id.DsList", "Creates a DS list and returns its ID.");
        set_fallback_doc("ds_map_create", "Id.DsMap", "Creates a DS map and returns its ID.");
    }

    private static void init_fn_meta()
    {
        if (FunctionMetadataLoaded)
            return;
        FunctionMetadataLoaded = true;
        try
        {
            string dir = Path.Combine(UndertaleModLib.Decompiler.GameSpecificResolver.BaseDirectory, "GameSpecificData", "Underanalyzer");
            if (!Directory.Exists(dir))
                return;
            foreach (string file in Directory.GetFiles(dir, "*.json"))
            {
                try
                {
                    using var doc = JsonDocument.Parse(File.ReadAllText(file));
                    scan_argument_metadata(doc.RootElement);
                }
                catch
                {
                }
            }
        }
        catch
        {
        }
    }

    private static void scan_argument_metadata(JsonElement element)
    {
        if (element.ValueKind == JsonValueKind.Object)
        {
            foreach (var property in element.EnumerateObject())
            {
                if (property.NameEquals("FunctionArguments") && property.Value.ValueKind == JsonValueKind.Object)
                {
                    foreach (var fn in property.Value.EnumerateObject())
                    {
                        string name = clean_fn_name(fn.Name);
                        if (!FunctionArityCache.TryGetValue(name, out var info))
                        {
                            info = new FunctionArityInfo();
                            FunctionArityCache[name] = info;
                        }
                        collect_arities(fn.Value, info);
                    }
                }
                scan_argument_metadata(property.Value);
            }
        }
        else if (element.ValueKind == JsonValueKind.Array)
        {
            foreach (var item in element.EnumerateArray())
                scan_argument_metadata(item);
        }
    }

    private static void collect_arities(JsonElement element, FunctionArityInfo info)
    {
        if (element.ValueKind == JsonValueKind.Array)
        {
            bool allArgumentEntries = true;
            foreach (var item in element.EnumerateArray())
            {
                if (item.ValueKind == JsonValueKind.Array)
                {
                    allArgumentEntries = false;
                    info.Add(item.GetArrayLength());
                }
            }
            if (allArgumentEntries)
                info.Add(element.GetArrayLength());
        }
        else if (element.ValueKind == JsonValueKind.Object)
        {
            if (element.TryGetProperty("Macros", out var macros) && macros.ValueKind == JsonValueKind.Array)
            {
                foreach (var macro in macros.EnumerateArray())
                    if (macro.ValueKind == JsonValueKind.Array)
                        info.Add(macro.GetArrayLength());
            }
        }
    }

    private static string clean_fn_name(string name)
    {
        const string prefix = "gml_Script_";
        return name.StartsWith(prefix, StringComparison.Ordinal) ? name.Substring(prefix.Length) : name;
    }
}
