// The wake-up measurement is adapted from Stutter Guard, src/DpcTweaker.Core/Interrupts/CoreBenchmark.cs at commit 225a208
// (https://github.com/Kareem-Shabaka/stutter-guard), Copyright (C) 2026 Kareem Shabaka, GNU GPL version 3 or later.
// Changed for ThreadPilot in December 2026: median only, only settings of its own thread are touched, no speed test and no score.
// See THIRD_PARTY_NOTICES.md.
namespace ThreadPilot.Services
{
    using System;
    using System.Collections.Generic;
    using System.Diagnostics;
    using System.Linq;
    using System.Runtime.InteropServices;
    using System.Threading;
    using System.Threading.Tasks;
    using ThreadPilot.Helpers;
    using ThreadPilot.Models;

    /// <summary>
    /// Measures the cores the suggested layout can use, in two rounds: a driver trace at idle, then timer wake-ups on each
    /// core. Affinity, priority and power throttling are set on the measuring thread only and end with it.
    /// </summary>
    public sealed class CoreLatencyMeter : ICoreLatencyMeter
    {
        internal const int Rounds = 2;

        private const int WarmUpSamples = 50;
        private const int SamplesPerCore = 600;
        private const uint CreateHighResolution = 0x2;
        private const uint TimerModifyState = 0x0002;
        private const uint Synchronize = 0x00100000;
        private const int PriorityTimeCritical = 15;
        private const int ThreadPowerThrottling = 3;
        private const uint ThrottleExecutionSpeed = 0x1;

        private static readonly TimeSpan TraceDuration = TimeSpan.FromSeconds(5);

        private readonly IDriverInterruptTracer tracer;
        private readonly IInterruptDiagnosticsService diagnostics;

        public CoreLatencyMeter(IDriverInterruptTracer tracer, IInterruptDiagnosticsService diagnostics)
        {
            this.tracer = tracer;
            this.diagnostics = diagnostics;
        }

        public async Task<CoreMeasurement> MeasureAsync(CpuTopologySnapshot topology, ulong gameMask, CancellationToken cancellationToken = default)
        {
            var cpus = InterruptPolicy.LayoutCandidates(topology, gameMask);
            var devices = await this.diagnostics.GetDevicesAsync(cancellationToken).ConfigureAwait(false);
            var rounds = new List<CoreRound>();
            for (var round = 0; round < Rounds; round++)
            {
                var trace = await this.tracer.TraceAsync(TraceDuration, cancellationToken).ConfigureAwait(false);
                cancellationToken.ThrowIfCancellationRequested();
                if (trace.Error is { } error)
                {
                    return new CoreMeasurement([], error);
                }

                // The second round runs backwards, so a slow drift does not look like a difference between cores.
                var order = round % 2 == 0 ? cpus : cpus.Reverse().ToList();
                var wake = await RunOnOwnThread(() => MeasureWakeUps(order, cancellationToken)).ConfigureAwait(false);
                if (wake == null)
                {
                    return new CoreMeasurement([], UiText.Text("Msg_CoreLatencyMeter_NotAvailable", "Windows did not let ThreadPilot run on every core"));
                }

                rounds.Add(new CoreRound(InterruptPolicy.FixedLoad(topology, cpus, devices, trace), wake));
            }

            return new CoreMeasurement(rounds, null);
        }

        internal static double Median(double[] values)
        {
            Array.Sort(values);
            return values[values.Length / 2];
        }

        private static Task<T> RunOnOwnThread<T>(Func<T> work)
        {
            var completion = new TaskCompletionSource<T>(TaskCreationOptions.RunContinuationsAsynchronously);
            var thread = new Thread(() =>
            {
                try
                {
                    completion.SetResult(work());
                }
                catch (OperationCanceledException ex)
                {
                    completion.SetCanceled(ex.CancellationToken);
                }
                catch (Exception ex)
                {
                    completion.SetException(ex);
                }
            })
            {
                IsBackground = true,
                Name = "ThreadPilot core measurement",
            };
            thread.Start();
            return completion.Task;
        }

