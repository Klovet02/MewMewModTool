using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Threading.Tasks;
using System.Windows.Media;
using System.Windows.Threading;
using ICSharpCode.AvalonEdit;
using ICSharpCode.AvalonEdit.Document;
using ICSharpCode.AvalonEdit.Rendering;
using UndertaleModLib.Compiler;

namespace UndertaleModTool;

internal sealed class RainbowTransformer : DocumentColorizingTransformer
{
    private readonly TextEditor editor;
    private readonly DispatcherTimer timer;
    private List<GmlRainbow.Symbol> symbols = new();
    private GmlSourceSymbols.Snapshot source_symbols;
    private Dictionary<int, int> partners = new();
    private ITextSourceVersion source_version;
    internal GmlSourceSymbols.Snapshot current_source_symbols => ReferenceEquals(source_version, editor.Document.Version) ? source_symbols : null;
    internal int FindPartner(int offset) =>
        ReferenceEquals(source_version, editor.Document.Version) && partners.TryGetValue(offset, out int partner)
            ? partner : -1;
    private Brush[] palette;
    private Brush curly;
    private int generation;
    private bool active;

    internal RainbowTransformer(TextEditor editor)
    {
        this.editor = editor;
        timer = new DispatcherTimer(DispatcherPriority.Background, editor.Dispatcher) { Interval = TimeSpan.FromMilliseconds(220) };
        timer.Tick += remake;
        editor.Document.Changed += document_changed;
        editor.Loaded += (_, _) =>
        {
            active = true;
            refresh();
        };
        editor.Unloaded += (_, _) =>
        {
            active = false;
            generation++;
            timer.Stop();
            symbols.Clear();
            partners.Clear();
            source_symbols = null;
            source_version = null;
        };
        active = editor.IsLoaded;
        refresh();
    }

    internal void refresh()
    {
        var settings = Settings.Instance;
        palette =
        [
            NativeTheme.brush(NativeTheme.color(settings.ActiveRainbowBracketColor1, "#FFD75F")),
            NativeTheme.brush(NativeTheme.color(settings.ActiveRainbowBracketColor2, "#FF6FD8")),
            NativeTheme.brush(NativeTheme.color(settings.ActiveRainbowBracketColor3, "#5FD7FF")),
            NativeTheme.brush(NativeTheme.color(settings.ActiveRainbowBracketColor4, "#AF87FF"))
        ];
        curly = NativeTheme.brush(NativeTheme.color(settings.ActiveRainbowCurlyOnlyColor, "#FFD75F"));
        schedule();
    }

    private void document_changed(object sender, DocumentChangeEventArgs e)
    {
        int end = e.Offset + e.RemovalLength;
        int delta = e.InsertionLength - e.RemovalLength;
        int target = 0;
        for (int i = 0; i < symbols.Count; i++)
        {
            var symbol = symbols[i];
            if (symbol.Offset >= e.Offset && symbol.Offset < end)
                continue;
            if (symbol.Offset >= e.Offset)
                symbol = symbol with { Offset = symbol.Offset + delta };
            symbols[target++] = symbol;
        }
        if (target < symbols.Count)
            symbols.RemoveRange(target, symbols.Count - target);
        schedule();
    }

    private void schedule()
    {
        generation++;
        timer.Stop();
        if (!active)
            return;
        if (!Settings.Instance.RainbowBrackets && !Settings.Instance.RainbowTernaries)
        {
            symbols.Clear();
            editor.TextArea.TextView.Redraw();
        }
        timer.Start();
    }

    private async void remake(object sender, EventArgs e)
    {
        timer.Stop();
        if (!active)
            return;
        int request = generation;
        var document = editor.Document;
        var version = document.Version;
        string source = document.Text;
        var settings = Settings.Instance;
        bool brackets = settings.RainbowBrackets;
        bool curly_only = settings.RainbowBracketMode == "CurlyOnly";
        bool ternaries = settings.RainbowTernaries;
        try
        {
            var (map, snapshot, matched) = await Task.Run(() =>
            {
                var partner_map = new Dictionary<int, int>();
                return (GmlRainbow.color_map(source, brackets, curly_only, ternaries, partner_map), GmlSourceSymbols.analyze(source), partner_map);
            });
            if (!active || request != generation || !ReferenceEquals(document, editor.Document) ||
                !ReferenceEquals(version, document.Version))
                return;
            symbols = map;
            partners = matched;
            source_symbols = snapshot;
            source_version = version;
            editor.TextArea.TextView.Redraw();
        }
        catch (Exception error)
        {
            Debug.WriteLine(error);
        }
    }

    protected override void ColorizeLine(DocumentLine line)
    {
        int low = 0;
        int high = symbols.Count;
        while (low < high)
        {
            int mid = low + (high - low) / 2;
            if (symbols[mid].Offset < line.Offset)
                low = mid + 1;
            else
                high = mid;
        }
        for (int i = low; i < symbols.Count && symbols[i].Offset < line.EndOffset; i++)
        {
            var symbol = symbols[i];
            Brush brush = symbol.CurlyOnly ? curly : palette[symbol.Depth % palette.Length];
            ChangeLinePart(symbol.Offset, symbol.Offset + 1, element => element.TextRunProperties.SetForegroundBrush(brush));
        }
    }
}
