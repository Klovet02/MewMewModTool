using System;
using System.Collections.Generic;
using System.Collections.Specialized;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Runtime.CompilerServices;
using System.Text.Json;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using System.Windows.Documents;
using System.Text.RegularExpressions;
using UndertaleModTool;
using UndertaleModTool.Collaboration;

namespace UndertaleModTool;

internal sealed class HelpArticle
{
    public HelpArticle()
    {
    }
    public string Category
    {
        get; set;
    }
    public string Title
    {
        get; set;
    }
    public string Id
    {
        get; set;
    }
}

internal static class help_menu
{
    private static readonly object FolderTag = new();
    private static readonly object RootTag = new();
    private const string ResourcePrefix = "MewMew.Help.";
    private static readonly Lazy<HelpArticle[]> Articles = new(LoadArticles);
    private static readonly ConditionalWeakTable<TreeView, State> States = new();
    private static readonly ConditionalWeakTable<TreeViewItem, HeaderState> Headers = new();

    private sealed class HeaderState
    {
        public ImageSource Image;
        public string Size;
    }

    private sealed class State
    {
        internal MainWindow Main;
        internal TreeView Tree;
        internal TreeViewItem Root;
        internal TreeViewItem Help;
        internal TextBox Search;
        internal INotifyCollectionChanged ObservedItems;
        internal NotifyCollectionChangedEventHandler ItemsChanged;
        internal bool Queued;
        internal readonly Dictionary<TreeViewItem, bool> Expansion = new();
    }

    private static HelpArticle[] LoadArticles()
    {
        try
        {
            using var stream = typeof(help_menu).Assembly.GetManifestResourceStream(ResourcePrefix + "index.json");
            if (stream == null)
                return Array.Empty<HelpArticle>();
            var articles = JsonSerializer.Deserialize<HelpArticle[]>(stream) ?? Array.Empty<HelpArticle>();
            return articles.Where(article => article != null &&
                !string.IsNullOrWhiteSpace(article.Category) &&
                !string.IsNullOrWhiteSpace(article.Title) &&
                !string.IsNullOrWhiteSpace(article.Id) &&
                (PrivateConfiguration.PrivateMode ||
                    (!article.Id.Equals("collaboration", StringComparison.OrdinalIgnoreCase) &&
                        !article.Category.Equals("Collaboration", StringComparison.OrdinalIgnoreCase))) &&
                (PrivateConfiguration.IsOsmo ||
                    (!article.Id.Equals("pluck-and-restore", StringComparison.OrdinalIgnoreCase) &&
                        !article.Category.Equals("Pluck and Restore", StringComparison.OrdinalIgnoreCase))) &&
                help_files.path(Program.GetExecutableDirectory(), article.Id + ".md") != null).ToArray();
        }
        catch (Exception ex)
        {
            System.Diagnostics.Debug.WriteLine(ex);
            return Array.Empty<HelpArticle>();
        }
    }

    internal static bool IsHelpNode(TreeViewItem item) => item != null &&
        (ReferenceEquals(item.Tag, RootTag) || ReferenceEquals(item.Tag, FolderTag) || item.Tag is HelpArticle);

    internal static void RefreshHeader(TreeViewItem item)
    {
        if (!ReferenceEquals(item?.Tag, RootTag))
            return;
        var source = asset_browser_ui.GetGameMakerUiIcon("Help");
        var size = Settings.Instance.AssetBrowserIconSize;
        var state = Headers.GetValue(item, _ => new HeaderState());
        if (item.HeaderTemplate != null && ReferenceEquals(source, state.Image) && size == state.Size)
            return;
        item.HeaderTemplate = source == null
            ? asset_browser_ui.CreateGlyphSectionHeaderTemplate("?")
            : asset_browser_ui.make_section_header(source);
        state.Image = source;
        state.Size = size;
    }

