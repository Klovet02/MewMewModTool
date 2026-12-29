using System;
using System.Linq;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Threading;
using UndertaleModLib;
using UndertaleModLib.Models;
using DefinitionEvent = UndertaleModTool.RoomDefinitionEvents.DefinitionEvent;

namespace UndertaleModTool;

public partial class UndertaleRoomEditor
{
    private Window definitionWindow;
    private Func<Task<bool>> closeDefinitionWindow;
    private bool openingDefinitionWindow;

    internal async void show_object_definition(UndertaleRoom.GameObject instance)
    {
        if (openingDefinitionWindow || !IsLoaded || !IsVisible || DataContext is not UndertaleRoom room ||
            Window.GetWindow(this) is not MainWindow owner || owner.Data is not UndertaleData data ||
            data.Code == null || data.IsYYC() || instance?.ObjectDefinition is not UndertaleGameObject definition)
            return;
        bool current() => ReferenceEquals(owner.Data, data) && ReferenceEquals(DataContext, room) &&
            IsLoaded && IsVisible && (ReferenceEquals(owner.Selected, room) || ReferenceEquals(owner.SplitResourceEditor.Content, room)) && data.Rooms.Contains(room) && room.GameObjects.Contains(instance) &&
            ReferenceEquals(instance.ObjectDefinition, definition) && data.GameObjects.Contains(definition);
        if (!current())
            return;
        openingDefinitionWindow = true;
        try
        {
            if (definitionWindow != null && (closeDefinitionWindow == null || !await closeDefinitionWindow()))
                return;
            if (definitionWindow != null || !current() || owner.IsSaving ||
                await owner.SaveCodeChanges() == MainWindow.SaveResult.Error || !current())
                return;

            var window = new MewWindow
            {
                Title = "Object Definition - " + (definition.Name?.Content ?? "(unnamed)"),
                Owner = owner,
                Width = 735,
                Height = 500,
                MinWidth = 420,
                MinHeight = 300,
                ShowInTaskbar = false,
                WindowStartupLocation = WindowStartupLocation.CenterOwner,
                ResizeMode = ResizeMode.CanResize
            };
            var layout = new Grid { Margin = new Thickness(8) };
            layout.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(195), MinWidth = 125 });
            layout.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(4) });
            layout.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star), MinWidth = 190 });
            var eventNavigator = new Grid();
            eventNavigator.RowDefinitions.Add(new RowDefinition());
            eventNavigator.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
            eventNavigator.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
            var eventList = new ListBox { Margin = new Thickness(0, 0, 3, 0) };
            eventList.SetResourceReference(Control.BackgroundProperty, SystemColors.WindowBrushKey);
            eventList.SetResourceReference(Control.ForegroundProperty, SystemColors.ControlTextBrushKey);
            eventList.PreviewMouseLeftButtonDown += (_, e) =>
            {
                var source = e.OriginalSource as DependencyObject;
                if (source != null && ItemsControl.ContainerFromElement(eventList, source) is ListBoxItem)
                    return;
                if (Keyboard.FocusedElement is DependencyObject focused && is_descendant_of(focused, eventList))
                    return;
                Keyboard.Focus(eventList);
            };
            eventNavigator.Children.Add(eventList);
            var createInstanceCode = new ButtonDark
            {
                Content = "Create instance code",
                Margin = new Thickness(1, 5, 5, 1),
                Padding = new Thickness(5, 3, 5, 3),
                Visibility = Visibility.Collapsed
            };
            var createObjectEvent = new ButtonDark
            {
                Content = "Create new...",
                Margin = new Thickness(1, 5, 5, 1),
                Padding = new Thickness(5, 3, 5, 3),
                ToolTip = "Add an event to this object"
            };
            Grid.SetRow(createInstanceCode, 1);
            Grid.SetRow(createObjectEvent, 2);
            eventNavigator.Children.Add(createInstanceCode);
            eventNavigator.Children.Add(createObjectEvent);
            layout.Children.Add(eventNavigator);
            var splitter = new GridSplitter
            {
                Width = 4,
                HorizontalAlignment = HorizontalAlignment.Stretch,
                VerticalAlignment = VerticalAlignment.Stretch,
                ResizeDirection = GridResizeDirection.Columns,
                ResizeBehavior = GridResizeBehavior.PreviousAndNext,
                ShowsPreview = true
            };
            splitter.SetResourceReference(Control.BackgroundProperty, SystemColors.ControlDarkBrushKey);
            Grid.SetColumn(splitter, 1);
            layout.Children.Add(splitter);
            var codeHost = new ContentControl
            {
                HorizontalContentAlignment = HorizontalAlignment.Stretch,
                VerticalContentAlignment = VerticalAlignment.Stretch
            };
            Grid.SetColumn(codeHost, 2);
            layout.Children.Add(codeHost);
            var prompt = new TextBlock { Text = "Select an event to inspect its GML.", TextWrapping = TextWrapping.Wrap, Margin = new Thickness(12) };
            prompt.SetResourceReference(TextBlock.ForegroundProperty, SystemColors.ControlTextBrushKey);
            codeHost.Content = prompt;
            window.Content = layout;
            bool switchingEvent = false, closing = false, closeApproved = false, closed = false;
            ListBoxItem displayedEvent = null;
            Task<bool> pendingFlush = Task.FromResult(true), pendingClose = Task.FromResult(false);

            bool is_current() => !closed && ReferenceEquals(definitionWindow, window) && current();
            DefinitionEvent selected_event() => (eventList.SelectedItem as ListBoxItem)?.Tag as DefinitionEvent;
            void update_create_instance_code_button()
            {
                var selected = selected_event();
                bool available = selected != null && selected.Code == null &&
                    (selected.InstanceCreationCode || selected.InstancePreCreateCode);
                createInstanceCode.Visibility = available ? Visibility.Visible : Visibility.Collapsed;
                if (available)
                    createInstanceCode.Content = selected.InstancePreCreateCode ? "+ Create Instance PreCreate Code" : "+ Create Instance Creation Code";
            }
            void update_event_rows()
            {
                eventList.Items.Clear();
                foreach (var row in RoomDefinitionEvents.make_def_event_rows(definition, instance, data, gm_dock_layout.event_label))
                    eventList.Items.Add(new ListBoxItem { Tag = row, Content = gm_dock_layout.event_label_content(row.Label, row.EventTypeIndex) });
            }
            void show_event(ListBoxItem item)
            {
                var row = item?.Tag as DefinitionEvent;
                if (row?.Code is UndertaleCode code && data.Code.Contains(code))
                {
                    var native = new UndertaleCodeEditor { room_mini = true };
                    codeHost.Content = native;
                    native.DataContext = code;
                }
                else
                {
                    prompt.Text = row == null ? "Select an event to inspect its code." : "This event has no associated code entry.";
                    codeHost.Content = prompt;
                }
                displayedEvent = item;
                eventList.SelectedItem = item;
                update_create_instance_code_button();
            }
            async Task<bool> save_native_changes_async()
            {
                if (codeHost.Content is not UndertaleCodeEditor native)
                    return true;
                var code = native.DataContext as UndertaleCode;
                if (code == null || !ReferenceEquals(owner.Data, data))
                    return !native.DecompiledChanged && !native.DisassemblyChanged && !native.has_pending_work;
                var compiling = native.pending_compile;
                bool wasCompiling = !compiling.IsCompleted;
                await native.pending_decompile;
                if (wasCompiling && !await compiling)
                    return false;
                if (!ReferenceEquals(owner.Data, data) || !ReferenceEquals(native.DataContext, code) ||
                    await owner.SaveCodeChanges() == MainWindow.SaveResult.Error)
                    return false;
                await native.pending_decompile;
                return ReferenceEquals(owner.Data, data) && ReferenceEquals(native.DataContext, code) &&
                    !native.DecompiledChanged && !native.DisassemblyChanged && !native.has_pending_work &&
                    (native.DecompiledTab.IsSelected
                        ? ReferenceEquals(native.CurrentDecompiled, code) && !native.DecompiledEditor.IsReadOnly
                        : ReferenceEquals(native.CurrentDisassembled, code) && !native.DisassemblyEditor.IsReadOnly);
            }
            Task<bool> flush_edits_async()
            {
                if (pendingFlush.IsCompleted)
                    pendingFlush = save_native_changes_async();
                return pendingFlush;
            }
            void focus_code()
            {
                if (codeHost.Content is UndertaleCodeEditor native)
                    native.DecompiledEditor.Focus();
            }
            void set_switching(bool value)
            {
                switchingEvent = value;
                eventList.IsEnabled = createInstanceCode.IsEnabled = createObjectEvent.IsEnabled = !value && !closing;
            }
            eventList.SelectionChanged += async (_, _) =>
            {
                if (switchingEvent || closing || !is_current())
                    return;
                var requested = eventList.SelectedItem as ListBoxItem;
                if (ReferenceEquals(requested, displayedEvent))
                    return;
                set_switching(true);
                eventList.SelectedItem = displayedEvent;
                object previous = codeHost.Content;
                var previousEvent = displayedEvent;
                try
                {
                    if (!await mini_event_switch.commit_async(flush_edits_async(),
                        () => !closing && is_current() && ReferenceEquals(previous, codeHost.Content),
                        () => show_event(requested), TimeSpan.FromSeconds(45)))
                        focus_code();
                }
                catch (Exception ex)
                {
                    error_log.Report(nameof(show_object_definition) + ": ", ex);
                    if (is_current())
                    {
                        if (!ReferenceEquals(codeHost.Content, previous))
                            codeHost.Content = previous;
                        displayedEvent = previousEvent;
                        eventList.SelectedItem = previousEvent;
                        update_create_instance_code_button();
                        focus_code();
                    }
                }
                finally
                {
                    set_switching(false);
                }
            };
            createInstanceCode.Click += (_, _) =>
            {
                var selected = selected_event();
                if (switchingEvent || closing || !is_current() || selected == null || selected.Code != null ||
                    (!selected.InstanceCreationCode && !selected.InstancePreCreateCode) ||
                    (selected.InstancePreCreateCode ? instance.PreCreateCode : instance.CreationCode) != null)
                    return;
                string baseName = "gml_RoomCC_" + room.Name?.Content + "_" + instance.InstanceID;
                string suffix = selected.InstancePreCreateCode ? "_PreCreate" : "_Create";
                string name = baseName + suffix;
                int duplicate = 0;
                while (data.Code.ByName(name) != null)
                    name = baseName + "_" + duplicate++ + suffix;
                try
                {
                    var code = UndertaleCode.CreateEmptyEntry(data, name);
                    if (selected.InstancePreCreateCode)
                        instance.PreCreateCode = code;
                    else
                        instance.CreationCode = code;
                    selected.Code = code;
                    owner.Project?.MarkAssetForExport(room);
                    owner.Project?.MarkAssetForExport(code);
                    owner.UpdateTree();
                    show_event(displayedEvent);
                }
                catch (Exception ex)
                {
                    window.ShowError(ex.Message, "Create instance code");
                }
            };
            createObjectEvent.Click += async (_, _) =>
            {
                if (switchingEvent || closing || !is_current())
                    return;
                set_switching(true);
                try
                {
                    if (!await flush_edits_async() || !is_current())
                    {
                        focus_code();
                        return;
                    }
                    var selection = gm_dock_layout.select_event_to_add(owner, data, definition);
                    if (selection == null || !is_current())
                        return;
                    var code = definition.CreateOrOpenObjectDocument(selection.Type, selection.HasSubtype ? selection.Subtype : 0u, data);
                    if (code == null)
                        return;
                    owner.Project?.MarkAssetForExport(definition);
                    owner.Project?.MarkAssetForExport(code);
                    UndertaleCodeEditor.FillObjectDicts();
                    owner.UpdateTree();
                    update_event_rows();
                    show_event(eventList.Items.OfType<ListBoxItem>().FirstOrDefault(item => ReferenceEquals((item.Tag as DefinitionEvent)?.Code, code)));
                }
                catch (Exception ex)
                {
                    if (ex is AggregateException)
                        owner.CanSafelySave = false;
                    window.ShowError(ex.Message, "Add object event");
                }
                finally
                {
                    set_switching(false);
                }
            };
            async Task<bool> close_async()
            {
                await Dispatcher.Yield(DispatcherPriority.Background);
                try
                {
                    return await mini_event_switch.commit_async(flush_edits_async(),
                        () => !closed && ReferenceEquals(definitionWindow, window),
                        () =>
                        {
                            closeApproved = true;
                            window.Close();
                            return closed;
                        }, TimeSpan.FromSeconds(45));
                }
                catch (Exception ex)
                {
                    error_log.Report(nameof(close_async) + ": ", ex);
                    return false;
                }
                finally
                {
                    if (!closed)
                    {
                        closing = closeApproved = false;
                        set_switching(false);
                        focus_code();
                    }
                }
            }
            Task<bool> request_close()
            {
                if (closed)
                    return Task.FromResult(true);
                if (closing)
                    return pendingClose;
                if (switchingEvent)
                    return Task.FromResult(false);
                closing = true;
                eventList.IsEnabled = createInstanceCode.IsEnabled = createObjectEvent.IsEnabled = false;
                pendingClose = close_async();
                return pendingClose;
            }
            window.Closing += (_, e) =>
            {
                if (closeApproved)
                {
                    if (!e.Cancel && window.IsActive && window.Owner is Window returnTo &&
                        returnTo.IsVisible && returnTo.IsEnabled &&
                        returnTo.WindowState != WindowState.Minimized &&
                        !returnTo.Dispatcher.HasShutdownStarted)
                        returnTo.Activate();
                    return;
                }
                e.Cancel = true;
                _ = request_close();
            };
            window.Closed += (_, _) =>
            {
                closed = true;
                if (ReferenceEquals(definitionWindow, window))
                {
                    definitionWindow = null;
                    closeDefinitionWindow = null;
                }
            };
            definitionWindow = window;
            closeDefinitionWindow = request_close;
            update_event_rows();
            try
            {
                window.Show();
            }
            catch
            {
                closeApproved = true;
                window.Close();
                throw;
            }
            if (eventList.Items.Count > 0)
                eventList.SelectedIndex = 0;
        }
        catch (Exception ex)
        {
            error_log.Report(nameof(show_object_definition) + ": ", ex);
        }
        finally
        {
            openingDefinitionWindow = false;
        }
    }

    private void handle_room_canvas_double_click(object sender, MouseButtonEventArgs e)
    {
        if (e.Handled || e.ChangedButton != MouseButton.Left || e.ClickCount != 2 || GetRoomCanvas() is not Canvas canvas ||
            !is_descendant_of(e.OriginalSource as DependencyObject, canvas))
            return;
        for (DependencyObject source = e.OriginalSource as DependencyObject; source != null && !ReferenceEquals(source, canvas); source = VisualTreeHelper.GetParent(source))
        {
            if (source is System.Windows.Shapes.Rectangle rectangle && rectangle.DataContext is UndertaleRoom.GameObject instance && instance.ObjectDefinition != null)
            {
                show_object_definition(instance);
                e.Handled = true;
                return;
            }
        }
    }
}
