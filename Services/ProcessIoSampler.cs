namespace ThreadPilot.Services
{
    using System.Buffers.Binary;
    using System.Diagnostics;
    using System.Runtime.InteropServices;
    using Microsoft.Extensions.Logging;
    using ThreadPilot.Models;

    public interface IProcessIoSampler : IDisposable
    {
        /// <summary>Turns measuring on or off. While both are off nothing runs; the last rates are kept to show on return.</summary>
        void SetActive(bool network, bool disk);

        /// <summary>Writes into each process its rates since the previous call.</summary>
        /// <returns>True when this call only took the starting point, so a rate needs another call.</returns>
        bool Apply(IReadOnlyCollection<ProcessModel> processes);
    }

    /// <summary>
    /// Per-process disk and network rates. Disk bytes come from one kernel snapshot per refresh (unlike
    /// GetProcessIoCounters, they leave out network and device I/O); network bytes from <see cref="NetworkUsageTrace"/>.
    /// </summary>
    public sealed class ProcessIoSampler(ILogger<ProcessIoSampler> logger) : IProcessIoSampler
    {
        internal const int HistoryLength = 12;

        private const int SystemFullProcessInformation = 148;
        private const int StatusInfoLengthMismatch = unchecked((int)0xC0000004);

        private static readonly TimeSpan MinimumInterval = TimeSpan.FromMilliseconds(900);

        // Something that keeps stopping the session must not make every refresh start a new one.
        private static readonly TimeSpan RestartInterval = TimeSpan.FromMinutes(1);

        private readonly object sync = new();
        private Dictionary<int, (long Created, long Read, long Written)> disk = new();
        private Dictionary<int, ProcessIo> rates = new();
        private INetworkUsageTrace? network;
        private long lastRestart;
        private bool measureDisk;
        private bool networkFailed;
        private long lastSample;
        private byte[] buffer = new byte[1024 * 1024];

        /// <summary>Gets the starter of the network trace; tests replace it.</summary>
        internal Func<INetworkUsageTrace> StartTrace { get; init; } = () => new NetworkUsageTrace();

        public void SetActive(bool network, bool disk)
        {
            lock (this.sync)
            {
                if (network && this.network == null && !this.networkFailed)
                {
                    this.StartNetwork();
                    if (this.network != null)
                    {
                        this.lastSample = 0;
                    }
                }
                else if (!network && this.network != null)
                {
                    this.network.Dispose();
                    this.network = null;
                }

                if (this.measureDisk != disk)
                {
                    this.measureDisk = disk;
                    this.lastSample = 0;
                }

                if (this.network == null && !this.measureDisk)
                {
                    this.lastSample = 0;
                    this.disk.Clear();
                }
            }
        }

        public bool Apply(IReadOnlyCollection<ProcessModel> processes)
        {
            ArgumentNullException.ThrowIfNull(processes);

            lock (this.sync)
            {
                this.RestartStoppedTrace();
                if (this.network == null && !this.measureDisk)
                {
                    return false;
                }

                var now = Stopwatch.GetTimestamp();
                var elapsed = this.lastSample == 0 ? TimeSpan.Zero : Stopwatch.GetElapsedTime(this.lastSample, now);

                // A manual refresh right after the timer would divide a few bytes by a few milliseconds.
                if (this.lastSample == 0 || elapsed >= MinimumInterval)
                {
                    this.Sample(processes, elapsed.TotalSeconds);
                    this.lastSample = now;
                }

                foreach (var process in processes)
                {
                    process.Io = this.rates.GetValueOrDefault(process.ProcessId);
                }

                return elapsed == TimeSpan.Zero;
            }
        }

        public void Dispose() => this.SetActive(network: false, disk: false);

        /// <summary>Gets the disk bytes each process has read and written since it started.</summary>
        internal Dictionary<int, (long Created, long Read, long Written)> ReadDiskCounters()
        {
            int status;
            int needed;
            while ((status = NtQuerySystemInformation(SystemFullProcessInformation, this.buffer, this.buffer.Length, out needed))
                == StatusInfoLengthMismatch)
            {
                this.buffer = new byte[Math.Max(needed, this.buffer.Length) + (64 * 1024)];
            }

            var counters = new Dictionary<int, (long, long, long)>();
            if (status < 0)
            {
                return counters;
            }

            // x64 layout: a 0x100 byte SYSTEM_PROCESS_INFORMATION, one 0x88 byte entry per thread, then
            // the extension that starts with PROCESS_DISK_COUNTERS (bytes read, bytes written).
            var offset = 0;
            while (true)
            {
                var entry = this.buffer.AsSpan(offset);
                var next = BinaryPrimitives.ReadInt32LittleEndian(entry);
                var extension = 0x100 + (BinaryPrimitives.ReadInt32LittleEndian(entry[4..]) * 0x88);
                counters[(int)BinaryPrimitives.ReadInt64LittleEndian(entry[0x50..])] = (
                    BinaryPrimitives.ReadInt64LittleEndian(entry[0x20..]),
                    BinaryPrimitives.ReadInt64LittleEndian(entry[extension..]),
                    BinaryPrimitives.ReadInt64LittleEndian(entry[(extension + 8)..]));
                if (next == 0)
                {
                    // Windows can leave disk accounting off (Server editions): every counter then stays at
                    // zero, which must read as "not measured" rather than as an idle disk.
                    return counters.Values.Any(c => c.Item2 != 0 || c.Item3 != 0) ? counters : new();
                }

                offset += next;
            }
        }

        private void StartNetwork()
        {
            try
            {
                this.network = this.StartTrace();
            }
            catch (Exception ex)
            {
                // Not retried: without rights or a free trace session it would fail on every refresh.
                this.networkFailed = true;
                logger.LogWarning(ex, "Network usage per process is not available");
            }
        }

        // Another tool can stop the session (logman stop); nothing would arrive from it again.
        private void RestartStoppedTrace()
        {
            if (this.network is not { IsRunning: false }
                || (this.lastRestart != 0 && Stopwatch.GetElapsedTime(this.lastRestart) < RestartInterval))
            {
                return;
            }

            logger.LogWarning("The network trace session was stopped outside ThreadPilot; starting it again");
            this.network.Dispose();
            this.network = null;
            this.lastRestart = Stopwatch.GetTimestamp();
            this.StartNetwork();
        }

        // With no interval yet (seconds is 0) it only takes the starting point and leaves the last rates.
        private void Sample(IReadOnlyCollection<ProcessModel> processes, double seconds)
        {
            var traffic = this.network?.Take();
            var counters = this.measureDisk ? this.ReadDiskCounters() : null;
            var next = new Dictionary<int, ProcessIo>(processes.Count);

            if (seconds > 0)
            {
                foreach (var process in processes)
                {
                    var id = process.ProcessId;
                    double? read = null, write = null, receive = null, send = null;

                    if (counters != null
                        && counters.TryGetValue(id, out var current)
                        && this.disk.TryGetValue(id, out var previous)
                        && previous.Created == current.Created)
                    {
                        read = Math.Max(0, current.Read - previous.Read) / seconds;
                        write = Math.Max(0, current.Written - previous.Written) / seconds;
                    }

                    if (traffic != null)
                    {
                        traffic.TryGetValue(id, out var bytes);
                        receive = bytes.Received / seconds;
                        send = bytes.Sent / seconds;
                    }

                    var history = this.rates.GetValueOrDefault(id)?.DiskHistory ?? [];
                    // An idle process keeps the same list, so its row is not notified and redrawn every second.
                    if (read.HasValue && !(read + write == 0 && history.Count == HistoryLength && history.All(v => v == 0)))
                    {
                        history = [.. history.TakeLast(HistoryLength - 1), read.Value + write!.Value];
                    }

                    next[id] = new ProcessIo(read, write, receive, send, history);
                }
            }

            this.disk = counters ?? new();
            if (seconds > 0)
            {
                this.rates = next;
            }
        }

        [DllImport("ntdll.dll")]
        private static extern int NtQuerySystemInformation(int informationClass, byte[] information, int length, out int returnLength);
    }
}
