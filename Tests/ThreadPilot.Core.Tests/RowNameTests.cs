namespace ThreadPilot.Core.Tests
{
    using ThreadPilot.Services;
    using ThreadPilot.ViewModels;

    public sealed class RowNameTests
    {
        // Windows gives a list row the text of ToString() as its name: without one, a screen reader reads the class name.
        [Theory]
        [InlineData(typeof(CpuLoadRow))]
        [InlineData(typeof(DriverLoadRow))]
        [InlineData(typeof(PlacementDevice))]
        [InlineData(typeof(InterruptLayoutPreviewRow))]
        [InlineData(typeof(CoreMeasurementRow))]
        [InlineData(typeof(InterruptDeviceRow))]
        [InlineData(typeof(NetworkRssRow))]
        [InlineData(typeof(PlanProgram))]
        [InlineData(typeof(CoreBitViewModel))]
        [InlineData(typeof(SystemTweakItem))]
        [InlineData(typeof(ShortcutSettingsRow))]
        [InlineData(typeof(LogEntryDisplayModel))]
        [InlineData(typeof(CpuCoreUsage))]
        [InlineData(typeof(SystemPerformanceMetrics))]
        [InlineData(typeof(PerformanceTimelineEvent))]
        public void ListRows_HaveAReadableName(Type row)
        {
            var toString = row.GetMethod(nameof(ToString), Type.EmptyTypes)!;

            Assert.Equal(row, toString.DeclaringType);
            Assert.False(Attribute.IsDefined(toString, typeof(System.Runtime.CompilerServices.CompilerGeneratedAttribute)));
        }
    }
}
