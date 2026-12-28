namespace ThreadPilot.Services;

using System.Diagnostics;
using System.Runtime.InteropServices;

// CPU is a percentage of the whole processor.
internal sealed record ProcessLoad(string Name, double Cpu);

internal sealed record LoadSample(int Second, ProcessLoad[] Top);

/// <summary>
/// Which processes used the most CPU, second by second, while a capture runs. Nothing runs otherwise:
/// one system snapshot per second, no process handles, names only.
/// </summary>
internal sealed class ProcessLoadRecorder : IDisposable
{
    private const int SystemProcessInformation = 5;
    private const int StatusInfoLengthMismatch = unchecked((int)0xC0000004);
    private const int TopCount = 5;

    private readonly CancellationTokenSource stop = new();
    private readonly Task<List<LoadSample>> loop;

    private ProcessLoadRecorder(int excludedPid) => this.loop = Task.Run(() => RunAsync(excludedPid, this.stop.Token));

    // The captured game is left out: it is always the busiest and cannot be the one in its own way.
    internal static ProcessLoadRecorder Start(int excludedPid) => new(excludedPid);

    internal async Task<LoadSample[]?> StopAsync()
    {
        this.stop.Cancel();
        var samples = await this.loop;
        return samples.Count == 0 ? null : samples.ToArray();
    }

    public void Dispose() => this.stop.Cancel();

    private static async Task<List<LoadSample>> RunAsync(int excludedPid, CancellationToken token)
    {
        var samples = new List<LoadSample>();
        var clock = Stopwatch.StartNew();
        var before = Snapshot();
        var last = clock.Elapsed;
        using var timer = new PeriodicTimer(TimeSpan.FromSeconds(1));
        try
        {
            // A capture lasts 30 seconds; the limit only covers a recorder that was never stopped.
            while (samples.Count < 120 && await timer.WaitForNextTickAsync(token))
            {
                var after = Snapshot();
                var now = clock.Elapsed;
                samples.Add(new((int)last.TotalSeconds, Busiest(before, after, now - last, excludedPid, Environment.ProcessorCount)));
                (before, last) = (after, now);
            }
        }
        catch (OperationCanceledException)
        {
        }

        return samples;
    }

    internal static ProcessLoad[] Busiest(Dictionary<(int Pid, long Created), (string Name, long Time)> before,
        Dictionary<(int Pid, long Created), (string Name, long Time)> after, TimeSpan elapsed, int excludedPid, int processors) =>
        after.Where(p => p.Key.Pid != 0 && p.Key.Pid != excludedPid && before.ContainsKey(p.Key))
            .GroupBy(p => p.Value.Name, p => p.Value.Time - before[p.Key].Time, StringComparer.OrdinalIgnoreCase)
            .Select(g => new ProcessLoad(g.Key, Math.Round(100d * g.Sum() / (elapsed.Ticks * processors), 1)))
            .Where(p => p.Cpu > 0)
            .OrderByDescending(p => p.Cpu)
            .Take(TopCount)
            .ToArray();

    // The process whose CPU use rose the most in the seconds with slow frames. A coincidence is not a cause,
    // so a rise under 3% of the processor names nobody.
    internal static (string Name, double Slow, double Other)? Suspect(LoadSample[] load, IReadOnlyCollection<int> slowSeconds)
    {
        var slow = load.Where(s => slowSeconds.Contains(s.Second)).ToArray();
        var other = load.Where(s => !slowSeconds.Contains(s.Second)).ToArray();
        if (slow.Length == 0 || other.Length == 0) return null;

        static double Average(LoadSample[] samples, string name) =>
            samples.Average(s => s.Top.FirstOrDefault(p => p.Name == name)?.Cpu ?? 0);
        var best = slow.SelectMany(s => s.Top).Select(p => p.Name).Distinct()
            .Select(name => (Name: name, Slow: Average(slow, name), Other: Average(other, name)))
            .OrderByDescending(p => p.Slow - p.Other)
            .FirstOrDefault();
        return best.Name != null && best.Slow - best.Other >= 3 ? best : null;
    }

    internal static Dictionary<(int Pid, long Created), (string Name, long Time)> Snapshot()
    {
        var processes = new Dictionary<(int, long), (string, long)>();
        var size = 1 << 20;
        while (true)
        {
            var buffer = Marshal.AllocHGlobal(size);
            try
            {
                var status = NtQuerySystemInformation(SystemProcessInformation, buffer, size, out var needed);
                if (status == StatusInfoLengthMismatch)
                {
                    size = Math.Max(needed, size) + (1 << 16);
                    continue;
                }

                if (status != 0) return processes;

                // SYSTEM_PROCESS_INFORMATION, 64-bit layout.
                for (var entry = buffer; ; entry += Marshal.ReadInt32(entry))
                {
                    var pid = (int)Marshal.ReadIntPtr(entry, 80);
                    var length = (ushort)Marshal.ReadInt16(entry, 56) / 2;
                    var name = length == 0 ? "System" : Marshal.PtrToStringUni(Marshal.ReadIntPtr(entry, 64), length);
                    processes[(pid, Marshal.ReadInt64(entry, 32))] =
                        (name, Marshal.ReadInt64(entry, 40) + Marshal.ReadInt64(entry, 48));
                    if (Marshal.ReadInt32(entry) == 0) return processes;
                }
            }
            finally
            {
                Marshal.FreeHGlobal(buffer);
            }
        }
    }

    [DllImport("ntdll.dll")]
    private static extern int NtQuerySystemInformation(int infoClass, nint buffer, int length, out int needed);
}
