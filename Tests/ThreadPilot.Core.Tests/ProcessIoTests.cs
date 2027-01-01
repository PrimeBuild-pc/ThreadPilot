namespace ThreadPilot.Core.Tests
{
    using System.Buffers.Binary;
    using System.Globalization;
    using System.Net;
    using System.Net.Sockets;
    using System.Security.Principal;
    using Microsoft.Extensions.Logging;
    using Microsoft.Extensions.Logging.Abstractions;
    using Moq;
    using ThreadPilot.Converters;
    using ThreadPilot.Models;
    using ThreadPilot.Services;
    using ThreadPilot.Views;

    public sealed class ProcessIoTests
    {
        [Theory]
        [InlineData(0, "–")]
        [InlineData(10, "<1 KB/s")]
        [InlineData(1536, "1.5 KB/s")]
        [InlineData(300 * 1024, "300 KB/s")]
        [InlineData(1000 * 1024, "1.0 MB/s")]
        public void Format_PicksTheUnit(double rate, string expected) =>
            Assert.Equal(expected, IoRateConverter.Format(rate, CultureInfo.InvariantCulture));

        [Fact]
        public void SparklineLevel_IsTheSameScaleForEveryProcess()
        {
            Assert.Equal(0, IoSparkline.Level(0));
            Assert.Equal(0.5, IoSparkline.Level(1024 * 1024), 3);
            Assert.Equal(1, IoSparkline.Level(4d * 1024 * 1024 * 1024));
        }

        [Fact]
        public void TryRead_TakesProcessAndBytes_AndSkipsLoopback()
        {
            var data = new byte[20];
            BinaryPrimitives.WriteInt32LittleEndian(data, 1234);
            BinaryPrimitives.WriteInt32LittleEndian(data.AsSpan(4), 1500);
            new byte[] { 8, 8, 8, 8 }.CopyTo(data, 8);

            Assert.True(NetworkUsageTrace.TryRead(11, data, out var processId, out var bytes, out var sent));
            Assert.Equal((1234, 1500L, false), (processId, bytes, sent));
            Assert.False(NetworkUsageTrace.TryRead(12, data, out _, out _, out _)); // connect, not data

            data[8] = 127;
            Assert.False(NetworkUsageTrace.TryRead(10, data, out _, out _, out _));
        }

        [Fact]
        public void Apply_RestartsAStoppedTrace_ButNotAgainRightAway()
        {
            var traces = new List<FakeTrace>();
            var logger = new Mock<ILogger<ProcessIoSampler>>();
            using var sampler = new ProcessIoSampler(logger.Object)
            {
                StartTrace = () =>
                {
                    traces.Add(new FakeTrace());
                    return traces[^1];
                },
            };
            sampler.SetActive(network: true, disk: false);
            sampler.Apply([]);
            Assert.Single(traces);

            traces[0].IsRunning = false;
            sampler.Apply([]);
            Assert.Equal(2, traces.Count);
            Assert.True(traces[0].Disposed);
            Assert.Single(logger.Invocations, call => call.Method.Name == nameof(ILogger.Log) && call.Arguments[0] is LogLevel.Warning);

            traces[1].IsRunning = false;
            sampler.Apply([]);
            Assert.Equal(2, traces.Count);
        }

        [Fact]
        public void Apply_WhenTheRestartFails_DoesNotRetry()
        {
            var trace = new FakeTrace();
            var starts = 0;
            using var sampler = new ProcessIoSampler(NullLogger<ProcessIoSampler>.Instance)
            {
                StartTrace = () => ++starts == 1 ? trace : throw new InvalidOperationException("no session"),
            };
            sampler.SetActive(network: true, disk: false);
            trace.IsRunning = false;

            sampler.Apply([]);
            sampler.Apply([]);
            sampler.SetActive(network: true, disk: false);

            Assert.Equal(2, starts);
            Assert.True(trace.Disposed);
        }

        [Fact]
        public async Task Apply_AfterAPause_KeepsTheLastRatesUntilTheNextMeasurement()
        {
            var received = 10_000L;
            var process = new ProcessModel { ProcessId = 42 };
            using var sampler = new ProcessIoSampler(NullLogger<ProcessIoSampler>.Instance) { StartTrace = () => new FakeTrace { Received = received } };
            sampler.SetActive(network: true, disk: false);
            Assert.True(sampler.Apply([process]));
            Assert.Null(process.Io);
            await Task.Delay(1100);
            Assert.False(sampler.Apply([process]));
            var last = process.Io;
            Assert.True(last?.NetReceive > 0);
            received = 0;

            // The list is read again on return, so its processes start with no rates.
            sampler.SetActive(network: false, disk: false);
            sampler.SetActive(network: true, disk: false);
            var returned = new ProcessModel { ProcessId = 42 };

            Assert.True(sampler.Apply([returned]));
            Assert.Same(last, returned.Io);

            await Task.Delay(1100);
            Assert.False(sampler.Apply([returned]));
            Assert.Equal(0, returned.Io?.NetReceive);
        }

        // The two below read the real kernel sources, which answer only to an administrator.
        [Fact]
        public async Task DiskRate_SeesBytesThisProcessWritesToDisk()
        {
            if (!IsAdministrator())
            {
                return;
            }

            using var sampler = new ProcessIoSampler(NullLogger<ProcessIoSampler>.Instance);
            if (sampler.ReadDiskCounters().Count == 0)
            {
                return; // this Windows does not account disk traffic per process
            }

            var process = new ProcessModel { ProcessId = Environment.ProcessId };
            sampler.SetActive(network: false, disk: true);
            sampler.Apply([process]);
            Assert.Null(process.Io);

            var path = Path.GetTempFileName();
            try
            {
                const int Size = 32 * 1024 * 1024;
                using (var file = new FileStream(path, FileMode.Create, FileAccess.Write, FileShare.None, 1 << 20, FileOptions.WriteThrough))
                {
                    file.Write(new byte[Size]);
                }

                await Task.Delay(1100);
                sampler.Apply([process]);

                Assert.NotNull(process.Io);
                Assert.InRange(process.Io!.DiskWrite!.Value, Size / 10d, Size * 2d);
                Assert.Single(process.Io.DiskHistory);
                Assert.Null(process.Io.NetReceive);
            }
            finally
            {
                File.Delete(path);
            }
        }

        [Fact]
        public async Task NetworkTrace_CountsBytesSentOffTheLoopback()
        {
            var local = (await Dns.GetHostAddressesAsync(Dns.GetHostName()))
                .FirstOrDefault(a => a.AddressFamily == AddressFamily.InterNetwork && !IPAddress.IsLoopback(a));
            if (!IsAdministrator() || local == null)
            {
                return;
            }

            using var trace = new NetworkUsageTrace();
            using var socket = new UdpClient(AddressFamily.InterNetwork);
            long sent = 0;
            for (var attempt = 0; attempt < 20 && sent == 0; attempt++)
            {
                // TEST-NET-1: routed out of the machine and dropped on the way.
                await socket.SendAsync(new byte[1000], new IPEndPoint(IPAddress.Parse("192.0.2.1"), 9));
                await Task.Delay(500);
                sent = trace.Take().GetValueOrDefault(Environment.ProcessId).Sent;
            }

            Assert.True(sent >= 1000, $"counted {sent} bytes");
        }

        private sealed class FakeTrace : INetworkUsageTrace
        {
            public bool IsRunning { get; set; } = true;

            public bool Disposed { get; private set; }

            public long Received { get; init; }

            public Dictionary<int, (long Received, long Sent)> Take() => new() { [42] = (this.Received, 0) };

            public void Dispose() => this.Disposed = true;
        }

        private static bool IsAdministrator() =>
            new WindowsPrincipal(WindowsIdentity.GetCurrent()).IsInRole(WindowsBuiltInRole.Administrator);
    }
}
