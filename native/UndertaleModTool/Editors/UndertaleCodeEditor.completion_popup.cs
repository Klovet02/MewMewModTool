using System;
using System.Collections.Generic;
using System.Collections.Specialized;
using System.Linq;
using System.Reflection;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Threading;
using ICSharpCode.AvalonEdit;
using ICSharpCode.AvalonEdit.CodeCompletion;
using ICSharpCode.AvalonEdit.Document;
using ICSharpCode.AvalonEdit.Editing;
using UndertaleModLib;
using UndertaleModLib.Models;
using static UndertaleModTool.FeatherMemberCompletion;

namespace UndertaleModTool;

public partial class UndertaleCodeEditor
{
    private CompletionWindow feather_completion;
    private readonly HashSet<string> completion_keys = new(StringComparer.OrdinalIgnoreCase);
    private static readonly Brush completion_category_brush = NativeTheme.brush(Color.FromRgb(150, 150, 156));
    private static readonly Dictionary<string, Brush> completion_brush_cache = new(StringComparer.OrdinalIgnoreCase);

    private sealed class FeatherCompletionData : ICompletionData
    {
        private readonly UndertaleCodeEditor owner;
        private readonly TextEditor editor;
        private readonly UndertaleData data;
        private readonly string category;
        private readonly string detail;
        private readonly FeatherSnippets.MewMewSnippetDefinition snippet;
        private readonly UndertaleCode code;
        private readonly TextDocument document;
        private readonly long generation;
        private readonly long revision;
        private object description;
        private bool descriptionBuilt;

        public string Text { get; }
        public object Content { get; }
        public object Description
        {
            get
            {
                if (!valid())
                    return null;
                if (!descriptionBuilt)
                {
                    description = owner.completion_description(editor, data, Text, category, detail);
                    descriptionBuilt = true;
                }
                return description;
            }
        }
        public ImageSource Image => null;
        public double Priority { get; }

        internal FeatherCompletionData(UndertaleCodeEditor owner, TextEditor editor, UndertaleData data, AutocompleteCandidate candidate, double priority)
        {
            this.owner = owner;
            this.editor = editor;
            this.data = data;
            code = owner.CurrentDecompiled;
            document = editor.Document;
            generation = mainWindow.feather_resources.Generation;
            revision = data.compilation_revision;
            category = candidate.Category;
            detail = candidate.Detail;
            snippet = candidate.Snippet;
            Text = candidate.Name;
            Priority = priority;
            var row = new TextBlock { VerticalAlignment = VerticalAlignment.Center };
            row.Inlines.Add(new System.Windows.Documents.Run(Text)
            {
                Foreground = completion_brush(category)
            });
            row.Inlines.Add(new System.Windows.Documents.Run("  " + completion_category_label(category))
            {
                Foreground = completion_category_brush,
                FontSize = 10
            });
            Content = row;
        }

        private bool valid()
        {
            if (!owner.autocomplete_valid(data) || !ReferenceEquals(owner.CurrentDecompiled, code) || !ReferenceEquals(editor.Document, document) ||
                (category == "Global variable" && !Settings.Instance.autocomplete_global_variables))
                return false;
            var cache = mainWindow.feather_resources;
            cache.init(data);
            return cache.Generation == generation && data.compilation_revision == revision;
        }

        public void Complete(TextArea textArea, ISegment completionSegment, EventArgs insertionRequestEventArgs)
        {
            if (!valid())
                return;
            feather_completion_ranking.remember(Text, category);
            if (snippet != null)
            {
                owner.insert_snippet(completionSegment.Offset, completionSegment.Length, snippet);
                return;
            }
            textArea.Document.Replace(completionSegment.Offset, completionSegment.Length, Text);
        }
    }

