using System;
using System.IO;
using System.Windows.Threading;
using NAudio.Wave;

namespace UndertaleModTool;

internal sealed class SoundEditorPlayback : IDisposable
{
    private sealed class LoopSampleStream : IWaveProvider
    {
        private readonly WaveStream reader;
        internal volatile bool Loop;

        internal LoopSampleStream(WaveStream reader)
        {
            this.reader = reader;
        }

        public WaveFormat WaveFormat => reader.WaveFormat;

        public int Read(byte[] buffer, int offset, int count)
        {
            int total = 0;
            bool resetWithoutSamples = false;
            while (total < count)
            {
                int read = reader.Read(buffer, offset + total, count - total);
                if (read > 0)
                {
                    total += read;
                    resetWithoutSamples = false;
                    continue;
                }
                if (!Loop || resetWithoutSamples || reader.Length == 0)
                    break;
                reader.Position = 0;
                resetWithoutSamples = true;
            }
            return total;
        }
    }

    private readonly SoundAudioSource source;
    private readonly string name;
    private readonly Dispatcher dispatcher;
    private WaveOutEvent player;
    private WaveStream reader;
    private LoopSampleStream provider;
    private string temporaryPath;
    private TimeSpan duration;
    private TimeSpan offset;
    private bool loop;
    private float volume = 1f;
    private bool disposed;

    internal event Action Changed;
    internal event Action<Exception> Failed;

    internal SoundEditorPlayback(SoundAudioSource source, string name, TimeSpan duration, Dispatcher dispatcher)
    {
        this.source = source ?? throw new ArgumentNullException(nameof(source));
        this.name = name;
        this.duration = duration;
        this.dispatcher = dispatcher ?? throw new ArgumentNullException(nameof(dispatcher));
    }

    internal TimeSpan Duration => duration;
    internal bool IsPlaying => player?.PlaybackState == PlaybackState.Playing;

    internal TimeSpan Position
    {
        get
        {
            if (player == null || reader == null)
                return offset;
            try
            {
                double seconds = offset.TotalSeconds +
                    player.GetPosition() / (double)reader.WaveFormat.AverageBytesPerSecond;
                if (duration > TimeSpan.Zero)
                {
                    if (loop && seconds >= duration.TotalSeconds)
                        seconds %= duration.TotalSeconds;
                    else
                        seconds = Math.Min(seconds, duration.TotalSeconds);
                }
                return TimeSpan.FromSeconds(Math.Max(0, seconds));
            }
            catch
            {
                return offset;
            }
        }
    }

    internal bool Loop
    {
        get => loop;
        set
        {
            if (loop == value)
                return;
            TimeSpan position = Position;
            bool wasPlaying = IsPlaying;
            bool hadPlayer = player != null;
            loop = value;
            if (hadPlayer)
            {
                release_output();
                offset = position;
                if (wasPlaying)
                    play();
                else
                    Changed?.Invoke();
            }
        }
    }

    internal float Volume
    {
        get => volume;
        set
        {
            volume = Math.Clamp(value, 0f, 1f);
            if (player != null)
                player.Volume = volume;
        }
    }

    internal void play()
    {
        ObjectDisposedException.ThrowIf(disposed, this);
        if (IsPlaying)
            return;
        try
        {
            if (player?.PlaybackState == PlaybackState.Paused)
            {
                player.Play();
                Changed?.Invoke();
                return;
            }

            release_output();
            string path = source.preview_path(name, out bool temporary);
            temporaryPath = temporary ? path : null;
            reader = SoundAudioSource.open_reader(path, source.Extension);
            duration = reader.TotalTime;
            if (duration <= TimeSpan.Zero)
                throw new InvalidDataException();
            if (offset >= duration)
                offset = TimeSpan.Zero;
            reader.CurrentTime = offset;
            offset = reader.CurrentTime;
            provider = new LoopSampleStream(reader) { Loop = loop };
            var output = new WaveOutEvent { DesiredLatency = 100 };
            player = output;
            output.Init(provider);
            output.Volume = volume;
            output.PlaybackStopped += (_, e) =>
            {
                if (dispatcher.HasShutdownStarted || dispatcher.HasShutdownFinished)
                    return;
                dispatcher.BeginInvoke(new Action(() =>
                {
                    if (disposed || !ReferenceEquals(player, output))
                        return;
                    release_output();
                    offset = e.Exception == null ? duration : TimeSpan.Zero;
                    Changed?.Invoke();
                    if (e.Exception != null)
                        Failed?.Invoke(e.Exception);
                }), DispatcherPriority.Normal);
            };
            output.Play();
            Changed?.Invoke();
        }
        catch
        {
            release_output();
            offset = TimeSpan.Zero;
            Changed?.Invoke();
            throw;
        }
    }

    internal void pause()
    {
        if (IsPlaying)
        {
            player.Pause();
            Changed?.Invoke();
        }
    }

    internal void seek(TimeSpan position)
    {
        ObjectDisposedException.ThrowIf(disposed, this);
        bool wasPlaying = IsPlaying;
        release_output();
        offset = TimeSpan.FromTicks(Math.Clamp(position.Ticks, 0L, Math.Max(0L, duration.Ticks)));
        if (wasPlaying && offset < duration)
            play();
        else
            Changed?.Invoke();
    }

    internal void stop()
    {
        release_output();
        offset = TimeSpan.Zero;
        Changed?.Invoke();
    }

    private void release_output()
    {
        WaveOutEvent output = player;
        WaveStream input = reader;
        string path = temporaryPath;
        player = null;
        reader = null;
        provider = null;
        temporaryPath = null;
        try { output?.Stop(); } catch { }
        try { output?.Dispose(); } catch { }
        try { input?.Dispose(); } catch { }
        if (!string.IsNullOrWhiteSpace(path))
        {
            try { File.Delete(path); } catch { }
        }
    }

    public void Dispose()
    {
        if (disposed)
            return;
        disposed = true;
        release_output();
        Changed = null;
        Failed = null;
    }
}
