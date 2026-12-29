using System;
using System.Collections.Generic;
using System.Text.RegularExpressions;
using System.Windows.Media;

using UndertaleModLib.Compiler;

namespace UndertaleModTool;

internal static class HelpGmlExampleColors
{
    private static readonly HashSet<string> Resources = new(StringComparer.Ordinal)
    {
        "spr_kris_idle", "obj_heropink", "snd_jump", "snd_altroute"
    };
    private static readonly HashSet<string> Functions = new(StringComparer.Ordinal)
    {
        "instance_create", "instance_destroy", "scr_pinklarp", "i_ex", "snd_play",
        "array_length", "flag_get", "script_execute", "asset_get_index"
    };
    private static readonly HashSet<string> Builtins = new(StringComparer.Ordinal)
    {
        "sprite_index", "image_speed", "image_blend", "x", "y", "direction", "visible", "speed"
    };
    private static readonly HashSet<string> Constants = new(StringComparer.Ordinal)
    {
        "c_white", "noone", "TestState", "Idle", "Moving", "Attacking"
    };
    private static readonly HashSet<string> Keywords = new(StringComparer.Ordinal)
    {
        "if", "else", "var", "return", "function", "enum", "macro", "MAX_HEALTH"
    };

    internal static Dictionary<int, Brush> make(string source, string heading)
    {
        var settings = Settings.Instance;
        Brush Make(string hex, string fallback) => new SolidColorBrush(NativeTheme.color(hex, fallback));
        Brush resource = Make((NativeTheme.editor_color(Settings.Instance, "#FF8080", "#CC7A7A", "#8BE9FD")), CodeColorDefaults.Constant);
        Brush function = Make((NativeTheme.editor_color(Settings.Instance, "#FFB871", "#990000", "#50FA7B")), CodeColorDefaults.Keyword);
        Brush builtin = Make((NativeTheme.editor_color(Settings.Instance, "#58E35A", "#B20000", "#8BE9FD")), CodeColorDefaults.BuiltInVariable);
        Brush constant = Make(settings.ActiveCodeConstantColor, CodeColorDefaults.Constant);
        Brush literal = Make(settings.ActiveCodeNumberColor, CodeColorDefaults.Number);
        Brush keyword = Make(settings.ActiveCodeKeywordColor, CodeColorDefaults.Keyword);
        Brush local = Make(settings.ActiveCodeArgumentColor, CodeColorDefaults.Argument);
        Brush identifier = Make(settings.ActiveCodeIdentifierColor, CodeColorDefaults.Identifier);
        Brush globalVariable = Make((NativeTheme.editor_color(Settings.Instance, "#F97BF9", "#113C77", "#FFB86C")), CodeColorDefaults.GlobalVariable);
        var colors = new Dictionary<int, Brush>();
        string masked = GmlLexicalText.MaskCommentsAndStrings(source, true);
        int secondFunction = masked.IndexOf("function second", StringComparison.Ordinal);

        foreach (Match match in Regex.Matches(masked, @"\$[0-9A-Fa-f]+\b|\b\d+(?:\.\d+)?\b|\b[A-Za-z_][A-Za-z0-9_]*\b"))
        {
            string name = match.Value;
            int previous = match.Index - 1;
            while (previous >= 0 && char.IsWhiteSpace(masked[previous]))
                previous--;
            int next = match.Index + match.Length;
            while (next < masked.Length && char.IsWhiteSpace(masked[next]))
                next++;
            bool member = previous >= 0 && masked[previous] == '.';
            bool call = next < masked.Length && masked[next] == '(';
            bool global = member && Regex.IsMatch(masked.Substring(0, previous), @"\bglobal\s*$");
            Brush chosen;
            if (name[0] == '$' || char.IsDigit(name[0]) || name is "true" or "false" or "undefined")
                chosen = literal;
            else if (global)
                chosen = globalVariable;
            else if (name is "global" or "self" or "other")
                chosen = resource;
            else if (Keywords.Contains(name))
                chosen = keyword;
            else if (name == "caster_play")
                chosen = call ? function : resource;
            else if (Resources.Contains(name))
                chosen = resource;
            else if (Functions.Contains(name))
                chosen = function;
            else if (Constants.Contains(name))
                chosen = constant;
            else if (!member && Builtins.Contains(name))
                chosen = builtin;
            else if (!member && (name is "arg0" or "arg1"))
                chosen = heading == "Argument Aliases"
                    ? (name == "arg0" ? local : builtin)
                    : settings.code_arg_alias_style == "BuiltInVariable" ? builtin : local;
            else if (!member && (name == "_damage" ||
                name == "result" && heading == "Keyword Orange" ||
                name == "counter" && heading == "Local Variable Scope" && (secondFunction < 0 || match.Index < secondFunction) ||
                name == "hp" && heading == "Struct Members"))
                chosen = local;
            else
                chosen = identifier;
            for (int i = match.Index; i < match.Index + match.Length; i++)
                colors[i] = chosen;
        }

        Brush[] palette =
        [
            Make(settings.ActiveRainbowBracketColor1, CodeColorDefaults.Rainbow1),
            Make(settings.ActiveRainbowBracketColor2, CodeColorDefaults.Rainbow2),
            Make(settings.ActiveRainbowBracketColor3, CodeColorDefaults.Rainbow3),
            Make(settings.ActiveRainbowBracketColor4, CodeColorDefaults.Rainbow4)
        ];
        Brush curly = Make(settings.ActiveRainbowCurlyOnlyColor, CodeColorDefaults.CurlyOnly);
        bool demonstrate = heading == "Rainbow Delimiters" || heading == "My rainbow brackets lost their colors for a moment!";
        foreach (var symbol in GmlRainbow.color_map(source, settings.RainbowBrackets || demonstrate,
            !demonstrate && settings.RainbowBracketMode == "CurlyOnly", settings.RainbowTernaries || demonstrate))
            colors[symbol.Offset] = symbol.CurlyOnly ? curly : palette[symbol.Depth % palette.Length];
        return colors;
    }
}
