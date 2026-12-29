using System;
using System.Collections.Generic;
using System.Linq;
using System.Runtime.CompilerServices;
using System.Text.RegularExpressions;
using UndertaleModLib;
using UndertaleModLib.Compiler;
using UndertaleModLib.Models;

namespace UndertaleModTool;

internal static class FeatherDialogueFaces
{
    private sealed class CacheState
    {
        internal DialogueFaceProjectCache Cache;
        internal string Path;
        internal int? SpriteCount;
        internal (UndertaleCode Code, long Revision)[] Versions;
    }

    private static readonly ConditionalWeakTable<UndertaleData, CacheState> caches = new();
    private static readonly string[] cache_codes =
    {
        "gml_GlobalScript_scr_speaker", "gml_Script_scr_speaker", "gml_Object_obj_face_Draw_0",
        "gml_Object_obj_time_Create_0", "gml_Object_obj_time_Other_10", "gml_Object_obj_initializer2_Create_0",
        "gml_Object_obj_pinkspeaker_Create_0", "gml_Object_obj_pinkspeaker_ext_Create_0", "gml_Object_obj_maddiespeaker_Create_0"
    };

    private static bool find_sprite(UndertaleData data, string name, out object sprite)
    {
        sprite = data?.Sprites?.FirstOrDefault(x => x?.Name?.Content == name);
        return sprite != null;
    }

    private static int find_matching_brace(string source, int open) => GmlLexicalText.FindMatchingDelimiter(source, open, '{', '}');

    private static string decompile(UndertaleData data, UndertaleCode code)
    {
        try
        {
            var global = new UndertaleModLib.Decompiler.GlobalDecompileContext(data);
            return new Underanalyzer.Decompiler.DecompileContext(global, code, data.ToolInfo.DecompilerSettings).DecompileToString();
        }
        catch
        {
            return null;
        }
    }

    internal sealed class DialogueExpressionChoice
    {
        public int Expression;
        public char Code;
        public string SpeakerLabel;
        public UndertaleSprite Sprite;
        public int Frame;
        public UndertaleSprite SecondarySprite;
        public int SecondaryFrame;
        public UndertaleSprite TertiarySprite;
        public int TertiaryFrame;
        public bool Ambiguous;
    }

    internal enum DialogueTruth
    {
        False,
        True,
        Unknown
    }

    internal sealed class DialogueFaceFrame
    {
        public UndertaleSprite Sprite;
        public int Frame;
    }

    internal sealed class DialogueFaceProjectCache
    {
        public UndertaleData Data;
        public int Chapter;
        public string FaceDrawSource;
        public readonly Dictionary<string, int> SpeakerFaces = new(StringComparer.OrdinalIgnoreCase);
        public readonly Dictionary<string, List<DialogueFaceFrame>> SpecialFrames = new(StringComparer.OrdinalIgnoreCase);
        public readonly Dictionary<string, (UndertaleSprite Sprite, int Frame, bool Ambiguous)> NormalFaceCache = new(StringComparer.Ordinal);
    }

    internal sealed class DialogueFaceSourceState
    {
        public string Speaker;
        public string SpecialMode;
        public bool SpecialModeKnown;
    }
    internal static bool find_face_for_state(DialogueFaceProjectCache project, DialogueFaceSourceState state, int expression,
        out UndertaleSprite sprite, out int frame, out UndertaleSprite secondarySprite, out int secondaryFrame, out UndertaleSprite tertiarySprite, out int tertiaryFrame,
        out bool ambiguous, out string speakerLabel, out double previewScale)
    {
        sprite = null;
        frame = 0;
        secondarySprite = null;
        secondaryFrame = 0;
        tertiarySprite = null;
        tertiaryFrame = 0;
        ambiguous = false;
        speakerLabel = state?.Speaker;
        previewScale = 1.0;
        if (project == null || state == null)
            return false;

        string special = state.SpecialMode;
        if (!string.Equals(state.Speaker, "pink", StringComparison.OrdinalIgnoreCase))
            special = null;
        if (!state.SpecialModeKnown && special == null && string.Equals(state.Speaker, "pink", StringComparison.OrdinalIgnoreCase))
            special = "pink";

        if (!string.IsNullOrEmpty(special))
        {
            if (!find_special_face(project, special, expression, out sprite, out frame))
                return false;
            speakerLabel = special switch
            {
                "pink_ext" => "Pink (extended)",
                "maddie" => "Maddie",
                _ => "Pink"
            };
            previewScale = 2.0;
            return true;
        }

        if (string.IsNullOrWhiteSpace(state.Speaker) || !get_speaker_face(project, state.Speaker, out int faceId))
            return false;
        if (faceId == 1 && project.Chapter == 1)
            return find_susie_face_pair(project, expression, out sprite, out frame, out secondarySprite, out secondaryFrame);
        if (faceId == 2 && project.Chapter == 1)
        {
            ambiguous = true;
            return find_ch1_ralsei_faces(project, expression, out sprite, out frame, out secondarySprite, out secondaryFrame, out tertiarySprite, out tertiaryFrame);
        }
        if (faceId == 2 && project.Chapter == 5)
            return find_face_pair(project, expression, "spr_face_r_nohat", "spr_face_r_dark",
                out sprite, out frame, out secondarySprite, out secondaryFrame);
        if (faceId == 12 && find_sprite(project.Data, "spr_face_berdly", out object berdly) &&
            berdly is UndertaleSprite)
            return find_face_pair(project, expression, "spr_face_berdly", "spr_face_berdly_dark",
                out sprite, out frame, out secondarySprite, out secondaryFrame);
        if (faceId == 10)
            return find_asgore_face_pair(project, expression, out sprite, out frame, out secondarySprite, out secondaryFrame);
        return find_normal_face(project, faceId, expression, out sprite, out frame, out ambiguous);
    }

