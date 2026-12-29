using System;
using System.Collections.Generic;
using System.Configuration;
using System.Diagnostics;
using System.Linq;
using System.Runtime.InteropServices;
using System.Text;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Data;
using System.Windows.Documents;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Shapes;

namespace UndertaleModTool
{
    /// <summary>
    /// Logika interakcji dla klasy SettingsWindow.xaml
    /// </summary>
    public partial class SettingsWindow : UndertaleModTool.MewWindow
    {
        private static readonly MainWindow mainWindow = Application.Current.MainWindow as MainWindow;

        public string AssetBrowserIconSize
        {
            get => Settings.Instance.AssetBrowserIconSize;
            set
            {
                if (value is not ("Small" or "Medium" or "Large") || Settings.Instance.AssetBrowserIconSize == value)
                    return;
                Settings.Instance.AssetBrowserIconSize = value;
                if (Application.Current.MainWindow is MainWindow main && main.MainTree.Items.Count > 0)
                {
                    main.UpdateTree();
                    asset_browser_ui.ApplySectionIcons(main.MainTree.Items[0] as TreeViewItem, item => item.Header as string);
                }
                Settings.Save();
            }
        }

        public bool NativeCategoryFolders
        {
            get => Settings.Instance.NativeCategoryFolders;
            set
            {
                if (Settings.Instance.NativeCategoryFolders == value)
                    return;
                Settings.Instance.NativeCategoryFolders = value;
                if (Application.Current.MainWindow is MainWindow main)
                    main.UpdateTree();
                if (sharedNativeFolders != null && reviewSharedFolders != null)
                {
                    sharedNativeFolders.IsEnabled = value && Collaboration.WinTracking.IsEnabled(mainWindow?.FilePath);
                    reviewSharedFolders.IsEnabled = sharedNativeFolders.IsEnabled && sharedNativeFolders.IsChecked == true;
                }
                Settings.Save();
            }
        }

        public bool HierarchicalScripts
        {
            get => Settings.Instance.HierarchicalScripts;
            set
            {
                if (Settings.Instance.HierarchicalScripts == value)
                    return;
                Settings.Instance.HierarchicalScripts = value;
                if (Application.Current.MainWindow is MainWindow main)
                    main.UpdateTree();
                Settings.Save();
            }
        }

        public bool GameMakerDockLayout
        {
            get => Settings.Instance.GameMakerDockLayout;
            set
            {
                if (Settings.Instance.GameMakerDockLayout == value)
                    return;
                Settings.Instance.GameMakerDockLayout = value;
                if (Application.Current.MainWindow is MainWindow main)
                    main.set_dock_layout(value);
                Settings.Save();
            }
        }

        public static string GameMakerStudioPath
        {
            get => Settings.Instance.GameMakerStudioPath;
            set
            {
                Settings.Instance.GameMakerStudioPath = value;
                Settings.Save();
            }
        }

        public static string GameMakerStudio2RuntimesPath
        {
            get => Settings.Instance.GameMakerStudio2RuntimesPath;
            set
            {
                Settings.Instance.GameMakerStudio2RuntimesPath = value;
                Settings.Save();
            }
        }

        public static bool AssetOrderSwappingEnabled
        {
            get => false;
            set
            {
                Settings.Instance.AssetOrderSwappingEnabled = false;
                Settings.Save();
            }
        }

        public static bool ShowNullEntriesInResourceTree
        {
            get => Settings.Instance.ShowNullEntriesInResourceTree;
            set
            {
                Settings.Instance.ShowNullEntriesInResourceTree = value;
                Settings.Save();

                // Refresh the tree for the change to take effect
                mainWindow.UpdateTree();
            }
        }

        public static bool TempRunMessageShow
        {
            get => Settings.Instance.TempRunMessageShow;
            set
            {
                Settings.Instance.TempRunMessageShow = value;
                Settings.Save();
            }
        }

