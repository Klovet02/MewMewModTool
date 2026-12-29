using System;
using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Text.Json.Serialization;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Interop;

namespace UndertaleModTool
{
    /// <summary>
    /// Provides <see cref="MessageBox"/> extensions for <see cref="Window"/>s.
    /// </summary>
    public static class MessageBoxExtensions
    {
        /// <summary>
        /// Shows an informational <see cref="MessageBox"/> with <paramref name="window"/> as the parent.
        /// </summary>
        /// <param name="window">The parent from which the <see cref="MessageBox"/> will show.</param>
        /// <param name="messageBoxText">A <see cref="string"/> that specifies the text to display.</param>
        /// <param name="title">A <see cref="string"/> that specifies the title bar caption to display.</param>
        /// <returns><see cref="MessageBoxResult.OK"/> or <see cref="MessageBoxResult.None"/> if
        /// the <see cref="MessageBox"/> was cancelled.</returns>
        public static MessageBoxResult ShowMessage(this Window window, string messageBoxText, string title = "MewMewModTool")
        {
            return ShowCore(window, messageBoxText, title, MessageBoxButton.OK, MessageBoxImage.Information);
        }

        /// <summary>
        /// Shows a <see cref="MessageBox"/> prompting for a yes/no question with <paramref name="window"/> as the parent.
        /// </summary>
        /// <param name="window">The parent from which the <see cref="MessageBox"/> will show.</param>
        /// <param name="messageBoxText">A <see cref="string"/> that specifies the text to display.</param>
        /// <param name="icon">The <see cref="MessageBoxImage"/> to display.</param>
        /// <param name="title">A <see cref="string"/> that specifies the title bar caption to display.</param>
        /// <returns><see cref="MessageBoxResult.Yes"/> or <see cref="MessageBoxResult.No"/> depending on the users' answer.
        /// <see cref="MessageBoxResult.None"/> if the <see cref="MessageBox"/> was cancelled.</returns>
        public static MessageBoxResult ShowQuestion(this Window window, string messageBoxText, MessageBoxImage icon = MessageBoxImage.Question, string title = "MewMewModTool")
        {
            return ShowCore(window, messageBoxText, title, MessageBoxButton.YesNo, icon);
        }

        /// <summary>
        /// Shows a <see cref="MessageBox"/> prompting for a yes/no/cancel question with <paramref name="window"/> as the parent.
        /// </summary>
        /// <param name="window">The parent from which the <see cref="MessageBox"/> will show.</param>
        /// <param name="messageBoxText">A <see cref="string"/> that specifies the text to display.</param>
        /// <param name="icon">The <see cref="MessageBoxImage"/> to display.</param>
        /// <param name="title">A <see cref="string"/> that specifies the title bar caption to display.</param>
        /// <returns><see cref="MessageBoxResult.Yes"/>, <see cref="MessageBoxResult.No"/> or <see cref="MessageBoxResult.Cancel"/> depending on the users' answer.</returns>
        public static MessageBoxResult ShowQuestionWithCancel(this Window window, string messageBoxText, MessageBoxImage icon = MessageBoxImage.Question, string title = "MewMewModTool")
        {
            return ShowCore(window, messageBoxText, title, MessageBoxButton.YesNoCancel, icon);
        }

        /// <summary>
        /// Shows a warning <see cref="MessageBox"/> with <paramref name="window"/> as the parent.
        /// </summary>
        /// <param name="window">The parent from which the <see cref="MessageBox"/> will show.</param>
        /// <param name="messageBoxText">A <see cref="string"/> that specifies the text to display.</param>
        /// <param name="title">A <see cref="string"/> that specifies the title bar caption to display.</param>
        /// <returns><see cref="MessageBoxResult.OK"/> or <see cref="MessageBoxResult.None"/> if
        /// the <see cref="MessageBox"/> was cancelled.</returns>
        public static MessageBoxResult ShowWarning(this Window window, string messageBoxText, string title = "Warning")
        {
            return ShowCore(window, messageBoxText, title, MessageBoxButton.OK, MessageBoxImage.Warning);
        }