    internal static char DialogueExpressionCode(int expression)
    {
        if (expression >= 0 && expression <= 9)
            return (char)('0' + expression);
        if (expression >= 10 && expression <= 35)
            return (char)('A' + expression - 10);
        return (char)('a' + expression - 36);
    }

    internal static bool IsDialogueExpressionFrameValid(UndertaleSprite sprite, int frame)
    {
        try
        {
            return sprite?.Textures != null && frame >= 0 && frame < sprite.Textures.Count && sprite.Textures[frame]?.Texture != null;
        }
        catch
        {
            return false;
        }
    }

    internal static bool get_face_preview(UndertaleSprite sprite, int frame, out int previewFrame)
{
    previewFrame = 0;

    if (sprite?.Textures == null || sprite.Textures.Count == 0)
        return false;

    int count = sprite.Textures.Count;
    int requested = Math.Max(0, frame);

    if (IsDialogueExpressionFrameValid(sprite, requested))
    {
        previewFrame = requested;
        return true;
    }

    int wrapped = requested % count;

    if (IsDialogueExpressionFrameValid(sprite, wrapped))
    {
        previewFrame = wrapped;
        return true;
    }

    for (int i = 0; i < count; i++)
    {
        if (!IsDialogueExpressionFrameValid(sprite, i))
            continue;

        previewFrame = i;
        return true;
    }

    return false;
}

    internal static bool HasDialogueExpressionPreview(DialogueExpressionChoice choice)
    {
        if (choice == null || !get_face_preview(choice.Sprite, choice.Frame, out _))
            return false;
        return (choice.SecondarySprite == null || get_face_preview(choice.SecondarySprite, choice.SecondaryFrame, out _)) && (choice.TertiarySprite == null || get_face_preview(choice.TertiarySprite, choice.TertiaryFrame, out _));
    }

    internal static List<DialogueExpressionChoice> make_face_choices(DialogueFaceProjectCache project, DialogueFaceSourceState state)
    {
        var result = new List<DialogueExpressionChoice>();
        if (project == null || state == null)
            return result;

        string special = state.SpecialMode;
        if (!string.Equals(state.Speaker, "pink", StringComparison.OrdinalIgnoreCase))
            special = null;
        if (!state.SpecialModeKnown && special == null && string.Equals(state.Speaker, "pink", StringComparison.OrdinalIgnoreCase))
            special = "pink";

        int maxExpression = 61;
        if (!string.IsNullOrEmpty(special) && project.SpecialFrames.TryGetValue(special, out var specialFrames))
            maxExpression = Math.Min(61, Math.Max(-1, specialFrames.Count - 1));

        for (int expression = 0; expression <= maxExpression; expression++)
        {
            if (!find_face_for_state(project, state, expression, out UndertaleSprite sprite, out int frame,
                out UndertaleSprite secondarySprite, out int secondaryFrame, out UndertaleSprite tertiarySprite, out int tertiaryFrame, out bool ambiguous, out string speakerLabel, out _))
                continue;

            var choice = new DialogueExpressionChoice
            {
                Expression = expression,
                Code = DialogueExpressionCode(expression),
                SpeakerLabel = speakerLabel,
                Sprite = sprite,
                Frame = frame,
                SecondarySprite = secondarySprite,
                SecondaryFrame = secondaryFrame,
                TertiarySprite = tertiarySprite,
                TertiaryFrame = tertiaryFrame,
                Ambiguous = ambiguous
            };
            if (HasDialogueExpressionPreview(choice))
                result.Add(choice);
        }
        return result;
    }

    internal static bool get_face_escape_at(string source, int offset, out int tokenStart, out int tokenLength, out int expression, out int stringEnd)
    {
        tokenStart = -1;
        tokenLength = 0;
        expression = -1;
        stringEnd = -1;
        if (string.IsNullOrEmpty(source))
            return false;

        int clamped = Math.Max(0, Math.Min(offset, source.Length - 1));
        int searchStart = Math.Max(0, clamped - 8);
        int searchEnd = Math.Min(source.Length, clamped + 8);
        string local = source.Substring(searchStart, searchEnd - searchStart);
        foreach (Match match in Regex.Matches(local, @"\\+E([0-9A-Za-z])"))
        {
            int start = searchStart + match.Index;
            int end = start + match.Length;
            if (clamped < start || clamped >= end)
                continue;
            if (!get_gml_string_at(source, start, out _, out stringEnd))
                continue;
            char code = match.Groups[1].Value[0];
            expression = code >= '0' && code <= '9' ? code - '0' :
                         code >= 'A' && code <= 'Z' ? 10 + code - 'A' :
                         36 + code - 'a';
            tokenStart = start;
            tokenLength = match.Length;
            return expression >= 0 && expression <= 61;
        }
        return false;
    }

