using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Data;
using System.Windows.Input;
using System.Windows.Media;

namespace UndertaleModTool;

internal static partial class NativeSettingsDialogs
{
    internal static FrameworkElement make_music_settings()
    {
        var group = new GroupBox
        {
            Header = "Background music",
            Margin = new Thickness(0, 6, 0, 0),
            Padding = new Thickness(8)
        };
        var stack = new StackPanel();
        group.Content = stack;
        var settings = Settings.Instance;
        var enabled = make_check("Background music", "Play music from the Music folder in Mew Mew's directory.", settings.BackgroundMusicEnabled);
        var showNowPlaying = make_check("Show now playing notification", null, settings.bgm_now_playing);
        var fadeOnTempRun = make_check("Pause music while playtesting", "Pause background music while the game is running.", settings.bgm_fade_on_run);
        var notificationSize = new ComboBoxDark { Width = 100 };
        for (int i = 50; i <= 100; i += 10)
            notificationSize.Items.Add(i + "%");
        if (settings.bgm_popup_size % 10 != 0)
            notificationSize.Items.Insert((settings.bgm_popup_size - 50) / 10 + 1,
                settings.bgm_popup_size + "%");
        notificationSize.SelectedItem = settings.bgm_popup_size + "%";
        notificationSize.IsEnabled = settings.bgm_now_playing;
        var discStyle = new ComboBoxDark { Width = 160 };
        var discPalette = NativeTheme.current(Settings.Instance);
        var discTemplate = new DataTemplate(typeof(NowPlayingDiscOption));
        var discRow = new FrameworkElementFactory(typeof(StackPanel));
        discRow.SetValue(StackPanel.OrientationProperty, Orientation.Horizontal);
        var discPreview = new FrameworkElementFactory(typeof(System.Windows.Controls.Image));
        discPreview.SetValue(FrameworkElement.WidthProperty, 36d);
        discPreview.SetValue(FrameworkElement.HeightProperty, 36d);
        discPreview.SetValue(FrameworkElement.MarginProperty, new Thickness(0, 0, 6, 0));
        discPreview.SetValue(RenderOptions.BitmapScalingModeProperty, BitmapScalingMode.NearestNeighbor);
        discPreview.SetBinding(System.Windows.Controls.Image.SourceProperty, new Binding(nameof(NowPlayingDiscOption.Preview)));
        discRow.AppendChild(discPreview);
        var discLabel = new FrameworkElementFactory(typeof(TextBlock));
        discLabel.SetValue(FrameworkElement.VerticalAlignmentProperty, VerticalAlignment.Center);
        discLabel.SetBinding(TextBlock.TextProperty, new Binding(nameof(NowPlayingDiscOption.Name)));
        discRow.AppendChild(discLabel);
        discTemplate.VisualTree = discRow;
        discStyle.ItemTemplate = discTemplate;
        TextSearch.SetTextPath(discStyle, nameof(NowPlayingDiscOption.Name));
        discStyle.Items.Add(new NowPlayingDiscOption("Random", null));
        discStyle.Items.Add(new NowPlayingDiscOption("Theme", NowPlayingDiscImages.Get(1, discPalette)));
        for (int i = 2; i < Settings.BackgroundMusicDiscStyleCount; i++)
            discStyle.Items.Add(new NowPlayingDiscOption("Disc " + (i - 1), NowPlayingDiscImages.Get(i, discPalette)));
        discStyle.SelectedIndex = Math.Clamp(settings.bgm_disc_style, 0, Settings.BackgroundMusicDiscStyleCount - 1);
        discStyle.IsEnabled = settings.bgm_now_playing;
        var fade = new ComboBoxDark { Width = 100 };
        for (int i = 0; i <= 30; i++)
            fade.Items.Add(i + " s");
        fade.SelectedIndex = settings.bgm_fade_sec;
        var folder = new ButtonDark { Content = "Open music folder", Padding = new Thickness(8, 3, 8, 3), MinHeight = 25 };
        var playbackControls = make_music_controls(false, out Action refreshPlayback);

        void Apply()
        {
            discStyle.IsEnabled = settings.bgm_now_playing;
            notificationSize.IsEnabled = settings.bgm_now_playing;
            ApplyBackgroundMusicSettings();
            refreshPlayback();
        }

        enabled.Checked += (_, _) =>
        {
            settings.BackgroundMusicEnabled = true;
            Apply();
        };
        enabled.Unchecked += (_, _) =>
        {
            settings.BackgroundMusicEnabled = false;
            Apply();
        };
        showNowPlaying.Checked += (_, _) =>
        {
            settings.bgm_now_playing = true;
            Apply();
        };
        showNowPlaying.Unchecked += (_, _) =>
        {
            settings.bgm_now_playing = false;
            Apply();
        };
        notificationSize.SelectionChanged += (_, _) =>
        {
            if (notificationSize.SelectedItem is string text && int.TryParse(text.TrimEnd('%'), out int value))
            {
                settings.bgm_popup_size = value;
                Settings.Save();
            }
        };
        discStyle.SelectionChanged += (_, _) =>
        {
            if (discStyle.SelectedIndex < 0)
                return;
            settings.bgm_disc_style = discStyle.SelectedIndex;
            Settings.Save();
        };
        fadeOnTempRun.Checked += (_, _) =>
        {
            settings.bgm_fade_on_run = true;
            Apply();
        };
        fadeOnTempRun.Unchecked += (_, _) =>
        {
            settings.bgm_fade_on_run = false;
            Apply();
        };
        fade.SelectionChanged += (_, _) =>
        {
            if (fade.SelectedIndex < 0)
                return;
            settings.bgm_fade_sec = fade.SelectedIndex;
            Apply();
        };
        folder.Click += (_, _) => BackgroundMusic.open_folder();

        stack.Children.Add(enabled);
        stack.Children.Add(showNowPlaying);
        stack.Children.Add(make_labeled_row("Notification size:", notificationSize, null, 125));
        stack.Children.Add(make_labeled_row("Disc style:", discStyle, null, 125));
        stack.Children.Add(fadeOnTempRun);
        stack.Children.Add(make_music_options(Apply));
        stack.Children.Add(make_labeled_row("Fade duration:", fade, "Start fading after the track loops. The next track starts without fading in.", 125));
        stack.Children.Add(playbackControls);
        var managePlaylists = new ButtonDark { Content = "Manage playlists...", Padding = new Thickness(8, 3, 8, 3), MinHeight = 25 };
        managePlaylists.Click += (_, _) =>
        {
            show_playlists(Window.GetWindow(group));
            refreshPlayback();
        };
        var musicActions = new StackPanel
        {
            HorizontalAlignment = HorizontalAlignment.Left,
            Margin = new Thickness(0, 6, 0, 0)
        };
        managePlaylists.HorizontalAlignment = folder.HorizontalAlignment = HorizontalAlignment.Stretch;
        managePlaylists.Margin = new Thickness(0, 0, 0, 6);
        folder.Margin = new Thickness(0);
        musicActions.Children.Add(managePlaylists);
        musicActions.Children.Add(folder);
        stack.Children.Add(musicActions);
        return group;
    }

