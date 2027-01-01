/*
 * ThreadPilot - the time scale of the plan traces.
 */
namespace ThreadPilot.Core.Tests
{
    using ThreadPilot.Views;

    public sealed class PowerPlanTimelineStripTests
    {
        private static readonly DateTimeOffset Start = new(2027, 1, 1, 12, 0, 0, TimeSpan.Zero);

        [Theory]
        [InlineData(1)]
        [InlineData(29)]
        public void ShortHistories_KeepHalfAnHourOfRoom(int minutes)
        {
            var scale = new TimelineScale(Start, Start.AddMinutes(minutes), 300);

            Assert.Equal(Start.AddMinutes(minutes - 30), scale.From);
            Assert.Equal(300, scale.X(Start.AddMinutes(minutes)), 3);
            Assert.Equal(300 - (minutes * 10), scale.X(Start), 3);
        }

        [Theory]
        [InlineData(20, 10)]
        [InlineData(100, 30)]
        [InlineData(200, 60)]
        [InlineData(300, 120)]
        [InlineData(600, 120)]
        [InlineData(1500, 360)]
        [InlineData(10080, 2880)]
        public void Ticks_FollowTheLengthOfTheHistory(int minutes, int step)
        {
            var scale = new TimelineScale(Start, Start.AddMinutes(minutes), 400);

            Assert.Equal(TimeSpan.FromMinutes(step), scale.Step);
        }

        [Theory]
        [InlineData(1)]
        [InlineData(95)]
        [InlineData(1440)]
        [InlineData(43200)]
        public void Ticks_AreRoundLocalTimesInsideTheScale_AndFew(int minutes)
        {
            var now = Start.AddMinutes(minutes);
            var scale = new TimelineScale(Start, now, 400);

            var ticks = scale.Ticks().ToList();

            Assert.InRange(ticks.Count, 1, 8);
            Assert.All(ticks, tick =>
            {
                Assert.InRange(tick, scale.From, now);
                Assert.Equal(0, tick.ToLocalTime().TimeOfDay.Ticks % TimeSpan.FromMinutes(Math.Min(scale.Step.TotalMinutes, 1440)).Ticks);
            });
        }

        [Fact]
        public void Bars_StayVisible_AndTheCurrentOneReachesNow()
        {
            var scale = new TimelineScale(Start, Start.AddHours(20), 400);

            var sliver = scale.Bar(Start.AddHours(1), Start.AddHours(1).AddSeconds(5));
            var current = scale.Bar(Start.AddHours(19), null);

            Assert.Equal(2, sliver.Width, 3);
            Assert.Equal(400, current.Left + current.Width, 3);
        }

        [Fact]
        public void FiveHundredSegments_StayInsideTheLane()
        {
            var scale = new TimelineScale(Start, Start.AddMinutes(500), 320);

            var bars = Enumerable.Range(0, 500).Select(i => scale.Bar(Start.AddMinutes(i), Start.AddMinutes(i + 1))).ToList();

            Assert.All(bars, bar => Assert.InRange(bar.Left, 0, 320));
            Assert.All(bars, bar => Assert.InRange(bar.Left + bar.Width, 0, 322));
        }
    }
}
