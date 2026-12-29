using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Data;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using UndertaleModTool.Collaboration;

namespace UndertaleModTool
{
    public sealed partial class GitCollaborationWindow
    {
        private readonly TextBox workspace = new() { Visibility = Visibility.Collapsed };
        private readonly Button refresh = new() { Content = "Refresh", Margin = new Thickness(4), Padding = new Thickness(10, 4, 10, 4) };
        private readonly TextBlock status = new()
        {
            TextWrapping = TextWrapping.Wrap,
            Margin = new Thickness(14, 2, 14, 6)
        };
        private readonly ProgressBar operationProgress = new()
        {
            Height = 5,
            Margin = new Thickness(14, 0, 14, 6),
            Visibility = Visibility.Collapsed
        };
        private readonly ListBox incoming = new() { MinWidth = 275 };
        private readonly ListBox incomingCommits = new() { Height = 140, MinWidth = 275 };
        private readonly TextBox resourceSearch = new() { Padding = new Thickness(6, 4, 6, 4) };
        private Change[] mineResources = Array.Empty<Change>();
        private Change[] incomingResources = Array.Empty<Change>();
        private bool refreshingResourceSearch;
        private sealed record SpriteMetadata(IReadOnlyList<string> FrameIds, double Fps);
        private sealed record SpriteFramePair(string Id, string PreviousId, string CurrentId);
        private sealed record SpriteComparison(string Root, string Folder,
            string PreviousRevision, string CurrentRevision,
            bool PreviousWorking, bool CurrentWorking,
            IReadOnlyList<SpriteFramePair> Frames, double Fps);

        private readonly StackPanel spritePreviewPanel = new()
        {
            Visibility = Visibility.Collapsed,
            Margin = new Thickness(0, 0, 0, 12)
        };
        private readonly Image spriteBeforeImage = new()
        {
            MaxHeight = 190,
            MaxWidth = 290,
            Stretch = Stretch.Uniform,
            HorizontalAlignment = HorizontalAlignment.Center
        };
        private readonly Image spriteAfterImage = new()
        {
            MaxHeight = 190,
            MaxWidth = 290,
            Stretch = Stretch.Uniform,
            HorizontalAlignment = HorizontalAlignment.Center
        };
        private readonly TextBlock spriteBeforeLabel = new() { Text = "Previous" };
        private readonly TextBlock spriteAfterLabel = new() { Text = "Incoming" };
        private readonly TextBlock spriteBeforeDimensions = new() { Text = "No matching frame" };
        private readonly TextBlock spriteAfterDimensions = new() { Text = "No matching frame" };
        private readonly TextBlock spriteFrameCounter = new()
        {
            VerticalAlignment = VerticalAlignment.Center,
            Margin = new Thickness(10, 0, 10, 0)
        };
        private readonly Button spritePreviousButton = new()
        {
            Content = "◀",
            MinWidth = 34,
            Margin = new Thickness(2),
            Padding = new Thickness(9, 3, 9, 3)
        };
        private readonly Button spritePlaybackButton = new()
        {
            Content = "Play",
            MinWidth = 52,
            Margin = new Thickness(2),
            Padding = new Thickness(9, 3, 9, 3)
        };
        private readonly Button spriteNextButton = new()
        {
            Content = "▶",
            MinWidth = 34,
            Margin = new Thickness(2),
            Padding = new Thickness(9, 3, 9, 3)
        };
        private readonly System.Windows.Threading.DispatcherTimer spritePlaybackTimer = new();
        private readonly Dictionary<string, BitmapImage> spriteImageCache = new(StringComparer.Ordinal);
        private SpriteComparison spriteComparison;
        private int spriteFrameIndex;
        private long spriteFrameGeneration;
        private bool spriteFrameLoading;
        private readonly Button visibilityButton = new()
        {
            Content = "Visibility ▾",
            Margin = new Thickness(4),
            Padding = new Thickness(10, 4, 10, 4),
            ToolTip = "Choose which Collaboration changes are shown"
        };
        private readonly Popup visibilityPopup = new()
        {
            StaysOpen = false,
            AllowsTransparency = true,
            Placement = PlacementMode.Bottom,
            HorizontalOffset = 0,
            VerticalOffset = 3
        };
        private readonly CheckBox showCode = VisibilityOption("Code", true);
        private readonly CheckBox showSprites = VisibilityOption("Sprites", true);
        private readonly CheckBox showSounds = VisibilityOption("Sounds", true);
        private readonly CheckBox showRooms = VisibilityOption("Rooms", true);
        private readonly CheckBox showOther = VisibilityOption("Other", true);
        private readonly CheckBox showGridOnly = VisibilityOption("Grid-only room changes", false);

        internal static CheckBox VisibilityOption(string label, bool visible) => new()
        {
            Content = label,
            IsChecked = visible,
            Margin = new Thickness(6, 5, 6, 5),
            VerticalAlignment = VerticalAlignment.Center
        };
        internal static void ConfigureVisibilityPopup(Button button, Popup popup, StackPanel options)
        {
            var surface = new Border
            {
                Padding = new Thickness(8, 5, 8, 5),
                BorderThickness = new Thickness(1),
                CornerRadius = new CornerRadius(5),
                Child = options
            };
            surface.SetResourceReference(Border.BackgroundProperty, SystemColors.ControlBrushKey);
            surface.SetResourceReference(Border.BorderBrushProperty, SystemColors.ActiveBorderBrushKey);
            popup.StaysOpen = false;
            popup.AllowsTransparency = true;
            popup.Placement = PlacementMode.Bottom;
            popup.VerticalOffset = 3;
            popup.PlacementTarget = button;
            popup.Child = surface;
            button.Click += (_, _) => popup.IsOpen = !popup.IsOpen;
        }
        private bool busy;
        private bool selecting_incoming;
        private long diffPreviewGeneration;
        private bool workspaceClosed;
        private static WeakReference<GitCollaborationWindow> activeWindow;

