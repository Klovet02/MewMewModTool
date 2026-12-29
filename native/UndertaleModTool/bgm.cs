using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Threading;
using System.Windows;
using System.Windows.Threading;
using NAudio.Wave;
using NAudio.Wave.SampleProviders;
using UndertaleModTool.Collaboration;

namespace UndertaleModTool;

internal static partial class BackgroundMusic
{
    private sealed class TrackSource : ISampleProvider
    {
        private readonly WaveStream reader;
        private readonly ISampleProvider source;
        private enum FadeAction
        {
            None,
            Advance,
            Suspend,
            Resume
        }

        private long fadeTotal;
        private long fadeRemaining;
        private float gain = 1f;
        private float fadeStart;
        private float fadeEnd;
        private FadeAction fadeAction;
        private long framesRead;
        private int suspensionGeneration;
        private int suspensionRequest;
        private int fadeSuspensionGeneration;
        private int completedSuspensionGeneration;
        private long pauseAfterFrame;
        private volatile bool fading;
        private volatile bool finished;
        private bool hasReadSamples;
        private int nextRequested;
        internal volatile bool LoopTrack;
        internal volatile int FadeSeconds;
        internal volatile int VolumePercent;

        internal TrackSource(WaveStream reader)
        {
            this.reader = reader;
            source = WaveExtensionMethods.ToSampleProvider(reader);
        }

        public WaveFormat WaveFormat => source.WaveFormat;

        internal bool CanSeek => !fading && !finished && Volatile.Read(ref nextRequested) == 0 &&
            Volatile.Read(ref suspensionRequest) == 0;

        internal void request_next() => Interlocked.Exchange(ref nextRequested, 1);

        internal void request_suspend() =>
            Volatile.Write(ref suspensionRequest, Interlocked.Increment(ref suspensionGeneration));

        internal void request_resume() =>
            Volatile.Write(ref suspensionRequest, -Interlocked.Increment(ref suspensionGeneration));

        internal bool fade_played(long playbackBytes)
        {
            int completed = Volatile.Read(ref completedSuspensionGeneration);
            if (completed == 0 || completed != Volatile.Read(ref suspensionGeneration))
                return false;
            uint targetBytes = unchecked((uint)(Volatile.Read(ref pauseAfterFrame) * WaveFormat.BlockAlign));
            return unchecked((int)((uint)playbackBytes - targetBytes)) >= 0;
        }

        private void begin_fade(FadeAction action, int generation = 0)
        {
            if (finished || fadeAction == FadeAction.Advance)
                return;
            fadeAction = action;
            fadeSuspensionGeneration = generation;
            fadeStart = gain;
            fadeEnd = action == FadeAction.Resume ? 1f : 0f;
            fadeTotal = fadeRemaining = (long)Math.Clamp(FadeSeconds, 0, 30) * WaveFormat.SampleRate;
            fading = fadeTotal > 0 && fadeStart != fadeEnd;
            if (!fading)
                complete_fade();
        }

        private void complete_fade()
        {
            gain = fadeEnd;
            fading = false;
            if (fadeAction == FadeAction.Advance)
                finished = true;
            else if (fadeAction == FadeAction.Suspend)
            {
                Volatile.Write(ref pauseAfterFrame, framesRead);
                Volatile.Write(ref completedSuspensionGeneration, fadeSuspensionGeneration);
            }
            else
                fadeAction = FadeAction.None;
        }

