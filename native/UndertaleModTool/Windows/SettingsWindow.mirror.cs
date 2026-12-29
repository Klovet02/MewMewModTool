using System.Windows;

namespace UndertaleModTool;

public partial class SettingsWindow
{
    public bool save_win_backup
    {
        get => Settings.Instance.save_win_backup;
        set
        {
            if (Settings.Instance.save_win_backup == value)
                return;
            Settings.Instance.save_win_backup = value;
            Settings.Save();
        }
    }

    private void ConfigureWinMirror_Click(object sender, RoutedEventArgs e) =>
        NativeSettingsDialogs.show_mirror_settings(this);
}
