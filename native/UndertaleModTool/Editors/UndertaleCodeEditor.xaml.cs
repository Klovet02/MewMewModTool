using ICSharpCode.AvalonEdit;
using ICSharpCode.AvalonEdit.Document;
using ICSharpCode.AvalonEdit.Editing;
using ICSharpCode.AvalonEdit.Folding;
using ICSharpCode.AvalonEdit.Highlighting;
using ICSharpCode.AvalonEdit.Highlighting.Xshd;
using ICSharpCode.AvalonEdit.Rendering;
using ICSharpCode.AvalonEdit.Search;
using Newtonsoft.Json;
using System;
using System.Collections;
using System.Collections.Generic;
using System.ComponentModel;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Runtime.Versioning;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Data;
using System.Windows.Documents;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Media.TextFormatting;
using System.Windows.Navigation;
using System.Windows.Shell;
using System.Windows.Threading;
using System.Xml;
using UndertaleModLib;
using UndertaleModLib.Compiler;
using UndertaleModLib.Decompiler;
using UndertaleModLib.Models;
using UndertaleModLib.Project;
using Input = System.Windows.Input;

namespace UndertaleModTool
{
    /// <summary>
    /// Logika interakcji dla klasy UndertaleCodeEditor.xaml
    /// </summary>
    [SupportedOSPlatform("windows7.0")]
    public partial class UndertaleCodeEditor : DataUserControl
    {
        private static readonly MainWindow mainWindow = Application.Current.MainWindow as MainWindow;

        private UndertaleData displayed_data;
        private FoldingManager folding_manager;
        private DispatcherTimer folding_timer;
        private bool foldings_dirty = true;
        private bool folding_enabled;
        private UndertaleCode folding_code;
        private bool changing_code_mode;
        private DateTime folding_chord_deadline;
        private string last_clean_source;
        private bool unvalidated_stored_source;
        internal string parameter_diagnostic_baseline => DecompiledChanged && ReferenceEquals(CurrentDecompiled, DataContext) &&
            ReferenceEquals(displayed_data, mainWindow.Data) ? last_clean_source : null;
        private RainbowTransformer rainbow_transformer;
        private gmlive_dim_transformer gmlive_dim_transformer;
        private GmlViewRenderer view_renderer;
        private FeatherEditorDiagnostics feather_diagnostics;
        private bool showing_history;

        internal bool can_show_history => IsLoaded && !has_pending_work && !DecompiledEditor.IsReadOnly &&
            CurrentDecompiled?.ParentEntry == null && CurrentDecompiled != null &&
            ReferenceEquals(DataContext, CurrentDecompiled) && ReferenceEquals(displayed_data, mainWindow.Data);

        internal void show_history()
        {
            if (!can_show_history || showing_history)
                return;
            UndertaleCode original = CurrentDecompiled;
            showing_history = true;
            try
            {
                LocalCodeHistoryWindow.show(mainWindow, CurrentDecompiled, () => DecompiledEditor.Text,
                    source =>
                    {
                        if (!can_show_history || !ReferenceEquals(CurrentDecompiled, original))
                            return;
                        DecompiledEditor.Document.BeginUpdate();
                        try
                        {
                            update_source_document(source);
                        }
                        finally
                        {
                            DecompiledEditor.Document.EndUpdate();
                        }
                        DecompiledEditor.Select(0, 0);
                        DecompiledEditor.CaretOffset = 0;
                    });
            }
            finally
            {
                showing_history = false;
                DecompiledEditor.Focus();
            }
        }

        internal void refresh_native_editor_settings()
        {
            DecompiledEditor.Document.UndoStack.SizeLimit = Settings.Instance.UndoRedoStackLimit < 0 ?
                int.MaxValue : Settings.Instance.UndoRedoStackLimit;
            foldings_dirty = true;
            DisassemblyEditor.Document.UndoStack.SizeLimit = DecompiledEditor.Document.UndoStack.SizeLimit;
            refresh_foldings(false);
            var settings = Settings.Instance;
            DecompiledEditor.Options.IndentationSize = Math.Clamp(settings.CodeTabSize, 1, 16);
            DecompiledEditor.Options.ConvertTabsToSpaces = settings.CodeTabType != "Tab";
            DecompiledEditor.Options.EnableTextDragDrop = settings.code_drag_drop;
            DecompiledEditor.Options.AllowScrollBelowDocument = settings.CodeOverscroll;
            DecompiledEditor.Options.ShowSpaces = settings.CodeWhitespace;
            DecompiledEditor.Options.ShowTabs = settings.CodeWhitespace;
            if (!settings.CodeAllowOverwriteMode)
                DecompiledEditor.TextArea.OverstrikeMode = false;
            view_renderer?.RefreshGmlViewHighlights();
            DecompiledEditor.TextArea.TextView.Redraw();
            refresh_code_tabs();
            feather_diagnostics?.refresh(true);
            close_feather_hover();
            close_parameter_help();
        }

        private void refresh_code_tabs()
        {
            bool show = Settings.Instance.CodeShowDisassemblyTab;
            if (!show && DisassemblyTab.IsSelected && !changing_code_mode)
                CodeModeTabs.SelectedItem = DecompiledTab;
            apply_code_tab_visibility();
        }

        private void apply_code_tab_visibility()
        {
            bool show = Settings.Instance.CodeShowDisassemblyTab || DisassemblyTab.IsSelected ||
                DisassemblyChanged || changing_code_mode;
            DisassemblyTab.Visibility = show ? Visibility.Visible : Visibility.Collapsed;
            if (MainWindow.FindVisualChild<TabPanel>(CodeModeTabs) is TabPanel panel)
                panel.Visibility = show ? Visibility.Visible : Visibility.Collapsed;
        }
        private static readonly System.Runtime.CompilerServices.ConditionalWeakTable<UndertaleData, loc_comments>
            localization_projections = new();
        private localization_files.snapshot pizza_localization;
        private Dictionary<string, string> gettext_json_snapshot;
        internal static (UndertaleCode Code, CodeTabState State) OverriddenSourceState;
        private (UndertaleCode Code, CodeTabState State) pending_source_state;
        private (UndertaleCode Code, CodeEditorViewport Viewport) pending_split_disassembly;

        internal bool has_pending_work => (compile_task != null && !compile_task.IsCompleted) ||
            !decompile_task.IsCompleted;

        internal UndertaleCode dirty_code => DecompiledChanged ? CurrentDecompiled :
            DisassemblyChanged ? CurrentDisassembled : null;
        private UndertaleData disassembly_data;
        private bool presenting_source;
        private Task<bool> compile_task;
        private Task decompile_task = Task.CompletedTask;
        internal Task pending_decompile => decompile_task;
        internal Task<bool> pending_compile => compile_task ?? Task.FromResult(true);
        private UndertaleCode decompile_target;
        private UndertaleData decompile_data;
        private long decompile_generation;

        public UndertaleCode CurrentDisassembled = null;
        public UndertaleCode CurrentDecompiled = null;
        public List<string> CurrentLocals = new();

        public bool DecompiledFocused = false;
        public bool DecompiledChanged = false;
        public bool DecompiledYet = false;
        public bool DecompiledSkipped = false;
        public SearchPanel DecompiledSearchPanel;
        public static (int Line, int Column, double ScrollPos) OverriddenDecompPos { get; set; }

        public bool DisassemblyFocused = false;
        public bool DisassemblyChanged = false;
        public bool DisassembledYet = false;
        public bool DisassemblySkipped = false;
        public SearchPanel DisassemblySearchPanel;
        public static (int Line, int Column, double ScrollPos) OverriddenDisasmPos { get; set; }

        public static RoutedUICommand Compile = new RoutedUICommand("Compile code", "Compile", typeof(UndertaleCodeEditor));

        private static readonly Dictionary<string, UndertaleNamedResource> NamedObjDict = new();
        private static readonly Dictionary<string, UndertaleNamedResource> ScriptsDict = new();
        private static readonly Dictionary<string, UndertaleNamedResource> FunctionsDict = new();
        private static readonly Dictionary<string, UndertaleNamedResource> CodeDict = new();

        private static double LastZoomFontSize = 14;
        public double ZoomFontSize = LastZoomFontSize;
        public static double OverriddenZoomFontSize = 0;

        public enum CodeEditorTab
        {
            Unknown,
            Disassembly,
            Decompiled
        }
        public static CodeEditorTab EditorTab { get; set; } = CodeEditorTab.Unknown;

        internal bool split_secondary;
        internal bool room_mini;

        internal void detach_split_secondary()
        {
            if (DataContext is UndertaleCode code)
                code.PropertyChanged -= OnCodePropertyChanged;
            DataContext = null;
        }

        internal void resume_split_primary() => FillInCodeViewer(true);

        private void attach_obj_nav()
        {
            if (CodeNameReference.Content is not Grid host)
                return;
            Button nativeButton = host.Children.OfType<Button>()
                .FirstOrDefault(button => Grid.GetColumn(button) == 1);
            if (nativeButton == null)
                return;

            var arrow = new System.Windows.Shapes.Path
            {
                Data = Geometry.Parse("M 2,12 L 12,2 M 6,2 L 12,2 L 12,8"),
                Width = 14,
                Height = 14,
                Stretch = Stretch.Uniform,
                StrokeThickness = 1.7,
                StrokeStartLineCap = PenLineCap.Round,
                StrokeEndLineCap = PenLineCap.Round,
                StrokeLineJoin = PenLineJoin.Round,
                SnapsToDevicePixels = true
            };
            arrow.SetBinding(System.Windows.Shapes.Shape.StrokeProperty,
                new Binding("Foreground")
                {
                    RelativeSource = new RelativeSource(RelativeSourceMode.FindAncestor,
                        typeof(Button), 1)
                });

            var open = new ButtonDark
            {
                Content = arrow,
                ToolTip = "Open referenced object",
                Width = 25,
                Height = 22,
                Padding = new Thickness(2, 0, 2, 0),
                Visibility = Visibility.Collapsed
            };
            Grid.SetColumn(open, 1);
            host.Children.Add(open);

            UndertaleGameObject find_owner()
            {
                if (mainWindow.Data is not UndertaleData data || DataContext is not UndertaleCode code ||
                    data.Code?.Contains(code) != true)
                    return null;
                string owner = mainWindow.feather_resources.find_owner(data, code.Name?.Content);
                return string.IsNullOrEmpty(owner) ? null : data.GameObjects?.ByName(owner);
            }

            void refresh()
            {
                bool hasObject = find_owner() != null;
                nativeButton.Visibility = hasObject ? Visibility.Collapsed : Visibility.Visible;
                open.Visibility = hasObject ? Visibility.Visible : Visibility.Collapsed;
            }

            open.Click += (_, _) =>
            {
                if (find_owner() is UndertaleGameObject gameObject)
                    mainWindow.ChangeSelection(gameObject, false);
            };
            DataContextChanged += (_, _) => refresh();
            Loaded += (_, _) => refresh();
            Dispatcher.BeginInvoke(new Action(refresh), DispatcherPriority.Loaded);
        }

        public UndertaleCodeEditor()
        {
            InitializeComponent();
            foreach (var scroll_editor in new[] { DecompiledEditor, DisassemblyEditor })
                smooth_scroll.init_code(this, scroll_editor);
            DecompiledEditor.GotKeyboardFocus += (_, _) => mainWindow.remember_menu_editor(this);
            init_scoped_rename();
            CodeNameReference.ApplyEditableName();
            attach_obj_nav();
            if (Settings.Instance.CodeEditorFontSize > 0)
                ZoomFontSize = Settings.Instance.CodeEditorFontSize;

            // Decompiled editor styling and functionality
            DecompiledSearchPanel = SearchPanel.Install(DecompiledEditor.TextArea);
            DecompiledSearchPanel.LostFocus += SearchPanel_LostFocus;
            DecompiledSearchPanel.Loaded += (_, _) => ApplySearchPanelPalette(DecompiledSearchPanel, NativeTheme.current(Settings.Instance));
            DecompiledSearchPanel.MarkerBrush = new SolidColorBrush(Color.FromRgb(90, 90, 90));
            DecompiledSearchPanel.FontSize = 14;
            DecompiledEditor.FontSize = ZoomFontSize;

            using (Stream stream = this.GetType().Assembly.GetManifestResourceStream("UndertaleModTool.Resources.GML.xshd"))
            {
                using (var reader = NativeTheme.gml_highlighting_reader(stream, Settings.Instance))
                {
                    DecompiledEditor.SyntaxHighlighting = HighlightingLoader.Load(reader, HighlightingManager.Instance);
                    var def = DecompiledEditor.SyntaxHighlighting;
                    if (mainWindow.Data?.GeneralInfo?.Major < 2)
                    {
                        foreach (var span in def.MainRuleSet.Spans)
                        {
                            string expr = span.StartExpression.ToString();
                            if (expr == "\"" || expr == "'")
                            {
                                span.RuleSet.Spans.Clear();
                            }
                        }
                    }
                    // This was an attempt to only highlight
                    // GMS 2.3+ keywords if the game is
                    // made in such a version.
                    // However despite what StackOverflow
                    // says, this isn't working so it's just
                    // hardcoded in the XML for now
                    /*
                    if(mainWindow.Data.IsVersionAtLeast(2, 3))
                    {
                        HighlightingColor color = null;
                        foreach (var rule in def.MainRuleSet.Rules)
                        {
                            if (rule.Regex.IsMatch("if"))
                            {
                                color = rule.Color;
                                break;
                            }
                        }
                        if (color != null)
                        {
                            string[] keywords =
                            {
                                "new",
                                "function",
                                "keywords"
                            };
                            var rule = new HighlightingRule();
                            var regex = String.Format(@"\b(?>{0})\b", String.Join("|", keywords));

                            rule.Regex = new Regex(regex);
                            rule.Color = color;

                            def.MainRuleSet.Rules.Add(rule);
                        }
                    }*/
                }
            }

            view_renderer = new GmlViewRenderer(DecompiledEditor);
            DecompiledEditor.TextArea.TextView.BackgroundRenderers.Add(view_renderer);
            FunnyFeather.init(DecompiledEditor);
            feather_diagnostics = new FeatherEditorDiagnostics(DecompiledEditor,
                () => ReferenceEquals(displayed_data, mainWindow.Data) ? displayed_data : null,
                () => ReferenceEquals(CurrentDecompiled, DataContext) ? CurrentDecompiled : null,
                () => mainWindow.can_read_editor_metadata, () => parameter_diagnostic_baseline);
            feather_diagnostics.attach_ui(() => mainWindow.show_feather_diagnostics(null, null, this));
            attach_feather_hover();
            attach_autocomplete();
            attach_event_selector();
            attach_param_help();
            attach_face_picker();
            attach_dlg_overflow();

            var editor = DecompiledEditor;
            editor.TextArea.TextEntering += (_, e) =>
            {
                if (e.Handled || !Settings.Instance.AutoClosePairs || editor.IsReadOnly || string.IsNullOrEmpty(e.Text) || e.Text.Length != 1 || editor.SelectionLength != 0)
                    return;

                char typed = e.Text[0];
                int caret = editor.CaretOffset;

                if (typed == ')')
                {
                    if (caret < editor.Document.TextLength && editor.Document.GetCharAt(caret) == ')')
                    {
                        editor.CaretOffset = caret + 1;
                        e.Handled = true;
                    }
                    return;
                }

                if (typed == '"')
                {
                    if (caret < editor.Document.TextLength && editor.Document.GetCharAt(caret) == '"')
                    {
                        editor.CaretOffset = caret + 1;
                        e.Handled = true;
                        return;
                    }

                    editor.Document.Insert(caret, "\"\"");
                    editor.CaretOffset = caret + 1;
                    e.Handled = true;
                    return;
                }

                if (typed == '(')
                {
                    editor.Document.Insert(caret, "()");
                    editor.CaretOffset = caret + 1;
                    e.Handled = true;
                }
            };

            editor.TextArea.PreviewKeyDown += (_, e) =>
            {
                if (e.Handled || !Settings.Instance.AutoClosePairs || editor.IsReadOnly || e.Key != Key.Back || editor.SelectionLength != 0)
                    return;

                int caret = editor.CaretOffset;
                if (caret <= 0 || caret >= editor.Document.TextLength)
                    return;

                char left = editor.Document.GetCharAt(caret - 1);
                char right = editor.Document.GetCharAt(caret);
                if (!((left == '(' && right == ')') || (left == '"' && right == '"')))
                    return;

                editor.Document.Remove(caret - 1, 2);
                editor.CaretOffset = caret - 1;
                e.Handled = true;
            };

            editor.TextArea.PreviewKeyDown += (_, e) =>
            {
                if (e.Handled || editor.IsReadOnly || editor.SelectionLength != 0 ||
                    (e.Key != Key.Enter && e.Key != Key.Return) ||
                    (Keyboard.Modifiers & (ModifierKeys.Control | ModifierKeys.Alt)) != 0)
                    return;

                try
                {
                    if (Settings.Instance.CodeAutoExtendComments && extend_comment(editor))
                        e.Handled = true;
                }
                catch
                {
                }
            };

            editor.TextArea.PreviewKeyDown += (_, e) =>
            {
                if (e.Handled || editor.IsReadOnly || editor.SelectionLength != 0 || e.Key != Key.Back || Keyboard.Modifiers != ModifierKeys.None)
                    return;
                if (handle_gm_backspace(editor))
                    e.Handled = true;
            };

            auto_indent(editor);

            TextArea textArea = DecompiledEditor.TextArea;
            textArea.TextView.ElementGenerators.Add(new NumberGenerator(this, textArea));
            textArea.TextView.ElementGenerators.Add(new NameGenerator(this, textArea));

            textArea.TextView.Options.HighlightCurrentLine = true;
            textArea.TextView.CurrentLineBackground = new SolidColorBrush(Color.FromRgb(60, 60, 60));
            textArea.TextView.CurrentLineBorder = new Pen() { Thickness = 0 };

            DecompiledEditor.Document.TextChanged += (s, e) =>
            {
                foldings_dirty = true;
                if (presenting_source)
                    return;
                DecompiledFocused = true;
                DecompiledChanged = true;
                schedule_foldings();
            };

            textArea.SelectionBrush = new SolidColorBrush(Color.FromRgb(100, 100, 100));
            textArea.SelectionForeground = null;
            textArea.SelectionBorder = null;
            textArea.SelectionCornerRadius = 0;

            folding_manager = FoldingManager.Install(DecompiledEditor.TextArea);
            folding_timer = new DispatcherTimer(DispatcherPriority.Background)
            {
                Interval = TimeSpan.FromMilliseconds(900)
            };
            folding_timer.Tick += (_, _) =>
            {
                folding_timer.Stop();
                if (!presenting_source && !has_pending_work)
                    refresh_foldings(false);
                else if (IsLoaded)
                    folding_timer.Start();
            };
            DecompiledEditor.PreviewKeyDown += folding_key_down;
            DecompiledEditor.Document.UndoStack.SizeLimit = Settings.Instance.UndoRedoStackLimit < 0 ?
                int.MaxValue : Settings.Instance.UndoRedoStackLimit;
            DisassemblyEditor.Document.UndoStack.SizeLimit = DecompiledEditor.Document.UndoStack.SizeLimit;

            // Disassembly editor styling and functionality
            DisassemblySearchPanel = SearchPanel.Install(DisassemblyEditor.TextArea);
            DisassemblySearchPanel.LostFocus += SearchPanel_LostFocus;
            DisassemblySearchPanel.Loaded += (_, _) => ApplySearchPanelPalette(DisassemblySearchPanel, NativeTheme.current(Settings.Instance));
            DisassemblySearchPanel.MarkerBrush = new SolidColorBrush(Color.FromRgb(90, 90, 90));
            DisassemblySearchPanel.FontSize = 14;
            DisassemblyEditor.FontSize = ZoomFontSize;

            using (Stream stream = this.GetType().Assembly.GetManifestResourceStream("UndertaleModTool.Resources.VMASM.xshd"))
            {
                using (var reader = NativeTheme.gml_highlighting_reader(stream, Settings.Instance, true))
                {
                    DisassemblyEditor.SyntaxHighlighting = HighlightingLoader.Load(reader, HighlightingManager.Instance);
                }
            }

            textArea = DisassemblyEditor.TextArea;
            textArea.TextView.ElementGenerators.Add(new NameGenerator(this, textArea));

            textArea.TextView.Options.HighlightCurrentLine = true;
            textArea.TextView.CurrentLineBackground = new SolidColorBrush(Color.FromRgb(60, 60, 60));
            textArea.TextView.CurrentLineBorder = new Pen() { Thickness = 0 };

            DisassemblyEditor.Document.TextChanged += (s, e) => DisassemblyChanged = true;

            textArea.SelectionBrush = new SolidColorBrush(Color.FromRgb(100, 100, 100));
            textArea.SelectionForeground = null;
            textArea.SelectionBorder = null;
            textArea.SelectionCornerRadius = 0;
            rainbow_transformer = new RainbowTransformer(DecompiledEditor);
            DecompiledEditor.TextArea.TextView.LineTransformers.Add(rainbow_transformer);
            gmlive_dim_transformer = new gmlive_dim_transformer(DecompiledEditor,
                () => displayed_data,
                () => CurrentDecompiled?.Name?.Content,
                () => presenting_source);
            DecompiledEditor.TextArea.TextView.LineTransformers.Add(gmlive_dim_transformer);
            apply_editor_theme();
        }

