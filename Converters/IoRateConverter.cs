namespace ThreadPilot.Converters
{
    using System.Globalization;
    using System.Windows;
    using System.Windows.Data;

    /// <summary>A rate in bytes per second as short text: empty when not measured, a dash when nothing moved.</summary>
    public sealed class IoRateConverter : IValueConverter
    {
        /// <summary>True when the rate was measured and nothing moved.</summary>
        public static readonly IValueConverter Idle = new Check(value => value is 0d);

        /// <summary>Visible when there is a measurement to show.</summary>
        public static readonly IValueConverter Measured =
            new Check(value => value is double ? Visibility.Visible : Visibility.Collapsed);

        public object Convert(object? value, Type targetType, object? parameter, CultureInfo culture) =>
            value is double rate ? Format(rate, CultureInfo.CurrentCulture) : string.Empty;

        public object ConvertBack(object? value, Type targetType, object? parameter, CultureInfo culture) =>
            throw new NotSupportedException();

        internal static string Format(double bytesPerSecond, CultureInfo culture)
        {
            if (bytesPerSecond <= 0)
            {
                return "–";
            }

            if (bytesPerSecond < 1024)
            {
                return "<1 KB/s";
            }

            string[] units = ["KB/s", "MB/s", "GB/s"];
            var value = bytesPerSecond / 1024;
            var unit = 0;
            while (value >= 999.5 && unit < units.Length - 1)
            {
                value /= 1024;
                unit++;
            }

            return $"{value.ToString(value < 9.95 ? "0.0" : "0", culture)} {units[unit]}";
        }

        private sealed class Check(Func<object?, object> check) : IValueConverter
        {
            public object Convert(object? value, Type targetType, object? parameter, CultureInfo culture) => check(value);

            public object ConvertBack(object? value, Type targetType, object? parameter, CultureInfo culture) =>
                throw new NotSupportedException();
        }
    }
}
