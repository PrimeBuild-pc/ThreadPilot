namespace ThreadPilot.Services
{
    using System;
    using System.Runtime.InteropServices;
    using System.Threading;
    using ThreadPilot.Helpers;

    /// <summary>
    /// A private real-time kernel ETW session (system logger mode, so it never takes "NT Kernel Logger" from xperf or
    /// LatencyMon). Raw advapi32 P/Invoke instead of the TraceEvent package: only a few classic MOF events are parsed.
    /// </summary>
    internal static class KernelTraceSession
    {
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

        // Blocks until the duration ends or stop is cancelled. The callback gets state as EVENT_RECORD.UserContext.
        // Returns a message for the user when the session cannot start. lost gets the events and buffers ETW dropped.
        internal static string? Run(string sessionName, uint flags, nint callback, object state, TimeSpan duration, CancellationToken stop, Action<long>? lost = null)
        {
            StopSession(sessionName); // a session left behind by a crash keeps the name busy

            var properties = NewProperties(flags);
            ulong processHandle = InvalidProcessTraceHandle;
            var stateHandle = GCHandle.Alloc(state);
            var loggerName = Marshal.StringToHGlobalUni(sessionName);
            Thread? processThread = null;
            var started = false;
            try
            {
                var status = StartTraceW(out _, sessionName, properties);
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
                    Context = GCHandle.ToIntPtr(stateHandle),
                };
                logfile.EventRecordCallback = callback;

                processHandle = OpenTraceW(ref logfile);
                if (processHandle == InvalidProcessTraceHandle)
                {
                    return UiText.Text("Msg_DriverInterruptTracer_TheKernelTraceCouldNot", "The kernel trace could not be opened (error {0})", Marshal.GetLastWin32Error());
                }

                var handle = processHandle;
                processThread = new Thread(() => _ = ProcessTrace([handle], 1, nint.Zero, nint.Zero)) { IsBackground = true, Name = sessionName };
                processThread.Start();

                stop.WaitHandle.WaitOne(duration);
                return null;
            }
            finally
            {
                if (started)
                {
                    var dropped = StopSession(sessionName); // flushes the last buffers, then ProcessTrace returns
                    lost?.Invoke(dropped);
                }

                processThread?.Join(TimeSpan.FromSeconds(5));
                if (processHandle != InvalidProcessTraceHandle)
                {
                    _ = CloseTrace(processHandle);
                    processThread?.Join(TimeSpan.FromSeconds(2));
                }

                Marshal.FreeHGlobal(properties);
                Marshal.FreeHGlobal(loggerName);
                // shortcut: a ProcessTrace thread stuck past both joins keeps the state alive (small leak), never a use-after-free
                if (processThread is null || !processThread.IsAlive)
                {
                    stateHandle.Free();
                }
            }
        }

        // Returns EventsLost + RealTimeBuffersLost of the stopped session.
        private static long StopSession(string sessionName)
        {
            var properties = NewProperties(0);
            try
            {
                return ControlTraceW(0, sessionName, properties, ControlTraceStop) == 0
                    ? (long)Marshal.ReadInt32(properties, 88) + Marshal.ReadInt32(properties, 100)
                    : 0;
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
            Marshal.WriteInt32(buffer, 56, 512);                        // MaximumBuffers: context switches are frequent
            Marshal.WriteInt32(buffer, 64, unchecked((int)(EventTraceRealTimeMode | EventTraceSystemLoggerMode)));
            Marshal.WriteInt32(buffer, 68, 1);                          // FlushTimer, seconds
            Marshal.WriteInt32(buffer, 72, unchecked((int)enableFlags));
            Marshal.WriteInt32(buffer, 116, PropertiesSize);            // LoggerNameOffset
            return buffer;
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
}
