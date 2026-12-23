namespace ThreadPilot.Helpers
{
    using System;
    using System.Collections.Concurrent;
    using System.Threading.Tasks;
    using System.Windows;
    using System.Windows.Controls;
    using System.Windows.Interop;
    using System.Windows.Media;
    using System.Windows.Media.Imaging;

    /// <summary>
    /// Shows the icon of an executable on an <see cref="Image"/>: <c>helpers:ProcessIcon.Path="{Binding ExecutablePath}"</c>.
    /// Icons are read off the UI thread, once per path. A row recycled by the grid only changes the path.
    /// </summary>
    public static class ProcessIcon
    {
        public static readonly DependencyProperty PathProperty = DependencyProperty.RegisterAttached(
            "Path", typeof(string), typeof(ProcessIcon), new PropertyMetadata(null, OnPathChanged));

        private static readonly ConcurrentDictionary<string, Task<ImageSource>> Cache = new(StringComparer.OrdinalIgnoreCase);

        // What Windows shows for a program without an icon; also for processes whose path cannot be read.
        internal static ImageSource Fallback { get; } = Freeze(System.Drawing.SystemIcons.Application);

        public static string? GetPath(DependencyObject element) => (string?)element.GetValue(PathProperty);

        public static void SetPath(DependencyObject element, string? value) => element.SetValue(PathProperty, value);

        internal static Task<ImageSource> LoadAsync(string path) => Cache.GetOrAdd(path, static p => Task.Run(() => Extract(p)));

        private static async void OnPathChanged(DependencyObject element, DependencyPropertyChangedEventArgs e)
        {
            var image = (Image)element;
            var path = e.NewValue as string;
            if (string.IsNullOrWhiteSpace(path))
            {
                image.Source = Fallback;
                return;
            }

            var icon = LoadAsync(path);
            if (!icon.IsCompleted)
            {
                image.Source = Fallback;
            }

            var source = await icon;

            // The row may show another process by now.
            if (string.Equals(GetPath(image), path, StringComparison.OrdinalIgnoreCase))
            {
                image.Source = source;
            }
        }

        private static ImageSource Extract(string path)
        {
            try
            {
                using var icon = System.Drawing.Icon.ExtractAssociatedIcon(path);
                return icon == null ? Fallback : Freeze(icon);
            }
            catch (Exception)
            {
                // Missing or protected file: an icon is decoration, never worth an error.
                return Fallback;
            }
        }

        // The bitmap is a copy, so the icon handle can be released right after.
        private static ImageSource Freeze(System.Drawing.Icon icon)
        {
            var source = Imaging.CreateBitmapSourceFromHIcon(icon.Handle, Int32Rect.Empty, BitmapSizeOptions.FromEmptyOptions());
            source.Freeze();
            return source;
        }
    }
}
