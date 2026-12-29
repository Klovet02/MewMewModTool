using System;
using System.Collections.Generic;
using System.IO;
using System.Runtime.InteropServices;
using System.Threading;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;

namespace UndertaleModTool;

internal static class NativeStartupPage
{
    private const string StartupLoadingFontName = "Consolas";
    private static readonly string[] StartupLoadingTitles =
    {
        "Girls are now praying...",
        "Mews are mewing...",
        "MAKING CONTACT...",
        "Mew Mew is loading, mew!",
        "It is Loading.",
        "Loading...",
        "Fluffing out hair...",
        "Transforming..."
    };
    private static readonly string StartupLoadingTitle =
        StartupLoadingTitles[Random.Shared.Next(StartupLoadingTitles.Length)];
    private const int CW_USEDEFAULT = unchecked((int)0x80000000);
    private const uint WS_OVERLAPPEDWINDOW = 0x00CF0000;
    private const uint WS_CLIPCHILDREN = 0x02000000;
    private const uint WS_EX_APPWINDOW = 0x00040000;
    private const int SW_MAXIMIZE = 3;
    private const uint WM_PAINT = 0x000F;
    private const uint WM_ERASEBKGND = 0x0014;
    private const uint SRCCOPY = 0x00CC0020;
    private const uint WM_CLOSE = 0x0010;
    private const uint WM_DESTROY = 0x0002;
    private const int TRANSPARENT = 1;
    private const uint DT_LEFT = 0x00000000;
    private const uint DT_TOP = 0x00000000;
    private const uint DT_SINGLELINE = 0x00000020;
    private const uint DT_NOPREFIX = 0x00000800;
    private const int FW_NORMAL = 400;
    private const int FW_SEMIBOLD = 600;
    private const int DEFAULT_CHARSET = 1;
    private const int OUT_DEFAULT_PRECIS = 0;
    private const int CLIP_DEFAULT_PRECIS = 0;
    private const int CLEARTYPE_QUALITY = 5;
    private const int DEFAULT_PITCH = 0;
    private const int FF_DONTCARE = 0;
    private const int DI_NORMAL = 0x0003;
    private const int IDI_APPLICATION = 32512;
    private const int IDC_ARROW = 32512;

    private static readonly object Gate = new();
    private static readonly List<string> Completed = new();
    private static readonly ManualResetEventSlim Ready = new(false);
    private static string Current = "Starting...";
    private static bool Done;
    private static string ExportStatus;
    private static Thread MessageLoopThread;
    private static IntPtr WindowHandle;
    private static IntPtr IconHandle;
    private static IntPtr BackgroundPattern;
    private static bool BackgroundPatternAttempted;
    private static byte[] background_dib;
    private static IntPtr FrameDc, FrameBitmap, FrameOriginalBitmap;
    private static int FrameWidth, FrameHeight;
    private static IntPtr TitleFont, BodyFont, CurrentFont, SmallFont;
    private static string FrameFontName;
    private static int FrameTitleSize;
    private static WndProcDelegate WndProcKeepAlive;

    internal static bool IsRunning
    {
        get
        {
            lock (Gate)
                return WindowHandle != IntPtr.Zero && !Done;
        }
    }

    internal static void Start()
    {
        if (!OperatingSystem.IsWindows())
            return;
        try
        {
            background_dib = create_background_dib();
            lock (Gate)
            {
                if (MessageLoopThread != null || Done)
                    return;
                MessageLoopThread = new Thread(MessageThread)
                {
                    IsBackground = true,
                    Name = "MewMew startup page"
                };
                MessageLoopThread.SetApartmentState(ApartmentState.STA);
                MessageLoopThread.Start();
            }

            if (!Ready.Wait(TimeSpan.FromSeconds(5)))
                Finish();
        }
        catch (Exception error)
        {
            System.Diagnostics.Debug.WriteLine(error);
            Finish();
        }
    }

