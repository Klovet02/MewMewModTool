using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using UndertaleModTool.Collaboration;

namespace UndertaleModTool
{
    public sealed partial class GitCollaborationWindow
    {
        private sealed record ResourceHistoryChoice(string Key, string Display);

        private async Task<string> ChooseHistoryResource()
        {
            if (busy || snapshot?.HasHead != true)
                return null;
            string root = snapshot.Root;
            ResourceHistoryChoice[] all;
            SetBusy(true);
            SetStatus("Reading tracked resources…");
            try
            {
                all = await Task.Run(() =>
                {
                    var files = Git(root, "ls-files", "-z", "--");
                    if (files.Exit != 0)
                        throw new InvalidOperationException(files.Error);
                    return CollaborationResourceBundles.GroupPaths(
                        files.Output.Split('\0', StringSplitOptions.RemoveEmptyEntries)
                            .Where(IsResourcePath))
                        .Select(bundle => new ResourceHistoryChoice(bundle.Key,
                            bundle.Kind + ": " + bundle.Name))
                        .ToArray();
                });
            }
            catch (Exception ex)
            {
                SetStatus("Cannot list tracked resources: " + ex.Message);
                ShowCollaborationMessage(this, "Resource history unavailable", ex.Message);
                return null;
            }
            finally
            {
                SetBusy(false);
            }
            if (workspaceClosed || !IsVisible || snapshot?.Root != root)
                return null;
            SetStatus(string.Empty);

            var picker = new MewWindow
            {
                Owner = this,
                Title = "Mew Mew - Choose resource history",
                Width = 650,
                Height = 550,
                MinWidth = 420,
                MinHeight = 340,
                ShowInTaskbar = false,
                WindowStartupLocation = WindowStartupLocation.CenterOwner
            };
            var layout = new DockPanel { Margin = new Thickness(10) };
            picker.Content = layout;
            var filter = new TextBox { Margin = new Thickness(0, 0, 0, 8) };
            ThemeTextBox(filter);
            DockPanel.SetDock(filter, Dock.Top);
            layout.Children.Add(filter);
            var footer = new DockPanel { LastChildFill = false, Margin = new Thickness(0, 8, 0, 0) };
            DockPanel.SetDock(footer, Dock.Bottom);
            layout.Children.Add(footer);
            var count = new TextBlock { VerticalAlignment = VerticalAlignment.Center };
            DockPanel.SetDock(count, Dock.Left);
            footer.Children.Add(count);
            var buttons = new StackPanel
            {
                Orientation = Orientation.Horizontal,
                HorizontalAlignment = HorizontalAlignment.Right
            };
            DockPanel.SetDock(buttons, Dock.Right);
            footer.Children.Add(buttons);
            var open = new Button
            {
                Content = "View history",
                Padding = new Thickness(12, 5, 12, 5),
                Margin = new Thickness(0, 0, 8, 0),
                IsEnabled = false
            };
            var cancel = new Button { Content = "Cancel", Padding = new Thickness(12, 5, 12, 5) };
            ThemeButton(open);
            ThemeButton(cancel);
            buttons.Children.Add(open);
            buttons.Children.Add(cancel);
            var list = new ListBox { DisplayMemberPath = nameof(ResourceHistoryChoice.Display) };
            VirtualizingStackPanel.SetIsVirtualizing(list, true);
            VirtualizingStackPanel.SetVirtualizationMode(list, VirtualizationMode.Recycling);
            ThemeListBox(list);
            layout.Children.Add(list);
            string selectedKey = null;
            void UpdateChoices()
            {
                string query = filter.Text?.Trim() ?? string.Empty;
                var filtered = all.Where(x =>
                    query.Length == 0 ||
                    x.Display.Contains(query, StringComparison.OrdinalIgnoreCase)).ToArray();
                list.ItemsSource = filtered.Take(300).ToArray();
                count.Text = filtered.Length > 300
                    ? "Showing 300 of " + filtered.Length + " resources: Type to filter"
                    : filtered.Length + (filtered.Length == 1 ? " resource" : " resources");
                open.IsEnabled = false;
            }
            void Pick()
            {
                if (list.SelectedItem is ResourceHistoryChoice choice)
                {
                    selectedKey = choice.Key;
                    picker.Close();
                }
            }
            filter.TextChanged += (_, _) => UpdateChoices();
            list.SelectionChanged += (_, _) => open.IsEnabled = list.SelectedItem != null;
            list.MouseDoubleClick += (_, _) => Pick();
            open.Click += (_, _) => Pick();
            cancel.Click += (_, _) => picker.Close();
            picker.Loaded += (_, _) =>
            {
                UpdateChoices();
                filter.Focus();
            };
            ShowOwnedDialog(picker);
            return selectedKey;
        }

