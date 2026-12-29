using System;
using System.Linq;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Threading;
using UndertaleModLib;
using UndertaleModLib.Models;

namespace UndertaleModTool;

public partial class UndertaleRoomEditor
{
    private sealed class SplitCompanion
    {
        internal Window Window;
        internal UndertaleRoom Room;
        internal Func<UndertaleCode, Task<bool>> SelectCode;
        internal Func<UndertaleGameObject, Task<bool>> SelectDefinition;
        internal bool Opening;
    }

    private readonly SplitCompanion splitCode = new();
    private readonly SplitCompanion splitObject = new();

    internal Task<bool> open_split_obj(UndertaleGameObject requested = null) => open_split_code(null, true, requested);

    internal async Task<bool> open_split_code(UndertaleCode requested, bool objectMode = false, UndertaleGameObject requestedDefinition = null)
    {
        if (!IsLoaded || !IsVisible || DataContext is not UndertaleRoom room ||
            Window.GetWindow(this) is not MainWindow owner || !(ReferenceEquals(owner.Selected, room) || ReferenceEquals(owner.SplitResourceEditor.Content, room)))
            return false;
        var data = owner.Data;
        var companion = objectMode ? splitObject : splitCode;
        requested = requested?.ParentEntry ?? requested;
        bool current() => IsLoaded && IsVisible && ReferenceEquals(DataContext, room) &&
            (ReferenceEquals(owner.Selected, room) || ReferenceEquals(owner.SplitResourceEditor.Content, room)) && ReferenceEquals(owner.Data, data) && data?.Rooms?.Contains(room) == true;
        if (!current() || data.Code == null || data.IsYYC() || companion.Opening || owner.IsSaving ||
            (!objectMode && (requested == null || !data.Code.Contains(requested))) ||
            (requestedDefinition != null && !data.GameObjects.Contains(requestedDefinition)))
            return true;
        if (companion.Window != null)
        {
            if (!ReferenceEquals(companion.Room, room))
                companion.Window.Close();
            else
            {
                var existing = companion.Window;
                if (objectMode)
                {
                    if (requestedDefinition != null && companion.SelectDefinition != null)
                        await companion.SelectDefinition(requestedDefinition);
                }
                else if (companion.SelectCode != null)
                    await companion.SelectCode(requested);
                if (ReferenceEquals(companion.Window, existing) && current())
                    existing.Activate();
            }
            return true;
        }
        var activeDefinition = requestedDefinition;
        if (objectMode)
        {
            var selected = selectedObject as UndertaleRoom.GameObject ?? ObjectEditor.Content as UndertaleRoom.GameObject ?? RoomObjectsTree.SelectedItem as UndertaleRoom.GameObject;
            activeDefinition ??= selected?.ObjectDefinition ?? data.GameObjects.FirstOrDefault(item => item != null);
            if (activeDefinition == null)
            {
                owner.ShowMessage("No object definitions are available.", "Split Object");
                return true;
            }
            if (!data.GameObjects.Contains(activeDefinition))
                return true;
        }
        companion.Opening = true;
        try
        {
            if (await owner.SaveCodeChanges() == MainWindow.SaveResult.Error || !current() ||
                (objectMode ? !data.GameObjects.Contains(activeDefinition) : !data.Code.Contains(requested)))
                return true;
            var window = new MewWindow
            {
                Title = objectMode ? "Split Object - " + (activeDefinition.Name?.Content ?? "(unnamed)") : "Split Editor",
                Owner = owner,
                Width = 860,
                Height = 570,
                MinWidth = 500,
                MinHeight = 350,
                ShowInTaskbar = false,
                WindowStartupLocation = WindowStartupLocation.CenterOwner,
                ResizeMode = ResizeMode.CanResize
            };
            var codeHost = new ContentControl
            {
                Margin = new Thickness(8),
                HorizontalContentAlignment = HorizontalAlignment.Stretch,
                VerticalContentAlignment = VerticalAlignment.Stretch
            };
            window.Content = codeHost;
            bool switching = false, closing = false, closeRequested = false, closeApproved = false, closed = false;
            Task<bool> pendingFlush = Task.FromResult(true);
            bool is_current() => !closed && ReferenceEquals(companion.Window, window) && current() &&
                (!objectMode || data.GameObjects.Contains(activeDefinition));
            bool owns_event(UndertaleCode code) => !objectMode || RoomDefinitionEvents.make_def_event_rows(activeDefinition, null, data, gm_dock_layout.event_label).Any(row => ReferenceEquals(row.Code?.ParentEntry ?? row.Code, code));
            async Task<bool> save_native_changes_async()
            {
                if (codeHost.Content is not UndertaleCodeEditor native)
                    return codeHost.Content is TextBlock;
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
            void show_code(UndertaleCode code, string emptyText = "This object has no events.")
            {
                if (code == null)
                {
                    var prompt = new TextBlock { Text = emptyText, TextWrapping = TextWrapping.Wrap, Margin = new Thickness(12) };
                    prompt.SetResourceReference(TextBlock.ForegroundProperty, SystemColors.ControlTextBrushKey);
                    codeHost.Content = prompt;
                    return;
                }
                var native = new UndertaleCodeEditor
                {
                    room_mini = true,
                    route_room_selection = select_code_async,
                    route_room_location = select_location_async,
                    room_selection_owner = objectMode ? activeDefinition : null
                };
                native.room_selection_current = () => !switching && !closing && !closeRequested && is_current() && ReferenceEquals(codeHost.Content, native);
                codeHost.Content = native;
                native.DataContext = code;
            }
            async Task<bool> select_code_async(UndertaleCode next)
            {
                next = next?.ParentEntry ?? next;
                if (next == null || switching || closing || !is_current() || !data.Code.Contains(next) || !owns_event(next))
                    return false;
                if (ReferenceEquals((codeHost.Content as UndertaleCodeEditor)?.DataContext, next))
                    return true;
                switching = true;
                var previous = codeHost.Content;
                try
                {
                    bool changed = await mini_event_switch.commit_async(flush_edits_async(),
                        () => !closing && !closeRequested && is_current() && ReferenceEquals(codeHost.Content, previous) && data.Code.Contains(next) && owns_event(next),
                        () => show_code(next), TimeSpan.FromSeconds(45));
                    if (!changed)
                        focus_code();
                    return changed;
                }
                catch (Exception ex)
                {
                    error_log.Report(nameof(select_code_async) + ": ", ex);
                    return false;
                }
                finally
                {
                    switching = false;
                    if (!closing && !closed && (closeRequested || !current()))
                        window.Close();
                }
            }
            async Task<bool> select_location_async(UndertaleCode next, Func<UndertaleCodeEditor, bool> arrived)
            {
                if (!await select_code_async(next) || !is_current() || codeHost.Content is not UndertaleCodeEditor native)
                    return false;
                await native.pending_decompile;
                return is_current() && ReferenceEquals(codeHost.Content, native) && ReferenceEquals(native.DataContext, next) && arrived(native);
            }
            async Task<bool> select_split_definition_async(UndertaleGameObject next)
            {
                if (!objectMode || next == null || switching || closing || !is_current() || !data.GameObjects.Contains(next))
                    return false;
                if (ReferenceEquals(next, activeDefinition))
                    return true;
                switching = true;
                var previous = codeHost.Content;
                var previousDefinition = activeDefinition;
                try
                {
                    bool changed = await mini_event_switch.commit_async(flush_edits_async(),
                        () => !closing && !closeRequested && is_current() && ReferenceEquals(activeDefinition, previousDefinition) && ReferenceEquals(codeHost.Content, previous) && data.GameObjects.Contains(next),
                        () =>
                        {
                            var code = RoomDefinitionEvents.make_def_event_rows(next, null, data, gm_dock_layout.event_label)
                                .Select(row => row.Code?.ParentEntry ?? row.Code).FirstOrDefault(item => item != null && data.Code.Contains(item));
                            activeDefinition = next;
                            window.Title = "Split Object - " + (next.Name?.Content ?? "(unnamed)");
                            show_code(code);
                        }, TimeSpan.FromSeconds(45));
                    if (!changed)
                        focus_code();
                    return changed;
                }
                catch (Exception ex)
                {
                    error_log.Report(nameof(select_split_definition_async) + ": ", ex);
                    return false;
                }
                finally
                {
                    switching = false;
                    if (!closing && !closed && (closeRequested || !current()))
                        window.Close();
                }
            }
            window.Deactivated += async (_, _) =>
            {
                if (!switching && !closing && !closed)
                {
                    try
                    {
                        await flush_edits_async();
                    }
                    catch (Exception ex)
                    {
                        error_log.Report(nameof(flush_edits_async) + ": ", ex);
                    }
                }
            };
            window.Closing += async (_, e) =>
            {
                if (closeApproved)
                {
                    if (!e.Cancel && window.IsActive && owner.IsVisible && owner.IsEnabled &&
                        owner.WindowState != WindowState.Minimized && !owner.Dispatcher.HasShutdownStarted)
                        owner.Activate();
                    return;
                }
                e.Cancel = true;
                if (closing)
                    return;
                if (switching)
                {
                    closeRequested = true;
                    return;
                }
                closeRequested = false;
                closing = true;
                await Dispatcher.Yield(DispatcherPriority.Background);
                try
                {
                    await mini_event_switch.commit_async(flush_edits_async(),
                        () => !closed && ReferenceEquals(companion.Window, window),
                        () =>
                        {
                            closeApproved = true;
                            window.Close();
                            return closed;
                        }, TimeSpan.FromSeconds(45));
                }
                catch (Exception ex)
                {
                    error_log.Report(nameof(flush_edits_async) + ": ", ex);
                }
                finally
                {
                    if (!closed)
                    {
                        closing = closeApproved = false;
                        focus_code();
                    }
                }
            };
            window.Closed += (_, _) =>
            {
                closed = true;
                if (ReferenceEquals(companion.Window, window))
                {
                    companion.Window = null;
                    companion.Room = null;
                    companion.SelectCode = null;
                    companion.SelectDefinition = null;
                }
            };
            companion.Window = window;
            companion.Room = room;
            companion.SelectCode = select_code_async;
            companion.SelectDefinition = objectMode ? select_split_definition_async : null;
            try
            {
                if (objectMode)
                {
                    var row = RoomDefinitionEvents.make_def_event_rows(activeDefinition, null, data, gm_dock_layout.event_label).FirstOrDefault();
                    var code = row?.Code?.ParentEntry ?? row?.Code;
                    show_code(code != null && data.Code.Contains(code) ? code : null,
                        row == null ? "This object has no events." : "This event has no associated code entry.");
                }
                else
                    show_code(requested);
                window.Show();
            }
            catch
            {
                closeApproved = true;
                window.Close();
                throw;
            }
        }
        catch (Exception ex)
        {
            error_log.Report(nameof(open_split_code) + ": ", ex);
        }
        finally
        {
            companion.Opening = false;
        }
        return true;
    }
}
