namespace ThreadPilot.Views
{
    using System.Windows;
    using System.Windows.Media;
    using ThreadPilot.Models;

    /// <summary>
    /// The four ways of assigning cores, drawn on eight of them (the first four chosen): a full cell may be used,
    /// a dashed one is avoided if possible, a half full one is only suggested, a floor line is shut out. It is
    /// decoration next to the name of the mode, so screen readers skip it.
    /// </summary>
    public sealed class AssignmentGlyph : FrameworkElement
    {
        public static readonly DependencyProperty ModeProperty = DependencyProperty.Register(
            nameof(Mode),
            typeof(CpuAssignmentMode),
            typeof(AssignmentGlyph),
            new FrameworkPropertyMetadata(CpuAssignmentMode.Automatic, FrameworkPropertyMetadataOptions.AffectsRender));

        private static readonly DependencyProperty FillProperty = DependencyProperty.Register(
            "Fill",
            typeof(Brush),
            typeof(AssignmentGlyph),
            new FrameworkPropertyMetadata(null, FrameworkPropertyMetadataOptions.AffectsRender));

        private static readonly DependencyProperty CellBorderProperty = DependencyProperty.Register(
            "CellBorder",
            typeof(Brush),
            typeof(AssignmentGlyph),
            new FrameworkPropertyMetadata(null, FrameworkPropertyMetadataOptions.AffectsRender));

        public AssignmentGlyph()
        {
            this.FlowDirection = FlowDirection.LeftToRight;
            this.SetResourceReference(FillProperty, "CoreFillBrush");
            this.SetResourceReference(CellBorderProperty, "CoreCellBorderBrush");
        }

        public CpuAssignmentMode Mode
        {
            get => (CpuAssignmentMode)this.GetValue(ModeProperty);
            set => this.SetValue(ModeProperty, value);
        }

        protected override Size MeasureOverride(Size availableSize) => new(104, 20);

        protected override void OnRender(DrawingContext drawingContext)
        {
            var fill = (Brush?)this.GetValue(FillProperty);
            var border = (Brush?)this.GetValue(CellBorderProperty);
            var mode = this.Mode;
            for (var i = 0; i < 8; i++)
            {
                var chosen = i < 4;
                var x = i * 13;
                var cell = new Rect(x + 0.5, 0.5, 10, 18);

                if (mode != CpuAssignmentMode.AffinityMask || chosen)
                {
                    var half = mode == CpuAssignmentMode.IdealProcessor && chosen;
                    var pen = new Pen(chosen ? fill : border, 1);
                    if (!chosen)
                    {
                        pen.DashStyle = new DashStyle([2, 2], 0);
                    }

                    drawingContext.DrawRoundedRectangle(chosen && !half ? fill : null, pen, cell, 1.5, 1.5);
                    if (half)
                    {
                        drawingContext.DrawRectangle(fill, null, new Rect(x + 0.5, 11, 10, 7.5));
                    }
                }

                if (!chosen && mode is CpuAssignmentMode.AffinityMask or CpuAssignmentMode.Automatic)
                {
                    drawingContext.DrawRectangle(border, null, new Rect(x + 1, 18, 9, 1));
                }
            }
        }
    }
}