    internal static void attach(object owner)
    {
        if (owner is not MainWindow main ||
            main.FindName("MainTree") is not TreeView tree ||
            main.FindName("DataEditor") is not ContentControl editor ||
            Articles.Value.Length == 0)
            return;

        var templateKey = new DataTemplateKey(typeof(HelpArticle));
        if (!editor.Resources.Contains(templateKey))
            editor.Resources.Add(templateKey, new DataTemplate(typeof(HelpArticle))
            {
                VisualTree = new FrameworkElementFactory(typeof(HelpArticleView))
            });

        if (!States.TryGetValue(tree, out var state))
        {
            state = new State { Main = main, Tree = tree, Search = main.FindName("SearchBox") as TextBox };
            States.Add(tree, state);
            if (tree.Items is INotifyCollectionChanged treeItems)
                treeItems.CollectionChanged += (_, _) => queue_check(state);
            tree.PreviewMouseLeftButtonDown += (_, e) =>
            {
                var item = Hit(e.OriginalSource as DependencyObject);
                if (e.ClickCount != 2 || !IsHelpNode(item))
                    return;
                e.Handled = true;
                if (item.Tag is HelpArticle article)
                    Open(main, article);
                else
                    item.IsExpanded = !item.IsExpanded;
            };
            tree.PreviewKeyUp += (_, e) =>
            {
                if (e.Key != Key.Enter || tree.SelectedItem is not TreeViewItem item || !IsHelpNode(item))
                    return;
                e.Handled = true;
                if (item.Tag is HelpArticle article)
                    Open(main, article);
                else
                    item.IsExpanded = !item.IsExpanded;
            };
            tree.PreviewDragOver += (_, e) =>
            {
                if (!IsHelpNode(Hit(e.OriginalSource as DependencyObject)))
                    return;
                e.Effects = DragDropEffects.None;
                e.Handled = true;
            };
            tree.PreviewDrop += (_, e) =>
            {
                if (IsHelpNode(Hit(e.OriginalSource as DependencyObject)))
                    e.Handled = true;
            };
            if (state.Search != null)
                state.Search.TextChanged += (_, _) => Filter(state);
            if (main is System.ComponentModel.INotifyPropertyChanged notifier)
                notifier.PropertyChanged += (_, e) =>
                {
                    if (e.PropertyName == "Data")
                        queue_check(state);
                };
        }
        init(state);
    }

    private static TreeViewItem Hit(DependencyObject node)
    {
        while (node != null)
        {
            if (node is TreeViewItem item)
                return item;
            node = node is Visual || node is System.Windows.Media.Media3D.Visual3D
                ? VisualTreeHelper.GetParent(node) : LogicalTreeHelper.GetParent(node);
        }
        return null;
    }

    private static void queue_check(State state)
    {
        if (state.Queued)
            return;
        state.Queued = true;
        state.Tree.Dispatcher.BeginInvoke(new Action(() =>
        {
            state.Queued = false;
            init(state);
        }), DispatcherPriority.Loaded);
    }

    private static void init(State state)
    {
        if (state.Tree.Items.Count == 0 || state.Tree.Items[0] is not TreeViewItem root)
            return;
        if (!ReferenceEquals(state.Root, root))
        {
            if (state.ObservedItems != null)
                state.ObservedItems.CollectionChanged -= state.ItemsChanged;
            state.Root = root;
            state.Help = null;
            state.Expansion.Clear();
            state.ObservedItems = root.Items as INotifyCollectionChanged;
            state.ItemsChanged = (_, _) => queue_check(state);
            if (state.ObservedItems != null)
                state.ObservedItems.CollectionChanged += state.ItemsChanged;
        }
        if (state.Help == null || !root.Items.Contains(state.Help))
        {
            state.Help = new TreeViewItem { Header = "Help", Tag = RootTag, DataContext = null };
            AssetBrowserTreeGuides.mark_folder(state.Help);
            foreach (var category in Articles.Value.GroupBy(article => article.Category))
            {
                var folder = new TreeViewItem
                {
                    Header = category.Key,
                    Tag = FolderTag,
                    HeaderTemplate = asset_browser_ui.make_collection_header()
                };
                AssetBrowserTreeGuides.mark_folder(folder);
                foreach (var article in category)
                    folder.Items.Add(new TreeViewItem { Header = article.Title, Tag = article });
                state.Help.Items.Add(folder);
            }
            root.Items.Insert(0, state.Help);
            Filter(state);
        }
        else if (root.Items.IndexOf(state.Help) != 0)
        {
            root.Items.Remove(state.Help);
            root.Items.Insert(0, state.Help);
        }
        RefreshHeader(state.Help);
        AssetBrowserTreeGuides.refresh(state.Tree);
    }