        internal void apply_configured_font_size()
        {
            ZoomFontSize = Settings.Instance.CodeEditorFontSize > 0 ? Settings.Instance.CodeEditorFontSize : 14;
            LastZoomFontSize = ZoomFontSize;
            DecompiledEditor.FontSize = ZoomFontSize;
            DisassemblyEditor.FontSize = ZoomFontSize;
        }

        internal void apply_editor_theme()
        {
            var settings = Settings.Instance;
            var p = NativeTheme.current(settings);
            var font = NativeTheme.editor_font(settings);
            foreach (var editor in new[] { DecompiledEditor, DisassemblyEditor })
            {
                editor.Background = NativeTheme.brush(p.EditorBackground);
                editor.Foreground = NativeTheme.brush(p.EditorText);
                editor.LineNumbersForeground = NativeTheme.brush(p.EditorLineNumbers);
                editor.FontFamily = font;
                editor.ShowLineNumbers = settings.CodeShowLineNumbers;
                StableLineNumberGutter.Apply(editor);
                editor.TextArea.SelectionBrush = NativeTheme.brush(p.EditorSelection);
                editor.TextArea.SelectionForeground = NativeTheme.brush(p.EditorSelectionText);
                editor.TextArea.TextView.Options.HighlightCurrentLine = settings.code_highlight_line;
                editor.TextArea.TextView.CurrentLineBackground = NativeTheme.brush(Color.FromArgb(45, p.Highlight.R, p.Highlight.G, p.Highlight.B));
                Typography.SetStandardLigatures(editor, settings.CodeEditorLigatures);
                ApplyGmlFoldingPalette(editor, p);
                editor.TextArea.TextView.Redraw();
            }
            DialogueBoxIndexGutter.Apply(DecompiledEditor);
            if (DecompiledEditor.SyntaxHighlighting != null)
            {
                using var stream = GetType().Assembly.GetManifestResourceStream("UndertaleModTool.Resources.GML.xshd");
                using var reader = NativeTheme.gml_highlighting_reader(stream, settings);
                var definition = HighlightingLoader.Load(reader, HighlightingManager.Instance);
                if (mainWindow.Data?.GeneralInfo?.Major < 2)
                    foreach (var span in definition.MainRuleSet.Spans)
                        if (span.StartExpression.ToString() is "\"" or "'")
                            span.RuleSet?.Spans.Clear();
                DecompiledEditor.SyntaxHighlighting = definition;
            }
            if (DisassemblyEditor.SyntaxHighlighting != null)
            {
                using var stream = GetType().Assembly.GetManifestResourceStream("UndertaleModTool.Resources.VMASM.xshd");
                using var reader = NativeTheme.gml_highlighting_reader(stream, settings, true);
                DisassemblyEditor.SyntaxHighlighting = HighlightingLoader.Load(reader, HighlightingManager.Instance);
            }
            DecompiledSearchPanel.MarkerBrush = NativeTheme.brush(p.EditorSelection);
            DisassemblySearchPanel.MarkerBrush = NativeTheme.brush(p.EditorSelection);
            if (DecompiledSearchPanel.IsLoaded)
                ApplySearchPanelPalette(DecompiledSearchPanel, p);
            if (DisassemblySearchPanel.IsLoaded)
                ApplySearchPanelPalette(DisassemblySearchPanel, p);
            rainbow_transformer?.refresh();
        }

        internal static void ApplyGmlFoldingPalette(ICSharpCode.AvalonEdit.TextEditor editor, NativeTheme.Palette palette)
        {
            if (editor?.TextArea == null)
                return;
            try
            {
                var markerBrush = new SolidColorBrush(palette.Text);
                var markerBackgroundBrush = new SolidColorBrush(palette.Control);
                var selectedMarkerBrush = new SolidColorBrush(palette.Text);
                var selectedMarkerBackgroundBrush = new SolidColorBrush(palette.ControlLight);
                markerBrush.Freeze();
                markerBackgroundBrush.Freeze();
                selectedMarkerBrush.Freeze();
                selectedMarkerBackgroundBrush.Freeze();

                ICSharpCode.AvalonEdit.Folding.FoldingMargin.SetFoldingMarkerBrush(editor.TextArea, markerBrush);
                ICSharpCode.AvalonEdit.Folding.FoldingMargin.SetFoldingMarkerBackgroundBrush(editor.TextArea, markerBackgroundBrush);
                ICSharpCode.AvalonEdit.Folding.FoldingMargin.SetSelectedFoldingMarkerBrush(editor.TextArea, selectedMarkerBrush);
                ICSharpCode.AvalonEdit.Folding.FoldingMargin.SetSelectedFoldingMarkerBackgroundBrush(editor.TextArea, selectedMarkerBackgroundBrush);

                foreach (var margin in editor.TextArea.LeftMargins.OfType<ICSharpCode.AvalonEdit.Folding.FoldingMargin>())
                {
                    ICSharpCode.AvalonEdit.Folding.FoldingMargin.SetFoldingMarkerBrush(margin, markerBrush);
                    ICSharpCode.AvalonEdit.Folding.FoldingMargin.SetFoldingMarkerBackgroundBrush(margin, markerBackgroundBrush);
                    ICSharpCode.AvalonEdit.Folding.FoldingMargin.SetSelectedFoldingMarkerBrush(margin, selectedMarkerBrush);
                    ICSharpCode.AvalonEdit.Folding.FoldingMargin.SetSelectedFoldingMarkerBackgroundBrush(margin, selectedMarkerBackgroundBrush);
                }
            }
            catch
            {
            }
        }


        private void UndertaleCodeEditor_Unloaded(object sender, RoutedEventArgs e)
        {
            folding_timer?.Stop();
            mainWindow.unregister_code_editor(this);
            if (DataContext is UndertaleCode oldObj)
            {
                oldObj.PropertyChanged -= OnCodePropertyChanged;
            }

            if (!split_secondary && !room_mini)
            {
                OverriddenDecompPos = default;
                OverriddenDisasmPos = default;
                OverriddenZoomFontSize = 0;
            }
        }

        private static void ApplySearchPanelPalette(SearchPanel panel, NativeTheme.Palette palette)
        {
            if (panel == null)
                return;
            var background = new SolidColorBrush(palette.Control);
            var text = new SolidColorBrush(palette.Text);
            var border = new SolidColorBrush(palette.Border);
            panel.Resources[SystemColors.WindowBrushKey] = background;
            panel.Resources[SystemColors.WindowTextBrushKey] = text;
            panel.Resources[SystemColors.ControlBrushKey] = background;
            panel.Resources[SystemColors.ControlTextBrushKey] = text;
            panel.Resources[SystemColors.ControlDarkBrushKey] = border;
            panel.Resources[SystemColors.GrayTextBrushKey] = new SolidColorBrush(palette.GrayText);
            panel.Resources[SystemColors.HighlightBrushKey] = new SolidColorBrush(palette.Highlight);
            panel.Resources[SystemColors.HighlightTextBrushKey] = new SolidColorBrush(palette.HighlightText);
            panel.Background = background;
            panel.Foreground = text;
            panel.ApplyTemplate();

            if (panel.Template.FindName("PART_searchTextBox", panel) is TextBox query)
            {
                query.Background = new SolidColorBrush(palette.EditorBackground);
                query.Foreground = new SolidColorBrush(palette.EditorText);
                query.BorderBrush = border;
                query.BorderThickness = new Thickness(1);
                query.CaretBrush = new SolidColorBrush(palette.EditorText);
                query.SelectionBrush = new SolidColorBrush(palette.EditorSelection);
                query.SelectionTextBrush = new SolidColorBrush(palette.EditorSelectionText);
            }
            if (panel.Template.FindName("PART_dropdownPopup", panel) is Popup popup)
            {
                if (popup.Child is Border popupBorder)
                {
                    popupBorder.Background = background;
                    popupBorder.BorderBrush = border;
                    StyleCheckboxes(popupBorder, palette);
                }
            }
            ApplyButtonStyles(panel, palette);
        }

        private static void StyleCheckboxes(DependencyObject root, NativeTheme.Palette palette)
        {
            if (root is CheckBox check)
            {
                check.Resources[SystemColors.ControlBrushKey] = new SolidColorBrush(palette.EditorBackground);
                check.Resources[SystemColors.ActiveBorderBrushKey] = new SolidColorBrush(palette.Border);
                check.Resources[SystemColors.ControlTextBrushKey] = new SolidColorBrush(palette.Text);
                check.Resources[SystemColors.HighlightBrushKey] = new SolidColorBrush(palette.Highlight);
                check.Resources[SystemColors.GrayTextBrushKey] = new SolidColorBrush(palette.GrayText);
                if (check.TryFindResource("MewMewCheckBoxStyle") is Style style)
                    check.Style = style;
            }
            int count;
            try
            {
                count = VisualTreeHelper.GetChildrenCount(root);
            }
            catch
            {
                return;
            }
            for (int i = 0; i < count; i++)
                StyleCheckboxes(VisualTreeHelper.GetChild(root, i), palette);
            if (count == 0 && root is ContentControl content && content.Content is DependencyObject child)
                StyleCheckboxes(child, palette);
        }

        private static void ApplyButtonStyles(DependencyObject root, NativeTheme.Palette palette)
        {
            if (root is DropDownButton dropdown)
            {
                dropdown.Background = new SolidColorBrush(palette.Control);
                dropdown.Foreground = new SolidColorBrush(palette.Text);
                dropdown.BorderBrush = new SolidColorBrush(palette.Border);
                dropdown.Template = MakeDropdownTemplate(palette);
            }
            else if (root is Button button)
            {
                button.Background = new SolidColorBrush(palette.Control);
                button.Foreground = new SolidColorBrush(palette.Text);
                button.BorderBrush = new SolidColorBrush(palette.Border);
                button.Template = MakeButtonTemplate(palette);
                string icon = button.Command == SearchCommands.FindPrevious ? "M 8 2 L 4 6 L 8 10" :
                    button.Command == SearchCommands.FindNext ? "M 4 2 L 8 6 L 4 10" :
                    button.Command == SearchCommands.CloseSearchPanel
                        ? "M 2 2 L 10 10 M 10 2 L 2 10" : null;
                if (icon != null)
                    button.Content = CreateGlyph(icon);
            }
            int count;
            try
            {
                count = VisualTreeHelper.GetChildrenCount(root);
            }
            catch
            {
                return;
            }
            for (int i = 0; i < count; i++)
                ApplyButtonStyles(VisualTreeHelper.GetChild(root, i), palette);
        }

        private static System.Windows.Shapes.Path CreateGlyph(string geometry)
        {
            var glyph = new System.Windows.Shapes.Path
            {
                Data = Geometry.Parse(geometry),
                StrokeThickness = 1.6,
                StrokeStartLineCap = PenLineCap.Square,
                StrokeEndLineCap = PenLineCap.Square,
                Width = 12,
                Height = 12,
                Stretch = Stretch.None,
                IsHitTestVisible = false
            };
            glyph.SetBinding(System.Windows.Shapes.Shape.StrokeProperty,
                new System.Windows.Data.Binding("Foreground")
                {
                    RelativeSource = new System.Windows.Data.RelativeSource(
                        System.Windows.Data.RelativeSourceMode.FindAncestor, typeof(Button), 1)
                });
            return glyph;
        }

