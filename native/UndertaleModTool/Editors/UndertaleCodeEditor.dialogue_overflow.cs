using System;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using System.Windows.Threading;
using System.Windows.Media;
using ICSharpCode.AvalonEdit;
using ICSharpCode.AvalonEdit.Document;
using ICSharpCode.AvalonEdit.Rendering;
using static UndertaleModTool.FeatherDialogueFaces;
using static UndertaleModTool.FeatherDialogueOverflow;

namespace UndertaleModTool;

public partial class UndertaleCodeEditor
{
    private void attach_dlg_overflow()
    {
        var editor = DecompiledEditor;
        var view = editor.TextArea.TextView;
        if (!view.LineTransformers.Any(item => item is DialogueOverflowColorizer))
            view.LineTransformers.Add(new DialogueOverflowColorizer(this, editor));
    }

    private static readonly SolidColorBrush DialogueOverflowBrush = CreateDialogueOverflowBrush();

    private static SolidColorBrush CreateDialogueOverflowBrush()
    {
        var brush = new SolidColorBrush(Color.FromRgb(255, 74, 74));
        brush.Freeze();
        return brush;
    }

    private static DialogueOverflowColorizer GetDialogueOverflowColorizer(TextEditor editor) =>
        editor?.TextArea?.TextView?.LineTransformers.OfType<DialogueOverflowColorizer>().FirstOrDefault();

    private sealed class DialogueOverflowColorizer : DocumentColorizingTransformer
    {
        private readonly TextEditor editor;
        private readonly UndertaleCodeEditor owner;
        private readonly DispatcherTimer debounce;
        private CancellationTokenSource active;
        private bool pending;
        private DialogueOverflowResult result;
        private TextDocument resultDocument;
        private object resultData;
        private string resultCodeName;

        internal DialogueOverflowColorizer(UndertaleCodeEditor owner, TextEditor editor)
        {
            this.owner = owner;
            this.editor = editor;
            debounce = new DispatcherTimer(DispatcherPriority.Background, editor.Dispatcher)
            {
                Interval = TimeSpan.FromMilliseconds(220)
            };
            debounce.Tick += async (_, _) => await AnalyzeAsync();
            editor.TextChanged += (_, _) => Invalidate();
            editor.DocumentChanged += (_, _) => Invalidate();
            editor.DataContextChanged += (_, _) => Invalidate();
            editor.Loaded += (_, _) =>
            {
                FlagDescriptionMetadata.Changed -= Invalidate;
                FlagDescriptionMetadata.Changed += Invalidate;
            };
            editor.Unloaded += (_, _) => FlagDescriptionMetadata.Changed -= Invalidate;
            editor.Loaded += (_, _) => Invalidate();
            editor.Unloaded += (_, _) => Invalidate();
            editor.IsVisibleChanged += (_, _) => Invalidate();
            Invalidate();
        }

        private bool CanAnalyze => Settings.Instance.FeatherDialogueOverflow && editor.IsLoaded &&
            editor.IsVisible && editor.Document != null && !editor.IsReadOnly &&
            ReferenceEquals(owner.displayed_data, mainWindow.Data) &&
            ReferenceEquals(owner.CurrentDecompiled, owner.DataContext);

        internal void Invalidate()
        {
            bool hadResult = result != null;
            result = null;
            resultDocument = null;
            resultData = null;
            resultCodeName = null;
            active?.Cancel();
            debounce.Stop();
            pending = CanAnalyze;
            if (pending)
                debounce.Start();
            if (hadResult && editor.IsVisible)
                editor.Dispatcher.BeginInvoke(new Action(() => editor.TextArea?.TextView?.Redraw()), DispatcherPriority.Background);
        }