    private static void Filter(State state)
    {
        if (state.Help == null)
            return;
        string query = state.Search?.Text?.Trim() ?? string.Empty;
        if (query.Length == 0)
        {
            state.Help.Visibility = Visibility.Visible;
            foreach (TreeViewItem folder in state.Help.Items)
            {
                folder.Visibility = Visibility.Visible;
                foreach (TreeViewItem leaf in folder.Items)
                    leaf.Visibility = Visibility.Visible;
            }
            foreach (var pair in state.Expansion)
                pair.Key.IsExpanded = pair.Value;
            state.Expansion.Clear();
            AssetBrowserTreeGuides.refresh(state.Tree);
            return;
        }

        if (state.Expansion.Count == 0)
        {
            state.Expansion[state.Help] = state.Help.IsExpanded;
            foreach (TreeViewItem folder in state.Help.Items)
                state.Expansion[folder] = folder.IsExpanded;
        }
        bool all = "Help".Contains(query, StringComparison.OrdinalIgnoreCase);
        bool any = false;
        foreach (TreeViewItem folder in state.Help.Items)
        {
            bool categoryMatch = all || folder.Header.ToString().Contains(query, StringComparison.OrdinalIgnoreCase);
            bool matches = false;
            foreach (TreeViewItem leaf in folder.Items)
            {
                bool match = categoryMatch || leaf.Header.ToString().Contains(query, StringComparison.OrdinalIgnoreCase);
                leaf.Visibility = match ? Visibility.Visible : Visibility.Collapsed;
                matches |= match;
            }
            folder.Visibility = matches ? Visibility.Visible : Visibility.Collapsed;
            folder.IsExpanded = matches;
            any |= matches;
        }
        state.Help.Visibility = Visibility.Visible;
        state.Help.IsExpanded = any;
        if (any && state.Root != null)
            state.Root.IsExpanded = true;
        AssetBrowserTreeGuides.refresh(state.Tree);
    }

    internal static void OpenById(string id)
    {
        if (Application.Current?.MainWindow is MainWindow main &&
            Articles.Value.FirstOrDefault(article => article.Id == id) is HelpArticle article)
            Open(main, article);
    }

    private static void Open(MainWindow main, HelpArticle article)
    {
        try
        {
            var existing = main.Tabs.FirstOrDefault(tab => ReferenceEquals(tab.CurrentObject, article));
            if (existing != null && main.FindName("TabController") is TabControl tabs)
            {
                tabs.SelectedIndex = main.Tabs.IndexOf(existing);
                return;
            }
            main.OpenInTab(article, true, "Help - " + article.Title);
        }
        catch (Exception ex)
        {
            System.Diagnostics.Debug.WriteLine(ex);
        }
    }

    internal static BitmapSource LoadImage(string filename)
    {
        string path = help_files.path(Program.GetExecutableDirectory(), filename);
        if (path == null || !filename.EndsWith(".png", StringComparison.OrdinalIgnoreCase))
            return null;
        try
        {
            using var stream = File.Open(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
            var image = new BitmapImage();
            image.BeginInit();
            image.CacheOption = BitmapCacheOption.OnLoad;
            image.StreamSource = stream;
            image.EndInit();
            image.Freeze();
            return image;
        }
        catch (Exception ex)
        {
            System.Diagnostics.Debug.WriteLine(ex);
            return null;
        }
    }
}

public sealed class HelpArticleView : UserControl
{
    private static readonly Regex Inline = new(@"\[([^\]]+)\]\(([^)]+)\)|\*\*([^*]+)\*\*|`([^`]+)`", RegexOptions.Compiled);
    private static readonly Regex ImageLine = new(@"^!\[([^\]]*)\]\(([^)]+)\)$", RegexOptions.Compiled);

