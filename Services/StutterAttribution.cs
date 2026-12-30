namespace ThreadPilot.Services;

// A presented frame: End is the present's QPC time, the same clock as the kernel trace.
internal sealed record CapturedFrame(long End, double Ms);

// A process (or driver) that kept the game off the CPU during slow frames. Ms is the total over those frames;
// NormalShare is how often it did as much during the other frames (0-1).
internal sealed record StutterCulprit(string Name, bool Driver, int Frames, double Ms, double NormalShare);

// Slow frames are those above ThresholdMs. Assessed ones fell inside the trace. A slow frame with no culprit
// is either GameRunning (its busiest thread had the CPU) or GameWaiting (it was blocked: GPU, disk, lock).
internal sealed record StutterReport(int Frames, int Slow, int Assessed, double ThresholdMs, StutterCulprit[] Culprits,
    int GameRunning, int GameWaiting, long LostEvents);

/// <summary>
/// For each slow frame: did the game lose the CPU, and to whom. It reports what happened at the same time,
/// never a cause: a thread that blocks (GPU, lock, disk) is not counted as kept off the CPU.
/// </summary>
internal static class StutterAttribution
{
    // Smallest delay that can matter in a frame, and the share of the frame's excess it must reach.
    private const double ProcessFloorMs = 2;
    private const double DriverFloorMs = 1;
    private const double ExcessShare = 0.25;

    // A thread with less CPU time than this share of the busiest one is background work of the game.
    private const double BusyThreadShare = 0.1;

    private const int TopCulprits = 5;

    // A stutter: twice the typical frame and at least 4 ms more.
    internal static double Threshold(double medianMs) => Math.Max(medianMs * 2, medianMs + 4);

    internal static StutterReport? Analyze(IReadOnlyList<CapturedFrame> frames, CpuWaitAccumulator trace,
        IReadOnlyDictionary<int, string> names, Func<ulong, string> driverOf, long ticksPerSecond, long lost)
    {
        if (frames.Count == 0 || trace.Runs.Count == 0) return null;
        var perMs = ticksPerSecond / 1000.0;
        var sorted = frames.Select(f => f.Ms).Order().ToArray();
        var median = (sorted[(sorted.Length - 1) / 2] + sorted[sorted.Length / 2]) / 2;
        var threshold = Threshold(median);
        var slow = frames.Count(f => f.Ms > threshold);

        // A missing switch turns a short wait into a long one: with events lost, name nothing.
        var dropped = lost + (trace.Truncated ? 1 : 0);
        if (dropped > 0) return new(frames.Count, slow, 0, Math.Round(threshold, 1), [], 0, 0, dropped);

        var runTime = trace.Runs.GroupBy(r => r.Thread).ToDictionary(g => g.Key, g => g.Sum(r => r.End - r.Start));
        var busiest = runTime.MaxBy(t => t.Value);
        var busy = runTime.Where(t => t.Value >= busiest.Value * BusyThreadShare).Select(t => t.Key).ToHashSet();

        var delays = new Intervals<(int Thread, string Name)>(trace.Delays.Where(d => busy.Contains(d.Thread))
            .Select(d => (d.Start, d.End, (d.Thread, names.GetValueOrDefault(d.Process) ?? $"PID {d.Process}"))));
        var drivers = new Dictionary<ulong, string>();
        var interrupts = new Intervals<(int Thread, string Name)>(trace.Interrupts.Where(i => busy.Contains(i.Thread)).Select(i =>
        {
            if (!drivers.TryGetValue(i.Routine, out var name)) drivers[i.Routine] = name = driverOf(i.Routine);
            return (i.Start, i.End, (i.Thread, name));
        }));
        var mainRuns = new Intervals<int>(trace.Runs.Where(r => r.Thread == busiest.Key).Select(r => (r.Start, r.End, r.Thread)));

        // Time each name took from each busy thread inside the frame; the worst hit thread counts.
        Dictionary<(string Name, bool Driver), double> Taken(long start, long end)
        {
            var result = new Dictionary<(string, bool), double>();
            void Collect(Intervals<(int Thread, string Name)> source, bool driver)
            {
                foreach (var thread in source.Overlapping(start, end).GroupBy(o => (o.Value.Thread, o.Value.Name), o => o.Ticks))
                {
                    var key = (thread.Key.Name, driver);
                    result[key] = Math.Max(result.GetValueOrDefault(key), thread.Sum() / perMs);
                }
            }

            Collect(delays, false);
            Collect(interrupts, true);
            return result;
        }

        var found = new Dictionary<(string Name, bool Driver), (int Frames, double Ms, List<double> Limits)>();
        var normal = new List<Dictionary<(string Name, bool Driver), double>>();
        int assessed = 0, running = 0, waiting = 0;
        foreach (var frame in frames)
        {
            var start = frame.End - (long)(frame.Ms * perMs);
            var isSlow = frame.Ms > threshold;
            if (start < trace.FirstSwitch || frame.End > trace.LastSwitch) continue;
            var taken = Taken(start, frame.End);
            if (!isSlow)
            {
                normal.Add(taken);
                continue;
            }

            assessed++;
            var named = false;
            foreach (var (key, ms) in taken)
            {
                var limit = Math.Max(key.Driver ? DriverFloorMs : ProcessFloorMs, (frame.Ms - median) * ExcessShare);
                if (ms < limit) continue;
                named = true;
                var sum = found.GetValueOrDefault(key, (0, 0, new()));
                sum.Limits.Add(limit);
                found[key] = (sum.Frames + 1, sum.Ms + ms, sum.Limits);
            }

            if (named) continue;
            var ran = mainRuns.Overlapping(start, frame.End).Sum(o => o.Ticks);
            if (ran * 2 >= frame.End - start) running++;
            else waiting++;
        }

        var culprits = found.Select(pair =>
            {
                var limits = pair.Value.Limits.Order().ToList();
                var typical = limits[limits.Count / 2];
                var share = normal.Count == 0 ? 0 : normal.Count(n => n.GetValueOrDefault(pair.Key) >= typical) / (double)normal.Count;
                return new StutterCulprit(pair.Key.Name, pair.Key.Driver, pair.Value.Frames, Math.Round(pair.Value.Ms, 1), Math.Round(share, 3));
            })
            // As frequent in normal frames as in slow ones: it is just always there.
            .Where(c => c.NormalShare < c.Frames / (double)assessed)
            .OrderByDescending(c => c.Frames).ThenByDescending(c => c.Ms)
            .Take(TopCulprits)
            .ToArray();
        return new(frames.Count, slow, assessed, Math.Round(threshold, 1), culprits, running, waiting, 0);
    }

