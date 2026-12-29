using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Windows;
using UndertaleModLib;
using UndertaleModTool;
using UndertaleModTool.Windows;

namespace UndertaleModTool.Collaboration
{
    internal static class CollaborationValidatedWinSwap
    {
        internal const string Mismatch =
            "The incoming function renames do not match this data file. No changes were applied.";

        internal sealed class Session : IDisposable
        {
            private readonly MainWindow main;
            private readonly UndertaleData original;
            private readonly UndertaleData validated;
            private readonly string failureMessage;
            private readonly string oldPath;
            private readonly Tab[] oldTabs;
            private readonly Tab[] oldClosed;
            private readonly Tab? oldSelected;
            private readonly int oldIndex;
            private readonly object? oldHighlighted;
            private readonly bool oldCanSave;
            private readonly bool oldCanSafelySave;
            private readonly Dictionary<string, string>? oldCodeText;
            private readonly Dictionary<string, string>? oldCodeJson;
            private bool installed;
            private bool complete;
            private bool disposed;

            internal bool Changed => installed;

            internal Session(MainWindow main, UndertaleData original, UndertaleData validated,
                bool changed, string failureMessage)
            {
                this.main = main;
                this.original = original;
                this.validated = validated;
                this.failureMessage = failureMessage;
                oldPath = main.FilePath;
                oldTabs = main.Tabs.ToArray();
                oldClosed = main.ClosedTabsHistory.ToArray();
                oldSelected = main.CurrentTab;
                if (changed)
                    oldSelected?.SaveTabContentState(overwrite: true);
                oldIndex = main.CurrentTabIndex;
                oldHighlighted = main.Highlighted;
                oldCanSave = main.CanSave;
                oldCanSafelySave = main.CanSafelySave;
                oldCodeText = UndertaleCodeEditor.gettext;
                oldCodeJson = UndertaleCodeEditor.gettextJSON;
                installed = changed;
            }

            internal void Notify()
            {
                main.OnPropertyChanged("Data");
                main.OnPropertyChanged("FilePath");
                main.OnPropertyChanged("IsGMS2");
                main.UpdateTree();
                main.UpdateObjectLabel(main.Selected);
                main.UpdateLayout();
            }

            internal void Switch()
            {
                if (!installed)
                    return;
                var welcome = new DescriptionView("Welcome to MewMewModTool, mew!",
                    "Double click on the items on the left to view them!");
                validated.ToolInfo.DecompilerSettings = SettingsWindow.DecompilerSettings;
                validated.ToolInfo.InstanceIdPrefix = () => SettingsWindow.InstanceIdPrefix;
                validated.ToolInfo.SourceFormatting = () => Settings.Instance.source_formatting();
                Mewsrc.verify_protected_records(validated, retain_unmodified_stale: true);
                Mewsrc.remember_loaded_records(validated);
                try
                {
                    main.DisposeGameData(dispose: false);
                    main.CurrentTabIndex = -1;
                    main.Highlighted = welcome;
                    UndertaleCodeEditor.gettext = null;
                    UndertaleCodeEditor.gettextJSON = null;
                    main.Data = validated;
                    main.ChangeSelection(welcome);
                    UndertaleCachedImageLoader.Reset();
                    CachedTileDataLoader.Reset();
                    Notify();
                    if (!ReferenceEquals(main.Data, validated))
                        throw new InvalidOperationException(failureMessage);
                }
                catch (Exception error)
                {
                    try
                    {
                        Restore();
                    }
                    catch (Exception rollbackError)
                    {
                        main.CanSave = false;
                        main.CanSafelySave = false;
                        if (main.Data != null)
                            main.Data.ToolInfo.rollback_failed = true;
                        throw new AggregateException(error, rollbackError);
                    }
                    throw new InvalidOperationException(failureMessage, error);
                }
            }

            private void Restore()
            {
                main.DisposeGameData(dispose: false);
                main.CurrentTab = null;
                main.Tabs.Clear();
                main.ClosedTabsHistory.Clear();
                UndertaleCodeEditor.gettext = oldCodeText;
                UndertaleCodeEditor.gettextJSON = oldCodeJson;
                main.Data = original;
                foreach (Tab tab in oldTabs)
                    main.Tabs.Add(tab);
                main.ClosedTabsHistory.Clear();
                foreach (Tab tab in oldClosed)
                    main.ClosedTabsHistory.Add(tab);
                oldSelected?.PrepareCodeEditor();
                main.CurrentTabIndex = oldIndex;
                main.CurrentTab = oldSelected;
                main.Highlighted = oldHighlighted;
                main.CanSave = oldCanSave;
                main.CanSafelySave = oldCanSafelySave;
                UndertaleCachedImageLoader.Reset();
                CachedTileDataLoader.Reset();
                Notify();
                oldSelected?.RestoreTabContentState();
            }

