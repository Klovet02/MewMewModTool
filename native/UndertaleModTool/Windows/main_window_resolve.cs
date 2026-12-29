using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Documents;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Threading;
using ICSharpCode.AvalonEdit;
using ICSharpCode.AvalonEdit.Document;
using ICSharpCode.AvalonEdit.Editing;
using ICSharpCode.AvalonEdit.Folding;
using ICSharpCode.AvalonEdit.Highlighting;
using ICSharpCode.AvalonEdit.Rendering;
using UndertaleModLib;
using UndertaleModLib.Compiler;
using UndertaleModLib.Models;
using UndertaleModTool.Collaboration;

namespace UndertaleModTool;

public partial class MainWindow
{
    private sealed class diff_overlay_renderer : IBackgroundRenderer
    {
        private HashSet<int> added_lines = new();
        private HashSet<int> removed_lines = new();
        private Dictionary<int, List<(int Start, int Length)>> intraline = new();
        private Brush added_brush;
        private Brush removed_brush;
        private Brush span_brush;
        private int active_start = -1;
        private int active_end = -1;
        private Pen active_pen;
        private Brush active_bar;

        public KnownLayer Layer => KnownLayer.Background;

        internal void update(HashSet<int> added_lines, HashSet<int> removed_lines,
            Dictionary<int, List<(int Start, int Length)>> intraline,
            Brush added_brush, Brush removed_brush, Brush span_brush,
            int active_start = -1, int active_end = -1, Pen active_pen = null, Brush active_bar = null)
        {
            this.added_lines = added_lines ?? new();
            this.removed_lines = removed_lines ?? new();
            this.intraline = intraline ?? new();
            this.added_brush = added_brush;
            this.removed_brush = removed_brush;
            this.span_brush = span_brush;
            this.active_start = active_start;
            this.active_end = active_end;
            this.active_pen = active_pen;
            this.active_bar = active_bar;
        }

        internal void set_active_range(int start, int end)
        {
            active_start = start;
            active_end = end;
        }

        internal void set_theme_brushes(Brush added_brush, Brush removed_brush, Brush span_brush,
            Pen active_pen, Brush active_bar)
        {
            this.added_brush = added_brush;
            this.removed_brush = removed_brush;
            this.span_brush = span_brush;
            this.active_pen = active_pen;
            this.active_bar = active_bar;
        }

        internal void clear()
        {
            added_lines = new();
            removed_lines = new();
            intraline = new();
            active_start = -1;
            active_end = -1;
        }

