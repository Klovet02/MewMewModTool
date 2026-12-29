using System;
using System.IO;
using System.Reflection;
using System.Windows;
using System.Windows.Threading;
using NAudio.Wave;
using System.Runtime.Versioning;

namespace UndertaleModTool;

[SupportedOSPlatform("windows7.0")]
internal static partial class CriticalEffects
{
    private static bool GameMakerOminousActive;
    private static DispatcherTimer GameMakerOminousTimer;
    private static WaveOutEvent GameMakerOminousPlayer;
    private static MediaFoundationReader GameMakerOminousReader;
    private static string GameMakerOminousPath;

    internal static void sound_set(bool active)
    {
        if (!active)
        {
            if (!GameMakerOminousActive)
                return;
            GameMakerOminousActive = false;
            GameMakerOminousTimer?.Stop();
            ominous_stop();
            return;
        }

        if (GameMakerOminousActive)
            return;

        Dispatcher dispatcher = Application.Current?.Dispatcher;
        if (dispatcher == null)
            return;

        GameMakerOminousActive = true;
        if (GameMakerOminousTimer == null)
        {
            GameMakerOminousTimer = new DispatcherTimer(DispatcherPriority.Background, dispatcher);
            GameMakerOminousTimer.Tick += (_, _) =>
            {
                GameMakerOminousTimer.Stop();
                if (!GameMakerOminousActive)
                    return;

                if (GameMakerOminousPlayer?.PlaybackState == PlaybackState.Playing)
                {
                    GameMakerOminousTimer.Interval = TimeSpan.FromMilliseconds(180);
                    GameMakerOminousTimer.Start();
                    return;
                }

                ominous_play();
            };
        }

        ominous_play();
    }

    internal static void import_reject()
    {
        shake_once();
        ominous_play();
    }

    internal static void brick_warning(string text)
    {
        if (text?.IndexOf("THIS WILL BRICK THE DATA FILE", StringComparison.Ordinal) >= 0)
            ominous_play();
    }

    private static string ominous_path()
    {
        if (GameMakerOminousPath != null && File.Exists(GameMakerOminousPath))
            return GameMakerOminousPath;

        string directory = Path.Combine(Path.GetTempPath(), "MewMewModTool");
        Directory.CreateDirectory(directory);
        string path = Path.Combine(directory, "ominous_hell.m4a");
        using Stream embedded = typeof(CriticalEffects).Assembly.GetManifestResourceStream("MewMew.Alarm.ominous_hell.m4a");
        if (embedded == null)
            return null;

        using (FileStream output = new(path, FileMode.Create, FileAccess.Write, FileShare.Read))
            embedded.CopyTo(output);

        GameMakerOminousPath = path;
        return path;
    }

    private static void ominous_loop()
    {
        if (GameMakerOminousActive && GameMakerOminousTimer != null)
        {
            GameMakerOminousTimer.Stop();
            GameMakerOminousTimer.Interval = TimeSpan.FromMilliseconds(Random.Shared.Next(2000, 4001));
            GameMakerOminousTimer.Start();
        }
    }

    private static void ominous_play()
    {
        GameMakerOminousTimer?.Stop();
        ominous_stop();

        try
        {
            string path = ominous_path();
            if (path == null)
                return;

            var reader = new MediaFoundationReader(path);
            GameMakerOminousReader = reader;
            var player = new WaveOutEvent();
            GameMakerOminousPlayer = player;
            player.Init(reader);
            player.PlaybackStopped += (_, _) =>
            {
                Dispatcher dispatcher = Application.Current?.Dispatcher;
                if (dispatcher == null || dispatcher.HasShutdownStarted)
                    return;

                dispatcher.BeginInvoke(new Action(() =>
                {
                    if (!ReferenceEquals(GameMakerOminousPlayer, player))
                        return;
                    ominous_stop();
                }), DispatcherPriority.Background);
            };

            player.Play();
            shake_burst();
        }
        catch
        {
            ominous_stop();
        }
        finally
        {
            ominous_loop();
        }
    }

    private static void ominous_stop()
    {
        WaveOutEvent player = GameMakerOminousPlayer;
        MediaFoundationReader reader = GameMakerOminousReader;
        GameMakerOminousPlayer = null;
        GameMakerOminousReader = null;

        try { player?.Stop(); } catch { }
        try { player?.Dispose(); } catch { }
        try { reader?.Dispose(); } catch { }
    }
}