    internal static bool begin_export(string status)
    {
        if (!OperatingSystem.IsWindows() || string.IsNullOrWhiteSpace(status))
            return false;
        lock (Gate)
        {
            if (!Done || MessageLoopThread?.IsAlive == true)
                return false;
            Done = false;
            ExportStatus = status;
            Completed.Clear();
            Current = status;
            Ready.Reset();
            try
            {
                MessageLoopThread = new Thread(MessageThread)
                {
                    IsBackground = true,
                    Name = "MewMew export page"
                };
                MessageLoopThread.SetApartmentState(ApartmentState.STA);
                MessageLoopThread.Start();
            }
            catch (Exception error)
            {
                System.Diagnostics.Debug.WriteLine(error);
                Done = true;
                ExportStatus = null;
                return false;
            }
        }
        if (Ready.Wait(TimeSpan.FromSeconds(5)) && IsRunning)
            return true;
        end_export();
        return false;
    }

    internal static void end_export()
    {
        IntPtr hwnd;
        lock (Gate)
        {
            if (Done || ExportStatus == null)
                return;
            Done = true;
            hwnd = WindowHandle;
        }
        if (hwnd != IntPtr.Zero)
            PostMessage(hwnd, WM_CLOSE, IntPtr.Zero, IntPtr.Zero);
    }

    internal static bool AfterExporterProgress(string status, double progressValue, double maxValue)
    {
        lock (Gate)
        {
            if (Done || ExportStatus == null || WindowHandle == IntPtr.Zero)
                return false;
            string label = string.IsNullOrWhiteSpace(status) ? ExportStatus : status;
            Current = maxValue > 0 && double.IsFinite(maxValue) && double.IsFinite(progressValue)
                ? label + " " + progressValue.ToString("0") + " / " + maxValue.ToString("0")
                : label;
        }
        Invalidate();
        return true;
    }

    internal static void ReportCurrent(string label)
    {
        if (string.IsNullOrWhiteSpace(label))
            return;
        lock (Gate)
        {
            if (Done)
                return;
            Current = label;
        }
        Invalidate();
    }

    internal static void CompleteStage(string label)
    {
        lock (Gate)
        {
            if (Done)
                return;
            if (!string.IsNullOrWhiteSpace(label) && !Completed.Contains(label))
                Completed.Add(label);
            if (string.Equals(Current, label, StringComparison.Ordinal))
                Current = string.Empty;
        }
        Invalidate();
    }

    internal static bool should_activate_main_window()
    {
        lock (Gate)
        {
            if (WindowHandle == IntPtr.Zero || Done)
                return true;
            IntPtr foreground = GetForegroundWindow();
            return foreground == IntPtr.Zero || foreground == WindowHandle;
        }
    }

    internal static bool owns_foreground()
    {
        lock (Gate)
            return WindowHandle != IntPtr.Zero && GetForegroundWindow() == WindowHandle;
    }

    internal static void Finish()
    {
        IntPtr hwnd;
        lock (Gate)
        {
            Done = true;
            hwnd = WindowHandle;
        }
        if (hwnd != IntPtr.Zero)
            PostMessage(hwnd, WM_CLOSE, IntPtr.Zero, IntPtr.Zero);
    }

    private static void Invalidate()
    {
        IntPtr hwnd;
        lock (Gate)
            hwnd = WindowHandle;
        if (hwnd != IntPtr.Zero)
            InvalidateRect(hwnd, IntPtr.Zero, false);
    }