        public void Draw(TextView text_view, DrawingContext context)
        {
            if (added_lines.Count == 0 && removed_lines.Count == 0 && intraline.Count == 0 && active_start <= 0)
                return;
            text_view.EnsureVisualLines();
            double width = Math.Max(text_view.ActualWidth, text_view.ScrollOffset.X + text_view.ActualWidth);
            double? first_y = null;
            double? last_y = null;
            foreach (var visual_line in text_view.VisualLines)
            {
                int line_number = visual_line.FirstDocumentLine.LineNumber;
                double y = visual_line.VisualTop - text_view.ScrollOffset.Y;
                if (removed_brush != null && removed_lines.Contains(line_number))
                    context.DrawRectangle(removed_brush, null, new Rect(0, y, width, visual_line.Height));
                else if (added_brush != null && added_lines.Contains(line_number))
                    context.DrawRectangle(added_brush, null, new Rect(0, y, width, visual_line.Height));
                if (active_start > 0 && line_number >= active_start && line_number <= active_end)
                {
                    if (!first_y.HasValue)
                        first_y = y;
                    last_y = y + visual_line.Height;
                    if (active_bar != null)
                        context.DrawRectangle(active_bar, null, new Rect(0, y, 3, visual_line.Height));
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
            if (active_pen != null && first_y.HasValue && last_y.HasValue)
            {
                double top_y = Math.Round(first_y.Value) + 0.5;
                double bot_y = Math.Round(last_y.Value) - 0.5;
                context.DrawLine(active_pen, new Point(0, top_y), new Point(width, top_y));
                context.DrawLine(active_pen, new Point(0, bot_y), new Point(width, bot_y));
            }
        }
    }

    private sealed class incoming_line_margin : AbstractMargin
    {
        private readonly TextEditor editor;
        private Brush number_fg;
        private Brush removed_fg;
        private Brush removed_bar;
        private Brush added_bar;
        private Typeface typeface;
        private double font_size;
        private List<int> labels = new();
        private HashSet<int> added_lines = new();
        private HashSet<int> removed_lines = new();

        internal incoming_line_margin(TextEditor editor, bool dark)
        {
            this.editor = editor;
            refresh_theme(dark);
        }

        internal void refresh_theme(bool dark)
        {
            var palette = NativeTheme.current(Settings.Instance);
            number_fg = freeze_media(new SolidColorBrush(palette.EditorLineNumbers));
            var red = NativeTheme.diff_marker(dark, false);
            var green = NativeTheme.diff_marker(dark, true);
            removed_fg = freeze_media(new SolidColorBrush(red));
            removed_bar = freeze_media(new SolidColorBrush(red));
            added_bar = freeze_media(new SolidColorBrush(green));
            typeface = new Typeface(editor.FontFamily, FontStyles.Normal, FontWeights.Normal, FontStretches.Normal);
            font_size = Math.Max(10, editor.FontSize);
            InvalidateMeasure();
            InvalidateVisual();
        }

        internal void update(List<int> labels, HashSet<int> added_lines, HashSet<int> removed_lines)
        {
            this.labels = labels ?? new();
            this.added_lines = added_lines ?? new();
            this.removed_lines = removed_lines ?? new();
            InvalidateMeasure();
            InvalidateVisual();
        }

        protected override void OnTextViewChanged(TextView oldTextView, TextView newTextView)
        {
            if (oldTextView != null)
                oldTextView.VisualLinesChanged -= on_lines_changed;
            base.OnTextViewChanged(oldTextView, newTextView);
            if (newTextView != null)
                newTextView.VisualLinesChanged += on_lines_changed;
            InvalidateVisual();
        }

        private void on_lines_changed(object sender, EventArgs e) => InvalidateVisual();

        protected override Size MeasureOverride(Size availableSize)
        {
            int max_num = Math.Max(99, labels.Count);
            double dpi = VisualTreeHelper.GetDpi(this).PixelsPerDip;
            var ft = new FormattedText(max_num.ToString(CultureInfo.InvariantCulture), CultureInfo.InvariantCulture,
                FlowDirection.LeftToRight, typeface, font_size, number_fg, dpi);
            return new Size(Math.Ceiling(ft.Width) + 14, 0);
        }

        protected override void OnRender(DrawingContext context)
        {
            if (TextView == null || editor.Document == null)
                return;
            TextView.EnsureVisualLines();
            double dpi = VisualTreeHelper.GetDpi(this).PixelsPerDip;
            double scroll_y = TextView.ScrollOffset.Y;
            double right = ActualWidth - 6;
            foreach (var vl in TextView.VisualLines)
            {
                int ln = vl.FirstDocumentLine.LineNumber;
                double y = vl.VisualTop - scroll_y;
                double h = vl.Height;
                bool is_rem = removed_lines.Contains(ln);
                bool is_add = !is_rem && added_lines.Contains(ln);
                if (is_rem)
                    context.DrawRectangle(removed_bar, null, new Rect(0, y, 3, h));
                else if (is_add)
                    context.DrawRectangle(added_bar, null, new Rect(0, y, 3, h));
                int label_num;
                if (ln >= 1 && ln <= labels.Count)
                    label_num = labels[ln - 1];
                else
                {
                    int last_real = 0;
                    for (int k = labels.Count - 1; k >= 0; k--)
                        if (labels[k] > 0) { last_real = labels[k]; break; }
                    label_num = last_real + Math.Max(0, ln - labels.Count);
                }
                string text = is_rem ? "-" : (label_num <= 0 ? "" : label_num.ToString(CultureInfo.InvariantCulture));
                var ft = new FormattedText(text, CultureInfo.InvariantCulture, FlowDirection.LeftToRight,
                    typeface, font_size, is_rem ? removed_fg : number_fg, dpi);
                context.DrawText(ft, new Point(Math.Max(4, right - ft.Width), y + Math.Max(0, (h - ft.Height) / 2)));
            }
        }
    }

    private sealed class incoming_view_model
    {
        internal string text = "";
        internal List<int> line_labels = new();
        internal HashSet<int> added_lines = new();
        internal HashSet<int> removed_lines = new();
        internal Dictionary<int, List<(int Start, int Length)>> intraline = new();
        internal List<(int Left, int Right)> display_anchors = new();
        internal Dictionary<int, int> hunk_display_lines = new();
    }

    private static incoming_view_model build_incoming_view(string mine_text, string incoming_text,
        gml_conflict_diff.line_diff diff, List<diff_hunk> hunks, string eol)
    {
        var vm = new incoming_view_model();
        string[] mine_lines = gml_conflict_diff.split_lines(mine_text ?? "", out _);
        string[] inc_lines = gml_conflict_diff.split_lines(incoming_text ?? "", out bool inc_ends_nl);
        var out_lines = new List<string>(Math.Max(mine_lines.Length, inc_lines.Length));
        vm.display_anchors.Add((0, 0));

        int prev_l = 0;
        int prev_r = 0;
        int hunk_idx = 0;
        void emit_gap(int target_l, int target_r)
        {
            int lc = target_l - prev_l - 1;
            int rc = target_r - prev_r - 1;
            if (lc <= 0 && rc <= 0)
                return;
            int start_disp = out_lines.Count + 1;
            vm.hunk_display_lines[hunk_idx++] = start_disp;
            for (int l = prev_l + 1; l < target_l; l++)
            {
                if (l >= 1 && l <= mine_lines.Length)
                {
                    out_lines.Add(mine_lines[l - 1]);
                    vm.line_labels.Add(0);
                    vm.removed_lines.Add(out_lines.Count);
                }
            }
            for (int r = prev_r + 1; r < target_r; r++)
            {
                if (r >= 1 && r <= inc_lines.Length)
                {
                    out_lines.Add(inc_lines[r - 1]);
                    vm.line_labels.Add(r);
                    vm.added_lines.Add(out_lines.Count);
                    if (diff.right_intraline.TryGetValue(r, out var spans))
                        vm.intraline[out_lines.Count] = spans;
                }
            }
        }

        if (diff?.anchors != null && diff.anchors.Count >= 2)
        {
            for (int i = 1; i < diff.anchors.Count; i++)
            {
                var cur = diff.anchors[i];
                emit_gap(cur.Left, cur.Right);
                if (cur.Right >= 1 && cur.Right <= inc_lines.Length)
                {
                    out_lines.Add(inc_lines[cur.Right - 1]);
                    vm.line_labels.Add(cur.Right);
                    vm.display_anchors.Add((cur.Left, out_lines.Count));
                }
                prev_l = cur.Left;
                prev_r = cur.Right;
            }
        }
        vm.display_anchors.Add((mine_lines.Length + 1, out_lines.Count + 1));
        vm.text = string.Join(eol, out_lines) + (inc_ends_nl && out_lines.Count > 0 ? eol : "");
        return vm;
    }

    private sealed record diff_hunk(int left_start, int left_count, int right_start, int right_count);

    private sealed record room_change_entry(uint instance_id, string object_name, string summary, bool is_conflict);

    private sealed class resolve_session
    {
        internal Window owner_window;
        internal UndertaleData data;
        internal string win_path;
        internal string root;
        internal string upstream;
        internal string remote;
        internal string head;
        internal string branch;
        internal Func<Task> on_applied;
        internal bool applying;
        internal bool folded_docks;

        internal GmlIncomingReview.Review code_review;
        internal GmlIncomingReview.Item code_item;
        internal bool is_history;
        internal string history_source;
        internal string history_label;
        internal Action<string> on_history_apply;
        internal UndertaleCode live_code;
        internal UndertaleCodeEditor left_editor;
        internal string eol = "\n";
        internal List<diff_hunk> hunks = new();
        internal int active_hunk;
        internal bool applying_edit;
        internal bool syncing_scroll;
        internal TextEditor scroll_driver;
        internal bool modified;
        internal string original_text;
        internal TextEditor incoming_editor;
        internal FoldingManager incoming_folding;
        internal incoming_line_margin incoming_margin;
        internal incoming_view_model incoming_view;
        internal diff_overlay_renderer left_active;
        internal diff_overlay_renderer right_diff;
        internal gml_conflict_diff.line_diff current_diff;
        internal DispatcherTimer diff_timer;
        internal EventHandler<DocumentChangeEventArgs> doc_changed_handler;
        internal EventHandler left_scroll_handler;
        internal EventHandler right_scroll_handler;

        internal BridgeResourceBundleApply.RoomMergeReview room_review;
        internal Dictionary<string, CollaborationRoomMerge.Choice> room_choices = new(StringComparer.Ordinal);
        internal Dictionary<string, CollaborationRoomMerge.Conflict> room_seen = new(StringComparer.Ordinal);
        internal List<CollaborationRoomMerge.Conflict> room_conflicts = new();
        internal int active_room_conflict;
        internal TextEditor room_gml_editor;
        internal TabControlDark room_tabs;
        internal TabItemDark room_preview_tab;
        internal TabItemDark room_details_tab;
        internal RichTextBox room_details_diff;
        internal int room_unresolved;
        internal int room_initial_conflicts;
        internal bool room_unsupported;
        internal string room_name;
        internal UndertaleRoomEditor live_room_editor;
        internal UndertaleRoomEditor preview_room_editor;
        internal bool room_preview_active;
        internal List<room_change_entry> room_changes = new();
        internal int active_room_change;
        internal List<string> missing_room_assets = new();

        internal bool is_room => room_review != null;
    }

    private resolve_session active_resolve;
    private bool resolve_navigating;

    internal bool has_active_resolve => active_resolve != null;

    internal bool is_resolve_incoming_area(TextArea area) =>
        active_resolve?.incoming_editor != null && ReferenceEquals(active_resolve.incoming_editor.TextArea, area);

    internal void refresh_resolve_theme()
    {
        var session = active_resolve;
        if (session == null)
            return;
        var settings = Settings.Instance;
        var palette = NativeTheme.current(settings);
        bool dark = NativeTheme.is_dark(settings, editor: true);
        if (!session.is_room && session.incoming_editor != null)
        {
            var ed = session.incoming_editor;
            ed.Background = NativeTheme.brush(palette.EditorBackground);
            ed.Foreground = NativeTheme.brush(palette.EditorText);
            ed.LineNumbersForeground = NativeTheme.brush(palette.EditorLineNumbers);
            ed.FontFamily = NativeTheme.editor_font(settings);
            ed.TextArea.SelectionBrush = NativeTheme.brush(palette.EditorSelection);
            ed.TextArea.SelectionForeground = NativeTheme.brush(palette.EditorSelectionText);
            ed.TextArea.SelectionBorder = null;
            ed.TextArea.SelectionCornerRadius = 0;
            ed.TextArea.TextView.CurrentLineBackground = NativeTheme.brush(
                Color.FromArgb(45, palette.Highlight.R, palette.Highlight.G, palette.Highlight.B));
            if (session.left_editor?.DecompiledEditor?.SyntaxHighlighting != null)
                ed.SyntaxHighlighting = session.left_editor.DecompiledEditor.SyntaxHighlighting;
            UndertaleCodeEditor.ApplyGmlFoldingPalette(ed, palette);
            foreach (var rainbow in ed.TextArea.TextView.LineTransformers.OfType<RainbowTransformer>())
                rainbow.refresh();
            var added_bg = freeze_media(new SolidColorBrush(dark ? Color.FromArgb(0x56, 0x22, 0x68, 0x45) : Color.FromArgb(0x38, 0x71, 0xD2, 0x86)));
            var removed_bg = freeze_media(new SolidColorBrush(dark ? Color.FromArgb(0x56, 0x77, 0x31, 0x38) : Color.FromArgb(0x38, 0xE5, 0x78, 0x78)));
            var added_span = freeze_media(new SolidColorBrush(dark ? Color.FromArgb(0xA0, 0x28, 0x8F, 0x55) : Color.FromArgb(0x80, 0x60, 0xC9, 0x72)));
            var hl_color = palette.Highlight;
            var active_pen = freeze_media(new Pen(freeze_media(new SolidColorBrush(
                Color.FromArgb(0xB8, hl_color.R, hl_color.G, hl_color.B))), 1.0));
            var active_bar = freeze_media(new SolidColorBrush(
                Color.FromArgb(0xD8, hl_color.R, hl_color.G, hl_color.B)));
            session.left_active?.set_theme_brushes(null, null, null, active_pen, active_bar);
            session.right_diff?.set_theme_brushes(added_bg, removed_bg, added_span, active_pen, null);
            session.incoming_margin?.refresh_theme(dark);
            session.left_editor?.DecompiledEditor?.TextArea.TextView.Redraw();
            ed.TextArea.TextView.Redraw();
        }
        else if (session.is_room && session.room_details_diff != null)
        {
            session.room_details_diff.Background = NativeTheme.brush(palette.EditorBackground);
            session.room_details_diff.Foreground = NativeTheme.brush(palette.EditorText);
            update_room_details_text(session);
        }
    }

    private static T freeze_media<T>(T value) where T : Freezable
    {
        if (value.CanFreeze)
            value.Freeze();
        return value;
    }

    internal async Task<bool> open_history_compare(UndertaleCode code, string snapshot_source, string snapshot_label,
        Action<string> on_apply = null)
    {
        if (code == null || Data == null || IsSaving || code.ParentEntry != null)
            return false;
        if (active_resolve != null)
        {
            if (MessageBoxExtensions.ShowMewMewDialog(this, "A Resolve Changes session is already open. Close it first?",
                    "GML History", MessageBoxButton.OKCancel, MessageBoxImage.Question, okText: "Close current") != MessageBoxResult.OK)
                return false;
            if (!close_resolve_session(discard: true))
                return false;
        }
        try
        {
            var data = Data;
            string win_path = FilePath;
            open_or_focus_tab(code);
            await Dispatcher.InvokeAsync(() => { }, DispatcherPriority.ContextIdle);
            var left_editor = FindVisualChild<UndertaleCodeEditor>(DataEditor);
            if (left_editor == null)
                throw new InvalidOperationException("Could not open the live Code Editor for " + code.Name.Content);
            await left_editor.pending_decompile;
            if (!ReferenceEquals(Data, data) || FilePath != win_path || !ReferenceEquals(left_editor.CurrentDecompiled, code))
                return false;

            string initial_text = left_editor.DecompiledEditor.Document.Text;
            var session = new resolve_session
            {
                data = data,
                win_path = win_path,
                is_history = true,
                history_source = snapshot_source ?? "",
                history_label = snapshot_label ?? "Snapshot",
                on_history_apply = on_apply,
                live_code = code,
                left_editor = left_editor,
                original_text = initial_text,
                eol = gml_conflict_diff.detect_eol(initial_text),
                diff_timer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(220) }
            };
            attach_gml_compare_session(session, left_editor, initial_text, session.history_source);
            return true;
        }
        catch (Exception ex)
        {
            MessageBoxExtensions.ShowMewMewDialog(this, ex.Message, "GML History");
            return false;
        }
    }