        private static ControlTemplate MakeButtonTemplate(NativeTheme.Palette palette)
        {
            var template = new ControlTemplate(typeof(Button));
            var surround = new FrameworkElementFactory(typeof(Border));
            surround.Name = "Chrome";
            surround.SetValue(Border.BackgroundProperty, new SolidColorBrush(palette.Control));
            surround.SetValue(Border.BorderBrushProperty, new SolidColorBrush(palette.Border));
            surround.SetValue(Border.BorderThicknessProperty, new Thickness(1));
            var content = new FrameworkElementFactory(typeof(ContentPresenter));
            content.SetValue(FrameworkElement.HorizontalAlignmentProperty, HorizontalAlignment.Center);
            content.SetValue(FrameworkElement.VerticalAlignmentProperty, VerticalAlignment.Center);
            content.SetValue(ContentPresenter.ContentSourceProperty, "Content");
            surround.AppendChild(content);
            template.VisualTree = surround;

            var hover = new Trigger { Property = UIElement.IsMouseOverProperty, Value = true };
            hover.Setters.Add(new Setter(Border.BackgroundProperty,
                new SolidColorBrush(palette.ControlLight), "Chrome"));
            template.Triggers.Add(hover);
            var pressed = new Trigger { Property = ButtonBase.IsPressedProperty, Value = true };
            pressed.Setters.Add(new Setter(Border.BackgroundProperty,
                new SolidColorBrush(palette.Highlight), "Chrome"));
            pressed.Setters.Add(new Setter(Control.ForegroundProperty,
                new SolidColorBrush(palette.HighlightText)));
            template.Triggers.Add(pressed);
            var disabled = new Trigger { Property = UIElement.IsEnabledProperty, Value = false };
            disabled.Setters.Add(new Setter(Control.ForegroundProperty, new SolidColorBrush(palette.GrayText)));
            template.Triggers.Add(disabled);
            return template;
        }

        private static ControlTemplate MakeDropdownTemplate(NativeTheme.Palette palette)
        {
            var template = new ControlTemplate(typeof(DropDownButton));
            var surround = new FrameworkElementFactory(typeof(Border));
            surround.Name = "Chrome";
            surround.SetValue(Border.BackgroundProperty, new SolidColorBrush(palette.Control));
            surround.SetValue(Border.BorderBrushProperty, new SolidColorBrush(palette.Border));
            surround.SetValue(Border.BorderThicknessProperty, new Thickness(1));
            surround.SetValue(FrameworkElement.MinWidthProperty, 18.0);
            var arrow = new FrameworkElementFactory(typeof(System.Windows.Shapes.Path));
            arrow.SetValue(System.Windows.Shapes.Path.DataProperty, Geometry.Parse("M 3 4 L 6 7 L 9 4"));
            arrow.SetValue(System.Windows.Shapes.Shape.StrokeProperty, new SolidColorBrush(palette.Text));
            arrow.SetValue(System.Windows.Shapes.Shape.StrokeThicknessProperty, 1.5);
            arrow.SetValue(FrameworkElement.WidthProperty, 12.0);
            arrow.SetValue(FrameworkElement.HeightProperty, 12.0);
            arrow.SetValue(FrameworkElement.HorizontalAlignmentProperty, HorizontalAlignment.Center);
            arrow.SetValue(FrameworkElement.VerticalAlignmentProperty, VerticalAlignment.Center);
            surround.AppendChild(arrow);
            template.VisualTree = surround;
            var hover = new Trigger { Property = UIElement.IsMouseOverProperty, Value = true };
            hover.Setters.Add(new Setter(Border.BackgroundProperty,
                new SolidColorBrush(palette.ControlLight), "Chrome"));
            template.Triggers.Add(hover);
            var opened = new Trigger
            {
                Property = DropDownButton.IsDropDownContentOpenProperty,
                Value = true
            };
            opened.Setters.Add(new Setter(Border.BackgroundProperty,
                new SolidColorBrush(palette.ControlLight), "Chrome"));
            template.Triggers.Add(opened);
            return template;
        }


        private void SearchPanel_LostFocus(object sender, RoutedEventArgs e)
        {
            SearchPanel panel = sender as SearchPanel;
            BindingFlags flags = BindingFlags.NonPublic | BindingFlags.GetField | BindingFlags.Instance;
            FieldInfo toolTipField = typeof(SearchPanel).GetField("messageView", flags);
            if (toolTipField is null)
            {
                Debug.WriteLine("The source code of \"AvalonEdit.Search.SearchPanel\" was changed - can't find \"messageView\" field.");
                return;
            }

            ToolTip noMatchesTT = toolTipField.GetValue(panel) as ToolTip;
            if (noMatchesTT is null)
            {
                Debug.WriteLine("Can't get an instance of the \"SearchPanel.messageView\" popup.");
                return;
            }

            noMatchesTT.IsOpen = false;
        }

        private void UndertaleCodeEditor_Loaded(object sender, RoutedEventArgs e)
        {
            mainWindow.register_code_editor(this);
            refresh_native_editor_settings();
            Dispatcher.BeginInvoke(new Action(() =>
            {
                if (IsLoaded)
                    refresh_code_tabs();
            }), DispatcherPriority.Loaded);
            FillInCodeViewer();
        }

        private void schedule_foldings()
        {
            if (folding_timer == null || !IsLoaded)
                return;
            folding_timer.Stop();
            folding_timer.Start();
        }

        private void refresh_foldings(bool new_entry, bool source_reload = false)
        {
            if (folding_manager == null || DecompiledEditor.Document == null)
                return;

            folding_timer?.Stop();
            bool enabled = Settings.Instance.CodeFolding;
            if (!new_entry && !foldings_dirty && folding_enabled == enabled)
                return;
            var previous = source_reload && !new_entry
                ? folding_manager.AllFoldings.ToHashSet() : null;

            var foldings = enabled
                ? GmlFolding.CreateGmlFoldings(DecompiledEditor.Text).Select(range =>
                    new NewFolding(range.StartOffset, range.EndOffset)
                    {
                        Name = range.Name,
                        DefaultClosed = range.DefaultClosed
                    }).ToList()
                : new List<NewFolding>();
            folding_manager.UpdateFoldings(foldings, -1);
            foldings_dirty = false;
            folding_enabled = enabled;
            if (new_entry || source_reload)
            {
                var closed = foldings.Where(value => value.DefaultClosed)
                    .Select(value => (value.StartOffset, value.EndOffset)).ToHashSet();
                foreach (var section in folding_manager.AllFoldings)
                    if (closed.Contains((section.StartOffset, section.EndOffset)) &&
                        (previous == null || !previous.Contains(section)))
                        section.IsFolded = true;
            }
        }

        internal HashSet<(int StartOffset, int EndOffset)> capture_foldings()
        {
            refresh_foldings(false);
            return folding_manager.AllFoldings.Where(section => section.IsFolded)
                .Select(section => (section.StartOffset, section.EndOffset)).ToHashSet();
        }

        private void restore_source_state(CodeTabState state)
        {
            if (state == null)
                return;
            if (state.DecompiledViewport?.source_matches(DecompiledEditor) == true && state.ClosedFoldings != null)
            {
                refresh_foldings(false);
                foreach (var section in folding_manager.AllFoldings)
                    section.IsFolded = state.ClosedFoldings.Contains((section.StartOffset, section.EndOffset));
            }
            state.DecompiledViewport?.restore(DecompiledEditor);
            if (CurrentDisassembled == CurrentDecompiled)
                state.DisassemblyViewport?.restore(DisassemblyEditor);
        }

        private void folding_key_down(object sender, KeyEventArgs e)
        {
            if (!Settings.Instance.CodeFolding)
                return;
            Key key = e.Key == Key.System ? e.SystemKey : e.Key;
            ModifierKeys modifiers = Keyboard.Modifiers;
            if (folding_chord_deadline > DateTime.UtcNow)
            {
                folding_chord_deadline = DateTime.MinValue;
                if ((key == Key.F || key == Key.U || key == Key.M) &&
                    (modifiers == ModifierKeys.None || modifiers == ModifierKeys.Control))
                {
                    e.Handled = true;
                    if (key == Key.M)
                        toggle_folding_at_caret();
                    else
                        set_all_foldings(key == Key.F);
                    return;
                }
            }

            if (key == Key.M && modifiers == ModifierKeys.Control)
            {
                e.Handled = true;
                folding_chord_deadline = DateTime.UtcNow.AddSeconds(1.5);
            }
            else if ((key == Key.M && modifiers == ModifierKeys.Alt) ||
                (key == Key.U && modifiers == (ModifierKeys.Alt | ModifierKeys.Shift) &&
                    DecompiledEditor.SelectionLength == 0))
            {
                e.Handled = true;
                set_all_foldings(key == Key.M);
            }
        }

        internal async Task<bool> finish_pending_work()
        {
            if (resolve_candidate)
                return true;
            Task pending = decompile_task;
            await pending;
            if (compile_task != null && !compile_task.IsCompleted && !await compile_task)
                return false;
            if (DecompiledChanged && DisassemblyChanged)
                return false;
            await SaveChanges();
            return !DecompiledChanged && !DisassemblyChanged && !has_pending_work;
        }
        private void FillInCodeViewer(bool overrideFirst = false)
        {
            UndertaleCode code = DataContext as UndertaleCode;
            if (code == null || mainWindow.split_primary_blocked(this, code) || (DecompiledChanged && CurrentDecompiled != code) ||
                (DisassemblyChanged && CurrentDisassembled != code) ||
                (compile_task != null && !compile_task.IsCompleted))
                return;
            if (DisassemblyTab.IsSelected && code != CurrentDisassembled)
            {
                if (!overrideFirst)
                {
                    DisassembleCode(code, !DisassembledYet);
                    DisassembledYet = true;
                }
                else
                    DisassembleCode(code, true);
            }
            if (DecompiledTab.IsSelected && code != CurrentDecompiled)
            {
                if (!overrideFirst)
                {
                    _ = DecompileCode(code, !DecompiledYet);
                    DecompiledYet = true;
                }
                else
                    _ = DecompileCode(code, true);
            }
            if (DecompiledTab.IsSelected)
            {
                // Re-populate local variables when in decompiled code, fixing #1320
                PopulateCurrentLocals(mainWindow.Data, code);
            }
        }

        private async void TabControl_SelectionChanged(object sender, SelectionChangedEventArgs e)
        {
            if (changing_code_mode || !ReferenceEquals(e.OriginalSource, CodeModeTabs) ||
                DataContext is not UndertaleCode code)
                return;

            if (!Settings.Instance.CodeShowDisassemblyTab && ReferenceEquals(CodeModeTabs.SelectedItem, DisassemblyTab))
            {
                CodeModeTabs.SelectedItem = DecompiledTab;
                return;
            }
            if (DecompiledChanged || DisassemblyChanged || has_pending_work)
            {
                var requested = CodeModeTabs.SelectedItem;
                var previous = DecompiledChanged ? DecompiledTab : DisassemblyChanged ? DisassemblyTab :
                    e.RemovedItems.Count > 0 ? e.RemovedItems[0] : null;
                changing_code_mode = true;
                try
                {
                    if (previous != null)
                        CodeModeTabs.SelectedItem = previous;
                    if (!await finish_pending_work() || !ReferenceEquals(DataContext, code))
                        return;
                    CodeModeTabs.SelectedItem = !Settings.Instance.CodeShowDisassemblyTab &&
                        ReferenceEquals(requested, DisassemblyTab) ? DecompiledTab : requested;
                }
                catch (Exception error)
                {
                    Debug.WriteLine(error);
                    return;
                }
                finally
                {
                    changing_code_mode = false;
                    apply_code_tab_visibility();
                }
            }

            apply_code_tab_visibility();
            DecompiledSearchPanel?.Close();
            DisassemblySearchPanel?.Close();
            if (IsLoaded)
                FillInCodeViewer();
        }

        private async void UserControl_DataContextChanged(object sender, DependencyPropertyChangedEventArgs e)
        {
            pending_split_disassembly = default;
            if (e.OldValue is UndertaleCode oldObj)
            {
                oldObj.PropertyChanged -= OnCodePropertyChanged;
            }
            if (e.NewValue is UndertaleCode newObj)
            {
                newObj.PropertyChanged += OnCodePropertyChanged;
            }

            UndertaleCode code = this.DataContext as UndertaleCode;
            if (code == null)
                return;

            FillObjectDicts();

            // compile/disassemble previously edited code (save changes)
            if (DecompiledTab.IsSelected && DecompiledFocused && DecompiledChanged &&
                CurrentDecompiled is not null && CurrentDecompiled != code)
            {
                DecompiledSkipped = true;
                await DecompiledLostFocusBody(sender, null);
                if (DecompiledChanged)
                    return;
            }
            else if (DisassemblyTab.IsSelected && DisassemblyFocused && DisassemblyChanged &&
                     CurrentDisassembled is not null && CurrentDisassembled != code)
            {
                DisassemblySkipped = true;
                DisassemblyEditor_LostFocus(sender, null);
                if (DisassemblyChanged)
                    return;
            }

            await DecompiledLostFocusBody(sender, null);
            DisassemblyEditor_LostFocus(sender, null);
            if (DecompiledChanged || DisassemblyChanged || !ReferenceEquals(DataContext, code))
            {
                if (DecompiledChanged)
                    DecompiledEditor.IsReadOnly = !ReferenceEquals(DataContext, CurrentDecompiled) ||
                        !ReferenceEquals(displayed_data, mainWindow.Data);
                return;
            }

            DecompiledYet = false;
            DisassembledYet = false;
            CurrentDecompiled = null;
            CurrentDisassembled = null;

            if (mainWindow.split_primary_blocked(this, code))
                return;

            if (!split_secondary && !room_mini && EditorTab != CodeEditorTab.Unknown) // If opened from the code search results "link"
            {
                if (EditorTab == CodeEditorTab.Disassembly && !Settings.Instance.CodeShowDisassemblyTab)
                {
                    EditorTab = CodeEditorTab.Decompiled;
                    OverriddenDisasmPos = default;
                }
                if (EditorTab == CodeEditorTab.Disassembly && code != CurrentDisassembled)
                {
                    if (CodeModeTabs.SelectedItem != DisassemblyTab)
                        CodeModeTabs.SelectedItem = DisassemblyTab;
                    else
                        DisassembleCode(code, true);
                }

                if (EditorTab == CodeEditorTab.Decompiled && code != CurrentDecompiled)
                {
                    if (CodeModeTabs.SelectedItem != DecompiledTab)
                        CodeModeTabs.SelectedItem = DecompiledTab;
                    else
                        _ = DecompileCode(code, true);
                }

                EditorTab = CodeEditorTab.Unknown;
            }
            else
                FillInCodeViewer(true);
        }

        private void OnCodePropertyChanged(object sender, PropertyChangedEventArgs e)
        {
            OnAssetUpdated();
        }

        private void OnAssetUpdated()
        {
            if (mainWindow.Project is null || DataContext is not UndertaleCode code || !code.ProjectExportable || (mainWindow.Data?.IndexOf(code, false) ?? -1) < 0)
            {
                return;
            }
            Dispatcher.BeginInvoke(() =>
            {
                if (DataContext is UndertaleCode obj)
                {
                    mainWindow.Project?.MarkAssetForExport(obj);
                }
            });
        }

        public static readonly RoutedEvent CtrlKEvent = EventManager.RegisterRoutedEvent(
            "CtrlK", RoutingStrategy.Bubble, typeof(RoutedEventHandler), typeof(UndertaleCodeEditor));

        private async Task CompileCommandBody(object sender, EventArgs e)
        {
            if (DecompiledChanged || (compile_task != null && !compile_task.IsCompleted))
            {
                await DecompiledLostFocusBody(sender, new RoutedEventArgs(CtrlKEvent));
            }
            else if (DisassemblyFocused)
            {
                DisassemblyEditor_LostFocus(sender, new RoutedEventArgs(CtrlKEvent));
                DisassemblyEditor_GotFocus(sender, null);
            }
        }
        private void Command_Compile(object sender, EventArgs e)
        {
            _ = CompileCommandBody(sender, e);
        }
        public async Task SaveChanges()
        {
            if (resolve_candidate)
                return;
            if (compile_task != null && !compile_task.IsCompleted && !await compile_task)
                return;
            if (DecompiledChanged && DisassemblyChanged)
                return;
            if (DecompiledChanged)
                await DecompiledLostFocusBody(null, new RoutedEventArgs(CtrlKEvent));
            if (!DecompiledChanged && DisassemblyChanged)
                DisassemblyEditor_LostFocus(null, new RoutedEventArgs(CtrlKEvent));
        }