    private void show_completion(UndertaleData data, string prefix, List<AutocompleteCandidate> candidates, bool member)
    {
        close_completion();
        var editor = DecompiledEditor;
        if (editor?.Document == null || candidates == null || candidates.Count == 0)
            return;
        close_feather_hover();
        var window = new CompletionWindow(editor.TextArea);
        apply_completion_chrome(window);
        window.StartOffset = editor.CaretOffset - (prefix?.Length ?? 0);
        window.MinWidth = member ? 390 : 360;
        window.MaxHeight = member ? 320 : 300;
        window.Height = Math.Min(member ? 300 : 280, Math.Max(72, (Math.Min(candidates.Count, member ? 11 : 10) * 22) + (member ? 30 : 28)));
        var neutralSelection = NativeTheme.brush(Color.FromRgb(86, 86, 92));
        window.Resources[SystemColors.HighlightBrushKey] = neutralSelection;
        window.Resources[SystemColors.InactiveSelectionHighlightBrushKey] = neutralSelection;
        window.Resources[SystemColors.HighlightTextBrushKey] = Brushes.White;
        if (window.CompletionList?.ListBox is { } completionListBox)
        {
            completionListBox.MinHeight = 0;
            completionListBox.MaxHeight = Math.Min(member ? 260 : 240, Math.Max(44, Math.Min(candidates.Count, member ? 11 : 10) * 22));
            completionListBox.Resources[SystemColors.HighlightBrushKey] = neutralSelection;
            completionListBox.Resources[SystemColors.InactiveSelectionHighlightBrushKey] = neutralSelection;
            completionListBox.Resources[SystemColors.HighlightTextBrushKey] = Brushes.White;
        }
        foreach (var candidate in candidates)
        {
            double priority = feather_completion_ranking.rank(candidate.Name, candidate.Category, prefix, candidate.Snippet != null);
            window.CompletionList.CompletionData.Add(new FeatherCompletionData(this, editor, data, candidate, priority));
            completion_keys.Add(candidate.Name);
        }
        INotifyCollectionChanged items = null;
        bool empty_check_queued = false;
        NotifyCollectionChangedEventHandler check_empty = (_, _) =>
        {
            if (empty_check_queued)
                return;
            empty_check_queued = true;
            window.Dispatcher.BeginInvoke(new Action(() =>
            {
                empty_check_queued = false;
                if (ReferenceEquals(feather_completion, window) && window.CompletionList.ListBox.Items.Count == 0)
                    close_completion(scoped_pending);
            }), DispatcherPriority.Background);
        };
        window.Loaded += (_, _) =>
        {
            if (window.CompletionList.ListBox == null || items != null)
                return;
            items = window.CompletionList.ListBox.Items as INotifyCollectionChanged;
            if (items != null)
                items.CollectionChanged += check_empty;
            check_empty(null, null);
        };
        window.Closed += (_, _) =>
        {
            if (items != null)
                items.CollectionChanged -= check_empty;
            if (ReferenceEquals(feather_completion, window))
            {
                feather_completion = null;
                clear_completion_context();
            }
        };
        feather_completion = window;
        completion_project = data;
        completion_code = CurrentDecompiled;
        completion_document = editor.Document;
        completion_revision = data.compilation_revision;
        completion_generation = mainWindow.feather_resources.Generation;
        enable_completion_mouse(window);
        window.Show();
    }

    private void clear_completion_context(bool preserve_scope = false)
    {
        completion_tab_held = false;
        if (!preserve_scope)
        {
            member_request++;
            scoped_key = null;
            scoped_pending = false;
            scoped_candidates = null;
        }
        completion_expression = null;
        completion_project = null;
        completion_code = null;
        completion_document = null;
        completion_keys.Clear();
    }

    private void close_completion() => close_completion(false);

    private void close_completion(bool preserve_scope)
    {
        var window = feather_completion;
        feather_completion = null;
        clear_completion_context(preserve_scope);
        if (window == null)
            return;
        if (window.CompletionList?.ListBox is { } completionListBox)
        {
            completionListBox.SelectedIndex = -1;
            completionListBox.ToolTip = null;
        }
        try
        {
            window.Close();
        }
        catch
        {
        }
    }