    private static void MessageThread()
    {
        try
        {
            WndProcKeepAlive ??= WndProc;
            IconHandle = ExtractProgramIcon();
            IntPtr instance = GetModuleHandle(null);
            string className = "MewMewModToolNativeStartupPage";
            var wc = new WNDCLASSEX
            {
                cbSize = (uint)Marshal.SizeOf<WNDCLASSEX>(),
                style = 0,
                lpfnWndProc = Marshal.GetFunctionPointerForDelegate(WndProcKeepAlive),
                hInstance = instance,
                hIcon = IconHandle,
                hIconSm = IconHandle,
                hCursor = LoadCursor(IntPtr.Zero, (IntPtr)IDC_ARROW),
                hbrBackground = IntPtr.Zero,
                lpszClassName = className
            };
            RegisterClassEx(ref wc);

            IntPtr hwnd = CreateWindowEx(
                WS_EX_APPWINDOW,
                className,
                "MewMewModTool",
                WS_OVERLAPPEDWINDOW | WS_CLIPCHILDREN,
                CW_USEDEFAULT, CW_USEDEFAULT, 1100, 700,
                IntPtr.Zero, IntPtr.Zero, instance, IntPtr.Zero);

            bool close;
            lock (Gate)
            {
                WindowHandle = hwnd;
                close = Done;
            }

            if (hwnd == IntPtr.Zero)
            {
                Ready.Set();
                return;
            }

            if (close)
                PostMessage(hwnd, WM_CLOSE, IntPtr.Zero, IntPtr.Zero);
            else
            {
                ShowWindow(hwnd, SW_MAXIMIZE);
                UpdateWindow(hwnd);
            }
            Ready.Set();

            MSG msg;
            while (GetMessage(out msg, IntPtr.Zero, 0, 0) > 0)
            {
                TranslateMessage(ref msg);
                DispatchMessage(ref msg);
            }
        }
        catch
        {
            Ready.Set();
        }
        finally
        {
            lock (Gate)
            {
                WindowHandle = IntPtr.Zero;
                Done = true;
                ExportStatus = null;
            }
            if (IconHandle != IntPtr.Zero)
            {
                try
                {
                    DestroyIcon(IconHandle);
                }
                catch
                {
                }
                IconHandle = IntPtr.Zero;
            }
            if (BackgroundPattern != IntPtr.Zero)
            {
                DeleteObject(BackgroundPattern);
                BackgroundPattern = IntPtr.Zero;
            }
            BackgroundPatternAttempted = false;
            ReleaseFrameBuffer();
            ReleaseFrameFonts();
        }
    }

    private static IntPtr WndProc(IntPtr hwnd, uint msg, IntPtr wParam, IntPtr lParam)
    {
        switch (msg)
        {
            case WM_ERASEBKGND:
                return new IntPtr(1);
            case WM_PAINT:
                Paint(hwnd);
                return IntPtr.Zero;
            case WM_CLOSE:
                DestroyWindow(hwnd);
                return IntPtr.Zero;
            case WM_DESTROY:
                PostQuitMessage(0);
                return IntPtr.Zero;
        }
        return DefWindowProc(hwnd, msg, wParam, lParam);
    }

    private static void ReleaseFrameBuffer()
    {
        if (FrameDc != IntPtr.Zero)
        {
            if (FrameOriginalBitmap != IntPtr.Zero && FrameOriginalBitmap != new IntPtr(-1))
                SelectObject(FrameDc, FrameOriginalBitmap);
            DeleteDC(FrameDc);
        }
        if (FrameBitmap != IntPtr.Zero)
            DeleteObject(FrameBitmap);
        FrameDc = FrameBitmap = FrameOriginalBitmap = IntPtr.Zero;
        FrameWidth = FrameHeight = 0;
    }

    private static bool init_frame_buffer(IntPtr target, int width, int height)
    {
        if (FrameDc != IntPtr.Zero && FrameWidth == width && FrameHeight == height)
            return true;
        ReleaseFrameBuffer();
        FrameDc = CreateCompatibleDC(target);
        if (FrameDc == IntPtr.Zero)
            return false;
        FrameBitmap = CreateCompatibleBitmap(target, width, height);
        if (FrameBitmap != IntPtr.Zero)
            FrameOriginalBitmap = SelectObject(FrameDc, FrameBitmap);
        if (FrameBitmap == IntPtr.Zero || FrameOriginalBitmap == IntPtr.Zero ||
            FrameOriginalBitmap == new IntPtr(-1))
        {
            ReleaseFrameBuffer();
            return false;
        }
        FrameWidth = width;
        FrameHeight = height;
        return true;
    }

