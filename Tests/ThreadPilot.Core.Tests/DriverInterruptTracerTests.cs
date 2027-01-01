/*
 * ThreadPilot - driver interrupt trace: address to module lookup and per-driver aggregation.
 */
namespace ThreadPilot.Core.Tests
{
    using ThreadPilot.Models;
    using ThreadPilot.Services;

    public sealed class DriverInterruptTracerTests
    {
        private static readonly ulong[] Bases = [0x1000, 0x5000, 0x9000];
        private static readonly string[] Names = ["ntoskrnl.exe", "amdkmdag.sys", "USBXHCI.SYS"];

        [Theory]
        [InlineData(0x0FFFUL, "unknown")]
        [InlineData(0x1000UL, "ntoskrnl.exe")]
        [InlineData(0x4FFFUL, "ntoskrnl.exe")]
        [InlineData(0x5000UL, "amdkmdag.sys")]
        [InlineData(0x9ABCUL, "USBXHCI.SYS")]
        public void FindModule_UsesNextBaseAsUpperBound(ulong address, string expected) =>
            Assert.Equal(expected, DriverInterruptTracer.FindModule(address, Bases, Names));

        [Fact]
        public void Accumulator_SumsPerDriverAndSortsByTotalTime()
        {
            // 10 MHz clock: 10 ticks = 1 us.
            var accumulator = new DriverLoadAccumulator(Bases, Names, 10_000_000);
            accumulator.Add(isr: true, routine: 0x5010, cpu: 2, elapsedTicks: 100);   // amdkmdag ISR 10 us on CPU 2
            accumulator.Add(isr: false, routine: 0x5020, cpu: 4, elapsedTicks: 300);  // amdkmdag DPC 30 us on CPU 4
            accumulator.Add(isr: false, routine: 0x5020, cpu: 4, elapsedTicks: 200);  // amdkmdag DPC 20 us on CPU 4
            accumulator.Add(isr: false, routine: 0x9100, cpu: 0, elapsedTicks: 50);   // USB DPC 5 us
            accumulator.Add(isr: true, routine: 0x10, cpu: 1, elapsedTicks: -5);      // unknown address, clock skew clamped to 0

            var drivers = accumulator.Build(driver => driver == "amdkmdag.sys" ? ["PCI\\VEN_1002"] : []);

            Assert.Equal(5, accumulator.EventCount);
            Assert.Equal(["amdkmdag.sys", "USBXHCI.SYS", "unknown"], drivers.Select(d => d.Driver));
            var gpu = drivers[0];
            Assert.Equal(["PCI\\VEN_1002"], gpu.InstanceIds);
            Assert.Equal(1, gpu.IsrCount);
            Assert.Equal(2, gpu.DpcCount);
            Assert.Equal(0.01, gpu.IsrMilliseconds, 6);
            Assert.Equal(0.05, gpu.DpcMilliseconds, 6);
            Assert.Equal(10, gpu.LongestIsrMicroseconds, 6);
            Assert.Equal(30, gpu.LongestDpcMicroseconds, 6);
            Assert.Equal(4, gpu.BusiestCpu);
            Assert.Equal(0.01, gpu.CpuMilliseconds![2], 6);
            Assert.Equal(0.05, gpu.CpuMilliseconds[4], 6);
            Assert.Equal(1, drivers[2].IsrCount);
            Assert.Equal(0, drivers[2].IsrMilliseconds);
            Assert.Equal(1, drivers[2].BusiestCpu);
        }

        [Theory]
        [InlineData(25, 100, false)]
        [InlineData(25.5, 0, true)]
        [InlineData(0, 100.5, true)]
        [InlineData(0, 60, false)]
        public void DurationGuidance_HasItsOwnLimitForIsrAndDpc(double isr, double dpc, bool expected) =>
            Assert.Equal(expected, InterruptPolicy.ExceedsDurationGuidance(new DriverInterruptLoad("a.sys", [], 1, 1, 1, 1, isr, dpc, 0)));

        [Fact]
        public void MatchDevices_MatchesServicePlusSysIgnoringCase()
        {
            IReadOnlyList<InterruptDevice> devices =
            [
                Device("PCI\\GPU", "amdkmdag"),
                Device("PCI\\USB", "USBXHCI"),
                Device("PCI\\BRIDGE", null),
            ];

            Assert.Equal(["PCI\\USB"], DriverInterruptTracer.MatchDevices("usbxhci.sys", devices));
            Assert.Empty(DriverInterruptTracer.MatchDevices("ndis.sys", devices));
        }

        private static InterruptDevice Device(string id, string? service) =>
            new(id, id, "System", true, true, true, null, 0, 0, Service: service);
    }
}
