using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Data;
using System.Windows.Media;
using UndertaleModLib;
using UndertaleModTool.Collaboration;

namespace UndertaleModTool
{
    public sealed partial class GitCollaborationWindow
    {
        private readonly ListBox dataFileList = new() { MinWidth = 275, SelectionMode = SelectionMode.Extended };
        private readonly TabItem dataFileTab = new() { Header = "Data File" }; // DOOMSDAY DEVICE
        private readonly Button cancelDataFileComparison = new()
        {
            Content = "Cancel", Margin = new Thickness(4, 0, 14, 4),
            Padding = new Thickness(10, 2, 10, 2), Visibility = Visibility.Collapsed
        };
        private CancellationTokenSource datafile_cancel;
        private bool closeAfterDataFileComparison;
        private DataComparison.Bundle[] dataFileResources = Array.Empty<DataComparison.Bundle>();
        private string dataFileScratch, dataFileProjection, dataFileRoot, dataFileWinPath;
        private UndertaleData dataFileReviewedData;
        private IReadOnlyDictionary<string, string> dataFileBinaryHashes;
        private bool dataFileOperation, dataFileReviewStale;

        private bool CanUseDataFileReview => dataFileProjection != null && !dataFileReviewStale &&
            ReferenceEquals(dataFileReviewedData, (Application.Current?.MainWindow as MainWindow)?.Data) &&
            string.Equals(dataFileRoot, snapshot?.Root, StringComparison.OrdinalIgnoreCase) &&
            string.Equals(dataFileWinPath, (Application.Current?.MainWindow as MainWindow)?.FilePath, StringComparison.OrdinalIgnoreCase);

        private void InitializeDataFileTab()
        {
            ThemeListBox(dataFileList);
            apply_search_filter(dataFileList);
            cancelDataFileComparison.Click += (_, _) => cancel_datafile_cmp();
            var template = new ControlTemplate(typeof(ListBox));
            var border = new FrameworkElementFactory(typeof(Border));
            border.SetBinding(Border.BackgroundProperty,
                new Binding("Background") { RelativeSource = RelativeSource.TemplatedParent });
            border.SetBinding(Border.BorderBrushProperty,
                new Binding("BorderBrush") { RelativeSource = RelativeSource.TemplatedParent });
            border.SetBinding(Border.BorderThicknessProperty,
                new Binding("BorderThickness") { RelativeSource = RelativeSource.TemplatedParent });
            var scroll = new FrameworkElementFactory(typeof(ScrollViewer));
            scroll.Name = "PART_ScrollViewer";
            scroll.SetValue(Control.BackgroundProperty, Brushes.Transparent);
            scroll.SetValue(ScrollViewer.VerticalScrollBarVisibilityProperty, ScrollBarVisibility.Auto);
            scroll.SetValue(ScrollViewer.HorizontalScrollBarVisibilityProperty, ScrollBarVisibility.Disabled);
            scroll.SetValue(ScrollViewer.CanContentScrollProperty, true);
            scroll.AppendChild(new FrameworkElementFactory(typeof(ItemsPresenter)));
            border.AppendChild(scroll);
            template.VisualTree = border;
            dataFileList.Template = template;
            dataFileTab.Content = dataFileList;
            tabs.Items.Add(dataFileTab);
            dataFileList.SelectionChanged += (_, e) =>
            {
                if (refreshingResourceSearch)
                    return;
                if (!dataFileOperation)
                {
                    if (ComparisonSelection<DataComparison.Bundle>(dataFileList, e) is DataComparison.Bundle item)
                        ShowDataFileDiff(item);
                    else if (IsDataFileTab)
                        ClearResourcePreview();
                }
                UpdateContextualActions();
                QueueResourceSearchRefresh(dataFileList, e);
            };
            Closing += (_, e) =>
            {
                if (dataFileOperation)
                {
                    e.Cancel = true;
                    if (datafile_cancel != null)
                    {
                        closeAfterDataFileComparison = true;
                        cancel_datafile_cmp();
                    }
                }
            };
            EventHandler ownerActivated = (_, _) =>
            {
                if (!dataFileOperation)
                    InvalidateDataFileReview();
            };
            if (Owner != null)
                Owner.Activated += ownerActivated;
            Closed += (_, _) =>
            {
                if (Owner != null)
                    Owner.Activated -= ownerActivated;
                ClearDataFileReview();
            };
        }

        private bool IsDataFileTab => ReferenceEquals(tabs.SelectedItem, dataFileTab);

        private void InvalidateDataFileReview()
        {
            if (dataFileProjection == null || dataFileReviewStale)
                return;
            dataFileReviewStale = true;
            if (IsDataFileTab)
                SetStatus("Refresh and retry.");
            UpdateContextualActions();
        }