    internal async Task<bool> open_resolve_changes(Window owner, string root, string upstream, string expected_remote,
        UndertaleData data, string[] paths, string expected_head, string expected_branch, Func<Task> on_applied)
    {
        if (data == null || !ReferenceEquals(Data, data) || !PrivateConfiguration.PrivateMode ||
            IsSaving || WinEditorSafety.has_pending_changes(this) ||
            paths == null || paths.Length == 0 || string.IsNullOrWhiteSpace(expected_head) || string.IsNullOrWhiteSpace(expected_branch))
            return false;

        if (active_resolve != null)
        {
            if (MessageBoxExtensions.ShowMewMewDialog(owner ?? this, "A Resolve Changes session is already open. Close it first?",
                    "Resolve Changes", MessageBoxButton.OKCancel, MessageBoxImage.Question, okText: "Close current") != MessageBoxResult.OK)
                return false;
            if (!close_resolve_session(discard: true))
                return false;
        }

        win_owner.check_owner(this, root, data);
        bool is_rooms = paths.All(ProjectState.IsRoomResourcePath);
        string win_path = FilePath;
        bool locked = false;
        try
        {
            IsSaving = true;
            locked = true;
            if (is_rooms)
            {
                var room_review = await Task.Run(() => BridgeResourceBundleApply.ReviewRooms(root, upstream,
                    expected_remote, data, paths, CancellationToken.None, expected_head, expected_branch));
                if (!ReferenceEquals(Data, data) || FilePath != win_path)
                    throw new InvalidOperationException("Git references, Bridge identity, or the loaded WIN changed during review. Retry.");
                IsSaving = false;
                locked = false;
                await start_resolve_rooms(owner, room_review, root, upstream, expected_remote, expected_head, expected_branch, data, win_path, on_applied);
                return true;
            }
            else
            {
                var reporter = new Progress<string>(_ => { });
                var code_review = await Task.Run(() => GmlIncomingReview.Analyze(root, data, CancellationToken.None, reporter,
                    paths, expected_head, expected_remote, expected_branch));
                if (!ReferenceEquals(Data, data) || FilePath != win_path ||
                    code_review.Upstream != upstream || code_review.UpstreamCommit != expected_remote || code_review.Items.Count != 1)
                    throw new InvalidOperationException("Incoming changed during validation. Review the updated Repository changes before applying.");
                var item = code_review.Items[0];
                if (item.State == "Unsupported")
                    throw new InvalidOperationException(item.Reason);
                IsSaving = false;
                locked = false;
                return await start_resolve_gml(owner, code_review, item, root, upstream, expected_remote, expected_head, expected_branch, data, win_path, on_applied);
            }
        }
        catch (Exception ex)
        {
            MessageBoxExtensions.ShowMewMewDialog(owner ?? this, ex.Message, "Resolve Changes");
            return false;
        }
        finally
        {
            if (locked)
                IsSaving = false;
        }
    }

    private void open_or_focus_tab(object target)
    {
        bool prev = resolve_navigating;
        resolve_navigating = true;
        try
        {
            var existing = Tabs.FirstOrDefault(tab => ReferenceEquals(tab.CurrentObject, target));
            if (existing != null)
                CurrentTabIndex = existing.TabIndex;
            else
                OpenInTab(target, true);
        }
        finally
        {
            resolve_navigating = prev;
        }
    }

    private static void lock_readonly_undo(TextEditor editor)
    {
        editor.Document.UndoStack.ClearAll();
        editor.Document.UndoStack.SizeLimit = 0;
        static void block(object _, ExecutedRoutedEventArgs e) => e.Handled = true;
        static void disable(object _, CanExecuteRoutedEventArgs e)
        {
            e.CanExecute = false;
            e.Handled = true;
        }
        foreach (UIElement target in new UIElement[] { editor, editor.TextArea })
        {
            target.CommandBindings.Add(new CommandBinding(ApplicationCommands.Undo, block, disable));
            target.CommandBindings.Add(new CommandBinding(ApplicationCommands.Redo, block, disable));
        }
    }

    private static FoldingManager attach_resolve_folding(TextEditor editor)
    {
        var manager = FoldingManager.Install(editor.TextArea);
        var foldings = GmlFolding.CreateGmlFoldings(editor.Text).Select(range =>
            new NewFolding(range.StartOffset, range.EndOffset)
            {
                Name = range.Name,
                DefaultClosed = range.DefaultClosed
            }).ToList();
        manager.UpdateFoldings(foldings, -1);
        UndertaleCodeEditor.ApplyGmlFoldingPalette(editor, NativeTheme.current(Settings.Instance));
        return manager;
    }

    private static List<diff_hunk> compute_diff_hunks(gml_conflict_diff.line_diff diff)
    {
        var hunks = new List<diff_hunk>();
        if (diff?.anchors == null || diff.anchors.Count < 2)
            return hunks;
        for (int i = 1; i < diff.anchors.Count; i++)
        {
            var prev = diff.anchors[i - 1];
            var cur = diff.anchors[i];
            int ls = prev.Left + 1;
            int lc = cur.Left - prev.Left - 1;
            int rs = prev.Right + 1;
            int rc = cur.Right - prev.Right - 1;
            if (lc > 0 || rc > 0)
                hunks.Add(new diff_hunk(ls, lc, rs, rc));
        }
        return hunks;
    }

    private TextEditor make_resolve_readonly_editor(UndertaleData target_data, bool gml, IHighlightingDefinition shared_highlight = null, UndertaleCodeEditor semantic_owner = null)
    {
        var settings = Settings.Instance;
        var palette = NativeTheme.current(settings);
        var editor = new TextEditor
        {
            IsReadOnly = true,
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
        editor.TextArea.SelectionBrush = NativeTheme.brush(palette.EditorSelection);
        editor.TextArea.SelectionForeground = NativeTheme.brush(palette.EditorSelectionText);
        editor.TextArea.SelectionBorder = null;
        editor.TextArea.SelectionCornerRadius = 0;
        editor.TextArea.TextView.Options.HighlightCurrentLine = settings.code_highlight_line;
        editor.TextArea.TextView.CurrentLineBackground = NativeTheme.brush(
            Color.FromArgb(45, palette.Highlight.R, palette.Highlight.G, palette.Highlight.B));
        Typography.SetStandardLigatures(editor, settings.CodeEditorLigatures);
        StableLineNumberGutter.Apply(editor);
        if (gml)
        {
            var definition = shared_highlight ?? GitCollaborationWindow.make_gml_highlight();
            if (shared_highlight == null && definition != null && target_data?.GeneralInfo?.Major < 2)
            {
                foreach (var span in definition.MainRuleSet.Spans)
                    if (span.StartExpression.ToString() is "\"" or "'")
                        span.RuleSet?.Spans.Clear();
            }
            editor.SyntaxHighlighting = definition;
            if (semantic_owner != null)
            {
                editor.TextArea.TextView.ElementGenerators.Add(new UndertaleCodeEditor.NumberGenerator(semantic_owner, editor.TextArea));
                editor.TextArea.TextView.ElementGenerators.Add(new UndertaleCodeEditor.NameGenerator(semantic_owner, editor.TextArea));
                semantic_owner.attach_preview_hover(editor);
            }
            editor.TextArea.TextView.LineTransformers.Add(new RainbowTransformer(editor));
        }
        return editor;
    }

    private TabItemDark make_resolve_tab(string header, UIElement content, ControlTemplate template)
    {
        var item = new TabItemDark
        {
            Header = new TextBlock { Text = header },
            Content = content,
            Padding = new Thickness(10, 5, 10, 5)
        };
        if (template != null)
            item.Template = template;
        return item;
    }

    private static Button make_resolve_button(string content, string tooltip = null)
    {
        var button = new Button
        {
            Content = content,
            Padding = new Thickness(8, 2, 8, 2),
            Margin = new Thickness(2, 0, 2, 0),
            ToolTip = tooltip
        };
        GitCollaborationWindow.ThemeButton(button);
        return button;
    }

    private async Task<bool> start_resolve_gml(Window owner, GmlIncomingReview.Review review, GmlIncomingReview.Item item,
        string root, string upstream, string remote, string head, string branch,
        UndertaleData data, string win_path, Func<Task> on_applied)
    {
        var entries = IncomingInventory.ByPath(data);
        if (!entries.TryGetValue(item.Path, out var entry) || entry.Code?.ParentEntry != null)
            throw new InvalidOperationException("Apply supports existing script and object-event GML only: " + item.Path);

        open_or_focus_tab(entry.Code);
        await Dispatcher.InvokeAsync(() => { }, DispatcherPriority.ContextIdle);
        var left_editor = FindVisualChild<UndertaleCodeEditor>(DataEditor);
        if (left_editor == null)
            throw new InvalidOperationException("Could not open the live Code Editor for " + item.Path);
        await left_editor.pending_decompile;
        if (!ReferenceEquals(Data, data) || FilePath != win_path || !ReferenceEquals(left_editor.CurrentDecompiled, entry.Code))
            throw new InvalidOperationException("The loaded resource changed while opening Resolve Changes.");

        string initial_text = item.CurrentSource ?? "";
        var session = new resolve_session
        {
            owner_window = owner,
            data = data,
            win_path = win_path,
            root = root,
            upstream = upstream,
            remote = remote,
            head = head,
            branch = branch,
            on_applied = on_applied,
            code_review = review,
            code_item = item,
            live_code = entry.Code,
            left_editor = left_editor,
            original_text = left_editor.DecompiledEditor.Document.Text,
            eol = gml_conflict_diff.detect_eol(initial_text),
            diff_timer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(220) }
        };

        attach_gml_compare_session(session, left_editor, initial_text, item.IncomingSource ?? "");
        return true;
    }

