using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.Collections.Specialized;
using System.Linq;
using System.Runtime.CompilerServices;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Data;
using System.Windows.Media;
using System.Windows.Threading;
using UndertaleModLib;
using UndertaleModLib.Models;

namespace UndertaleModTool;

internal static class tech_tree
{
    private sealed class State
    {
        public UndertaleData Data;
        public TreeView Tree;
        public TreeViewItem Root;
        public TreeViewItem CodeSection;
        public TreeViewItem AnonymousSection;
        public TreeViewItem ScriptsSection;
        public CollectionViewSource CodeSource;
        public CollectionViewSource AnonymousSource;
        public CollectionViewSource ScriptsSource;
        public ScriptHierarchyGrouping<UndertaleCode, UndertaleScript> ScriptHierarchy;
        public bool ScriptHierarchyActive;
        public int ScriptHierarchyScriptCount = -1;
        public readonly ConditionalWeakTable<UndertaleCode, ObservableCollection<UndertaleCode>> ScriptChildren = new();
        public INotifyCollectionChanged ObservedScriptCode;
        public INotifyCollectionChanged ObservedScripts;
        public NotifyCollectionChangedEventHandler ScriptChanged;
        public bool ScriptRefreshQueued;
        public ResourceListTreeViewItem ScriptTemplateOwner;
        public DataTemplate OriginalScriptTemplate;
        public Style OriginalScriptItemStyle;
        public object StringData;
        public TreeViewItem StringRoot;
        public TreeViewItem StringsSection;
        public TreeViewItem MewMewSourceSection;
        public TreeViewItem CleanedSection;
        public TreeViewItem CleanedStringsSection;
        public TreeViewItem CleanedFunctionsSection;
        public TreeViewItem CleanedScriptsSection;
        public CollectionViewSource StringsSource;
        public CollectionViewSource MewMewSourceStringSource;
        public CollectionViewSource EmptyStringSource;
        public CollectionViewSource CleanedFunctionSource;
        public CollectionViewSource CleanedScriptSource;
        public TextBox SearchBox;
        public readonly Dictionary<TreeViewItem, BindingBase> OriginalBindings = new();
    }

    private static readonly ConditionalWeakTable<TreeView, State> States = new();

    private static bool IsGeneratedInternalScriptName(string name)
    {
        return !string.IsNullOrEmpty(name) &&
               (name.StartsWith("gml_Script_anon_", StringComparison.OrdinalIgnoreCase) ||
                name.StartsWith("gml_Script____struct___", StringComparison.OrdinalIgnoreCase));
    }

    private static bool IsAnonymousCodeResource(object raw)
    {
        return raw is UndertaleCode code && IsGeneratedInternalScriptName(code.Name?.Content);
    }

    private static bool is_internal_script(object raw)
    {
        return raw is UndertaleScript script && IsGeneratedInternalScriptName(script.Name?.Content);
    }

    private static bool IsMewMewSourceString(object raw)
    {
        if (raw is not UndertaleString value)
            return false;
        string text = value.Content;
        return !string.IsNullOrEmpty(text) &&
               (text.StartsWith("mewsrc:1:", StringComparison.Ordinal) ||
                text.StartsWith("mewsrc:2:", StringComparison.Ordinal));
    }

    private static bool IsEmptyStringResource(object raw) =>
        raw is UndertaleString value && string.IsNullOrEmpty(value.Content);

    private static bool IsCleanedFunctionResource(object raw) =>
        raw is UndertaleFunction function && string.IsNullOrEmpty(function.Name?.Content);

    private static bool IsCleanedScriptResource(object raw) =>
        raw is UndertaleScript script && string.IsNullOrEmpty(script.Name?.Content);

    private static bool TechnicalTreeFilterMatches(object raw, TextBox searchBox)
    {
        string query = searchBox?.Text?.Trim() ?? string.Empty;
        if (query.Length == 0)
            return true;
        string name = raw switch
        {
            UndertaleNamedResource named => named.Name?.Content ?? string.Empty,
            _ => raw?.ToString() ?? string.Empty
        };
        return name.IndexOf(query, StringComparison.OrdinalIgnoreCase) >= 0;
    }

