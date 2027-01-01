namespace ThreadPilot.Helpers
{
    using System;
    using ThreadPilot.Models;

    public static class StartupMinimizedSuggestionPolicy
    {
        public static bool ShouldShow(ApplicationSettingsModel settings, StartupWindowBehavior behavior)
        {
            ArgumentNullException.ThrowIfNull(settings);

            return behavior.ShouldShowWindow
                && settings.AutostartWithWindows
                && !settings.StartMinimized
                && !settings.HasSeenStartupMinimizedSuggestion;
        }
    }
}
