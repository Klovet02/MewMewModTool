using System;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using Microsoft.Win32;

namespace UndertaleModTool.Collaboration
{
    internal sealed class SharedMusicWindow : MewWindow
    {
        private static SharedMusicWindow active;
        private readonly TextBox repository = new();
        private readonly ListBox tracks = new() { MinWidth = 275, DisplayMemberPath = "Name" };
        private readonly TabItem trackTab = new() { Header = "Tracks" };
        private readonly TextBlock identity = new() { Margin = new Thickness(0, 5, 0, 5) };
        private readonly TextBlock status = new() { TextWrapping = TextWrapping.Wrap, Margin = new Thickness(14, 2, 14, 6) };
        private readonly ProgressBar progress = new() { Height = 5, Margin = new Thickness(14, 0, 14, 6), Visibility = Visibility.Collapsed };
        private readonly Button connect = new() { Content = "Connect" };
        private readonly Button disconnect = new() { Content = "Disconnect" };
        private readonly Button sync = new() { Content = "Sync" };
        private readonly Button add = new() { Content = "Add Tracks…" };
        private readonly Button push = new() { Content = "Push Changes…" };
        private bool busy;

        internal static void Open(Window owner)
        {
            if (!SharedMusicLibrary.Available)
                return;
            if (active != null)
            {
                active.Activate();
                return;
            }
            active = new SharedMusicWindow(owner);
            active.Show();
        }

        private SharedMusicWindow(Window owner)
        {
            Title = "Shared Music";
            Owner = owner;
            Width = 900;
            Height = 600;
            MinWidth = 720;
            MinHeight = 450;
            ShowInTaskbar = owner == null;
            WindowStartupLocation = owner == null ? WindowStartupLocation.CenterScreen : WindowStartupLocation.CenterOwner;
            GitCollaborationWindow.ThemeTextBox(repository);
            GitCollaborationWindow.ThemeListBox(tracks);

            foreach (Button button in new[] { connect, disconnect, sync, add, push })
            {
                button.Padding = new Thickness(10, 4, 10, 4);
                button.Margin = new Thickness(4);
                GitCollaborationWindow.ThemeButton(button);
            }

            var root = new DockPanel();
            Content = root;
            Border Card(Thickness margin, Thickness padding, double radius)
            {
                var border = new Border
                {
                    Margin = margin,
                    Padding = padding,
                    BorderThickness = new Thickness(1),
                    CornerRadius = new CornerRadius(radius)
                };
                border.SetResourceReference(Border.BackgroundProperty, SystemColors.ControlBrushKey);
                border.SetResourceReference(Border.BorderBrushProperty, SystemColors.ActiveBorderBrushKey);
                return border;
            }

            var headerCard = Card(new Thickness(12, 12, 12, 6), new Thickness(16, 13, 14, 13), 8);
            DockPanel.SetDock(headerCard, Dock.Top);
            root.Children.Add(headerCard);
            var headerGrid = new Grid();
            headerGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            headerGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            headerCard.Child = headerGrid;
            var header = new StackPanel { VerticalAlignment = VerticalAlignment.Center };
            header.Children.Add(new TextBlock
            {
                Text = "Shared Music",
                FontSize = 20,
                FontWeight = FontWeights.SemiBold
            });
            identity.Text = "Music repository";
            header.Children.Add(identity);
            repository.Text = Settings.Instance.SharedMusicRepository;
            header.Children.Add(repository);
            headerGrid.Children.Add(header);

            var headerActions = new WrapPanel
            {
                HorizontalAlignment = HorizontalAlignment.Right,
                VerticalAlignment = VerticalAlignment.Top,
                Margin = new Thickness(14, 0, 0, 0)
            };
            headerActions.Children.Add(connect);
            headerActions.Children.Add(disconnect);
            Grid.SetColumn(headerActions, 1);
            headerGrid.Children.Add(headerActions);

            DockPanel.SetDock(status, Dock.Top);
            root.Children.Add(status);
            progress.SetResourceReference(Control.BackgroundProperty, SystemColors.ControlBrushKey);
            progress.SetResourceReference(Control.ForegroundProperty, SystemColors.HighlightBrushKey);
            progress.SetResourceReference(Control.BorderBrushProperty, SystemColors.ActiveBorderBrushKey);
            DockPanel.SetDock(progress, Dock.Top);
            root.Children.Add(progress);

            var refreshRow = new DockPanel
            {
                Margin = new Thickness(12, 0, 12, 6),
                LastChildFill = false
            };
            DockPanel.SetDock(refreshRow, Dock.Top);
            DockPanel.SetDock(sync, Dock.Right);
            refreshRow.Children.Add(sync);
            root.Children.Add(refreshRow);

            var actionBar = Card(new Thickness(12, 6, 12, 12), new Thickness(8, 6, 8, 6), 6);
            DockPanel.SetDock(actionBar, Dock.Bottom);
            root.Children.Add(actionBar);
            var actionDock = new DockPanel { LastChildFill = false };
            actionBar.Child = actionDock;
            var leftActions = new WrapPanel();
            var rightActions = new WrapPanel { HorizontalAlignment = HorizontalAlignment.Right };
            DockPanel.SetDock(rightActions, Dock.Right);
            actionDock.Children.Add(rightActions);
            actionDock.Children.Add(leftActions);
            leftActions.Children.Add(add);
            rightActions.Children.Add(push);

            var tabs = new TabControl { Margin = new Thickness(12, 0, 12, 0) };
            GitCollaborationWindow.ThemeTabs(tabs);
            trackTab.Content = tracks;
            tabs.Items.Add(trackTab);
            tabs.SelectedIndex = 0;
            root.Children.Add(tabs);

            connect.Click += async (_, _) =>
            {
                string url;
                try { url = SharedMusicLibrary.clean_repo(repository.Text); }
                catch (Exception ex) { status.Text = ex.Message; return; }
                await Perform(() => SharedMusicLibrary.Sync(url), () =>
                {
                    Settings.Instance.SharedMusicRepository = url;
                    repository.Text = url;
                    Settings.Save();
                });
            };
            disconnect.Click += (_, _) =>
            {
                Settings.Instance.SharedMusicRepository = string.Empty;
                Settings.Save();
                repository.Text = string.Empty;
                status.Text = "Disconnected. Downloaded tracks have been retained.";
                Refresh();
                BackgroundMusic.shared_library_changed();
            };
            sync.Click += async (_, _) =>
            {
                string url = Settings.Instance.SharedMusicRepository;
                await Perform(() => SharedMusicLibrary.Sync(url));
            };
            add.Click += async (_, _) =>
            {
                var picker = new OpenFileDialog
                {
                    Multiselect = true,
                    Filter = "Music files (*.wav;*.ogg;*.mp3;*.m4a)|*.wav;*.ogg;*.mp3;*.m4a"
                };
                if (picker.ShowDialog(this) != true)
                    return;
                string url = Settings.Instance.SharedMusicRepository;
                string[] files = picker.FileNames;
                await Perform(() => SharedMusicLibrary.AddTracks(url, files));
            };
            push.Click += async (_, _) =>
            {
                string url = Settings.Instance.SharedMusicRepository;
                await Perform(() => SharedMusicLibrary.Push(url));
            };
            Closing += (_, e) =>
            {
                if (busy)
                    e.Cancel = true;
                if (!e.Cancel && IsActive && Owner is Window returnTo &&
                    returnTo.IsVisible && returnTo.IsEnabled &&
                    returnTo.WindowState != WindowState.Minimized &&
                    !returnTo.Dispatcher.HasShutdownStarted)
                    returnTo.Activate();
            };
            Closed += (_, _) => { if (ReferenceEquals(active, this)) active = null; };
            Refresh();
        }