        internal static async Task<bool> ExportCurrentWinAsync(Window owner)
        {
            var main = Application.Current?.MainWindow as MainWindow;
            string path = main?.FilePath;
            if (!PrivateConfiguration.PrivateMode || main == null || main.Project != null ||
                string.IsNullOrWhiteSpace(path) || !File.Exists(path))
            {
                ShowCollaborationMessage(owner, "Export unavailable", "Open a saved data.win before exporting.");
                return false;
            }
            if (!WinTracking.IsEnabled(path))
            {
                ShowCollaborationMessage(owner, "Export unavailable", "Enable Collaboration for this data.win first.");
                return false;
            }
            string root = WinTracking.GetWorkspace(path);
            if (string.IsNullOrWhiteSpace(root) || !Directory.Exists(root))
            {
                ShowCollaborationMessage(owner, "Export unavailable", "This data.win has no configured Collaboration Git workspace.");
                return false;
            }
            var data = main.Data;
            if (data == null || main.IsSaving || WinEditorSafety.has_pending_changes(main))
            {
                ShowCollaborationMessage(owner, "Export unavailable", "Wait for the data.win to finish opening before exporting.");
                return false;
            }
            if (GameMakerBridgeCollaboration.HasPendingInitialSnapshot(root))
            {
                OpenAtWorkspace(root);
                return false;
            }
            string exporterVersion = ChooseExporterForManualExport(owner, root,
                FeatherDialogueFaces.DetectGameMakerExporterChapter(data));
            if (exporterVersion == null)
                return false;
            if (!ReferenceEquals(main.Data, data) || main.FilePath != path || main.IsSaving ||
                WinEditorSafety.has_pending_changes(main) || WinTracking.GetWorkspace(path) != root)
                return false;
            string recordedSha = WinTracking.LastRecordedHash(path);
            GitCollaborationWindow review = null;
            if (activeWindow?.TryGetTarget(out var existing) == true && existing.IsVisible)
            {
                if (existing.busy)
                    return false;
                review = existing;
                review.mutationBusy = true;
                review.SetBusy(true);
            }
            bool exported = false;
            try
            {
                var result = await GameMakerBridgeCollaboration.SyncAsync(main, root, exporterVersion);
                exported = true;
                if (result.FirstExport)
                    ShowCollaborationMessage(owner, "Project created", "The Collaboration project was created.");
                CollaborationExportLog.Write("DONE");
                AssetBrowserCollaborationStatus.RequestRefresh();
            }
            catch (Exception ex)
            {
                string message = ex.Message;
                if (ex.Data["MMMT.Collaboration.ExportStage"] is string stage)
                    message += "\n\nExport stage: " + stage + "\nLog: " + CollaborationExportLog.LogPath;
                ShowCollaborationMessage(owner, "GameMaker collaboration export refused", message);
            }
            finally
            {
                if (review != null)
                {
                    review.mutationBusy = false;
                    review.SetBusy(false);
                }
            }
            if (!exported)
                return false;
            if (!string.IsNullOrWhiteSpace(recordedSha))
            {
                try
                {
                    WinTracking.MarkProjected(path, recordedSha, root);
                }
                catch (Exception ex)
                {
                    ShowCollaborationMessage(owner, "Export completed with pending changes",
                        "The GameMaker project was exported, but the data.win changed again while the export was running. Save and export again.\n\n" + ex.Message);
                }
            }
            if (review != null && string.Equals(review.workspace.Text, root, StringComparison.OrdinalIgnoreCase))
                await review.Reload();
            return true;
        }

        private static string ChooseExporterForManualExport(Window owner, string root, int chapter)
        {
            string[] installed = ExporterSelection.InstalledVersions(chapter);
            if (installed.Length == 0)
            {
                ShowCollaborationMessage(owner, "Export unavailable", chapter < 0
                    ? "Could not identify the DELTARUNE chapter in the loaded data file. Export was blocked."
                    : "No compatible Collaboration exporter was found in Technical Scripts for the loaded data file.");
                return null;
            }
            var dialog = new MewWindow
            {
                Title = "Export to Collaboration",
                Owner = owner,
                Width = 560,
                MinWidth = 450,
                MaxWidth = 750,
                SizeToContent = SizeToContent.Height,
                MaxHeight = 620,
                WindowStartupLocation = owner != null
                    ? WindowStartupLocation.CenterOwner
                    : WindowStartupLocation.CenterScreen,
                ShowInTaskbar = false,
                ResizeMode = ResizeMode.NoResize
            };
            var panel = new StackPanel { Margin = new Thickness(14) };
            dialog.Content = panel;
            panel.Children.Add(new TextBlock
            {
                Text = "Export the open data.win into:\n" + root,
                TextWrapping = TextWrapping.Wrap,
                Margin = new Thickness(0, 0, 0, 12)
            });
            panel.Children.Add(new TextBlock
            {
                Text = "Collaboration exporter:",
                Margin = new Thickness(0, 0, 0, 4)
            });
            var versionBox = new ComboBox
            {
                ItemsSource = installed,
                SelectedItem = ExporterSelection.Read(root, chapter),
                Margin = new Thickness(0, 0, 0, 8)
            };
            ThemeComboBox(versionBox);
            panel.Children.Add(versionBox);
            panel.Children.Add(new TextBlock
            {
                Text = "Select the version of the Collaboration exporter to use." +
                    "",
                TextWrapping = TextWrapping.Wrap,
                Margin = new Thickness(0, 0, 0, 12)
            });
            var buttons = new StackPanel
            {
                Orientation = Orientation.Horizontal,
                HorizontalAlignment = HorizontalAlignment.Right
            };
            var export = new Button
            {
                Content = "Export to Collaboration",
                IsDefault = true,
                Padding = new Thickness(12, 5, 12, 5),
                Margin = new Thickness(4)
            };
            var cancel = new Button
            {
                Content = "Cancel",
                IsCancel = true,
                Padding = new Thickness(12, 5, 12, 5),
                Margin = new Thickness(4)
            };
            ThemeButton(export);
            ThemeButton(cancel);
            buttons.Children.Add(export);
            buttons.Children.Add(cancel);
            panel.Children.Add(buttons);
            export.IsEnabled = versionBox.SelectedItem is string;
            versionBox.SelectionChanged += (_, _) => export.IsEnabled = versionBox.SelectedItem is string;
            export.Click += (_, _) => dialog.DialogResult = true;
            cancel.Click += (_, _) => dialog.DialogResult = false;
            return ShowOwnedDialog(dialog) == true
                ? versionBox.SelectedItem as string
                : null;
        }

