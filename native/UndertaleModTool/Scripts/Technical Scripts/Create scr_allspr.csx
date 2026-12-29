// eventually gonna replace this with something that works for all resources and not just sprites
using System;
using System.Linq;
using System.Text;
using UndertaleModLib.Models;
using UndertaleModLib.Compiler;

EnsureDataLoaded();

const string scriptName = "scr_allspr";

var spriteNames = Data.Sprites
    .Where(s => s != null && s.Name != null && !string.IsNullOrWhiteSpace(s.Name.Content))
    .Select(s => s.Name.Content)
    .Distinct()
    .ToList();

if (spriteNames.Count == 0)
{
    ScriptError("No sprite assets were found.");
    return;
}

UndertaleScript script = Data.Scripts.ByName(scriptName);
string existingCodeName = script?.Code?.Name?.Content;

bool functionStyle;
string codeName;

if (!string.IsNullOrEmpty(existingCodeName))
{
    codeName = existingCodeName;
    functionStyle = codeName.StartsWith("gml_GlobalScript_", StringComparison.Ordinal);
}
else
{
    functionStyle = Data.Code.Any(c =>
        c?.Name?.Content != null &&
        c.Name.Content.StartsWith("gml_GlobalScript_", StringComparison.Ordinal));

    codeName = (functionStyle ? "gml_GlobalScript_" : "gml_Script_") + scriptName;
}

var gml = new StringBuilder();

if (functionStyle)
{
    gml.AppendLine("function scr_allspr()");
    gml.AppendLine("{");
    gml.AppendLine("    return [");
}
else
{
    gml.AppendLine("return [");
}

string indent = functionStyle ? "        " : "    ";

for (int i = 0; i < spriteNames.Count; i++)
{
    gml.Append(indent);
    gml.Append(spriteNames[i]);

    if (i != spriteNames.Count - 1)
        gml.Append(',');

    gml.AppendLine();
}

if (functionStyle)
{
    gml.AppendLine("    ];");
    gml.AppendLine("}");
}
else
{
    gml.AppendLine("];");
}


UndertaleCode code = Data.Code.ByName(codeName);

if (code == null)
    code = UndertaleCode.CreateEmptyEntry(Data, codeName);

if (script == null)
{
    script = new UndertaleScript()
    {
        Name = Data.Strings.MakeString(scriptName),
        Code = code
    };

    Data.Scripts.Add(script);
}
else if (script.Code == null)
{
    script.Code = code;
}

var importGroup = new CodeImportGroup(Data)
{
    MainThreadAction = MainThreadAction
};

importGroup.QueueReplace(code, gml.ToString());

var result = importGroup.Import();

if (!result.Successful)
{
    ScriptError(
        "Failed to compile " + scriptName + ".\n\n" +
        result.PrintAllErrors(false)
    );
    return;
}

ScriptMessage(
    "Created " + scriptName + " with " +
    spriteNames.Count + " sprite assets.\n\n" +
    "Rerun this CSX after adding sprites to refresh the list."
);
