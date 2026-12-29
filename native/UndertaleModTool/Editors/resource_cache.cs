using System;
using System.Collections;
using System.Collections.Generic;
using System.Collections.Specialized;
using System.ComponentModel;
using UndertaleModLib;
using UndertaleModLib.Compiler;

namespace UndertaleModTool;

internal sealed class FeatherResourceCache
{
    private UndertaleData ResourceCacheData;
    internal readonly Dictionary<string, string> ResourceTypeCache = new(StringComparer.Ordinal);
    internal readonly Dictionary<string, UndertaleNamedResource> ResourceObjectCache = new(StringComparer.Ordinal);
    internal readonly Dictionary<string, int> ResourceIdCache = new(StringComparer.Ordinal);
    private readonly List<INotifyCollectionChanged> ResourceCacheSubscriptions = new();
    private readonly HashSet<INotifyPropertyChanged> ResourceCacheNameSubscriptions = new(ReferenceEqualityComparer.Instance);
    private volatile bool ResourceCacheNeedsRefresh;
    internal event Action<UndertaleData> Invalidated;
    private readonly Dictionary<string, string> OwnerObjectByCodeCache = new(StringComparer.Ordinal);
    internal long Generation { get; private set; }
    internal readonly FeatherProjectFunctions ProjectFunctions = new();
    internal readonly FeatherMemberCache Members = new();
    internal readonly FeatherCompletionCache Completion = new();
    internal readonly FeatherEmbeddedDeclarations Declarations = new();
    internal readonly Dictionary<string, (int Min, int Max)> BuiltinFunctionArityCache = new(StringComparer.OrdinalIgnoreCase);
    private UndertaleData BuiltinFunctionCacheData;

    private void invalidate(object sender, NotifyCollectionChangedEventArgs args)
    {
        ResourceCacheNeedsRefresh = true;
        Invalidated?.Invoke(ResourceCacheData);
    }

    private void watch_collection(object collection)
    {
        if (collection is INotifyCollectionChanged observable &&
            !ResourceCacheSubscriptions.Contains(observable))
        {
            observable.CollectionChanged += invalidate;
            ResourceCacheSubscriptions.Add(observable);
        }
    }

    private void invalidate_name(object sender, PropertyChangedEventArgs args)
    {
        if (string.IsNullOrEmpty(args?.PropertyName) ||
            args.PropertyName == "Name" || args.PropertyName == "Content")
            invalidate(sender, null);
    }

    private void watch_name(object resource)
    {
        if (resource is not UndertaleNamedResource named)
            return;
        var name = named.Name;
        if (resource is INotifyPropertyChanged item &&
            ResourceCacheNameSubscriptions.Add(item))
            item.PropertyChanged += invalidate_name;
        if (name is INotifyPropertyChanged text &&
            ResourceCacheNameSubscriptions.Add(text))
            text.PropertyChanged += invalidate_name;
    }

    internal void init(UndertaleData data)
    {
        if (ReferenceEquals(ResourceCacheData, data) && ResourceTypeCache.Count > 0 && !ResourceCacheNeedsRefresh)
            return;

        foreach (var observable in ResourceCacheSubscriptions)
            observable.CollectionChanged -= invalidate;
        ResourceCacheSubscriptions.Clear();
        foreach (var observable in ResourceCacheNameSubscriptions)
            observable.PropertyChanged -= invalidate_name;
        ResourceCacheNameSubscriptions.Clear();
        ResourceCacheNeedsRefresh = false;
        ResourceCacheData = data;
        ResourceTypeCache.Clear();
        ResourceObjectCache.Clear();
        ResourceIdCache.Clear();
        OwnerObjectByCodeCache.Clear();
        BuiltinFunctionCacheData = null;
        BuiltinFunctionArityCache.Clear();
        Generation++;
        ProjectFunctions.clear();
        Members.clear();
        Completion.clear();
        Declarations.clear();
        if (data == null)
            return;
        UndertaleData project = data;
        foreach (var pair in new (IEnumerable Collection, string Type)[]
        {
            (project.GameObjects, "Asset.GMObject"),
            (project.Sprites, "Asset.GMSprite"),
            (project.Sounds, "Asset.GMSound"),
            (project.Rooms, "Asset.GMRoom"),
            (project.Shaders, "Asset.GMShader"),
            (project.Scripts, "Asset.GMScript"),
            (project.Fonts, "Asset.GMFont"),
            (project.Paths, "Asset.GMPath"),
            (project.Timelines, "Asset.GMTimeline"),
            (project.Sequences, "Asset.GMSequence"),
            (project.AnimationCurves, "Asset.GMAnimCurve")
        })
        {
            var collection = pair.Collection;
            if (collection == null)
                continue;
            watch_collection(collection);
            int assetId = 0;
            foreach (var item in collection)
            {
                watch_name(item);
                string name = (item as UndertaleNamedResource)?.Name?.Content;
                if (item is UndertaleNamedResource named && !string.IsNullOrEmpty(name))
                {
                    ResourceTypeCache[name] = pair.Type;
                    ResourceObjectCache[name] = named;
                    ResourceIdCache[name] = assetId;
                }
                assetId++;
            }
        }

        watch_collection(project.Functions);
        watch_collection(project.Code);
        watch_collection(project.GlobalInitScripts);
    }

    internal void init_builtin_arities(UndertaleData data)
    {
        if (ReferenceEquals(BuiltinFunctionCacheData, data) && BuiltinFunctionArityCache.Count > 0)
            return;

        BuiltinFunctionCacheData = data;
        BuiltinFunctionArityCache.Clear();
        if (data?.BuiltinList?.Functions == null)
            return;

        foreach (var entry in data.BuiltinList.Functions)
        {
            string name = entry.Key;
            if (string.IsNullOrEmpty(name) || entry.Value == null || GameMakerVersionCompatibility.is_incompatible(name, data))
                continue;
            int min = entry.Value.MinArguments;
            int max = entry.Value.MaxArguments;
            BuiltinFunctionArityCache[name] = min >= 0 && max >= min ? (min, max) : (-1, -1);
        }
    }

    internal string find_owner(UndertaleData data, string codeName)
    {
        init(data);
        if (string.IsNullOrEmpty(codeName) || !codeName.StartsWith("gml_Object_", StringComparison.Ordinal))
            return null;
        if (OwnerObjectByCodeCache.TryGetValue(codeName, out string cachedOwner))
            return cachedOwner.Length == 0 ? null : cachedOwner;

        string best = null;
        var objects = data?.GameObjects;
        if (objects == null)
            return null;
        foreach (var obj in objects)
        {
            string name = obj?.Name?.Content;
            if (string.IsNullOrEmpty(name))
                continue;
            if (codeName.StartsWith("gml_Object_" + name + "_", StringComparison.Ordinal) && (best == null || name.Length > best.Length))
                best = name;
        }
        OwnerObjectByCodeCache[codeName] = best ?? string.Empty;
        return best;
    }

}