        internal CodeTabState capture_split_tab_state(UndertaleCode code)
        {
            var decompiled = ReferenceEquals(CurrentDecompiled, code) ? CodeEditorViewport.capture(DecompiledEditor) : null;
            var disassembly = ReferenceEquals(CurrentDisassembled, code) ? CodeEditorViewport.capture(DisassemblyEditor) :
                ReferenceEquals(pending_split_disassembly.Code, code) ? pending_split_disassembly.Viewport : null;
            return new CodeTabState
            {
                IsDecompiledOpen = DecompiledTab.IsSelected,
                ZoomFontSize = ZoomFontSize,
                DecompiledCodePosition = decompiled != null ? (decompiled.Line, decompiled.Column, decompiled.VerticalOffset) : (1, 1, 0),
                DisassemblyCodePosition = disassembly != null ? (disassembly.Line, disassembly.Column, disassembly.VerticalOffset) : (1, 1, 0),
                DecompiledViewport = decompiled,
                DisassemblyViewport = disassembly,
                ClosedFoldings = decompiled != null ? capture_foldings() : null
            };
        }

        internal void restore_split_tab_state(CodeTabState state, bool restore_mode)
        {
            if (state == null)
                return;
            ZoomFontSize = state.ZoomFontSize;
            DecompiledEditor.FontSize = ZoomFontSize;
            DisassemblyEditor.FontSize = ZoomFontSize;
            restore_source_state(state);
            if (DataContext is UndertaleCode code && !ReferenceEquals(CurrentDisassembled, code))
                pending_split_disassembly = (code, state.DisassemblyViewport);
            if (restore_mode && !state.IsDecompiledOpen && Settings.Instance.CodeShowDisassemblyTab)
            {
                CodeModeTabs.SelectedItem = DisassemblyTab;
                if (ReferenceEquals(CurrentDisassembled, DataContext))
                    state.DisassemblyViewport?.restore(DisassemblyEditor);
            }
        }

        public void RestoreState(CodeTabState tabState)
        {
            if (tabState.IsDecompiledOpen || !Settings.Instance.CodeShowDisassemblyTab)
                CodeModeTabs.SelectedItem = DecompiledTab;
            else
                CodeModeTabs.SelectedItem = DisassemblyTab;

            ZoomFontSize = tabState.ZoomFontSize;
            LastZoomFontSize = ZoomFontSize;

            TextEditor textEditor = DecompiledEditor;
            textEditor.FontSize = ZoomFontSize;
            textEditor.UpdateLayout();
            (int linePos, int columnPos, double scrollPos) = tabState.DecompiledCodePosition;
            RestoreCaretPosition(textEditor, linePos, columnPos, scrollPos);

            textEditor = DisassemblyEditor;
            textEditor.FontSize = ZoomFontSize;
            textEditor.UpdateLayout();
            (linePos, columnPos, scrollPos) = tabState.DisassemblyCodePosition;
            RestoreCaretPosition(textEditor, linePos, columnPos, scrollPos);
            if (DataContext is UndertaleCode code)
            {
                if (ReferenceEquals(CurrentDecompiled, code) && decompile_task.IsCompleted)
                    restore_source_state(tabState);
                else
                    pending_source_state = (code, tabState);
            }
        }
        private static void RestoreCaretPosition(TextEditor textEditor, int linePos, int columnPos, double scrollPos)
        {
            if (linePos <= textEditor.LineCount)
            {
                if (linePos == 0)
                    linePos = 1;
                if (columnPos == 0)
                    columnPos = 1;
                if (linePos == -1)
                    linePos = textEditor.Document.LineCount;

                int lineLen = textEditor.Document.GetLineByNumber(linePos).Length;
                textEditor.TextArea.Caret.Line = linePos;
                if (columnPos != -1)
                    textEditor.TextArea.Caret.Column = columnPos;
                else
                    textEditor.TextArea.Caret.Column = lineLen + 1;

                textEditor.ScrollToLine(linePos);
                if (scrollPos != -1)
                    textEditor.ScrollToVerticalOffset(scrollPos);
            }
            else
            {
                textEditor.CaretOffset = textEditor.Text.Length;
                textEditor.ScrollToEnd();
            }
        }
        internal bool apply_search_jump(UndertaleData data, UndertaleCode code, bool assembly, int line)
        {
            if (line < 1 || !ReferenceEquals(mainWindow.Data, data) || !ReferenceEquals(DataContext, code) ||
                !IsLoaded || !IsVisible || has_pending_work || changing_code_mode ||
                (assembly
                    ? !DisassemblyTab.IsSelected || !ReferenceEquals(CurrentDisassembled, code) || !ReferenceEquals(disassembly_data, data)
                    : !DecompiledTab.IsSelected || !ReferenceEquals(CurrentDecompiled, code) || !ReferenceEquals(displayed_data, data)))
                return false;

            var text = assembly ? DisassemblyEditor : DecompiledEditor;
            if (text.Document == null || text.Document.IsInUpdate || text.IsReadOnly)
                return false;
            if (!assembly && ReferenceEquals(pending_source_state.Code, code))
                pending_source_state = default;
            ChangeLineNumber(Math.Min(line, text.Document.LineCount), text);
            return true;
        }

        public static void ChangeLineNumber(int lineNum, CodeEditorTab editorTab)
        {
            if (lineNum < 1)
                return;

            if (editorTab == CodeEditorTab.Unknown)
            {
                Debug.WriteLine($"The \"{nameof(editorTab)}\" argument of \"{nameof(ChangeLineNumber)}()\" is \"{nameof(CodeEditorTab.Unknown)}\".");
                return;
            }

            if (editorTab == CodeEditorTab.Decompiled)
                OverriddenDecompPos = (lineNum, -1, -1);
            else
                OverriddenDisasmPos = (lineNum, -1, -1);
            OverriddenZoomFontSize = LastZoomFontSize;
        }
        public static void ChangeLineNumber(int lineNum, TextEditor textEditor)
        {
            if (lineNum < 1)
                return;

            if (textEditor is null)
            {
                Debug.WriteLine($"The \"{nameof(textEditor)}\" argument of \"{nameof(ChangeLineNumber)}()\" is null.");
                return;
            }

            RestoreCaretPosition(textEditor, lineNum, -1, -1);
        }

        internal static void FillObjectDicts()
        {
            var data = mainWindow.Data;
            mainWindow.feather_resources.init(data);
            mainWindow.feather_resources.Declarations.request(data);
            var objLists = new IEnumerable[] {
                data.Sounds,
                data.Sprites,
                data.Backgrounds,
                data.Paths,
                data.Scripts,
                data.Fonts,
                data.GameObjects,
                data.Rooms,
                data.Extensions,
                data.Shaders,
                data.Timelines,
                data.AnimationCurves,
                data.Sequences,
                data.ParticleSystems,
                data.AudioGroups
            };

            NamedObjDict.Clear();
            ScriptsDict.Clear();
            FunctionsDict.Clear();
            CodeDict.Clear();

            foreach (var list in objLists)
            {
                if (list is null)
                    continue;

                foreach (var obj in list)
                {
                    if (obj is not UndertaleNamedResource namedObj)
                        continue;

                    NamedObjDict[namedObj.Name.Content] = namedObj;
                }
            }
            foreach (var scr in data.Scripts)
            {
                if (scr is null)
                    continue;

                ScriptsDict[scr.Name.Content] = scr;
            }
            foreach (var func in data.Functions)
            {
                if (func is null)
                    continue;

                FunctionsDict[func.Name.Content] = func;
            }
            foreach (var code in data.Code)
            {
                if (code is null)
                    continue;

                CodeDict[code.Name.Content] = code;
            }
        }

        internal void DisassembleCode(UndertaleCode code, bool first)
        {
            string text;

            int currLine = 1;
            int currColumn = 1;
            double scrollPos = 0;
            if (!first)
            {
                var caret = DisassemblyEditor.TextArea.Caret;
                currLine = caret.Line;
                currColumn = caret.Column;
                scrollPos = DisassemblyEditor.VerticalOffset;
            }
            else if (!split_secondary && !room_mini && OverriddenDisasmPos != default)
            {
                currLine = OverriddenDisasmPos.Line;
                currColumn = OverriddenDisasmPos.Column;
                scrollPos = OverriddenDisasmPos.ScrollPos;

                OverriddenDisasmPos = default;
            }
            if (!split_secondary && !room_mini && OverriddenZoomFontSize != 0)
            {
                ZoomFontSize = OverriddenZoomFontSize;
                LastZoomFontSize = ZoomFontSize;
                OverriddenZoomFontSize = 0;
            }

            DisassemblyEditor.TextArea.ClearSelection();
            if (code.ParentEntry != null)
            {
                DisassemblyEditor.IsReadOnly = true;
                text = "; This code entry is a reference to an anonymous function within " + code.ParentEntry.Name.Content + ", view it there.";
                DisassemblyChanged = false;
            }
            else
            {
                DisassemblyEditor.IsReadOnly = false;

                try
                {
                    var data = mainWindow.Data;
                    text = code.Disassemble(data.Variables, data.CodeLocals?.For(code), data.CodeLocals is null);

                    CurrentLocals.Clear();
                }
                catch (Exception ex)
                {
                    DisassemblyEditor.IsReadOnly = true;

                    string exStr = ex.ToString();
                    exStr = String.Join("\n;", exStr.Split('\n'));
                    text = $";  EXCEPTION!\n;   {exStr}\n";
                }
            }

            DisassemblyEditor.Document.BeginUpdate();
            DisassemblyEditor.Document.Text = text;

            DisassemblyEditor.FontSize = ZoomFontSize;
            if (!DisassemblyEditor.IsReadOnly)
                RestoreCaretPosition(DisassemblyEditor, currLine, currColumn, scrollPos);

            DisassemblyEditor.Document.EndUpdate();

            if (first)
                DisassemblyEditor.Document.UndoStack.ClearAll();

            CurrentDisassembled = code;
            disassembly_data = mainWindow.Data;
            DisassemblyChanged = false;
            if (!split_secondary && !room_mini && ReferenceEquals(OverriddenSourceState.Code, code))
            {
                pending_source_state = OverriddenSourceState;
                OverriddenSourceState = default;
            }
            if (ReferenceEquals(pending_source_state.Code, code))
                pending_source_state.State?.DisassemblyViewport?.restore(DisassemblyEditor);
            if (ReferenceEquals(pending_split_disassembly.Code, code))
            {
                pending_split_disassembly.Viewport?.restore(DisassemblyEditor);
                pending_split_disassembly = default;
            }
        }

        public static Dictionary<string, string> gettext = null;
        private static void UpdateGettext(UndertaleData data, UndertaleCode gettextCode)
        {
            gettext = new Dictionary<string, string>();
            GlobalDecompileContext context = new(data);
            string[] decompilationOutput;
            try
            {
                decompilationOutput =
                    new Underanalyzer.Decompiler.DecompileContext(context, gettextCode, data.ToolInfo.DecompilerSettings).DecompileToString().Split('\n');
            }
            catch (Exception)
            {
                decompilationOutput = Array.Empty<string>();
            }
            Regex textdataRegex = new("^ds_map_add\\(global\\.text_data_en, \\\"(.*)\\\", \\\"(.*)\\\"\\)", RegexOptions.Compiled);
            Regex textdataRegex2 = new("^ds_map_add\\(global\\.text_data_en, \\\"(.*)\\\", '(.*)'\\)", RegexOptions.Compiled);
            foreach (var line in decompilationOutput)
            {
                Match m = textdataRegex.Match(line);
                if (m.Success)
                {
                    try
                    {
                        if (!data.IsGameMaker2() && m.Groups[2].Value.Contains("'\"'"))
                        {
                            gettext.Add(m.Groups[1].Value, $"\"{m.Groups[2].Value}\"");
                        }
                        else
                        {
                            gettext.Add(m.Groups[1].Value, m.Groups[2].Value);
                        }
                    }
                    catch (ArgumentException)
                    {
                        mainWindow.ShowError("There is a duplicate key in textdata_en, being " + m.Groups[1].Value + ". This may cause errors in the comment display of text.");
                    }
                    catch
                    {
                        mainWindow.ShowError("Unknown error in textdata_en. This may cause errors in the comment display of text.");
                    }
                }
                else
                {
                    m = textdataRegex2.Match(line);
                    if (m.Success)
                    {
                        try
                        {
                            if (!data.IsGameMaker2() && m.Groups[2].Value.Contains("\"'\""))
                            {
                                gettext.Add(m.Groups[1].Value, $"\'{m.Groups[2].Value}\'");
                            }
                            else
                            {
                                gettext.Add(m.Groups[1].Value, m.Groups[2].Value);
                            }
                        }
                        catch (ArgumentException)
                        {
                            mainWindow.ShowError("There is a duplicate key in textdata_en, being " + m.Groups[1].Value + ". This may cause errors in the comment display of text.");
                        }
                        catch
                        {
                            mainWindow.ShowError("Unknown error in textdata_en. This may cause errors in the comment display of text.");
                        }
                    }
                }
            }
        }

        public static Dictionary<string, string> gettextJSON = null;
        private static readonly Regex gettextRegex = new(@"scr_gettext\(\""(.*?)\""\)(?!(.*?\/\/.*?$))", RegexOptions.Compiled);
        private static readonly Regex getlangRegex = new(@"scr_84_get_lang_string(?:.*?)\(\""(.*?)\""\)(?!(.*?\/\/.*?$))", RegexOptions.Compiled);
        private string UpdateGettextJSON(string json)
        {
            try
            {
                gettextJSON = JsonConvert.DeserializeObject<Dictionary<string, string>>(json);
            }
            catch (Exception e)
            {
                gettextJSON = new Dictionary<string, string>();
                return "Failed to parse language file: " + e.Message;
            }
            return null;
        }

        internal Task DecompileCode(UndertaleCode code, bool first)
        {
            UndertaleData data = mainWindow.Data;
            if (!split_secondary && !room_mini && ReferenceEquals(OverriddenSourceState.Code, code))
            {
                pending_source_state = OverriddenSourceState;
                OverriddenSourceState = default;
            }
            if (code == null || data == null || DecompiledChanged || mainWindow.split_primary_blocked(this, code))
                return Task.CompletedTask;
            mainWindow.register_code_editor(this);
            if (!decompile_task.IsCompleted && ReferenceEquals(decompile_target, code) &&
                ReferenceEquals(decompile_data, data))
                return decompile_task;

            long generation = ++decompile_generation;
            Task previous = decompile_task;
            decompile_target = code;
            decompile_data = data;
            decompile_task = decompile_after(previous, data, code, first, generation);
            return decompile_task;
        }

        private bool is_current_source_request(UndertaleData data, UndertaleCode code, long generation) =>
            generation == decompile_generation && ReferenceEquals(mainWindow.Data, data) &&
            ReferenceEquals(DataContext, code);

        private async Task decompile_after(Task previous, UndertaleData data, UndertaleCode code,
            bool first, long generation)
        {
            try
            {
                await previous;
            }
            catch (Exception)
            {
            }

            if (!is_current_source_request(data, code, generation) || DecompiledChanged)
                return;

            try
            {
                await decompile_source(data, code, first, generation);
            }
            finally
            {
                if (!IsLoaded)
                    _ = Dispatcher.BeginInvoke(new Action(() => mainWindow.unregister_code_editor(this)));
            }
        }

