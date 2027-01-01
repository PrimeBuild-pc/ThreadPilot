/*
 * ThreadPilot - which plan was in use over time, one lane across the rows of the Power plans table.
 */
namespace ThreadPilot.Views
{
    using System;
    using System.Collections.Generic;
    using System.Globalization;
    using System.Linq;
    using System.Windows;
    using System.Windows.Automation;
    using System.Windows.Automation.Peers;
    using System.Windows.Controls;
    using System.Windows.Input;
    using System.Windows.Media;
    using ThreadPilot.Helpers;

    /// <summary>A stretch of time with one plan; <see cref="End"/> is null for the one still in use.</summary>
    public sealed record PlanTimelineSegment(string PlanGuid, DateTimeOffset Start, DateTimeOffset? End, string Description);

    /// <summary>A row the lane is drawn over.</summary>
    public interface IPlanTimelineRow
    {
        bool ShowsLane { get; }

        bool Owns(string planGuid);
    }

    /// <summary>Where a moment falls on the lane: from the start of the history to now, at least half an hour.</summary>
    public readonly struct TimelineScale
    {
        private static readonly int[] StepMinutes = [10, 30, 60, 120, 360, 720, 1440, 2880, 10080];

        private readonly DateTimeOffset now;
        private readonly double width;

        public TimelineScale(DateTimeOffset start, DateTimeOffset now, double width)
        {
            var span = now - start;
            this.From = now - (span > TimeSpan.FromMinutes(30) ? span : TimeSpan.FromMinutes(30));
            this.now = now;
            this.width = Math.Max(0, width);

            var minutes = (now - this.From).TotalMinutes;
            var step = minutes > 240 ? 120 : minutes > 150 ? 60 : minutes > 45 ? 30 : 10;

            // Longer than a working day: never more than five labels.
            if (minutes / step > 5)
            {
                step = StepMinutes.FirstOrDefault(
                    s => minutes / s <= 5, (int)Math.Ceiling(minutes / 5 / 10080) * 10080);
            }

            this.Step = TimeSpan.FromMinutes(step);
        }

        public DateTimeOffset From { get; }

        public TimeSpan Step { get; }

        public double X(DateTimeOffset at) =>
            Math.Clamp((at - this.From) / (this.now - this.From) * this.width, 0, this.width);

        public (double Left, double Width) Bar(DateTimeOffset start, DateTimeOffset? end)
        {
            var left = this.X(start);

            // A finished bar stops one pixel short of the next; even a few seconds can be seen.
            var length = end is { } at ? this.X(at) - left - 1 : this.width - left;
            return (left, Math.Max(2, length));
        }

        public IEnumerable<DateTimeOffset> Ticks()
        {
            var local = this.From.ToLocalTime();
            var day = new DateTimeOffset(local.Date, local.Offset);
            var aligned = this.Step < TimeSpan.FromDays(1) ? this.Step : TimeSpan.FromDays(1);
            var tick = day + (Math.Ceiling((local - day) / aligned) * aligned);
            for (; tick <= this.now; tick += this.Step)
            {
                yield return tick;
            }
        }
    }

    /// <summary>
    /// One element over the lane column of the table: the ticks in the header, then each stretch of time as a bar on the
    /// row of its plan. It is a single tab stop; the arrows go from one segment to the next.
    /// </summary>
    public sealed class PowerPlanTimelineStrip : FrameworkElement
    {
        public static readonly DependencyProperty SegmentsProperty = Register<IReadOnlyList<PlanTimelineSegment>?>(
            nameof(Segments), null, strip => strip.OnSegmentsChanged());

        public static readonly DependencyProperty NowProperty = Register<DateTimeOffset>(nameof(Now), default);

        public static readonly DependencyProperty FuturePlanProperty = Register<string?>(nameof(FuturePlan), null);

        public static readonly DependencyProperty PointedSegmentProperty = DependencyProperty.Register(
            nameof(PointedSegment),
            typeof(int),
            typeof(PowerPlanTimelineStrip),
            new FrameworkPropertyMetadata(-1, FrameworkPropertyMetadataOptions.AffectsRender | FrameworkPropertyMetadataOptions.BindsTwoWayByDefault));

        public static readonly DependencyProperty HostProperty = Register<ItemsControl?>(nameof(Host), null);

        public static readonly DependencyProperty FutureWidthProperty = Register(nameof(FutureWidth), 76d);

