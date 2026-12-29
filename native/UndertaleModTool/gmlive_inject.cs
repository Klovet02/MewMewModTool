using System;
using System.Collections.Generic;
using System.Linq;
using UndertaleModLib;
using UndertaleModLib.Compiler;
using UndertaleModLib.Decompiler;
using UndertaleModLib.Models;

namespace UndertaleModTool;

internal static class gmlive_inject
{
    private const string controller_name = "obj_mewlive";

    private static string gml_string(string value) =>
        "\"" + (value ?? string.Empty).Replace("\\", "\\\\").Replace("\"", "\\\"").Replace("\r", "").Replace("\n", "\\n") + "\"";

    internal static string[] all_eligible_targets(UndertaleData data)
    {
        if (data?.Code == null)
            return Array.Empty<string>();
        var list = new List<string>();
        var seen = new HashSet<string>(StringComparer.Ordinal);
        foreach (var code in data.Code)
        {
            if (code == null || code.ParentEntry != null)
                continue;
            string name = code.Name?.Content;
            if (string.IsNullOrEmpty(name))
                continue;
            if (name.StartsWith("gml_Object_" + controller_name + "_", StringComparison.Ordinal))
                continue;
            if ((name.StartsWith("gml_Object_", StringComparison.Ordinal) ||
                 name.StartsWith("gml_RoomCC_", StringComparison.Ordinal) ||
                 name.StartsWith("gml_Script_", StringComparison.Ordinal)) &&
                seen.Add(name))
            {
                list.Add(name);
            }
        }
        return list.ToArray();
    }

    internal static int inject(UndertaleData data, string yympsPath, string sessionId, string mailboxDir,
        IReadOnlyCollection<string> targets) =>
        inject(data, yympsPath, sessionId, mailboxDir, targets, out _, failSoft: false);