        /// <summary>
        /// Shows an error <see cref="MessageBox"/> with <paramref name="window"/> as the parent.
        /// </summary>
        /// <param name="window">The parent from which the <see cref="MessageBox"/> will show.</param>
        /// <param name="messageBoxText">A <see cref="string"/> that specifies the text to display.</param>
        /// <param name="title">A <see cref="string"/> that specifies the title bar caption to display.</param>
        /// <returns><see cref="MessageBoxResult.OK"/> or <see cref="MessageBoxResult.None"/> if
        /// the <see cref="MessageBox"/> was cancelled.</returns>
        public static MessageBoxResult ShowError(this Window window, string messageBoxText, string title = "Error")
        {
            return ShowCore(window, messageBoxText, title, MessageBoxButton.OK, MessageBoxImage.Error);
        }

        /// <summary>
        /// The wrapper for the extensions to directly call <see cref="MessageBox.Show(Window, string, string, MessageBoxButton, MessageBoxImage)"/>.
        /// </summary>
        /// <param name="window">A Window that represents the owner window of the message box.</param>
        /// <param name="text">A <see cref="string"/> that specifies the text to display.</param>
        /// <param name="title">A <see cref="string"/> that specifies the title bar caption to display.</param>
        /// <param name="buttons">A <see cref="MessageBoxButton"/> value that specifies which button or buttons to display.</param>
        /// <param name="image">A <see cref="MessageBoxImage"/> value that specifies the icon to display.</param>
        /// <returns>A <see cref="MessageBoxResult"/> value that specifies which message box button is clicked by the user.</returns>
        private static MessageBoxResult ShowCore(this Window window, string text, string title, MessageBoxButton buttons, MessageBoxImage image)
        {
            return window.Dispatcher.Invoke(() =>
            {
                CriticalEffects.brick_warning(text);
                return ShowMewMewDialog(window, text, title, buttons, image);
            });
        }