    private static void ReleaseFrameFonts()
    {
        foreach (IntPtr font in new[] { TitleFont, BodyFont, CurrentFont, SmallFont })
            if (font != IntPtr.Zero)
                DeleteObject(font);
        TitleFont = BodyFont = CurrentFont = SmallFont = IntPtr.Zero;
        FrameFontName = null;
        FrameTitleSize = 0;
    }

    private static void init_frame_fonts(string fontName, int titleSize)
    {
        if (FrameFontName == fontName && FrameTitleSize == titleSize)
            return;
        ReleaseFrameFonts();
        TitleFont = CreateFontW(-titleSize, 0, 0, 0, FW_SEMIBOLD, 0, 0, 0, DEFAULT_CHARSET, OUT_DEFAULT_PRECIS, CLIP_DEFAULT_PRECIS, CLEARTYPE_QUALITY, DEFAULT_PITCH | FF_DONTCARE, fontName);
        BodyFont = CreateFontW(-19, 0, 0, 0, FW_NORMAL, 0, 0, 0, DEFAULT_CHARSET, OUT_DEFAULT_PRECIS, CLIP_DEFAULT_PRECIS, CLEARTYPE_QUALITY, DEFAULT_PITCH | FF_DONTCARE, fontName);
        CurrentFont = CreateFontW(-19, 0, 0, 0, FW_SEMIBOLD, 0, 0, 0, DEFAULT_CHARSET, OUT_DEFAULT_PRECIS, CLIP_DEFAULT_PRECIS, CLEARTYPE_QUALITY, DEFAULT_PITCH | FF_DONTCARE, fontName);
        SmallFont = CreateFontW(-15, 0, 0, 0, FW_NORMAL, 0, 0, 0, DEFAULT_CHARSET, OUT_DEFAULT_PRECIS, CLIP_DEFAULT_PRECIS, CLEARTYPE_QUALITY, DEFAULT_PITCH | FF_DONTCARE, fontName);
        FrameFontName = fontName;
        FrameTitleSize = titleSize;
    }

    private static void Paint(IntPtr hwnd)
    {
        PAINTSTRUCT ps;
        IntPtr target = BeginPaint(hwnd, out ps);
        try
        {
            if (target == IntPtr.Zero || !GetClientRect(hwnd, out RECT client))
                return;
            int frameWidth = client.right - client.left;
            int frameHeight = client.bottom - client.top;
            if (frameWidth <= 0 || frameHeight <= 0)
                return;
            bool buffered = init_frame_buffer(target, frameWidth, frameHeight);
            IntPtr hdc = buffered ? FrameDc : target;
            PaintFrame(hdc, client);
            if (buffered && !BitBlt(target, 0, 0, frameWidth, frameHeight, FrameDc, 0, 0, SRCCOPY))
                PaintFrame(target, client);
        }
        finally
        {
            EndPaint(hwnd, ref ps);
        }
    }

