using System;
using System.Collections.Generic;
using System.IO;
using System.Text;
using System.Text.Json;
using UndertaleModLib.Decompiler;

namespace UndertaleModTool;

internal static class pt_enums
{
    private const string DefinitionFileName = "mmmt_pizzatower_enum_resolution.json";
    private const string UnderanalyzerFileName = "mmmt_pizzatower_enum_resolution.json";

    private static readonly string[] StateNames =
    {
        "normal",
        "revolver",
        "dynamite",
        "boots",
        "grabbed",
        "tumble",
        "finishingblow",
        "ejected",
        "transitioncutscene",
        "fireass",
        "firemouth",
        "mort",
        "mortjump",
        "mortattack",
        "morthook",
        "hook",
        "ghost",
        "ghostpossess",
        "titlescreen",
        "hookshot",
        "tacklecharge",
        "cheeseball",
        "cheeseballclimbwall",
        "slap",
        "cheesepep",
        "cheesepepstick",
        "cheesepepjump",
        "cheesepepfling",
        "cheesepeplaunch",
        "cheesepepstickside",
        "cheesepepstickup",
        "rideweenie",
        "motorcycle",
        "boxxedpep",
        "boxxedpepspin",
        "boxxedpepjump",
        "pistolaim",
        "climbwall",
        "knightpepslopes",
        "portal",
        "secondjump",
        "chainsawbump",
        "handstandjump",
        "lungeattack",
        "lungegrab",
        "dashtumble",
        "gottreasure",
        "knightpep",
        "knightpepattack",
        "knightpepbump",
        "meteorpep",
        "bombpep",
        "bombgrab",
        "bombpepside",
        "bombpepup",
        "grabbing",
        "chainsawpogo",
        "shotgunjump",
        "pogo",
        "stunned",
        "highjump",
        "chainsaw",
        "facestomp",
        "unknown63",
        "timesup",
        "machroll",
        "shotgun",
        "shotguncrouch",
        "shotguncrouchjump",
        "shotgunshoot",
        "shotgundash",
        "shotgunfreefall",
        "pistol",
        "machfreefall",
        "throwing",
        "slam",
        "superslam",
        "skateboard",
        "grind",
        "grab",
        "punch",
        "backkick",
        "uppunch",
        "shoulder",
        "backbreaker",
        "graffiti",
        "bossdefeat",
        "pizzathrow",
        "bossintro",
        "gameover",
        "keyget",
        "tackle",
        "jump",
        "ladder",
        "slipnslide",
        "comingoutdoor",
        "smirk",
        "Sjump",
        "victory",
        "Sjumpprep",
        "crouch",
        "crouchjump",
        "crouchslide",
        "mach1",
        "mach2",
        "machslide",
        "bump",
        "hurt",
        "freefall",
        "hang",
        "unknown110",
        "freefallland",
        "door",
        "barrel",
        "barreljump",
        "barrelclimbwall",
        "barrelslide",
        "current",
        "boulder",
        "taxi",
        "runonball",
        "mach3",
        "freefallprep",
        "Sjumpland",
        "faceplant",
        "rage",
        "idle",
        "bounce",
        "charge",
        "pizzagoblinthrow",
        "turn",
        "unknown131",
        "unknown132",
        "rolling",
        "walk",
        "fall",
        "land",
        "hit",
        "stun",
        "unknown139",
        "unknown140",
        "chase",
        "arenaspawn",
        "arenaend",
        "arenaintro",
        "arenaround",
        "actor",
        "parry",
        "golf",
        "float",
        "tube",
        "unknown151",
        "taxi2",
        "shoulderbash",
        "pummel",
        "staggered",
        "thrown",
        "supershoulderbash",
        "superattackstart",
        "superattackcharge",
        "superattack",
        "shoulderturn",
        "fistmatch",
        "fistmatchend",
        "groundpunchstart",
        "slipbanan",
        "millionpunch",
        "skateboardturn",
        "bombthrow",
        "bombpogo",
        "jetpackstart",
        "jetpack",
        "jetpackstart2",
        "jetpackspin",
        "mrstick_shield",
        "mrstick_helicopterhat",
        "mrstick_panicjump",
        "mrstick_smokebombstart",
        "mrstick_smokebombcrawl",
        "mrstick_springshoes",
        "mrstick_cardboard",
        "mrstick_cardboardend",
        "mrstick_mockery",
        "bombdelete",
        "rocket",
        "rocketslide",
        "gotoplayer",
        "trickjump",
        "dance",
        "underground",
        "ridecow",
        "ratmount",
        "ratmountjump",
        "ratmountattack",
        "ratmountspit",
        "ratmountclimbwall",
        "ratmounthurt",
        "ratmountgroundpound",
        "ratmountbounce",
        "unknown199",
        "ratmountballoon",
        "ratmounttumble",
        "ratmountgrind",
        "ratmounttrickjump",
        "ratmountskid",
        "ratgrabbed",
        "blockstance",
        "balloon",
        "debugstate",
        "trashstart",
        "trashjump",
        "trashroll",
        "stringfling",
        "stringjump",
        "stringfall",
        "noisejetpack",
        "spiderweb",
        "monsteridle",
        "monsterintro",
        "monsterwalk",
        "monsterchase",
        "monsterinvestigate",
        "monsterrun",
        "flushidle",
        "flushflip",
        "animatronic",
        "moustache",
        "mouth",
        "eyes",
        "nose",
        "ram",
        "phase2transition",
        "look",
        "fishing",
        "unknown234",
        "bombrun",
        "npcthrow",
        "portraitthrow",
        "enguarde",
        "sexypicture",
        "pullinglevel",
        "eat",
        "surprisebox",
        "spinningrun",
        "spin",
        "spinningpunch",
        "groundpunch",
        "bigkick",
        "slamhead",
        "slamhead2",
        "whitenoise",
        "expression",
        "playersuperattack",
        "unknown253",
        "jetpackjump",
        "unknown255",
        "unknown256",
        "bee",
        "beechase",
        "ratmountpunch",
        "ratmountcrouch",
        "ratmountladder",
        "supergrab",
        "unknown263",
        "attract",
        "antigrav",
        "secret",
        "contemplate",
        "mini",
        "reloading",
        "estampede",
        "dropstart",
        "drop",
        "phase1hurt",
        "duel",
        "deformed",
        "grabdash",
        "grabthrow",
        "wait",
        "flamethrower",
        "machinegun",
        "bazooka",
        "crate",
        "noisecrusher",
        "droptrap",
        "noiseskateboard",
        "noiseballooncrash",
        "swinging",
        "stomp",
        "finale",
        "backtohub",
        "ghostcaught",
        "spaceshuttle",
        "animation",
        "pizzaheadjump",
        "fightball",
        "secretportal",
        "teleporter",
        "pizzaheadKO",
        "follow",
        "unknown300",
        "unknown301",
        "unknown302",
        "unknown303",
        "unknown304",
        "machcancelstart",
        "machcancel",
    };

