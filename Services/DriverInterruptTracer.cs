namespace ThreadPilot.Services
{
    using System;
    using System.Collections.Generic;
    using System.Diagnostics;
    using System.Linq;
    using System.Runtime.InteropServices;
    using System.Threading;
    using System.Threading.Tasks;
    using Microsoft.Extensions.Logging;
    using ThreadPilot.Models;
    using ThreadPilot.Helpers;

    /// <summary>
    /// Measures ISR and DPC time per kernel driver, like LatencyMon: a private real-time kernel ETW session
    /// (system logger mode, so it never takes "NT Kernel Logger" from xperf or LatencyMon) with the interrupt and DPC flags.
    /// Raw advapi32 P/Invoke instead of the TraceEvent package: only two classic MOF events are parsed.
    /// </summary>
    public sealed class DriverInterruptTracer : IDriverInterruptTracer
    {
        internal const string SessionName = "ThreadPilot Interrupt Trace";
        internal const string UnknownDriver = "unknown";

        private const uint EventTraceFlagDpc = 0x00000020;
        private const uint EventTraceFlagInterrupt = 0x00000040;

        private static readonly Guid PerfInfoGuid = new("ce1dbfb4-137e-4da6-87b0-3f59aa102cbc");

        private readonly IInterruptDiagnosticsService diagnostics;
        private readonly ILogger<DriverInterruptTracer> logger;
        private int running;

        public DriverInterruptTracer(IInterruptDiagnosticsService diagnostics, ILogger<DriverInterruptTracer> logger)
        {
            this.diagnostics = diagnostics;
            this.logger = logger;
        }

        public async Task<DriverTraceResult> TraceAsync(TimeSpan duration, CancellationToken cancellationToken = default)
        {
            if (Interlocked.Exchange(ref this.running, 1) == 1)
            {
                return this.Fail(duration, UiText.Text("Msg_DriverInterruptTracer_ADriverTraceIsAlready", "A driver trace is already running"));
            }

            try
            {
                var modules = ReadDriverModules();
                if (modules is null)
                {
                    return this.Fail(duration, UiText.Text("Msg_DriverInterruptTracer_KernelDriverListNotReadable", "Kernel driver list not readable (administrator rights required)"));
                }

                var accumulator = new DriverLoadAccumulator(modules.Value.Bases, modules.Value.Names, Stopwatch.Frequency);
                long lost = 0;
                var error = await Task.Run(() => RunSession(accumulator, duration, cancellationToken, count => Interlocked.Exchange(ref lost, count)), CancellationToken.None).ConfigureAwait(false);
                cancellationToken.ThrowIfCancellationRequested();
                if (error is not null)
                {
                    return this.Fail(duration, error);
                }

                // Lost events would make a busy driver or CPU look quiet.
                if (Interlocked.Read(ref lost) > 0)
                {
                    return this.Fail(duration, UiText.Text("Msg_DriverInterruptTracer_LostEvents", "Windows dropped part of the trace, so its numbers would be wrong. Try again with fewer programs open"));
                }

                if (accumulator.EventCount == 0)
                {
                    return this.Fail(duration, UiText.Text("Msg_DriverInterruptTracer_TheTraceReceivedNoInterrupt", "The trace received no interrupt or DPC events"));
                }

                IReadOnlyList<InterruptDevice> devices = [];
                try
                {
                    devices = await this.diagnostics.GetDevicesAsync(cancellationToken).ConfigureAwait(false);
                }
                catch (Exception ex) when (ex is not OperationCanceledException)
                {
                    this.logger.LogWarning(ex, "Driver trace: device list not readable, drivers shown without devices");
                }

                var drivers = accumulator.Build(driver => MatchDevices(driver, devices));
                this.logger.LogInformation("Driver trace: {Events} events, {Drivers} drivers in {Seconds:0.#} s", accumulator.EventCount, drivers.Count, duration.TotalSeconds);
                return new DriverTraceResult(duration, drivers, null);
            }
            finally
            {
                Volatile.Write(ref this.running, 0);
            }
        }

        /// <summary>Finds the driver whose image contains <paramref name="address"/>; <paramref name="sortedBases"/> ascending, next base is the upper bound.</summary>
        internal static string FindModule(ulong address, ulong[] sortedBases, string[] names)
        {
            var index = Array.BinarySearch(sortedBases, address);
            if (index < 0)
            {
                index = ~index - 1;
            }

            return index >= 0 ? names[index] : UnknownDriver;
        }

        internal static IReadOnlyList<string> MatchDevices(string driver, IReadOnlyList<InterruptDevice> devices) =>
            devices.Where(d => !string.IsNullOrEmpty(d.Service) && string.Equals(d.Service + ".sys", driver, StringComparison.OrdinalIgnoreCase))
                .Select(d => d.InstanceId)
                .ToList();

        private static string? RunSession(DriverLoadAccumulator accumulator, TimeSpan duration, CancellationToken cancellationToken, Action<long> lost)
        {
            nint callback;
            unsafe
            {
                callback = (nint)(delegate* unmanaged<byte*, void>)&OnEvent;
            }

            return KernelTraceSession.Run(SessionName, EventTraceFlagInterrupt | EventTraceFlagDpc, callback, accumulator, duration, cancellationToken, lost);
        }

        /// <summary>EVENT_RECORD callback on the ProcessTrace thread. Must not throw.</summary>
        [UnmanagedCallersOnly]
        private static unsafe void OnEvent(byte* record)
        {
            // EVENT_RECORD (x64): TimeStamp 16, ProviderId 24, Opcode 45, ProcessorNumber 80, UserDataLength 86, UserData 96, UserContext 104
            if (*(Guid*)(record + 24) != PerfInfoGuid || *(ushort*)(record + 86) < 16)
            {
                return;
            }

            var opcode = record[45];
            var isr = opcode is 67 or 50;            // ISR, ISR-MSI
            if (!isr && opcode is not (66 or 68 or 69)) // ThreadDPC, DPC, TimerDPC
            {
                return;
            }

            var data = *(byte**)(record + 96);
            var initialTime = *(long*)data;
            var routine = *(ulong*)(data + 8);
            var accumulator = (DriverLoadAccumulator)GCHandle.FromIntPtr(*(nint*)(record + 104)).Target!;
            accumulator.Add(isr, routine, record[80], *(long*)(record + 16) - initialTime);
        }

        internal static (ulong[] Bases, string[] Names)? ReadDriverModules()
        {
            // Windows 11 24H2+ hides kernel addresses from processes without SeDebugPrivilege enabled.
            var debugMode = false;
            try
            {
                Process.EnterDebugMode();
                debugMode = true;
            }
            catch (Exception)
            {
                // not admin: EnumDeviceDrivers below returns zero bases
            }

            try
            {
                if (!EnumDeviceDrivers(null, 0, out var needed) || needed == 0)
                {
                    return null;
                }

                var bases = new nint[needed / nint.Size];
                if (!EnumDeviceDrivers(bases, needed, out _))
                {
                    return null;
                }

                var name = new char[260];
                var modules = bases
                    .Where(b => b != nint.Zero)
                    .Select(b => (Base: (ulong)b, Name: GetDeviceDriverBaseNameW(b, name, (uint)name.Length) is var length and > 0 ? new string(name, 0, (int)length) : UnknownDriver))
                    .OrderBy(m => m.Base)
                    .ToArray();
                return modules.Length == 0 ? null : (modules.Select(m => m.Base).ToArray(), modules.Select(m => m.Name).ToArray());
            }
            finally
            {
                if (debugMode)
                {
                    Process.LeaveDebugMode();
                }
            }
        }

        private DriverTraceResult Fail(TimeSpan duration, string error)
        {
            this.logger.LogWarning("Driver trace: {Error}", error);
            return new DriverTraceResult(duration, [], error);
        }

        [DllImport("psapi.dll", SetLastError = true)]
        private static extern bool EnumDeviceDrivers([Out] nint[]? imageBases, uint size, out uint needed);

        [DllImport("psapi.dll", CharSet = CharSet.Unicode)]
        private static extern uint GetDeviceDriverBaseNameW(nint imageBase, [Out] char[] baseName, uint size);
    }

    /// <summary>Per-driver ISR/DPC totals; fed by one thread, read after it ends.</summary>
    internal sealed class DriverLoadAccumulator
    {
        private readonly ulong[] bases;
        private readonly string[] names;
        private readonly double ticksPerMillisecond;
        private readonly Dictionary<string, Stats> stats = new(StringComparer.OrdinalIgnoreCase);

        public DriverLoadAccumulator(ulong[] sortedBases, string[] names, long ticksPerSecond)
        {
            this.bases = sortedBases;
            this.names = names;
            this.ticksPerMillisecond = ticksPerSecond / 1000.0;
        }

        public long EventCount { get; private set; }

        public void Add(bool isr, ulong routine, int cpu, long elapsedTicks)
        {
            var driver = DriverInterruptTracer.FindModule(routine, this.bases, this.names);
            if (!this.stats.TryGetValue(driver, out var s))
            {
                s = new Stats();
                this.stats[driver] = s;
            }

            elapsedTicks = Math.Max(0, elapsedTicks);
            if (isr)
            {
                s.IsrCount++;
                s.IsrTicks += elapsedTicks;
                s.MaxIsrTicks = Math.Max(s.MaxIsrTicks, elapsedTicks);
            }
            else
            {
                s.DpcCount++;
                s.DpcTicks += elapsedTicks;
                s.MaxDpcTicks = Math.Max(s.MaxDpcTicks, elapsedTicks);
            }

            s.CpuTicks[cpu & 0xFF] += elapsedTicks;
            s.CpuEvents[cpu & 0xFF]++;
            this.EventCount++;
        }

        /// <summary>Drivers sorted by total ISR+DPC time, highest first.</summary>
        public IReadOnlyList<DriverInterruptLoad> Build(Func<string, IReadOnlyList<string>> instanceIds) =>
            this.stats
                .OrderByDescending(p => p.Value.IsrTicks + p.Value.DpcTicks)
                .ThenBy(p => p.Key, StringComparer.OrdinalIgnoreCase)
                .Select(p => new DriverInterruptLoad(
                    p.Key,
                    instanceIds(p.Key),
                    p.Value.IsrCount,
                    p.Value.DpcCount,
                    p.Value.IsrTicks / this.ticksPerMillisecond,
                    p.Value.DpcTicks / this.ticksPerMillisecond,
                    p.Value.MaxIsrTicks * 1000.0 / this.ticksPerMillisecond,
                    p.Value.MaxDpcTicks * 1000.0 / this.ticksPerMillisecond,
                    BusiestCpu(p.Value),
                    Enumerable.Range(0, p.Value.CpuTicks.Length)
                        .Where(cpu => p.Value.CpuEvents[cpu] > 0)
                        .ToDictionary(cpu => cpu, cpu => p.Value.CpuTicks[cpu] / this.ticksPerMillisecond)))
                .ToList();

        // The event count is added so zero-length events still count.
        private static int BusiestCpu(Stats stats) =>
            Enumerable.Range(0, stats.CpuTicks.Length).MaxBy(cpu => stats.CpuTicks[cpu] + stats.CpuEvents[cpu]);

        private sealed class Stats
        {
            public long IsrCount;
            public long DpcCount;
            public long IsrTicks;
            public long DpcTicks;
            public long MaxIsrTicks;
            public long MaxDpcTicks;
            public readonly long[] CpuTicks = new long[256];
            public readonly long[] CpuEvents = new long[256];
        }
    }
}
