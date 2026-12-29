using System;
using System.Linq;
using UndertaleModLib.Project;

EnsureDataLoaded();
await MainWindow.PrepareNativeGmlImportAsync(Data);
string names = SimpleTextInput("Export Room", "Enter room names, one per line.", "", true);
if (string.IsNullOrWhiteSpace(names))
    return;
string folder = PromptChooseDirectory();
if (folder == null)
    return;
foreach (string name in names.Split('\n', StringSplitOptions.RemoveEmptyEntries).Select(n => n.Trim()).Distinct())
    room_package.export(Data, Data.Rooms.ByName(name), folder);
ScriptMessage("Room export finished.");