    private void attach_gml_compare_session(resolve_session session, UndertaleCodeEditor left_editor,
        string initial_text, string right_source)
    {
        bool dark = NativeTheme.is_dark(Settings.Instance, editor: true);
        var added_bg = freeze_media(new SolidColorBrush(dark ? Color.FromArgb(0x56, 0x22, 0x68, 0x45) : Color.FromArgb(0x38, 0x71, 0xD2, 0x86)));
        var removed_bg = freeze_media(new SolidColorBrush(dark ? Color.FromArgb(0x56, 0x77, 0x31, 0x38) : Color.FromArgb(0x38, 0xE5, 0x78, 0x78)));
        var added_span = freeze_media(new SolidColorBrush(dark ? Color.FromArgb(0xA0, 0x28, 0x8F, 0x55) : Color.FromArgb(0x80, 0x60, 0xC9, 0x72)));

        var hl_color = NativeTheme.current(Settings.Instance).Highlight;
        var active_pen = freeze_media(new Pen(freeze_media(new SolidColorBrush(
            Color.FromArgb(0xB8, hl_color.R, hl_color.G, hl_color.B))), 1.0));
        var active_bar = freeze_media(new SolidColorBrush(
            Color.FromArgb(0xD8, hl_color.R, hl_color.G, hl_color.B)));
        session.left_active = new diff_overlay_renderer();
        session.right_diff = new diff_overlay_renderer();
        left_editor.DecompiledEditor.TextArea.TextView.BackgroundRenderers.Add(session.left_active);

        var shared_hl = left_editor.DecompiledEditor.SyntaxHighlighting;
        session.incoming_editor = make_resolve_readonly_editor(session.data, true, shared_hl, left_editor);
        session.incoming_editor.ShowLineNumbers = false;
        session.incoming_margin = new incoming_line_margin(session.incoming_editor, dark);
        session.incoming_editor.TextArea.LeftMargins.Insert(0, session.incoming_margin);
        session.incoming_editor.Document.Text = right_source ?? "";
        session.incoming_folding = attach_resolve_folding(session.incoming_editor);
        lock_readonly_undo(session.incoming_editor);
        session.incoming_editor.TextArea.TextView.BackgroundRenderers.Add(session.right_diff);

        left_editor.CodeModeTabs.SelectedItem = left_editor.DecompiledTab;
        left_editor.DecompiledEditor.IsReadOnly = false;
        left_editor.hide_event_selector = true;
        left_editor.resolve_candidate = true;
        left_editor.set_resolve_chrome_hidden(true);
        left_editor.refresh_event_selector?.Invoke();
        SplitPrimaryScroll.ScrollToTop();

        session.applying_edit = true;
        try
        {
            left_editor.DecompiledEditor.Document.Text = initial_text;
            left_editor.DecompiledChanged = false;
        }
        finally
        {
            session.applying_edit = false;
        }

        void refresh_gml_diff()
        {
            if (!ReferenceEquals(active_resolve, session))
                return;
            var right_ed = session.incoming_editor;
            string mine_text = left_editor.DecompiledEditor.Document.Text;
            string target_text = session.is_history ? (session.history_source ?? "") : (session.code_item.IncomingSource ?? "");
            var diff = gml_conflict_diff.diff_lines(mine_text, target_text);
            session.current_diff = diff;
            session.hunks = compute_diff_hunks(diff);
            if (session.hunks.Count > 0)
                session.active_hunk = Math.Clamp(session.active_hunk, 0, session.hunks.Count - 1);
            else
                session.active_hunk = 0;
            var vm = build_incoming_view(mine_text, target_text, diff, session.hunks, session.eol);
            session.incoming_view = vm;
            if (!string.Equals(right_ed.Document.Text, vm.text, StringComparison.Ordinal))
            {
                double prev_v = right_ed.VerticalOffset;
                double prev_h = right_ed.HorizontalOffset;
                right_ed.Document.Text = vm.text;
                right_ed.Document.UndoStack.ClearAll();
                if (session.incoming_folding != null)
                {
                    var foldings = GmlFolding.CreateGmlFoldings(right_ed.Text).Select(range =>
                        new NewFolding(range.StartOffset, range.EndOffset)
                        {
                            Name = range.Name,
                            DefaultClosed = range.DefaultClosed
                        }).ToList();
                    session.incoming_folding.UpdateFoldings(foldings, -1);
                }
                right_ed.ScrollToVerticalOffset(prev_v);
                right_ed.ScrollToHorizontalOffset(prev_h);
            }
            int rs_active = -1, re_active = -1, ls_active = -1, le_active = -1;
            if (session.hunks.Count > 0)
            {
                var h = session.hunks[Math.Clamp(session.active_hunk, 0, session.hunks.Count - 1)];
                ls_active = Math.Max(1, h.left_start);
                le_active = ls_active + Math.Max(0, h.left_count - 1);
                if (vm.hunk_display_lines.TryGetValue(session.active_hunk, out int dstart))
                {
                    rs_active = dstart;
                    re_active = dstart + Math.Max(0, h.left_count + h.right_count - 1);
                }
            }
            session.left_active?.update(null, null, null, null, null, null, ls_active, le_active, active_pen, active_bar);
            session.right_diff.update(vm.added_lines, vm.removed_lines, vm.intraline, added_bg, removed_bg, added_span, rs_active, re_active, active_pen, null);
            session.incoming_margin?.update(vm.line_labels, vm.added_lines, vm.removed_lines);
            left_editor.DecompiledEditor.TextArea.TextView.Redraw();
            right_ed.TextArea.TextView.Redraw();
            render_resolve_bar();
        }

        void mark_driver(TextEditor editor)
        {
            if (ReferenceEquals(active_resolve, session))
                session.scroll_driver = editor;
        }

        void sync_scroll(TextEditor source)
        {
            if (session.syncing_scroll || session.current_diff == null || !ReferenceEquals(active_resolve, session))
                return;
            if (!ReferenceEquals(source, session.scroll_driver))
                return;
            var right_ed = session.incoming_editor;
            bool from_left = ReferenceEquals(source, left_editor.DecompiledEditor);
            if (!from_left && !ReferenceEquals(source, right_ed))
                return;
            var target = from_left ? right_ed : left_editor.DecompiledEditor;
            double src_lh = source.TextArea.TextView.DefaultLineHeight;
            double dst_lh = target.TextArea.TextView.DefaultLineHeight;
            if (src_lh <= 0 || dst_lh <= 0)
                return;
            double src_line = (source.VerticalOffset / src_lh) + 1.0;
            var anchors = session.incoming_view?.display_anchors ?? session.current_diff.anchors;
            double dst_line = gml_conflict_diff.map_line(anchors, src_line, from_left);
            double max_v = Math.Max(0, target.TextArea.TextView.DocumentHeight - target.TextArea.TextView.ActualHeight);
            double dst_v = Math.Clamp((dst_line - 1.0) * dst_lh, 0, max_v);
            double dst_h = source.HorizontalOffset;
            if (Math.Abs(target.VerticalOffset - dst_v) < 0.5 && Math.Abs(target.HorizontalOffset - dst_h) < 0.5)
                return;
            session.syncing_scroll = true;
            try
            {
                if (Math.Abs(target.VerticalOffset - dst_v) >= 0.5)
                    target.ScrollToVerticalOffset(dst_v);
                if (Math.Abs(target.HorizontalOffset - dst_h) >= 0.5)
                    target.ScrollToHorizontalOffset(dst_h);
            }
            finally
            {
                session.syncing_scroll = false;
            }
        }

        session.doc_changed_handler = (_, _) =>
        {
            if (!ReferenceEquals(active_resolve, session) || session.applying_edit)
                return;
            session.modified = true;
            session.diff_timer.Stop();
            session.diff_timer.Start();
            render_resolve_bar();
        };

        session.left_scroll_handler = (_, _) => sync_scroll(left_editor.DecompiledEditor);
        session.right_scroll_handler = (_, _) => sync_scroll(session.incoming_editor);

        foreach (var ed in new[] { left_editor.DecompiledEditor, session.incoming_editor })
        {
            var captured = ed;
            captured.PreviewMouseWheel += (_, _) => mark_driver(captured);
            captured.PreviewMouseDown += (_, _) => mark_driver(captured);
            captured.PreviewKeyDown += (_, _) => mark_driver(captured);
        }
        left_editor.DecompiledEditor.Document.Changed += session.doc_changed_handler;
        left_editor.DecompiledEditor.TextArea.TextView.ScrollOffsetChanged += session.left_scroll_handler;
        session.incoming_editor.TextArea.TextView.ScrollOffsetChanged += session.right_scroll_handler;
        session.diff_timer.Tick += (_, _) =>
        {
            session.diff_timer.Stop();
            refresh_gml_diff();
        };

        active_resolve = session;
        session.folded_docks = dock_workspace?.fold_docks(include_inspector: true) == true;
        show_resolve_right_pane(session.incoming_editor);
        refresh_gml_diff();
        if (session.hunks.Count > 0)
            scroll_resolve_hunk(session);
        Activate();
        left_editor.DecompiledEditor.Focus();
    }

