namespace ThreadPilot.Converters
{
    using System;
    using System.Globalization;
    using System.Windows.Data;

    public sealed class CpuUsageDisplayConverter : IValueConverter
    {
        public object Convert(object value, Type targetType, object parameter, CultureInfo culture)
        {
            var usage = value as double?;
            var formatted = FormatValue(usage, culture);
            if (string.Equals(parameter as string, "NoPercent", StringComparison.Ordinal) || usage == null)
            {
                return formatted;
            }

            return $"{formatted}%";
        }

        public object ConvertBack(object value, Type targetType, object parameter, CultureInfo culture)
        {
            throw new NotSupportedException();
        }

        public static string FormatValue(double? usage, CultureInfo culture)
        {
            if (!usage.HasValue)
            {
                return "n/a";
            }

            if (usage.Value > 0 && usage.Value < 0.05)
            {
                return "<0.1";
            }

            return usage.Value.ToString("N1", culture);
        }
    }
}