    private static void PaintFrame(IntPtr hdc, RECT client)
    {
        if (!BackgroundPatternAttempted)
        {
            BackgroundPatternAttempted = true;
            BackgroundPattern = background_dib == null ? IntPtr.Zero : CreateDIBPatternBrushPt(background_dib, 0);
        }
        if (BackgroundPattern != IntPtr.Zero)
            FillRect(hdc, ref client, BackgroundPattern);
        else
            Fill(hdc, client, Rgb(34, 34, 34));

        int width = client.right - client.left;
        int height = client.bottom - client.top;
        int panelWidth = Math.Min(760, Math.Max(620, width - 180));
        int panelHeight = 470;
        int panelX = (width - panelWidth) / 2;
        int panelY = Math.Max(70, (height - panelHeight) / 2);

        RECT panel = new RECT
        {
            left = panelX,
            top = panelY,
            right = panelX + panelWidth,
            bottom = panelY + panelHeight
        };
        IntPtr panelBrush = CreateSolidBrush(Rgb(17, 17, 17));
        IntPtr oldBrush = SelectObject(hdc, panelBrush);
        IntPtr oldPen = SelectObject(hdc, GetStockObject(8));
        RoundRect(hdc, panel.left, panel.top, panel.right, panel.bottom, 22, 22);
        SelectObject(hdc, oldPen);
        SelectObject(hdc, oldBrush);
        DeleteObject(panelBrush);

        int left = panelX + 34;
        int top = panelY + 28;
        if (IconHandle != IntPtr.Zero)
            DrawIconEx(hdc, left, top, IconHandle, 46, 46, 0, IntPtr.Zero, DI_NORMAL);

        int titleSize = panelWidth < 670 ? 30 : 34;
        init_frame_fonts(StartupLoadingFontName, titleSize);

        SetBkMode(hdc, TRANSPARENT);
        Draw(hdc, TitleFont, StartupLoadingTitle, left + 64, top + 1, panel.right - 30, top + 44, Rgb(238, 238, 238));
        string operation;
        lock (Gate)
            operation = ExportStatus ?? "Starting...";
        Draw(hdc, SmallFont, operation, left + 65, top + 43, panel.right - 30, top + 68, Rgb(148, 148, 148));

        RECT status = new RECT
        {
            left = panelX + 34,
            top = panelY + 105,
            right = panel.right - 34,
            bottom = panel.bottom - 48
        };
        Fill(hdc, status, Rgb(8, 8, 8));

        string[] completed;
        string current;
        lock (Gate)
        {
            completed = Completed.ToArray();
            current = Current;
        }

        int y = status.top + 24;
        int maxLines = Math.Max(1, (status.bottom - status.top - 38) / 25);
        int skip = Math.Max(0, completed.Length - Math.Max(0, maxLines - 1));
        for (int i = skip; i < completed.Length && y < status.bottom - 26; i++)
        {
            Draw(hdc, BodyFont, completed[i], status.left + 24, y, status.right - 24, y + 24, Rgb(150, 150, 150));
            y += 25;
        }
        if (!string.IsNullOrWhiteSpace(current) && y < status.bottom - 8)
            Draw(hdc, CurrentFont, current, status.left + 24, y, status.right - 24, y + 25, Rgb(238, 238, 238));

        Draw(hdc, SmallFont, "MewMewModTool", panel.right - 180, panel.bottom - 34, panel.right - 24, panel.bottom - 10, Rgb(145, 145, 145));

    }

    private static byte[] create_background_dib()
    {
        try
        {
            if (NativeWelcomeAppearance.startup_background() is not DrawingBrush brush)
                return null;

            int width = checked((int)Math.Ceiling(brush.Viewport.Width));
            int height = checked((int)Math.Ceiling(brush.Viewport.Height));
            if (width <= 0 || height <= 0)
                return null;

            var visual = new DrawingVisual();
            RenderOptions.SetBitmapScalingMode(visual, BitmapScalingMode.NearestNeighbor);
            var bounds = new Rect(0, 0, width, height);
            using (DrawingContext drawing = visual.RenderOpen())
            {
                drawing.DrawRectangle(new SolidColorBrush(Color.FromRgb(34, 34, 34)), null, bounds);
                drawing.DrawRectangle(brush, null, bounds);
            }

            var bitmap = new RenderTargetBitmap(width, height, 96, 96, PixelFormats.Pbgra32);
            bitmap.Render(visual);
            var converted = new FormatConvertedBitmap(bitmap, PixelFormats.Bgr32, null, 0);
            int stride = checked(width * 4);
            byte[] pixels = new byte[checked(stride * height)];
            converted.CopyPixels(pixels, stride, 0);
            byte[] dib = new byte[checked(40 + pixels.Length)];
            BitConverter.GetBytes(40).CopyTo(dib, 0);
            BitConverter.GetBytes(width).CopyTo(dib, 4);
            BitConverter.GetBytes(height).CopyTo(dib, 8);
            BitConverter.GetBytes((ushort)1).CopyTo(dib, 12);
            BitConverter.GetBytes((ushort)32).CopyTo(dib, 14);
            BitConverter.GetBytes(pixels.Length).CopyTo(dib, 20);
            for (int y = 0; y < height; y++)
                Buffer.BlockCopy(pixels, y * stride, dib, 40 + (height - 1 - y) * stride, stride);

            return dib;
        }
        catch (Exception ex)
        {
            System.Diagnostics.Debug.WriteLine(ex);
            return null;
        }
    }

