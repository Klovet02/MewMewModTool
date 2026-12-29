using System;
using System.Linq;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;

namespace UndertaleModTool;

public partial class MainWindow
{
    private WeakReference<UndertaleCodeEditor> menu_editor;

    internal void remember_menu_editor(UndertaleCodeEditor editor) => menu_editor = new(editor);

    private UndertaleCodeEditor find_menu_editor()
    {
        bool available(UndertaleCodeEditor editor) => editor != null && editor.IsLoaded && editor.IsVisible &&
            Data != null && can_read_editor_metadata && editor.get_live_feather_src(Data, editor.CurrentDecompiled, out _);
        var focused = code_editors.FirstOrDefault(editor => editor.DecompiledEditor.IsKeyboardFocusWithin && available(editor));
        if (focused != null)
            return focused;
        if (SplitRightHost.IsVisible)
        {
            var active = secondary_history_active() ? split_editor : FindVisualChild<UndertaleCodeEditor>(DataEditor);
            return available(active) && ReferenceEquals(active.DataContext, ActiveEditorResource) ? active : null;
        }
        if (menu_editor?.TryGetTarget(out var previous) == true && available(previous))
            return previous;
        var primary = FindVisualChild<UndertaleCodeEditor>(DataEditor);
        return available(primary) ? primary : null;
    }

    private void init_editor_menus()
    {
        UndertaleCodeEditor.configure_editing_menu(EditingMenu, find_menu_editor);
        UndertaleCodeEditor.configure_bookmarks_menu(BookmarksMenu, find_menu_editor, () => Data);
    }
}

public partial class UndertaleCodeEditor
{
    private static readonly CodeNavigationLocation[] Bookmarks = new CodeNavigationLocation[10];

    private static bool get_slot(Key key, out int slot)
    {
        slot = key switch
        {
            Key.D1 or Key.NumPad1 => 1,
            Key.D2 or Key.NumPad2 => 2,
            Key.D3 or Key.NumPad3 => 3,
            Key.D4 or Key.NumPad4 => 4,
            Key.D5 or Key.NumPad5 => 5,
            Key.D6 or Key.NumPad6 => 6,
            Key.D7 or Key.NumPad7 => 7,
            Key.D8 or Key.NumPad8 => 8,
            Key.D9 or Key.NumPad9 => 9,
            _ => 0
        };
        return slot != 0;
    }

    private void SetOrToggle(int slot)
    {
        var data = mainWindow.Data;
        init_loc_scope(data);
        var current = capture_location(data);
        if (current == null)
            return;
        var existing = Bookmarks[slot];
        if (existing != null && string.Equals(existing.CodeName, current.CodeName, StringComparison.Ordinal) &&
            existing.Line == current.Line && existing.Column == current.Column)
            Bookmarks[slot] = null;
        else
            Bookmarks[slot] = current;
    }

    private async Task Jump(int slot)
    {
        var data = mainWindow.Data;
        init_loc_scope(data);
        var bookmark = Bookmarks[slot];
        if (bookmark == null || data == null || location_busy)
            return;
        if (!data.Code.Any(code => code?.Name?.Content == bookmark.CodeName))
        {
            mainWindow.ShowMessage("Bookmark " + slot + " refers to a resource that is not present in the currently loaded data file.", "Bookmarks");
            return;
        }
        await jump_to_location(data, bookmark);
    }

    internal static void configure_bookmarks_menu(MenuItem menu, Func<UndertaleCodeEditor> active, Func<UndertaleModLib.UndertaleData> data)
    {
        menu.ToolTip = "Bookmark lines in any event. Ctrl+Shift+1-9 sets or toggles, Ctrl+1-9 jumps.";
        for (int slot = 1; slot <= 9; slot++)
        {
            int capturedSlot = slot;
            var slotMenu = new MenuItemDark { Header = slot + " - (empty)" };
            var setItem = new MenuItemDark { Header = "Set here", InputGestureText = "Ctrl+Shift+" + slot };
            var jumpItem = new MenuItemDark { Header = "Jump", InputGestureText = "Ctrl+" + slot };
            var clearItem = new MenuItemDark { Header = "Clear" };
            setItem.Click += (_, _) => active()?.SetOrToggle(capturedSlot);
            jumpItem.Click += (_, _) => { if (active() is { } editor) _ = editor.Jump(capturedSlot); };
            clearItem.Click += (_, _) => { init_loc_scope(data()); Bookmarks[capturedSlot] = null; };
            slotMenu.Items.Add(setItem);
            slotMenu.Items.Add(jumpItem);
            slotMenu.Items.Add(clearItem);
            menu.Items.Add(slotMenu);
            menu.SubmenuOpened += (_, _) =>
            {
                init_loc_scope(data());
                var bookmark = Bookmarks[capturedSlot];
                slotMenu.Header = new TextBlock { Text = bookmark == null ? capturedSlot + " - (empty)" : capturedSlot + " - " + bookmark.CodeName + " : " + bookmark.Line };
                setItem.IsEnabled = active() != null;
                jumpItem.IsEnabled = bookmark != null && active() != null;
                clearItem.IsEnabled = bookmark != null;
            };
        }
    }

