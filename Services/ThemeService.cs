namespace ThreadPilot.Services
{
    using System;
    using System.Windows;
    using System.Windows.Media;
    using Microsoft.Extensions.Logging;
    using Microsoft.Win32;
    using Wpf.Ui.Appearance;
    using Wpf.Ui.Controls;

    public class ThemeService : IThemeService, IDisposable
    {
        private const string LightThemeDictionaryPath = "Themes/FluentLight.xaml";
        private const string DarkThemeDictionaryPath = "Themes/FluentDark.xaml";

        private readonly ILogger<ThemeService> logger;
        private readonly IApplicationSettingsService settingsService;
        private ResourceDictionary? activeThemeDictionary;
        private Uri? activeThemeUri;
        private bool hasAppliedTheme;

        public bool IsDarkTheme { get; private set; }

        public ThemeService(ILogger<ThemeService> logger, IApplicationSettingsService settingsService)
        {
            this.logger = logger ?? throw new ArgumentNullException(nameof(logger));
            this.settingsService = settingsService ?? throw new ArgumentNullException(nameof(settingsService));
            SystemEvents.UserPreferenceChanged += this.OnUserPreferenceChanged;
        }

        public void ApplyTheme(bool useDarkTheme)
        {
            var targetUri = new Uri(useDarkTheme ? DarkThemeDictionaryPath : LightThemeDictionaryPath, UriKind.Relative);
            if (this.hasAppliedTheme &&
                this.IsDarkTheme == useDarkTheme &&
                string.Equals(this.activeThemeUri?.OriginalString, targetUri.OriginalString, StringComparison.OrdinalIgnoreCase))
            {
                return;
            }

            var appResources = System.Windows.Application.Current?.Resources;
            if (appResources == null)
            {
                return;
            }

            try
            {
                // Keep Wpf.Ui controls aligned with app theme (NavigationView, TitleBar, etc.).
                var applicationTheme = useDarkTheme ? ApplicationTheme.Dark : ApplicationTheme.Light;
                ApplyControlsTheme(applicationTheme, WindowBackdropType.Mica);

                // ThreadPilot overrides depend on the active Wpf.Ui theme and must remain last
                // because later merged dictionaries have precedence in WPF resource lookup.
                this.activeThemeDictionary = ThemeDictionaryPolicy.ReplaceThreadPilotThemeDictionary(appResources, targetUri);

                this.IsDarkTheme = useDarkTheme;
                this.activeThemeUri = targetUri;
                this.hasAppliedTheme = true;
            }
            catch (Exception ex)
            {
                this.logger.LogError(ex, "Failed to apply theme {ThemeUri}", targetUri);
            }
        }

        internal static void ApplyControlsTheme(ApplicationTheme theme, WindowBackdropType backdrop)
        {
            if (SystemParameters.HighContrast)
            {
                ApplicationThemeManager.Apply(theme, backdrop, updateAccent: true);
                return;
            }

            // Before the swap, because wpfui builds the button brushes of the new theme from the accent it
            // finds; after it, because the new theme brings its own text colour for the accent.
            ApplyNeutralAccent(theme);
            ApplicationThemeManager.Apply(theme, backdrop, updateAccent: false);
            ApplyNeutralAccent(theme);
        }

        // ThreadPilot is monochrome: the accent is the grey of the Settings switches, not the Windows colour,
        // so that the colour left on screen always means something.
        internal static void ApplyNeutralAccent(ApplicationTheme theme)
        {
            var dark = theme == ApplicationTheme.Dark;
            var accent = dark ? Color.FromRgb(0xB4, 0xB4, 0xB4) : Color.FromRgb(0x63, 0x63, 0x63);
            ApplicationAccentColorManager.Apply(accent, accent, accent, accent);

            // wpfui picks white on a light grey too; in the dark theme the text on the accent has to be black.
            var onAccent = dark ? Colors.Black : Colors.White;
            var resources = System.Windows.Application.Current.Resources;
            resources["TextOnAccentFillColorPrimary"] = onAccent;
            resources["TextOnAccentFillColorSelectedText"] = onAccent;
        }

        public bool GetSystemUsesDarkTheme()
        {
            try
            {
                const string personalizeKey = @"Software\Microsoft\Windows\CurrentVersion\Themes\Personalize";

                using var key = Registry.CurrentUser.OpenSubKey(personalizeKey, writable: false);
                if (key != null)
                {
                    var appsThemeValue = key.GetValue("AppsUseLightTheme");
                    if (TryResolveDarkPreference(appsThemeValue, out var useDarkTheme))
                    {
                        return useDarkTheme;
                    }

                    // Fallback key used on some Windows configurations.
                    var systemThemeValue = key.GetValue("SystemUsesLightTheme");
                    if (TryResolveDarkPreference(systemThemeValue, out useDarkTheme))
                    {
                        return useDarkTheme;
                    }
                }

                var detectedTheme = ApplicationThemeManager.GetSystemTheme();
                if (detectedTheme == SystemTheme.Dark)
                {
                    return true;
                }

                if (detectedTheme == SystemTheme.Light)
                {
                    return false;
                }
            }
            catch (Exception ex)
            {
                this.logger.LogWarning(ex, "Failed to read system theme preference, falling back to light theme");
            }

            return false;
        }

        private static bool TryResolveDarkPreference(object? value, out bool useDarkTheme)
        {
            useDarkTheme = false;

            switch (value)
            {
                case int intValue:
                    useDarkTheme = intValue == 0;
                    return true;
                case long longValue:
                    useDarkTheme = longValue == 0;
                    return true;
                case string stringValue when int.TryParse(stringValue, out var parsed):
                    useDarkTheme = parsed == 0;
                    return true;
                default:
                    return false;
            }
        }

        private void OnUserPreferenceChanged(object sender, UserPreferenceChangedEventArgs e)
        {
            if (e.Category != UserPreferenceCategory.Color &&
                e.Category != UserPreferenceCategory.General &&
                e.Category != UserPreferenceCategory.VisualStyle)
            {
                return;
            }

            // Windows changes follow through only until the user picks a theme.
            if (this.settingsService.Settings.HasUserThemePreference)
            {
                return;
            }

            try
            {
                this.ApplyTheme(this.GetSystemUsesDarkTheme());
            }
            catch (Exception ex)
            {
                this.logger.LogDebug(ex, "Failed to apply theme after system preference change");
            }
        }

        public void Dispose()
        {
            SystemEvents.UserPreferenceChanged -= this.OnUserPreferenceChanged;
        }
    }

    internal static class ThemeDictionaryPolicy
    {
        public static bool IsThreadPilotThemeDictionary(string? source)
        {
            if (string.IsNullOrWhiteSpace(source))
            {
                return false;
            }

            var normalized = source.Replace('\\', '/');
            return normalized.EndsWith("Themes/FluentLight.xaml", StringComparison.OrdinalIgnoreCase) ||
                normalized.EndsWith("Themes/FluentDark.xaml", StringComparison.OrdinalIgnoreCase);
        }

        public static int GetInsertionIndex(int mergedDictionaryCount)
        {
            return Math.Max(0, mergedDictionaryCount);
        }

        public static ResourceDictionary ReplaceThreadPilotThemeDictionary(ResourceDictionary appResources, Uri targetUri)
        {
            return ReplaceThreadPilotThemeDictionary(
                appResources,
                targetUri,
                uri => new ResourceDictionary { Source = uri });
        }

        internal static ResourceDictionary ReplaceThreadPilotThemeDictionary(
            ResourceDictionary appResources,
            Uri targetUri,
            Func<Uri, ResourceDictionary> dictionaryFactory)
        {
            ArgumentNullException.ThrowIfNull(appResources);
            ArgumentNullException.ThrowIfNull(targetUri);
            ArgumentNullException.ThrowIfNull(dictionaryFactory);

            ResourceDictionary? matchingDictionary = null;
            for (int i = appResources.MergedDictionaries.Count - 1; i >= 0; i--)
            {
                var dictionary = appResources.MergedDictionaries[i];
                if (IsThreadPilotThemeDictionary(dictionary.Source?.OriginalString))
                {
                    if (matchingDictionary == null &&
                        string.Equals(dictionary.Source?.OriginalString, targetUri.OriginalString, StringComparison.OrdinalIgnoreCase))
                    {
                        matchingDictionary = dictionary;
                        continue;
                    }

                    appResources.MergedDictionaries.RemoveAt(i);
                }
            }

            if (matchingDictionary != null)
            {
                appResources.MergedDictionaries.Remove(matchingDictionary);
                appResources.MergedDictionaries.Insert(
                    GetInsertionIndex(appResources.MergedDictionaries.Count),
                    matchingDictionary);
                return matchingDictionary;
            }

            var nextDictionary = dictionaryFactory(targetUri);
            appResources.MergedDictionaries.Insert(
                GetInsertionIndex(appResources.MergedDictionaries.Count),
                nextDictionary);

            return nextDictionary;
        }
    }
}
