using System;
using System.Text.RegularExpressions;
using ICSharpCode.AvalonEdit.Document;
using UndertaleModLib;
using UndertaleModLib.Compiler;
using static UndertaleModTool.FeatherSemanticNames;

namespace UndertaleModTool;

public partial class UndertaleCodeEditor
{
    private HoverInfo make_plot_hover(UndertaleData data, TextDocument document, int offset)
    {
        if (string.IsNullOrWhiteSpace(Settings.Instance.FeatherGameProfile) ||
            !get_plot_ctx(document, offset, out decimal value, out int start, out int end))
            return null;
        int chapter = PlotDescriptionMetadata.chapter(data, mainWindow.FilePath);
        if (chapter < 0 || !PlotDescriptionMetadata.Store.get(PlotDescriptionMetadata.profile_for(data), chapter, value, out string description))
            return null;
        string token = document.GetText(start, end - start);
        return new HoverInfo
        {
            Text = "global.plot " + token + "\n" + description,
            AccentHex = Settings.Instance.ActiveCodeNumberColor,
            AccentToken = token
        };
    }

    private static bool get_int_lit_at(ICSharpCode.AvalonEdit.Document.TextDocument document, int offset,
        out string token, out int start, out int end, out int value)
    {
        token = null;
        start = -1;
        end = -1;
        value = 0;
        if (document == null || document.TextLength == 0)
            return false;

        int index = Math.Max(0, Math.Min(offset, document.TextLength - 1));
        if (!char.IsDigit(document.GetCharAt(index)) && index > 0 && char.IsDigit(document.GetCharAt(index - 1)))
            index--;
        if (!char.IsDigit(document.GetCharAt(index)))
            return false;

        start = index;
        end = index + 1;
        while (start > 0 && char.IsDigit(document.GetCharAt(start - 1)))
            start--;
        while (end < document.TextLength && char.IsDigit(document.GetCharAt(end)))
            end++;

        if (start > 0)
        {
            char c = document.GetCharAt(start - 1);
            if (char.IsLetterOrDigit(c) || c == '_' || c == '.')
                return false;
        }
        if (end < document.TextLength)
        {
            char c = document.GetCharAt(end);
            if (char.IsLetterOrDigit(c) || c == '_' || c == '.')
                return false;
        }

        token = document.GetText(start, end - start);
        return int.TryParse(token, out value);
    }

    private static bool regex_group_matches_token(Group group, int absoluteBase, int tokenStart, int tokenEnd)
    {
        return group != null && group.Success &&
               absoluteBase + group.Index == tokenStart &&
               absoluteBase + group.Index + group.Length == tokenEnd;
    }

