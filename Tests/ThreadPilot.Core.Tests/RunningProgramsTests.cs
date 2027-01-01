/*
 * ThreadPilot - the programs open now, for the pages.
 */
namespace ThreadPilot.Core.Tests
{
    using Moq;
    using ThreadPilot.Models;
    using ThreadPilot.Services;

    public sealed class RunningProgramsTests
    {
        private static ProcessEventArgs Process(int pid) => new(new ProcessModel { ProcessId = pid, Name = $"p{pid}" });

        [Fact]
        public async Task Refresh_TakesTheMonitorsList_AndAnnouncesItAtOnce()
        {
            var monitor = new Mock<IProcessMonitorService>();
            monitor.Setup(x => x.GetRunningProcessesAsync()).ReturnsAsync(new[] { Process(1).Process });
            var programs = new RunningPrograms(monitor.Object, new ManualTimeProvider());
            var changes = 0;
            programs.Changed += (_, _) => changes++;

            await programs.RefreshAsync();

            Assert.Equal(1, Assert.Single(programs.Running).ProcessId);
            Assert.Equal(1, changes);
            monitor.Verify(x => x.GetRunningProcessesAsync(), Times.Once);
        }

        [Fact]
        public void MonitoringTurnedBackOn_ReadsTheListAgain_OnceItIsReady()
        {
            var monitor = new Mock<IProcessMonitorService>();
            monitor.Setup(x => x.GetRunningProcessesAsync()).ReturnsAsync(new[] { Process(1).Process });
            var programs = new RunningPrograms(monitor.Object, new ManualTimeProvider());
            void Status(bool on, string? message = null) => monitor.Raise(
                x => x.MonitoringStatusChanged += null, monitor.Object, new MonitoringStatusEventArgs(on, on, false, message));

            // While starting, the monitor reports how it watches before it has listed the programs.
            Status(true, "WMI monitoring started successfully");
            monitor.Verify(x => x.GetRunningProcessesAsync(), Times.Never);

            Status(true);
            Status(true);
            monitor.Verify(x => x.GetRunningProcessesAsync(), Times.Once);
            Assert.Single(programs.Running);

            Status(false);
            Status(true);
            monitor.Verify(x => x.GetRunningProcessesAsync(), Times.Exactly(2));
        }

        [Fact]
        public void StartsAndStops_UpdateTheList_InOneGroupedNotice()
        {
            var monitor = new Mock<IProcessMonitorService>();
            var clock = new ManualTimeProvider();
            var programs = new RunningPrograms(monitor.Object, clock);
            var changes = 0;
            programs.Changed += (_, _) => changes++;

            monitor.Raise(x => x.ProcessStarted += null, monitor.Object, Process(1));
            monitor.Raise(x => x.ProcessStarted += null, monitor.Object, Process(2));
            monitor.Raise(x => x.ProcessStopped += null, monitor.Object, Process(1));
            var before = changes;
            clock.Advance(TimeSpan.FromMilliseconds(250));

            Assert.Equal(0, before);
            Assert.Equal(1, changes);
            Assert.Equal(2, Assert.Single(programs.Running).ProcessId);

            monitor.Raise(x => x.ProcessStopped += null, monitor.Object, Process(2));
            clock.Advance(TimeSpan.FromMilliseconds(250));

            Assert.Equal(2, changes);
            Assert.Empty(programs.Running);
            monitor.Verify(x => x.GetRunningProcessesAsync(), Times.Never);
        }
    }
}