    private static ICSharpCode.AvalonEdit.CodeCompletion.ICompletionData item_at_mouse(
        ListBox list, object source)
    {
        DependencyObject current = source as DependencyObject;
        while (current != null && !ReferenceEquals(current, list))
        {
            if (current is ListBoxItem row)
                return ReferenceEquals(ItemsControl.ItemsControlFromItemContainer(row), list)
                    ? row.Content as ICSharpCode.AvalonEdit.CodeCompletion.ICompletionData
                    : null;
            current = current is Visual || current is System.Windows.Media.Media3D.Visual3D
                ? VisualTreeHelper.GetParent(current)
                : LogicalTreeHelper.GetParent(current);
        }
        return null;
    }

    private static void enable_completion_mouse(
        ICSharpCode.AvalonEdit.CodeCompletion.CompletionWindow window)
    {
        var completion = window?.CompletionList;
        var list = completion?.ListBox;
        if (list == null)
            return;

        ICSharpCode.AvalonEdit.CodeCompletion.ICompletionData pressedItem = null;
        Point? previousMouseScreenPosition = null;
        window.Loaded += (_, _) =>
        {
            if (PresentationSource.FromVisual(list) != null)
                previousMouseScreenPosition = list.PointToScreen(Mouse.GetPosition(list));
        };
        list.AddHandler(UIElement.MouseMoveEvent, new MouseEventHandler((_, e) =>
        {
            if (PresentationSource.FromVisual(list) == null)
                return;
            Point currentMouseScreenPosition = list.PointToScreen(e.GetPosition(list));
            if (previousMouseScreenPosition is not Point previous)
            {
                previousMouseScreenPosition = currentMouseScreenPosition;
                return;
            }
            if (Math.Abs(currentMouseScreenPosition.X - previous.X) < 1 &&
                Math.Abs(currentMouseScreenPosition.Y - previous.Y) < 1)
                return;
            previousMouseScreenPosition = currentMouseScreenPosition;
            var item = item_at_mouse(list, e.OriginalSource);
            if (item != null && !ReferenceEquals(completion.SelectedItem, item))
                completion.SelectedItem = item;
        }), true);
        list.AddHandler(Mouse.PreviewMouseDownEvent,
            new MouseButtonEventHandler((_, e) =>
            {
                if (e.ChangedButton == MouseButton.Left)
                    pressedItem = item_at_mouse(list, e.OriginalSource);
            }), true);
        list.AddHandler(Mouse.PreviewMouseUpEvent,
            new MouseButtonEventHandler((_, e) =>
            {
                if (e.ChangedButton != MouseButton.Left)
                    return;
                var item = item_at_mouse(list, e.OriginalSource);
                var pressed = pressedItem;
                pressedItem = null;
                if (!window.IsVisible || item == null || !ReferenceEquals(item, pressed))
                    return;
                completion.SelectedItem = item;
                e.Handled = true;
                completion.RequestInsertion(e);
            }), true);
    }

    private static void apply_completion_chrome(ICSharpCode.AvalonEdit.CodeCompletion.CompletionWindow window)
    {
        if (window == null)
            return;

        try
        {
            var field = typeof(ICSharpCode.AvalonEdit.CodeCompletion.CompletionWindow)
                .GetField("toolTip", BindingFlags.NonPublic | BindingFlags.Instance);
            if (field?.GetValue(window) is ToolTip tip)
                ApplyFeatherToolTipChrome(tip);
        }
        catch
        {
        }
    }

    private static void reset_completion_filter(ICSharpCode.AvalonEdit.CodeCompletion.CompletionList list)
    {
        if (list == null)
            return;
        try
        {
            Type type = list.GetType();
            type.GetField("currentText", BindingFlags.NonPublic | BindingFlags.Instance)?.SetValue(list, null);
            type.GetField("currentList", BindingFlags.NonPublic | BindingFlags.Instance)?.SetValue(list, null);
        }
        catch
        {
        }
    }

