namespace ThreadPilot.Views
{
    using System.Globalization;
    using System.Windows;
    using System.Windows.Automation;
    using System.Windows.Automation.Peers;
    using System.Windows.Input;
    using ThreadPilot.Helpers;

    /// <summary>A whole number shown as text; clicking it opens a box to type it and, for short ranges, a slider.</summary>
    public partial class NumberValue : System.Windows.Controls.UserControl
    {
        // Above this many steps a slider cannot be aimed any more.
        private const int MaxSliderSteps = 100;

        public static readonly DependencyProperty ValueProperty = DependencyProperty.Register(
            nameof(Value),
            typeof(int),
            typeof(NumberValue),
            new FrameworkPropertyMetadata(0, FrameworkPropertyMetadataOptions.BindsTwoWayByDefault, (d, _) => ((NumberValue)d).UpdateText()));

        public static readonly DependencyProperty MinimumProperty = DependencyProperty.Register(
            nameof(Minimum), typeof(int), typeof(NumberValue), new PropertyMetadata(0));

        public static readonly DependencyProperty MaximumProperty = DependencyProperty.Register(
            nameof(Maximum), typeof(int), typeof(NumberValue), new PropertyMetadata(100));

        public static readonly DependencyProperty StepProperty = DependencyProperty.Register(
            nameof(Step), typeof(int), typeof(NumberValue), new PropertyMetadata(1));

        public static readonly DependencyProperty FormatProperty = DependencyProperty.Register(
            nameof(Format), typeof(string), typeof(NumberValue), new PropertyMetadata("{0}", (d, _) => ((NumberValue)d).UpdateText()));

        public static readonly DependencyProperty NoneTextProperty = DependencyProperty.Register(
            nameof(NoneText), typeof(string), typeof(NumberValue), new PropertyMetadata(null, (d, _) => ((NumberValue)d).UpdateText()));

        private static readonly DependencyPropertyKey DisplayTextKey = DependencyProperty.RegisterReadOnly(
            nameof(DisplayText), typeof(string), typeof(NumberValue), new PropertyMetadata("0"));

        public static readonly DependencyProperty DisplayTextProperty = DisplayTextKey.DependencyProperty;

        private bool isFilling;
        private bool isCancelled;

        public NumberValue()
        {
            this.InitializeComponent();
            this.UpdateText();
        }

        public int Value
        {
            get => (int)this.GetValue(ValueProperty);
            set => this.SetValue(ValueProperty, value);
        }

        public int Minimum
        {
            get => (int)this.GetValue(MinimumProperty);
            set => this.SetValue(MinimumProperty, value);
        }

        public int Maximum
        {
            get => (int)this.GetValue(MaximumProperty);
            set => this.SetValue(MaximumProperty, value);
        }

        /// <summary>Gets or sets the step of the slider; a typed number can be any in the range.</summary>
        public int Step
        {
            get => (int)this.GetValue(StepProperty);
            set => this.SetValue(StepProperty, value);
        }

        /// <summary>Gets or sets the text around the number, such as "{0} s".</summary>
        public string Format
        {
            get => (string)this.GetValue(FormatProperty);
            set => this.SetValue(FormatProperty, value);
        }

        /// <summary>Gets or sets the word for "no value", stored as 0; null when a number is required.</summary>
        public string? NoneText
        {
            get => (string?)this.GetValue(NoneTextProperty);
            set => this.SetValue(NoneTextProperty, value);
        }

        public string DisplayText => (string)this.GetValue(DisplayTextProperty);

        internal bool TryCommit(string text)
        {
            if (!int.TryParse(text.Trim(), NumberStyles.None, CultureInfo.CurrentCulture, out var number) || number < this.Minimum || number > this.Maximum)
            {
                this.Hint.Text = UiText.Text("NumberValue_Invalid", "Enter a whole number from {0} to {1}.", this.Minimum, this.Maximum);
                this.Hint.SetResourceReference(ForegroundProperty, "WarningTextBrush");
                LiveRegion.SetAnnounce(this.Hint, this.Hint.Text);
                this.Entry.SelectAll();
                return false;
            }

            this.SetCurrentValue(ValueProperty, number);
            return true;
        }

