using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Data;
using System.Windows.Media;
using UndertaleModLib;
using UndertaleModLib.Models;
using UndertaleModTool.Collaboration;

namespace UndertaleModTool
{
    public sealed class CollaborationStatusMarker : TextBlock
    {
        internal static readonly DependencyProperty ResourceProperty =
            DependencyProperty.Register(nameof(Resource), typeof(object), typeof(CollaborationStatusMarker),
                new PropertyMetadata(null, OnValueChanged));
        internal static readonly DependencyProperty RevisionProperty =
            DependencyProperty.Register(nameof(Revision), typeof(int), typeof(CollaborationStatusMarker),
                new PropertyMetadata(0, OnValueChanged));

        public object Resource
        {
            get => GetValue(ResourceProperty);
            set => SetValue(ResourceProperty, value);
        }

        public int Revision
        {
            get => (int)GetValue(RevisionProperty);
            set => SetValue(RevisionProperty, value);
        }

        public CollaborationStatusMarker()
        {
            FontSize = 11;
            FontWeight = FontWeights.Bold;
            VerticalAlignment = VerticalAlignment.Center;
            Margin = new Thickness(0, 0, 5, 0);
            Visibility = Visibility.Collapsed;
            IsHitTestVisible = true;
            SetBinding(ResourceProperty, new Binding());
            SetBinding(RevisionProperty, new Binding(nameof(AssetBrowserCollaborationStatus.RevisionSource.Revision))
            { Source = AssetBrowserCollaborationStatus.Revision });
        }

        private static void OnValueChanged(DependencyObject obj,
            DependencyPropertyChangedEventArgs args)
        {
            if (obj is CollaborationStatusMarker marker)
                marker.RefreshMarker();
        }

        private void RefreshMarker()
        {
            ResourceFlags status = AssetBrowserCollaborationStatus.GetStatus(Resource);
            Text = ResourceStatus.Marker(status);
            Visibility = status == ResourceFlags.None
                ? Visibility.Collapsed : Visibility.Visible;
            ToolTip = ResourceStatus.Description(status);
            Foreground = AssetBrowserCollaborationStatus.MarkerBrush(status);
        }
    }

    internal static class AssetBrowserCollaborationStatus
    {
        private sealed class SyncState
        {
            public MainWindow Window;
            public UndertaleData Data;
            public string WinPath;
            public string Workspace;
            public int RequestId;
        }