        public int Read(float[] buffer, int offset, int count)
        {
            if (finished)
                return 0;
            int channels = WaveFormat.Channels;
            int total = 0;
            bool resetWithoutSamples = false;
            if (Interlocked.Exchange(ref nextRequested, 0) != 0)
                begin_fade(FadeAction.Advance);
            int suspension = Interlocked.Exchange(ref suspensionRequest, 0);
            if (suspension != 0)
                begin_fade(suspension > 0 ? FadeAction.Suspend : FadeAction.Resume, Math.Abs(suspension));
            while (!finished && total < count)
            {
                int requested = count - total;
                if (fading)
                    requested = (int)Math.Min(requested, fadeRemaining * channels);
                requested -= requested % channels;
                if (requested == 0)
                    break;
                int read = source.Read(buffer, offset + total, requested);
                if (read == 0)
                {
                    if (!hasReadSamples || resetWithoutSamples || reader.Length <= 0)
                        throw new InvalidDataException("The music file did not produce audio samples.");
                    if (!LoopTrack && fadeAction != FadeAction.Suspend && fadeAction != FadeAction.Advance)
                        begin_fade(FadeAction.Advance);
                    if (finished)
                        break;
                    reader.Position = 0;
                    resetWithoutSamples = true;
                    continue;
                }
                resetWithoutSamples = false;
                hasReadSamples = true;
                float volume = Math.Clamp(VolumePercent, 0, 100) / 100f;
                int start = offset + total;
                for (int i = 0; i < read; i++)
                {
                    float sampleGain = fading
                        ? fadeEnd + (fadeStart - fadeEnd) * ((float)Math.Max(0, fadeRemaining - i / channels) / fadeTotal)
                        : gain;
                    buffer[start + i] *= volume * sampleGain;
                }
                total += read;
                int frames = read / channels;
                framesRead += frames;
                if (fading)
                {
                    fadeRemaining -= frames;
                    if (fadeRemaining <= 0)
                        complete_fade();
                    else
                        gain = fadeEnd + (fadeStart - fadeEnd) * ((float)fadeRemaining / fadeTotal);
                }
            }
            return total;
        }
    }

    private static readonly HashSet<string> FailedPaths = new(StringComparer.OrdinalIgnoreCase);
    private static Dispatcher dispatcher;
    private static Mutex playbackLease;
    private static DispatcherTimer playbackRetry;
    private static DispatcherTimer suspensionFadeTimer;
    private static bool suspensionFadeRequested;
    private static bool shuttingDown;
    private static int activeTempRuns;
    private static bool manuallyPaused;
    private static bool SuspendedForTempRun => activeTempRuns > 0 && Settings.Instance.bgm_fade_on_run;
    private static bool ShouldPause => manuallyPaused || SuspendedForTempRun;
    internal static bool IsPlaying => output?.PlaybackState == PlaybackState.Playing;
    internal static bool CanTogglePlayback => Settings.Instance.BackgroundMusicEnabled && !SuspendedForTempRun &&
        (manuallyPaused || provider != null);
    internal static bool CanChangeTrack => Settings.Instance.BackgroundMusicEnabled && !SuspendedForTempRun;
    private static WaveOutEvent output;
    private static WaveStream reader;
    private static TrackSource provider;
    private static TimeSpan playbackOffset;
    private static string currentPath;
    private static string requestedPath;
    private static readonly MusicPlaybackHistory playbackHistory = new();
    private static int requestedHistoryPosition = -1;
    internal static string SelectedTrackPath => requestedPath ?? (provider != null ? currentPath : null);
    internal readonly record struct PlaybackPosition(object Identity, TimeSpan Position, TimeSpan Duration, bool CanSeek);

    internal static PlaybackPosition get_position()
    {
        if (output == null || reader == null || provider == null)
            return default;
        TimeSpan duration = reader.TotalTime;
        TimeSpan position = playbackOffset;
        try
        {
            double seconds = playbackOffset.TotalSeconds + output.GetPosition() / (double)provider.WaveFormat.AverageBytesPerSecond;
            if (duration > TimeSpan.Zero && seconds >= duration.TotalSeconds)
                seconds %= duration.TotalSeconds;
            position = TimeSpan.FromSeconds(Math.Max(0, seconds));
        }
        catch (Exception ex)
        {
            error_log.Report(nameof(get_position) + ": ", ex);
        }
        bool canSeek = provider.CanSeek && requestedPath == null && !SuspendedForTempRun &&
            Settings.Instance.BackgroundMusicEnabled && (IsPlaying || manuallyPaused);
        return new PlaybackPosition(provider, position, duration, canSeek);
    }

