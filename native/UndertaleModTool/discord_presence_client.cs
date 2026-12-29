using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.IO.Pipes;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;

internal static class DiscordPresenceClient
{
    internal const string ApplicationId = "1576260297918906639";
    internal sealed record Presence(string Details, string State, long? Start, int SettingsRevision);
    private sealed record Frame(int Opcode, byte[] Payload);

    internal static string DataName(string displayName, string gameName, string path)
    {
        string name = string.IsNullOrWhiteSpace(displayName) ? gameName : displayName;
        if (string.IsNullOrWhiteSpace(name))
            return Path.GetFileNameWithoutExtension(path);
        if (name.Contains("DELTARUNE", StringComparison.OrdinalIgnoreCase) ||
            (gameName?.Contains("DELTARUNE", StringComparison.OrdinalIgnoreCase) ?? false))
        {
            string directory = Path.GetFileName(Path.GetDirectoryName(path ?? "") ?? "");
            var chapter = Regex.Match(directory, @"^chapter(\d+)_windows$", RegexOptions.IgnoreCase);
            if (chapter.Success)
                return "DELTARUNE Chapter " + chapter.Groups[1].Value;
        }
        return name;
    }

    internal static string Limit(string value)
    {
        if (string.IsNullOrWhiteSpace(value))
            return null;
        var result = new StringBuilder();
        int bytes = 0;
        foreach (Rune rune in value.Trim().EnumerateRunes())
        {
            if (Rune.IsControl(rune))
                continue;
            if (bytes + rune.Utf8SequenceLength > 128)
                break;
            result.Append(rune.ToString());
            bytes += rune.Utf8SequenceLength;
        }
        return result.Length == 0 ? null : result.ToString();
    }

    internal static byte[] ActivityPayload(Presence presence, int processId, string nonce)
    {
        Dictionary<string, object> activity = null;
        if (presence != null)
        {
            activity = new Dictionary<string, object>();
            if (Limit(presence.Details) is string details)
                activity["details"] = details;
            if (Limit(presence.State) is string state)
                activity["state"] = state;
            if (presence.Start.HasValue)
                activity["timestamps"] = new { start = presence.Start.Value };
        }
        return JsonSerializer.SerializeToUtf8Bytes(new
        {
            cmd = "SET_ACTIVITY",
            args = new { pid = processId, activity },
            nonce
        });
    }

    internal static async Task RunAsync(Func<Presence> desired, CancellationToken stop,
        string pipePrefix = "discord-ipc-", int refreshSeconds = 15)
    {
        while (!stop.IsCancellationRequested)
        {
            try
            {
                if (desired() == null)
                {
                    await Task.Delay(500, stop);
                    continue;
                }
                using var pipe = await ConnectAsync(pipePrefix, stop);
                if (pipe != null)
                    await RunSessionAsync(pipe, desired, stop, refreshSeconds);
                await Task.Delay(2000, stop);
            }
            catch (OperationCanceledException) when (stop.IsCancellationRequested)
            {
                return;
            }
            catch (Exception)
            {
                try { await Task.Delay(5000, stop); }
                catch (OperationCanceledException) { return; }
            }
        }
    }

    private static async Task<NamedPipeClientStream> ConnectAsync(string prefix, CancellationToken stop)
    {
        for (int i = 0; i < 10; i++)
        {
            var pipe = new NamedPipeClientStream(".", prefix + i, PipeDirection.InOut, PipeOptions.Asynchronous);
            try
            {
                await pipe.ConnectAsync(150, stop);
                return pipe;
            }
            catch (TimeoutException) { pipe.Dispose(); }
            catch { pipe.Dispose(); throw; }
        }
        return null;
    }

    private static async Task RunSessionAsync(Stream pipe, Func<Presence> desired,
        CancellationToken stop, int refreshSeconds)
    {
        using var session = CancellationTokenSource.CreateLinkedTokenSource(stop);
        var token = session.Token;
        Task<Frame> read = null;
        try
        {
            using (var timeout = CancellationTokenSource.CreateLinkedTokenSource(token))
            {
                timeout.CancelAfter(TimeSpan.FromSeconds(5));
                await WriteFrameAsync(pipe, 0, JsonSerializer.SerializeToUtf8Bytes(new
                { v = 1, client_id = ApplicationId }), timeout.Token);
                Frame ready = await ReadFrameAsync(pipe, timeout.Token);
                using var json = JsonDocument.Parse(ready.Payload);
                if (ready.Opcode != 1 || !json.RootElement.TryGetProperty("evt", out var evt) ||
                    evt.GetString() != "READY")
                    return;
            }
            Presence sent = null;
            long lastUpdate = 0;
            read = ReadFrameAsync(pipe, token);
            while (!token.IsCancellationRequested)
            {
                Presence next = desired();
                if (next == null)
                {
                    if (sent != null)
                        await SendActivityAsync(pipe, null, token);
                    return;
                }
                if (sent != null && sent.SettingsRevision != next.SettingsRevision)
                {
                    await SendActivityAsync(pipe, null, token);
                    return;
                }
                if (next != sent && (sent == null ||
                    Stopwatch.GetElapsedTime(lastUpdate).TotalSeconds >= refreshSeconds))
                {
                    await SendActivityAsync(pipe, next, token);
                    sent = next;
                    lastUpdate = Stopwatch.GetTimestamp();
                }
                if (await Task.WhenAny(read, Task.Delay(500, token)) != read)
                    continue;
                Frame frame = await read;
                if (frame.Opcode == 2)
                    return;
                if (frame.Opcode == 3)
                    await WriteBoundedAsync(pipe, 4, frame.Payload, token);
                else if (frame.Opcode == 1)
                {
                    using var json = JsonDocument.Parse(frame.Payload);
                    if (json.RootElement.TryGetProperty("evt", out var evt) && evt.GetString() == "ERROR")
                        return;
                }
                read = ReadFrameAsync(pipe, token);
            }
        }
        finally
        {
            session.Cancel();
            if (read != null)
            {
                try { await read; }
                catch (Exception) { }
            }
        }
    }

    private static Task SendActivityAsync(Stream pipe, Presence presence, CancellationToken token) =>
        WriteBoundedAsync(pipe, 1, ActivityPayload(presence, Environment.ProcessId, Guid.NewGuid().ToString("N")), token);

    private static async Task WriteBoundedAsync(Stream stream, int opcode, byte[] payload, CancellationToken token)
    {
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(token);
        timeout.CancelAfter(TimeSpan.FromSeconds(5));
        await WriteFrameAsync(stream, opcode, payload, timeout.Token);
    }

    private static async Task WriteFrameAsync(Stream stream, int opcode, byte[] payload, CancellationToken token)
    {
        byte[] frame = new byte[8 + payload.Length];
        BinaryPrimitives.WriteInt32LittleEndian(frame, opcode);
        BinaryPrimitives.WriteInt32LittleEndian(frame.AsSpan(4), payload.Length);
        payload.CopyTo(frame, 8);
        await stream.WriteAsync(frame, token);
        await stream.FlushAsync(token);
    }

    private static async Task<Frame> ReadFrameAsync(Stream stream, CancellationToken token)
    {
        byte[] header = new byte[8];
        await stream.ReadExactlyAsync(header, token);
        int size = BinaryPrimitives.ReadInt32LittleEndian(header.AsSpan(4));
        if (size < 0 || size > 1024 * 1024)
            throw new InvalidDataException();
        byte[] payload = new byte[size];
        await stream.ReadExactlyAsync(payload, token);
        return new Frame(BinaryPrimitives.ReadInt32LittleEndian(header), payload);
    }
}