        public static bool AutomaticFileAssociation
        {
            get => Settings.Instance.AutomaticFileAssociation;
            set
            {
                Settings.Instance.AutomaticFileAssociation = value;
                Settings.Save();

                if (!value && RuntimeInformation.IsOSPlatform(OSPlatform.Windows))
                {
                    // Prompt user if they want to unassociate
                    if (mainWindow.ShowQuestion("Remove current file associations, if they exist?", MessageBoxImage.Question, "File associations") == MessageBoxResult.Yes)
                    {
                        try
                        {
                            FileAssociations.RemoveAssociations();
                        }
                        catch (Exception ex)
                        {
                            mainWindow.ScriptError(ex.ToString(), "Unassociation failed", false);
                        }
                    }
                }
            }
        }

        public static bool WarnOnClose
        {
            get => Settings.Instance.WarnOnClose;
            set
            {
                Settings.Instance.WarnOnClose = value;
                Settings.Save();
            }
        }

        public static double GlobalGridWidth
        {
            get => Settings.Instance.GlobalGridWidth;
            set
            {
                Settings.Instance.GlobalGridWidth = value;
                Settings.Save();
            }
        }

        public static bool GridWidthEnabled
        {
            get => Settings.Instance.GridWidthEnabled;
            set
            {
                Settings.Instance.GridWidthEnabled = value;
                Settings.Save();
            }
        }

        public static double GlobalGridHeight
        {
            get => Settings.Instance.GlobalGridHeight;
            set
            {
                Settings.Instance.GlobalGridHeight = value;
                Settings.Save();
            }
        }

        public static bool GridHeightEnabled
        {
            get => Settings.Instance.GridHeightEnabled;
            set
            {
                Settings.Instance.GridHeightEnabled = value;
                Settings.Save();
            }
        }

        public static double GlobalGridThickness
        {
            get => Settings.Instance.GlobalGridThickness;
            set
            {
                Settings.Instance.GlobalGridThickness = value;
                Settings.Save();
            }
        }

        public static bool GridThicknessEnabled
        {
            get => Settings.Instance.GridThicknessEnabled;
            set
            {
                Settings.Instance.GridThicknessEnabled = value;
                Settings.Save();
            }
        }

        public static string TransparencyGridColor1
        {
            get => Settings.Instance.TransparencyGridColor1;
            set
            {
                try
                {
                    MainWindow.SetTransparencyGridColors(value, TransparencyGridColor2);

                    Settings.Instance.TransparencyGridColor1 = value;
                    Settings.Save();
                }
                catch (FormatException) { }
            }
        }

        public static string TransparencyGridColor2
        {
            get => Settings.Instance.TransparencyGridColor2;
            set
            {
                try
                {
                    MainWindow.SetTransparencyGridColors(TransparencyGridColor1, value);

                    Settings.Instance.TransparencyGridColor2 = value;
                    Settings.Save();
                }
                catch (FormatException) { }
            }
        }

        public System.Collections.IEnumerable ThemeChoices => NativeTheme.choices;
        public System.Collections.IEnumerable BracketChoices => new[]
        {
            new NativeTheme.Choice("Rainbow", "Rainbow by depth"),
            new NativeTheme.Choice("CurlyOnly", "Orange { } only")
        };
        public string SelectedBracketMode
        {
            get => Settings.Instance.RainbowBracketMode;
            set
            {
                if (value is not ("Rainbow" or "CurlyOnly") || Settings.Instance.RainbowBracketMode == value)
                    return;
                Settings.Instance.RainbowBracketMode = value;
                Settings.Save();
                MainWindow.SetDarkMode(Settings.Instance.EnableDarkMode);
            }
        }

        public bool RainbowBrackets
        {
            get => Settings.Instance.RainbowBrackets;
            set
            {
                Settings.Instance.RainbowBrackets = value;
                Settings.Save();
                MainWindow.SetDarkMode(Settings.Instance.EnableDarkMode);
            }
        }

