using UndertaleModLib.Compiler;
using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.Linq;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using UndertaleModLib;
using UndertaleModLib.Models;

namespace UndertaleModTool.Windows;

public partial class SearchInCodeView
{
    private UndertaleData scope_data;
    private UndertaleGameObject object_scope;
    private UndertaleCode standalone_scope;
    private bool standalone_scope_locked;
    private UndertaleCode local_rename_root;
    private GmlSourceSymbols.LocalRename local_rename;
    private bool changing_scope;
    private readonly List<(TextBox Input, TextBox Output, StackPanel Row)> rename_editors = new();

    private void init_replacement_controls()
    {
        ReplaceButton.Click += async (_, _) => await replace_all();
        RenameCount.ItemsSource = Enumerable.Range(1, 10).Select(i => i.ToString()).ToArray();
        RenameCount.SelectedIndex = 0;
        RenameCount.SelectionChanged += (_, _) => refresh_rename_rows();
        RenameCount.LostKeyboardFocus += (_, _) => refresh_rename_rows();
        RenameCount.AddHandler(TextBoxBase.TextChangedEvent, new TextChangedEventHandler((_, _) => refresh_rename_rows()), true);
        RenameFunctions.Checked += (_, _) =>
        {
            changing_scope = true;
            CurrentObjectOnly.IsChecked = false;
            changing_scope = false;
            invalidate_scope();
            refresh_rename_rows();
            clear_scope_results();
            update_mode();
        };
        RenameFunctions.Unchecked += (_, _) => { clear_scope_results(); update_mode(); };
        CurrentObjectOnly.Checked += (_, _) =>
        {
            if (changing_scope)
                return;
            scope_data = mainWindow.Data;
            standalone_scope_locked = false;
            var resource = mainWindow.ActiveEditorResource;
            object_scope = resource as UndertaleGameObject;
            var code = resource as UndertaleCode ?? (resource as UndertaleScript)?.Code;
            if (object_scope == null && code != null)
                object_scope = NativeObjectSearchScope.find_owner(scope_data, code);
            standalone_scope = object_scope == null && code != null
                ? NativeObjectSearchScope.standalone_root(scope_data, code) : null;
            CurrentObjectOnly.ToolTip = object_scope?.Name?.Content ?? standalone_scope?.Name?.Content;
            clear_scope_results();
            update_mode();
            set_scope(out _);
        };
        CurrentObjectOnly.Unchecked += (_, _) =>
        {
            if (changing_scope)
                return;
            invalidate_scope();
            clear_scope_results();
            update_mode();
        };
    }

    private void clear_scope_results()
    {
        if (mode == Mode.Replace)
        {
            set_results(new ObservableCollection<Result>());
            StatusBarTextBlock.Text = "";
        }
    }

    private void invalidate_scope()
    {
        scope_data = null;
        object_scope = null;
        standalone_scope = null;
        standalone_scope_locked = false;
        local_rename_root = null;
        local_rename = null;
        if (CurrentObjectOnly != null)
            CurrentObjectOnly.ToolTip = null;
    }

    private bool set_scope(out HashSet<UndertaleCode> roots)
    {
        roots = null;
        if (mode != Mode.Replace || (CurrentObjectOnly.IsChecked != true && standalone_scope == null))
            return true;
        try
        {
            if (scope_data == null || !ReferenceEquals(scope_data, mainWindow.Data))
                throw new InvalidOperationException("No current code scope. Select an object first.");
            if (standalone_scope != null)
            {
                if (!ReferenceEquals(NativeObjectSearchScope.standalone_root(scope_data, standalone_scope), standalone_scope))
                    throw new InvalidOperationException("Unable to determine the scope of '" + standalone_scope.Name?.Content + "'.");
                roots = new HashSet<UndertaleCode>(ReferenceEqualityComparer.Instance) { standalone_scope };
            }
            else
            {
                if (object_scope == null || !scope_data.GameObjects.Contains(object_scope))
                    throw new InvalidOperationException("No current code scope. Select an object or code entry first.");
                roots = NativeObjectSearchScope.get_roots(scope_data, object_scope);
            }
            if (local_rename != null)
            {
                if (local_rename_root == null || !roots.Contains(local_rename_root))
                    throw new InvalidOperationException("Code changed during Search & Replace.");
                roots = new HashSet<UndertaleCode>(ReferenceEqualityComparer.Instance) { local_rename_root };
            }
            return true;
        }
        catch (Exception ex)
        {
            clear_scope_results();
            StatusBarTextBlock.Text = "Error: " + ex.Message;
            return false;
        }
    }

