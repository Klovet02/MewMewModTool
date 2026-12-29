using System;
using System.Collections.Generic;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Data;
using System.Windows.Input;
using System.Windows.Media;
using UndertaleModLib;
using UndertaleModLib.Models;
using UndertaleModTool.Collaboration;

namespace UndertaleModTool;

internal sealed partial class gm_dock_layout
{
    internal FrameworkElement make_main_obj_editor(UndertaleGameObject gameObject, UndertaleData data, Func<bool> IsCurrentObject, Action changed, Action Refresh, bool showRaw, Action<bool> setRaw, bool physicsExpanded, Action<bool> setPhysics)
    {
        main_object_navigation_current = IsCurrentObject;
        var outer = new StackPanel();
        void open_resource(object resource)
        {
            if (IsCurrentObject() && resource != null)
            {
                if (owner.SplitResourceEditor.IsAncestorOf(outer))
                    owner.open_asset_in_active_pane(resource, true);
                else
                    owner.ChangeSelection(resource, true);
            }
        }
        void attach_main_navigation(UIElement element, object resource, string toolTip)
        {
            if (element is FrameworkElement framework)
            {
                framework.Cursor = Cursors.Hand;
                framework.ToolTip = toolTip;
            }
            element.PreviewMouseLeftButtonDown += (_, e) =>
            {
                if (e.ClickCount < 2 || !IsCurrentObject()) return;
                open_resource(resource);
                e.Handled = true;
            };
        }

        var header = new Grid { Margin = new Thickness(0, 0, 0, 8) };
        header.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        header.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });

        void AssignSprite(UndertaleSprite sprite)
        {
            if (!IsCurrentObject() || (sprite != null && !data.Sprites.Contains(sprite)))
                return;
            gameObject.Sprite = sprite;
            changed();
            Refresh();
        }

        UndertaleSprite GetDroppedSprite(DragEventArgs e) =>
            IsCurrentObject() && e.AllowedEffects.HasFlag(DragDropEffects.Link) &&
            AssetCollections.get_dragged_resource(e.Data, out object resource) &&
            resource is UndertaleSprite sprite && data.Sprites.Contains(sprite)
                ? sprite : null;

        var bitmap = gameObject.Sprite != null ? sprite_preview.get_preview(gameObject.Sprite) : null;
        var previewBorder = new Border
        {
            Width = 104,
            Height = 104,
            AllowDrop = true,
            Margin = new Thickness(0, 0, 12, 0),
            HorizontalAlignment = HorizontalAlignment.Left,
            VerticalAlignment = VerticalAlignment.Top,
            BorderThickness = new Thickness(1),
            CornerRadius = new CornerRadius(2)
        };
        previewBorder.SetResourceReference(Border.BackgroundProperty, SystemColors.ControlBrushKey);
        previewBorder.SetResourceReference(Border.BorderBrushProperty, SystemColors.ActiveBorderBrushKey);
        if (gameObject.Sprite is UndertaleSprite previewSprite)
        {
            previewBorder.Cursor = Cursors.Hand;
            previewBorder.ToolTip = "Click to open sprite.";
            previewBorder.ToolTipOpening += (_, _) =>
            {
                string is_the_inspector_fucking_there = "";

                if (Settings.Instance.GameMakerDockLayout && Settings.Instance.gm_inspector)
                    is_the_inspector_fucking_there = "\nRight click to Inspect.";

                previewBorder.ToolTip = "Click to open sprite." + is_the_inspector_fucking_there;
            };
            previewBorder.MouseEnter += (_, _) =>
                previewBorder.SetResourceReference(Border.BorderBrushProperty, SystemColors.HighlightBrushKey);
            previewBorder.MouseLeave += (_, _) =>
                previewBorder.SetResourceReference(Border.BorderBrushProperty, SystemColors.ActiveBorderBrushKey);
            previewBorder.MouseLeftButtonUp += (_, e) =>
            {
                if (ReferenceEquals(gameObject.Sprite, previewSprite))
                {
                    open_resource(previewSprite);
                    e.Handled = true;
                }
            };
            previewBorder.MouseRightButtonUp += (_, e) =>
            {
                if (!IsCurrentObject() || !ReferenceEquals(gameObject.Sprite, previewSprite) ||
                    !Settings.Instance.GameMakerDockLayout || !Settings.Instance.gm_inspector)
                    return;

                owner.show_code_in_inspector(previewSprite, respect_middle_click_setting: false);
                e.Handled = true;
            };
        }
        if (bitmap != null)
        {
            var image = new Image
            {
                Source = bitmap,
                MaxWidth = 96,
                MaxHeight = 96,
                Stretch = Stretch.Uniform,
                HorizontalAlignment = HorizontalAlignment.Center,
                VerticalAlignment = VerticalAlignment.Center,
                SnapsToDevicePixels = true
            };
            RenderOptions.SetBitmapScalingMode(image, BitmapScalingMode.NearestNeighbor);
            previewBorder.Child = image;
        }
        previewBorder.DragOver += (_, e) =>
        {
            e.Effects = GetDroppedSprite(e) != null ? DragDropEffects.Link : DragDropEffects.None;
            e.Handled = true;
        };
        previewBorder.Drop += (_, e) =>
        {
            UndertaleSprite sprite = GetDroppedSprite(e);
            e.Effects = sprite != null ? DragDropEffects.Link : DragDropEffects.None;
            e.Handled = true;
            if (sprite != null)
                AssignSprite(sprite);
        };
        Grid.SetColumn(previewBorder, 0);
        header.Children.Add(previewBorder);

        var headerFields = new StackPanel { VerticalAlignment = VerticalAlignment.Top };

        var nameRow = reference_row("Name");
        var nameBox = new TextBoxDark { Text = gameObject.Name?.Content ?? "", MinWidth = 280, ToolTip = "Rename this game object." };
        void CommitName()
        {
            if (!IsCurrentObject()) return;
            string newName = (nameBox.Text ?? "").Trim();
            string oldName = gameObject.Name?.Content ?? "";
            if (newName.Length == 0)
            {
                nameBox.Text = oldName;
                return;
            }
            if (string.Equals(newName, oldName, StringComparison.Ordinal)) return;
            if (data.GameObjects.Any(obj => obj != null && !ReferenceEquals(obj, gameObject) && string.Equals(obj.Name?.Content, newName, StringComparison.Ordinal)))
            {
                MessageBoxExtensions.ShowMewMewDialog(owner, "A game object named '" + newName + "' already exists.", "Rename Game Object", MessageBoxButton.OK, MessageBoxImage.Warning);
                nameBox.Text = oldName;
                return;
            }
            if (!owner.rename_object(data, gameObject, newName))
            {
                nameBox.Text = gameObject.Name?.Content ?? oldName;
                return;
            }
            changed();
            Refresh();
        }
        nameBox.LostKeyboardFocus += (_, _) => CommitName();
        nameBox.KeyDown += (_, e) =>
        {
            if (e.Key == Key.Enter)
            {
                CommitName();
                Keyboard.ClearFocus();
                e.Handled = true;
            }
        };
        Grid.SetColumn(nameBox, 1);
        nameRow.Children.Add(nameBox);
        headerFields.Children.Add(nameRow);

        sprite_mask_fields(gameObject, data, headerFields, headerFields, IsCurrentObject, AssignSprite, () =>
        {
            changed();
            Refresh();
        }, false);

        var rawButton = object_button(showRaw ? "Hide normal editor" : "Show normal editor");
        rawButton.ToolTip = "Show the UTMT editor if you need it for some reason.";
        rawButton.Margin = new Thickness(80, 4, 0, 0);
        rawButton.Click += (_, _) =>
        {
            showRaw = !showRaw;
            rawButton.Content = showRaw ? "Hide normal editor" : "Show normal editor";
            setRaw(showRaw);
        };
        headerFields.Children.Add(rawButton);

        Grid.SetColumn(headerFields, 1);
        header.Children.Add(headerFields);
        outer.Children.Add(header);

        var properties = new Expander { Header = "Properties", IsExpanded = true, Margin = new Thickness(0, 2, 0, 4) };
        var propertyGrid = new Grid { Margin = new Thickness(8, 6, 8, 6) };
        propertyGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        propertyGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        propertyGrid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        propertyGrid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });

        var visible = object_checkbox("Visible", gameObject.Visible, value =>
        {
            if (!IsCurrentObject()) return;
            gameObject.Visible = value;
            changed();
        });
        var solid = object_checkbox("Solid", gameObject.Solid, value =>
        {
            if (!IsCurrentObject()) return;
            gameObject.Solid = value;
            changed();
        });
        var persistent = object_checkbox("Persistent", gameObject.Persistent, value =>
        {
            if (!IsCurrentObject()) return;
            gameObject.Persistent = value;
            changed();
        });
        var physics = object_checkbox("Uses Physics", gameObject.UsesPhysics, value =>
        {
            if (!IsCurrentObject()) return;
            gameObject.UsesPhysics = value;
            changed();
        });
        Grid.SetRow(visible, 0);
        Grid.SetColumn(visible, 0);
        propertyGrid.Children.Add(visible);
        Grid.SetRow(solid, 0);
        Grid.SetColumn(solid, 1);
        propertyGrid.Children.Add(solid);
        Grid.SetRow(persistent, 1);
        Grid.SetColumn(persistent, 0);
        propertyGrid.Children.Add(persistent);
        Grid.SetRow(physics, 1);
        Grid.SetColumn(physics, 1);
        propertyGrid.Children.Add(physics);
        properties.Content = propertyGrid;
        outer.Children.Add(properties);

        var events = new Expander { Header = "Events", IsExpanded = true, Margin = new Thickness(0, 2, 0, 4) };
        var eventStack = new StackPanel { Margin = new Thickness(8, 5, 8, 6) };
        var addEventButton = CreateObjectAddEventButton(gameObject, data,
            IsCurrentObject,
            () =>
            {
                changed();
                Refresh();
            });
        addEventButton.Width = 150;
        eventStack.Children.Add(addEventButton);

        var exitAllButton = object_button("Exit all events");
        exitAllButton.ToolTip = "Replace every event attached to this object with exit;";
        exitAllButton.Margin = new Thickness(0, 0, 0, 5);
        exitAllButton.Width = 150;
        exitAllButton.IsEnabled = data.Code != null && !data.IsYYC() && ObjectEventExitAll.CountEvents(gameObject) > 0;
        exitAllButton.Click += async (_, _) =>
        {
            var main = owner;
            if (!IsCurrentObject() || !ReferenceEquals(main.Data, data))
                return;
            int count = ObjectEventExitAll.CountEvents(gameObject);
            if (count == 0)
                return;
            string objectName = gameObject.Name?.Content ?? "(unnamed)";
            if (MessageBoxExtensions.ShowMewMewDialog(main,
                "Replace the code in all " + count + " events of " + objectName +
                " with exit;?",
                "Replace event code", MessageBoxButton.OKCancel,
                MessageBoxImage.Warning, okText: "Replace") != MessageBoxResult.OK)
                return;

            exitAllButton.IsEnabled = false;
            try
            {
                await ObjectEventExitAll.ApplyAsync(
                    main, gameObject);
                UndertaleGameObject updated = main.Data?.GameObjects.ByName(objectName);
                if (updated != null)
                    main.ChangeSelection(updated, true);
            }
            catch (Exception ex)
            {
                MessageBoxExtensions.ShowMewMewDialog(main, ex.Message, "Replace event code", MessageBoxButton.OK, MessageBoxImage.Error);
            }
            finally
            {
                exitAllButton.IsEnabled = true;
            }
        };
        eventStack.Children.Add(exitAllButton);

        int eventCount = 0;
        if (gameObject.Events != null)
        {
            for (int i = 0; i < gameObject.Events.Count; i++)
            {
                var list = gameObject.Events[i];
                if (list == null || list.Count == 0)
                    continue;
                foreach (var evt in list)
                {
                    if (evt == null)
                        continue;
                    string label = event_label(i, evt, data);
                    UndertaleCode code = null;
                    if (evt.Actions != null)
                        code = evt.Actions.Select(action => action?.CodeId).FirstOrDefault(value => value != null);

                    var eventRow = new Grid { Margin = new Thickness(0, 1, 0, 1) };
                    eventRow.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
                    eventRow.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

                    var eventButton = CreateInspectorEventRowBorder();
                    eventButton.HorizontalAlignment = HorizontalAlignment.Stretch;
                    eventButton.Padding = new Thickness(3, 2, 3, 2);
                    if (code != null)
                    {
                        var content = new Grid();
                        content.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(150) });
                        content.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });

                        UndertaleCode codeToOpen = code;
                        var eventNameLink = CreateInspectorEventNameLink(label, i);
                        eventNameLink.HorizontalAlignment = HorizontalAlignment.Stretch;
                        eventNameLink.Margin = new Thickness(0, 0, 5, 0);
                        eventNameLink.MouseLeftButtonUp += (_, _) => open_resource(codeToOpen);
                        content.Children.Add(eventNameLink);

                        UndertaleGameObject.EventAction primaryAction = evt.Actions?.FirstOrDefault(action => action != null);
                        FrameworkElement codeReference = primaryAction != null
                            ? create_main_event_reference(primaryAction, gameObject, IsCurrentObject, changed, Refresh)
                            : null;
                        if (codeReference != null)
                        {
                            Grid.SetColumn(codeReference, 1);
                            content.Children.Add(codeReference);
                        }
                        else
                        {
                            var codeText = new TextBlock
                            {
                                Opacity = 0.72,
                                Margin = new Thickness(8, 0, 0, 0),
                                VerticalAlignment = VerticalAlignment.Center
                            };
                            codeText.SetBinding(TextBlock.TextProperty,
                                GmlDisplayNameConverter.GmlNameBinding(new Binding("Name.Content") { Source = code }));
                            Grid.SetColumn(codeText, 1);
                            content.Children.Add(codeText);
                        }
                        eventButton.Child = content;
                    }
                    else
                    {
                        var content = event_label_content(label, i);
                        content.Opacity = 0.65;
                        content.Margin = new Thickness(3, 1, 3, 1);
                        eventButton.Child = content;
                    }
                    eventRow.Children.Add(eventButton);

                    var removeEventButton = object_button("×");
                    removeEventButton.MinWidth = 28;
                    removeEventButton.Padding = new Thickness(6, 3, 6, 3);
                    removeEventButton.Margin = new Thickness(4, 0, 0, 0);
                    removeEventButton.ToolTip = "Remove " + label + " from this object";
                    int eventTypeIndexToRemove = i;
                    UndertaleGameObject.Event eventToRemove = evt;
                    removeEventButton.Click += async (_, _) =>
                    {
                        if (!IsCurrentObject() || await owner.SaveCodeChanges() == MainWindow.SaveResult.Error || !IsCurrentObject()) return;
                        try
                        {
                            if (gameObject.Events != null &&
                                eventTypeIndexToRemove >= 0 &&
                                eventTypeIndexToRemove < gameObject.Events.Count)
                            {
                                var ownerList = gameObject.Events[eventTypeIndexToRemove];
                                ownerList?.Remove(eventToRemove);
                            }

                            UndertaleCodeEditor.FillObjectDicts();
                            changed();
                            Refresh();
                        }
                        catch (Exception ex)
                        {
                            MessageBoxExtensions.ShowMewMewDialog(owner, ex.GetType().Name + ": " + ex.Message, "Remove Event Failed", MessageBoxButton.OK, MessageBoxImage.Error);
                        }
                    };
                    Grid.SetColumn(removeEventButton, 1);
                    eventRow.Children.Add(removeEventButton);

                    eventStack.Children.Add(eventRow);
                    eventCount++;
                }
            }
        }
        if (eventCount == 0)
            eventStack.Children.Add(new TextBlock { Text = "(No events)", FontStyle = FontStyles.Italic, Margin = new Thickness(0, 3, 0, 0) });
        events.Header = eventCount + " Events";

        events.Content = eventStack;
        outer.Children.Add(events);

        var relationshipsExpander = new Expander { Header = "Relationships", IsExpanded = false, Margin = new Thickness(0, 2, 0, 4) };

        var relationshipStack = new StackPanel { Margin = new Thickness(8, 6, 8, 6) };

        relationshipStack.Children.Add(parent_field(gameObject, data, IsCurrentObject, () =>
        {
            changed();
            Refresh();
        }, false));

        var ancestors = GetGameObjectAncestors(gameObject);
        if (ancestors.Count > 1)
        {
            relationshipStack.Children.Add(new TextBlock
            {
                Text = "Ancestor chain",
                FontWeight = FontWeights.SemiBold,
                Margin = new Thickness(0, 8, 0, 3)
            });
            for (int ancestorIndex = 1; ancestorIndex < ancestors.Count; ancestorIndex++)
            {
                UndertaleGameObject ancestorToOpen = ancestors[ancestorIndex];
                var ancestorRow = new Grid { Margin = new Thickness(0, 1, 0, 1) };
                ancestorRow.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(92) });
                ancestorRow.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
                ancestorRow.Children.Add(new TextBlock
                {
                    Text = ancestorIndex == 1 ? "Grandparent:" : "Ancestor " + (ancestorIndex + 1) + ":",
                    VerticalAlignment = VerticalAlignment.Center,
                    Opacity = 0.72
                });
                var ancestorButton = object_button(ancestorToOpen.Name?.Content ?? "(unnamed object)");
                ancestorButton.MinWidth = 180;
                attach_main_navigation(ancestorButton, ancestorToOpen, "Double-click to open this ancestor object.");
                Grid.SetColumn(ancestorButton, 1);
                ancestorRow.Children.Add(ancestorButton);
                relationshipStack.Children.Add(ancestorRow);
            }
        }

        relationshipStack.Children.Add(new TextBlock
        {
            Text = "Assets",
            FontWeight = FontWeights.SemiBold,
            Margin = new Thickness(0, 9, 0, 3)
        });

        var relationshipSpriteRow = reference_row("Sprite");
        if (gameObject.Sprite != null)
        {
            UndertaleSprite spriteToOpen = gameObject.Sprite;
            var spriteLink = object_button(spriteToOpen.Name?.Content ?? "(unnamed sprite)");
            spriteLink.MinWidth = 180;
            attach_main_navigation(spriteLink, spriteToOpen, "Double-click to open the sprite assigned to this object.");
            Grid.SetColumn(spriteLink, 1);
            relationshipSpriteRow.Children.Add(spriteLink);
        }
        else
        {
            var noSprite = new TextBlock { Text = "(none)", FontStyle = FontStyles.Italic, VerticalAlignment = VerticalAlignment.Center, Opacity = 0.72 };
            Grid.SetColumn(noSprite, 1);
            relationshipSpriteRow.Children.Add(noSprite);
        }
        relationshipStack.Children.Add(relationshipSpriteRow);

        var relationshipMaskRow = reference_row("Mask");
        UndertaleSprite effectiveMask = gameObject.TextureMaskId ?? gameObject.Sprite;
        if (effectiveMask != null)
        {
            UndertaleSprite maskToOpen = effectiveMask;
            string maskText = gameObject.TextureMaskId != null
                ? (maskToOpen.Name?.Content ?? "(unnamed sprite)")
                : "Same as Sprite - " + (maskToOpen.Name?.Content ?? "(unnamed sprite)");
            var maskLink = object_button(maskText);
            maskLink.MinWidth = 180;
            attach_main_navigation(maskLink, maskToOpen, gameObject.TextureMaskId != null
                ? "Double-click to open the collision-mask sprite assigned to this object."
                : "This object uses its assigned sprite as the collision mask. Double-click to open that sprite.");
            Grid.SetColumn(maskLink, 1);
            relationshipMaskRow.Children.Add(maskLink);
        }
        else
        {
            var noMask = new TextBlock { Text = "(none)", FontStyle = FontStyles.Italic, VerticalAlignment = VerticalAlignment.Center, Opacity = 0.72 };
            Grid.SetColumn(noMask, 1);
            relationshipMaskRow.Children.Add(noMask);
        }
        relationshipStack.Children.Add(relationshipMaskRow);

        var directChildren = data != null
            ? gameObject.FindChildren(data).Where(child => child != null).ToList()
            : new List<UndertaleGameObject>();
        var descendants = data != null
            ? UndertaleObjectReference.get_descendants(gameObject, data).ToList()
            : new List<UndertaleGameObject>();
        descendants.Sort((left, right) =>
        {
            int leftDistance = GetGameObjectInheritanceDistance(gameObject, left);
            int rightDistance = GetGameObjectInheritanceDistance(gameObject, right);
            int byDistance = leftDistance.CompareTo(rightDistance);
            if (byDistance != 0)
                return byDistance;
            return StringComparer.OrdinalIgnoreCase.Compare(left?.Name?.Content ?? "", right?.Name?.Content ?? "");
        });

        var inheritorsHeader = new DockPanel { LastChildFill = true, Margin = new Thickness(0, 9, 0, 3) };
        var changeChildren = object_button("Change...");
        changeChildren.IsEnabled = data != null;
        DockPanel.SetDock(changeChildren, Dock.Right);
        inheritorsHeader.Children.Add(changeChildren);
        inheritorsHeader.Children.Add(new TextBlock
        {
            Text = "Inheritors (" + directChildren.Count + " direct, " + descendants.Count + " total)",
            FontWeight = FontWeights.SemiBold,
            VerticalAlignment = VerticalAlignment.Center
        });
        relationshipStack.Children.Add(inheritorsHeader);
        changeChildren.Click += (_, _) =>
        {
            if (!IsCurrentObject() || data == null || !data.GameObjects.Contains(gameObject))
                return;

            var blocked = new HashSet<UndertaleGameObject>(GetGameObjectAncestors(gameObject));
            blocked.Add(gameObject);
            var choices = data.GameObjects.Where(obj => obj != null && !blocked.Contains(obj)).ToList();
            var initial = gameObject.FindChildren(data).Where(child => child != null).ToList();
            if (!ResourcePicker.show(Window.GetWindow(changeChildren), "Select Child Objects", choices, initial, false, out object selected, multiple: true) ||
                !IsCurrentObject() || !ReferenceEquals(owner.Data, data) || !data.GameObjects.Contains(gameObject) ||
                selected is not object[] picked)
                return;

            blocked = new HashSet<UndertaleGameObject>(GetGameObjectAncestors(gameObject));
            blocked.Add(gameObject);
            if (picked.Any(item => item is not UndertaleGameObject child || blocked.Contains(child) || !data.GameObjects.Contains(child)))
                return;

            var desired = new HashSet<UndertaleGameObject>(picked.Cast<UndertaleGameObject>());
            var current = gameObject.FindChildren(data).Where(child => child != null).ToList();
            if (!new HashSet<UndertaleGameObject>(initial).SetEquals(current))
                return;

            bool modified = false;
            foreach (var child in current)
            {
                if (desired.Contains(child))
                    continue;
                child.ParentId = null;
                owner.Project?.MarkAssetForExport(child);
                modified = true;
            }
            foreach (var child in desired)
            {
                if (ReferenceEquals(child.ParentId, gameObject))
                    continue;
                child.ParentId = gameObject;
                owner.Project?.MarkAssetForExport(child);
                modified = true;
            }
            if (modified)
            {
                changed();
                Refresh();
            }
        };
        if (descendants.Count == 0)
        {
            relationshipStack.Children.Add(new TextBlock { Text = "(No children)", FontStyle = FontStyles.Italic, Opacity = 0.72 });
        }
        else
        {
            foreach (UndertaleGameObject descendant in descendants)
            {
                int distance = GetGameObjectInheritanceDistance(gameObject, descendant);
                var descendantRow = new Grid { Margin = new Thickness(0, 1, 0, 1) };
                descendantRow.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
                descendantRow.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
                UndertaleGameObject descendantToOpen = descendant;
                var descendantButton = object_button(descendantToOpen.Name?.Content ?? "(unnamed object)");
                descendantButton.MinWidth = 180;
                attach_main_navigation(descendantButton, descendantToOpen, "Double-click to open this inheriting object.");
                descendantRow.Children.Add(descendantButton);
                string relationshipText = distance <= 1
                    ? "Direct child"
                    : "Depth " + distance + " via " + (descendant.ParentId?.Name?.Content ?? "parent");
                var relationshipTextBlock = new TextBlock
                {
                    Text = relationshipText,
                    Margin = new Thickness(8, 0, 0, 0),
                    VerticalAlignment = VerticalAlignment.Center,
                    Opacity = 0.65
                };
                Grid.SetColumn(relationshipTextBlock, 1);
                descendantRow.Children.Add(relationshipTextBlock);
                relationshipStack.Children.Add(descendantRow);
            }
        }

        var localRelationshipEvents = GetGameObjectLocalEventSlots(gameObject);
        var nearestAncestorEvents = new Dictionary<string, GameObjectEventRelationshipSlot>(StringComparer.Ordinal);
        foreach (UndertaleGameObject ancestor in ancestors)
        {
            foreach (GameObjectEventRelationshipSlot ancestorSlot in GetGameObjectLocalEventSlots(ancestor))
            {
                string key = get_event_key(ancestorSlot.EventTypeIndex, ancestorSlot.EventSubtype);
                if (!nearestAncestorEvents.ContainsKey(key))
                    nearestAncestorEvents[key] = ancestorSlot;
            }
        }

        var localEventKeys = new HashSet<string>(StringComparer.Ordinal);
        int overrideCount = 0;
        foreach (GameObjectEventRelationshipSlot localSlot in localRelationshipEvents)
        {
            string key = get_event_key(localSlot.EventTypeIndex, localSlot.EventSubtype);
            localEventKeys.Add(key);
            if (nearestAncestorEvents.ContainsKey(key))
                overrideCount++;
        }
        var inheritedRelationshipEvents = nearestAncestorEvents
            .Where(pair => !localEventKeys.Contains(pair.Key))
            .Select(pair => pair.Value)
            .OrderBy(slot => slot.EventTypeIndex)
            .ThenBy(slot => slot.EventSubtype)
            .ToList();

        relationshipStack.Children.Add(new TextBlock
        {
            Text = "Effective events (" + localRelationshipEvents.Count + " local, " + inheritedRelationshipEvents.Count + " inherited, " + overrideCount + " overriding)",
            FontWeight = FontWeights.SemiBold,
            Margin = new Thickness(0, 9, 0, 3)
        });

        if (localRelationshipEvents.Count == 0 && inheritedRelationshipEvents.Count == 0)
        {
            relationshipStack.Children.Add(new TextBlock { Text = "(No events)", FontStyle = FontStyles.Italic, Opacity = 0.72 });
        }
        else
        {
            foreach (GameObjectEventRelationshipSlot localSlot in localRelationshipEvents.OrderBy(slot => slot.EventTypeIndex).ThenBy(slot => slot.EventSubtype))
            {
                string key = get_event_key(localSlot.EventTypeIndex, localSlot.EventSubtype);
                nearestAncestorEvents.TryGetValue(key, out GameObjectEventRelationshipSlot overriddenSlot);
                string status = overriddenSlot != null
                    ? "Overrides " + (overriddenSlot.Owner?.Name?.Content ?? "ancestor")
                    : "Local";
                relationshipStack.Children.Add(make_event_row(localSlot, status, data));
            }
            foreach (GameObjectEventRelationshipSlot inheritedSlot in inheritedRelationshipEvents)
            {
                string status = "Inherited from " + (inheritedSlot.Owner?.Name?.Content ?? "ancestor");
                relationshipStack.Children.Add(make_event_row(inheritedSlot, status, data));
            }
        }

        relationshipsExpander.Content = relationshipStack;
        outer.Children.Add(relationshipsExpander);

        var physicsExpander = new Expander { Header = "Physics", IsExpanded = physicsExpanded, Margin = new Thickness(0, 2, 0, 4) };

        physicsExpander.Expanded += (_, _) => setPhysics(true);
        physicsExpander.Collapsed += (_, _) => setPhysics(false);
        var physicsContent = physics_fields(gameObject, IsCurrentObject, () =>
        {
            changed();
        }, false);

        physicsExpander.Content = physicsContent;
        outer.Children.Add(physicsExpander);

        foreach (var (section, key) in new[]
        {
            (events, "ObjectViewerEvents"),
            (relationshipsExpander, "ObjectViewerParent"),
            (physicsExpander, "ObjectViewerPhysics")
        })
        {
            var image = asset_browser_ui.GetGameMakerUiIcon(key);
            if (image == null)
                continue;

            var mask = new ImageBrush(image) { Stretch = Stretch.Uniform };
            mask.Freeze();
            var panel = new FrameworkElementFactory(typeof(StackPanel));
            panel.SetValue(StackPanel.OrientationProperty, Orientation.Horizontal);
            var label = new FrameworkElementFactory(typeof(TextBlock));
            label.SetBinding(TextBlock.TextProperty, new Binding());
            label.SetValue(FrameworkElement.VerticalAlignmentProperty, VerticalAlignment.Center);
            panel.AppendChild(label);
            var icon = new FrameworkElementFactory(typeof(System.Windows.Shapes.Rectangle));
            icon.SetValue(FrameworkElement.WidthProperty, 18.0);
            icon.SetValue(FrameworkElement.HeightProperty, 18.0);
            icon.SetValue(FrameworkElement.VerticalAlignmentProperty, VerticalAlignment.Center);
            icon.SetValue(FrameworkElement.MarginProperty, new Thickness(9, 0, 0, 0));
            icon.SetResourceReference(System.Windows.Shapes.Shape.FillProperty, SystemColors.ControlTextBrushKey);
            icon.SetValue(UIElement.OpacityMaskProperty, mask);
            panel.AppendChild(icon);
            section.HeaderTemplate = new DataTemplate { VisualTree = panel };
        }

        return outer;
    }

    private static List<UndertaleGameObject> GetGameObjectAncestors(UndertaleGameObject gameObject)
    {
        var result = new List<UndertaleGameObject>();
        var seen = new HashSet<UndertaleGameObject>();
        UndertaleGameObject current = gameObject?.ParentId;
        while (current != null && seen.Add(current) && result.Count < 1024)
        {
            result.Add(current);
            current = current.ParentId;
        }
        return result;
    }

    private static int GetGameObjectInheritanceDistance(UndertaleGameObject ancestor, UndertaleGameObject descendant)
    {
        if (ancestor == null || descendant == null)
            return int.MaxValue;
        int distance = 0;
        var seen = new HashSet<UndertaleGameObject>();
        UndertaleGameObject current = descendant;
        while (current != null && seen.Add(current) && distance < 1024)
        {
            if (ReferenceEquals(current, ancestor))
                return distance;
            current = current.ParentId;
            distance++;
        }
        return int.MaxValue;
    }

    private FrameworkElement make_event_row(GameObjectEventRelationshipSlot slot, string status, UndertaleData data)
    {
        string label = slot?.Event != null
            ? event_label(slot.EventTypeIndex, slot.Event, data)
            : "Event";
        var border = CreateInspectorEventRowBorder();
        border.HorizontalAlignment = HorizontalAlignment.Stretch;
        border.Padding = new Thickness(6, 3, 6, 3);
        border.Margin = new Thickness(0, 1, 0, 1);

        var content = new Grid();
        content.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        content.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        content.Children.Add(event_label_content(label, slot?.EventTypeIndex ?? -1));
        var statusText = new TextBlock
        {
            Text = status,
            Margin = new Thickness(10, 0, 0, 0),
            VerticalAlignment = VerticalAlignment.Center,
            Opacity = 0.68
        };
        Grid.SetColumn(statusText, 1);
        content.Children.Add(statusText);
        border.Child = content;

        UndertaleCode codeToOpen = slot?.Code;
        UndertaleGameObject ownerToOpen = slot?.Owner;
        border.ToolTip = codeToOpen != null
            ? "Open the event implementation supplied by " + (ownerToOpen?.Name?.Content ?? "this object") + "."
            : "Open the object that supplies this event.";
        border.MouseLeftButtonUp += (_, _) =>
        {
            if (!ReferenceEquals(owner.Data, data)) return;
            object resource = (object)codeToOpen ?? ownerToOpen;
            if (resource != null)
            {
                if (owner.SplitResourceEditor.IsAncestorOf(border))
                    owner.open_asset_in_active_pane(resource, true);
                else
                    owner.ChangeSelection(resource, true);
            }
        };
        return border;
    }

    private static string get_event_key(int eventTypeIndex, uint subtype)
        => eventTypeIndex + ":" + subtype;





    private static Border CreateInspectorEventRowBorder()
    {
        var result = new Border { BorderThickness = new Thickness(1), SnapsToDevicePixels = true };
        result.SetResourceReference(System.Windows.Documents.TextElement.ForegroundProperty, SystemColors.ControlTextBrushKey);
        result.SetResourceReference(Border.BackgroundProperty, SystemColors.ControlBrushKey);
        result.SetResourceReference(Border.BorderBrushProperty, SystemColors.ActiveBorderBrushKey);
        return result;
    }

    private FrameworkElement create_main_event_reference(UndertaleGameObject.EventAction action, UndertaleGameObject gameObject, Func<bool> current, Action changed, Action refresh)
    {
        var reference = new UndertaleObjectReference
        {
            ObjectType = typeof(UndertaleCode), CanRemove = false,
            Margin = new Thickness(6, 0, 0, 0), HorizontalAlignment = HorizontalAlignment.Stretch,
            ToolTip = "Drag a Code asset here to reassign the event."
        };
        reference.DetailsButton.Visibility = Visibility.Collapsed;
        reference.RemoveButton.Visibility = Visibility.Collapsed;
        reference.SetBinding(UndertaleObjectReference.ObjectReferenceProperty, new Binding("CodeId")
        { Source = action, Mode = BindingMode.TwoWay, UpdateSourceTrigger = UpdateSourceTrigger.PropertyChanged });
        reference.ObjectReferenceChanged += (_, _) => { if (current()) { changed(); refresh(); } };
        return reference;
    }
}
