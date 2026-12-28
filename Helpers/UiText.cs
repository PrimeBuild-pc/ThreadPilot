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

    // English stays at the call site as fallback (tests run without application resources). Safe off the UI thread:
    // TryFindResource is thread safe, and waiting for the dispatcher would deadlock a shutdown that blocks the UI thread
    // on a service that translates a status.
    internal static string Text(string key, string english, params object?[] args)
    {
        var text = Application.Current?.TryFindResource(key) as string;

        return args.Length == 0 ? text ?? english : string.Format(CultureInfo.CurrentCulture, text ?? english, args);
    }
}