    internal static void init(MainWindow main)
    {
        if (main.Data == null || main.Data.IsYYC() || main.MainTree.Items.Count == 0 ||
            main.MainTree.Items[0] is not TreeViewItem root)
            return;
        var state = States.GetValue(main.MainTree, _ => new State());
        if (state.Data != null && !ReferenceEquals(state.Data, main.Data))
        {
            Remove(main);
            state = States.GetValue(main.MainTree, _ => new State());
        }
        state.Tree = main.MainTree;
        state.SearchBox = main.SearchBox;
        string SectionName(TreeViewItem section) => section.Header as string ?? "";
        attach_string_sections(main.Data, root, state, SectionName);
        attach_script_section(main.Data, root, state, SectionName);
        attach_vm(main.Data, root, state, SectionName,
            item => asset_browser_ui.ApplySectionIcons(item, SectionName));
        ObserveScriptHierarchy(main, state);
    }

    internal static void Remove(MainWindow main)
    {
        if (!States.TryGetValue(main.MainTree, out State state))
            return;
        if (state.ScriptChanged != null)
        {
            if (state.ObservedScriptCode != null)
                state.ObservedScriptCode.CollectionChanged -= state.ScriptChanged;
            if (state.ObservedScripts != null)
                state.ObservedScripts.CollectionChanged -= state.ScriptChanged;
        }
        if (state.ScriptTemplateOwner != null)
        {
            AssetBrowserTreeGuides.mark_script_hierarchy(state.ScriptTemplateOwner, false);
            ConfigureScriptHierarchyTemplate(state, state.ScriptTemplateOwner, false);
        }
        if (state.AnonymousSection != null)
            AssetBrowserOtherSection.remove_section(state.Root, state.AnonymousSection);
        RemoveStringSections(state);
        foreach (var pair in state.OriginalBindings)
        {
            if (pair.Value != null)
                BindingOperations.SetBinding(pair.Key, ItemsControl.ItemsSourceProperty, pair.Value);
            else
                pair.Key.ItemsSource = null;
        }
        States.Remove(main.MainTree);
    }

    internal static void RefreshViews(MainWindow main)
    {
        if (!States.TryGetValue(main.MainTree, out State state))
            return;
        RefreshScriptHierarchy(main, state, false);
        foreach (var source in new[] { state.ScriptsSource, state.CodeSource, state.AnonymousSource,
            state.StringsSource, state.MewMewSourceStringSource, state.EmptyStringSource,
            state.CleanedFunctionSource, state.CleanedScriptSource })
            source?.View?.Refresh();
    }

    private static void ObserveScriptHierarchy(MainWindow main, State state)
    {
        if (state.ScriptChanged != null)
            return;

        state.ScriptChanged = (_, _) =>
        {
            if (state.ScriptRefreshQueued || !state.ScriptHierarchyActive)
                return;
            state.ScriptRefreshQueued = true;
            state.Tree.Dispatcher.BeginInvoke(new Action(() =>
            {
                state.ScriptRefreshQueued = false;
                if (States.TryGetValue(main.MainTree, out State current) && ReferenceEquals(current, state) &&
                    ReferenceEquals(main.Data, state.Data))
                    RefreshScriptHierarchy(main, state, true);
            }), DispatcherPriority.DataBind);
        };
        state.ObservedScriptCode = state.Data?.Code as INotifyCollectionChanged;
        state.ObservedScripts = state.Data?.Scripts as INotifyCollectionChanged;
        if (state.ObservedScriptCode != null)
            state.ObservedScriptCode.CollectionChanged += state.ScriptChanged;
        if (state.ObservedScripts != null)
            state.ObservedScripts.CollectionChanged += state.ScriptChanged;
    }

    internal static void RefreshScriptHierarchy(MainWindow main, UndertaleData data)
    {
        if (ReferenceEquals(main.Data, data) && States.TryGetValue(main.MainTree, out State state))
            RefreshScriptHierarchy(main, state, false);
    }

