using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Runtime.Versioning;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Documents;
using System.Windows.Media;
using System.Windows.Threading;
using ICSharpCode.AvalonEdit;
using ICSharpCode.AvalonEdit.Document;
using ICSharpCode.AvalonEdit.Highlighting;
using ICSharpCode.AvalonEdit.Rendering;
using UndertaleModLib;
using UndertaleModTool;

namespace UndertaleModTool.Collaboration
{
    [SupportedOSPlatform("windows7.0")]
    internal sealed class GmlIncomingReviewWindow : MewWindow
    {
        private sealed record Row(string Path, string Base, string Mine, string Incoming, string Result,
            bool Gml = false, bool Order = false, CollaborationRoomMerge.Conflict Conflict = null)
        {
            public string DisplayName
            {
                get
                {
                    if (string.IsNullOrEmpty(Path)) return string.Empty;
                    if (Path.StartsWith("rooms/", StringComparison.OrdinalIgnoreCase))
                        return Path.Substring(6);
                    return System.IO.Path.GetFileName(Path);
                }
            }

            public override string ToString() => Path;
        }

        private sealed class row_draft
        {
            internal string text;
            internal string eol = "\n";
            internal List<gml_conflict_diff.conflict_block> blocks = new();
            internal int active_block;
            internal double base_v, base_h, mine_v, mine_h, incoming_v, incoming_h, result_v, result_h;
        }

        private sealed class diff_background_renderer : IBackgroundRenderer
        {
            private HashSet<int> lines = new();
            private Dictionary<int, List<(int Start, int Length)>> intraline = new();
            private Brush line_brush;
            private Brush span_brush;

            public KnownLayer Layer => KnownLayer.Background;

            internal void update(HashSet<int> lines, Dictionary<int, List<(int Start, int Length)>> intraline,
                Brush line_brush, Brush span_brush)
            {
                this.lines = lines ?? new();
                this.intraline = intraline ?? new();
                this.line_brush = line_brush;
                this.span_brush = span_brush;
            }

            public void Draw(TextView text_view, DrawingContext context)
            {
                if (lines.Count == 0 && intraline.Count == 0)
                    return;
                text_view.EnsureVisualLines();
                double width = Math.Max(text_view.ActualWidth, text_view.ScrollOffset.X + text_view.ActualWidth);
                foreach (var visual_line in text_view.VisualLines)
                {
                    int line_number = visual_line.FirstDocumentLine.LineNumber;
                    if (line_brush != null && lines.Contains(line_number))
                    {
                        double y = visual_line.VisualTop - text_view.ScrollOffset.Y;
                        context.DrawRectangle(line_brush, null, new Rect(0, y, width, visual_line.Height));
                    }
                    if (span_brush != null && intraline.TryGetValue(line_number, out var spans))
                    {
                        int line_start = visual_line.FirstDocumentLine.Offset;
                        int line_end = visual_line.FirstDocumentLine.EndOffset;
                        foreach (var span in spans)
                        {
                            int start = line_start + span.Start;
                            int end = Math.Min(line_end, start + span.Length);
                            if (start >= line_end || end <= start)
                                continue;
                            var builder = new BackgroundGeometryBuilder { CornerRadius = 1 };
                            builder.AddSegment(text_view, new TextSegment { StartOffset = start, Length = end - start });
                            var geometry = builder.CreateGeometry();
                            if (geometry != null)
                                context.DrawGeometry(span_brush, null, geometry);
                        }
                    }
                }
            }
        }

        private sealed class conflict_background_renderer : IBackgroundRenderer
        {
            private readonly TextEditor editor;
            private List<gml_conflict_diff.conflict_block> blocks = new();
            private int active_index = -1;
            private readonly Brush unresolved_bg;
            private readonly Brush active_bg;
            private readonly Brush mine_tint;
            private readonly Brush incoming_tint;
            private readonly Pen accent_pen;
            private readonly Pen active_accent_pen;
            private readonly Pen divider_pen;

            public KnownLayer Layer => KnownLayer.Background;

            internal conflict_background_renderer(TextEditor editor, bool dark)
            {
                this.editor = editor;
                unresolved_bg = freeze(new SolidColorBrush(dark
                    ? Color.FromArgb(0x36, 0xD9, 0x9B, 0x26)
                    : Color.FromArgb(0x28, 0xE6, 0xA8, 0x17)));
                active_bg = freeze(new SolidColorBrush(dark
                    ? Color.FromArgb(0x4C, 0xE8, 0xAA, 0x2C)
                    : Color.FromArgb(0x3A, 0xE6, 0xA8, 0x17)));
                mine_tint = freeze(new SolidColorBrush(dark
                    ? Color.FromArgb(0x30, 0x35, 0x7A, 0xB8)
                    : Color.FromArgb(0x24, 0x35, 0x7A, 0xB8)));
                incoming_tint = freeze(new SolidColorBrush(dark
                    ? Color.FromArgb(0x34, 0x2E, 0x8B, 0x57)
                    : Color.FromArgb(0x26, 0x2E, 0x8B, 0x57)));
                accent_pen = freeze(new Pen(freeze(new SolidColorBrush(dark
                    ? Color.FromRgb(0xD9, 0x9B, 0x26)
                    : Color.FromRgb(0xC9, 0x8A, 0x0A))), 2.5));
                active_accent_pen = freeze(new Pen(freeze(new SolidColorBrush(dark
                    ? Color.FromRgb(0xFF, 0xC8, 0x45)
                    : Color.FromRgb(0xB3, 0x72, 0x00))), 3.5));
                divider_pen = freeze(new Pen(freeze(new SolidColorBrush(dark
                    ? Color.FromArgb(0x90, 0xFF, 0xC8, 0x45)
                    : Color.FromArgb(0x90, 0xB3, 0x72, 0x00))), 1));
            }

            private static T freeze<T>(T value) where T : Freezable
            {
                if (value.CanFreeze)
                    value.Freeze();
                return value;
            }

            internal void update(List<gml_conflict_diff.conflict_block> blocks, int active_index)
            {
                this.blocks = blocks ?? new();
                this.active_index = active_index;
            }

