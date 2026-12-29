using System.Text;
using System;
using System.IO;
using System.Threading;
using System.Threading.Tasks;
using System.Collections.Generic;
using System.Linq;
using UndertaleModLib.Util;

EnsureDataLoaded();

if (Data.IsYYC())
{
    ScriptError("The opened game uses YYC: no code is available.");
    return;
}

string codeFolder = PromptChooseDirectory();
if (codeFolder is null)
{
    return;
}

GlobalDecompileContext globalDecompileContext = new(Data);
Underanalyzer.Decompiler.IDecompileSettings decompilerSettings = Data.ToolInfo.DecompilerSettings;

List<UndertaleCode> toDump = Data.Code.Where(c => c.ParentEntry is null).ToList();

var source_index = new Mewsrc.SourceIndex(Data);

string get_export_source(UndertaleCode code)
{
    if (code == null)
        return "";

    string raw = new Underanalyzer.Decompiler.DecompileContext(globalDecompileContext, code, decompilerSettings).DecompileToString() ?? "";
    return Mewsrc.ResolveDecompiled(code.Name?.Content ?? "unnamed_code", raw, source_index).Source ?? "";
}

SetProgressBar(null, "Code Entries", 0, toDump.Count);
StartProgressBarUpdater();

await dump_code();

await StopProgressBarUpdater();
HideProgressBar();

async Task dump_code()
{
    await Task.Run(() => Parallel.ForEach(toDump, dump_code));
}

void dump_code(UndertaleCode code)
{
    if (code is not null)
    {
        string path = Paths.JoinVerifyWithinDirectory(codeFolder, code.Name.Content + ".gml");
        try
        {
            File.WriteAllText(path, (code != null 
                ? get_export_source(code) 
                : ""));
        }
        catch (Exception e)
        {
            File.WriteAllText(path, "/*\nDECOMPILER FAILED!\n\n" + e.ToString() + "\n*/");
        }
    }

    IncrementProgressParallel();
}