    private static void RefreshScriptHierarchy(MainWindow main, State state, bool structureChanged)
    {
        if (!state.ScriptHierarchyActive || !ReferenceEquals(main.Data, state.Data) ||
            state.Data?.Scripts == null)
            return;

        bool filterChanged = false;
        if (structureChanged || state.ScriptHierarchyScriptCount != state.Data.Scripts.Count)
        {
            var previous = state.ScriptHierarchy;
            var next = make_script_tree(state.Data);
            filterChanged = previous.ContainerCount != next.ContainerCount ||
                state.Data.Scripts.Any(script => previous.Shows(script) != next.Shows(script));
            state.ScriptHierarchy = next;
            state.ScriptHierarchyScriptCount = state.Data.Scripts.Count;
        }

        bool childrenChanged = false;
        foreach (var entry in state.ScriptChildren.ToArray())
            childrenChanged |= script_tree.VisibleChildren(entry.Key.ChildEntries, entry.Value);

        bool searching = !string.IsNullOrWhiteSpace(state.SearchBox?.Text);
        if (filterChanged || (searching && (structureChanged || childrenChanged)))
        {
            state.ScriptsSource?.View.Refresh();
            state.CodeSource?.View.Refresh();
            if (searching)
                main.refresh_asset_search();
        }

        if (childrenChanged || filterChanged)
            AssetBrowserTreeGuides.refresh(state.Tree);
    }

    internal static object SelectOpenTarget(MainWindow main, object resource)
    {
        if (resource is UndertaleScript script && script.Code != null &&
            States.TryGetValue(main.MainTree, out State state) && state.ScriptHierarchyActive &&
            state.ScriptHierarchy?.Shows(script) == true)
            return RootScriptCode(script.Code);
        return resource;
    }