            public void Draw(TextView text_view, DrawingContext context)
            {
                if (blocks.Count == 0 || editor.Document == null)
                    return;
                text_view.EnsureVisualLines();
                var doc = editor.Document;
                double scroll_y = text_view.ScrollOffset.Y;
                double width = Math.Max(text_view.ActualWidth, text_view.ScrollOffset.X + text_view.ActualWidth);

                foreach (var block in blocks)
                {
                    if (block.is_resolved)
                        continue;
                    int doc_len = doc.TextLength;
                    int start_off = Math.Clamp(block.start_offset, 0, doc_len);
                    int end_off = Math.Clamp(block.start_offset + block.length, start_off, doc_len);
                    int start_line = doc.GetLineByOffset(start_off).LineNumber;
                    int end_off_inclusive = end_off > start_off ? end_off - 1 : start_off;
                    int end_line = doc.GetLineByOffset(end_off_inclusive).LineNumber;

                    bool is_active = block.index == active_index;
                    Brush bg = is_active ? active_bg : unresolved_bg;
                    Pen pen = is_active ? active_accent_pen : accent_pen;

                    double top_y = double.NaN;
                    double bottom_y = double.NaN;

                    foreach (var visual_line in text_view.VisualLines)
                    {
                        int ln = visual_line.FirstDocumentLine.LineNumber;
                        if (ln < start_line || ln > end_line)
                            continue;
                        double y = visual_line.VisualTop - scroll_y;
                        double h = visual_line.Height;
                        if (double.IsNaN(top_y))
                            top_y = y;
                        bottom_y = y + h;

                        context.DrawRectangle(bg, null, new Rect(0, y, width, h));
                        if (!block.edited && block.initial_mine_lines > 0 && block.initial_incoming_lines > 0)
                        {
                            int rel = ln - start_line;
                            if (rel < block.initial_mine_lines)
                                context.DrawRectangle(mine_tint, null, new Rect(0, y, width, h));
                            else
                                context.DrawRectangle(incoming_tint, null, new Rect(0, y, width, h));
                            if (rel == block.initial_mine_lines)
                                context.DrawLine(divider_pen, new Point(0, y), new Point(width, y));
                        }
                    }

                    if (!double.IsNaN(top_y) && !double.IsNaN(bottom_y))
                        context.DrawLine(pen, new Point(1.5, top_y), new Point(1.5, bottom_y));
                }
            }
        }

        private readonly string root, upstream, expectedRemote, expectedHead, expectedBranch, winPath;
        private readonly UndertaleData data;
        private readonly string[] selectedPaths;
        private readonly CancellationTokenSource cancellation = new();
        private readonly DispatcherTimer editTimer = new() { Interval = TimeSpan.FromMilliseconds(220) };
        private readonly TextBlock progress = new() { VerticalAlignment = VerticalAlignment.Center, TextTrimming = TextTrimming.CharacterEllipsis };
        private readonly ListBox resources = new() { MinWidth = 110 };

        private readonly TabControlDark left_tabs, right_tabs;
        private readonly TabItemDark base_tab, mine_tab, incoming_tab, result_tab;
        private readonly TextEditor base_editor, mine_editor, incoming_editor, result_editor;
        private readonly diff_background_renderer left_diff_renderer = new();
        private readonly diff_background_renderer right_diff_renderer = new();
        private readonly conflict_background_renderer conflict_renderer;
        private readonly Dictionary<TextEditor, RainbowTransformer> rainbows = new();
        private readonly IHighlightingDefinition gml_highlighting;

        private readonly Border conflict_bar;
        private readonly TextBlock conflict_label = new() { VerticalAlignment = VerticalAlignment.Center, FontWeight = FontWeights.SemiBold, Margin = new Thickness(0, 0, 8, 0) };
        private readonly Button prev_conflict = ActionButton("\u25c0");
        private readonly Button next_conflict = ActionButton("\u25b6");
        private readonly Button block_mine = ActionButton("Keep Mine");
        private readonly Button block_incoming = ActionButton("Accept Incoming");
        private readonly Button block_both = ActionButton("Keep Both");
        private readonly Button block_resolve = ActionButton("Mark resolved");

        private readonly Button close = ActionButton("Cancel");
        private readonly Button apply = ActionButton("Apply");
        private readonly Button keepMine = ActionButton("Keep Mine");
        private readonly Button acceptIncoming = ActionButton("Accept Incoming");

        private readonly Dictionary<string, CollaborationRoomMerge.Choice> choices = new(StringComparer.Ordinal);
        private readonly Dictionary<string, CollaborationRoomMerge.Conflict> seen = new(StringComparer.Ordinal);
        private readonly Dictionary<string, row_draft> drafts = new(StringComparer.Ordinal);
        private readonly Brush diff_added_bg, diff_removed_bg, diff_added_span, diff_removed_span;

        private BridgeResourceBundleApply.RoomMergeReview roomReview;
        private GmlIncomingReview.Review codeReview;
        private GmlIncomingReview.Item codeItem;
        private Row selected;
        private gml_conflict_diff.line_diff current_diff;
        private string codeCandidate;
        private bool codeExplicit, codeResolved, completed, applying, applied, updating, pendingEdit;
        private bool syncing_scroll, switching_tabs, applying_block_edit;
        private int unresolved;
        private bool unsupported;

        private static Button ActionButton(string content) => new()
        {
            Content = content,
            Padding = new Thickness(9, 3, 9, 3),
            Margin = new Thickness(3, 2, 3, 2)
        };

        private static TextEditor make_editor(bool read_only)
        {
            var settings = Settings.Instance;
            var palette = NativeTheme.current(settings);
            var editor = new TextEditor
            {
                IsReadOnly = read_only,
                WordWrap = false,
                FontFamily = NativeTheme.editor_font(settings),
                FontSize = settings.CodeEditorFontSize > 0 ? settings.CodeEditorFontSize : 14,
                ShowLineNumbers = settings.CodeShowLineNumbers,
                Background = NativeTheme.brush(palette.EditorBackground),
                Foreground = NativeTheme.brush(palette.EditorText),
                LineNumbersForeground = NativeTheme.brush(palette.EditorLineNumbers),
                HorizontalScrollBarVisibility = ScrollBarVisibility.Auto,
                VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
                Padding = new Thickness(4)
            };
            editor.Options.IndentationSize = Math.Clamp(settings.CodeTabSize, 1, 16);
            editor.Options.ConvertTabsToSpaces = settings.CodeTabType != "Tab";
            editor.Options.AllowScrollBelowDocument = settings.CodeOverscroll;
            editor.Options.ShowSpaces = settings.CodeWhitespace;
            editor.Options.ShowTabs = settings.CodeWhitespace;
            editor.Document.UndoStack.SizeLimit = settings.UndoRedoStackLimit < 0
                ? int.MaxValue
                : settings.UndoRedoStackLimit;
            editor.TextArea.SelectionBrush = NativeTheme.brush(palette.EditorSelection);
            editor.TextArea.SelectionForeground = NativeTheme.brush(palette.EditorSelectionText);
            editor.TextArea.TextView.Options.HighlightCurrentLine = settings.code_highlight_line;
            editor.TextArea.TextView.CurrentLineBackground = NativeTheme.brush(
                Color.FromArgb(45, palette.Highlight.R, palette.Highlight.G, palette.Highlight.B));
            Typography.SetStandardLigatures(editor, settings.CodeEditorLigatures);
            StableLineNumberGutter.Apply(editor);
            return editor;
        }

        private TabControlDark make_tab_control(out ControlTemplate template)
        {
            var tabs = new TabControlDark
            {
                BorderThickness = new Thickness(1)
            };
            tabs.SetResourceReference(Control.BackgroundProperty, SystemColors.WindowBrushKey);
            tabs.SetResourceReference(Control.BorderBrushProperty, SystemColors.ActiveBorderBrushKey);
            template = TryFindResource("MewMewEditorTab") as ControlTemplate;
            return tabs;
        }