        private static readonly DependencyProperty PastBrushProperty = Register<Brush?>("PastBrush", null);
        private static readonly DependencyProperty AccentProperty = Register<Brush?>("Accent", null);
        private static readonly DependencyProperty TextProperty = Register<Brush?>("Text", null);
        private static readonly DependencyProperty MutedTextProperty = Register<Brush?>("MutedText", null);
        private static readonly DependencyProperty TickBrushProperty = Register<Brush?>("TickBrush", null);
        private static readonly DependencyProperty StartBrushProperty = Register<Brush?>("StartBrush", null);

        private const double HeaderHeight = 32;
        private const double BarHeight = 16;
        private const double HitHeight = 36;
        private const double HitMargin = 10;

        private readonly List<(Rect Hit, int Segment)> hits = [];
        private List<(IPlanTimelineRow Row, double Top, double Height, bool Lane)> rows = [];
        private int cursor = -1;

        public PowerPlanTimelineStrip()
        {
            // Time runs from left to right in every language.
            this.FlowDirection = FlowDirection.LeftToRight;
            this.FocusVisualStyle = null;
            this.ClipToBounds = true;
            this.Focusable = false;
            this.SetResourceReference(PastBrushProperty, "TimelinePastBrush");
            this.SetResourceReference(AccentProperty, "AccentBrush");
            this.SetResourceReference(TextProperty, "TextPrimaryBrush");
            this.SetResourceReference(MutedTextProperty, "TextSecondaryBrush");
            this.SetResourceReference(TickBrushProperty, "RowSeparatorBrush");
            this.SetResourceReference(StartBrushProperty, "TextTertiaryBrush");

            // LayoutUpdated would keep the element alive: it is listened to only while on screen.
            this.Loaded += (_, _) => this.LayoutUpdated += this.OnLayoutUpdated;
            this.Unloaded += (_, _) => this.LayoutUpdated -= this.OnLayoutUpdated;
        }

        public IReadOnlyList<PlanTimelineSegment>? Segments
        {
            get => (IReadOnlyList<PlanTimelineSegment>?)this.GetValue(SegmentsProperty);
            set => this.SetValue(SegmentsProperty, value);
        }

        public DateTimeOffset Now
        {
            get => (DateTimeOffset)this.GetValue(NowProperty);
            set => this.SetValue(NowProperty, value);
        }

        /// <summary>The plan of the dashed segment after now, or null for none.</summary>
        public string? FuturePlan
        {
            get => (string?)this.GetValue(FuturePlanProperty);
            set => this.SetValue(FuturePlanProperty, value);
        }

        /// <summary>The segment under the pointer or the keyboard, -1 for none.</summary>
        public int PointedSegment
        {
            get => (int)this.GetValue(PointedSegmentProperty);
            set => this.SetValue(PointedSegmentProperty, value);
        }

        /// <summary>The list of the rows, whose containers give the height of each lane.</summary>
        public ItemsControl? Host
        {
            get => (ItemsControl?)this.GetValue(HostProperty);
            set => this.SetValue(HostProperty, value);
        }

        /// <summary>The room kept after now for what is to come.</summary>
        public double FutureWidth
        {
            get => (double)this.GetValue(FutureWidthProperty);
            set => this.SetValue(FutureWidthProperty, value);
        }

        private IReadOnlyList<PlanTimelineSegment> Shown => this.Segments ?? [];

        protected override Size MeasureOverride(Size availableSize) => default;