    public HelpArticleView()
    {
        HorizontalContentAlignment = HorizontalAlignment.Stretch;
        VerticalContentAlignment = VerticalAlignment.Stretch;
        Background = NativeWelcomeAppearance.help_background();
        RenderOptions.SetBitmapScalingMode(this, BitmapScalingMode.NearestNeighbor);
        DataContextChanged += (_, e) => Render(e.NewValue as HelpArticle);
        Loaded += (_, _) => Render(DataContext as HelpArticle);
    }

    private void Render(HelpArticle article)
    {
        if (article == null)
        {
            Content = null;
            return;
        }
        var panel = new StackPanel
        {
            MaxWidth = 920,
            Margin = new Thickness(18, 10, 18, 24),
            HorizontalAlignment = HorizontalAlignment.Left
        };
        panel.SetResourceReference(TextElement.ForegroundProperty, SystemColors.ControlTextBrushKey);
        panel.Children.Add(Text(article.Category, 13, false));
        panel.Children.Add(Text(article.Title, 28, true));
        panel.Children.Add(new Separator { Margin = new Thickness(0, 3, 0, 12) });

        string body = help_files.read(Program.GetExecutableDirectory(), article.Id);
        if (body == null)
        {
            panel.Children.Add(Text("This Help article could not be loaded.", 16, true));
            panel.Children.Add(Text("assets/help/" + article.Id + ".md", 13, false));
            var sprite = NativeWelcomeAppearance.missing_help_image();
            panel.Children.Add(new Image
            {
                Source = sprite,
                Width = sprite.PixelWidth * 4.0,
                Height = sprite.PixelHeight * 4.0,
                Stretch = Stretch.Uniform,
                HorizontalAlignment = HorizontalAlignment.Left,
                Margin = new Thickness(0, 12, 0, 12)
            });
            var retry = new ButtonDark { Content = "Retry", HorizontalAlignment = HorizontalAlignment.Left, Padding = new Thickness(12, 4, 12, 4) };
            retry.Click += (_, _) => Render(article);
            panel.Children.Add(retry);
            Content = panel;
            return;
        }

        bool syntaxGuide = article.Id == "gml-syntax-colors";
        string exampleHeading = null;
        var sectionHeadings = new Dictionary<string, TextBlock>(StringComparer.Ordinal);
        if (syntaxGuide)
        {
            var navigation = new TextBlock { Margin = new Thickness(0, 0, 0, 12), TextWrapping = TextWrapping.Wrap };
            foreach (string section in new[] { "Color Reference", "Contextual Coloring", "Troubleshooting" })
            {
                if (navigation.Inlines.Count > 0)
                    navigation.Inlines.Add(new Run("   :   "));
                var link = new Hyperlink(new Run(section));
                link.Click += (_, _) =>
                {
                    if (sectionHeadings.TryGetValue(section, out TextBlock heading))
                        heading.BringIntoView();
                };
                navigation.Inlines.Add(link);
            }
            panel.Children.Add(navigation);
        }
        string[] lines = body.Replace("\r\n", "\n").Split('\n');
        for (int i = 0; i < lines.Length; i++)
        {
            string line = lines[i].TrimEnd();
            if (string.IsNullOrWhiteSpace(line))
                continue;
            if (line.StartsWith("```", StringComparison.Ordinal))
            {
                var code = new List<string>();
                while (++i < lines.Length && !lines[i].StartsWith("```", StringComparison.Ordinal))
                    code.Add(lines[i]);
                if (line.Equals("```gml-compare", StringComparison.OrdinalIgnoreCase) &&
                    render_code_diff(code, out FrameworkElement comparison))
                    panel.Children.Add(comparison);
                else
                    panel.Children.Add(RenderCode(code, line.Equals("```gml", StringComparison.OrdinalIgnoreCase),
                        syntaxGuide ? exampleHeading : null));
                continue;
            }
            if (line.StartsWith("|", StringComparison.Ordinal))
            {
                var rows = new List<string[]>();
                bool hasHeader = false;
                while (i < lines.Length && lines[i].TrimStart().StartsWith("|", StringComparison.Ordinal))
                {
                    var cells = Regex.Split(lines[i].Trim().Trim('|'), @"(?<!\\)\|")
                        .Select(cell => cell.Trim().Replace(@"\|", "|")).ToArray();
                    if (cells.All(cell => Regex.IsMatch(cell, "^:?-{3,}:?$")))
                        hasHeader |= rows.Count == 1;
                    else
                        rows.Add(cells);
                    i++;
                }
                i--;
                if (rows.Count == 0)
                    continue;
                var grid = new Grid { Margin = new Thickness(0, 0, 0, 12) };
                for (int col = 0; col < rows.Max(row => row.Length); col++)
                    grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
                for (int row = 0; row < rows.Count; row++)
                {
                    grid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
                    for (int col = 0; col < rows[row].Length; col++)
                    {
                        var cell = new Border { BorderThickness = new Thickness(0, 0, 0, 1), Padding = new Thickness(6) };
                        cell.SetResourceReference(Border.BorderBrushProperty, SystemColors.ControlDarkBrushKey);
                        cell.Child = Text(rows[row][col], 14, hasHeader && row == 0);
                        Grid.SetRow(cell, row);
                        Grid.SetColumn(cell, col);
                        grid.Children.Add(cell);
                    }
                }
                panel.Children.Add(grid);
                continue;
            }
            var match = ImageLine.Match(line);
            if (match.Success)
            {
                var source = help_menu.LoadImage(match.Groups[2].Value);
                if (source != null)
                {
                    var image = new Image
                    {
                        Source = source,
                        Stretch = Stretch.Uniform,
                        MaxWidth = 840,
                        HorizontalAlignment = HorizontalAlignment.Left,
                        Margin = new Thickness(0, 4, 0, 8),
                        Cursor = Cursors.Hand
                    };
                    string caption = match.Groups[1].Value;
                    image.MouseLeftButtonUp += (_, e) =>
                    {
                        e.Handled = true;
                        OpenImage(image, source, caption);
                    };
                    panel.Children.Add(image);
                    if (match.Groups[1].Length > 0)
                        panel.Children.Add(Text(match.Groups[1].Value, 12, false));
                    continue;
                }
            }
            if (syntaxGuide && line.Equals("# " + article.Title, StringComparison.Ordinal))
                continue;
            if (line.StartsWith("## ", StringComparison.Ordinal))
            {
                var heading = Text(line.Substring(3), 20, true);
                if (syntaxGuide)
                    sectionHeadings[line.Substring(3)] = heading;
                panel.Children.Add(heading);
            }
            else if (line.StartsWith("### ", StringComparison.Ordinal))
            {
                exampleHeading = line.Substring(4);
                panel.Children.Add(Text(exampleHeading, 17, true));
            }
            else if (line.StartsWith("- ", StringComparison.Ordinal))
                panel.Children.Add(Text("•  " + line.Substring(2), 14, false));
            else
                panel.Children.Add(Text(line, 14, false));
        }
        if (article.Id == "collaboration")
        {
            panel.Children.Add(Text("Icon guide", 20, true));
            foreach (ResourceFlags flag in new[] { ResourceFlags.Incoming, ResourceFlags.Conflict,
                ResourceFlags.Added, ResourceFlags.Modified, ResourceFlags.ReadyToPush })
            {
                var row = new StackPanel { Orientation = Orientation.Horizontal,
                    Margin = new Thickness(0, 2, 0, 2) };
                row.Children.Add(new TextBlock
                {
                    Text = ResourceStatus.Marker(flag),
                    Foreground = AssetBrowserCollaborationStatus.MarkerBrush(flag),
                    FontSize = 16,
                    FontWeight = FontWeights.Bold,
                    Width = 26,
                    VerticalAlignment = VerticalAlignment.Center
                });
                row.Children.Add(Text(ResourceStatus.Description(flag), 14, false));
                panel.Children.Add(row);
            }
        }
        Content = panel;
    }

