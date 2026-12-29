using System;
using System.Collections.Generic;
using System.Linq;
using System.Windows;
using System.Windows.Media;
using UndertaleModTool;

namespace UndertaleModTool.Collaboration
{
    internal static class WinEditorSafety
    {
        internal static bool has_pending_changes(MainWindow main)
        {
            if (main == null || !main.Dispatcher.CheckAccess() ||
                main.has_pending_changes)
                return true;
            if (Application.Current == null)
                return true;
            var visited = new HashSet<DependencyObject>(ReferenceEqualityComparer.Instance);
            var foundMain = false;
            foreach (Window window in Application.Current.Windows)
            {
                if (!ReferenceEquals(window, main) && !OwnedBy(window, main))
                    continue;
                if (ReferenceEquals(window, main))
                    foundMain = true;
                if (ContainsPendingCode(window, visited, !ReferenceEquals(window, main)))
                    return true;
            }
            return !foundMain;
        }

        private static bool OwnedBy(Window window, MainWindow main)
        {
            var seen = new HashSet<Window>(ReferenceEqualityComparer.Instance);
            for (Window owner = window.Owner; owner != null; owner = owner.Owner)
            {
                if (!seen.Add(owner))
                    return false;
                if (ReferenceEquals(owner, main))
                    return true;
            }
            return false;
        }

        private static bool ContainsPendingCode(DependencyObject node,
            HashSet<DependencyObject> visited, bool detachedEditor)
        {
            if (node == null || !visited.Add(node))
                return false;
            if (node is UndertaleCodeEditor editor)
            {
                if (detachedEditor)
                    return true;
                if (editor.DecompiledChanged || editor.DisassemblyChanged)
                    return true;
            }
            if (node is ICSharpCode.AvalonEdit.TextEditor text && text.IsModified &&
                text.DataContext is UndertaleModLib.Models.UndertaleString &&
                MainWindow.VisualUpwardSearch<UndertaleShaderEditor>(text) != null)
                return true;
            try
            {
                int count = VisualTreeHelper.GetChildrenCount(node);
                for (int i = 0; i < count; i++)
                    if (ContainsPendingCode(VisualTreeHelper.GetChild(node, i), visited,
                            detachedEditor))
                        return true;
            }
            catch
            {
                return true;
            }
            return false;
        }
    }

    internal static class CollaborationWinEditorSafety
    {
        internal static bool has_pending_changes(MainWindow main) =>
            WinEditorSafety.has_pending_changes(main);
    }
}