        internal static string PrepareWorkspace(Window owner, string folder)
        {
            if (!PrivateConfiguration.PrivateMode || string.IsNullOrWhiteSpace(folder) || !Directory.Exists(folder) ||
                Application.Current?.MainWindow is not MainWindow main || main.Data == null || main.Project != null ||
                main.IsSaving || main.has_uncompiled_code || main.Data.IsYYC() || main.Data.UnsupportedBytecodeVersion ||
                main.Data.ToolInfo.rollback_failed || !File.Exists(main.FilePath))
                return null;
            var loadedData = main.Data;
            string loadedPath = main.FilePath;

            string full = Path.GetFullPath(folder).TrimEnd(Path.DirectorySeparatorChar);
            string existingOrigin = WorkspaceSetup.GetOriginUrl(full);
            if (WorkspaceSetup.IsExactGitRoot(full) &&
                !string.IsNullOrWhiteSpace(existingOrigin) &&
                WorkspaceSetup.HasHead(full))
                return full;

            var dialog = new MewWindow
            {
                Title = "Connect repository",
                Owner = owner,
                Width = 650,
                MinWidth = 520,
                SizeToContent = SizeToContent.Height,
                MaxHeight = 640,
                ResizeMode = ResizeMode.NoResize,
                WindowStartupLocation = owner != null
                    ? WindowStartupLocation.CenterOwner
                    : WindowStartupLocation.CenterScreen
            };

            var panel = new StackPanel { Margin = new Thickness(14) };
            dialog.Content = panel;
            panel.Children.Add(new TextBlock
            {
                Text = WorkspaceSetup.IsExactGitRoot(full)
                    ? "Connect this Collaboration project to a repository."
                    : "This project folder is not a Git repository yet. Mew Mew can initialize it and connect a repository.",
                TextWrapping = TextWrapping.Wrap,
                Margin = new Thickness(0, 0, 0, 10)
            });
            panel.Children.Add(new TextBlock
            {
                Text = "Project folder:",
                Margin = new Thickness(0, 0, 0, 3)
            });
            var folderBox = new TextBox
            {
                Text = full,
                IsReadOnly = true,
                Margin = new Thickness(0, 0, 0, 10)
            };
            ThemeTextBox(folderBox);
            panel.Children.Add(folderBox);
            panel.Children.Add(new TextBlock
            {
                Text = "Repository URL:",
                Margin = new Thickness(0, 0, 0, 3)
            });
            var remoteBox = new TextBox
            {
                Text = existingOrigin ?? string.Empty,
                Margin = new Thickness(0, 0, 0, 8)
            };
            ThemeTextBox(remoteBox);
            panel.Children.Add(remoteBox);
            panel.Children.Add(new TextBlock
            {
                Text = "Collaboration exporter:",
                Margin = new Thickness(0, 0, 0, 3)
            });
            int? chapter = FeatherDialogueFaces.DetectGameMakerExporterChapter(loadedData);
            var joinVersion = new ComboBox
            {
                ItemsSource = ExporterSelection.InstalledVersions(chapter),
                SelectedItem = ExporterSelection.Read(full, chapter),
                ToolTip = "Scripts installed in Technical Scripts.",
                Margin = new Thickness(0, 0, 0, 8)
            };
            ThemeComboBox(joinVersion);
            panel.Children.Add(joinVersion);

            var resultText = new TextBlock
            {
                Text = "Use an empty Repository to start a new Collaboration project, or an existing Collaboration Repository to join it.",
                TextWrapping = TextWrapping.Wrap,
                Margin = new Thickness(0, 0, 0, 10)
            };
            panel.Children.Add(resultText);

            var buttons = new StackPanel
            {
                Orientation = Orientation.Horizontal,
                HorizontalAlignment = HorizontalAlignment.Right
            };
            var initialize = new Button
            {
                Content = WorkspaceSetup.IsExactGitRoot(full)
                    ? "Connect" : "Initialize and connect",
                Padding = new Thickness(12, 5, 12, 5),
                Margin = new Thickness(4)
            };
            var cancel = new Button
            {
                Content = "Cancel",
                Padding = new Thickness(12, 5, 12, 5),
                Margin = new Thickness(4)
            };
            ThemeButton(initialize);
            ThemeButton(cancel);
            buttons.Children.Add(initialize);
            buttons.Children.Add(cancel);
            panel.Children.Add(buttons);

            string prepared = null;
            bool preparing = false;
            dialog.Closing += (_, e) => { if (preparing) e.Cancel = true; };
            initialize.Click += async (_, _) =>
            {
                if (preparing)
                    return;
                preparing = true;
                initialize.IsEnabled = false;
                cancel.IsEnabled = false;
                remoteBox.IsEnabled = false;
                joinVersion.IsEnabled = false;
                resultText.Text = "Checking repository...";
                try
                {
                    string remoteUrl = remoteBox.Text.Trim();
                    string exporterVersion = joinVersion.SelectedItem as string
                        ?? throw new InvalidOperationException(
                            "No installed GameMaker Bridge exporter is selected.");
                    var setup = await Task.Run(() =>
                        WorkspaceSetup.init_workspace(
                            full, remoteUrl));
                    GameMakerBridgeCollaboration.JoinResult joined = null;
                    try
                    {
                        if (!ReferenceEquals(main.Data, loadedData) || main.FilePath != loadedPath ||
                            main.IsSaving || main.has_uncompiled_code || !PrivateConfiguration.PrivateMode)
                            throw new InvalidOperationException("Wait for a WIN to finish opening.");
                        if (setup.JoinExisting)
                        {
                            resultText.Text = "Repository found. Comparing this data file to  " +
                                setup.JoinBranch + "…";
                            joined = await GameMakerBridgeCollaboration.JoinExistingAsync(
                                main, setup.Root, setup.JoinBranch, exporterVersion);
                        }
                        else
                            ExporterSelection.Save(setup.Root, exporterVersion);
                    }
                    catch (Exception error)
                    {
                        if (error.Data.Contains(GameMakerBridgeCollaboration.JoinRollbackFailed))
                            throw;
                        Exception failure = WorkspaceSetup.Rollback(setup, error);
                        if (!ReferenceEquals(failure, error))
                            throw failure;
                        throw;
                    }
                    prepared = setup.Root;
                    if (joined != null && joined.RestoredFiles.Count > 0)
                    {
                        try
                        {
                            string[] shown = joined.RestoredFiles.Take(8).ToArray();
                            string files = string.Join("\n", shown);
                            if (joined.RestoredFiles.Count > shown.Length)
                                files += "\n… and " + (joined.RestoredFiles.Count - shown.Length) + " more";
                            ShowCollaborationMessage(dialog, "Missing repository files restored",
                                "The exported WIN project was missing " +
                                joined.RestoredFiles.Count + " repository-tracked file(s).\n\n" +
                                "Git restored them during checkout:\n" + files + "\n\n" +
                                "Existing exported files were verified without overwriting differences. " +
                                "The files are now present in the Collaboration project. " +
                                "This does not add missing assets to the currently open WIN.");
                        }
                        catch (Exception error)
                        {
                            CollaborationExportLog.Write(nameof(PrepareWorkspace) + ": " + error);
                        }
                    }
                    resultText.Text = setup.JoinExisting
                        ? "Ready. Existing Repository joined."
                        : setup.RemoteEmpty
                            ? "Ready. Repository connected."
                            : "Ready. Repository verified.";
                    preparing = false;
                    dialog.DialogResult = true;
                }
                catch (Exception ex)
                {
                    resultText.Text = ex.Message;
                    preparing = false;
                    initialize.IsEnabled = true;
                    cancel.IsEnabled = true;
                    remoteBox.IsEnabled = true;
                    joinVersion.IsEnabled = true;
                }
            };
            cancel.Click += (_, _) => dialog.DialogResult = false;
            remoteBox.KeyDown += (_, e) =>
            {
                if (e.Key == Key.Enter && initialize.IsEnabled)
                {
                    initialize.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                    e.Handled = true;
                }
            };

            return ShowOwnedDialog(dialog) == true ? prepared : null;
        }

        internal static bool can_configure_workspace() =>
            activeWindow?.TryGetTarget(out var existing) != true || !existing.IsVisible || !existing.busy;

        internal static void close_workspace()
        {
            if (activeWindow?.TryGetTarget(out var existing) == true && existing.IsVisible && !existing.busy)
                existing.Close();
        }

        internal static void OpenAtWorkspace(string root) => ShowAt(root, null);