    internal static string ApplySetting(bool enabled)
    {
        try
        {
            string baseDirectory = GameSpecificResolver.BaseDirectory;
            string definitionsDirectory = Path.Combine(baseDirectory, "GameSpecificData", "Definitions");
            string underanalyzerDirectory = Path.Combine(baseDirectory, "GameSpecificData", "Underanalyzer");
            string definitionPath = Path.Combine(definitionsDirectory, DefinitionFileName);
            string underanalyzerPath = Path.Combine(underanalyzerDirectory, UnderanalyzerFileName);

            if (enabled)
            {
                Directory.CreateDirectory(definitionsDirectory);
                Directory.CreateDirectory(underanalyzerDirectory);
                AtomicFileWrite.WriteText(underanalyzerPath, make_lookup_json(), new UTF8Encoding(false));
                AtomicFileWrite.WriteText(definitionPath, make_def_json(), new UTF8Encoding(false));
            }
            else
            {
                if (File.Exists(definitionPath))
                    File.Delete(definitionPath);
                if (File.Exists(underanalyzerPath))
                    File.Delete(underanalyzerPath);
            }

            GameSpecificResolver.ReloadDefinitions();
            return null;
        }
        catch (Exception ex)
        {
            return ex.GetType().Name + ": " + ex.Message;
        }
    }

    private static string make_def_json()
    {
        var definition = new Dictionary<string, object>
        {
            ["LoadOrder"] = 1,
            ["Conditions"] = new[]
            {
                new Dictionary<string, string>
                {
                    ["ConditionKind"] = "DisplayName.Regex",
                    ["Value"] = "Pizza Tower"
                }
            },
            ["UnderanalyzerFilename"] = UnderanalyzerFileName
        };
        return JsonSerializer.Serialize(definition, new JsonSerializerOptions { WriteIndented = true });
    }

    private static string make_lookup_json()
    {
        var values = new Dictionary<string, int>(StringComparer.Ordinal);
        for (int i = 0; i < StateNames.Length; i++)
            values[StateNames[i]] = i;


        var root = new Dictionary<string, object>
        {
            ["Types"] = new Dictionary<string, object>
            {
                ["Enums"] = new Dictionary<string, object>
                {
                    ["Enum.State"] = new Dictionary<string, object>
                    {
                        ["Name"] = "states",
                        ["Values"] = values
                    }
                }
            },
            ["GlobalNames"] = new Dictionary<string, object>
            {
                ["FunctionArguments"] = new Dictionary<string, object>
                {
                    ["gml_Script_scr_bombshoot"] = new object[] { "Enum.State" },
                    ["gml_Script_achievement_add_variable"] = new object[]
                    {
                        new Dictionary<string, object>
                        {
                            ["MacroType"] = "Match",
                            ["ConditionalValue"] = "boise_prevstate",
                            ["ConditionalType"] = "String"
                        },
                        "Enum.State"
                    }
                }
            },
            ["CodeEntryNames"] = new Dictionary<string, object>
            {
                ["gml_Object_obj_mrstickboss_Create_0"] = new Dictionary<string, object>
                {
                    ["FunctionArguments"] = new Dictionary<string, object>
                    {
                        ["ds_map_set"] = new object[] { null, "Enum.State", null }
                    }
                }
            }
        };

        return JsonSerializer.Serialize(root, new JsonSerializerOptions { WriteIndented = true });
    }
}