        public bool RainbowTernaries
        {
            get => Settings.Instance.RainbowTernaries;
            set
            {
                Settings.Instance.RainbowTernaries = value;
                Settings.Save();
                MainWindow.SetDarkMode(Settings.Instance.EnableDarkMode);
            }
        }

        public bool CodeEditorLigatures
        {
            get => Settings.Instance.CodeEditorLigatures;
            set
            {
                Settings.Instance.CodeEditorLigatures = value;
                Settings.Save();
                MainWindow.SetDarkMode(Settings.Instance.EnableDarkMode);
            }
        }

        public System.Collections.IEnumerable EditorFonts => new[] { "Default." }
            .Concat(Fonts.SystemFontFamilies.Select(font => font.Source).Distinct().OrderBy(name => name, StringComparer.OrdinalIgnoreCase));

        public string EditorFont
        {
            get => string.IsNullOrWhiteSpace(Settings.Instance.CodeEditorFontFamily) ? "Default." : Settings.Instance.CodeEditorFontFamily;
            set
            {
                string name = (value ?? "").Trim();
                Settings.Instance.CodeEditorFontFamily = name == "Default." ? "" : name;
                Settings.Save();
                MainWindow.SetDarkMode(Settings.Instance.EnableDarkMode);
            }
        }

        public double EditorFontSize
        {
            get => Settings.Instance.CodeEditorFontSize;
            set
            {
                if (!double.IsFinite(value))
                    return;
                Settings.Instance.CodeEditorFontSize = value <= 0 ? 0 : Math.Clamp(value, 6, 72);
                Settings.Save();
                mainWindow?.apply_editor_font_size();
            }
        }

        public bool DisablePopupAnimations
        {
            get => Settings.Instance.gm_no_popup_anim;
            set
            {
                Settings.Instance.gm_no_popup_anim = value;
                Settings.Save();
                NativeWindowAppearance.refresh();
            }
        }

        private void CodeEditorSettings_Click(object sender, RoutedEventArgs e)
        {
            NativeSettingsDialogs.show_code(this);
        }

        private void NicheTweaks_Click(object sender, RoutedEventArgs e)
        {
            NativeSettingsDialogs.show_niche(this);
        }

        private void GameMakerAppearance_Click(object sender, RoutedEventArgs e)
        {
            NativeSettingsDialogs.show_appearance(this);
            ThemeSelector.GetBindingExpression(System.Windows.Controls.Primitives.Selector.SelectedValueProperty)?.UpdateTarget();
        }

        private void ThemeSettings_Click(object sender, RoutedEventArgs e)
        {
            ThemeSettingsDialog.show(this);
            ThemeSelector.GetBindingExpression(System.Windows.Controls.Primitives.Selector.SelectedValueProperty)?.UpdateTarget();
        }

        public string SelectedTheme
        {
            get => Settings.Instance.Theme;
            set
            {
                if (!NativeTheme.valid_theme(value) || Settings.Instance.Theme == value)
                    return;
                var settings = Settings.Instance;
                if (!string.IsNullOrEmpty(settings.ThemeActivePresetName))
                {
                    settings.ThemeActivePresetName = "";
                    ThemePresetStore.RestoreLegacy(settings);
                    settings.WelcomeAppearance = ThemePresetStore.LoadLegacyWelcome() ?? new();
                }
                settings.Theme = value;
                Settings.Instance.EnableDarkMode = NativeTheme.is_dark(Settings.Instance);
                Settings.Save();
                MainWindow.SetDarkMode(Settings.Instance.EnableDarkMode);
            }
        }

        public static bool EnableDarkMode
        {
            get => Settings.Instance.EnableDarkMode;
            set
            {
                Settings.Instance.Theme = value ? "UTMTDark" : "UTMTLight";
                Settings.Instance.EnableDarkMode = value;
                Settings.Save();
                MainWindow.SetDarkMode(value);
            }
        }

