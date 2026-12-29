using System;
using System.Linq;
using System.Text.RegularExpressions;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Data;
using System.Windows.Input;
using ICSharpCode.AvalonEdit;
using UndertaleModLib;
using UndertaleModLib.Compiler;

namespace UndertaleModTool;

public partial class UndertaleCodeEditor
{
    private void show_declarations()
    {
        var editor = DecompiledEditor;
        var data = mainWindow.Data;
        var departure = capture_location(data);
        if (departure == null || editor?.Document == null)
            return;
        string source = editor.Document.Text ?? string.Empty;
        var declarations = NativeIdentifierScope.collect_gml_declarations(source);
        string codeName = departure.CodeName;

        var window = new MewWindow
        {
            Title = "Mew Mew - Declarations - " + codeName,
            Owner = Window.GetWindow(this) ?? mainWindow,
            Width = 620,
            Height = 500,
            MinWidth = 480,
            MinHeight = 320,
            WindowStartupLocation = WindowStartupLocation.CenterOwner,
            ShowInTaskbar = false,
            ResizeMode = ResizeMode.CanResizeWithGrip
        };

        var root = new Grid { Margin = new Thickness(10) };
        root.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        root.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });
        root.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });

        var search = new TextBoxDark();
        search.HorizontalAlignment = HorizontalAlignment.Stretch;
        search.ToolTip = "Filter declarations by name or type.";
        Grid.SetRow(search, 0);
        root.Children.Add(search);

        var list = new ListView
        {
            HorizontalContentAlignment = HorizontalAlignment.Stretch,
            Margin = new Thickness(0, 8, 0, 0)
        };
        var grid = new GridView();
        grid.Columns.Add(new GridViewColumn { Header = "Type", Width = 105, DisplayMemberBinding = new Binding(nameof(NativeIdentifierScope.DeclarationSymbol.Kind)) });
        grid.Columns.Add(new GridViewColumn { Header = "Declaration", Width = 390, DisplayMemberBinding = new Binding(nameof(NativeIdentifierScope.DeclarationSymbol.DisplayName)) });
        grid.Columns.Add(new GridViewColumn { Header = "Line", Width = 70, DisplayMemberBinding = new Binding(nameof(NativeIdentifierScope.DeclarationSymbol.Location)) });
        list.View = grid;
        Grid.SetRow(list, 1);
        root.Children.Add(list);

        var footer = new DockPanel { Margin = new Thickness(0, 8, 0, 0) };
        var status = new TextBlock { VerticalAlignment = VerticalAlignment.Center };
        DockPanel.SetDock(status, Dock.Left);
        footer.Children.Add(status);
        var close = new ButtonDark { Content = "Close" };
        close.Width = 84;
        close.Click += (_, _) => window.Close();
        DockPanel.SetDock(close, Dock.Right);
        footer.Children.Add(close);
        Grid.SetRow(footer, 2);
        root.Children.Add(footer);

        Action jump = async () =>
        {
            if (list.SelectedItem is not NativeIdentifierScope.DeclarationSymbol symbol || !ReferenceEquals(mainWindow.Data, data) ||
                !get_live_feather_src(data, CurrentDecompiled, out string live) ||
                CurrentDecompiled?.Name?.Content != departure.CodeName || !string.Equals(live, source, StringComparison.Ordinal))
                return;
            await jump_to_location(data, new CodeNavigationLocation(departure.CodeName, symbol.Offset, symbol.Line, symbol.Column));
            window.Close();
        };

        Action applyFilter = () =>
        {
            string query = search.Text?.Trim() ?? string.Empty;
            var shown = string.IsNullOrEmpty(query)
                ? declarations
                : declarations.Where(x =>
                    (x.DisplayName?.Contains(query, StringComparison.OrdinalIgnoreCase) ?? false) ||
                    (x.Kind?.Contains(query, StringComparison.OrdinalIgnoreCase) ?? false)).ToList();
            list.ItemsSource = shown;
            status.Text = declarations.Count == 0
                ? "No declarations found in this document."
                : shown.Count + " of " + declarations.Count + " declaration" + (declarations.Count == 1 ? "" : "s");
            if (shown.Count > 0)
            {
                NativeIdentifierScope.DeclarationSymbol selected = string.IsNullOrEmpty(query)
                    ? shown.LastOrDefault(x => x.Offset <= editor.CaretOffset) ?? shown[0]
                    : shown[0];
                list.SelectedItem = selected;
                list.ScrollIntoView(selected);
            }
        };

        search.TextChanged += (_, _) => applyFilter();
        search.PreviewKeyDown += (_, e) =>
        {
            if (e.Key == Key.Enter)
            {
                e.Handled = true;
                jump();
            }
            else if (e.Key == Key.Down && list.Items.Count > 0)
            {
                e.Handled = true;
                list.Focus();
            }
        };
        list.MouseDoubleClick += (_, _) => jump();
        list.PreviewKeyDown += (_, e) =>
        {
            if (e.Key == Key.Enter)
            {
                e.Handled = true;
                jump();
            }
        };
        window.PreviewKeyDown += (_, e) =>
        {
            if (e.Key == Key.Escape)
            {
                e.Handled = true;
                window.Close();
            }
        };

        window.Content = root;
        applyFilter();
        window.Show();
        search.Focus();
    }

    private static string clean_search_target(string selected)
    {
        if (string.IsNullOrWhiteSpace(selected))
            return null;
        selected = selected.Trim();
        if (selected.Length > 256 || selected.IndexOf('\n') >= 0 || selected.IndexOf('\r') >= 0)
            return null;

        Match indexedGlobal = Regex.Match(selected, @"^global\s*\.\s*([A-Za-z_][A-Za-z0-9_]*)\s*\[\s*(-?\d+)\s*\]$");
        if (indexedGlobal.Success)
            return "global." + indexedGlobal.Groups[1].Value + "[" + indexedGlobal.Groups[2].Value + "]";

        Match simpleGlobal = Regex.Match(selected, @"^global\s*\.\s*([A-Za-z_][A-Za-z0-9_]*)$");
        if (simpleGlobal.Success)
            return "global." + simpleGlobal.Groups[1].Value;

        return Regex.IsMatch(selected, @"^[A-Za-z_][A-Za-z0-9_]*$") ? selected : null;
    }

    private static string GetExplicitSearchTarget(ICSharpCode.AvalonEdit.TextEditor editor, int contextOffset = -1)
    {
        if (editor?.Document == null || editor.SelectionLength <= 0)
            return null;
        int start = editor.SelectionStart;
        int end = start + editor.SelectionLength;
        if (contextOffset >= 0 && (contextOffset < start || contextOffset > end))
            return null;
        return clean_search_target(editor.SelectedText);
    }
    private static bool get_flag_usage_at(string source, int caret, out string expression)
    {
        expression = null;
        if (string.IsNullOrEmpty(source))
            return false;
        foreach (Match match in Regex.Matches(source, @"global\s*\.\s*flag\s*\[\s*(\d+)\s*\]"))
        {
            if (caret < match.Index || caret > match.Index + match.Length)
                continue;
            expression = "global.flag[" + match.Groups[1].Value + "]";
            return true;
        }
        return false;
    }

    private string find_ref_target(UndertaleData data, string source, string identifier, int offset)
    {
        string explicitTarget = GetExplicitSearchTarget(DecompiledEditor, offset);
        if (!string.IsNullOrEmpty(explicitTarget))
            return explicitTarget;
        if (string.IsNullOrWhiteSpace(identifier) || Regex.IsMatch(identifier, @"^\d+$"))
            return null;
        var cache = mainWindow.feather_resources;
        cache.init(data);
        if (cache.ResourceObjectCache.ContainsKey(identifier))
            return identifier;
        string codeName = CurrentDecompiled?.Name?.Content;
        var inference = feather_instances.get_instance_inference(cache, data, codeName, source, decompile_code);
        if (identifier.Equals("other", StringComparison.Ordinal) &&
            FeatherInstanceInference.find_other_obj(cache, data, codeName, source, inference, offset, out string otherObject) &&
            !string.IsNullOrEmpty(otherObject))
            return otherObject;
        if (inference.TryGetValue(identifier, out var inferred) && inferred.Objects.Count == 1)
            return inferred.Objects.First();
        return identifier;
    }

    private async Task show_find_usages()
    {
        var data = mainWindow.Data;
        if (!mainWindow.can_read_editor_metadata || !get_live_feather_src(data, CurrentDecompiled, out string source))
            return;
        var code = CurrentDecompiled;
        int caret = Math.Clamp(DecompiledEditor.CaretOffset, 0, source.Length);
        string identifier = GetExplicitSearchTarget(DecompiledEditor) ?? NativeIdentifierScope.identifier_at(source, caret);
        if (string.IsNullOrWhiteSpace(identifier) || Regex.IsMatch(identifier, @"^\d+$"))
        {
            if (!get_flag_usage_at(source, caret, out identifier))
                return;
        }
        var owner = NativeObjectSearchScope.find_owner(data, code);
        var query = NativeIdentifierScope.build_find_usage_query(data, code.Name?.Content, owner?.Name?.Content, source, identifier, caret);
        if (query == null || string.IsNullOrWhiteSpace(query.RegexPattern))
            return;
        string namePattern = null;
        if (query.CurrentOnly || !string.IsNullOrEmpty(query.ObjectName))
        {
            var names = data.Code.Where(item => item != null && (query.CurrentOnly
                ? string.Equals(item.Name?.Content, query.CurrentCodeName, StringComparison.Ordinal)
                : string.Equals(NativeObjectSearchScope.find_owner(data, item)?.Name?.Content, query.ObjectName, StringComparison.Ordinal)))
                .Select(item => (item.ParentEntry ?? item).Name?.Content).Where(name => name != null);
            namePattern = NativeSearchSafety.name_filter(names);
        }
        await mainWindow.show_find_usages(data, query.RegexPattern, namePattern);
    }
}
