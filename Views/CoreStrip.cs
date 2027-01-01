namespace ThreadPilot.Views
{
    using System;
    using System.Collections.Generic;
    using System.Globalization;
    using System.Linq;
    using System.Windows;
    using System.Windows.Automation;
    using System.Windows.Automation.Peers;
    using System.Windows.Automation.Provider;
    using System.Windows.Documents;
    using System.Windows.Input;
    using System.Windows.Media;
    using ThreadPilot.Helpers;
    using ThreadPilot.Models;

    public enum CoreStripMode
    {
        Read,
        Edit,
        Counts,
    }

    /// <summary>
    /// One cell for every logical processor, the threads of a physical core side by side: tall cells are
    /// P-cores (or plain cores), short ones E-cores. The same width gives the same columns in every mode, so a
    /// header in Counts mode lines up with the rows under it. Lists given to <see cref="Cores"/>,
    /// <see cref="SavedCores"/> and <see cref="Counts"/> are redrawn when replaced, not when changed in place.
    /// </summary>
    public sealed class CoreStrip : FrameworkElement
    {
        public static readonly DependencyProperty MapProperty = Register<CoreMap?>(
            nameof(Map), null, FrameworkPropertyMetadataOptions.AffectsMeasure, strip => strip.cursor = null);

        public static readonly DependencyProperty CoresProperty = Register<IReadOnlyCollection<int>?>(nameof(Cores), null);

        public static readonly DependencyProperty SavedCoresProperty = Register<IReadOnlyCollection<int>?>(nameof(SavedCores), null);

        public static readonly DependencyProperty IsLiveProperty = Register(nameof(IsLive), false);

        public static readonly DependencyProperty ModeProperty = Register(
            nameof(Mode), CoreStripMode.Read, FrameworkPropertyMetadataOptions.AffectsMeasure, strip => strip.ApplyMode());

        public static readonly DependencyProperty CountsProperty = Register<IReadOnlyList<int>?>(nameof(Counts), null);

        public static readonly DependencyProperty IsDimmedProperty = Register(nameof(IsDimmed), false);

        public static readonly DependencyProperty HighlightedCoreProperty = Register<int?>(
            nameof(HighlightedCore), null, FrameworkPropertyMetadataOptions.BindsTwoWayByDefault);

        public static readonly DependencyProperty CompactSizeProperty = Register(
            nameof(CompactSize), false, FrameworkPropertyMetadataOptions.AffectsMeasure);

        public static readonly DependencyProperty SplitRowsProperty = Register(
            nameof(SplitRows), false, FrameworkPropertyMetadataOptions.AffectsMeasure);

        private static readonly DependencyProperty FillProperty = Register<Brush?>("Fill", null);
        private static readonly DependencyProperty OnFillProperty = Register<Brush?>("OnFill", null);
        private static readonly DependencyProperty CellBorderProperty = Register<Brush?>("CellBorder", null);
        private static readonly DependencyProperty AccentProperty = Register<Brush?>("Accent", null);
        private static readonly DependencyProperty OnAccentProperty = Register<Brush?>("OnAccent", null);
        private static readonly DependencyProperty TextProperty = Register<Brush?>("Text", null);
        private static readonly DependencyProperty MutedTextProperty = Register<Brush?>("MutedText", null);
        private static readonly DependencyProperty SeparatorProperty = Register<Brush?>("Separator", null);

        private const double DefaultWidth = 408;
        private const double CompactWidth = 168;
        private const double CountsHeight = 24;
        private const double SavedLineSpace = 6;
        private const double RowSpacing = 4;

        private int? cursor;
        private Drag? drag;

        public CoreStrip()
        {
            // Core 0 is on the left in every language.
            this.FlowDirection = FlowDirection.LeftToRight;
            this.UseLayoutRounding = true;
            this.SetResourceReference(FillProperty, "CoreIdleFillBrush");
            this.SetResourceReference(OnFillProperty, "CoreOnFillBrush");
            this.SetResourceReference(CellBorderProperty, "CoreCellBorderBrush");
            this.SetResourceReference(AccentProperty, "AccentBrush");
            this.SetResourceReference(OnAccentProperty, "CoreOnAccentBrush");
            this.SetResourceReference(TextProperty, "TextPrimaryBrush");
            this.SetResourceReference(MutedTextProperty, "TextSecondaryBrush");
            this.SetResourceReference(SeparatorProperty, "BorderSubtleBrush");
        }

        /// <summary>The user changed the chosen cores: raised when a drag ends or a key changes them.</summary>
        public event EventHandler<IReadOnlyList<int>>? CoresEdited;

        public CoreMap? Map
        {
            get => (CoreMap?)this.GetValue(MapProperty);
            set => this.SetValue(MapProperty, value);
        }

        /// <summary>The chosen logical processors; null means the program's cores are not touched.</summary>
        public IReadOnlyCollection<int>? Cores
        {
            get => (IReadOnlyCollection<int>?)this.GetValue(CoresProperty);
            set => this.SetValue(CoresProperty, value);
        }

        /// <summary>Edit mode: what is saved, kept as a thin line under a draft that differs. Null draws no line.</summary>
        public IReadOnlyCollection<int>? SavedCores
        {
            get => (IReadOnlyCollection<int>?)this.GetValue(SavedCoresProperty);
            set => this.SetValue(SavedCoresProperty, value);
        }

        /// <summary>The saved choice is in force right now (accent color).</summary>
        public bool IsLive
        {
            get => (bool)this.GetValue(IsLiveProperty);
            set => this.SetValue(IsLiveProperty, value);
        }

        public CoreStripMode Mode
        {
            get => (CoreStripMode)this.GetValue(ModeProperty);
            set => this.SetValue(ModeProperty, value);
        }

        /// <summary>Counts mode: how many programs use each core, indexed by core. Up to four bars are drawn.</summary>
        public IReadOnlyList<int>? Counts
        {
            get => (IReadOnlyList<int>?)this.GetValue(CountsProperty);
            set => this.SetValue(CountsProperty, value);
        }

        public bool IsDimmed
        {
            get => (bool)this.GetValue(IsDimmedProperty);
            set => this.SetValue(IsDimmedProperty, value);
        }

        /// <summary>The core under the mouse or the keyboard, shared with the page's column highlight.</summary>
        public int? HighlightedCore
        {
            get => (int?)this.GetValue(HighlightedCoreProperty);
            set => this.SetValue(HighlightedCoreProperty, value);
        }

        public bool CompactSize
        {
            get => (bool)this.GetValue(CompactSizeProperty);
            set => this.SetValue(CompactSizeProperty, value);
        }

        /// <summary>One group on each row, for processors with more than 32 logical processors.</summary>
        public bool SplitRows
        {
            get => (bool)this.GetValue(SplitRowsProperty);
            set => this.SetValue(SplitRowsProperty, value);
        }

        private bool IsSplit => this.SplitRows && this.Mode != CoreStripMode.Counts;

        private bool IsDense => this.Map is { LogicalCount: > 32 } && !this.IsSplit;

        /// <summary>The cells in the order they appear on screen.</summary>
        private int[] VisualOrder => this.Map?.Groups.SelectMany(group => group.Indexes).ToArray() ?? [];

        private int Cursor
        {
            get
            {
                var order = this.VisualOrder;
                if (this.cursor is int current && order.Contains(current))
                {
                    return current;
                }

                var chosen = this.Cores;
                var first = chosen == null ? [] : order.Where(chosen.Contains).Take(1).ToArray();
                return first.Length > 0 ? first[0] : order.FirstOrDefault();
            }
        }

        public Rect? CellBounds(int core)
        {
            var cell = this.Cells(this.RenderSize.Width).FirstOrDefault(c => c.Core == core);
            return cell.Bounds.Height > 0 ? cell.Bounds : null;
        }

        internal bool HandleKey(Key key, bool extend)
        {
            if (this.Mode == CoreStripMode.Read || this.Map == null)
            {
                return false;
            }

            var editing = this.Mode == CoreStripMode.Edit;
            var from = editing ? this.Cursor : this.HighlightedCore ?? this.Cursor;
            if (key is Key.Left or Key.Right)
            {
                var order = this.VisualOrder;
                var position = Math.Clamp(Array.IndexOf(order, from) + (key == Key.Right ? 1 : -1), 0, order.Length - 1);
                var next = order[position];
                this.MoveCursor(next);
                if (extend && editing && next != from)
                {
                    this.Commit(With(this.Cores, [from, next], this.Cores?.Contains(from) == true));
                }

                this.Announce();
                return true;
            }

            if (editing && key is Key.Space or Key.Enter)
            {
                this.MoveCursor(from);
                this.Commit(With(this.Cores, [from], this.Cores?.Contains(from) != true));
                this.Announce();
                return true;
            }

            return false;
        }

        /// <summary>Starts a drag that paints the opposite of the first cell's state.</summary>
        internal bool Press(Point at)
        {
            if (this.Mode != CoreStripMode.Edit || this.CoreAt(at) is not int core)
            {
                return false;
            }

            this.drag = new Drag(core, this.Cores?.Contains(core) != true, this.Cores);
            this.MoveCursor(core);
            this.Paint(core);
            return true;
        }

        internal void DragTo(Point at)
        {
            if (this.drag != null && this.CoreAt(at) is int core && core != this.cursor)
            {
                this.MoveCursor(core);
                this.Paint(core);
            }
        }

        internal void Release()
        {
            if (this.drag is not { } done)
            {
                return;
            }

            this.drag = null;
            // The page may have taken the cores away in the meantime (its row closed): nothing to report then.
            // A refresh may have written the old ones again: what was painted counts.
            if (this.Cores != null && !Same(done.Before, done.Painted))
            {
                this.SetCurrentValue(CoresProperty, done.Painted);
                this.CoresEdited?.Invoke(this, done.Painted!.ToArray());
            }
        }

        protected override Size MeasureOverride(Size availableSize)
        {
            if (this.Map == null)
            {
                return default;
            }

            var width = this.CompactSize ? Math.Min(CompactWidth, availableSize.Width)
                : double.IsInfinity(availableSize.Width) ? DefaultWidth
                : availableSize.Width;
            var rows = this.Rows();
            var height = rows.Sum(this.RowHeight) + ((rows.Count - 1) * RowSpacing);
            if (this.Mode == CoreStripMode.Edit)
            {
                height += rows.Count * SavedLineSpace;
            }

            return new Size(width, height);
        }

        protected override void OnRender(DrawingContext drawingContext)
        {
            // The whole area takes the mouse, not only the painted pixels.
            drawingContext.DrawRectangle(Brushes.Transparent, null, new Rect(this.RenderSize));
            if (this.Map == null)
            {
                return;
            }

            if (this.Mode == CoreStripMode.Read && this.Cores == null)
            {
                this.DrawNotTouched(drawingContext);
                return;
            }

            var cells = this.Cells(this.RenderSize.Width).ToList();
            if (this.Mode == CoreStripMode.Counts)
            {
                this.DrawCounts(drawingContext, cells);
                return;
            }

            var editing = this.Mode == CoreStripMode.Edit;
            var chosen = this.Cores?.ToHashSet() ?? [];
            var saved = editing ? this.SavedCores?.ToHashSet() : null;
            var live = this.IsLive && (saved == null || saved.SetEquals(chosen));
            var onBrush = this.IsDimmed ? this.Brush(CellBorderProperty) : this.Brush(live ? AccentProperty : FillProperty);
            var radius = this.IsDense || this.CompactSize ? 0 : 2;
            var numberSize = editing ? this.NumberSize(cells) : 0;
            var previousOn = false;
            foreach (var cell in cells)
            {
                var on = chosen.Contains(cell.Core);
                if (this.IsDense)
                {
                    this.DrawDenseCell(drawingContext, cell, on, onBrush, !cell.First && previousOn);
                }
                else if (on)
                {
                    drawingContext.DrawGeometry(onBrush, null, Shape(cell.Bounds, cell, radius));
                }
                else
                {
                    var inside = Deflate(cell.Bounds, 0.5);
                    drawingContext.DrawGeometry(null, new Pen(this.Brush(CellBorderProperty), 1), Shape(inside, cell, radius));
                }

                if (numberSize > 0)
                {
                    this.DrawNumber(drawingContext, cell, numberSize, this.Brush(!on ? MutedTextProperty : live ? OnAccentProperty : OnFillProperty));
                }

                previousOn = on;
            }

            if (!editing)
            {
                return;
            }

            if (saved != null && !live)
            {
                var savedBrush = this.IsLive ? this.Brush(AccentProperty)
                    : this.Brush(this.IsDimmed ? CellBorderProperty : FillProperty);
                foreach (var cell in cells.Where(c => saved.Contains(c.Core)))
                {
                    var line = new Rect(cell.Bounds.X, cell.Bounds.Bottom + 3, cell.Bounds.Width, 3);
                    drawingContext.DrawRectangle(savedBrush, null, line);
                }
            }

            this.DrawPointers(drawingContext, cells, chosen);
        }

        protected override void OnKeyDown(KeyEventArgs e)
        {
            base.OnKeyDown(e);
            e.Handled |= this.HandleKey(e.Key, (Keyboard.Modifiers & ModifierKeys.Shift) != 0);
        }

        protected override void OnMouseLeftButtonDown(MouseButtonEventArgs e)
        {
            base.OnMouseLeftButtonDown(e);
            if (this.Press(e.GetPosition(this)))
            {
                this.Focus();
                this.CaptureMouse();
                e.Handled = true;
            }
        }

        protected override void OnMouseMove(MouseEventArgs e)
        {
            base.OnMouseMove(e);
            var at = e.GetPosition(this);
            if (this.drag != null)
            {
                this.DragTo(at);
            }
            else if (this.CoreAt(at) is int core)
            {
                this.SetCurrentValue(HighlightedCoreProperty, core);
            }
        }

        protected override void OnMouseLeftButtonUp(MouseButtonEventArgs e)
        {
            base.OnMouseLeftButtonUp(e);
            if (this.drag != null)
            {
                this.Release();
                this.ReleaseMouseCapture();
                e.Handled = true;
            }
        }

        protected override void OnLostMouseCapture(MouseEventArgs e)
        {
            base.OnLostMouseCapture(e);
            this.Release();
        }

        protected override void OnMouseLeave(MouseEventArgs e)
        {
            base.OnMouseLeave(e);
            this.SetCurrentValue(HighlightedCoreProperty, this.IsKeyboardFocused ? this.Cursor : (int?)null);
        }

        protected override void OnGotKeyboardFocus(KeyboardFocusChangedEventArgs e)
        {
            base.OnGotKeyboardFocus(e);
            if (this.Map != null)
            {
                this.SetCurrentValue(HighlightedCoreProperty, this.Cursor);
            }

            this.InvalidateVisual();
        }

        protected override void OnLostKeyboardFocus(KeyboardFocusChangedEventArgs e)
        {
            base.OnLostKeyboardFocus(e);
            this.SetCurrentValue(HighlightedCoreProperty, null);
            this.InvalidateVisual();
        }

        protected override AutomationPeer OnCreateAutomationPeer() => new Peer(this);

        private static DependencyProperty Register<T>(
            string name,
            T defaultValue,
            FrameworkPropertyMetadataOptions options = FrameworkPropertyMetadataOptions.None,
            Action<CoreStrip>? changed = null) =>
            DependencyProperty.Register(
                name,
                typeof(T),
                typeof(CoreStrip),
                new FrameworkPropertyMetadata(
                    defaultValue,
                    options | FrameworkPropertyMetadataOptions.AffectsRender,
                    (d, _) =>
                    {
                        var strip = (CoreStrip)d;
                        changed?.Invoke(strip);
                        strip.Announce();
                    }));

        private static bool Same(IReadOnlyCollection<int>? a, IReadOnlyCollection<int>? b) =>
            (a ?? []).ToHashSet().SetEquals(b ?? []);

        private static Rect Deflate(Rect rect, double by) => new(
            rect.X + by,
            rect.Y + by,
            Math.Max(0, rect.Width - (2 * by)),
            Math.Max(0, rect.Height - (2 * by)));

        /// <summary>A cell, rounded only at the two ends of its physical core.</summary>
        private static Geometry Shape(Rect r, Cell cell, double radius)
        {
            var left = cell.First ? Math.Min(radius, r.Width / 2) : 0;
            var right = cell.Last ? Math.Min(radius, r.Width / 2) : 0;
            if (left == 0 && right == 0)
            {
                return new RectangleGeometry(r);
            }

            var geometry = new StreamGeometry();
            using (var path = geometry.Open())
            {
                path.BeginFigure(new Point(r.Left + left, r.Top), isFilled: true, isClosed: true);
                path.LineTo(new Point(r.Right - right, r.Top), true, false);
                path.ArcTo(new Point(r.Right, r.Top + right), new Size(right, right), 0, false, SweepDirection.Clockwise, true, false);
                path.LineTo(new Point(r.Right, r.Bottom - right), true, false);
                path.ArcTo(new Point(r.Right - right, r.Bottom), new Size(right, right), 0, false, SweepDirection.Clockwise, true, false);
                path.LineTo(new Point(r.Left + left, r.Bottom), true, false);
                path.ArcTo(new Point(r.Left, r.Bottom - left), new Size(left, left), 0, false, SweepDirection.Clockwise, true, false);
                path.LineTo(new Point(r.Left, r.Top + left), true, false);
                path.ArcTo(new Point(r.Left + left, r.Top), new Size(left, left), 0, false, SweepDirection.Clockwise, true, false);
            }

            return geometry;
        }

        private void ApplyMode()
        {
            var interactive = this.Mode != CoreStripMode.Read;
            this.Focusable = interactive;
            KeyboardNavigation.SetIsTabStop(this, interactive);

            // In Edit mode the cell under the keyboard is the focus mark.
            if (this.Mode == CoreStripMode.Edit)
            {
                this.FocusVisualStyle = null;
            }
            else
            {
                this.ClearValue(FocusVisualStyleProperty);
            }
        }

        private Brush? Brush(DependencyProperty property) => (Brush?)this.GetValue(property);

        private List<IReadOnlyList<CoreMapGroup>> Rows() => this.IsSplit
            ? this.Map!.Groups.Select(group => (IReadOnlyList<CoreMapGroup>)[group]).ToList()
            : [this.Map!.Groups];

        private double CellHeight(CoreTier tier)
        {
            var low = tier == CoreTier.Efficiency;
            return this.Mode switch
            {
                CoreStripMode.Counts => CountsHeight,
                CoreStripMode.Edit => low ? 32 : 36,
                _ when this.CompactSize => low ? 9 : 14,
                _ => low ? 13 : 20,
            };
        }

        private double RowHeight(IReadOnlyList<CoreMapGroup> row) => row.Max(group => this.CellHeight(group.Tier));

        /// <summary>
        /// Where every logical processor is drawn. The columns depend only on the width, the map and the size, never
        /// on the mode, and every edge is rounded to a device pixel the same way.
        /// </summary>
        private IEnumerable<Cell> Cells(double width)
        {
            if (this.Map == null || width <= 0)
            {
                yield break;
            }

            var scale = VisualTreeHelper.GetDpi(this).DpiScaleX;
            double Snap(double value) => Math.Round(value * scale) / scale;

            var dense = this.IsDense;
            var groupGap = this.CompactSize ? 6 : 10;
            var coreGap = dense || (this.CompactSize && width < 120) ? 1 : this.CompactSize ? 2 : 3;
            var threadGap = dense ? 0 : 1;
            var top = 0.0;
            foreach (var row in this.Rows())
            {
                var height = this.RowHeight(row);
                var available = width - (groupGap * (row.Count - 1));
                var total = row.Sum(group => group.Indexes.Count);
                var x = 0.0;
                foreach (var group in row)
                {
                    var groupWidth = available * group.Indexes.Count / total;
                    var coreWidth = (groupWidth - (coreGap * (group.PhysicalCores.Count - 1))) / group.PhysicalCores.Count;
                    var cellHeight = this.CellHeight(group.Tier);
                    for (var i = 0; i < group.PhysicalCores.Count; i++)
                    {
                        var threads = group.PhysicalCores[i];
                        var cellWidth = (coreWidth - (threadGap * (threads.Count - 1))) / threads.Count;
                        for (var t = 0; t < threads.Count; t++)
                        {
                            var left = x + (i * (coreWidth + coreGap)) + (t * (cellWidth + threadGap));
                            var bounds = new Rect(
                                Snap(left),
                                top + height - cellHeight,
                                Math.Max(0, Snap(left + cellWidth) - Snap(left)),
                                cellHeight);
                            yield return new Cell(threads[t], bounds, t == 0, t == threads.Count - 1);
                        }
                    }

                    x += groupWidth + groupGap;
                }

                top += height + RowSpacing + (this.Mode == CoreStripMode.Edit ? SavedLineSpace : 0);
            }
        }

        private int? CoreAt(Point at)
        {
            foreach (var cell in this.Cells(this.RenderSize.Width))
            {
                // The shorter E-cores answer over the whole height of their row.
                var tall = this.Mode == CoreStripMode.Edit ? 36 : cell.Bounds.Height;
                if (at.X >= cell.Bounds.Left && at.X < cell.Bounds.Right
                    && at.Y <= cell.Bounds.Bottom && at.Y >= cell.Bounds.Bottom - tall)
                {
                    return cell.Core;
                }
            }

            return null;
        }

        private void DrawDenseCell(DrawingContext dc, Cell cell, bool on, Brush? onBrush, bool afterChosen)
        {
            // Threads of a core touch: one shared line between free cells, one clear pixel after a chosen one.
            var r = cell.Bounds;
            var inset = afterChosen ? Math.Min(1, r.Width) : 0;
            if (on)
            {
                dc.DrawRectangle(onBrush, null, new Rect(r.X + inset, r.Y, r.Width - inset, r.Height));
                return;
            }

            var border = this.Brush(CellBorderProperty);
            dc.DrawRectangle(border, null, new Rect(r.X, r.Y, r.Width, 1));
            dc.DrawRectangle(border, null, new Rect(r.X, r.Bottom - 1, r.Width, 1));
            if (!afterChosen)
            {
                dc.DrawRectangle(border, null, new Rect(r.X, r.Y, Math.Min(1, r.Width), r.Height));
            }

            if (cell.Last)
            {
                var width = Math.Min(1, r.Width);
                dc.DrawRectangle(border, null, new Rect(r.Right - width, r.Y, width, r.Height));
            }
        }

        private void DrawCounts(DrawingContext dc, IEnumerable<Cell> cells)
        {
            var counts = this.Counts;
            var bar = this.Brush(FillProperty);
            var baseline = this.Brush(SeparatorProperty);
            foreach (var cell in cells)
            {
                var r = cell.Bounds;
                dc.DrawRectangle(baseline, null, new Rect(r.X, r.Bottom - 1, r.Width, 1));
                var count = counts != null && cell.Core < counts.Count ? Math.Min(counts[cell.Core], 4) : 0;
                for (var i = 0; i < count; i++)
                {
                    dc.DrawRectangle(bar, null, new Rect(r.X, r.Bottom - 7 - (i * 6), r.Width, 5));
                }
            }
        }

        private FormattedText Format(string text, double size, Brush? brush, FlowDirection direction) => new(
            text,
            CultureInfo.CurrentUICulture,
            direction,
            new Typeface(TextElement.GetFontFamily(this), FontStyles.Normal, FontWeights.Normal, FontStretches.Normal),
            size,
            brush ?? Brushes.Transparent,
            VisualTreeHelper.GetDpi(this).PixelsPerDip);

        /// <summary>
        /// The font size of the core numbers, or 0 for none. Rounding makes cells differ by a pixel, so the
        /// narrowest one decides: either every cell has its number or no cell does.
        /// </summary>
        private double NumberSize(IReadOnlyCollection<Cell> cells)
        {
            var narrowest = cells.Min(cell => cell.Bounds.Width);
            var size = narrowest >= 24 ? 12 : 10;
            var widest = cells.Max(cell => cell.Core).ToString(CultureInfo.CurrentCulture);
            return this.Format(widest, size, null, FlowDirection.LeftToRight).Width <= narrowest - 1 ? size : 0;
        }

        private void DrawNumber(DrawingContext dc, Cell cell, double size, Brush? brush)
        {
            var r = cell.Bounds;
            var text = this.Format(cell.Core.ToString(CultureInfo.CurrentCulture), size, brush, FlowDirection.LeftToRight);
            dc.DrawText(text, new Point(r.X + ((r.Width - text.Width) / 2), r.Y + ((r.Height - text.Height) / 2)));
        }

        private void DrawNotTouched(DrawingContext dc)
        {
            var page = (VisualTreeHelper.GetParent(this) as FrameworkElement)?.FlowDirection ?? FlowDirection.LeftToRight;
            var text = this.Format(
                UiText.Text("CoreMap_NotTouched", "Not touched"), 12, this.Brush(MutedTextProperty), page);

            // The strip itself is not mirrored, so a right-to-left page needs the text against the right edge.
            var x = page == FlowDirection.RightToLeft ? this.RenderSize.Width : 0;
            dc.DrawText(text, new Point(x, (this.RenderSize.Height - text.Height) / 2));
        }

        /// <summary>Edit mode: a thin frame on the highlighted core and a thick one on the keyboard's.</summary>
        private void DrawPointers(DrawingContext dc, IReadOnlyList<Cell> cells, HashSet<int> chosen)
        {
            var ink = this.Brush(TextProperty);
            foreach (var cell in cells)
            {
                if (cell.Core == this.HighlightedCore)
                {
                    dc.DrawRectangle(null, new Pen(ink, 1), Deflate(cell.Bounds, 0.5));
                }

                if (this.IsKeyboardFocused && cell.Core == this.Cursor)
                {
                    // Outside a filled cell, so a gap keeps the frame visible against the fill.
                    var frame = chosen.Contains(cell.Core) ? Rect.Inflate(cell.Bounds, 2, 2) : Deflate(cell.Bounds, 1);
                    dc.DrawRectangle(null, new Pen(ink, 2), frame);
                }
            }
        }

        private void MoveCursor(int core)
        {
            this.cursor = core;
            this.SetCurrentValue(HighlightedCoreProperty, core);
            this.InvalidateVisual();
        }

        private static IReadOnlyCollection<int> With(IReadOnlyCollection<int>? start, IEnumerable<int> cores, bool on)
        {
            var result = new SortedSet<int>(start ?? []);
            if (on)
            {
                result.UnionWith(cores);
            }
            else
            {
                result.ExceptWith(cores);
            }

            return result.ToArray();
        }

        private void Paint(int to)
        {
            var order = this.VisualOrder;
            var a = Array.IndexOf(order, this.drag!.From);
            var b = Array.IndexOf(order, to);
            var range = order.Skip(Math.Min(a, b)).Take(Math.Abs(a - b) + 1);
            this.drag.Painted = With(this.drag.Before, range, this.drag.On);
            this.SetCurrentValue(CoresProperty, this.drag.Painted);
        }

        private void Commit(IReadOnlyCollection<int> cores)
        {
            if (Same(this.Cores, cores))
            {
                return;
            }

            this.SetCurrentValue(CoresProperty, cores);
            this.CoresEdited?.Invoke(this, cores.ToArray());
        }

        private void Announce() => (UIElementAutomationPeer.FromElement(this) as Peer)?.Announce();

        private string SpokenValue()
        {
            if (this.Map == null)
            {
                return string.Empty;
            }

            if (this.Mode == CoreStripMode.Counts)
            {
                var core = this.HighlightedCore ?? this.Cursor;
                var count = this.Counts != null && core >= 0 && core < this.Counts.Count ? this.Counts[core] : 0;
                return UiText.Text("CoreStrip_Count", "Core {0}, open programs: {1}", core, count);
            }

            var choice = this.Map.Describe(this.Cores);
            if (this.Mode == CoreStripMode.Read)
            {
                return choice;
            }

            var current = this.Cursor;
            var state = this.Cores?.Contains(current) == true
                ? UiText.Text("CoreStrip_Chosen", "Core {0} chosen", current)
                : UiText.Text("CoreStrip_NotChosen", "Core {0} not chosen", current);
            return UiText.Text("CoreStrip_Value", "{0}. {1}", choice, state);
        }

        private readonly record struct Cell(int Core, Rect Bounds, bool First, bool Last);

        private sealed record Drag(int From, bool On, IReadOnlyCollection<int>? Before)
        {
            public IReadOnlyCollection<int>? Painted { get; set; }
        }

        private sealed class Peer : FrameworkElementAutomationPeer, IValueProvider
        {
            private string lastValue;

            public Peer(CoreStrip owner)
                : base(owner)
            {
                this.lastValue = owner.SpokenValue();
            }

            public bool IsReadOnly => true;

            public string Value => this.Strip.SpokenValue();

            private CoreStrip Strip => (CoreStrip)this.Owner;

            public void SetValue(string value) => throw new InvalidOperationException();

            public void Announce()
            {
                var value = this.Value;
                if (value != this.lastValue)
                {
                    this.RaisePropertyChangedEvent(ValuePatternIdentifiers.ValueProperty, this.lastValue, value);
                    this.lastValue = value;
                }
            }

            public override object? GetPattern(PatternInterface patternInterface) =>
                patternInterface == PatternInterface.Value ? this : base.GetPattern(patternInterface);

            protected override string GetClassNameCore() => nameof(CoreStrip);

            protected override AutomationControlType GetAutomationControlTypeCore() =>
                this.Strip.Mode == CoreStripMode.Read ? AutomationControlType.Image : AutomationControlType.Group;

            protected override string GetNameCore()
            {
                var name = base.GetNameCore();
                if (!string.IsNullOrEmpty(name))
                {
                    return name;
                }

                return this.Strip.Mode == CoreStripMode.Counts
                    ? UiText.Text("CoreStrip_CountsName", "Open programs per core")
                    : UiText.Text("ProcessPowerPlanAssociationView_SavedRuleCores", "Cores");
            }

            protected override string GetHelpTextCore()
            {
                var help = base.GetHelpTextCore();
                if (!string.IsNullOrEmpty(help))
                {
                    return help;
                }

                return this.Strip.Mode switch
                {
                    CoreStripMode.Edit => UiText.Text(
                        "CoreStrip_EditHelp", "Arrow keys move, Space changes, Shift with an arrow extends."),
                    CoreStripMode.Counts => UiText.Text("CoreStrip_CountsHelp", "Arrow keys read one core at a time."),
                    _ => string.Empty,
                };
            }
        }
    }
}
