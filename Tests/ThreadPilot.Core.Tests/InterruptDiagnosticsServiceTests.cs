/*
 * ThreadPilot - interrupt diagnostics: pure parsing helpers and the tp latency command.
 */
namespace ThreadPilot.Core.Tests
{
    using Moq;
    using ThreadPilot.Models;
    using ThreadPilot.Services;
    using ThreadPilot.Services.Cli;

    public sealed class InterruptDiagnosticsServiceTests
    {
        private const int EntrySize = 48;

        [Fact]
        public void Compare_SplitsBusyAndDriverTimePerCpu()
        {
            // 1 s = 10,000,000 x 100 ns. CPU 0: 50% idle, 10% DPC, 5% interrupt, 2000 interrupts. CPU 1: fully idle.
            var before = Buffer(2);
            var after = Buffer(2);
            Write(after, 0, idle: 5_000_000, kernel: 8_000_000, user: 2_000_000, dpc: 1_000_000, interrupt: 500_000, count: 2000);
            Write(after, 1, idle: 10_000_000, kernel: 10_000_000, user: 0, dpc: 0, interrupt: 0, count: 0);

            var loads = InterruptDiagnosticsService.Compare(before, after, 1.0);

            Assert.Equal(2, loads.Count);
            Assert.Equal(50, loads[0].BusyPercent, 3);
            Assert.Equal(15, loads[0].InterruptDpcPercent, 3);
            Assert.Equal(2000, loads[0].InterruptsPerSecond, 3);
            Assert.Equal(0, loads[1].BusyPercent, 3);
            Assert.Equal(0, loads[1].InterruptsPerSecond, 3);
        }

        [Fact]
        public void Compare_HandlesInterruptCounterWrapAndEmptyDelta()
        {
            var before = Buffer(1);
            var after = Buffer(1);
            Write(before, 0, 0, 0, 0, 0, 0, count: uint.MaxValue);
            Write(after, 0, 0, 0, 0, 0, 0, count: 9); // wrapped: 10 interrupts

            var load = Assert.Single(InterruptDiagnosticsService.Compare(before, after, 2.0));

            Assert.Equal(5, load.InterruptsPerSecond, 3);
            Assert.Equal(0, load.BusyPercent, 3);
        }

        [Fact]
        public void ParseMask_ReadsBinaryQwordAndDword()
        {
            Assert.Equal(0x30UL, InterruptDiagnosticsService.ParseMask(new byte[] { 0x30, 0, 0, 0, 0, 0, 0, 0 }));
            Assert.Equal(0x30UL, InterruptDiagnosticsService.ParseMask(new byte[] { 0x30 })); // short binary
            Assert.Equal(1UL << 40, InterruptDiagnosticsService.ParseMask(1L << 40));
            Assert.Equal(0x8000_0000UL, InterruptDiagnosticsService.ParseMask(unchecked((int)0x8000_0000))); // no sign extension
            Assert.Equal(0UL, InterruptDiagnosticsService.ParseMask(null));
            Assert.Equal(0UL, InterruptDiagnosticsService.ParseMask("0x30"));
        }

        [Fact]
        public void IsHdAudio_MatchesClassCode0403Only()
        {
            Assert.True(InterruptDiagnosticsService.IsHdAudio(["PCI\\VEN_1002&DEV_AB30", "PCI\\VEN_1002&CC_040300", "PCI\\CC_0403"]));
            Assert.False(InterruptDiagnosticsService.IsHdAudio(["PCI\\VEN_1022&CC_0C0330", "PCI\\CC_0C03"]));
            Assert.False(InterruptDiagnosticsService.IsHdAudio(null));
        }

        [Theory]
        [InlineData(@"@System32\drivers\pci.sys,#65536;PCI bus %1, device %2, function %3;(48,0,1)", 48, 1)]
        [InlineData("(3,2,0)", 3, 0x20000)]
        public void ParseLocation_ReadsBusDeviceFunction(string text, int bus, int address)
        {
            Assert.Equal((bus, address), InterruptDiagnosticsService.ParseLocation(text));
        }

