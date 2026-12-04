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
}