        private async Task decompile_source(UndertaleData data, UndertaleCode code, bool first, long generation)
        {
            DecompiledEditor.IsReadOnly = true;

            int currLine = 1;
            int currColumn = 1;
            double scrollPos = 0;
            bool explicit_position = false;
            if (!first)
            {
                var caret = DecompiledEditor.TextArea.Caret;
                currLine = caret.Line;
                currColumn = caret.Column;
                scrollPos = DecompiledEditor.VerticalOffset;
            }
            else if (!split_secondary && !room_mini && OverriddenDecompPos != default)
            {
                explicit_position = true;
                currLine = OverriddenDecompPos.Line;
                currColumn = OverriddenDecompPos.Column;
                scrollPos = OverriddenDecompPos.ScrollPos;

                OverriddenDecompPos = default;
            }
            if (!split_secondary && !room_mini && OverriddenZoomFontSize != 0)
            {
                ZoomFontSize = OverriddenZoomFontSize;
                LastZoomFontSize = ZoomFontSize;
                OverriddenZoomFontSize = 0;
            }

            if (code.ParentEntry != null)
            {
                presenting_source = true;
                try
                {
                    DecompiledEditor.TextArea.ClearSelection();
                    folding_manager.Clear();
                    folding_code = null;
                    DecompiledEditor.Text = "// This code entry is a reference to an anonymous function within " + code.ParentEntry.Name.Content + ", view it there.";
                    last_clean_source = null;
                    unvalidated_stored_source = false;
                    DecompiledEditor.Document.UndoStack.ClearAll();
                    DecompiledChanged = false;
                    CurrentDecompiled = code;
                    displayed_data = data;
                    gmlive_dim_transformer?.refresh();
                }
                finally
                {
                    presenting_source = false;
                }
            }
            else
            {
                LoaderDialog dialog = new LoaderDialog("Decompiling", "Decompiling, please wait... This can take a while on complex scripts.");
                dialog.Owner = Window.GetWindow(this);
                try
                {
                    _ = Dispatcher.BeginInvoke(new Action(() => { if (!dialog.IsClosed) dialog.show_dialog_safe(); }));
                }
                catch
                {
                }

                ProjectContext project = mainWindow.Project;

                UndertaleCode gettextCode = null;
                if (gettext == null)
                    gettextCode = data.Code.ByName("gml_Script_textdata_en");

                string win_path = mainWindow.FilePath;
                string dataPath = Path.GetDirectoryName(win_path);
                string gettextJsonPath = null;
                if (dataPath is not null)
                {
                    gettextJsonPath = Path.Join(dataPath, "lang", "lang_en.json");
                    if (!File.Exists(gettextJsonPath))
                        gettextJsonPath = Path.Join(dataPath, "lang", "lang_en_ch1.json");
                }

                var dataa = data;
                bool normalize_on_load = first || !ReferenceEquals(CurrentDecompiled, code) ||
                    !ReferenceEquals(displayed_data, dataa) ||
                    (!DecompiledEditor.Document.UndoStack.CanUndo && !DecompiledEditor.Document.UndoStack.CanRedo);
                Task t = Task.Run(() =>
                {
                    string decompiled = null;
                    string canonical = null;
                    string raw_source = null;
                    bool promote_legacy = false;
                    bool unvalidated = false;
                    Exception e = null;
                    try
                    {
                        // First, try to retrieve source from project (if available)
                        if (project is null || !project.TryGetCodeSource(code, out decompiled))
                        {
                            // Source isn't available - perform decompile
                            GlobalDecompileContext context = new(dataa);
                            raw_source = new Underanalyzer.Decompiler.DecompileContext(context, code, dataa.ToolInfo.DecompilerSettings).DecompileToString();
                            if (project is null)
                            {
                                var resolved = Mewsrc.resolve_for_editor(dataa, code, raw_source, promote_legacy: false,
                                    allow_unvalidated: true, out unvalidated);
                                decompiled = resolved.Source;
                                promote_legacy = resolved.Provenance == "mewsrc:1-verified";
                            }
                            else
                                decompiled = raw_source;
                        }
                    }
                    catch (Exception ex)
                    {
                        e = ex;
                    }

                    if (gettextCode != null)
                        UpdateGettext(dataa, gettextCode);

                    try
                    {
                        if (gettextJSON == null && gettextJsonPath != null && File.Exists(gettextJsonPath))
                        {
                            string err = UpdateGettextJSON(File.ReadAllText(gettextJsonPath));
                            if (err != null)
                                e = new Exception(err);
                        }
                    }
                    catch (Exception exc)
                    {
                        mainWindow.ShowError(exc.ToString());
                    }

                    var pizza = localization_files.get(dataa, win_path);
                    if (e == null && decompiled != null)
                    {
                        canonical = decompiled;
                    }
                    string presented_source = e == null && canonical != null && normalize_on_load
                        ? clean_parens(canonical) : canonical;

                    Dispatcher.Invoke(() =>
                    {
                        if (!is_current_source_request(dataa, code, generation) || DecompiledChanged)
                            return;

                        bool changed_entry = first || !ReferenceEquals(CurrentDecompiled, code) ||
                            !ReferenceEquals(displayed_data, dataa);
                        bool new_folding_entry = !ReferenceEquals(folding_code, code) ||
                            !ReferenceEquals(displayed_data, dataa);
                        if (e == null && promote_legacy)
                        {
                            try
                            {
                                canonical = Mewsrc.resolve_for_editor(dataa, code, raw_source, promote_legacy: true,
                                    allow_unvalidated: true, out unvalidated).Source;
                            }
                            catch (Exception error)
                            {
                                e = error;
                            }
                        }

                        bool simplified_on_load = false;
                        CodeEditorViewport viewport = null;
                        if (e == null && canonical != null)
                        {
                            string presented = canonical;
                            var undo = DecompiledEditor.Document.UndoStack;
                            if (changed_entry || (!undo.CanUndo && !undo.CanRedo))
                            {
                                presented = normalize_on_load && (!promote_legacy || string.Equals(canonical, decompiled, StringComparison.Ordinal))
                                    ? presented_source : clean_parens(canonical);
                                simplified_on_load = !string.Equals(canonical, presented, StringComparison.Ordinal);
                                if (simplified_on_load && !changed_entry)
                                    viewport = CodeEditorViewport.capture(DecompiledEditor);
                            }
                            pizza_localization = pizza;
                            gettext_json_snapshot = gettextJSON;
                            decompiled = localization_projections.GetOrCreateValue(dataa).Render(presented, lookup_localization,
                                pizza_localization?.Aliases);
                        }
                        presenting_source = true;
                        DecompiledEditor.Document.BeginUpdate();
                        try
                        {
                            if (new_folding_entry || e != null)
                            {
                                folding_manager.Clear();
                                DecompiledEditor.TextArea.ClearSelection();
                            }
                            if (e != null)
                                DecompiledEditor.Document.Text = "/* EXCEPTION!\n   " + e.ToString() + "\n*/";
                            else if (decompiled != null)
                            {
                                if (new_folding_entry)
                                    DecompiledEditor.Document.Text = decompiled;
                                else
                                    update_source_document(decompiled);

                                PopulateCurrentLocals(dataa, code);
                                DecompiledEditor.FontSize = ZoomFontSize;
                                if (new_folding_entry || explicit_position)
                                    RestoreCaretPosition(DecompiledEditor, currLine, currColumn, scrollPos);
                            }
                        }
                        finally
                        {
                            DecompiledEditor.Document.EndUpdate();
                            presenting_source = false;
                        }

                        DecompiledEditor.IsReadOnly = e != null || decompiled == null;
                        last_clean_source = e == null ? canonical : null;
                        unvalidated_stored_source = e == null && unvalidated;
                        refresh_foldings(new_folding_entry || e != null, source_reload: true);
                        folding_code = e == null && decompiled != null ? code : null;
                        if (changed_entry || simplified_on_load)
                            DecompiledEditor.Document.UndoStack.ClearAll();

                        DecompiledChanged = false;
                        viewport?.restore(DecompiledEditor);
                        DecompiledFocused = DecompiledEditor.IsKeyboardFocusWithin;
                        CurrentDecompiled = code;
                        displayed_data = dataa;
                        gmlive_dim_transformer?.refresh();
                        DialogueBoxIndexGutter.RefreshAfterLoad(DecompiledEditor);
                        FunnyFeather.alarm_check(DecompiledEditor);
                        feather_diagnostics?.refresh(true);

                        if (ReferenceEquals(pending_source_state.Code, code))
                        {
                            restore_source_state(pending_source_state.State);
                            pending_source_state = default;
                        }
                        dialog.close_safe();
                    });
                });
                try
                {
                    await t;
                }
                finally
                {
                    dialog.close_safe();
                }
            }
        }

        private void update_source_document(string source)
        {
            var changes = SourceRestore.changed_spans(DecompiledEditor.Document.Text, source);
            for (int i = changes.Count - 1; i >= 0; i--)
            {
                var span = changes[i];
                DecompiledEditor.Document.Replace(span.Offset, span.Length, span.Text);
            }
        }

        private string lookup_localization(string family, string key)
        {
            if (family == "lang_get_value")
                return pizza_localization?.lookup(key);
            var dictionary = family == "scr_gettext" ? gettext : family == "scr_84_get_lang_string" ? gettext_json_snapshot : null;
            if (dictionary == null)
                return null;
            return dictionary.TryGetValue(key, out string value) ? value : "<localization fetch error>";
        }

        internal void refresh_localization(UndertaleData data, localization_files.snapshot pizza)
        {
            if (!ReferenceEquals(displayed_data, data) || CurrentDecompiled == null || DecompiledEditor.IsReadOnly ||
                DecompiledChanged || DisassemblyChanged || has_pending_work)
                return;
            var projection = localization_projections.GetOrCreateValue(data);
            string canonical = projection.Strip(DecompiledEditor.Text, lookup_localization, pizza_localization?.Aliases);
            pizza_localization = pizza;
            gettext_json_snapshot = gettextJSON;
            string display = projection.Render(canonical, lookup_localization, pizza_localization?.Aliases);
            if (display == DecompiledEditor.Text)
                return;
            var viewport = CodeEditorViewport.capture(DecompiledEditor);
            presenting_source = true;
            DecompiledEditor.Document.BeginUpdate();
            try
            {
                update_source_document(display);
            }
            finally
            {
                DecompiledEditor.Document.EndUpdate();
                presenting_source = false;
            }
            refresh_foldings(false);
            viewport?.restore(DecompiledEditor);
            DialogueBoxIndexGutter.RefreshAfterLoad(DecompiledEditor);
            DecompiledChanged = false;
        }

        private static string clean_source(string source)
        {
            var settings = Settings.Instance;
            string result = GmlAndThenNormalization.ApplySetting(source, settings.NormalizeWordOperators,
                settings.PreserveAndThenOperator);
            if (settings.NormalizeWordOperators)
                result = GmlWordOperatorNormalization.ToSymbolic(result);
            return GmlTernaryAnalysis.Normalize(clean_parens(result));
        }

        private static string clean_parens(string source)
        {
            return GmlDecompilerPresentation.clean_parens(source, Settings.Instance.OmitConditionParentheses);
        }

        private void PopulateCurrentLocals(UndertaleData data, UndertaleCode code)
        {
            CurrentLocals.Clear();

            // Look up locals for given code entry's name, for syntax highlighting
            var locals = data.CodeLocals?.ByName(code.Name.Content);
            if (locals != null)
            {
                foreach (var local in locals.Locals)
                    CurrentLocals.Add(local.Name.Content);
            }
        }

        private void DecompiledEditor_GotFocus(object sender, RoutedEventArgs e)
        {
            if (DecompiledEditor.IsReadOnly)
                return;
            DecompiledFocused = true;
        }

        private static string Truncate(string value, int maxChars)
        {
            return value.Length <= maxChars ? value : value.Substring(0, maxChars) + "...";
        }

        private async Task DecompiledLostFocusBody(object sender, RoutedEventArgs e)
        {
            if (resolve_candidate)
                return;
            if (compile_task != null && !compile_task.IsCompleted)
            {
                await compile_task;
                return;
            }

            if (!DecompiledChanged)
                return;

            if (e != null && e.RoutedEvent?.Name != "CtrlK" &&
                Keyboard.FocusedElement is UIElement element && element.IsDescendantOf(DecompiledEditor))
                return;

            UndertaleCode code = CurrentDecompiled;
            UndertaleData data = displayed_data;
            if (code == null || code.ParentEntry != null || !ReferenceEquals(data, mainWindow.Data))
                return;

            DecompiledSkipped = false;
            string source = DecompiledEditor.Text;
            if (!confirm_new_functions(data, code, source, e?.RoutedEvent?.Name == "CtrlK", out string[] expected_globals))
                return;
            if (!ReferenceEquals(data, mainWindow.Data) || !ReferenceEquals(code, CurrentDecompiled) ||
                !string.Equals(source, DecompiledEditor.Text, StringComparison.Ordinal))
                return;
            compile_task = compile_source(data, code, source, expected_globals);
            await compile_task;
        }

        private async Task<bool> compile_source(UndertaleData data, UndertaleCode code, string source, string[] expected_globals)
        {
            ProjectContext project = mainWindow.Project;
            bool exportable = code.ProjectExportable && data.IndexOf(code, false) >= 0;
            string win_path = mainWindow.FilePath;
            string previous = last_clean_source;
            bool unvalidated = unvalidated_stored_source;
            var projection = localization_projections.GetOrCreateValue(data);
            string canonical = clean_source(projection.Strip(source, lookup_localization, pizza_localization?.Aliases));
            canonical = SourceOrderLocalScopeGuard.apply(canonical, code.Name.Content, out _);
            bool history_enabled = Settings.Instance.LocalCodeHistory;
            var formatting = Settings.Instance.source_formatting();
            DecompiledEditor.IsReadOnly = true;

            LoaderDialog dialog = new("Compiling", "Compiling, please wait...")
            {
                Owner = Window.GetWindow(this)
            };
            try
            {
                _ = Dispatcher.BeginInvoke(() =>
                {
                    if (!dialog.IsClosed)
                        dialog.show_dialog_safe();
                });

                IReadOnlyList<string> dependents = Array.Empty<string>();
                localization_files.snapshot updated_pizza = null;
                CompileResult result = await Task.Run(() =>
                {
                    if (unvalidated && project == null)
                    {
                        string[] records = Dispatcher.Invoke(() => Mewsrc.capture_records(data));
                        LocalCodeHistory.write_snapshot(win_path, code.Name.Content, canonical, records);
                    }

                    if (history_enabled && previous != null &&
                        !string.Equals(previous, canonical, StringComparison.Ordinal))
                        LocalCodeHistory.write_snapshot(win_path, code.Name.Content, previous, true);

                    CompileGroup group = new(data)
                    {
                        MainThreadAction = action => Dispatcher.Invoke(action)
                    };
                    group.QueueCodeReplace(code, canonical, project == null, formatting);
                    CompileResult compiled = group.Compile();
                    if (compiled.Successful)
                    {
                        dependents = group.RecompiledDependents;
                        updated_pizza = localization_files.get(data, win_path);
                        if (group.AuthoredSources.TryGetValue(code, out string persisted))
                            canonical = persisted;
                        if (history_enabled)
                            LocalCodeHistory.write_snapshot(win_path, code.Name.Content, canonical, false);
                    }
                    return compiled;
                });

                if (!result.Successful)
                {
                    dialog.close_safe();
                    mainWindow.Dispatcher.Invoke(() => MessageBox.Show(mainWindow, Truncate(result.PrintAllErrors(true), 512), "Compiler error", MessageBoxButton.OK, MessageBoxImage.Error));
                    return false;
                }

                if (!ReferenceEquals(data, mainWindow.Data))
                    return false;

                if (project != null && exportable)
                {
                    project.UpdateCodeSource(code, canonical);
                    project.MarkAssetForExport(code);
                }

                mainWindow.feather_resources.init(data);
                mainWindow.feather_resources.Declarations.request(data);

                if (code.Name.Content == "gml_Script_textdata_en")
                    gettext = null;

                CurrentDisassembled = null;
                if (ReferenceEquals(CurrentDecompiled, code) && ReferenceEquals(displayed_data, data))
                {
                    pizza_localization = updated_pizza;
                    gettext_json_snapshot = gettextJSON;
                    string display = projection.Render(canonical, lookup_localization, pizza_localization?.Aliases);
                    if (!string.Equals(DecompiledEditor.Text, display, StringComparison.Ordinal))
                    {
                        var stack = DecompiledEditor.Document.UndoStack;
                        presenting_source = true;
                        stack.StartContinuedUndoGroup();
                        DecompiledEditor.Document.BeginUpdate();
                        try
                        {
                            update_source_document(display);
                        }
                        finally
                        {
                            DecompiledEditor.Document.EndUpdate();
                            stack.EndUndoGroup();
                            presenting_source = false;
                        }
                        refresh_foldings(false);
                    }
                    last_clean_source = canonical;
                    unvalidated_stored_source = false;
                    DialogueBoxIndexGutter.RefreshAfterCompile(DecompiledEditor, DecompiledEditor.Text);
                    PopulateCurrentLocals(data, code);
                    DecompiledChanged = false;
                    DecompiledFocused = DecompiledEditor.IsKeyboardFocusWithin;
                    if (code?.Name?.Content is string compiled_name)
                        gmlive_mailbox.clear_live_baseline(data, compiled_name);
                    gmlive_dim_transformer?.refresh();
                    DecompiledEditor.TextArea.TextView.Redraw();
                }
                dialog.close_safe();
                check_global_registration(data, code, expected_globals);
                if (dependents.Count > 0)
                    _ = Dispatcher.BeginInvoke(new Action(() => _ = MainWindow.refresh_code_editors_async(data, dependents, first: true)));
                return true;
            }
            catch (Exception error)
            {
                dialog.close_safe();
                mainWindow.Dispatcher.Invoke(() =>
                {
                    CriticalEffects.brick_warning(error.ToString());
                    MessageBox.Show(mainWindow, Truncate(error.ToString(), 512), "Compiler error", MessageBoxButton.OK, MessageBoxImage.Error);
                });
                return false;
            }
            finally
            {
                dialog.close_safe();
                tech_tree.RefreshScriptHierarchy(mainWindow, data);
                if (ReferenceEquals(displayed_data, data) && ReferenceEquals(CurrentDecompiled, code))
                    DecompiledEditor.IsReadOnly = !ReferenceEquals(DataContext, code) ||
                        !ReferenceEquals(mainWindow.Data, data);
                FunnyFeather.alarm_check(DecompiledEditor);
                feather_diagnostics?.refresh(true);
                if (!IsLoaded)
                    _ = Dispatcher.BeginInvoke(new Action(() => mainWindow.unregister_code_editor(this)));
            }
        }

