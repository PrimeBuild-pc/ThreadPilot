namespace ThreadPilot.Views
{
    using System;
    using System.Linq;
    using System.Windows;
    using System.Windows.Controls;

    /// <summary>
    /// Label and value pairs in equal columns, as many as fit at <see cref="MinColumnWidth"/>. Hidden pairs leave no hole.
    /// </summary>
    public sealed class FieldGrid : System.Windows.Controls.Panel
    {
        public static readonly DependencyProperty MinColumnWidthProperty = DependencyProperty.Register(
            nameof(MinColumnWidth),
            typeof(double),
            typeof(FieldGrid),
            new FrameworkPropertyMetadata(250d, FrameworkPropertyMetadataOptions.AffectsMeasure));

        public double MinColumnWidth
        {
            get => (double)this.GetValue(MinColumnWidthProperty);
            set => this.SetValue(MinColumnWidthProperty, value);
        }

        protected override System.Windows.Size MeasureOverride(System.Windows.Size availableSize)
        {
            var columns = this.Columns(availableSize.Width);
            var width = double.IsInfinity(availableSize.Width) ? columns * this.MinColumnWidth : availableSize.Width;
            foreach (UIElement child in this.InternalChildren)
            {
                child.Measure(new System.Windows.Size(width / columns, double.PositiveInfinity));
            }

            var height = this.Shown().Chunk(columns).Sum(row => row.Max(child => child.DesiredSize.Height));
            return new System.Windows.Size(width, height);
        }

        protected override System.Windows.Size ArrangeOverride(System.Windows.Size finalSize)
        {
            var columns = this.Columns(finalSize.Width);
            var width = finalSize.Width / columns;
            var top = 0d;
            foreach (var row in this.Shown().Chunk(columns))
            {
                var height = row.Max(child => child.DesiredSize.Height);
                for (var column = 0; column < row.Length; column++)
                {
                    row[column].Arrange(new Rect(column * width, top, width, height));
                }

                top += height;
            }

            return finalSize;
        }

        private int Columns(double width) =>
            double.IsInfinity(width) ? 3 : Math.Clamp((int)(width / this.MinColumnWidth), 1, 3);

        private UIElement[] Shown() =>
            this.InternalChildren.Cast<UIElement>().Where(child => child.Visibility != Visibility.Collapsed).ToArray();
    }
}
