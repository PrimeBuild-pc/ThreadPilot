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
        private const uint EventTraceRealTimeMode = 0x00000100;
        private const uint EventTraceSystemLoggerMode = 0x02000000;
        private const uint WnodeFlagTracedGuid = 0x00020000;
        private const uint ProcessTraceModeRealTime = 0x00000100;
        private const uint ProcessTraceModeRawTimestamp = 0x00001000;
        private const uint ProcessTraceModeEventRecord = 0x10000000;
        private const uint ControlTraceStop = 1;
        private const int PropertiesSize = 120;   // sizeof(EVENT_TRACE_PROPERTIES) on x64
        private const int PropertiesBufferSize = PropertiesSize + 1024;
        private const int ErrorAccessDenied = 5;
        private const int ErrorNoSystemResources = 1450;
        private const ulong InvalidProcessTraceHandle = ulong.MaxValue;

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
                var error = await Task.Run(() => RunSession(accumulator, duration, cancellationToken), CancellationToken.None).ConfigureAwait(false);
                if (error is not null)
                {
                    return this.Fail(duration, error);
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

        private static string? RunSession(DriverLoadAccumulator accumulator, TimeSpan duration, CancellationToken cancellationToken)
        {
            StopSession(); // a session left behind by a crash keeps the name busy

            var properties = NewProperties(EventTraceFlagInterrupt | EventTraceFlagDpc);
            ulong processHandle = InvalidProcessTraceHandle;
            var accumulatorHandle = GCHandle.Alloc(accumulator);
            var loggerName = Marshal.StringToHGlobalUni(SessionName);
            Thread? processThread = null;
            var started = false;
            try
            {
                var status = StartTraceW(out _, SessionName, properties);
                if (status != 0)
                {
                    return status switch
                    {
                        ErrorAccessDenied => UiText.Text("Msg_DriverInterruptTracer_StartingAKernelTraceRequires", "Starting a kernel trace requires administrator rights"),
                        ErrorNoSystemResources => UiText.Text("Msg_DriverInterruptTracer_WindowsRefusedTheTraceToo", "Windows refused the trace: too many kernel trace sessions are running"),
                        _ => UiText.Text("Msg_DriverInterruptTracer_WindowsRefusedTheKernelTrace", "Windows refused the kernel trace (error {0})", status),
                    };
                }

                started = true;
                var logfile = new EventTraceLogfile
                {
                    LoggerName = loggerName,
                    ProcessTraceMode = ProcessTraceModeRealTime | ProcessTraceModeEventRecord | ProcessTraceModeRawTimestamp,
                    Context = GCHandle.ToIntPtr(accumulatorHandle),
                };
                unsafe
                {
                    logfile.EventRecordCallback = (nint)(delegate* unmanaged<byte*, void>)&OnEvent;
                }

                processHandle = OpenTraceW(ref logfile);
                if (processHandle == InvalidProcessTraceHandle)
                {
                    return UiText.Text("Msg_DriverInterruptTracer_TheKernelTraceCouldNot", "The kernel trace could not be opened (error {0})", Marshal.GetLastWin32Error());
                }

                var handle = processHandle;
                processThread = new Thread(() => _ = ProcessTrace([handle], 1, nint.Zero, nint.Zero)) { IsBackground = true, Name = "ThreadPilot driver trace" };
                processThread.Start();

                cancellationToken.WaitHandle.WaitOne(duration);
                cancellationToken.ThrowIfCancellationRequested();
                return null;
            }
            finally
            {
                if (started)
                {
                    StopSession(); // flushes the last buffers, then ProcessTrace returns
                }

                processThread?.Join(TimeSpan.FromSeconds(5));
                if (processHandle != InvalidProcessTraceHandle)
                {
                    _ = CloseTrace(processHandle);
                    processThread?.Join(TimeSpan.FromSeconds(2));
                }

                Marshal.FreeHGlobal(properties);
                Marshal.FreeHGlobal(loggerName);
                // shortcut: a ProcessTrace thread stuck past both joins keeps the accumulator alive (small leak), never a use-after-free
                if (processThread is null || !processThread.IsAlive)
                {
                    accumulatorHandle.Free();
                }
            }
        }

        private static void StopSession()
        {
            var properties = NewProperties(0);
            try
            {
                _ = ControlTraceW(0, SessionName, properties, ControlTraceStop);
            }
            finally
            {
                Marshal.FreeHGlobal(properties);
            }
        }

        private static nint NewProperties(uint enableFlags)
        {
            var buffer = Marshal.AllocHGlobal(PropertiesBufferSize);
            unsafe
            {
                new Span<byte>((void*)buffer, PropertiesBufferSize).Clear();
            }

            Marshal.WriteInt32(buffer, 0, PropertiesBufferSize);       // Wnode.BufferSize
            Marshal.StructureToPtr(Guid.NewGuid(), buffer + 24, false); // Wnode.Guid: any GUID for a system logger session
            Marshal.WriteInt32(buffer, 40, 1);                          // Wnode.ClientContext: QPC, the clock of InitialTime
            Marshal.WriteInt32(buffer, 44, unchecked((int)WnodeFlagTracedGuid));
            Marshal.WriteInt32(buffer, 48, 64);                         // BufferSize in KB
            Marshal.WriteInt32(buffer, 52, 16);                         // MinimumBuffers
            Marshal.WriteInt32(buffer, 56, 128);                        // MaximumBuffers
            Marshal.WriteInt32(buffer, 64, unchecked((int)(EventTraceRealTimeMode | EventTraceSystemLoggerMode)));
            Marshal.WriteInt32(buffer, 68, 1);                          // FlushTimer, seconds
            Marshal.WriteInt32(buffer, 72, unchecked((int)enableFlags));
            Marshal.WriteInt32(buffer, 116, PropertiesSize);            // LoggerNameOffset
            return buffer;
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

        private static (ulong[] Bases, string[] Names)? ReadDriverModules()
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

        [DllImport("advapi32.dll", CharSet = CharSet.Unicode)]
        private static extern int StartTraceW(out ulong sessionHandle, string sessionName, nint properties);

        [DllImport("advapi32.dll", CharSet = CharSet.Unicode)]
        private static extern int ControlTraceW(ulong sessionHandle, string? sessionName, nint properties, uint controlCode);

        [DllImport("advapi32.dll", SetLastError = true)]
        private static extern ulong OpenTraceW(ref EventTraceLogfile logfile);

        [DllImport("advapi32.dll")]
        private static extern int ProcessTrace(ulong[] handles, uint handleCount, nint startTime, nint endTime);

        [DllImport("advapi32.dll")]
        private static extern int CloseTrace(ulong traceHandle);

        [DllImport("psapi.dll", SetLastError = true)]
        private static extern bool EnumDeviceDrivers([Out] nint[]? imageBases, uint size, out uint needed);

        [DllImport("psapi.dll", CharSet = CharSet.Unicode)]
        private static extern uint GetDeviceDriverBaseNameW(nint imageBase, [Out] char[] baseName, uint size);

        /// <summary>EVENT_TRACE_LOGFILEW on x64 (448 bytes); only the fields OpenTrace reads for a real-time session.</summary>
        [StructLayout(LayoutKind.Explicit, Size = 448)]
        private struct EventTraceLogfile
        {
            [FieldOffset(8)]
            public nint LoggerName;

            [FieldOffset(28)]
            public uint ProcessTraceMode;

            [FieldOffset(424)]
            public nint EventRecordCallback;

            [FieldOffset(440)]
            public nint Context;
        }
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
            }
            else
            {
                s.DpcCount++;
                s.DpcTicks += elapsedTicks;
            }

            s.MaxTicks = Math.Max(s.MaxTicks, elapsedTicks);
            s.CpuTicks[cpu & 0xFF] += elapsedTicks + 1; // +1 so zero-length events still count toward the busiest CPU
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
                    p.Value.MaxTicks * 1000.0 / this.ticksPerMillisecond,
                    Array.IndexOf(p.Value.CpuTicks, p.Value.CpuTicks.Max())))
                .ToList();

        private sealed class Stats
        {
            public long IsrCount;
            public long DpcCount;
            public long IsrTicks;
            public long DpcTicks;
            public long MaxTicks;
            public readonly long[] CpuTicks = new long[256];
        }
    }
}