        private static void ShowAt(string root, IReadOnlyList<string> changedPaths)
        {
            if (!PrivateConfiguration.PrivateMode || string.IsNullOrWhiteSpace(root))
                return;
            if (activeWindow?.TryGetTarget(out var existing) == true && existing.IsVisible)
            {
                if (!string.IsNullOrWhiteSpace(root))
                {
                    if (existing.busy)
                        return;
                    if (!string.Equals(existing.workspace.Text, root, StringComparison.OrdinalIgnoreCase))
                    {
                        existing.ClearDataFileReview();
                        existing.snapshot = null;
                        existing.mineResources = Array.Empty<Change>();
                        existing.incomingResources = Array.Empty<Change>();
                        existing.SetResourceSearchSelection(existing.mine, Array.Empty<object>());
                        existing.SetResourceSearchSelection(existing.incoming, Array.Empty<object>());
                        existing.selecting_incoming = true;
                        try
                        {
                            existing.incomingCommits.ItemsSource = null;
                        }
                        finally
                        {
                            existing.selecting_incoming = false;
                        }
                        existing.ClearResourcePreview();
                    }
                    existing.workspace.Text = root;
                    _ = existing.ReloadAndSelect(changedPaths);
                }
                existing.Activate();
                return;
            }
            var dialog = new GitCollaborationWindow(Application.Current?.MainWindow, null, null);
            activeWindow = new WeakReference<GitCollaborationWindow>(dialog);
            if (!string.IsNullOrWhiteSpace(root))
            {
                dialog.workspace.Text = root;
                dialog.Loaded += async (_, _) => await dialog.ReloadAndSelect(changedPaths);
            }
            dialog.Show();
        }

        private async Task ReloadAndSelect(IReadOnlyList<string> changedPaths)
        {
            tabs.SelectedIndex = 0;
            await Reload(changedPaths == null);
            if (workspaceClosed || changedPaths == null || snapshot == null)
                return;
            var wanted = new HashSet<string>(changedPaths, StringComparer.OrdinalIgnoreCase);
            Change[] matching = mineResources.Where(change =>
                PartChanges(change).Any(part => wanted.Contains(part.Path))).ToArray();
            SetResourceSearchSelection(mine, matching);
            if (matching.Length != 0)
            {
                mine.ScrollIntoView(matching[0]);
                _ = ShowDiff(matching[0]);
                status.Text = "Saved data file: " + wanted.Count + " project files updated.";
                status.Visibility = Visibility.Visible;
            }
        }

        private IEnumerable<object> ResourceSearchRows(ListBox list)
        {
            if (ReferenceEquals(list, mine))
                return mineResources;
            if (ReferenceEquals(list, incoming))
                return incomingResources;
            if (ReferenceEquals(list, dataFileList))
                return dataFileResources;
            return Array.Empty<object>();
        }

        private bool MatchesResourceSearch(object item) =>
            MatchesResourceSearch(item, resourceSearch.Text.Trim());

        private sealed class ResourceSearchVisibilityConverter : IMultiValueConverter
        {
            public object Convert(object[] values, Type targetType, object parameter,
                System.Globalization.CultureInfo culture)
            {
                if (values.Length != 2 || values[1] is not string query)
                    return Visibility.Visible;
                return MatchesResourceSearch(values[0], query.Trim())
                    ? Visibility.Visible : Visibility.Collapsed;
            }

            public object[] ConvertBack(object value, Type[] targetTypes, object parameter,
                System.Globalization.CultureInfo culture) =>
                throw new NotSupportedException();
        }

        private void apply_search_filter(ListBox list)
        {
            var style = new Style(typeof(ListBoxItem), list.ItemContainerStyle);
            var visibility = new MultiBinding
            {
                Mode = BindingMode.OneWay,
                Converter = new ResourceSearchVisibilityConverter()
            };
            visibility.Bindings.Add(new Binding(nameof(ContentControl.Content))
            {
                RelativeSource = new RelativeSource(RelativeSourceMode.Self)
            });
            visibility.Bindings.Add(new Binding(nameof(TextBox.Text)) { Source = resourceSearch });
            style.Setters.Add(new Setter(UIElement.VisibilityProperty, visibility));
            list.ItemContainerStyle = style;
        }

        private void SetResourceSearchSelection(ListBox list, IEnumerable<object> selection)
        {
            var selected = selection.ToHashSet();
            object[] visible = ResourceSearchRows(list)
                .Where(item => selected.Contains(item) || MatchesResourceSearch(item)).ToArray();
            bool itemsChanged = !list.Items.Cast<object>().SequenceEqual(visible);
            if (!itemsChanged && selected.SetEquals(list.SelectedItems.Cast<object>()))
                return;

            bool previous = refreshingResourceSearch;
            refreshingResourceSearch = true;
            try
            {
                if (itemsChanged)
                    list.ItemsSource = visible;
                list.SelectedItems.Clear();
                foreach (object item in visible)
                    if (selected.Contains(item))
                        list.SelectedItems.Add(item);
            }
            finally
            {
                refreshingResourceSearch = previous;
            }
        }

        private void RefreshResourceSearch(ListBox list) =>
            SetResourceSearchSelection(list, list.SelectedItems.Cast<object>().ToArray());

        private void QueueResourceSearchRefresh(ListBox list, SelectionChangedEventArgs e)
        {
            if (!e.RemovedItems.Cast<object>().Any(item => !MatchesResourceSearch(item)))
                return;
            Dispatcher.BeginInvoke(System.Windows.Threading.DispatcherPriority.Background, new Action(() =>
            {
                RefreshResourceSearch(list);
                UpdateContextualActions();
            }));
        }

        private static T ComparisonSelection<T>(ListBox list, SelectionChangedEventArgs e) where T : class
        {
            if ((Keyboard.Modifiers & ModifierKeys.Control) != 0)
            {
                if (Mouse.LeftButton == MouseButtonState.Pressed &&
                    Mouse.DirectlyOver is DependencyObject source &&
                    ItemsControl.ContainerFromElement(list, source) is ListBoxItem container &&
                    list.ItemContainerGenerator.ItemFromContainer(container) is T clicked &&
                    (e.AddedItems.Contains(clicked) || e.RemovedItems.Contains(clicked)))
                    return clicked;
                if (e.AddedItems.Count == 1 && e.AddedItems[0] is T added)
                    return added;
            }
            return list.SelectedItem as T;
        }

        private void ClearResourcePreview()
        {
            ++diffPreviewGeneration;
            ClearSpriteComparison();
            SetPreviewText("Select a resource to compare.");
        }

        private void SelectIncomingCommitResources()
        {
            var selected = incomingCommits.SelectedItems.Cast<CommitSummary>().ToArray();
            var paths = new HashSet<string>(selected.SelectMany(commit => commit.Paths),
                StringComparer.OrdinalIgnoreCase);
            Change[] matching = incomingResources.Where(bundle =>
                IncomingCommitSelection.Matches(paths, PartChanges(bundle).Select(part => part.Path))).ToArray();
            SetResourceSearchSelection(incoming, matching);
            if (matching.Length != 0)
                incoming.ScrollIntoView(matching[0]);
            ++diffPreviewGeneration;
            ClearSpriteComparison();
            SetPreviewText(selected.Length == 0 ? "Select a resource to compare." :
                string.Join("\n\n", selected.Select(commit => commit.Title + "\n\n" + commit.Details)));
            UpdateContextualActions();
        }

