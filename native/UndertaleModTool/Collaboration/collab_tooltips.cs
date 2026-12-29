using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using UndertaleModLib;
using System.Windows;

namespace UndertaleModTool.Collaboration;

internal static class CollaborationTooltips
{
    internal static string CurrentWinPath() => PrivateConfiguration.PrivateMode &&
        Application.Current?.MainWindow is MainWindow main && main.Data != null && main.Project == null &&
        WinTracking.IsEnabled(main.FilePath) ? main.FilePath : null;

    internal static IReadOnlyList<CollaborationCodeTooltips.ExistingTooltip>
        GetExistingCodeTooltipsForCollaboration(UndertaleData data)
    {
        var result = new List<CollaborationCodeTooltips.ExistingTooltip>();
        if (data == null || CurrentWinPath() == null ||
            !ReferenceEquals((Application.Current?.MainWindow as MainWindow)?.Data, data))
            return result;
        string profile = FeatherGameProfiles.clean_name(Settings.Instance.FeatherGameProfile);
        var availableFunctions = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        void AddFunction(string functionName)
        {
            if (string.IsNullOrWhiteSpace(functionName))
                return;
            availableFunctions.Add(functionName);
            const string scriptPrefix = "gml_Script_";
            const string globalPrefix = "gml_GlobalScript_";
            if (functionName.StartsWith(scriptPrefix, StringComparison.Ordinal))
                availableFunctions.Add(functionName.Substring(scriptPrefix.Length));
            else if (functionName.StartsWith(globalPrefix, StringComparison.Ordinal))
                availableFunctions.Add(functionName.Substring(globalPrefix.Length));
        }

        if (data.Functions != null)
            foreach (var function in data.Functions)
                AddFunction(function?.Name?.Content);
        if (data.Scripts != null)
            foreach (var script in data.Scripts)
                AddFunction(script?.Name?.Content);
        if (data.Code != null)
            foreach (var code in data.Code)
                AddFunction(code?.Name?.Content);

        foreach (var entry in FunctionDescriptionMetadata.ExistingForCollaboration(
            profile, availableFunctions))
            result.Add(new("function", profile, entry.Key, entry.Value));

        var availableObjects = data.GameObjects == null
            ? new HashSet<string>(StringComparer.OrdinalIgnoreCase)
            : new HashSet<string>(data.GameObjects
                .Where(value => !string.IsNullOrWhiteSpace(value?.Name?.Content))
                .Select(value => value.Name.Content), StringComparer.OrdinalIgnoreCase);
        foreach (var entry in ObjectDescriptionMetadata.ExistingForCollaboration())
            if (availableObjects.Contains(entry.Key))
                result.Add(new("object", string.Empty, entry.Key, entry.Value));

        foreach (var entry in FlagDescriptionMetadata.ExistingForCollaboration(profile))
            result.Add(new(entry.Kind, profile, entry.Name, entry.Description));

        foreach (var entry in GlobalVariableDescriptionMetadata.ExistingGlobalTooltipDescriptions(data))
            result.Add(new("global", profile, entry.Key, entry.Value));

        return result;
    }

    internal static bool OwnsReviewWorkspace(string workspace) =>
        CurrentWinPath() is string path && string.Equals(WinTracking.GetWorkspace(path),
            workspace, StringComparison.OrdinalIgnoreCase);

    internal static async Task BackfillForReviewAsync(string workspace)
    {
        if (!OwnsReviewWorkspace(workspace) || Application.Current?.MainWindow is not MainWindow main ||
            main.IsSaving || WinEditorSafety.has_pending_changes(main))
            return;
        string path = main.FilePath;
        var tooltips = GetExistingCodeTooltipsForCollaboration(main.Data);
        if (tooltips.Count == 0)
            return;
        bool enabled = main.IsEnabled;
        main.IsEnabled = false;
        try
        {
            await Task.Run(() => CollaborationCodeTooltips.BackfillMissing(path, tooltips, workspace));
        }
        finally
        {
            main.IsEnabled = enabled;
        }
    }

    internal static bool get_collab_tooltip(string kind, string name, out string description) =>
        CollaborationCodeTooltips.get(
            CurrentWinPath(), kind, Settings.Instance.FeatherGameProfile, name, out description);

    internal static bool get_profile_tooltip(string profile, string kind,
        string name, out string description) =>
        CollaborationCodeTooltips.get(
            CurrentWinPath(), kind, FeatherGameProfiles.clean_name(profile),
            name, out description);

    internal static void SaveCollaborativeCodeTooltip(string kind, string name, string description)
    {
        try
        {
            CollaborationCodeTooltips.Save(
                CurrentWinPath(), kind, Settings.Instance.FeatherGameProfile, name, description);
        }
        catch (Exception error)
        {
            error_log.Report(nameof(SaveCollaborativeCodeTooltip) + ": ", error);
        }
    }

    internal static void save_profile_tooltip(string profile, string kind,
        string name, string description)
    {
        profile = FeatherGameProfiles.clean_name(profile);
        if (string.IsNullOrEmpty(profile))
            return;
        try
        {
            CollaborationCodeTooltips.Save(
                CurrentWinPath(), kind, profile, name, description);
        }
        catch (Exception error)
        {
            error_log.Report(nameof(save_profile_tooltip) + ": ", error);
        }
    }

    internal static void RenameCollaborativeCodeTooltip(string kind, string oldName, string newName)
    {
        try
        {
            CollaborationCodeTooltips.Rename(
                CurrentWinPath(), kind, oldName, newName);
        }
        catch (Exception error)
        {
            error_log.Report(nameof(RenameCollaborativeCodeTooltip) + ": ", error);
        }
    }
}