    internal static int inject(UndertaleData data, string yympsPath, string sessionId, string mailboxDir,
        IReadOnlyCollection<string> targets, out List<string> hookedNames, bool failSoft = false,
        Action<string, int, int> progress = null)
    {
        hookedNames = new List<string>();
        if (data == null || string.IsNullOrWhiteSpace(yympsPath) || targets == null || targets.Count == 0)
            return 0;

        var (gmliveSrc, apiSrc) = gmlive_installation.prepare_scripts(yympsPath, data);
        string dirLiteral = gml_string(mailboxDir.Replace('\\', '/'));
        string sessionLiteral = gml_string(sessionId);

        var liveCode = get_or_create_code(data, "gml_GlobalScript_GMLive", globalInit: true);
        var apiCode = get_or_create_code(data, "gml_GlobalScript_GMLiveAPI", globalInit: true);
        var helperCode = get_or_create_code(data, "gml_GlobalScript_mewlive_rt", globalInit: true);

        var controller = data.GameObjects.ByName(controller_name);
        if (controller == null)
        {
            controller = new UndertaleGameObject
            {
                Name = data.Strings.MakeString(controller_name),
                Persistent = true,
                Visible = false
            };
            data.GameObjects.Add(controller);
        }
        else
        {
            controller.Persistent = true;
            controller.Managed = true;
            controller.Visible = false;
        }

        var createCode = init_event(data, controller, EventType.Create, 0, "gml_Object_obj_mewlive_Create_0");
        var stepCode = init_event(data, controller, EventType.Step, 0, "gml_Object_obj_mewlive_Step_0");
        var cleanUpCode = init_event(data, controller, EventType.CleanUp, 0, "gml_Object_obj_mewlive_CleanUp_0");

        string helperSource =
            "function mewlive_write_status(_req, _msg, _file = \"status.txt\")\n" +
            "{\n" +
            "    if (!variable_global_exists(\"mewlive_dir\") || global.mewlive_dir == \"\") exit;\n" +
            "    var _path = global.mewlive_dir + \"/\" + string(_file);\n" +
            "    var _buf = buffer_create(128, buffer_grow, 1);\n" +
            "    buffer_write(_buf, buffer_text, global.mewlive_session + \"\\n\" + string(_req) + \"\\n\" + string(_msg));\n" +
            "    buffer_save(_buf, _path);\n" +
            "    buffer_delete(_buf);\n" +
            "}\n";

        string createSource =
            "if (instance_number(" + controller_name + ") > 1)\n" +
            "{\n" +
            "    instance_destroy();\n" +
            "    exit;\n" +
            "}\n" +
            "global.mewlive_dir = " + dirLiteral + ";\n" +
            "global.mewlive_session = " + sessionLiteral + ";\n" +
            "global.mewlive_snippets = {};\n" +
            "global.mewlive_disabled = {};\n" +
            "global.mewlive_last_req = \"\";\n" +
            "mewlive_poll = 0;\n" +
            // WHY THE FUCK ISN'T THIS WORKING
            "show_debug_message(\"Before Live init\");\n" +
            "live_init(1, undefined, \"\");\n" +
            "show_debug_message(\"After Live init\");\n" +
            "mewlive_write_status(\"init\", \"Ready!\");\n" +
            "show_debug_message(file_exists(global.mewlive_dir + \"/status.txt\"));\n";

        string stepSource =
            "if (!variable_global_exists(\"mewlive_dir\") || global.mewlive_dir == \"\") exit;\n" +
            "mewlive_poll++;\n" +
            "if (mewlive_poll < 2) exit;\n" +
            "mewlive_poll = 0;\n" +
            "var _rpath = global.mewlive_dir + \"/request.txt\";\n" +
            "if (!file_exists(_rpath)) exit;\n" +
            "var _buf = buffer_load(_rpath);\n" +
            "if (_buf < 0) exit;\n" +
            "var _raw = buffer_read(_buf, buffer_text);\n" +
            "buffer_delete(_buf);\n" +
            "file_delete(_rpath);\n" +
            "var _p1 = string_pos(\"\\n\", _raw);\n" +
            "if (_p1 <= 0) exit;\n" +
            "var _sess = string_copy(_raw, 1, _p1 - 1);\n" +
            "var _rest = string_delete(_raw, 1, _p1);\n" +
            "var _p2 = string_pos(\"\\n\", _rest);\n" +
            "if (_p2 <= 0) exit;\n" +
            "var _req = string_copy(_rest, 1, _p2 - 1);\n" +
            "_rest = string_delete(_rest, 1, _p2);\n" +
            "var _p3 = string_pos(\"\\n\", _rest);\n" +
            "if (_p3 <= 0) exit;\n" +
            "var _cname = string_copy(_rest, 1, _p3 - 1);\n" +
            "_rest = string_delete(_rest, 1, _p3);\n" +
            "var _p4 = string_pos(\"\\n\", _rest);\n" +
            "var _action = (_p4 > 0) ? string_copy(_rest, 1, _p4 - 1) : _rest;\n" +
            "var _src = (_p4 > 0) ? string_delete(_rest, 1, _p4) : \"\";\n" +
            "if (_sess != global.mewlive_session || _req == \"\" || _req == global.mewlive_last_req) exit;\n" +
            "global.mewlive_last_req = _req;\n" +
            "if (_action == \"revert\")\n" +
            "{\n" +
            "    if (variable_struct_exists(global.mewlive_snippets, _cname))\n" +
            "    {\n" +
            "        var _old = variable_struct_get(global.mewlive_snippets, _cname);\n" +
            "        if (_old != undefined) live_snippet_destroy(_old);\n" +
            "        variable_struct_remove(global.mewlive_snippets, _cname);\n" +
            "    }\n" +
            "    if (variable_struct_exists(global.mewlive_disabled, _cname))\n" +
            "        variable_struct_remove(global.mewlive_disabled, _cname);\n" +
            "    mewlive_write_status(_req, \"Reverted \" + _cname + \".\");\n" +
            "    exit;\n" +
            "}\n" +
            "var _snip = live_snippet_create(_src, _cname);\n" +
            "if (_snip == undefined)\n" +
            "{\n" +
            "    mewlive_write_status(_req, \"Error in \" + _cname + \": \" + string(global.live_result));\n" +
            "    exit;\n" +
            "}\n" +
            "if (variable_struct_exists(global.mewlive_snippets, _cname))\n" +
            "{\n" +
            "    var _prev = variable_struct_get(global.mewlive_snippets, _cname);\n" +
            "    if (_prev != undefined) live_snippet_destroy(_prev);\n" +
            "}\n" +
            "variable_struct_set(global.mewlive_snippets, _cname, _snip);\n" +
            "if (variable_struct_exists(global.mewlive_disabled, _cname))\n" +
            "    variable_struct_remove(global.mewlive_disabled, _cname);\n" +
            "mewlive_write_status(_req, \"Reloaded \" + _cname + \".\");\n";

        string cleanUpSource =
            "if (variable_global_exists(\"mewlive_snippets\"))\n" +
            "{\n" +
            "    var _keys = variable_struct_get_names(global.mewlive_snippets);\n" +
            "    for (var _i = 0; _i < array_length(_keys); _i++)\n" +
            "    {\n" +
            "        var _s = variable_struct_get(global.mewlive_snippets, _keys[_i]);\n" +
            "        if (_s != undefined) live_snippet_destroy(_s);\n" +
            "    }\n" +
            "}\n";

        var decompileContext = new GlobalDecompileContext(data);
        var sourceIndex = new Mewsrc.SourceIndex(data);
        var codeByName = new Dictionary<string, UndertaleCode>(StringComparer.Ordinal);
        foreach (var entry in data.Code)
        {
            if (entry != null && entry.ParentEntry == null && entry.Name?.Content is string entryName && !codeByName.ContainsKey(entryName))
                codeByName[entryName] = entry;
        }
        var wrappedTargets = new List<(UndertaleCode Code, string Name, string Source)>();
        int totalTargets = targets.Count;
        int prepared = 0;
        foreach (string targetName in targets)
        {
            prepared++;
            if (prepared == 1 || prepared == totalTargets || prepared % 16 == 0)
                progress?.Invoke("Preparing Live hooks...", prepared, totalTargets);
            if (!codeByName.TryGetValue(targetName, out var code))
                continue;
            string existing;
            try
            {
                string raw = new Underanalyzer.Decompiler.DecompileContext(
                    decompileContext, code, data.ToolInfo.DecompilerSettings).DecompileToString();
                existing = Mewsrc.ResolveDecompiled(targetName, raw, sourceIndex).Source;
            }
            catch
            {
                if (failSoft)
                    continue;
                throw;
            }
            string nameLiteral = gml_string(targetName);
            string wrapper =
                "if (variable_global_exists(\"mewlive_snippets\") && variable_struct_exists(global.mewlive_snippets, " + nameLiteral + ") && !variable_struct_exists(global.mewlive_disabled, " + nameLiteral + "))\n" +
                "{\n" +
                "    var _mmml_s = variable_struct_get(global.mewlive_snippets, " + nameLiteral + ");\n" +
                "    if (live_snippet_call(_mmml_s)) return global.live_result;\n" +
                "    variable_struct_set(global.mewlive_disabled, " + nameLiteral + ", true);\n" +
                "    mewlive_write_status(" + nameLiteral + ", \"Runtime error: \" + string(global.live_result), \"runtime.txt\");\n" +
                "}\n" +
                existing;
            wrappedTargets.Add((code, targetName, wrapper));
        }

        if (wrappedTargets.Count == 0)
            return 0;

        var liveGroup = new CompileGroup(data);
        liveGroup.QueueCodeReplace(liveCode, gmliveSrc, preserve_authored_source: false);
        liveGroup.QueueCodeReplace(apiCode, apiSrc, preserve_authored_source: false);
        liveGroup.QueueCodeReplace(helperCode, helperSource, preserve_authored_source: false);
        var liveResult = liveGroup.Compile();
        if (!liveResult.Successful)
            throw new InvalidOperationException(liveResult.PrintAllErrors(true));

        if (!failSoft)
        {
            var targetGroup = new CompileGroup(data);
            targetGroup.QueueCodeReplace(createCode, createSource, preserve_authored_source: false);
            targetGroup.QueueCodeReplace(stepCode, stepSource, preserve_authored_source: false);
            targetGroup.QueueCodeReplace(cleanUpCode, cleanUpSource, preserve_authored_source: false);
            foreach (var (code, _, wrapper) in wrappedTargets)
                targetGroup.QueueCodeReplace(code, wrapper, preserve_authored_source: false);
            var result = targetGroup.Compile();
            if (!result.Successful)
                throw new InvalidOperationException(result.PrintAllErrors(true));
            foreach (var (_, name, _) in wrappedTargets)
                hookedNames.Add(name);
        }
        else
        {
            var controllerGroup = new CompileGroup(data);
            controllerGroup.QueueCodeReplace(createCode, createSource, preserve_authored_source: false);
            controllerGroup.QueueCodeReplace(stepCode, stepSource, preserve_authored_source: false);
            controllerGroup.QueueCodeReplace(cleanUpCode, cleanUpSource, preserve_authored_source: false);
            var controllerResult = controllerGroup.Compile();
            if (!controllerResult.Successful)
                throw new InvalidOperationException(controllerResult.PrintAllErrors(true));

            const int chunkSize = 64;
            int compiledDone = 0;
            progress?.Invoke("Hooking code for Live...", 0, wrappedTargets.Count);
            for (int start = 0; start < wrappedTargets.Count; start += chunkSize)
            {
                int count = Math.Min(chunkSize, wrappedTargets.Count - start);
                var chunkGroup = new CompileGroup(data);
                for (int i = 0; i < count; i++)
                {
                    var (code, _, wrapper) = wrappedTargets[start + i];
                    chunkGroup.QueueCodeReplace(code, wrapper, preserve_authored_source: false);
                }
                if (chunkGroup.Compile().Successful)
                {
                    for (int i = 0; i < count; i++)
                        hookedNames.Add(wrappedTargets[start + i].Name);
                    compiledDone += count;
                    progress?.Invoke("Hooking code for Live...", compiledDone, wrappedTargets.Count);
                    continue;
                }
                for (int i = 0; i < count; i++)
                {
                    var (code, name, wrapper) = wrappedTargets[start + i];
                    try
                    {
                        var singleGroup = new CompileGroup(data);
                        singleGroup.QueueCodeReplace(code, wrapper, preserve_authored_source: false);
                        if (singleGroup.Compile().Successful)
                            hookedNames.Add(name);
                    }
                    catch
                    {
                    }
                    compiledDone++;
                    if (compiledDone == wrappedTargets.Count || compiledDone % 8 == 0)
                        progress?.Invoke("Hooking code for Live...", compiledDone, wrappedTargets.Count);
                }
            }
            if (hookedNames.Count == 0)
                return 0;
        }

        place_in_initial_room(data, controller);
        return hookedNames.Count;
    }

