using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Text.RegularExpressions;
using UndertaleModLib.Compiler;
using static UndertaleModTool.FeatherDialogueFaces;

namespace UndertaleModTool;

internal static class FeatherDialogueOverflow
{
    private static readonly Regex DialogueOverflowMessage = new(
        @"(?:\b(?:c_msgset|c_msgnext|msgset|msgnext|c_msg|c_msgadd|scr_msgset|scr_msgnext|scr_text|scr_settext)\s*\([^;()]*|\b(?:global\.)?(?:msg|nstring)\s*\[[^\]\r\n]*\]\s*=\s*)(?:stringset(?:loc|sub)?\s*\(\s*)?$",
        RegexOptions.Compiled | RegexOptions.IgnoreCase);
    private static readonly Regex DialogueOverflowExpression = new(@"\\+E[0-9A-Za-z]?",
        RegexOptions.Compiled);
    private static readonly Regex DialogueOverflowFace = new(
        @"\bglobal\.fc\s*=\s*(?<face>\d+)\s*;|\b(?:c_speaker|scr_speaker|scr_anyface_next|c_facenext)\s*\(",
        RegexOptions.Compiled | RegexOptions.IgnoreCase);
    private static readonly Regex DialogueOverflowJapanese = new(@"[\u3040-\u30ff\u3400-\u9fff]",
        RegexOptions.Compiled);
    internal sealed class DialogueOverflowResult
    {
        internal readonly List<(int Start, int End)> Spans = new();
        internal readonly List<(int Start, int End, DialogueOverflow.Meter Meter)> Meters = new();

        internal DialogueOverflow.Meter MeterAt(int offset)
        {
            int low = 0, high = Meters.Count;
            while (low < high)
            {
                int middle = low + (high - low) / 2;
                if (Meters[middle].End < offset)
                    low = middle + 1;
                else
                    high = middle;
            }
            return low < Meters.Count && Meters[low].Start <= offset ? Meters[low].Meter : null;
        }
    }

    private sealed class DialogueOverflowScope
    {
        private readonly DialogueOverflow.TyperCursor typer;
        private readonly DialogueOverflow.WriterIndex writers;
        private readonly List<(int Start, int Close, string Name, List<string> Args)> commands = new();
        private readonly DialogueFaceSourceState state = new();
        private Match nextFace;
        private bool? portrait;
        private int commandIndex;

        internal DialogueOverflowScope(string source, string clean, int start, int end, bool deviceFailure)
        {
            typer = new DialogueOverflow.TyperCursor(clean, start);
            if (deviceFailure)
                writers = new DialogueOverflow.WriterIndex(clean, start, end);
            nextFace = DialogueOverflowFace.Match(clean, start);
            for (Match match = DialogueFaceSourceCommand.Match(clean, start); match.Success && match.Index < end; match = match.NextMatch())
            {
                int open = match.Index + match.Length - 1;
                int close = NativeIdentifierScope.find_matching_paren(clean, open);
                if (close >= 0 && close <= end)
                    commands.Add((match.Index, close, match.Groups[1].Value,
                        NativeIdentifierScope.split_top_level_arguments(source.Substring(open + 1, close - open - 1))));
            }
        }

        internal int? TyperAt(int offset) => typer.At(offset);
        internal bool UsesStandaloneWriter(int offset) => writers?.IsStandalone(offset, typer.Path) == true;

        internal DialogueFaceSourceState SpeakerAt(int offset)
        {
            while (commandIndex < commands.Count && commands[commandIndex].Start < offset && commands[commandIndex].Close <= offset)
            {
                var command = commands[commandIndex++];
                ApplyDialogueFaceSourceCommand(state, command.Name, command.Args);
            }
            var snapshot = new DialogueFaceSourceState
            {
                Speaker = state.Speaker, SpecialMode = state.SpecialMode, SpecialModeKnown = state.SpecialModeKnown
            };
            for (int i = commandIndex; i < commands.Count && commands[i].Start < offset; i++)
            {
                var command = commands[i];
                if (command.Close <= offset)
                    ApplyDialogueFaceSourceCommand(snapshot, command.Name, command.Args);
            }
            return snapshot;
        }

        internal bool PortraitAt(int offset, bool fallback)
        {
            while (nextFace.Success && nextFace.Index + nextFace.Length <= offset)
            {
                if (nextFace.Groups["face"].Success)
                    portrait = nextFace.Groups["face"].Value != "0";
                nextFace = nextFace.NextMatch();
            }
            return portrait ?? fallback;
        }
    }