    private object completion_description(TextEditor editor, UndertaleData data, string name, string category, string detail = null)
    {
        try
        {
            HoverInfo info = null;

            if ((category == "Function" || category == "Asset.GMScript") &&
                (make_fn_hover(data, editor.Text, name, Math.Max(0, editor.CaretOffset - 1), find_hover_resource(data, name).Resource as UndertaleScript, find_hover_resource(data, name).Id) is HoverInfo functionInfo))
            {
                info = functionInfo;
            }
            else if ((category == "BuiltIn.Variable" || category == "Member.Builtin") &&
                     (make_builtin_var_hover(data, name) is HoverInfo builtinInfo))
            {
                info = builtinInfo;
            }
            else if (category != null && category.StartsWith("Asset.", StringComparison.Ordinal))
            {
                var (resource, assetType, id) = find_hover_resource(data, name);
                UndertaleSprite sprite = sprite_preview.associated_sprite(resource);
                string assetId = id >= 0 ? "\nAsset ID: " + id : "";
                string objectDescription = "";
                if (Settings.Instance.ObjectDescriptions && resource is UndertaleGameObject &&
                    ObjectDescriptionMetadata.get(name, out string describedObject))
                    objectDescription = "\n" + describedObject;

                info = new HoverInfo
                {
                    Text = name + "\n" + (assetType ?? category) + assetId + objectDescription,
                    Sprite = sprite,
                    AccentHex = (NativeTheme.editor_color(Settings.Instance, "#FF8080", "#CC7A7A", "#8BE9FD")),
                    AccentToken = name
                };
            }
            else if (category == "Global variable")
            {
                info = global_hover(data, name) ?? new HoverInfo
                {
                    Header = "global." + name,
                    Kind = "Global variable",
                    AccentHex = NativeTheme.editor_color(Settings.Instance, CodeColorDefaults.GlobalVariable, "#113C77", "#FFB86C"),
                    AccentToken = "global." + name,
                    IsGlobalVariable = true
                };
            }
            else if (category == "Local")
            {
                info = new HoverInfo
                {
                    Text = name + "\nLocal variable",
                    AccentHex = Settings.Instance.ActiveCodeArgumentColor,
                    AccentToken = name
                };
            }
            else if (category == "Constant")
            {
                info = new HoverInfo
                {
                    Text = name + "\nConstant",
                    AccentHex = Settings.Instance.ActiveCodeConstantColor,
                    AccentToken = name
                };
            }
            else if (category == "Keyword")
            {
                info = new HoverInfo
                {
                    Text = name + "\nGML keyword",
                    AccentHex = Settings.Instance.ActiveCodeKeywordColor,
                    AccentToken = name
                };
            }
            else if (category == "Snippet")
            {
                var snippet = FeatherSnippets.definitions().FirstOrDefault(x => x.Prefix.Equals(name, StringComparison.OrdinalIgnoreCase));
                string snippetText = snippet == null ? "GML code snippet" : snippet.Name + " - " + snippet.Description;
                info = new HoverInfo
                {
                    Text = name + "\nSnippet\n" + snippetText,
                    AccentHex = Settings.Instance.ActiveCodeKeywordColor,
                    AccentToken = name
                };
            }
            else if (!string.IsNullOrWhiteSpace(detail))
            {
                string accent = category switch
                {
                    "Member.Method" => (NativeTheme.editor_color(Settings.Instance, "#FFB871", "#990000", "#50FA7B")),
                    "Member.Builtin" => (NativeTheme.editor_color(Settings.Instance, "#58E35A", "#B20000", "#8BE9FD")),
                    "Member.Variable" => Settings.Instance.ActiveCodeIdentifierColor,
                    _ => Settings.Instance.ActiveCodeIdentifierColor
                };
                info = new HoverInfo
                {
                    Text = detail,
                    AccentHex = accent,
                    AccentToken = name
                };
            }
            else
            {
                info = new HoverInfo
                {
                    Text = name + "\n" + (category ?? "Identifier"),
                    AccentHex = Settings.Instance.ActiveCodeIdentifierColor,
                    AccentToken = name
                };
            }

            return make_tooltip(info);
        }
        catch
        {
            return category ?? name;
        }
    }