    internal static bool get_gml_string_at(string source, int offset, out int stringStart, out int stringEnd)
    {
        stringStart = -1;
        stringEnd = -1;
        char quote = '\0';
        bool escaped = false;
        bool lineComment = false;
        bool blockComment = false;
        int open = -1;
        for (int i = 0; i < source.Length; i++)
        {
            char c = source[i];
            char next = i + 1 < source.Length ? source[i + 1] : '\0';
            if (lineComment)
            {
                if (c == '\n')
                    lineComment = false;
                continue;
            }
            if (blockComment)
            {
                if (c == '*' && next == '/')
                {
                    blockComment = false;
                    i++;
                }
                continue;
            }
            if (quote != '\0')
            {
                if (i == offset)
                {
                    stringStart = open;
                    int j = i;
                    bool forwardEscaped = false;
                    for (; j < source.Length; j++)
                    {
                        char q = source[j];
                        if (forwardEscaped)
                        {
                            forwardEscaped = false;
                            continue;
                        }
                        if (q == '\\')
                        {
                            forwardEscaped = true;
                            continue;
                        }
                        if (q == quote)
                        {
                            stringEnd = j;
                            return true;
                        }
                    }
                    stringEnd = source.Length;
                    return true;
                }
                if (escaped)
                    escaped = false;
                else if (c == '\\')
                    escaped = true;
                else if (c == quote)
                {
                    quote = '\0';
                    open = -1;
                }
                continue;
            }
            if (c == '/' && next == '/')
            {
                lineComment = true;
                i++;
                continue;
            }
            if (c == '/' && next == '*')
            {
                blockComment = true;
                i++;
                continue;
            }
            if (c == '"' || c == '\'')
            {
                quote = c;
                open = i;
                escaped = false;
            }
            if (i > offset && quote == '\0')
                break;
        }
        return false;
    }

    internal static DialogueFaceSourceState AnalyzeDialogueFaceSourceState(string source, string clean, int scanStart, int endOffset)
    {
        var state = new DialogueFaceSourceState();
        if (string.IsNullOrEmpty(source) || string.IsNullOrEmpty(clean) || endOffset <= scanStart)
            return state;
        int length = Math.Min(endOffset, source.Length) - scanStart;
        if (length <= 0)
            return state;
        string segment = clean.Substring(scanStart, Math.Min(length, clean.Length - scanStart));
        foreach (Match match in DialogueFaceSourceCommand.Matches(segment))
        {
            int open = scanStart + match.Index + match.Length - 1;
            int close = NativeIdentifierScope.find_matching_paren(clean, open);
            if (close < 0 || close > endOffset)
                continue;
            ApplyDialogueFaceSourceCommand(state, match.Groups[1].Value,
                NativeIdentifierScope.split_top_level_arguments(source.Substring(open + 1, close - open - 1)));
        }
        return state;
    }

    internal static readonly Regex DialogueFaceSourceCommand = new(
        @"\b(scr_speaker|c_speaker|scr_anyface_next|c_facenext|c_pinkspeaker|c_pinkspeaker_msg|c_pinkmsg|c_pinkmeg|c_maddiespeaker|c_maddiemsg)\s*\(",
        RegexOptions.IgnoreCase | RegexOptions.Compiled);

    internal static void ApplyDialogueFaceSourceCommand(DialogueFaceSourceState state, string name, List<string> args)
    {
        if (name.Equals("scr_speaker", StringComparison.OrdinalIgnoreCase) || name.Equals("c_speaker", StringComparison.OrdinalIgnoreCase) ||
            name.Equals("scr_anyface_next", StringComparison.OrdinalIgnoreCase) || name.Equals("c_facenext", StringComparison.OrdinalIgnoreCase))
        {
            state.Speaker = args.Count > 0 ? parse_dlg_string(args[0]) : null;
            if (!string.Equals(state.Speaker, "pink", StringComparison.OrdinalIgnoreCase))
            {
                state.SpecialMode = null;
                state.SpecialModeKnown = false;
            }
            return;
        }
        if (name.Equals("c_pinkspeaker", StringComparison.OrdinalIgnoreCase) ||
            name.Equals("c_pinkspeaker_msg", StringComparison.OrdinalIgnoreCase) ||
            name.Equals("c_pinkmsg", StringComparison.OrdinalIgnoreCase) ||
            name.Equals("c_pinkmeg", StringComparison.OrdinalIgnoreCase))
        {
            state.SpecialModeKnown = true;
            if (args.Count > 0 && int.TryParse(args[0].Trim(), out int mode))
                state.SpecialMode = mode == 1 ? "pink" : mode == 2 ? "pink_ext" : null;
            else
                state.SpecialMode = null;
            return;
        }
        if (name.Equals("c_maddiespeaker", StringComparison.OrdinalIgnoreCase) ||
            name.Equals("c_maddiemsg", StringComparison.OrdinalIgnoreCase))
        {
            state.SpecialModeKnown = true;
            state.SpecialMode = args.Count > 0 && int.TryParse(args[0].Trim(), out int mode) && mode == 1 ? "maddie" : null;
        }
    }

