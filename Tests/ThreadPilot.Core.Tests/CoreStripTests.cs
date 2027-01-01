namespace ThreadPilot.Core.Tests
{
    using System.Windows;
    using System.Windows.Automation;
    using System.Windows.Automation.Peers;
    using System.Windows.Automation.Provider;
    using System.Windows.Controls;
    using System.Windows.Input;
    using System.Windows.Media;
    using System.Windows.Media.Imaging;
    using ThreadPilot.Models;
    using ThreadPilot.Views;

    public sealed class CoreStripTests
    {
        private static readonly Color Fill = Color.FromRgb(10, 200, 10);
        private static readonly Color Border = Color.FromRgb(200, 10, 10);
        private static readonly Color Accent = Color.FromRgb(10, 10, 200);

        private static CoreMap Map(int threads) => CoreMap.From(threads == 24
            ? TopologyFixtures.IntelHybrid(8, 8)
            : TopologyFixtures.Amd(threads > 32 ? [threads / 4, threads / 4] : [threads / 2], null));

        private static CoreStrip Strip(CoreStripMode mode, int threads = 24, double width = 400, int[]? cores = null, double scale = 1)
        {
            var strip = new CoreStrip { Mode = mode, Map = Map(threads), Cores = cores };
            VisualTreeHelper.SetRootDpi(strip, new DpiScale(scale, scale));
            strip.Resources["CoreFillBrush"] = new SolidColorBrush(Fill);
            strip.Resources["CoreIdleFillBrush"] = new SolidColorBrush(Fill);
            strip.Resources["CoreCellBorderBrush"] = new SolidColorBrush(Border);
            strip.Resources["AccentBrush"] = new SolidColorBrush(Accent);
            Layout(strip, width);
            return strip;
        }

        private static void Layout(FrameworkElement element, double width)
        {
            element.Measure(new Size(width, double.PositiveInfinity));
            element.Arrange(new Rect(0, 0, width, element.DesiredSize.Height));
            element.UpdateLayout();
        }

        private static Point Center(CoreStrip strip, int core)
        {
            var cell = strip.CellBounds(core)!.Value;
            return new Point(cell.X + (cell.Width / 2), cell.Y + (cell.Height / 2));
        }

        private static Color Pixel(FrameworkElement element, Point at)
        {
            var bitmap = new RenderTargetBitmap((int)element.RenderSize.Width, (int)element.RenderSize.Height, 96, 96, PixelFormats.Pbgra32);
            bitmap.Render(element);
            var bgra = new byte[4];
            bitmap.CopyPixels(new Int32Rect((int)at.X, (int)at.Y, 1, 1), bgra, 4, 0);
            return Color.FromArgb(bgra[3], bgra[2], bgra[1], bgra[0]);
        }

        private static List<int[]> Edits(CoreStrip strip)
        {
            var edits = new List<int[]>();
            strip.CoresEdited += (_, cores) => edits.Add(cores.ToArray());
            return edits;
        }

        private static void Sta(Action test)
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

        [Fact]
        public void OnlyEditAndCounts_AreATabStop() => Sta(() =>
        {
            var strip = new CoreStrip();
            Assert.False(strip.Focusable);
            strip.Mode = CoreStripMode.Edit;
            Assert.True(strip.Focusable);
            strip.Mode = CoreStripMode.Counts;
            Assert.True(strip.Focusable);
            strip.Mode = CoreStripMode.Read;
            Assert.False(strip.Focusable);
        });

        [Fact]
        public void StaysLeftToRight_InsideARightToLeftPage() => Sta(() =>
        {
            var strip = new CoreStrip();
            _ = new Grid { FlowDirection = FlowDirection.RightToLeft, Children = { strip } };

            Assert.Equal(FlowDirection.LeftToRight, strip.FlowDirection);
        });

        [Theory]
        [InlineData(CoreStripMode.Read, 20)]
        [InlineData(CoreStripMode.Counts, 24)]
        [InlineData(CoreStripMode.Edit, 42)]
        public void Height_FollowsTheMode(CoreStripMode mode, double height) => Sta(() =>
        {
            Assert.Equal(height, Strip(mode).DesiredSize.Height);
        });

        [Fact]
        public void CompactCells_AreSmaller() => Sta(() =>
        {
            var strip = new CoreStrip { Map = Map(24), CompactSize = true };
            strip.Measure(new Size(double.PositiveInfinity, double.PositiveInfinity));

            Assert.Equal(new Size(168, 14), strip.DesiredSize);
        });

        [Theory]
        [InlineData(4, 400)]
        [InlineData(4, 232)]
        [InlineData(8, 400)]
        [InlineData(8, 232)]
        [InlineData(24, 400)]
        [InlineData(24, 232)]
        [InlineData(64, 400)]
        [InlineData(64, 232)]
        [InlineData(128, 400)]
        [InlineData(128, 232)]
        public void TheSameWidth_GivesTheSameColumnsInEveryMode(int threads, double width) => Sta(() =>
        {
            foreach (var scale in new[] { 1, 1.5 })
            {
                AssertSameColumns(threads, width, scale);
            }
        });

        private static void AssertSameColumns(int threads, double width, double scale)
        {
            var read = Strip(CoreStripMode.Read, threads, width, scale: scale);
            var counts = Strip(CoreStripMode.Counts, threads, width, scale: scale);
            var edit = Strip(CoreStripMode.Edit, threads, width, scale: scale);
            var previousRight = 0.0;
            for (var core = 0; core < threads; core++)
            {
                var column = read.CellBounds(core)!.Value;
                Assert.Equal((column.Left, column.Right), (counts.CellBounds(core)!.Value.Left, counts.CellBounds(core)!.Value.Right));
                Assert.Equal((column.Left, column.Right), (edit.CellBounds(core)!.Value.Left, edit.CellBounds(core)!.Value.Right));
                var inside = column.Left >= previousRight - 0.001 && column.Right <= width + 0.001;
                Assert.True(column.Width > 0.5 && inside, $"core {core}: {column}");
                previousRight = column.Right;
            }
        }

        [Fact]
        public void SplitRows_PutsEachGroupOnItsOwnRow() => Sta(() =>
        {
            var strip = Strip(CoreStripMode.Edit, 64);
            strip.SplitRows = true;
            Layout(strip, 400);

            Assert.Equal(88, strip.DesiredSize.Height);
            var first = strip.CellBounds(0)!.Value;
            var second = strip.CellBounds(32)!.Value;
            Assert.Equal(first.Left, second.Left);
            Assert.Equal(46, second.Top);
            Assert.Equal(400, strip.CellBounds(63)!.Value.Right);
        });

        [Fact]
        public void CellBounds_IsNullForAnUnknownCore() => Sta(() =>
        {
            Assert.Null(Strip(CoreStripMode.Read).CellBounds(24));
            Assert.Null(new CoreStrip().CellBounds(0));
        });

        [Fact]
        public void Arrows_MoveTheHighlight_AndSpaceAndEnterToggle() => Sta(() =>
        {
            var strip = Strip(CoreStripMode.Edit);
            var edits = Edits(strip);

            Assert.True(strip.HandleKey(Key.Right, extend: false));
            Assert.Equal(1, strip.HighlightedCore);
            Assert.Empty(edits);
            Assert.True(strip.HandleKey(Key.Space, extend: false));
            Assert.Equal([1], edits[^1]);
            Assert.Equal([1], strip.Cores!);
            strip.HandleKey(Key.Left, extend: false);
            strip.HandleKey(Key.Left, extend: false);
            strip.HandleKey(Key.Enter, extend: false);
            Assert.Equal([0, 1], edits[^1]);
            strip.HandleKey(Key.Enter, extend: false);
            Assert.Equal([1], edits[^1]);
            Assert.False(strip.HandleKey(Key.Down, extend: false));
        });

        [Fact]
        public void ShiftArrow_ExtendsTheStateOfTheCurrentCore() => Sta(() =>
        {
            var strip = Strip(CoreStripMode.Edit, cores: [0]);

            strip.HandleKey(Key.Right, extend: true);
            strip.HandleKey(Key.Right, extend: true);

            Assert.Equal([0, 1, 2], strip.Cores!);
        });

        [Fact]
        public void Arrows_FollowTheCellsOnScreen_NotTheIndexes() => Sta(() =>
        {
            var processors = Enumerable.Range(0, 4).Select(i => new ProcessorRef(0, (byte)i, i)).ToList();
            var classes = processors.ToDictionary(p => p, p => (byte)(p.GlobalIndex is 0 or 3 ? 1 : 0));
            var strip = new CoreStrip
            {
                Mode = CoreStripMode.Edit,
                Map = CoreMap.From(CpuTopologySnapshot.Create(processors, efficiencyClasses: classes)),
            };

            strip.HandleKey(Key.Right, extend: false);

            Assert.Equal(3, strip.HighlightedCore);
        });

        [Fact]
        public void Counts_MovesTheHighlightButChangesNothing() => Sta(() =>
        {
            var strip = Strip(CoreStripMode.Counts);
            strip.HighlightedCore = 5;

            Assert.True(strip.HandleKey(Key.Right, extend: false));
            Assert.Equal(6, strip.HighlightedCore);
            Assert.False(strip.HandleKey(Key.Space, extend: false));
            Assert.Null(strip.Cores);
        });

        [Fact]
        public void Read_IgnoresKeysAndDrag() => Sta(() =>
        {
            var strip = Strip(CoreStripMode.Read);

            Assert.False(strip.HandleKey(Key.Right, extend: false));
            Assert.False(strip.Press(Center(strip, 0)));
            Assert.Null(strip.Cores);
        });

        [Fact]
        public void Drag_PaintsTheOppositeOfTheFirstCell_AndReportsOnRelease() => Sta(() =>
        {
            var strip = Strip(CoreStripMode.Edit, cores: [3, 10]);
            var edits = Edits(strip);

            Assert.True(strip.Press(Center(strip, 1)));
            strip.DragTo(Center(strip, 6));
            strip.DragTo(Center(strip, 4));
            Assert.Empty(edits);
            Assert.Equal([1, 2, 3, 4, 10], strip.Cores!);
            strip.Release();

            Assert.Equal([1, 2, 3, 4, 10], Assert.Single(edits));

            strip.Press(Center(strip, 3));
            strip.DragTo(Center(strip, 1));
            strip.Release();
            strip.Release();

            Assert.Equal(2, edits.Count);
            Assert.Equal([4, 10], edits[1]);
        });

        // The page writes its own cores again whenever it refreshes, even with the button held down.
        [Fact]
        public void Drag_KeepsWhatWasPainted_WhenThePageRefreshesMeanwhile() => Sta(() =>
        {
            var strip = Strip(CoreStripMode.Edit, cores: [3]);
            var edits = Edits(strip);

            strip.Press(Center(strip, 1));
            strip.Cores = [3];
            strip.Release();

            Assert.Equal([1, 3], Assert.Single(edits));
            Assert.Equal([1, 3], strip.Cores!);
        });

        [Fact]
        public void Drag_EndsQuietly_WhenThePageTakesTheCoresAway() => Sta(() =>
        {
            var strip = Strip(CoreStripMode.Edit, cores: [3]);
            var edits = Edits(strip);

            strip.Press(Center(strip, 1));
            strip.Cores = null;
            strip.Release();

            Assert.Empty(edits);
        });

        [Fact]
        public void Peer_NamesTheStripAndAnnouncesItsValue() => Sta(() =>
        {
            var strip = Strip(CoreStripMode.Edit);
            var peer = UIElementAutomationPeer.CreatePeerForElement(strip);
            var value = (IValueProvider)peer.GetPattern(PatternInterface.Value);

            Assert.Equal("Cores", peer.GetName());
            Assert.Contains("Space", peer.GetHelpText(), StringComparison.Ordinal);
            Assert.True(value.IsReadOnly);
            Assert.Equal("Not touched. Core 0 not chosen", value.Value);
            strip.HandleKey(Key.Space, extend: false);
            Assert.Equal("Cores 0. Core 0 chosen", value.Value);
            strip.HandleKey(Key.Right, extend: false);
            Assert.Equal("Cores 0. Core 1 not chosen", value.Value);

            AutomationProperties.SetName(strip, "Editor, cores");
            Assert.Equal("Editor, cores", peer.GetName());
        });

        [Fact]
        public void Peer_ReadsTheChoiceInReadMode_AndTheCountInCountsMode() => Sta(() =>
        {
            var read = Strip(CoreStripMode.Read, cores: [16, 17, 18, 19, 20, 21, 22, 23]);
            var readPeer = UIElementAutomationPeer.CreatePeerForElement(read);
            Assert.Equal("E-core", ((IValueProvider)readPeer.GetPattern(PatternInterface.Value)).Value);

            var counts = Strip(CoreStripMode.Counts);
            counts.Counts = [0, 2, 4];
            var peer = UIElementAutomationPeer.CreatePeerForElement(counts);
            var value = (IValueProvider)peer.GetPattern(PatternInterface.Value);
            Assert.Equal("Open programs per core", peer.GetName());
            counts.HandleKey(Key.Right, extend: false);
            Assert.Equal("Core 1, open programs: 2", value.Value);
            counts.HandleKey(Key.Right, extend: false);
            counts.HandleKey(Key.Right, extend: false);
            Assert.Equal("Core 3, open programs: 0", value.Value);
        });

        [Fact]
        public void Colors_SayChosen_InForce_AndOff() => Sta(() =>
        {
            var strip = Strip(CoreStripMode.Read, cores: [0]);
            Assert.Equal(Fill, Pixel(strip, Center(strip, 0)));
            Assert.Equal(0, Pixel(strip, Center(strip, 2)).A);
            var empty = strip.CellBounds(2)!.Value;
            Assert.Equal(Border, Pixel(strip, new Point(empty.X + (empty.Width / 2), empty.Y)));

            strip.IsLive = true;
            strip.UpdateLayout();
            Assert.Equal(Accent, Pixel(strip, Center(strip, 0)));

            strip.IsLive = false;
            strip.IsDimmed = true;
            strip.UpdateLayout();
            Assert.Equal(Border, Pixel(strip, Center(strip, 0)));
        });

        [Fact]
        public void Numbers_AreOnEveryCellOrOnNone() => Sta(() =>
        {
            var strip = Strip(CoreStripMode.Edit, 64, 400);
            strip.SplitRows = true;
            strip.Resources["TextSecondaryBrush"] = Brushes.White;

            // Cells differ by a pixel after rounding: around the width where a number starts to fit, all must agree.
            var seen = new HashSet<int>();
            for (var width = 380; width <= 500; width += 10)
            {
                Layout(strip, width);
                var numbered = Enumerable.Range(0, 64).Count(core => HasInk(strip, strip.CellBounds(core)!.Value));
                Assert.True(numbered is 0 or 64, $"{width} px: {numbered} numbers");
                seen.Add(numbered);
            }

            Assert.Equal([0, 64], seen.Order());
        });

        private static bool HasInk(CoreStrip strip, Rect cell)
        {
            for (var x = cell.Left + 2; x < cell.Right - 2; x++)
            {
                for (var y = cell.Top + 8; y < cell.Bottom - 8; y++)
                {
                    if (Pixel(strip, new Point(x, y)).A > 0)
                    {
                        return true;
                    }
                }
            }

            return false;
        }

        [Fact]
        public void SavedCores_StayMarkedUnderADraft() => Sta(() =>
        {
            var strip = Strip(CoreStripMode.Edit, cores: [0]);
            strip.SavedCores = [2];
            strip.IsLive = true;
            strip.UpdateLayout();
            var saved = strip.CellBounds(2)!.Value;
            var line = new Point(saved.X + (saved.Width / 2), 40);

            // The draft differs: its cells are neutral, the thin line below keeps the saved choice in the accent color.
            var draft = strip.CellBounds(0)!.Value;
            Assert.Equal(Fill, Pixel(strip, new Point(draft.X + 2, draft.Y + 3)));
            Assert.Equal(Accent, Pixel(strip, line));

            strip.Cores = [2];
            strip.UpdateLayout();
            Assert.Equal(0, Pixel(strip, line).A);
            var chosen = strip.CellBounds(2)!.Value;
            Assert.Equal(Accent, Pixel(strip, new Point(chosen.X + 2, chosen.Y + 3)));
        });

        [Fact]
        public void Glyph_DrawsTheFourWaysOfAssigning() => Sta(() =>
        {
            var glyph = new AssignmentGlyph();
            glyph.Resources["CoreFillBrush"] = new SolidColorBrush(Fill);
            glyph.Resources["CoreCellBorderBrush"] = new SolidColorBrush(Border);
            glyph.Measure(new Size(double.PositiveInfinity, double.PositiveInfinity));
            Assert.Equal(new Size(104, 20), glyph.DesiredSize);
            glyph.Arrange(new Rect(glyph.DesiredSize));

            Color At(CpuAssignmentMode mode, int cell, int y)
            {
                glyph.Mode = mode;
                glyph.UpdateLayout();
                return Pixel(glyph, new Point((cell * 13) + 5, y));
            }

            // Affinity: four full cells, then only a floor line. Ideal processor: half full.
            Assert.Equal(Fill, At(CpuAssignmentMode.AffinityMask, 0, 5));
            Assert.Equal(0, At(CpuAssignmentMode.AffinityMask, 5, 0).A);
            Assert.Equal(Border, At(CpuAssignmentMode.AffinityMask, 5, 18));
            Assert.Equal(Fill, At(CpuAssignmentMode.CpuSets, 0, 5));
            Assert.Equal(Border, At(CpuAssignmentMode.CpuSets, 4, 0));
            Assert.Equal(0, At(CpuAssignmentMode.IdealProcessor, 0, 5).A);
            Assert.Equal(Fill, At(CpuAssignmentMode.IdealProcessor, 0, 15));
            Assert.Equal(Border, At(CpuAssignmentMode.Automatic, 5, 18));
            Assert.Equal(Fill, At(CpuAssignmentMode.Automatic, 3, 5));
        });
    }
}