        private void DecompiledEditor_LostFocus(object sender, RoutedEventArgs e)
        {
            if (!showing_history && !is_face_picker_focus(DecompiledEditor, Keyboard.FocusedElement))
                _ = DecompiledLostFocusBody(sender, e);
        }

        private void DisassemblyEditor_GotFocus(object sender, RoutedEventArgs e)
        {
            if (DisassemblyEditor.IsReadOnly)
                return;
            DisassemblyFocused = true;
        }

        private void DisassemblyEditor_LostFocus(object sender, RoutedEventArgs e)
        {
            if (!DisassemblyFocused && e?.RoutedEvent?.Name != "CtrlK")
                return;
            if (DisassemblyEditor.IsReadOnly)
                return;
            DisassemblyFocused = false;

            if (!DisassemblyChanged)
                return;

            UndertaleCode code = CurrentDisassembled;
            if (code == null || !ReferenceEquals(disassembly_data, mainWindow.Data))
                return;

            DisassemblySkipped = false;

            // Check to make sure this isn't an element inside of the textbox, or another tab
            IInputElement elem = Keyboard.FocusedElement;
            if (elem is UIElement)
            {
                if (e != null && e.RoutedEvent?.Name != "CtrlK" && (elem as UIElement).IsDescendantOf(DisassemblyEditor))
                    return;
            }

            UndertaleData data = mainWindow.Data;
            try
            {
                Assembler.replace_editor_code(data, code, DisassemblyEditor.Text, mainWindow.Project == null);
            }
            catch (Exception ex)
            {
                mainWindow.ShowError(ex.ToString(), "Assembler error");
                return;
            }

            DisassemblyChanged = false;
            // Get rid of old code
            CurrentDisassembled = null;
            CurrentDecompiled = null;

            // Tab switch
            if (e == null)
                return;

            // Disassemble new code
            DisassembleCode(code, false);

            // Code was modified, so mark it for export in project if we need to
            if (mainWindow.Project is ProjectContext project && project.TryGetCodeSource(code, out _))
            {
                // The user really shouldn't be editing disassembly - warn them about this in detail
                mainWindow.ShowWarning("Editing disassembly while in an open project (even through scripts) can cause " +
                                       "desyncs with source code in the project.\n\n" +
                                       "The source code will not change unless you directly modify it, " +
                                       "or if you remove the code asset from the project entirely.");
            }

        }

        public class NumberGenerator : VisualLineElementGenerator
        {
            private readonly TextArea textArea;
            private readonly UndertaleCodeEditor codeEditorInst;

            // <offset, length>
            private readonly Dictionary<int, int> lineNumberSections = new();

            public NumberGenerator(UndertaleCodeEditor codeEditorInst, TextArea textAreaInst)
            {
                this.codeEditorInst = codeEditorInst;

                textArea = textAreaInst;
            }

            public override void StartGeneration(ITextRunConstructionContext context)
            {
                lineNumberSections.Clear();

                var docLine = context.VisualLine.FirstDocumentLine;
                if (docLine.Length != 0)
                {
                    int line = docLine.LineNumber;
                    var highlighter = textArea.GetService(typeof(IHighlighter)) as IHighlighter;
                    if (highlighter == null)
                    {
                        base.StartGeneration(context);
                        return;
                    }
                    
                    HighlightedLine highlighted;
                    try
                    {
                        highlighted = highlighter.HighlightLine(line);
                    }
                    catch
                    {
                        Debug.WriteLine($"(NumberGenerator) Code editor line {line} highlight error.");
                        base.StartGeneration(context);
                        return;
                    }

                    foreach (var section in highlighted.Sections)
                    {
                        if (section.Color.Name == "Number")
                            lineNumberSections[section.Offset] = section.Length;
                    }
                }

                base.StartGeneration(context);
            }

            /// Gets the first offset >= startOffset where the generator wants to construct
            /// an element.
            /// Return -1 to signal no interest.
            public override int GetFirstInterestedOffset(int startOffset)
            {
                foreach (var section in lineNumberSections)
                {
                    if (startOffset <= section.Key)
                        return section.Key;
                }

                return -1;
            }

            /// Constructs an element at the specified offset.
            /// May return null if no element should be constructed.
            public override VisualLineElement ConstructElement(int offset)
            {
                int numLength = -1;
                if (!lineNumberSections.TryGetValue(offset, out numLength))
                    return null;

                var doc = CurrentContext.Document;
                string numText = doc.GetText(offset, numLength); 

                var line = new ClickVisualLineText(numText, CurrentContext.VisualLine, numLength);
                if (!int.TryParse(numText, out _))
                    return line;

                line.Clicked += (text, inNewTab) =>
                {
                    if (int.TryParse(text, out int id))
                    {
                        codeEditorInst.DecompiledFocused = true;
                        UndertaleData data = mainWindow.Data;

                        List<UndertaleObject> possibleObjects = new List<UndertaleObject>();
                        if (id >= 0)
                        {
                            if (id < data.Sprites.Count)
                                possibleObjects.Add(data.Sprites[id]);
                            if (id < data.Rooms.Count)
                                possibleObjects.Add(data.Rooms[id]);
                            if (id < data.GameObjects.Count)
                                possibleObjects.Add(data.GameObjects[id]);
                            if (id < data.Backgrounds.Count)
                                possibleObjects.Add(data.Backgrounds[id]);
                            if (id < data.Scripts.Count)
                                possibleObjects.Add(data.Scripts[id]);
                            if (id < data.Paths.Count)
                                possibleObjects.Add(data.Paths[id]);
                            if (id < data.Fonts.Count)
                                possibleObjects.Add(data.Fonts[id]);
                            if (id < data.Sounds.Count)
                                possibleObjects.Add(data.Sounds[id]);
                            if (id < data.Shaders.Count)
                                possibleObjects.Add(data.Shaders[id]);
                            if (id < data.Timelines.Count)
                                possibleObjects.Add(data.Timelines[id]);
                            if (id < (data.AnimationCurves?.Count ?? 0))
                                possibleObjects.Add(data.AnimationCurves[id]);
                            if (id < (data.Sequences?.Count ?? 0))
                                possibleObjects.Add(data.Sequences[id]);
                            if (id < (data.ParticleSystems?.Count ?? 0))
                                possibleObjects.Add(data.ParticleSystems[id]);
                            if (id < (data.AudioGroups?.Count ?? 0))
                                possibleObjects.Add(data.AudioGroups[id]);
                        }

                        ContextMenuDark contextMenu = new();
                        foreach (UndertaleObject obj in possibleObjects)
                        {
                            if (obj is null)
                            {
                                continue;
                            }
                            MenuItemDark item = new();
                            item.Header = obj.ToString().Replace("_", "__");
                            item.PreviewMouseDown += (sender2, ev2) =>
                            {
                                if (ev2.ChangedButton != Input.MouseButton.Left
                                    && ev2.ChangedButton != Input.MouseButton.Middle)
                                    return;

                                if (ev2.ChangedButton == Input.MouseButton.Middle)
                                {
                                    _ = mainWindow.open_reference(data, codeEditorInst, obj, true);
                                    ev2.Handled = true;
                                }
                                else if ((Keyboard.Modifiers & ModifierKeys.Shift) == ModifierKeys.Shift)
                                    _ = mainWindow.open_reference(data, codeEditorInst, obj, false);
                                else
                                {
                                    doc.Replace(line.ParentVisualLine.StartOffset + line.RelativeTextOffset,
                                                text.Length, (obj as UndertaleNamedResource).Name.Content, null);
                                    codeEditorInst.DecompiledChanged = true;
                                }
                            };
                            contextMenu.Items.Add(item);
                        }
                        if (id > 0x00050000)
                        {
                            MenuItemDark item = new();
                            item.Header = "0x" + id.ToString("X6") + " (color)";
                            item.Click += (sender2, ev2) =>
                            {
                                if (!((Keyboard.Modifiers & ModifierKeys.Shift) == ModifierKeys.Shift))
                                {
                                    doc.Replace(line.ParentVisualLine.StartOffset + line.RelativeTextOffset,
                                                text.Length, "0x" + id.ToString("X6"), null);
                                    codeEditorInst.DecompiledChanged = true;
                                }
                            };
                            contextMenu.Items.Add(item);
                        }
                        BuiltinList list = mainWindow.Data.BuiltinList;
                        var myKey = list.Constants.FirstOrDefault(x => x.Value == (double)id).Key;
                        if (myKey != null)
                        {
                            MenuItemDark item = new();
                            item.Header = myKey.Replace("_", "__") + " (constant)";
                            item.Click += (sender2, ev2) =>
                            {
                                if (!((Keyboard.Modifiers & ModifierKeys.Shift) == ModifierKeys.Shift))
                                {
                                    doc.Replace(line.ParentVisualLine.StartOffset + line.RelativeTextOffset,
                                                text.Length, myKey, null);
                                    codeEditorInst.DecompiledChanged = true;
                                }
                            };
                            contextMenu.Items.Add(item);
                        }
                        contextMenu.Items.Add(new MenuItemDark() { Header = id + " (number)", IsEnabled = false });

                        if (ReferenceEquals(textArea, codeEditorInst.DecompiledEditor.TextArea))
                            codeEditorInst.append_gamemaker_document_tool_menus(contextMenu);
                        contextMenu.IsOpen = true;
                    }
                };

                return line;
            }
        }

        public class NameGenerator : VisualLineElementGenerator
        {
            private readonly TextArea textArea;
            private readonly TextEditor textEditorInst;
            private readonly UndertaleCodeEditor codeEditorInst;

            private static Brush ResourceBrush => (Brush)Application.Current.Resources["MewMewSemanticResource"];
            private static Brush FunctionBrush => (Brush)Application.Current.Resources["MewMewSemanticFunction"];
            private static Brush GlobalBrush => (Brush)Application.Current.Resources["MewMewSemanticGlobal"];
            private static Brush ConstantBrush => (Brush)Application.Current.Resources["MewMewSemanticConstant"];
            private static Brush MacroBrush => (Brush)Application.Current.Resources["MewMewSemanticMacro"];
            private static Brush IdentifierBrush => (Brush)Application.Current.Resources["MewMewSemanticIdentifier"];
            private static Brush InstanceBrush => (Brush)Application.Current.Resources["MewMewSemanticBuiltin"];
            private static Brush LocalBrush => (Brush)Application.Current.Resources["MewMewSemanticLocal"];

            // <offset, length>
            private readonly Dictionary<int, int> lineNameSections = new();

            public NameGenerator(UndertaleCodeEditor codeEditorInst, TextArea textAreaInst)
            {
                this.codeEditorInst = codeEditorInst;

                textArea = textAreaInst;
                textEditorInst = textAreaInst.GetService(typeof(TextEditor)) as TextEditor;


            }

            public override void StartGeneration(ITextRunConstructionContext context)
            {
                lineNameSections.Clear();

                var docLine = context.VisualLine.FirstDocumentLine;
                if (docLine.Length != 0)
                {
                    int line = docLine.LineNumber;
                    var highlighter = textArea.GetService(typeof(IHighlighter)) as IHighlighter;
                    if (highlighter == null)
                    {
                        base.StartGeneration(context);
                        return;
                    }

                    HighlightedLine highlighted;
                    try
                    {
                        highlighted = highlighter.HighlightLine(line);
                    }
                    catch
                    {
                        Debug.WriteLine($"(NameGenerator) Code editor line {line} highlight error.");
                        base.StartGeneration(context);
                        return;
                    }

                    foreach (var section in highlighted.Sections)
                    {
                        if (section.Color.Name is "Identifier" or "Function" or "AltIdentifier")
                            lineNameSections[section.Offset] = section.Length;
                    }
                }

                base.StartGeneration(context);
            }

            /// Gets the first offset >= startOffset where the generator wants to construct
            /// an element.
            /// Return -1 to signal no interest.
            public override int GetFirstInterestedOffset(int startOffset)
            {
                foreach (var section in lineNameSections)
                {
                    if (startOffset <= section.Key)
                        return section.Key;
                }

                return -1;
            }

