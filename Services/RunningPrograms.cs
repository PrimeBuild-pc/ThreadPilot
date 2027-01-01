namespace ThreadPilot.Services
{
    using System;
    using System.Collections.Generic;
    using System.Linq;
    using System.Threading;
    using System.Threading.Tasks;
    using Microsoft.Extensions.Logging;
    using ThreadPilot.Models;

    /// <summary>The programs open now, kept up to date by the monitor's events while it runs.</summary>
    public interface IRunningPrograms
    {
        IReadOnlyList<ProcessModel> Running { get; }

        /// <summary>Raised on any thread; starts and stops close together give one notice.</summary>
        event EventHandler? Changed;

        /// <summary>Reads the whole list: needed once, and whenever monitoring is off.</summary>
        Task RefreshAsync();
    }

    public sealed class RunningPrograms : IRunningPrograms, IDisposable
    {
        private static readonly TimeSpan NoticeDelay = TimeSpan.FromMilliseconds(250);

        private readonly IProcessMonitorService monitor;
        private readonly ILogger<RunningPrograms>? logger;
        private readonly ITimer noticeTimer;
        private readonly object gate = new();
        private readonly Dictionary<int, ProcessModel> running = new();
        private bool noticePending;
        private bool monitoring;
        private int events;

        public RunningPrograms(IProcessMonitorService monitor, TimeProvider timeProvider, ILogger<RunningPrograms>? logger = null)
        {
            this.monitor = monitor;
            this.logger = logger;
            this.monitoring = monitor.IsMonitoring;
            this.noticeTimer = timeProvider.CreateTimer(_ => this.Notify(), null, Timeout.InfiniteTimeSpan, Timeout.InfiniteTimeSpan);
            monitor.ProcessStarted += this.OnProcessStarted;
            monitor.ProcessStopped += this.OnProcessStopped;
            monitor.MonitoringStatusChanged += this.OnMonitoringStatusChanged;
        }

        public event EventHandler? Changed;

        public IReadOnlyList<ProcessModel> Running
        {
            get
            {
                lock (this.gate)
                {
                    return this.running.Values.ToArray();
                }
            }
        }

        public async Task RefreshAsync()
        {
            while (true)
            {
                int before;
                lock (this.gate)
                {
                    before = this.events;
                }

                // While monitoring this is the monitor's own list: Windows is not asked again.
                var processes = (await this.monitor.GetRunningProcessesAsync().ConfigureAwait(false)).ToList();
                lock (this.gate)
                {
                    // A start or stop reported meanwhile may be missing from what was read.
                    if (before != this.events)
                    {
                        continue;
                    }

                    this.running.Clear();
                    foreach (var process in processes)
                    {
                        this.running[process.ProcessId] = process;
                    }
                }

                this.Notify();
                return;
            }
        }

        public void Dispose()
        {
            this.monitor.ProcessStarted -= this.OnProcessStarted;
            this.monitor.ProcessStopped -= this.OnProcessStopped;
            this.monitor.MonitoringStatusChanged -= this.OnMonitoringStatusChanged;
            this.noticeTimer.Dispose();
        }

        private void OnProcessStarted(object? sender, ProcessEventArgs e)
        {
            lock (this.gate)
            {
                this.running[e.Process.ProcessId] = e.Process;
                this.Schedule();
            }
        }

        private void OnProcessStopped(object? sender, ProcessEventArgs e)
        {
            lock (this.gate)
            {
                this.running.Remove(e.Process.ProcessId);
                this.Schedule();
            }
        }

        // After a recovery or a resume the monitor reports a new list, not one event per program; nor is there one for what
        // opened while it was off. Starting, it reports with a message how it watches before its list is ready.
        private void OnMonitoringStatusChanged(object? sender, MonitoringStatusEventArgs e)
        {
            var turnedOn = e.IsMonitoring && e.StatusMessage == null && !this.monitoring;
            this.monitoring = e.IsMonitoring && (this.monitoring || turnedOn);
            if (e.SnapshotRefreshed || turnedOn)
            {
                TaskSafety.FireAndForget(this.RefreshAsync(), ex => this.logger?.LogWarning(ex, "Could not list the running programs"));
            }
        }

        // Not restarted by later events: a busy PC must not postpone the notice forever.
        private void Schedule()
        {
            this.events++;
            if (!this.noticePending)
            {
                this.noticePending = true;
                this.noticeTimer.Change(NoticeDelay, Timeout.InfiniteTimeSpan);
            }
        }

        private void Notify()
        {
            lock (this.gate)
            {
                this.noticePending = false;
            }

            this.Changed?.Invoke(this, EventArgs.Empty);
        }
    }
}
