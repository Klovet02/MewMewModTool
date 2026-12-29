using System;
using System.Windows;
using UndertaleModLib;
using UndertaleModLib.Models;

namespace UndertaleModTool;

internal static class AudacitySessions
{
    internal static event Action Changed;
    private static readonly LockOn<UndertaleSound, AudacityEditSession> sessions = new(
        session => session.Sound, (session, data, sound) => session.is_current_resource(data, sound),
        session => session.Busy, cleanup_session, TimeSpan.FromSeconds(2), false,
        notify_changed, () => Changed = null);

    internal static void initialize(Window window, Func<UndertaleData> getData) => sessions.init(window, getData);

    internal static AudacityEditSession find(UndertaleData data, UndertaleSound sound) => sessions.find(data, sound);

    internal static AudacityEditSession open(UndertaleData data, UndertaleSound sound, string executable)
    {
        var session = find(data, sound);
        if (session?.Busy == true)
            return session;
        bool created = session == null;
        if (created)
            session = sessions.open(data, sound, () => AudacityEditSession.create(data, sound));
        else if (!session.matches(data, sound))
            throw new InvalidOperationException("The sound changed after the Audacity session was opened.");
        try
        {
            AudacityInstallation.open(executable, created ? session.InputPath : session.reopen_input());
            session.Launched = true;
        }
        catch
        {
            if (created)
                sessions.retire(session, immediate: true);
            notify_changed();
            throw;
        }
        notify_changed();
        return session;
    }

    internal static void cancel(AudacityEditSession session)
    {
        if (sessions.cancel(session))
            notify_changed();
    }

    internal static void notify_changed() => Changed?.Invoke();

    private static bool cleanup_session(AudacityEditSession session)
    {
        if (session.Busy)
            return false;
        if (session.Launched)
        {
            try
            {
                if (LockOn.find("Audacity"))
                    return false;
            }
            catch
            {
                return false;
            }
        }
        session.Dispose();
        return true;
    }
}
