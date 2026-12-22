namespace ThreadPilot.Core.Tests
{
    using System.Reflection;
    using Microsoft.Extensions.Logging.Abstractions;
    using Moq;
    using ThreadPilot.Services;

    public sealed class PerformanceMonitoringServiceTests
    {
        [Fact]
        public void BuildCpuCoreUsages_PreservesLogicalProcessorIdsAcrossMissingCounters()
        {
            var usages = PerformanceMonitoringService.BuildCpuCoreUsages(
                [(0, 10d), (3, 30d)],
                topology: null);

            Assert.Equal([0, 3], usages.Select(usage => usage.CoreId));
            Assert.Equal(["Core 0", "Core 3"], usages.Select(usage => usage.CoreName));
        }

        [Fact]
        public async Task WaitForFirstSample_WaitsOnlyRightAfterPriming()
        {
            var watch = System.Diagnostics.Stopwatch.StartNew();
            await PerformanceMonitoringService.WaitForFirstSampleAsync(Environment.TickCount64);
            Assert.True(watch.ElapsedMilliseconds >= 400, $"waited {watch.ElapsedMilliseconds} ms");

            Assert.True(PerformanceMonitoringService.WaitForFirstSampleAsync(Environment.TickCount64 - 1000).IsCompleted);
        }

        [Fact]
        public async Task StopStart_DoesNotClearAnInFlightTickGuard()
        {
            using var service = CreateService();
            var tickField = typeof(PerformanceMonitoringService).GetField(
                "isMonitoringTickInProgress",
                BindingFlags.Instance | BindingFlags.NonPublic)!;
            await service.StartMonitoringAsync();
            tickField.SetValue(service, 1);

            await service.StopMonitoringAsync();
            await service.StartMonitoringAsync();

            Assert.Equal(1, tickField.GetValue(service));
        }

        [Theory]
        [InlineData(nameof(PerformanceMonitoringService.GetSystemMetricsAsync))]
        [InlineData(nameof(PerformanceMonitoringService.GetCpuCoreUsageAsync))]
        [InlineData(nameof(PerformanceMonitoringService.GetMemoryUsageAsync))]
        public void CounterReads_DoNotBlockTheCallingThread(string method)
        {
            using var service = CreateService();
            var gate = typeof(PerformanceMonitoringService).GetField(
                "counterInitializationLock",
                BindingFlags.Instance | BindingFlags.NonPublic)!.GetValue(service)!;
            var info = typeof(PerformanceMonitoringService).GetMethod(method)!;
            var args = info.GetParameters().Select(p => p.DefaultValue).ToArray();
            var caller = new Thread(() => info.Invoke(service, args));

            // While the counter lock is held, only work moved off the caller can let the call return.
            lock (gate)
            {
                caller.Start();
                Assert.True(caller.Join(TimeSpan.FromSeconds(5)), $"{method} blocked its caller");
            }
        }

        private static PerformanceMonitoringService CreateService() =>
            new(
                NullLogger<PerformanceMonitoringService>.Instance,
                new Mock<IProcessService>().Object,
                new Mock<ICpuTopologyService>().Object,
                new Mock<IApplicationSettingsService>().Object,
                new Mock<IEnhancedLoggingService>().Object);
    }
}
