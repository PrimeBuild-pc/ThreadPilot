namespace ThreadPilot.Services
{
    using System;
    using System.Collections.Generic;
    using System.Globalization;
    using System.Windows;
    using Microsoft.Extensions.Logging;
    using ThreadPilot.Helpers;

    public class LocalizationService : ILocalizationService
    {
        public const string DefaultLanguage = "en-US";
        public const string SimplifiedChineseLanguage = "zh-CN";
        public const string ItalianLanguage = "it-IT";
        public const string FrenchLanguage = "fr-FR";
        public const string GermanLanguage = "de-DE";
        public const string SpanishLanguage = "es-ES";
        public const string RussianLanguage = "ru-RU";
        public const string VietnameseLanguage = "vi-VN";
        public const string TraditionalChineseLanguage = "zh-TW";
        public const string HebrewLanguage = "he-IL";
        public const string KoreanLanguage = "ko-KR";
        public const string JapaneseLanguage = "ja-JP";
        public const string PolishLanguage = "pl-PL";
        public const string PortugueseBrazilLanguage = "pt-BR";
        public const string TurkishLanguage = "tr-TR";
        public const string ArabicLanguage = "ar-SA";
        public const string IndonesianLanguage = "id-ID";
        public const string PersianLanguage = "fa-IR";
        public const string HungarianLanguage = "hu-HU";
        public const string UkrainianLanguage = "uk-UA";

        private static readonly Dictionary<string, string> LocaleDictionaryPaths =
            new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase)
            {
                [DefaultLanguage] = "Locales/en-US.xaml",
                [SimplifiedChineseLanguage] = "Locales/zh-CN.xaml",
                [ItalianLanguage] = "Locales/it-IT.xaml",
                [FrenchLanguage] = "Locales/fr-FR.xaml",
                [GermanLanguage] = "Locales/de-DE.xaml",
                [SpanishLanguage] = "Locales/es-ES.xaml",
                [RussianLanguage] = "Locales/ru-RU.xaml",
                [VietnameseLanguage] = "Locales/vi-VN.xaml",
                [TraditionalChineseLanguage] = "Locales/zh-TW.xaml",
                [HebrewLanguage] = "Locales/he-IL.xaml",
                [KoreanLanguage] = "Locales/ko-KR.xaml",
                [JapaneseLanguage] = "Locales/ja-JP.xaml",
                [PolishLanguage] = "Locales/pl-PL.xaml",
                [PortugueseBrazilLanguage] = "Locales/pt-BR.xaml",
                [TurkishLanguage] = "Locales/tr-TR.xaml",
                [ArabicLanguage] = "Locales/ar-SA.xaml",
                [IndonesianLanguage] = "Locales/id-ID.xaml",
                [PersianLanguage] = "Locales/fa-IR.xaml",
                [HungarianLanguage] = "Locales/hu-HU.xaml",
                [UkrainianLanguage] = "Locales/uk-UA.xaml",
            };

        private readonly ILogger<LocalizationService> logger;
        private readonly IReadOnlyDictionary<string, IReadOnlyDictionary<string, string>>? localizedStringOverrides;
        private ResourceDictionary? activeLocaleDictionary;
        private ResourceDictionary? englishFallbackDictionary;
        private Uri? activeLocaleUri;

        public string CurrentLanguage { get; private set; } = DefaultLanguage;

        public event EventHandler<string>? LanguageChanged;

        public LocalizationService(ILogger<LocalizationService> logger)
            : this(logger, localizedStringOverrides: null)
        {
        }

        public LocalizationService(
            ILogger<LocalizationService> logger,
            IReadOnlyDictionary<string, string>? englishStrings,
            IReadOnlyDictionary<string, string>? chineseStrings)
            : this(logger, CreateOverrides(englishStrings, chineseStrings))
        {
        }

        internal LocalizationService(
            ILogger<LocalizationService> logger,
            IReadOnlyDictionary<string, IReadOnlyDictionary<string, string>>? localizedStringOverrides)
        {
            this.logger = logger ?? throw new ArgumentNullException(nameof(logger));
            this.localizedStringOverrides = localizedStringOverrides;
        }

        internal static IReadOnlyCollection<string> SupportedLanguages => LocaleDictionaryPaths.Keys;

        public static string NormalizeLanguage(string? language)
        {
            return TryNormalizeSupportedLanguage(language, out var normalizedLanguage)
                ? normalizedLanguage
                : DefaultLanguage;
        }

        internal static bool TryNormalizeSupportedLanguage(string? language, out string normalizedLanguage)
        {
            if (!string.IsNullOrWhiteSpace(language))
            {
                foreach (var supportedLanguage in LocaleDictionaryPaths.Keys)
                {
                    if (string.Equals(language, supportedLanguage, StringComparison.OrdinalIgnoreCase))
                    {
                        normalizedLanguage = supportedLanguage;
                        return true;
                    }
                }
            }

            normalizedLanguage = DefaultLanguage;
            return false;
        }

        internal static string ResolveLanguagePreference(string? language, CultureInfo systemUiCulture)
        {
            if (TryNormalizeSupportedLanguage(language, out var normalizedLanguage))
            {
                return normalizedLanguage;
            }

            return ResolveSystemLanguage(systemUiCulture);
        }

        internal static string ResolveSystemLanguage(CultureInfo systemUiCulture)
        {
            ArgumentNullException.ThrowIfNull(systemUiCulture);

            var language = systemUiCulture.TwoLetterISOLanguageName;
            return language.ToLowerInvariant() switch
            {
                "en" => DefaultLanguage,
                "it" => ItalianLanguage,
                "fr" => FrenchLanguage,
                "de" => GermanLanguage,
                "es" => SpanishLanguage,
                "ru" => RussianLanguage,
                "vi" => VietnameseLanguage,
                "he" or "iw" => HebrewLanguage,
                "ko" => KoreanLanguage,
                "ja" => JapaneseLanguage,
                "pl" => PolishLanguage,
                "pt" => PortugueseBrazilLanguage,
                "tr" => TurkishLanguage,
                "ar" => ArabicLanguage,
                "id" or "in" => IndonesianLanguage,
                "fa" => PersianLanguage,
                "hu" => HungarianLanguage,
                "uk" => UkrainianLanguage,
                "zh" => IsTraditionalChineseCulture(systemUiCulture) ? TraditionalChineseLanguage : SimplifiedChineseLanguage,
                _ => DefaultLanguage,
            };
        }

        internal static bool IsRightToLeft(string? language)
        {
            return NormalizeLanguage(language) is HebrewLanguage or ArabicLanguage or PersianLanguage;
        }

        public void ApplyLanguage(string? language)
        {
            var normalizedLanguage = NormalizeLanguage(language);
            var targetUri = new Uri(GetDictionaryPath(normalizedLanguage), UriKind.Relative);

            var appResources = System.Windows.Application.Current?.Resources;
            if (appResources == null)
            {
                this.CurrentLanguage = normalizedLanguage;
                this.activeLocaleUri = targetUri;
                this.RaiseLanguageChanged(normalizedLanguage);
                return;
            }

            try
            {
                this.ApplyLanguageDictionary(appResources, targetUri);
                ApplyTextDirection(appResources, normalizedLanguage);
                this.CurrentLanguage = normalizedLanguage;
                this.activeLocaleUri = targetUri;
                this.logger.LogInformation("Applied display language {Language}", normalizedLanguage);
                this.RaiseLanguageChanged(normalizedLanguage);
            }
            catch (Exception ex)
            {
                this.logger.LogError(ex, "Failed to apply language {Language}", normalizedLanguage);
                this.ApplyEnglishFallback(appResources, normalizedLanguage);
            }
        }

        private void RaiseLanguageChanged(string language)
        {
            LocalizedTexts.Instance.Refresh();
            this.LanguageChanged?.Invoke(this, language);
        }

        public string GetString(string key)
        {
            if (string.IsNullOrWhiteSpace(key))
            {
                return string.Empty;
            }

            if (this.TryGetStringFromOverrides(this.CurrentLanguage, key, out var localized))
            {
                return localized;
            }

            if (this.TryGetStringFromApplicationResources(key, out localized))
            {
                return localized;
            }

            if (this.activeLocaleDictionary != null && TryGetString(this.activeLocaleDictionary, key, out localized))
            {
                return localized;
            }

            if (this.CurrentLanguage != DefaultLanguage &&
                this.TryGetStringFromOverrides(DefaultLanguage, key, out localized))
            {
                return localized;
            }

            if (this.CurrentLanguage != DefaultLanguage &&
                this.TryGetStringFromEnglishFallbackDictionary(key, out localized))
            {
                return localized;
            }

            return key;
        }

        private void ApplyLanguageDictionary(ResourceDictionary appResources, Uri targetUri)
        {
            ResourceDictionary? matchingDictionary = null;
            for (var i = appResources.MergedDictionaries.Count - 1; i >= 0; i--)
            {
                var dictionary = appResources.MergedDictionaries[i];
                var source = dictionary.Source?.OriginalString;
                if (IsLocaleDictionary(source))
                {
                    if (matchingDictionary == null &&
                        string.Equals(source, targetUri.OriginalString, StringComparison.OrdinalIgnoreCase))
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
                appResources.MergedDictionaries.Insert(0, matchingDictionary);
                this.activeLocaleDictionary = matchingDictionary;
            }
            else
            {
                var nextDictionary = new ResourceDictionary { Source = targetUri };
                appResources.MergedDictionaries.Insert(0, nextDictionary);
                this.activeLocaleDictionary = nextDictionary;
            }
        }

        private static string GetDictionaryPath(string language)
        {
            return LocaleDictionaryPaths.TryGetValue(language, out var path)
                ? path
                : LocaleDictionaryPaths[DefaultLanguage];
        }

        private static bool IsLocaleDictionary(string? source)
        {
            if (string.IsNullOrWhiteSpace(source))
            {
                return false;
            }

            foreach (var path in LocaleDictionaryPaths.Values)
            {
                if (source.EndsWith(path, StringComparison.OrdinalIgnoreCase))
                {
                    return true;
                }
            }

            return false;
        }

        private static bool TryGetString(ResourceDictionary dictionary, string key, out string value)
        {
            if (dictionary.Contains(key) && dictionary[key] is string text && !string.IsNullOrEmpty(text))
            {
                value = text;
                return true;
            }

            value = string.Empty;
            return false;
        }

        private bool TryGetStringFromOverrides(string language, string key, out string value)
        {
            if (this.localizedStringOverrides != null &&
                this.localizedStringOverrides.TryGetValue(language, out var source) &&
                source.TryGetValue(key, out var text) &&
                !string.IsNullOrEmpty(text))
            {
                value = text;
                return true;
            }

            value = string.Empty;
            return false;
        }

        private bool TryGetStringFromApplicationResources(string key, out string value)
        {
            value = string.Empty;
            var app = System.Windows.Application.Current;
            if (app == null)
            {
                return false;
            }

            try
            {
                if (app.Dispatcher.CheckAccess())
                {
                    return TryGetApplicationResourceValue(app, key, out value);
                }

                var found = false;
                var dispatcherValue = string.Empty;
                app.Dispatcher.Invoke(() =>
                {
                    found = TryGetApplicationResourceValue(app, key, out dispatcherValue);
                });
                value = dispatcherValue;
                return found;
            }
            catch (Exception ex)
            {
                this.logger.LogDebug(ex, "Failed to read localized resource {Key}", key);
                return false;
            }
        }

        private static bool TryGetApplicationResourceValue(System.Windows.Application app, string key, out string value)
        {
            if (app.Resources.Contains(key) && app.Resources[key] is string text && !string.IsNullOrEmpty(text))
            {
                value = text;
                return true;
            }

            value = string.Empty;
            return false;
        }

        private bool TryGetStringFromEnglishFallbackDictionary(string key, out string value)
        {
            value = string.Empty;
            try
            {
                this.englishFallbackDictionary ??= new ResourceDictionary
                {
                    Source = new Uri(LocaleDictionaryPaths[DefaultLanguage], UriKind.Relative),
                };
                return TryGetString(this.englishFallbackDictionary, key, out value);
            }
            catch (Exception ex)
            {
                this.logger.LogDebug(ex, "Failed to load English fallback localization dictionary");
                return false;
            }
        }

        private static bool IsTraditionalChineseCulture(CultureInfo culture)
        {
            var name = culture.Name;
            if (name.Contains("Hans", StringComparison.OrdinalIgnoreCase))
            {
                return false;
            }

            return name.Contains("Hant", StringComparison.OrdinalIgnoreCase) ||
                name.Contains("CHT", StringComparison.OrdinalIgnoreCase) ||
                name.EndsWith("-TW", StringComparison.OrdinalIgnoreCase) ||
                name.EndsWith("-HK", StringComparison.OrdinalIgnoreCase) ||
                name.EndsWith("-MO", StringComparison.OrdinalIgnoreCase);
        }

        // Windows bind these with DynamicResource: mirroring for RTL languages, and xml:lang for CJK glyph selection.
        private static void ApplyTextDirection(ResourceDictionary appResources, string language)
        {
            appResources["AppFlowDirection"] = IsRightToLeft(language)
                ? System.Windows.FlowDirection.RightToLeft
                : System.Windows.FlowDirection.LeftToRight;
            appResources["AppXmlLanguage"] = System.Windows.Markup.XmlLanguage.GetLanguage(language);
        }

        private void ApplyEnglishFallback(ResourceDictionary appResources, string failedLanguage)
        {
            var fallbackUri = new Uri(GetDictionaryPath(DefaultLanguage), UriKind.Relative);
            try
            {
                if (!string.Equals(failedLanguage, DefaultLanguage, StringComparison.OrdinalIgnoreCase))
                {
                    this.ApplyLanguageDictionary(appResources, fallbackUri);
                }

                ApplyTextDirection(appResources, DefaultLanguage);

                this.CurrentLanguage = DefaultLanguage;
                this.activeLocaleUri = fallbackUri;
                this.RaiseLanguageChanged(DefaultLanguage);
            }
            catch (Exception fallbackException)
            {
                this.CurrentLanguage = DefaultLanguage;
                this.activeLocaleUri = fallbackUri;
                this.logger.LogError(fallbackException, "Failed to apply English fallback language");
                this.RaiseLanguageChanged(DefaultLanguage);
            }
        }

        private static Dictionary<string, IReadOnlyDictionary<string, string>>? CreateOverrides(
            IReadOnlyDictionary<string, string>? englishStrings,
            IReadOnlyDictionary<string, string>? chineseStrings)
        {
            if (englishStrings == null && chineseStrings == null)
            {
                return null;
            }

            var overrides = new Dictionary<string, IReadOnlyDictionary<string, string>>(StringComparer.OrdinalIgnoreCase);
            if (englishStrings != null)
            {
                overrides[DefaultLanguage] = englishStrings;
            }

            if (chineseStrings != null)
            {
                overrides[SimplifiedChineseLanguage] = chineseStrings;
            }

            return overrides;
        }
    }
}