    private static void ApplyBackgroundMusicSettings()
    {
        Settings.Save();
        BackgroundMusic.apply_settings();
        refresh_music_menu();
    }

    private static event Action BackgroundMusicPlaybackOptionsChanged;

    private static FrameworkElement make_music_options(Action apply)
    {
        var settings = Settings.Instance;
        var panel = new StackPanel();
        var mode = new ComboBoxDark { Width = 160 };
        foreach (string label in new[] { "Loop track", "Sequential", "Random" })
            mode.Items.Add(label);
        var volume = new ComboBoxDark { Width = 100 };
        for (int i = 0; i <= 100; i += 5)
            volume.Items.Add(i + "%");
        bool refreshing = false;

        void Refresh()
        {
            refreshing = true;
            try
            {
                mode.SelectedIndex = (int)settings.BackgroundMusicMode;
                string selectedVolume = settings.BackgroundMusicVolume + "%";
                if (!volume.Items.Contains(selectedVolume))
                    volume.Items.Insert(settings.BackgroundMusicVolume / 5 + 1, selectedVolume);
                volume.SelectedItem = selectedVolume;
            }
            finally
            {
                refreshing = false;
            }
        }

        void Apply()
        {
            apply();
            BackgroundMusicPlaybackOptionsChanged?.Invoke();
        }

        mode.SelectionChanged += (_, _) =>
        {
            if (refreshing || mode.SelectedIndex < 0 ||
                settings.BackgroundMusicMode == (BackgroundMusicMode)mode.SelectedIndex)
                return;
            settings.BackgroundMusicMode = (BackgroundMusicMode)mode.SelectedIndex;
            Apply();
        };
        volume.SelectionChanged += (_, _) =>
        {
            if (!refreshing && volume.SelectedItem is string text &&
                int.TryParse(text.TrimEnd('%'), out int value) &&
                settings.BackgroundMusicVolume != value)
            {
                settings.BackgroundMusicVolume = value;
                Apply();
            }
        };
        panel.Loaded += (_, _) =>
        {
            BackgroundMusicPlaybackOptionsChanged -= Refresh;
            BackgroundMusicPlaybackOptionsChanged += Refresh;
            Refresh();
        };
        panel.Unloaded += (_, _) => BackgroundMusicPlaybackOptionsChanged -= Refresh;
        panel.Children.Add(make_labeled_row("Playback mode:", mode, "Sequential follows prefixes like 1 - and 2 -.", 125));
        panel.Children.Add(make_labeled_row("Music volume:", volume, null, 125));
        Refresh();
        return panel;
    }

