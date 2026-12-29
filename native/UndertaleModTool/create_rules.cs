using System;
using System.Windows.Controls;
using UndertaleModTool;

internal static class create_rules
{
    internal static ResourceListTreeViewItem FindNativeCategory(TreeViewItem item)
    {
        for (TreeViewItem current = item; current != null;)
        {
            if (current is ResourceListTreeViewItem category)
                return category;
            current = ItemsControl.ItemsControlFromItemContainer(current) as TreeViewItem;
        }
        return null;
    }

    internal static bool IsCompilerManagedCategory(string name)
    {
        if (name == null)
            return false;
        switch (name.Trim().ToLowerInvariant())
        {
            case "code":
            case "functions":
            case "variables":
            case "code locals":
            case "strings":
                return true;
            default:
                return false;
        }
    }

    internal static bool DeniesNativeAdd(TreeViewItem item)
    {
        ResourceListTreeViewItem category = FindNativeCategory(item);
        return category != null && IsCompilerManagedCategory(category.Header?.ToString());
    }
}