    internal static void seek(object identity, TimeSpan position)
    {
        if (identity == null || !ReferenceEquals(identity, provider) || shuttingDown || !get_position().CanSeek)
            return;
        string path = currentPath;
        try
        {
            if (!Settings.Instance.bgm_playlists.filter(Folder, new[] { path }).Any())
                return;
            release();
            start_track(path, position);
        }
        catch (Exception ex)
        {
            release();
            FailedPaths.Add(path);
            error_log.Report("Background music playback: ", ex, showInOutput: true);
            start_next();
        }
    }

    internal static event Action TrackSelectionChanged;
    internal static string PlayingTrackName => output?.PlaybackState == PlaybackState.Playing
        ? Path.GetFileNameWithoutExtension(currentPath) : null;
    internal static string PlayingTrackContributor => output?.PlaybackState == PlaybackState.Playing
        ? SharedMusicLibrary.ContributorForTrack(currentPath) : null;
    private static string Folder => Path.Combine(Program.GetExecutableDirectory(), "Music");

    internal static string[] library_tracks() =>
        MusicPlaylist.order(Enumerable.Concat(
            Directory.Exists(Folder) ? Directory.EnumerateFiles(Folder) : Array.Empty<string>(),
            SharedMusicLibrary.PlayableTracks()));

    internal static string[] available_tracks() => Settings.Instance.bgm_playlists.filter(Folder, library_tracks());

    internal static string playlist_track_key(string path) => PlaylistState.track_key(Folder, path);

    internal static void set_playlists(PlaylistState state)
    {
        var normalized = PlaylistState.clean(state);
        Settings.Instance.bgm_playlists = normalized;
        Settings.Save();
        refresh_playlist();
    }

    private static void refresh_playlist()
    {
        if (dispatcher == null || dispatcher.HasShutdownStarted || shuttingDown)
            return;
        try
        {
            string[] paths = available_tracks();
            bool Contains(string path) => paths.Contains(path, StringComparer.OrdinalIgnoreCase);
            if (!Contains(requestedPath))
            {
                requestedPath = null;
                requestedHistoryPosition = -1;
            }
            FailedPaths.Clear();
            if (provider != null && !Contains(currentPath))
                advance_track();
            else if (provider == null)
                apply_settings();
        }
        catch (Exception ex)
        {
            error_log.Report("Background music playlist: ", ex, showInOutput: true);
        }
        finally
        {
            notify_selection();
        }
    }

    internal static bool is_personal_track(string path) =>
        string.Equals(Path.GetDirectoryName(path), Folder, StringComparison.OrdinalIgnoreCase);

    private static void notify_selection()
    {
        if (dispatcher == null || dispatcher.HasShutdownStarted || shuttingDown || TrackSelectionChanged == null)
            return;
        dispatcher.BeginInvoke(new Action(() =>
        {
            try
            {
                TrackSelectionChanged?.Invoke();
            }
            catch (Exception ex)
            {
                error_log.Report("Background music track selector: ", ex);
            }
        }), DispatcherPriority.Background);
    }

    internal static void on_main_loaded(MainWindow main)
    {
        if (dispatcher != null)
            return;
        dispatcher = main.Dispatcher;
        dispatcher.ShutdownStarted += (_, _) => shut_down();
        main.Closed += (_, _) => shut_down();
        apply_settings();
        SharedMusicLibrary.SyncOnStartup();
    }

    internal static void shared_library_changed()
    {
        if (dispatcher == null || dispatcher.HasShutdownStarted || shuttingDown)
            return;
        dispatcher.BeginInvoke(new Action(() =>
        {
            if (!string.IsNullOrEmpty(Settings.Instance.bgm_playlists.SelectedId))
                refresh_playlist();
            else
            {
                FailedPaths.Clear();
                if (provider == null)
                    apply_settings();
                notify_selection();
            }
        }), DispatcherPriority.Background);
    }

