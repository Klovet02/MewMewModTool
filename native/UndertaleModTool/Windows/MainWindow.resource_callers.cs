using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using System.Windows.Threading;
using UndertaleModLib;
using UndertaleModLib.Compiler;
using UndertaleModLib.Models;

namespace UndertaleModTool;

public partial class MainWindow
{
    private sealed record ResourceCollectionSnapshot(int Count, HashSet<string> Names);
    private UndertaleData observed_resource_data;
    private readonly Dictionary<string, ResourceCollectionSnapshot> resource_snapshots = new(StringComparer.Ordinal);
    private readonly Dictionary<string, bool> pending_resource_names = new(StringComparer.Ordinal);
    private DispatcherTimer resource_recompile_timer;
    private bool resource_recompiling;

    private void reset_resource_inventory()
    {
        observed_resource_data = null;
        resource_snapshots.Clear();
        pending_resource_names.Clear();
        resource_recompile_timer?.Stop();
    }

    private void observe_resource_inventory()
    {
        var data = Data;
        if (!ReferenceEquals(observed_resource_data, data))
        {
            reset_resource_inventory();
            observed_resource_data = data;
        }
        if (data == null || data.IsYYC())
            return;

        void observe<T>(string category, IList<T> list)
        {
            int count = list?.Count ?? 0;
            if (resource_snapshots.TryGetValue(category, out var previous) && count == previous.Count)
                return;
            var names = new HashSet<string>(StringComparer.Ordinal);
            if (list != null)
                foreach (object item in list)
                    if (item is UndertaleNamedResource resource && !string.IsNullOrWhiteSpace(resource.Name?.Content))
                        names.Add(resource.Name.Content);
            resource_snapshots[category] = new ResourceCollectionSnapshot(count, names);
            if (previous == null)
                return;
            bool callable = category is "Functions" or "Scripts";
            foreach (string name in names)
            {
                if (previous.Names.Contains(name))
                    continue;
                queue_resource_caller(data, (category == "Functions" ||
                    (category == "Scripts" && data.IsVersionAtLeast(2, 3))) &&
                    name.StartsWith("gml_Script_", StringComparison.Ordinal)
                    ? name.Substring("gml_Script_".Length) : name, callable);
            }
        }
        observe("Sounds", data.Sounds);
        observe("Sprites", data.Sprites);
        observe("Backgrounds", data.Backgrounds);
        observe("Paths", data.Paths);
        observe("Scripts", data.Scripts);
        observe("Shaders", data.Shaders);
        observe("Fonts", data.Fonts);
        observe("Timelines", data.Timelines);
        observe("GameObjects", data.GameObjects);
        observe("Rooms", data.Rooms);
        observe("Extensions", data.Extensions);
        observe("AudioGroups", data.AudioGroups);
        observe("AnimationCurves", data.AnimationCurves);
        observe("Sequences", data.Sequences);
        observe("FilterEffects", data.FilterEffects);
        observe("ParticleSystems", data.ParticleSystems);
        observe("ParticleSystemEmitters", data.ParticleSystemEmitters);
        observe("Functions", data.Functions);
    }

    internal void queue_resource_callers(UndertaleData data, IEnumerable<string> names, bool callable)
    {
        if (names == null)
            return;
        foreach (string name in names)
            queue_resource_caller(data, name, callable);
    }

    private void queue_resource_caller(UndertaleData data, string name, bool callable)
    {
        if (string.IsNullOrWhiteSpace(name) || data == null || data.IsYYC() ||
            !ReferenceEquals(Data, data) || !ReferenceEquals(observed_resource_data, data))
            return;
        if (pending_resource_names.TryGetValue(name, out bool existing))
            pending_resource_names[name] = existing || callable;
        else
            pending_resource_names[name] = callable;
        if (resource_recompile_timer == null)
        {
            resource_recompile_timer = new DispatcherTimer(DispatcherPriority.Background)
            {
                Interval = TimeSpan.FromMilliseconds(350)
            };
            resource_recompile_timer.Tick += async (_, _) =>
            {
                resource_recompile_timer.Stop();
                await recompile_resource_callers();
            };
        }
        if (!resource_recompiling)
            restart_resource_timer(350);
    }

    private void restart_resource_timer(int milliseconds)
    {
        resource_recompile_timer.Stop();
        resource_recompile_timer.Interval = TimeSpan.FromMilliseconds(milliseconds);
        resource_recompile_timer.Start();
    }

    private async Task recompile_resource_callers()
    {
        var data = observed_resource_data;
        if (resource_recompiling || data == null || pending_resource_names.Count == 0 ||
            !ReferenceEquals(Data, data))
            return;
        if (has_pending_changes)
        {
            restart_resource_timer(1500);
            return;
        }
        var symbols = pending_resource_names.Where(p => !p.Value || !data.IsVersionAtLeast(2, 3) ||
                data.GlobalFunctions?.FunctionNameExists(p.Key) == true)
            .Select(p => new ResourceCallerRecompile.NewResourceSymbol(p.Key, p.Value)).ToArray();
        pending_resource_names.Clear();
        if (symbols.Length == 0)
            return;
        resource_recompiling = true;
        bool was_enabled = IsEnabled;
        string[] affected = Array.Empty<string>();
        try
        {
            IsEnabled = false;
            var changes = await Task.Run(() => ResourceCallerRecompile.prepare(data, symbols));
            if (changes.Count == 0 || !ReferenceEquals(Data, data))
                return;
            if (has_uncompiled_code)
            {
                foreach (var symbol in symbols)
                    queue_resource_caller(data, symbol.Name, symbol.Callable);
                return;
            }
            affected = changes.Select(change => change.OriginalName).ToArray();
            var result = await Task.Run(() => AtomicSearchExecution.execute(data, changes,
                Array.Empty<AtomicSearchExecution.RenameSlot>(), action => Dispatcher.Invoke(action), () =>
                {
                    if (!ReferenceEquals(Data, data) || has_uncompiled_code)
                        throw new InvalidOperationException("The loaded data or editor state changed during replacement.");
                }));
            if (!result.Successful)
                throw new InvalidOperationException(result.PrintAllErrors(false));
            feather_resources.init(data);
            feather_resources.Declarations.request(data);
            await refresh_code_editors_async(data, affected, first: true);
        }
        catch (Exception ex)
        {
            append_message(nameof(recompile_resource_callers) + ": " + ex);
            if (ReferenceEquals(Data, data))
            {
                if (!data.ToolInfo.rollback_failed && affected.Length > 0)
                    await refresh_code_editors_async(data, affected, first: true);
                IsEnabled = was_enabled;
                this.ShowError(data.ToolInfo.rollback_failed ?
                    "Automatic recompilation failed. Some changes may have been applied before the error. Do not save this data file." :
                    ex.Message, "Automatic recompilation failed");
            }
        }
        finally
        {
            if (ReferenceEquals(Data, data))
                IsEnabled = was_enabled;
            resource_recompiling = false;
            if (pending_resource_names.Count > 0)
                restart_resource_timer(350);
        }
    }
}
