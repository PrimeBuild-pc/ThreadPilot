namespace ThreadPilot.Services;

using System.Runtime.InteropServices;

// Milliseconds the game's threads could run but waited while this process had the CPU they then got.
internal sealed record ProcessWait(string Name, double Ms);

/// <summary>
/// Which processes made the game wait for the CPU during a capture, from context switches (kernel ETW).
/// Nothing runs outside a capture, and no process handle is opened.
/// </summary>
internal sealed class CpuWaitRecorder : IDisposable
{
    internal const string SessionName = "ThreadPilot Scheduling Trace";

    private const uint ProcessFlag = 0x00000001;
    private const uint ThreadFlag = 0x00000002;
    private const uint ContextSwitchFlag = 0x00000010;
    private const uint DispatcherFlag = 0x00000800; // ReadyThread
    private const uint DpcFlag = 0x00000020;
    private const uint InterruptFlag = 0x00000040;

    private const int TopCount = 5;

    private static readonly Guid ThreadGuid = new("3d6fa8d1-fe05-11d0-9dda-00c04fd7ba7c");
    private static readonly Guid PerfInfoGuid = new("ce1dbfb4-137e-4da6-87b0-3f59aa102cbc");

    private readonly CancellationTokenSource stop = new();
    private readonly CpuWaitAccumulator accumulator;
    private readonly Dictionary<int, string> names = new();
    private readonly Task<string?> session;
    private long lost;

    private CpuWaitRecorder(int gamePid)
    {
        this.accumulator = new(gamePid, System.Diagnostics.Stopwatch.Frequency);
        this.AddNames();
        this.session = Task.Factory.StartNew(() => this.Run(), TaskCreationOptions.LongRunning);
    }

    internal static CpuWaitRecorder Start(int gamePid) => new(gamePid);

    // Null when the trace could not run: that is "unknown", not "nobody".
    internal async Task<ProcessWait[]?> StopAsync()
    {
        this.stop.Cancel();
        var error = await this.session;
        if (error != null || this.accumulator.Switches == 0) return null;
        this.AddNames();
        return this.accumulator.Top(this.names, TopCount);
    }

    // For the capture's slow frames, after StopAsync returned a result. Null when there is nothing to match.
    internal StutterReport? Attribute(IReadOnlyList<CapturedFrame> frames)
    {
        var modules = DriverInterruptTracer.ReadDriverModules();
        return StutterAttribution.Analyze(frames, this.accumulator, this.names,
            routine => modules is { } m ? DriverInterruptTracer.FindModule(routine, m.Bases, m.Names) : DriverInterruptTracer.UnknownDriver,
            System.Diagnostics.Stopwatch.Frequency, this.lost);
    }

    public void Dispose() => this.stop.Cancel();

    private void AddNames()
    {
        foreach (var ((pid, _), (name, _)) in ProcessLoadRecorder.Snapshot()) this.names[pid] = name;
    }

    private string? Run()
    {
        nint callback;
        unsafe
        {
            callback = (nint)(delegate* unmanaged<byte*, void>)&OnEvent;
        }

        // A capture lasts 30 seconds; the limit only covers a recorder that was never stopped.
        return KernelTraceSession.Run(SessionName, ProcessFlag | ThreadFlag | ContextSwitchFlag | DispatcherFlag | DpcFlag | InterruptFlag,
            callback, this.accumulator, TimeSpan.FromMinutes(2), this.stop.Token, dropped => this.lost = dropped);
    }