    private static void Fill(IntPtr hdc, RECT rect, uint color)
    {
        IntPtr brush = CreateSolidBrush(color);
        FillRect(hdc, ref rect, brush);
        DeleteObject(brush);
    }

    private static void Draw(IntPtr hdc, IntPtr font, string text, int left, int top, int right, int bottom, uint color)
    {
        IntPtr old = SelectObject(hdc, font);
        SetTextColor(hdc, color);
        RECT rc = new RECT { left = left, top = top, right = right, bottom = bottom };
        DrawTextW(hdc, text ?? string.Empty, -1, ref rc, DT_LEFT | DT_TOP | DT_SINGLELINE | DT_NOPREFIX);
        SelectObject(hdc, old);
    }

    private static uint Rgb(byte r, byte g, byte b) => (uint)(r | (g << 8) | (b << 16));

    private static IntPtr ExtractProgramIcon()
    {
        try
        {
            string exe = Environment.ProcessPath;
            if (!string.IsNullOrWhiteSpace(exe) && File.Exists(exe))
            {
                IntPtr[] large = { IntPtr.Zero };
                IntPtr[] small = { IntPtr.Zero };
                if (ExtractIconEx(exe, 0, large, small, 1) > 0)
                {
                    if (large[0] == IntPtr.Zero)
                        return small[0];
                    if (small[0] != IntPtr.Zero)
                        DestroyIcon(small[0]);
                    return large[0];
                }
            }
        }
        catch
        {
        }
        return CopyIcon(LoadIcon(IntPtr.Zero, (IntPtr)IDI_APPLICATION));
    }

    private delegate IntPtr WndProcDelegate(IntPtr hwnd, uint msg, IntPtr wParam, IntPtr lParam);

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct WNDCLASSEX
    {
        public uint cbSize, style;
        public IntPtr lpfnWndProc;
        public int cbClsExtra, cbWndExtra;
        public IntPtr hInstance, hIcon, hCursor, hbrBackground;
        public string lpszMenuName, lpszClassName;
        public IntPtr hIconSm;
    }
    [StructLayout(LayoutKind.Sequential)] private struct POINT { public int x, y; }
    [StructLayout(LayoutKind.Sequential)] private struct MSG { public IntPtr hwnd; public uint message; public UIntPtr wParam; public IntPtr lParam; public uint time; public POINT pt; public uint lPrivate; }
    [StructLayout(LayoutKind.Sequential)] private struct RECT { public int left, top, right, bottom; }
    [StructLayout(LayoutKind.Sequential)] private struct PAINTSTRUCT { public IntPtr hdc; public int fErase; public RECT rcPaint; public int fRestore, fIncUpdate; [MarshalAs(UnmanagedType.ByValArray, SizeConst = 32)] public byte[] rgbReserved; }