    private static void attach_string_sections(
        UndertaleData data, TreeViewItem root, State state,
        Func<TreeViewItem, string> getResourceSectionName)
    {
        if (data?.Strings == null || root == null)
            return;

        if (ReferenceEquals(state.StringData, data) &&
            ReferenceEquals(state.StringRoot, root) &&
            state.StringsSection != null &&
            state.MewMewSourceSection != null &&
            state.CleanedSection != null)
            return;

        RemoveStringSections(state);

        int stringIndex;
        TreeViewItem stringsSection = FindSection(
            root, getResourceSectionName, "Strings", out stringIndex);
        if (stringsSection == null)
            return;

        var normalSource = new CollectionViewSource { Source = data.Strings };
        var mewSource = new CollectionViewSource { Source = data.Strings };
        var emptySource = new CollectionViewSource { Source = data.Strings };
        var cleanedFunctionSource = new CollectionViewSource { Source = data.Functions };
        var cleanedScriptSource = new CollectionViewSource { Source = data.Scripts };

        normalSource.Filter += (_, e) => e.Accepted =
            !IsMewMewSourceString(e.Item) &&
            !IsEmptyStringResource(e.Item) &&
            TechnicalTreeFilterMatches(e.Item, state.SearchBox);
        mewSource.Filter += (_, e) => e.Accepted =
            IsMewMewSourceString(e.Item) &&
            TechnicalTreeFilterMatches(e.Item, state.SearchBox);
        emptySource.Filter += (_, e) => e.Accepted =
            IsEmptyStringResource(e.Item) &&
            TechnicalTreeFilterMatches(e.Item, state.SearchBox);
        cleanedFunctionSource.Filter += (_, e) => e.Accepted =
            IsCleanedFunctionResource(e.Item) &&
            TechnicalTreeFilterMatches(e.Item, state.SearchBox);
        cleanedScriptSource.Filter += (_, e) => e.Accepted =
            IsCleanedScriptResource(e.Item) &&
            TechnicalTreeFilterMatches(e.Item, state.SearchBox);

        state.OriginalBindings[stringsSection] = BindingOperations.GetBindingBase(stringsSection, ItemsControl.ItemsSourceProperty);
        stringsSection.ItemsSource = normalSource.View;

        var mewSection = new TreeViewItem
        {
            Header = "Mewsrc...",
            ItemsSource = mewSource.View,
            IsExpanded = false,
            Tag = "MewMewSourceStrings"
        };
        var cleanedSection = new TreeViewItem
        {
            Header = "Cleaned...",
            IsExpanded = false,
            Tag = "MewMewCleanedResources"
        };
        var cleanedStringsSection = new TreeViewItem
        {
            Header = "Cleaned Strings...",
            ItemsSource = emptySource.View,
            IsExpanded = false,
            Tag = "MewMewEmptyStrings"
        };
        var cleanedFunctionsSection = new TreeViewItem
        {
            Header = "Cleaned Functions...",
            ItemsSource = cleanedFunctionSource.View,
            IsExpanded = false,
            Tag = "MewMewCleanedFunctions"
        };
        var cleanedScriptsSection = new TreeViewItem
        {
            Header = "Cleaned Scripts...",
            ItemsSource = cleanedScriptSource.View,
            IsExpanded = false,
            Tag = "MewMewCleanedScripts"
        };
        cleanedSection.Items.Add(cleanedStringsSection);
        cleanedSection.Items.Add(cleanedFunctionsSection);
        cleanedSection.Items.Add(cleanedScriptsSection);

        mewSection.SetResourceReference(Control.ForegroundProperty,
            SystemColors.GrayTextBrushKey);
        cleanedSection.SetResourceReference(Control.ForegroundProperty,
            SystemColors.GrayTextBrushKey);
        cleanedStringsSection.SetResourceReference(Control.ForegroundProperty,
            SystemColors.GrayTextBrushKey);
        cleanedFunctionsSection.SetResourceReference(Control.ForegroundProperty,
            SystemColors.GrayTextBrushKey);
        cleanedScriptsSection.SetResourceReference(Control.ForegroundProperty,
            SystemColors.GrayTextBrushKey);

        DataTemplate stringTemplate = (stringsSection as ResourceListTreeViewItem)?.DefaultItemTemplate ?? stringsSection.ItemTemplate;
        if (stringTemplate != null)
            mewSection.ItemTemplate = stringTemplate;

        var emptyStringText = new FrameworkElementFactory(typeof(TextBlock));
        emptyStringText.SetValue(TextBlock.TextProperty, "(empty string)");
        cleanedStringsSection.ItemTemplate = new DataTemplate { VisualTree = emptyStringText };

        var functionPanel = new FrameworkElementFactory(typeof(StackPanel));
        functionPanel.SetValue(StackPanel.OrientationProperty, Orientation.Horizontal);
        var functionLabel = new FrameworkElementFactory(typeof(TextBlock));
        functionLabel.SetValue(TextBlock.TextProperty, "Cleaned function");
        functionPanel.AppendChild(functionLabel);
        var functionRefs = new FrameworkElementFactory(typeof(TextBlock));
        functionRefs.SetBinding(TextBlock.TextProperty, new Binding("Occurrences") { StringFormat = "  • references: {0}" });
        functionPanel.AppendChild(functionRefs);
        var functionStringId = new FrameworkElementFactory(typeof(TextBlock));
        functionStringId.SetBinding(TextBlock.TextProperty, new Binding("NameStringID") { StringFormat = "  • string ID: {0}" });
        functionPanel.AppendChild(functionStringId);
        cleanedFunctionsSection.ItemTemplate = new DataTemplate { VisualTree = functionPanel };

        var scriptText = new FrameworkElementFactory(typeof(TextBlock));
        scriptText.SetValue(TextBlock.TextProperty, "Cleaned script");
        cleanedScriptsSection.ItemTemplate = new DataTemplate { VisualTree = scriptText };

        root.Items.Add(cleanedSection);
        root.Items.Add(mewSection);

        mewSection.Expanded += (_, _) => state.MewMewSourceStringSource?.View?.Refresh();
        cleanedSection.Expanded += (_, _) =>
        {
            state.EmptyStringSource?.View?.Refresh();
            state.CleanedFunctionSource?.View?.Refresh();
            state.CleanedScriptSource?.View?.Refresh();
        };

        state.StringData = data;
        state.StringRoot = root;
        state.StringsSection = stringsSection;
        state.MewMewSourceSection = mewSection;
        state.CleanedSection = cleanedSection;
        state.CleanedStringsSection = cleanedStringsSection;
        state.CleanedFunctionsSection = cleanedFunctionsSection;
        state.CleanedScriptsSection = cleanedScriptsSection;
        state.StringsSource = normalSource;
        state.MewMewSourceStringSource = mewSource;
        state.EmptyStringSource = emptySource;
        state.CleanedFunctionSource = cleanedFunctionSource;
        state.CleanedScriptSource = cleanedScriptSource;
    }

