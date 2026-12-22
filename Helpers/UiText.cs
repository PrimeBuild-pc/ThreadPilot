namespace ThreadPilot.Helpers;

using System.Globalization;
using System.Windows;

// Call on the UI thread only: application resources are not thread-safe.
internal static class UiText
{
    internal static string Get(string key, params object[] args)
    {
        var text = Application.Current?.TryFindResource(key) as string ?? key;
        return args.Length == 0 ? text : string.Format(CultureInfo.CurrentCulture, text, args);
    }

    // English stays at the call site as fallback (tests run without application resources). Safe off the UI thread.
    internal static string Text(string key, string english, params object?[] args)
    {
        var app = Application.Current;
        string? text = null;
        if (app != null)
        {
            text = app.Dispatcher.CheckAccess()
                ? app.TryFindResource(key) as string
                : app.Dispatcher.Thread.IsAlive && !app.Dispatcher.HasShutdownStarted
                    ? app.Dispatcher.Invoke(() => app.TryFindResource(key) as string)
                    : null;
        }

        return args.Length == 0 ? text ?? english : string.Format(CultureInfo.CurrentCulture, text ?? english, args);
    }
}
