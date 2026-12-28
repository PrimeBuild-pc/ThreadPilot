namespace ThreadPilot.Services
{
    using System.Diagnostics;
    using System.Runtime.InteropServices;

    /// <summary>
    /// CPU usage from the cycles each processor's idle thread ran. The "% Processor Time" counter
    /// charges a whole clock tick to whatever the tick interrupts, so it misreads short bursts.
    /// </summary>
    internal sealed class ProcessorCycleSampler
    {
        private static readonly Lazy<double> CyclesPerSecond = new(MeasureCycleRate);
        private readonly object gate = new();
        private ulong[] previousIdle;
        private ulong previousTime;

        public ProcessorCycleSampler()
        {
            _ = CyclesPerSecond.Value;
            (this.previousIdle, this.previousTime) = Read();
        }

        /// <summary>Busy percentage of every logical processor since the previous call.</summary>
        public double[] Sample()
        {
            lock (this.gate)
            {
                var (idle, time) = Read();

                // Interrupt time stands still during sleep, like the cycle counters.
                var usage = Usage(this.previousIdle, idle, CyclesPerSecond.Value * (time - this.previousTime) / 1e7);
                (this.previousIdle, this.previousTime) = (idle, time);
                return usage;
            }
        }

        internal static double[] Usage(ulong[] previousIdle, ulong[] idle, double elapsedCycles) =>
            idle.Select((cycles, i) => elapsedCycles > 0 && i < previousIdle.Length && cycles >= previousIdle[i]
                ? Math.Clamp(100 * (1 - ((cycles - previousIdle[i]) / elapsedCycles)), 0, 100)
                : 0).ToArray();

        private static (ulong[] Idle, ulong Time) Read()
        {
            var idle = new List<ulong>(Environment.ProcessorCount);
            for (ushort group = 0; group < GetActiveProcessorGroupCount(); group++)
            {
                var cycles = new ulong[GetActiveProcessorCount(group)];
                var length = (uint)(cycles.Length * sizeof(ulong));
                if (!QueryIdleProcessorCycleTimeEx(group, ref length, cycles))
                {
                    throw new System.ComponentModel.Win32Exception();
                }

                idle.AddRange(cycles);
            }

            QueryUnbiasedInterruptTimePrecise(out var time);
            return (idle.ToArray(), time);
        }

        // The fastest of a few short spins: a preempted one reads low.
        private static double MeasureCycleRate()
        {
            var best = 0d;
            for (var attempt = 0; attempt < 5; attempt++)
            {
                QueryThreadCycleTime(GetCurrentThread(), out var start);
                var clock = Stopwatch.StartNew();
                while (clock.Elapsed.TotalMilliseconds < 2)
                {
                }

                QueryThreadCycleTime(GetCurrentThread(), out var end);
                best = Math.Max(best, (end - start) / clock.Elapsed.TotalSeconds);
            }

            return best;
        }

        [DllImport("kernel32.dll", SetLastError = true)]
        private static extern bool QueryIdleProcessorCycleTimeEx(ushort group, ref uint bufferLength, [Out] ulong[] cycleTimes);

        [DllImport("kernel32.dll")]
        private static extern ushort GetActiveProcessorGroupCount();

        [DllImport("kernel32.dll")]
        private static extern uint GetActiveProcessorCount(ushort group);

        [DllImport("kernel32.dll")]
        private static extern nint GetCurrentThread();

        [DllImport("kernel32.dll")]
        private static extern bool QueryThreadCycleTime(nint thread, out ulong cycles);

        [DllImport("kernelbase.dll")]
        private static extern void QueryUnbiasedInterruptTimePrecise(out ulong time);
    }
}