    private static void shut_down()
    {
        shuttingDown = true;
        HideNowPlaying();
        release();
        release_lease();
    }

    internal static void temp_run_started() => change_run_count(1);
    internal static void temp_run_ended() => change_run_count(-1);

    private static void change_run_count(int delta)
    {
        if (dispatcher == null || dispatcher.HasShutdownStarted)
            return;
        if (!dispatcher.CheckAccess())
        {
            dispatcher.BeginInvoke(new Action(() => change_run_count(delta)));
            return;
        }
        if (shuttingDown)
            return;
        bool wasSuspended = SuspendedForTempRun;
        activeTempRuns = Math.Max(0, activeTempRuns + delta);
        if (wasSuspended != SuspendedForTempRun)
        {
            try
            {
                if (SuspendedForTempRun)
                    HideNowPlaying();
                apply_settings();
            }
            catch (Exception ex)
            {
                error_log.Report(nameof(BackgroundMusic) + ": ", ex);
            }
        }
    }

    internal static void apply_settings()
    {
        if (dispatcher == null || dispatcher.HasShutdownStarted || shuttingDown)
            return;
        var settings = Settings.Instance;
        if (!settings.bgm_now_playing)
            HideNowPlaying();
        if (!settings.BackgroundMusicEnabled)
        {
            HideNowPlaying();
            release();
            release_lease();
            currentPath = null;
            requestedPath = null;
            requestedHistoryPosition = -1;
            playbackHistory.clear();
            manuallyPaused = false;
            FailedPaths.Clear();
            notify_selection();
            return;
        }
        if (provider != null)
        {
            provider.LoopTrack = settings.BackgroundMusicMode == BackgroundMusicMode.LoopTrack;
            provider.FadeSeconds = settings.bgm_fade_sec;
            provider.VolumePercent = settings.BackgroundMusicVolume;
            apply_pause();
            return;
        }
        if (SuspendedForTempRun)
        {
            playbackRetry?.Stop();
            return;
        }
        FailedPaths.Clear();
        start_next();
    }

    internal static void toggle_playback()
    {
        if (dispatcher == null || dispatcher.HasShutdownStarted || shuttingDown || !CanTogglePlayback)
            return;
        manuallyPaused = !manuallyPaused;
        apply_settings();
    }

    private static void apply_pause()
    {
        if (output == null)
            return;
        try
        {
            if (manuallyPaused)
            {
                suspensionFadeTimer?.Stop();
                if (IsPlaying)
                    output.Pause();
                HideNowPlaying();
            }
            else if (SuspendedForTempRun)
            {
                HideNowPlaying();
                if (IsPlaying && !suspensionFadeRequested)
                {
                    suspensionFadeRequested = true;
                    provider.request_suspend();
                    if (suspensionFadeTimer == null)
                    {
                        suspensionFadeTimer = new DispatcherTimer(DispatcherPriority.Background, dispatcher)
                        {
                            Interval = TimeSpan.FromMilliseconds(25)
                        };
                        suspensionFadeTimer.Tick += (_, _) => pause_after_fade();
                    }
                    suspensionFadeTimer.Start();
                }
            }
            else
            {
                suspensionFadeTimer?.Stop();
                if (suspensionFadeRequested)
                {
                    suspensionFadeRequested = false;
                    provider.request_resume();
                }
                if (!IsPlaying)
                    output.Play();
            }
        }
        catch (Exception ex)
        {
            playback_failed(ex);
        }
        notify_selection();
    }

    private static void pause_after_fade()
    {
        if (!SuspendedForTempRun || !suspensionFadeRequested || !IsPlaying || provider == null)
        {
            suspensionFadeTimer?.Stop();
            return;
        }
        try
        {
            if (!provider.fade_played(output.GetPosition()))
                return;
            suspensionFadeTimer?.Stop();
            output.Pause();
        }
        catch (Exception ex)
        {
            playback_failed(ex);
        }
        notify_selection();
    }

