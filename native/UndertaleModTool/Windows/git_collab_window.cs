using System;
using Microsoft.Win32;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Runtime.Versioning;
using System.Text.RegularExpressions;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Data;
using System.Windows.Documents;
using System.Windows.Media;
using UndertaleModLib;
using UndertaleModLib.Compiler;
using UndertaleModLib.Models;
using UndertaleModTool.Collaboration;

namespace UndertaleModTool
{
    [SupportedOSPlatform("windows7.0")]
    public sealed partial class GitCollaborationWindow : MewWindow
    {
        private readonly TextBlock workspaceTitle = new()
        {
            Text = "Collaboration",
            FontSize = 20,
            FontWeight = FontWeights.SemiBold
        };
        private readonly TextBlock workspaceMeta = new()
        {
            Margin = new Thickness(0, 5, 0, 0)
        };
        private readonly TextBlock workspacePath = new()
        {
            Margin = new Thickness(0, 3, 0, 0),
            TextWrapping = TextWrapping.Wrap
        };
        private readonly Button connectRepository = new() { Content = "Connect repository…", Margin = new Thickness(4), Padding = new Thickness(10, 4, 10, 4) };
        private readonly Button browse = new()
        {
            Content = "Change folder…",
            Padding = new Thickness(10, 4, 10, 4),
            Margin = new Thickness(4)
        };
        private readonly TabControl tabs = new() { Margin = new Thickness(8, 0, 8, 8) };
        private readonly Border actionBar = new();
        private readonly ListBox mine = new() { MinWidth = 275 };
        private readonly RichTextBox preview = new()
        {
            IsReadOnly = true,
            IsDocumentEnabled = false,
            FontFamily = new FontFamily("Consolas"),
            FontSize = 12,
            HorizontalScrollBarVisibility = ScrollBarVisibility.Auto,
            VerticalScrollBarVisibility = ScrollBarVisibility.Auto
        };

        private sealed class LocalImportRow : System.ComponentModel.INotifyPropertyChanged
        {
            public string DisplayName { get; init; }
            public string Detail { get; init; }
            public string Badge { get; init; }
            internal Func<string> Preview { get; init; }
            internal string Diff { get; set; }
            internal string[] MediaPaths { get; init; }
            internal int StripCount { get; init; }
            internal string[] TextureGroups { get; init; }
            internal string TextureGroup { get; set; }
            internal bool[] FrameSelection { get; init; }
            internal object ExistingResource { get; init; }
            private bool included = true;
            private bool available = true;
            public bool IsIncluded
            {
                get => included;
                set
                {
                    included = available && value;
                    if (included && FrameSelection != null && !FrameSelection.Any(frame => frame))
                    {
                        Array.Fill(FrameSelection, true);
                        PropertyChanged?.Invoke(this, new System.ComponentModel.PropertyChangedEventArgs(nameof(FrameSelection)));
                    }
                    PropertyChanged?.Invoke(this, new System.ComponentModel.PropertyChangedEventArgs(nameof(IsIncluded)));
                }
            }
            internal void set_frame_selection(int index, bool value)
            {
                if (FrameSelection == null)
                    return;
                bool hadFrames = FrameSelection.Any(frame => frame);
                if (index < 0)
                    Array.Fill(FrameSelection, value);
                else
                    FrameSelection[index] = value;
                bool hasFrames = FrameSelection.Any(frame => frame);
                if (!hasFrames)
                    IsIncluded = false;
                else if (!hadFrames)
                    IsIncluded = true;
                PropertyChanged?.Invoke(this, new System.ComponentModel.PropertyChangedEventArgs(nameof(FrameSelection)));
            }

            public bool IsAvailable
            {
                get => available;
                set
                {
                    available = value;
                    if (!value) IsIncluded = false;
                    PropertyChanged?.Invoke(this, new System.ComponentModel.PropertyChangedEventArgs(nameof(IsAvailable)));
                }
            }
            public event System.ComponentModel.PropertyChangedEventHandler PropertyChanged;
        }

        public static int[] review_gml_import(string folder, string[] names, string[] details,
            string[] actions, Func<string>[] previews)
        {
            if (names == null || details?.Length != names.Length || actions?.Length != names.Length ||
                previews?.Length != names.Length || names.Length == 0 || previews.Any(p => p == null))
                throw new ArgumentException(nameof(names));
            var app = Application.Current ?? throw new InvalidOperationException();
            if (!app.Dispatcher.CheckAccess())
                return app.Dispatcher.Invoke(() => review_gml_import(folder, names, details, actions, previews));
            var rows = names.Select((name, i) => new LocalImportRow
            {
                DisplayName = name, Detail = details[i], Badge = actions[i], Preview = previews[i]
            }).ToArray();
            var dialog = new GitCollaborationWindow(app.MainWindow, rows, folder);
            if (ShowOwnedDialog(dialog) != true)
                return null;
            return Enumerable.Range(0, rows.Length).Where(i => rows[i].IsIncluded).ToArray();
        }


