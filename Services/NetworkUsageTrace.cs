namespace ThreadPilot.Services
{
    using System.Buffers.Binary;
    using System.ComponentModel;
    using System.Runtime.InteropServices;

    internal interface INetworkUsageTrace : IDisposable
    {
        /// <summary>Gets a value indicating whether events still arrive; false once the session was stopped from outside.</summary>
        bool IsRunning { get; }

        /// <summary>Returns the bytes of each process since the previous call, and starts counting again.</summary>
        Dictionary<int, (long Received, long Sent)> Take();
    }

    /// <summary>
    /// Counts the bytes each process sends and receives, from the events of the Windows kernel network provider.
    /// The trace session exists only between construction and <see cref="Dispose"/>. It needs administrator rights.
    /// </summary>
    internal sealed unsafe class NetworkUsageTrace : INetworkUsageTrace
    {
        private const string SessionName = "ThreadPilot-Network";
        private const int PropertiesSize = 120;
        private const int LogFileSize = 448;
        private const uint RealTimeMode = 0x100;
        private const uint ProcessTraceModes = 0x100 | 0x10000000; // real time, event records
        private const ulong Ipv4AndIpv6Keywords = 0x10 | 0x20;

        private static readonly Guid KernelNetworkProvider = new("7dd42a49-5329-4832-8dfd-43d979153a88");

        private readonly object sync = new();
        private readonly EventRecordCallback callback;
        private readonly IntPtr sessionName;
        private readonly ulong session;
        private readonly ulong consumer;
        private readonly Thread thread;
        private Dictionary<int, (long Received, long Sent)> totals = new();

        internal NetworkUsageTrace()
        {
            // A session outlives a process that was killed, so an old one is closed first.
            ControlSession(0, stop: true);

            var properties = CreateProperties();
            try
            {
                Check(StartTraceW(out this.session, SessionName, properties));
            }
            finally
            {
                Marshal.FreeHGlobal(properties);
            }

            this.callback = this.OnEvent;
            this.sessionName = Marshal.StringToHGlobalUni(SessionName);
            var logFile = Marshal.AllocHGlobal(LogFileSize);
            try
            {
                Check(EnableTraceEx2(this.session, KernelNetworkProvider, 1, 4, Ipv4AndIpv6Keywords, 0, 0, IntPtr.Zero));

                new Span<byte>((void*)logFile, LogFileSize).Clear();
                Marshal.WriteIntPtr(logFile, 8, this.sessionName);
                Marshal.WriteInt32(logFile, 28, unchecked((int)ProcessTraceModes));
                Marshal.WriteIntPtr(logFile, 424, Marshal.GetFunctionPointerForDelegate(this.callback));
                this.consumer = OpenTraceW(logFile);
                if (this.consumer == ulong.MaxValue)
                {
                    throw new Win32Exception();
                }
            }
            catch
            {
                ControlSession(this.session, stop: true);
                Marshal.FreeHGlobal(this.sessionName);
                throw;
            }
            finally
            {
                Marshal.FreeHGlobal(logFile);
            }

            this.thread = new Thread(this.Consume)
            {
                IsBackground = true,
                Name = SessionName,
            };
            this.thread.Start();
        }

        [UnmanagedFunctionPointer(CallingConvention.Winapi)]
        private delegate void EventRecordCallback(byte* record);

        // The consumer thread returns from ProcessTrace only when the session or the consumer is closed.
        public bool IsRunning => this.thread.IsAlive;

        public Dictionary<int, (long Received, long Sent)> Take()
        {
            // The session flushes once a second on its own clock: without this, a one second sample
            // gets zero or two of those flushes and the rate flickers.
            this.Flush();
            Thread.Sleep(50);

            lock (this.sync)
            {
                var taken = this.totals;
                this.totals = new(taken.Count);
                return taken;
            }
        }

        public void Dispose()
        {
            ControlSession(this.session, stop: true);
            _ = CloseTrace(this.consumer);

            // The callback stays referenced until the consumer thread is done with it.
            this.thread.Join(TimeSpan.FromSeconds(3));
            Marshal.FreeHGlobal(this.sessionName);
            GC.KeepAlive(this.callback);
        }

        private void Flush()
        {
            var properties = CreateProperties();
            try
            {
                _ = ControlTraceW(this.session, null, properties, 3); // EVENT_TRACE_CONTROL_FLUSH
            }
            finally
            {
                Marshal.FreeHGlobal(properties);
            }
        }

        /// <summary>Reads one data event: process id, byte count, then destination and source address.</summary>
        internal static bool TryRead(int eventId, ReadOnlySpan<byte> data, out int processId, out long bytes, out bool sent)
        {
            processId = 0;
            bytes = 0;
            sent = eventId is 10 or 26 or 42 or 58; // TCP and UDP, IPv4 and IPv6
            var ipv6 = eventId is 26 or 27 or 58 or 59;
            if (!sent && eventId is not (11 or 27 or 43 or 59))
            {
                return false;
            }

            var addressLength = ipv6 ? 16 : 4;
            if (data.Length < 8 + addressLength)
            {
                return false;
            }

            // Traffic that never leaves the computer is not network usage.
            if (new System.Net.IPAddress(data.Slice(8, addressLength)) is var address
                && System.Net.IPAddress.IsLoopback(address))
            {
                return false;
            }

            processId = BinaryPrimitives.ReadInt32LittleEndian(data);
            bytes = BinaryPrimitives.ReadUInt32LittleEndian(data[4..]);
            return true;
        }

        // Blocks until the trace is closed.
        private void Consume()
        {
            var handle = this.consumer;
            _ = ProcessTrace(&handle, 1, IntPtr.Zero, IntPtr.Zero);
        }

        private void OnEvent(byte* record)
        {
            // EVENT_RECORD: descriptor id at 40, data length at 86, data pointer at 96.
            var data = new ReadOnlySpan<byte>(*(byte**)(record + 96), *(ushort*)(record + 86));
            if (!TryRead(*(ushort*)(record + 40), data, out var processId, out var bytes, out var sent))
            {
                return;
            }

            lock (this.sync)
            {
                this.totals.TryGetValue(processId, out var total);
                this.totals[processId] = sent ? (total.Received, total.Sent + bytes) : (total.Received + bytes, total.Sent);
            }
        }

        private static IntPtr CreateProperties()
        {
            const int Size = PropertiesSize + 1024;
            var properties = Marshal.AllocHGlobal(Size);
            new Span<byte>((void*)properties, Size).Clear();
            Marshal.WriteInt32(properties, 0, Size);
            Marshal.WriteInt32(properties, 40, 1); // QPC timestamps
            Marshal.WriteInt32(properties, 44, 0x20000); // WNODE_FLAG_TRACED_GUID
            Marshal.WriteInt32(properties, 48, 64); // buffer size, KB
            Marshal.WriteInt32(properties, 56, 32); // maximum buffers
            Marshal.WriteInt32(properties, 64, unchecked((int)RealTimeMode));
            Marshal.WriteInt32(properties, 68, 1); // flush every second
            Marshal.WriteInt32(properties, 116, PropertiesSize);
            return properties;
        }

        private static void ControlSession(ulong handle, bool stop)
        {
            var properties = CreateProperties();
            try
            {
                _ = ControlTraceW(handle, handle == 0 ? SessionName : null, properties, stop ? 1u : 0u);
            }
            finally
            {
                Marshal.FreeHGlobal(properties);
            }
        }

        private static void Check(int error)
        {
            if (error != 0)
            {
                throw new Win32Exception(error);
            }
        }

        [DllImport("advapi32.dll", CharSet = CharSet.Unicode)]
        private static extern int StartTraceW(out ulong session, string name, IntPtr properties);

        [DllImport("advapi32.dll", CharSet = CharSet.Unicode)]
        private static extern int ControlTraceW(ulong session, string? name, IntPtr properties, uint code);

        [DllImport("advapi32.dll")]
        private static extern int EnableTraceEx2(
            ulong session, in Guid provider, uint code, byte level, ulong anyKeyword, ulong allKeyword, uint timeout, IntPtr parameters);

        [DllImport("advapi32.dll", SetLastError = true)]
        private static extern ulong OpenTraceW(IntPtr logFile);

        [DllImport("advapi32.dll")]
        private static extern int ProcessTrace(ulong* handles, uint count, IntPtr start, IntPtr end);

        [DllImport("advapi32.dll")]
        private static extern int CloseTrace(ulong handle);
    }
}
