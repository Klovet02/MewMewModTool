using System;
using System.Windows;
using UndertaleModLib.Project;
using UndertaleModLib.Scripting;

EnsureDataLoaded();
await MainWindow.PrepareNativeGmlImportAsync(Data);
string folder = NativeImporterScriptCache.get_dropped_folder("ImportRooms.csx") ?? PromptChooseDirectory();
if (folder == null)
    throw new ScriptCancelledException("The import folder was not set.");
var main = (MainWindow)Application.Current.MainWindow;
var room = Application.Current.Dispatcher.Invoke(() => room_package.import(Data, folder, name =>
{
    var existing = Data.Rooms.ByName(name);
    if (main.room_editor_open(existing))
        throw new InvalidOperationException("Close the room's editor before replacing it.");
    return ScriptQuestion("Replace " + name + "?");
}));
if (room != null)
{
    Application.Current.Dispatcher.Invoke(() => main.UpdateTree());
    ScriptMessage("Room import finished.");
}