        private void DisplaySnapshot()
        {
            if (snapshot == null)
                return;
            AssetBrowserCollaborationStatus.UpdateFromReview(snapshot.Root, ReviewResourceChanges(snapshot));
            bool Visible(Change bundle) => VisibilityCategory(bundle) switch
            {
                ReviewVisibilityCategory.Code => showCode.IsChecked == true,
                ReviewVisibilityCategory.Sprites => showSprites.IsChecked == true,
                ReviewVisibilityCategory.Sounds => showSounds.IsChecked == true,
                ReviewVisibilityCategory.Rooms => showRooms.IsChecked == true,
                _ => showOther.IsChecked == true
            };
            var ours = GroupChanges(snapshot.Mine).Where(Visible)
                .Where(bundle => !snapshot.HiddenMine.ContainsKey(bundle.BundleKey)).ToList();
            var theirs = GroupChanges(snapshot.Incoming).Where(Visible)
                .Where(IsRelevantIncomingBundle)
                .Where(bundle => showGridOnly.IsChecked == true ||
                    PartChanges(bundle).Any(part => !snapshot.GridOnlyRoomPaths.Contains(part.Path)))
                .ToList();
            mineResources = ours.ToArray();
            incomingResources = theirs.ToArray();
            SetResourceSearchSelection(mine, Array.Empty<object>());
            selecting_incoming = true;
            try
            {
                SetResourceSearchSelection(incoming, Array.Empty<object>());
                incomingCommits.ItemsSource = snapshot.IncomingCommits.Where(commit => !commit.IsBookkeeping).ToList();
            }
            finally
            {
                selecting_incoming = false;
            }
            ((TabItem)tabs.Items[0]).Header = "Mine " + mineResources.Length;
            var incomingTab = (TabItem)tabs.Items[1];
            incomingTab.Header = "Incoming " + incomingResources.Length;
            bool repositoryConnected = !string.IsNullOrWhiteSpace(snapshot.RepositoryUrl);
            incomingTab.IsEnabled = repositoryConnected;
            if (!repositoryConnected && tabs.SelectedIndex == 1)
                tabs.SelectedIndex = 0;

            var drafts = CollaborationDraftStore.Read(snapshot.Root);
            string name = Path.GetFileName(snapshot.Root.TrimEnd(Path.DirectorySeparatorChar,
                Path.AltDirectorySeparatorChar));
            workspaceTitle.Text = string.IsNullOrWhiteSpace(name) ? "Collaboration" : name;
            workspaceMeta.Text = snapshot.Branch + ": Repository: " +
                (repositoryConnected ? RepositoryDisplayName(snapshot.RepositoryUrl) : "Not connected") +
                ": " + drafts.Count +
                (drafts.Count == 1 ? " change group" : " change groups") +
                (snapshot.AheadCommits > 0
                    ? ": " + snapshot.AheadCommits +
                      (snapshot.AheadCommits == 1 ? " commit ready to push" : " commits ready to push")
                    : string.Empty);
            workspacePath.Text = snapshot.Root;

            status.Text = snapshot.Notice.StartsWith("The current branch", StringComparison.Ordinal)
                ? snapshot.Notice : string.Empty;
            status.Visibility = string.IsNullOrWhiteSpace(status.Text)
                ? Visibility.Collapsed : Visibility.Visible;
            ++diffPreviewGeneration;
            ClearSpriteComparison();
            SetPreviewText("Select a resource to compare.");
            UpdateContextualActions();
        }

        private async Task ShowDiff(Change change)
        {
            if (snapshot == null)
                return;
            long generation = ++diffPreviewGeneration;
            string root = snapshot.Root;
            string upstream = snapshot.UpstreamRevision;
            string head = snapshot.HeadRevision;
            bool hasHead = snapshot.HasHead;
            ClearSpriteComparison();
            SetPreviewText("Loading resource diff…");
            try
            {
                string text = await Task.Run(() =>
                {
                    var result = new StringBuilder();
                    Change[] parts = PartChanges(change);
                    result.AppendLine(change.DisplayName + ": " + change.Detail);
                    result.AppendLine("Changed files:");
                    foreach (Change part in parts)
                        result.AppendLine("  " + part.Path);
                    result.AppendLine();

                    Change[] untracked = parts.Where(part =>
                        !part.Incoming && (!hasHead || part.Status == "Untracked")).ToArray();
                    foreach (Change part in untracked)
                    {
                        result.AppendLine("===== " + part.Path + " =====");
                        string path = DataComparison.find(root, part.Path);
                        var info = new FileInfo(path);
                        if (info.Length > 1024 * 1024)
                            result.AppendLine("File too large for text preview.");
                        else if (!IsTextPreviewPath(part.Path))
                            result.AppendLine("Binary resource file (included in bundle).");
                        else
                            foreach (string line in File.ReadAllLines(path))
                                result.AppendLine("+" + line);
                        if (result.Length > 550000)
                            break;
                    }

                    Change[] tracked = parts.Except(untracked).ToArray();
                    foreach (var group in tracked.GroupBy(part =>
                        part.Incoming ? "incoming" : part.Status == "Committed" ? "committed" : "local"))
                    {
                        var args = new List<string> { "diff", "--no-ext-diff", "--no-color",
                            "--ignore-space-at-eol" };
                        args.Add(group.Key switch
                        {
                            "incoming" => head + "..." + upstream,
                            "committed" => upstream + "..." + head,
                            _ => head
                        });
                        args.Add("--");
                        args.AddRange(group.Select(x => x.Path));
                        var diff = Git(root, args.ToArray());
                        if (diff.Exit != 0)
                            throw new InvalidOperationException(diff.Error);
                        result.AppendLine(string.IsNullOrEmpty(diff.Output)
                            ? "No textual changes in these files." : diff.Output);
                    }
                    if (result.Length > 600000)
                        return result.ToString(0, 600000) + "\n[Resource preview truncated]";
                    return result.ToString();
                });
                if (workspaceClosed || generation != diffPreviewGeneration || snapshot?.Root != root ||
                    !(change.Incoming ? incomingResources : mineResources).Contains(change))
                    return;
                SetDiffPreview(text);
                preview.ScrollToHome();
                preview.ScrollToHorizontalOffset(0);

                if (change.BundleKey.StartsWith("sounds/", StringComparison.OrdinalIgnoreCase))
                    ShowCollaborationSound(change, root, upstream, head);
                if (change.BundleKey.StartsWith("sprites/", StringComparison.Ordinal))
                {
                    var comparison = await Task.Run(() =>
                        ReadSpriteComparison(root, upstream, head, change));
                    if (workspaceClosed || generation != diffPreviewGeneration || snapshot?.Root != root ||
                        !(change.Incoming ? incomingResources : mineResources).Contains(change))
                        return;
                    spriteComparison = comparison;
                    spriteFrameIndex = 0;
                    spriteAfterLabel.Text = change.Incoming ? "Incoming" :
                        (PartChanges(change).All(p => p.Status == "Committed") ? "Committed" : "Local");
                    spritePreviewPanel.Visibility = comparison.Frames.Count == 0
                        ? Visibility.Collapsed : Visibility.Visible;
                    spritePreviousButton.IsEnabled = comparison.Frames.Count > 1;
                    spriteNextButton.IsEnabled = comparison.Frames.Count > 1;
                    spritePlaybackButton.IsEnabled = comparison.Frames.Count > 1;
                    if (comparison.Frames.Count > 0)
                        await LoadSpriteFrameAsync();
                }
            }
            catch (Exception ex)
            {
                if (!workspaceClosed && generation == diffPreviewGeneration)
                    SetPreviewText("Resource preview unavailable: " + ex.Message);
            }
        }

