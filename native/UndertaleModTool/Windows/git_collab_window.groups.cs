using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Data;
using System.Windows.Media;
using UndertaleModTool.Collaboration;

namespace UndertaleModTool
{
    public sealed partial class GitCollaborationWindow
    {
        private readonly Button createDraft = new() { Content = "Name changes…", Margin = new Thickness(4), Padding = new Thickness(10, 4, 10, 4) };

        private readonly Button commitDraft = new() { Content = "Commit changes…", Margin = new Thickness(4), Padding = new Thickness(10, 4, 10, 4) };

        private sealed class GroupResourceChoice
        {
            public string Path { get; init; }
            public bool IsSelected { get; set; }
            public bool IsEnabled { get; init; } = true;
        }

        internal static void ThemeComboBox(ComboBox box)
        {
            if (box == null)
                return;
            box.BorderThickness = new Thickness(1);
            box.Padding = new Thickness(6, 3, 26, 3);
            box.MinHeight = Math.Max(box.MinHeight, 25);
            box.SetResourceReference(Control.BackgroundProperty, SystemColors.ControlBrushKey);
            box.SetResourceReference(Control.ForegroundProperty, SystemColors.ControlTextBrushKey);
            box.SetResourceReference(Control.BorderBrushProperty, SystemColors.ActiveBorderBrushKey);

            var template = new ControlTemplate(typeof(ComboBox));
            var root = new FrameworkElementFactory(typeof(Grid));
            var border = new FrameworkElementFactory(typeof(Border));
            border.SetBinding(Border.BackgroundProperty,
                new Binding("Background") { RelativeSource = RelativeSource.TemplatedParent });
            border.SetBinding(Border.BorderBrushProperty,
                new Binding("BorderBrush") { RelativeSource = RelativeSource.TemplatedParent });
            border.SetBinding(Border.BorderThicknessProperty,
                new Binding("BorderThickness") { RelativeSource = RelativeSource.TemplatedParent });
            border.SetValue(Border.CornerRadiusProperty, new CornerRadius(2));
            root.AppendChild(border);
            var toggle = new FrameworkElementFactory(typeof(ToggleButton));
            toggle.SetValue(Control.BackgroundProperty, Brushes.Transparent);
            toggle.SetValue(Control.BorderThicknessProperty, new Thickness(0));
            toggle.SetValue(ButtonBase.ClickModeProperty, ClickMode.Press);
            toggle.SetValue(UIElement.FocusableProperty, false);
            var toggleTemplate = new ControlTemplate(typeof(ToggleButton));
            var toggleSurface = new FrameworkElementFactory(typeof(Border));
            toggleSurface.SetValue(Border.BackgroundProperty, Brushes.Transparent);
            toggleTemplate.VisualTree = toggleSurface;
            toggle.SetValue(Control.TemplateProperty, toggleTemplate);
            toggle.SetBinding(ToggleButton.IsCheckedProperty, new Binding("IsDropDownOpen")
            {
                RelativeSource = RelativeSource.TemplatedParent,
                Mode = BindingMode.TwoWay
            });
            root.AppendChild(toggle);
            var selected = new FrameworkElementFactory(typeof(ContentPresenter));
            selected.SetBinding(ContentPresenter.ContentProperty,
                new Binding("SelectionBoxItem") { RelativeSource = RelativeSource.TemplatedParent });
            selected.SetBinding(ContentPresenter.ContentTemplateProperty,
                new Binding("SelectionBoxItemTemplate") { RelativeSource = RelativeSource.TemplatedParent });
            selected.SetValue(FrameworkElement.MarginProperty, new Thickness(7, 2, 27, 2));
            selected.SetValue(FrameworkElement.VerticalAlignmentProperty, VerticalAlignment.Center);
            selected.SetValue(FrameworkElement.HorizontalAlignmentProperty, HorizontalAlignment.Left);
            selected.SetValue(UIElement.IsHitTestVisibleProperty, false);
            root.AppendChild(selected);
            var arrow = new FrameworkElementFactory(typeof(TextBlock));
            arrow.SetValue(TextBlock.TextProperty, "▼");
            arrow.SetValue(TextBlock.FontSizeProperty, 8.0);
            arrow.SetValue(FrameworkElement.HorizontalAlignmentProperty, HorizontalAlignment.Right);
            arrow.SetValue(FrameworkElement.VerticalAlignmentProperty, VerticalAlignment.Center);
            arrow.SetValue(FrameworkElement.MarginProperty, new Thickness(0, 0, 8, 0));
            arrow.SetValue(UIElement.IsHitTestVisibleProperty, false);
            arrow.SetBinding(TextBlock.ForegroundProperty,
                new Binding("Foreground") { RelativeSource = RelativeSource.TemplatedParent });
            root.AppendChild(arrow);
            var popup = new FrameworkElementFactory(typeof(Popup));
            popup.Name = "PART_Popup";
            popup.SetValue(Popup.PlacementProperty, PlacementMode.Bottom);
            popup.SetValue(Popup.AllowsTransparencyProperty, true);
            popup.SetValue(UIElement.FocusableProperty, false);
            popup.SetBinding(Popup.IsOpenProperty, new Binding("IsDropDownOpen")
            {
                RelativeSource = RelativeSource.TemplatedParent,
                Mode = BindingMode.TwoWay
            });
            var popupBorder = new FrameworkElementFactory(typeof(Border));
            popupBorder.SetBinding(Border.BackgroundProperty,
                new Binding("Background") { RelativeSource = RelativeSource.TemplatedParent });
            popupBorder.SetBinding(Border.BorderBrushProperty,
                new Binding("BorderBrush") { RelativeSource = RelativeSource.TemplatedParent });
            popupBorder.SetValue(Border.BorderThicknessProperty, new Thickness(1));
            popupBorder.SetBinding(FrameworkElement.MinWidthProperty,
                new Binding("ActualWidth") { RelativeSource = RelativeSource.TemplatedParent });
            var scroll = new FrameworkElementFactory(typeof(ScrollViewer));
            scroll.SetValue(ScrollViewer.VerticalScrollBarVisibilityProperty, ScrollBarVisibility.Auto);
            scroll.SetValue(ScrollViewer.HorizontalScrollBarVisibilityProperty, ScrollBarVisibility.Disabled);
            scroll.SetBinding(FrameworkElement.MaxHeightProperty,
                new Binding("MaxDropDownHeight") { RelativeSource = RelativeSource.TemplatedParent });
            scroll.AppendChild(new FrameworkElementFactory(typeof(ItemsPresenter)));
            popupBorder.AppendChild(scroll);
            popup.AppendChild(popupBorder);
            root.AppendChild(popup);
            template.VisualTree = root;
            var hover = new Trigger { Property = UIElement.IsMouseOverProperty, Value = true };
            hover.Setters.Add(new Setter(Control.BackgroundProperty,
                new DynamicResourceExtension(SystemColors.ControlLightBrushKey)));
            template.Triggers.Add(hover);
            box.Template = template;
            var itemStyle = new Style(typeof(ComboBoxItem));
            itemStyle.Setters.Add(new Setter(Control.BackgroundProperty, Brushes.Transparent));
            itemStyle.Setters.Add(new Setter(Control.ForegroundProperty,
                new DynamicResourceExtension(SystemColors.ControlTextBrushKey)));
            itemStyle.Setters.Add(new Setter(Control.PaddingProperty, new Thickness(7, 3, 7, 3)));
            itemStyle.Setters.Add(new Setter(Control.HorizontalContentAlignmentProperty,
                HorizontalAlignment.Stretch));
            var itemTemplate = new ControlTemplate(typeof(ComboBoxItem));
            var itemBorder = new FrameworkElementFactory(typeof(Border));
            itemBorder.SetBinding(Border.BackgroundProperty,
                new Binding("Background") { RelativeSource = RelativeSource.TemplatedParent });
            var itemPresenter = new FrameworkElementFactory(typeof(ContentPresenter));
            itemPresenter.SetBinding(ContentPresenter.ContentProperty,
                new Binding("Content") { RelativeSource = RelativeSource.TemplatedParent });
            itemPresenter.SetBinding(ContentPresenter.ContentTemplateProperty,
                new Binding("ContentTemplate") { RelativeSource = RelativeSource.TemplatedParent });
            itemPresenter.SetBinding(FrameworkElement.MarginProperty,
                new Binding("Padding") { RelativeSource = RelativeSource.TemplatedParent });
            itemPresenter.SetValue(FrameworkElement.VerticalAlignmentProperty, VerticalAlignment.Center);
            itemBorder.AppendChild(itemPresenter);
            itemTemplate.VisualTree = itemBorder;
            itemStyle.Setters.Add(new Setter(Control.TemplateProperty, itemTemplate));
            var itemHover = new Trigger { Property = UIElement.IsMouseOverProperty, Value = true };
            itemHover.Setters.Add(new Setter(Control.BackgroundProperty,
                new DynamicResourceExtension(SystemColors.ControlLightBrushKey)));
            itemStyle.Triggers.Add(itemHover);
            var itemSelected = new Trigger { Property = ComboBoxItem.IsSelectedProperty, Value = true };
            itemSelected.Setters.Add(new Setter(Control.BackgroundProperty,
                new DynamicResourceExtension(SystemColors.HighlightBrushKey)));
            itemSelected.Setters.Add(new Setter(Control.ForegroundProperty,
                new DynamicResourceExtension(SystemColors.HighlightTextBrushKey)));
            itemStyle.Triggers.Add(itemSelected);
            box.ItemContainerStyle = itemStyle;
        }


