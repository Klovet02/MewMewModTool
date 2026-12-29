using System;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Threading;

internal static class HoldMenu
{
    internal static void attach(Button button, Func<ContextMenu> createMenu)
    {
        var timer = new DispatcherTimer(DispatcherPriority.Input, button.Dispatcher)
        {
            Interval = TimeSpan.FromMilliseconds(250)
        };
        button.PreviewMouseLeftButtonDown += (_, e) =>
        {
            timer.Stop();
            if (button.IsEnabled && e.ClickCount == 1)
                timer.Start();
        };
        button.PreviewMouseLeftButtonUp += (_, _) => timer.Stop();
        button.MouseLeave += (_, _) => timer.Stop();
        button.LostMouseCapture += (_, _) => timer.Stop();
        button.Unloaded += (_, _) => timer.Stop();
        button.IsEnabledChanged += (_, _) =>
        {
            if (!button.IsEnabled)
                timer.Stop();
        };
        timer.Tick += (_, _) =>
        {
            timer.Stop();
            if (!button.IsEnabled || !button.IsMouseOver || !button.IsPressed ||
                Mouse.LeftButton != MouseButtonState.Pressed)
                return;
            ContextMenu menu = createMenu();
            if (menu == null || menu.Items.Count == 0)
                return;
            button.ReleaseMouseCapture();
            menu.PlacementTarget = button;
            menu.Placement = PlacementMode.Bottom;
            menu.IsOpen = true;
        };
    }

}