    /// <summary>EVENT_RECORD callback on the ProcessTrace thread. Must not throw.</summary>
    [UnmanagedCallersOnly]
    private static unsafe void OnEvent(byte* record)
    {
        // EVENT_RECORD (x64): TimeStamp 16, ProviderId 24, Opcode 45, ProcessorNumber 80, UserDataLength 86, UserData 96, UserContext 104
        var provider = *(Guid*)(record + 24);
        var thread = provider == ThreadGuid;
        if (!thread && provider != PerfInfoGuid)
        {
            return;
        }

        var opcode = record[45];
        var length = *(ushort*)(record + 86);
        var data = *(byte**)(record + 96);
        // Flag 0x200 (processor index): the CPU number takes both bytes, otherwise only the first.
        var processor = (*(ushort*)(record + 4) & 0x200) != 0 ? *(ushort*)(record + 80) : record[80];
        var accumulator = (CpuWaitAccumulator)GCHandle.FromIntPtr(*(nint*)(record + 104)).Target!;
        if (!thread)
        {
            // ISR, ISR-MSI, ThreadDPC, DPC, TimerDPC: InitialTime and routine, as in DriverInterruptTracer.
            if (opcode is 50 or 66 or 67 or 68 or 69 && length >= 16)
            {
                accumulator.Interrupt(processor, *(long*)data, *(long*)(record + 16), *(ulong*)(data + 8));
            }
        }
        else if (opcode == 36 && length >= 15)        // CSwitch: new thread, old thread, ..., old thread state at 14
        {
            accumulator.Switch(processor, *(long*)(record + 16), *(int*)data, *(int*)(data + 4), data[14]);
        }
        else if (opcode == 50 && length >= 4)    // ReadyThread
        {
            accumulator.Ready(*(long*)(record + 16), *(int*)data);
        }
        else if (opcode is 1 or 3 && length >= 8) // thread start, and the rundown of threads already running
        {
            accumulator.Thread(*(int*)(data + 4), *(int*)data);
        }
    }
}

/// <summary>Turns context switches into waiting time per process; fed by one thread, read after it ends.</summary>
internal sealed class CpuWaitAccumulator
{
    // What ran recently on each CPU. A wait longer than this history keeps only its latest part.
    private const int History = 64;

    private const byte Waiting = 5, Terminated = 4;

    private readonly int gamePid;
    private readonly double ticksPerMillisecond;
    private readonly Dictionary<int, int> threads = new();      // thread -> process
    private readonly Dictionary<int, long> runnable = new();    // game thread -> since when it waits
    private readonly Dictionary<int, long> waited = new();      // process -> ticks it made the game wait
    private readonly Dictionary<int, Cpu> cpus = new();

    // Per-frame attribution. A capture is short, so these stay in memory; the cap only covers a runaway trace.
    private const int MaxIntervals = 4_000_000;

    // A game thread that could run, while this process had the CPU it then got.
    internal List<(long Start, long End, int Thread, int Process)> Delays { get; } = new();

    // Ticks each game thread had a CPU, per millisecond from the first switch. The runs themselves are not
    // kept: a busy game switches millions of times in a capture.
    private readonly Dictionary<int, List<int>> ran = new();

    // A driver's ISR or DPC on a CPU a game thread was holding: the thread is stopped without a context switch.
    internal List<(long Start, long End, int Thread, ulong Routine)> Interrupts { get; } = new();

    internal long FirstSwitch { get; private set; }

    internal long LastSwitch { get; private set; }

    // True when a list reached its cap: the end of the capture is missing.
    internal bool Truncated { get; private set; }

    internal CpuWaitAccumulator(int gamePid, long ticksPerSecond)
    {
        this.gamePid = gamePid;
        this.ticksPerMillisecond = ticksPerSecond / 1000.0;
    }

    internal long Switches { get; private set; }

    internal void Thread(int thread, int process) => this.threads[thread] = process;

    internal void Ready(long time, int thread)
    {
        if (this.threads.GetValueOrDefault(thread) == this.gamePid) this.runnable.TryAdd(thread, time);
    }

