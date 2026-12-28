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

    private const int TopCount = 5;

    private static readonly Guid ThreadGuid = new("3d6fa8d1-fe05-11d0-9dda-00c04fd7ba7c");

    private readonly CancellationTokenSource stop = new();
    private readonly CpuWaitAccumulator accumulator;
    private readonly Dictionary<int, string> names = new();
    private readonly Task<string?> session;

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
        return KernelTraceSession.Run(SessionName, ProcessFlag | ThreadFlag | ContextSwitchFlag | DispatcherFlag,
            callback, this.accumulator, TimeSpan.FromMinutes(2), this.stop.Token);
    }

    /// <summary>EVENT_RECORD callback on the ProcessTrace thread. Must not throw.</summary>
    [UnmanagedCallersOnly]
    private static unsafe void OnEvent(byte* record)
    {
        // EVENT_RECORD (x64): TimeStamp 16, ProviderId 24, Opcode 45, ProcessorNumber 80, UserDataLength 86, UserData 96, UserContext 104
        if (*(Guid*)(record + 24) != ThreadGuid)
        {
            return;
        }

        var opcode = record[45];
        var length = *(ushort*)(record + 86);
        var data = *(byte**)(record + 96);
        // Flag 0x200 (processor index): the CPU number takes both bytes, otherwise only the first.
        var processor = (*(ushort*)(record + 4) & 0x200) != 0 ? *(ushort*)(record + 80) : record[80];
        var accumulator = (CpuWaitAccumulator)GCHandle.FromIntPtr(*(nint*)(record + 104)).Target!;
        if (opcode == 36 && length >= 15)        // CSwitch: new thread, old thread, ..., old thread state at 14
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

        if (cpu.Since != 0)
        {
            cpu.Slices[cpu.Next] = (this.threads.GetValueOrDefault(oldThread), cpu.Since, time);
            cpu.Next = (cpu.Next + 1) % History;
        }

        cpu.Since = time;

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
                }
            }
        }

        // Taken off the CPU while it could still run: preempted.
        if (oldState is not (Waiting or Terminated) && this.threads.GetValueOrDefault(oldThread) == this.gamePid)
        {
            this.runnable[oldThread] = time;
        }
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
    }
}