        public static bool ShowDebuggerOption
        {
            get => Settings.Instance.ShowDebuggerOption;
            set
            {
                Settings.Instance.ShowDebuggerOption = value;
                Settings.Save();

                mainWindow.RunGMSDebuggerItem.Visibility = value ? Visibility.Visible : Visibility.Collapsed;
            }
        }

        public static bool RememberWindowPlacements
        {
            get => Settings.Instance.RememberWindowPlacements;
            set
            {
                Settings.Instance.RememberWindowPlacements = value;
                Settings.Save();
            }
        }

        public static bool RecompileAllCodeSourcesOnProjectSave
        {
            get => Settings.Instance.RecompileAllCodeSourcesOnProjectSave;
            set
            {
                Settings.Instance.RecompileAllCodeSourcesOnProjectSave = value;
                Settings.Save();
            }
        }

        public bool LocalCodeHistory
        {
            get => Settings.Instance.LocalCodeHistory;
            set
            {
                Settings.Instance.LocalCodeHistory = value;
                Settings.Save();
            }
        }

        public bool CodeFolding
        {
            get => Settings.Instance.CodeFolding;
            set
            {
                Settings.Instance.CodeFolding = value;
                Settings.Save();
                mainWindow?.refresh_native_editor_settings();
            }
        }

        public bool PreserveSourceComments
        {
            get => Settings.Instance.PreserveSourceComments;
            set
            {
                Settings.Instance.PreserveSourceComments = value;
                Settings.Save();
            }
        }

        public bool PreserveSymbolicResourceNames
        {
            get => Settings.Instance.preserve_resource_names;
            set
            {
                Settings.Instance.preserve_resource_names = value;
                Settings.Save();
            }
        }

        public bool InferForLoopsFromWhilePatterns
        {
            get => Settings.Instance.infer_for_loops;
            set
            {
                Settings.Instance.infer_for_loops = value;
                Settings.Save();
            }
        }

        public bool PreserveSourceLineSpacing
        {
            get => Settings.Instance.preserve_line_spacing;
            set
            {
                Settings.Instance.preserve_line_spacing = value;
                Settings.Save();
            }
        }

        public bool PreserveSourceIndentation
        {
            get => Settings.Instance.preserve_indent;
            set
            {
                Settings.Instance.preserve_indent = value;
                Settings.Save();
            }
        }

        public bool PreserveSourceHorizontalSpacing
        {
            get => Settings.Instance.preserve_h_spacing;
            set
            {
                Settings.Instance.preserve_h_spacing = value;
                Settings.Save();
            }
        }

        public bool PreserveMultilineArrays
        {
            get => Settings.Instance.PreserveMultilineArrays;
            set
            {
                Settings.Instance.PreserveMultilineArrays = value;
                Settings.Save();
            }
        }

        public bool NormalizeWordOperators
        {
            get => Settings.Instance.NormalizeWordOperators;
            set
            {
                Settings.Instance.NormalizeWordOperators = value;
                Settings.Save();
            }
        }

        public bool PreserveAndThenOperator
        {
            get => Settings.Instance.PreserveAndThenOperator;
            set
            {
                Settings.Instance.PreserveAndThenOperator = value;
                Settings.Save();
            }
        }

        public bool OmitConditionParentheses
        {
            get => Settings.Instance.OmitConditionParentheses;
            set
            {
                Settings.Instance.OmitConditionParentheses = value;
                Settings.Save();
            }
        }

        public static DecompilerSettings DecompilerSettings => Settings.Instance.DecompilerSettings;

        public static string InstanceIdPrefix
        {
            get => Settings.Instance.InstanceIdPrefix;
            set
            {
                Settings.Instance.InstanceIdPrefix = value;
                Settings.Save();
            }
        }

        public bool UpdateButtonEnabled
        {
            get => UpdateAppButton.IsEnabled;
            set => UpdateAppButton.IsEnabled = value;
        }

        public static Visibility UpdaterButtonVisibility => Visibility.Collapsed;