    private static bool get_arg_kind(string functionName, int argumentIndex, out GmlSemanticIdKind kind)
    {
        kind = GmlSemanticIdKind.Item;
        if (string.IsNullOrWhiteSpace(functionName))
            return false;
        string fn = functionName.Trim();

        if (argumentIndex == 0)
        {
            if (fn.Equals("scr_iteminfo", StringComparison.OrdinalIgnoreCase) ||
                fn.Equals("scr_itemuse", StringComparison.OrdinalIgnoreCase) ||
                fn.Equals("scr_itemuse_flowery", StringComparison.OrdinalIgnoreCase) ||
                fn.Equals("scr_itemcheck", StringComparison.OrdinalIgnoreCase) ||
                fn.Equals("scr_itemcheck_pocket", StringComparison.OrdinalIgnoreCase) ||
                fn.Equals("scr_itemcheck_inventory_and_pocket", StringComparison.OrdinalIgnoreCase) ||
                fn.Equals("scr_itemget", StringComparison.OrdinalIgnoreCase) ||
                fn.Equals("scr_itemremove", StringComparison.OrdinalIgnoreCase) ||
                fn.Equals("scr_itemdesc_single", StringComparison.OrdinalIgnoreCase) ||
                fn.Equals("scr_item_to_doki", StringComparison.OrdinalIgnoreCase) ||
                fn.Equals("scr_item_to_dokitext", StringComparison.OrdinalIgnoreCase))
            {
                kind = GmlSemanticIdKind.Item;
                return true;
            }

            if (fn.Equals("scr_litemcheck", StringComparison.OrdinalIgnoreCase) ||
                fn.Equals("scr_litemget", StringComparison.OrdinalIgnoreCase) ||
                fn.Equals("scr_litemremove", StringComparison.OrdinalIgnoreCase) ||
                fn.Equals("scr_litemdesc", StringComparison.OrdinalIgnoreCase) ||
                fn.Equals("scr_lweapon_can_equip", StringComparison.OrdinalIgnoreCase) ||
                fn.Equals("scr_equip_dw_weapon_by_lw_id", StringComparison.OrdinalIgnoreCase) ||
                fn.Equals("is_lw_item_weapon_type", StringComparison.OrdinalIgnoreCase) ||
                fn.Equals("get_weapon_by_lw_id", StringComparison.OrdinalIgnoreCase) ||
                fn.Equals("get_lw_weapon_strength", StringComparison.OrdinalIgnoreCase) ||
                fn.Equals("lw_dw_weapon", StringComparison.OrdinalIgnoreCase))
            {
                kind = GmlSemanticIdKind.LightItem;
                return true;
            }

            if (fn.Equals("scr_equip_lw_weapon_by_dw_id", StringComparison.OrdinalIgnoreCase) ||
                fn.Equals("get_weapon_by_dw_id", StringComparison.OrdinalIgnoreCase))
            {
                kind = GmlSemanticIdKind.Weapon;
                return true;
            }

            if (fn.Equals("scr_weaponinfo", StringComparison.OrdinalIgnoreCase) ||
                fn.Equals("scr_weaponcheck_inventory", StringComparison.OrdinalIgnoreCase) ||
                fn.Equals("scr_weaponget", StringComparison.OrdinalIgnoreCase) ||
                fn.Equals("scr_weaponremove", StringComparison.OrdinalIgnoreCase) ||
                fn.Equals("scr_weaponcheck_equipped_any", StringComparison.OrdinalIgnoreCase) ||
                fn.Equals("scr_weaponcheck_equipped_party", StringComparison.OrdinalIgnoreCase))
            {
                kind = GmlSemanticIdKind.Weapon;
                return true;
            }

            if (fn.Equals("scr_armorinfo", StringComparison.OrdinalIgnoreCase) ||
                fn.Equals("scr_armorcheck_inventory", StringComparison.OrdinalIgnoreCase) ||
                fn.Equals("scr_armorget", StringComparison.OrdinalIgnoreCase) ||
                fn.Equals("scr_armorremove", StringComparison.OrdinalIgnoreCase) ||
                fn.Equals("scr_armorcheck_equipped_any", StringComparison.OrdinalIgnoreCase) ||
                fn.Equals("scr_armorcheck_equipped_party", StringComparison.OrdinalIgnoreCase))
            {
                kind = GmlSemanticIdKind.Armor;
                return true;
            }

            if (fn.Equals("scr_keyiteminfo", StringComparison.OrdinalIgnoreCase) ||
                fn.Equals("scr_keyitemcheck", StringComparison.OrdinalIgnoreCase) ||
                fn.Equals("scr_keyitemget", StringComparison.OrdinalIgnoreCase) ||
                fn.Equals("scr_keyitemremove", StringComparison.OrdinalIgnoreCase) ||
                fn.Equals("scr_keyitemremove_all", StringComparison.OrdinalIgnoreCase))
            {
                kind = GmlSemanticIdKind.KeyItem;
                return true;
            }

            if (fn.Equals("scr_weaponcheck_equipped", StringComparison.OrdinalIgnoreCase) ||
                fn.Equals("scr_armorcheck_equipped", StringComparison.OrdinalIgnoreCase))
            {
                kind = GmlSemanticIdKind.Character;
                return true;
            }
        }

        if (argumentIndex == 1)
        {
            if (fn.Equals("scr_litemuseb", StringComparison.OrdinalIgnoreCase) ||
                fn.Equals("scr_litemshift", StringComparison.OrdinalIgnoreCase) ||
                fn.Equals("scr_lweaponeq", StringComparison.OrdinalIgnoreCase))
            {
                kind = GmlSemanticIdKind.LightItem;
                return true;
            }
            if (fn.Equals("lw_dw_weapon", StringComparison.OrdinalIgnoreCase))
            {
                kind = GmlSemanticIdKind.Weapon;
                return true;
            }
            if (fn.Equals("scr_weaponcheck_equipped", StringComparison.OrdinalIgnoreCase))
            {
                kind = GmlSemanticIdKind.Weapon;
                return true;
            }
            if (fn.Equals("scr_armorcheck_equipped", StringComparison.OrdinalIgnoreCase))
            {
                kind = GmlSemanticIdKind.Armor;
                return true;
            }
            if (fn.Equals("scr_itemshift", StringComparison.OrdinalIgnoreCase))
            {
                kind = GmlSemanticIdKind.Item;
                return true;
            }
            if (fn.Equals("scr_keyitemshift", StringComparison.OrdinalIgnoreCase))
            {
                kind = GmlSemanticIdKind.KeyItem;
                return true;
            }
        }

        return false;
    }