    internal static void apply_next_face_cmd(string source, string clean, int stringEnd, int scanEnd, DialogueFaceSourceState state)
    {
        if (state == null || string.IsNullOrEmpty(source) || string.IsNullOrEmpty(clean) || stringEnd < 0)
            return;
        int start = Math.Min(source.Length, stringEnd + 1);
        int end = Math.Min(source.Length, Math.Min(scanEnd, start + 700));
        if (end <= start)
            return;
        string segment = clean.Substring(start, Math.Min(end - start, clean.Length - start));
        var regex = new Regex(@"\b(c_pinkspeaker_msg|c_pinkmsg|c_pinkmeg|c_maddiemsg|c_msgset|c_msgnext|msgset|msgnext|c_speaker|scr_speaker)\s*\(", RegexOptions.IgnoreCase);
        foreach (Match match in regex.Matches(segment))
        {
            string name = match.Groups[1].Value;
            if (name.Equals("c_msgset", StringComparison.OrdinalIgnoreCase) || name.Equals("c_msgnext", StringComparison.OrdinalIgnoreCase) ||
                name.Equals("msgset", StringComparison.OrdinalIgnoreCase) || name.Equals("msgnext", StringComparison.OrdinalIgnoreCase) ||
                name.Equals("c_speaker", StringComparison.OrdinalIgnoreCase) || name.Equals("scr_speaker", StringComparison.OrdinalIgnoreCase))
                return;
            int absolute = start + match.Index;
            int open = clean.IndexOf('(', absolute + name.Length);
            if (open < 0 || open >= end)
                return;
            int close = NativeIdentifierScope.find_matching_paren(clean, open);
            if (close < 0 || close > end)
                return;
            var args = NativeIdentifierScope.split_top_level_arguments(source.Substring(open + 1, close - open - 1));
            if (name.Equals("c_maddiemsg", StringComparison.OrdinalIgnoreCase))
            {
                state.SpecialModeKnown = true;
                state.SpecialMode = args.Count > 0 && int.TryParse(args[0].Trim(), out int maddieMode) && maddieMode == 1 ? "maddie" : null;
                return;
            }
            state.SpecialModeKnown = true;
            if (args.Count > 0 && int.TryParse(args[0].Trim(), out int pinkMode))
                state.SpecialMode = pinkMode == 1 ? "pink" : pinkMode == 2 ? "pink_ext" : null;
            else
                state.SpecialMode = null;
            return;
        }
    }

    internal static string parse_dlg_string(string argument)
    {
        if (string.IsNullOrWhiteSpace(argument))
            return null;
        string value = argument.Trim();
        if (value.Length < 2 || (value[0] != '"' && value[0] != '\'') || value[value.Length - 1] != value[0])
            return null;
        value = value.Substring(1, value.Length - 2);
        return value.Replace("\\\"", "\"").Replace("\\'", "'").Replace("\\\\", "\\");
    }

    internal static DialogueFaceProjectCache GetDialogueFaceProjectCache(UndertaleData data, string path)
    {
        if (data == null)
            return null;
        var versions = cache_codes.Select(name => data.Code?.FirstOrDefault(x => x?.Name?.Content == name))
            .Select(code => (Code: code, Revision: code?.content_revision ?? 0)).ToArray();
        var previous = caches.GetValue(data, _ => new CacheState());
        if (previous.Cache != null && previous.Path == path && previous.SpriteCount == data.Sprites?.Count && versions.SequenceEqual(previous.Versions))
            return previous.Cache;

        var cache = new DialogueFaceProjectCache { Data = data };
        string speakerSource = decompile_dlg_code(data, "gml_GlobalScript_scr_speaker", "gml_Script_scr_speaker");
        ParseDialogueSpeakerFaces(speakerSource, cache.SpeakerFaces);
        cache.FaceDrawSource = decompile_dlg_code(data, "gml_Object_obj_face_Draw_0");
        cache.Chapter = InferDialogueChapter(data, path);
        foreach (var pair in new[]
        {
            (Mode: "pink", Code: "gml_Object_obj_pinkspeaker_Create_0"),
            (Mode: "pink_ext", Code: "gml_Object_obj_pinkspeaker_ext_Create_0"),
            (Mode: "maddie", Code: "gml_Object_obj_maddiespeaker_Create_0")
        })
        {
            string createSource = decompile_dlg_code(data, pair.Code);
            var frames = ParseDialogueSpecialFrames(data, createSource);
            if (frames.Count > 0)
                cache.SpecialFrames[pair.Mode] = frames;
        }

        previous.Cache = cache;
        previous.Path = path;
        previous.SpriteCount = data.Sprites?.Count;
        previous.Versions = versions;
        return cache;
    }

    internal static string decompile_dlg_code(UndertaleData data, params string[] names)
    {
        foreach (string name in names)
        {
            var code = data.Code?.FirstOrDefault(x => x?.Name?.Content == name);
            if (code == null)
                continue;
            string source = decompile(data, code);
            if (!string.IsNullOrWhiteSpace(source))
                return source;
        }
        return null;
    }

    internal static int DetectGameMakerExporterChapter(UndertaleData data)
    {
        if (data == null)
            return -1;
        if (!GameMakerVersionCompatibility.is_deltarune(data))
            return 0;
        int chapter = InferDialogueChapter(data, null, allowPathFallback: false);
        if (chapter >= 1 && chapter <= 7)
            return chapter;

        var chapters = new HashSet<int>();
        if (data.Code != null)
            foreach (UndertaleCode entry in data.Code)
            {
                if (entry?.ParentEntry != null || entry?.Instructions == null ||
                    !entry.Instructions.Any(instruction => instruction?.Kind == UndertaleInstruction.Opcode.Pop &&
                        instruction.ValueVariable?.Name?.Content == "chapter"))
                    continue;
                string source = decompile(data, entry);
                if (string.IsNullOrWhiteSpace(source))
                    continue;
                foreach (Match match in Regex.Matches(GmlLexicalText.MaskCommentsAndStrings(source, true), @"\bglobal\.chapter\s*=\s*\(?\s*([1-7])\s*\)?\s*;"))
                    chapters.Add(int.Parse(match.Groups[1].Value));
                if (chapters.Count > 1)
                    return -1;
            }
        return chapters.Count == 1 ? chapters.Single() : -1;
    }