    private static void OpenImage(FrameworkElement origin, BitmapSource source, string caption)
    {
        var work = SystemParameters.WorkArea;
        var image = new Image
        {
            Source = source,
            Stretch = Stretch.None,
            Width = source.PixelWidth,
            Height = source.PixelHeight,
            HorizontalAlignment = HorizontalAlignment.Left,
            VerticalAlignment = VerticalAlignment.Top
        };
        RenderOptions.SetBitmapScalingMode(image, BitmapScalingMode.NearestNeighbor);
        var viewer = new ScrollViewer
        {
            Content = image,
            HorizontalScrollBarVisibility = ScrollBarVisibility.Auto,
            VerticalScrollBarVisibility = ScrollBarVisibility.Auto
        };
        var window = new Window
        {
            Title = caption,
            Owner = Window.GetWindow(origin),
            Width = Math.Min(work.Width * 0.95, Math.Max(300, source.PixelWidth + 44)),
            Height = Math.Min(work.Height * 0.95, Math.Max(200, source.PixelHeight + 70)),
            WindowStartupLocation = WindowStartupLocation.CenterOwner,
            ShowInTaskbar = false,
            Content = viewer
        };
        window.SetResourceReference(Control.BackgroundProperty, SystemColors.WindowBrushKey);
        window.PreviewKeyDown += (_, e) =>
        {
            if (e.Key == Key.Escape)
                window.Close();
        };
        window.ShowDialog();
    }

