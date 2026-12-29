using System;
using System.IO;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Threading;
using UndertaleModLib;
using UndertaleModLib.Models;
namespace UndertaleModTool;

internal static class DiscordRichPresence
{
    private static MainWindow main;
    private static DispatcherTimer timer;
    private static CancellationTokenSource lifetime;
    private static DiscordPresenceClient.Presence desired;
    private static UndertaleData sessionData;
    private static long sessionStart;
    private static int settingsRevision;

    internal static void on_main_loaded(MainWindow window)
    {
        if (main != null)
            return;
        main = window;
        lifetime = new CancellationTokenSource();
        timer = new DispatcherTimer(DispatcherPriority.Background, window.Dispatcher)
        { Interval = TimeSpan.FromSeconds(1) };
        timer.Tick += (_, _) => Refresh();
        window.Closed += (_, _) => Shutdown();
        window.Dispatcher.ShutdownStarted += (_, _) => Shutdown();
        timer.Start();
        Refresh();
        _ = Task.Run(() => DiscordPresenceClient.RunAsync(() => Volatile.Read(ref desired), lifetime.Token));
    }

    internal static void ApplySettings()
    {
        settingsRevision++;
        Refresh();
    }

    private static void Refresh()
    {
        if (main == null || lifetime == null || lifetime.IsCancellationRequested)
            return;
        try
        {
            var settings = Settings.Instance;
            var data = main.Data;
            if (!ReferenceEquals(sessionData, data))
            {
                sessionData = data;
                sessionStart = DateTimeOffset.UtcNow.ToUnixTimeSeconds();
            }
            if (!settings.discord_presence)
            {
                Volatile.Write(ref desired, null);
                return;
            }
            string details = null;
            if (settings.DiscordShowProjectName && data != null)
            {
                string name = DiscordPresenceClient.DataName(data.GeneralInfo?.DisplayName?.Content,
                    data.GeneralInfo?.Name?.Content, main.FilePath);
                if (!string.IsNullOrWhiteSpace(name))
                    details = "Editing " + name;
            }
            string state = null;
            if (settings.discord_show_bgm && BackgroundMusic.PlayingTrackName is string music)
                state = "Listening to " + music;
            if (settings.discord_show_resource && data != null &&
                main.Selected is UndertaleNamedResource resource && !string.IsNullOrWhiteSpace(resource.Name?.Content))
                state = state == null ? resource.Name.Content : state + ": " + resource.Name.Content;
            long? start = settings.DiscordShowElapsedTime && data != null ? sessionStart : null;
            Volatile.Write(ref desired, new DiscordPresenceClient.Presence(details, state, start, settingsRevision));
        }
        catch (Exception)
        {
            Volatile.Write(ref desired, null);
        }
    }

    private static void Shutdown()
    {
        timer?.Stop();
        Volatile.Write(ref desired, null);
        lifetime?.Cancel();
    }
}