    // The summary in words; text turns a resource key and its values into the user's language.
    internal static string[] Describe(StutterReport report, Func<string, object[], string> text)
    {
        if (report.Slow == 0) return [text("CaptureComparison_StutterNone", [report.ThresholdMs])];
        // The lines below count against the assessed frames, so the header does too.
        var counted = report.Assessed > 0 ? report.Assessed : report.Slow;
        var lines = new List<string> { text("CaptureComparison_StutterCount", [counted, report.ThresholdMs, report.Frames]) };
        if (report.LostEvents > 0)
        {
            lines.Add(text("CaptureComparison_StutterLost", []));
            return [.. lines];
        }

        // A report read back from a context file may lack the list.
        var culprits = report.Culprits ?? [];
        lines.AddRange(culprits.Select(c => text(c.Driver ? "CaptureComparison_StutterDriver" : "CaptureComparison_StutterProcess",
            [c.Name, c.Frames, report.Assessed, c.Ms, Math.Round(c.NormalShare * 100, 1)])));
        if (report.GameRunning > 0) lines.Add(text("CaptureComparison_StutterRunning", [report.GameRunning]));
        if (report.GameWaiting > 0) lines.Add(text("CaptureComparison_StutterWaiting", [report.GameWaiting]));
        if (culprits.Length > 0) lines.Add(text("CaptureComparison_StutterCaveat", []));
        return [.. lines];
    }

    // Overlap lookup over intervals sorted by start.
    private sealed class Intervals<T>
    {
        private readonly (long Start, long End, T Value)[] items;
        private readonly long longest;

        internal Intervals(IEnumerable<(long Start, long End, T Value)> source)
        {
            this.items = [.. source.OrderBy(i => i.Start)];
            this.longest = this.items.Length == 0 ? 0 : this.items.Max(i => i.End - i.Start);
        }

        internal IEnumerable<(long Ticks, T Value)> Overlapping(long start, long end)
        {
            // First item that could still reach into the window.
            int low = 0, high = this.items.Length;
            while (low < high)
            {
                var middle = (low + high) / 2;
                if (this.items[middle].Start < start - this.longest) low = middle + 1;
                else high = middle;
            }

            for (var i = low; i < this.items.Length && this.items[i].Start < end; i++)
            {
                var ticks = Math.Min(end, this.items[i].End) - Math.Max(start, this.items[i].Start);
                if (ticks > 0) yield return (ticks, this.items[i].Value);
            }
        }
    }
}