        public SettingsWindow()
        {
            InitializeComponent();
            smooth_scroll.init(this, () => Settings.Instance.smooth_scroll_resources, nameof(Settings.smooth_scroll_resources));
            this.DataContext = this;
            if (PrivateConfiguration.PrivateMode)
            {
                collaborationAssetStatus.Visibility = Visibility.Visible;
                collaborationAssetStatus.IsChecked = Settings.Instance.collab_asset_status;
                collaborationAssetStatus.Checked += (_, _) =>
                {
                    AssetBrowserCollaborationStatus.SetEnabled(true);
                    Settings.Save();
                };
                collaborationAssetStatus.Unchecked += (_, _) =>
                {
                    AssetBrowserCollaborationStatus.SetEnabled(false);
                    Settings.Save();
                };
            }
            if (PrivateConfiguration.PrivateMode && PrivateConfiguration.IsOsmo)
            {
                sharedNativeFolders.Visibility = reviewSharedFolders.Visibility = Visibility.Visible;
                sharedNativeFolders.IsChecked = Collaboration.WinTracking.AreNativeFoldersShared(mainWindow?.FilePath);
                sharedNativeFolders.IsEnabled = NativeCategoryFolders && Collaboration.WinTracking.IsEnabled(mainWindow?.FilePath);
                reviewSharedFolders.IsEnabled = sharedNativeFolders.IsEnabled && sharedNativeFolders.IsChecked == true;
                bool updatingFolderSharingCheck = false;
                void ChangeFolderSharing(bool enable)
                {
                    if (updatingFolderSharingCheck)
                        return;
                    if (!AssetCollections.ConfigureNativeFolderSharing(this, enable))
                    {
                        updatingFolderSharingCheck = true;
                        sharedNativeFolders.IsChecked = Collaboration.WinTracking.AreNativeFoldersShared(mainWindow?.FilePath);
                        updatingFolderSharingCheck = false;
                    }
                    reviewSharedFolders.IsEnabled = sharedNativeFolders.IsEnabled && sharedNativeFolders.IsChecked == true;
                }
                sharedNativeFolders.Checked += (_, _) => ChangeFolderSharing(true);
                sharedNativeFolders.Unchecked += (_, _) => ChangeFolderSharing(false);
                reviewSharedFolders.Click += (_, _) => AssetCollections.ConfigureNativeFolderSharing(this, true);
            }
            UiScaleSettings.Content = NativeSettingsDialogs.make_ui_scale_settings();
            ObjectInspectorSetting.Content = NativeSettingsDialogs.make_object_inspector_setting();
            CodeFeatureSettings.Content = NativeSettingsDialogs.make_code_features(this);
            MusicSettings.Content = NativeSettingsDialogs.make_music_settings();
            DiscordPresenceSettings.Content = NativeSettingsDialogs.make_discord_settings();
            refresh_aseprite_path();
            refresh_audacity_path();
            refresh_gmlive_path();
            if (!is_classic_layout)
            {
                apply_settings_sidebar();
                return;
            }
            Rect work = SystemParameters.WorkArea;
            double desiredHeight = Math.Min(680, Math.Max(480, work.Height - 96));
            SizeToContent = SizeToContent.Manual;
            Height = desiredHeight;
            MaxHeight = Math.Max(desiredHeight, work.Height - 48);
            if (MinHeight > desiredHeight)
                MinHeight = Math.Min(420, desiredHeight);
        }

        private void Window_IsVisibleChanged(object sender, DependencyPropertyChangedEventArgs e)
        {
            if (!IsVisible || IsLoaded)
                return;

            if (Settings.Instance.EnableDarkMode)
                MainWindow.SetDarkTitleBarForWindow(this, true, false);
        }

        private void refresh_aseprite_path()
        {
            string resolved = AsepriteInstallation.find(Settings.Instance.AsepritePath);
            AsepritePathDisplay.IsEnabled = resolved != null;
            AsepritePathDisplay.Text = resolved ?? "(Aseprite is not installed...)";
            AsepritePathDisplay.ToolTip = resolved;
        }

