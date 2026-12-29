using System;
using System.ComponentModel;
using System.IO;
using System.Linq;
using System.Runtime.CompilerServices;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Threading;
using UndertaleModLib;
using UndertaleModLib.Models;

namespace UndertaleModTool;

internal static class SoundViewer
{
    private static readonly ConditionalWeakTable<UserControl, EditorState> States = new();

    internal static void attach_editor(UserControl editor, Grid grid, ContentControl host,
        Func<UndertaleData> getData, Func<string> getGamePath,
        Action<Window, string, string, MessageBoxImage> showMessage)
    {
        if (States.TryGetValue(editor, out _))
            return;
        var state = new EditorState(editor, grid, getData, getGamePath, showMessage);
        state.Host = host;
        host.Content = state.Panel;
        States.Add(editor, state);
        state.attach();
    }

    internal static void configure_inspector_layout(UserControl editor)
    {
        if (!States.TryGetValue(editor, out EditorState state) || editor.Content is not Grid grid)
            return;

        var fields = grid.Children.Cast<UIElement>()
            .Where(child => !ReferenceEquals(child, state.Host) && child.Visibility != Visibility.Collapsed)
            .Select(child => (Child: child, Row: Grid.GetRow(child), Column: Grid.GetColumn(child)))
            .Where(field => field.Row == 0 || (field.Row >= 2 && field.Row <= 10))
            .ToArray();

        while (grid.RowDefinitions.Count < 21)
            grid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        foreach (RowDefinition row in grid.RowDefinitions)
            row.Height = GridLength.Auto;

        state.configure_inspector_volume();
        Grid.SetRow(state.Host, 0);
        foreach (var field in fields)
        {
            int propertyIndex = field.Row == 0 ? 0 : field.Row - 1;
            Grid.SetRow(field.Child, 1 + propertyIndex * 2 + Math.Min(field.Column, 1));
            Grid.SetColumn(field.Child, 0);
            Grid.SetColumnSpan(field.Child, grid.ColumnDefinitions.Count);
            if (field.Child is TextBlock label)
                label.TextWrapping = TextWrapping.Wrap;
        }
    }

    internal static FrameworkElement create_preview(Func<SoundAudioSource> source, string name,
        Action<Window, string, string, MessageBoxImage> showMessage)
    {
        var host = new UserControl();
        var state = new EditorState(host, new Grid(), null, null, showMessage, source, name);
        host.Content = state.Panel;
        state.attach();
        return host;
    }

    internal static Button make_transport_button(string content)
    {
        var button = new ButtonDark
        {
            Content = content,
            Width = 32,
            Height = 27,
            Margin = new Thickness(0, 0, 4, 0),
            Padding = new Thickness(0),
            FontSize = 14
        };
        return button;
    }

    internal static void update_play_button(Button button, bool playing)
    {
        button.Content = playing ? "Ⅱ" : "▶";
    }

    private sealed class EditorState
    {
        private readonly UserControl editor;
        private readonly Grid nativeGrid;
        private readonly Func<UndertaleData> getData;
        private readonly Func<string> getGamePath;
        private readonly Func<SoundAudioSource> previewSource;
        private readonly string previewName;
        private readonly Action<Window, string, string, MessageBoxImage> showMessage;
        private readonly SoundWaveformView waveform = new();
        private readonly Button play = make_transport_button("▶");
        private readonly Button stop = make_transport_button("■");
        private readonly Button loop = make_transport_button("↻");
        private readonly Button audacity = new ButtonDark { Content = "Open in Audacity" };
        private readonly MenuItem reopenAudacity = new() { Header = "Open in Audacity" };
        private readonly MenuItem copyAudacityPath = new() { Header = "Copy export path" };
        private readonly MenuItem cancelAudacity = new() { Header = "Cancel Audacity edits" };
        private string configuredAudacity;
        private string audacityExecutable;
        private DateTime lastAudacityResolve;
        private bool audacitySubscribed;
        private readonly Slider volume = new()
        {
            Minimum = 0,
            Maximum = 1,
            Value = 1,
            SmallChange = 0.05,
            LargeChange = 0.1,
            MinWidth = 40,
            MaxWidth = 180,
            VerticalAlignment = VerticalAlignment.Center
        };
        private readonly Grid controls = new();
        private readonly TextBlock volumeLabel = make_text();
        private readonly TextBlock position = make_text();
        private readonly TextBlock duration = make_text();
        private readonly DispatcherTimer timer;
        private SoundEditorPlayback playback;
        private CancellationTokenSource pending;
        private Exception loadError;
        private UndertaleSound observedSound;
        private INotifyPropertyChanged observedAudio;
        private SourceKey? key;
        private bool active;
        private bool queued;
        private bool forceRefresh;
        private bool looping;
        private bool loading;

