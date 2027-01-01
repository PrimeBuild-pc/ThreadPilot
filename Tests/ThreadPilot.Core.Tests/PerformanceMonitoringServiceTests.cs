namespace ThreadPilot.Core.Tests
{
    using System.Reflection;
    using Microsoft.Extensions.Logging;
    using Microsoft.Extensions.Logging.Abstractions;
    using Moq;
    using ThreadPilot.Models;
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
        public void BuildCpuCoreUsages_TakesTheCoreTypeFromTheTopology_NotFromTheCpuNumber()
        {
            // P-core with HT (CPUs 0-1), E-core (CPU 2), then another P-core (CPU 3).
            var topology = new CpuTopologyModel
            {
                LogicalCores =
                [
                    new() { LogicalCoreId = 0, PhysicalCoreId = 0, CoreType = CpuCoreType.PerformanceCore },
                    new() { LogicalCoreId = 1, PhysicalCoreId = 0, CoreType = CpuCoreType.PerformanceCore, IsHyperThreaded = true },
                    new() { LogicalCoreId = 2, PhysicalCoreId = 1, CoreType = CpuCoreType.EfficiencyCore },
                    new() { LogicalCoreId = 3, PhysicalCoreId = 2, CoreType = CpuCoreType.PerformanceCore },
                ],
            };

            var usages = PerformanceMonitoringService.BuildCpuCoreUsages([(0, 1d), (1, 1d), (2, 1d), (3, 1d)], topology);

            Assert.Equal(["P-Core", "P-Core", "E-Core", "P-Core"], usages.Select(usage => usage.CoreType));
            Assert.Equal([false, true, false, false], usages.Select(usage => usage.IsHyperThreaded));
            Assert.Equal([0, 0, 1, 2], usages.Select(usage => usage.PhysicalCoreId));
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

        [Fact]
        public void ProcessorCycleUsage_IsTheShareOfElapsedCyclesNotSpentIdle()
        {
            var usage = ProcessorCycleSampler.Usage([100, 100, 500], [1100, 350, 400], 1000);

            // Fully idle, three quarters busy, and a counter that went backwards.
            Assert.Equal([0d, 75d, 0d], usage);
        }

        [Fact]
        public void ProcessorCycleSampler_SeesABusyProcessor()
        {
            var sampler = new ProcessorCycleSampler();
            var workers = Enumerable.Range(0, Environment.ProcessorCount).Select(_ => new Thread(() =>
            {
                var clock = System.Diagnostics.Stopwatch.StartNew();
                while (clock.ElapsedMilliseconds < 300)
                {
                }
            })).ToList();
            workers.ForEach(worker => worker.Start());
            workers.ForEach(worker => worker.Join());

            var usage = sampler.Sample();

            Assert.Equal(Environment.ProcessorCount, usage.Length);
            Assert.InRange(usage.Average(), 50, 100);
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

        [Fact]
        public async Task GetSystemMetrics_CountsTheProcessesWithoutWarnings()
        {
            var logger = new Mock<ILogger<PerformanceMonitoringService>>();
            using var service = CreateService(logger.Object);

            var metrics = await service.GetSystemMetricsAsync();

            Assert.True(metrics.ActiveProcessCount > 0);
            var messages = logger.Invocations
                .Where(call => call.Method.Name == nameof(ILogger.Log) && (LogLevel)call.Arguments[0] >= LogLevel.Warning)
                .Select(call => call.Arguments[2].ToString());
            Assert.DoesNotContain(messages, message => message!.Contains("process count", StringComparison.OrdinalIgnoreCase));
        }

        private static PerformanceMonitoringService CreateService(ILogger<PerformanceMonitoringService>? logger = null) =>
            new(
                logger ?? NullLogger<PerformanceMonitoringService>.Instance,
                new Mock<IProcessService>().Object,
                new Mock<ICpuTopologyService>().Object,
                new Mock<IApplicationSettingsService>().Object,
                new Mock<IEnhancedLoggingService>().Object);
    }
}