    private static Brush completion_brush(string category)
    {
        string color = category switch
        {
            "Function" or "Asset.GMScript" or "Member.Method" => (NativeTheme.editor_color(Settings.Instance, "#FFB871", "#990000", "#50FA7B")),
            "BuiltIn.Variable" or "Member.Builtin" => (NativeTheme.editor_color(Settings.Instance, "#58E35A", "#B20000", "#8BE9FD")),
            "Local" => Settings.Instance.ActiveCodeArgumentColor,
            "Global variable" => NativeTheme.editor_color(Settings.Instance, CodeColorDefaults.GlobalVariable, "#113C77", "#FFB86C"),
            "Constant" or "Enum" or "Enum.Member" => Settings.Instance.ActiveCodeConstantColor,
            "Macro" => Settings.Instance.ActiveCodeKeywordColor,
            "Keyword" or "Snippet" => Settings.Instance.ActiveCodeKeywordColor,
            "Member.Variable" => Settings.Instance.ActiveCodeIdentifierColor,
            _ when category != null && category.StartsWith("Asset.", StringComparison.Ordinal) => (NativeTheme.editor_color(Settings.Instance, "#FF8080", "#CC7A7A", "#8BE9FD")),
            _ => Settings.Instance.ActiveCodeIdentifierColor
        };

        string key = (category ?? string.Empty) + "\0" + (color ?? string.Empty);
        if (completion_brush_cache.TryGetValue(key, out var cached))
            return cached;

        Color fallback = category switch
        {
            "Function" or "Asset.GMScript" or "Member.Method" => Color.FromRgb(0xFF, 0xB8, 0x71),
            "BuiltIn.Variable" or "Member.Builtin" => Color.FromRgb(0x58, 0xE3, 0x5A),
            "Local" => Color.FromRgb(0xFF, 0xF8, 0x99),
            "Global variable" => Color.FromRgb(0xF9, 0x7B, 0xF9),
            "Constant" or "Enum" or "Enum.Member" => Color.FromRgb(0xFF, 0x80, 0x80),
            "Macro" => Color.FromRgb(0xF9, 0xB4, 0x6F),
            "Keyword" or "Snippet" => Color.FromRgb(0xF9, 0xB4, 0x6F),
            _ when category != null && category.StartsWith("Asset.", StringComparison.Ordinal) => Color.FromRgb(0xFF, 0x80, 0x80),
            _ => Color.FromRgb(0xB2, 0xB1, 0xFF)
        };

        var brush = NativeTheme.brush(NativeTheme.color(color, $"#{fallback.R:X2}{fallback.G:X2}{fallback.B:X2}"));
        completion_brush_cache[key] = brush;
        if (completion_brush_cache.Count > 64)
        {
            foreach (string stale in completion_brush_cache.Keys.Take(completion_brush_cache.Count - 48).ToList())
                completion_brush_cache.Remove(stale);
        }
        return brush;
    }

    private static string completion_category_label(string category)
    {
        return category switch
        {
            "Asset.GMObject" => "object",
            "Asset.GMSprite" => "sprite",
            "Asset.GMSound" => "sound",
            "Asset.GMRoom" => "room",
            "Asset.GMScript" or "Function" => "function",
            "Member.Method" => "method",
            "Member.Variable" => member_popup.VariableLabel,
            "Member.Builtin" => "built-in",
            "Local" => "local",
            "Global variable" => "Global variable",
            "BuiltIn.Variable" => "built-in variable",
            "Constant" => "constant",
            "Enum" => "enum",
            "Enum.Member" => "enum member",
            "Macro" => "macro",
            "Keyword" => "keyword",
            "Snippet" => "snippet",
            "Asset.GMShader" => "shader",
            "Asset.GMFont" => "font",
            "Asset.GMPath" => "path",
            "Asset.GMTimeline" => "timeline",
            "Asset.GMSequence" => "sequence",
            "Asset.GMAnimCurve" => "anim curve",
            _ => "asset"
        };
    }
}