        protected override void OnRender(DrawingContext drawingContext)
        {
            this.hits.Clear();
            var segments = this.Shown;
            var past = this.ActualWidth - this.FutureWidth;
            if (segments.Count == 0 || past <= 0)
            {
                return;
            }

            var scale = new TimelineScale(segments[0].Start, this.Now, past);
            this.DrawTimes(drawingContext, scale, segments[0].Start, past);
            var focused = this.IsKeyboardFocused ? this.cursor : -1;

            for (var i = 0; i < segments.Count; i++)
            {
                var segment = segments[i];
                var (left, width) = scale.Bar(segment.Start, segment.End);
                foreach (var row in this.rows.Where(r => r.Lane && r.Row.Owns(segment.PlanGuid)))
                {
                    var middle = row.Top + (row.Height / 2);
                    var bar = new Rect(left, middle - (BarHeight / 2), width, BarHeight);
                    var hit = new Rect(left - HitMargin, middle - (HitHeight / 2), width + (2 * HitMargin), HitHeight);
                    drawingContext.DrawRectangle(Brushes.Transparent, null, hit);
                    this.hits.Add((hit, i));
                    var brush = i == this.PointedSegment || i == focused ? this.Brush(TextProperty)
                        : segment.End == null ? this.Brush(AccentProperty)
                        : this.Brush(PastBrushProperty);
                    drawingContext.DrawRectangle(brush, null, bar);
                    if (i == focused)
                    {
                        bar.Inflate(3, 3);
                        drawingContext.DrawRectangle(null, new Pen(this.Brush(TextProperty), 2), bar);
                    }
                }
            }

            if (this.FuturePlan is { } future)
            {
                var pen = new Pen(this.Brush(MutedTextProperty), 1) { DashStyle = new DashStyle([3, 3], 0) };
                foreach (var row in this.rows.Where(r => r.Lane && r.Row.Owns(future)))
                {
                    var top = Math.Round(row.Top + (row.Height / 2) - (BarHeight / 2)) + 0.5;
                    var right = Math.Round(past + this.FutureWidth - 5) + 0.5;

                    // Open towards now: it starts where the present ends.
                    var outline = new StreamGeometry();
                    using (var path = outline.Open())
                    {
                        path.BeginFigure(new Point(past + 2, top), false, false);
                        path.PolyLineTo([new Point(right, top), new Point(right, top + BarHeight), new Point(past + 2, top + BarHeight)], true, false);
                    }

                    drawingContext.DrawGeometry(null, pen, outline);
                }
            }
        }

        protected override void OnMouseMove(MouseEventArgs e)
        {
            base.OnMouseMove(e);
            this.PointedSegment = this.SegmentAt(e.GetPosition(this));
        }

        protected override void OnMouseLeave(MouseEventArgs e)
        {
            base.OnMouseLeave(e);
            this.PointedSegment = this.IsKeyboardFocused ? this.cursor : -1;
        }

        protected override void OnGotKeyboardFocus(KeyboardFocusChangedEventArgs e)
        {
            base.OnGotKeyboardFocus(e);
            this.MoveTo(this.Shown.Count - 1);
        }

        protected override void OnLostKeyboardFocus(KeyboardFocusChangedEventArgs e)
        {
            base.OnLostKeyboardFocus(e);
            this.PointedSegment = -1;
            this.InvalidateVisual();
        }

        protected override void OnKeyDown(KeyEventArgs e)
        {
            base.OnKeyDown(e);
            int? to = e.Key switch
            {
                Key.Left => this.cursor - 1,
                Key.Right => this.cursor + 1,
                Key.Home => 0,
                Key.End => this.Shown.Count - 1,
                _ => null,
            };
            if (to is { } index && this.Shown.Count > 0)
            {
                this.MoveTo(index);
                e.Handled = true;
            }
        }

        protected override AutomationPeer OnCreateAutomationPeer() => new Peer(this);

        private static DependencyProperty Register<T>(string name, T value, Action<PowerPlanTimelineStrip>? changed = null) =>
            DependencyProperty.Register(
                name,
                typeof(T),
                typeof(PowerPlanTimelineStrip),
                new FrameworkPropertyMetadata(
                    value,
                    FrameworkPropertyMetadataOptions.AffectsRender,
                    changed == null ? null : (d, _) => changed((PowerPlanTimelineStrip)d)));

        private Brush? Brush(DependencyProperty property) => (Brush?)this.GetValue(property);

        private void OnSegmentsChanged()
        {
            this.Focusable = this.Shown.Count > 0;
            this.cursor = Math.Min(this.cursor, this.Shown.Count - 1);
            if (UIElementAutomationPeer.FromElement(this) is { } peer)
            {
                peer.ResetChildrenCache();
                peer.InvalidatePeer();
            }
        }

        private int SegmentAt(Point point)
        {
            for (var i = this.hits.Count - 1; i >= 0; i--)
            {
                if (this.hits[i].Hit.Contains(point))
                {
                    return this.hits[i].Segment;
                }
            }

            return -1;
        }