    private void toggle_folding_at_caret()
    {
        refresh_foldings(false);
        int caret = DecompiledEditor.CaretOffset;
        var target = folding_manager.AllFoldings.Where(section =>
            section.StartOffset <= caret && section.EndOffset >= caret)
            .OrderBy(section => section.EndOffset - section.StartOffset)
            .ThenByDescending(section => section.StartOffset).FirstOrDefault();
        if (target == null)
        {
            var line = DecompiledEditor.Document.GetLineByOffset(caret);
            target = folding_manager.AllFoldings.FirstOrDefault(section =>
                section.StartOffset >= line.Offset && section.StartOffset <= line.EndOffset);
        }
        if (target != null)
            target.IsFolded = !target.IsFolded;
    }

    private void set_all_foldings(bool folded)
    {
        refresh_foldings(false);
        foreach (var section in folding_manager.AllFoldings.ToList())
            section.IsFolded = folded;
    }

    internal static void configure_editing_menu(MenuItem menu, Func<UndertaleCodeEditor> active)
    {
        menu.ToolTip = "Various features that you would usually use a keybind for.";
        bool selection(UndertaleCodeEditor editor) => editor.DecompiledEditor.SelectionLength > 0;
        bool folding(UndertaleCodeEditor editor) => Settings.Instance.CodeFolding && editor.folding_manager != null;
        void add(string label, string gesture, Action<UndertaleCodeEditor> action, Func<UndertaleCodeEditor, bool> enabled = null)
        {
            var item = new MenuItemDark { Header = label, InputGestureText = gesture };
            item.Click += (_, _) =>
            {
                if (active() is { } editor && (enabled == null || enabled(editor)))
                    action(editor);
            };
            menu.SubmenuOpened += (_, _) => item.IsEnabled = active() is { } editor && (enabled == null || enabled(editor));
            menu.Items.Add(item);
        }
        void separator() => menu.Items.Add(new Separator());
        add("Duplicate line/selection", "Ctrl+D", editor => DuplicateEditorLines(editor.DecompiledEditor));
        add("Navigation back", "Ctrl+-", editor => _ = editor.navigate_location_history(false));
        add("Navigation forward", "Ctrl+Shift+-", editor => _ = editor.navigate_location_history(true));
        add("Jump to matching brace", "Ctrl+[", editor => JumpToMatchingBrace(editor.DecompiledEditor));
        add("Join lines", "Ctrl+J", editor => JoinEditorLines(editor.DecompiledEditor));
        separator();
        add("Code snippets…", "Shift+F4", editor => editor.show_snippets());
        separator();
        add("Previous code region", "Ctrl+Alt+Up", editor => navigate_code_region(editor.DecompiledEditor, false));
        add("Next code region", "Ctrl+Alt+Down", editor => navigate_code_region(editor.DecompiledEditor, true));
        separator();
        var overwrite = new MenuItemDark { Header = "Overwrite mode", InputGestureText = "Insert", IsCheckable = true };
        overwrite.Click += (_, _) =>
        {
            if (active() is { } editor && Settings.Instance.CodeAllowOverwriteMode)
                editor.DecompiledEditor.TextArea.OverstrikeMode = !editor.DecompiledEditor.TextArea.OverstrikeMode;
        };
        menu.SubmenuOpened += (_, _) =>
        {
            var editor = active();
            overwrite.IsChecked = editor?.DecompiledEditor.TextArea.OverstrikeMode == true;
            overwrite.IsEnabled = editor != null && Settings.Instance.CodeAllowOverwriteMode;
        };
        menu.Items.Add(overwrite);
        separator();
        add("Toggle folding at cursor", "Ctrl+M, M", editor => editor.toggle_folding_at_caret(), folding);
        add("Fold all regions", "Ctrl+M, F", editor => editor.set_all_foldings(true), folding);
        add("Unfold all regions", "Ctrl+M, U", editor => editor.set_all_foldings(false), folding);
        add("Fold active document", "Alt+M", editor => editor.set_all_foldings(true), folding);
        add("Unfold active document (no selection)", "Alt+Shift+U", editor => editor.set_all_foldings(false), editor => folding(editor) && !selection(editor));
        separator();
        add("Comment line/selection", "Ctrl+K", editor => SetEditorLineComments(editor.DecompiledEditor, false));
        add("Uncomment line/selection", "Ctrl+Shift+K", editor => SetEditorLineComments(editor.DecompiledEditor, true));
        separator();
        add("UPPERCASE selection", "Ctrl+Shift+U", editor => convert_editor_selection_case(editor.DecompiledEditor, true), selection);
        add("lowercase selection", "Ctrl+U", editor => convert_editor_selection_case(editor.DecompiledEditor, false), selection);
        add("Proper Case selection", "Alt+Shift+U", editor => convert_editor_selection_named_case(editor.DecompiledEditor, false), selection);
        add("Sentence case selection", "Ctrl+Alt+U", editor => convert_editor_selection_named_case(editor.DecompiledEditor, true), selection);
        separator();
        add("Toggle Feather Problems", "Ctrl+Alt+M", editor => editor.feather_diagnostics?.toggle_problems(), editor => Settings.Instance.feather_problems_panel);
        separator();
        add("Back to top", "Ctrl+Alt+Home", editor => _ = editor.navigate_document_boundary(false));
        add("Go to bottom", "Ctrl+Alt+End", editor => _ = editor.navigate_document_boundary(true));
    }
}
