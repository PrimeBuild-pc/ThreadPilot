/*
 * ThreadPilot - optional color tag of a rule or core mask: preset swatches or a HEX value.
 */
namespace ThreadPilot.Views
{
    using System.Collections.Generic;
    using System.Windows;
    using System.Windows.Automation;
    using System.Windows.Controls;
    using System.Windows.Input;
    using System.Windows.Media;
    using System.Windows.Shapes;
    using ThreadPilot.Helpers;

    public partial class ColorTagPicker : UserControl
    {
        public static readonly DependencyProperty ColorProperty = DependencyProperty.Register(
            nameof(Color),
            typeof(string),
            typeof(ColorTagPicker),
            new FrameworkPropertyMetadata(null, FrameworkPropertyMetadataOptions.BindsTwoWayByDefault, (d, _) => ((ColorTagPicker)d).ShowColor()));

        private readonly List<(string Color, Border Frame)> frames = new();

        public ColorTagPicker()
        {
            this.InitializeComponent();
            foreach (var preset in ColorTag.Presets)
            {
                var fill = new SolidColorBrush(ColorTag.ToColor(preset));
                fill.Freeze();
                var frame = new Border
                {
                    BorderThickness = new Thickness(2),
                    CornerRadius = new CornerRadius(12),
                    Padding = new Thickness(2),
                    Child = new Ellipse { Width = 16, Height = 16, Fill = fill },
                };
                var button = new Button
                {
                    Content = frame,
                    Padding = new Thickness(1),
                    MinWidth = 0,
                    Margin = new Thickness(0, 0, 4, 4),
                    ToolTip = preset,
                };
                AutomationProperties.SetName(button, preset);
                button.Click += (_, _) => this.SetCurrentValue(ColorProperty, preset);
                this.Swatches.Children.Add(button);
                this.frames.Add((preset, frame));
            }

            this.ShowColor();
        }

        public string? Color
        {
            get => (string?)this.GetValue(ColorProperty);
            set => this.SetValue(ColorProperty, value);
        }

        private void ShowColor()
        {
            var color = ColorTag.Normalize(this.Color);
            foreach (var (preset, frame) in this.frames)
            {
                // The selected swatch is ringed in the text color.
                if (preset == color)
                {
                    frame.SetResourceReference(Border.BorderBrushProperty, "TextPrimaryBrush");
                }
                else
                {
                    frame.BorderBrush = Brushes.Transparent;
                }
            }

            // Leave what is being typed alone when it already means the current color.
            if (ColorTag.Normalize(this.HexBox.Text) != color || color == null)
            {
                this.HexBox.Text = color ?? string.Empty;
            }

            this.ErrorText.Visibility = Visibility.Collapsed;
        }

        private void OnNoneClick(object sender, RoutedEventArgs e) => this.SetCurrentValue(ColorProperty, null);

        private void OnHexChanged(object sender, TextChangedEventArgs e)
        {
            // Only typing changes the color; showing another item must not.
            if (!this.HexBox.IsKeyboardFocused)
            {
                return;
            }

            var color = ColorTag.Normalize(this.HexBox.Text);
            if (color != null)
            {
                this.SetCurrentValue(ColorProperty, color);
            }

            var complete = this.HexBox.Text.TrimStart('#').Length >= 6;
            this.ErrorText.Visibility = color == null && complete ? Visibility.Visible : Visibility.Collapsed;
        }

        private void OnHexLostFocus(object sender, KeyboardFocusChangedEventArgs e)
        {
            var text = this.HexBox.Text.Trim();
            var color = ColorTag.Normalize(text);
            if (text.Length == 0)
            {
                this.SetCurrentValue(ColorProperty, null);
            }
            else if (color != null)
            {
                this.HexBox.Text = color;
                this.ErrorText.Visibility = Visibility.Collapsed;
            }
            else
            {
                this.ErrorText.Visibility = Visibility.Visible;
                this.HexBox.Text = ColorTag.Normalize(this.Color) ?? string.Empty;
            }
        }
    }
}