        internal static MessageBoxResult ShowMewMewDialog(Window owner, string text, string title,
            MessageBoxButton buttons = MessageBoxButton.OK, MessageBoxImage image = MessageBoxImage.None,
            string okText = "OK", string yesText = "Yes", string noText = "No", string cancelText = "Cancel")
        {
            var actualOwner = owner ?? Application.Current?.MainWindow;
            if (actualOwner != null && !actualOwner.IsVisible)
                actualOwner = null;
            if (Settings.Instance == null || Application.Current == null)
                return MessageBox.Show(text, title ?? "MewMewModTool", buttons, image);
            var window = new MewWindow
            {
                Title = title ?? "MewMewModTool",
                Width = 520,
                MinWidth = 360,
                SizeToContent = SizeToContent.Height,
                MaxHeight = 620,
                WindowStartupLocation = actualOwner != null ? WindowStartupLocation.CenterOwner : WindowStartupLocation.CenterScreen,
                ShowInTaskbar = false,
                ResizeMode = ResizeMode.NoResize
            };
            if (actualOwner != null)
                window.Owner = actualOwner;

            var root = new Grid { Margin = new Thickness(16) };
            root.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
            root.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
            var body = new Grid { Margin = new Thickness(0, 0, 0, 16) };
            string glyph = image switch
            {
                MessageBoxImage.Error or MessageBoxImage.Warning => "!",
                MessageBoxImage.Question => "?",
                MessageBoxImage.Information => "i",
                _ => null
            };
            if (glyph != null)
            {
                body.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
                var symbol = new TextBlock
                {
                    Text = glyph,
                    FontSize = 22,
                    FontWeight = FontWeights.SemiBold,
                    Width = 34,
                    TextAlignment = System.Windows.TextAlignment.Center,
                    VerticalAlignment = VerticalAlignment.Top
                };
                symbol.SetResourceReference(TextBlock.ForegroundProperty, SystemColors.HighlightBrushKey);
                body.Children.Add(symbol);
            }
            body.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            var message = new ScrollViewer
            {
                Content = new TextBlock { Text = text ?? string.Empty, TextWrapping = TextWrapping.Wrap },
                MaxHeight = 440,
                VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
                HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled
            };
            Grid.SetColumn(message, glyph != null ? 1 : 0);
            body.Children.Add(message);
            root.Children.Add(body);

            var row = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right };
            Grid.SetRow(row, 1);
            root.Children.Add(row);
            MessageBoxResult result = buttons switch
            {
                MessageBoxButton.OK => MessageBoxResult.OK,
                MessageBoxButton.YesNo => MessageBoxResult.No,
                _ => MessageBoxResult.Cancel
            };
            void AddButton(string caption, MessageBoxResult value, bool isDefault = false, bool isCancel = false)
            {
                var button = new Button { Content = caption };
                button.MinWidth = 88;
                button.Margin = row.Children.Count == 0 ? new Thickness(0) : new Thickness(8, 0, 0, 0);
                button.IsDefault = isDefault;
                button.IsCancel = isCancel;
                button.Click += (_, _) =>
                {
                    result = value;
                    window.Close();
                };
                row.Children.Add(button);
            }
            switch (buttons)
            {
                case MessageBoxButton.OK:
                    AddButton(okText, MessageBoxResult.OK, true, true);
                    break;
                case MessageBoxButton.OKCancel:
                    AddButton(okText, MessageBoxResult.OK, true);
                    AddButton(cancelText, MessageBoxResult.Cancel, isCancel: true);
                    break;
                case MessageBoxButton.YesNo:
                    AddButton(yesText, MessageBoxResult.Yes, true);
                    AddButton(noText, MessageBoxResult.No, isCancel: true);
                    break;
                case MessageBoxButton.YesNoCancel:
                    AddButton(yesText, MessageBoxResult.Yes, true);
                    AddButton(noText, MessageBoxResult.No);
                    AddButton(cancelText, MessageBoxResult.Cancel, isCancel: true);
                    break;
                default:
                    throw new ArgumentOutOfRangeException(nameof(buttons));
            }
            window.Content = root;
            window.ShowDialog();
            return result;
        }
    }

    // Mostly from https://github.com/microsoft/wpf-samples/tree/main/Windows/SaveWindowState
    public static class WindowPlacementExtensions
    {
        private const int SwShowNormal = 1;
        private const int SwShowMinimized = 2;
        private const int SwShowMaximized = 3;
        private const int WPFRestoreToMaximized = 0x2;

        [StructLayout(LayoutKind.Sequential)]
        public struct Point
        {
            [JsonInclude] public int X;
            [JsonInclude] public int Y;
        }

        [StructLayout(LayoutKind.Sequential)]
        public struct Rect
        {
            [JsonInclude] public int Left;
            [JsonInclude] public int Top;
            [JsonInclude] public int Right;
            [JsonInclude] public int Bottom;
        }

        [StructLayout(LayoutKind.Sequential)]
        public struct WindowPlacement
        {
            public int length = Marshal.SizeOf(typeof(WindowPlacement));
            public int flags = 0;
            [JsonInclude] public int showCmd = SwShowNormal;
            public Point minPosition = new() { X = -1, Y = -1 }; 
            public Point maxPosition = new() { X = -1, Y = -1 };
            [JsonInclude] public Rect normalPosition = new();

            public WindowPlacement()
            {
            }
        }

        [DllImport("user32.dll")]
        private static extern bool SetWindowPlacement(IntPtr hWnd, in WindowPlacement lpwndpl);

        [DllImport("user32.dll")]
        private static extern bool GetWindowPlacement(IntPtr hWnd, out WindowPlacement lpwndpl);

        public static void SetPlacement(this Window window, WindowPlacement? windowPlacement)
        {
            if (windowPlacement is null) return;

            IntPtr handle = new WindowInteropHelper(window).Handle;

            if (!SetWindowPlacement(handle, windowPlacement.Value))
            {
                Trace.WriteLine("SetWindowPlacement failed");
            }
        }

        public static WindowPlacement? GetPlacement(this Window window)
        {
            IntPtr handle = new WindowInteropHelper(window).Handle;
            if (!GetWindowPlacement(handle, out WindowPlacement windowPlacement))
            {
                Trace.WriteLine("GetWindowPlacement failed");
                return null;
            }

            // If minimized, consider it as restored or maximized depending on previous state.
            windowPlacement.showCmd = (windowPlacement.showCmd == SwShowMinimized
                ? ((windowPlacement.flags & WPFRestoreToMaximized) != 0 ? SwShowMaximized : SwShowNormal)
                : windowPlacement.showCmd);

            return windowPlacement;
        }
    }
}