        private async Task ShowSelectedResourceHistory()
        {
            if (busy || snapshot == null || !snapshot.HasHead)
                return;
            ListBox sourceList = tabs.SelectedIndex == 1 ? incoming : mine;
            Change selected = sourceList.SelectedItems.Count == 1
                ? sourceList.SelectedItem as Change : null;
            string key = selected?.BundleKey ?? await ChooseHistoryResource();
            if (key == null)
                return;
            await ShowResourceHistory(key);
        }

        private async Task ShowResourceHistory(string key)
        {
            if (busy || snapshot == null || !snapshot.HasHead)
                return;
            string root = snapshot.Root;
            SetBusy(true);
            SetStatus("Reading resource history…");
            IReadOnlyList<CollaborationResourceHistory.Revision> revisions;
            string head;
            try
            {
                var result = await Task.Run(() =>
                {
                    string h = CollaborationResourceHistory.Head(root);
                    var items = CollaborationResourceHistory.Read(root, key);
                    return (Head: h, Items: items);
                });
                head = result.Head;
                revisions = result.Items;
            }
            catch (Exception ex)
            {
                SetStatus("Cannot read revision history: " + ex.Message);
                ShowCollaborationMessage(this, "Revision history unavailable", ex.Message);
                return;
            }
            finally
            {
                SetBusy(false);
            }
            if (!IsVisible || snapshot?.Root != root)
                return;
            SetStatus(string.Empty);

            var viewer = new MewWindow
            {
                Owner = this,
                Title = "Mew Mew - Revision History - " +
                    CollaborationResourceBundles.NameForKey(key),
                Width = 1040,
                Height = 670,
                MinWidth = 690,
                MinHeight = 430,
                ShowInTaskbar = false,
                WindowStartupLocation = WindowStartupLocation.CenterOwner,
                ResizeMode = ResizeMode.CanResizeWithGrip
            };

            var layout = new Grid { Margin = new Thickness(10) };
            layout.RowDefinitions.Add(new RowDefinition
            {
                Height = new GridLength(1, GridUnitType.Star)
            });
            layout.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });

