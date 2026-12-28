using System.IO;
using ThreadPilot.Services;
using Xunit;

namespace ThreadPilot.Core.Tests
{
    public class ProcessLoadRecorderTests
    {
        [Fact]
        public void Busiest_SumsByNameAndLeavesOutTheGameAndNewProcesses()
        {
            var before = new Dictionary<(int Pid, long Created), (string Name, long Time)>
            {
                [(1, 1)] = ("game.exe", 0), [(2, 1)] = ("chrome.exe", 0), [(3, 1)] = ("chrome.exe", 0), [(4, 1)] = ("idle.exe", 5),
            };
            var after = new Dictionary<(int Pid, long Created), (string Name, long Time)>(before)
            {
                [(1, 1)] = ("game.exe", TimeSpan.TicksPerSecond),
                [(2, 1)] = ("chrome.exe", TimeSpan.TicksPerSecond / 4),
                [(3, 1)] = ("chrome.exe", TimeSpan.TicksPerSecond / 4),
                [(5, 9)] = ("new.exe", TimeSpan.TicksPerSecond),
            };

            var top = ProcessLoadRecorder.Busiest(before, after, TimeSpan.FromSeconds(1), excludedPid: 1, processors: 4);

            Assert.Equal(new ProcessLoad("chrome.exe", 12.5), Assert.Single(top));
        }

        [Theory]
        [InlineData(20, "scan.exe")]
        [InlineData(3, null)]
        public void Suspect_NamesOnlyAProcessThatRoseWithTheSlowSeconds(double inSlowSecond, string? expected)
        {
            LoadSample Sample(int second, double cpu) => new(second, [new("steady.exe", 30), new("scan.exe", cpu)]);

            var found = ProcessLoadRecorder.Suspect([Sample(0, 1), Sample(1, inSlowSecond), Sample(2, 1)], [1]);

            Assert.Equal(expected, found?.Name);
        }

        [Fact]
        public async Task Load_SurvivesTheCaptureSidecar()
        {
            var csv = Path.Combine(Path.GetTempPath(), Guid.NewGuid() + ".csv");
            var capture = Guid.NewGuid();
            try
            {
                Assert.True(await CaptureContext.TryWriteAsync(csv,
                    new CaptureContext { Capture = capture, Load = [new(2, [new("scan.exe", 12.5)])] }));

                var sample = Assert.Single(CaptureContext.Read(csv, capture).Context!.Load!);

                Assert.Equal((2, new ProcessLoad("scan.exe", 12.5)), (sample.Second, Assert.Single(sample.Top)));
            }
            finally
            {
                File.Delete(CaptureContext.PathFor(csv));
            }
        }

        [Fact]
        public void Snapshot_ReadsThisProcess()
        {
            var processes = ProcessLoadRecorder.Snapshot();

            var self = Assert.Single(processes, p => p.Key.Pid == Environment.ProcessId);
            Assert.EndsWith(".exe", self.Value.Name, StringComparison.OrdinalIgnoreCase);
            Assert.True(self.Value.Time > 0);
        }
    }
}