        private static IEnumerable<string> MineResourceAliases(Change row, Snapshot reviewed)
        {
            foreach (string key in PartChanges(row).Select(part => CollaborationResourceBundles.KeyForPath(part.Path))
                .Distinct(StringComparer.OrdinalIgnoreCase))
                if (CollaborationResourceBundles.KindForKey(key) != "File")
                    yield return CollaborationResourceBundles.NameForKey(key);
            if (row.BundleKey == CollaborationCustomBundles.RenameBundleKey)
                foreach (var rename in reviewed.LocalRenames)
                {
                    yield return rename.From;
                    yield return rename.To;
                }
        }

        private void SelectMineByResourceNames()
        {
            if (!PrivateConfiguration.IsOsmo || busy || snapshot?.HasHead != true || tabs.SelectedIndex != 0)
                return;
            var reviewed = snapshot;
            bool renameManifestPresent = reviewed.Mine.Any(c =>
                BridgeResourceBundleApply.IsRenameManifestPath(c.Path) && c.Status != "Deleted");
            var rows = GroupChanges(reviewed.Mine);
            var candidates = rows.Select(row => (row.BundleKey, MineResourceAliases(row, reviewed),
                PartChanges(row).All(part => IsDraftableMineChange(part, renameManifestPresent) &&
                    !IsHiddenMinePath(part.Path)))).ToArray();
            var dialog = new MewWindow
            {
                Title = "Select resources", Owner = this, WindowStartupLocation = WindowStartupLocation.CenterOwner,
                Width = 480, Height = 430, MinWidth = 350, MinHeight = 300, ResizeMode = ResizeMode.CanResize
            };
            var panel = new DockPanel { Margin = new Thickness(16) };
            dialog.Content = panel;
            var instruction = new TextBlock { Text = "Enter one resource name per line.", Margin = new Thickness(0, 0, 0, 8) };
            DockPanel.SetDock(instruction, Dock.Top);
            panel.Children.Add(instruction);
            var buttons = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right };
            DockPanel.SetDock(buttons, Dock.Bottom);
            panel.Children.Add(buttons);
            var select = new Button { Content = "Select", Margin = new Thickness(4), Padding = new Thickness(12, 5, 12, 5) };
            var cancel = new Button { Content = "Cancel", IsCancel = true, Margin = new Thickness(4), Padding = new Thickness(12, 5, 12, 5) };
            ThemeButton(select);
            ThemeButton(cancel);
            buttons.Children.Add(select);
            buttons.Children.Add(cancel);
            var unresolved = new StackPanel { Visibility = Visibility.Collapsed, Margin = new Thickness(0, 8, 0, 4) };
            DockPanel.SetDock(unresolved, Dock.Bottom);
            panel.Children.Add(unresolved);
            unresolved.Children.Add(new TextBlock { Text = "Unresolved resources" });
            var issues = new TextBox { IsReadOnly = true, MaxHeight = 120, TextWrapping = TextWrapping.Wrap,
                VerticalScrollBarVisibility = ScrollBarVisibility.Auto };
            ThemeTextBox(issues);
            unresolved.Children.Add(issues);
            var input = new TextBox { AcceptsReturn = true, VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
                HorizontalScrollBarVisibility = ScrollBarVisibility.Auto, TextWrapping = TextWrapping.NoWrap };
            ThemeTextBox(input);
            panel.Children.Add(input);
            string[] selectedKeys = Array.Empty<string>();
            bool subset = false;
            select.IsEnabled = false;
            input.TextChanged += (_, _) =>
            {
                subset = false;
                unresolved.Visibility = Visibility.Collapsed;
                select.Content = "Select";
                select.IsEnabled = !string.IsNullOrWhiteSpace(input.Text);
            };
            select.Click += (_, _) =>
            {
                if (busy || !ReferenceEquals(snapshot, reviewed) || tabs.SelectedIndex != 0)
                {
                    dialog.DialogResult = false;
                    return;
                }
                var result = CollaborationResourceBundles.find_names(input.Text, candidates);
                if (result.Unresolved.Length > 0 && !subset)
                {
                    issues.Text = string.Join("\n", result.Unresolved.Select(issue => issue.Name + ": " + issue.Issue));
                    unresolved.Visibility = Visibility.Visible;
                    subset = result.Keys.Length > 0;
                    select.Content = subset ? "Select matched resources" : "Select";
                    select.IsEnabled = subset;
                    return;
                }
                if (result.Keys.Length == 0)
                    return;
                selectedKeys = result.Keys;
                dialog.DialogResult = true;
            };
            dialog.Loaded += (_, _) => input.Focus();
            if (ShowOwnedDialog(dialog) != true || busy || !ReferenceEquals(snapshot, reviewed) || tabs.SelectedIndex != 0)
                return;
            var wanted = selectedKeys.ToHashSet(StringComparer.OrdinalIgnoreCase);
            foreach (var category in rows.Where(row => wanted.Contains(row.BundleKey)).Select(VisibilityCategory).Distinct())
            {
                CheckBox option = category switch
                {
                    ReviewVisibilityCategory.Code => showCode,
                    ReviewVisibilityCategory.Sprites => showSprites,
                    ReviewVisibilityCategory.Sounds => showSounds,
                    ReviewVisibilityCategory.Rooms => showRooms,
                    _ => showOther
                };
                if (option.IsChecked != true)
                    option.IsChecked = true;
            }
            var selected = mineResources.Where(row => wanted.Contains(row.BundleKey)).ToArray();
            if (selected.Length != wanted.Count)
                return;
            resourceSearch.Clear();
            SetResourceSearchSelection(mine, selected);
            mine.ScrollIntoView(selected[0]);
            _ = ShowDiff(selected[0]);
            UpdateContextualActions();
        }