        [Theory]
        [InlineData(null)]
        [InlineData("PCI bus 3, device 0, function 0")]
        [InlineData("(3,0)")]
        [InlineData("(a,0,0)")]
        public void ParseLocation_RejectsOtherText(string? text)
        {
            Assert.Null(InterruptDiagnosticsService.ParseLocation(text));
        }

        [Fact]
        public void ParseInt_ReadsDwordAndNumericStrings()
        {
            Assert.Equal(4, InterruptDiagnosticsService.ParseInt(4));
            Assert.Equal(1, InterruptDiagnosticsService.ParseInt("1"));
            Assert.Equal(0, InterruptDiagnosticsService.ParseInt(" 0 "));
            Assert.Null(InterruptDiagnosticsService.ParseInt("auto"));
            Assert.Null(InterruptDiagnosticsService.ParseInt(new byte[] { 1 }));
            Assert.Null(InterruptDiagnosticsService.ParseInt(null));
        }

        [Theory]
        [InlineData(6, 0x84, false, true)] // physical Ethernet, no RSS keyword: still listed
        [InlineData(71, 0x84, true, true)] // Wi-Fi exposing *RSS
        [InlineData(71, 0x84, false, false)] // Wi-Fi without RSS
        [InlineData(6, 0x1, true, false)] // virtual adapter (no NCF_PHYSICAL)
        [InlineData(6, null, true, false)]
        public void IsRssCandidate_KeepsPhysicalAdapters(int? ifType, int? characteristics, bool exposesRss, bool expected)
        {
            Assert.Equal(expected, InterruptDiagnosticsService.IsRssCandidate(ifType, characteristics, exposesRss));
        }

        [Fact]
        public async Task LatencyShow_ReturnsLoadsDevicesAndNetwork()
        {
            var loads = new[]
            {
                new CpuInterruptLoad(0, 7.123, 3.456, 1734.4),
                new CpuInterruptLoad(1, 2, 0.1, 20),
                new CpuInterruptLoad(2, 2, 0.1, 20),
                new CpuInterruptLoad(3, 2, 0.1, 20),
            };
            var expectedHot = InterruptPolicy.FindHotCore(loads);

            var gpu = new InterruptDevice("PCI\\VEN_1002&DEV_73A5\\X", "Radeon", "Display", true, true, true, 1, 4, 0x30, Bus: 48, Address: 0);
            var rss = new NetworkRssInfo("PCI\\VEN_8086&DEV_125C\\Y", "I226-V", InterruptDiagnosticsService.NetworkAdapterClassPath + "\\0001", true, true, 0, 4, 0, 15);
            var service = new Mock<IInterruptDiagnosticsService>();
            service.Setup(s => s.SampleLoadAsync(TimeSpan.FromSeconds(2), It.IsAny<CancellationToken>())).ReturnsAsync(loads);
            service.Setup(s => s.GetDevicesAsync(It.IsAny<CancellationToken>())).ReturnsAsync([gpu]);
            service.Setup(s => s.GetNetworkRssAsync(It.IsAny<CancellationToken>())).ReturnsAsync([rss]);
            var dispatcher = CliReadCommandTests.Dispatcher(d => InterruptCliCommands.Register(d, service.Object));

            var data = await CliReadCommandTests.OkAsync(dispatcher, "latency.show", """{"seconds":2}""");

            var cpu0 = data.GetProperty("cpus")[0];
            Assert.Equal(7.1, cpu0.GetProperty("busyPercent").GetDouble());
            Assert.Equal(3.46, cpu0.GetProperty("interruptDpcPercent").GetDouble());
            Assert.Equal(1734, cpu0.GetProperty("interruptsPerSecond").GetDouble());
            Assert.Equal(expectedHot?.Cpu, data.GetProperty("hotCore").ValueKind == System.Text.Json.JsonValueKind.Null ? null : data.GetProperty("hotCore").GetProperty("cpu").GetInt32());
            var device = Assert.Single(data.GetProperty("devices").EnumerateArray());
            Assert.Equal("0x30", device.GetProperty("affinity").GetString());
            Assert.Equal(4, device.GetProperty("policy").GetInt32());
            Assert.Equal(15, Assert.Single(data.GetProperty("network").EnumerateArray()).GetProperty("baseProcessorMax").GetInt32());
        }