    private static TreeViewItem FindSection(
        TreeViewItem root, Func<TreeViewItem, string> getResourceSectionName,
        string name, out int index)
    {
        index = -1;
        if (root == null || getResourceSectionName == null)
            return null;
        foreach (TreeViewItem item in AssetBrowserOtherSection.sections(root))
        {
            if (!getResourceSectionName(item).Equals(
                    name, StringComparison.OrdinalIgnoreCase))
                continue;
            index = AssetBrowserOtherSection.category_parent(root, item).Items.IndexOf(item);
            return item;
        }
        return null;
    }

    private static void RemoveStringSections(State state)
    {
        if (state.StringRoot != null && state.MewMewSourceSection != null)
            AssetBrowserOtherSection.remove_section(state.StringRoot, state.MewMewSourceSection);
        if (state.StringRoot != null && state.CleanedSection != null)
            AssetBrowserOtherSection.remove_section(state.StringRoot, state.CleanedSection);
        state.StringData = null;
        state.StringRoot = null;
        state.StringsSection = null;
        state.MewMewSourceSection = null;
        state.CleanedSection = null;
        state.CleanedStringsSection = null;
        state.CleanedFunctionsSection = null;
        state.CleanedScriptsSection = null;
        state.StringsSource = null;
        state.MewMewSourceStringSource = null;
        state.EmptyStringSource = null;
        state.CleanedFunctionSource = null;
        state.CleanedScriptSource = null;
    }

    private static string ScriptCodeLabel(string name)
    {
        if (string.IsNullOrEmpty(name))
            return string.Empty;
        foreach (string prefix in new[] { "gml_GlobalScript_", "gml_Script_" })
            if (name.StartsWith(prefix, StringComparison.OrdinalIgnoreCase))
                return name.Substring(prefix.Length);
        return name;
    }

    private static UndertaleCode RootScriptCode(UndertaleCode code)
    {
        for (int i = 0; code != null && code.ParentEntry != null && i < 32; ++i)
            code = code.ParentEntry;
        return code;
    }

    private static bool ScriptHierarchyContains(UndertaleScript script, string query, bool childrenOnly = false)
    {
        if (script == null || string.IsNullOrWhiteSpace(query))
            return false;
        UndertaleCode root = RootScriptCode(script.Code);
        if (root == null)
            return !childrenOnly &&
                        (script.Name?.Content?.Contains(query, StringComparison.OrdinalIgnoreCase) ?? false);
        bool Match(string name) => name?.Contains(query, StringComparison.OrdinalIgnoreCase) == true;
        if (!childrenOnly && (Match(script.Name?.Content) || Match(root.Name?.Content) ||
            Match(ScriptCodeLabel(root.Name?.Content))))
            return true;
        return root.ChildEntries?.Any(child => child != null &&
            (Match(child.Name?.Content) || Match(ScriptCodeLabel(child.Name?.Content)))) == true;
    }

    internal static bool ScriptHasMatchingChild(UndertaleScript script, string query) =>
        Settings.Instance.HierarchicalScripts && ScriptHierarchyContains(script, query, childrenOnly: true);

    internal static bool MatchesHierarchicalScriptSearch(UndertaleScript script, string query) =>
        Settings.Instance.HierarchicalScripts && ScriptHierarchyContains(script, query);

    internal static bool ShowsNativeCategoryResource(object resource)
    {
        if (resource is UndertaleScript script)
            return ShowsHierarchicalScript(script);
        if (IsAnonymousCodeResource(resource) || IsCleanedFunctionResource(resource) ||
            IsMewMewSourceString(resource) || IsEmptyStringResource(resource))
            return false;
        if (resource is UndertaleCode code && Settings.Instance.HierarchicalScripts)
        {
            UndertaleData current = (Application.Current?.MainWindow as MainWindow)?.Data;
            foreach (var pair in States)
                if (ReferenceEquals(pair.Value.Data, current) && pair.Value.ScriptHierarchyActive &&
                    pair.Value.ScriptHierarchy?.OwnsCode(code) == true)
                    return false;
        }
        return true;
    }

