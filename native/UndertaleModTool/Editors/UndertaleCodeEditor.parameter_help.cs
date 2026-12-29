using System;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Threading;
using ICSharpCode.AvalonEdit.CodeCompletion;
using UndertaleModLib;
using UndertaleModLib.Compiler;
using UndertaleModLib.Models;

namespace UndertaleModTool;

public partial class UndertaleCodeEditor
{
    private InsightWindow parameter_window;
    private DispatcherTimer parameter_timer;
    private int parameter_open = -1;

    private void attach_param_help()
    {
        var editor = DecompiledEditor;
        parameter_timer = new DispatcherTimer(DispatcherPriority.Background, editor.Dispatcher)
        {
            Interval = TimeSpan.FromMilliseconds(800)
        };
        parameter_timer.Tick += (_, _) =>
        {
            parameter_timer.Stop();
            refresh_parameter_help();
        };
        void schedule()
        {
            parameter_timer.Stop();
            if (editor.IsLoaded && Settings.Instance.ParameterTooltip)
                parameter_timer.Start();
        }
        editor.TextArea.Caret.PositionChanged += (_, _) => schedule();
        editor.TextChanged += (_, _) => schedule();
        editor.TextArea.PreviewKeyDown += (_, e) =>
        {
            if (e.Key == Key.Escape)
            {
                parameter_timer.Stop();
                close_parameter_help();
            }
        };
        editor.GotKeyboardFocus += (_, _) => schedule();
        editor.LostKeyboardFocus += (_, _) =>
        {
            if (!editor.IsKeyboardFocusWithin)
            {
                parameter_timer.Stop();
                close_parameter_help();
            }
        };
        editor.DocumentChanged += (_, _) => { close_parameter_help(); schedule(); };
        DataContextChanged += (_, _) => { close_parameter_help(); schedule(); };
        editor.Unloaded += (_, _) => { parameter_timer.Stop(); close_parameter_help(); };
    }

    private void refresh_parameter_help()
    {
        var editor = DecompiledEditor;
        var data = displayed_data;
        if (!Settings.Instance.ParameterTooltip || data == null || !ReferenceEquals(data, mainWindow.Data) ||
            !ReferenceEquals(CurrentDecompiled, DataContext) || CurrentDecompiled == null || !editor.IsLoaded ||
            !editor.IsKeyboardFocusWithin || editor.IsReadOnly || presenting_source || !mainWindow.can_read_editor_metadata)
        {
            close_parameter_help();
            return;
        }
        try
        {
            string source = editor.Document.Text;
            string clean = NativeIdentifierScope.strip_strings_and_comments(source);
            if (!FeatherCallContext.find_call_at_caret(source, clean, editor.CaretOffset,
                out string functionName, out int openParen, out int closeParen, out int argumentIndex) ||
                !make_param_help(source, clean, data, functionName, argumentIndex, out FrameworkElement content, out int maxArgs) || maxArgs == 0)
            {
                close_parameter_help();
                return;
            }
            if (parameter_window == null || parameter_open != openParen)
            {
                close_parameter_help();
                var window = new InsightWindow(editor.TextArea)
                {
                    StartOffset = Math.Min(editor.Document.TextLength, openParen + 1),
                    EndOffset = closeParen >= 0 ? Math.Min(editor.Document.TextLength, closeParen) : editor.Document.TextLength,
                    Content = content
                };
                parameter_open = openParen;
                parameter_window = window;
                window.Closed += (_, _) =>
                {
                    if (ReferenceEquals(parameter_window, window))
                    {
                        parameter_window = null;
                        parameter_open = -1;
                    }
                };
                window.Show();
            }
            else
            {
                parameter_window.StartOffset = Math.Min(editor.Document.TextLength, openParen + 1);
                parameter_window.EndOffset = closeParen >= 0 ? Math.Min(editor.Document.TextLength, closeParen) : editor.Document.TextLength;
                parameter_window.Content = content;
            }
        }
        catch (Exception error)
        {
            System.Diagnostics.Debug.WriteLine(error);
            close_parameter_help();
        }
    }

    private bool make_param_help(string source, string clean, UndertaleData data, string functionName, int argumentIndex,
        out FrameworkElement content, out int maxArgs)
    {
        content = null;
        maxArgs = -1;
        if (string.IsNullOrEmpty(functionName) || data == null)
            return false;

        var cache = mainWindow.feather_resources;
        cache.ProjectFunctions.init(cache, data);
        if (CurrentDecompiled != null)
            cache.ProjectFunctions.cache_source(CurrentDecompiled, source);
        cache.ResourceObjectCache.TryGetValue(functionName, out var resource);
        string projectSource = null;
        bool documented = get_doc_sig(functionName, out string signature, out int minArgs, out maxArgs);
        if (!documented && !NativeIdentifierScope.try_extract_function_signature(source, clean, functionName, out signature, out _, out _))
        {
            projectSource = get_hover_function_source(data, functionName, resource as UndertaleScript);
            if (!string.IsNullOrEmpty(projectSource))
                NativeIdentifierScope.try_extract_function_signature(projectSource, NativeIdentifierScope.strip_strings_and_comments(projectSource), functionName, out signature, out _, out _);
        }
        bool hasArity = FeatherFunctionArity.find(source, clean, data, cache, functionName, documented, minArgs, maxArgs,
            () => projectSource ?? get_hover_function_source(data, functionName, resource as UndertaleScript), out minArgs, out maxArgs);
        if (signature == null && !hasArity && !cache.ProjectFunctions.GlobalFunctionNames.Contains(functionName))
            return false;
        signature ??= functionName + "(...)";
        var palette = NativeTheme.current(Settings.Instance);
        var stack = new StackPanel { Margin = new Thickness(8, 6, 8, 6), MaxWidth = 620 };
        stack.Children.Add(new TextBlock
        {
            Text = signature,
            FontFamily = new FontFamily("Consolas"),
            FontWeight = FontWeights.SemiBold,
            Foreground = NativeTheme.brush(palette.Text),
            TextWrapping = TextWrapping.Wrap
        });
        stack.Children.Add(new TextBlock
        {
            Text = FeatherCallContext.parameter_detail(signature, argumentIndex, minArgs, maxArgs),
            Margin = new Thickness(0, 3, 0, 0),
            Foreground = NativeTheme.brush(argumentIndex >= 0 && maxArgs >= 0 && argumentIndex >= maxArgs
                ? NativeTheme.color(Settings.Instance.ActiveCodeNumberColor, NativeTheme.hex(palette.Highlight)) : palette.GrayText),
            TextWrapping = TextWrapping.Wrap
        });
        if (Settings.Instance.FunctionDescriptions && FunctionDescriptionMetadata.get(functionName, out string description) && !string.IsNullOrWhiteSpace(description))
        {
            stack.Children.Add(new TextBlock
            {
                Text = description,
                Margin = new Thickness(0, 5, 0, 0),
                Foreground = NativeTheme.brush(palette.GrayText),
                FontStyle = FontStyles.Italic,
                TextWrapping = TextWrapping.Wrap,
                MaxWidth = 580
            });
        }
        content = new Border
        {
            Background = NativeTheme.brush(palette.Control),
            BorderBrush = NativeTheme.brush(palette.Border),
            BorderThickness = new Thickness(1),
            CornerRadius = new CornerRadius(3),
            Child = stack
        };
        return true;
    }

    private void close_parameter_help()
    {
        var window = parameter_window;
        parameter_window = null;
        parameter_open = -1;
        try
        {
            window?.Close();
        }
        catch
        {
        }
    }
}