    private void show_resolve_right_pane(UIElement content)
    {
        SplitRightEditorHost.Visibility = Visibility.Collapsed;
        SplitResourceScroll.Visibility = Visibility.Collapsed;
        SplitResolveHost.Content = content;
        SplitResolveHost.Visibility = Visibility.Visible;
        set_split_visible(true);
        TabsGrid.Visibility = Visibility.Collapsed;
        SplitTabsGrid.Visibility = Visibility.Collapsed;
    }

    private void scroll_resolve_hunk(resolve_session session)
    {
        if (session.hunks.Count == 0 || session.left_editor?.DecompiledEditor?.Document == null)
            return;
        var hunk = session.hunks[Math.Clamp(session.active_hunk, 0, session.hunks.Count - 1)];
        var left_ed = session.left_editor.DecompiledEditor;
        var right_ed = session.incoming_editor;
        session.scroll_driver = null;
        int left_line = Math.Clamp(hunk.left_start, 1, Math.Max(1, left_ed.Document.LineCount));
        int target_right = session.incoming_view != null &&
            session.incoming_view.hunk_display_lines.TryGetValue(session.active_hunk, out int disp_line)
            ? disp_line
            : hunk.right_start;
        int right_line = Math.Clamp(target_right, 1, Math.Max(1, right_ed.Document.LineCount));
        left_ed.ScrollToLine(left_line);
        right_ed.ScrollToLine(right_line);
        int ls_active = Math.Max(1, hunk.left_start);
        int le_active = ls_active + Math.Max(0, hunk.left_count - 1);
        int rs_active = target_right;
        int re_active = target_right + Math.Max(0, hunk.left_count + hunk.right_count - 1);
        session.left_active?.set_active_range(ls_active, le_active);
        session.right_diff?.set_active_range(rs_active, re_active);
        left_ed.TextArea.TextView.Redraw();
        right_ed.TextArea.TextView.Redraw();
    }

    private void use_right_hunk(resolve_session session)
    {
        if (session == null || session.is_room || session.applying || session.hunks.Count == 0)
            return;
        var left_doc = session.left_editor.DecompiledEditor.Document;
        var hunk = session.hunks[Math.Clamp(session.active_hunk, 0, session.hunks.Count - 1)];
        string target_source = session.is_history ? (session.history_source ?? "") : (session.code_item.IncomingSource ?? "");
        string[] right_lines = gml_conflict_diff.split_lines(target_source, out bool right_ends_nl);
        string eol = gml_conflict_diff.detect_eol(left_doc.Text);
        var repl_lines = new List<string>();
        for (int r = hunk.right_start; r < hunk.right_start + hunk.right_count; r++)
            if (r >= 1 && r <= right_lines.Length)
                repl_lines.Add(right_lines[r - 1]);

        int start;
        int end;
        string repl;
        if (hunk.left_count > 0)
        {
            var first = left_doc.GetLineByNumber(Math.Clamp(hunk.left_start, 1, left_doc.LineCount));
            var last = left_doc.GetLineByNumber(Math.Clamp(hunk.left_start + hunk.left_count - 1, first.LineNumber, left_doc.LineCount));
            start = first.Offset;
            end = last.EndOffset;
            if (repl_lines.Count == 0)
            {
                if (last.DelimiterLength > 0)
                    end = last.EndOffset + last.DelimiterLength;
                else if (first.LineNumber > 1)
                    start = left_doc.GetLineByNumber(first.LineNumber - 1).EndOffset;
                repl = "";
            }
            else
                repl = string.Join(eol, repl_lines);
        }
        else
        {
            if (repl_lines.Count == 0)
                return;
            if (hunk.left_start <= left_doc.LineCount)
            {
                var target = left_doc.GetLineByNumber(Math.Max(1, hunk.left_start));
                start = target.Offset;
                end = start;
                repl = string.Join(eol, repl_lines) + eol;
            }
            else
            {
                start = left_doc.TextLength;
                end = start;
                string prefix = start > 0 && !left_doc.Text.EndsWith("\n", StringComparison.Ordinal) ? eol : "";
                repl = prefix + string.Join(eol, repl_lines) + (right_ends_nl ? eol : "");
            }
        }

        session.applying_edit = true;
        try
        {
            left_doc.Replace(start, end - start, repl);
            session.modified = true;
            session.left_editor.DecompiledChanged = true;
        }
        finally
        {
            session.applying_edit = false;
        }
        session.diff_timer.Stop();
        session.diff_timer.Start();
        render_resolve_bar();
    }

    private void resolve_gml_whole(bool use_mine)
    {
        var session = active_resolve;
        if (session == null || session.is_room || session.applying)
            return;
        var ed = session.left_editor.DecompiledEditor;
        string text = session.is_history
            ? (use_mine ? (session.original_text ?? "") : (session.history_source ?? ""))
            : (use_mine ? (session.code_item.CurrentSource ?? "") : (session.code_item.IncomingSource ?? ""));
        session.applying_edit = true;
        try
        {
            ed.Document.Replace(0, ed.Document.TextLength, text);
            session.modified = !use_mine;
            session.left_editor.DecompiledChanged = !use_mine;
        }
        finally
        {
            session.applying_edit = false;
        }
        session.diff_timer.Stop();
        session.diff_timer.Start();
        render_resolve_bar();
    }

    private async Task start_resolve_rooms(Window owner, BridgeResourceBundleApply.RoomMergeReview review,
        string root, string upstream, string remote, string head, string branch,
        UndertaleData data, string win_path, Func<Task> on_applied)
    {
        var session = new resolve_session
        {
            owner_window = owner,
            data = data,
            win_path = win_path,
            root = root,
            upstream = upstream,
            remote = remote,
            head = head,
            branch = branch,
            on_applied = on_applied,
            room_review = review
        };

        var first_item = review.Items.FirstOrDefault();
        if (first_item == null)
            throw new InvalidOperationException("No room changes found.");
        string room_name = (first_item.Base ?? first_item.Incoming).Name;
        var live_room = data.Rooms.ByName(room_name);
        if (live_room == null)
            throw new InvalidOperationException("Room not found in open WIN: " + room_name);

        session.room_name = room_name;
        open_or_focus_tab(live_room);
        await Dispatcher.InvokeAsync(() => { }, DispatcherPriority.ContextIdle);
        session.live_room_editor = FindVisualChild<UndertaleRoomEditor>(DataEditor);

        var detached = make_detached_room(data, live_room, first_item.Incoming, out var missing);
        session.missing_room_assets = missing;

        var preview_editor = new UndertaleRoomEditor { DataContext = detached };
        preview_editor.enable_read_only_preview();
        session.preview_room_editor = preview_editor;
        var preview_host = new ScrollViewer
        {
            Content = preview_editor,
            HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled,
            VerticalScrollBarVisibility = ScrollBarVisibility.Disabled
        };

        var tab_template = TryFindResource("MewMewEditorTab") as ControlTemplate;
        session.room_tabs = new TabControlDark { BorderThickness = new Thickness(1) };
        session.room_tabs.SetResourceReference(Control.BackgroundProperty, SystemColors.WindowBrushKey);
        session.room_tabs.SetResourceReference(Control.BorderBrushProperty, SystemColors.ActiveBorderBrushKey);
        session.room_preview_tab = make_resolve_tab("Incoming Room", preview_host, tab_template);

        var palette = NativeTheme.current(Settings.Instance);
        session.room_details_diff = new RichTextBox
        {
            IsReadOnly = true,
            IsDocumentEnabled = false,
            FontFamily = new FontFamily("Consolas"),
            FontSize = 12,
            Background = NativeTheme.brush(palette.EditorBackground),
            Foreground = NativeTheme.brush(palette.EditorText),
            BorderThickness = new Thickness(0),
            HorizontalScrollBarVisibility = ScrollBarVisibility.Auto,
            VerticalScrollBarVisibility = ScrollBarVisibility.Auto
        };
        session.room_details_tab = make_resolve_tab("Changes", session.room_details_diff, tab_template);

        session.room_tabs.Items.Add(session.room_preview_tab);
        session.room_tabs.Items.Add(session.room_details_tab);
        session.room_tabs.SelectedItem = session.room_preview_tab;

        void set_room_active(bool preview)
        {
            if (!ReferenceEquals(active_resolve, session) || session.room_preview_active == preview)
                return;
            session.room_preview_active = preview;
            dock_workspace?.queue_room_elements();
        }
        if (session.live_room_editor != null)
            session.live_room_editor.PreviewMouseDown += (_, _) => set_room_active(false);
        preview_editor.PreviewMouseDown += (_, _) => set_room_active(true);

        active_resolve = session;
        session.folded_docks = dock_workspace?.fold_docks(include_inspector: false) == true;
        refresh_room_conflicts(session);
        session.room_initial_conflicts = session.room_conflicts.Count;
        session.room_changes = describe_room_changes(first_item.Base, first_item.Mine?.Snapshot, first_item.Incoming, session.room_conflicts);
        update_room_details_text(session);
        show_resolve_right_pane(session.room_tabs);
        session.room_preview_active = false;
        if (session.room_changes.Count > 0)
            focus_room_change(session, 0);
        dock_workspace?.queue_room_elements();
        render_resolve_bar();
        Activate();
    }