    private static bool render_code_diff(List<string> code, out FrameworkElement comparison)
    {
        comparison = null;
        int separator = code.IndexOf("---");
        if (separator < 2 || separator >= code.Count - 2)
            return false;

        var grid = new Grid { Margin = new Thickness(0, 2, 0, 0) };
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(12) });
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        var left = new StackPanel();
        left.Children.Add(Text(code[0], 14, true));
        left.Children.Add(RenderCode(code.GetRange(1, separator - 1), true));
        var right = new StackPanel();
        right.Children.Add(Text(code[separator + 1], 14, true));
        right.Children.Add(RenderCode(code.GetRange(separator + 2, code.Count - separator - 2), true));
        Grid.SetColumn(right, 2);
        grid.Children.Add(left);
        grid.Children.Add(right);
        comparison = grid;
        return true;
    }

    private static FrameworkElement RenderCode(List<string> code, bool gml, string exampleHeading = null)
    {
        var palette = NativeTheme.current(Settings.Instance);
        var normal = new SolidColorBrush(palette.EditorText);
        var text = new TextBlock
        {
            FontFamily = new FontFamily("Consolas"),
            FontSize = 13,
            Foreground = normal,
            TextWrapping = TextWrapping.NoWrap,
            Padding = new Thickness(9)
        };
        string source = string.Join("\n", code);
        var exampleColors = gml && exampleHeading != null
            ? HelpGmlExampleColors.make(source, exampleHeading) : null;
        int lineNumberWidth = code.Count.ToString().Length;
        void AppendCode(int start, int end, Brush foreground = null, FontWeight? weight = null, FontStyle? style = null)
        {
            while (start < end)
            {
                Brush chosen = exampleColors != null && exampleColors.TryGetValue(start, out Brush mapped)
                    ? mapped : foreground ?? normal;
                int stop = start + 1;
                while (stop < end)
                {
                    Brush next = exampleColors != null && exampleColors.TryGetValue(stop, out Brush nextMapped)
                        ? nextMapped : foreground ?? normal;
                    if (!ReferenceEquals(chosen, next))
                        break;
                    stop++;
                }
                var run = new Run(source.Substring(start, stop - start)) { Foreground = chosen };
                if (weight.HasValue)
                    run.FontWeight = weight.Value;
                if (style.HasValue)
                    run.FontStyle = style.Value;
                text.Inlines.Add(run);
                start = stop;
            }
        }
        try
        {
            var definition = gml ? GitCollaborationWindow.make_gml_highlight() : null;
            if (definition == null)
                text.Inlines.Add(new Run(source));
            else
            {
                var document = new ICSharpCode.AvalonEdit.Document.TextDocument(source);
                using var highlighter = new ICSharpCode.AvalonEdit.Highlighting.DocumentHighlighter(document, definition);
                foreach (var line in document.Lines)
                {
                    if (line.LineNumber > 1)
                        text.Inlines.Add(new LineBreak());
                    if (exampleColors != null)
                        text.Inlines.Add(new Run(line.LineNumber.ToString().PadLeft(lineNumberWidth) + "  ")
                        {
                            Foreground = new SolidColorBrush(palette.EditorLineNumbers)
                        });
                    int end = line.EndOffset;
                    int pos = line.Offset;
                    var highlighted = highlighter.HighlightLine(line.LineNumber);
                    foreach (var section in highlighted.Sections.OrderBy(section => section.Offset))
                    {
                        int start = Math.Max(pos, Math.Min(end, section.Offset));
                        int stop = Math.Max(start, Math.Min(end, section.Offset + section.Length));
                        if (start > pos)
                            AppendCode(pos, start);
                        if (stop > start)
                            AppendCode(start, stop, section.Color?.Foreground?.GetBrush(null),
                                section.Color?.FontWeight, section.Color?.FontStyle);
                        pos = stop;
                    }
                    if (pos < end)
                        AppendCode(pos, end);
                }
            }
        }
        catch (Exception ex)
        {
            System.Diagnostics.Debug.WriteLine(ex);
            text.Inlines.Clear();
            text.Inlines.Add(new Run(source));
        }
        return new Border
        {
            Background = new SolidColorBrush(palette.EditorBackground),
            BorderBrush = new SolidColorBrush(palette.Border),
            BorderThickness = new Thickness(1),
            Margin = new Thickness(0, 2, 0, 12),
            Child = new ScrollViewer
            {
                HorizontalScrollBarVisibility = ScrollBarVisibility.Auto,
                VerticalScrollBarVisibility = ScrollBarVisibility.Disabled,
                Content = text
            }
        };
    }

    private static TextBlock Text(string text, double size, bool bold)
    {
        var block = new TextBlock
        {
            FontSize = size,
            FontWeight = bold ? FontWeights.SemiBold : FontWeights.Normal,
            TextWrapping = TextWrapping.Wrap,
            Margin = new Thickness(0, 2, 0, 8),
            MaxWidth = 860
        };
        int pos = 0;
        foreach (Match match in Inline.Matches(text))
        {
            if (match.Index > pos)
                block.Inlines.Add(new Run(text.Substring(pos, match.Index - pos)));
            if (match.Groups[1].Success)
            {
                string id = match.Groups[2].Value;
                if ((!PrivateConfiguration.PrivateMode && id.Equals("collaboration", StringComparison.OrdinalIgnoreCase)) ||
                    (!PrivateConfiguration.IsOsmo && id.Equals("pluck-and-restore", StringComparison.OrdinalIgnoreCase)))
                {
                    block.Inlines.Add(new Run(match.Groups[1].Value));
                    pos = match.Index + match.Length;
                    continue;
                }
                var link = new Hyperlink(new Run(match.Groups[1].Value));
                link.Click += (_, _) =>
                {
                    if (id == "https://manual.gamemaker.io/monthly/en/")
                    {
                        try
                        {
                            System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo
                            {
                                FileName = id,
                                UseShellExecute = true
                            });
                        }
                        catch (Exception ex)
                        {
                            System.Diagnostics.Debug.WriteLine(ex);
                        }
                    }
                    else
                        help_menu.OpenById(id);
                };
                block.Inlines.Add(link);
            }
            else if (match.Groups[3].Success)
                block.Inlines.Add(new Bold(new Run(match.Groups[3].Value)));
            else
                block.Inlines.Add(new Run(match.Groups[4].Value) { FontFamily = new FontFamily("Consolas") });
            pos = match.Index + match.Length;
        }
        if (pos < text.Length)
            block.Inlines.Add(new Run(text.Substring(pos)));
        return block;
    }
}