    private static FrameworkElement make_music_controls(bool compact, out Action refresh)
    {
        var panel = new StackPanel();
        var settings = Settings.Instance;
        var playlist = new ComboBoxDark();
        playlist.SelectedValuePath = nameof(FrameworkElement.Tag);
        playlist.MaxWidth = compact ? 280 : 260;
        playlist.HorizontalAlignment = HorizontalAlignment.Stretch;
        var playlistRow = make_labeled_row("Playlist:", playlist, null, compact ? 52 : 125);
        var play = SoundViewer.make_transport_button("▶");
        var previous = SoundViewer.make_transport_button("⏮");
        var next = SoundViewer.make_transport_button("⏭");
        previous.FontFamily = next.FontFamily = new FontFamily("Segoe UI Symbol");
        previous.ToolTip = "Return to the last played track in this playlist";
        play.ToolTip = "Play / Pause";
        next.ToolTip = "Next track";
        var track = new ComboBoxDark();
        track.SelectedValuePath = nameof(FrameworkElement.Tag);
        track.MaxDropDownHeight = 360;
        track.ClipToBounds = true;
        track.MaxWidth = compact ? 280 : 260;
        track.HorizontalAlignment = HorizontalAlignment.Stretch;
        var trackLayout = new Grid { Margin = new Thickness(0, 2, 0, 3) };
        trackLayout.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(compact ? 52 : 125) });
        trackLayout.ColumnDefinitions.Add(new ColumnDefinition());
        trackLayout.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        trackLayout.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        trackLayout.Children.Add(new TextBlock { Text = "Track:", VerticalAlignment = VerticalAlignment.Center });
        Grid.SetColumn(track, 1);
        trackLayout.Children.Add(track);
        var transport = new StackPanel
        {
            Orientation = Orientation.Horizontal,
            HorizontalAlignment = HorizontalAlignment.Left,
            Margin = new Thickness(0, 4, 0, 0)
        };
        play.VerticalAlignment = previous.VerticalAlignment = next.VerticalAlignment = VerticalAlignment.Center;
        transport.Children.Add(previous);
        transport.Children.Add(play);
        transport.Children.Add(next);
        Grid.SetColumn(transport, 1);
        Grid.SetRow(transport, 1);
        trackLayout.Children.Add(transport);
        var seek = new Slider
        {
            Minimum = 0,
            Maximum = 1,
            IsMoveToPointEnabled = true,
            IsEnabled = false,
            Margin = new Thickness(0, 4, 0, 0)
        };
        var times = new Grid { Margin = new Thickness(0, 2, 0, 6) };
        var position = new TextBlock { HorizontalAlignment = HorizontalAlignment.Left };
        var duration = new TextBlock { HorizontalAlignment = HorizontalAlignment.Right };
        position.SetResourceReference(TextBlock.ForegroundProperty, SystemColors.ControlTextBrushKey);
        duration.SetResourceReference(TextBlock.ForegroundProperty, SystemColors.ControlTextBrushKey);
        times.Children.Add(position);
        times.Children.Add(duration);
        var timer = new System.Windows.Threading.DispatcherTimer(System.Windows.Threading.DispatcherPriority.Background, panel.Dispatcher)
        {
            Interval = TimeSpan.FromMilliseconds(100)
        };
        BackgroundMusic.PlaybackPosition displayed = default;
        object dragIdentity = null;
        bool dragging = false;
        bool refreshingPosition = false;
        bool refreshingTracks = false;
        bool refreshingPlaylists = false;

        void RefreshPlaylists()
        {
            if (playlist.IsDropDownOpen)
                return;
            refreshingPlaylists = true;
            try
            {
                var state = settings.bgm_playlists;
                playlist.ItemsSource = new[] { new ComboBoxItem { Content = "All tracks", Tag = string.Empty } }
                    .Concat(state.Playlists.Select(entry => new ComboBoxItem { Content = entry.Name, Tag = entry.Id })).ToArray();
                playlist.SelectedValue = state.SelectedId;
            }
            finally
            {
                refreshingPlaylists = false;
            }
        }

        string FormatTime(TimeSpan value) => value.TotalHours >= 1 ? value.ToString(@"h\:mm\:ss") : value.ToString(@"m\:ss");

        void RefreshPosition()
        {
            if (refreshingPosition)
                return;
            refreshingPosition = true;
            try
            {
                SoundViewer.update_play_button(play, BackgroundMusic.IsPlaying);
                play.IsEnabled = BackgroundMusic.CanTogglePlayback;
                previous.IsEnabled = BackgroundMusic.can_previous(track.Items.OfType<ComboBoxItem>().Select(item => item.Tag as string));
                next.IsEnabled = BackgroundMusic.CanChangeTrack && track.HasItems;
                track.IsEnabled = BackgroundMusic.CanChangeTrack && track.HasItems;
                displayed = BackgroundMusic.get_position();
                bool preview = dragging && ReferenceEquals(dragIdentity, displayed.Identity) && displayed.CanSeek;
                seek.IsEnabled = displayed.CanSeek;
                seek.Maximum = Math.Max(0.001, displayed.Duration.TotalSeconds);
                if (!preview)
                    seek.Value = Math.Clamp(displayed.Position.TotalSeconds, 0, seek.Maximum);
                seek.SmallChange = 1;
                seek.LargeChange = 5;
                position.Text = FormatTime(preview ? TimeSpan.FromSeconds(seek.Value) : displayed.Position);
                duration.Text = FormatTime(displayed.Duration);
            }
            finally
            {
                refreshingPosition = false;
            }
        }

        void SeekDisplayed(object identity)
        {
            BackgroundMusic.seek(identity, TimeSpan.FromSeconds(seek.Value));
            RefreshPosition();
        }

        seek.AddHandler(Thumb.DragStartedEvent, new DragStartedEventHandler((_, _) =>
        {
            dragging = true;
            dragIdentity = displayed.Identity;
        }));
        seek.AddHandler(Thumb.DragCompletedEvent, new DragCompletedEventHandler((_, e) =>
        {
            object identity = dragIdentity;
            dragIdentity = null;
            dragging = false;
            if (!e.Canceled && ReferenceEquals(identity, displayed.Identity) && displayed.CanSeek)
                SeekDisplayed(identity);
            else
                RefreshPosition();
        }));
        seek.ValueChanged += (_, _) =>
        {
            if (refreshingPosition || !displayed.CanSeek)
                return;
            if (dragging)
            {
                if (ReferenceEquals(dragIdentity, displayed.Identity))
                    position.Text = FormatTime(TimeSpan.FromSeconds(seek.Value));
            }
            else
                SeekDisplayed(displayed.Identity);
        };
        timer.Tick += (_, _) => RefreshPosition();

        void UpdatePositionTimer()
        {
            if (panel.IsLoaded && panel.IsVisible)
            {
                RefreshPosition();
                timer.Start();
            }
            else
                timer.Stop();
        }

        void RefreshTracks()
        {
            refreshingTracks = true;
            try
            {
                string[] paths = BackgroundMusic.available_tracks();
                var duplicates = paths.GroupBy(path => Path.GetFileName(path), StringComparer.OrdinalIgnoreCase)
                    .Where(grouping => grouping.Count() > 1)
                    .Select(grouping => grouping.Key).ToHashSet(StringComparer.OrdinalIgnoreCase);
                track.ItemsSource = paths.Select(path =>
                {
                    string name = Path.GetFileName(path);
                    if (duplicates.Contains(name))
                        name += BackgroundMusic.is_personal_track(path) ? " (Personal)" : " (Shared)";
                    return new ComboBoxItem { Content = name, Tag = path };
                }).ToArray();
                track.SelectedValue = paths.FirstOrDefault(path =>
                    string.Equals(path, BackgroundMusic.SelectedTrackPath, StringComparison.OrdinalIgnoreCase));
                track.IsEnabled = settings.BackgroundMusicEnabled && paths.Length > 0;
            }
            catch (Exception ex)
            {
                track.ItemsSource = null;
                track.IsEnabled = false;
                error_log.Report("Background music track selector: ", ex, showInOutput: true);
            }
            finally
            {
                refreshingTracks = false;
            }
        }

        void RefreshTrackSelection()
        {
            RefreshPlaylists();
            if (!track.IsDropDownOpen)
                RefreshTracks();
            RefreshPosition();
        }

        panel.Loaded += (_, _) =>
        {
            BackgroundMusic.TrackSelectionChanged -= RefreshTrackSelection;
            BackgroundMusic.TrackSelectionChanged += RefreshTrackSelection;
            RefreshPlaylists();
            RefreshTracks();
            UpdatePositionTimer();
        };
        panel.Unloaded += (_, _) =>
        {
            BackgroundMusic.TrackSelectionChanged -= RefreshTrackSelection;
            timer.Stop();
            dragging = false;
            dragIdentity = null;
        };
        panel.IsVisibleChanged += (_, _) => UpdatePositionTimer();
        track.DropDownOpened += (_, _) => RefreshTracks();
        track.DropDownClosed += (_, _) => RefreshTrackSelection();
        track.SelectionChanged += (_, _) =>
        {
            if (!refreshingTracks && track.SelectedValue is string path)
                BackgroundMusic.play_track(path);
        };

        playlist.DropDownClosed += (_, _) => RefreshTrackSelection();
        playlist.SelectionChanged += (_, _) =>
        {
            if (!refreshingPlaylists && playlist.SelectedValue is string id && id != settings.bgm_playlists.SelectedId)
            {
                BackgroundMusic.set_playlists(settings.bgm_playlists with { SelectedId = id });
                RefreshTracks();
                RefreshPosition();
            }
        };
        play.Click += (_, _) =>
        {
            BackgroundMusic.toggle_playback();
            RefreshPosition();
        };
        previous.Click += (_, _) => BackgroundMusic.previous();
        next.Click += (_, _) => BackgroundMusic.next();
        panel.Children.Add(playlistRow);
        panel.Children.Add(trackLayout);
        panel.Children.Add(seek);
        panel.Children.Add(times);
        if (compact)
            panel.Children.Add(make_music_options(() =>
            {
                ApplyBackgroundMusicSettings();
                RefreshPosition();
            }));
        refresh = RefreshTrackSelection;
        refresh();
        return panel;
    }

    private static void show_playlists(Window owner)
    {
        var original = Settings.Instance.bgm_playlists;
        var draft = original.Playlists.ToList();
        var paths = BackgroundMusic.library_tracks();
        var duplicates = paths.GroupBy(Path.GetFileName, StringComparer.OrdinalIgnoreCase)
            .Where(group => group.Count() > 1).Select(group => group.Key).ToHashSet(StringComparer.OrdinalIgnoreCase);
        var window = new MewWindow
        {
            Title = "Playlists", Owner = owner, Width = 560, Height = 520,
            MinWidth = 420, MinHeight = 300, ShowInTaskbar = false,
            WindowStartupLocation = WindowStartupLocation.CenterOwner
        };
        var root = new Grid { Margin = new Thickness(12) };
        root.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        root.RowDefinitions.Add(new RowDefinition());
        root.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        var top = new StackPanel();
        var list = new ComboBoxDark();
        list.SelectedValuePath = nameof(FrameworkElement.Tag);
        top.Children.Add(make_labeled_row("Playlist:", list, null, 70));
        var buttons = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(0, 6, 0, 8) };
        var add = new ButtonDark { Content = "New", Padding = new Thickness(8, 3, 8, 3), MinHeight = 25 };
        var rename = new ButtonDark { Content = "Rename", Padding = new Thickness(8, 3, 8, 3), MinHeight = 25 };
        var delete = new ButtonDark { Content = "Delete", Padding = new Thickness(8, 3, 8, 3), MinHeight = 25 };
        foreach (var button in new[] { add, rename, delete })
        {
            button.Margin = new Thickness(0, 0, 6, 0);
            buttons.Children.Add(button);
        }
        top.Children.Add(buttons);
        root.Children.Add(top);
        var tracks = new StackPanel();
        var group = new GroupBox { Header = "Tracks", Content = new ScrollViewer { Content = tracks, VerticalScrollBarVisibility = ScrollBarVisibility.Auto } };
        Grid.SetRow(group, 1);
        root.Children.Add(group);
        var bottom = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right, Margin = new Thickness(0, 10, 0, 0) };
        var save = new ButtonDark { Content = "Save", Padding = new Thickness(8, 3, 8, 3), MinHeight = 25 };
        var cancel = new ButtonDark { Content = "Cancel", Padding = new Thickness(8, 3, 8, 3), MinHeight = 25 };
        cancel.IsCancel = true;
        cancel.Margin = new Thickness(8, 0, 0, 0);
        bottom.Children.Add(save);
        bottom.Children.Add(cancel);
        Grid.SetRow(bottom, 2);
        root.Children.Add(bottom);

        bool ValidName(string value, string id) => !string.IsNullOrWhiteSpace(value) && !value.Any(char.IsControl) &&
            !string.Equals(value, "All tracks", StringComparison.OrdinalIgnoreCase) &&
            !draft.Any(entry => entry.Id != id && string.Equals(entry.Name, value, StringComparison.OrdinalIgnoreCase));

        string PromptName(string title, string initial, string id)
        {
            var dialog = new MewWindow
            {
                Title = title, Owner = window, Width = 360, SizeToContent = SizeToContent.Height,
                ResizeMode = ResizeMode.NoResize, ShowInTaskbar = false, WindowStartupLocation = WindowStartupLocation.CenterOwner
            };
            var panel = new StackPanel { Margin = new Thickness(12) };
            var input = new TextBoxDark { Text = initial };
            panel.Children.Add(input);
            var row = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right, Margin = new Thickness(0, 8, 0, 0) };
            var accept = new ButtonDark { Content = "Save", Padding = new Thickness(8, 3, 8, 3), MinHeight = 25 };
            var dismiss = new ButtonDark { Content = "Cancel", Padding = new Thickness(8, 3, 8, 3), MinHeight = 25 };
            accept.IsDefault = true;
            dismiss.IsCancel = true;
            dismiss.Margin = new Thickness(8, 0, 0, 0);
            row.Children.Add(accept);
            row.Children.Add(dismiss);
            panel.Children.Add(row);
            accept.IsEnabled = ValidName(input.Text.Trim(), id);
            input.TextChanged += (_, _) => accept.IsEnabled = ValidName(input.Text.Trim(), id);
            accept.Click += (_, _) => dialog.DialogResult = true;
            dialog.Content = panel;
            dialog.Loaded += (_, _) =>
            {
                input.Focus();
                input.SelectAll();
            };
            return dialog.ShowDialog() == true ? input.Text.Trim() : null;
        }

        void RefreshTracks()
        {
            tracks.Children.Clear();
            var selected = draft.FirstOrDefault(entry => entry.Id == list.SelectedValue as string);
            rename.IsEnabled = delete.IsEnabled = selected != null;
            group.IsEnabled = selected != null;
            if (selected == null)
                return;
            var keys = new HashSet<string>(selected.Tracks, StringComparer.OrdinalIgnoreCase);
            foreach (string path in paths)
            {
                string key = BackgroundMusic.playlist_track_key(path);
                string name = Path.GetFileName(path);
                if (duplicates.Contains(name))
                    name += BackgroundMusic.is_personal_track(path) ? " (Personal)" : " (Shared)";
                var check = make_check(name, null, keys.Contains(key));
                void Update(bool include)
                {
                    int index = draft.FindIndex(entry => entry.Id == selected.Id);
                    if (index < 0) return;
                    if (include) keys.Add(key); else keys.Remove(key);
                    draft[index] = draft[index] with { Tracks = keys.ToArray() };
                }
                check.Checked += (_, _) => Update(true);
                check.Unchecked += (_, _) => Update(false);
                tracks.Children.Add(check);
            }
        }

        void RefreshList(string id)
        {
            list.ItemsSource = draft.Select(entry => new ComboBoxItem { Content = entry.Name, Tag = entry.Id }).ToArray();
            list.SelectedValue = id;
            if (list.SelectedIndex < 0 && draft.Count > 0)
                list.SelectedIndex = 0;
            RefreshTracks();
        }
        list.SelectionChanged += (_, _) => RefreshTracks();
        add.Click += (_, _) =>
        {
            string name = PromptName("New", string.Empty, null);
            if (name == null) return;
            string id = Guid.NewGuid().ToString("N");
            draft.Add(new BackgroundMusicUserPlaylist(id, name, Array.Empty<string>()));
            RefreshList(id);
        };
        rename.Click += (_, _) =>
        {
            int index = draft.FindIndex(entry => entry.Id == list.SelectedValue as string);
            if (index < 0) return;
            var entry = draft[index];
            string name = PromptName("Rename", entry.Name, entry.Id);
            if (name == null) return;
            draft[index] = entry with { Name = name };
            RefreshList(entry.Id);
        };
        delete.Click += (_, _) =>
        {
            string id = list.SelectedValue as string;
            draft.RemoveAll(entry => entry.Id == id);
            RefreshList(null);
        };
        save.Click += (_, _) => window.DialogResult = true;
        window.Content = root;
        smooth_scroll.init(window, () => Settings.Instance.smooth_scroll_resources, nameof(Settings.smooth_scroll_resources));
        RefreshList(original.SelectedId);
        if (window.ShowDialog() == true)
            BackgroundMusic.set_playlists(new PlaylistState(original.SelectedId, draft.ToArray()));
    }

    private static void refresh_music_menu()
    {
        if (Application.Current?.MainWindow is MainWindow main)
            main.BgmMenu.Visibility = Settings.Instance.BackgroundMusicEnabled ? Visibility.Visible : Visibility.Collapsed;
    }

    internal static void init_music_menu(MenuItem item)
    {
        item.Visibility = Settings.Instance.BackgroundMusicEnabled ? Visibility.Visible : Visibility.Collapsed;
        var popup = new Popup
        {
            PlacementTarget = item,
            Placement = PlacementMode.Bottom,
            StaysOpen = false,
            AllowsTransparency = true
        };
        popup.Closed += (_, _) => popup.Child = null;
        item.Unloaded += (_, _) => popup.IsOpen = false;
        item.IsVisibleChanged += (_, _) =>
        {
            if (!item.IsVisible)
                popup.IsOpen = false;
        };
        item.Click += (_, _) => item.Dispatcher.BeginInvoke(new Action(() =>
        {
            if (!item.IsLoaded || !item.IsVisible || !Settings.Instance.BackgroundMusicEnabled || popup.IsOpen)
                return;
            var panel = make_music_controls(true, out _);
            var border = new Border
            {
                Padding = new Thickness(10),
                BorderThickness = new Thickness(1),
                Width = 350,
                Child = panel
            };
            border.SetResourceReference(Border.BackgroundProperty, SystemColors.MenuBrushKey);
            border.SetResourceReference(Border.BorderBrushProperty, SystemColors.ActiveBorderBrushKey);
            border.SetResourceReference(System.Windows.Documents.TextElement.ForegroundProperty, SystemColors.MenuTextBrushKey);
            border.KeyDown += (_, e) =>
            {
                if (e.Key == Key.Escape)
                {
                    popup.IsOpen = false;
                    e.Handled = true;
                }
            };
            popup.Child = border;
            popup.IsOpen = true;
        }), System.Windows.Threading.DispatcherPriority.Input);
    }
}