        private void ClearDataFileReview()
        {
            ++diffPreviewGeneration;
            ClearSpriteComparison();
            if (dataFileScratch != null)
                GameMakerBridgeCollaboration.DeleteComparisonScratch(dataFileScratch);
            dataFileScratch = dataFileProjection = dataFileRoot = dataFileWinPath = null;
            dataFileReviewedData = null;
            dataFileBinaryHashes = null;
            dataFileReviewStale = false;
            dataFileResources = Array.Empty<DataComparison.Bundle>();
            SetResourceSearchSelection(dataFileList, Array.Empty<object>());
            dataFileTab.Header = "Data File";
        }

        private async Task OnDataFileTabSelected()
        {
            ++diffPreviewGeneration;
            ClearSpriteComparison();
            if (busy || workspaceClosed || snapshot == null)
                return;
            if (dataFileProjection == null ||
                !ReferenceEquals(dataFileReviewedData, (Application.Current?.MainWindow as MainWindow)?.Data) ||
                !string.Equals(dataFileRoot, snapshot.Root, StringComparison.OrdinalIgnoreCase) ||
                !string.Equals(dataFileWinPath, (Application.Current?.MainWindow as MainWindow)?.FilePath, StringComparison.OrdinalIgnoreCase))
                await RefreshDataFileComparison();
            else
            {
                if (dataFileReviewStale)
                    SetStatus("Refresh and retry.");
                if (dataFileList.SelectedItem is DataComparison.Bundle item)
                    ShowDataFileDiff(item);
                else
                    SetPreviewText("Select a resource to compare.");
            }
        }

        private void cancel_datafile_cmp()
        {
            if (datafile_cancel == null)
                return;
            cancelDataFileComparison.IsEnabled = false;
            datafile_cancel.Cancel();
        }

        private async Task RefreshDataFileComparison()
        {
            if (busy || workspaceClosed || !IsDataFileTab || snapshot == null || Application.Current?.MainWindow is not MainWindow main ||
                main.Data == null)
                return;
            if (WinEditorSafety.has_pending_changes(main) || main.IsSaving)
            {
                SetStatus("Compile or discard the current code edit before applying Collaboration GML.");
                return;
            }

            var reviewed = snapshot;
            string root = reviewed.Root, winPath = main.FilePath;
            var data = main.Data;
            ClearDataFileReview();
            using var cancellation = new CancellationTokenSource();
            datafile_cancel = cancellation;
            var cancellationToken = cancellation.Token;
            closeAfterDataFileComparison = false;
            dataFileOperation = true;
            bool oldEnabled = main.IsEnabled, mainLocked = false;
            SetBusy(true);
            tabs.IsEnabled = false;
            cancelDataFileComparison.IsEnabled = true;
            cancelDataFileComparison.Visibility = Visibility.Visible;
            SetStatus("Checking local files…");
            SetPreviewText("Loading resource diff…");
            string scratch = null;
            bool cancelled = false;
            try
            {
                scratch = GameMakerBridgeCollaboration.CreateComparisonScratch();
                var (projected, binaryHashes) = await GameMakerBridgeCollaboration.ProjectForComparisonAsync(main, root, scratch, cancellationToken);
                cancellationToken.ThrowIfCancellationRequested();
                if (!ReferenceEquals(main.Data, data) || main.FilePath != winPath ||
                    !ReferenceEquals(snapshot, reviewed) || main.IsSaving || WinEditorSafety.has_pending_changes(main))
                    throw new InvalidOperationException("The Collaboration apply target is not the currently loaded WIN.");
                main.IsSaving = true;
                main.IsEnabled = false;
                mainLocked = true;
                var differences = await Task.Run(() => DataComparison.Compare(projected, root, binaryHashes, cancellationToken), cancellationToken);
                cancellationToken.ThrowIfCancellationRequested();
                if (!ReferenceEquals(main.Data, data) || main.FilePath != winPath || !ReferenceEquals(snapshot, reviewed))
                    throw new InvalidOperationException("The Collaboration apply target is not the currently loaded WIN.");
                dataFileScratch = scratch;
                dataFileProjection = projected;
                dataFileRoot = root;
                dataFileWinPath = winPath;
                dataFileReviewedData = data;
                dataFileBinaryHashes = binaryHashes;
                scratch = null;
                dataFileResources = differences.ToArray();
                SetResourceSearchSelection(dataFileList, Array.Empty<object>());
                dataFileTab.Header = "Data File " + dataFileResources.Length;
                SetStatus(string.Empty);
                SetPreviewText("Select a resource to compare.");
            }
            catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
            {
                cancelled = true;
                SetStatus(string.Empty);
                ClearResourcePreview();
            }
            catch (Exception error)
            {
                SetStatus(error.Message);
                SetPreviewText(error.Message);
            }
            finally
            {
                if (scratch != null)
                    await Task.Run(() => GameMakerBridgeCollaboration.DeleteComparisonScratch(scratch));
                datafile_cancel = null;
                cancelDataFileComparison.Visibility = Visibility.Collapsed;
                if (mainLocked)
                {
                    main.IsSaving = false;
                    main.IsEnabled = oldEnabled;
                }
                tabs.IsEnabled = true;
                dataFileOperation = false;
                SetBusy(false);
                if (closeAfterDataFileComparison)
                    Close();
                else if (cancelled && IsDataFileTab)
                    tabs.SelectedIndex = 0;
            }
        }