        private void StopSpritePlayback()
        {
            spritePlaybackTimer.Stop();
            spritePlaybackButton.Content = "Play";
        }

        private void ClearSpriteComparison()
        {
            clear_media_preview();
            StopSpritePlayback();
            ++spriteFrameGeneration;
            spriteComparison = null;
            spriteFrameLoading = false;
            spriteImageCache.Clear();
            spriteBeforeImage.Source = null;
            spriteAfterImage.Source = null;
            spriteBeforeDimensions.Text = "No matching frame";
            spriteAfterDimensions.Text = "No matching frame";
            spriteFrameCounter.Text = "";
            spritePreviewPanel.Visibility = Visibility.Collapsed;
        }

        private void StepSpriteFrame(int change)
        {
            if (spriteComparison == null || spriteComparison.Frames.Count == 0)
                return;
            spriteFrameIndex = (spriteFrameIndex + change + spriteComparison.Frames.Count) %
                spriteComparison.Frames.Count;
            _ = LoadSpriteFrameAsync();
        }

        private async Task LoadSpriteFrameAsync()
        {
            var state = spriteComparison;
            if (state == null || state.Frames.Count == 0)
                return;
            long generation = ++spriteFrameGeneration;
            int index = spriteFrameIndex;
            SpriteFramePair pair = state.Frames[index];
            spriteFrameLoading = true;
            spriteFrameCounter.Text = "Frame " + (index + 1) + " / " + state.Frames.Count;
            spriteBeforeImage.Source = null;
            spriteAfterImage.Source = null;
            spriteBeforeDimensions.Text = pair.PreviousId == null ? "No matching frame" : "Loading…";
            spriteAfterDimensions.Text = pair.CurrentId == null ? "No matching frame" : "Loading…";
            try
            {
                BitmapImage before = pair.PreviousId == null ? null :
                    await ReadSpriteBitmapAsync(state, pair.PreviousId, before: true);
                if (generation != spriteFrameGeneration || !ReferenceEquals(state, spriteComparison))
                    return;
                spriteBeforeImage.Source = before;
                spriteBeforeDimensions.Text = before == null ? "(No image)" :
                    before.PixelWidth + " × " + before.PixelHeight + " px";

                BitmapImage after = pair.CurrentId == null ? null :
                    await ReadSpriteBitmapAsync(state, pair.CurrentId, before: false);
                if (generation != spriteFrameGeneration || !ReferenceEquals(state, spriteComparison))
                    return;
                spriteAfterImage.Source = after;
                spriteAfterDimensions.Text = after == null ? "(No image)" :
                    after.PixelWidth + " × " + after.PixelHeight + " px";
            }
            catch (Exception ex)
            {
                if (generation == spriteFrameGeneration)
                    spriteAfterDimensions.Text = "Preview unavailable: " + ex.Message;
            }
            finally
            {
                if (generation == spriteFrameGeneration)
                    spriteFrameLoading = false;
            }
        }

        private async Task<BitmapImage> ReadSpriteBitmapAsync(
            SpriteComparison state, string id, bool before)
        {
            string revision = before ? state.PreviousRevision : state.CurrentRevision;
            bool working = before ? state.PreviousWorking : state.CurrentWorking;
            string path = state.Folder + "/" + id + ".png";
            string key = state.Root + "\0" + (working ? "WORKTREE" : revision) + "\0" + path;
            if (spriteImageCache.TryGetValue(key, out BitmapImage cached))
                return cached;
            byte[] bytes = await Task.Run(() =>
                ReadSpriteFrameBytes(state.Root, path, revision, working));
            BitmapImage bitmap = null;
            if (bytes != null)
            {
                using var stream = new MemoryStream(bytes, writable: false);
                bitmap = new BitmapImage();
                bitmap.BeginInit();
                bitmap.CacheOption = BitmapCacheOption.OnLoad;
                bitmap.StreamSource = stream;
                bitmap.EndInit();
                bitmap.Freeze();
            }
            if (workspaceClosed || !ReferenceEquals(state, spriteComparison))
                return bitmap;
            if (spriteImageCache.Count >= 64)
                spriteImageCache.Clear();
            spriteImageCache[key] = bitmap;
            return bitmap;
        }

        private static byte[] ReadSpriteFrameBytes(string root, string path,
            string revision, bool working)
        {
            if (!ProjectState.IsNewSpriteResourcePath(path))
                return null;
            if (working)
            {
                string full = DataComparison.find(root, path);
                if (!File.Exists(full))
                    return null;
                var file = new FileInfo(full);
                return file.Length <= 8 * 1024 * 1024 ? File.ReadAllBytes(full) : null;
            }
            return string.IsNullOrWhiteSpace(revision)
                ? null : ReadGitImageBlob(root, revision + ":" + path);
        }

        private static SpriteComparison ReadSpriteComparison(string root,
            string upstream, string head, Change change)
        {
            string folder = change.BundleKey;
            bool committed = !change.Incoming &&
                PartChanges(change).All(x => x.Status == "Committed");
            string oldRevision = committed ? upstream : head;
            string newRevision = change.Incoming ? upstream : committed ? head : null;
            bool newWorking = !change.Incoming && !committed;
            var oldMetadata = ReadSpriteMetadata(root, folder, oldRevision, false);
            var newMetadata = ReadSpriteMetadata(root, folder, newRevision, newWorking);
            var ids = newMetadata.FrameIds.ToList();
            for (int i = 0; i < oldMetadata.FrameIds.Count; i++)
            {
                string id = oldMetadata.FrameIds[i];
                if (ids.Contains(id, StringComparer.OrdinalIgnoreCase))
                    continue;
                string next = oldMetadata.FrameIds.Skip(i + 1)
                    .FirstOrDefault(x => ids.Contains(x, StringComparer.OrdinalIgnoreCase));
                int at = next == null ? ids.Count :
                    ids.FindIndex(x => string.Equals(x, next, StringComparison.OrdinalIgnoreCase));
                ids.Insert(at, id);
            }
            var oldSet = new HashSet<string>(oldMetadata.FrameIds, StringComparer.OrdinalIgnoreCase);
            var newSet = new HashSet<string>(newMetadata.FrameIds, StringComparer.OrdinalIgnoreCase);
            var frames = ids.Select(id => new SpriteFramePair(id,
                oldSet.Contains(id) ? id : null, newSet.Contains(id) ? id : null)).ToArray();
            return new SpriteComparison(root, folder, oldRevision, newRevision, false,
                newWorking, frames, newMetadata.Fps > 0 ? newMetadata.Fps : oldMetadata.Fps);
        }