        private void MoveTo(int index)
        {
            if (this.Shown.Count == 0)
            {
                return;
            }

            var before = this.cursor;
            this.cursor = Math.Clamp(index, 0, this.Shown.Count - 1);
            this.PointedSegment = this.cursor;
            this.InvalidateVisual();

            var row = this.rows.FirstOrDefault(r => r.Row.Owns(this.Shown[this.cursor].PlanGuid));
            if (row.Row != null)
            {
                this.BringIntoView(new Rect(0, row.Top, this.ActualWidth, row.Height));
            }

            if (UIElementAutomationPeer.FromElement(this) is Peer peer)
            {
                peer.Announce(before >= 0 && before < this.Shown.Count ? this.Shown[before].Description : string.Empty);
            }
        }

        private void OnLayoutUpdated(object? sender, EventArgs e)
        {
            var current = new List<(IPlanTimelineRow Row, double Top, double Height, bool Lane)>();
            if (this.Host is { IsVisible: true } host)
            {
                for (var i = 0; i < host.Items.Count; i++)
                {
                    if (host.ItemContainerGenerator.ContainerFromIndex(i) is FrameworkElement { IsVisible: true } container
                        && host.Items[i] is IPlanTimelineRow row)
                    {
                        var top = Math.Round(container.TranslatePoint(default, this).Y);
                        current.Add((row, top, container.ActualHeight, row.ShowsLane));
                    }
                }
            }

            if (!current.SequenceEqual(this.rows))
            {
                this.rows = current;
                this.InvalidateVisual();
            }
        }

        // Row by row: a row that asks for a confirmation has text where the lane was.
        private void DrawLine(DrawingContext drawingContext, DependencyProperty brush, double x)
        {
            var pen = new Pen(this.Brush(brush), 1);
            foreach (var row in this.rows.Where(r => r.Lane))
            {
                drawingContext.DrawLine(pen, new Point(x, row.Top), new Point(x, row.Top + row.Height));
            }
        }

        private void DrawTimes(DrawingContext drawingContext, TimelineScale scale, DateTimeOffset start, double past)
        {
            var now = Math.Round(past) + 0.5;
            var opened = Math.Round(scale.X(start)) + 0.5;
            var taken = new List<Rect>();

            this.DrawLabel(drawingContext, UiText.Text("PowerPlanView_Now", "now"), now, TextProperty, FontWeights.SemiBold, 0.5, taken);
            var text = UiText.Text("PowerPlanView_Opened", "{0}, opened", Clock(start));

            // Left of its line, or right of it when the history fills the whole lane.
            this.DrawLabel(drawingContext, text, opened, MutedTextProperty, FontWeights.Normal, opened > 100 ? 1 : 0, taken);

            foreach (var tick in scale.Ticks())
            {
                var x = Math.Round(scale.X(tick)) + 0.5;
                this.DrawLine(drawingContext, TickBrushProperty, x);
                this.DrawLabel(drawingContext, Clock(tick), x, MutedTextProperty, FontWeights.Normal, 0.5, taken);
            }

            if (scale.X(start) > 0)
            {
                this.DrawLine(drawingContext, StartBrushProperty, opened);
            }

            this.DrawLine(drawingContext, MutedTextProperty, now);

            static string Clock(DateTimeOffset at) => at.ToLocalTime().ToString("t", CultureInfo.CurrentCulture);
        }

        // Labels that would touch one already drawn are left out.
        private void DrawLabel(
            DrawingContext drawingContext,
            string text,
            double x,
            DependencyProperty brush,
            FontWeight weight,
            double anchor,
            List<Rect> taken)
        {
            var family = (FontFamily)this.GetValue(System.Windows.Documents.TextElement.FontFamilyProperty);
            var formatted = new FormattedText(
                text,
                CultureInfo.CurrentUICulture,
                CultureInfo.CurrentUICulture.TextInfo.IsRightToLeft ? FlowDirection.RightToLeft : FlowDirection.LeftToRight,
                new Typeface(family, FontStyles.Normal, weight, FontStretches.Normal),
                12,
                this.Brush(brush) ?? Brushes.Gray,
                VisualTreeHelper.GetDpi(this).PixelsPerDip);
            var width = formatted.WidthIncludingTrailingWhitespace;
            var gap = anchor == 1 ? 4 : anchor == 0 ? -4 : 0;
            var left = Math.Clamp(x - (width * anchor) - gap, 0, Math.Max(0, this.ActualWidth - width));
            var area = new Rect(left - 3, 0, width + 6, HeaderHeight);
            if (taken.Any(other => other.IntersectsWith(area)))
            {
                return;
            }

            taken.Add(area);

            // FormattedText starts at the right edge when the text runs from right to left.
            var origin = formatted.FlowDirection == FlowDirection.RightToLeft ? left + width : left;
            drawingContext.DrawText(formatted, new Point(origin, 8));
        }