    internal static int InferDialogueChapter(UndertaleData data, string openedPath, bool allowPathFallback = true)
    {
        foreach (string name in new[] { "gml_Object_obj_time_Create_0", "gml_Object_obj_time_Other_10", "gml_Object_obj_initializer2_Create_0"})
        {
            string source = decompile_dlg_code(data, name);
            if (string.IsNullOrWhiteSpace(source))
                continue;
            Match match = Regex.Match(source, @"\bglobal\.chapter\s*=\s*(\d+)\s*;");
            if (match.Success && int.TryParse(match.Groups[1].Value, out int chapter))
                return chapter;
        }
        if (!allowPathFallback)
            return 0;
        if (!string.IsNullOrWhiteSpace(openedPath))
        {
            Match pathMatch = Regex.Match(openedPath, @"chapter\s*([1-7])", RegexOptions.IgnoreCase);
            if (pathMatch.Success && int.TryParse(pathMatch.Groups[1].Value, out int pathChapter))
                return pathChapter;
        }
        return 0;
    }

    internal static void ParseDialogueSpeakerFaces(string source, Dictionary<string, int> destination)
    {
        if (string.IsNullOrWhiteSpace(source) || destination == null)
            return;
        var ifRegex = new Regex(@"\bif\s*\((?<condition>[^\r\n]*)\)");
        var speakerRegex = new Regex("_speaker\\s*==\\s*[\\\"'](?<name>[^\\\"']+)[\\\"']", RegexOptions.IgnoreCase);
        foreach (Match match in ifRegex.Matches(source))
        {
            string condition = match.Groups["condition"].Value;
            if (condition.IndexOf("_speaker", StringComparison.OrdinalIgnoreCase) < 0)
                continue;
            int open = source.IndexOf('{', match.Index + match.Length);
            if (open < 0)
                continue;
            int close = find_matching_brace(source, open);
            if (close < 0)
                continue;
            string body = source.Substring(open + 1, close - open - 1);
            Match fc = Regex.Match(body, @"\bglobal\.fc\s*=\s*(\d+)\s*;");
            if (!fc.Success || !int.TryParse(fc.Groups[1].Value, out int faceId))
                continue;
            foreach (Match speaker in speakerRegex.Matches(condition))
                destination[speaker.Groups["name"].Value] = faceId;
        }
    }

    internal static List<DialogueFaceFrame> ParseDialogueSpecialFrames(UndertaleData data, string source)
    {
        var result = new List<DialogueFaceFrame>();
        if (string.IsNullOrWhiteSpace(source))
            return result;
        Match assignment = Regex.Match(source, @"\bsprites\s*=\s*\[(?<body>.*?)\]\s*;", RegexOptions.Singleline);
        if (!assignment.Success)
            return result;
        foreach (Match entry in Regex.Matches(assignment.Groups["body"].Value, @"\[\s*(?<sprite>spr_[A-Za-z0-9_]+|\d+)\s*,\s*(?<frame>-?\d+)"))
        {
            UndertaleSprite sprite = null;
            string spriteToken = entry.Groups["sprite"].Value;
            if (int.TryParse(spriteToken, out int spriteId))
                sprite = GetDialogueSpriteByAssetId(data, spriteId);
            else if (find_sprite(data, spriteToken, out object resource))
                sprite = resource as UndertaleSprite;
            if (!int.TryParse(entry.Groups["frame"].Value, out int frame))
                continue;
            result.Add(new DialogueFaceFrame { Sprite = sprite, Frame = Math.Max(0, frame) });
        }
        return result;
    }

    internal static UndertaleSprite GetDialogueSpriteByAssetId(UndertaleData data, int id) =>
        data?.Sprites != null && id >= 0 && id < data.Sprites.Count ? data.Sprites[id] : null;

    internal static bool find_special_face(DialogueFaceProjectCache project, string mode, int expression, out UndertaleSprite sprite, out int frame)
    {
        sprite = null;
        frame = 0;
        if (project == null || string.IsNullOrEmpty(mode) || !project.SpecialFrames.TryGetValue(mode, out var frames) || frames.Count == 0)
            return false;
        int index = Math.Max(0, Math.Min(expression, frames.Count - 1));
        DialogueFaceFrame resolved = frames[index];
        sprite = resolved.Sprite;
        frame = resolved.Frame;
        return sprite != null;
    }

    internal static bool get_speaker_face(DialogueFaceProjectCache project, string speaker, out int faceId)
    {
        faceId = 0;
        if (project == null || string.IsNullOrWhiteSpace(speaker))
            return false;
        if (project.SpeakerFaces.TryGetValue(speaker, out faceId) && faceId > 0)
            return true;
        if (speaker.Equals("queen2", StringComparison.OrdinalIgnoreCase) && project.SpeakerFaces.TryGetValue("queen_2", out faceId))
            return faceId > 0;
        if (speaker.Equals("que2", StringComparison.OrdinalIgnoreCase) && project.SpeakerFaces.TryGetValue("que_2", out faceId))
            return faceId > 0;
        if (speaker.Length >= 3)
        {
            var candidates = project.SpeakerFaces.Where(x => x.Key.StartsWith(speaker, StringComparison.OrdinalIgnoreCase)).Select(x => x.Value).Distinct().ToList();
            if (candidates.Count == 1)
            {
                faceId = candidates[0];
                return faceId > 0;
            }
        }
        return false;
    }

