namespace ThreadPilot.Views
{
    using System.Windows;
    using System.Windows.Media;
    using ThreadPilot.Services;

    /// <summary>
    /// The last samples of a rate as small bars, newest on the right. The scale is logarithmic and the same
    /// for every process (1 KB/s to 1 GB/s), so a tall bar always means more than a short one. It draws only
    /// when the values change.
    /// </summary>
    public sealed class IoSparkline : FrameworkElement
    {
        public static readonly DependencyProperty ValuesProperty = DependencyProperty.Register(
            nameof(Values),
            typeof(IReadOnlyList<double>),
            typeof(IoSparkline),
            new FrameworkPropertyMetadata(null, FrameworkPropertyMetadataOptions.AffectsRender));

        public static readonly DependencyProperty FillProperty = DependencyProperty.Register(
            nameof(Fill),
            typeof(Brush),
            typeof(IoSparkline),
            new FrameworkPropertyMetadata(Brushes.Gray, FrameworkPropertyMetadataOptions.AffectsRender));

        public IReadOnlyList<double>? Values
        {
            get => (IReadOnlyList<double>?)this.GetValue(ValuesProperty);
            set => this.SetValue(ValuesProperty, value);
        }

        public Brush Fill
        {
            get => (Brush)this.GetValue(FillProperty);
            set => this.SetValue(FillProperty, value);
        }

        /// <summary>The height of a bar as a fraction of the control.</summary>
        internal static double Level(double bytesPerSecond) =>
            bytesPerSecond < 1024 ? 0 : Math.Clamp(Math.Log2(bytesPerSecond / 1024) / 20, 0.12, 1);

        protected override void OnRender(DrawingContext drawingContext)
        {
            var values = this.Values;
            if (values == null || values.Count == 0)
            {
                return;
            }

            var step = this.ActualWidth / ProcessIoSampler.HistoryLength;
            var barWidth = Math.Max(1, step - 1);
            var first = ProcessIoSampler.HistoryLength - values.Count;
            for (var i = 0; i < values.Count; i++)
            {
                // An idle sample keeps a one pixel foot, so the graph reads as a timeline.
                var height = Math.Max(1, Level(values[i]) * this.ActualHeight);
                var bar = new Rect((first + i) * step, this.ActualHeight - height, barWidth, height);
                drawingContext.DrawRectangle(this.Fill, null, bar);
            }
        }
    }
}
