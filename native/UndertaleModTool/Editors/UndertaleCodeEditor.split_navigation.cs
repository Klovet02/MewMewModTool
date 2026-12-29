using System;
using System.Linq;
using System.Windows.Controls;
using UndertaleModLib;
using UndertaleModLib.Models;
using static UndertaleModTool.SplitCodeNavigation;

namespace UndertaleModTool;

public partial class UndertaleCodeEditor
{
    private UndertaleCode definition_code(UndertaleData data, string source, string identifier, int offset)
    {
        if (data == null || string.IsNullOrEmpty(identifier) || offset < 0 || offset >= source.Length || is_inside_string_or_comment(source, offset))
            return null;
        var cache = mainWindow.feather_resources;
        cache.init(data);
        if (cache.ResourceObjectCache.TryGetValue(identifier, out var resource))
        {
            var direct = preview_code(data, resource);
            if (direct != null)
                return direct;
        }
        if (data.GlobalFunctions?.TryGetFunction(identifier, out Underanalyzer.IGMFunction function) == true)
        {
            var code = data.Code?.FirstOrDefault(candidate => candidate?.Name?.Content == function.Name.Content);
            if (code != null)
                return code;
        }
        string codeName = CurrentDecompiled?.Name?.Content;
        var inference = feather_instances.get_instance_inference(cache, data, codeName, source, decompile_code);
        string objectName = null;
        if (identifier.Equals("other", StringComparison.Ordinal))
            FeatherInstanceInference.find_other_obj(cache, data, codeName, source, inference, offset, out objectName);
        else if (inference.TryGetValue(identifier, out var inferred) && inferred.Objects.Count == 1)
            objectName = inferred.Objects.First();
        return objectName != null && cache.ResourceObjectCache.TryGetValue(objectName, out resource) ? preview_code(data, resource) : null;
    }

    private void append_split_definition_menu(ContextMenu menu, string identifier, int offset, Func<bool> current = null,
        UndertaleNamedResource resource = null)
    {
        var data = mainWindow.Data;
        var code = CurrentDecompiled;
        if (!mainWindow.can_read_editor_metadata || !get_live_feather_src(data, code, out string source))
            return;
        if (string.IsNullOrEmpty(identifier) || offset < 0 || offset >= source.Length || is_inside_string_or_comment(source, offset))
            return;
        UndertaleNamedResource target;
        if (resource == null || resource is UndertaleCode or UndertaleScript or UndertaleFunction)
            target = definition_code(data, source, identifier, offset) ?? preview_code(data, resource);
        else
            target = resource;
        if (target is UndertaleCode definition)
        {
            if (data.Code?.Contains(definition.ParentEntry ?? definition) != true)
                return;
        }
        else if (target == null || !mainWindow.HasEditorForAsset(target) || data.IndexOf(target, false) < 0)
            return;
        var item = new MenuItemDark { Header = "Open in Split View", ToolTip = "Open " + identifier + " into the split view" };
        item.Click += async (_, _) =>
        {
            if ((current != null && !current()) || !ReferenceEquals(mainWindow.Data, data) || !ReferenceEquals(CurrentDecompiled, code) ||
                !ReferenceEquals(DataContext, code) || DecompiledEditor.Document?.Text != source)
                return;
            if (target is UndertaleCode code_target)
                await mainWindow.navigate_split_resource(data, code_target);
            else
                await mainWindow.set_secondary(target);
        };
        menu.Items.Add(item);
    }
}