    private static UndertaleRoom make_detached_room(UndertaleData data, UndertaleRoom live_room,
        CollaborationRoomInstances.Snapshot incoming, out List<string> missing_assets)
    {
        missing_assets = new List<string>();
        var detached = new UndertaleRoom
        {
            Name = new UndertaleString(incoming.Name),
            Caption = live_room.Caption == null ? null : new UndertaleString(live_room.Caption.Content),
            Width = live_room.Width,
            Height = live_room.Height,
            Speed = live_room.Speed,
            Persistent = live_room.Persistent,
            BackgroundColor = live_room.BackgroundColor,
            DrawBackgroundColor = live_room.DrawBackgroundColor,
            Flags = live_room.Flags,
            World = live_room.World,
            Top = live_room.Top,
            Left = live_room.Left,
            Right = live_room.Right,
            Bottom = live_room.Bottom,
            GravityX = live_room.GravityX,
            GravityY = live_room.GravityY,
            MetersPerPixel = live_room.MetersPerPixel,
            GridWidth = live_room.GridWidth,
            GridHeight = live_room.GridHeight
        };

        if (live_room.Backgrounds != null)
            foreach (var bg in live_room.Backgrounds)
                detached.Backgrounds.Add(bg);
        if (live_room.Views != null)
            foreach (var view in live_room.Views)
                detached.Views.Add(view);
        if (live_room.Tiles != null)
            foreach (var tile in live_room.Tiles)
                detached.Tiles.Add(tile);
        if (live_room.Sequences != null)
            foreach (var seq in live_room.Sequences)
                detached.Sequences.Add(seq);

        var by_key = new Dictionary<ulong, UndertaleRoom.GameObject>();
        var missing_set = new HashSet<string>(StringComparer.Ordinal);
        foreach (var inst in incoming.State.Instances)
        {
            var obj = string.IsNullOrEmpty(inst.ObjectName) ? null : data.GameObjects?.ByName(inst.ObjectName);
            if (obj == null && !string.IsNullOrEmpty(inst.ObjectName))
                missing_set.Add(inst.ObjectName);
            var placed = new UndertaleRoom.GameObject
            {
                InstanceID = inst.InstanceId,
                ObjectDefinition = obj,
                X = inst.X,
                Y = inst.Y,
                ScaleX = inst.ScaleX,
                ScaleY = inst.ScaleY,
                Rotation = inst.Rotation,
                Color = inst.Colour,
                ImageIndex = inst.ImageIndex,
                ImageSpeed = inst.ImageSpeed,
                Nonexistent = inst.Nonexistent || obj == null
            };
            detached.GameObjects.Add(placed);
            by_key[inst.Key] = placed;
        }
        missing_assets.AddRange(missing_set.OrderBy(x => x, StringComparer.Ordinal));

        var incoming_layers = incoming.State.Layers.ToDictionary(l => l.LayerId);
        if (live_room.Layers != null)
        {
            foreach (var live_layer in live_room.Layers)
            {
                var copy_layer = new UndertaleRoom.Layer
                {
                    ParentRoom = detached,
                    LayerName = live_layer.LayerName == null ? null : new UndertaleString(live_layer.LayerName.Content),
                    LayerId = live_layer.LayerId,
                    LayerType = live_layer.LayerType,
                    LayerDepth = live_layer.LayerDepth,
                    XOffset = live_layer.XOffset,
                    YOffset = live_layer.YOffset,
                    HSpeed = live_layer.HSpeed,
                    VSpeed = live_layer.VSpeed,
                    IsVisible = live_layer.IsVisible,
                    EffectEnabled = live_layer.EffectEnabled,
                    EffectType = live_layer.EffectType
                };
                if (live_layer.LayerType == UndertaleRoom.LayerType.Instances &&
                    incoming_layers.TryGetValue(live_layer.LayerId, out var inc_layer))
                {
                    var inst_data = new UndertaleRoom.Layer.LayerInstancesData();
                    foreach (ulong key in inc_layer.Keys)
                        if (by_key.TryGetValue(key, out var placed))
                            inst_data.Instances.Add(placed);
                    copy_layer.Data = inst_data;
                }
                else
                {
                    copy_layer.Data = live_layer.Data;
                }
                detached.Layers.Add(copy_layer);
            }
        }
        return detached;
    }

    private void refresh_room_conflicts(resolve_session session)
    {
        session.room_unresolved = 0;
        session.room_unsupported = false;
        session.room_conflicts.Clear();
        foreach (var item in session.room_review.Items)
        {
            string prefix = "rooms/" + item.Base.Name + "/";
            var relevant = session.room_choices.Where(p => p.Key.StartsWith(prefix, StringComparison.Ordinal))
                .ToDictionary(p => p.Key, p => p.Value, StringComparer.Ordinal);
            var preview = CollaborationRoomMerge.Preview(item.Base, item.Mine.Snapshot, item.Incoming,
                relevant, item.Mine.UnverifiedSources, allowUnusedChoices: true);
            session.room_unresolved += preview.Conflicts.Count;
            session.room_unsupported |= preview.Unsupported.Count != 0;
            foreach (var c in preview.Conflicts)
            {
                session.room_seen[c.Path] = c;
                session.room_conflicts.Add(c);
            }
        }
        if (session.room_conflicts.Count > 0)
            session.active_room_conflict = Math.Clamp(session.active_room_conflict, 0, session.room_conflicts.Count - 1);
        update_room_details_text(session);
    }

    private static List<room_change_entry> describe_room_changes(
        CollaborationRoomInstances.Snapshot base_snap,
        CollaborationRoomInstances.Snapshot mine_snap,
        CollaborationRoomInstances.Snapshot incoming_snap,
        List<CollaborationRoomMerge.Conflict> conflicts)
    {
        var result = new List<room_change_entry>();
        if (mine_snap?.State == null || incoming_snap?.State == null)
            return result;
        var conflict_ids = new HashSet<uint>();
        if (conflicts != null)
        {
            foreach (var c in conflicts)
            {
                if (try_parse_conflict_instance_id(c.Path, out uint cid))
                    conflict_ids.Add(cid);
            }
        }
        Dictionary<ulong, uint?> layer_map(CollaborationRoomInstances.Snapshot snap)
        {
            var map = new Dictionary<ulong, uint?>();
            foreach (var layer in snap.State.Layers)
                foreach (ulong key in layer.Keys)
                    if (!CollaborationRoomInstances.MissingKey(key))
                        map[key] = layer.LayerId;
            return map;
        }
        var mine_by_key = mine_snap.State.Instances.ToDictionary(i => i.Key);
        var inc_by_key = incoming_snap.State.Instances.ToDictionary(i => i.Key);
        var mine_layers = layer_map(mine_snap);
        var inc_layers = layer_map(incoming_snap);
        var layer_names = incoming_snap.State.Layers
            .Concat(mine_snap.State.Layers)
            .GroupBy(l => l.LayerId)
            .ToDictionary(g => g.Key, g => g.First().Name ?? g.Key.ToString());
        string layer_label(uint? id) => id.HasValue && layer_names.TryGetValue(id.Value, out var n) ? n : "(none)";

        foreach (ulong key in mine_by_key.Keys.Union(inc_by_key.Keys).OrderBy(k => k))
        {
            mine_by_key.TryGetValue(key, out var m);
            inc_by_key.TryGetValue(key, out var i);
            if (m == null && i != null)
            {
                string name = i.ObjectName ?? "(unknown)";
                result.Add(new room_change_entry(i.InstanceId, name,
                    $"{name} [{i.InstanceId}]: added at ({i.X}, {i.Y})", conflict_ids.Contains(i.InstanceId)));
                continue;
            }
            if (m != null && i == null)
            {
                string name = m.ObjectName ?? "(unknown)";
                result.Add(new room_change_entry(m.InstanceId, name,
                    $"{name} [{m.InstanceId}]: removed (was at ({m.X}, {m.Y}))", conflict_ids.Contains(m.InstanceId)));
                continue;
            }
            var diffs = new List<string>();
            if (m.ObjectName != i.ObjectName) diffs.Add($"object {m.ObjectName ?? "(null)"} -> {i.ObjectName ?? "(null)"}");
            if (m.X != i.X) diffs.Add($"x {m.X} -> {i.X}");
            if (m.Y != i.Y) diffs.Add($"y {m.Y} -> {i.Y}");
            if (!m.ScaleX.Equals(i.ScaleX)) diffs.Add($"scaleX {m.ScaleX:0.###} -> {i.ScaleX:0.###}");
            if (!m.ScaleY.Equals(i.ScaleY)) diffs.Add($"scaleY {m.ScaleY:0.###} -> {i.ScaleY:0.###}");
            if (!m.Rotation.Equals(i.Rotation)) diffs.Add($"rotation {m.Rotation:0.###} -> {i.Rotation:0.###}");
            if (m.Colour != i.Colour) diffs.Add($"colour 0x{m.Colour:X8} -> 0x{i.Colour:X8}");
            if (m.ImageIndex != i.ImageIndex) diffs.Add($"imageIndex {m.ImageIndex} -> {i.ImageIndex}");
            if (!m.ImageSpeed.Equals(i.ImageSpeed)) diffs.Add($"imageSpeed {m.ImageSpeed:0.###} -> {i.ImageSpeed:0.###}");
            if (m.Nonexistent != i.Nonexistent) diffs.Add($"nonexistent {m.Nonexistent} -> {i.Nonexistent}");
            mine_layers.TryGetValue(key, out uint? ml);
            inc_layers.TryGetValue(key, out uint? il);
            if (ml != il) diffs.Add($"layer {layer_label(ml)} -> {layer_label(il)}");
            if (m.PreCreateCodeName != i.PreCreateCodeName) diffs.Add("pre-create code changed");
            if (m.CreationCodeName != i.CreationCodeName) diffs.Add("creation code changed");
            if (diffs.Count > 0)
            {
                string name = i.ObjectName ?? m.ObjectName ?? "(unknown)";
                result.Add(new room_change_entry(i.InstanceId, name,
                    $"{name} [{i.InstanceId}]: {string.Join(", ", diffs)}", conflict_ids.Contains(i.InstanceId)));
            }
        }
        return result;
    }

