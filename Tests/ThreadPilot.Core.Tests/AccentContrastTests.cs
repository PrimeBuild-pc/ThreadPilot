namespace ThreadPilot.Core.Tests
{
    using System.Windows;
    using System.Windows.Controls;
    using System.Windows.Markup;
    using System.Windows.Media;
    using System.Xml.Linq;
    using Wpf.Ui.Appearance;
    using Wpf.Ui.Controls;
    using TextBlock = System.Windows.Controls.TextBlock;

    // Creates the process-wide WPF Application, so nothing else may run alongside.
    [CollectionDefinition(nameof(AccentContrastTests), DisableParallelization = true)]
    [Collection(nameof(AccentContrastTests))]
    public sealed class AccentContrastTests
    {
        private const double MinimumTextContrast = 4.5;

        [Fact]
        public void AccentButtons_KeepTextReadableInBothThemes()
        {
            Exception? failure = null;
            var thread = new Thread(() =>
            {
                var app = new Application { ShutdownMode = ShutdownMode.OnExplicitShutdown };
                try
                {
                    AssertTheme(app, ApplicationTheme.Dark);

                    // A button already on screen must take the new grey when the theme changes.
                    var open = new Wpf.Ui.Controls.Button { Appearance = ControlAppearance.Primary, Content = "Measure" };
                    var window = new Window { Style = new Style(typeof(Window)), Content = open, Width = 200, Height = 100, Left = -3000, ShowInTaskbar = false };
                    window.Show();
                    window.UpdateLayout();

                    AssertTheme(app, ApplicationTheme.Light);

                    window.UpdateLayout();
                    Assert.Equal(
                        ((SolidColorBrush)app.FindResource("AccentFillColorDefaultBrush")).Color,
                        ((SolidColorBrush)open.Background).Color);
                    window.Close();
                }
                catch (Exception ex)
                {
                    failure = ex;
                }
                finally
                {
                    app.Shutdown();
                }
            });
            thread.SetApartmentState(ApartmentState.STA);
            thread.Start();
            thread.Join();

            Assert.True(failure == null, failure?.ToString());
        }

        private static void AssertTheme(Application app, ApplicationTheme theme)
        {
            var merged = app.Resources.MergedDictionaries;
            var ours = (ResourceDictionary)XamlReader.Parse(File.ReadAllText(GetThemePath(theme)));

            // The second theme is a live switch: wpfui swaps its own dictionary, as in the running app.
            if (merged.Count == 0)
            {
                merged.Add(new Wpf.Ui.Markup.ThemesDictionary { Theme = theme });
                merged.Add(new Wpf.Ui.Markup.ControlsDictionary());
            }
            else
            {
                merged.RemoveAt(merged.Count - 1);
            }

            merged.Add(ours);
            ThreadPilot.Services.ThemeService.ApplyControlsTheme(theme, WindowBackdropType.None);
            var accent = ((SolidColorBrush)app.FindResource("AccentFillColorDefaultBrush")).Color;
            Assert.True(accent.R == accent.G && accent.G == accent.B, $"{theme} accent is not grey: {accent}");

            var button = new Wpf.Ui.Controls.Button { Appearance = ControlAppearance.Primary, Content = "Apply" };
            var disabled = new Wpf.Ui.Controls.Button { Appearance = ControlAppearance.Primary, Content = "Apply", IsEnabled = false };
            var plain = new Wpf.Ui.Controls.Button { Content = "Cancel" };
            var plainDisabled = new Wpf.Ui.Controls.Button { Content = "Delete", IsEnabled = false };
            var selectedTab = new TabItem { Header = "General", Style = PageTabItemStyle(), IsSelected = true };
            var otherTab = new TabItem { Header = "Shortcuts", Style = PageTabItemStyle() };
            var tabs = new TabControl { Items = { selectedTab, otherTab } };
            var panel = new StackPanel { Children = { button, disabled, plain, plainDisabled, tabs } };
            var window = new Window
            {
                Content = panel,
                Width = 200,
                Height = 200,
                Left = -3000,
                ShowInTaskbar = false,
                WindowStartupLocation = WindowStartupLocation.Manual,
            };
            window.Show();
            window.UpdateLayout();

            try
            {
                var page = theme == ApplicationTheme.Dark ? Color.FromRgb(0x2B, 0x2B, 0x2B) : Colors.White;

                Assert.Equal(accent, ((SolidColorBrush)button.Background).Color);

                // The reported defect: the button was readable, but its label took the page text colour.
                AssertContrast($"{theme} rest", FindText(button).Foreground, button.Background, page);
                AssertContrast($"{theme} hover", HoverForeground(button), button.MouseOverBackground, page);
                AssertContrast($"{theme} pressed", button.PressedForeground, button.PressedBackground, page);

                // WCAG exempts disabled controls; the label only has to follow the disabled colour.
                Assert.NotEqual(app.FindResource("TextPrimaryBrush").ToString(), FindText(disabled).Foreground.ToString());
                Assert.Equal(app.FindResource("TextPrimaryBrush").ToString(), FindText(plain).Foreground.ToString());
                Assert.Equal(app.FindResource("TextDisabledBrush").ToString(), FindText(plainDisabled).Foreground.ToString());

                // Which tab is open must not depend on the underline alone.
                Assert.Equal(app.FindResource("TextPrimaryBrush").ToString(), FindText(selectedTab).Foreground.ToString());
                Assert.Equal(app.FindResource("TextSecondaryBrush").ToString(), FindText(otherTab).Foreground.ToString());

                // Text placed directly on the accent fill follows the colour wpfui picks for it.
                Assert.Equal(
                    (Color)app.FindResource("TextOnAccentFillColorPrimary"),
                    ((SolidColorBrush)app.FindResource("TextOnAccentFillColorPrimaryBrush")).Color);
            }
            finally
            {
                window.Close();
            }
        }

        private static Brush HoverForeground(FrameworkElement button) =>
            (Brush)button.FindResource("AccentButtonForegroundPointerOver");

        private static TextBlock FindText(DependencyObject parent)
        {
            return Find(parent) ?? throw new InvalidOperationException("No TextBlock in the button.");

            static TextBlock? Find(DependencyObject node) =>
                node as TextBlock ?? Enumerable.Range(0, VisualTreeHelper.GetChildrenCount(node))
                    .Select(i => Find(VisualTreeHelper.GetChild(node, i)))
                    .FirstOrDefault(found => found != null);
        }

        private static void AssertContrast(string state, Brush foreground, Brush background, Color page)
        {
            var back = Composite((SolidColorBrush)background, page);
            var front = Composite((SolidColorBrush)foreground, back);
            var lighter = Math.Max(Luminance(front), Luminance(back));
            var darker = Math.Min(Luminance(front), Luminance(back));
            var ratio = (lighter + 0.05) / (darker + 0.05);

            Assert.True(ratio >= MinimumTextContrast, $"{state}: {front} on {back} is {ratio:0.00}:1");
        }

        private static Color Composite(SolidColorBrush brush, Color under)
        {
            var alpha = brush.Color.A / 255.0 * brush.Opacity;
            byte Mix(byte top, byte bottom) => (byte)Math.Round((top * alpha) + (bottom * (1 - alpha)));

            return Color.FromRgb(Mix(brush.Color.R, under.R), Mix(brush.Color.G, under.G), Mix(brush.Color.B, under.B));
        }

        private static double Luminance(Color color)
        {
            static double Linear(byte channel)
            {
                var value = channel / 255.0;
                return value <= 0.04045 ? value / 12.92 : Math.Pow((value + 0.055) / 1.055, 2.4);
            }

            return (0.2126 * Linear(color.R)) + (0.7152 * Linear(color.G)) + (0.0722 * Linear(color.B));
        }

        private static Style PageTabItemStyle()
        {
            XNamespace x = "http://schemas.microsoft.com/winfx/2006/xaml";
            var app = XDocument.Load(Path.Combine(RepositoryRoot(), "App.xaml"));
            var style = app.Descendants().Single(element => (string?)element.Attribute(x + "Key") == "PageTabItemStyle");
            return (Style)XamlReader.Parse(style.ToString());
        }

        private static string GetThemePath(ApplicationTheme theme) => Path.Combine(RepositoryRoot(), "Themes", $"Fluent{theme}.xaml");

        private static string RepositoryRoot()
        {
            var directory = new DirectoryInfo(AppContext.BaseDirectory);
            while (directory != null && !File.Exists(Path.Combine(directory.FullName, "ThreadPilot_1.sln")))
            {
                directory = directory.Parent;
            }

            return directory!.FullName;
        }
    }
}
