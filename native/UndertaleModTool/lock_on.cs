using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Windows;
using System.Windows.Threading;
using UndertaleModLib;

internal static class LockOn
{
    internal static string validate(string path, string executable)
    {
        if (string.IsNullOrWhiteSpace(path))
            return null;
        try
        {
            string fullPath = Path.GetFullPath(path);
            return Path.IsPathFullyQualified(path) &&
                string.Equals(Path.GetFileName(fullPath), executable, StringComparison.OrdinalIgnoreCase) &&
                File.Exists(fullPath) ? fullPath : null;
        }
        catch
        {
            return null;
        }
    }

    internal static string find(string configuredPath, string executable, Func<string> fallback)
        => validate(configuredPath, executable) ?? fallback();

    internal static Process open(string executable, string path, string expectedExecutable)
    {
        string validated = validate(executable, expectedExecutable);
        if (validated == null || !File.Exists(path))
            throw new FileNotFoundException();
        var info = new ProcessStartInfo(validated)
        {
            UseShellExecute = false,
            WorkingDirectory = Path.GetDirectoryName(validated)
        };
        info.ArgumentList.Add(path);
        return Process.Start(info) ?? throw new InvalidOperationException();
    }

    internal static bool find(string processName)
    {
        var processes = Process.GetProcessesByName(processName);
        try
        {
            return processes.Length != 0;
        }
        finally
        {
            foreach (var process in processes)
                process.Dispose();
        }
    }
}

internal sealed class LockOn<TResource, TSession> where TResource : class where TSession : class
{
    private readonly Dictionary<TResource, TSession> active = new(ReferenceEqualityComparer.Instance);
    private readonly List<TSession> retired = new();
    private readonly Func<TSession, TResource> resource;
    private readonly Func<TSession, UndertaleData, TResource, bool> matches;
    private readonly Func<TSession, bool> busy;
    private readonly Func<TSession, bool> tryCleanup;
    private readonly TimeSpan interval;
    private readonly bool immediateCleanup;
    private readonly Action changed;
    private readonly Action closed;
    private readonly Action<bool> maintenance;
    private Window owner;
    private Func<UndertaleData> currentData;
    private DispatcherTimer timer;

    internal LockOn(Func<TSession, TResource> resource, Func<TSession, UndertaleData, TResource, bool> matches,
        Func<TSession, bool> busy, Func<TSession, bool> tryCleanup, TimeSpan interval, bool immediateCleanup,
        Action changed = null, Action closed = null, Action<bool> maintenance = null)
    {
        this.resource = resource;
        this.matches = matches;
        this.busy = busy;
        this.tryCleanup = tryCleanup;
        this.interval = interval;
        this.immediateCleanup = immediateCleanup;
        this.changed = changed;
        this.closed = closed;
        this.maintenance = maintenance;
    }

    internal void init(Window window, Func<UndertaleData> getData)
    {
        if (window == null || ReferenceEquals(owner, window))
            return;
        if (owner != null)
            owner.Closed -= owner_closed;
        owner = window;
        currentData = getData;
        owner.Closed += owner_closed;
        timer ??= new DispatcherTimer(DispatcherPriority.Background, owner.Dispatcher)
        {
            Interval = interval
        };
        timer.Tick -= tick;
        timer.Tick += tick;
        timer.Start();
        maintenance?.Invoke(true);
    }

    internal TSession find(UndertaleData data, TResource item)
        => item != null && active.TryGetValue(item, out var session) && matches(session, data, item) ? session : null;

    internal TSession open(UndertaleData data, TResource item, Func<TSession> create)
    {
        var existing = find(data, item);
        if (existing != null)
            return existing;
        if (item != null && active.TryGetValue(item, out var stale))
            retire(stale);
        var session = create();
        active.Add(item, session);
        return session;
    }

    internal bool cancel(TSession session)
    {
        if (session == null || busy(session))
            return false;
        if (active.TryGetValue(resource(session), out var current) && ReferenceEquals(current, session))
            retire(session);
        return true;
    }

    internal void retire(TSession session, bool? immediate = null)
    {
        active.Remove(resource(session));
        if (!(immediate ?? immediateCleanup) || !tryCleanup(session))
            retired.Add(session);
    }

    private void cleanup()
    {
        for (int i = retired.Count - 1; i >= 0; i--)
            if (tryCleanup(retired[i]))
                retired.RemoveAt(i);
    }

    private void tick(object sender, EventArgs args)
    {
        var data = currentData?.Invoke();
        maintenance?.Invoke(false);
        foreach (var session in active.Values.ToArray())
            if (!matches(session, data, resource(session)))
                retire(session);
        cleanup();
        changed?.Invoke();
    }

    private void owner_closed(object sender, EventArgs args)
    {
        timer?.Stop();
        foreach (var session in active.Values.ToArray())
            retire(session);
        cleanup();
        if (owner != null)
            owner.Closed -= owner_closed;
        owner = null;
        currentData = null;
        closed?.Invoke();
    }
}
