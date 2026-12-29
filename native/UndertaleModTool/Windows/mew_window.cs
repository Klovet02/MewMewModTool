using System;
using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Interop;
using System.Windows.Media;

namespace UndertaleModTool;

public class MewWindow : Window
{
    public MewWindow()
    {
        SetResourceReference(BackgroundProperty, SystemColors.WindowBrushKey);
        SetResourceReference(ForegroundProperty, SystemColors.WindowTextBrushKey);
        SetResourceReference(FontFamilyProperty, "MewMewWindowFontFamily");
        SetResourceReference(FontSizeProperty, "MewMewWindowFontSize");
    }

    protected override void OnSourceInitialized(EventArgs e)
    {
        NativeWindowAppearance.apply(this);
        base.OnSourceInitialized(e);
    }
}

internal static class NativeWindowAppearance
{
    [DllImport("dwmapi.dll", PreserveSig = true)]
    private static extern int DwmSetWindowAttribute(IntPtr hwnd, uint attribute, ref int value, int size);

    private static int color_ref(Color color) => color.R | (color.G << 8) | (color.B << 16);

    private static void set(IntPtr hwnd, uint attribute, int value)
    {
        int result = DwmSetWindowAttribute(hwnd, attribute, ref value, sizeof(int));
        if (result < 0)
            Debug.WriteLine("DWM " + attribute + ": " + result.ToString("X8"));
    }

    internal static void apply(Window window, bool? force_dark = null)
    {
        if (window == null || !OperatingSystem.IsWindows() || Settings.Instance == null)
            return;
        try
        {
            IntPtr hwnd = new WindowInteropHelper(window).Handle;
            if (hwnd == IntPtr.Zero)
                return;
            var settings = Settings.Instance;
            var p = NativeTheme.current(settings);
            if (!window.AllowsTransparency && HwndSource.FromHwnd(hwnd)?.CompositionTarget is HwndTarget target)
                target.BackgroundColor = (window.Background as SolidColorBrush)?.Color ?? p.Window;
            int dark = (force_dark ?? NativeTheme.is_dark(settings)) ? 1 : 0;
            if (DwmSetWindowAttribute(hwnd, 20, ref dark, sizeof(int)) < 0)
                DwmSetWindowAttribute(hwnd, 19, ref dark, sizeof(int));
            if (window is not MainWindow)
                set(hwnd, 3, settings.gm_no_popup_anim ? 1 : 0);
            if (!OperatingSystem.IsWindowsVersionAtLeast(10, 0, 22000))
                return;
            Color border = settings.gm_appearance && settings.gm_window_chrome ? p.Highlight : p.Border;
            set(hwnd, 34, color_ref(border));
            set(hwnd, 35, color_ref(window is MainWindow ? p.Control : p.Window));
            set(hwnd, 36, color_ref(p.Text));
        }
        catch (Exception error)
        {
            Debug.WriteLine(error);
        }
    }

    internal static void refresh()
    {
        foreach (Window window in Application.Current.Windows)
            apply(window);
    }
}