    private static void playback_failed(Exception ex)
    {
        FailedPaths.Add(currentPath);
        release();
        error_log.Report("Background music playback: ", ex, showInOutput: true);
        if (!ShouldPause)
            start_next();
    }

    private static void advance_track()
    {
        if (provider != null && !ShouldPause)
            provider.request_next();
        else
        {
            release();
            start_next();
        }
    }

    internal static void next()
    {
        if (!Settings.Instance.BackgroundMusicEnabled || dispatcher == null ||
            dispatcher.HasShutdownStarted || shuttingDown || SuspendedForTempRun)
            return;
        try
        {
            int position = playbackHistory.find(available_tracks(), true);
            requestedPath = playbackHistory.at(position);
            requestedHistoryPosition = position;
            FailedPaths.Clear();
            advance_track();
            notify_selection();
        }
        catch (Exception ex)
        {
            error_log.Report("Background music history: ", ex, showInOutput: true);
        }
    }

    internal static bool can_previous(IEnumerable<string> paths) => CanChangeTrack &&
        requestedPath == null && playbackHistory.find(paths, false) >= 0;

    internal static void previous()
    {
        if (dispatcher == null || dispatcher.HasShutdownStarted || shuttingDown || !CanChangeTrack || requestedPath != null)
            return;
        try
        {
            int position = playbackHistory.find(available_tracks(), false);
            if (position < 0)
                return;
            requestedPath = playbackHistory.at(position);
            requestedHistoryPosition = position;
            FailedPaths.Clear();
            advance_track();
            notify_selection();
        }
        catch (Exception ex)
        {
            error_log.Report("Background music history: ", ex, showInOutput: true);
        }
    }

    internal static void play_track(string path)
    {
        if (!Settings.Instance.BackgroundMusicEnabled || dispatcher == null ||
            dispatcher.HasShutdownStarted || shuttingDown || SuspendedForTempRun)
            return;
        try
        {
            string available = available_tracks().FirstOrDefault(candidate =>
                string.Equals(candidate, path, StringComparison.OrdinalIgnoreCase));
            if (available == null || string.Equals(available, SelectedTrackPath, StringComparison.OrdinalIgnoreCase))
                return;
            requestedPath = available;
            requestedHistoryPosition = -1;
            FailedPaths.Clear();
            advance_track();
            notify_selection();
        }
        catch (Exception ex)
        {
            error_log.Report("Background music track selector: ", ex, showInOutput: true);
        }
    }

    internal static void open_folder()
    {
        try
        {
            Directory.CreateDirectory(Folder);
            Process.Start(new ProcessStartInfo(Folder) { UseShellExecute = true });
        }
        catch (Exception ex)
        {
            error_log.Report("Background music folder: ", ex, showInOutput: true);
        }
    }

    private static bool claim_playback()
    {
        if (playbackLease != null)
            return true;

        playbackLease = InstanceThemes.Claim(@"Local\MewMewModTool.BackgroundMusic.", out _, 1);
        if (playbackLease != null)
        {
            playbackRetry?.Stop();
            return true;
        }

        if (playbackRetry == null)
        {
            playbackRetry = new DispatcherTimer(DispatcherPriority.Background, dispatcher) { Interval = TimeSpan.FromSeconds(1) };
            playbackRetry.Tick += (_, _) => start_next();
        }
        playbackRetry.Start();
        return false;
    }

    private static void release_lease()
    {
        playbackRetry?.Stop();
        playbackLease?.Dispose();
        playbackLease = null;
    }