        private void browse_aseprite(object sender, RoutedEventArgs e)
        {
            var picker = new Microsoft.Win32.OpenFileDialog
            {
                Filter = "Aseprite.exe|Aseprite.exe",
                FileName = "Aseprite.exe",
                CheckFileExists = true,
                Multiselect = false
            };
            string current = AsepriteInstallation.find(Settings.Instance.AsepritePath);
            if (current != null)
                picker.InitialDirectory = System.IO.Path.GetDirectoryName(current);
            if (picker.ShowDialog(this) != true)
                return;
            string selected = AsepriteInstallation.validate(picker.FileName);
            if (selected == null)
                return;
            Settings.Instance.AsepritePath = selected;
            Settings.Save();
            refresh_aseprite_path();
        }

        private void refresh_audacity_path()
        {
            string resolved = AudacityInstallation.find(Settings.Instance.AudacityPath);
            AudacityPathDisplay.IsEnabled = resolved != null;
            AudacityPathDisplay.Text = resolved ?? "(Audacity is not installed...)";
            AudacityPathDisplay.ToolTip = resolved;
        }

        private void browse_audacity(object sender, RoutedEventArgs e)
        {
            var picker = new Microsoft.Win32.OpenFileDialog
            {
                Filter = "Audacity.exe|Audacity.exe",
                FileName = "Audacity.exe",
                CheckFileExists = true,
                Multiselect = false
            };
            string current = AudacityInstallation.find(Settings.Instance.AudacityPath);
            if (current != null)
                picker.InitialDirectory = System.IO.Path.GetDirectoryName(current);
            if (picker.ShowDialog(this) != true)
                return;
            string selected = AudacityInstallation.validate(picker.FileName);
            if (selected == null)
                return;
            Settings.Instance.AudacityPath = selected;
            Settings.Save();
            refresh_audacity_path();
        }

        private void refresh_gmlive_path()
        {
            string resolved = gmlive_installation.find(Settings.Instance.gmlive_path);
            GmlivePathDisplay.IsEnabled = resolved != null;
            GmlivePathDisplay.Text = resolved ?? "(GMLive is not selected...)";
            GmlivePathDisplay.ToolTip = resolved;
            if (GmliveAllLiveCheck != null)
            {
                GmliveAllLiveCheck.IsEnabled = resolved != null;
                GmliveAllLiveCheck.IsChecked = Settings.Instance.gmlive_all_live;
            }
        }

        private void toggle_gmlive_all_live(object sender, RoutedEventArgs e)
        {
            Settings.Instance.gmlive_all_live = GmliveAllLiveCheck?.IsChecked == true;
            Settings.Save();
        }

        private void browse_gmlive(object sender, RoutedEventArgs e)
        {
            var picker = new Microsoft.Win32.OpenFileDialog
            {
                Filter = "GMLive package (*.yymps)|*.yymps",
                CheckFileExists = true,
                Multiselect = false
            };
            string current = gmlive_installation.find(Settings.Instance.gmlive_path);
            if (current != null)
                picker.InitialDirectory = System.IO.Path.GetDirectoryName(current);
            if (picker.ShowDialog(this) != true)
                return;
            string selected = gmlive_installation.validate(picker.FileName);
            if (selected == null)
                return;
            Settings.Instance.gmlive_path = selected;
            Settings.Save();
            refresh_gmlive_path();
        }

        private void AppDataButton_Click(object sender, RoutedEventArgs e)
        {
            MainWindow.OpenFolder(Settings.AppDataFolder);
        }

        private void UpdateAppButton_Click(object sender, RoutedEventArgs e)
        {
            ((MainWindow)Owner).UpdateApp(this);
        }

        private void GMLSettingsButton_Click(object sender, RoutedEventArgs e)
        {
            GMLSettingsWindow settings = new(Settings.Instance);
            settings.Owner = this;
            settings.ShowDialog();
            Settings.Save();
        }
    }
}
