using System;
using System.IO;
using System.Windows;
using Microsoft.Win32;
using UndertaleModTool.Collaboration;

namespace UndertaleModTool
{
    public partial class MainWindow
    {
        internal bool can_configure_collaboration() => PrivateConfiguration.PrivateMode &&
            WinTracking.Available && Project == null && Data != null && CanSafelySave && !Data.IsYYC() &&
            !Data.UnsupportedBytecodeVersion && !Data.ToolInfo.rollback_failed &&
            !string.IsNullOrWhiteSpace(FilePath) && File.Exists(FilePath) &&
            string.Equals(Path.GetExtension(FilePath), ".win", StringComparison.OrdinalIgnoreCase) &&
            !WinEditorSafety.has_pending_changes(this) && GitCollaborationWindow.can_configure_workspace();

        private void refresh_collaboration_menu(object sender, RoutedEventArgs e)
        {
            if (!ReferenceEquals(e.Source, CollaborationMenu))
                return;
            bool open = can_configure_collaboration();
            CollaborationEnabled.IsChecked = WinTracking.IsEnabled(FilePath);
            CollaborationEnabled.IsEnabled = open;
            CollaborationWorkspace.IsEnabled = open;
            CollaborationExport.IsEnabled = open && CollaborationEnabled.IsChecked;
            CollaborationReview.IsEnabled = open && CollaborationEnabled.IsChecked;
        }

        private string select_git_workspace(string current)
        {
            var picker = new OpenFolderDialog
            {
                Title = "Select this data file's collaboration project folder"
            };
            if (!string.IsNullOrWhiteSpace(current) && Directory.Exists(current))
                picker.InitialDirectory = current;
            if (picker.ShowDialog(this) != true)
                return null;
            return GitCollaborationWindow.PrepareWorkspace(this, picker.FolderName);
        }

        private void toggle_collaboration(object sender, RoutedEventArgs e)
        {
            configure_collaboration(CollaborationEnabled.IsChecked, false);
        }

        private void select_collaboration_workspace(object sender, RoutedEventArgs e)
        {
            configure_collaboration(true, true);
        }

        private void configure_collaboration(bool desired, bool chooseWorkspace)
        {
            string path = FilePath;
            var data = Data;
            try
            {
                if (!can_configure_collaboration())
                    return;
                string selected = WinTracking.GetWorkspace(path);
                if (desired && (chooseWorkspace || string.IsNullOrWhiteSpace(selected)))
                {
                    selected = select_git_workspace(selected);
                    if (selected == null)
                        return;
                }
                if (!ReferenceEquals(Data, data) || FilePath != path || !can_configure_collaboration())
                    return;
                if (desired)
                    WinTracking.VerifyOpenWinBaseline(data, selected);
                GitCollaborationWindow.close_workspace();
                WinTracking.SetEnabled(path, desired, desired ? selected : null);
                if (desired)
                    AssetRenameTracking.Observe(data, path);
                AssetBrowserCollaborationStatus.RequestRefresh();
            }
            catch (Exception ex)
            {
                MessageBoxExtensions.ShowMewMewDialog(this, ex.Message,
                    "Collaboration settings", MessageBoxButton.OK, MessageBoxImage.Warning);
            }
            finally
            {
                CollaborationEnabled.IsChecked = WinTracking.IsEnabled(FilePath);
            }
        }

        private async void export_collaboration(object sender, RoutedEventArgs e)
        {
            if (can_configure_collaboration())
                await GitCollaborationWindow.ExportCurrentWinAsync(this);
        }

        private void open_shared_music(object sender, RoutedEventArgs e) => SharedMusicWindow.Open(this);

        private void review_collaboration(object sender, RoutedEventArgs e)
        {
            if (can_configure_collaboration())
                GitCollaborationWindow.OpenAtWorkspace(WinTracking.GetWorkspace(FilePath));
        }
    }
}
