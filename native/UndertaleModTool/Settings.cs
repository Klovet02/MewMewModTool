using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Runtime.CompilerServices;
using System.Diagnostics.CodeAnalysis;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using Underanalyzer.Decompiler;

namespace UndertaleModTool
{
    public enum CodeIndentMode
    {
        Off,
        Keep,
        ClosingBrace,
        Braces,
        Full
    }

    public class Settings : INotifyPropertyChanged
    {
        public static readonly string AppDataFolder = Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "MewMewModTool", "native");

        private static readonly string previous_settings_path = Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "UndertaleModTool", "settings.json");
        private static readonly object save_gate = new();

        public bool FeatherDeltaruneProfileMigrationApplied { get; set; } = true;
        public bool FeatherUndertaleProfileMigrationApplied { get; set; } = true;
        public bool NativePresetsImported { get; set; }
        public int NativePresetRevision { get; set; }
        public bool NativeWelcomePresetsImported { get; set; }
        
        // actual settings
        public double UiScale { get; set; } = 1.0;
        public bool KeepUiTextUnscaled { get; set; }
        [JsonPropertyName("PizzaTowerEnumResolution")]
        public bool pt_enum_resolve { get; set; }
        [JsonPropertyName("SaveExtensionlessWinBackup")]
        public bool save_win_backup { get; set; }
        public List<DataFileMirrorRule> WinMirrorRules { get; set; } = new();

        private bool migrate_feather_profiles()
        {
            var installedProfiles = global::FeatherGameProfiles.installed_profiles(FeatherGameProfiles);
            bool migrate = !FeatherDeltaruneProfileMigrationApplied;
            if (migrate && !installedProfiles.Contains(global::FeatherGameProfiles.Deltarune, StringComparer.OrdinalIgnoreCase))
                installedProfiles.Insert(0, global::FeatherGameProfiles.Deltarune);
            bool migrateUndertale = !FeatherUndertaleProfileMigrationApplied;
            if (migrateUndertale && !installedProfiles.Contains(global::FeatherGameProfiles.Undertale, StringComparer.OrdinalIgnoreCase))
            {
                int deltaruneIndex = installedProfiles.FindIndex(name => string.Equals(name,
                    global::FeatherGameProfiles.Deltarune, StringComparison.OrdinalIgnoreCase));
                installedProfiles.Insert(deltaruneIndex >= 0 ? deltaruneIndex + 1 : 0, global::FeatherGameProfiles.Undertale);
            }
            var (selectedProfile, pendingProfile) = global::FeatherGameProfiles.sync_selection(
                FeatherGameProfile, PendingPrivateFeatherProfile, installedProfiles);
            var persisted = global::FeatherGameProfiles.persisted_profiles(installedProfiles);
            bool changed = migrate || migrateUndertale ||
                !string.Equals(FeatherGameProfile, selectedProfile, StringComparison.Ordinal) ||
                !string.Equals(PendingPrivateFeatherProfile, pendingProfile, StringComparison.Ordinal) ||
                FeatherGameProfiles == null || !FeatherGameProfiles.SequenceEqual(persisted, StringComparer.Ordinal);
            FeatherGameProfile = selectedProfile;
            PendingPrivateFeatherProfile = pendingProfile;
            FeatherGameProfiles = persisted;
            FeatherDeltaruneProfileMigrationApplied = true;
            FeatherUndertaleProfileMigrationApplied = true;
            return changed;
        }

        /// <summary>
        /// Whether file associations settings should be prompted for on startup.
        /// </summary>
        public static bool ShouldPromptForAssociations { get; set; } = false;

        public string Version { get; set; } = MainWindow.Version;
        public string GameMakerStudioPath { get; set; } = "%appdata%\\GameMaker-Studio";
        public string GameMakerStudio2RuntimesPath { get; set; } = "%ProgramData%\\GameMakerStudio2\\Cache\\runtimes";
        public string AsepritePath { get; set; } = "";
        public string AudacityPath { get; set; } = "";
        public string gmlive_path { get; set; } = "";
        public bool gmlive_all_live { get; set; }
        public bool SoloLayer { get; set; }
        public bool SnapToGrid { get; set; }
        public bool ShowGrid { get; set; } = true;
        public bool ShowRoomInstanceBounds { get; set; }
        public bool PreviewCreationCode { get; set; } = true;
        private bool inspector_room_preview;
        public bool InspectorRoomPreview
        {
            get => inspector_room_preview;
            set => set_appearance_option(ref inspector_room_preview, value);
        }
        public List<string> FeatherGameProfiles { get; set; } = new() { "DELTARUNE", "UNDERTALE" };
        public List<string> held_colors { get; set; } = new();
        public bool show_held_colors { get; set; }
        public bool use_classic_settings { get; set; }
        public string settings_layout { get; set; } = "top_bar";
        public List<tile_brush_entry> tile_brushes { get; set; } = new();
        public List<tile_library_entry> tile_libraries { get; set; } = new();
        public string FeatherGameProfile { get; set; } = "DELTARUNE";
        public string PendingPrivateFeatherProfile { get; set; } = string.Empty;

        internal void select_feather_profile(string profile)
        {
            profile = global::FeatherGameProfiles.clean_name(profile);
            if (!string.Equals(FeatherGameProfile, profile, StringComparison.OrdinalIgnoreCase))
                PendingPrivateFeatherProfile = string.Empty;
            FeatherGameProfile = profile;
        }
        public bool AssetOrderSwappingEnabled { get; set; } = false;
        public bool AutomaticFileAssociation { get; set; } = false;
        public bool TempRunMessageShow { get; set; } = true;

        [JsonPropertyName("DiscordRichPresenceEnabled")]
        public bool discord_presence { get; set; }
        public bool DiscordShowProjectName { get; set; } = true;
        [JsonPropertyName("DiscordShowCurrentResource")]
        public bool discord_show_resource { get; set; }
        [JsonPropertyName("DiscordShowBackgroundMusic")]
        public bool discord_show_bgm { get; set; } = true;
        public bool DiscordShowElapsedTime { get; set; } = true;
        public string SharedMusicRepository { get; set; } = string.Empty;
        public bool BackgroundMusicEnabled { get; set; }
        [JsonPropertyName("BackgroundMusicShowNowPlaying")]
        public bool bgm_now_playing { get; set; } = true;
        [JsonPropertyName("BackgroundMusicNotificationSize")]
        public int bgm_popup_size { get; set; } = 100;
        internal const int BackgroundMusicDiscStyleCount = 13;
        [JsonPropertyName("BackgroundMusicDiscStyle")]
        public int bgm_disc_style { get; set; }
        [JsonPropertyName("BackgroundMusicFadeOnTempRun")]
        public bool bgm_fade_on_run { get; set; } = true;
        public int BackgroundMusicVolume { get; set; } = 25;
        public BackgroundMusicMode BackgroundMusicMode { get; set; } = BackgroundMusicMode.LoopTrack;
        [JsonPropertyName("BackgroundMusicFadeSeconds")]
        public int bgm_fade_sec { get; set; } = 3;
        [JsonPropertyName("BackgroundMusicPlaylists")]
        public PlaylistState bgm_playlists { get; set; } = PlaylistState.Empty;

        public bool WarnOnClose { get; set; } = true;

        private double _globalGridWidth = 20;
        private double _globalGridHeight = 20;
        public double GlobalGridWidth { get => _globalGridWidth; set { if (value >= 0) _globalGridWidth = value; } }
        public bool GridWidthEnabled { get; set; } = false;
        public double GlobalGridHeight { get => _globalGridHeight; set { if (value >= 0) _globalGridHeight = value; } }
        public bool GridHeightEnabled { get; set; } = false;

        public double GlobalGridThickness { get; set; } = 1;
        public bool GridThicknessEnabled { get; set; } = false;

        public string TransparencyGridColor1 { get; set; } = "#FF666666";
        public string TransparencyGridColor2 { get; set; } = "#FF999999";

        public bool EnableDarkMode { get; set; } = false;
        public bool ShowDebuggerOption { get; set; } = false;
        public DecompilerSettings DecompilerSettings { get; set; }
        public const string DefaultInstanceIdPrefix = "inst_";
        public string InstanceIdPrefix { get; set; } = DefaultInstanceIdPrefix;

        public bool ShowNullEntriesInResourceTree { get; set; } = false;

        public WindowPlacementExtensions.WindowPlacement? MainWindowPlacement { get; set; } = null;
        public bool RememberWindowPlacements { get; set; } = false;

        public bool RecompileAllCodeSourcesOnProjectSave { get; set; } = false;
        public bool recompile_on_data_save { get; set; } = false;

        public bool CodeFolding { get; set; } = true;
        public bool NormalizeWordOperators { get; set; } = true;
        public bool PreserveAndThenOperator { get; set; }
        public bool OmitConditionParentheses { get; set; }
        public bool PreserveSourceComments { get; set; } = true;
        [JsonPropertyName("PreserveSymbolicResourceNames")]
        public bool preserve_resource_names { get; set; } = true;
        [JsonPropertyName("InferForLoopsFromWhilePatterns")]
        public bool infer_for_loops { get; set; } = true;
        public int CodeTabSize { get; set; } = 4;
        public string CodeTabType { get; set; } = "Space";
        public bool CodeWhitespace { get; set; }
        [JsonPropertyName("CodeAllowSelectionDragDrop")]
        public bool code_drag_drop { get; set; } = true;
        public bool CodeAllowOverwriteMode { get; set; } = true;
        [JsonPropertyName("CodeStrictSelectionCommenting")]
        public bool code_strict_comment { get; set; } = true;
        public bool CodeOverscroll { get; set; }
        public bool SmoothScrolling { get; set; }
        public bool smooth_scroll_assets { get; set; }
        public bool smooth_scroll_resources { get; set; }
        public bool CodeIndentGuides { get; set; } = true;
        public bool AutoClosePairs { get; set; } = true;
        public bool CodeAutoExtendComments { get; set; } = true;
        public CodeIndentMode CodeAutoIndentMode { get; set; } = CodeIndentMode.ClosingBrace;
        public bool CodeShowDisassemblyTab { get; set; }
        public bool FunctionDescriptions { get; set; } = true;
        public bool ObjectDescriptions { get; set; } = true;
        [JsonPropertyName("FeatherDiagnosticsUnderline")]
        public bool feather_diag_underline { get; set; } = true;
        [JsonPropertyName("FeatherIntegratedProblems")]
        public bool feather_problems_panel { get; set; } = true;
        [JsonPropertyName("FeatherDiagnosticsOnScrollbar")]
        public bool feather_diag_scrollbar { get; set; }
        public bool FeatherLiveDiagnostics { get; set; } = true;
        [JsonPropertyName("FeatherDiagnosticsSyntax")]
        public bool feather_diag_syntax { get; set; } = true;
        [JsonPropertyName("FeatherDiagnosticsUnusedLocals")]
        public bool feather_diag_unused_locals { get; set; } = true;
        [JsonPropertyName("FeatherDiagnosticsDeadAssignments")]
        public bool feather_diag_overwritten { get; set; } = true;
        [JsonPropertyName("FeatherDiagnosticsUnknownMembers")]
        public bool feather_diag_unknown_vars { get; set; } = false;
        [JsonPropertyName("FeatherDiagnosticsShadowing")]
        public bool feather_diag_shadowing { get; set; } = false;
        [JsonPropertyName("FeatherDiagnosticsTypeConflicts")]
        public bool feather_diag_types { get; set; } = false;
        [JsonPropertyName("FeatherDiagnosticsInvalidInstances")]
        public bool feather_diag_instances { get; set; } = false;
        [JsonPropertyName("FeatherDelayDiagnosticsWhileEditing")]
        public bool feather_delay_edit { get; set; } = true;
        public bool FunnyFeather { get; set; }
        [JsonPropertyName("FeatherHover")]
        public bool tooltip_hover { get; set; } = true;
        public bool Autocomplete { get; set; } = true;
        [JsonPropertyName("AutocompleteObjectVariables")]
        public bool autocomplete_obj_vars { get; set; } = false;
        public bool autocomplete_global_variables { get; set; }
        public bool load_rooms { get; set; }
        private bool resource_tree_name;
        public bool rename_asset_browser
        {
            get => resource_tree_name;
            set => set_appearance_option(ref resource_tree_name, value);
        }
        public bool CompletionAfterSpace { get; set; } = false;
        public bool CompletionInArguments { get; set; } = false;
        public bool ParameterTooltip { get; set; } = false;
        [JsonPropertyName("FeatherDialogueExpressionPicker")]
        public bool dialogue_face_picker { get; set; } = true;
        public bool FeatherDialogueOverflow { get; set; } = true;
        [JsonPropertyName("FeatherHoverSpritePreview")]
        public bool tooltip_sprite_preview { get; set; } = true;
        [JsonPropertyName("FeatherAnimateHoverSpritePreview")]
        public bool tooltip_sprite_animate { get; set; } = true;
        public int TooltipSpriteSpeedStep { get; set; }
        public bool FeatherItemDescriptions { get; set; } = true;
        [JsonPropertyName("CodeHighlightSelectionMatches")]
        public bool code_highlight_matches { get; set; } = true;
        [JsonPropertyName("CodeHighlightSymbolPairs")]
        public bool code_highlight_pairs { get; set; } = true;
        [JsonPropertyName("CodeMiddleClickShowInInspector")]
        public bool code_wheel_inspector { get; set; } = true;
        [JsonPropertyName("CodeTrimLeadingWhitespaceOnBackspace")]
        public bool code_trim_backspace { get; set; }
        private bool hide_gml_prefixes = true;
        public bool HideGmlPrefixes
        {
            get => hide_gml_prefixes;
            set => set_appearance_option(ref hide_gml_prefixes, value);
        }
        private bool simplify_anonymous_function_names;
        public bool SimplifyAnonymousFunctionNames
        {
            get => simplify_anonymous_function_names;
            set => set_appearance_option(ref simplify_anonymous_function_names, value);
        }
        public bool ReuseSearchInCodeWindow { get; set; }
        public double FlagDescriptionHeight { get; set; } = 96;
        public string AssetBrowserIconSize { get; set; } = "Medium";
        public bool SmartResourceSearch { get; set; } = true;
        public bool HierarchicalScripts { get; set; } = true;
        [JsonPropertyName("CollaborationAssetStatusIndicators")]
        public bool collab_asset_status { get; set; }
        public bool NativeCategoryFolders { get; set; } = true;
        [JsonPropertyName("PreserveSourceLineSpacing")]
        public bool preserve_line_spacing { get; set; } = true;
        [JsonPropertyName("PreserveSourceIndentation")]
        public bool preserve_indent { get; set; }
        [JsonPropertyName("PreserveSourceHorizontalSpacing")]
        public bool preserve_h_spacing { get; set; }
        public bool PreserveMultilineArrays { get; set; }
        public bool LocalCodeHistory { get; set; } = true;
        [JsonPropertyName("GameMakerAppearanceWindowChrome")]
        public bool gm_window_chrome { get; set; } = true;
        [JsonPropertyName("GameMakerAppearanceDisablePopupAnimations")]
        public bool gm_no_popup_anim { get; set; }
        public string ThemeActivePresetName { get; set; } = "";
        public WelcomeAppearanceProfile WelcomeAppearance { get; set; } = new();
        public string ThemeWelcomeTile1Color { get; set; } = "#FE9297";
        public string ThemeWelcomeTile2Color { get; set; } = "#887AB1";
        public string ThemeWindowColor { get; set; } = "#202020";
        public string ThemeControlColor { get; set; } = "#302B2D";
        public string ThemeControlLightColor { get; set; } = "#48373B";
        public string ThemeBorderColor { get; set; } = "#6A444B";
        public string ThemeTextColor { get; set; } = "#E2E2E2";
        public string ThemeGrayTextColor { get; set; } = "#9B8C8F";
        public string ThemeTooltipTextColor { get; set; } = "#E2E2E2";
        public string ThemeInactiveSelectionColor { get; set; } = "#6A444B";
        public string ThemeHighlightColor { get; set; } = "#FD9297";
        public string ThemeHighlightTextColor { get; set; } = "#202020";
        public string ThemeRoomBackgroundColor { get; set; } = "#000000";
        public string ThemeRoomGridColor { get; set; } = "#404040";
        public string ThemeEditorBackgroundColor { get; set; } = "#181516";
        public string ThemeEditorTextColor { get; set; } = "#E6E6E6";
        public string ThemeEditorLineNumbersColor { get; set; } = "#81777A";
        public string ThemeEditorSelectionColor { get; set; } = "#6A444B";
        public string ThemeEditorSelectionTextColor { get; set; } = "#FFFFFF";
        public string RainbowBracketColor1 { get; set; } = "#FFD75F";
        public string RainbowBracketColor2 { get; set; } = "#FF6FD8";
        public string RainbowBracketColor3 { get; set; } = "#5FD7FF";
        public string RainbowBracketColor4 { get; set; } = "#AF87FF";
        public string RainbowCurlyOnlyColor { get; set; } = "#FFD75F";
        public string CodeCommentColor { get; set; } = "#5B995B";
        public string CodeStringColor { get; set; } = "#FFFF00";
        public string CodeTemplateStringFieldColor { get; set; } = "#C0C0C0";
        public string CodeIdentifierColor { get; set; } = "#B2B1FF";
        public string CodeFunctionColor { get; set; } = "#B2B1FF";
        public string CodeInternalFunctionColor { get; set; } = "#B2B1FF";
        public string CodeArgumentColor { get; set; } = "#FFF899";
        public string CodeNumberColor { get; set; } = "#FF6464";
        public string CodeKeywordColor { get; set; } = "#F9B46F";
        public string CodeConstantColor { get; set; } = "#FF8080";

        public string LightRainbowBracketColor1 { get; set; } = "#0070C0";
        public string DraculaRainbowBracketColor1 { get; set; } = "#FF79C6";
        internal string ActiveRainbowBracketColor1 => Theme == "Dracula" ? NativeTheme.valid_color(DraculaRainbowBracketColor1, "#FF79C6") : NativeTheme.is_dark(this, true) ? NativeTheme.valid_color(RainbowBracketColor1, "#FFD75F") : NativeTheme.valid_color(LightRainbowBracketColor1, "#0070C0");
        public string LightRainbowBracketColor2 { get; set; } = "#C02020";
        public string DraculaRainbowBracketColor2 { get; set; } = "#8BE9FD";
        internal string ActiveRainbowBracketColor2 => Theme == "Dracula" ? NativeTheme.valid_color(DraculaRainbowBracketColor2, "#8BE9FD") : NativeTheme.is_dark(this, true) ? NativeTheme.valid_color(RainbowBracketColor2, "#FF6FD8") : NativeTheme.valid_color(LightRainbowBracketColor2, "#C02020");
        public string LightRainbowBracketColor3 { get; set; } = "#2A8A10";
        public string DraculaRainbowBracketColor3 { get; set; } = "#50FA7B";
        internal string ActiveRainbowBracketColor3 => Theme == "Dracula" ? NativeTheme.valid_color(DraculaRainbowBracketColor3, "#50FA7B") : NativeTheme.is_dark(this, true) ? NativeTheme.valid_color(RainbowBracketColor3, "#5FD7FF") : NativeTheme.valid_color(LightRainbowBracketColor3, "#2A8A10");
        public string LightRainbowBracketColor4 { get; set; } = "#8A20C0";
        public string DraculaRainbowBracketColor4 { get; set; } = "#BD93F9";
        internal string ActiveRainbowBracketColor4 => Theme == "Dracula" ? NativeTheme.valid_color(DraculaRainbowBracketColor4, "#BD93F9") : NativeTheme.is_dark(this, true) ? NativeTheme.valid_color(RainbowBracketColor4, "#AF87FF") : NativeTheme.valid_color(LightRainbowBracketColor4, "#8A20C0");
        public string LightRainbowCurlyOnlyColor { get; set; } = "#0004F7";
        public string DraculaRainbowCurlyOnlyColor { get; set; } = "#FF79C6";
        internal string ActiveRainbowCurlyOnlyColor => Theme == "Dracula" ? NativeTheme.valid_color(DraculaRainbowCurlyOnlyColor, "#FF79C6") : NativeTheme.is_dark(this, true) ? NativeTheme.valid_color(RainbowCurlyOnlyColor, "#FFD75F") : NativeTheme.valid_color(LightRainbowCurlyOnlyColor, "#0004F7");
        public string LightCodeCommentColor { get; set; } = "#027F00";
        public string DraculaCodeCommentColor { get; set; } = "#6272A4";
        internal string ActiveCodeCommentColor => Theme == "Dracula" ? NativeTheme.valid_color(DraculaCodeCommentColor, "#6272A4") : NativeTheme.is_dark(this, true) ? NativeTheme.valid_color(CodeCommentColor, "#5B995B") : NativeTheme.valid_color(LightCodeCommentColor, "#027F00");
        public string LightCodeStringColor { get; set; } = "#000099";
        public string DraculaCodeStringColor { get; set; } = "#F1FA8C";
        internal string ActiveCodeStringColor => Theme == "Dracula" ? NativeTheme.valid_color(DraculaCodeStringColor, "#F1FA8C") : NativeTheme.is_dark(this, true) ? NativeTheme.valid_color(CodeStringColor, "#FFFF00") : NativeTheme.valid_color(LightCodeStringColor, "#000099");
        public string LightCodeTemplateStringFieldColor { get; set; } = "#333333";
        public string DraculaCodeTemplateStringFieldColor { get; set; } = "#FF79C6";
        internal string ActiveCodeTemplateStringFieldColor => Theme == "Dracula" ? NativeTheme.valid_color(DraculaCodeTemplateStringFieldColor, "#FF79C6") : NativeTheme.is_dark(this, true) ? NativeTheme.valid_color(CodeTemplateStringFieldColor, "#C0C0C0") : NativeTheme.valid_color(LightCodeTemplateStringFieldColor, "#333333");
        public string LightCodeIdentifierColor { get; set; } = "#58587F";
        public string DraculaCodeIdentifierColor { get; set; } = "#FFB86C";
        internal string ActiveCodeIdentifierColor => Theme == "Dracula" ? NativeTheme.valid_color(DraculaCodeIdentifierColor, "#FFB86C") : NativeTheme.is_dark(this, true) ? NativeTheme.valid_color(CodeIdentifierColor, "#B2B1FF") : NativeTheme.valid_color(LightCodeIdentifierColor, "#58587F");
        public string LightCodeFunctionColor { get; set; } = "#BF0000";
        public string DraculaCodeFunctionColor { get; set; } = "#50FA7B";
        internal string ActiveCodeFunctionColor => Theme == "Dracula" ? NativeTheme.valid_color(DraculaCodeFunctionColor, "#50FA7B") : NativeTheme.is_dark(this, true) ? NativeTheme.valid_color(CodeFunctionColor, "#B2B1FF") : NativeTheme.valid_color(LightCodeFunctionColor, "#BF0000");
        public string LightCodeInternalFunctionColor { get; set; } = "#990000";
        public string DraculaCodeInternalFunctionColor { get; set; } = "#50FA7B";
        internal string ActiveCodeInternalFunctionColor => Theme == "Dracula" ? NativeTheme.valid_color(DraculaCodeInternalFunctionColor, "#50FA7B") : NativeTheme.is_dark(this, true) ? NativeTheme.valid_color(CodeInternalFunctionColor, "#B2B1FF") : NativeTheme.valid_color(LightCodeInternalFunctionColor, "#990000");
        public string LightCodeArgumentColor { get; set; } = "#4C4CFF";
        public string DraculaCodeArgumentColor { get; set; } = "#F8F8F2";
        internal string ActiveCodeArgumentColor => Theme == "Dracula" ? NativeTheme.valid_color(DraculaCodeArgumentColor, "#F8F8F2") : NativeTheme.is_dark(this, true) ? NativeTheme.valid_color(CodeArgumentColor, "#FFF899") : NativeTheme.valid_color(LightCodeArgumentColor, "#4C4CFF");
        public string LightCodeNumberColor { get; set; } = "#FF3030";
        public string DraculaCodeNumberColor { get; set; } = "#BD93F9";
        internal string ActiveCodeNumberColor => Theme == "Dracula" ? NativeTheme.valid_color(DraculaCodeNumberColor, "#BD93F9") : NativeTheme.is_dark(this, true) ? NativeTheme.valid_color(CodeNumberColor, "#FF6464") : NativeTheme.valid_color(LightCodeNumberColor, "#FF3030");
        public string LightCodeKeywordColor { get; set; } = "#0004F7";
        public string DraculaCodeKeywordColor { get; set; } = "#FF79C6";
        internal string ActiveCodeKeywordColor => Theme == "Dracula" ? NativeTheme.valid_color(DraculaCodeKeywordColor, "#FF79C6") : NativeTheme.is_dark(this, true) ? NativeTheme.valid_color(CodeKeywordColor, "#F9B46F") : NativeTheme.valid_color(LightCodeKeywordColor, "#0004F7");
        public string LightCodeConstantColor { get; set; } = "#7F4C4C";
        public string DraculaCodeConstantColor { get; set; } = "#BD93F9";
        internal string ActiveCodeConstantColor => Theme == "Dracula" ? NativeTheme.valid_color(DraculaCodeConstantColor, "#BD93F9") : NativeTheme.is_dark(this, true) ? NativeTheme.valid_color(CodeConstantColor, "#FF8080") : NativeTheme.valid_color(LightCodeConstantColor, "#7F4C4C");
        public bool RainbowBrackets { get; set; } = true;
        public bool RainbowTernaries { get; set; } = true;
        public bool CodeEditorLigatures { get; set; } = false;
        public bool CodeShowLineNumbers { get; set; } = true;
        [JsonPropertyName("CodeShowDialogueBoxIndexes")]
        public bool code_dialogue_indexes { get; set; }
        [JsonPropertyName("SelectedAssetBrowserLayoutPreset")]
        public string asset_layout_preset { get; set; }
        [JsonPropertyName("CodeHighlightCurrentLine")]
        public bool code_highlight_line { get; set; } = true;
        public bool CodeHideMetadata { get; set; }
        public event PropertyChangedEventHandler PropertyChanged;

        private void set_appearance_option(ref bool field, bool value, [CallerMemberName] string property = null)
        {
            if (field == value)
                return;
            field = value;
            PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(property));
        }

        private bool game_maker_appearance = true;
        [JsonPropertyName("GameMakerAppearance")]
        public bool gm_appearance
        {
            get => game_maker_appearance;
            set => set_appearance_option(ref game_maker_appearance, value);
        }
        [JsonPropertyName("GameMakerAppearanceUseIdeFont")]
        public bool gm_ide_font { get; set; } = true;
        private bool game_maker_compact_controls = true;
        [JsonPropertyName("GameMakerAppearanceCompactControls")]
        public bool gm_compact_controls
        {
            get => game_maker_compact_controls;
            set => set_appearance_option(ref game_maker_compact_controls, value);
        }
        private bool game_maker_style_asset_tree = true;
        [JsonPropertyName("GameMakerAppearanceStyleAssetTree")]
        public bool gm_style_tree
        {
            get => game_maker_style_asset_tree;
            set => set_appearance_option(ref game_maker_style_asset_tree, value);
        }
        private bool game_maker_style_panels = true;
        [JsonPropertyName("GameMakerAppearanceStylePanels")]
        public bool gm_style_panels
        {
            get => game_maker_style_panels;
            set => set_appearance_option(ref game_maker_style_panels, value);
        }
        private bool game_maker_style_menus_toolbars = true;
        [JsonPropertyName("GameMakerAppearanceStyleMenusToolbars")]
        public bool gm_style_menus
        {
            get => game_maker_style_menus_toolbars;
            set => set_appearance_option(ref game_maker_style_menus_toolbars, value);
        }
        private bool game_maker_accent_tabs;
        [JsonPropertyName("GameMakerAppearanceAccentTabs")]
        public bool gm_accent_tabs
        {
            get => game_maker_accent_tabs;
            set => set_appearance_option(ref game_maker_accent_tabs, value);
        }
        [JsonPropertyName("GameMakerAppearanceThinScrollbars")]
        public bool gm_thin_scrollbars { get; set; } = true;
        [JsonPropertyName("GameMakerRoomEmbeddedElements")]
        public bool gm_embedded_elements { get; set; } = true;
        [JsonPropertyName("GameMakerRoomElementsVisible")]
        public bool gm_room_elements { get; set; } = true;
        public bool GameMakerDockLayout { get; set; } = true;
        [JsonPropertyName("GameMakerInspectorVisible")]
        public bool gm_inspector { get; set; } = true;
        private bool game_maker_object_inspector = true;
        [JsonPropertyName("GameMakerObjectInspector")]
        public bool gm_obj_inspector
        {
            get => game_maker_object_inspector;
            set => set_appearance_option(ref game_maker_object_inspector, value);
        }
        private bool enhanced_sprite_preview = true;
        public bool EnhancedSpritePreview
        {
            get => enhanced_sprite_preview;
            set => set_appearance_option(ref enhanced_sprite_preview, value);
        }
        [JsonPropertyName("GameMakerAssetBrowserVisible")]
        public bool gm_asset_browser { get; set; } = true;
        [JsonPropertyName("AssetBrowserDockPosition")]
        public string asset_dock_pos { get; set; } = "Right";
        [JsonPropertyName("CodeArgumentAliasColorStyle")]
        public string code_arg_alias_style { get; set; } = "LocalVariable";
        public string Theme { get; set; } = "MewMewPink";
        public string ThemeTooltipTextMode { get; set; } = "Normal";
        public string RainbowBracketMode { get; set; } = "Rainbow";
        public string CodeEditorFontFamily { get; set; } = "";
        [JsonPropertyName("GameMakerAppearanceSkin")]
        public string gm_skin { get; set; } = "Dark";
        [JsonPropertyName("GameMakerAppearancePreviousTheme")]
        public string gm_prev_theme { get; set; } = "MewMewPink";
        public double CodeEditorFontSize { get; set; }
        public int UndoRedoStackLimit { get; set; } = 200;

        public static Settings Instance { get; private set; }

        public static JsonSerializerOptions JsonOptions = new()
        {
            WriteIndented = true,
            AllowTrailingCommas = true,
            ReadCommentHandling = JsonCommentHandling.Skip,
            Encoder = System.Text.Encodings.Web.JavaScriptEncoder.UnsafeRelaxedJsonEscaping
        };

        public Settings()
        {
            Instance = this;
        }

        public static void Load()
        {
            if (Instance != null)
                return;

            try
            {
                string path = Path.Join(AppDataFolder, "settings.json");
                bool first_native_load = !File.Exists(path);
                if (first_native_load)
                {
                    if (File.Exists(previous_settings_path))
                        JsonSerializer.Deserialize<Settings>(File.ReadAllBytes(previous_settings_path), JsonOptions);
                    else
                        _ = new Settings() { DecompilerSettings = new() };
                    Instance ??= new Settings();
                    Instance.AutomaticFileAssociation = false;
                    Instance.RecompileAllCodeSourcesOnProjectSave = false;
                    ShouldPromptForAssociations = false;
                }
                else
                    JsonSerializer.Deserialize<Settings>(File.ReadAllBytes(path), JsonOptions);

                Instance ??= new Settings();
                bool changed = first_native_load;

                double normalized_scale = double.IsFinite(Instance.UiScale) ? Math.Clamp(Math.Round(Instance.UiScale * 100), 60, 120) / 100.0 : 1.0;
                if (Instance.UiScale != normalized_scale)
                {
                    Instance.UiScale = normalized_scale;
                    changed = true;
                }
                Instance.bgm_playlists = PlaylistState.clean(Instance.bgm_playlists);
                Instance.bgm_popup_size = Math.Clamp(Instance.bgm_popup_size, 50, 100);
                Instance.bgm_disc_style = Math.Clamp(Instance.bgm_disc_style, 0, BackgroundMusicDiscStyleCount - 1);
                Instance.BackgroundMusicVolume = Math.Clamp(Instance.BackgroundMusicVolume, 0, 100);
                Instance.bgm_fade_sec = Math.Clamp(Instance.bgm_fade_sec, 0, 30);
                if (!Enum.IsDefined(Instance.BackgroundMusicMode))
                    Instance.BackgroundMusicMode = BackgroundMusicMode.LoopTrack;
                changed |= Instance.migrate_feather_profiles();
                if (Instance.AssetOrderSwappingEnabled)
                {
                    Instance.AssetOrderSwappingEnabled = false;
                    changed = true;
                }
                if (!Enum.IsDefined(Instance.CodeAutoIndentMode))
                {
                    Instance.CodeAutoIndentMode = CodeIndentMode.ClosingBrace;
                    changed = true;
                }
                if (Instance.AssetBrowserIconSize is not ("Small" or "Medium" or "Large"))
                {
                    Instance.AssetBrowserIconSize = "Medium";
                    changed = true;
                }
                if (Instance.Version != MainWindow.Version)
                {
                    changed = true;
                    // TODO: When necessary, account for any version upgrades
                }

                // If no settings were supplied at all, generate a new one (can be caused from downgrading)
                Instance.DecompilerSettings ??= new();

                // Auto-remove "argument{0}" syntax (become "arg{0}" by default)
                if (Instance.DecompilerSettings.UnknownArgumentNamePattern == "argument{0}")
                {
                    Instance.DecompilerSettings.UnknownArgumentNamePattern = "arg{0}";
                }

                // Update the version to this version
                Instance.Version = MainWindow.Version;
                if (changed)
                {
                    // Update settings to new version on disk as well
                    Save();
                }
            } 
            catch (Exception e)
            {
                MessageBox.Show($"Failed to load settings.json! Using default values.\n{e.Message}");
                new Settings() { DecompilerSettings = new() };
            }
        }

        internal UndertaleModLib.Compiler.CodeFormatting.Options source_formatting() =>
            new(preserve_h_spacing, preserve_indent, preserve_line_spacing)
            {
                KeepComments = PreserveSourceComments,
                KeepNames = preserve_resource_names,
                NormalizeWordOperators = NormalizeWordOperators,
                PreserveAndThenOperator = PreserveAndThenOperator,
                OmitConditionParentheses = OmitConditionParentheses,
                KeepMultilineArrays = PreserveMultilineArrays,
                TabSize = CodeTabSize
            };

        public static void Save()
        {
            try
            {
                lock (save_gate)
                {
                    using var gate = new Mutex(false, @"Local\MewMewModTool.SettingsWrite");
                    bool entered;
                    try
                    {
                        entered = gate.WaitOne(5000);
                    }
                    catch (AbandonedMutexException)
                    {
                        entered = true;
                    }
                    if (!entered)
                        throw new TimeoutException("Settings write timed out.");
                    try
                    {
                        Directory.CreateDirectory(AppDataFolder);
                        string path = Path.Join(AppDataFolder, "settings.json");
                        if (InstanceThemes.IsOverride)
                        {
                            var snapshot = JsonSerializer.SerializeToNode(Instance, JsonOptions).AsObject();
                            var defaults = InstanceThemes.PreserveDefault(snapshot, path);
                            AtomicFileWrite.Write(path, stream => JsonSerializer.Serialize(stream, defaults, JsonOptions));
                        }
                        else
                            AtomicFileWrite.Write(path, stream => JsonSerializer.Serialize(stream, Instance, JsonOptions));
                    }
                    finally
                    {
                        gate.ReleaseMutex();
                    }
                }
            }
            catch (Exception e)
            {
                MessageBox.Show($"Failed to save settings.json!\n{e.Message}");
            }
        }
    }

    /// <summary>
    /// GML decompiler settings instance used by the main UndertaleModTool tool.
    /// </summary>
    public class DecompilerSettings : IDecompileSettings
    {
        /// <summary>
        /// Types of indents provided for in-tool decompilation.
        /// </summary>
        [JsonConverter(typeof(JsonStringEnumConverter<IndentStyleKind>))]
        public enum IndentStyleKind
        {
            FourSpaces,
            TwoSpaces,
            Tabs
        }

        // Inner settings used to store values that we don't have any business reimplementing
        [JsonIgnore]
        private DecompileSettings _innerSettings;

        /// <summary>
        /// Indentation style being used for decompilation.
        /// </summary>
        public IndentStyleKind IndentStyle { get; set; }

        /// <inheritdoc/>
        [JsonIgnore]
        public string IndentString
        {
            get => IndentStyle switch
            {
                IndentStyleKind.FourSpaces => "    ",
                IndentStyleKind.TwoSpaces => "  ",
                IndentStyleKind.Tabs => "\t",
                _ => throw new Exception("Unknown indent style")
            };
        }

        // Interface implementation (passes through to inner settings instance)
        public bool UseSemicolon { get => _innerSettings.UseSemicolon; set => _innerSettings.UseSemicolon = value; }
        public bool UseCSSColors { get => _innerSettings.UseCSSColors; set => _innerSettings.UseCSSColors = value; }
        public bool PrintWarnings { get => _innerSettings.PrintWarnings; set => _innerSettings.PrintWarnings = value; }
        public bool MacroDeclarationsAtTop { get => _innerSettings.MacroDeclarationsAtTop; set => _innerSettings.MacroDeclarationsAtTop = value; }
        public bool EmptyLineAfterBlockLocals { get => _innerSettings.EmptyLineAfterBlockLocals; set => _innerSettings.EmptyLineAfterBlockLocals = value; }
        public bool EmptyLineAroundEnums { get => _innerSettings.EmptyLineAroundEnums; set => _innerSettings.EmptyLineAroundEnums = value; }
        public bool EmptyLineAroundBranchStatements { get => _innerSettings.EmptyLineAroundBranchStatements; set => _innerSettings.EmptyLineAroundBranchStatements = value; }
        public bool EmptyLineBeforeSwitchCases { get => _innerSettings.EmptyLineBeforeSwitchCases; set => _innerSettings.EmptyLineBeforeSwitchCases = value; }
        public bool EmptyLineAfterSwitchCases { get => _innerSettings.EmptyLineAfterSwitchCases; set => _innerSettings.EmptyLineAfterSwitchCases = value; }
        public bool EmptyLineAroundFunctionDeclarations { get => _innerSettings.EmptyLineAroundFunctionDeclarations; set => _innerSettings.EmptyLineAroundFunctionDeclarations = value; }
        public bool EmptyLineAroundStaticInitialization { get => _innerSettings.EmptyLineAroundStaticInitialization; set => _innerSettings.EmptyLineAroundStaticInitialization = value; }
        public bool OpenBlockBraceOnSameLine { get => _innerSettings.OpenBlockBraceOnSameLine; set => _innerSettings.OpenBlockBraceOnSameLine = value; }
        public bool RemoveSingleLineBlockBraces { get => _innerSettings.RemoveSingleLineBlockBraces; set => _innerSettings.RemoveSingleLineBlockBraces = value; }
        [JsonIgnore]
        public bool InferForLoopsFromWhilePatterns => Settings.Instance?.infer_for_loops ?? true;
        public bool CleanupTry { get => _innerSettings.CleanupTry; set => _innerSettings.CleanupTry = value; }
        public bool CleanupElseToContinue { get => _innerSettings.CleanupElseToContinue; set => _innerSettings.CleanupElseToContinue = value; }
        public bool CleanupDefaultArgumentValues { get => _innerSettings.CleanupDefaultArgumentValues; set => _innerSettings.CleanupDefaultArgumentValues = value; }
        public bool CleanupBuiltinArrayVariables { get => _innerSettings.CleanupBuiltinArrayVariables; set => _innerSettings.CleanupBuiltinArrayVariables = value; }
        public bool CleanupLocalVarDeclarations { get => _innerSettings.CleanupLocalVarDeclarations; set => _innerSettings.CleanupLocalVarDeclarations = value; }
        public bool CleanupTemplateStrings { get => _innerSettings.CleanupTemplateStrings; set => _innerSettings.CleanupTemplateStrings = value; }
        public bool CreateEnumDeclarations { get => _innerSettings.CreateEnumDeclarations; set => _innerSettings.CreateEnumDeclarations = value; }
        public string UnknownEnumName { get => _innerSettings.UnknownEnumName; set => _innerSettings.UnknownEnumName = value; }
        public string UnknownEnumValuePattern { get => _innerSettings.UnknownEnumValuePattern; set => _innerSettings.UnknownEnumValuePattern = value; }
        public string UnknownArgumentNamePattern { get => _innerSettings.UnknownArgumentNamePattern; set => _innerSettings.UnknownArgumentNamePattern = value; }
        public bool AllowLeftoverDataOnStack { get => _innerSettings.AllowLeftoverDataOnStack; set => _innerSettings.AllowLeftoverDataOnStack = value; }

        public DecompilerSettings()
        {
            RestoreDefaults();
        }

        /// <summary>
        /// Restores default values for all decompiler settings.
        /// </summary>
        public void RestoreDefaults()
        {
            _innerSettings = UndertaleModLib.Decompiler.GmlDecompilerPresentation.create_settings();
            IndentStyle = IndentStyleKind.FourSpaces;
        }

        /// <inheritdoc/>
        public bool TryGetPredefinedDouble(double value, [MaybeNullWhen(false)] out string result, out bool isResultMultiPart)
        {
            // Pass through to inner settings instance, which has some predefined values already
            return _innerSettings.TryGetPredefinedDouble(value, out result, out isResultMultiPart);
        }
    }
}