        /// <summary>Median lateness in microseconds of a 1 ms high-resolution timer on each CPU, or null when a CPU cannot be used.</summary>
        private static Dictionary<int, double>? MeasureWakeUps(IReadOnlyList<int> cpus, CancellationToken cancellationToken)
        {
            var thread = GetCurrentThread();
            var noThrottling = new PowerThrottlingState { Version = 1, ControlMask = ThrottleExecutionSpeed };
            _ = SetThreadInformation(thread, ThreadPowerThrottling, ref noThrottling, Marshal.SizeOf<PowerThrottlingState>());
            var timer = CreateWaitableTimerExW(nint.Zero, null, CreateHighResolution, TimerModifyState | Synchronize);
            if (timer == nint.Zero)
            {
                return null;
            }

            try
            {
                _ = SetThreadPriority(thread, PriorityTimeCritical);
                var result = new Dictionary<int, double>();
                foreach (var cpu in cpus)
                {
                    if (SetThreadAffinityMask(thread, (nuint)(1UL << cpu)) == 0)
                    {
                        return null;
                    }

                    var late = new double[SamplesPerCore];
                    for (var sample = -WarmUpSamples; sample < SamplesPerCore; sample++)
                    {
                        cancellationToken.ThrowIfCancellationRequested();
                        var due = -10_000L; // 1 ms from now, in 100 ns units
                        var start = Stopwatch.GetTimestamp();
                        if (!SetWaitableTimer(timer, ref due, 0, nint.Zero, nint.Zero, false) || WaitForSingleObject(timer, 1000) != 0)
                        {
                            return null;
                        }

                        if (sample >= 0)
                        {
                            late[sample] = Math.Max(0, Stopwatch.GetElapsedTime(start).TotalMicroseconds - 1000);
                        }
                    }

                    if (GetCurrentProcessorNumber() != cpu)
                    {
                        return null;
                    }

                    result[cpu] = Median(late);
                }

                return result;
            }
            finally
            {
                _ = CloseHandle(timer);
            }
        }

        [DllImport("kernel32.dll")]
        private static extern nint GetCurrentThread();

        [DllImport("kernel32.dll")]
        private static extern uint GetCurrentProcessorNumber();

        [DllImport("kernel32.dll", SetLastError = true)]
        private static extern nuint SetThreadAffinityMask(nint thread, nuint mask);

        [DllImport("kernel32.dll", SetLastError = true)]
        [return: MarshalAs(UnmanagedType.Bool)]
        private static extern bool SetThreadPriority(nint thread, int priority);

        [DllImport("kernel32.dll", SetLastError = true)]
        [return: MarshalAs(UnmanagedType.Bool)]
        private static extern bool SetThreadInformation(nint thread, int informationClass, ref PowerThrottlingState information, int size);

        [DllImport("kernel32.dll", SetLastError = true, CharSet = CharSet.Unicode)]
        private static extern nint CreateWaitableTimerExW(nint attributes, string? name, uint flags, uint access);

        [DllImport("kernel32.dll", SetLastError = true)]
        [return: MarshalAs(UnmanagedType.Bool)]
        private static extern bool SetWaitableTimer(nint timer, ref long dueTime, int period, nint completion, nint argument, [MarshalAs(UnmanagedType.Bool)] bool resume);

        [DllImport("kernel32.dll", SetLastError = true)]
        private static extern uint WaitForSingleObject(nint handle, uint milliseconds);

        [DllImport("kernel32.dll", SetLastError = true)]
        [return: MarshalAs(UnmanagedType.Bool)]
        private static extern bool CloseHandle(nint handle);

        [StructLayout(LayoutKind.Sequential)]
        private struct PowerThrottlingState
        {
            public uint Version;
            public uint ControlMask;
            public uint StateMask;
        }
    }
}