        private void ShowDataFileDiff(DataComparison.Bundle item)
        {
            if (workspaceClosed || !CanUseDataFileReview || dataFileRoot == null)
                return;
            string projected = dataFileProjection, root = dataFileRoot;
            var binaryHashes = dataFileBinaryHashes;
            long generation = ++diffPreviewGeneration;
            ClearSpriteComparison();
            SetPreviewText("Loading resource diff…");
            _ = Show();
            async Task Show()
            {
                try
                {
                    string text = await Task.Run(() =>
                    {
                        var output = new StringBuilder();
                        output.AppendLine(item.ToString());
                        foreach (var file in item.Differences)
                        {
                            output.AppendLine();
                            output.AppendLine("===== " + file.Path + " =====");
                            string before = DataComparison.find(projected, file.Path);
                            string after = DataComparison.find(root, file.Path);
                            if (file.DataFileHash != null &&
                                !DataComparison.MatchesProjectedHash(projected, file.Path, file.DataFileHash, binaryHashes) ||
                                file.WorkspaceHash != null &&
                                (!File.Exists(after) || DataComparison.Hash(after) != file.WorkspaceHash) ||
                                file.WorkspaceHash == null && File.Exists(after))
                                throw new InvalidOperationException("Workspace GML changed during validation. Review it again before applying: " + file.Path);
                            if (!IsTextPreviewPath(file.Path))
                            {
                                output.AppendLine("Data File: " + (file.DataFileHash ?? "Not present"));
                                output.AppendLine("Export to Collaboration: " + (file.WorkspaceHash ?? "Not present"));
                            }
                            else if (file.DataFileHash != null && file.WorkspaceHash != null &&
                                new FileInfo(before).Length <= 1024 * 1024 && new FileInfo(after).Length <= 1024 * 1024)
                            {
                                var diff = Git(root, "diff", "--no-index", "--no-ext-diff", "--no-textconv",
                                    "--no-color", "--", before, after);
                                if (diff.Exit is not (0 or 1))
                                    throw new InvalidOperationException(diff.Error);
                                output.AppendLine(diff.Output);
                            }
                            else if (file.DataFileHash == null && file.WorkspaceHash != null &&
                                new FileInfo(after).Length <= 1024 * 1024)
                            {
                                foreach (string line in File.ReadLines(after))
                                    output.AppendLine("+" + line);
                            }
                            else if (file.WorkspaceHash == null && file.DataFileHash != null &&
                                new FileInfo(before).Length <= 1024 * 1024)
                            {
                                foreach (string line in File.ReadLines(before))
                                    output.AppendLine("-" + line);
                            }
                            else
                                output.AppendLine("File too large for text preview.");
                            if (output.Length > 500000)
                                break;
                        }
                        return output.ToString();
                    });
                    if (!workspaceClosed && generation == diffPreviewGeneration && IsDataFileTab && !dataFileOperation)
                    {
                        SetDiffPreview(text);
                        if (item.Kind == "Sound")
                            ShowDataFileSound(item, root);
                    }
                }
                catch (Exception error)
                {
                    if (!workspaceClosed && generation == diffPreviewGeneration && IsDataFileTab && !dataFileOperation)
                        SetPreviewText(error.Message);
                }
            }
        }

        private void ShowDataFileSound(DataComparison.Bundle item, string root)
        {
            if (Application.Current?.MainWindow is UndertaleModTool.MainWindow main &&
                ReferenceEquals(main.Data, dataFileReviewedData) &&
                main.Data?.Sounds.FirstOrDefault(sound => sound.Name?.Content == item.Name) is { } sound)
            {
                var request = new SoundAudioSource.Request(sound, main.Data,
                    main.FilePath);
                AddSoundPreview("Data File", request.find, item.Name);
            }
            if (item.WorkspaceFiles.Count != 0)
                AddSoundPreview("Local", () => ReadCollaborationSound(root, item.Key, null, true), item.Name);
        }

