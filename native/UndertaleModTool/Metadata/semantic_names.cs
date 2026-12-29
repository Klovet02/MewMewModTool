using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using System.Runtime.CompilerServices;
using UndertaleModLib;
using UndertaleModLib.Models;

namespace UndertaleModTool;

internal static class FeatherSemanticNames
{
    internal enum GmlSemanticIdKind
    {
        Item,
        LightItem,
        Weapon,
        Armor,
        KeyItem,
        Character
    }

    private static readonly Dictionary<int, string> DefaultItemIdNames = new()
    {
        [0] = " ",
        [1] = "Darker Candy",
        [2] = "ReviveMint",
        [3] = "Glowshard",
        [4] = "Manual",
        [5] = "BrokenCake",
        [6] = "Top Cake",
        [7] = "Spincake",
        [8] = "Darkburger",
        [9] = "LancerCookie",
        [10] = "GigaSalad",
        [11] = "ClubsSandwich",
        [12] = "HeartsDonut",
        [13] = "ChocDiamond",
        [14] = "Favwich",
        [15] = "RouxlsRoux",
        [16] = "CD Bagel",
        [17] = "Mannequin",
        [18] = "RottenTea",
        [19] = "RottenTea",
        [20] = "RottenTea",
        [21] = "RottenTea",
        [22] = "DD-Burger",
        [23] = "LightCandy",
        [24] = "ButJuice",
        [25] = "SpagettiCode",
        [26] = "JavaCookie",
        [27] = "TensionBit",
        [28] = "TensionGem",
        [29] = "TensionMax",
        [30] = "ReviveDust",
        [31] = "ReviveBrite",
        [32] = "S.POISON",
        [33] = "DogDollar",
        [34] = "TVDinner",
        [35] = "Pipis",
        [36] = "FlatSoda",
        [37] = "TVSlop",
        [38] = "ExecBuffet",
        [39] = "DeluxeDinner",
        [40] = "PunchBowl",
        [41] = "Flavigne",
        [42] = "GreenTea",
        [43] = "OrangeJuice",
        [60] = "AncientSweet",
        [61] = "Rhapsotea",
        [62] = "Scarlixir",
        [63] = "BitterTear",
        [64] = "Schadenbrot",
        [65] = "TreeCake",
        [66] = "S.POTION",
        [67] = "Raw Moon",
        [68] = "Phanta",
        [69] = "FlowerySoda",
        [70] = "Shikacola",
    };

    private static readonly Dictionary<int, string> DefaultLightItemIdNames = new()
    {
        [0] = " ",
        [1] = "Hot Chocolate",
        [2] = "Pencil",
        [3] = "Bandage",
        [4] = "Bouquet",
        [5] = "Ball of Junk",
        [6] = "Halloween Pencil",
        [7] = "Lucky Pencil",
        [8] = "Egg",
        [9] = "Cards",
        [10] = "Box of Heart Candy",
        [11] = "Glass",
        [12] = "Eraser",
        [13] = "Mech. Pencil",
        [14] = "Wristwatch",
        [15] = "Holiday Pencil",
        [16] = "CactusNeedle",
        [17] = "BlackShard",
        [18] = "QuillPen",
        [19] = "Honey Toast",
        [20] = "Bread",
        [21] = "Seeds",
        [22] = "Pencil2",
        [23] = "Petal",
    };

    private static readonly Dictionary<int, string> DefaultWeaponIdNames = new()
    {
        [0] = " ",
        [1] = "Wood Blade",
        [2] = "Mane Ax",
        [3] = "Red Scarf",
        [4] = "EverybodyWeapon",
        [5] = "Spookysword",
        [6] = "Brave Ax",
        [7] = "Devilsknife",
        [8] = "Trefoil",
        [9] = "Ragger",
        [10] = "DaintyScarf",
        [11] = "TwistedSwd",
        [12] = "SnowRing",
        [13] = "ThornRing",
        [14] = "BounceBlade",
        [15] = "CheerScarf",
        [16] = "MechaSaber",
        [17] = "AutoAxe",
        [18] = "FiberScarf",
        [19] = "Ragger2",
        [20] = "BrokenSwd",
        [21] = "PuppetScarf",
        [22] = "FreezeRing",
        [23] = "Saber10",
        [24] = "ToxicAxe",
        [25] = "FlexScarf",
        [26] = "BlackShard",
        [30] = "WoodBlade2",
        [31] = "Thatchet",
        [32] = "BlueShoes",
        [33] = "AquaKnife",
        [34] = "FloweryScarf",
        [35] = "BrokenScarf",
        [36] = "GildedRose",
        [37] = "MistleWP",
    };