        private static SpriteMetadata ReadSpriteMetadata(string root, string folder,
            string revision, bool working)
        {
            string name = CollaborationResourceBundles.NameForKey(folder);
            string relative = folder + "/" + name + ".yy";
            string json = null;
            if (working)
            {
                string path = DataComparison.find(root, relative);
                if (File.Exists(path) && new FileInfo(path).Length <= 1024 * 1024)
                    json = File.ReadAllText(path, Encoding.UTF8);
            }
            else if (!string.IsNullOrWhiteSpace(revision) && revision != "(not configured)")
            {
                var result = Git(root, "show", revision + ":" + relative);
                if (result.Exit == 0 && result.Output.Length <= 1024 * 1024)
                    json = result.Output;
            }
            if (string.IsNullOrWhiteSpace(json))
                return new SpriteMetadata(Array.Empty<string>(), 12.0);
            try
            {
                using var parsed = JsonDocument.Parse(json,
                    new JsonDocumentOptions
                    {
                        AllowTrailingCommas = true,
                        CommentHandling = JsonCommentHandling.Disallow,
                        MaxDepth = 256
                    });
                JsonElement resource = parsed.RootElement;
                if (!resource.TryGetProperty("frames", out JsonElement arr) ||
                    arr.ValueKind != JsonValueKind.Array)
                    return new SpriteMetadata(Array.Empty<string>(), 12.0);
                string[] frameIds = arr.EnumerateArray()
                    .Select(frame => frame.ValueKind == JsonValueKind.Object &&
                        frame.TryGetProperty("name", out var nameValue) &&
                        nameValue.ValueKind == JsonValueKind.String
                        ? nameValue.GetString() : null)
                    .Where(id => id != null && Regex.IsMatch(id, @"^[A-Za-z0-9_-]{1,128}$"))
                    .Distinct(StringComparer.OrdinalIgnoreCase).Take(512).ToArray();
                double fps = 12;
                if (resource.TryGetProperty("sequence", out var sequence) &&
                    sequence.ValueKind == JsonValueKind.Object &&
                    sequence.TryGetProperty("playbackSpeed", out var speed) &&
                    speed.TryGetDouble(out double value) && value > 0)
                    fps = value;
                return new SpriteMetadata(frameIds, Math.Clamp(fps, 1, 30));
            }
            catch (JsonException)
            {
                return new SpriteMetadata(Array.Empty<string>(), 12);
            }
        }

        private static byte[] ReadGitImageBlob(string root, string spec, int maxBytes = 8 * 1024 * 1024)
        {
            var size = Git(root, "cat-file", "-s", spec);
            if (size.Exit != 0 || !int.TryParse(size.Output.Trim(), out int length) || length <= 0 || length > maxBytes)
                return null;
            using var process = GitProcess.Create(root);
            process.StartInfo.Environment["GCM_INTERACTIVE"] = "Never";
            process.StartInfo.ArgumentList.Add("cat-file");
            process.StartInfo.ArgumentList.Add("blob");
            process.StartInfo.ArgumentList.Add(spec);
            if (!process.Start())
                return null;
            using var output = new MemoryStream(length);
            Task<string> error = process.StandardError.ReadToEndAsync();
            Task copy = process.StandardOutput.BaseStream.CopyToAsync(output);
            if (!process.WaitForExit(30000))
            {
                try
                {
                    process.Kill(entireProcessTree: true);
                }
                catch
                {
                }
                return null;
            }
            Task.WaitAll(copy, error);
            return process.ExitCode == 0 && output.Length == length ? output.ToArray() : null;
        }

        private static SoundAudioSource ReadCollaborationSound(string root, string folder,
            string revision, bool working)
        {
            string name = CollaborationResourceBundles.NameForKey(folder);
            string metadata = folder + "/" + name + ".yy";
            string json;
            if (working)
            {
                string full = DataComparison.find(root, metadata);
                if (!File.Exists(full)) throw new FileNotFoundException(metadata);
                json = File.ReadAllText(full);
            }
            else
            {
                var result = Git(root, "show", revision + ":" + metadata);
                if (result.Exit != 0) throw new FileNotFoundException(metadata);
                json = result.Output;
            }
            using var document = JsonDocument.Parse(json, new JsonDocumentOptions { AllowTrailingCommas = true });
            string file = document.RootElement.GetProperty("soundFile").GetString();
            string path = folder + "/" + file;
            if (string.IsNullOrWhiteSpace(file) || Path.GetFileName(file) != file ||
                !ProjectState.IsNewSoundResourcePath(path) ||
                Path.GetExtension(file).Equals(".yy", StringComparison.OrdinalIgnoreCase))
                throw new InvalidDataException(metadata);
            if (working)
                return SoundAudioSource.from_file(DataComparison.find(root, path));
            return SoundAudioSource.from_bytes(ReadGitImageBlob(root, revision + ":" + path, 64 * 1024 * 1024), file);
        }

        private void AddSoundPreview(string label, Func<SoundAudioSource> resolve, string name)
        {
            mediaPreviewPanel.Children.Add(new TextBlock { Text = label, FontWeight = FontWeights.SemiBold });
            mediaPreviewPanel.Children.Add(SoundViewer.create_preview(resolve, name,
                (owner, message, title, image) => MessageBoxExtensions.ShowMewMewDialog(
                    owner, message, title, MessageBoxButton.OK, image)));
        }

        private void ShowCollaborationSound(Change change, string root, string upstream, string head)
        {
            bool committed = !change.Incoming && PartChanges(change).All(p => p.Status == "Committed");
            string before = committed ? upstream : head;
            string after = change.Incoming ? upstream : committed ? head : null;
            string folder = change.BundleKey, name = change.DisplayName;
            if (!string.IsNullOrWhiteSpace(before) && before != "(not configured)")
                AddSoundPreview("Previous", () => ReadCollaborationSound(root, folder, before, false), name);
            AddSoundPreview(change.Incoming ? "Incoming" : committed ? "Committed" : "Local",
                () => ReadCollaborationSound(root, folder, after, !change.Incoming && !committed), name);
        }

        internal static void ThemeTextBox(TextBox box)
        {
            if (box == null)
                return;
            box.SetResourceReference(Control.BackgroundProperty, SystemColors.ControlBrushKey);
            box.SetResourceReference(Control.ForegroundProperty, SystemColors.ControlTextBrushKey);
            box.SetResourceReference(Control.BorderBrushProperty, SystemColors.ActiveBorderBrushKey);
            box.SetResourceReference(TextBoxBase.SelectionBrushProperty, SystemColors.HighlightBrushKey);
            box.SetResourceReference(TextBoxBase.SelectionTextBrushProperty, SystemColors.HighlightTextBrushKey);
        }

        private void SetStatus(string message)
        {
            status.Text = message ?? string.Empty;
            status.Visibility = string.IsNullOrWhiteSpace(status.Text)
                ? Visibility.Collapsed : Visibility.Visible;
        }