    internal void Switch(int processor, long time, int newThread, int oldThread, byte oldState)
    {
        this.Switches++;
        if (!this.cpus.TryGetValue(processor, out var cpu)) this.cpus[processor] = cpu = new();

        if (this.FirstSwitch == 0) this.FirstSwitch = time;
        this.LastSwitch = Math.Max(this.LastSwitch, time);

        if (cpu.Since != 0)
        {
            var old = this.threads.GetValueOrDefault(oldThread);
            cpu.Slices[cpu.Next] = (old, cpu.Since, time);
            cpu.Next = (cpu.Next + 1) % History;
            if (old == this.gamePid) this.AddRun(oldThread, cpu.Since, time);
        }

        cpu.Since = time;
        cpu.Thread = newThread;

        if (this.runnable.Remove(newThread, out var since))
        {
            for (var i = 1; i <= History; i++)
            {
                var (process, start, end) = cpu.Slices[(cpu.Next - i + History) % History];
                if (end <= since) break;

                // 0 is the idle process or a thread not seen: neither can be acted on. The game is not its own obstacle.
                if (process != 0 && process != this.gamePid)
                {
                    this.waited[process] = this.waited.GetValueOrDefault(process) + (end - Math.Max(start, since));
                    this.Add(this.Delays, (Math.Max(start, since), end, newThread, process));
                }
            }
        }

        // Taken off the CPU while it could still run: preempted.
        if (oldState is not (Waiting or Terminated) && this.threads.GetValueOrDefault(oldThread) == this.gamePid)
        {
            this.runnable[oldThread] = time;
        }
    }

    internal void Interrupt(int processor, long start, long end, ulong routine)
    {
        if (end > start && this.cpus.TryGetValue(processor, out var cpu) && this.threads.GetValueOrDefault(cpu.Thread) == this.gamePid)
        {
            this.Add(this.Interrupts, (start, end, cpu.Thread, routine));
        }
    }

    internal IEnumerable<(int Thread, long Ticks)> RunTotals() => this.ran.Select(t => (t.Key, t.Value.Sum(ticks => (long)ticks)));

    // How long the thread ran between the two times, to the precision of a millisecond at each end.
    internal long Ran(int thread, long start, long end)
    {
        if (!this.ran.TryGetValue(thread, out var buckets)) return 0;
        var size = this.BucketTicks;
        start = Math.Max(0, start - this.FirstSwitch);
        end -= this.FirstSwitch;
        double sum = 0;
        for (var i = start / size; i < buckets.Count && i * size < end; i++)
        {
            var overlap = Math.Min(end, (i + 1) * size) - Math.Max(start, i * size);
            sum += buckets[(int)i] * (overlap / (double)size);
        }

        return (long)sum;
    }

    private long BucketTicks => Math.Max(1, (long)this.ticksPerMillisecond);

    private void AddRun(int thread, long start, long end)
    {
        if (!this.ran.TryGetValue(thread, out var buckets)) this.ran[thread] = buckets = new();
        var size = this.BucketTicks;
        start = Math.Max(0, start - this.FirstSwitch);
        end -= this.FirstSwitch;
        for (var i = start / size; i * size < end; i++)
        {
            while (buckets.Count <= i) buckets.Add(0);
            buckets[(int)i] += (int)(Math.Min(end, (i + 1) * size) - Math.Max(start, i * size));
        }
    }

    private void Add<T>(List<T> list, T item)
    {
        if (list.Count < MaxIntervals) list.Add(item);
        else this.Truncated = true;
    }

    internal ProcessWait[] Top(IReadOnlyDictionary<int, string> names, int count) =>
        this.waited
            .GroupBy(p => names.GetValueOrDefault(p.Key) ?? $"PID {p.Key}", p => p.Value, StringComparer.OrdinalIgnoreCase)
            .Select(g => new ProcessWait(g.Key, Math.Round(g.Sum() / this.ticksPerMillisecond, 1)))
            .Where(p => p.Ms >= 1)
            .OrderByDescending(p => p.Ms)
            .Take(count)
            .ToArray();

    private sealed class Cpu
    {
        public readonly (int Process, long Start, long End)[] Slices = new (int, long, long)[History];
        public int Next;
        public long Since;
        public int Thread;
    }
}