        private readonly record struct SourceKey(UndertaleData Data, UndertaleSound Sound, string GamePath,
            UndertaleSound.AudioEntryFlags Flags, string File, string Type, int GroupId, int AudioId,
            string GroupPath, UndertaleEmbeddedAudio Audio, byte[] Bytes);

        internal StackPanel Panel
        {
            get;
        }

        internal ContentControl Host { get; set; }

        internal void configure_inspector_volume()
        {
            controls.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
            controls.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
            Grid.SetRow(volumeLabel, 0);
            Grid.SetRow(volume, 1);
            Grid.SetColumn(volume, 2);
            Grid.SetColumnSpan(volume, 2);
            volume.Orientation = Orientation.Vertical;
            volume.IsDirectionReversed = false;
            volume.MinWidth = 0;
            volume.MaxWidth = double.PositiveInfinity;
            volume.Height = 72;
            volume.HorizontalAlignment = HorizontalAlignment.Center;
            volumeLabel.HorizontalAlignment = HorizontalAlignment.Center;
            Grid.SetColumnSpan(volumeLabel, 2);
        }

        internal EditorState(UserControl editor, Grid nativeGrid, Func<UndertaleData> getData,
            Func<string> getGamePath, Action<Window, string, string, MessageBoxImage> showMessage,
            Func<SoundAudioSource> previewSource = null, string previewName = null)
        {
            this.editor = editor;
            this.previewSource = previewSource;
            this.previewName = previewName;
            this.nativeGrid = nativeGrid;
            this.getData = getData;
            this.getGamePath = getGamePath;
            this.showMessage = showMessage;

            Panel = new StackPanel { Margin = new Thickness(3, 8, 3, 12) };
            Panel.Children.Add(waveform);

            var times = new Grid { Margin = new Thickness(0, 3, 0, 6) };
            position.HorizontalAlignment = HorizontalAlignment.Left;
            duration.HorizontalAlignment = HorizontalAlignment.Right;
            times.Children.Add(position);
            times.Children.Add(duration);
            Panel.Children.Add(times);

            controls.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            controls.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            controls.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            controls.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });

            var transport = new StackPanel { Orientation = Orientation.Horizontal };
            transport.Children.Add(play);
            transport.Children.Add(stop);
            transport.Children.Add(loop);
            controls.Children.Add(transport);
            volumeLabel.Text = "Volume";
            volumeLabel.Margin = new Thickness(4, 0, 6, 0);
            volumeLabel.VerticalAlignment = VerticalAlignment.Center;
            Grid.SetColumn(volumeLabel, 2);
            controls.Children.Add(volumeLabel);
            Grid.SetColumn(volume, 3);
            controls.Children.Add(volume);
            Panel.Children.Add(controls);
            audacity.Margin = new Thickness(0, 6, 0, 0);
            audacity.HorizontalAlignment = HorizontalAlignment.Left;
            audacity.Visibility = Visibility.Collapsed;
            ContextMenuService.SetShowOnDisabled(audacity, true);
            audacity.Click += async (_, _) =>
            {
                var session = current_audacity_session();
                if (session == null)
                    open_audacity();
                else
                    await import_audacity_async(session);
            };
            reopenAudacity.Click += (_, _) => open_audacity();
            copyAudacityPath.Click += (_, _) =>
            {
                var session = current_audacity_session();
                if (session != null)
                    run_action(() => Clipboard.SetText(session.ExportPath));
            };
            cancelAudacity.Click += (_, _) =>
            {
                AudacitySessions.cancel(current_audacity_session());
                update_audacity();
            };
            if (previewSource == null)
                Panel.Children.Add(audacity);