        private static TabItemDark make_tab(string header, UIElement content, ControlTemplate template)
        {
            var item = new TabItemDark
            {
                Header = header,
                Content = content,
                Padding = new Thickness(10, 5, 10, 5)
            };
            if (template != null)
                item.Template = template;
            return item;
        }

        internal static bool Open(Window owner, string root, string upstream, string expectedRemote,
            UndertaleData data, string[] paths, string expectedHead, string expectedBranch)
        {
            if (Application.Current?.MainWindow is not MainWindow main || !ReferenceEquals(main.Data, data) ||
                !PrivateConfiguration.PrivateMode || main.IsSaving || WinEditorSafety.has_pending_changes(main) ||
                paths == null || paths.Length == 0 || string.IsNullOrWhiteSpace(expectedHead) || string.IsNullOrWhiteSpace(expectedBranch))
                return false;
            win_owner.check_owner(main, root, data);
            var window = new GmlIncomingReviewWindow(owner, root, upstream, expectedRemote, data, paths,
                expectedHead, expectedBranch, main.FilePath);
            window.ShowDialog();
            return window.applied;
        }

        private GmlIncomingReviewWindow(Window owner, string root, string upstream, string expectedRemote,
            UndertaleData data, string[] paths, string expectedHead, string expectedBranch, string winPath)
        {
            Owner = owner;
            this.root = root; this.upstream = upstream; this.expectedRemote = expectedRemote;
            this.data = data; selectedPaths = paths.ToArray();
            this.expectedHead = expectedHead; this.expectedBranch = expectedBranch; this.winPath = winPath;
            Title = "Resolve Changes";
            Width = 1040; Height = 640; MinWidth = 760; MinHeight = 460;
            WindowStartupLocation = WindowStartupLocation.CenterOwner;
            SetResourceReference(BackgroundProperty, SystemColors.ControlBrushKey);
            SetResourceReference(ForegroundProperty, SystemColors.ControlTextBrushKey);

            bool dark = NativeTheme.is_dark(Settings.Instance, editor: true);
            diff_added_bg = freeze_brush(new SolidColorBrush(dark
                ? Color.FromArgb(0x56, 0x22, 0x68, 0x45)
                : Color.FromArgb(0x38, 0x71, 0xD2, 0x86)));
            diff_removed_bg = freeze_brush(new SolidColorBrush(dark
                ? Color.FromArgb(0x56, 0x77, 0x31, 0x38)
                : Color.FromArgb(0x38, 0xE5, 0x78, 0x78)));
            diff_added_span = freeze_brush(new SolidColorBrush(dark
                ? Color.FromArgb(0xA0, 0x28, 0x8F, 0x55)
                : Color.FromArgb(0x80, 0x60, 0xC9, 0x72)));
            diff_removed_span = freeze_brush(new SolidColorBrush(dark
                ? Color.FromArgb(0xA0, 0xB0, 0x42, 0x4C)
                : Color.FromArgb(0x80, 0xDF, 0x6D, 0x6D)));

            gml_highlighting = load_gml_highlighting(data);

            base_editor = make_editor(true);
            mine_editor = make_editor(true);
            incoming_editor = make_editor(true);
            result_editor = make_editor(true);

            conflict_renderer = new conflict_background_renderer(result_editor, dark);
            base_editor.TextArea.TextView.BackgroundRenderers.Add(left_diff_renderer);
            mine_editor.TextArea.TextView.BackgroundRenderers.Add(left_diff_renderer);
            incoming_editor.TextArea.TextView.BackgroundRenderers.Add(right_diff_renderer);
            result_editor.TextArea.TextView.BackgroundRenderers.Add(right_diff_renderer);
            result_editor.TextArea.TextView.BackgroundRenderers.Add(conflict_renderer);

            foreach (var editor in new[] { base_editor, mine_editor, incoming_editor, result_editor })
            {
                var transformer = new RainbowTransformer(editor);
                rainbows[editor] = transformer;
                editor.TextArea.TextView.LineTransformers.Add(transformer);
                editor.TextArea.TextView.ScrollOffsetChanged += (_, _) => sync_scroll_from(editor);
            }

            setup_result_context_menu();

            left_tabs = make_tab_control(out var tab_template);
            base_tab = make_tab("Base", base_editor, tab_template);
            mine_tab = make_tab("Mine", mine_editor, tab_template);
            left_tabs.Items.Add(base_tab);
            left_tabs.Items.Add(mine_tab);
            left_tabs.SelectedItem = mine_tab;

            right_tabs = make_tab_control(out _);
            incoming_tab = make_tab("Incoming", incoming_editor, tab_template);
            result_tab = make_tab("Result", result_editor, tab_template);
            right_tabs.Items.Add(incoming_tab);
            right_tabs.Items.Add(result_tab);
            right_tabs.SelectedItem = incoming_tab;

            left_tabs.SelectionChanged += (_, e) =>
            {
                if (!ReferenceEquals(e.Source, left_tabs) || switching_tabs || updating)
                    return;
                refresh_diff();
            };
            right_tabs.SelectionChanged += (_, e) =>
            {
                if (!ReferenceEquals(e.Source, right_tabs) || switching_tabs || updating)
                    return;
                refresh_diff();
                update_conflict_bar();
            };

            foreach (var button in new[] { close, apply, keepMine, acceptIncoming, prev_conflict, next_conflict,
                block_mine, block_incoming, block_both, block_resolve })
                GitCollaborationWindow.ThemeButton(button);

            keepMine.ToolTip = "Use Mine for this entire resource.";
            acceptIncoming.ToolTip = "Use Incoming for this entire resource.";
            prev_conflict.ToolTip = "Previous conflict";
            next_conflict.ToolTip = "Next conflict";
            block_mine.ToolTip = "Resolve this conflict with Mine.";
            block_incoming.ToolTip = "Resolve this conflict with Incoming.";
            block_both.ToolTip = "Keep Mine followed by Incoming for this conflict.";
            block_resolve.ToolTip = "Mark this conflict as manually resolved or reopen it.";

            GitCollaborationWindow.ThemeListBox(resources);
            resources.ItemTemplate = make_resource_item_template();

            var main = new DockPanel { Margin = new Thickness(8) };
            Content = main;

            var top_bar = new DockPanel { Margin = new Thickness(2, 0, 2, 6) };
            progress.Margin = new Thickness(4, 2, 8, 2);
            top_bar.Children.Add(progress);
            DockPanel.SetDock(top_bar, Dock.Top);
            main.Children.Add(top_bar);

            var conflict_row = new DockPanel();
            var nav_panel = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center };
            nav_panel.Children.Add(conflict_label);
            nav_panel.Children.Add(prev_conflict);
            nav_panel.Children.Add(next_conflict);
            DockPanel.SetDock(nav_panel, Dock.Left);
            conflict_row.Children.Add(nav_panel);
            var block_actions = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right };
            block_actions.Children.Add(block_mine);
            block_actions.Children.Add(block_incoming);
            block_actions.Children.Add(block_both);
            block_actions.Children.Add(block_resolve);
            conflict_row.Children.Add(block_actions);
            conflict_bar = new Border
            {
                Child = conflict_row,
                Padding = new Thickness(8, 3, 4, 3),
                Margin = new Thickness(0, 0, 0, 6),
                BorderThickness = new Thickness(1),
                CornerRadius = new CornerRadius(2),
                Visibility = Visibility.Collapsed
            };
            conflict_bar.SetResourceReference(Border.BackgroundProperty, SystemColors.ControlBrushKey);
            conflict_bar.SetResourceReference(Border.BorderBrushProperty, SystemColors.ActiveBorderBrushKey);
            DockPanel.SetDock(conflict_bar, Dock.Top);
            main.Children.Add(conflict_bar);