        private string[] SelectedCustomBundleMembers()
        {
            if (busy || snapshot?.HasHead != true || tabs.SelectedIndex != 0)
                return Array.Empty<string>();
            Change[] selection = mine.SelectedItems.Cast<Change>().ToArray();
            if (selection.Length == 0 || selection.Any(c => c.CustomKey != null) ||
                selection.SelectMany(PartChanges).Any(c => c.Status is not ("Modified" or "Deleted" or "Untracked")))
                return Array.Empty<string>();
            string[] keys = selection.Select(c => c.BundleKey).Distinct(StringComparer.OrdinalIgnoreCase).ToArray();
            return keys.All(CollaborationCustomBundles.IsMemberKey) ? keys : Array.Empty<string>();
        }

        private void RefreshCustomBundleMenu(MenuItem create, MenuItem add, MenuItem remove)
        {
            string[] members = SelectedCustomBundleMembers();
            create.Visibility = members.Length >= 2 ? Visibility.Visible : Visibility.Collapsed;
            add.Items.Clear();
            remove.Items.Clear();
            if (members.Length != 0)
                foreach (var definition in snapshot.LocalBundles.OrderBy(b => b.Name, StringComparer.OrdinalIgnoreCase))
                {
                    var item = new MenuItem { Header = new TextBlock { Text = definition.Name } };
                    item.Click += async (_, _) => await EditCustomBundle(root => CollaborationCustomBundles.Add(root, definition.Id, members));
                    add.Items.Add(item);
                }
            add.Visibility = add.Items.Count != 0 ? Visibility.Visible : Visibility.Collapsed;
            if (!busy && snapshot?.HasHead == true && mine.SelectedItems.Count == 1 &&
                mine.SelectedItem is Change selected && selected.CustomKey != null &&
                snapshot.LocalBundles.FirstOrDefault(b => b.Key == selected.CustomKey) is { } bundle)
                foreach (string member in bundle.Members)
                {
                    var item = new MenuItem { Header = new TextBlock { Text = member } };
                    item.Click += async (_, _) => await EditCustomBundle(root => CollaborationCustomBundles.Remove(root, bundle.Id, new[] { member }));
                    remove.Items.Add(item);
                }
            remove.Visibility = remove.Items.Count != 0 ? Visibility.Visible : Visibility.Collapsed;
        }