            var columns = new Grid();
            columns.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(325) });
            columns.ColumnDefinitions.Add(new ColumnDefinition
            {
                Width = new GridLength(1, GridUnitType.Star)
            });
            Grid.SetRow(columns, 0);
            layout.Children.Add(columns);

            var revisionList = new ListBox
            {
                Margin = new Thickness(0, 0, 10, 0),
                ItemsSource = revisions,
                DisplayMemberPath = nameof(CollaborationResourceHistory.Revision.Display)
            };
            ThemeListBox(revisionList);
            Grid.SetColumn(revisionList, 0);
            columns.Children.Add(revisionList);

            var comparison = new Grid();
            comparison.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
            comparison.RowDefinitions.Add(new RowDefinition
            {
                Height = new GridLength(1, GridUnitType.Star)
            });
            Grid.SetColumn(comparison, 1);
            columns.Children.Add(comparison);

            var comparisonTitle = new TextBlock
            {
                Text = "Revision → Current files",
                FontWeight = FontWeights.SemiBold,
                Margin = new Thickness(0, 0, 0, 8)
            };
            Grid.SetRow(comparisonTitle, 0);
            comparison.Children.Add(comparisonTitle);

            var diff = new RichTextBox
            {
                IsReadOnly = true,
                IsDocumentEnabled = false,
                FontFamily = new FontFamily("Consolas"),
                FontSize = 12,
                HorizontalScrollBarVisibility = ScrollBarVisibility.Auto,
                VerticalScrollBarVisibility = ScrollBarVisibility.Auto
            };
            ThemeRichTextBox(diff);
            Grid.SetRow(diff, 1);
            comparison.Children.Add(diff);

            var footer = new DockPanel
            {
                LastChildFill = false,
                Margin = new Thickness(0, 8, 0, 0)
            };
            var feedback = new TextBlock
            {
                Text = revisions.Count == 0
                    ? "No committed revisions for this resource."
                    : revisions.Count + (revisions.Count == 1 ? " revision" : " revisions"),
                VerticalAlignment = VerticalAlignment.Center,
                TextWrapping = TextWrapping.Wrap
            };
            DockPanel.SetDock(feedback, Dock.Left);
            footer.Children.Add(feedback);
            var actions = new StackPanel
            {
                Orientation = Orientation.Horizontal,
                HorizontalAlignment = HorizontalAlignment.Right
            };
            DockPanel.SetDock(actions, Dock.Right);
            footer.Children.Add(actions);

            var restore = new Button
            {
                Content = "Restore GML…",
                Margin = new Thickness(0, 0, 8, 0),
                Padding = new Thickness(12, 5, 12, 5),
                ToolTip = "Restore this GML revision as a local change."
            };
            var close = new Button
            {
                Content = "Close",
                Padding = new Thickness(12, 5, 12, 5)
            };
            ThemeButton(restore);
            ThemeButton(close);
            restore.IsEnabled = false;
            actions.Children.Add(restore);
            actions.Children.Add(close);
            Grid.SetRow(footer, 1);
            layout.Children.Add(footer);

            bool restored = false;
            bool restoring = false;
            viewer.Closing += (_, e) => { if (restoring) e.Cancel = true; };
            int generation = 0;
            void SetDiffText(string message)
            {
                diff.Document.Blocks.Clear();
                diff.Document.Blocks.Add(new System.Windows.Documents.Paragraph(
                    new System.Windows.Documents.Run(message ?? string.Empty))
                {
                    Margin = new Thickness(0)
                });
            }

            revisionList.SelectionChanged += async (_, _) =>
            {
                int selectedGeneration = ++generation;
                restore.IsEnabled = false;
                if (revisionList.SelectedItem is not CollaborationResourceHistory.Revision revision)
                {
                    SetDiffText("Select a revision.");
                    return;
                }
                SetDiffText("Comparing revision…");
                comparisonTitle.Text = revision.Sha.Substring(0, 8) + " → Current files";
                try
                {
                    string result = await Task.Run(() =>
                        CollaborationResourceHistory.Compare(root, key, revision.Sha));
                    if (selectedGeneration != generation || !viewer.IsVisible ||
                        !ReferenceEquals(revisionList.SelectedItem, revision))
                        return;
                    if (!result.Contains("@@ ", StringComparison.Ordinal))
                        SetDiffText(result);
                    else
                        RenderDiffPreview(diff, result);
                    restore.IsEnabled = CollaborationResourceHistory.CanRestoreGml(key);
                }
                catch (Exception ex)
                {
                    if (selectedGeneration == generation)
                        SetDiffText("Comparison unavailable: " + ex.Message);
                }
            };
            restore.Click += async (_, _) =>
            {
                if (revisionList.SelectedItem is not CollaborationResourceHistory.Revision revision ||
                    !CollaborationResourceHistory.CanRestoreGml(key))
                    return;
                if (!ShowCollaborationQuestion(viewer, "Restore resource GML",
                    "Restore the GML files of " +
                    CollaborationResourceBundles.NameForKey(key) +
                    " from revision " + revision.Sha.Substring(0, 8) + "?\n\n" +
                    "This creates an uncommitted local change. Git commits and the open WIN " +
                    "are not modified.\n\n" +
                    "The operation will refuse to overwrite local edits or incompatible resource metadata.",
                    "Restore GML"))
                    return;
                restoring = true;
                restore.IsEnabled = false;
                revisionList.IsEnabled = false;
                close.IsEnabled = false;
                feedback.Text = "Restoring GML…";
                try
                {
                    int count = await Task.Run(() =>
                        CollaborationResourceHistory.RestoreGml(root, key, revision.Sha, head));
                    if (count == 0)
                    {
                        feedback.Text = "This revision already matches the current GML.";
                        return;
                    }
                    restored = true;
                    restoring = false;
                    viewer.Close();
                }
                catch (Exception ex)
                {
                    feedback.Text = "Restore failed: " + ex.Message;
                }
                finally
                {
                    restoring = false;
                    revisionList.IsEnabled = true;
                    close.IsEnabled = true;
                    restore.IsEnabled = revisionList.SelectedItem != null;
                }
            };
            close.Click += (_, _) => viewer.Close();
            viewer.Content = layout;
            viewer.Loaded += (_, _) =>
            {
                if (revisions.Count > 0)
                    revisionList.SelectedIndex = 0;
                else
                    SetDiffText("No committed revisions for this resource.");
            };
            ShowOwnedDialog(viewer);
            if (restored)
            {
                await Reload();
                SetStatus("Restored GML. Please commit the change.");
            }
        }
    }
}
