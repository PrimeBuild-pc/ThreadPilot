/*
 * ThreadPilot - color tags of rules and core masks.
 */
namespace ThreadPilot.Helpers
{
    using System;
    using System.Collections.Generic;
    using System.Globalization;
    using System.Windows.Media;

    public static class ColorTag
    {
        /// <summary>The swatches offered in the editor. Any other color can be typed as HEX.</summary>
        public static IReadOnlyList<string> Presets { get; } =
            ["#E5484D", "#F76B15", "#FFC53D", "#30A46C", "#12A594", "#0090FF", "#8E4EC6", "#D6409F"];

        /// <summary>"#RRGGBB" for a six-digit HEX color with or without '#', otherwise null.</summary>
        public static string? Normalize(string? value)
        {
            var hex = value?.Trim();
            if (string.IsNullOrEmpty(hex))
            {
                return null;
            }

            hex = hex[0] == '#' ? hex[1..] : hex;
            return hex.Length == 6 && int.TryParse(hex, NumberStyles.AllowHexSpecifier, CultureInfo.InvariantCulture, out _)
                ? "#" + hex.ToUpperInvariant()
                : null;
        }

        public static Color ToColor(string normalized) => (Color)ColorConverter.ConvertFromString(normalized);

        /// <summary>
        /// The color, moved towards white (dark theme) or black (light theme) until text in it reaches a 4.5:1
        /// contrast on the least favourable row background, so any HEX stays readable.
        /// </summary>
        public static Color Readable(Color color, bool darkBackground)
        {
            var background = darkBackground ? Color.FromRgb(0x2D, 0x2D, 0x2D) : Color.FromRgb(0xF0, 0xF0, 0xF0);
            var target = darkBackground ? Colors.White : Colors.Black;
            var result = color;
            for (var step = 1; step <= 20 && Contrast(result, background) < 4.5; step++)
            {
                var amount = step / 20.0;
                result = Color.FromRgb(
                    Blend(color.R, target.R, amount),
                    Blend(color.G, target.G, amount),
                    Blend(color.B, target.B, amount));
            }

            return result;
        }

        public static double Contrast(Color first, Color second)
        {
            var a = Luminance(first);
            var b = Luminance(second);
            return (Math.Max(a, b) + 0.05) / (Math.Min(a, b) + 0.05);
        }

        public static double Luminance(Color color) =>
            (0.2126 * Linear(color.R)) + (0.7152 * Linear(color.G)) + (0.0722 * Linear(color.B));

        private static byte Blend(byte from, byte to, double amount) => (byte)Math.Round(from + ((to - from) * amount));

        private static double Linear(byte channel)
        {
            var value = channel / 255.0;
            return value <= 0.04045 ? value / 12.92 : Math.Pow((value + 0.055) / 1.055, 2.4);
        }
    }
}