    internal static bool ShowsHierarchicalScript(UndertaleScript script)
    {
        if (script == null || is_internal_script(script) ||
            IsCleanedScriptResource(script))
            return false;
        if (!Settings.Instance.HierarchicalScripts)
            return true;
        UndertaleData current = (Application.Current?.MainWindow
            as MainWindow)?.Data;
        foreach (var pair in States)
            if (pair.Value.ScriptHierarchyActive && pair.Value.ScriptHierarchy != null &&
                ReferenceEquals(pair.Value.Data, current))
                return pair.Value.ScriptHierarchy.Shows(script);
        return true;
    }

    private sealed class ScriptContainerLabelConverter : IMultiValueConverter
    {
        public object Convert(object[] values, Type targetType, object parameter,
            System.Globalization.CultureInfo culture)
        {
            if (values.Length == 0 || values[0] is not UndertaleScript script)
                return "";
            UndertaleCode root = RootScriptCode(script.Code);
            bool hide = values.Length > 1 && values[1] is true;
            if (root == null)
                return GmlResourceNames.Display(script.Name?.Content, hide);
            if (ReferenceEquals(root, script.Code) && !string.IsNullOrEmpty(script.Name?.Content))
                return GmlResourceNames.Display(script.Name.Content, hide);
            return ScriptCodeLabel(root.Name?.Content);
        }

        public object[] ConvertBack(object value, Type[] targetTypes, object parameter,
            System.Globalization.CultureInfo culture) => throw new NotSupportedException();
    }

    private sealed class ScriptChildLabelConverter : IValueConverter
    {
        public object Convert(object value, Type targetType, object parameter,
            System.Globalization.CultureInfo culture) => ScriptCodeLabel(value as string);

        public object ConvertBack(object value, Type targetType, object parameter,
            System.Globalization.CultureInfo culture) => throw new NotSupportedException();
    }

    private sealed class ScriptChildrenConverter : IValueConverter
    {
        private readonly State state;

        public ScriptChildrenConverter(State state) => this.state = state;

        public object Convert(object value, Type targetType, object parameter,
            System.Globalization.CultureInfo culture)
        {
            UndertaleCode root = RootScriptCode(value as UndertaleCode);
            if (root == null)
                return Array.Empty<UndertaleCode>();
            return state.ScriptChildren.GetValue(root, code =>
                new ObservableCollection<UndertaleCode>(script_tree.VisibleChildren(code.ChildEntries)));
        }

        public object ConvertBack(object value, Type targetType, object parameter,
            System.Globalization.CultureInfo culture) => throw new NotSupportedException();
    }

    private sealed class ScriptQueryExpansionConverter : IMultiValueConverter
    {
        public object Convert(object[] values, Type targetType, object parameter,
            System.Globalization.CultureInfo culture) =>
            values.Length > 1 && values[0] is UndertaleScript script &&
            values[1] is string query && !string.IsNullOrWhiteSpace(query) &&
            ScriptHierarchyContains(script, query);

        public object[] ConvertBack(object value, Type[] targetTypes, object parameter,
            System.Globalization.CultureInfo culture) => throw new NotSupportedException();
    }

    private static DataTemplate MakeScriptHierarchyTemplate(State state)
    {
        var childText = new FrameworkElementFactory(typeof(TextBlock));
        childText.SetBinding(TextBlock.TextProperty, new Binding("Name.Content")
        { Converter = new ScriptChildLabelConverter() });
        childText.SetResourceReference(TextBlock.ForegroundProperty, SystemColors.ControlTextBrushKey);
        var childTemplate = new DataTemplate(typeof(UndertaleCode))
        {
            VisualTree = AssetBrowserCollaborationStatus.WrapLabel(childText)
        };

        var rootText = new FrameworkElementFactory(typeof(TextBlock));
        var rootBinding = new MultiBinding { Converter = new ScriptContainerLabelConverter(), Mode = BindingMode.OneWay };
        rootBinding.Bindings.Add(new Binding());
        rootBinding.Bindings.Add(new Binding(nameof(Settings.HideGmlPrefixes)) { Source = Settings.Instance });
        rootText.SetBinding(TextBlock.TextProperty, rootBinding);
        rootText.SetResourceReference(TextBlock.ForegroundProperty, SystemColors.ControlTextBrushKey);
        return new HierarchicalDataTemplate(typeof(UndertaleScript))
        {
            ItemsSource = new Binding("Code") { Converter = new ScriptChildrenConverter(state) },
            ItemTemplate = childTemplate,
            VisualTree = AssetBrowserCollaborationStatus.WrapLabel(rootText)
        };
    }