    private static bool try_parse_conflict_instance_id(string path, out uint instance_id)
    {
        instance_id = 0;
        if (string.IsNullOrEmpty(path))
            return false;
        const string marker = "/instances/";
        int idx = path.IndexOf(marker, StringComparison.Ordinal);
        if (idx < 0)
            return false;
        int start = idx + marker.Length;
        int end = path.IndexOf('/', start);
        string token = end < 0 ? path.Substring(start) : path.Substring(start, end - start);
        if (!ulong.TryParse(token, NumberStyles.Integer, CultureInfo.InvariantCulture, out ulong key))
            return false;
        instance_id = (uint)key;
        return true;
    }

    private static void focus_room_change(resolve_session session, int index)
    {
        if (session == null || session.room_changes.Count == 0)
            return;
        session.active_room_change = Math.Clamp(index, 0, session.room_changes.Count - 1);
        uint id = session.room_changes[session.active_room_change].instance_id;
        session.live_room_editor?.focus_instance(id);
        session.preview_room_editor?.focus_instance(id);
    }

    private static void focus_room_conflict(resolve_session session)
    {
        if (session == null || session.room_conflicts.Count == 0)
            return;
        var active = session.room_conflicts[Math.Clamp(session.active_room_conflict, 0, session.room_conflicts.Count - 1)];
        if (try_parse_conflict_instance_id(active.Path, out uint id))
        {
            session.live_room_editor?.focus_instance(id);
            session.preview_room_editor?.focus_instance(id);
        }
    }

    private static void update_room_details_text(resolve_session session)
    {
        if (session.room_details_diff == null)
            return;
        string diff_text;
        try
        {
            var args = new List<string> { "diff", "--no-color", "--unified=3", session.room_review.CommonBase, session.remote, "--" };
            args.AddRange(session.room_review.Paths);
            diff_text = CollaborationMineAudit.RequireGit(session.root, args.ToArray());
        }
        catch (Exception ex)
        {
            diff_text = "Could not load diff: " + ex.Message;
        }
        if (session.missing_room_assets.Count > 0)
            diff_text = "Missing in local WIN: " + string.Join(", ", session.missing_room_assets) + "\n\n" + diff_text;
        GitCollaborationWindow.RenderDiffPreview(session.room_details_diff, diff_text);
    }