        private sealed class Peer : FrameworkElementAutomationPeer, System.Windows.Automation.Provider.IValueProvider
        {
            public Peer(PowerPlanTimelineStrip owner)
                : base(owner)
            {
            }

            public bool IsReadOnly => true;

            public string Value => this.Strip.cursor >= 0 && this.Strip.cursor < this.Strip.Shown.Count
                ? this.Strip.Shown[this.Strip.cursor].Description
                : string.Empty;

            private PowerPlanTimelineStrip Strip => (PowerPlanTimelineStrip)this.Owner;

            public void SetValue(string value) => throw new InvalidOperationException();

            public void Announce(string before) =>
                this.RaisePropertyChangedEvent(ValuePatternIdentifiers.ValueProperty, before, this.Value);

            public override object? GetPattern(PatternInterface patternInterface) =>
                patternInterface == PatternInterface.Value ? this : base.GetPattern(patternInterface);

            protected override string GetClassNameCore() => nameof(PowerPlanTimelineStrip);

            protected override AutomationControlType GetAutomationControlTypeCore() => AutomationControlType.Group;

            protected override string GetNameCore() =>
                UiText.Text("PowerPlanView_TimelineName", "Plans in use since ThreadPilot opened");

            protected override string GetHelpTextCore() =>
                UiText.Text("PowerPlanView_TimelineHelp", "Arrow keys read one stretch of time at a time.");

            protected override List<AutomationPeer> GetChildrenCore() =>
                this.Strip.Shown.Select((_, index) => (AutomationPeer)new SegmentPeer(this.Strip, index)).ToList();
        }

        private sealed class SegmentPeer : AutomationPeer
        {
            private readonly PowerPlanTimelineStrip strip;
            private readonly int index;

            public SegmentPeer(PowerPlanTimelineStrip strip, int index)
            {
                this.strip = strip;
                this.index = index;
            }

            protected override string GetNameCore() =>
                this.index < this.strip.Shown.Count ? this.strip.Shown[this.index].Description : string.Empty;

            protected override string GetClassNameCore() => "PlanSegment";

            protected override AutomationControlType GetAutomationControlTypeCore() => AutomationControlType.Text;

            protected override string GetAutomationIdCore() => "PlanSegment" + this.index.ToString(CultureInfo.InvariantCulture);

            protected override Rect GetBoundingRectangleCore()
            {
                var hit = this.strip.hits.FirstOrDefault(h => h.Segment == this.index).Hit;
                return hit.Width == 0 || PresentationSource.FromVisual(this.strip) == null
                    ? Rect.Empty
                    : new Rect(this.strip.PointToScreen(hit.TopLeft), this.strip.PointToScreen(hit.BottomRight));
            }

            protected override bool IsContentElementCore() => true;

            protected override bool IsControlElementCore() => true;

            protected override bool IsEnabledCore() => true;

            protected override bool IsOffscreenCore() => !this.strip.IsVisible;

            protected override bool HasKeyboardFocusCore() => this.strip.IsKeyboardFocused && this.strip.cursor == this.index;

            protected override bool IsKeyboardFocusableCore() => false;

            protected override bool IsPasswordCore() => false;

            protected override bool IsRequiredForFormCore() => false;

            protected override List<AutomationPeer> GetChildrenCore() => [];

            protected override string GetAcceleratorKeyCore() => string.Empty;

            protected override string GetAccessKeyCore() => string.Empty;

            protected override string GetHelpTextCore() => string.Empty;

            protected override string GetItemStatusCore() => string.Empty;

            protected override string GetItemTypeCore() => string.Empty;

            protected override AutomationPeer? GetLabeledByCore() => null;

            protected override AutomationOrientation GetOrientationCore() => AutomationOrientation.None;

            protected override Point GetClickablePointCore() => new(double.NaN, double.NaN);

            protected override void SetFocusCore() => this.strip.Focus();

            public override object? GetPattern(PatternInterface patternInterface) => null;
        }
    }
}