        private async Task ApplySelectedDataFile()
        {
            if (busy || snapshot == null || dataFileProjection == null ||
                Application.Current?.MainWindow is not MainWindow main)
                return;
            var selected = dataFileList.SelectedItems.Cast<DataComparison.Bundle>().ToArray();
            if (selected.Length == 0 || selected.Any(item => !item.CanApply))
                return;
            bool hasRoom = selected.Any(item => item.Kind == "Room");
            if (hasRoom && selected.Any(item => item.Kind != "Room"))
            {
                SetStatus("Select applicable resource bundles.");
                return;
            }
            if (!CanUseDataFileReview)
            {
                SetStatus("Refresh and retry.");
                return;
            }
            if (WinEditorSafety.has_pending_changes(main) || main.IsSaving)
            {
                SetStatus("Compile or discard the current code edit before applying Collaboration GML.");
                return;
            }
            var data = main.Data;
            string root = dataFileRoot, winPath = main.FilePath;
            var reviewed = snapshot;
            if (!ShowCollaborationQuestion(this, "Apply to data file",
                "Apply " + selected.Length + (selected.Length == 1 ? " resource" : " resources") +
                " to the open data file?", "Apply"))
                return;

            if (workspaceClosed || busy || !CanUseDataFileReview || !ReferenceEquals(main.Data, data) ||
                !ReferenceEquals(snapshot, reviewed) || main.FilePath != winPath || main.IsSaving || WinEditorSafety.has_pending_changes(main))
            {
                SetStatus("Refresh and retry.");
                return;
            }

            string scratch = null;
            bool oldEnabled = main.IsEnabled, locked = false;
            dataFileOperation = true;
            SetBusy(true);
            tabs.IsEnabled = false;
            SetStatus("Checking local files…");
            bool applied = false;
            try
            {
                win_owner.check_owner(main, root, data);
                scratch = GameMakerBridgeCollaboration.CreateComparisonScratch();
                var (projection, hashes) = await GameMakerBridgeCollaboration.ProjectForComparisonAsync(main, root, scratch);
                if (!CanUseDataFileReview || !ReferenceEquals(main.Data, data) || main.FilePath != winPath ||
                    !ReferenceEquals(snapshot, reviewed) || main.IsSaving || WinEditorSafety.has_pending_changes(main))
                    throw new InvalidOperationException("Refresh and retry.");
                main.IsSaving = true;
                main.IsEnabled = false;
                locked = true;
                var comparison = await Task.Run(() => DataComparison.Compare(projection, root, hashes));
                if (selected.Any(item => !DataComparison.Matches(item, comparison.SingleOrDefault(current => current.Key == item.Key))))
                    throw new InvalidOperationException("Refresh and retry.");
                string[] codePaths = selected.Where(item => item.Kind is "Script" or "Object")
                    .SelectMany(item => item.ApplyPaths).Distinct(StringComparer.Ordinal).ToArray();
                string[] bridgePaths = selected.Where(item => item.Kind is "Sprite" or "Sound" or "Shader" or "Room")
                    .SelectMany(item => item.WorkspaceFiles.Keys)
                    .Where(BridgeResourceBundleApply.IsApplicableResourcePath)
                    .Distinct(StringComparer.Ordinal).ToArray();
                string[] paths = codePaths.Concat(bridgePaths).Distinct(StringComparer.Ordinal).ToArray();
                main.IsSaving = false;
                main.IsEnabled = oldEnabled;
                locked = false;
                SetStatus("Applying...");
                await BridgeResourceBundleApply.ApplyMixedIncomingAsync(main, root, reviewed.Upstream, null,
                    bridgePaths, codePaths, paths, null, reviewedDataFile: selected, reviewedProjection: projection);
                applied = true;
                ClearDataFileReview();
            }
            catch (Exception error)
            {
                dataFileReviewStale = true;
                SetStatus("Apply failed: " + error.Message);
                ShowCollaborationMessage(this, "Apply failed", error.Message);
            }
            finally
            {
                if (locked)
                {
                    main.IsSaving = false;
                    main.IsEnabled = oldEnabled;
                }
                if (scratch != null)
                    GameMakerBridgeCollaboration.DeleteComparisonScratch(scratch);
                tabs.IsEnabled = true;
                dataFileOperation = false;
                SetBusy(false);
            }
            if (applied && !workspaceClosed)
            {
                await RefreshDataFileComparison();
                if (CanUseDataFileReview)
                {
                    int count = selected.Count(item => !dataFileResources.Any(current => current.Key == item.Key));
                    if (count > 0)
                        SetStatus("Applied " + count + (count == 1 ? " resource" : " resources") + " to the open data file.");
                }
            }
        }
    }
}
