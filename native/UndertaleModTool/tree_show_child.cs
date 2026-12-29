using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;

internal static class AssetBrowserResourceNavigation
{
    internal static TreeViewItem RevealChild(TreeView tree, ItemsControl owner, object value)
    {
        int index = owner.Items.IndexOf(value);
        if (index < 0)
            return null;

        owner.ApplyTemplate();
        tree.UpdateLayout();
        if (owner.ItemContainerGenerator.ContainerFromIndex(index) is not TreeViewItem)
        {
            var panel = FindNativeItemsPanel(owner, owner);
            panel?.BringIndexIntoViewPublic(index);
            tree.UpdateLayout();
        }
        if (owner.ItemContainerGenerator.ContainerFromIndex(index) is not TreeViewItem child)
            return null;

        child.BringIntoView(new Rect(0, 0, 1, 1));
        tree.UpdateLayout();
        return child;
    }

    private static VirtualizingPanel FindNativeItemsPanel(DependencyObject visual, ItemsControl owner)
    {
        if (visual is VirtualizingPanel panel && ReferenceEquals(ItemsControl.GetItemsOwner(panel), owner))
            return panel;
        for (int i = 0; i < VisualTreeHelper.GetChildrenCount(visual); i++)
        {
            DependencyObject child = VisualTreeHelper.GetChild(visual, i);
            if (child is TreeViewItem)
                continue;
            var found = FindNativeItemsPanel(child, owner);
            if (found != null)
                return found;
        }
        return null;
    }
}