    private static void ConfigureScriptHierarchyTemplate(State state,
        TreeViewItem scriptsSection, bool enabled)
    {
        if (scriptsSection is not UndertaleModTool.ResourceListTreeViewItem native)
            return;
        if (!ReferenceEquals(state.ScriptTemplateOwner, native))
        {
            state.ScriptTemplateOwner = native;
            state.OriginalScriptTemplate = native.DefaultItemTemplate;
            state.OriginalScriptItemStyle = native.ItemContainerStyle;
        }

        if (!enabled)
        {
            native.DefaultItemTemplate = state.OriginalScriptTemplate;
            native.ItemContainerStyle = state.OriginalScriptItemStyle;
            return;
        }

        native.DefaultItemTemplate = MakeScriptHierarchyTemplate(state);
        var style = new Style(typeof(TreeViewItem), state.OriginalScriptItemStyle);
        var query = new MultiBinding { Converter = new ScriptQueryExpansionConverter() };
        query.Bindings.Add(new Binding());
        query.Bindings.Add(new Binding("Text") { Source = state.SearchBox });
        var expandWhenSearching = new DataTrigger { Binding = query, Value = true };
        expandWhenSearching.Setters.Add(new Setter(TreeViewItem.IsExpandedProperty, true));
        style.Triggers.Add(expandWhenSearching);
        native.ItemContainerStyle = style;
    }

    private static ScriptHierarchyGrouping<UndertaleCode, UndertaleScript> make_script_tree(UndertaleData data) =>
        ScriptHierarchyGrouping<UndertaleCode, UndertaleScript>.make(
            data.Scripts.Where(script => !is_internal_script(script) &&
                                         !IsCleanedScriptResource(script)),
            script => script.Code, code => code.ParentEntry,
            code => !data.IsVersionAtLeast(2, 3) ||
                code.Name?.Content?.StartsWith("gml_GlobalScript_", StringComparison.Ordinal) == true);

    private static void attach_script_section(
        UndertaleData data, TreeViewItem root, State state,
        Func<TreeViewItem, string> getResourceSectionName)
    {
        if (data?.Scripts == null || root == null)
            return;

        TreeViewItem scriptsSection = FindSection(root, getResourceSectionName, "Scripts", out _);
        if (scriptsSection == null)
            return;

        bool hierarchical = Settings.Instance.HierarchicalScripts && !data.IsYYC();
        if (ReferenceEquals(state.Data, data) && ReferenceEquals(state.Root, root) &&
            ReferenceEquals(state.ScriptsSection, scriptsSection) && state.ScriptsSource != null &&
            state.ScriptHierarchyActive == hierarchical &&
            state.ScriptHierarchyScriptCount == data.Scripts.Count)
            return;

        state.ScriptHierarchy = hierarchical ? make_script_tree(data) : null;
        state.ScriptHierarchyActive = hierarchical;
        state.ScriptHierarchyScriptCount = data.Scripts.Count;
        if (hierarchical)
            foreach (var entry in state.ScriptChildren.ToArray())
                script_tree.VisibleChildren(entry.Key.ChildEntries, entry.Value);
        ConfigureScriptHierarchyTemplate(state, scriptsSection, hierarchical);
        AssetBrowserTreeGuides.mark_script_hierarchy(scriptsSection, hierarchical);

        var scriptSource = new CollectionViewSource { Source = data.Scripts };
        scriptSource.Filter += (_, e) =>
        {
            if (is_internal_script(e.Item) || IsCleanedScriptResource(e.Item))
            {
                e.Accepted = false;
                return;
            }
            if (!hierarchical || e.Item is not UndertaleScript script)
            {
                e.Accepted = TechnicalTreeFilterMatches(e.Item, state.SearchBox);
                return;
            }
            string query = state.SearchBox?.Text?.Trim() ?? "";
            e.Accepted = state.ScriptHierarchy.Shows(script) &&
                (query.Length == 0 || ScriptHierarchyContains(script, query));
        };
        if (!state.OriginalBindings.ContainsKey(scriptsSection))
            state.OriginalBindings[scriptsSection] = BindingOperations.GetBindingBase(scriptsSection, ItemsControl.ItemsSourceProperty);
        scriptsSection.ItemsSource = scriptSource.View;
        state.ScriptsSection = scriptsSection;
        state.ScriptsSource = scriptSource;

    }

