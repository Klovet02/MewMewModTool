using System;
using System.Collections;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;

internal sealed class FlagListRow
{
    private readonly Func<int, bool, string> resolveDescription;

    internal FlagListRow(int id, bool tempflag, Func<int, bool, string> resolver)
    {
        Id = id;
        Tempflag = tempflag;
        resolveDescription = resolver;
    }

    public int Id { get; }
    public bool Tempflag { get; }
    public string Description => resolveDescription(Id, Tempflag);
}

internal sealed class FlagListRows : IList
{
    private readonly bool tempflag;
    private readonly Func<int, bool, string> resolveDescription;
    private readonly Dictionary<int, FlagListRow> cachedRows = new();
    private readonly List<int> visibleIds;

    internal FlagListRows(int? count, bool tempflag, Func<int, bool, string> resolver,
        Func<int, bool, bool> include = null)
    {
        int total = Math.Max(0, count.GetValueOrDefault());
        this.tempflag = tempflag;
        resolveDescription = resolver ?? throw new ArgumentNullException(nameof(resolver));
        if (include != null)
        {
            visibleIds = new List<int>();
            for (int id = 0; id < total; id++)
                if (include(id, tempflag))
                    visibleIds.Add(id);
        }
        Count = visibleIds?.Count ?? total;
    }

    public int Count { get; }
    public bool IsFixedSize => true;
    public bool IsReadOnly => true;
    public bool IsSynchronized => false;
    public object SyncRoot => this;

    public object this[int index]
    {
        get
        {
            if (index < 0 || index >= Count)
                throw new ArgumentOutOfRangeException(nameof(index));
            if (!cachedRows.TryGetValue(index, out FlagListRow row))
            {
                row = new FlagListRow(visibleIds == null ? index : visibleIds[index], tempflag, resolveDescription);
                cachedRows[index] = row;
            }
            return row;
        }
        set => throw new NotSupportedException();
    }

    public bool Contains(object value) => IndexOf(value) >= 0;

    public int IndexOf(object value)
    {
        if (value is not FlagListRow row || row.Tempflag != tempflag || row.Id < 0)
            return -1;
        if (visibleIds == null)
            return row.Id < Count ? row.Id : -1;
        int index = visibleIds.BinarySearch(row.Id);
        return index >= 0 ? index : -1;
    }

    public void CopyTo(Array array, int index)
    {
        if (array == null)
            throw new ArgumentNullException(nameof(array));
        if (array.Rank != 1 || index < 0 || index > array.Length - Count)
            throw new ArgumentException();
        for (int i = 0; i < Count; i++)
            array.SetValue(this[i], index + i);
    }

    public IEnumerator GetEnumerator()
    {
        for (int i = 0; i < Count; i++)
            yield return this[i];
    }

    public int Add(object value) => throw new NotSupportedException();
    public void Clear() => throw new NotSupportedException();
    public void Insert(int index, object value) => throw new NotSupportedException();
    public void Remove(object value) => throw new NotSupportedException();
    public void RemoveAt(int index) => throw new NotSupportedException();
}

internal static class FlagListExport
{
    internal static void Write(TextWriter writer, int? flagCount, IReadOnlyDictionary<int, string> flags,
        int? tempflagCount, IReadOnlyDictionary<int, string> tempflags)
    {
        WriteSection(writer, "Flags", flagCount, flags);
        writer.WriteLine();
        WriteSection(writer, "Tempflags", tempflagCount, tempflags);
    }

    private static void WriteSection(TextWriter writer, string title, int? count, IReadOnlyDictionary<int, string> descriptions)
    {
        writer.WriteLine(title);
        writer.WriteLine(new string('-', title.Length));
        int total = Math.Max(0, count.GetValueOrDefault());
        void WriteEntry(int id, string description)
        {
            writer.Write(id.ToString(CultureInfo.InvariantCulture));
            writer.Write(": ");
            writer.WriteLine(string.IsNullOrWhiteSpace(description) ? "Unused" : description);
        }
        for (int id = 0; id < total; id++)
            WriteEntry(id, descriptions.TryGetValue(id, out string value) ? value : null);
        foreach (var entry in descriptions.Where(entry => entry.Key >= total).OrderBy(entry => entry.Key))
            WriteEntry(entry.Key, entry.Value);
    }
}