    internal bool find_scoped_replacements(UndertaleData data, UndertaleGameObject owner, UndertaleCode root, string identifier, UndertaleCode local_root = null, GmlSourceSymbols.LocalRename local = null)
    {
        if (Busy || isSearchInProgress || !ReferenceEquals(data, mainWindow.Data) || data == null ||
            (owner == null) == (root == null) || string.IsNullOrEmpty(identifier) ||
            (owner != null && !data.GameObjects.Contains(owner)) ||
            (root != null && !ReferenceEquals(NativeObjectSearchScope.standalone_root(data, root), root)))
            return false;
        ModeSelector.SelectedIndex = (int)Mode.Replace;
        if (mode != Mode.Replace)
            return false;
        changing_scope = true;
        RenameFunctions.IsChecked = false;
        CurrentObjectOnly.IsChecked = true;
        changing_scope = false;
        scope_data = data;
        object_scope = owner;
        standalone_scope = root;
        local_rename = local;
        local_rename_root = local_root;
        standalone_scope_locked = root != null || local != null;
        CurrentObjectOnly.ToolTip = owner?.Name?.Content ?? root?.Name?.Content;
        clear_scope_results();
        update_mode();
        if (!set_scope(out _))
            return false;
        CaseSensitiveCheckBox.IsChecked = true;
        RegexSearchCheckBox.IsChecked = true;
        MultilineRegexCheckBox.IsChecked = false;
        InAssemblyCheckBox.IsChecked = false;
        SearchTextBox.Text = NativeSearchSafety.identifier_pattern(identifier);
        ReplacementText.Text = identifier;
        _ = find_scoped_async(data);
        return true;
    }

    private async Task find_scoped_async(UndertaleData data)
    {
        await search();
        if (!disposed && !Busy && mode == Mode.Replace && ReferenceEquals(data, mainWindow.Data))
        {
            ReplacementText.Focus();
            ReplacementText.SelectAll();
        }
    }

    private void refresh_rename_rows()
    {
        if (!int.TryParse(RenameCount.Text.Trim(), out int count) || count < 1 || count > 10)
            return;
        while (rename_editors.Count < count)
        {
            int number = rename_editors.Count + 1;
            var row = new StackPanel { Margin = new Thickness(0, 0, 0, 9) };
            TextBox field(string label)
            {
                row.Children.Add(new TextBlock { Text = label, Margin = new Thickness(0, 0, 0, 3) });
                var box = new TextBoxDark { MinHeight = 25, AcceptsReturn = false, TextWrapping = TextWrapping.NoWrap };
                row.Children.Add(box);
                return box;
            }
            TextBox input = field("Input " + number);
            TextBox output = field("Replaced Output " + number);
            if (number == 1)
            {
                input.Text = SearchTextBox.Text;
                output.Text = ReplacementText.Text;
            }
            rename_editors.Add((input, output, row));
            RenameRows.Children.Add(row);
        }
        for (int i = 0; i < rename_editors.Count; i++)
            rename_editors[i].Row.Visibility = i < count ? Visibility.Visible : Visibility.Collapsed;
    }

    private NativeBatchRenameRules.Pair[] read_rename_pairs()
    {
        if (!int.TryParse(RenameCount.Text.Trim(), out int count) || count < 1 || count > 10)
            throw new InvalidOperationException("Choose 1 to 10 renames.");
        refresh_rename_rows();
        return NativeBatchRenameRules.validate(rename_editors.Take(count)
            .Select(row => new NativeBatchRenameRules.Pair(row.Input.Text, row.Output.Text)).ToArray());
    }
}