        private async Task Perform(Action operation, Action completed = null)
        {
            if (busy)
                return;
            busy = true;
            status.Text = string.Empty;
            RefreshControls();
            try
            {
                await Task.Run(operation);
                completed?.Invoke();
                status.Text = "Complete.";
            }
            catch (Exception ex)
            {
                status.Text = ex.GetBaseException().Message;
            }
            finally
            {
                busy = false;
                Refresh();
                BackgroundMusic.shared_library_changed();
            }
        }

        private void Refresh()
        {
            try
            {
                string selected = (tracks.SelectedItem as FileInfo)?.FullName;
                var files = SharedMusicLibrary.Tracks(Settings.Instance.SharedMusicRepository)
                    .Select(path => new FileInfo(path)).ToArray();
                tracks.ItemsSource = files;
                tracks.SelectedItem = files.FirstOrDefault(file =>
                    string.Equals(file.FullName, selected, StringComparison.OrdinalIgnoreCase));
            }
            catch (Exception ex)
            {
                tracks.ItemsSource = Array.Empty<FileInfo>();
                status.Text = ex.Message;
            }
            trackTab.Header = "Tracks " + tracks.Items.Count;
            RefreshControls();
        }

        private void RefreshControls()
        {
            bool connected = !string.IsNullOrWhiteSpace(Settings.Instance.SharedMusicRepository);
            repository.IsReadOnly = busy || connected;
            connect.IsEnabled = !busy && !connected;
            disconnect.IsEnabled = sync.IsEnabled = add.IsEnabled = push.IsEnabled = !busy && connected;
            progress.IsIndeterminate = busy;
            progress.Visibility = busy ? Visibility.Visible : Visibility.Collapsed;
        }
    }
}