        private async Task CreateCustomBundle()
        {
            string[] members = SelectedCustomBundleMembers();
            if (members.Length < 2) return;
            Snapshot reviewed = snapshot;
            var dialog = new MewWindow
            {
                Title = "Create bundle…", Owner = this, WindowStartupLocation = WindowStartupLocation.CenterOwner,
                Width = 420, SizeToContent = SizeToContent.Height, ResizeMode = ResizeMode.NoResize
            };
            var panel = new StackPanel { Margin = new Thickness(16) };
            dialog.Content = panel;
            panel.Children.Add(new TextBlock { Text = "Name" });
            var name = new TextBox { MaxLength = 120, Margin = new Thickness(0, 4, 0, 12) };
            ThemeTextBox(name);
            panel.Children.Add(name);
            var actions = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right };
            var create = new Button { Content = "Create bundle…", IsDefault = true, IsEnabled = false, Padding = new Thickness(12, 6, 12, 6), Margin = new Thickness(4) };
            var cancel = new Button { Content = "Cancel", IsCancel = true, Padding = new Thickness(12, 6, 12, 6), Margin = new Thickness(4) };
            ThemeButton(create);
            ThemeButton(cancel);
            name.TextChanged += (_, _) => create.IsEnabled = !string.IsNullOrWhiteSpace(name.Text);
            create.Click += (_, _) => dialog.DialogResult = true;
            cancel.Click += (_, _) => dialog.DialogResult = false;
            actions.Children.Add(create);
            actions.Children.Add(cancel);
            panel.Children.Add(actions);
            dialog.Loaded += (_, _) => name.Focus();
            if (ShowOwnedDialog(dialog) == true && !workspaceClosed && ReferenceEquals(snapshot, reviewed))
                await EditCustomBundle(root => CollaborationCustomBundles.Create(root, name.Text, members));
        }

        private async Task EditCustomBundle(Action<string> edit)
        {
            if (busy || snapshot?.HasHead != true) return;
            string root = snapshot.Root;
            mutationBusy = true;
            SetBusy(true);
            try
            {
                Snapshot refreshed = await Task.Run(() => { edit(root); return Inspect(root); });
                if (snapshot?.Root == root)
                {
                    snapshot = refreshed;
                    DisplaySnapshot();
                }
            }
            catch (Exception ex)
            {
                ShowCollaborationMessage(this, "Could not save changes", ex.Message);
            }
            finally
            {
                mutationBusy = false;
                SetBusy(false);
            }
        }

        private static bool IsDraftableMineChange(Change c, bool renameManifestPresent) => c.Status == "Modified" || c.Status == "Deleted" ||
            (c.Status == "Untracked" &&
             (ProjectState.IsNativeFolderLayoutPath(c.Path) ||
              ProjectState.IsNewSoundResourcePath(c.Path) ||
              ProjectState.IsNewGmlResourcePath(c.Path) ||
               ProjectState.IsRoomResourcePath(c.Path) ||
              ProjectState.IsNewSpriteResourcePath(c.Path) ||
              CollaborationCodeTooltips.IsResourcePath(c.Path) ||
              CollaborationCustomBundles.IsDefinitionPath(c.Path) ||
              BridgeResourceBundleApply.IsRenameManifestPath(c.Path) ||
              RenameJournal.IsManifestPath(c.Path) ||
              (renameManifestPresent &&
               c.Path.StartsWith("shaders/", StringComparison.Ordinal) &&
               BridgeResourceBundleApply.IsApplicableResourcePath(c.Path))));

        private void CreateNamedDraft()
        {
            if (busy)
            {
                SetStatus("Wait for the current Collaboration operation to finish.");
                return;
            }
            if (snapshot == null)
            {
                status.Text = "Choose a Git workspace first.";
                return;
            }
            bool renameManifestPresent = snapshot.Mine.Any(c =>
                BridgeResourceBundleApply.IsRenameManifestPath(c.Path) &&
                c.Status != "Deleted");
            bool Draftable(Change c) => IsDraftableMineChange(c, renameManifestPresent);
            var explicitlySelected = mine.SelectedItems.Cast<Change>()
                .SelectMany(PartChanges).Where(Draftable)
                .Where(change => !IsHiddenMinePath(change.Path)).ToArray();
            Change[] selected;
            try
            {
                selected = ExpandMineDraftSelection(explicitlySelected, snapshot.Mine.Where(Draftable), snapshot.Root);
            }
            catch (Exception ex)
            {
                ShowCollaborationMessage(this, "Could not name changes", ex.Message);
                return;
            }
            if (selected.Length == 0)
            {
                status.Text = "Select one or more changes in Mine first.";
                return;
            }
            if (selected.Any(change => IsHiddenMinePath(change.Path)))
            {
                SetStatus("Show hidden changes");
                return;
            }

            Snapshot reviewed = snapshot;
            string[] selectedPaths = selected.Select(x => x.Path).ToArray();
            var drafts = CollaborationDraftStore.Read(snapshot.Root);
            var selectedPathSet = new HashSet<string>(selectedPaths, StringComparer.OrdinalIgnoreCase);
            var matchingDrafts = drafts.Where(d => d.Resources != null &&
                d.Resources.Any(selectedPathSet.Contains)).ToArray();

            CollaborationDraftStore.Draft renameDraft = null;
            if (matchingDrafts.Length > 0)
            {
                if (matchingDrafts.Length != 1)
                {
                    ShowCollaborationMessage(this, "Could not name changes",
                        "The selected resources belong to multiple change groups.");
                    return;
                }

                renameDraft = matchingDrafts[0];
                var renameResources = new HashSet<string>(renameDraft.Resources ?? Array.Empty<string>(),
                    StringComparer.OrdinalIgnoreCase);
                if (selectedPaths.Any(path => !renameResources.Contains(path)))
                {
                    ShowCollaborationMessage(this, "Could not name changes",
                        "The selection mixes resources from an existing change group with ungrouped resources.");
                    return;
                }
            }

            bool tooltipOnly = selectedPaths.All(CollaborationCodeTooltips.IsResourcePath);
            var dialog = new MewWindow
            {
                Title = renameDraft == null ? "Name changes" : "Rename changes",
                Owner = this,
                WindowStartupLocation = WindowStartupLocation.CenterOwner,
                Width = 510,
                Height = 420,
                MinWidth = 420,
                MinHeight = 350,
                ResizeMode = ResizeMode.CanResize
            };
            var stack = new StackPanel { Margin = new Thickness(16) };
            dialog.Content = new ScrollViewer { Content = stack, VerticalScrollBarVisibility = ScrollBarVisibility.Auto };
            stack.Children.Add(new TextBlock { Text = "Name" });
            var title = new TextBox
            {
                Text = renameDraft?.Title ?? (tooltipOnly ? CollaborationResourceBundles.NameForKey("code-tooltips") : string.Empty),
                Margin = new Thickness(0, 4, 0, 12),
                MaxLength = 120
            };
            ThemeTextBox(title);
            stack.Children.Add(title);
            stack.Children.Add(new TextBlock { Text = "Category" });
            var category = new ComboBox
            {
                ItemsSource = CollaborationDraftStore.Categories,
                SelectedItem = renameDraft?.Category ?? (tooltipOnly ? "Other" : CollaborationDraftStore.Categories[0]),
                Margin = new Thickness(0, 4, 0, 12)
            };
            ThemeComboBox(category);
            stack.Children.Add(category);
            stack.Children.Add(new TextBlock { Text = "Description (optional)" });
            var description = new TextBox
            {
                Text = renameDraft?.Description ?? string.Empty,
                AcceptsReturn = true,
                Height = 70,
                TextWrapping = TextWrapping.Wrap,
                Margin = new Thickness(0, 4, 0, 12)
            };
            ThemeTextBox(description);
            stack.Children.Add(description);
            int resourceCount = renameDraft?.Resources?.Length ?? selectedPaths.Length;
            stack.Children.Add(new TextBlock
            {
                Text = resourceCount + (resourceCount == 1 ? " file in group" : " files in group"),
                TextWrapping = TextWrapping.Wrap,
                Margin = new Thickness(0, 0, 0, 12)
            });
            var save = new Button
            {
                Content = renameDraft == null ? "Save group" : "Rename",
                HorizontalAlignment = HorizontalAlignment.Right,
                Padding = new Thickness(14, 6, 14, 6)
            };
            ThemeButton(save);
            stack.Children.Add(save);
            save.Click += (_, _) =>
            {
                try
                {
                    if (busy || workspaceClosed || !ReferenceEquals(snapshot, reviewed))
                    {
                        dialog.DialogResult = false;
                        return;
                    }
                    if (renameDraft == null)
                    {
                        CollaborationDraftStore.Save(reviewed.Root, title.Text, description.Text,
                            (string)category.SelectedItem, selectedPaths);
                    }
                    else
                    {
                        CollaborationDraftStore.Rename(reviewed.Root, renameDraft.Id, title.Text,
                            description.Text, (string)category.SelectedItem);
                    }
                    dialog.DialogResult = true;
                }
                catch (Exception ex)
                {
                    ShowCollaborationMessage(dialog,
                        renameDraft == null ? "Could not save changes" : "Could not rename changes",
                        ex.Message);
                }
            };
            if (ShowOwnedDialog(dialog) == true && !workspaceClosed && ReferenceEquals(snapshot, reviewed))
                DisplaySnapshot();
        }

        private static Change[] ExpandMineDraftSelection(IEnumerable<Change> selected,
            IEnumerable<Change> available, string root, bool readOnly = false)
        {
            var all = available.ToArray();
            return expand_fn_tx(
                expand_rename(expand_resource(selected, all), all, root),
                all, root, readOnly);
        }

        private static Change[] expand_fn_tx(
            IEnumerable<Change> selected, IEnumerable<Change> available, string root, bool readOnly = false)
        {
            Change[] original = selected?.ToArray() ?? Array.Empty<Change>();
            Change[] all = available?.ToArray() ?? Array.Empty<Change>();
            Change marker = all.FirstOrDefault(change =>
                string.Equals(change.Path, RenameJournal.Path,
                    StringComparison.OrdinalIgnoreCase) && change.Status != "Deleted");
            if (marker == null)
                return original;
            string absolute = Path.Combine(root, ".mmmt", "function-renames.json");
            string folder = Path.GetDirectoryName(absolute);
            if (!File.Exists(absolute) ||
                (File.GetAttributes(absolute) & FileAttributes.ReparsePoint) != 0 ||
                (File.GetAttributes(folder) & FileAttributes.ReparsePoint) != 0 ||
                new FileInfo(absolute).Length is <= 0 or > RenameJournal.MaxBytes)
                throw new InvalidDataException();
            string journal = File.ReadAllText(absolute, Encoding.UTF8);
            var priorResult = Git(root, "show", "HEAD:" + RenameJournal.Path);
            string prior = priorResult.Exit == 0 ? priorResult.Output : null;
            if (Application.Current?.MainWindow is not UndertaleModTool.MainWindow main ||
                main.Data == null)
                throw new InvalidDataException();
            RenameTracking.VerifyReady(main.Data,
                main.FilePath, root, recoverCompleted: !readOnly);
            var map = FunctionRename.make_done_map(main.Data, journal, prior);
            var resolution = RenameSelection.Expand(journal, prior,
                all.Select(change => new RenameSelection.Change(
                    change.Path, change.Status == "Deleted")).ToArray(),
                original.Select(change => change.Path).ToArray(), map);
            if (!resolution.ContainsTransaction)
                return original;
            var byPath = all.ToDictionary(change => change.Path,
                StringComparer.OrdinalIgnoreCase);
            return resolution.Paths.Select(path => byPath[path])
                .OrderBy(change => change.Path, StringComparer.OrdinalIgnoreCase).ToArray();
        }

        private static Change[] expand_rename(
            IEnumerable<Change> selected, IEnumerable<Change> available, string root)
        {
            Change[] original = selected?.ToArray() ?? Array.Empty<Change>();
            Change[] all = available?.ToArray() ?? Array.Empty<Change>();
            Change manifest = all.FirstOrDefault(change =>
                BridgeResourceBundleApply.IsRenameManifestPath(change.Path) &&
                change.Status != "Deleted");
            if (manifest == null)
                return original;

            var renames = RenameManifest.ReadLocal(root);
            bool InRename(Change change) => RenameManifest.IncludesPath(renames, change.Path);

            if (!original.Any(InRename))
                return original;

            var complete = original.ToDictionary(change => change.Path,
                StringComparer.OrdinalIgnoreCase);
            foreach (Change change in all.Where(InRename))
                complete[change.Path] = change;
            return complete.Values.OrderBy(change => change.Path,
                StringComparer.OrdinalIgnoreCase).ToArray();
        }

        private static Change[] expand_resource(IEnumerable<Change> selected,
            IEnumerable<Change> available)
        {
            var selectedArray = selected?.ToArray() ?? Array.Empty<Change>();
            var result = new Dictionary<string, Change>(StringComparer.OrdinalIgnoreCase);
            foreach (Change change in selectedArray)
                result[change.Path] = change;

            string ResourceLabel(Change change) =>
                BridgeResourceBundleApply.ResourceLabelForPath(change.Path) ??
                (change.Status == "Untracked"
                    ? ProjectState.NewGmlResourceLabel(change.Path) : null);
            string[] resourceLabels = selectedArray
                .Select(ResourceLabel)
                .Where(label => !string.IsNullOrWhiteSpace(label))
                .Distinct(StringComparer.OrdinalIgnoreCase).ToArray();
            if (resourceLabels.Length == 0)
                return result.Values.OrderBy(x => x.Path, StringComparer.OrdinalIgnoreCase).ToArray();

            var wanted = new HashSet<string>(resourceLabels, StringComparer.OrdinalIgnoreCase);
            foreach (Change change in available ?? Enumerable.Empty<Change>())
            {
                string label = ResourceLabel(change);
                if (!string.IsNullOrWhiteSpace(label) && wanted.Contains(label))
                    result[change.Path] = change;
            }
            return result.Values.OrderBy(x => x.Path, StringComparer.OrdinalIgnoreCase).ToArray();
        }


        private async Task CommitNamedDraft()
        {
            if (busy || snapshot == null)
            {
                SetStatus("Choose a Git workspace first.");
                return;
            }
            Snapshot reviewed = snapshot;
            mutationBusy = true;
            try
            {
                SetBusy(true);
                await Task.Run(() =>
                {
                    if (Git(reviewed.Root, "rev-parse", "HEAD").Output.Trim() != reviewed.HeadRevision)
                        throw new InvalidOperationException("Mine changed since the last review. Refresh Collaboration first.");
                    CollaborationCommit.sync_drafts(reviewed.Root);
                    CollaborationDraftStore.PruneCleanTrackedMembers(reviewed.Root);
                });
                var drafts = CollaborationDraftStore.Read(snapshot.Root);
                if (drafts.Count == 0)
                {
                    SetStatus("Name a change group first.");
                    return;
                }

                var picker = new MewWindow
                {
                    Title = "Commit changes",
                    Owner = this,
                    WindowStartupLocation = WindowStartupLocation.CenterOwner,
                    Width = 570,
                    Height = 420
                };
                var panel = new DockPanel { Margin = new Thickness(12) };
                picker.Content = panel;
                var explanation = new TextBlock
                {
                    Text = "Choose one or more change groups.",
                    TextWrapping = TextWrapping.Wrap,
                    Margin = new Thickness(0, 0, 0, 12)
                };
                DockPanel.SetDock(explanation, Dock.Top);
                panel.Children.Add(explanation);
                var commitButton = new Button
                {
                    Content = "Commit selected",
                    Padding = new Thickness(12, 6, 12, 6),
                    Margin = new Thickness(0, 10, 0, 0),
                    HorizontalAlignment = HorizontalAlignment.Right
                };
                ThemeButton(commitButton);
                DockPanel.SetDock(commitButton, Dock.Bottom);
                panel.Children.Add(commitButton);
                var editButtons = new StackPanel
                {
                    Orientation = Orientation.Horizontal,
                    HorizontalAlignment = HorizontalAlignment.Right
                };
                var selectAllButton = new Button { Content = "Select all", Margin = new Thickness(4), Padding = new Thickness(8, 4, 8, 4) };
                var renameButton = new Button { Content = "Rename", Margin = new Thickness(4), Padding = new Thickness(8, 4, 8, 4) };
                var updateFilesButton = new Button
                {
                    Content = "Update group files",
                    Margin = new Thickness(4),
                    Padding = new Thickness(8, 4, 8, 4)
                };
                var deleteButton = new Button { Content = "Delete selected", Margin = new Thickness(4), Padding = new Thickness(8, 4, 8, 4) };
                ThemeButton(selectAllButton);
                ThemeButton(renameButton);
                ThemeButton(updateFilesButton);
                ThemeButton(deleteButton);
                editButtons.Children.Add(selectAllButton);
                editButtons.Children.Add(renameButton);
                editButtons.Children.Add(updateFilesButton);
                editButtons.Children.Add(deleteButton);
                DockPanel.SetDock(editButtons, Dock.Bottom);
                panel.Children.Add(editButtons);
                var groups = new ListBox
                {
                    ItemsSource = drafts,
                    DisplayMemberPath = "Title",
                    SelectionMode = SelectionMode.Multiple
                };
                ThemeListBox(groups);
                panel.Children.Add(groups);

                void RefreshGroups(string preferredId = null)
                {
                    var refreshed = CollaborationDraftStore.Read(snapshot.Root);
                    groups.ItemsSource = refreshed;
                    CollaborationDraftStore.Draft preferred = null;
                    if (!string.IsNullOrWhiteSpace(preferredId))
                        preferred = refreshed.FirstOrDefault(d => d.Id == preferredId);
                    if (preferred != null)
                        groups.SelectedItems.Add(preferred);
                    else if (groups.Items.Count > 0)
                        groups.SelectedIndex = 0;
                }

                void UpdatePickerButtons()
                {
                    int count = groups.SelectedItems.Count;
                    commitButton.IsEnabled = count > 0 &&
                        !groups.SelectedItems.Cast<CollaborationDraftStore.Draft>().Any(draft =>
                            (draft.Resources?.Any(IsHiddenMinePath) == true));
                    commitButton.ToolTip = commitButton.IsEnabled ? null : "Show hidden changes";
                    deleteButton.IsEnabled = count > 0;
                    renameButton.IsEnabled = count == 1;
                    updateFilesButton.IsEnabled = count == 1;
                }

                groups.SelectionChanged += (_, _) => UpdatePickerButtons();
                selectAllButton.Click += (_, _) => groups.SelectAll();
                renameButton.Click += (_, _) =>
                {
                    if (groups.SelectedItems.Count != 1 ||
                        groups.SelectedItems[0] is not CollaborationDraftStore.Draft draft)
                        return;
                    var edit = new MewWindow
                    {
                        Title = "Rename changes",
                        Owner = picker,
                        WindowStartupLocation = WindowStartupLocation.CenterOwner,
                        Width = 460,
                        Height = 300
                    };
                    var form = new StackPanel { Margin = new Thickness(12) };
                    edit.Content = form;
                    form.Children.Add(new TextBlock { Text = "Title" });
                    var titleBox = new TextBox { Text = draft.Title, Margin = new Thickness(0, 4, 0, 10) };
                    ThemeTextBox(titleBox);
                    form.Children.Add(titleBox);
                    form.Children.Add(new TextBlock { Text = "Category" });
                    var categoryBox = new ComboBox
                    {
                        ItemsSource = CollaborationDraftStore.Categories,
                        SelectedItem = draft.Category,
                        Margin = new Thickness(0, 4, 0, 10)
                    };
                    ThemeComboBox(categoryBox);
                    form.Children.Add(categoryBox);
                    form.Children.Add(new TextBlock { Text = "Description" });
                    var descriptionBox = new TextBox
                    {
                        Text = draft.Description,
                        AcceptsReturn = true,
                        Height = 55,
                        Margin = new Thickness(0, 4, 0, 10)
                    };
                    ThemeTextBox(descriptionBox);
                    form.Children.Add(descriptionBox);
                    var save = new Button
                    {
                        Content = "Save",
                        Padding = new Thickness(12, 4, 12, 4),
                        HorizontalAlignment = HorizontalAlignment.Right
                    };
                    ThemeButton(save);
                    form.Children.Add(save);
                    save.Click += (_, _) =>
                    {
                        try
                        {
                            CollaborationDraftStore.Rename(snapshot.Root, draft.Id, titleBox.Text,
                                descriptionBox.Text, (string)categoryBox.SelectedItem);
                            edit.DialogResult = true;
                        }
                        catch (Exception ex)
                        {
                            ShowCollaborationMessage(edit, "Rename failed", ex.Message);
                        }
                    };
                    if (ShowOwnedDialog(edit) == true)
                        RefreshGroups(draft.Id);
                };
                updateFilesButton.Click += (_, _) =>
                {
                    if (groups.SelectedItems.Count != 1 ||
                        groups.SelectedItems[0] is not CollaborationDraftStore.Draft draft)
                        return;
                    var ownedElsewhere = CollaborationDraftStore.Read(snapshot.Root)
                        .Where(other => other.Id != draft.Id)
                        .SelectMany(other => other.Resources ?? Array.Empty<string>())
                        .ToHashSet(StringComparer.OrdinalIgnoreCase);
                    var candidatePaths = snapshot.Mine.Where(change =>
                            change.Status != "Committed" && change.Status != "Incoming")
                        .Select(change => change.Path)
                        .Concat(draft.Resources).ToArray();
                    var cleanTracked = CollaborationCommit.FindCleanTrackedResources(
                        snapshot.Root, candidatePaths);
                    var options = candidatePaths
                        .Where(ProjectState.IsReviewablePath)
                        .Where(path => !cleanTracked.Contains(path))
                        .Where(path => !ownedElsewhere.Contains(path))
                        .Distinct(StringComparer.OrdinalIgnoreCase)
                        .OrderBy(path => path, StringComparer.OrdinalIgnoreCase)
                        .Select(path => new GroupResourceChoice
                        {
                            Path = path,
                            IsSelected = !IsHiddenMinePath(path) &&
                                draft.Resources.Contains(path, StringComparer.OrdinalIgnoreCase),
                            IsEnabled = !IsHiddenMinePath(path)
                        }).ToArray();
                    var editor = new MewWindow
                    {
                        Title = "Update group files",
                        Owner = picker,
                        WindowStartupLocation = WindowStartupLocation.CenterOwner,
                        Width = 720,
                        Height = 540,
                        MinWidth = 500,
                        MinHeight = 350
                    };
                    var layout = new DockPanel { Margin = new Thickness(12) };
                    editor.Content = layout;
                    var update = new Button
                    {
                        Content = "Update group",
                        Padding = new Thickness(12, 6, 12, 6),
                        Margin = new Thickness(0, 10, 0, 0),
                        HorizontalAlignment = HorizontalAlignment.Right
                    };
                    ThemeButton(update);
                    DockPanel.SetDock(update, Dock.Bottom);
                    layout.Children.Add(update);
                    var checkTemplate = new DataTemplate(typeof(GroupResourceChoice));
                    var checkbox = new FrameworkElementFactory(typeof(CheckBox));
                    checkbox.SetBinding(ToggleButton.IsCheckedProperty,
                        new Binding(nameof(GroupResourceChoice.IsSelected)) { Mode = BindingMode.TwoWay });
                    checkbox.SetBinding(ContentControl.ContentProperty,
                        new Binding(nameof(GroupResourceChoice.Path)));
                    checkbox.SetBinding(UIElement.IsEnabledProperty,
                        new Binding(nameof(GroupResourceChoice.IsEnabled)));
                    checkTemplate.VisualTree = checkbox;
                    var checklist = new ListBox
                    {
                        ItemsSource = options,
                        ItemTemplate = checkTemplate,
                        SelectionMode = SelectionMode.Single
                    };
                    VirtualizingPanel.SetIsVirtualizing(checklist, true);
                    VirtualizingPanel.SetVirtualizationMode(checklist, VirtualizationMode.Recycling);
                    ThemeListBox(checklist);
                    layout.Children.Add(checklist);
                    update.Click += (_, _) =>
                    {
                        try
                        {
                            var paths = options.Where(option => option.IsSelected)
                                .Select(option => option.Path).ToArray();
                            var pending = snapshot.Mine.Where(change =>
                                change.Status != "Committed" && change.Status != "Incoming" &&
                                ProjectState.IsReviewablePath(change.Path)).ToArray();
                            var selectedPaths = paths.ToHashSet(StringComparer.OrdinalIgnoreCase);
                            var selectedChanges = pending.Where(change => selectedPaths.Contains(change.Path)).ToArray();
                            var expanded = ExpandMineDraftSelection(selectedChanges, pending, snapshot.Root);
                            if (expanded.Any(change => IsHiddenMinePath(change.Path)))
                            {
                                SetStatus("Show hidden changes");
                                return;
                            }
                            var preview = CollaborationDraftStore.PreviewFileUpdate(snapshot.Root,
                                draft, paths.Concat(expanded.Select(change => change.Path)));
                            string question =
                                "Replace this group's files with the current selection?" +
                                "\n\nAdded: " + preview.Added.Length + " files" +
                                "\nRemoved: " + preview.Removed.Length + " files" +
                                "\nUpdated: " + preview.Updated.Length + " files";
                            if (!ShowCollaborationQuestion(editor, "Update group files",
                                question, "Update group"))
                                return;
                            CollaborationDraftStore.UpdateFiles(snapshot.Root, preview);
                            editor.DialogResult = true;
                        }
                        catch (Exception ex)
                        {
                            ShowCollaborationMessage(editor, "Could not save changes", ex.Message);
                        }
                    };
                    if (ShowOwnedDialog(editor) == true)
                        RefreshGroups(draft.Id);
                };
                deleteButton.Click += (_, _) =>
                {
                    var selectedDrafts = groups.SelectedItems.Cast<CollaborationDraftStore.Draft>().ToArray();
                    if (selectedDrafts.Length == 0)
                        return;
                    string message = selectedDrafts.Length == 1
                        ? "Delete the change group ‘" + selectedDrafts[0].Title + "’?"
                        : "Delete " + selectedDrafts.Length + " selected change groups?";
                    if (!ShowCollaborationQuestion(picker, "Delete change groups",
                        message + "\n\nThe files themselves will stay unchanged.", "Delete"))
                        return;
                    foreach (var draft in selectedDrafts)
                        CollaborationDraftStore.Delete(snapshot.Root, draft.Id);
                    RefreshGroups();
                };
                CollaborationDraftStore.Draft[] selected = null;
                commitButton.Click += (_, _) =>
                {
                    selected = groups.SelectedItems.Cast<CollaborationDraftStore.Draft>().ToArray();
                    if (selected.Length == 0 ||
                        selected.Any(draft => (draft.Resources?.Any(IsHiddenMinePath) == true)))
                        return;
                    picker.DialogResult = true;
                };

                RefreshGroups();
                UpdatePickerButtons();
                if (ShowOwnedDialog(picker) != true || selected == null || selected.Length == 0)
                    return;
                if (selected.Any(draft => (draft.Resources?.Any(IsHiddenMinePath) == true)))
                {
                    SetStatus("Show hidden changes");
                    return;
                }

                string[] selectedPaths = selected.SelectMany(draft => draft.Resources).Distinct(StringComparer.OrdinalIgnoreCase).ToArray();
                var identity = await Task.Run(() => CollaborationMineAudit.Capture(reviewed.Root, reviewed.Upstream, selectedPaths));
                if (identity.Head != reviewed.HeadRevision || identity.Upstream != (reviewed.UpstreamRevision ?? ""))
                    throw new InvalidOperationException("Mine changed since the last review. Refresh Collaboration first.");

                string summary = string.Join("\n", selected.Take(20).Select(d =>
                    d.Title + "  (" + d.Category + ": " + d.Resources.Length +
                    (d.Resources.Length == 1 ? " file)" : " files)")));
                if (!ShowCollaborationQuestion(this, "Commit changes",
                    "Commit " + selected.Length +
                    (selected.Length == 1 ? " change group?" : " change groups as separate Git commits?") +
                    "\n\n" + summary + (selected.Length > 20 ? "\n… and more" : ""), "Commit"))
                    return;

                string root = snapshot.Root;
                SetStatus(selected.Length == 1
                    ? "Committing " + selected[0].Title + "…"
                    : "Committing " + selected.Length + " change groups as separate commits…");
                IReadOnlyDictionary<int, string[]> functionRootPaths = null;
                if (snapshot.Mine.Any(change => change.Status != "Committed" &&
                    string.Equals(change.Path, RenameJournal.Path,
                        StringComparison.OrdinalIgnoreCase)))
                {
                    if (Application.Current?.MainWindow is not UndertaleModTool.MainWindow openMain ||
                        openMain.Data == null)
                        throw new InvalidOperationException("Function renaming is incomplete. Collaboration export was stopped.");
                    win_owner.check_owner(openMain, root, openMain.Data);
                    if (WinEditorSafety.has_pending_changes(openMain))
                        throw new InvalidOperationException("The Code Editor has uncompiled changes. Compile or discard them first.");
                    RenameTracking.VerifyReady(openMain.Data,
                        openMain.FilePath, root, recoverCompleted: false);
                    string absolute = Path.Combine(root, ".mmmt", "function-renames.json");
                    var prior = Git(root, "show", "HEAD:" + RenameJournal.Path);
                    functionRootPaths = FunctionRename.make_done_map(openMain.Data,
                        File.ReadAllText(absolute, Encoding.UTF8), prior.Exit == 0 ? prior.Output : null);
                }
                var renameData = selected.Any(draft => draft.Resources.Contains(RenameManifest.Path,
                    StringComparer.OrdinalIgnoreCase))
                    ? (Application.Current?.MainWindow as UndertaleModTool.MainWindow)?.Data : null;
                string renameWin = renameData == null ? null :
                    (Application.Current?.MainWindow as MainWindow)?.FilePath;
                bool repairSharedFolders = renameData != null &&
                    AssetCollections.can_sync_folders(renameWin, root);
                var result = await Task.Run(() =>
                {
                    if (CollaborationMineAudit.Capture(root, reviewed.Upstream, selectedPaths) != identity)
                        throw new InvalidOperationException("Mine changed since the last review. Refresh Collaboration first.");
                    return CollaborationCommit.CommitDrafts(root, selected, functionRootPaths);
                });
                if (repairSharedFolders)
                {
                    try
                    {
                        var manifest = Git(root, "show", result.Revision + ":" + RenameManifest.Path);
                        if (manifest.Exit == 0 && Git(root, "rev-parse", "HEAD").Output.Trim() == result.Revision)
                            AssetCollections.repair_folder_renames(renameData, renameWin, root, manifest.Output);
                    }
                    catch (Exception ex)
                    {
                        CollaborationExportLog.Write("Native folder resource assignment failed: " + ex);
                    }
                }
                ShowCollaborationMessage(this,
                    selected.Length == 1 ? "Commit created" : "Commits created",
                    (selected.Length == 1
                        ? "One commit created from the selected change group."
                        : selected.Length + " separate commits created from " + selected.Length + " change groups.") +
                    "\n\nLast commit: " + result.Revision + "\n\n" + result.ResourceCount +
                    (result.ResourceCount == 1 ? " file committed." : " files committed."));
            }
            catch (Exception ex)
            {
                SetStatus("Commit failed: " + ex.Message);
                ShowCollaborationMessage(this, "Commit failed", ex.Message);
            }
            finally
            {
                mutationBusy = false;
                SetBusy(false);
                if (!workspaceClosed)
                    await Reload();
            }
        }

    }
}