    [DllImport("user32.dll", CharSet = CharSet.Unicode, SetLastError = true)] private static extern ushort RegisterClassEx(ref WNDCLASSEX lpwcx);
    [DllImport("user32.dll", CharSet = CharSet.Unicode, SetLastError = true)] private static extern IntPtr CreateWindowEx(uint exStyle, string className, string windowName, uint style, int x, int y, int w, int h, IntPtr parent, IntPtr menu, IntPtr instance, IntPtr param);
    [DllImport("user32.dll")] private static extern IntPtr GetForegroundWindow();
    [DllImport("user32.dll")] private static extern bool ShowWindow(IntPtr hwnd, int nCmdShow);
    [DllImport("user32.dll")] private static extern bool UpdateWindow(IntPtr hwnd);
    [DllImport("user32.dll")] private static extern int GetMessage(out MSG msg, IntPtr hwnd, uint min, uint max);
    [DllImport("user32.dll")] private static extern bool TranslateMessage(ref MSG msg);
    [DllImport("user32.dll")] private static extern IntPtr DispatchMessage(ref MSG msg);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] private static extern IntPtr DefWindowProc(IntPtr hwnd, uint msg, IntPtr wParam, IntPtr lParam);
    [DllImport("user32.dll")] private static extern void PostQuitMessage(int exitCode);
    [DllImport("user32.dll")] private static extern bool PostMessage(IntPtr hwnd, uint msg, IntPtr wParam, IntPtr lParam);
    [DllImport("user32.dll")] private static extern bool DestroyWindow(IntPtr hwnd);
    [DllImport("user32.dll")] private static extern bool InvalidateRect(IntPtr hwnd, IntPtr rect, bool erase);
    [DllImport("user32.dll")] private static extern IntPtr BeginPaint(IntPtr hwnd, out PAINTSTRUCT ps);
    [DllImport("user32.dll")] private static extern bool EndPaint(IntPtr hwnd, ref PAINTSTRUCT ps);
    [DllImport("user32.dll")] private static extern bool GetClientRect(IntPtr hwnd, out RECT rect);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] private static extern int DrawTextW(IntPtr hdc, string text, int count, ref RECT rect, uint format);
    [DllImport("user32.dll")] private static extern IntPtr LoadCursor(IntPtr instance, IntPtr cursor);
    [DllImport("user32.dll")] private static extern IntPtr LoadIcon(IntPtr instance, IntPtr icon);
    [DllImport("user32.dll")] private static extern bool DrawIconEx(IntPtr hdc, int x, int y, IntPtr icon, int cx, int cy, uint step, IntPtr brush, int flags);
    [DllImport("user32.dll")] private static extern bool DestroyIcon(IntPtr icon);
    [DllImport("user32.dll")] private static extern IntPtr CopyIcon(IntPtr icon);
    [DllImport("shell32.dll", CharSet = CharSet.Unicode)] private static extern uint ExtractIconEx(string fileName, int iconIndex, IntPtr[] large, IntPtr[] small, uint count);
    [DllImport("kernel32.dll", CharSet = CharSet.Unicode)] private static extern IntPtr GetModuleHandle(string name);
    [DllImport("gdi32.dll")] private static extern IntPtr CreateCompatibleDC(IntPtr hdc);
    [DllImport("gdi32.dll")] private static extern IntPtr CreateCompatibleBitmap(IntPtr hdc, int width, int height);
    [DllImport("gdi32.dll")] private static extern bool DeleteDC(IntPtr hdc);
    [DllImport("gdi32.dll")] private static extern bool BitBlt(IntPtr target, int x, int y, int width, int height, IntPtr source, int sourceX, int sourceY, uint operation);
    [DllImport("gdi32.dll")] private static extern IntPtr CreateSolidBrush(uint color);
    [DllImport("gdi32.dll")] private static extern IntPtr CreateDIBPatternBrushPt(byte[] packedDib, uint usage);
    [DllImport("gdi32.dll")] private static extern bool DeleteObject(IntPtr obj);
    [DllImport("gdi32.dll")] private static extern IntPtr SelectObject(IntPtr hdc, IntPtr obj);
    [DllImport("gdi32.dll")] private static extern IntPtr GetStockObject(int index);
    [DllImport("gdi32.dll")] private static extern bool RoundRect(IntPtr hdc, int left, int top, int right, int bottom, int width, int height);
    [DllImport("user32.dll")] private static extern int FillRect(IntPtr hdc, ref RECT rect, IntPtr brush);
    [DllImport("gdi32.dll")] private static extern int SetBkMode(IntPtr hdc, int mode);
    [DllImport("gdi32.dll")] private static extern uint SetTextColor(IntPtr hdc, uint color);
    [DllImport("gdi32.dll", CharSet = CharSet.Unicode)] private static extern IntPtr CreateFontW(int height, int width, int escapement, int orientation, int weight, uint italic, uint underline, uint strikeOut, uint charSet, uint outPrecision, uint clipPrecision, uint quality, uint pitchAndFamily, string face);
}
