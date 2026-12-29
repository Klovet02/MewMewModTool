using System;
using System.Collections;
using System.Collections.Generic;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Threading;
using UndertaleModLib;

namespace UndertaleModTool;

internal sealed class AssetBrowserSearch
{
    private readonly MainWindow main;
    private readonly DispatcherTimer timer;
    private TreeViewItem root;
    private UndertaleData data;
    private bool active;
    private bool root_was_expanded;
    private bool previous_smart;
    private bool previous_hierarchy;
    private readonly Dictionary<TreeViewItem, bool> previous_expansion = new();

    private static readonly HashSet<string> ignored_sections = new(StringComparer.OrdinalIgnoreCase)
    {
        "Strings",
        "Scripts",
        "Functions",
        "Variables",
        "Code locals",
        "Anonymous Code...",
        "Cleaned...",
        "Mewsrc..."
    };

    private static bool has_filtered_items(TreeViewItem item)
    {
        if (item?.ItemsSource is not IEnumerable source)
            return false;
        try
        {
            var enumerator = source.GetEnumerator();
            try
            {
                return enumerator.MoveNext();
            }
            finally
            {
                (enumerator as IDisposable)?.Dispose();
            }
        }
        catch
        {
            return false;
        }
    }

    internal AssetBrowserSearch(MainWindow main)
    {
        this.main = main;
        asset_browser_ui.ApplyGameMakerSearchBox(main.SearchBox, "Filter by name...");
        main.SearchBox.SetBinding(System.Windows.Controls.Primitives.TextBoxBase.CaretBrushProperty, new System.Windows.Data.Binding(nameof(Control.Foreground))
        {
            RelativeSource = System.Windows.Data.RelativeSource.Self
        });
        timer = new DispatcherTimer(DispatcherPriority.Background, main.Dispatcher)
        {
            Interval = TimeSpan.FromMilliseconds(120)
        };
        timer.Tick += (_, _) => refresh();
        main.Closed += (_, _) =>
        {
            timer.Stop();
            previous_expansion.Clear();
            root = null;
            data = null;
            active = false;
        };
    }

    internal void queue()
    {
        timer.Stop();
        string query = main.SearchBox.Text?.Trim() ?? "";
        if (Settings.Instance?.SmartResourceSearch != true || query.Length == 0)
            refresh();
        else
            timer.Start();
    }

    internal void refresh()
    {
        timer.Stop();
        var next_root = main.MainTree.Items.Count > 0 ? main.MainTree.Items[0] as TreeViewItem : null;
        var next_data = main.Data;
        bool smart = Settings.Instance?.SmartResourceSearch == true;
        bool hierarchy = Settings.Instance?.HierarchicalScripts == true && next_data?.IsYYC() == false;
        if (!ReferenceEquals(root, next_root) || !ReferenceEquals(data, next_data) ||
            previous_smart != smart || previous_hierarchy != hierarchy)
        {
            restore_search_expansion();
            root = next_root;
            data = next_data;
            previous_smart = smart;
            previous_hierarchy = hierarchy;
        }
        if (root == null || data == null)
            return;

        string query = main.SearchBox.Text?.Trim() ?? "";
        AssetCollections.RefreshNativeFolderSearch(main.MainTree, query);
        if (query.Length == 0 || (!smart && !hierarchy))
        {
            restore_search_expansion();
            return;
        }

        var sections = AssetBrowserOtherSection.sections(root)
            .Where(section => section.Visibility == Visibility.Visible &&
                (section.ItemsSource != null || AssetBrowserOtherSection.is_technical_section(section)) &&
                !AssetCollections.is_collection_section(section))
            .ToArray();

        if (!active)
        {
            root_was_expanded = root.IsExpanded;
            previous_expansion.Clear();
            active = true;
        }
        foreach (var section in previous_expansion.Keys.Where(section => !sections.Contains(section)).ToArray())
            previous_expansion.Remove(section);
        root.IsExpanded = true;
        foreach (var section in sections)
        {
            string name = section.Header as string ?? "";
            bool scripts = name.Equals("Scripts", StringComparison.OrdinalIgnoreCase);
            if (!smart && !scripts)
                continue;
            if (!previous_expansion.ContainsKey(section))
                previous_expansion[section] = section.IsExpanded;
            if (!AssetCollections.is_native_folder_section(main.MainTree, section) &&
                (ignored_sections.Contains(name) ||
                 AssetBrowserOtherSection.is_technical_section(section)) &&
                !(hierarchy && scripts))
            {
                section.IsExpanded = false;
                continue;
            }
            section.IsExpanded = has_filtered_items(section);
        }
    }

    internal void reset()
    {
        timer.Stop();
        restore_search_expansion();
        root = null;
        data = null;
    }

    private void restore_search_expansion()
    {
        if (!active)
            return;
        foreach (var pair in previous_expansion)
            pair.Key.IsExpanded = pair.Value;
        if (root != null)
            root.IsExpanded = root_was_expanded;
        previous_expansion.Clear();
        active = false;
    }
}