        protected override AutomationPeer OnCreateAutomationPeer() => new Peer(this);

        protected override void OnPropertyChanged(DependencyPropertyChangedEventArgs e)
        {
            base.OnPropertyChanged(e);
            if (e.Property == AutomationProperties.NameProperty)
            {
                this.UpdateText();
            }
        }

        private void UpdateText()
        {
            if (this.ValueButton == null)
            {
                return;
            }

            var text = this.Value == 0 && this.NoneText != null
                ? this.NoneText
                : string.Format(CultureInfo.CurrentCulture, this.Format ?? "{0}", this.Value);
            this.SetValue(DisplayTextKey, text);
            var name = AutomationProperties.GetName(this);
            AutomationProperties.SetName(this.ValueButton, string.IsNullOrEmpty(name) ? text : $"{name}: {text}");
            AutomationProperties.SetName(this.Entry, name);
            AutomationProperties.SetName(this.Slider, name);
        }

        private void Editor_Opened(object? sender, EventArgs e)
        {
            this.isFilling = true;
            this.isCancelled = false;
            this.Entry.Text = (this.Value == 0 && this.NoneText != null ? this.Minimum : this.Value).ToString(CultureInfo.CurrentCulture);
            this.NoneButton.Visibility = this.NoneText == null ? Visibility.Collapsed : Visibility.Visible;
            this.Slider.Visibility = (this.Maximum - this.Minimum) / Math.Max(1, this.Step) > MaxSliderSteps ? Visibility.Collapsed : Visibility.Visible;
            this.Slider.Minimum = this.Minimum;
            this.Slider.Maximum = this.Maximum;
            this.Slider.TickFrequency = this.Slider.SmallChange = this.Step;
            this.Slider.LargeChange = this.Step * 5;
            this.Slider.Value = this.Value;
            this.Hint.Text = UiText.Text("NumberValue_Range", "From {0} to {1}", this.Minimum, this.Maximum);
            this.Hint.SetResourceReference(ForegroundProperty, "TextTertiaryBrush");
            this.isFilling = false;
            this.Entry.Focus();
            this.Entry.SelectAll();
        }

        // Clicking elsewhere keeps the number that was chosen, as a drop-down does; only Esc drops it.
        private void Editor_Closed(object? sender, EventArgs e)
        {
            if (!this.isCancelled)
            {
                _ = this.TryCommit(this.Entry.Text);
            }
        }

        private void Editor_PreviewKeyDown(object sender, KeyEventArgs e)
        {
            if (e.Key == Key.Escape)
            {
                e.Handled = true;
                this.Cancel();
            }
            else if (e.Key == Key.Enter && e.OriginalSource is not System.Windows.Controls.Button)
            {
                e.Handled = true;
                this.Commit();
            }
        }

        private void SetButton_Click(object sender, RoutedEventArgs e) => this.Commit();

        private void NoneButton_Click(object sender, RoutedEventArgs e)
        {
            this.SetCurrentValue(ValueProperty, 0);
            this.Cancel();
        }

        // The slider fills the box; the number is stored once, when the popup closes.
        private void Slider_ValueChanged(object sender, RoutedPropertyChangedEventArgs<double> e)
        {
            if (!this.isFilling)
            {
                this.Entry.Text = ((int)e.NewValue).ToString(CultureInfo.CurrentCulture);
            }
        }

        // Closes without reading the box.
        private void Cancel()
        {
            this.isCancelled = true;
            this.Close();
        }

        private void Commit()
        {
            if (this.TryCommit(this.Entry.Text))
            {
                this.Close();
            }
        }

        private void Close()
        {
            this.Editor.IsOpen = false;
            this.ValueButton.Focus();
        }

        // The button inside already carries the name and the value.
        private sealed class Peer(NumberValue owner) : UserControlAutomationPeer(owner)
        {
            protected override bool IsControlElementCore() => false;

            protected override bool IsContentElementCore() => false;
        }
    }
}
