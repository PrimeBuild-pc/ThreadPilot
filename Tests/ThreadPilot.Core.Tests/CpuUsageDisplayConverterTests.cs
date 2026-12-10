namespace ThreadPilot.Core.Tests
{
    using System.Globalization;
    using ThreadPilot.Converters;

    public sealed class CpuUsageDisplayConverterTests
    {
        private readonly CpuUsageDisplayConverter converter = new();

        [Fact]
        public void Convert_DisplaysUnavailableAndMeasuredZeroDistinctly()
        {
            Assert.Equal("n/a", this.Convert(null));
            Assert.Equal("0.0%", this.Convert(0d));
        }

        [Fact]
        public void Convert_DisplaysSmallPositiveMeasurementsWithoutRoundingThemToZero()
        {
            Assert.Equal("<0.1%", this.Convert(0.02));
        }

        [Fact]
        public void Convert_CanOmitPercentSignForPercentColumn()
        {
            var display = this.converter.Convert(12.5d, typeof(string), "NoPercent", CultureInfo.InvariantCulture);

            Assert.Equal("12.5", display);
        }

        private string Convert(double? usage) =>
            (string)this.converter.Convert(usage.HasValue ? usage.Value : null!, typeof(string), null!, CultureInfo.InvariantCulture);
    }
}