    private static void attach_vm(UndertaleData data, TreeViewItem root, State state, Func<TreeViewItem, string> getResourceSectionName, Action<TreeViewItem> applySectionIcons)
    {
        if (data.Code == null)
            return;

        if (ReferenceEquals(state.Data, data) && ReferenceEquals(state.Root, root) && state.AnonymousSection != null)
        {
            applySectionIcons(root);
            return;
        }

        if (state.AnonymousSection != null)
            AssetBrowserOtherSection.remove_section(state.Root, state.AnonymousSection);

        int codeIndex;
        TreeViewItem codeSection = FindCodeSection(root, getResourceSectionName, out codeIndex);
        if (codeSection == null)
            return;

        codeSection.Visibility = Visibility.Visible;
        var normalSource = new CollectionViewSource { Source = data.Code };
        var anonSource = new CollectionViewSource { Source = data.Code };
        normalSource.Filter += (_, e) => e.Accepted = !IsAnonymousCodeResource(e.Item) &&
            !(state.ScriptHierarchyActive && e.Item is UndertaleCode code &&
              state.ScriptHierarchy?.OwnsCode(code) == true) &&
            TechnicalTreeFilterMatches(e.Item, state.SearchBox);
        anonSource.Filter += (_, e) => e.Accepted = IsAnonymousCodeResource(e.Item) && TechnicalTreeFilterMatches(e.Item, state.SearchBox);
        if (!state.OriginalBindings.ContainsKey(codeSection))
            state.OriginalBindings[codeSection] = BindingOperations.GetBindingBase(codeSection, ItemsControl.ItemsSourceProperty);
        codeSection.ItemsSource = normalSource.View;

        bool androgynousCode = Random.Shared.Next(100) == 0;
        var anonSection = new TreeViewItem
        {
            Header = androgynousCode ? "Androgynous code..." : "Anonymous Code...",
            ItemsSource = anonSource.View,
            IsExpanded = false,
            Tag = "MewMewAnonymousCode"
        };
        if (androgynousCode)
        {
            anonSection.PreviewMouseLeftButtonDown += (_, e) =>
            {
                DependencyObject cursor = e.OriginalSource as DependencyObject;
                while (cursor != null && cursor is not TreeViewItem)
                    cursor = VisualTreeHelper.GetParent(cursor);
                if (ReferenceEquals(cursor, anonSection) &&
                    Equals(anonSection.Header, "Androgynous code..."))
                {
                    anonSection.Header = "Anonymous Code...";
                    applySectionIcons(root);
                }
            };
        }
        anonSection.SetResourceReference(Control.ForegroundProperty,
            SystemColors.GrayTextBrushKey);
        anonSection.ItemTemplate = (codeSection as ResourceListTreeViewItem)?.DefaultItemTemplate ?? codeSection.ItemTemplate;
        root.Items.Add(anonSection);
        anonSection.Expanded += (_, _) => state.AnonymousSource?.View?.Refresh();

        state.Data = data;
        state.Root = root;
        state.CodeSection = codeSection;
        state.AnonymousSection = anonSection;
        state.CodeSource = normalSource;
        state.AnonymousSource = anonSource;
        applySectionIcons(root);
    }

    private static TreeViewItem FindCodeSection(TreeViewItem root, Func<TreeViewItem, string> getResourceSectionName,
        out int codeIndex) => FindSection(root, getResourceSectionName, "Code", out codeIndex);
}
