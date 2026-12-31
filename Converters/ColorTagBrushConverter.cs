/*
 * ThreadPilot - brush for a color tag, readable on the current theme.
 */
namespace ThreadPilot.Converters
{
    using System;
    using System.Globalization;
    using System.Windows;
    using System.Windows.Data;
    using System.Windows.Media;
    using ThreadPilot.Helpers;

    /// <summary>
    /// Values: the "#RRGGBB" tag and the row's own text brush, which tells a dark theme from a light one and
    /// follows a theme switch. High Contrast keeps the system text color; weight and marker still tell the tag.
    /// </summary>
    public sealed class ColorTagBrushConverter : IMultiValueConverter
    {
        public static ColorTagBrushConverter Instance { get; } = new();

        public object Convert(object[] values, Type targetType, object parameter, CultureInfo culture)
        {
            var text = values.Length > 1 ? values[1] as SolidColorBrush : null;
            var tag = values.Length > 0 ? ColorTag.Normalize(values[0] as string) : null;
            if (tag == null || SystemParameters.HighContrast)
            {
                return text ?? (object)DependencyProperty.UnsetValue;
            }

            var darkBackground = text != null && ColorTag.Luminance(text.Color) > 0.4;
            var brush = new SolidColorBrush(ColorTag.Readable(ColorTag.ToColor(tag), darkBackground));
            brush.Freeze();
            return brush;
        }

        public object[] ConvertBack(object value, Type[] targetTypes, object parameter, CultureInfo culture) =>
            throw new NotSupportedException();
    }
}