        internal sealed class RevisionSource : INotifyPropertyChanged
        {
            private int revision;
            public int Revision => revision;
            public event PropertyChangedEventHandler PropertyChanged;
            internal void Refresh()
            {
                revision++;
                PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(Revision)));
            }
        }

        internal static Brush MarkerBrush(ResourceFlags status) =>
            status.HasFlag(ResourceFlags.Conflict) ? Brushes.IndianRed :
            status.HasFlag(ResourceFlags.Incoming) ? Brushes.DeepSkyBlue :
            status.HasFlag(ResourceFlags.Added) ? Brushes.MediumSeaGreen :
            status.HasFlag(ResourceFlags.Modified) ? Brushes.Goldenrod : Brushes.MediumPurple;

        internal static readonly RevisionSource Revision = new();
        private static SyncState active;
        private static Dictionary<string, ResourceFlags> flags =
            new(StringComparer.OrdinalIgnoreCase);
        private static readonly Dictionary<string, string> CodeKeys =
            new(StringComparer.Ordinal);
        private static HashSet<string> objectNames = new(StringComparer.Ordinal);

        internal static FrameworkElementFactory WrapLabel(FrameworkElementFactory original)
        {
            var panel = new FrameworkElementFactory(typeof(StackPanel));
            panel.SetValue(StackPanel.OrientationProperty, Orientation.Horizontal);
            var marker = new FrameworkElementFactory(typeof(CollaborationStatusMarker));
            panel.AppendChild(marker);
            panel.AppendChild(original);
            return panel;
        }

        internal static void init(MainWindow main)
        {
            if (!ReferenceEquals(active?.Window, main))
                active = new SyncState { Window = main };
            sync_project();
        }

        internal static void SetEnabled(bool enabled)
        {
            if (enabled && !PrivateConfiguration.PrivateMode)
                return;
            Settings.Instance.collab_asset_status = enabled;
            if (!enabled)
            {
                if (active != null)
                    active.RequestId++;
                ReplaceFlags(new Dictionary<string, ResourceFlags>(StringComparer.OrdinalIgnoreCase));
            }
            else
                sync_project(forceRefresh: true);
        }

        internal static void RequestRefresh()
        {
            if (!PrivateConfiguration.PrivateMode)
                return;
            var dispatcher = Application.Current?.Dispatcher;
            if (dispatcher == null || dispatcher.HasShutdownStarted)
                return;
            dispatcher.BeginInvoke(new Action(() =>
                sync_project(forceRefresh: true)),
                System.Windows.Threading.DispatcherPriority.ContextIdle);
        }

        internal static void UpdateFromReview(string workspace,
            IEnumerable<ResourceStatus.Change> changes)
        {
            if (!PrivateConfiguration.PrivateMode || !Settings.Instance.collab_asset_status ||
                active == null || !ReferenceEquals(active.Data, active.Window.Data) ||
                !string.Equals(active.WinPath, active.Window.FilePath, StringComparison.OrdinalIgnoreCase) ||
                string.IsNullOrWhiteSpace(workspace))
                return;
            if (!string.Equals(clean(active.Workspace), clean(workspace),
                StringComparison.OrdinalIgnoreCase))
                return;
            active.RequestId++;
            ReplaceFlags(ResourceStatus.Group(changes));
        }

        private static void sync_project(bool forceRefresh = false)
        {
            if (active?.Window == null)
                return;
            string win = active.Window.FilePath;
            string workspace = PrivateConfiguration.PrivateMode && active.Window.Project == null &&
                active.Window.Data != null && !active.Window.Data.IsYYC() &&
                Settings.Instance.collab_asset_status &&
                WinTracking.IsEnabled(win)
                ? WinTracking.GetWorkspace(win) : null;
            bool changed = !ReferenceEquals(active.Data, active.Window.Data) || !string.Equals(active.WinPath, win,
                StringComparison.OrdinalIgnoreCase) ||
                !string.Equals(clean(active.Workspace), clean(workspace),
                    StringComparison.OrdinalIgnoreCase);
            if (changed)
            {
                active.Data = active.Window.Data;
                active.WinPath = win;
                active.Workspace = workspace;
                active.RequestId++;
                CodeKeys.Clear();
                objectNames = ReadObjectNames();
                ReplaceFlags(new Dictionary<string, ResourceFlags>(
                    StringComparer.OrdinalIgnoreCase));
            }
            if ((changed || forceRefresh) && Settings.Instance.collab_asset_status &&
                !string.IsNullOrWhiteSpace(workspace))
                _ = FetchOnceAsync(active, workspace, ++active.RequestId);
        }

        private static async Task FetchOnceAsync(SyncState state, string workspace,
            int request)
        {
            Dictionary<string, ResourceFlags> result;
            try
            {
                result = await Task.Run(() => GitCollaborationWindow.ReadResourceStatus(workspace));
            }
            catch (Exception ex)
            {
                Debug.WriteLine("[MMMT] Asset Browser Collaboration status unavailable: " + ex);
                return;
            }
            if (!ReferenceEquals(active, state) || request != state.RequestId ||
                !PrivateConfiguration.PrivateMode || !Settings.Instance.collab_asset_status ||
                !ReferenceEquals(state.Data, state.Window.Data) ||
                !string.Equals(state.WinPath, state.Window.FilePath, StringComparison.OrdinalIgnoreCase) ||
                !string.Equals(clean(state.Workspace), clean(workspace),
                    StringComparison.OrdinalIgnoreCase))
                return;
            ReplaceFlags(result);
        }

        private static void ReplaceFlags(Dictionary<string, ResourceFlags> newFlags)
        {
            flags = newFlags;
            CodeKeys.Clear();
            Revision.Refresh();
        }

        private static HashSet<string> ReadObjectNames()
        {
            var data = active?.Window?.Data;
            return data?.GameObjects?.Where(obj => !string.IsNullOrWhiteSpace(obj?.Name?.Content))
                .Select(obj => obj.Name.Content).ToHashSet(StringComparer.Ordinal) ??
                new HashSet<string>(StringComparer.Ordinal);
        }

        internal static ResourceFlags GetStatus(object resource)
        {
            if (!PrivateConfiguration.PrivateMode || !Settings.Instance.collab_asset_status ||
                active?.Window == null || !ReferenceEquals(active.Data, active.Window.Data) ||
                !string.Equals(active.WinPath, active.Window.FilePath, StringComparison.OrdinalIgnoreCase) ||
                resource == null)
                return ResourceFlags.None;
            string name = resource switch
            {
                UndertaleScript value => value.Name?.Content,
                UndertaleGameObject value => value.Name?.Content,
                UndertaleSprite value => value.Name?.Content,
                UndertaleSound value => value.Name?.Content,
                UndertaleShader value => value.Name?.Content,
                UndertaleCode value => value.Name?.Content,
                _ => null
            };
            if (string.IsNullOrEmpty(name))
                return ResourceFlags.None;
            string key = resource switch
            {
                UndertaleScript => "scripts/" + name,
                UndertaleGameObject => "objects/" + name,
                UndertaleSprite => "sprites/" + name,
                UndertaleSound => "sounds/" + name,
                UndertaleShader => "shaders/" + name,
                UndertaleCode => GetCodeKey(name),
                _ => null
            };
            return key == null ? ResourceFlags.None
                : flags.GetValueOrDefault(key);
        }

        private static string GetCodeKey(string codeName)
        {
            if (CodeKeys.TryGetValue(codeName, out string key))
                return key;
            key = null;
            if (codeName.StartsWith("gml_GlobalScript_", StringComparison.Ordinal))
                key = "scripts/" + codeName.Substring("gml_GlobalScript_".Length);
            else if (codeName.StartsWith("gml_Script_", StringComparison.Ordinal))
                key = "scripts/" + codeName.Substring("gml_Script_".Length);
            else if (codeName.StartsWith("gml_Object_", StringComparison.Ordinal))
            {
                string suffix = codeName.Substring("gml_Object_".Length);
                for (int end = suffix.LastIndexOf('_'); end > 0;
                    end = suffix.LastIndexOf('_', end - 1))
                {
                    string candidate = suffix.Substring(0, end);
                    if (objectNames.Contains(candidate))
                    {
                        key = "objects/" + candidate;
                        break;
                    }
                }
            }
            CodeKeys[codeName] = key;
            return key;
        }

        private static string clean(string path)
        {
            if (string.IsNullOrWhiteSpace(path))
                return null;
            try
            {
                return Path.GetFullPath(path).TrimEnd(Path.DirectorySeparatorChar,
                            Path.AltDirectorySeparatorChar);
            }
            catch
            {
                return null;
            }
        }
    }
}
