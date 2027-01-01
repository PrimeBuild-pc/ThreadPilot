namespace ThreadPilot.Core.Tests
{
    using System.Globalization;
    using System.IO;
    using System.Windows;
    using System.Windows.Automation;
    using System.Windows.Automation.Peers;
    using System.Windows.Controls;
    using System.Windows.Controls.Primitives;
    using System.Windows.Markup;
    using System.Windows.Media;
    using System.Windows.Media.Imaging;
    using ThreadPilot.Views;

    public sealed class TablePagesStyleTests
    {
        private sealed record Choice(string Label)
        {
            public override string ToString() => this.Label;
        }

        [Theory]
        [InlineData("Dark", "#FF2F2F2F")]
        [InlineData("Light", "#FFF0F0F0")]
        public void SecondaryTexts_StayReadableOnTheDarkestAndLightestRow(string theme, string row) => RunSta(() =>
        {
            var brushes = LoadTheme(theme);
            var background = (Color)ColorConverter.ConvertFromString(row);
            foreach (var key in new[] { "TextPrimaryBrush", "TextSecondaryBrush", "TextTertiaryBrush", "TextDimmedBrush", "AccentBrush", "WarningTextBrush" })
            {
                Assert.True(Contrast(ColorOf(brushes, key), background) >= 4.5, $"{key} on {row}: {Contrast(ColorOf(brushes, key), background):0.00}");
            }

            Assert.True(Contrast(ColorOf(brushes, "CoreCellBorderBrush"), background) >= 3);
            Assert.True(Contrast(ColorOf(brushes, "CoreOnFillBrush"), ColorOf(brushes, "CoreFillBrush")) >= 4.5);
            Assert.True(Contrast(ColorOf(brushes, "CoreOnAccentBrush"), ColorOf(brushes, "AccentBrush")) >= 4.5);
            Assert.True(Contrast(ColorOf(brushes, "CoreOnFillBrush"), ColorOf(brushes, "CoreIdleFillBrush")) >= 4.5);

            // A core strip in force must stand apart from one that is not, by lightness alone.
            Assert.True(Contrast(ColorOf(brushes, "AccentBrush"), ColorOf(brushes, "CoreIdleFillBrush")) >= 3);
        });

        [Theory]
        [InlineData("Dark")]
        [InlineData("Light")]
        public void Controls_TakeTheirTemplatesAndKeepTheirValues(string theme) => RunSta(() =>
        {
            var combo = new ComboBox { ItemsSource = new[] { new Choice("Below normal"), new Choice("High") }, SelectedIndex = 1, Width = 160 };
            var toggle = new Wpf.Ui.Controls.ToggleSwitch { IsChecked = true };
            var header = new ToggleButton { Content = "In Windows", Tag = 4 };
            var number = new NumberValue { Value = 3, Minimum = 1, Maximum = 30, Format = "{0} s" };
            AutomationProperties.SetName(number, "Refresh every");
            var panel = new StackPanel { Margin = new Thickness(20) };
            var window = new Window { Content = panel, Width = 420, Height = 420, Left = -3000, ShowInTaskbar = false, ShowActivated = false, WindowStyle = WindowStyle.None };
            window.Resources.MergedDictionaries.Add(LoadTheme(theme));
            window.Resources.MergedDictionaries.Add(new Wpf.Ui.Markup.ControlsDictionary());
            window.Resources.MergedDictionaries.Add(new ThreadPilot.Themes.TablePages());
            window.SetResourceReference(Control.BackgroundProperty, "ApplicationBackgroundBrush");
            combo.SetResourceReference(FrameworkElement.StyleProperty, "ValueComboBoxStyle");
            toggle.SetResourceReference(FrameworkElement.StyleProperty, "NeutralToggleSwitchStyle");
            header.SetResourceReference(FrameworkElement.StyleProperty, "GroupHeaderToggleStyle");
            var link = new Button { Content = "Send a test" };
            link.SetResourceReference(FrameworkElement.StyleProperty, "LinkButtonStyle");
            var flat = new Button { Content = "Delete" };
            flat.SetResourceReference(FrameworkElement.StyleProperty, "FlatButtonStyle");
            foreach (var child in new UIElement[] { header, combo, toggle, number, link, flat })
            {
                panel.Children.Add(child);
            }

            window.Show();
            try
            {
                window.UpdateLayout();
                Save(window, theme);

                Assert.Equal("High", combo.Text);

                // The value opens with the mouse: WPF-UI's own toggle style must not shrink the button under it to nothing.
                Assert.NotNull(combo.InputHitTest(new Point(combo.ActualWidth / 2, combo.ActualHeight / 2)));
                Assert.Contains(Descendants(combo).OfType<TextBlock>(), text => text.Text == "High");
                combo.SelectedIndex = 0;
                window.UpdateLayout();
                Assert.Contains(Descendants(combo).OfType<TextBlock>(), text => text.Text == "Below normal");
                Assert.True(header.IsChecked);
                Assert.Contains(Descendants(header).OfType<TextBlock>(), text => text.Text == "(4)");
                Assert.Equal(new Size(40, 32), toggle.RenderSize);

                var button = Descendants(number).OfType<ToggleButton>().Single();
                Assert.Equal("3 s", number.DisplayText);
                Assert.Equal("Refresh every: 3 s", new ToggleButtonAutomationPeer(button).GetName());
                Assert.False(number.TryCommit("0"));
                Assert.False(number.TryCommit("31"));
                Assert.False(number.TryCommit("x"));
                Assert.Equal(3, number.Value);
                Assert.True(number.TryCommit(" 12 "));
                Assert.Equal("12 s", number.DisplayText);
                number.NoneText = "Never";
                number.Value = 0;
                Assert.Equal("Never", number.DisplayText);
            }
            finally
            {
                window.Close();
            }
        });

        private static ResourceDictionary LoadTheme(string theme)
        {
            // The parser only finds the theme's WPF-UI types once their assembly is loaded.
            System.Runtime.CompilerServices.RuntimeHelpers.RunClassConstructor(typeof(Wpf.Ui.Controls.Button).TypeHandle);
            var directory = new DirectoryInfo(AppContext.BaseDirectory);
            while (directory != null && !File.Exists(Path.Combine(directory.FullName, "ThreadPilot_1.sln")))
            {
                directory = directory.Parent;
            }

            return (ResourceDictionary)XamlReader.Parse(File.ReadAllText(Path.Combine(directory!.FullName, "Themes", $"Fluent{theme}.xaml")));
        }

        private static Color ColorOf(ResourceDictionary brushes, string key) => ((SolidColorBrush)brushes[key]).Color;

        private static double Contrast(Color a, Color b)
        {
            static double Luminance(Color color)
            {
                static double Channel(byte value) => value / 255d is var c && c <= 0.03928 ? c / 12.92 : Math.Pow(((value / 255d) + 0.055) / 1.055, 2.4);
                return (0.2126 * Channel(color.R)) + (0.7152 * Channel(color.G)) + (0.0722 * Channel(color.B));
            }

            var (x, y) = (Luminance(a), Luminance(b));
            return (Math.Max(x, y) + 0.05) / (Math.Min(x, y) + 0.05);
        }

        private static IEnumerable<DependencyObject> Descendants(DependencyObject root)
        {
            for (var i = 0; i < VisualTreeHelper.GetChildrenCount(root); i++)
            {
                var child = VisualTreeHelper.GetChild(root, i);
                yield return child;
                foreach (var inner in Descendants(child))
                {
                    yield return inner;
                }
            }
        }

        // To look at the styles: set TP_STYLE_SHOTS to a folder.
        private static void Save(Window window, string name)
        {
            if (Environment.GetEnvironmentVariable("TP_STYLE_SHOTS") is not { Length: > 0 } folder)
            {
                return;
            }

            var bitmap = new RenderTargetBitmap(840, 840, 192, 192, PixelFormats.Pbgra32);
            bitmap.Render(window);
            var encoder = new PngBitmapEncoder { Frames = { BitmapFrame.Create(bitmap) } };
            using var file = File.Create(Path.Combine(folder, string.Create(CultureInfo.InvariantCulture, $"{name}.png")));
            encoder.Save(file);
        }

        private static void RunSta(Action test)
        {
            Exception? failure = null;
            var thread = new Thread(() =>
            {
                try
                {
                    test();
                }
                catch (Exception ex)
                {
                    failure = ex;
                }
            });
            thread.SetApartmentState(ApartmentState.STA);
            thread.Start();
            thread.Join();
            Assert.True(failure == null, failure?.ToString());
        }
    }
}