    private static bool make_item_hover(ICSharpCode.AvalonEdit.Document.TextDocument document, int offset,
        UndertaleData data, string codeName, out HoverInfo info)
    {
        info = null;
        if (!Settings.Instance.FeatherItemDescriptions ||
            !get_int_lit_at(document, offset, out string token, out int start, out int end, out int id) ||
            !NativeSearchMatches.is_code_span(document.Text, start, end - start))
            return false;

        ICSharpCode.AvalonEdit.Document.DocumentLine line;
        try
        {
            line = document.GetLineByOffset(start);
        }
        catch
        {
            return false;
        }
        string lineText = document.GetText(line.Offset, line.Length);
        int lineBase = line.Offset;

        foreach (Match match in Regex.Matches(lineText,
            @"(?<![A-Za-z0-9_])(?:global\.)?charweapon\s*\[\s*(\d+)\s*\](?:\s*(?:==|!=|=)\s*(\d+))?",
            RegexOptions.IgnoreCase))
        {
            if (!int.TryParse(match.Groups[1].Value, out int characterId))
                continue;

            int weaponId = 0;
            bool hasWeapon = match.Groups[2].Success && int.TryParse(match.Groups[2].Value, out weaponId);
            if (regex_group_matches_token(match.Groups[1], lineBase, start, end))
            {
                string text = FormatGmlSemanticId(data, GmlSemanticIdKind.Character, characterId);
                if (hasWeapon)
                    text += "\ncharweapon → " + FormatGmlSemanticId(data, GmlSemanticIdKind.Weapon, weaponId);
                info = new HoverInfo { Text = text, AccentHex = Settings.Instance.ActiveCodeNumberColor, AccentToken = token };
                return true;
            }
            if (hasWeapon && regex_group_matches_token(match.Groups[2], lineBase, start, end))
            {
                string text = FormatGmlSemanticId(data, GmlSemanticIdKind.Weapon, weaponId) +
                              "\nEquipped to " + FormatGmlSemanticId(data, GmlSemanticIdKind.Character, characterId);
                info = new HoverInfo { Text = text, AccentHex = Settings.Instance.ActiveCodeNumberColor, AccentToken = token };
                return true;
            }
        }

        foreach (Match match in Regex.Matches(lineText,
            @"(?<![A-Za-z0-9_])(?:global\.)?chararmor([12])\s*\[\s*(\d+)\s*\](?:\s*(?:==|!=|=)\s*(\d+))?",
            RegexOptions.IgnoreCase))
        {
            if (!int.TryParse(match.Groups[1].Value, out int armorSlot) ||
                !int.TryParse(match.Groups[2].Value, out int characterId))
                continue;

            int armorId = 0;
            bool hasArmor = match.Groups[3].Success && int.TryParse(match.Groups[3].Value, out armorId);
            if (regex_group_matches_token(match.Groups[2], lineBase, start, end))
            {
                string text = FormatGmlSemanticId(data, GmlSemanticIdKind.Character, characterId);
                if (hasArmor)
                    text += "\nchararmor" + armorSlot + " → " + FormatGmlSemanticId(data, GmlSemanticIdKind.Armor, armorId);
                info = new HoverInfo { Text = text, AccentHex = Settings.Instance.ActiveCodeNumberColor, AccentToken = token };
                return true;
            }
            if (hasArmor && regex_group_matches_token(match.Groups[3], lineBase, start, end))
            {
                string text = FormatGmlSemanticId(data, GmlSemanticIdKind.Armor, armorId) +
                              "\nEquipped to " + FormatGmlSemanticId(data, GmlSemanticIdKind.Character, characterId) +
                              ": armor slot " + armorSlot;
                info = new HoverInfo { Text = text, AccentHex = Settings.Instance.ActiveCodeNumberColor, AccentToken = token };
                return true;
            }
        }

        foreach (Match match in Regex.Matches(lineText,
            @"(?<![A-Za-z0-9_])(?:global\.)?charweapon\s*\[[^\]\r\n]+\]\s*(?:==|!=|=)\s*(\d+)",
            RegexOptions.IgnoreCase))
        {
            if (!regex_group_matches_token(match.Groups[1], lineBase, start, end))
                continue;
            info = new HoverInfo
            {
                Text = FormatGmlSemanticId(data, GmlSemanticIdKind.Weapon, id) +
                       "\ncharweapon equipment value. Character index = " +
                       Regex.Match(match.Value, @"\[([^\]]+)\]").Groups[1].Value.Trim(),
                AccentHex = Settings.Instance.ActiveCodeNumberColor,
                AccentToken = token
            };
            return true;
        }

        foreach (Match match in Regex.Matches(lineText,
            @"(?<![A-Za-z0-9_])(?:global\.)?chararmor([12])\s*\[[^\]\r\n]+\]\s*(?:==|!=|=)\s*(\d+)",
            RegexOptions.IgnoreCase))
        {
            if (!regex_group_matches_token(match.Groups[2], lineBase, start, end))
                continue;
            int armorSlot = int.Parse(match.Groups[1].Value);
            info = new HoverInfo
            {
                Text = FormatGmlSemanticId(data, GmlSemanticIdKind.Armor, id) +
                       "\nchararmor" + armorSlot + " equipment value\nCharacter index: " +
                       Regex.Match(match.Value, @"\[([^\]]+)\]").Groups[1].Value.Trim() +
                       ": armor slot " + armorSlot,
                AccentHex = Settings.Instance.ActiveCodeNumberColor,
                AccentToken = token
            };
            return true;
        }

        foreach (Match match in Regex.Matches(lineText,
            @"\b(?:scr_itemget_anytype|scr_itemget_anytype_text|scr_itemremove_anytype)\s*\(\s*(\d+)\s*,\s*""(item|weapon|armor|key)""",
            RegexOptions.IgnoreCase))
        {
            if (!regex_group_matches_token(match.Groups[1], lineBase, start, end))
                continue;
            string type = match.Groups[2].Value;
            GmlSemanticIdKind kind = type.Equals("weapon", StringComparison.OrdinalIgnoreCase)
                ? GmlSemanticIdKind.Weapon
                : type.Equals("armor", StringComparison.OrdinalIgnoreCase)
                    ? GmlSemanticIdKind.Armor
                    : type.Equals("key", StringComparison.OrdinalIgnoreCase)
                        ? GmlSemanticIdKind.KeyItem
                        : GmlSemanticIdKind.Item;
            info = new HoverInfo
            {
                Text = FormatGmlSemanticId(data, kind, id) + "\n" + match.Value.Substring(0, match.Value.IndexOf('(')) + " type = \"" + type + "\"",
                AccentHex = Settings.Instance.ActiveCodeNumberColor,
                AccentToken = token
            };
            return true;
        }

        foreach (Match match in Regex.Matches(lineText,
            @"(?<![A-Za-z0-9_])(?:global\.)?(item|pocketitem|weapon|armor|keyitem|litem)\s*\[[^\r\n]*\]\s*(?:==|!=|=)\s*(\d+)",
            RegexOptions.IgnoreCase))
        {
            if (!regex_group_matches_token(match.Groups[2], lineBase, start, end))
                continue;
            string arrayName = match.Groups[1].Value;
            GmlSemanticIdKind kind = arrayName.Equals("weapon", StringComparison.OrdinalIgnoreCase)
                ? GmlSemanticIdKind.Weapon
                : arrayName.Equals("armor", StringComparison.OrdinalIgnoreCase)
                    ? GmlSemanticIdKind.Armor
                    : arrayName.Equals("keyitem", StringComparison.OrdinalIgnoreCase)
                        ? GmlSemanticIdKind.KeyItem
                        : arrayName.Equals("litem", StringComparison.OrdinalIgnoreCase)
                            ? GmlSemanticIdKind.LightItem
                            : GmlSemanticIdKind.Item;
            info = new HoverInfo
            {
                Text = FormatGmlSemanticId(data, kind, id),
                AccentHex = Settings.Instance.ActiveCodeNumberColor,
                AccentToken = token
            };
            return true;
        }

        foreach (Match match in Regex.Matches(lineText,
            @"(?<![A-Za-z0-9_])(?:global\.)?lweapon\s*(?:==|!=|=)\s*(\d+)",
            RegexOptions.IgnoreCase))
        {
            if (!regex_group_matches_token(match.Groups[1], lineBase, start, end))
                continue;
            info = new HoverInfo
            {
                Text = FormatGmlSemanticId(data, GmlSemanticIdKind.LightItem, id),
                AccentHex = Settings.Instance.ActiveCodeNumberColor,
                AccentToken = token
            };
            return true;
        }

        if (get_enclosing_call(document, start, out string functionName, out int argumentIndex))
        {
            if (argumentIndex == 0 &&
                functionName.Equals("scr_itemuse", StringComparison.OrdinalIgnoreCase) &&
                id >= 300 && GetGmlSemanticIdTable(data, GmlSemanticIdKind.KeyItem)?.ContainsKey(id - 300) == true)
            {
                int keyItemId = id - 300;
                info = new HoverInfo
                {
                    Text = FormatGmlSemanticId(data, GmlSemanticIdKind.KeyItem, keyItemId) +
                           "\nscr_itemuse value " + id + " = key-item ID " + keyItemId + " + 300",
                    AccentHex = Settings.Instance.ActiveCodeNumberColor,
                    AccentToken = token
                };
                return true;
            }

            if (get_arg_kind(functionName, argumentIndex, out GmlSemanticIdKind functionKind))
            {
                string text = FormatGmlSemanticId(data, functionKind, id);
                if (functionName.Equals("scr_weaponcheck_equipped", StringComparison.OrdinalIgnoreCase) ||
                    functionName.Equals("scr_armorcheck_equipped", StringComparison.OrdinalIgnoreCase))
                {
                    text += "\nArgument " + argumentIndex + " of " + functionName;
                }
                info = new HoverInfo { Text = text, AccentHex = Settings.Instance.ActiveCodeNumberColor, AccentToken = token };
                return true;
            }
        }

        Match caseMatch = Regex.Match(lineText, @"\bcase\s+(\d+)\s*:", RegexOptions.IgnoreCase);
        if (caseMatch.Success && regex_group_matches_token(caseMatch.Groups[1], lineBase, start, end))
        {
            string current = codeName ?? string.Empty;
            GmlSemanticIdKind? kind = null;
            int semanticId = id;
            string extra = null;

            if (current.IndexOf("scr_itemuse", StringComparison.OrdinalIgnoreCase) >= 0)
            {
                if (id >= 300 && GetGmlSemanticIdTable(data, GmlSemanticIdKind.KeyItem)?.ContainsKey(id - 300) == true)
                {
                    kind = GmlSemanticIdKind.KeyItem;
                    semanticId = id - 300;
                    extra = "scr_itemuse case " + id + " = key-item ID " + semanticId + " + 300";
                }
                else
                {
                    kind = GmlSemanticIdKind.Item;
                    extra = "scr_itemuse case " + id;
                }
            }
            else if (current.IndexOf("scr_iteminfo", StringComparison.OrdinalIgnoreCase) >= 0 ||
                     current.IndexOf("scr_itemdesc_single", StringComparison.OrdinalIgnoreCase) >= 0 ||
                     current.IndexOf("scr_itemnamelist", StringComparison.OrdinalIgnoreCase) >= 0)
                kind = GmlSemanticIdKind.Item;
            else if (current.IndexOf("scr_litemdesc", StringComparison.OrdinalIgnoreCase) >= 0 ||
                     current.IndexOf("scr_litemuseb", StringComparison.OrdinalIgnoreCase) >= 0)
                kind = GmlSemanticIdKind.LightItem;
            else if (current.IndexOf("scr_weaponinfo", StringComparison.OrdinalIgnoreCase) >= 0)
                kind = GmlSemanticIdKind.Weapon;
            else if (current.IndexOf("scr_armorinfo", StringComparison.OrdinalIgnoreCase) >= 0)
                kind = GmlSemanticIdKind.Armor;
            else if (current.IndexOf("scr_keyiteminfo", StringComparison.OrdinalIgnoreCase) >= 0)
                kind = GmlSemanticIdKind.KeyItem;

            if (kind.HasValue)
            {
                string text = FormatGmlSemanticId(data, kind.Value, semanticId);
                if (!string.IsNullOrEmpty(extra))
                    text += "\n" + extra;
                info = new HoverInfo { Text = text, AccentHex = Settings.Instance.ActiveCodeNumberColor, AccentToken = token };
                return true;
            }
        }

        if (!string.IsNullOrWhiteSpace(codeName) &&
            codeName.IndexOf("scr_litemname", StringComparison.OrdinalIgnoreCase) >= 0)
        {
            Match itemIdMatch = Regex.Match(lineText, @"\bitemid\s*(?:==|!=)\s*(\d+)", RegexOptions.IgnoreCase);
            if (itemIdMatch.Success && regex_group_matches_token(itemIdMatch.Groups[1], lineBase, start, end))
            {
                info = new HoverInfo
                {
                    Text = FormatGmlSemanticId(data, GmlSemanticIdKind.LightItem, id),
                    AccentHex = Settings.Instance.ActiveCodeNumberColor,
                    AccentToken = token
                };
                return true;
            }
        }

        return false;
    }