    private static readonly Dictionary<int, string> DefaultArmorIdNames = new()
    {
        [0] = " ",
        [1] = "Amber Card",
        [2] = "Dice Brace",
        [3] = "Pink Ribbon",
        [4] = "White Ribbon",
        [5] = "IronShackle",
        [6] = "MouseToken",
        [7] = "Jevilstail",
        [8] = "Silver Card",
        [9] = "TwinRibbon",
        [10] = "GlowWrist",
        [11] = "ChainMail",
        [12] = "B.ShotBowtie",
        [13] = "SpikeBand",
        [14] = "Silver Watch",
        [15] = "TensionBow",
        [16] = "Mannequin",
        [17] = "DarkGoldBand",
        [18] = "SkyMantle",
        [19] = "SpikeShackle",
        [20] = "FrayedBowtie",
        [21] = "Dealmaker",
        [22] = "RoyalPin",
        [23] = "ShadowMantle",
        [24] = "LodeStone",
        [25] = "GingerGuard",
        [26] = "BlueRibbon",
        [27] = "TennaTie",
        [30] = "MonarchRBN",
        [31] = "TrueTie",
        [32] = "DogWidow",
        [33] = "RedRibbon",
        [34] = "NetskieHat",
        [35] = "SethSpecs",
        [36] = "YellowHat",
        [37] = "O.Glove",
        [38] = "GreenApron",
    };

    private static readonly Dictionary<int, string> DefaultKeyItemIdNames = new()
    {
        [0] = " ",
        [1] = "Cell Phone",
        [2] = "Egg",
        [3] = "BrokenCake",
        [4] = "Broken Key A",
        [5] = "Door Key",
        [6] = "Broken Key B",
        [7] = "Broken Key C",
        [8] = "Lancer",
        [9] = "Rouxls Kaard",
        [10] = "EmptyDisk",
        [11] = "LoadedDisk",
        [12] = "KeyGen",
        [13] = "ShadowCrystal",
        [14] = "Starwalker",
        [15] = "PureCrystal",
        [16] = "OddController",
        [17] = "BackstagePass",
        [18] = "TripTicket",
        [19] = "LancerCon",
        [20] = "Scissors",
        [21] = "YellowShred",
        [22] = "BootOil",
        [23] = "RedSplatter",
        [24] = "BromideR",
        [25] = "PetalFeather",
        [26] = "PerpBook",
        [27] = "BlueString",
        [28] = "TrainPlan",
        [29] = "YellowKey",
        [30] = "SheetMusic",
        [31] = "ClaimbClaws",
        [32] = "MysteryKey",
        [33] = "BromideF",
    };

    private static readonly Dictionary<int, string> DefaultCharacterIdNames = new()
    {
        [0] = " ",
        [1] = "Kris",
        [2] = "Susie",
        [3] = "Ralsei",
        [4] = "Noelle",
    };

    private static string GetGmlSemanticIdLabel(GmlSemanticIdKind kind)
    {
        return kind switch
        {
            GmlSemanticIdKind.Item => "Item",
            GmlSemanticIdKind.LightItem => "Light Item",
            GmlSemanticIdKind.Weapon => "Weapon",
            GmlSemanticIdKind.Armor => "Armor",
            GmlSemanticIdKind.KeyItem => "Key Item",
            GmlSemanticIdKind.Character => "Character",
            _ => "ID"
        };
    }

    private static string GetGmlSemanticIdSource(GmlSemanticIdKind kind)
    {
        return kind switch
        {
            GmlSemanticIdKind.Item => "scr_iteminfo",
            GmlSemanticIdKind.LightItem => "scr_litemname",
            GmlSemanticIdKind.Weapon => "scr_weaponinfo",
            GmlSemanticIdKind.Armor => "scr_armorinfo",
            GmlSemanticIdKind.KeyItem => "scr_keyiteminfo",
            GmlSemanticIdKind.Character => "scr_initialize_charnames",
            _ => "info table"
        };
    }

    internal static Dictionary<int, string> GetGmlSemanticIdTable(UndertaleData data, GmlSemanticIdKind kind)
    {
        return cached_names(data, kind) ?? GetGmlSemanticIdFallback(kind);
    }

    private static Dictionary<int, string> GetGmlSemanticIdFallback(GmlSemanticIdKind kind)
    {
        var defaults = kind switch
        {
            GmlSemanticIdKind.Item => DefaultItemIdNames,
            GmlSemanticIdKind.LightItem => DefaultLightItemIdNames,
            GmlSemanticIdKind.Weapon => DefaultWeaponIdNames,
            GmlSemanticIdKind.Armor => DefaultArmorIdNames,
            GmlSemanticIdKind.KeyItem => DefaultKeyItemIdNames,
            GmlSemanticIdKind.Character => DefaultCharacterIdNames,
            _ => null
        };
        if (private_profile()?.SemanticNames.TryGetValue(kind.ToString(), out var names) != true)
            return defaults;

        var combined = defaults == null ? new Dictionary<int, string>() : new Dictionary<int, string>(defaults);
        foreach (var entry in names)
            combined[entry.Key] = entry.Value;
        return combined;
    }

