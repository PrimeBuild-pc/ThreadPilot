namespace ThreadPilot.Services.Cli
{
    using System;
    using System.Collections.Generic;
    using System.Diagnostics;
    using System.Linq;
    using System.Threading;
    using System.Threading.Tasks;
    using Microsoft.Extensions.Logging;
    using ThreadPilot.Cli.Protocol;

    public sealed record ProcessTopRowDto(int Pid, string Name, double? Cpu, double MemoryMb, string Priority, string Affinity);

    public sealed record ProcessTopDto(DateTime Time, int Processes, double CpuTotal, IReadOnlyList<ProcessTopRowDto> Top);

    /// <summary>One process as read in a single pass: just what the CPU delta and the sort need.</summary>
    internal readonly record struct ProcessReading(int Pid, string Name, TimeSpan CpuTime, long WorkingSet);

    /// <summary>
    /// CPU % of every process between two readings. Lives as long as one stream: a process that is gone between two
    /// ticks drops out, a new one has no CPU value until its second reading.
    /// </summary>
    internal sealed class ProcessCpuSampler
    {
        private readonly int logicalCores;
        private Dictionary<int, TimeSpan> previous = new();
        private TimeSpan previousAt;
        private bool primed;

        public ProcessCpuSampler(int logicalCores) => this.logicalCores = Math.Max(1, logicalCores);

        /// <summary>CPU time used over the wall-clock time, shared by all logical cores; null when no time passed or the counter went back (PID reuse).</summary>
        public static double? CpuPercent(TimeSpan cpuBefore, TimeSpan cpuAfter, TimeSpan elapsed, int logicalCores)
        {
            var used = cpuAfter - cpuBefore;
            if (elapsed <= TimeSpan.Zero || used < TimeSpan.Zero)
            {
                return null;
            }

            return Math.Min(100, used.TotalMilliseconds / (elapsed.TotalMilliseconds * Math.Max(1, logicalCores)) * 100);
        }

        /// <summary>Takes a reading at the given clock time; every CPU value is null on the first one.</summary>
        public IReadOnlyList<(ProcessReading Reading, double? Cpu)> Sample(IEnumerable<ProcessReading> readings, TimeSpan now)
        {
            var result = new List<(ProcessReading, double?)>();
            var current = new Dictionary<int, TimeSpan>();
            foreach (var r in readings)
            {
                current[r.Pid] = r.CpuTime;
                double? cpu = primed && this.previous.TryGetValue(r.Pid, out var before)
                    ? CpuPercent(before, r.CpuTime, now - this.previousAt, this.logicalCores)
                    : null;
                result.Add((r, cpu));
            }

            this.previous = current;
            this.previousAt = now;
            this.primed = true;
            return result;
        }
    }

    /// <summary>The live views: process.top, log.tail and perf.live. Each keeps its own sampler for as long as the client listens.</summary>
    public static class LiveCliCommands
    {
        private const int DefaultTop = 25;

        public static void Register(CliCommandDispatcher dispatcher, IPerformanceMonitoringService performance, IEnhancedLoggingService logs) =>
            Register(dispatcher, performance, logs, ReadProcesses, ReadDetails);

        internal static void Register(
            CliCommandDispatcher dispatcher,
            IPerformanceMonitoringService performance,
            IEnhancedLoggingService logs,
            Func<IReadOnlyList<ProcessReading>> readProcesses,
            Func<int, (string Priority, string Affinity)> readDetails)
        {
            dispatcher.RegisterStream("process.top", async (args, emit, ct) =>
            {
                var interval = Interval(args);
                using var timer = new PeriodicTimer(interval); // a fixed beat: a slow read does not add to the interval
                var sort = CliArgs.String(args, "sort") ?? "cpu";
                var top = CliArgs.Int(args, "top", 1, 100_000) ?? DefaultTop;
                var filter = CliArgs.String(args, "filter");
                ValidateSort(sort);

                var sampler = new ProcessCpuSampler(Environment.ProcessorCount);
                var clock = Stopwatch.StartNew();
                sampler.Sample(readProcesses(), clock.Elapsed);
                while (true)
                {
                    await timer.WaitForNextTickAsync(ct).ConfigureAwait(false);
                    var rows = sampler.Sample(readProcesses(), clock.Elapsed);
                    await emit(BuildTop(rows, sort, top, filter, readDetails, DateTime.UtcNow)).ConfigureAwait(false);
                }
            });

            dispatcher.RegisterStream("log.tail", async (args, emit, ct) =>
            {
                var interval = Interval(args);
                using var timer = new PeriodicTimer(interval); // a fixed beat: a slow read does not add to the interval
                var minimum = DiagnosticsCliCommands.ParseLevel(CliArgs.String(args, "level"));
                var seen = DateTime.UtcNow; // the log stores UTC times
                while (true)
                {
                    await timer.WaitForNextTickAsync(ct).ConfigureAwait(false);
                    var now = DateTime.UtcNow;
                    var fresh = NewEntries(await logs.GetLogEntriesAsync(seen, now).ConfigureAwait(false), seen, minimum);
                    seen = now;
                    foreach (var entry in fresh)
                    {
                        await emit(DiagnosticsCliCommands.LogRow(entry)).ConfigureAwait(false);
                    }
                }
            });

            dispatcher.RegisterStream("perf.live", async (args, emit, ct) =>
            {
                var interval = Interval(args);
                using var timer = new PeriodicTimer(interval); // a fixed beat: a slow read does not add to the interval
                await performance.GetSystemMetricsAsync(lightweight: true).ConfigureAwait(false); // warms the counters: a rate needs two reads
                while (true)
                {
                    await timer.WaitForNextTickAsync(ct).ConfigureAwait(false);
                    await emit(DiagnosticsCliCommands.Snapshot(await performance.GetSystemMetricsAsync().ConfigureAwait(false))).ConfigureAwait(false);
                }
            });
        }

        /// <summary>Entries strictly newer than the last tick, oldest first, at or above the minimum level.</summary>
        internal static IReadOnlyList<LogEntry> NewEntries(IEnumerable<LogEntry> entries, DateTime after, LogLevel minimum) =>
            entries.Where(e => e.Timestamp > after && e.Level >= minimum).OrderBy(e => e.Timestamp).ToList();

        internal static ProcessTopDto BuildTop(
            IReadOnlyList<(ProcessReading Reading, double? Cpu)> rows,
            string sort,
            int top,
            string? filter,
            Func<int, (string Priority, string Affinity)> readDetails,
            DateTime time)
        {
            Func<(ProcessReading Reading, double? Cpu), object> key = sort switch
            {
                "cpu" => p => -(p.Cpu ?? -1),
                "mem" => p => -p.Reading.WorkingSet,
                "name" => p => p.Reading.Name.ToLowerInvariant(),
                "pid" => p => p.Reading.Pid,
                _ => throw new ArgumentException("'sort' must be cpu, mem, name or pid."),
            };

            // Priority and affinity cost a handle each: only read them for the rows that are shown.
            var shown = rows
                .Where(p => string.IsNullOrEmpty(filter) || p.Reading.Name.Contains(filter, StringComparison.OrdinalIgnoreCase))
                .OrderBy(key)
                .ThenBy(p => p.Reading.Pid)
                .Take(top)
                .Select(p =>
                {
                    var (priority, affinity) = readDetails(p.Reading.Pid);
                    return new ProcessTopRowDto(p.Reading.Pid, p.Reading.Name, ProcessCliCommands.RoundCpu(p.Cpu), Math.Round(p.Reading.WorkingSet / (1024.0 * 1024.0), 1), priority, affinity);
                })
                .ToList();
            return new ProcessTopDto(time, rows.Count, Math.Round(Math.Min(100, rows.Sum(p => p.Cpu ?? 0)), 1), shown);
        }

        private static void ValidateSort(string sort)
        {
            if (sort is not ("cpu" or "mem" or "name" or "pid"))
            {
                throw new ArgumentException("'sort' must be cpu, mem, name or pid.");
            }
        }

        private static TimeSpan Interval(System.Text.Json.JsonElement args) =>
            TimeSpan.FromMilliseconds(CliArgs.Int(args, "intervalMs", 500, 10_000) ?? 1000);

        private static IReadOnlyList<ProcessReading> ReadProcesses()
        {
            var result = new List<ProcessReading>();
            foreach (var p in Process.GetProcesses())
            {
                using (p)
                {
                    if (p.Id == 0)
                    {
                        continue; // System Idle Process: not a process anyone tunes
                    }

                    try
                    {
                        result.Add(new ProcessReading(p.Id, p.ProcessName, p.TotalProcessorTime, p.WorkingSet64));
                    }
                    catch (Exception ex) when (ex is InvalidOperationException or System.ComponentModel.Win32Exception or NotSupportedException)
                    {
                        // Exited meanwhile or protected: still listed (memory is readable), without CPU time.
                        try
                        {
                            result.Add(new ProcessReading(p.Id, p.ProcessName, TimeSpan.Zero, p.WorkingSet64));
                        }
                        catch (Exception inner) when (inner is InvalidOperationException or System.ComponentModel.Win32Exception or NotSupportedException)
                        {
                            // Gone: skip it.
                        }
                    }
                }
            }

            return result;
        }

        private static (string Priority, string Affinity) ReadDetails(int pid)
        {
            try
            {
                using var p = Process.GetProcessById(pid);
                return (p.PriorityClass.ToString(), ProcessCliCommands.Hex((long)p.ProcessorAffinity));
            }
            catch (Exception ex) when (ex is InvalidOperationException or System.ComponentModel.Win32Exception or ArgumentException or NotSupportedException)
            {
                return ("-", "-");
            }
        }
    }
}