            internal void Complete()
            {
                if (disposed || complete || !main.Dispatcher.CheckAccess())
                    throw new InvalidOperationException(failureMessage);
                if (!ReferenceEquals(main.Data, installed ? validated : original) ||
                    !string.Equals(main.FilePath, oldPath, StringComparison.OrdinalIgnoreCase))
                    throw new InvalidOperationException(failureMessage);
                complete = true;
                main.IsSaving = false;
                if (installed)
                {
                    try
                    {
                        original.Dispose();
                    }
                    catch (Exception ex)
                    {
                        System.Diagnostics.Debug.WriteLine(ex);
                    }
                }
            }

            public void Dispose()
            {
                if (disposed)
                    return;
                if (!main.Dispatcher.CheckAccess())
                    throw new InvalidOperationException(failureMessage);
                disposed = true;
                if (complete)
                {
                    if (!installed)
                        validated.Dispose();
                    return;
                }
                try
                {
                    if (!ReferenceEquals(main.Data, installed ? validated : original) ||
                        !string.Equals(main.FilePath, oldPath, StringComparison.OrdinalIgnoreCase))
                        throw new InvalidOperationException(failureMessage);
                    main.IsSaving = false;
                    if (installed)
                        Restore();
                }
                catch
                {
                    main.CanSave = false;
                    main.CanSafelySave = false;
                    if (main.Data != null)
                        main.Data.ToolInfo.rollback_failed = true;
                    main.IsSaving = false;
                    throw;
                }
                if (!ReferenceEquals(main.Data, validated))
                    validated.Dispose();
            }
        }

        internal static Session Begin(MainWindow main, UndertaleData expected,
            FunctionRename.Result prepared, string expectedWinPath)
        {
            ArgumentNullException.ThrowIfNull(prepared);
            return Begin(main, expected, prepared.ValidatedData, prepared.Applied != 0,
                expectedWinPath, Mismatch);
        }

        internal static Session Begin(MainWindow main, UndertaleData expected,
            UndertaleData validated, bool changed, string expectedWinPath,
            string failureMessage) => Begin(main, expected, validated, changed, expectedWinPath, failureMessage, true);

        internal static Session Begin(MainWindow main, UndertaleData expected,
            UndertaleData validated, bool changed, string expectedWinPath,
            string failureMessage, bool requirePrivateMode)
        {
            ArgumentNullException.ThrowIfNull(main);
            ArgumentNullException.ThrowIfNull(expected);
            ArgumentNullException.ThrowIfNull(validated);
            if (string.IsNullOrWhiteSpace(failureMessage))
                throw new ArgumentException("Missing replacement failure message.", nameof(failureMessage));
            if (!main.Dispatcher.CheckAccess())
                throw new InvalidOperationException(failureMessage);
            if (string.IsNullOrWhiteSpace(expectedWinPath) || ReferenceEquals(expected, validated) ||
                !ReferenceEquals(main.Data, expected) ||
                !string.Equals(main.FilePath,
                    expectedWinPath, StringComparison.OrdinalIgnoreCase) ||
                (requirePrivateMode && !PrivateConfiguration.PrivateMode) || main.Project != null || main.IsSaving ||
                !main.CanSave || !main.CanSafelySave || expected.ToolInfo.rollback_failed ||
                validated.ToolInfo.rollback_failed || expected.UnsupportedBytecodeVersion ||
                validated.UnsupportedBytecodeVersion ||
                WinEditorSafety.has_pending_changes(main))
                throw new InvalidOperationException(failureMessage);
            Mewsrc.verify_legacy_recovery(expected);
            if (changed && UndertaleSpriteEditor.HasPendingFrameEdits)
                throw new InvalidOperationException("Apply or discard the pending sprite frame edits before replacing the loaded WIN.");
            var session = new Session(main, expected, validated, changed, failureMessage);
            session.Switch();
            main.IsSaving = true;
            return session;
        }

        internal static bool Install(MainWindow main, UndertaleData expected,
            FunctionRename.Result prepared, string expectedWinPath)
        {
            using var session = Begin(main, expected, prepared, expectedWinPath);
            session.Complete();
            return session.Changed;
        }
    }
}