        private GitCollaborationWindow(Window owner, LocalImportRow[] localImport, string importFolder, string importTitle = null)
        {
            Title = localImport == null ? "Mew Mew Collaboration" : importTitle ?? "Review GML Import";
            Width = 900;
            Height = 600;
            MinWidth = 720;
            MinHeight = 450;
            Owner = owner;
            ShowInTaskbar = owner == null;
            WindowStartupLocation = Owner != null
                ? WindowStartupLocation.CenterOwner
                : WindowStartupLocation.CenterScreen;
            Loaded += (_, _) => CollaborationExportLog.Write("UI REVIEW window opened");
            Closing += (_, e) =>
            {
                if (!e.Cancel && IsActive && Owner is Window returnTo &&
                    returnTo.IsVisible && returnTo.IsEnabled &&
                    returnTo.WindowState != WindowState.Minimized &&
                    !returnTo.Dispatcher.HasShutdownStarted)
                    returnTo.Activate();
            };
            Closed += (_, _) =>
            {
                CollaborationExportLog.Write(
                    "UI REVIEW window closed; owner visible: " +
                    (Owner?.IsVisible == true ? "yes" : "no"));
            };

            ThemeRichTextBox(preview);
            ThemeListBox(mine);
            ApplyChangeItemTemplate(mine, localImport != null);
            if (localImport == null)
            {
                ThemeListBox(incoming);
                ThemeListBox(incomingCommits);
                apply_search_filter(mine);
                apply_search_filter(incoming);
                ApplyChangeItemTemplate(incoming);
            }
            ThemeTabs(tabs);
            if (localImport == null)
            {
                ThemeButton(visibilityButton);
                foreach (CheckBox option in new[]
                {
                    showCode, showSprites, showSounds, showRooms, showOther, showGridOnly
                })
                {
                    ThemeCheckBox(option);
                    option.Checked += (_, _) => DisplaySnapshot();
                    option.Unchecked += (_, _) => DisplaySnapshot();
                }

                var visibilityOptions = new StackPanel();
                visibilityOptions.Children.Add(showCode);
                visibilityOptions.Children.Add(showSprites);
                visibilityOptions.Children.Add(showSounds);
                visibilityOptions.Children.Add(showRooms);
                visibilityOptions.Children.Add(showOther);
                var separator = new Separator { Margin = new Thickness(6, 5, 6, 5) };
                separator.SetResourceReference(Control.BackgroundProperty, SystemColors.ActiveBorderBrushKey);
                visibilityOptions.Children.Add(separator);
                visibilityOptions.Children.Add(showGridOnly);

                ConfigureVisibilityPopup(visibilityButton, visibilityPopup, visibilityOptions);
                Closed += (_, _) => visibilityPopup.IsOpen = false;

            }
            var root = new DockPanel();
            Content = root;

            var headerCard = new Border
            {
                Margin = new Thickness(12, 12, 12, 6),
                Padding = new Thickness(16, 13, 14, 13),
                BorderThickness = new Thickness(1),
                CornerRadius = new CornerRadius(8)
            };
            headerCard.SetResourceReference(Border.BackgroundProperty, SystemColors.ControlBrushKey);
            headerCard.SetResourceReference(Border.BorderBrushProperty, SystemColors.ActiveBorderBrushKey);
            DockPanel.SetDock(headerCard, Dock.Top);
            root.Children.Add(headerCard);

            var headerGrid = new Grid();
            headerGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            headerGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            headerCard.Child = headerGrid;

            var identity = new StackPanel { VerticalAlignment = VerticalAlignment.Center };
            identity.Children.Add(workspaceTitle);
            identity.Children.Add(workspaceMeta);
            identity.Children.Add(workspacePath);
            headerGrid.Children.Add(identity);

            if (localImport == null)
            {
                var headerActions = new WrapPanel
                {
                    HorizontalAlignment = HorizontalAlignment.Right,
                    VerticalAlignment = VerticalAlignment.Top,
                    Margin = new Thickness(14, 0, 0, 0)
                };
                Grid.SetColumn(headerActions, 1);
                headerGrid.Children.Add(headerActions);

                var howItWorks = new Button
                {
                    Content = "Guide",
                    Padding = new Thickness(10, 4, 10, 4),
                    Margin = new Thickness(4)
                };
                ThemeButton(howItWorks);
                ThemeButton(browse);
                ThemeButton(connectRepository);
                headerActions.Children.Add(howItWorks);
                headerActions.Children.Add(connectRepository);
                headerActions.Children.Add(browse);
                howItWorks.Click += (_, _) => ShowCollaborationMessage(this, "How Collaboration works",
                    "Mine shows the changes you made. After you export, select the changed resources from the list, name, and commit them. " +
                    "Then, use Push changes to share them with other collaborators.\n\n" +
                    "Incoming shows the changes made by other people. Use Apply to data file to import them and remove them from the Incoming list.\n\n" +
                    "You can right-click changes from Mine or Incoming to reject them.\n\n" +
                    "View history shows the commit history of a resource.\n\n" +
                    "To accept files from the datafiles folder, use Apply to data file. " +
                    "They are copied to your DELTARUNE installation. Tooltip changes are accepted together.");

                browse.Click += (_, _) =>
                {
                    if (busy || workspaceClosed || Application.Current?.MainWindow is not MainWindow main ||
                        !main.can_configure_collaboration())
                        return;
                    var data = main.Data;
                    string path = main.FilePath;
                    var dialog = new OpenFolderDialog
                    {
                        Title = "Choose a project folder for collaboration"
                    };
                    if (Directory.Exists(workspace.Text))
                        dialog.InitialDirectory = workspace.Text;
                    if (dialog.ShowDialog(this) != true || !ReferenceEquals(main.Data, data) ||
                        main.FilePath != path || !main.can_configure_collaboration())
                        return;

                    string prepared = PrepareWorkspace(this, dialog.FolderName);
                    if (prepared == null || workspaceClosed || !ReferenceEquals(main.Data, data) ||
                        main.FilePath != path || !main.can_configure_collaboration())
                        return;
                    ShowAt(prepared, null);
                };
                connectRepository.Click += (_, _) =>
                {
                    if (busy || workspaceClosed || snapshot == null ||
                        Application.Current?.MainWindow is not MainWindow main || !main.can_configure_collaboration())
                        return;
                    var data = main.Data;
                    string path = main.FilePath;
                    string prepared = PrepareWorkspace(this, snapshot.Root);
                    if (prepared == null || workspaceClosed || !ReferenceEquals(main.Data, data) ||
                        main.FilePath != path || !main.can_configure_collaboration())
                        return;
                    ShowAt(prepared, null);
                };

                var statusRow = new DockPanel();
                ThemeButton(cancelDataFileComparison);
                DockPanel.SetDock(cancelDataFileComparison, Dock.Right);
                statusRow.Children.Add(cancelDataFileComparison);
                statusRow.Children.Add(status);
                DockPanel.SetDock(statusRow, Dock.Top);
                root.Children.Add(statusRow);
                ThemeButton(refresh);
                operationProgress.SetResourceReference(Control.BackgroundProperty, SystemColors.ControlBrushKey);
                operationProgress.SetResourceReference(Control.ForegroundProperty, SystemColors.HighlightBrushKey);
                operationProgress.SetResourceReference(Control.BorderBrushProperty, SystemColors.ActiveBorderBrushKey);
                DockPanel.SetDock(operationProgress, Dock.Top);
                root.Children.Add(operationProgress);

                var filterRow = new DockPanel
                {
                    Margin = new Thickness(12, 0, 12, 6)
                };
                DockPanel.SetDock(filterRow, Dock.Top);
                root.Children.Add(filterRow);
                DockPanel.SetDock(refresh, Dock.Right);
                filterRow.Children.Add(refresh);
                ThemeButton(showHiddenChanges);
                DockPanel.SetDock(showHiddenChanges, Dock.Right);
                filterRow.Children.Add(showHiddenChanges);
                DockPanel.SetDock(visibilityButton, Dock.Right);
                filterRow.Children.Add(visibilityButton);
                filterRow.Children.Add(visibilityPopup);
                ThemeTextBox(resourceSearch);
                var searchPanel = new Grid
                {
                    Width = 310,
                    HorizontalAlignment = HorizontalAlignment.Left,
                    Margin = new Thickness(0, 4, 8, 4)
                };
                searchPanel.Children.Add(resourceSearch);
                var searchPlaceholder = new TextBlock
                {
                    Text = "Search resources...",
                    Margin = new Thickness(8, 0, 6, 0),
                    VerticalAlignment = VerticalAlignment.Center,
                    IsHitTestVisible = false
                };
                searchPlaceholder.SetResourceReference(TextBlock.ForegroundProperty, SystemColors.GrayTextBrushKey);
                searchPanel.Children.Add(searchPlaceholder);
                filterRow.Children.Add(searchPanel);
                resourceSearch.TextChanged += (_, _) =>
                {
                    searchPlaceholder.Visibility = resourceSearch.Text.Length == 0
                        ? Visibility.Visible : Visibility.Collapsed;
                    RefreshResourceSearch(mine);
                    RefreshResourceSearch(incoming);
                    RefreshResourceSearch(dataFileList);
                    UpdateContextualActions();
                };

            }
            else
            {
                workspaceTitle.Text = importTitle ?? "Import GML";
                workspaceMeta.Text = importTitle == null ? "Review code and object metadata. Only checked resources will be imported." : "Only checked resources will be imported.";
                workspacePath.Text = importFolder;
            }

            {
                actionBar.Margin = new Thickness(12, 6, 12, 12);
                actionBar.Padding = new Thickness(8, 6, 8, 6);
                actionBar.BorderThickness = new Thickness(1);
                actionBar.CornerRadius = new CornerRadius(6);
                actionBar.SetResourceReference(Border.BackgroundProperty, SystemColors.ControlBrushKey);
                actionBar.SetResourceReference(Border.BorderBrushProperty, SystemColors.ActiveBorderBrushKey);
                DockPanel.SetDock(actionBar, Dock.Bottom);
                root.Children.Add(actionBar);
                var actionDock = new DockPanel { LastChildFill = false };
                actionBar.Child = actionDock;
                var leftActions = new WrapPanel();
                var rightActions = new WrapPanel { HorizontalAlignment = HorizontalAlignment.Right };
                DockPanel.SetDock(rightActions, Dock.Right);
                actionDock.Children.Add(rightActions);
                actionDock.Children.Add(leftActions);
                if (localImport == null)
                {
                    ThemeButton(hideFromMine);
                    ThemeButton(createDraft);
                    ThemeButton(commitDraft);
                    ThemeButton(changeDatafileDestination);
                    ThemeButton(mergeIncomingFolders);
                    ThemeButton(acceptIncoming);
                    ThemeButton(keepMine);
                    ThemeButton(applyToWin);
                    ThemeButton(rejectAllIncoming);
                    ThemeButton(exportMineAudit);
                    ThemeButton(resourceHistory);
                    ThemeButton(initialSnapshot);
                    ThemeButton(publish);
                    leftActions.Children.Add(createDraft);
                    if (PrivateConfiguration.IsOsmo)
                        leftActions.Children.Add(exportMineAudit);
                    leftActions.Children.Add(commitDraft);
                    leftActions.Children.Add(hideFromMine);
                    rightActions.Children.Add(initialSnapshot);
                    rightActions.Children.Add(publish);
                    rightActions.Children.Add(resourceHistory);
                    rightActions.Children.Add(keepMine);
                    rightActions.Children.Add(acceptIncoming);
                    rightActions.Children.Add(changeDatafileDestination);
                    rightActions.Children.Add(rejectAllIncoming);
                    rightActions.Children.Add(mergeIncomingFolders);
                    rightActions.Children.Add(applyToWin);
                    actionBar.Visibility = Visibility.Collapsed;
                }
                else
                {
                    var all = new Button { Content = "Select all", Margin = new Thickness(4), Padding = new Thickness(10, 4, 10, 4) };
                    var none = new Button { Content = "Select none", Margin = new Thickness(4), Padding = new Thickness(10, 4, 10, 4) };
                    bool graphicsImport = localImport.All(row => row.StripCount > 0);
                    var import = new Button { Content = "Import", Margin = new Thickness(4), Padding = new Thickness(10, 4, 10, 4), IsDefault = !graphicsImport };
                    if (graphicsImport)
                        PreviewKeyDown += graphics_key_down;
                    var cancel = new Button { Content = "Cancel", Margin = new Thickness(4), Padding = new Thickness(10, 4, 10, 4), IsCancel = true };
                    foreach (var button in new[] { all, none, import, cancel }) ThemeButton(button);
                    leftActions.Children.Add(all);
                    leftActions.Children.Add(none);
                    rightActions.Children.Add(import);
                    rightActions.Children.Add(cancel);
                    all.Click += (_, _) => { foreach (var row in localImport) row.IsIncluded = true; };
                    none.Click += (_, _) => { foreach (var row in localImport) row.IsIncluded = false; };
                    import.Click += (_, _) => { if (localImport.Any(row => row.IsIncluded)) DialogResult = true; };
                    foreach (var row in localImport)
                        row.PropertyChanged += (_, _) => import.IsEnabled = localImport.Any(item => item.IsIncluded);
                }
            }

            var content = new Grid();
            content.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(330) });
            content.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(6) });
            content.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            root.Children.Add(content);
            if (localImport == null)
            {
                mine.SelectionMode = SelectionMode.Extended;
                incoming.SelectionMode = SelectionMode.Extended;
                incomingCommits.SelectionMode = SelectionMode.Extended;
                var rejectMineSelection = new MenuItem { Header = "Reject selected changes…" };
                rejectMineSelection.Click += async (_, _) => await RejectSelectedMine();
                mine.ContextMenu = new ContextMenu();
                var createBundle = new MenuItem { Header = "Create bundle…" };
                var addToBundle = new MenuItem { Header = "Add to bundle…" };
                var removeFromBundle = new MenuItem { Header = "Remove from bundle" };
                createBundle.Click += async (_, _) => await CreateCustomBundle();
                mine.ContextMenu.Items.Add(createBundle);
                mine.ContextMenu.Items.Add(addToBundle);
                mine.ContextMenu.Items.Add(removeFromBundle);
                mine.ContextMenu.Items.Add(new Separator());
                mine.ContextMenu.Items.Add(rejectMineSelection);
                if (PrivateConfiguration.IsOsmo)
                {
                    var selectByNames = new MenuItem { Header = "Select by resource names…" };
                    selectByNames.Click += (_, _) => SelectMineByResourceNames();
                    mine.ContextMenu.Items.Add(new Separator());
                    mine.ContextMenu.Items.Add(selectByNames);
                    mine.ContextMenuOpening += (_, _) =>
                        selectByNames.IsEnabled = !busy && snapshot?.HasHead == true && tabs.SelectedIndex == 0;
                }
                mine.ContextMenuOpening += (_, _) =>
                {
                    RefreshCustomBundleMenu(createBundle, addToBundle, removeFromBundle);
                    rejectMineSelection.IsEnabled = !busy && snapshot?.HasHead == true &&
                        mine.SelectedItems.Cast<Change>().Any() &&
                        mine.SelectedItems.Cast<Change>().SelectMany(PartChanges)
                            .All(change => change.Status is "Modified" or "Deleted" or "Untracked");
                };
                var rejectIncomingSelection = new MenuItem { Header = "Reject selected changes…" };
                rejectIncomingSelection.Click += async (_, _) => await RejectSelectedIncomingChanges();
                var resolveIncomingSelection = new MenuItem { Header = "Resolve Changes…" };
                resolveIncomingSelection.Click += async (_, _) => await ShowIncomingGmlMergePreview();
                incoming.ContextMenu = new ContextMenu();
                incoming.ContextMenu.Items.Add(resolveIncomingSelection);
                incoming.ContextMenu.Items.Add(rejectIncomingSelection);
                incoming.ContextMenuOpening += (_, _) =>
                {
                    resolveIncomingSelection.Visibility = !busy && snapshot != null &&
                        can_open_merge(incoming.SelectedItems.Cast<Change>().SelectMany(PartChanges).ToArray())
                        ? Visibility.Visible : Visibility.Collapsed;
                    rejectIncomingSelection.IsEnabled = !busy && snapshot?.HasHead == true &&
                        incoming.SelectedItems.Cast<Change>().Any();
                };
                var rejectIncomingCommit = new MenuItem { Header = "Reject selected commit…" };
                rejectIncomingCommit.Click += async (_, _) => await RejectSelectedIncomingCommit();
                incomingCommits.ContextMenu = new ContextMenu();
                incomingCommits.ContextMenu.Items.Add(rejectIncomingCommit);
                incomingCommits.ContextMenuOpening += (_, _) =>
                {
                    rejectIncomingCommit.IsEnabled = !busy && snapshot != null &&
                        incomingCommits.SelectedItems.Count == 1 &&
                        incomingCommits.SelectedItem is CommitSummary;
                };
                tabs.Items.Add(new TabItem { Header = "Mine", Content = mine });
                var incomingPanel = new DockPanel();
                var commitHeading = new TextBlock
                {
                    Text = "Incoming commits",
                    Margin = new Thickness(4, 6, 4, 4),
                    TextWrapping = TextWrapping.Wrap
                };
                DockPanel.SetDock(commitHeading, Dock.Top);
                incomingPanel.Children.Add(commitHeading);
                DockPanel.SetDock(incomingCommits, Dock.Top);
                incomingPanel.Children.Add(incomingCommits);
                incomingPanel.Children.Add(incoming);
                tabs.Items.Add(new TabItem { Header = "Incoming", Content = incomingPanel });
                InitializeDataFileTab();
                tabs.SelectedIndex = 0;
            }
            else
            {
                mine.SelectionMode = SelectionMode.Single;
                mine.ItemsSource = localImport;
                tabs.Items.Add(new TabItem { Header = "Import " + localImport.Length, Content = mine });
                tabs.SelectedIndex = 0;
            }
            Grid.SetColumn(tabs, 0);
            content.Children.Add(tabs);

            var splitter = new GridSplitter
            {
                Width = 6,
                HorizontalAlignment = HorizontalAlignment.Stretch,
                VerticalAlignment = VerticalAlignment.Stretch,
                Margin = new Thickness(0, 28, 0, 8)
            };
            splitter.SetResourceReference(BackgroundProperty, SystemColors.ActiveBorderBrushKey);
            Grid.SetColumn(splitter, 1);
            content.Children.Add(splitter);

            var previewPanel = new DockPanel { Margin = new Thickness(8, 0, 12, 0) };
            Grid.SetColumn(previewPanel, 2);
            content.Children.Add(previewPanel);
            var label = new TextBlock
            {
                Text = "Comparison",
                FontWeight = FontWeights.SemiBold,
                Margin = new Thickness(0, 5, 0, 8)
            };
            DockPanel.SetDock(label, Dock.Top);
            previewPanel.Children.Add(label);
            DockPanel.SetDock(mediaPreviewPanel, Dock.Top);
            previewPanel.Children.Add(mediaPreviewPanel);
            if (localImport != null)
            {
                previewPanel.Children.Add(preview);
                Closed += (_, _) => clear_media_preview();
                mine.SelectionChanged += (_, _) =>
                {
                    clear_media_preview();
                    if (mine.SelectedItem is not LocalImportRow row)
                        return;
                    try
                    {
                        row.Diff ??= row.Preview();
                        SetDiffPreview(row.Diff);
                        preview.ScrollToHome();
                        preview.ScrollToHorizontalOffset(0);
                        show_media_preview(row);
                    }
                    catch (Exception ex)
                    {
                        clear_media_preview();
                        if (row.MediaPaths == null)
                            row.IsAvailable = false;
                        SetPreviewText("Resource preview unavailable: " + (ex.InnerException?.Message ?? ex.Message));
                    }
                };
                mine.SelectedIndex = 0;
                return;
            }
            ThemeButton(spritePreviousButton);
            ThemeButton(spritePlaybackButton);
            ThemeButton(spriteNextButton);
            var frameBar = new StackPanel
            {
                Orientation = Orientation.Horizontal,
                Margin = new Thickness(0, 0, 0, 8)
            };
            frameBar.Children.Add(spritePreviousButton);
            frameBar.Children.Add(spritePlaybackButton);
            frameBar.Children.Add(spriteNextButton);
            frameBar.Children.Add(spriteFrameCounter);
            spritePreviewPanel.Children.Add(frameBar);
            var comparisonGrid = new Grid();
            comparisonGrid.ColumnDefinitions.Add(new ColumnDefinition());
            comparisonGrid.ColumnDefinitions.Add(new ColumnDefinition());
            var beforeColumn = make_comparison_column(spriteBeforeLabel, spriteBeforeImage, spriteBeforeDimensions);
            var afterColumn = make_comparison_column(spriteAfterLabel, spriteAfterImage, spriteAfterDimensions);
            Grid.SetColumn(afterColumn, 1);
            comparisonGrid.Children.Add(beforeColumn);
            comparisonGrid.Children.Add(afterColumn);
            spritePreviewPanel.Children.Add(comparisonGrid);
            DockPanel.SetDock(spritePreviewPanel, Dock.Top);
            previewPanel.Children.Add(spritePreviewPanel);
            spritePreviousButton.Click += (_, _) => StepSpriteFrame(-1);
            spriteNextButton.Click += (_, _) => StepSpriteFrame(1);
            spritePlaybackButton.Click += (_, _) =>
            {
                if (spritePlaybackTimer.IsEnabled)
                    StopSpritePlayback();
                else if (spriteComparison != null && spriteComparison.Frames.Count > 1)
                {
                    spritePlaybackTimer.Interval = TimeSpan.FromSeconds(1.0 /
                        Math.Clamp(spriteComparison.Fps, 1, 30));
                    spritePlaybackTimer.Start();
                    spritePlaybackButton.Content = "Pause";
                }
            };
            spritePlaybackTimer.Tick += (_, _) =>
            {
                if (!spriteFrameLoading)
                    StepSpriteFrame(1);
            };
            Closed += (_, _) => StopSpritePlayback();
            previewPanel.Children.Add(preview);

            Closed += (_, _) =>
            {
                workspaceClosed = true;
                ++diffPreviewGeneration;
                ClearSpriteComparison();
            };
            Closing += (_, e) => { if (mutationBusy) e.Cancel = true; };
            refresh.Click += async (_, _) =>
            {
                if (IsDataFileTab)
                    await RefreshDataFileComparison();
                else
                    await Reload(true, true);
            };
            hideFromMine.Click += async (_, _) => await HideSelectedMine();
            showHiddenChanges.Click += (_, _) => ShowHiddenMine();
            resourceHistory.Click += async (_, _) => await ShowSelectedResourceHistory();
            createDraft.Click += (_, _) => CreateNamedDraft();
            commitDraft.Click += async (_, _) => await CommitNamedDraft();
            changeDatafileDestination.Click += (_, _) => set_incoming_dest();
            mergeIncomingFolders.Click += async (_, _) => await MergeSelectedIncomingFolders();
            applyToWin.Click += async (_, _) =>
            {
                if (IsDataFileTab)
                    await ApplySelectedDataFile();
                else
                    await ApplySelectedToWin();
            };
            rejectAllIncoming.Click += async (_, _) => await RejectAllIncoming();
            acceptIncoming.Click += async (_, _) => await merge_conflicts(true);
            keepMine.Click += async (_, _) => await merge_conflicts(false);
            exportMineAudit.Click += async (_, _) => await ExportMineAudit();
            initialSnapshot.Click += async (_, _) => await CommitInitialSnapshot();
            publish.Click += async (_, _) => await PublishCommits();
            mine.SelectionChanged += (_, e) =>
            {
                if (refreshingResourceSearch)
                    return;
                if (ComparisonSelection<Change>(mine, e) is Change change)
                    _ = ShowDiff(change);
                else if (tabs.SelectedIndex == 0)
                    ClearResourcePreview();
                UpdateContextualActions();
                QueueResourceSearchRefresh(mine, e);
            };
            incoming.SelectionChanged += (_, e) =>
            {
                if (refreshingResourceSearch || selecting_incoming)
                    return;
                selecting_incoming = true;
                try
                {
                    incomingCommits.SelectedItems.Clear();
                }
                finally
                {
                    selecting_incoming = false;
                }
                if (ComparisonSelection<Change>(incoming, e) is Change change)
                    _ = ShowDiff(change);
                else if (tabs.SelectedIndex == 1)
                    ClearResourcePreview();
                UpdateContextualActions();
                QueueResourceSearchRefresh(incoming, e);
            };
            incomingCommits.SelectionChanged += (_, _) =>
            {
                if (!selecting_incoming)
                    SelectIncomingCommitResources();
            };
            tabs.SelectionChanged += (_, e) =>
            {
                if (!ReferenceEquals(e.Source, tabs))
                    return;
                ++diffPreviewGeneration;
                ClearSpriteComparison();
                if (tabs.SelectedIndex == 0 && mine.SelectedItem is Change a)
                    _ = ShowDiff(a);
                else if (tabs.SelectedIndex == 1 && incoming.SelectedItem is Change b)
                    _ = ShowDiff(b);
                else if (IsDataFileTab)
                    _ = OnDataFileTabSelected();
                else
                    ClearResourcePreview();
                UpdateContextualActions();
            };

            workspaceTitle.Text = "Collaboration";
            workspaceMeta.Text = "Choose a project folder";
            workspacePath.Text = string.Empty;
            status.Text = string.Empty;
            UpdateContextualActions();
        }

        private static void ApplyChangeItemTemplate(ListBox list, bool localImport = false)
        {
            var template = new DataTemplate(localImport ? typeof(LocalImportRow) : typeof(Change));
            var panel = new FrameworkElementFactory(typeof(StackPanel));
            panel.SetValue(FrameworkElement.MarginProperty, new Thickness(6, 4, 6, 4));

            Style RowTextStyle()
            {
                var style = new Style(typeof(TextBlock));
                style.Setters.Add(new Setter(TextBlock.ForegroundProperty,
                    new DynamicResourceExtension(SystemColors.ControlTextBrushKey)));
                var selected = new DataTrigger
                {
                    Binding = new Binding("IsSelected")
                    {
                        RelativeSource = new RelativeSource(RelativeSourceMode.FindAncestor,
                            typeof(ListBoxItem), 1)
                    },
                    Value = true
                };
                selected.Setters.Add(new Setter(TextBlock.ForegroundProperty,
                    new DynamicResourceExtension(SystemColors.HighlightTextBrushKey)));
                style.Triggers.Add(selected);
                return style;
            }

            var path = new FrameworkElementFactory(typeof(TextBlock));
            path.SetBinding(TextBlock.TextProperty, new Binding(nameof(Change.DisplayName)));
            path.SetValue(FrameworkElement.StyleProperty, RowTextStyle());
            path.SetValue(TextBlock.FontWeightProperty, FontWeights.SemiBold);
            path.SetValue(TextBlock.TextTrimmingProperty, TextTrimming.CharacterEllipsis);
            panel.AppendChild(path);

            var details = new FrameworkElementFactory(typeof(TextBlock));
            details.SetBinding(TextBlock.TextProperty, new Binding(nameof(Change.Detail)));
            details.SetValue(FrameworkElement.StyleProperty, RowTextStyle());
            details.SetValue(TextBlock.FontSizeProperty, 11.0);
            details.SetValue(TextBlock.OpacityProperty, 0.85);
            panel.AppendChild(details);

            var badge = new FrameworkElementFactory(typeof(Border));
            badge.SetValue(Border.CornerRadiusProperty, new CornerRadius(8));
            badge.SetValue(Border.PaddingProperty, new Thickness(7, 1, 7, 1));
            badge.SetValue(FrameworkElement.MarginProperty, new Thickness(0, 4, 0, 0));
            badge.SetValue(FrameworkElement.HorizontalAlignmentProperty, HorizontalAlignment.Left);
            badge.SetResourceReference(Border.BackgroundProperty, SystemColors.ControlLightBrushKey);
            var badgeText = new FrameworkElementFactory(typeof(TextBlock));
            badgeText.SetBinding(TextBlock.TextProperty, new Binding(nameof(Change.Badge)));
            badgeText.SetResourceReference(TextBlock.ForegroundProperty, SystemColors.ControlTextBrushKey);
            badgeText.SetValue(TextBlock.FontSizeProperty, 11.0);
            badge.AppendChild(badgeText);
            panel.AppendChild(badge);

            if (localImport)
            {
                var dock = new FrameworkElementFactory(typeof(DockPanel));
                var check = new FrameworkElementFactory(typeof(CheckBox));
                check.SetValue(DockPanel.DockProperty, Dock.Left);
                check.SetValue(FrameworkElement.VerticalAlignmentProperty, VerticalAlignment.Center);
                check.SetValue(FrameworkElement.MarginProperty, new Thickness(8, 0, 0, 0));
                check.SetBinding(ToggleButton.IsCheckedProperty, new Binding(nameof(LocalImportRow.IsIncluded))
                    { Mode = BindingMode.TwoWay, UpdateSourceTrigger = UpdateSourceTrigger.PropertyChanged });
                check.SetBinding(UIElement.IsEnabledProperty, new Binding(nameof(LocalImportRow.IsAvailable)));
                check.AddHandler(FrameworkElement.LoadedEvent, new RoutedEventHandler((sender, _) => ThemeCheckBox((CheckBox)sender)));
                dock.AppendChild(check);
                dock.AppendChild(panel);
                template.VisualTree = dock;
            }
            else
                template.VisualTree = panel;
            list.ItemTemplate = template;
        }


        private static SolidColorBrush ThemeBrush(string value, Color fallback)
        {
            Color color = fallback;
            try
            {
                if (System.Windows.Media.ColorConverter.ConvertFromString(value) is Color parsed)
                    color = parsed;
            }
            catch
            {
            }
            var brush = new SolidColorBrush(color);
            if (brush.CanFreeze)
                brush.Freeze();
            return brush;
        }

        internal static void ThemeRichTextBox(RichTextBox box)
        {
            if (box == null)
                return;
            box.SetResourceReference(Control.BackgroundProperty, SystemColors.ControlBrushKey);
            box.SetResourceReference(Control.ForegroundProperty, SystemColors.ControlTextBrushKey);
            box.SetResourceReference(Control.BorderBrushProperty, SystemColors.ActiveBorderBrushKey);
            box.SetResourceReference(TextBoxBase.SelectionBrushProperty, SystemColors.HighlightBrushKey);
            box.SetResourceReference(TextBoxBase.SelectionTextBrushProperty, SystemColors.HighlightTextBrushKey);
            box.Document.PagePadding = new Thickness(4);
            box.Document.PageWidth = 100000;
        }


        private static void ActivateDialogOwner(Window owner)
        {
            if (owner != null && !owner.IsActive && owner.IsVisible && owner.IsEnabled &&
                owner.WindowState != WindowState.Minimized && !owner.Dispatcher.HasShutdownStarted)
                owner.Activate();
        }

        private static bool? ShowOwnedDialog(Window dialog)
        {
            if (dialog == null)
                return null;
            ActivateDialogOwner(dialog.Owner);
            return dialog.ShowDialog();
        }

        private void SetPreviewText(string text)
        {
            preview.Document.Blocks.Clear();
            var paragraph = new Paragraph
            {
                Margin = new Thickness(0),
                FontFamily = preview.FontFamily,
                FontSize = preview.FontSize
            };
            paragraph.Inlines.Add(new Run(text ?? string.Empty));
            preview.Document.Blocks.Add(paragraph);
        }

        private static bool dark_theme()
        {
            Color color = NativeTheme.current(Settings.Instance).Control;
            return (color.R * 299 + color.G * 587 + color.B * 114) < 128000;
        }


        private static bool get_visible_diff_code(string raw, out string line)
        {
            line = string.Empty;
            if (string.IsNullOrEmpty(raw) || raw.StartsWith("diff --git", StringComparison.Ordinal) ||
                raw.StartsWith("index ", StringComparison.Ordinal) ||
                raw.StartsWith("--- ", StringComparison.Ordinal) || raw.StartsWith("+++ ", StringComparison.Ordinal))
                return false;
            if (raw.StartsWith("@@", StringComparison.Ordinal))
            {
                int closing = raw.IndexOf("@@", 2, StringComparison.Ordinal);
                if (closing < 0)
                    return false;
                line = raw.Substring(closing + 2).TrimStart();
                return line.Length > 0;
            }
            line = raw.Length > 0 && (raw[0] == '+' || raw[0] == '-' || raw[0] == ' ')
                ? raw.Substring(1) : raw;
            return true;
        }


        private static HashSet<string> collect_locals(IEnumerable<string> diffLines)
        {
            var names = new HashSet<string>(StringComparer.Ordinal);
            foreach (string raw in diffLines ?? Array.Empty<string>())
            {
                if (!get_visible_diff_code(raw, out string line))
                    continue;
                foreach (Match match in Regex.Matches(line,
                    @"\b(?:var|static)\s+([A-Za-z_][A-Za-z0-9_]*)"))
                    names.Add(match.Groups[1].Value);
                foreach (Match function in Regex.Matches(line,
                    @"\bfunction(?:\s+[A-Za-z_][A-Za-z0-9_]*)?\s*\(([^)]*)\)"))
                {
                    foreach (string rawArg in function.Groups[1].Value.Split(','))
                    {
                        string arg = rawArg.Trim();
                        int equals = arg.IndexOf('=');
                        if (equals >= 0)
                            arg = arg.Substring(0, equals).Trim();
                        Match name = Regex.Match(arg, @"^[A-Za-z_][A-Za-z0-9_]*");
                        if (name.Success)
                            names.Add(name.Value);
                    }
                }
            }
            return names;
        }


        private static Brush CollaborationSemanticBrush(
            CollaborationGmlSemanticKind kind, Brush fallback)
        {
            string value = kind switch
            {
                CollaborationGmlSemanticKind.Function => (NativeTheme.editor_color(Settings.Instance, "#FFB871", "#990000", "#50FA7B")),
                CollaborationGmlSemanticKind.GlobalVariable => (NativeTheme.editor_color(Settings.Instance, "#F97BF9", "#113C77", "#FFB86C")),
                CollaborationGmlSemanticKind.Constant => Settings.Instance.ActiveCodeConstantColor,
                CollaborationGmlSemanticKind.BuiltInVariable => (NativeTheme.editor_color(Settings.Instance, "#58E35A", "#B20000", "#8BE9FD")),
                CollaborationGmlSemanticKind.LocalVariable => Settings.Instance.ActiveCodeArgumentColor,
                _ => null
            };
            return string.IsNullOrEmpty(value) ? fallback : ThemeBrush(value, Colors.White);
        }


        private static void append_gml(Paragraph paragraph, string source, Brush normal,
            HashSet<string> locals, ICSharpCode.AvalonEdit.Highlighting.HighlightedLine highlighted,
            UndertaleData data, HashSet<string> resources, HashSet<string> functions)
        {
            if (paragraph == null)
                return;
            source ??= string.Empty;
            if (highlighted == null)
            {
                paragraph.Inlines.Add(new Run(source) { Foreground = normal });
                return;
            }

            int lineOffset = highlighted.DocumentLine.Offset;
            int offset = 0;
            foreach (var section in highlighted.Sections.OrderBy(x => x.Offset))
            {
                int sectionOffset = Math.Max(offset, Math.Min(source.Length, section.Offset - lineOffset));
                int sectionEnd = Math.Max(sectionOffset,
                    Math.Min(source.Length, section.Offset + section.Length - lineOffset));
                if (sectionOffset > offset)
                    paragraph.Inlines.Add(new Run(source.Substring(offset, sectionOffset - offset))
                    {
                        Foreground = normal
                    });
                if (sectionEnd > sectionOffset)
                {
                    Brush foreground = section.Color?.Foreground?.GetBrush(null) ?? normal;
                    var semantic = GetCollaborationGmlSemanticKind(
                        source, sectionOffset, sectionEnd - sectionOffset,
                        section.Color?.Name ?? string.Empty, locals, data, resources, functions);
                    foreground = CollaborationSemanticBrush(semantic, foreground);
                    var run = new Run(source.Substring(sectionOffset, sectionEnd - sectionOffset))
                    {
                        Foreground = foreground
                    };
                    if (semantic == CollaborationGmlSemanticKind.Function)
                        run.FontWeight = FontWeights.Bold;
                    if (section.Color?.FontWeight != null)
                        run.FontWeight = section.Color.FontWeight.Value;
                    if (section.Color?.FontStyle != null)
                        run.FontStyle = section.Color.FontStyle.Value;
                    paragraph.Inlines.Add(run);
                }
                offset = Math.Max(offset, sectionEnd);
            }
            if (offset < source.Length)
                paragraph.Inlines.Add(new Run(source.Substring(offset)) { Foreground = normal });
        }


        private sealed record RenderedDiff(string Source, Block FirstBlock, string BracketSettings);
        private static readonly System.Runtime.CompilerServices.ConditionalWeakTable<RichTextBox, RenderedDiff> RenderedDiffs = new();

        private static string CurrentBracketSettings() =>
            string.Join("|", Settings.Instance.RainbowBrackets,
                Settings.Instance.RainbowTernaries,
                Settings.Instance.RainbowBracketMode, Settings.Instance.ActiveRainbowBracketColor1,
                Settings.Instance.ActiveRainbowBracketColor2, Settings.Instance.ActiveRainbowBracketColor3,
                Settings.Instance.ActiveRainbowBracketColor4, Settings.Instance.ActiveRainbowCurlyOnlyColor);

        internal static void RefreshRenderedDiffs()
        {
            string settings = CurrentBracketSettings();
            foreach (var pair in RenderedDiffs.ToArray())
            {
                var target = pair.Key;
                if (!ReferenceEquals(target.Document.Blocks.FirstBlock, pair.Value.FirstBlock) ||
                    !target.IsLoaded || pair.Value.BracketSettings == settings)
                    continue;
                double vertical = target.VerticalOffset;
                double horizontal = target.HorizontalOffset;
                RenderDiffPreview(target, pair.Value.Source);
                target.ScrollToVerticalOffset(vertical);
                target.ScrollToHorizontalOffset(horizontal);
            }
        }
        private static string ObjectEventLabel(string path)
        {
            if (string.IsNullOrWhiteSpace(path))
                return null;
            path = path.Trim();
            if (path.StartsWith("a/", StringComparison.Ordinal) || path.StartsWith("b/", StringComparison.Ordinal))
                path = path.Substring(2);
            if (!path.StartsWith("objects/", StringComparison.OrdinalIgnoreCase) ||
                !path.EndsWith(".gml", StringComparison.OrdinalIgnoreCase))
                return null;
            string name = Path.GetFileNameWithoutExtension(path);
            int separator = name.IndexOf('_');
            if (separator < 0)
                return name;
            string kind = name.Substring(0, separator);
            string subtype = name.Substring(separator + 1);
            if (kind == "Collision")
                return "Collision with " + subtype;
            return (kind, subtype) switch
            {
                ("Step", "1") => "Begin Step",
                ("Step", "2") => "End Step",
                ("Draw", "64") => "Draw GUI",
                ("Draw", "65") => "Resize",
                ("Draw", "72") => "Draw Begin",
                ("Draw", "73") => "Draw End",
                ("Draw", "74") => "Draw GUI Begin",
                ("Draw", "75") => "Draw GUI End",
                ("Draw", "76") => "Pre Draw",
                ("Draw", "77") => "Post Draw",
                ("Alarm", _) => "Alarm " + subtype,
                ("Create" or "Destroy" or "CleanUp" or "Step" or "Draw", "0") => kind,
                _ => kind + " " + subtype
            };
        }

        private static bool IsMissingNewlineMarker(string line) =>
            line == @"\ No newline at end of file";

        private static (Dictionary<int, Dictionary<int, int>> Brackets,
            Dictionary<int, ICSharpCode.AvalonEdit.Highlighting.HighlightedLine> Highlighted)
            make_diff_maps(string[] rawLines)
        {
            var maps = new Dictionary<int, Dictionary<int, int>>();
            var highlighted = new Dictionary<int, ICSharpCode.AvalonEdit.Highlighting.HighlightedLine>();
            var definition = make_gml_highlight();
            bool rainbow = Settings.Instance.RainbowBrackets;
            var mode = Settings.Instance.RainbowBracketMode;
            var before = new List<(int Line, string Code)>();
            var after = new List<(int Line, string Code)>();
            void Collect(List<(int Line, string Code)> lines, bool removed)
            {
                if (lines.Count == 0)
                    return;
                string source = string.Join("\n", lines.Select(item => item.Code));
                var colors = GmlRainbow.color_map(source, rainbow, mode == "CurlyOnly", Settings.Instance.RainbowTernaries)
                    .Select(color => new KeyValuePair<int, int>(color.Offset,
                        color.CurlyOnly ? -1 : color.Depth % 4)).ToList();
                var document = new ICSharpCode.AvalonEdit.Document.TextDocument(source);
                using var highlighter = definition == null ? null :
                    new ICSharpCode.AvalonEdit.Highlighting.DocumentHighlighter(document, definition);
                int offset = 0;
                int colorIndex = 0;
                int documentLine = 0;
                foreach (var item in lines)
                {
                    int end = offset + item.Code.Length;
                    bool use = removed ? rawLines[item.Line].StartsWith("-", StringComparison.Ordinal)
                        : !rawLines[item.Line].StartsWith("-", StringComparison.Ordinal);
                    documentLine++;
                    if (use && highlighter != null)
                        highlighted[item.Line] = highlighter.HighlightLine(documentLine);
                    while (colorIndex < colors.Count && colors[colorIndex].Key < end)
                    {
                        var color = colors[colorIndex++];
                        if (!use || color.Key < offset)
                            continue;
                        if (!maps.TryGetValue(item.Line, out var lineMap))
                            maps[item.Line] = lineMap = new Dictionary<int, int>();
                        lineMap[color.Key - offset] = color.Value;
                    }
                    offset = end + 1;
                }
            }
            void Flush()
            {
                Collect(before, true);
                Collect(after, false);
                before.Clear();
                after.Clear();
            }
            for (int i = 0; i < rawLines.Length; i++)
            {
                string raw = rawLines[i];
                if (IsMissingNewlineMarker(raw))
                    continue;
                if (raw.StartsWith("@@", StringComparison.Ordinal) ||
                    raw.StartsWith("diff --git", StringComparison.Ordinal) ||
                    raw.StartsWith("===== ", StringComparison.Ordinal) ||
                    raw.StartsWith("--- ", StringComparison.Ordinal) ||
                    raw.StartsWith("+++ ", StringComparison.Ordinal) ||
                    raw.StartsWith("[Preview truncated]", StringComparison.Ordinal) ||
                    raw.StartsWith("[Resource preview truncated]", StringComparison.Ordinal))
                {
                    Flush();
                    continue;
                }
                if (raw.Length == 0)
                    continue;
                if (raw[0] is not ('+' or '-' or ' '))
                {
                    Flush();
                    continue;
                }
                string code = raw.Substring(1);
                if (raw[0] != '+')
                    before.Add((i, code));
                if (raw[0] != '-')
                    after.Add((i, code));
            }
            Flush();
            return (maps, highlighted);
        }

        private static void ApplyDiffBracketColors(Paragraph paragraph, Dictionary<int, int> colors,
            Brush[] palette, Brush curly, int prefixLength)
        {
            if (colors == null || colors.Count == 0)
                return;
            int offset = -prefixLength;
            foreach (Run run in paragraph.Inlines.OfType<Run>().ToArray())
            {
                string value = run.Text;
                int end = offset + value.Length;
                var matches = colors.Where(pair => pair.Key >= offset && pair.Key < end)
                    .OrderBy(pair => pair.Key).ToArray();
                if (matches.Length != 0)
                {
                    int start = 0;
                    void Insert(string text, Brush brush)
                    {
                        if (text.Length == 0)
                            return;
                        paragraph.Inlines.InsertBefore(run, new Run(text)
                        {
                            Foreground = brush,
                            FontWeight = run.FontWeight,
                            FontStyle = run.FontStyle
                        });
                    }
                    foreach (var match in matches)
                    {
                        int index = match.Key - offset;
                        Insert(value.Substring(start, index - start), run.Foreground);
                        Insert(value.Substring(index, 1), match.Value < 0
                            ? curly : palette[match.Value % palette.Length]);
                        start = index + 1;
                    }
                    Insert(value.Substring(start), run.Foreground);
                    paragraph.Inlines.Remove(run);
                }
                offset = end;
            }
        }

        private static void highlight_changes(Paragraph paragraph, List<(int Start, int Length)> spans,
            Brush background)
        {
            int offset = -1;
            foreach (Run run in paragraph.Inlines.OfType<Run>().ToArray())
            {
                int end = offset + run.Text.Length;
                int start = 0;
                void Append(int from, int to, bool changed)
                {
                    if (to <= from)
                        return;
                    paragraph.Inlines.InsertBefore(run, new Run(run.Text.Substring(from, to - from))
                    {
                        Foreground = run.Foreground,
                        FontWeight = run.FontWeight,
                        FontStyle = run.FontStyle,
                        Background = changed ? background : run.Background
                    });
                }
                foreach (var span in spans)
                {
                    int from = Math.Max(0, span.Start - offset);
                    int to = Math.Min(run.Text.Length, span.Start + span.Length - offset);
                    if (from >= to)
                        continue;
                    Append(start, from, false);
                    Append(from, to, true);
                    start = to;
                }
                if (start != 0)
                {
                    Append(start, run.Text.Length, false);
                    paragraph.Inlines.Remove(run);
                }
                offset = end;
            }
        }

        private void SetDiffPreview(string text) => RenderDiffPreview(preview, text);

        internal static IReadOnlyList<Paragraph> RenderDiffPreview(RichTextBox target, string text)
        {
            var hunkAnchors = new List<Paragraph>();
            target.Document.Blocks.Clear();
            bool dark = dark_theme();
            Brush normal = NativeTheme.brush(NativeTheme.current(Settings.Instance).Text);
            Brush addedMarker = NativeTheme.brush(NativeTheme.diff_marker(dark, true));
            Brush removedMarker = NativeTheme.brush(NativeTheme.diff_marker(dark, false));
            Brush addedBackground = new SolidColorBrush(dark
                ? Color.FromArgb(0x56, 0x22, 0x68, 0x45)
                : Color.FromArgb(0x38, 0x71, 0xD2, 0x86));
            Brush removedBackground = new SolidColorBrush(dark
                ? Color.FromArgb(0x56, 0x77, 0x31, 0x38)
                : Color.FromArgb(0x38, 0xE5, 0x78, 0x78));
            Brush addedChange = new SolidColorBrush(dark
                ? Color.FromArgb(0xA0, 0x28, 0x8F, 0x55)
                : Color.FromArgb(0x80, 0x60, 0xC9, 0x72));
            Brush removedChange = new SolidColorBrush(dark
                ? Color.FromArgb(0xA0, 0xB0, 0x42, 0x4C)
                : Color.FromArgb(0x80, 0xDF, 0x6D, 0x6D));
            foreach (Brush brush in new[] { addedMarker, removedMarker, addedBackground, removedBackground,
                addedChange, removedChange })
                if (brush.CanFreeze)
                    brush.Freeze();

            const double contextOpacity = 0.5;
            var fadedBrushes = new Dictionary<(Color Color, double Opacity), Brush>();
            Brush FadeContextForeground(Brush original)
            {
                original ??= normal;
                if (original is not SolidColorBrush solid)
                {
                    Brush faded = (Brush)original.CloneCurrentValue();
                    faded.Opacity *= contextOpacity;
                    if (faded.CanFreeze)
                        faded.Freeze();
                    return faded;
                }

                var key = (solid.Color, solid.Opacity);
                if (!fadedBrushes.TryGetValue(key, out Brush result))
                {
                    var faded = new SolidColorBrush(solid.Color)
                    {
                        Opacity = solid.Opacity * contextOpacity
                    };
                    if (faded.CanFreeze)
                        faded.Freeze();
                    fadedBrushes[key] = faded;
                    result = faded;
                }
                return result;
            }

            string normalized = (text ?? string.Empty).Replace("\r\n", "\n").Replace('\r', '\n');
            string[] rawLines = normalized.Split('\n');
            HashSet<string> locals = collect_locals(rawLines);
            UndertaleData data = (Application.Current.MainWindow as MainWindow)?.Data;
            var resources = new HashSet<string>(StringComparer.Ordinal);
            var functions = new HashSet<string>(StringComparer.Ordinal);
            if (data != null)
            {
                foreach (var list in new System.Collections.IEnumerable[]
                {
                    data.GameObjects, data.Sprites, data.Sounds, data.Rooms, data.Shaders,
                    data.Scripts, data.Fonts, data.Paths, data.Timelines, data.Sequences, data.AnimationCurves
                })
                    if (list != null)
                        foreach (var resource in list.OfType<UndertaleNamedResource>())
                            if (!string.IsNullOrEmpty(resource.Name?.Content))
                                resources.Add(resource.Name.Content);
                if (data.Functions != null)
                    foreach (var function in data.Functions)
                        if (!string.IsNullOrEmpty(function?.Name?.Content))
                            functions.Add(clean_func_name(function.Name.Content));
            }
            var (bracketMaps, highlightedLines) = make_diff_maps(rawLines);
            var commentSpans = highlightedLines.Where(pair =>
                    rawLines[pair.Key].StartsWith("+", StringComparison.Ordinal) ||
                    rawLines[pair.Key].StartsWith("-", StringComparison.Ordinal))
                .Select(pair => (Line: pair.Key, Spans: pair.Value.Sections
                    .Where(section => section.Color?.Name == "Comment")
                    .Select(section => (Start: section.Offset - pair.Value.DocumentLine.Offset, section.Length))
                    .ToList()))
                .Where(pair => pair.Spans.Count != 0)
                .ToDictionary(pair => pair.Line, pair => pair.Spans);
            var changedSpans = GmlMerge.intraline(rawLines, commentSpans);
            var bracketPalette = new Brush[4];
            var settings = Settings.Instance;
            bracketPalette[0] = ThemeBrush(settings.ActiveRainbowBracketColor1, Color.FromRgb(0xFF, 0xD7, 0x5F));
            bracketPalette[1] = ThemeBrush(settings.ActiveRainbowBracketColor2, Color.FromRgb(0xFF, 0x6F, 0xD8));
            bracketPalette[2] = ThemeBrush(settings.ActiveRainbowBracketColor3, Color.FromRgb(0x5F, 0xD7, 0xFF));
            bracketPalette[3] = ThemeBrush(settings.ActiveRainbowBracketColor4, Color.FromRgb(0xAF, 0x87, 0xFF));
            Brush curlyBrush = ThemeBrush(settings.ActiveRainbowCurlyOnlyColor, Color.FromRgb(0xFF, 0xD7, 0x5F));
            string eventLabel = null;
            string shownEventLabel = null;
            Brush muted = new SolidColorBrush(dark
                ? Color.FromRgb(0x96, 0x96, 0x96)
                : Color.FromRgb(0x78, 0x78, 0x78));
            bool hasHunk = false;
            bool awaitingHunkAnchor = false;
            bool previewCutOff = false;
            void AppendGap()
            {
                var gap = new Paragraph
                {
                    Margin = new Thickness(0),
                    Padding = new Thickness(4, 0, 4, 0),
                    FontFamily = target.FontFamily,
                    FontSize = target.FontSize,
                    Foreground = muted
                };
                gap.Inlines.Add(new Run("..."));
                target.Document.Blocks.Add(gap);
            }
            void AppendEventLabel()
            {
                if (eventLabel == null || eventLabel == shownEventLabel)
                    return;
                var heading = new Paragraph
                {
                    Margin = new Thickness(0),
                    Padding = new Thickness(4, 4, 4, 2),
                    FontFamily = target.FontFamily,
                    FontSize = target.FontSize,
                    Foreground = muted
                };
                heading.Inlines.Add(new Run(eventLabel) { FontWeight = FontWeights.SemiBold });
                target.Document.Blocks.Add(heading);
                shownEventLabel = eventLabel;
            }
            for (int lineIndex = 0; lineIndex < rawLines.Length; lineIndex++)
            {
                string rawLine = rawLines[lineIndex];
                if (IsMissingNewlineMarker(rawLine))
                    continue;
                if (rawLine.StartsWith("diff --git", StringComparison.Ordinal))
                {
                    eventLabel = null;
                    shownEventLabel = null;
                    continue;
                }
                if (rawLine.StartsWith("--- ", StringComparison.Ordinal) ||
                    rawLine.StartsWith("+++ ", StringComparison.Ordinal))
                {
                    eventLabel = ObjectEventLabel(rawLine.Substring(4)) ?? eventLabel;
                    continue;
                }
                if (rawLine.StartsWith("===== ", StringComparison.Ordinal) &&
                    rawLine.EndsWith(" =====", StringComparison.Ordinal))
                {
                    string path = rawLine.Substring(6, rawLine.Length - 12);
                    eventLabel = ObjectEventLabel(path);
                    shownEventLabel = null;
                    if (eventLabel != null)
                    {
                        AppendEventLabel();
                        continue;
                    }
                }
                if (rawLine.StartsWith("@@", StringComparison.Ordinal))
                {
                    if (hasHunk)
                        AppendGap();
                    AppendEventLabel();
                    hasHunk = true;
                    awaitingHunkAnchor = true;
                    continue;
                }
                if (rawLine == "[Preview truncated]")
                {
                    AppendGap();
                    previewCutOff = true;
                    continue;
                }
                if (rawLine.StartsWith("diff --git", StringComparison.Ordinal) ||
                    rawLine.StartsWith("index ", StringComparison.Ordinal) ||
                    rawLine.StartsWith("--- ", StringComparison.Ordinal) ||
                    rawLine.StartsWith("+++ ", StringComparison.Ordinal))
                    continue;

                bool hunkContext = rawLine.StartsWith("@@", StringComparison.Ordinal);
                bool added = !hunkContext && rawLine.StartsWith("+", StringComparison.Ordinal);
                bool removed = !hunkContext && rawLine.StartsWith("-", StringComparison.Ordinal);
                if (!get_visible_diff_code(rawLine, out string line))
                    continue;

                var paragraph = new Paragraph
                {
                    Margin = new Thickness(0),
                    Padding = new Thickness(4, 0, 4, 0),
                    FontFamily = target.FontFamily,
                    FontSize = target.FontSize,
                    Background = added ? addedBackground : removed ? removedBackground : Brushes.Transparent
                };

                if (added || removed)
                {
                    paragraph.Inlines.Add(new Run(rawLine.Substring(0, 1))
                    {
                        Foreground = added ? addedMarker : removedMarker,
                        FontWeight = FontWeights.SemiBold
                    });
                }
                else if (rawLine.StartsWith(" ", StringComparison.Ordinal))
                    paragraph.Inlines.Add(new Run(" ") { Foreground = muted });

                if (line.Length == 0)
                    paragraph.Inlines.Add(new Run("\u200B") { Foreground = normal });
                else
                {
                    highlightedLines.TryGetValue(lineIndex, out var highlighted);
                    append_gml(paragraph, line, normal, locals, highlighted, data, resources, functions);
                }

                if (bracketMaps.TryGetValue(lineIndex, out var lineColors))
                    ApplyDiffBracketColors(paragraph, lineColors, bracketPalette, curlyBrush,
                        added || removed || rawLine.StartsWith(" ", StringComparison.Ordinal) ? 1 : 0);

                if ((added || removed) && changedSpans.TryGetValue(lineIndex, out var spans))
                    highlight_changes(paragraph, spans, added ? addedChange : removedChange);

                if (!added && !removed)
                    foreach (Run run in paragraph.Inlines.OfType<Run>())
                        run.Foreground = FadeContextForeground(run.Foreground);
                target.Document.Blocks.Add(paragraph);
                if (awaitingHunkAnchor)
                {
                    hunkAnchors.Add(paragraph);
                    awaitingHunkAnchor = false;
                }
            }
            if (hasHunk && !previewCutOff)
                AppendGap();
            RenderedDiffs.Remove(target);
            RenderedDiffs.Add(target, new RenderedDiff(text, target.Document.Blocks.FirstBlock, CurrentBracketSettings()));
            return hunkAnchors;
        }


        internal enum CollaborationGmlSemanticKind
        {
            None,
            Function,
            GlobalVariable,
            Constant,
            BuiltInVariable,
            LocalVariable
        }

        internal static CollaborationGmlSemanticKind GetCollaborationGmlSemanticKind(
            string source, int offset, int length, string colorName, ISet<string> locals,
            UndertaleData data, HashSet<string> resources, HashSet<string> functions)
        {
            if (string.IsNullOrEmpty(source) || offset < 0 || length <= 0 ||
                offset + length > source.Length)
                return CollaborationGmlSemanticKind.None;

            string name = source.Substring(offset, length);
            bool argAlias = name.Length > 3 && name.StartsWith("arg", StringComparison.Ordinal) &&
                name.Skip(3).All(char.IsDigit);
            if (argAlias)
                return Settings.Instance.code_arg_alias_style == "BuiltInVariable"
                    ? CollaborationGmlSemanticKind.BuiltInVariable
                    : CollaborationGmlSemanticKind.LocalVariable;

            if (data == null)
                return locals?.Contains(name) == true || colorName == "AltIdentifier"
                    ? CollaborationGmlSemanticKind.LocalVariable
                    : CollaborationGmlSemanticKind.None;

            int end = offset + length;
            bool call = colorName == "Function" ||
                (end < source.Length && source[end] == '(');
            if (call && ((data.BuiltinList?.Functions.ContainsKey(name) == true &&
                          !GameMakerVersionCompatibility.is_incompatible(name, data)) ||
                         functions.Contains(name) ||
                         data.GlobalFunctions?.TryGetFunction(name, out _) == true ||
                         resources.Contains(name)))
                return CollaborationGmlSemanticKind.Function;
            if (offset >= 7 && string.Equals(source.Substring(offset - 7, 7),
                    "global.", StringComparison.Ordinal))
                return CollaborationGmlSemanticKind.GlobalVariable;
            if (data.BuiltinList?.Constants.ContainsKey(name) == true)
                return CollaborationGmlSemanticKind.Constant;
            if (data.BuiltinList?.LookupBuiltinVariable(name) != null)
                return CollaborationGmlSemanticKind.BuiltInVariable;
            if (locals?.Contains(name) == true || colorName == "AltIdentifier")
                return CollaborationGmlSemanticKind.LocalVariable;
            if (resources.Contains(name))
                return CollaborationGmlSemanticKind.Constant;

            return CollaborationGmlSemanticKind.None;
        }

        private static string clean_func_name(string name)
        {
            const string prefix = "gml_Script_";
            return name.StartsWith(prefix, StringComparison.Ordinal) ? name.Substring(prefix.Length) : name;
        }

        internal static ICSharpCode.AvalonEdit.Highlighting.IHighlightingDefinition make_gml_highlight()
        {
            using Stream stream = typeof(MainWindow).Assembly
                .GetManifestResourceStream("UndertaleModTool.Resources.GML.xshd");
            if (stream == null)
                return null;
            using var reader = NativeTheme.gml_highlighting_reader(stream, Settings.Instance);
            return ICSharpCode.AvalonEdit.Highlighting.Xshd.HighlightingLoader.Load(
                reader, ICSharpCode.AvalonEdit.Highlighting.HighlightingManager.Instance);
        }


        internal static void ThemeButton(Button button)
        {
            if (button == null)
                return;
            button.BorderThickness = new Thickness(1);
            button.MinHeight = Math.Max(button.MinHeight, 25);
            button.SetResourceReference(Control.BackgroundProperty, SystemColors.ControlBrushKey);
            button.SetResourceReference(Control.ForegroundProperty, SystemColors.ControlTextBrushKey);
            button.SetResourceReference(Control.BorderBrushProperty, SystemColors.ActiveBorderBrushKey);

            button.Template = NativeTheme.CreateMewMewButtonTemplate(
                disabledOpacity: 0.78, grayDisabledText: true);
        }

        internal static void ThemeListBox(ListBox list)
        {
            if (list == null)
                return;
            list.SetResourceReference(Control.BackgroundProperty, SystemColors.ControlBrushKey);
            list.SetResourceReference(Control.ForegroundProperty, SystemColors.ControlTextBrushKey);
            list.SetResourceReference(Control.BorderBrushProperty, SystemColors.ActiveBorderBrushKey);

            var itemStyle = new Style(typeof(ListBoxItem));
            itemStyle.Setters.Add(new Setter(Control.BackgroundProperty, Brushes.Transparent));
            itemStyle.Setters.Add(new Setter(Control.ForegroundProperty,
                new DynamicResourceExtension(SystemColors.ControlTextBrushKey)));
            itemStyle.Setters.Add(new Setter(Control.PaddingProperty, new Thickness(4, 2, 4, 2)));
            itemStyle.Setters.Add(new Setter(Control.HorizontalContentAlignmentProperty, HorizontalAlignment.Stretch));
            itemStyle.Setters.Add(new Setter(Control.FocusVisualStyleProperty, null));

            var template = new ControlTemplate(typeof(ListBoxItem));
            var surface = new FrameworkElementFactory(typeof(Border));
            surface.SetBinding(Border.BackgroundProperty,
                new Binding("Background") { RelativeSource = RelativeSource.TemplatedParent });
            surface.SetBinding(Border.BorderBrushProperty,
                new Binding("BorderBrush") { RelativeSource = RelativeSource.TemplatedParent });
            surface.SetBinding(Border.BorderThicknessProperty,
                new Binding("BorderThickness") { RelativeSource = RelativeSource.TemplatedParent });

            var presenter = new FrameworkElementFactory(typeof(ContentPresenter));
            presenter.SetBinding(ContentPresenter.ContentProperty,
                new Binding("Content") { RelativeSource = RelativeSource.TemplatedParent });
            presenter.SetBinding(ContentPresenter.ContentTemplateProperty,
                new Binding("ContentTemplate") { RelativeSource = RelativeSource.TemplatedParent });
            presenter.SetBinding(ContentPresenter.ContentTemplateSelectorProperty,
                new Binding("ContentTemplateSelector") { RelativeSource = RelativeSource.TemplatedParent });
            presenter.SetBinding(ContentPresenter.ContentStringFormatProperty,
                new Binding("ContentStringFormat") { RelativeSource = RelativeSource.TemplatedParent });
            presenter.SetBinding(FrameworkElement.MarginProperty,
                new Binding("Padding") { RelativeSource = RelativeSource.TemplatedParent });
            presenter.SetBinding(TextElement.ForegroundProperty,
                new Binding("Foreground") { RelativeSource = RelativeSource.TemplatedParent });
            presenter.SetValue(FrameworkElement.HorizontalAlignmentProperty, HorizontalAlignment.Stretch);
            presenter.SetValue(FrameworkElement.VerticalAlignmentProperty, VerticalAlignment.Center);
            surface.AppendChild(presenter);
            template.VisualTree = surface;
            itemStyle.Setters.Add(new Setter(Control.TemplateProperty, template));

            var hover = new Trigger { Property = UIElement.IsMouseOverProperty, Value = true };
            hover.Setters.Add(new Setter(Control.BackgroundProperty,
                new DynamicResourceExtension(SystemColors.ControlLightBrushKey)));
            itemStyle.Triggers.Add(hover);

            var selected = new Trigger { Property = Selector.IsSelectedProperty, Value = true };
            selected.Setters.Add(new Setter(Control.BackgroundProperty,
                new DynamicResourceExtension(SystemColors.HighlightBrushKey)));
            selected.Setters.Add(new Setter(Control.ForegroundProperty,
                new DynamicResourceExtension(SystemColors.HighlightTextBrushKey)));
            itemStyle.Triggers.Add(selected);
            list.ItemContainerStyle = itemStyle;
        }

        internal static void ThemeCheckBox(CheckBox check)
        {
            if (check == null)
                return;
            check.SetResourceReference(Control.ForegroundProperty, SystemColors.ControlTextBrushKey);
            check.SetResourceReference(Control.TemplateProperty, "MewMewCheckBox");
        }

        internal static void ThemeTabs(TabControl control)
        {
            if (control == null)
                return;
            control.SetResourceReference(Control.BackgroundProperty, SystemColors.ControlBrushKey);
            control.SetResourceReference(Control.ForegroundProperty, SystemColors.ControlTextBrushKey);
            control.SetResourceReference(Control.BorderBrushProperty, SystemColors.ActiveBorderBrushKey);

            var tabStyle = new Style(typeof(TabItem));
            tabStyle.Setters.Add(new Setter(Control.BackgroundProperty,
                new DynamicResourceExtension(SystemColors.ControlBrushKey)));
            tabStyle.Setters.Add(new Setter(Control.ForegroundProperty,
                new DynamicResourceExtension(SystemColors.ControlTextBrushKey)));
            tabStyle.Setters.Add(new Setter(Control.BorderBrushProperty,
                new DynamicResourceExtension(SystemColors.ActiveBorderBrushKey)));
            tabStyle.Setters.Add(new Setter(Control.BorderThicknessProperty, new Thickness(1, 1, 1, 0)));
            tabStyle.Setters.Add(new Setter(Control.PaddingProperty, new Thickness(8, 3, 8, 3)));
            tabStyle.Setters.Add(new Setter(FrameworkElement.MarginProperty, new Thickness(0, 0, 2, 0)));

            var template = new ControlTemplate(typeof(TabItem));
            var border = new FrameworkElementFactory(typeof(Border));
            border.SetBinding(Border.BackgroundProperty,
                new Binding("Background") { RelativeSource = RelativeSource.TemplatedParent });
            border.SetBinding(Border.BorderBrushProperty,
                new Binding("BorderBrush") { RelativeSource = RelativeSource.TemplatedParent });
            border.SetBinding(Border.BorderThicknessProperty,
                new Binding("BorderThickness") { RelativeSource = RelativeSource.TemplatedParent });
            border.SetValue(Border.CornerRadiusProperty, new CornerRadius(2, 2, 0, 0));

            var presenter = new FrameworkElementFactory(typeof(ContentPresenter));
            presenter.SetBinding(ContentPresenter.ContentProperty,
                new Binding("Header") { RelativeSource = RelativeSource.TemplatedParent });
            presenter.SetBinding(ContentPresenter.ContentTemplateProperty,
                new Binding("HeaderTemplate") { RelativeSource = RelativeSource.TemplatedParent });
            presenter.SetBinding(FrameworkElement.MarginProperty,
                new Binding("Padding") { RelativeSource = RelativeSource.TemplatedParent });
            presenter.SetValue(ContentPresenter.RecognizesAccessKeyProperty, true);
            presenter.SetValue(FrameworkElement.HorizontalAlignmentProperty, HorizontalAlignment.Center);
            presenter.SetValue(FrameworkElement.VerticalAlignmentProperty, VerticalAlignment.Center);
            border.AppendChild(presenter);
            template.VisualTree = border;
            tabStyle.Setters.Add(new Setter(Control.TemplateProperty, template));

            var selected = new Trigger { Property = Selector.IsSelectedProperty, Value = true };
            selected.Setters.Add(new Setter(Control.BackgroundProperty,
                new DynamicResourceExtension(SystemColors.ControlLightBrushKey)));
            selected.Setters.Add(new Setter(Control.BorderBrushProperty,
                new DynamicResourceExtension(SystemColors.HighlightBrushKey)));
            selected.Setters.Add(new Setter(Control.ForegroundProperty,
                new DynamicResourceExtension(SystemColors.ControlTextBrushKey)));
            tabStyle.Triggers.Add(selected);

            var hover = new Trigger { Property = UIElement.IsMouseOverProperty, Value = true };
            hover.Setters.Add(new Setter(Control.BackgroundProperty,
                new DynamicResourceExtension(SystemColors.ControlLightBrushKey)));
            tabStyle.Triggers.Add(hover);

            var focus = new Trigger { Property = UIElement.IsKeyboardFocusWithinProperty, Value = true };
            focus.Setters.Add(new Setter(Control.BorderBrushProperty,
                new DynamicResourceExtension(SystemColors.HighlightBrushKey)));
            tabStyle.Triggers.Add(focus);

            var disabled = new Trigger { Property = UIElement.IsEnabledProperty, Value = false };
            disabled.Setters.Add(new Setter(Control.ForegroundProperty,
                new DynamicResourceExtension(SystemColors.GrayTextBrushKey)));
            disabled.Setters.Add(new Setter(UIElement.OpacityProperty, 0.68));
            tabStyle.Triggers.Add(disabled);

            control.ItemContainerStyle = tabStyle;
        }
    }
}