    internal static bool find_normal_face(DialogueFaceProjectCache project, int faceId, int expression, out UndertaleSprite sprite, out int frame, out bool ambiguous)
    {
        sprite = null;
        frame = 0;
        ambiguous = false;
        if (project == null || string.IsNullOrWhiteSpace(project.FaceDrawSource) || faceId <= 0)
            return false;
        if (faceId == 10 && find_asgore_dz_face(project, expression, out sprite, out frame))
            return true;
        string key = faceId + ":" + expression + ":" + project.Chapter;
        if (project.NormalFaceCache.TryGetValue(key, out var cached))
        {
            sprite = cached.Sprite;
            frame = cached.Frame;
            ambiguous = cached.Ambiguous;
            return sprite != null;
        }

        string pattern = @"\bif\s*\(\s*global\.fc\s*==\s*" + faceId + @"\s*\)";
        Match match = Regex.Match(project.FaceDrawSource, pattern);
        if (!match.Success)
            return false;
        int open = project.FaceDrawSource.IndexOf('{', match.Index + match.Length);
        if (open < 0)
            return false;
        int close = find_matching_brace(project.FaceDrawSource, open);
        if (close < 0)
            return false;
        string body = project.FaceDrawSource.Substring(open + 1, close - open - 1);
        if (!EvaluateDialogueFaceBlock(body, expression, project.Chapter, out string spriteName, out frame, out ambiguous) ||
            string.IsNullOrWhiteSpace(spriteName) || !find_sprite(project.Data, spriteName, out object resource) || resource is not UndertaleSprite resolved)
            return false;
        sprite = resolved;
        project.NormalFaceCache[key] = (sprite, frame, ambiguous);
        return true;
    }

    internal static bool find_susie_face_pair(DialogueFaceProjectCache project, int expression, out UndertaleSprite sprite, out int frame, out UndertaleSprite secondarySprite, out int secondaryFrame)
    {
        sprite = null;
        frame = 0;
        secondarySprite = null;
        secondaryFrame = 0;
        if (project == null)
            return false;

        string classicName = expression switch
        {
            1 => "spr_face_s1",
            2 => "spr_face_s2",
            3 => "spr_face_s3",
            4 => "spr_face_s4",
            5 => "spr_face_s5",
            6 => "spr_face_s6",
            7 => "spr_face_s7",
            8 => "spr_face_s8",
            9 => "spr_face_s9",
            10 => "spr_face_sA",
            11 => "spr_face_sB",
            12 => "spr_face_sC",
            13 => "spr_face_sD",
            _ => "spr_face_s0"
        };
        if (!find_sprite(project.Data, classicName, out object classic) || classic is not UndertaleSprite classicSprite)
            return false;

        sprite = classicSprite;
        if (expression == 61)
        {
            if (find_sprite(project.Data, "spr_face_placeholder", out object placeholder) && placeholder is UndertaleSprite placeholderSprite)
                secondarySprite = placeholderSprite;
            return true;
        }

        if (find_sprite(project.Data, "spr_face_susie_alt", out object alternate) && alternate is UndertaleSprite alternateSprite)
        {
            secondarySprite = alternateSprite;
            secondaryFrame = Math.Max(0, expression);
        }
        return true;
    }


    internal static bool find_ch1_ralsei_faces(DialogueFaceProjectCache project, int expression, out UndertaleSprite sprite, out int frame, out UndertaleSprite secondarySprite, out int secondaryFrame, out UndertaleSprite tertiarySprite, out int tertiaryFrame)
    {
        sprite = null;
        secondarySprite = null;
        tertiarySprite = null;
        frame = secondaryFrame = tertiaryFrame = expression;
        foreach (string name in new[] { "spr_face_r_dark", "spr_face_r_hood", "spr_face_r_nohat" })
        {
            if (!find_sprite(project.Data, name, out object resource) || resource is not UndertaleSprite face || !IsDialogueExpressionFrameValid(face, expression))
                continue;
            if (sprite == null)
                sprite = face;
            else if (secondarySprite == null)
                secondarySprite = face;
            else
                tertiarySprite = face;
        }
        return sprite != null;
    }

    internal static bool find_face_pair(DialogueFaceProjectCache project, int expression, string normalName, string alternateName,
        out UndertaleSprite sprite, out int frame, out UndertaleSprite secondarySprite, out int secondaryFrame)
    {
        sprite = null;
        frame = 0;
        secondarySprite = null;
        secondaryFrame = 0;
        if (expression == 61)
        {
            if (find_sprite(project.Data, "spr_face_placeholder", out object placeholder) && placeholder is UndertaleSprite placeholderSprite)
            {
                sprite = placeholderSprite;
                return true;
            }
            return false;
        }
        if (!find_sprite(project.Data, normalName, out object normal) || normal is not UndertaleSprite normalSprite)
            return false;

        frame = Math.Max(0, expression);
        if (!IsDialogueExpressionFrameValid(normalSprite, frame))
            return false;

        sprite = normalSprite;
        if (find_sprite(project.Data, alternateName, out object dark) && dark is UndertaleSprite darkSprite &&
            IsDialogueExpressionFrameValid(darkSprite, frame))
        {
            secondarySprite = darkSprite;
            secondaryFrame = frame;
        }
        return true;
    }