    private static UndertaleCode get_or_create_code(UndertaleData data, string name, bool globalInit)
    {
        var existing = data.Code.FirstOrDefault(c => c != null && c.ParentEntry == null &&
            string.Equals(c.Name?.Content, name, StringComparison.Ordinal));
        if (existing == null)
        {
            existing = UndertaleCode.CreateEmptyEntry(data, name);
            if (globalInit)
                data.GlobalInitScripts.Add(new UndertaleGlobalInit { Code = existing });
        }
        return existing;
    }

    private static UndertaleCode init_event(UndertaleData data, UndertaleGameObject obj,
        EventType type, uint subtype, string codeName)
    {
        var code = get_or_create_code(data, codeName, globalInit: false);
        var list = obj.Events[(int)type];
        var ev = list.FirstOrDefault(e => e.EventSubtype == subtype);
        if (ev == null)
        {
            ev = new UndertaleGameObject.Event { EventSubtype = subtype };
            ev.Actions.Add(new UndertaleGameObject.EventAction
            {
                CodeId = code,
                LibID = 1,
                ID = 603,
                Kind = 7,
                ExeType = 2,
                Who = -1
            });
            list.Add(ev);
        }
        else if (ev.Actions.Count == 0)
        {
            ev.Actions.Add(new UndertaleGameObject.EventAction
            {
                CodeId = code,
                LibID = 1,
                ID = 603,
                Kind = 7,
                ExeType = 2,
                Who = -1
            });
        }
        else
        {
            ev.Actions[0].CodeId = code;
        }
        return code;
    }

    private static void place_in_initial_room(UndertaleData data, UndertaleGameObject controller)
    {
        if (data.Rooms == null || data.Rooms.Count == 0)
            return;
        var room = data.Rooms[0];
        if (room.GameObjects.Any(inst => ReferenceEquals(inst.ObjectDefinition, controller)))
            return;
        uint nextId = data.GeneralInfo.LastObj + 1;
        data.GeneralInfo.LastObj = nextId;
        var instance = new UndertaleRoom.GameObject
        {
            X = 0,
            Y = 0,
            ObjectDefinition = controller,
            InstanceID = nextId
        };
        room.GameObjects.Add(instance);
        room.InstanceCreationOrderIDs?.InstanceIDs.Add(nextId);
        var layer = room.Layers?.FirstOrDefault(l => l.LayerType == UndertaleRoom.LayerType.Instances && l.InstancesData?.Instances != null);
        layer?.InstancesData.Instances.Add(instance);
    }
}
