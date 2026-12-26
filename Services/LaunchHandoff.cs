namespace ThreadPilot.Services
{
    using System;
    using System.Diagnostics;
    using System.Linq;
    using System.Threading;
    using ThreadPilot.Cli.Protocol;

    public enum ElevatedStartResult
    {
        Started,

        /// <summary>The user answered No to the UAC prompt.</summary>
        Declined,

        Failed,
    }

    internal enum LaunchHandoffResult
    {
        /// <summary>ThreadPilot was already running: its window was brought to the front, or a tray start had nothing to do.</summary>
        HandedToRunningInstance,

        /// <summary>ThreadPilot is running but did not take the request (another user's copy, or an older version).</summary>
        RunningInstanceUnreachable,

        StartedByTask,

        StartedWithUac,

        Declined,

        Failed,

        /// <summary>A logon start without a usable launch task: never worth a UAC prompt.</summary>
        SkippedAutostart,
    }

    /// <summary>
    /// What a non-elevated ThreadPilot.exe does before it exits: hand over to the running copy, else start an elevated one
    /// through the launch task, else with a UAC prompt. Exit code 0 of schtasks only means the request was accepted, so a
    /// task start counts only once the new instance is really there.
    /// </summary>
    internal sealed class LaunchHandoff
    {
        internal static readonly TimeSpan PollInterval = TimeSpan.FromMilliseconds(100);

        /// <summary>How long a running or just started copy gets to accept "show your window".</summary>
        internal static readonly TimeSpan ShowTimeout = TimeSpan.FromSeconds(3);

        /// <summary>After this, a task start with no other ThreadPilot process at all has failed: stop waiting.</summary>
        internal static readonly TimeSpan ProcessTimeout = TimeSpan.FromSeconds(5);

        /// <summary>Limit for a new process to become a running instance (slow disk, antivirus scan).</summary>
        internal static readonly TimeSpan StartTimeout = TimeSpan.FromSeconds(15);

        /// <summary>Gets whether an elevated instance is running.</summary>
        public Func<bool> IsRunning { get; init; } = AppInstance.IsRunning;

        /// <summary>Gets the request to the running instance to show its window; false when it cannot be reached.</summary>
        public Func<bool> SendShow { get; init; } = () => ShowWindowSignal.TrySend();

        /// <summary>Gets whether any other ThreadPilot process exists, ready or not.</summary>
        public Func<bool> OtherProcessExists { get; init; } = AnotherProcessExists;

        /// <summary>Gets the launch task start; true when Task Scheduler accepted it.</summary>
        public required Func<bool> RunTask { get; init; }

        public required Func<ElevatedStartResult> StartWithUac { get; init; }

        /// <summary>Gets the step that asks the task's instance to stay in the tray: the task takes no arguments.</summary>
        public Action RequestTray { get; init; } = CliStartMarker.Write;

        public Action ClearTrayRequest { get; init; } = CliStartMarker.Remove;

        public Action<TimeSpan> Sleep { get; init; } = Thread.Sleep;

        public LaunchHandoffResult Run(bool startMinimized, bool isAutostart)
        {
            var showWindow = !startMinimized && !isAutostart;
            if (this.IsRunning())
            {
                if (!showWindow || this.WaitFor(this.SendShow, ShowTimeout, this.IsRunning))
                {
                    return LaunchHandoffResult.HandedToRunningInstance;
                }

                if (this.IsRunning())
                {
                    return LaunchHandoffResult.RunningInstanceUnreachable;
                }

                // It was closing: start a new one.
            }

            if (this.TryStartByTask(startMinimized))
            {
                if (showWindow)
                {
                    // Task Scheduler starts programs without the right to take the foreground; this passes ours on.
                    this.WaitFor(this.SendShow, ShowTimeout, this.IsRunning);
                }

                return LaunchHandoffResult.StartedByTask;
            }

            if (isAutostart)
            {
                return LaunchHandoffResult.SkippedAutostart;
            }

            return this.StartWithUac() switch
            {
                ElevatedStartResult.Started => LaunchHandoffResult.StartedWithUac,
                ElevatedStartResult.Declined => LaunchHandoffResult.Declined,
                _ => LaunchHandoffResult.Failed,
            };
        }

        private static bool AnotherProcessExists()
        {
            using var current = Process.GetCurrentProcess();
            var processes = Process.GetProcessesByName(current.ProcessName);
            var found = processes.Any(process => process.Id != current.Id);
            foreach (var process in processes)
            {
                process.Dispose();
            }

            return found;
        }

        private bool TryStartByTask(bool startMinimized)
        {
            if (startMinimized)
            {
                this.RequestTray();
            }

            try
            {
                return this.RunTask()
                    && (this.WaitFor(this.IsRunning, ProcessTimeout)
                        || this.WaitFor(this.IsRunning, StartTimeout - ProcessTimeout, this.OtherProcessExists));
            }
            finally
            {
                if (startMinimized)
                {
                    this.ClearTrayRequest();
                }
            }
        }

        /// <summary>Polls until done (true), or until the time is over or keepWaiting says no (false).</summary>
        private bool WaitFor(Func<bool> done, TimeSpan timeout, Func<bool>? keepWaiting = null)
        {
            for (var waited = TimeSpan.Zero; ; waited += PollInterval)
            {
                if (done())
                {
                    return true;
                }

                if (waited >= timeout || keepWaiting?.Invoke() == false)
                {
                    return false;
                }

                this.Sleep(PollInterval);
            }
        }
    }
}