    internal static DialogueOverflowResult AnalyzeDialogueOverflow(string source, string codeName,
        DialogueFaceProjectCache project, CancellationToken cancellation)
    {
        var result = new DialogueOverflowResult();
        string clean = NativeIdentifierScope.strip_strings_and_comments(source);
        var ranges = NativeIdentifierScope.get_function_ranges(clean);
        bool battle = Regex.IsMatch(codeName, @"(?:_enemy(?:_|$)|obj_battlecontroller)", RegexOptions.IgnoreCase);
        bool platform = Regex.IsMatch(codeName, @"(?:obj_plat_|_platswap)", RegexOptions.IgnoreCase);
        bool deviceFailure = codeName.StartsWith("gml_Object_DEVICE_FAILURE_", StringComparison.Ordinal);
        var scopes = new Dictionary<(int Start, int End), DialogueOverflowScope>();
        var speakerPortraits = new Dictionary<string, bool>(StringComparer.OrdinalIgnoreCase);

        for (int i = 0; i < source.Length;)
        {
            if ((i & 255) == 0)
                cancellation.ThrowIfCancellationRequested();
            char c = source[i];
            if (c == '/' && i + 1 < source.Length && source[i + 1] == '/')
            {
                int end = source.IndexOf('\n', i + 2);
                i = end < 0 ? source.Length : end + 1;
                continue;
            }
            if (c == '/' && i + 1 < source.Length && source[i + 1] == '*')
            {
                int end = source.IndexOf("*/", i + 2, StringComparison.Ordinal);
                i = end < 0 ? source.Length : end + 2;
                continue;
            }
            if (c != '"' && c != '\'')
            {
                i++;
                continue;
            }
            int start = i++;
            while (i < source.Length && source[i] != c)
            {
                if (source[i] == '\\' && i + 1 < source.Length)
                    i++;
                i++;
            }
            int endString = i;
            if (i < source.Length)
                i++;
            string text = source.Substring(start + 1, endString - start - 1);
            bool highlight = text.Length >= 4 && (text.Length >= 23 || text.Count(ch => ch == '&' || ch == '\n') >= 3 ||
                text.Contains("\\n", StringComparison.Ordinal));
            int prefixStart = Math.Max(0, start - 512);
            string prefix = clean.Substring(prefixStart, start - prefixStart);
            bool message = DialogueOverflowMessage.IsMatch(prefix);
            bool expression = DialogueOverflowExpression.IsMatch(text);
            if (!message && !expression)
                continue;
            int scanStart = 0, scanEnd = source.Length;
            foreach (var range in ranges)
                if (start >= range.Start && start <= range.End)
                {
                    scanStart = range.Start;
                    scanEnd = range.End;
                    break;
                }

            cancellation.ThrowIfCancellationRequested();
            if (!scopes.TryGetValue((scanStart, scanEnd), out var scope))
                scopes.Add((scanStart, scanEnd), scope = new DialogueOverflowScope(source, clean, scanStart, scanEnd, deviceFailure));
            int? typer = scope.TyperAt(start);
            if (DialogueOverflow.IsExemptTyper(typer) ||
                (deviceFailure && message && scope.UsesStandaloneWriter(start)))
                continue;

            DialogueFaceSourceState state = scope.SpeakerAt(start);
            apply_next_face_cmd(source, clean, endString, scanEnd, state);
            bool pink = typer.HasValue ? typer == 97 :
                state.Speaker is "pink" or "pinksmall" or "maddiesmall" ||
                state.SpecialMode is "pink" or "pink_ext";
            bool portrait = pink || state.SpecialMode == "maddie";
            if (!portrait && !string.IsNullOrWhiteSpace(state.Speaker))
            {
                if (!speakerPortraits.TryGetValue(state.Speaker, out portrait))
                    speakerPortraits.Add(state.Speaker, portrait = get_speaker_face(project, state.Speaker, out _));
            }
            portrait = scope.PortraitAt(start, portrait);
            if (!message && !portrait && !pink)
                continue;
            bool japanese = DialogueOverflowJapanese.IsMatch(text);
            var meter = new DialogueOverflow.Meter();
            var spans = DialogueOverflow.Find(text, portrait: portrait, pink: pink,
                battle: battle, platform: platform, japanese: japanese, typer: typer, meter: meter);
            if (highlight)
                foreach (var span in spans)
                    result.Spans.Add((start + 1 + span.Start, start + 1 + span.End));
            result.Meters.Add((start, endString, meter));
        }
        return result;
    }
}