    private static void start_next()
    {
        if (!Settings.Instance.BackgroundMusicEnabled || dispatcher == null ||
            dispatcher.HasShutdownStarted || shuttingDown || SuspendedForTempRun)
            return;
        try
        {
            if (!claim_playback())
                return;
            Directory.CreateDirectory(Folder);
            var ordered = available_tracks();
            var candidates = MusicPlaylist.candidates(ordered, currentPath,
                Settings.Instance.BackgroundMusicMode, Random.Shared, requestedPath);
            int historyPosition = requestedHistoryPosition;
            string historyPath = requestedPath;
            requestedPath = null;
            requestedHistoryPosition = -1;
            foreach (string path in candidates)
            {
                if (FailedPaths.Contains(path))
                    continue;
                try
                {
                    start_track(path, TimeSpan.Zero);
                    playbackHistory.record(path, string.Equals(path, historyPath, StringComparison.OrdinalIgnoreCase) ? historyPosition : -1);
                    return;
                }
                catch (Exception ex)
                {
                    release();
                    FailedPaths.Add(path);
                    error_log.Report("Background music playback: ", ex, showInOutput: true);
                }
            }
        }
        catch (Exception ex)
        {
            release();
            error_log.Report("Background music playlist: ", ex, showInOutput: true);
        }
        finally
        {
            if (playbackLease != null && provider == null && !SuspendedForTempRun)
                release_lease();
            if (provider == null)
                notify_selection();
        }
    }

    private static void start_track(string path, TimeSpan position)
    {
        string extension = Path.GetExtension(path).ToLowerInvariant();
        reader = extension == ".m4a"
            ? new MediaFoundationReader(path)
            : SoundAudioSource.open_reader(path, extension);
        if (reader.TotalTime <= TimeSpan.Zero)
            throw new InvalidDataException();
        if (position > TimeSpan.Zero)
        {
            reader.CurrentTime = TimeSpan.FromTicks(Math.Clamp(position.Ticks, 0L,
                Math.Max(0L, reader.TotalTime.Ticks - TimeSpan.TicksPerMillisecond)));
            if (reader.Position >= reader.Length)
                reader.Position = Math.Max(0, reader.Length - reader.WaveFormat.BlockAlign);
        }
        playbackOffset = reader.CurrentTime;
        var settings = Settings.Instance;
        provider = new TrackSource(reader)
        {
            LoopTrack = settings.BackgroundMusicMode == BackgroundMusicMode.LoopTrack,
            FadeSeconds = settings.bgm_fade_sec,
            VolumePercent = settings.BackgroundMusicVolume
        };
        var player = new WaveOutEvent { DesiredLatency = 400 };
        output = player;
        player.Init(new SampleToWaveProvider(provider));
        player.PlaybackStopped += (_, e) =>
        {
            if (dispatcher.HasShutdownStarted || dispatcher.HasShutdownFinished)
                return;
            dispatcher.BeginInvoke(new Action(() =>
            {
                if (!ReferenceEquals(output, player))
                    return;
                release();
                if (e.Exception == null)
                    FailedPaths.Clear();
                else
                {
                    FailedPaths.Add(path);
                    error_log.Report("Background music playback: ", e.Exception, showInOutput: true);
                }
                start_next();
            }), DispatcherPriority.Background);
        };
        string previousPath = currentPath;
        currentPath = path;
        if (!ShouldPause)
            player.Play();
        notify_selection();
        if (!ShouldPause && Settings.Instance.bgm_now_playing &&
            !string.Equals(previousPath, path, StringComparison.OrdinalIgnoreCase))
            ShowNowPlaying(Path.GetFileName(path), SharedMusicLibrary.ContributorForTrack(path));
    }

    private static void release()
    {
        suspensionFadeTimer?.Stop();
        suspensionFadeRequested = false;
        WaveOutEvent player = output;
        WaveStream input = reader;
        output = null;
        reader = null;
        provider = null;
        playbackOffset = TimeSpan.Zero;
        try
        {
            player?.Stop();
        }
        catch (Exception ex)
        {
            error_log.Report("Background music stop: ", ex);
        }
        try
        {
            player?.Dispose();
        }
        catch (Exception ex)
        {
            error_log.Report("Background music dispose: ", ex);
        }
        try
        {
            input?.Dispose();
        }
        catch (Exception ex)
        {
            error_log.Report("Background music reader dispose: ", ex);
        }
    }
}
