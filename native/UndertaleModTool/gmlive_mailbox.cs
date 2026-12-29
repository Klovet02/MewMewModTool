using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Runtime.CompilerServices;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using UndertaleModLib;

namespace UndertaleModTool;

internal static class gmlive_mailbox
{
    private static readonly UTF8Encoding utf8 = new(false);
    private static readonly ConditionalWeakTable<UndertaleData, HashSet<string>> live_sets = new();
    private static readonly ConditionalWeakTable<UndertaleData, Dictionary<string, string>> live_baselines = new();
    private static readonly object gate = new();

    private static UndertaleData active_data;
    private static string active_session;
    private static string active_dir;
    private static HashSet<string> active_targets;
    private static string last_status_key;
    private static string last_runtime_key;

    internal readonly record struct Status(string Session, string Request, string Message);

    internal static bool is_live(UndertaleData data, string codeName)
    {
        if (data == null || string.IsNullOrEmpty(codeName))
            return false;
        lock (gate)
            return live_sets.TryGetValue(data, out var set) && set.Contains(codeName);
    }

    internal static bool toggle_live(UndertaleData data, string codeName)
    {
        if (data == null || string.IsNullOrEmpty(codeName))
            return false;
        lock (gate)
        {
            var set = live_sets.GetValue(data, _ => new HashSet<string>(StringComparer.Ordinal));
            if (!set.Add(codeName))
            {
                set.Remove(codeName);
                return false;
            }
            return true;
        }
    }

    internal static void record_live_baseline(UndertaleData data, string codeName, string source)
    {
        if (data == null || string.IsNullOrEmpty(codeName))
            return;
        lock (gate)
        {
            var map = live_baselines.GetValue(data, _ => new Dictionary<string, string>(StringComparer.Ordinal));
            if (!map.ContainsKey(codeName))
                map[codeName] = source ?? string.Empty;
        }
    }

    internal static string get_live_baseline(UndertaleData data, string codeName)
    {
        if (data == null || string.IsNullOrEmpty(codeName))
            return null;
        lock (gate)
            return live_baselines.TryGetValue(data, out var map) && map.TryGetValue(codeName, out var source) ? source : null;
    }

    internal static void clear_live_baseline(UndertaleData data, string codeName)
    {
        if (data == null || string.IsNullOrEmpty(codeName))
            return;
        lock (gate)
            if (live_baselines.TryGetValue(data, out var map))
                map.Remove(codeName);
    }

    internal static string[] live_targets(UndertaleData data)
    {
        if (data == null)
            return Array.Empty<string>();
        lock (gate)
            return live_sets.TryGetValue(data, out var set) ? set.ToArray() : Array.Empty<string>();
    }

