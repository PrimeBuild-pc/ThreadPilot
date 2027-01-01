using System;
using System.Globalization;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Data;
using System.Windows.Markup;
using ThreadPilot.Helpers;
using ThreadPilot.Services;
using ThreadPilot.ViewModels;
using Binding = System.Windows.Data.Binding;

namespace ThreadPilot.Views
{
    public partial class LogViewerView : System.Windows.Controls.UserControl
    {
        public LogViewerView()
        {
            this.InitializeComponent();
            this.Loaded += this.OnLoaded;
        }

        // Below ~620 px the dates go under the other filters, and the page scrolls a little earlier to make room for them.
        private void Page_SizeChanged(object sender, SizeChangedEventArgs e)
        {
            var narrow = e.NewSize.Width < 620;
            this.Page.MinHeight = narrow ? 560 : 460;
            Grid.SetRow(this.DateFilters, narrow ? 1 : 0);
            Grid.SetColumn(this.DateFilters, narrow ? 0 : 1);
            Grid.SetColumnSpan(this.DateFilters, narrow ? 2 : 1);
            this.DateFilters.Margin = narrow ? new Thickness(0, 8, 0, 0) : new Thickness(12, 0, 0, 0);
        }

        private void OnLoaded(object sender, RoutedEventArgs e)
        {
            TaskSafety.FireAndForget(this.OnLoadedAsync(), _ =>
            {
                // Keep the view loaded even if background initialization fails.
            });
        }

        private async Task OnLoadedAsync()
        {
            if (this.DataContext is LogViewerViewModel viewModel)
            {
                await viewModel.InitializeAsync();
            }
        }
    }

    /// <summary>Names of the activity categories, states and levels on screen; the stored and exported values stay English.</summary>
    internal static class ActivityTexts
    {
        internal static string? KeyOf(string? value) => value switch
        {
            "All" => "SettingsView_NotificationLevelAll",
            ActivityAuditCategories.Process => "PerformanceView_Process",
            ActivityAuditCategories.Affinity => "CaptureComparison_ContextAffinity",
            ActivityAuditCategories.Priority => "PerformanceView_Priority",
            ActivityAuditCategories.MemoryPriority => "ProcessPowerPlanAssociationView_SavedRuleMemoryPriority",
            ActivityAuditCategories.Rules => "MainWindow_NavRules",
            ActivityAuditCategories.PowerPlans => "MainWindow_NavPower",
            ActivityAuditCategories.Settings => "MainWindow_NavSettings",
            ActivityAuditCategories.Tweaks => "MainWindow_NavTweaks",
            ActivityAuditCategories.Optimization => "LogViewerView_CategoryOptimization",
            ActivityAuditCategories.GameBoost => "GameBoost_Title",
            ActivityAuditCategories.Diagnostics => "MainWindow_NavDiagnostics",
            ActivityAuditCategories.Safety => "LogViewerView_CategorySafety",
            "Info" or "Information" => "LogViewerView_LevelInfo",
            "Success" => "LogViewerView_LevelSuccess",
            "Warning" => "LogViewerView_LevelWarning",
            "Error" => "Msg_Masks_Error",
            "Critical" => "LogViewerView_LevelCritical",
            _ => null, // Debug and Trace are technical names
        };

        internal static string Of(object? value)
        {
            var text = value?.ToString() ?? string.Empty;
            return KeyOf(text) is { } key ? UiText.Text(key, text) : text;
        }
    }

    /// <summary>A category, state or level in the display language. Set SortMemberPath too: the table cannot tell it from this binding.</summary>
    [MarkupExtensionReturnType(typeof(object))]
    public sealed class ActivityTextExtension : MarkupExtension
    {
        public ActivityTextExtension(string path)
        {
            this.Path = path;
        }

        [ConstructorArgument("path")]
        public string Path { get; set; }

        public override object ProvideValue(IServiceProvider serviceProvider) => new MultiBinding
        {
            Mode = BindingMode.OneWay,
            Converter = Translate.Instance,
            Bindings =
            {
                new Binding(this.Path) { Mode = BindingMode.OneWay },
                new Binding(nameof(LocalizedTexts.Revision)) { Source = LocalizedTexts.Instance, Mode = BindingMode.OneWay },
            },
        }.ProvideValue(serviceProvider);

        private sealed class Translate : IMultiValueConverter
        {
            public static readonly Translate Instance = new();

            public object Convert(object[] values, Type targetType, object? parameter, CultureInfo culture) =>
                values[0] == DependencyProperty.UnsetValue ? string.Empty : ActivityTexts.Of(values[0]);

            public object[] ConvertBack(object value, Type[] targetTypes, object? parameter, CultureInfo culture) =>
                throw new NotSupportedException();
        }
    }

    /// <summary>Date and time in the display language, on the calendar of the date filters: Arabic and Persian default to another one.</summary>
    public sealed class ActivityTimeConverter : IValueConverter
    {
        public static readonly ActivityTimeConverter Instance = new();

        public object Convert(object value, Type targetType, object? parameter, CultureInfo culture)
        {
            if (culture.Calendar is not GregorianCalendar)
            {
                culture = (CultureInfo)culture.Clone();
                culture.DateTimeFormat.Calendar = culture.OptionalCalendars.OfType<GregorianCalendar>().First();
            }

            return ((DateTime)value).ToString("G", culture);
        }

        public object ConvertBack(object value, Type targetType, object? parameter, CultureInfo culture) =>
            throw new NotSupportedException();
    }

    public class BytesToMegabytesConverter : IValueConverter
    {
        public static readonly BytesToMegabytesConverter Instance = new();

        public object Convert(object value, Type targetType, object parameter, CultureInfo culture)
        {
            if (value is long bytes)
            {
                return bytes / (1024.0 * 1024.0);
            }
            return 0.0;
        }

        public object ConvertBack(object value, Type targetType, object parameter, CultureInfo culture)
        {
            throw new NotImplementedException();
        }
    }

    public class InverseBooleanConverter : IValueConverter
    {
        public static readonly InverseBooleanConverter Instance = new();

        public object Convert(object value, Type targetType, object parameter, CultureInfo culture)
        {
            if (value is bool boolValue)
            {
                return !boolValue;
            }
            return true;
        }

        public object ConvertBack(object value, Type targetType, object parameter, CultureInfo culture)
        {
            if (value is bool boolValue)
            {
                return !boolValue;
            }
            return false;
        }
    }

    public class InverseBooleanToVisibilityConverter : IValueConverter
    {
        public static readonly InverseBooleanToVisibilityConverter Instance = new();

        public object Convert(object value, Type targetType, object parameter, CultureInfo culture)
        {
            if (value is bool boolValue)
            {
                return boolValue ? Visibility.Collapsed : Visibility.Visible;
            }
            return Visibility.Visible;
        }

        public object ConvertBack(object value, Type targetType, object parameter, CultureInfo culture)
        {
            throw new NotImplementedException();
        }
    }
}