            /// Constructs an element at the specified offset.
            /// May return null if no element should be constructed.
            public override VisualLineElement ConstructElement(int offset)
            {
                int nameLength = -1;
                if (!lineNameSections.TryGetValue(offset, out nameLength))
                    return null;

                var doc = CurrentContext.Document;
                string nameText = doc.GetText(offset, nameLength);

                UndertaleData data = mainWindow.Data;
                if (data == null)
                    return null;
                bool preview_editor = mainWindow.is_resolve_incoming_area(textArea);
                bool source_editor = (codeEditorInst != null && ReferenceEquals(textArea, codeEditorInst.DecompiledEditor.TextArea)) || preview_editor;
                var snapshot = preview_editor
                    ? textArea.TextView.LineTransformers.OfType<RainbowTransformer>().FirstOrDefault()?.current_source_symbols
                    : (source_editor ? codeEditorInst.rainbow_transformer?.current_source_symbols : null);
                bool func = offset + nameLength < doc.TextLength && doc.GetCharAt(offset + nameLength) == '(';
                int previous = offset - 1;
                while (previous >= 0 && char.IsWhiteSpace(doc.GetCharAt(previous)))
                    previous--;
                bool member = previous >= 0 && doc.GetCharAt(previous) == '.';
                var binding = member ? GmlSourceSymbols.SourceBindingKind.None : GmlSourceSymbols.binding_at(snapshot, nameText, offset);
                bool alias = source_editor && !member && nameText.Length > 3 &&
                    nameText.StartsWith("arg", StringComparison.Ordinal) && nameText.Skip(3).All(char.IsDigit);
                if (source_editor && snapshot != null)
                {
                    var embedded = ReferenceEquals(codeEditorInst.displayed_data, data) ? mainWindow.feather_resources.Declarations.ready(data) : null;
                    if (snapshot.MacroNames.Contains(nameText) || embedded?.Macros.Contains(nameText) == true)
                        return new ColorVisualLineText(nameText, CurrentContext.VisualLine, nameLength, MacroBrush);
                    if (snapshot.EnumMembers.ContainsKey(nameText) || embedded?.Members.ContainsKey(nameText) == true ||
                        snapshot.EnumDeclarationOffsets.Contains(offset) ||
                        (member && GmlSourceSymbols.is_enum_member(snapshot, offset, nameText, embedded?.Members)))
                        return new ColorVisualLineText(nameText, CurrentContext.VisualLine, nameLength, ConstantBrush);
                }
                if (binding == GmlSourceSymbols.SourceBindingKind.Parameter ||
                    (alias && binding == GmlSourceSymbols.SourceBindingKind.None && snapshot?.AllNames.Contains(nameText) != true))
                    return new ColorVisualLineText(nameText, CurrentContext.VisualLine, nameLength,
                        Settings.Instance.code_arg_alias_style == "BuiltInVariable" ? InstanceBrush : LocalBrush);
                UndertaleNamedResource val = null;
                bool nonResourceReference = false;

                var editor = textEditorInst;

                // Process the content of this identifier/function
                if (func)
                {
                    val = null;
                    if (!data.IsVersionAtLeast(2, 3)) // in GMS2.3 every custom "function" is in fact a member variable and scripts are never referenced directly
                        ScriptsDict.TryGetValue(nameText, out val);
                    if (val == null)
                    {
                        FunctionsDict.TryGetValue(nameText, out val);
                        if (data.IsVersionAtLeast(2, 3))
                        {
                            if (val != null)
                            {
                                if (CodeDict.TryGetValue(val.Name.Content, out _))
                                    val = null; // in GMS2.3 every custom "function" is in fact a member variable, and the names in functions make no sense (they have the gml_Script_ prefix)
                            }
                            else
                            {
                                // Resolve 2.3 sub-functions for their parent entry
                                if (data.GlobalFunctions?.TryGetFunction(nameText, out Underanalyzer.IGMFunction f) == true)
                                {
                                    ScriptsDict.TryGetValue(f.Name.Content, out val);
                                    val = (val as UndertaleScript)?.Code;
                                }
                            }
                        }
                    }
                    if (val == null)
                    {
                        if (data.BuiltinList.Functions.ContainsKey(nameText))
                        {
                            var res = new ColorVisualLineText(nameText, CurrentContext.VisualLine, nameLength,
                                                              FunctionBrush);
                            res.Bold = true;
                            return res;
                        }
                    }
                }
                else
                {
                    NamedObjDict.TryGetValue(nameText, out val);
                    if (data.IsVersionAtLeast(2, 3))
                    { 
                        if (val is UndertaleScript)
                            val = null; // in GMS2.3 scripts are never referenced directly

                        if (data.GlobalFunctions?.TryGetFunction(nameText, out Underanalyzer.IGMFunction globalFunc) == true &&
                            globalFunc is UndertaleFunction utGlobalFunc)
                        {
                            // Try getting script that this function reference belongs to
                            if (NamedObjDict.TryGetValue("gml_Script_" + nameText, out val) && val is UndertaleScript script)
                            {
                                // Highlight like a function as well
                                val = script.Code;
                                func = true;
                            }
                        }

                        if (val == null)
                        {
                            // Try to get basic function
                            if (FunctionsDict.TryGetValue(nameText, out val))
                            {
                                func = true;
                            }
                        }

                        if (val == null)
                        {
                            // Try resolving to room instance ID
                            string instanceIdPrefix = data.ToolInfo.InstanceIdPrefix();
                            if (nameText.StartsWith(instanceIdPrefix) &&
                                int.TryParse(nameText[instanceIdPrefix.Length..], out int id) && id >= 100000)
                            {
                                // TODO: We currently mark this as a non-resource reference, but ideally
                                // we resolve this to the room that this instance ID occurs in.
                                // However, we should only do this when actually clicking on it.
                                nonResourceReference = true;
                            }
                        }
                    }
                }
                if (val == null && !nonResourceReference)
                {
                    // Check for variable name colors
                    if (offset >= 7)
                    {
                        if (doc.GetText(offset - 7, 7) == "global.")
                        {
                            return new ColorVisualLineText(nameText, CurrentContext.VisualLine, nameLength,
                                                           GlobalBrush);
                        }
                    }
                    if (data.BuiltinList.Constants.ContainsKey(nameText))
                        return new ColorVisualLineText(nameText, CurrentContext.VisualLine, nameLength,
                                                       ConstantBrush);
                    if (data.BuiltinList.GlobalVars.ContainsKey(nameText) ||
                        data.BuiltinList.InstanceVars.ContainsKey(nameText) ||
                        data.BuiltinList.GlobalArrayVars.ContainsKey(nameText))
                        return new ColorVisualLineText(nameText, CurrentContext.VisualLine, nameLength,
                                                       InstanceBrush);
                    if (binding == GmlSourceSymbols.SourceBindingKind.Local ||
                        (!member && snapshot == null && codeEditorInst?.CurrentLocals?.Contains(nameText) == true))
                        return new ColorVisualLineText(nameText, CurrentContext.VisualLine, nameLength, LocalBrush);
                    if (snapshot?.AllNames.Contains(nameText) == true && !func && !member)
                        return new ColorVisualLineText(nameText, CurrentContext.VisualLine, nameLength, IdentifierBrush);
                    if (!member && codeEditorInst?.CurrentLocals?.Contains(nameText) == true && snapshot?.AllNames.Contains(nameText) != true)
                        return new ColorVisualLineText(nameText, CurrentContext.VisualLine, nameLength, LocalBrush);
                    return null;
                }

                var line = new ClickVisualLineText(nameText, CurrentContext.VisualLine, nameLength,
                                                   func ? FunctionBrush : ResourceBrush) { navigation_target = val };
                if (func)
                {
                    // Make function references bold as well as a different color
                    line.Bold = true;
                }
                if (val is not null)
                {
                    // Add click operation when we have a resource
                    line.Clicked += async (text, button) =>
                    {
                        if (button == Input.MouseButton.Right)
                        {
                            var origin = codeEditorInst?.DataContext;
                            if (!await mainWindow.finish_compile(data, () => codeEditorInst == null ||
                                ReferenceEquals(origin, codeEditorInst.DataContext) && codeEditorInst.IsLoaded))
                                return;
                        }

                        if (button == Input.MouseButton.Right)
                        {
                            var contextMenu = new ContextMenuDark
                            {
                                Placement = PlacementMode.MousePoint,
                                DataContext = val
                            };
                            if (!mainWindow.has_active_resolve)
                            {
                                var menuItem = new MenuItemDark
                                {
                                    Header = "Open in new tab"
                                };
                                menuItem.Click += async (_, _) =>
                                {
                                    await mainWindow.open_reference(data, codeEditorInst, val, true);
                                };
                                contextMenu.Items.Add(menuItem);
                            }
                            if (ReferenceEquals(textEditorInst, codeEditorInst?.DecompiledEditor))
                            {
                                codeEditorInst.append_split_definition_menu(contextMenu, nameText, offset, resource: val);
                                codeEditorInst.append_function_description_menu(contextMenu, nameText, offset);
                                codeEditorInst.append_object_description_menu(contextMenu, nameText, offset);
                                codeEditorInst.append_gamemaker_document_tool_menus(contextMenu);
                            }
                            if (contextMenu.Items.Count > 0)
                                contextMenu.IsOpen = true;
                        }
                        else
                        {
                            if (mainWindow.has_active_resolve)
                                return;
                            bool inspectorClick = button == Input.MouseButton.Middle ||
                                (button == Input.MouseButton.Left && Input.Keyboard.Modifiers == Input.ModifierKeys.Alt);
                            await mainWindow.open_reference(data, codeEditorInst, val, inspectorClick,
                                respect_inspector: inspectorClick);
                        }
                    };
                }

                return line;
            }
        }

        public class ColorVisualLineText : VisualLineText
        {
            private string Text { get; set; }
            private Brush ForegroundBrush { get; set; }

            public bool Bold { get; set; } = false;

            /// <summary>
            /// Creates a visual line text element with the specified length.
            /// It uses the <see cref="ITextRunConstructionContext.VisualLine"/> and its
            /// <see cref="VisualLineElement.RelativeTextOffset"/> to find the actual text string.
            /// </summary>
            public ColorVisualLineText(string text, VisualLine parentVisualLine, int length, Brush foregroundBrush)
                : base(parentVisualLine, length)
            {
                Text = text;
                ForegroundBrush = foregroundBrush;
            }

            public override TextRun CreateTextRun(int startVisualColumn, ITextRunConstructionContext context)
            {
                if (ForegroundBrush != null)
                    TextRunProperties.SetForegroundBrush(ForegroundBrush);
                if (Bold)
                    TextRunProperties.SetTypeface(new Typeface(TextRunProperties.Typeface.FontFamily, FontStyles.Normal, FontWeights.Bold, FontStretches.Normal));
                return base.CreateTextRun(startVisualColumn, context);
            }

            protected override VisualLineText CreateInstance(int length)
            {
                return new ColorVisualLineText(Text, ParentVisualLine, length, null);
            }
        }

        public class ClickVisualLineText : VisualLineText
        {

            public delegate void ClickHandler(string text, Input.MouseButton button);

            public event ClickHandler Clicked;

            internal bool has_click_action => Clicked != null;
            internal UndertaleNamedResource navigation_target { get; set; }

            private string Text { get; set; }
            private Brush ForegroundBrush { get; set; }

            public bool Bold { get; set; } = false;

            /// <summary>
            /// Creates a visual line text element with the specified length.
            /// It uses the <see cref="ITextRunConstructionContext.VisualLine"/> and its
            /// <see cref="VisualLineElement.RelativeTextOffset"/> to find the actual text string.
            /// </summary>
            public ClickVisualLineText(string text, VisualLine parentVisualLine, int length, Brush foregroundBrush = null)
                : base(parentVisualLine, length)
            {
                Text = text;
                ForegroundBrush = foregroundBrush;
            }


            public override TextRun CreateTextRun(int startVisualColumn, ITextRunConstructionContext context)
            {
                if (ForegroundBrush != null)
                    TextRunProperties.SetForegroundBrush(ForegroundBrush);
                if (Bold)
                    TextRunProperties.SetTypeface(new Typeface(TextRunProperties.Typeface.FontFamily, FontStyles.Normal, FontWeights.Bold, FontStretches.Normal));
                return base.CreateTextRun(startVisualColumn, context);
            }

            bool LinkIsClickable()
            {
                if (string.IsNullOrEmpty(Text))
                    return false;
                return (Keyboard.Modifiers & ModifierKeys.Control) == ModifierKeys.Control;
            }


            protected override void OnQueryCursor(QueryCursorEventArgs e)
            {
                if (LinkIsClickable())
                {
                    e.Handled = true;
                    e.Cursor = Cursors.Hand;
                }
            }

            protected override void OnMouseDown(MouseButtonEventArgs e)
            {
                if (e.Handled)
                    return;
                if ((e.ChangedButton == Input.MouseButton.Left && LinkIsClickable())
                    || e.ChangedButton == Input.MouseButton.Middle || e.ChangedButton == Input.MouseButton.Right)
                {
                    if (Clicked != null)
                    {
                        Clicked(Text, e.ChangedButton);
                        e.Handled = true;
                    }
                }
            }

            protected override VisualLineText CreateInstance(int length)
            {
                var res = new ClickVisualLineText(Text, ParentVisualLine, length) { navigation_target = navigation_target };
                res.Clicked += Clicked;
                return res;
            }
        }

        private void ZoomChange(bool zoomingIn)
        {
            bool fontSizeChanged = false;
            TextView view1 = DecompiledEditor.TextArea.TextView;
            TextViewPosition? position1 = view1.GetPosition(new Point(0.0, view1.ScrollOffset.Y + 0.5));
            TextView view2 = DisassemblyEditor.TextArea.TextView;
            TextViewPosition? position2 = view2.GetPosition(new Point(0.0, view2.ScrollOffset.Y + 0.5));
            if (zoomingIn)
            {
                if (ZoomFontSize < 100)
                {
                    ZoomFontSize += 1;
                    fontSizeChanged = true;
                }
            }
            else
            {
                if (ZoomFontSize > 5)
                {
                    ZoomFontSize -= 1;
                    fontSizeChanged = true;
                }
            }
            if (fontSizeChanged)
            {
                DecompiledEditor.FontSize = ZoomFontSize;
                DisassemblyEditor.FontSize = ZoomFontSize;
                LastZoomFontSize = ZoomFontSize;
                if (position1.HasValue)
                {
                    DecompiledEditor.UpdateLayout();
                    DecompiledEditor.ScrollTo(position1.Value.Line, -1, VisualYPosition.LineTop, 0.0, 0.0);
                }
                if (position2.HasValue)
                {
                    DisassemblyEditor.UpdateLayout();
                    DisassemblyEditor.ScrollTo(position2.Value.Line, -1, VisualYPosition.LineTop, 0.0, 0.0);
                }
            }
        }

        private void Grid_PreviewMouseWheel(object sender, MouseWheelEventArgs e)
        {
            if (Keyboard.Modifiers == ModifierKeys.Control)
            {
                e.Handled = true;
                ZoomChange(e.Delta > 0);
            }
        }

        private static bool handle_gm_backspace(ICSharpCode.AvalonEdit.TextEditor editor)
        {
            if (editor?.Document == null || editor.IsReadOnly || editor.SelectionLength != 0)
                return false;
            if (!Settings.Instance.code_trim_backspace)
                return false;

            var document = editor.Document;
            int caret = Math.Max(0, Math.Min(editor.CaretOffset, document.TextLength));
            if (caret <= 0)
                return false;
            var line = document.GetLineByOffset(caret);

            if (Settings.Instance.code_trim_backspace && caret > line.Offset)
            {
                string before = document.GetText(line.Offset, caret - line.Offset);
                if (before.Length > 0 && before.All(c => c == ' ' || c == '\t'))
                {
                    int remove = 1;
                    if (before[before.Length - 1] == ' ')
                    {
                        int indent = Math.Max(1, editor.Options?.IndentationSize ?? Settings.Instance.CodeTabSize);
                        int spaces = 0;
                        for (int i = before.Length - 1; i >= 0 && before[i] == ' '; i--)
                            spaces++;
                        remove = Math.Max(1, Math.Min(spaces, ((spaces - 1) % indent) + 1));
                    }
                    document.Remove(caret - remove, remove);
                    editor.CaretOffset = caret - remove;
                    return true;
                }
            }

            if (caret != line.Offset || line.LineNumber <= 1)
                return false;

            var previous = line.PreviousLine;
            if (previous == null)
                return false;
            string currentText = document.GetText(line.Offset, line.Length);
            int trim = GetLeadingWhitespace(currentText).Length;

            int newlineLength = line.Offset - previous.EndOffset;
            if (newlineLength <= 0)
                return false;
            document.Replace(previous.EndOffset, newlineLength + trim, string.Empty);
            editor.CaretOffset = previous.EndOffset;
            return true;
        }

        private static string GetPreferredEditorNewLine(string source)
        {
            return !string.IsNullOrEmpty(source) && source.Contains("\r\n", StringComparison.Ordinal) ? "\r\n" : "\n";
        }

        private static bool extend_comment(ICSharpCode.AvalonEdit.TextEditor editor)
        {
            if (editor?.Document == null || editor.IsReadOnly)
                return false;

            var document = editor.Document;
            int caret = Math.Max(0, Math.Min(editor.CaretOffset, document.TextLength));
            var line = document.GetLineByOffset(caret);
            string source = document.Text ?? string.Empty;
            string beforeCaret = document.GetText(line.Offset, caret - line.Offset);
            string indent = GetLeadingWhitespace(beforeCaret);
            string trimmed = beforeCaret.TrimStart(' ', '\t');
            string continuation = null;

            if (trimmed.StartsWith("///", StringComparison.Ordinal))
                continuation = "/// ";
            else if (IsInsideBlockCommentAtOffset(source, caret))
                continuation = trimmed.StartsWith("*", StringComparison.Ordinal) ? "* " : " * ";

            if (continuation == null)
                return false;

            string newline = GetPreferredEditorNewLine(source);
            string insertion = newline + indent + continuation;
            document.Insert(caret, insertion);
            editor.CaretOffset = caret + insertion.Length;
            editor.SelectionLength = 0;
            editor.Focus();
            return true;
        }

        private static bool IsInsideBlockCommentAtOffset(string source, int offset)
        {
            if (string.IsNullOrEmpty(source) || offset <= 0)
                return false;

            offset = Math.Max(0, Math.Min(offset, source.Length));
            bool block = false;
            bool line = false;
            char quote = '\0';
            bool escaped = false;

            for (int i = 0; i < offset; i++)
            {
                char c = source[i];
                char next = i + 1 < offset ? source[i + 1] : '\0';

                if (line)
                {
                    if (c == '\r' || c == '\n')
                        line = false;
                    continue;
                }
                if (block)
                {
                    if (c == '*' && next == '/')
                    {
                        block = false;
                        i++;
                    }
                    continue;
                }
                if (quote != '\0')
                {
                    if (escaped)
                        escaped = false;
                    else if (c == '\\')
                        escaped = true;
                    else if (c == quote)
                        quote = '\0';
                    continue;
                }
                if (c == '"' || c == '\'')
                {
                    quote = c;
                    continue;
                }
                if (c == '/' && next == '/')
                {
                    line = true;
                    i++;
                    continue;
                }
                if (c == '/' && next == '*')
                {
                    block = true;
                    i++;
                }
            }
            return block;
        }