        [Fact]
        public async Task LatencyShow_RejectsSecondsOutOfRange()
        {
            var dispatcher = CliReadCommandTests.Dispatcher(d => InterruptCliCommands.Register(d, new Mock<IInterruptDiagnosticsService>().Object));

            var response = await CliReadCommandTests.DispatchAsync(dispatcher, "latency.show", """{"seconds":60}""");

            Assert.False(response.Ok);
        }

        [Theory]
        [InlineData(0, null, true)] // 0 that ThreadPilot did not write: the driver package or another tool
        [InlineData(0, "1", false)] // ThreadPilot turned it off: it may turn it on again
        [InlineData(0, "0", true)] // ThreadPilot switched it on and off again, but the driver started from 0
        [InlineData(0, "", false)] // the value did not exist before ThreadPilot turned MSI off
        [InlineData(1, null, false)]
        [InlineData(null, null, false)] // the driver declares the key without a value
        public void IsMsiOffByDriver_OnlyForAZeroThreadPilotDidNotChoose(int? current, string? trackedOriginal, bool expected)
        {
            Assert.Equal(expected, InterruptDiagnosticsService.IsMsiOffByDriver(current, trackedOriginal));
        }

        [Theory]
        [InlineData(1, null, true)]
        [InlineData(0, InterruptSupport.Msi, false)] // an explicit 0 is never read as on
        [InlineData(null, InterruptSupport.Msi, true)] // no value, but the hardware has no other interrupt type
        [InlineData(null, InterruptSupport.MsiX, true)]
        [InlineData(null, InterruptSupport.LineBased | InterruptSupport.Msi, false)] // Windows uses line-based without the value
        [InlineData(null, InterruptSupport.LineBased, false)]
        [InlineData(null, InterruptSupport.None, false)]
        [InlineData(null, null, false)] // unknown hardware
        public void IsMsiEnabled_WithoutAValue_FollowsMsiOnlyHardware(int? msiSupported, InterruptSupport? hardware, bool expected)
        {
            Assert.Equal(expected, InterruptDiagnosticsService.IsMsiEnabled(msiSupported, hardware));
        }

        [Fact]
        public void Device_LeavesDefaultAffinityEmpty()
        {
            var dto = InterruptCliCommands.Device(new InterruptDevice("PCI\\X", "NVMe", "SCSIAdapter", true, true, true, 32, 5, 0));

            Assert.Null(dto.Affinity);
            Assert.Equal(5, dto.Policy);
        }

        [Fact]
        public void ReadDeviceTree_ReadsParentsAndClassesOfThisPc()
        {
            var nodes = InterruptDiagnosticsService.ReadDeviceTree();

            Assert.NotNull(nodes);
            Assert.Null(Assert.Single(nodes, node => node.InstanceId.Equals(@"HTREE\ROOT\0", StringComparison.OrdinalIgnoreCase)).ParentId);
            var ids = nodes.Select(node => node.InstanceId).ToHashSet(StringComparer.OrdinalIgnoreCase);
            Assert.Contains(nodes, node => node.ParentId is { } parent && ids.Contains(parent) && node.ClassGuid is { } value && value != Guid.Empty);
            Assert.Contains(nodes, node => node.ContainerId is { } value && value != Guid.Empty);
            Assert.All(nodes, node => Assert.DoesNotContain('\0', node.Name));
        }

        private static byte[] Buffer(int cpus) => new byte[cpus * EntrySize];

        private static void Write(byte[] buffer, int cpu, long idle, long kernel, long user, long dpc, long interrupt, uint count)
        {
            var offset = cpu * EntrySize;
            BitConverter.TryWriteBytes(buffer.AsSpan(offset), idle);
            BitConverter.TryWriteBytes(buffer.AsSpan(offset + 8), kernel);
            BitConverter.TryWriteBytes(buffer.AsSpan(offset + 16), user);
            BitConverter.TryWriteBytes(buffer.AsSpan(offset + 24), dpc);
            BitConverter.TryWriteBytes(buffer.AsSpan(offset + 32), interrupt);
            BitConverter.TryWriteBytes(buffer.AsSpan(offset + 40), count);
        }
    }
}
