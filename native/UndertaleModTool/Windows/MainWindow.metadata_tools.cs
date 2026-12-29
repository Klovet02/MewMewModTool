using System.IO;
using System.Windows;

namespace UndertaleModTool;

public partial class MainWindow
{
    private void refresh_metadata_tools(object sender, RoutedEventArgs e)
    {
        CleanMenu.IsEnabled = Data != null && can_read_editor_metadata;
        FlagListMenu.IsEnabled = Data != null && can_read_editor_metadata;
        PlotListMenu.IsEnabled = can_read_editor_metadata && PlotDescriptionMetadata.SupportsPlotList(Data);
        LocalizationEditorMenu.IsEnabled = can_read_editor_metadata && has_localization_files();
        HeldColorsMenu.Visibility = Settings.Instance?.show_held_colors == true ? Visibility.Visible : Visibility.Collapsed;
    }

    private async void run_clean(object sender, RoutedEventArgs e)
    {
        if (Data == null || !can_read_editor_metadata)
            return;
        string path = Path.Combine(ExePath, "MewMewTools", "MewMew Clean.csx");
        if (File.Exists(path))
            await RunScript(path);
        else
            this.ShowError("The script file doesn't exist.");
    }

    private void show_flag_list(object sender, RoutedEventArgs e) => FlagListWindow.show(this);

    private void show_plot_list(object sender, RoutedEventArgs e) => PlotDescriptionMetadata.show(this);
}
