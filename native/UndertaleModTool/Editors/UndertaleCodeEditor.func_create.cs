using System;
using System.Collections.Generic;
using System.Linq;
using System.Runtime.CompilerServices;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using UndertaleModLib;
using UndertaleModLib.Compiler;
using UndertaleModLib.Models;

namespace UndertaleModTool;

public partial class UndertaleCodeEditor
{
    private sealed class FunctionCreationConfirmState
    {
        internal readonly HashSet<string> ApprovedNames = new(StringComparer.OrdinalIgnoreCase);
        internal readonly HashSet<string> RejectedNames = new(StringComparer.OrdinalIgnoreCase);
        internal bool DialogOpen;
        internal bool MissingInitWarningShown;
    }

    private static readonly ConditionalWeakTable<UndertaleCode, FunctionCreationConfirmState> function_confirmations = new();

    private bool confirm_new_functions(UndertaleData data, UndertaleCode code, string source,
        bool explicit_compile, out string[] expected)
    {
        expected = Array.Empty<string>();
        if (!GlobalFunctionCreationGuard.applies(data, code))
            return true;
        bool modern = data.IsVersionAtLeast(2, 3);
        var declarations = GlobalFunctionCreationGuard.declarations(source, topLevelOnly: modern);
        var declared_names = declarations.Select(x => x.Name).ToHashSet(StringComparer.OrdinalIgnoreCase);
        var state = function_confirmations.GetOrCreateValue(code);
        if (state.DialogOpen)
            return false;
        state.ApprovedNames.RemoveWhere(name => !declared_names.Contains(name));
        state.RejectedNames.RemoveWhere(name => !declared_names.Contains(name));
        Window owner = Window.GetWindow(this) ?? mainWindow;
        if (modern && declarations.Count > 0 && !GlobalFunctionCreationGuard.has_init(data, code))
        {
            if (!explicit_compile && state.MissingInitWarningShown)
                return false;
            state.MissingInitWarningShown = true;
            state.DialogOpen = true;
            try
            {
                owner.ShowWarning("This Script is not registered in INIT and cannot be compiled.", "Missing INIT registration");
            }
            finally { state.DialogOpen = false; }
            return false;
        }
        state.MissingInitWarningShown = false;
        var existing = modern ? null : GlobalFunctionCreationGuard.existing(data);
        foreach (var declaration in declarations)
        {
            string name = declaration.Name;
            bool already_callable = modern
                ? data.GlobalFunctions?.FunctionNameExists(name) == true
                : existing.Contains(name);
            if (already_callable || state.ApprovedNames.Contains(name))
                continue;
            if (!explicit_compile && state.RejectedNames.Contains(name))
                return false;
            bool confirmed;
            state.DialogOpen = true;
            try { confirmed = confirm_create_function(owner, name); }
            finally { state.DialogOpen = false; }
            if (!confirmed)
            {
                state.RejectedNames.Add(name);
                return false;
            }
            state.RejectedNames.Remove(name);
            state.ApprovedNames.Add(name);
        }
        if (modern)
            expected = GlobalFunctionCreationGuard.top_level_names(source);
        return true;
    }

    private void check_global_registration(UndertaleData data, UndertaleCode code, string[] expected)
    {
        if (expected.Length == 0 || !ReferenceEquals(data, mainWindow.Data))
            return;
        string[] missing = GlobalFunctionCreationGuard.unregistered(data, code, expected);
        if (missing.Length > 0)
        {
            if (function_confirmations.TryGetValue(code, out var confirmation))
                confirmation.ApprovedNames.ExceptWith(missing);
            mainWindow.ShowWarning("The code compiled, but the following functions are not registered for global calls:\n\n" +
                string.Join(", ", missing) + "\n\nOther code may fail when invoking them. Review the global Script and its initialization registration.",
                "Global function registration missing");
        }
        else
            mainWindow.queue_resource_callers(data, expected, true);
    }

    private static bool confirm_create_function(Window owner, string functionName)
    {
        var window = new MewWindow
        {
            Title = "Mew Mew - Create Function",
            Owner = owner,
            Width = 430,
            SizeToContent = SizeToContent.Height,
            MinWidth = 390,
            MinHeight = 180,
            WindowStartupLocation = WindowStartupLocation.CenterOwner,
            ShowInTaskbar = false,
            ResizeMode = ResizeMode.NoResize
        };

        var root = new Grid { Margin = new Thickness(16) };
        root.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        root.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        root.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });

        var question = new TextBlock
        {
            Text = "Are you sure you want to create this function?",
            FontSize = 15,
            FontWeight = FontWeights.SemiBold,
            Margin = new Thickness(0, 0, 0, 8)
        };
        Grid.SetRow(question, 0);
        root.Children.Add(question);

        var functionText = new TextBlock
        {
            Text = functionName ?? string.Empty,
            FontFamily = new FontFamily("Consolas"),
            FontSize = 15,
            FontWeight = FontWeights.SemiBold,
            Foreground = NativeTheme.brush(NativeTheme.color(NativeTheme.editor_color(Settings.Instance, "#FFB871", "#990000", "#50FA7B"), "#FFB871")),
            TextWrapping = TextWrapping.Wrap,
            Margin = new Thickness(0, 0, 0, 10)
        };
        Grid.SetRow(functionText, 1);
        root.Children.Add(functionText);

        var buttons = new StackPanel
        {
            Orientation = Orientation.Horizontal,
            HorizontalAlignment = HorizontalAlignment.Right,
            Margin = new Thickness(0, 12, 0, 0)
        };
        var create = new Button { Content = "Create" };
        create.MinWidth = 88;
        create.Margin = new Thickness(0, 0, 8, 0);
        create.IsDefault = true;
        var cancel = new Button { Content = "Cancel" };
        cancel.MinWidth = 88;
        cancel.IsCancel = true;
        buttons.Children.Add(create);
        buttons.Children.Add(cancel);
        Grid.SetRow(buttons, 2);
        root.Children.Add(buttons);

        create.Click += (_, _) => window.DialogResult = true;
        cancel.Click += (_, _) => window.DialogResult = false;
        window.Content = root;
        return window.ShowDialog() == true;
    }
}