    internal static string FormatGmlSemanticId(UndertaleData data, GmlSemanticIdKind kind, int id)
    {
        string label = GetGmlSemanticIdLabel(kind);
        var table = GetGmlSemanticIdTable(data, kind);
        if (table != null && table.TryGetValue(id, out string name))
        {
            if (string.IsNullOrWhiteSpace(name))
                name = "(empty)";
            return label + " " + id + " - " + name;
        }
        return label + " " + id + " - no " + GetGmlSemanticIdSource(kind) + " entry";
    }

    private static readonly string[] SemanticNameScripts =
    {
        "scr_iteminfo", "scr_litemname", "scr_weaponinfo",
        "scr_armorinfo", "scr_keyiteminfo", "scr_initialize_charnames"
    };

    private sealed class NameCache
    {
        internal PrivateFeatherProfile Profile;
        internal (UndertaleCode Code, long Revision)[] Versions;
        internal Dictionary<GmlSemanticIdKind, Dictionary<int, string>> Tables;
    }

    private static readonly ConditionalWeakTable<UndertaleData, NameCache> caches = new();

    private static PrivateFeatherProfile private_profile() =>
        PrivateConfiguration.get_profile(Settings.Instance.FeatherGameProfile, out var profile) ? profile : null;

    private static UndertaleCode find_code(UndertaleData data, string name) =>
        data.Code?.FirstOrDefault(code => code?.Name?.Content == "gml_GlobalScript_" + name) ??
        data.Scripts?.FirstOrDefault(script => script?.Name?.Content == name)?.Code ??
        data.Code?.FirstOrDefault(code => code?.Name?.Content == "gml_Script_" + name);

    private static Dictionary<int, string> cached_names(UndertaleData data, GmlSemanticIdKind kind)
    {
        if (data?.Code == null || data.IsYYC())
            return null;
        var state = caches.GetValue(data, _ => new NameCache());
        var versions = SemanticNameScripts.Select(name => find_code(data, name))
            .Select(code => (Code: code, Revision: (code?.ParentEntry ?? code)?.content_revision ?? 0)).ToArray();
        var profile = private_profile();
        if (state.Tables == null || !ReferenceEquals(profile, state.Profile) || !versions.SequenceEqual(state.Versions))
        {
            state.Tables = prepare(data);
            state.Versions = versions;
            state.Profile = profile;
        }
        return state.Tables.TryGetValue(kind, out var table) ? table : null;
    }

    private static Dictionary<GmlSemanticIdKind, Dictionary<int, string>> prepare(UndertaleData data)
    {
        var sources = new Dictionary<string, string>(StringComparer.Ordinal);
        var context = new UndertaleModLib.Decompiler.GlobalDecompileContext(data);
        string Decompile(UndertaleCode code, string name)
        {
            try
            {
                return new Underanalyzer.Decompiler.DecompileContext(
                    context, code, data.ToolInfo.DecompilerSettings).DecompileToString();
            }
            catch (Exception ex)
            {
                Debug.WriteLine("[MMMT semantic IDs] " + name + ": " + ex.Message);
                return null;
            }
        }

        foreach (string name in SemanticNameScripts)
        {
            UndertaleCode code = find_code(data, name);
            if (code == null)
                continue;
            string source = Decompile(code, name);
            if (source != null)
                sources[name] = source;
        }

        var tables = new Dictionary<GmlSemanticIdKind, Dictionary<int, string>>();
        void Add(GmlSemanticIdKind kind, string scriptName, string variable)
        {
            if (!sources.TryGetValue(scriptName, out string source))
                return;
            var fallback = GetGmlSemanticIdFallback(kind);
            Dictionary<int, string> parsed = variable == null
                ? DeltaruneSemanticNameIndex.LightItemNames(source, fallback)
                : DeltaruneSemanticNameIndex.CaseNames(source, variable, fallback);
            if (parsed.Count != 0)
                tables[kind] = parsed;
        }

        Add(GmlSemanticIdKind.Item, "scr_iteminfo", "itemnameb");
        Add(GmlSemanticIdKind.LightItem, "scr_litemname", null);
        Add(GmlSemanticIdKind.Weapon, "scr_weaponinfo", "weaponnametemp");
        Add(GmlSemanticIdKind.Armor, "scr_armorinfo", "armornametemp");
        Add(GmlSemanticIdKind.KeyItem, "scr_keyiteminfo", "tempkeyitemname");
        if (sources.TryGetValue("scr_initialize_charnames", out string characterSource))
        {
            var names = DeltaruneSemanticNameIndex.CharacterNames(characterSource, GetGmlSemanticIdFallback(GmlSemanticIdKind.Character));
            if (names.Count != 0)
                tables[GmlSemanticIdKind.Character] = names;
        }
        return tables;
    }
}
