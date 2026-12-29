using System;
using System.Linq;
using UndertaleModLib;
using UndertaleModLib.Models;
using UndertaleModTool.Collaboration;
using UndertaleModTool.Windows;

namespace UndertaleModTool;

public partial class MainWindow
{
    internal bool rename_object(UndertaleData data, UndertaleGameObject obj, string name,
        bool changeReferencedValue = false)
    {
        if (!ReferenceEquals(Data, data) || !data.GameObjects.Contains(obj))
            return false;
        string previous = obj.Name?.Content;
        if (previous == name)
            return true;
        try
        {
            if (IsSaving || has_uncompiled_code || SearchInCodeView.has_pending_changes || data.ToolInfo.rollback_failed)
                throw new InvalidOperationException("Finish or discard pending Code Editor changes before renaming the object.");
            var eventRenames = AssetRename.ApplyLocalObjectRename(data, obj, name, changeReferencedValue);
            ObjectDescriptionMetadata.Rename(previous, name);
            FlagDescriptionMetadata.notify_changed();
            AssetCollections.apply_resource_renames(data,
                eventRenames.Select(change => ((object)change.Code, change.From, change.To))
                    .Prepend(((object)obj, previous, name)));
            _ = refresh_code_editors_async(data);
            return true;
        }
        catch (Exception error)
        {
            this.ShowError("Could not rename the game object: " + error.Message);
            return false;
        }
    }
}