            var actions = new DockPanel { Margin = new Thickness(0, 6, 0, 0) };
            var left_actions = new StackPanel { Orientation = Orientation.Horizontal };
            left_actions.Children.Add(keepMine);
            left_actions.Children.Add(acceptIncoming);
            DockPanel.SetDock(left_actions, Dock.Left);
            actions.Children.Add(left_actions);
            var right_actions = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right };
            right_actions.Children.Add(apply);
            right_actions.Children.Add(close);
            actions.Children.Add(right_actions);
            DockPanel.SetDock(actions, Dock.Bottom);
            main.Children.Add(actions);

            var layout = new Grid();
            layout.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(178), MinWidth = 120 });
            layout.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(6) });
            layout.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star), MinWidth = 220 });
            layout.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(6) });
            layout.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star), MinWidth = 220 });
            main.Children.Add(layout);

            var resource_panel = new DockPanel();
            var resource_heading = new TextBlock { Text = "Resources", FontWeight = FontWeights.SemiBold, Margin = new Thickness(2, 2, 2, 4) };
            DockPanel.SetDock(resource_heading, Dock.Top);
            resource_panel.Children.Add(resource_heading);
            resource_panel.Children.Add(resources);
            Grid.SetColumn(resource_panel, 0);
            layout.Children.Add(resource_panel);

            var left_splitter = new GridSplitter { Width = 6, HorizontalAlignment = HorizontalAlignment.Stretch };
            left_splitter.SetResourceReference(BackgroundProperty, SystemColors.ActiveBorderBrushKey);
            Grid.SetColumn(left_splitter, 1);
            layout.Children.Add(left_splitter);

            Grid.SetColumn(left_tabs, 2);
            layout.Children.Add(left_tabs);

            var pane_splitter = new GridSplitter { Width = 6, HorizontalAlignment = HorizontalAlignment.Stretch };
            pane_splitter.SetResourceReference(BackgroundProperty, SystemColors.ActiveBorderBrushKey);
            Grid.SetColumn(pane_splitter, 3);
            layout.Children.Add(pane_splitter);

            Grid.SetColumn(right_tabs, 4);
            layout.Children.Add(right_tabs);

            resources.SelectionChanged += (_, _) =>
            {
                if (updating) return;
                string next = (resources.SelectedItem as Row)?.Path;
                if (selected != null && next == selected.Path)
                    return;
                save_current_draft();
                SavePendingEdit();
                if (next != null)
                    SelectRow(next);
            };

            result_editor.Document.Changed += (_, e) =>
            {
                if (updating || applying_block_edit || selected == null || result_editor.IsReadOnly || applying)
                    return;
                var draft = current_draft();
                if (draft != null && draft.blocks.Count > 0)
                {
                    gml_conflict_diff.apply_document_change(draft.blocks, e.Offset, e.RemovalLength, e.InsertionLength);
                    conflict_renderer.update(draft.blocks, draft.active_block);
                    result_editor.TextArea.TextView.Redraw();
                    update_conflict_bar();
                }
                pendingEdit = true;
                editTimer.Stop();
                editTimer.Start();
                apply.IsEnabled = false;
            };

            result_editor.TextArea.Caret.PositionChanged += (_, _) =>
            {
                if (updating || applying_block_edit) return;
                var draft = current_draft();
                if (draft == null || draft.blocks.Count == 0) return;
                int caret = result_editor.CaretOffset;
                var hit = draft.blocks.FirstOrDefault(b => caret >= b.start_offset && caret <= b.start_offset + b.length);
                if (hit != null && hit.index != draft.active_block)
                {
                    draft.active_block = hit.index;
                    conflict_renderer.update(draft.blocks, draft.active_block);
                    result_editor.TextArea.TextView.Redraw();
                    update_conflict_bar();
                }
            };

            editTimer.Tick += (_, _) =>
            {
                editTimer.Stop();
                SavePendingEdit();
                refresh_diff();
            };

            prev_conflict.Click += (_, _) => step_conflict(-1);
            next_conflict.Click += (_, _) => step_conflict(1);
            block_mine.Click += (_, _) => resolve_active_block(gml_conflict_diff.conflict_resolution.mine);
            block_incoming.Click += (_, _) => resolve_active_block(gml_conflict_diff.conflict_resolution.incoming);
            block_both.Click += (_, _) => resolve_active_block(gml_conflict_diff.conflict_resolution.both);
            block_resolve.Click += (_, _) => toggle_active_block_manual();

            keepMine.Click += (_, _) => Choose(CollaborationRoomMerge.Side.Mine);
            acceptIncoming.Click += (_, _) => Choose(CollaborationRoomMerge.Side.Incoming);
            apply.Click += async (_, _) => await Apply();
            close.Click += (_, _) =>
            {
                if (completed) Close();
                else { cancellation.Cancel(); close.IsEnabled = false; progress.Text = "Cancelling incoming review\u2026"; }
            };
            Closing += (_, e) =>
            {
                if (applying) { e.Cancel = true; return; }
                if (!completed) { e.Cancel = true; cancellation.Cancel(); }
                else editTimer.Stop();
            };
            Loaded += async (_, _) => await Run();
            UpdateActions();
        }

        private static Brush freeze_brush(Brush brush)
        {
            if (brush.CanFreeze)
                brush.Freeze();
            return brush;
        }

        private static IHighlightingDefinition load_gml_highlighting(UndertaleData data)
        {
            var definition = GitCollaborationWindow.make_gml_highlight();
            if (definition != null && data?.GeneralInfo?.Major < 2)
            {
                foreach (var span in definition.MainRuleSet.Spans)
                    if (span.StartExpression.ToString() is "\"" or "'")
                        span.RuleSet?.Spans.Clear();
            }
            return definition;
        }

        private DataTemplate make_resource_item_template()
        {
            var template = new DataTemplate(typeof(Row));
            var panel = new FrameworkElementFactory(typeof(DockPanel));
            panel.SetValue(FrameworkElement.MarginProperty, new Thickness(2, 1, 2, 1));
            panel.SetBinding(FrameworkElement.ToolTipProperty, new System.Windows.Data.Binding(nameof(Row.Path)));
            var text = new FrameworkElementFactory(typeof(TextBlock));
            text.SetBinding(TextBlock.TextProperty, new System.Windows.Data.Binding(nameof(Row.DisplayName)));
            text.SetValue(TextBlock.TextTrimmingProperty, TextTrimming.CharacterEllipsis);
            panel.AppendChild(text);
            template.VisualTree = panel;
            return template;
        }

        private void setup_result_context_menu()
        {
            var menu = new ContextMenuDark();
            MenuItemDark add_action(string label, Action action)
            {
                var item = new MenuItemDark { Header = label };
                item.Click += (_, _) => action();
                menu.Items.Add(item);
                return item;
            }
            var ctx_mine = add_action("Keep Mine", () => resolve_active_block(gml_conflict_diff.conflict_resolution.mine));
            var ctx_incoming = add_action("Accept Incoming", () => resolve_active_block(gml_conflict_diff.conflict_resolution.incoming));
            var ctx_both = add_action("Keep Both", () => resolve_active_block(gml_conflict_diff.conflict_resolution.both));
            var ctx_toggle = add_action("Mark resolved", toggle_active_block_manual);
            var sep = new Separator();
            menu.Items.Add(sep);
            add_action("Undo", () => result_editor.Undo());
            add_action("Redo", () => result_editor.Redo());
            menu.Items.Add(new Separator());
            add_action("Cut", () => result_editor.Cut());
            add_action("Copy", () => result_editor.Copy());
            add_action("Paste", () => result_editor.Paste());
            add_action("Select All", () => result_editor.SelectAll());
            menu.Opened += (_, _) =>
            {
                var draft = current_draft();
                bool has_block = draft != null && draft.blocks.Count > 0 && !applying && !unsupported;
                var vis = has_block ? Visibility.Visible : Visibility.Collapsed;
                ctx_mine.Visibility = vis;
                ctx_incoming.Visibility = vis;
                ctx_both.Visibility = vis;
                ctx_toggle.Visibility = vis;
                sep.Visibility = vis;
                if (has_block)
                {
                    var block = draft.blocks[Math.Clamp(draft.active_block, 0, draft.blocks.Count - 1)];
                    ctx_toggle.Header = block.is_resolved ? "Reopen conflict" : "Mark resolved";
                }
            };
            result_editor.ContextMenu = menu;
        }

        private row_draft current_draft() =>
            selected != null && drafts.TryGetValue(selected.Path, out var draft) ? draft : null;

        private void save_current_draft()
        {
            if (selected == null)
                return;
            var draft = get_or_create_draft(selected);
            draft.text = result_editor.Document.Text;
            draft.base_v = base_editor.VerticalOffset;
            draft.base_h = base_editor.HorizontalOffset;
            draft.mine_v = mine_editor.VerticalOffset;
            draft.mine_h = mine_editor.HorizontalOffset;
            draft.incoming_v = incoming_editor.VerticalOffset;
            draft.incoming_h = incoming_editor.HorizontalOffset;
            draft.result_v = result_editor.VerticalOffset;
            draft.result_h = result_editor.HorizontalOffset;
        }

        private row_draft get_or_create_draft(Row row)
        {
            if (drafts.TryGetValue(row.Path, out var existing))
                return existing;
            var draft = new row_draft();
            if (row.Gml && gml_conflict_diff.has_raw_markers(row.Result))
            {
                var parsed = gml_conflict_diff.parse_conflicts(row.Result);
                draft.text = parsed.text;
                draft.eol = parsed.eol;
                draft.blocks = parsed.blocks;
                draft.active_block = 0;
            }
            else
            {
                draft.text = row.Result ?? string.Empty;
                draft.eol = gml_conflict_diff.detect_eol(draft.text);
            }
            drafts[row.Path] = draft;
            return draft;
        }

        private int count_unresolved_blocks()
        {
            if (codeItem != null)
            {
                var draft = drafts.TryGetValue(codeItem.Path, out var existing) ? existing : null;
                if (draft != null && draft.blocks.Count > 0)
                    return draft.blocks.Count(b => !b.is_resolved);
                return codeResolved ? 0 : 1;
            }
            return unresolved;
        }

        private void step_conflict(int delta)
        {
            var draft = current_draft();
            if (draft == null || draft.blocks.Count == 0)
                return;
            int next = (draft.active_block + delta + draft.blocks.Count) % draft.blocks.Count;
            draft.active_block = next;
            switching_tabs = true;
            try { right_tabs.SelectedItem = result_tab; }
            finally { switching_tabs = false; }
            scroll_to_active_block(draft);
            conflict_renderer.update(draft.blocks, draft.active_block);
            result_editor.TextArea.TextView.Redraw();
            update_conflict_bar();
            refresh_diff();
        }

        private void scroll_to_active_block(row_draft draft)
        {
            if (draft.blocks.Count == 0 || result_editor.Document == null)
                return;
            var block = draft.blocks[Math.Clamp(draft.active_block, 0, draft.blocks.Count - 1)];
            int off = Math.Clamp(block.start_offset, 0, result_editor.Document.TextLength);
            int line = result_editor.Document.GetLineByOffset(off).LineNumber;
            result_editor.ScrollToLine(line);
        }

        private void resolve_active_block(gml_conflict_diff.conflict_resolution target)
        {
            var draft = current_draft();
            if (draft == null || draft.blocks.Count == 0 || selected == null || applying || unsupported)
                return;
            var block = draft.blocks[Math.Clamp(draft.active_block, 0, draft.blocks.Count - 1)];
            string[] new_lines = gml_conflict_diff.lines_for_resolution(block, target);
            string doc_text = result_editor.Document.Text;
            gml_conflict_diff.compute_replacement(doc_text, block, new_lines, draft.eol,
                out int start, out int length, out string replacement);

            switching_tabs = true;
            try { right_tabs.SelectedItem = result_tab; }
            finally { switching_tabs = false; }

            applying_block_edit = true;
            try
            {
                result_editor.Document.Replace(start, length, replacement);
                int delta = replacement.Length - length;
                foreach (var other in draft.blocks)
                {
                    if (ReferenceEquals(other, block))
                        continue;
                    if (other.start_offset >= start + length)
                        other.start_offset += delta;
                }
                block.start_offset = start;
                block.length = replacement.Length;
                block.state = target;
                block.edited = false;
                draft.text = result_editor.Document.Text;
            }
            finally
            {
                applying_block_edit = false;
            }

            if (codeItem != null)
            {
                codeCandidate = draft.text;
                codeExplicit = true;
                codeResolved = draft.blocks.All(b => b.is_resolved);
                unresolved = draft.blocks.Count(b => !b.is_resolved);
            }
            else if (roomReview != null && selected.Conflict != null && selected.Gml)
            {
                if (draft.blocks.All(b => b.is_resolved) && GmlMerge.IsValidCandidate(draft.text))
                    SetChoiceNoReload(selected.Path, new CollaborationRoomMerge.Choice(CollaborationRoomMerge.Side.Manual, draft.text));
                else
                    choices.Remove(selected.Path);
                recount_rooms();
            }

            int next_unresolved = draft.blocks.FindIndex(b => !b.is_resolved);
            if (next_unresolved >= 0)
            {
                draft.active_block = next_unresolved;
                scroll_to_active_block(draft);
            }

            pendingEdit = false;
            editTimer.Stop();
            conflict_renderer.update(draft.blocks, draft.active_block);
            result_editor.TextArea.TextView.Redraw();
            refresh_diff();
            update_conflict_bar();
            UpdateActions();
        }

        private void toggle_active_block_manual()
        {
            var draft = current_draft();
            if (draft == null || draft.blocks.Count == 0 || selected == null || applying || unsupported)
                return;
            var block = draft.blocks[Math.Clamp(draft.active_block, 0, draft.blocks.Count - 1)];
            block.state = block.is_resolved
                ? gml_conflict_diff.conflict_resolution.unresolved
                : gml_conflict_diff.conflict_resolution.manual;
            draft.text = result_editor.Document.Text;

            if (codeItem != null)
            {
                codeCandidate = draft.text;
                codeExplicit = true;
                codeResolved = draft.blocks.All(b => b.is_resolved);
                unresolved = draft.blocks.Count(b => !b.is_resolved);
            }
            else if (roomReview != null && selected.Conflict != null && selected.Gml)
            {
                if (draft.blocks.All(b => b.is_resolved) && GmlMerge.IsValidCandidate(draft.text))
                    SetChoiceNoReload(selected.Path, new CollaborationRoomMerge.Choice(CollaborationRoomMerge.Side.Manual, draft.text));
                else
                    choices.Remove(selected.Path);
                recount_rooms();
            }

            conflict_renderer.update(draft.blocks, draft.active_block);
            result_editor.TextArea.TextView.Redraw();
            update_conflict_bar();
            UpdateActions();
        }

        private void update_conflict_bar()
        {
            var draft = current_draft();
            if (draft == null || draft.blocks.Count == 0 || unsupported || !completed)
            {
                conflict_bar.Visibility = Visibility.Collapsed;
                return;
            }
            conflict_bar.Visibility = Visibility.Visible;
            int idx = Math.Clamp(draft.active_block, 0, draft.blocks.Count - 1);
            var block = draft.blocks[idx];
            int remaining = draft.blocks.Count(b => !b.is_resolved);
            string status = block.state switch
            {
                gml_conflict_diff.conflict_resolution.unresolved => block.edited ? "edited (unresolved)" : "unresolved",
                gml_conflict_diff.conflict_resolution.mine => "kept Mine",
                gml_conflict_diff.conflict_resolution.incoming => "accepted Incoming",
                gml_conflict_diff.conflict_resolution.both => "kept Both",
                _ => "resolved (manual)"
            };
            conflict_label.Text = $"Conflict {idx + 1} / {draft.blocks.Count} - {status}" +
                (remaining > 0 ? $" ({remaining} left)" : " (all resolved)");
            bool multi = draft.blocks.Count > 1;
            prev_conflict.IsEnabled = multi && !applying;
            next_conflict.IsEnabled = multi && !applying;
            block_mine.IsEnabled = block_incoming.IsEnabled = block_both.IsEnabled = block_resolve.IsEnabled = !applying;
            block_resolve.Content = block.is_resolved ? "Reopen" : "Mark resolved";
        }

        private TextEditor active_left_editor() =>
            ReferenceEquals(left_tabs.SelectedItem, base_tab) ? base_editor : mine_editor;

        private TextEditor active_right_editor() =>
            ReferenceEquals(right_tabs.SelectedItem, result_tab) ? result_editor : incoming_editor;

        private void refresh_diff()
        {
            var left = active_left_editor();
            var right = active_right_editor();
            if (left?.Document == null || right?.Document == null)
                return;
            current_diff = gml_conflict_diff.diff_lines(left.Document.Text, right.Document.Text);
            left_diff_renderer.update(current_diff.removed_lines, current_diff.left_intraline, diff_removed_bg, diff_removed_span);
            right_diff_renderer.update(current_diff.added_lines, current_diff.right_intraline, diff_added_bg, diff_added_span);
            left.TextArea.TextView.Redraw();
            right.TextArea.TextView.Redraw();
        }

        private void sync_scroll_from(TextEditor source)
        {
            if (syncing_scroll || updating || switching_tabs || current_diff == null)
                return;
            var left = active_left_editor();
            var right = active_right_editor();
            bool from_left = ReferenceEquals(source, left);
            bool from_right = ReferenceEquals(source, right);
            if (!from_left && !from_right)
                return;
            var target = from_left ? right : left;
            if (target == null || !target.IsLoaded || !source.IsLoaded)
                return;

            double src_line_h = source.TextArea.TextView.DefaultLineHeight;
            double dst_line_h = target.TextArea.TextView.DefaultLineHeight;
            if (src_line_h <= 0 || dst_line_h <= 0)
                return;

            syncing_scroll = true;
            try
            {
                double src_line = (source.VerticalOffset / src_line_h) + 1.0;
                double dst_line = gml_conflict_diff.map_line(current_diff.anchors, src_line, from_left);
                double max_v = Math.Max(0, target.TextArea.TextView.DocumentHeight - target.TextArea.TextView.ActualHeight);
                double dst_v = Math.Clamp((dst_line - 1.0) * dst_line_h, 0, max_v);
                target.ScrollToVerticalOffset(dst_v);
                target.ScrollToHorizontalOffset(source.HorizontalOffset);
            }
            finally
            {
                syncing_scroll = false;
            }
        }

        private static string SnapshotText(CollaborationRoomInstances.Snapshot snapshot) => snapshot == null ? "" :
            JsonSerializer.Serialize(snapshot.State, new JsonSerializerOptions { WriteIndented = true }) +
            "\n\n" + string.Join("\n\n", snapshot.Sources.Select(pair => pair.Key + "\n" + pair.Value));

        private static string Value(JsonNode value, bool code = false) => value == null ? "null" :
            code ? value.GetValue<string>() : value.ToJsonString(new JsonSerializerOptions { WriteIndented = true });

        private void recount_rooms()
        {
            if (roomReview == null)
                return;
            unresolved = 0;
            unsupported = false;
            foreach (var item in roomReview.Items)
            {
                string path = "rooms/" + item.Base.Name;
                var relevant = choices.Where(pair => pair.Key.StartsWith(path + "/", StringComparison.Ordinal))
                    .ToDictionary(pair => pair.Key, pair => pair.Value, StringComparer.Ordinal);
                var preview = CollaborationRoomMerge.Preview(item.Base, item.Mine.Snapshot, item.Incoming,
                    relevant, item.Mine.UnverifiedSources, allowUnusedChoices: true);
                unresolved += preview.Conflicts.Count;
                unsupported |= preview.Unsupported.Count != 0;
            }
        }

        private void SetChoiceNoReload(string path, CollaborationRoomMerge.Choice choice)
        {
            choices[path] = choice;
        }

        private void RefreshRooms(string selection)
        {
            var rows = new List<Row>();
            unresolved = 0; unsupported = false;
            foreach (var item in roomReview.Items)
            {
                string path = "rooms/" + item.Base.Name;
                var relevant = choices.Where(pair => pair.Key.StartsWith(path + "/", StringComparison.Ordinal))
                    .ToDictionary(pair => pair.Key, pair => pair.Value, StringComparer.Ordinal);
                var preview = CollaborationRoomMerge.Preview(item.Base, item.Mine.Snapshot, item.Incoming,
                    relevant, item.Mine.UnverifiedSources, allowUnusedChoices: true);
                unresolved += preview.Conflicts.Count;
                unsupported |= preview.Unsupported.Count != 0;
                foreach (var conflict in preview.Conflicts) seen[conflict.Path] = conflict;
                rows.Add(new Row(path, SnapshotText(item.Base), SnapshotText(item.Mine.Snapshot),
                    SnapshotText(item.Incoming), SnapshotText(preview.Merged)));
                foreach (var pair in seen.Where(p => p.Key.StartsWith(path + "/", StringComparison.Ordinal)).OrderBy(p => p.Key, StringComparer.Ordinal))
                {
                    var c = pair.Value;
                    string b = Value(c.Base, c.CanEditGml), m = Value(c.Mine, c.CanEditGml), i = Value(c.Incoming, c.CanEditGml);
                    string candidate = c.GmlPreview ?? m;
                    if (choices.TryGetValue(c.Path, out var choice))
                        candidate = choice.Side switch
                        {
                            CollaborationRoomMerge.Side.Mine => m,
                            CollaborationRoomMerge.Side.Incoming => i,
                            _ => c.CanEditGml ? choice.Source : JsonSerializer.Serialize(choice.Order)
                        };
                    rows.Add(new Row(c.Path, b, m, i, candidate, c.CanEditGml, c.CanEditOrder, c));
                }
            }
            SetRows(rows, selection);
        }

        private void SetRows(IEnumerable<Row> rows, string selection)
        {
            updating = true;
            try
            {
                resources.ItemsSource = rows.ToArray();
                resources.SelectedItem = resources.Items.Cast<Row>().FirstOrDefault(row => row.Path == selection)
                    ?? resources.Items.Cast<Row>().FirstOrDefault(row => row.Conflict != null)
                    ?? resources.Items.Cast<Row>().FirstOrDefault();
                ShowRow(resources.SelectedItem as Row);
            }
            finally { updating = false; }
            UpdateActions();
        }

        private void SelectRow(string path)
        {
            updating = true;
            try
            {
                resources.SelectedItem = resources.Items.Cast<Row>().FirstOrDefault(row => row.Path == path);
                ShowRow(resources.SelectedItem as Row);
            }
            finally { updating = false; }
            UpdateActions();
        }

        private void ShowRow(Row row)
        {
            selected = row;
            pendingEdit = false;
            editTimer.Stop();
            bool is_gml = row?.Gml == true;
            var highlighting = is_gml ? gml_highlighting : null;
            foreach (var editor in new[] { base_editor, mine_editor, incoming_editor, result_editor })
            {
                editor.SyntaxHighlighting = highlighting;
                if (rainbows.TryGetValue(editor, out var transformer))
                {
                    var transformers = editor.TextArea.TextView.LineTransformers;
                    if (is_gml && !transformers.Contains(transformer))
                    {
                        transformers.Add(transformer);
                        transformer.refresh();
                    }
                    else if (!is_gml && transformers.Contains(transformer))
                        transformers.Remove(transformer);
                }
            }

            base_editor.Document.Text = row?.Base ?? "";
            mine_editor.Document.Text = row?.Mine ?? "";
            incoming_editor.Document.Text = row?.Incoming ?? "";

            var draft = row == null ? null : get_or_create_draft(row);
            applying_block_edit = true;
            try
            {
                result_editor.Document.Text = draft?.text ?? "";
                result_editor.Document.UndoStack.ClearAll();
            }
            finally
            {
                applying_block_edit = false;
            }
            result_editor.IsReadOnly = row == null || !(row.Gml || row.Order) || unsupported;

            if (draft != null)
            {
                syncing_scroll = true;
                try
                {
                    base_editor.ScrollToVerticalOffset(draft.base_v);
                    base_editor.ScrollToHorizontalOffset(draft.base_h);
                    mine_editor.ScrollToVerticalOffset(draft.mine_v);
                    mine_editor.ScrollToHorizontalOffset(draft.mine_h);
                    incoming_editor.ScrollToVerticalOffset(draft.incoming_v);
                    incoming_editor.ScrollToHorizontalOffset(draft.incoming_h);
                    result_editor.ScrollToVerticalOffset(draft.result_v);
                    result_editor.ScrollToHorizontalOffset(draft.result_h);
                }
                finally
                {
                    syncing_scroll = false;
                }
                conflict_renderer.update(draft.blocks, draft.active_block);
            }
            else
                conflict_renderer.update(null, -1);

            refresh_diff();
            update_conflict_bar();
        }

        private void UpdateActions()
        {
            int remaining = count_unresolved_blocks();
            if (completed && !applying)
                progress.Text = unsupported ? "Resolve all conflicts before applying." : remaining == 0 ? "No conflicts." : "Unresolved conflicts: " + remaining;
            bool canChoose = completed && !applying && !unsupported && selected != null &&
                (selected.Conflict != null || codeItem != null);
            keepMine.IsEnabled = acceptIncoming.IsEnabled = canChoose;
            bool candidate_valid = codeItem == null || GmlMerge.IsValidCandidate(codeCandidate);
            apply.IsEnabled = completed && !applying && !unsupported && !pendingEdit && remaining == 0 && candidate_valid &&
                (roomReview != null || (codeItem != null && codeResolved));
        }

        private void Choose(CollaborationRoomMerge.Side side)
        {
            if (selected == null || applying || unsupported) return;
            pendingEdit = false; editTimer.Stop();
            if (roomReview != null && selected.Conflict != null)
            {
                drafts.Remove(selected.Path);
                SetChoice(selected.Path, new CollaborationRoomMerge.Choice(side));
            }
            else if (codeItem != null)
            {
                codeCandidate = side == CollaborationRoomMerge.Side.Mine ? selected.Mine : selected.Incoming;
                codeExplicit = true;
                codeResolved = true;
                unresolved = 0;
                var draft = get_or_create_draft(selected);
                draft.text = codeCandidate;
                draft.blocks.Clear();
                applying_block_edit = true;
                try
                {
                    result_editor.Document.Replace(0, result_editor.Document.TextLength, codeCandidate);
                }
                finally
                {
                    applying_block_edit = false;
                }
                conflict_renderer.update(draft.blocks, -1);
                result_editor.TextArea.TextView.Redraw();
                switching_tabs = true;
                try { right_tabs.SelectedItem = result_tab; }
                finally { switching_tabs = false; }
                refresh_diff();
                update_conflict_bar();
                UpdateActions();
            }
        }

        private bool SetChoice(string path, CollaborationRoomMerge.Choice choice)
        {
            int oldUnresolved = unresolved;
            bool oldUnsupported = unsupported;
            bool had = choices.TryGetValue(path, out var old);
            choices[path] = choice;
            try { RefreshRooms(path); return true; }
            catch (Exception ex)
            {
                if (had) choices[path] = old; else choices.Remove(path);
                unresolved = oldUnresolved; unsupported = oldUnsupported;
                progress.Text = "Incoming comparison refused: " + ex.Message; apply.IsEnabled = false; return false;
            }
        }

        private void SavePendingEdit()
        {
            editTimer.Stop();
            if (!pendingEdit || selected == null || applying) return;
            string candidate = result_editor.Document.Text;
            var draft = get_or_create_draft(selected);
            draft.text = candidate;
            if (selected.Gml && !GmlMerge.IsValidCandidate(candidate))
            {
                progress.Text = "Resolve all conflicts before applying.";
                apply.IsEnabled = false;
                return;
            }
            if (roomReview != null)
            {
                if (selected.Gml && draft.blocks.Any(b => !b.is_resolved))
                {
                    choices.Remove(selected.Path);
                    recount_rooms();
                    pendingEdit = false;
                    UpdateActions();
                    return;
                }
                ulong[] order = null;
                if (selected.Order)
                {
                    try { order = JsonSerializer.Deserialize<ulong[]>(candidate); }
                    catch (JsonException) { progress.Text = "Resolve all conflicts before applying."; apply.IsEnabled = false; return; }
                    if (order == null) { progress.Text = "Resolve all conflicts before applying."; apply.IsEnabled = false; return; }
                }
                choices[selected.Path] = new CollaborationRoomMerge.Choice(CollaborationRoomMerge.Side.Manual,
                    selected.Gml ? candidate : null, order);
                recount_rooms();
            }
            else if (codeItem != null)
            {
                codeCandidate = candidate;
                codeExplicit = true;
                bool blocks_done = draft.blocks.Count == 0 || draft.blocks.All(b => b.is_resolved);
                codeResolved = blocks_done;
                unresolved = draft.blocks.Count(b => !b.is_resolved);
            }
            pendingEdit = false;
            UpdateActions();
        }

        private async Task Run()
        {
            var main = Application.Current?.MainWindow as MainWindow;
            bool locked = false;
            try
            {
                if (main == null || !ReferenceEquals(main.Data, data) || main.FilePath != winPath || main.IsSaving ||
                    WinEditorSafety.has_pending_changes(main))
                    throw new InvalidOperationException("Open a data file before applying Collaboration changes.");
                win_owner.check_owner(main, root, data);
                main.IsSaving = true;
                locked = true;
                if (selectedPaths.All(ProjectState.IsRoomResourcePath))
                {
                    roomReview = await Task.Run(() => BridgeResourceBundleApply.ReviewRooms(root, upstream,
                        expectedRemote, data, selectedPaths, cancellation.Token, expectedHead, expectedBranch));
                    cancellation.Token.ThrowIfCancellationRequested();
                    if (!ReferenceEquals(main.Data, data) || main.FilePath != winPath)
                        throw new InvalidOperationException("Git references, Bridge identity, or the loaded WIN changed during review. Retry.");
                    completed = true; RefreshRooms(null);
                }
                else
                {
                    var reporter = new Progress<string>(message => { if (!completed) progress.Text = message; });
                    codeReview = await Task.Run(() => GmlIncomingReview.Analyze(root, data, cancellation.Token, reporter,
                        selectedPaths, expectedHead, expectedRemote, expectedBranch));
                    cancellation.Token.ThrowIfCancellationRequested();
                    if (!ReferenceEquals(main.Data, data) || main.FilePath != winPath ||
                        codeReview.Upstream != upstream || codeReview.UpstreamCommit != expectedRemote || codeReview.Items.Count != 1)
                        throw new InvalidOperationException("Incoming changed during validation. Review the updated Repository changes before applying.");
                    codeItem = codeReview.Items[0];
                    completed = true;
                    unsupported = codeItem.State == "Unsupported";
                    var merged = unsupported ? null : GmlMerge.Preview(codeItem.BaseSource, codeItem.CurrentSource, codeItem.IncomingSource);
                    codeResolved = merged?.Clean == true && (codeItem.SourceVerified ||
                        codeItem.CurrentSource == codeItem.BaseSource || codeItem.CurrentSource == codeItem.IncomingSource);
                    codeCandidate = codeResolved ? merged.MergedSource : merged?.ConflictPreview ?? codeItem.CurrentSource;
                    unresolved = codeResolved ? 0 : 1;
                    drafts.Clear();
                    SetRows(new[] { new Row(codeItem.Path, codeItem.BaseSource, codeItem.CurrentSource, codeItem.IncomingSource,
                        codeCandidate, !unsupported) }, codeItem.Path);
                    var draft = get_or_create_draft(selected);
                    if (draft.blocks.Count > 0)
                    {
                        codeCandidate = draft.text;
                        unresolved = draft.blocks.Count(b => !b.is_resolved);
                    }
                    UpdateActions();
                    if (unsupported) progress.Text = "Incoming comparison refused: " + codeItem.Reason;
                }
            }
            catch (OperationCanceledException) { completed = true; Close(); }
            catch (Exception ex)
            {
                completed = true; unsupported = true; UpdateActions();
                progress.Text = "Incoming comparison refused: " + ex.Message;
            }
            finally
            {
                if (locked)
                    main.IsSaving = false;
                cancellation.Dispose();
                close.IsEnabled = true;
            }
        }

        private async Task Apply()
        {
            SavePendingEdit();
            if (!apply.IsEnabled) return;
            if (Application.Current?.MainWindow is not MainWindow main || !ReferenceEquals(main.Data, data) ||
                main.FilePath != winPath || main.IsSaving)
            { progress.Text = "Open a data file before applying Collaboration changes."; return; }
            if (WinEditorSafety.has_pending_changes(main))
            { progress.Text = "Compile or discard the current code edit before applying Collaboration GML."; return; }
            if (MessageBoxExtensions.ShowMewMewDialog(this, "Apply the resolved changes to the open data file?", "Resolve Changes",
                MessageBoxButton.OKCancel, MessageBoxImage.Question, okText: "Apply") != MessageBoxResult.OK) return;
            if (!ReferenceEquals(main.Data, data) || main.FilePath != winPath || main.IsSaving || WinEditorSafety.has_pending_changes(main))
            { progress.Text = "Git references, Bridge identity, or the loaded WIN changed during review. Retry."; return; }
            applying = true; close.IsEnabled = resources.IsEnabled = false; result_editor.IsReadOnly = true; UpdateActions();
            progress.Text = "Applying...";
            try
            {
                if (roomReview != null) await BridgeResourceBundleApply.apply_rooms_async(main, roomReview, choices);
                else await GmlWorkspaceApply.ApplyMergedAsync(main, codeReview, codeItem, codeCandidate, codeExplicit);
                applied = true;
            }
            catch (Exception ex)
            {
                MessageBoxExtensions.ShowMewMewDialog(this, ex.Message, "Apply failed");
                progress.Text = "Apply failed: " + ex.Message;
            }
            finally
            {
                applying = false; close.IsEnabled = resources.IsEnabled = true;
                result_editor.IsReadOnly = selected == null || !(selected.Gml || selected.Order) || unsupported;
                if (!applied)
                {
                    string message = progress.Text; UpdateActions(); progress.Text = message;
                }
            }
            if (applied) Close();
        }
    }
}
