using System;
using System.Collections.Generic;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Data;
using System.Windows.Input;

namespace UndertaleModTool;

internal sealed class FeatherProblemsAdorner : Border
{
    private readonly ICSharpCode.AvalonEdit.TextEditor editor;
    private readonly Grid layout;
    private readonly FeatherEditorDiagnostics diagnostics_owner;
    private readonly Action full_view;
    private readonly Button toggle;
    private readonly Button full;
    private readonly ListView list;
    private readonly TextBlock status;
    private bool expanded;
    private List<FeatherDiagnostic> diagnostics = new();
    private bool feather_ready;
    private bool feather_TOOLONG;

    public FeatherProblemsAdorner(ICSharpCode.AvalonEdit.TextEditor editor, FeatherEditorDiagnostics diagnostics_owner, Action full_view)
    {
        this.editor = editor;
        this.diagnostics_owner = diagnostics_owner;
        this.full_view = full_view;
        HorizontalAlignment = HorizontalAlignment.Right;
        VerticalAlignment = VerticalAlignment.Bottom;
        Margin = new Thickness(5);
        Panel.SetZIndex(this, 1000);
        SetResourceReference(BackgroundProperty, SystemColors.ControlBrushKey);
        SetResourceReference(BorderBrushProperty, SystemColors.ActiveBorderBrushKey);
        BorderThickness = new Thickness(1);
        CornerRadius = new CornerRadius(3);
        layout = new Grid();
        layout.RowDefinitions.Add(new RowDefinition { Height = new GridLength(28) });
        layout.RowDefinitions.Add(new RowDefinition { Height = new GridLength(0) });

        var header = new DockPanel { LastChildFill = true };
        toggle = new ButtonDark { Content = "Feather ✓" };
        toggle.HorizontalContentAlignment = HorizontalAlignment.Left;
        toggle.Padding = new Thickness(8, 2, 8, 2);
        toggle.Click += (_, _) => SetExpanded(!expanded);
        DockPanel.SetDock(toggle, Dock.Left);
        header.Children.Add(toggle);

        full = new ButtonDark { Content = "Full view…" };
        full.Padding = new Thickness(8, 2, 8, 2);
        full.Margin = new Thickness(4, 0, 0, 0);
        full.Click += (_, _) => full_view();
        DockPanel.SetDock(full, Dock.Right);
        header.Children.Add(full);

        status = new TextBlock
        {
            VerticalAlignment = VerticalAlignment.Center,
            Margin = new Thickness(8, 0, 8, 0)
        };
        status.SetResourceReference(TextBlock.ForegroundProperty, SystemColors.ControlTextBrushKey);
        header.Children.Add(status);
        Grid.SetRow(header, 0);
        layout.Children.Add(header);

        list = new ListView { HorizontalContentAlignment = HorizontalAlignment.Stretch, Margin = new Thickness(0, 3, 0, 0) };
        var view = new GridView();
        view.Columns.Add(MainWindow.severity_column());
        view.Columns.Add(text_column("Code", nameof(FeatherDiagnostic.Code), 88));
        view.Columns.Add(text_column("Message", nameof(FeatherDiagnostic.Message), 620));
        view.Columns.Add(text_column("Line", nameof(FeatherDiagnostic.Location), 65));
        list.View = view;
        NativeTheme.theme_diagnostic_list(list, view);
        list.MouseDoubleClick += (_, _) => goto_select();
        list.PreviewKeyDown += (_, e) =>
        {
            if (e.Key == Key.Enter)
            {
                goto_select();
                e.Handled = true;
            }
            else if (e.Key == Key.Escape && expanded)
            {
                SetExpanded(false);
                e.Handled = true;
            }
        };
        Grid.SetRow(list, 1);
        layout.Children.Add(list);
        Child = layout;
        editor.SizeChanged += (_, _) => update_size();
        update_header();
        SetExpanded(false);
    }

    private static GridViewColumn text_column(string title, string path, double width) =>
        NativeTheme.CreateMewMewThemedGridTextColumn(title, path, width);

    private void goto_select()
    {
        if (list.SelectedItem is FeatherDiagnostic diagnostic)
            diagnostics_owner.navigate(diagnostic);
    }

    public bool IsExpanded => expanded;

    public void SetExpanded(bool value)
    {
        bool opening = value && !expanded;
        expanded = value;
        layout.RowDefinitions[1].Height = expanded ? new GridLength(1, GridUnitType.Star) : new GridLength(0);
        full.Visibility = expanded ? Visibility.Visible : Visibility.Collapsed;
        list.Visibility = expanded ? Visibility.Visible : Visibility.Collapsed;
        update_header();
        if (opening)
            _ = diagnostics_owner.scan(true);
    }

    public void SetDiagnostics(IEnumerable<FeatherDiagnostic> values)
    {
        feather_TOOLONG = false;
        feather_ready = values != null;
        diagnostics = values == null ? new List<FeatherDiagnostic>() : values.ToList();
        list.ItemsSource = diagnostics;
        update_header();
    }

    public void diagnostic_donot()
    {
        if (feather_TOOLONG)
            return;
        feather_TOOLONG = true;
        feather_ready = false;
        diagnostics.Clear();
        list.ItemsSource = diagnostics;
        update_header();
    }

    private void update_header()
    {
        if (feather_TOOLONG)
        {
            toggle.Content = "Feather: Manual";
            status.Text = string.Empty;
            status.Visibility = Visibility.Collapsed;
            update_size();
            return;
        }
        status.Visibility = expanded && (!feather_ready || diagnostics.Count != 0) ? Visibility.Visible : Visibility.Collapsed;
        int errors = diagnostics.Count(x => x.Severity == "Error");
        int warnings = diagnostics.Count(x => x.Severity == "Warning");
        int suggestions = diagnostics.Count(x => x.Severity == "Suggestion");
        toggle.Content = !feather_ready ? "Feather …" :
            diagnostics.Count == 0 ? "Feather ✓" : "Feather ⚠ " + diagnostics.Count;
        status.Text = !feather_ready ? "Checking code…" :
            diagnostics.Count == 0 ? "" :
            errors + " error" + (errors == 1 ? "" : "s") + "   " +
            warnings + " warning" + (warnings == 1 ? "" : "s") + "   " +
            suggestions + " suggestion" + (suggestions == 1 ? "" : "s");
        update_size();
    }

    private void update_size()
    {
        double availableWidth = Math.Max(1, editor.ActualWidth - 10);
        double availableHeight = Math.Max(1, editor.ActualHeight - 10);
        MaxWidth = availableWidth;
        Width = expanded ? Math.Min(availableWidth, 800) : double.NaN;
        Height = Math.Min(availableHeight, expanded ?
            Math.Min(250, Math.Max(150, editor.ActualHeight * 0.36)) : 30);
    }
}

