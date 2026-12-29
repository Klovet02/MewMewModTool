using System;
using System.ComponentModel;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Threading;
using UndertaleModLib.Models;

namespace UndertaleModTool;

public partial class UndertaleGameObjectEditor
{
    private FrameworkElement raw_object_editor;
    private StackPanel compact_object_host;
    private gm_dock_layout compact_object_builder;
    private bool show_raw_object_editor;
    private bool physics_expanded;
    private bool compact_refresh_queued;

    private void init_compact_object_editor()
    {
        raw_object_editor = Content as FrameworkElement;
        if (raw_object_editor == null)
            return;
        Content = null;
        var wrapper = new StackPanel();
        compact_object_host = new StackPanel();
        wrapper.Children.Add(compact_object_host);
        wrapper.Children.Add(raw_object_editor);
        Content = wrapper;
        DataContextChanged += (_, _) => { show_raw_object_editor = false; remake_compact_obj(); };
        Loaded += (_, _) => remake_compact_obj();
        Unloaded += (_, _) => compact_object_host.Children.Clear();
        PropertyChangedEventManager.AddHandler(Settings.Instance, compact_object_setting_changed, nameof(Settings.gm_obj_inspector));
    }

    private void compact_object_setting_changed(object sender, PropertyChangedEventArgs e) => remake_compact_obj();

    private void remake_compact_obj()
    {
        if (compact_object_host == null || !IsLoaded)
            return;
        compact_object_host.Children.Clear();
        var data = mainWindow.Data;
        bool compact = Settings.Instance.gm_obj_inspector && DataContext is UndertaleGameObject obj && data?.GameObjects.Contains(obj) == true;
        compact_object_host.Visibility = compact ? Visibility.Visible : Visibility.Collapsed;
        raw_object_editor.Visibility = !compact || show_raw_object_editor ? Visibility.Visible : Visibility.Collapsed;
        if (!compact)
            return;
        var gameObject = (UndertaleGameObject)DataContext;
        compact_object_builder ??= new gm_dock_layout(mainWindow);
        bool current() => IsLoaded && mainWindow.can_read_editor_metadata && ReferenceEquals(mainWindow.Data, data) && ReferenceEquals(DataContext, gameObject) && data.GameObjects.Contains(gameObject);
        void changed()
        {
            if (!current()) return;
            OnAssetUpdated();
            mainWindow.Project?.MarkAssetForExport(gameObject);
        }
        void refresh()
        {
            if (!current() || compact_refresh_queued) return;
            compact_refresh_queued = true;
            Dispatcher.BeginInvoke(new Action(() =>
            {
                compact_refresh_queued = false;
                if (current()) remake_compact_obj();
            }), DispatcherPriority.Background);
        }
        compact_object_host.Children.Add(compact_object_builder.make_main_obj_editor(gameObject, data, current, changed, refresh,
            show_raw_object_editor, value => { show_raw_object_editor = value; raw_object_editor.Visibility = value ? Visibility.Visible : Visibility.Collapsed; },
            physics_expanded, value => physics_expanded = value));
    }
}