    private static bool get_plot_ctx(ICSharpCode.AvalonEdit.Document.TextDocument document, int offset, out decimal value, out int tokenStart, out int tokenEnd)
    {
        value = 0;
        tokenStart = -1;
        tokenEnd = -1;
        if (!get_num_ctx(document, offset, true, out int start, out int end) ||
            !PlotDescriptionStore.parse_val(document.GetText(start, end - start), out value))
            return false;

        bool plot = false;
        foreach (string op in new[] { "=", "==", "!=", "<>", "<", "<=", ">", ">=" })
        {
            if (matches_backward_ignoring_whitespace(document, start, "global.plot" + op))
            {
                plot = true;
                break;
            }
        }

        if (!plot)
        {
            string ReadPreviousWord(ref int position)
            {
                while (position > 0 && char.IsWhiteSpace(document.GetCharAt(position - 1)))
                    position--;
                int wordEnd = position;
                while (position > 0 && char.IsLetter(document.GetCharAt(position - 1)))
                    position--;
                return document.GetText(position, wordEnd - position);
            }

            int position = start;
            string word = ReadPreviousWord(ref position);
            if (word == "not")
                word = ReadPreviousWord(ref position) == "is" ? "isnot" : "";
            plot = (word == "is" || word == "isnot") && matches_backward_ignoring_whitespace(document, position, "global.plot");
        }

        if (!plot || is_inside_string_or_comment(document.Text, start))
            return false;
        tokenStart = start;
        tokenEnd = end;
        return true;
    }

}