    private void render_resolve_bar()
    {
        var session = active_resolve;
        if (session == null)
        {
            ResolveBar.Visibility = Visibility.Collapsed;
            ResolveBar.Child = null;
            return;
        }
        var row = new WrapPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center };
        var left = new WrapPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center };
        var right = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(8, 0, 0, 0) };
        row.Children.Add(left);
        row.Children.Add(right);

        if (!session.is_room)
        {
            string status = session.hunks.Count == 0
                ? "No diffs"
                : $"Diff {session.active_hunk + 1} / {session.hunks.Count}";
            left.Children.Add(new TextBlock { Text = status, FontWeight = FontWeights.SemiBold, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(4, 0, 10, 0) });

            if (session.hunks.Count > 0)
            {
                if (session.hunks.Count > 1)
                {
                    var prev = make_resolve_button("\u25c0", "Previous diff");
                    var next = make_resolve_button("\u25b6", "Next diff");
                    prev.IsEnabled = next.IsEnabled = !session.applying;
                    prev.Click += (_, _) => { session.active_hunk = (session.active_hunk - 1 + session.hunks.Count) % session.hunks.Count; scroll_resolve_hunk(session); render_resolve_bar(); };
                    next.Click += (_, _) => { session.active_hunk = (session.active_hunk + 1) % session.hunks.Count; scroll_resolve_hunk(session); render_resolve_bar(); };
                    left.Children.Add(prev);
                    left.Children.Add(next);
                }
                string use_label = session.is_history ? "Use Snapshot" : "Use Incoming";
                var use_btn = make_resolve_button(use_label, session.is_history ? "Replace the selected diff with the snapshot." : "Replace the selected diff on Mine with Incoming.");
                use_btn.IsEnabled = !session.applying;
                use_btn.Click += (_, _) => use_right_hunk(session);
                left.Children.Add(use_btn);
            }

            var all_mine = make_resolve_button(session.is_history ? "Current (All)" : "Mine (All)", session.is_history ? "Reset the left pane to the current code." : "Reset the left pane to Mine.");
            var all_inc = make_resolve_button(session.is_history ? "Snapshot (All)" : "Incoming (All)", session.is_history ? "Replace the left pane with the snapshot." : "Replace the left pane with Incoming.");
            all_mine.IsEnabled = all_inc.IsEnabled = !session.applying;
            all_mine.Click += (_, _) => resolve_gml_whole(true);
            all_inc.Click += (_, _) => resolve_gml_whole(false);
            right.Children.Add(all_mine);
            right.Children.Add(all_inc);

            var apply_btn = make_resolve_button("Apply");
            var cancel_btn = make_resolve_button("Cancel");
            string candidate = session.left_editor.DecompiledEditor.Document.Text;
            apply_btn.IsEnabled = !session.applying && GmlMerge.IsValidCandidate(candidate);
            cancel_btn.IsEnabled = !session.applying;
            apply_btn.Click += async (_, _) => await apply_resolve_session();
            cancel_btn.Click += (_, _) => close_resolve_session(discard: false);
            right.Children.Add(apply_btn);
            right.Children.Add(cancel_btn);
        }
        else
        {
            string missing_note = session.missing_room_assets.Count > 0
                ? $": {session.missing_room_assets.Count} " + (session.missing_room_assets.Count == 1 ? "missing asset" : "missing assets")
                : "";
            string change_word = session.room_changes.Count == 1 ? "changed instance" : "changed instances";
            string conflict_word = session.room_initial_conflicts == 1 ? "conflict" : "conflicts";
            string label;
            if (session.room_unsupported)
                label = $"Unsupported conflict{missing_note}";
            else if (session.room_conflicts.Count == 0 && session.room_initial_conflicts == 0)
                label = session.room_changes.Count > 0
                    ? $"{session.room_changes.Count} {change_word}{missing_note}"
                    : $"Ready to apply{missing_note}";
            else if (session.room_conflicts.Count == 0)
                label = $"{session.room_initial_conflicts} {conflict_word} resolved{missing_note}";
            else
                label = $"Conflict {session.active_room_conflict + 1} / {session.room_conflicts.Count} ({session.room_unresolved} left){missing_note}";
            left.Children.Add(new TextBlock { Text = label, FontWeight = FontWeights.SemiBold, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(4, 0, 10, 0) });

            if (session.room_conflicts.Count > 0)
            {
                if (session.room_conflicts.Count > 1)
                {
                    var prev = make_resolve_button("\u25c0", "Previous room conflict");
                    var next = make_resolve_button("\u25b6", "Next room conflict");
                    prev.IsEnabled = next.IsEnabled = !session.applying;
                    prev.Click += (_, _) => { session.active_room_conflict = (session.active_room_conflict - 1 + session.room_conflicts.Count) % session.room_conflicts.Count; update_room_details_text(session); focus_room_conflict(session); render_resolve_bar(); };
                    next.Click += (_, _) => { session.active_room_conflict = (session.active_room_conflict + 1) % session.room_conflicts.Count; update_room_details_text(session); focus_room_conflict(session); render_resolve_bar(); };
                    left.Children.Add(prev);
                    left.Children.Add(next);
                }
                var km = make_resolve_button("Keep Mine", "Use Mine for this room conflict.");
                var ai = make_resolve_button("Accept Incoming", "Use Incoming for this room conflict.");
                km.IsEnabled = ai.IsEnabled = !session.applying && !session.room_unsupported;
                km.Click += (_, _) => choose_room_conflict(session, CollaborationRoomMerge.Side.Mine);
                ai.Click += (_, _) => choose_room_conflict(session, CollaborationRoomMerge.Side.Incoming);
                left.Children.Add(km);
                left.Children.Add(ai);
            }
            if (session.room_changes.Count > 0)
            {
                string jump_label = session.room_changes.Count > 1
                    ? $"Focus change {session.active_room_change + 1}/{session.room_changes.Count}"
                    : "Focus change";
                var jump = make_resolve_button(jump_label, "Select and center the changed instance on both room editors.");
                jump.IsEnabled = !session.applying;
                jump.Click += (_, _) => focus_room_change(session, session.active_room_change);
                if (session.room_changes.Count > 1)
                {
                    var cprev = make_resolve_button("\u25c0", "Previous changed instance");
                    var cnext = make_resolve_button("\u25b6", "Next changed instance");
                    cprev.IsEnabled = cnext.IsEnabled = !session.applying;
                    cprev.Click += (_, _) => { focus_room_change(session, (session.active_room_change - 1 + session.room_changes.Count) % session.room_changes.Count); render_resolve_bar(); };
                    cnext.Click += (_, _) => { focus_room_change(session, (session.active_room_change + 1) % session.room_changes.Count); render_resolve_bar(); };
                    left.Children.Add(cprev);
                    left.Children.Add(jump);
                    left.Children.Add(cnext);
                }
                else
                    left.Children.Add(jump);
            }

            var apply_btn = make_resolve_button("Apply");
            var cancel_btn = make_resolve_button("Cancel");
            apply_btn.IsEnabled = !session.applying && !session.room_unsupported && session.room_unresolved == 0;
            cancel_btn.IsEnabled = !session.applying;
            apply_btn.Click += async (_, _) => await apply_resolve_session();
            cancel_btn.Click += (_, _) => close_resolve_session(discard: false);
            right.Children.Add(apply_btn);
            right.Children.Add(cancel_btn);
        }

        ResolveBar.Child = row;
        ResolveBar.Visibility = Visibility.Visible;
    }

    private void choose_room_conflict(resolve_session session, CollaborationRoomMerge.Side side)
    {
        if (session.room_conflicts.Count == 0 || session.applying || session.room_unsupported)
            return;
        var conflict = session.room_conflicts[Math.Clamp(session.active_room_conflict, 0, session.room_conflicts.Count - 1)];
        session.room_choices[conflict.Path] = new CollaborationRoomMerge.Choice(side);
        refresh_room_conflicts(session);
        render_resolve_bar();
    }

    private async Task apply_resolve_session()
    {
        var session = active_resolve;
        if (session == null || session.applying)
            return;
        if (!ReferenceEquals(Data, session.data) || FilePath != session.win_path || IsSaving)
        {
            MessageBoxExtensions.ShowMewMewDialog(this, "Open a data file before applying Collaboration changes.", "Resolve Changes");
            return;
        }
        string prompt = session.is_history
            ? "Apply the merged code into the editor?\n\nCompile text to save it to the data file."
            : "Apply the resolved changes to the open data file?";
        if (MessageBoxExtensions.ShowMewMewDialog(this, prompt, session.is_history ? "GML History" : "Resolve Changes",
                MessageBoxButton.OKCancel, MessageBoxImage.Question, okText: "Apply") != MessageBoxResult.OK)
            return;

        session.applying = true;
        render_resolve_bar();
        if (!session.is_room && session.is_history)
        {
            var ed = session.left_editor;
            string candidate = ed.DecompiledEditor.Document.Text;
            var on_apply = session.on_history_apply;
            close_resolve_session(discard: true, restore_original: false);
            if (on_apply != null)
                on_apply(candidate);
            else
            {
                ed.DecompiledEditor.Document.Text = candidate;
                ed.DecompiledChanged = true;
            }
            return;
        }
        if (!session.is_room)
        {
            var ed = session.left_editor;
            string candidate = ed.DecompiledEditor.Document.Text;
            if (!GmlMerge.IsValidCandidate(candidate))
            {
                session.applying = false;
                render_resolve_bar();
                MessageBoxExtensions.ShowMewMewDialog(this, "Remove any raw conflict markers before applying.", "Resolve Changes");
                return;
            }
            bool prev_dirty = ed.DecompiledChanged;
            ed.DecompiledChanged = false;
            try
            {
                await GmlWorkspaceApply.ApplyMergedAsync(this, session.code_review, session.code_item, candidate, explicitlyResolved: true);
                var callback = session.on_applied;
                var code = session.live_code;
                close_resolve_session(discard: true, restore_original: false);
                if (ReferenceEquals(ed.DataContext, code))
                {
                    ed.DataContext = null;
                    ed.DataContext = code;
                }
                else
                    open_or_focus_tab(code);
                if (callback != null)
                    await callback();
            }
            catch (Exception ex)
            {
                session.applying = false;
                ed.DecompiledChanged = prev_dirty;
                render_resolve_bar();
                MessageBoxExtensions.ShowMewMewDialog(this, ex.Message, "Apply failed");
            }
        }
        else
        {
            try
            {
                await BridgeResourceBundleApply.apply_rooms_async(this, session.room_review, session.room_choices);
                var callback = session.on_applied;
                close_resolve_session(discard: true, restore_original: false);
                if (callback != null)
                    await callback();
            }
            catch (Exception ex)
            {
                session.applying = false;
                render_resolve_bar();
                MessageBoxExtensions.ShowMewMewDialog(this, ex.Message, "Apply failed");
            }
        }
    }

    private bool close_resolve_session(bool discard, bool restore_original = true)
    {
        var session = active_resolve;
        if (session == null)
            return true;
        if (session.applying)
            return false;
        if (!discard && !session.is_room && session.modified)
        {
            if (MessageBoxExtensions.ShowMewMewDialog(this, "Discard your conflict resolution edits?", "Resolve Changes",
                    MessageBoxButton.OKCancel, MessageBoxImage.Warning, okText: "Discard") != MessageBoxResult.OK)
                return false;
        }
        active_resolve = null;
        if (!session.is_room && session.left_editor?.DecompiledEditor != null)
        {
            var ed = session.left_editor.DecompiledEditor;
            session.diff_timer?.Stop();
            if (session.doc_changed_handler != null)
                ed.Document.Changed -= session.doc_changed_handler;
            if (session.left_scroll_handler != null)
                ed.TextArea.TextView.ScrollOffsetChanged -= session.left_scroll_handler;
            if (session.right_scroll_handler != null && session.incoming_editor != null)
                session.incoming_editor.TextArea.TextView.ScrollOffsetChanged -= session.right_scroll_handler;
            if (session.incoming_margin != null && session.incoming_editor != null)
                session.incoming_editor.TextArea.LeftMargins.Remove(session.incoming_margin);
            if (session.incoming_folding != null)
                FoldingManager.Uninstall(session.incoming_folding);
            if (session.left_active != null)
                ed.TextArea.TextView.BackgroundRenderers.Remove(session.left_active);
            session.left_editor.hide_event_selector = false;
            session.left_editor.resolve_candidate = false;
            session.left_editor.set_resolve_chrome_hidden(false);
            session.left_editor.refresh_event_selector?.Invoke();
            if (restore_original && session.original_text != null)
            {
                session.applying_edit = true;
                try
                {
                    ed.Document.Text = session.original_text;
                    session.left_editor.DecompiledChanged = false;
                }
                finally
                {
                    session.applying_edit = false;
                }
            }
            ed.TextArea.TextView.Redraw();
        }
        session.room_preview_active = false;
        if (session.preview_room_editor != null)
            session.preview_room_editor.DataContext = null;
        SplitResolveHost.Content = null;
        SplitResolveHost.Visibility = Visibility.Collapsed;
        SplitRightEditorHost.Visibility = split_resource is UndertaleCode ? Visibility.Visible : Visibility.Collapsed;
        SplitResourceScroll.Visibility = split_resource != null && split_resource is not UndertaleCode ? Visibility.Visible : Visibility.Collapsed;
        set_split_visible(split_resource != null);
        TabsGrid.Visibility = Visibility.Visible;
        ResolveBar.Visibility = Visibility.Collapsed;
        ResolveBar.Child = null;
        if (session.is_room)
            dock_workspace?.queue_room_elements();
        if (session.folded_docks)
            dock_workspace?.unfold_docks();
        if (session.owner_window is { IsLoaded: true, IsVisible: true } owner_win)
            owner_win.Activate();
        return true;
    }
}
