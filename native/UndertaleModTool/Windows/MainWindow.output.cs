using System;
using System.Windows.Threading;

namespace UndertaleModTool;

public partial class MainWindow
{
    private const int MaximumOutputCharacters = 1_000_000;
    private bool output_pending;

    internal void append_message(string message, bool raw = false)
    {
        if (string.IsNullOrEmpty(message) || Dispatcher.HasShutdownStarted || Dispatcher.HasShutdownFinished)
            return;
        if (!Dispatcher.CheckAccess())
        {
            try
            {
                Dispatcher.BeginInvoke(new Action(() =>
                {
                    try
                    {
                        append_message(message, raw);
                    }
                    catch (Exception ex)
                    {
                        error_log.Report(nameof(append_message) + ": ", ex);
                    }
                }), DispatcherPriority.Background);
            }
            catch (Exception ex)
            {
                error_log.Report(nameof(append_message) + ": ", ex);
            }
            return;
        }
        if (!raw)
        {
            string current = CommandBox.Text ?? string.Empty;
            string prefix = current.Length > 0 && !current.EndsWith("\n", StringComparison.Ordinal) ? Environment.NewLine : string.Empty;
            string suffix = message.EndsWith("\n", StringComparison.Ordinal) ? string.Empty : Environment.NewLine;
            message = prefix + message + suffix;
        }
        bool visible = CommandBox.IsVisible;
        double offset = CommandBox.VerticalOffset;
        bool follow = visible && (output_pending ||
            CommandBox.ExtentHeight - CommandBox.ViewportHeight - offset <= 1);
        CommandBox.AppendText(message);
        bool trimmed = CommandBox.Text.Length > MaximumOutputCharacters;
        trim_output();
        if (!visible)
            output_pending = true;
        else if (follow)
            CommandBox.ScrollToEnd();
        else if (trimmed)
            CommandBox.ScrollToVerticalOffset(offset);
    }

    private void trim_output()
    {
        string value = CommandBox.Text ?? string.Empty;
        if (value.Length <= MaximumOutputCharacters)
            return;
        int remove = value.Length - MaximumOutputCharacters;
        int newline = value.IndexOf('\n', remove);
        if (newline >= 0)
            remove = newline + 1;
        CommandBox.Text = value.Substring(Math.Min(remove, value.Length));
    }
}