    internal static bool find_asgore_face_pair(DialogueFaceProjectCache project, int expression, out UndertaleSprite sprite, out int frame, out UndertaleSprite secondarySprite, out int secondaryFrame)
    {
        sprite = null;
        frame = 0;
        secondarySprite = null;
        secondaryFrame = 0;
        if (project?.Data == null)
            return false;
        if (expression == 61)
        {
            if (find_sprite(project.Data, "spr_face_placeholder", out object placeholder) && placeholder is UndertaleSprite placeholderSprite)
            {
                sprite = placeholderSprite;
                return true;
            }
            return false;
        }
        if (expression >= 0 && expression <= 8)
        {
            string normalName = "spr_face_asgore" + expression;
            string darkName = normalName + "_crown";
            if (!find_sprite(project.Data, darkName, out object dark) || dark is not UndertaleSprite darkSprite ||
                !find_sprite(project.Data, normalName, out object normal) || normal is not UndertaleSprite normalSprite)
                return false;
            sprite = darkSprite;
            secondarySprite = normalSprite;
            return true;
        }
        sprite = GetDialogueSpriteByAssetId(project.Data, 2509);
        secondarySprite = GetDialogueSpriteByAssetId(project.Data, 5780);
        if (sprite == null || secondarySprite == null)
            return false;
        frame = Math.Max(0, expression);
        secondaryFrame = frame;
        return true;
    }

    internal static bool find_asgore_dz_face(DialogueFaceProjectCache project, int expression, out UndertaleSprite sprite, out int frame)
    {
        sprite = null;
        frame = 0;
        if (project?.Data == null)
            return false;
        if (expression == 61)
        {
            if (find_sprite(project.Data, "spr_face_placeholder", out object placeholder) && placeholder is UndertaleSprite placeholderSprite)
            {
                sprite = placeholderSprite;
                return true;
            }
            return false;
        }
        if (expression >= 0 && expression <= 8)
        {
            string name = "spr_face_asgore" + expression + "_crown";
            if (find_sprite(project.Data, name, out object crown) && crown is UndertaleSprite crownSprite)
            {
                sprite = crownSprite;
                return true;
            }
            return false;
        }
        Match matome = Regex.Match(project.FaceDrawSource, @"face\s*=\s*crown_mode\s*\?\s*(?<dark>\d+)\s*:\s*\d+\s*;");
        if (matome.Success && int.TryParse(matome.Groups["dark"].Value, out int darkSpriteId))
        {
            sprite = GetDialogueSpriteByAssetId(project.Data, darkSpriteId);
            frame = Math.Max(0, expression);
            return sprite != null;
        }
        return false;
    }

    internal static bool EvaluateDialogueFaceBlock(string body, int expression, int chapter, out string spriteName, out int frame, out bool ambiguous)
    {
        string resolvedSprite = null;
        int resolvedFrame = 0;
        bool varies = false;
        int imageIndex = expression;
        bool imageIndexKnown = false;
        string clean = GmlLexicalText.MaskCommentsAndStrings(body, true);
        int offset = 0;
        var controlPattern = new Regex(@"\G(if|with)\s*\(");
        var elsePattern = new Regex(@"\Gelse\b");

        void SkipWhitespace()
        {
            while (offset < clean.Length && char.IsWhiteSpace(clean[offset]))
                offset++;
        }

        bool ReadStatement(bool active, bool unknownPath, int depth)
        {
            SkipWhitespace();
            if (offset >= clean.Length || depth > 128)
            {
                offset = clean.Length;
                return false;
            }
            if (clean[offset] == '{')
            {
                offset++;
                SkipWhitespace();
                while (offset < clean.Length && clean[offset] != '}')
                {
                    if (ReadStatement(active, unknownPath, depth + 1))
                        return true;
                    SkipWhitespace();
                }
                if (offset < clean.Length)
                    offset++;
                return false;
            }

            Match control = controlPattern.Match(clean, offset);
            if (control.Success)
            {
                int open = offset + control.Length - 1;
                int close = NativeIdentifierScope.find_matching_paren(clean, open);
                if (close < 0)
                {
                    offset = clean.Length;
                    return false;
                }
                bool isIf = control.Groups[1].Value == "if";
                DialogueTruth truth = isIf ? EvaluateDialogueCondition(clean.Substring(open + 1, close - open - 1), expression, chapter) : DialogueTruth.False;
                offset = close + 1;
                bool branchUnknown = (unknownPath && truth != DialogueTruth.False) || (active && truth == DialogueTruth.Unknown);
                if (ReadStatement(active && truth == DialogueTruth.True, branchUnknown, depth + 1))
                    return true;
                SkipWhitespace();
                Match alternate = elsePattern.Match(clean, offset);
                if (isIf && alternate.Success)
                {
                    offset += alternate.Length;
                    if (active && truth == DialogueTruth.Unknown)
                        varies = true;
                    if (ReadStatement(active && truth != DialogueTruth.True, unknownPath && truth != DialogueTruth.True, depth + 1))
                        return true;
                }
                return false;
            }

            int start = offset;
            while (offset < clean.Length && clean[offset] != ';' && clean[offset] != '}')
            {
                char token = clean[offset];
                if (token == '(' || token == '[' || token == '{')
                {
                    int end = GmlLexicalText.FindMatchingDelimiter(clean, offset, token, token == '(' ? ')' : token == '[' ? ']' : '}');
                    if (end < 0)
                    {
                        offset = clean.Length;
                        return false;
                    }
                    offset = end + 1;
                }
                else
                    offset++;
            }
            if (offset < clean.Length && clean[offset] == ';')
                offset++;
            if (offset == start)
            {
                offset++;
                return false;
            }
            string line = clean.Substring(start, offset - start).Trim();
            Match face = Regex.Match(line, @"^face\s*=\s*(spr_[A-Za-z0-9_]+)\s*;");
            Match faceIndex = Regex.Match(line, @"^face_index\s*=\s*(global\.fe|-?\d+)\s*;");
            Match imgIndex = Regex.Match(line, @"^(?:var\s+)?imgindex\s*=\s*(global\.fe|-?\d+)\s*;");
            if (!active)
            {
                if (unknownPath && Regex.IsMatch(line, @"^(?:var\s+)?(?:face|face_index|imgindex)\s*="))
                    varies = true;
                return false;
            }
            if (face.Success)
            {
                resolvedSprite = face.Groups[1].Value;
                resolvedFrame = 0;
            }
            else if (faceIndex.Success)
            {
                resolvedFrame = Math.Max(0, faceIndex.Groups[1].Value == "global.fe" ? expression : int.Parse(faceIndex.Groups[1].Value));
            }
            else if (imgIndex.Success)
            {
                imageIndex = Math.Max(0, imgIndex.Groups[1].Value == "global.fe" ? expression : int.Parse(imgIndex.Groups[1].Value));
                imageIndexKnown = true;
            }
            else if (Regex.IsMatch(line, @"^draw_sprite(?:_ext)?\s*\(\s*face\s*,"))
            {
                if (line.Contains("imgindex", StringComparison.Ordinal) && imageIndexKnown)
                    resolvedFrame = imageIndex;
                return true;
            }
            return false;
        }

        while (offset < clean.Length)
        {
            if (ReadStatement(true, false, 0))
                break;
        }
        spriteName = resolvedSprite;
        frame = resolvedFrame;
        ambiguous = varies;
        return !string.IsNullOrWhiteSpace(spriteName);
    }