        private async Task AnalyzeAsync()
        {
            debounce.Stop();
            if (!CanAnalyze)
            {
                pending = false;
                return;
            }
            if (active != null)
                return;
            if (!mainWindow.can_read_editor_metadata)
            {
                debounce.Start();
                return;
            }
            pending = false;
            var data = owner.displayed_data;
            if (!PlotDescriptionMetadata.SupportsPlotList(data))
                return;
            var document = editor.Document;
            var version = document.Version;
            string codeName = owner.CurrentDecompiled?.Name?.Content ?? string.Empty;
            string source = document.Text;
            var cancellation = new CancellationTokenSource();
            active = cancellation;
            try
            {
                var project = new DialogueFaceProjectCache();
                if (source.IndexOf("speaker", StringComparison.OrdinalIgnoreCase) >= 0 ||
                    source.IndexOf("facenext", StringComparison.OrdinalIgnoreCase) >= 0 ||
                    source.IndexOf("anyface_next", StringComparison.OrdinalIgnoreCase) >= 0)
                {
                    var current = GetDialogueFaceProjectCache(data, mainWindow.FilePath);
                    if (current != null)
                        foreach (var pair in current.SpeakerFaces)
                            project.SpeakerFaces.Add(pair.Key, pair.Value);
                }
                var analyzed = await Task.Run(() => AnalyzeDialogueOverflow(source, codeName, project, cancellation.Token), cancellation.Token);
                if (cancellation.IsCancellationRequested || !CanAnalyze)
                    return;
                if (!ReferenceEquals(document, editor.Document) || !ReferenceEquals(version, document.Version) || !ReferenceEquals(data, owner.displayed_data) ||
                    !string.Equals(codeName, owner.CurrentDecompiled?.Name?.Content ?? string.Empty, StringComparison.Ordinal))
                {
                    Invalidate();
                    return;
                }
                resultDocument = document;
                resultData = data;
                resultCodeName = codeName;
                result = analyzed;
                editor.TextArea?.TextView?.Redraw();
            }
            catch (OperationCanceledException) when (cancellation.IsCancellationRequested) { }
            catch (Exception ex)
            {
                error_log.Report(nameof(DialogueOverflowColorizer) + ": ", ex);
            }
            finally
            {
                active = null;
                cancellation.Dispose();
                if (pending && CanAnalyze && !debounce.IsEnabled)
                    debounce.Start();
            }
        }

        internal DialogueOverflowResult CurrentResult()
        {
            if (!CanAnalyze || !mainWindow.can_read_editor_metadata)
                return null;
            if (result != null && (!ReferenceEquals(resultDocument, editor.Document) ||
                !ReferenceEquals(resultData, owner.displayed_data) ||
                !string.Equals(resultCodeName, owner.CurrentDecompiled?.Name?.Content ?? string.Empty, StringComparison.Ordinal)))
                Invalidate();
            return result;
        }

        protected override void ColorizeLine(DocumentLine line)
        {
            var spans = CurrentResult()?.Spans;
            if (spans == null)
                return;
            int low = 0, high = spans.Count;
            while (low < high)
            {
                int middle = low + (high - low) / 2;
                if (spans[middle].End <= line.Offset)
                    low = middle + 1;
                else
                    high = middle;
            }
            for (int i = low; i < spans.Count && spans[i].Start < line.EndOffset; i++)
            {
                int start = Math.Max(line.Offset, spans[i].Start);
                int end = Math.Min(line.EndOffset, spans[i].End);
                if (start < end)
                    ChangeLinePart(start, end, element =>
                        element.TextRunProperties.SetForegroundBrush(DialogueOverflowBrush));
            }
        }
    }

    private static string GetDialogueOverflowMeter(TextEditor editor, int offset, out string header)
    {
        header = null;
        var meter = GetDialogueOverflowColorizer(editor)?.CurrentResult()?.MeterAt(offset);
        if (meter == null || meter.Lines.Count == 0)
            return null;
        header = "Dialogue overflow - " + meter.Remaining + (meter.Remaining == 1 ? " character left" : " characters left");
        string text = string.Join("\n", meter.Lines.Select((line, index) =>
            "Line " + (index + 1) + ": " + line.Used + "/" + line.Limit));
        return meter.Overflow > 0 ? text + "\nOverflow: +" + meter.Overflow : text;
    }

}
