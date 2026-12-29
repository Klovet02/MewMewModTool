using System;
using System.Collections;
using System.Collections.Generic;
using System.Collections.Specialized;

internal sealed class NativeAssetCategoryMembershipCache : IDisposable
{
    private sealed class CacheEntry
    {
        internal object Source;
        internal HashSet<object> Members;
        internal INotifyCollectionChanged Observable;
        internal NotifyCollectionChangedEventHandler Handler;
    }

    private readonly Dictionary<string, CacheEntry> entries =
        new(StringComparer.OrdinalIgnoreCase);

    internal bool Contains(string category, object source, IEnumerable resources, object resource)
    {
        if (string.IsNullOrWhiteSpace(category) || source == null ||
            resources == null || resource == null)
            return false;

        if (!entries.TryGetValue(category, out CacheEntry cached) ||
            !ReferenceEquals(cached.Source, source))
        {
            if (cached != null)
                Unsubscribe(cached);
            cached = new CacheEntry { Source = source };
            entries[category] = cached;
            if (source is INotifyCollectionChanged observable)
            {
                cached.Observable = observable;
                cached.Handler = (_, _) => cached.Members = null;
                observable.CollectionChanged += cached.Handler;
            }
        }

        if (cached.Members == null)
        {
            var members = new HashSet<object>(ReferenceEqualityComparer.Instance);
            foreach (object item in resources)
                if (item != null)
                    members.Add(item);
            cached.Members = members;
        }
        return cached.Members.Contains(resource);
    }

    private static void Unsubscribe(CacheEntry cached)
    {
        if (cached?.Observable != null && cached.Handler != null)
            cached.Observable.CollectionChanged -= cached.Handler;
    }

    internal void Clear()
    {
        foreach (CacheEntry entry in entries.Values)
            Unsubscribe(entry);
        entries.Clear();
    }

    public void Dispose() => Clear();
}