        private void SetBusy(bool value)
        {
            busy = value;
            if (value && !dataFileOperation)
                InvalidateDataFileReview();
            operationProgress.IsIndeterminate = value;
            operationProgress.Visibility = value ? Visibility.Visible : Visibility.Collapsed;
            refresh.IsEnabled = !value;
            UpdateContextualActions();
        }

        private async Task Reload(bool checkRepository = false, bool allowCredentialUi = false)
        {
            if (busy || workspaceClosed)
                return;
            string chosen = workspace.Text.Trim();
            if (!Directory.Exists(chosen))
            {
                SetStatus("Choose a local Git repository.");
                return;
            }
            SetBusy(true);
            SetStatus("Checking local files…");
            try
            {
                mutationBusy = true;
                try
                {
                    await CollaborationTooltips.BackfillForReviewAsync(chosen);
                }
                catch (Exception ex)
                {
                    CollaborationExportLog.Write("UI REVIEW tooltip backfill deferred: " + ex.Message);
                }
                finally
                {
                    mutationBusy = false;
                }
                if (workspaceClosed || workspace.Text.Trim() != chosen)
                    return;
                string warning = null;
                if (checkRepository)
                {
                    bool connected = await Task.Run(() =>
                    {
                        var origin = Git(chosen, "remote", "get-url", "origin");
                        return origin.Exit == 0 && !string.IsNullOrWhiteSpace(origin.Output) &&
                            Git(chosen, "rev-parse", "--abbrev-ref", "--symbolic-full-name", "@{upstream}").Exit == 0;
                    });
                    if (connected)
                    {
                        if (workspaceClosed || workspace.Text.Trim() != chosen)
                            return;
                        SetStatus("Checking Repository…");
                        var fetched = await Task.Run(() => allowCredentialUi
                            ? GitWithCredentialUi(chosen, "fetch", "--no-tags", "origin")
                            : Git(chosen, "fetch", "--no-tags", "origin"));
                        if (fetched.Exit == 0)
                            SetStatus("Updating local changes…");
                        else
                            warning = allowCredentialUi ? "Could not refresh Repository: " + fetched.Error :
                                "Could not check the Repository automatically. Press Refresh to retry with authentication.";
                    }
                }
                if (workspaceClosed || workspace.Text.Trim() != chosen)
                    return;
                Snapshot reviewed = await Task.Run(() => Inspect(chosen, readOnly: true));
                if (workspaceClosed || workspace.Text.Trim() != chosen)
                    return;
                if (reviewed.HasHead && !reviewed.HeadsMatch && reviewed.Incoming.Count == 0 &&
                    !string.IsNullOrWhiteSpace(reviewed.UpstreamRevision) && reviewed.Upstream != "(not configured)" &&
                    CollaborationTooltips.OwnsReviewWorkspace(chosen) &&
                    Application.Current?.MainWindow is MainWindow reviewMain && !reviewMain.IsSaving &&
                    !WinEditorSafety.has_pending_changes(reviewMain))
                {
                    mutationBusy = true;
                    bool enabled = reviewMain.IsEnabled;
                    reviewMain.IsEnabled = false;
                    try
                    {
                        reviewed = await InspectAndFinalizeIncoming(chosen, reviewed);
                    }
                    finally
                    {
                        reviewMain.IsEnabled = enabled;
                        mutationBusy = false;
                    }
                }
                if (workspaceClosed || workspace.Text.Trim() != chosen)
                    return;
                snapshot = reviewed;
                DisplaySnapshot();
                FlagDescriptionMetadata.notify_changed();
                if (reviewed.Incoming.Any(change => ProjectState.IsNativeFolderLayoutPath(change.Path)) &&
                    Application.Current?.MainWindow is MainWindow main && !main.IsSaving &&
                    !main.has_uncompiled_code && AssetCollections.can_sync_folders(main.FilePath, reviewed.Root))
                {
                    string openWin = main.FilePath;
                    var data = main.Data;
                    mutationBusy = true;
                    try
                    {
                        string lastAccepted = WinTracking.LastIncomingNativeFolderCommit(openWin);
                        var remoteLayout = await Task.Run(() => IncomingFolders.Read(reviewed.Root, reviewed.Upstream,
                            lastAccepted, reviewed.UpstreamRevision, reviewed.HeadRevision, reviewed.Branch));
                        if (remoteLayout != null && ReferenceEquals(main.Data, data) &&
                            !main.IsSaving && !main.has_uncompiled_code && !workspaceClosed &&
                            ReferenceEquals(snapshot, reviewed) && workspace.Text.Trim() == chosen &&
                            AssetCollections.can_sync_folders(openWin, reviewed.Root) &&
                            WinTracking.LastIncomingNativeFolderCommit(openWin) == lastAccepted &&
                            (lastAccepted == remoteLayout.RemoteCommit || AssetCollections.MergeIncomingNativeFolders(
                                this, reviewed.Root, reviewed.Upstream, remoteLayout, automatic: true)))
                        {
                            var previous = WinTracking.GetNativeFolderBaseline(openWin);
                            bool fastForwarded = false;
                            if (previous != null && ReferenceEquals(main.Data, data) &&
                                !main.IsSaving && !main.has_uncompiled_code &&
                                AssetCollections.can_sync_folders(openWin, reviewed.Root) &&
                                WinTracking.LastIncomingNativeFolderCommit(openWin) == remoteLayout.RemoteCommit)
                            {
                                bool enabled = main.IsEnabled;
                                main.IsEnabled = false;
                                try
                                {
                                    fastForwarded = await Task.Run(() => IncomingFolders.fast_forward_folder(
                                        reviewed.Root, reviewed.Upstream, remoteLayout.RemoteCommit,
                                        remoteLayout.LocalCommit, remoteLayout.Branch));
                                    if (fastForwarded && ReferenceEquals(main.Data, data) &&
                                        AssetCollections.can_sync_folders(openWin, reviewed.Root))
                                    {
                                        var updated = FolderSync.CaptureMatchingLayout(reviewed.Root, remoteLayout.Layout);
                                        WinTracking.MarkNativeFolderPublished(openWin, previous, updated,
                                            WinTracking.GetWorkspace(openWin));
                                    }
                                }
                                finally
                                {
                                    main.IsEnabled = enabled;
                                }
                            }
                            if (fastForwarded)
                            {
                                snapshot = await Task.Run(() => Inspect(reviewed.Root, readOnly: true));
                                DisplaySnapshot();
                                SetStatus("Shared folder layout merged.");
                            }
                            else
                                SetStatus("Incoming folder layout merged.");
                        }
                    }
                    catch (Exception ex)
                    {
                        CollaborationExportLog.Write("Incoming folder auto-merge skipped: " +
                            ex.GetType().Name + ": " + ex.Message);
                        snapshot = await Task.Run(() => Inspect(reviewed.Root, readOnly: true));
                        DisplaySnapshot();
                    }
                    finally
                    {
                        mutationBusy = false;
                    }
                }
                if (warning != null)
                    SetStatus(warning);
            }
            catch (Exception ex)
            {
                if (!workspaceClosed)
                    SetStatus("Review unavailable: " + ex.Message);
            }
            finally
            {
                SetBusy(false);
            }
        }
    }
}