        private static void auto_indent(ICSharpCode.AvalonEdit.TextEditor editor)
        {
            if (editor == null)
                return;

            editor.TextArea.PreviewKeyDown += (_, e) =>
            {
                if (e.Handled || Settings.Instance.CodeAutoIndentMode == CodeIndentMode.Off || editor.IsReadOnly || editor.SelectionLength != 0 ||
                    (e.Key != Key.Enter && e.Key != Key.Return) ||
                    (Keyboard.Modifiers & (ModifierKeys.Control | ModifierKeys.Alt)) != 0)
                    return;

                try
                {
                    var document = editor.Document;
                    int caret = editor.CaretOffset;
                    var line = document.GetLineByOffset(caret);
                    string before = document.GetText(line.Offset, caret - line.Offset);
                    string after = document.GetText(caret, line.EndOffset - caret);
                    string baseIndent = GetLeadingWhitespace(before);
                    string trimmedBefore = before.TrimEnd();
                    string trimmedAfter = after.TrimStart();
                    string indentUnit = GetEditorIndentUnit(editor);

                    CodeIndentMode indentMode = Settings.Instance.CodeAutoIndentMode;
                    bool closingBraceOnly = indentMode == CodeIndentMode.ClosingBrace;
                    bool braceMode = indentMode == CodeIndentMode.Braces || indentMode == CodeIndentMode.Full;
                    bool fullMode = indentMode == CodeIndentMode.Full;
                    bool endsWithOpenBrace = trimmedBefore.EndsWith("{", StringComparison.Ordinal);
                    if (endsWithOpenBrace)
                    {
                        int braceOffset = line.Offset + before.LastIndexOf('{');
                        if (braceOffset >= 0 && IsInsideStringOrComment(document.Text, braceOffset))
                            endsWithOpenBrace = false;
                    }

                    bool immediateClosingBrace = endsWithOpenBrace &&
                        trimmedAfter.StartsWith("}", StringComparison.Ordinal) &&
                        string.IsNullOrWhiteSpace(after.Substring(0, after.Length - trimmedAfter.Length));

                    if (closingBraceOnly && !immediateClosingBrace)
                        return;

                    bool openBlock = braceMode && endsWithOpenBrace;
                    bool caseLabel = fullMode && Regex.IsMatch(trimmedBefore, @"^(case\b.*:|default\s*:)$", RegexOptions.IgnoreCase);
                    string nextIndent = baseIndent + ((openBlock || caseLabel) ? indentUnit : string.Empty);
                    string newline = Environment.NewLine;

                    if (immediateClosingBrace && (closingBraceOnly || braceMode))
                    {
                        string caretIndent = closingBraceOnly ? baseIndent : nextIndent;
                        string insert = newline + caretIndent + newline + baseIndent;
                        document.Insert(caret, insert);
                        editor.CaretOffset = caret + newline.Length + caretIndent.Length;
                    }
                    else
                    {
                        string insert = newline + nextIndent;
                        document.Insert(caret, insert);
                        editor.CaretOffset = caret + insert.Length;
                    }
                    e.Handled = true;
                }
                catch
                {
                }
            };

            editor.TextArea.TextEntering += (_, e) =>
            {
                CodeIndentMode indentMode = Settings.Instance.CodeAutoIndentMode;
                if (e.Handled || (indentMode != CodeIndentMode.ClosingBrace && indentMode != CodeIndentMode.Braces && indentMode != CodeIndentMode.Full) ||
                    editor.IsReadOnly || editor.SelectionLength != 0 || e.Text != "}")
                    return;
                try
                {
                    var document = editor.Document;
                    int caret = editor.CaretOffset;
                    var line = document.GetLineByOffset(caret);
                    string before = document.GetText(line.Offset, caret - line.Offset);
                    if (before.Length == 0 || !string.IsNullOrWhiteSpace(before))
                        return;

                    string outdented;
                    if (!match_brace_indent(document.Text, caret, out outdented))
                        outdented = RemoveOneIndentLevel(before, editor);

                    if (outdented == before)
                        return;
                    document.Replace(line.Offset, before.Length, outdented);
                    editor.CaretOffset = line.Offset + outdented.Length;
                }
                catch
                {
                }
            };
        }

        private static bool match_brace_indent(string source, int caret, out string indent)
        {
            indent = null;
            if (string.IsNullOrEmpty(source) || caret <= 0)
                return false;

            string clean;
            try
            {
                clean = GmlLexicalText.MaskCommentsAndStrings(source, true);
            }
            catch
            {
                return false;
            }

            int depth = 0;
            int start = Math.Min(caret - 1, clean.Length - 1);
            for (int i = start; i >= 0; i--)
            {
                char c = clean[i];
                if (c == '}')
                {
                    depth++;
                    continue;
                }
                if (c != '{')
                    continue;
                if (depth > 0)
                {
                    depth--;
                    continue;
                }

                int lineStart = i;
                while (lineStart > 0 && clean[lineStart - 1] != '\n' && clean[lineStart - 1] != '\r')
                    lineStart--;
                int j = lineStart;
                while (j < i && (source[j] == ' ' || source[j] == '\t'))
                    j++;
                indent = source.Substring(lineStart, j - lineStart);
                return true;
            }
            return false;
        }

        private static string GetEditorIndentUnit(ICSharpCode.AvalonEdit.TextEditor editor)
        {
            int size = Math.Max(1, editor.Options.IndentationSize);
            return editor.Options.ConvertTabsToSpaces ? new string(' ', size) : "\t";
        }

        private static string RemoveOneIndentLevel(string indent, ICSharpCode.AvalonEdit.TextEditor editor)
        {
            if (string.IsNullOrEmpty(indent))
                return indent ?? string.Empty;
            if (indent.EndsWith("\t", StringComparison.Ordinal))
                return indent.Substring(0, indent.Length - 1);

            int size = Math.Max(1, editor.Options.IndentationSize);
            int remove = 0;
            for (int i = indent.Length - 1; i >= 0 && remove < size && indent[i] == ' '; i--)
                remove++;
            if (remove > 0)
                return indent.Substring(0, indent.Length - remove);
            return indent;
        }

        private static bool IsInsideStringOrComment(string text, int offset)
        {
            if (string.IsNullOrEmpty(text) || offset < 0)
                return false;
            bool line = false, block = false, escaped = false;
            char quote = '\0';
            for (int i = 0; i <= offset && i < text.Length; i++)
            {
                char c = text[i];
                char next = i + 1 < text.Length ? text[i + 1] : '\0';
                if (line)
                {
                    if (c == '\r' || c == '\n')
                        line = false;
                    continue;
                }
                if (block)
                {
                    if (c == '*' && next == '/')
                    {
                        block = false;
                        i++;
                    }
                    continue;
                }
                if (quote != '\0')
                {
                    if (escaped)
                        escaped = false;
                    else if (c == '\\')
                        escaped = true;
                    else if (c == quote)
                        quote = '\0';
                    continue;
                }
                if (c == '/' && next == '/')
                {
                    line = true;
                    i++;
                    continue;
                }
                if (c == '/' && next == '*')
                {
                    block = true;
                    i++;
                    continue;
                }
                if (c == '"' || c == '\'')
                    quote = c;
            }
            return line || block || quote != '\0';
        }

        private static string GetLeadingWhitespace(string text)
        {
            if (string.IsNullOrEmpty(text))
                return string.Empty;
            int i = 0;
            while (i < text.Length && (text[i] == ' ' || text[i] == '\t'))
                i++;
            return text.Substring(0, i);
        }

        private sealed class GmlViewRenderer : IBackgroundRenderer
        {
            private readonly TextEditor editor;
            private readonly DispatcherTimer timer;
            private readonly List<TextSegment> selection_matches = new();
            private ITextSourceVersion selection_version;
            private int selection_start;
            private int selection_length;

            public GmlViewRenderer(TextEditor editor)
            {
                this.editor = editor;
                timer = new DispatcherTimer(DispatcherPriority.Background, editor.Dispatcher)
                {
                    Interval = TimeSpan.FromMilliseconds(550)
                };
                timer.Tick += (_, _) =>
                {
                    timer.Stop();
                    RefreshGmlViewHighlights();
                };
                Action schedule = () =>
                {
                    selection_matches.Clear();
                    selection_version = null;
                    timer.Stop();
                    if (editor.IsLoaded && Settings.Instance.code_highlight_matches && editor.SelectionLength > 0)
                        timer.Start();
                    editor.TextArea.TextView.InvalidateLayer(KnownLayer.Background);
                };
                editor.TextArea.SelectionChanged += (_, _) => schedule();
                editor.Document.Changed += (_, _) => schedule();
                editor.TextArea.Caret.PositionChanged += (_, _) =>
                    editor.TextArea.TextView.InvalidateLayer(KnownLayer.Background);
                editor.Loaded += (_, _) => RefreshGmlViewHighlights();
                editor.Unloaded += (_, _) =>
                {
                    timer.Stop();
                    selection_matches.Clear();
                    selection_version = null;
                };
            }

            internal void RefreshGmlViewHighlights()
            {
                timer.Stop();
                selection_matches.Clear();
                selection_version = null;
                if (editor.IsLoaded && Settings.Instance.code_highlight_matches &&
                    editor.SelectionLength > 0 && editor.SelectionLength <= 256)
                {
                    string selected = editor.SelectedText ?? string.Empty;
                    if (selected.Length > 0 && selected.IndexOf('\n') < 0 && selected.IndexOf('\r') < 0)
                    {
                        string source = editor.Document.Text;
                        int from = 0;
                        int count = 0;
                        while (from <= source.Length - selected.Length && count < 2048)
                        {
                            int found = source.IndexOf(selected, from, StringComparison.Ordinal);
                            if (found < 0)
                                break;
                            if (!(found == editor.SelectionStart && selected.Length == editor.SelectionLength))
                                selection_matches.Add(new TextSegment { StartOffset = found, Length = selected.Length });
                            from = found + Math.Max(1, selected.Length);
                            count++;
                        }
                        selection_version = editor.Document.Version;
                        selection_start = editor.SelectionStart;
                        selection_length = editor.SelectionLength;
                    }
                }
                editor.TextArea.TextView.InvalidateLayer(KnownLayer.Background);
            }

            public KnownLayer Layer => KnownLayer.Background;

            public void Draw(TextView textView, DrawingContext drawingContext)
            {
                if (editor.Document == null || !textView.VisualLinesValid)
                    return;
                var settings = Settings.Instance;
                var palette = NativeTheme.current(settings);
                if (settings.CodeIndentGuides)
                    DrawIndentGuides(textView, drawingContext, palette);
                if (settings.code_highlight_matches && selection_matches.Count > 0 &&
                    ReferenceEquals(selection_version, editor.Document.Version) &&
                    selection_start == editor.SelectionStart && selection_length == editor.SelectionLength)
                {
                    var fill = NativeTheme.brush(Color.FromArgb(58, palette.Highlight.R, palette.Highlight.G, palette.Highlight.B));
                    var pen = new Pen(NativeTheme.brush(Color.FromArgb(105, palette.Highlight.R, palette.Highlight.G, palette.Highlight.B)), 1);
                    pen.Freeze();
                    int visibleStart = 0;
                    int visibleEnd = editor.Document.TextLength;
                    if (textView.VisualLines.Count > 0)
                    {
                        visibleStart = textView.VisualLines[0].FirstDocumentLine.Offset;
                        visibleEnd = textView.VisualLines[textView.VisualLines.Count - 1].LastDocumentLine.EndOffset;
                    }
                    foreach (var segment in selection_matches)
                    {
                        if (segment.EndOffset < visibleStart || segment.StartOffset > visibleEnd)
                            continue;
                        foreach (Rect rect in BackgroundGeometryBuilder.GetRectsForSegment(textView, segment))
                            drawingContext.DrawRectangle(fill, pen, rect);
                    }
                }
                if (settings.code_highlight_pairs && editor.Document.TextLength > 0)
                {
                    var rainbow = textView.LineTransformers.OfType<RainbowTransformer>().FirstOrDefault();
                    int caret = Math.Clamp(editor.CaretOffset, 0, editor.Document.TextLength);
                    foreach (int offset in new[] { caret, caret - 1 })
                    {
                        if (offset < 0 || offset >= editor.Document.TextLength)
                            continue;
                        int match = rainbow?.FindPartner(offset) ?? -1;
                        if (match < 0 || match >= editor.Document.TextLength)
                            continue;
                        var fill = NativeTheme.brush(Color.FromArgb(82, palette.Highlight.R, palette.Highlight.G, palette.Highlight.B));
                        var pen = new Pen(NativeTheme.brush(Color.FromArgb(200, palette.Highlight.R, palette.Highlight.G, palette.Highlight.B)), 1);
                        pen.Freeze();
                        DrawSymbol(textView, drawingContext, fill, pen, offset);
                        DrawSymbol(textView, drawingContext, fill, pen, match);
                        break;
                    }
                }
            }

            private void DrawSymbol(TextView textView, DrawingContext drawingContext, Brush fill, Pen pen, int offset)
            {
                if (offset < 0 || offset >= editor.Document.TextLength)
                    return;
                var segment = new TextSegment { StartOffset = offset, Length = 1 };
                foreach (Rect rect in BackgroundGeometryBuilder.GetRectsForSegment(textView, segment))
                    drawingContext.DrawRectangle(fill, pen, rect);
            }

            private void DrawIndentGuides(ICSharpCode.AvalonEdit.Rendering.TextView textView, DrawingContext drawingContext, NativeTheme.Palette palette)
            {
                int indentSize = Math.Max(1, editor.Options?.IndentationSize ?? 4);
                var brush = new SolidColorBrush(Color.FromArgb(72, palette.EditorLineNumbers.R, palette.EditorLineNumbers.G, palette.EditorLineNumbers.B));
                var pen = new Pen(brush, 1);
                if (brush.CanFreeze)
                    brush.Freeze();
                if (pen.CanFreeze)
                    pen.Freeze();
                foreach (var visualLine in textView.VisualLines)
                {
                    var line = visualLine.FirstDocumentLine;
                    if (line == null || line.Length <= 0)
                        continue;
                    int visualColumn = 0;
                    for (int i = 0; i < line.Length; i++)
                    {
                        char c = editor.Document.GetCharAt(line.Offset + i);
                        if (c == ' ')
                            visualColumn++;
                        else if (c == '\t')
                            visualColumn += indentSize - (visualColumn % indentSize);
                        else
                            break;
                        if (visualColumn <= 0 || visualColumn % indentSize != 0)
                            continue;

                        var location = new ICSharpCode.AvalonEdit.TextViewPosition(
                            line.LineNumber, i + 2);
                        Point top = textView.GetVisualPosition(location,
                            ICSharpCode.AvalonEdit.Rendering.VisualYPosition.LineTop);
                        Point bottom = textView.GetVisualPosition(location,
                            ICSharpCode.AvalonEdit.Rendering.VisualYPosition.LineBottom);
                        double x = top.X - textView.ScrollOffset.X;
                        double y1 = top.Y - textView.ScrollOffset.Y;
                        double y2 = bottom.Y - textView.ScrollOffset.Y;
                        if (y2 > y1)
                            drawingContext.DrawLine(pen, new Point(x, y1), new Point(x, y2));
                    }
                }
            }
        }

        private void Grid_PreviewKeyDown(object sender, KeyEventArgs e)
        {
            if (handle_edit_cmd(e))
                return;
            if (e.Key == Key.Insert && Keyboard.Modifiers == ModifierKeys.None &&
                DecompiledEditor.IsKeyboardFocusWithin && !Settings.Instance.CodeAllowOverwriteMode)
            {
                DecompiledEditor.TextArea.OverstrikeMode = false;
                e.Handled = true;
                return;
            }
            if (e.Key == Key.OemPlus || e.Key == Key.Add)
            {
                if (Keyboard.Modifiers == ModifierKeys.Control)
                {
                    e.Handled = true;
                    ZoomChange(true);
                }
            }
            else if ((e.Key == Key.OemMinus || e.Key == Key.Subtract))
            {
                if (Keyboard.Modifiers == ModifierKeys.Control)
                {
                    e.Handled = true;
                    ZoomChange(false);
                }
            }
        }
    }
}