    internal static (string Session, string Directory) prepare_session(UndertaleData data, IReadOnlyCollection<string> targets)
    {
        string session = Guid.NewGuid().ToString("N");
        string root = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
            "MewMewLive", session);
        Directory.CreateDirectory(root);
        lock (gate)
        {
            active_data = data;
            active_session = session;
            active_dir = root;
            active_targets = new HashSet<string>(targets, StringComparer.Ordinal);
            last_status_key = null;
            last_runtime_key = null;
        }
        return (session, root);
    }

    internal static void clear_session()
    {
        lock (gate)
        {
            active_data = null;
            active_session = null;
            active_dir = null;
            active_targets = null;
            last_status_key = null;
            last_runtime_key = null;
        }
    }

    internal static (string Session, string Directory)? active_session_info(UndertaleData data)
    {
        lock (gate)
        {
            if (ReferenceEquals(active_data, data) && !string.IsNullOrEmpty(active_session) && !string.IsNullOrEmpty(active_dir))
                return (active_session, active_dir);
            return null;
        }
    }

    internal static bool has_active_target(UndertaleData data, string codeName)
    {
        if (data == null || string.IsNullOrEmpty(codeName))
            return false;
        lock (gate)
            return ReferenceEquals(active_data, data) &&
                !string.IsNullOrEmpty(active_session) &&
                !string.IsNullOrEmpty(active_dir) &&
                active_targets?.Contains(codeName) == true;
    }

    internal static void set_active_targets(IReadOnlyCollection<string> targets)
    {
        lock (gate)
            active_targets = targets == null ? new HashSet<string>(StringComparer.Ordinal) : new HashSet<string>(targets, StringComparer.Ordinal);
    }

    internal static async Task<(bool Ok, bool TimedOut, string Message)> wait_for_reply(
        UndertaleData data, string requestId, int timeoutMs = 60000)
    {
        string expectedSession;
        string dir;
        lock (gate)
        {
            if (!ReferenceEquals(active_data, data) || string.IsNullOrEmpty(active_session) || string.IsNullOrEmpty(active_dir))
                return (false, false, "Playtest session is not active.");
            expectedSession = active_session;
            dir = active_dir;
        }

        var deadline = Environment.TickCount64 + timeoutMs;
        while (Environment.TickCount64 < deadline)
        {
            if (read_message(dir, "status.txt", out var status) &&
                status.Session == expectedSession &&
                status.Request == requestId)
            {
                bool ok = !status.Message.StartsWith("Error in ", StringComparison.Ordinal);
                return (ok, false, status.Message);
            }
            lock (gate)
            {
                if (active_session != expectedSession)
                    return (false, false, "Playtest session ended.");
            }
            await Task.Delay(40);
        }
        return (false, true, "Timed out waiting for the running game.");
    }

    internal static bool push_update(UndertaleData data, string codeName, string source, out string requestId, out string error)
    {
        return publish(data, codeName, "apply", source ?? string.Empty, out requestId, out error);
    }

    internal static bool push_revert(UndertaleData data, string codeName, out string requestId, out string error)
    {
        return publish(data, codeName, "revert", string.Empty, out requestId, out error);
    }

    private static bool publish(UndertaleData data, string codeName, string action, string source,
        out string requestId, out string error)
    {
        requestId = null;
        error = null;
        string session;
        string dir;
        lock (gate)
        {
            if (!ReferenceEquals(active_data, data) || string.IsNullOrEmpty(active_session) ||
                string.IsNullOrEmpty(active_dir) || active_targets?.Contains(codeName) != true)
            {
                error = "Playtest session is not active for this code entry.";
                return false;
            }
            session = active_session;
            dir = active_dir;
        }

        string requestPath = Path.Combine(dir, "request.txt");
        string id = Guid.NewGuid().ToString("N");
        string normalizedSource = source.Replace("\r\n", "\n", StringComparison.Ordinal).Replace('\r', '\n');
        string payload = session + "\n" + id + "\n" + codeName + "\n" + action + "\n" + normalizedSource;
        try
        {
            byte[] bytes = utf8.GetBytes(payload);
            AtomicFileWrite.Write(requestPath, stream => stream.Write(bytes), overwrite: true);
            requestId = id;
            return true;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            error = ex.Message;
            return false;
        }
    }

    internal static bool read_status(string dir, out Status status)
        => read_message(dir, "status.txt", out status);

    private static bool read_message(string dir, string fileName, out Status status)
    {
        status = default;
        if (string.IsNullOrEmpty(dir))
            return false;
        string statusPath = Path.Combine(dir, fileName);
        try
        {
            if (!File.Exists(statusPath))
                return false;
            using var stream = new FileStream(statusPath, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
            using var reader = new StreamReader(stream, utf8);
            string text = reader.ReadToEnd().Replace("\r\n", "\n", StringComparison.Ordinal);
            string[] parts = text.Split('\n', 3);
            if (parts.Length < 3)
                return false;
            status = new Status(parts[0].Trim(), parts[1].Trim(), parts[2].TrimEnd('\n'));
            return true;
        }
        catch (IOException)
        {
            return false;
        }
        catch (UnauthorizedAccessException)
        {
            return false;
        }
    }

    internal static async Task watch_status(string expectedSession, string dir, Task lifetime, Action<string> log)
    {
        try
        {
            while (lifetime == null || !lifetime.IsCompleted)
            {
                if (read_message(dir, "status.txt", out var status) && status.Session == expectedSession)
                {
                    string key = status.Request + "\0" + status.Message;
                    bool isNew;
                    lock (gate)
                    {
                        isNew = !string.Equals(last_status_key, key, StringComparison.Ordinal);
                        if (isNew)
                            last_status_key = key;
                    }
                    if (isNew && !string.IsNullOrWhiteSpace(status.Message))
                        log?.Invoke(status.Message);
                }
                if (read_message(dir, "runtime.txt", out var runtime) && runtime.Session == expectedSession)
                {
                    string rkey = runtime.Request + "\0" + runtime.Message;
                    bool isNew;
                    lock (gate)
                    {
                        isNew = !string.Equals(last_runtime_key, rkey, StringComparison.Ordinal);
                        if (isNew)
                            last_runtime_key = rkey;
                    }
                    if (isNew && !string.IsNullOrWhiteSpace(runtime.Message))
                        log?.Invoke(runtime.Message);
                }
                if (lifetime == null)
                    await Task.Delay(80);
                else
                    await Task.WhenAny(Task.Delay(80), lifetime);
            }
        }
        finally
        {
            lock (gate)
            {
                if (active_session == expectedSession)
                {
                    active_data = null;
                    active_session = null;
                    active_dir = null;
                    active_targets = null;
                    last_status_key = null;
                }
            }
        }
    }
}
