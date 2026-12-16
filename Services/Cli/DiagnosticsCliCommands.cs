namespace ThreadPilot.Services.Cli
{
    using System;
    using System.Collections.Generic;
    using System.Globalization;
    using System.Linq;
    using System.Text.Json;
    using System.Threading.Tasks;
    using Microsoft.Extensions.Logging;
    using ThreadPilot.Cli.Protocol;

    public sealed record CoreUsageDto(int Id, string Type, double Usage);

    public sealed record TopProcessDto(int Pid, string Name, double? Cpu, double MemoryMb);

    public sealed record PerfSnapshotDto(
        DateTime Time,
        double Cpu,
        double MemoryUsedMb,
        double MemoryTotalMb,
        double MemoryPercent,
        int Processes,
        TopProcessDto? TopCpu,
        TopProcessDto? TopMemory,
        IReadOnlyList<CoreUsageDto> Cores);

    public sealed record PerfHistoryRowDto(DateTime Time, double Cpu, double MemoryPercent, int Processes);

    public sealed record LogRowDto(DateTime Time, string Level, string Category, string Message, string? Exception);

    public sealed record LogPathDto(string Directory, string CurrentFile);

    /// <summary>The "perf", "log" and "settings" groups, read side.</summary>
    public static class DiagnosticsCliCommands
    {
        // The logging service returns at most the newest 1000 entries of a window (as the GUI shows).
        private const int MaxLogEntries = 1000;

        /// <summary>Gets or sets the gap between the two counter reads of perf snapshot (tests set it to zero).</summary>
        internal static TimeSpan CounterSampleDelay { get; set; } = TimeSpan.FromSeconds(1);

        public static void Register(
            CliCommandDispatcher dispatcher,
            IPerformanceMonitoringService performance,
            IEnhancedLoggingService logs,
            IApplicationSettingsService settings,
            IActivityAuditService activity)
        {
            dispatcher.Register("perf.snapshot", CliAccess.Read, async (_, ct) =>
            {
                // CPU counters give a rate between two reads: a cheap first read, then the real one a second later.
                await performance.GetSystemMetricsAsync(lightweight: true).ConfigureAwait(false);
                await Task.Delay(CounterSampleDelay, ct).ConfigureAwait(false);
                return Snapshot(await performance.GetSystemMetricsAsync().ConfigureAwait(false));
            });

            dispatcher.Register("perf.history", CliAccess.Read, async (args, _) =>
            {
                var minutes = CliArgs.Int(args, "minutes", 1, 7 * 24 * 60) ?? 10;
                return (await performance.GetHistoricalDataAsync(TimeSpan.FromMinutes(minutes)).ConfigureAwait(false))
                    .OrderBy(m => m.Timestamp)
                    .Select(m => new PerfHistoryRowDto(m.Timestamp, Math.Round(m.TotalCpuUsage, 1), Math.Round(m.MemoryUsagePercentage, 1), m.ActiveProcessCount))
                    .ToList();
            });

            dispatcher.Register("log.show", CliAccess.Read, async (args, ct) =>
            {
                var count = CliArgs.Int(args, "count", 1, MaxLogEntries) ?? 100;
                var sinceMinutes = ParseMinutes(CliArgs.String(args, "since"));
                var minimum = ParseLevel(CliArgs.String(args, "level"));

                var now = DateTime.UtcNow; // the log stores UTC times
                var entries = sinceMinutes is int minutes
                    ? await logs.GetLogEntriesAsync(now.AddMinutes(-minutes), now).ConfigureAwait(false)
                    : await logs.GetRecentLogEntriesAsync(MaxLogEntries).ConfigureAwait(false);
                return entries
                    .Where(e => e.Level >= minimum)
                    .OrderBy(e => e.Timestamp)
                    .TakeLast(count)
                    .Select(LogRow)
                    .ToList();
            });

            dispatcher.Register("log.path", CliAccess.Read, (_, _) =>
                Task.FromResult<object?>(new LogPathDto(logs.LogDirectoryPath, logs.CurrentLogFilePath)));

            // "Clear" in the Logs tab empties the activity list it shows; --older-than is its "clean up old logs" (files only).
            dispatcher.RegisterWrite("log.clear", async (args, dryRun, _) =>
            {
                if (ParseMinutes(CliArgs.String(args, "olderThan"), "olderThan") is { } minutes)
                {
                    var age = TimeSpan.FromMinutes(minutes);
                    if (dryRun)
                    {
                        return new[] { CliChange.Planned("log files", "older than " + CliArgs.String(args, "olderThan"), null, "deleted") };
                    }

                    var deleted = await logs.DeleteLogFilesOlderThanAsync(age).ConfigureAwait(false);
                    return new[] { new CliChange("log files", "older than " + CliArgs.String(args, "olderThan"), null, $"{deleted} deleted", deleted > 0 ? CliChange.Applied : CliChange.Unchanged) };
                }

                if (dryRun)
                {
                    return new[] { CliChange.Planned("activity list", "entries", null, "cleared") };
                }

                await activity.ClearDisplayAsync().ConfigureAwait(false);
                return new[] { new CliChange("activity list", "entries", null, "cleared", CliChange.Applied) };
            });

            dispatcher.RegisterWrite("perf.clear-history", async (_, dryRun, _) =>
            {
                var samples = (await performance.GetHistoricalDataAsync(TimeSpan.FromDays(365)).ConfigureAwait(false)).Count();
                if (dryRun)
                {
                    return new[] { CliChange.Planned("performance history", "samples", samples.ToString(CultureInfo.InvariantCulture), "0") };
                }

                await performance.ClearHistoricalDataAsync().ConfigureAwait(false);
                return new[] { new CliChange("performance history", "samples", samples.ToString(CultureInfo.InvariantCulture), "0", CliChange.Applied) };
            });

            // The settings as the app holds them, in the same JSON shape as export; one key on request.
            dispatcher.Register("settings.get", CliAccess.Read, (args, _) =>
            {
                var all = JsonSerializer.SerializeToElement(settings.Settings, settings.Settings.GetType(), CliCommandDispatcher.JsonOptions);
                var key = CliArgs.String(args, "key");
                if (string.IsNullOrEmpty(key))
                {
                    return Task.FromResult<object?>(all);
                }

                foreach (var property in all.EnumerateObject())
                {
                    if (string.Equals(property.Name, key, StringComparison.OrdinalIgnoreCase))
                    {
                        return Task.FromResult<object?>(new Dictionary<string, JsonElement> { [property.Name] = property.Value });
                    }
                }

                throw new CliCommandException(CliErrorCodes.NotFound, $"No setting named '{key}'. See 'tp settings get'.");
            });
        }

        /// <summary>"30m", "2h", "1d" or a bare number of minutes, up to a year.</summary>
        internal static int? ParseMinutes(string? text, string name = "since")
        {
            if (string.IsNullOrWhiteSpace(text))
            {
                return null;
            }

            var factor = char.ToLowerInvariant(text[^1]) switch { 'm' => 1, 'h' => 60, 'd' => 24 * 60, _ => 0 };
            var digits = factor == 0 ? text : text[..^1];
            factor = Math.Max(factor, 1);
            return int.TryParse(digits, NumberStyles.None, CultureInfo.InvariantCulture, out var number) && number > 0 && number <= 365 * 24 * 60 / factor
                ? number * factor
                : throw new ArgumentException($"'{name}' takes a number followed by m, h or d (e.g. 30m, 2h, 1d).");
        }

        internal static PerfSnapshotDto Snapshot(SystemPerformanceMetrics m) => new(
            m.Timestamp,
            Math.Round(m.TotalCpuUsage, 1),
            Mb(m.TotalMemoryUsage),
            Mb(m.TotalMemory),
            Math.Round(m.MemoryUsagePercentage, 1),
            m.ActiveProcessCount,
            Top(m.TopCpuProcess),
            Top(m.TopMemoryProcess),
            m.CpuCoreUsages.Select(c => new CoreUsageDto(c.CoreId, c.CoreType, Math.Round(c.Usage, 1))).ToList());

        /// <summary>One log line per DTO, in the shape of log show.</summary>
        internal static LogRowDto LogRow(LogEntry e) =>
            new(DateTime.SpecifyKind(e.Timestamp, DateTimeKind.Utc), e.Level.ToString(), e.Category, e.Message, e.Exception);

        /// <summary>Parses the optional 'level' argument of log show / log tail.</summary>
        internal static LogLevel ParseLevel(string? levelText)
        {
            var minimum = LogLevel.Trace;
            if (levelText != null && (!Enum.TryParse(levelText, ignoreCase: true, out minimum) || int.TryParse(levelText, out _)))
            {
                throw new ArgumentException("'level' must be trace, debug, information, warning, error or critical.");
            }

            return minimum;
        }

        private static TopProcessDto? Top(ProcessPerformanceInfo? p) =>
            p is null ? null : new TopProcessDto(p.ProcessId, p.ProcessName, ProcessCliCommands.RoundCpu(p.CpuUsage), Mb(p.MemoryUsage));

        private static double Mb(long bytes) => Math.Round(bytes / (1024.0 * 1024.0), 1);
    }
}