    internal static DialogueTruth EvaluateDialogueCondition(string condition, int expression, int chapter)
    {
        if (string.IsNullOrWhiteSpace(condition))
            return DialogueTruth.Unknown;
        condition = TrimDialogueParentheses(condition.Trim());
        var orParts = SplitDialogueBoolean(condition, "||");
        if (orParts.Count > 1)
        {
            bool unknown = false;
            foreach (string part in orParts)
            {
                DialogueTruth value = EvaluateDialogueCondition(part, expression, chapter);
                if (value == DialogueTruth.True)
                    return DialogueTruth.True;
                if (value == DialogueTruth.Unknown)
                    unknown = true;
            }
            return unknown ? DialogueTruth.Unknown : DialogueTruth.False;
        }
        var andParts = SplitDialogueBoolean(condition, "&&");
        if (andParts.Count > 1)
        {
            bool unknown = false;
            foreach (string part in andParts)
            {
                DialogueTruth value = EvaluateDialogueCondition(part, expression, chapter);
                if (value == DialogueTruth.False)
                    return DialogueTruth.False;
                if (value == DialogueTruth.Unknown)
                    unknown = true;
            }
            return unknown ? DialogueTruth.Unknown : DialogueTruth.True;
        }
        Match comparison = Regex.Match(condition, @"^global\.(fe|chapter)\s*(==|!=|>=|<=|>|<)\s*(-?\d+)$");
        if (!comparison.Success || !int.TryParse(comparison.Groups[3].Value, out int right))
            return DialogueTruth.Unknown;
        int left = comparison.Groups[1].Value == "fe" ? expression : chapter;
        bool result = comparison.Groups[2].Value switch
        {
            "==" => left == right,
            "!=" => left != right,
            ">=" => left >= right,
            "<=" => left <= right,
            ">" => left > right,
            "<" => left < right,
            _ => false
        };
        return result ? DialogueTruth.True : DialogueTruth.False;
    }

    internal static string TrimDialogueParentheses(string value)
    {
        while (value.Length >= 2 && value[0] == '(' && value[value.Length - 1] == ')')
        {
            int depth = 0;
            bool wraps = true;
            for (int i = 0; i < value.Length; i++)
            {
                if (value[i] == '(')
                    depth++;
                else if (value[i] == ')')
                    depth--;
                if (depth == 0 && i < value.Length - 1)
                {
                    wraps = false;
                    break;
                }
            }
            if (!wraps)
                break;
            value = value.Substring(1, value.Length - 2).Trim();
        }
        return value;
    }

    internal static List<string> SplitDialogueBoolean(string condition, string op)
    {
        var result = new List<string>();
        int start = 0;
        int depth = 0;
        char quote = '\0';
        bool escaped = false;
        for (int i = 0; i <= condition.Length - op.Length; i++)
        {
            char c = condition[i];
            if (quote != '\0')
            {
                if (escaped)
                    escaped = false;
                else if (c == '\\')
                    escaped = true;
                else if (c == quote)
                    quote = '\0';
                continue;
            }
            if (c == '"' || c == '\'')
            {
                quote = c;
                continue;
            }
            if (c == '(')
            {
                depth++;
                continue;
            }
            if (c == ')')
            {
                depth--;
                continue;
            }
            if (depth == 0 && string.CompareOrdinal(condition, i, op, 0, op.Length) == 0)
            {
                result.Add(condition.Substring(start, i - start));
                i += op.Length - 1;
                start = i + 1;
            }
        }
        if (start == 0)
            return new List<string> { condition };
        result.Add(condition.Substring(start));
        return result;
    }

}