            timer = new DispatcherTimer(DispatcherPriority.Background, editor.Dispatcher)
            {
                Interval = TimeSpan.FromMilliseconds(50)
            };
            timer.Tick += (_, _) => update_controls();

            play.Click += (_, _) =>
            {
                if (playback == null)
                {
                    if (loadError != null)
                        show_failure(loadError);
                    queue_refresh(true);
                    return;
                }
                run_action(() =>
                {
                    if (playback.IsPlaying)
                        playback.pause();
                    else
                        playback.play();
                });
            };
            stop.Click += (_, _) => run_action(() => playback?.stop());
            loop.Click += (_, _) =>
            {
                looping = !looping;
                update_loop_button();
                run_action(() =>
                {
                    if (playback != null)
                        playback.Loop = looping;
                });
            };
            volume.ValueChanged += (_, _) =>
                run_action(() =>
                {
                    if (playback != null)
                        playback.Volume = (float)volume.Value;
                });
            waveform.SeekRequested += fraction => run_action(() =>
            {
                if (playback != null)
                    playback.seek(TimeSpan.FromTicks((long)(playback.Duration.Ticks * fraction)));
            });
            update_loop_button();
            update_controls();
        }

        private static TextBlock make_text()
        {
            var text = new TextBlock();
            text.SetResourceReference(TextBlock.ForegroundProperty, SystemColors.ControlTextBrushKey);
            return text;
        }

        internal void attach()
        {
            editor.Loaded += loaded;
            editor.Unloaded += unloaded;
            editor.IsVisibleChanged += visibility_changed;
            editor.DataContextChanged += context_changed;
            nativeGrid.LostKeyboardFocus += property_edited;
            nativeGrid.PreviewMouseUp += property_mouse_up;
            activate();
        }

        internal void detach()
        {
            editor.Loaded -= loaded;
            editor.Unloaded -= unloaded;
            editor.IsVisibleChanged -= visibility_changed;
            editor.DataContextChanged -= context_changed;
            nativeGrid.LostKeyboardFocus -= property_edited;
            nativeGrid.PreviewMouseUp -= property_mouse_up;
            deactivate();
        }

        private void loaded(object sender, RoutedEventArgs e) => activate();
        private void unloaded(object sender, RoutedEventArgs e) => deactivate();
        private void visibility_changed(object sender, DependencyPropertyChangedEventArgs e)
        {
            if (editor.IsLoaded && editor.IsVisible)
                activate();
            else
                deactivate();
        }
        private void context_changed(object sender, DependencyPropertyChangedEventArgs e)
        {
            if (!active)
                return;
            clear_playback();
            observe(null);
            key = null;
            queue_refresh(true);
        }
        private void property_edited(object sender, KeyboardFocusChangedEventArgs e) => queue_refresh(false);
        private void property_mouse_up(object sender, MouseButtonEventArgs e) => queue_refresh(false);

        private void activate()
        {
            if (active || !editor.IsLoaded || !editor.IsVisible)
                return;
            active = true;
            if (previewSource != null)
            {
                queue_refresh(true);
                return;
            }
            AudacitySessions.initialize(Application.Current?.MainWindow, getData);
            if (!audacitySubscribed)
            {
                AudacitySessions.Changed += update_audacity;
                audacitySubscribed = true;
            }
            update_audacity();
            queue_refresh(true);
        }

        private void deactivate()
        {
            active = false;
            if (audacitySubscribed)
            {
                AudacitySessions.Changed -= update_audacity;
                audacitySubscribed = false;
            }
            observe(null);
            key = null;
            clear_playback();
        }

        private void observe(UndertaleSound sound)
        {
            if (!ReferenceEquals(observedSound, sound))
            {
                if (observedSound != null)
                    observedSound.PropertyChanged -= sound_changed;
                observedSound = sound;
                if (observedSound != null)
                    observedSound.PropertyChanged += sound_changed;
            }
            INotifyPropertyChanged audio = sound?.AudioFile as INotifyPropertyChanged;
            if (ReferenceEquals(audio, observedAudio))
                return;
            if (observedAudio != null)
                observedAudio.PropertyChanged -= audio_changed;
            observedAudio = audio;
            if (observedAudio != null)
                observedAudio.PropertyChanged += audio_changed;
        }

        private void sound_changed(object sender, PropertyChangedEventArgs e)
        {
            if (string.IsNullOrEmpty(e.PropertyName) ||
                e.PropertyName is "AudioFile" or "AudioID" or "AudioGroup" or "GroupID" or "Flags" or "File" or "Type")
                queue_refresh(true);
        }

        private void audio_changed(object sender, PropertyChangedEventArgs e)
        {
            if (string.IsNullOrEmpty(e.PropertyName) || e.PropertyName == "Data")
                queue_refresh(true);
        }

        private void queue_refresh(bool force)
        {
            if (!editor.Dispatcher.CheckAccess())
            {
                if (!editor.Dispatcher.HasShutdownStarted)
                    editor.Dispatcher.BeginInvoke(new Action(() => queue_refresh(force)), DispatcherPriority.Background);
                return;
            }
            if (!active)
                return;
            forceRefresh |= force;
            if (queued)
                return;
            queued = true;
            editor.Dispatcher.BeginInvoke(new Action(() =>
            {
                queued = false;
                bool reload = forceRefresh;
                forceRefresh = false;
                if (active)
                    refresh(reload);
            }), DispatcherPriority.Background);
        }

        private async void refresh(bool force)
        {
            if (!active)
                return;
            if (previewSource != null)
            {
                if (!force && (playback != null || loading))
                    return;
                clear_playback();
                await load_preview_async(previewSource, previewName, () => active);
                return;
            }
            var sound = editor.DataContext as UndertaleSound;
            UndertaleData data = getData();
            update_audacity();
            if (sound == null || data == null)
            {
                observe(null);
                key = null;
                clear_playback();
                return;
            }

            observe(sound);
            string gamePath = getGamePath();
            var nextKey = new SourceKey(data, sound, gamePath, sound.Flags, sound.File?.Content, sound.Type?.Content,
                sound.GroupID, sound.AudioID, sound.AudioGroup?.Path?.Content, sound.AudioFile, sound.AudioFile?.Data);
            if (!force && key.HasValue && key.Value.Equals(nextKey))
                return;
            key = nextKey;
            clear_playback();

            try
            {
                var request = new SoundAudioSource.Request(sound, data, gamePath);
                await load_preview_async(request.find, sound.Name?.Content,
                    () => active && ReferenceEquals(editor.DataContext, sound) && ReferenceEquals(getData(), data));
            }
            catch (Exception ex)
            {
                loadError = ex;
                update_controls();
            }
        }

        private async Task load_preview_async(Func<SoundAudioSource> resolve, string name, Func<bool> isCurrent)
        {
            var cancellation = new CancellationTokenSource();
            pending = cancellation;
            loading = true;
            update_controls();
            try
            {
                var result = await Task.Run(() =>
                {
                    cancellation.Token.ThrowIfCancellationRequested();
                    SoundAudioSource source = resolve();
                    string path = source.preview_path(name, out bool temporary);
                    try
                    {
                        using var reader = SoundAudioSource.open_reader(path, source.Extension);
                        return (Source: source, Waveform: SoundWaveform.read(reader, 2048, cancellation.Token));
                    }
                    finally
                    {
                        if (temporary)
                        {
                            try
                            {
                                File.Delete(path);
                            }
                            catch
                            {
                            }
                        }
                    }
                }, cancellation.Token);

                if (!active || !ReferenceEquals(pending, cancellation) || !isCurrent())
                    return;
                waveform.set_waveform(result.Waveform);
                playback = new SoundEditorPlayback(result.Source, name, result.Waveform.Duration, editor.Dispatcher)
                {
                    Loop = looping,
                    Volume = (float)volume.Value
                };
                playback.Changed += update_controls;
                playback.Failed += show_failure;
            }
            catch (OperationCanceledException) when (cancellation.IsCancellationRequested)
            {
            }
            catch (Exception ex)
            {
                if (ReferenceEquals(pending, cancellation) && active)
                    loadError = ex;
            }
            finally
            {
                if (ReferenceEquals(pending, cancellation))
                {
                    pending = null;
                    loading = false;
                    update_controls();
                }
                cancellation.Dispose();
            }
        }

        private AudacityEditSession current_audacity_session() =>
            AudacitySessions.find(getData(), editor.DataContext as UndertaleSound);

        private string find_audacity(bool force = false)
        {
            string configured = Settings.Instance.AudacityPath;
            if (force || configured != configuredAudacity ||
                DateTime.UtcNow - lastAudacityResolve >= TimeSpan.FromSeconds(5))
            {
                configuredAudacity = configured;
                audacityExecutable = AudacityInstallation.find(configured);
                lastAudacityResolve = DateTime.UtcNow;
            }
            return audacityExecutable;
        }

        private void update_audacity()
        {
            if (!active)
                return;
            var session = current_audacity_session();
            bool installed = find_audacity() != null;
            audacity.Visibility = installed || session != null ? Visibility.Visible : Visibility.Collapsed;
            audacity.Content = session == null ? "Open in Audacity" : "Import from Audacity";
            audacity.IsEnabled = session != null ? !session.Busy :
                installed && AudacityEditSession.can_edit(getData(), editor.DataContext as UndertaleSound);
            audacity.ToolTip = session == null
                ? "Open a WAV or OGG sound in Audacity."
                : "Export the edited audio as " + session.Extension + " before importing.";
            if (session != null)
            {
                if (audacity.ContextMenu == null)
                {
                    var menu = new ContextMenu();
                    menu.Items.Add(reopenAudacity);
                    menu.Items.Add(copyAudacityPath);
                    menu.Items.Add(cancelAudacity);
                    menu.Opened += (_, _) => update_audacity();
                    audacity.ContextMenu = menu;
                }
            }
            else if (audacity.ContextMenu?.IsOpen != true)
            {
                audacity.ContextMenu?.Items.Clear();
                audacity.ContextMenu = null;
            }
            reopenAudacity.Visibility = session != null ? Visibility.Visible : Visibility.Collapsed;
            reopenAudacity.IsEnabled = installed && session?.Busy != true;
            copyAudacityPath.Visibility = session != null ? Visibility.Visible : Visibility.Collapsed;
            cancelAudacity.Visibility = session != null ? Visibility.Visible : Visibility.Collapsed;
            cancelAudacity.IsEnabled = session?.Busy != true;
        }

        private void open_audacity()
        {
            try
            {
                string executable = find_audacity(true);
                if (executable == null)
                    return;
                AudacitySessions.open(getData(), editor.DataContext as UndertaleSound, executable);
            }
            catch (Exception ex)
            {
                showMessage?.Invoke(Window.GetWindow(editor), ex.Message, "Open in Audacity", MessageBoxImage.Error);
            }
            finally
            {
                update_audacity();
            }
        }

        private async Task import_audacity_async(AudacityEditSession session)
        {
            if (session == null || session.Busy)
                return;
            var owner = Window.GetWindow(editor);
            var picker = new Microsoft.Win32.OpenFileDialog
            {
                InitialDirectory = session.DirectoryPath,
                FileName = Path.GetFileName(session.ExportPath),
                Filter = session.Extension == ".wav" ? "WAV audio|*.wav" : "OGG audio|*.ogg",
                CheckFileExists = true,
                Multiselect = false
            };
            if (picker.ShowDialog(owner) != true)
                return;
            if (!ReferenceEquals(current_audacity_session(), session) || session.Busy)
                return;
            session.Busy = true;
            AudacitySessions.notify_changed();
            try
            {
                var replacement = await Task.Run(() => session.read_replacement(
                    SoundAudioSource.open_reader, picker.FileName));
                if (!active || !ReferenceEquals(current_audacity_session(), session))
                    return;
                var result = session.apply(getData(), editor.DataContext as UndertaleSound, replacement);
                if (result == AudacityEditSession.ApplyResult.Stale)
                {
                    showMessage?.Invoke(owner, "The sound changed after the Audacity session was opened.",
                        "Import from Audacity", MessageBoxImage.Warning);
                    return;
                }
                if (result != AudacityEditSession.ApplyResult.Changed)
                    return;
                if (Application.Current?.MainWindow is MainWindow main &&
                    ReferenceEquals(main.Data, session.Data))
                {
                    main.Project?.MarkAssetForExport(session.Sound);
                    main.UpdateTree();
                }
                foreach (var pair in States)
                    if (ReferenceEquals(pair.Key.DataContext, session.Sound))
                        pair.Value.queue_refresh(true);

            }
            catch (Exception ex)
            {
                showMessage?.Invoke(owner, "Audio edits could not be applied:\n" + ex.Message,
                    "Import from Audacity", MessageBoxImage.Error);
            }
            finally
            {
                session.Busy = false;
                AudacitySessions.notify_changed();
            }
        }

        private void clear_playback()
        {
            CancellationTokenSource previous = pending;
            pending = null;
            previous?.Cancel();
            timer.Stop();
            playback?.Dispose();
            playback = null;
            loading = false;
            loadError = null;
            waveform.set_waveform(null);
            update_controls();
        }

        private void run_action(Action action)
        {
            try
            {
                action();
            }
            catch (Exception ex)
            {
                show_failure(ex);
            }
            finally
            {
                update_controls();
            }
        }

        private void show_failure(Exception ex)
        {
            showMessage?.Invoke(Window.GetWindow(editor), "Failed to play audio!\r\n" + ex.Message,
                "Audio failure", MessageBoxImage.Error);
        }

        private void update_loop_button()
        {
            loop.BorderThickness = new Thickness(looping ? 2 : 1);
            loop.SetResourceReference(Control.BorderBrushProperty,
                looping ? SystemColors.HighlightBrushKey : SystemColors.ActiveBorderBrushKey);
        }

        private static string format_time(TimeSpan value) =>
            value.TotalHours >= 1 ? value.ToString(@"h\:mm\:ss") : value.ToString(@"m\:ss");

        private void update_controls()
        {
            bool ready = playback != null;
            bool playing = playback?.IsPlaying == true;
            TimeSpan current = playback?.Position ?? TimeSpan.Zero;
            TimeSpan total = playback?.Duration ?? TimeSpan.Zero;
            update_play_button(play, playing);
            play.IsEnabled = active && !loading && (ready || loadError != null);
            stop.IsEnabled = ready;
            waveform.IsEnabled = ready;
            position.Text = format_time(current);
            duration.Text = format_time(total);
            waveform.set_position(total.Ticks > 0 ? current.Ticks / (double)total.Ticks : 0);
            if (playing && active)
                timer.Start();
            else
                timer.Stop();
        }
    }
}
