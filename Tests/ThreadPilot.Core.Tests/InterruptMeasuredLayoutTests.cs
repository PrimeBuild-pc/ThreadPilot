namespace ThreadPilot.Core.Tests
{
    using Moq;
    using ThreadPilot.Models;
    using ThreadPilot.Services;

    public sealed class InterruptMeasuredLayoutTests
    {
        private const ulong MB = 1024UL * 1024UL;

        private static readonly CpuTopologySnapshot SingleCcd = TopologyFixtures.Amd([8], [96 * MB]);

        [Fact]
        public void SingleCcd_FixedDriverTimeMovesACoreToTheEnd()
        {
            var measurement = Measure(SingleCcd, load: new() { [14] = 5000 });

            Assert.Equal(InterruptLayoutBasis.Measured, InterruptPolicy.BasisOf(SingleCcd, 0, measurement));
            Assert.Equal([12, 10, 8, 6], Plan(SingleCcd, measurement));
        }

        [Fact]
        public void FixedDriverTime_ThenFavouredCores_ThenWakeUp()
        {
            // Core 7 (CPU 14) is favoured, core 6 has storage work, core 5 wakes late.
            var topology = TopologyFixtures.Amd([8], [96 * MB], schedulingClassByCore: [0, 0, 0, 0, 0, 0, 0, 1]);
            var measurement = Measure(topology, load: new() { [12] = 3000 }, wake: new() { [10] = 400 });

            Assert.Equal([8, 6, 4, 2], Plan(topology, measurement));

            // With the game on cores 1 to 3 the favoured core still comes before the one with storage work.
            var gameMask = 0b11111100UL;
            Assert.Equal([8, 10, 14, 12], Plan(topology, measurement, gameMask));
        }

        [Fact]
        public void DifferencesBelowTheNoiseFloor_KeepTheTopologyOrder()
        {
            var measurement = Measure(SingleCcd, load: new() { [14] = 700 }, wake: new() { [14] = 28, [2] = 8 });

            Assert.Equal(InterruptLayoutBasis.Measured, InterruptPolicy.BasisOf(SingleCcd, 0, measurement));
            Assert.Equal(Plan(SingleCcd, null), Plan(SingleCcd, measurement));
        }

        [Fact]
        public void Hybrid_BusyPerformanceCoresAreNeverReplacedByEfficiencyCores()
        {
            var topology = TopologyFixtures.IntelHybrid(8, 8);
            var measurement = Measure(topology, load: new() { [14] = 9000, [12] = 9000, [10] = 9000, [8] = 9000 });

            Assert.All(Plan(topology, measurement), cpu => Assert.InRange(cpu, 2, 15));
            Assert.All(measurement.Rounds[0].WakeMicroseconds.Keys, cpu => Assert.InRange(cpu, 2, 15));
        }

        [Fact]
        public void X3D_MeasurementStaysOnTheCcdWithoutVCache()
        {
            var topology = TopologyFixtures.Amd([8, 8], [96 * MB, 32 * MB]);
            var measurement = Measure(topology, load: new() { [30] = 9000, [28] = 9000 });

            Assert.Equal([26, 24, 22, 20], Plan(topology, measurement));
        }

        [Fact]
        public void RoundsThatDisagree_UseTheEstimatedOrderAndMoveNoValidCore()
        {
            var measurement = new CoreMeasurement(
                [
                    Measure(SingleCcd, load: new() { [14] = 5000 }).Rounds[0],
                    Measure(SingleCcd, load: new() { [12] = 5000 }).Rounds[0],
                ],
                null);

            Assert.Equal(InterruptLayoutBasis.Unstable, InterruptPolicy.BasisOf(SingleCcd, 0, measurement));
            Assert.Equal([14, 12, 10, 8], Plan(SingleCcd, measurement));
            Assert.Equal([4, 14, 12, 10], Plan(SingleCcd, measurement, gpuMask: 1UL << 4));
        }

        [Fact]
        public void MissingData_IsEstimated()
        {
            var full = Measure(SingleCcd, load: new() { [14] = 5000 });
            var partial = full.Rounds[0] with { WakeMicroseconds = new Dictionary<int, double> { [14] = 10 } };
            CoreMeasurement?[] unusable =
            [
                null,
                new CoreMeasurement([], "no administrator rights"),
                new CoreMeasurement([full.Rounds[0]], null),
                new CoreMeasurement([full.Rounds[0], partial], null),
            ];

            Assert.All(unusable, measurement =>
            {
                Assert.Equal(InterruptLayoutBasis.Estimated, InterruptPolicy.BasisOf(SingleCcd, 0, measurement));
                Assert.Equal([14, 12, 10, 8], Plan(SingleCcd, measurement));
            });
        }

        [Fact]
        public void ExistingCore_StaysWhenEquallyGoodAndMovesWhenWorse()
        {
            Assert.Equal([4, 14, 12, 10], Plan(SingleCcd, Measure(SingleCcd), gpuMask: 1UL << 4));
            Assert.Equal([4, 14, 12, 10], Plan(SingleCcd, null, gpuMask: 1UL << 4));
            Assert.Equal([14, 12, 10, 8], Plan(SingleCcd, Measure(SingleCcd, load: new() { [4] = 5000 }), gpuMask: 1UL << 4));

            // CPU 0, a game core and more than one core were never valid.
            Assert.Equal(14, Plan(SingleCcd, Measure(SingleCcd), gpuMask: 1UL)[0]);
            Assert.Equal(14, Plan(SingleCcd, Measure(SingleCcd), gameMask: 0b110000, gpuMask: 1UL << 4)[0]);
            Assert.Equal(14, Plan(SingleCcd, Measure(SingleCcd), gpuMask: 0b110000)[0]);
        }

        [Fact]
        public void ExistingCore_AFavouredOneIsStillGivenBackToTheGame()
        {
            var topology = TopologyFixtures.Amd([8], [96 * MB], schedulingClassByCore: [0, 0, 1, 0, 0, 0, 0, 0]);

            Assert.Equal(14, Plan(topology, null, gpuMask: 1UL << 4)[0]);
        }

        [Fact]
        public void FixedLoad_CountsOnlyDriversTheLayoutCannotMoveOnBothThreads()
        {
            InterruptDevice[] devices = [Device("Display"), Device("Net"), Device("SCSIAdapter")];
            var trace = new DriverTraceResult(
                TimeSpan.FromSeconds(2),
                [
                    Load("stornvme.sys", [@"PCI\SCSIAdapter"], (14, 4), (15, 2)),
                    Load("ntoskrnl.exe", [], (14, 1), (12, 3)),
                    Load("nvlddmkm.sys", [@"PCI\Display"], (14, 50)),
                    Load("shared.sys", [@"PCI\Net", @"PCI\SCSIAdapter"], (14, 50)),
                    Load("Wdf01000.sys", [], (14, 50)),
                    Load("unknown.sys", [], (14, 50)),
                ],
                null);

            var load = InterruptPolicy.FixedLoad(SingleCcd, [14, 12, 10], devices, trace);

            Assert.Equal(3500, load[14]);
            Assert.Equal(1500, load[12]);
            Assert.Equal(0, load[10]);
        }

        [Fact]
        public void SuggestRssBase_AvoidsTheCoreAMeasuredLayoutGaveToAnotherDevice()
        {
            var adapter = new NetworkRssInfo(@"PCI\Net", "Ethernet", @"Class\0001", true, true, 0, 4, null, null);

            Assert.Equal(2, InterruptPolicy.SuggestRssBase(SingleCcd, adapter, 0));
            Assert.Equal(4, InterruptPolicy.SuggestRssBase(SingleCcd, adapter, 0, [Device("Display", 1UL << 2)]));
        }

        [Fact]
        public async Task Meter_ReportsAFailedTraceWithoutNumbers()
        {
            var (meter, tracer) = Meter();
            tracer.Setup(service => service.TraceAsync(It.IsAny<TimeSpan>(), It.IsAny<CancellationToken>()))
                .ReturnsAsync(new DriverTraceResult(TimeSpan.FromSeconds(5), [], "events lost"));

            var result = await meter.MeasureAsync(SingleCcd, 0);

            Assert.Empty(result.Rounds);
            Assert.Equal("events lost", result.Error);
        }

        [Fact]
        public async Task Meter_CancelStopsAfterTheRunningTrace()
        {
            using var cancel = new CancellationTokenSource();
            var (meter, tracer) = Meter();
            tracer.Setup(service => service.TraceAsync(It.IsAny<TimeSpan>(), It.IsAny<CancellationToken>()))
                .Returns(() =>
                {
                    cancel.Cancel();
                    return Task.FromResult(new DriverTraceResult(TimeSpan.FromSeconds(5), [], null));
                });

            await Assert.ThrowsAnyAsync<OperationCanceledException>(() => meter.MeasureAsync(SingleCcd, 0, cancel.Token));
            tracer.Verify(service => service.TraceAsync(It.IsAny<TimeSpan>(), It.IsAny<CancellationToken>()), Times.Once);
        }

        [Fact]
        public void Median_IgnoresASingleOutlier() => Assert.Equal(3, CoreLatencyMeter.Median([900, 3, 1, 2, 4]));

        private static (CoreLatencyMeter Meter, Mock<IDriverInterruptTracer> Tracer) Meter()
        {
            var diagnostics = new Mock<IInterruptDiagnosticsService>(MockBehavior.Loose);
            diagnostics.Setup(service => service.GetDevicesAsync(It.IsAny<CancellationToken>())).ReturnsAsync([]);
            var tracer = new Mock<IDriverInterruptTracer>(MockBehavior.Loose);
            return (new CoreLatencyMeter(tracer.Object, diagnostics.Object), tracer);
        }

        private static InterruptDevice Device(string deviceClass, ulong mask = 0) =>
            new($@"PCI\{deviceClass}", deviceClass, deviceClass, true, true, false, null, mask == 0 ? 0 : InterruptDevice.SpecifiedProcessorsPolicy, mask);

        private static DriverInterruptLoad Load(string driver, string[] devices, params (int Cpu, double Milliseconds)[] cpus) =>
            new(driver, devices, 0, 0, 0, 0, 0, 0, 0, cpus.ToDictionary(entry => entry.Cpu, entry => entry.Milliseconds));

        /// <summary>Two equal rounds over the candidate cores of the whole CPU: 300 µs/s and 10 µs unless given.</summary>
        private static CoreMeasurement Measure(CpuTopologySnapshot topology, Dictionary<int, double>? load = null, Dictionary<int, double>? wake = null)
        {
            var cpus = InterruptPolicy.LayoutCandidates(topology, 0);
            var round = new CoreRound(
                cpus.ToDictionary(cpu => cpu, cpu => load?.GetValueOrDefault(cpu, 300) ?? 300),
                cpus.ToDictionary(cpu => cpu, cpu => wake?.GetValueOrDefault(cpu, 10) ?? 10));
            return new CoreMeasurement([round, round], null);
        }

        /// <summary>The cores of GPU, USB, network and audio.</summary>
        private static int[] Plan(CpuTopologySnapshot topology, CoreMeasurement? measurement, ulong gameMask = 0, ulong gpuMask = 0) =>
            InterruptPolicy.PlanLayout(topology, [Device("Display", gpuMask), Device("USB"), Device("Net"), Device("MEDIA")], gameMask, null, measurement)
                .Select(row => row.Cpu)
                .ToArray();
    }
}
