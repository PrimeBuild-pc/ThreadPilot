namespace ThreadPilot.Services.Cli
{
    using System;
    using System.Collections.Generic;
    using System.Diagnostics;
    using System.Globalization;
    using System.Linq;
    using System.Threading;
    using System.Threading.Tasks;
    using ThreadPilot.Cli.Protocol;
    using ThreadPilot.Models;
    using ThreadPilot.Platforms.Windows;

    public sealed record ProcessRowDto(int Pid, string Name, double? Cpu, double MemoryMb, string? Priority, string Affinity, bool Window, bool Foreground);

    public sealed record ProcessDetailDto(
        int Pid,
        string Name,
        string Path,
        double? Cpu,
        double MemoryMb,
        string? Priority,
        string Affinity,
        IReadOnlyList<int>? CpuSets,
        string Classification,
        string WindowTitle,
        bool Foreground,
        bool RegistryPriority,
        object? CpuSetDiagnostic);

    /// <summary>The "process" group, read side: list and show.</summary>
    public static class ProcessCliCommands
    {
        private const int DefaultTop = 50;

        /// <summary>Gets or sets the gap between the two CPU samples: a rate needs two readings (tests set it to zero).</summary>
        internal static TimeSpan CpuSampleDelay { get; set; } = TimeSpan.FromMilliseconds(500);

        public static void Register(CliCommandDispatcher dispatcher, IProcessService processes) =>
            Register(dispatcher, processes, ProcessCpuSetDiagnosticReader.Instance);

        internal static void Register(CliCommandDispatcher dispatcher, IProcessService processes, ICpuSetDiagnosticSource cpuSets)
        {
            dispatcher.Register("process.list", CliAccess.Read, async (args, ct) =>
            {
                var filter = CliArgs.String(args, "filter");
                var sort = CliArgs.String(args, "sort") ?? "cpu";
                var top = CliArgs.Bool(args, "all") ? int.MaxValue : CliArgs.Int(args, "top", 1, 100_000) ?? DefaultTop;
                Func<ProcessModel, object> key = sort switch
                {
                    "cpu" => p => -(p.CpuUsage ?? double.NegativeInfinity),
                    "mem" => p => -p.MemoryUsage,
                    "name" => p => p.Name.ToLowerInvariant(),
                    "pid" => p => p.ProcessId,
                    _ => throw new ArgumentException("'sort' must be cpu, mem, name or pid."),
                };

                await processes.GetProcessesAsync().ConfigureAwait(false);
                await Task.Delay(CpuSampleDelay, ct).ConfigureAwait(false);
                var list = await processes.GetProcessesAsync().ConfigureAwait(false);
                return list
                    .Where(p => string.IsNullOrEmpty(filter) || p.Name.Contains(filter, StringComparison.OrdinalIgnoreCase))
                    .OrderBy(key)
                    .Take(top)
                    .Select(p => new ProcessRowDto(p.ProcessId, p.Name, RoundCpu(p.CpuUsage), Mb(p.MemoryUsage), PriorityText(p.Priority), Hex(p.ProcessorAffinity), p.HasVisibleWindow, p.IsForeground))
                    .ToList();
            });

            dispatcher.Register("process.show", CliAccess.Read, async (args, ct) =>
            {
                var found = await FindAsync(processes, CliArgs.Required(args, "target"), CliArgs.String(args, "path")).ConfigureAwait(false);
                var withCpuSets = CliArgs.Bool(args, "cpuSets");
                await Task.Delay(CpuSampleDelay, ct).ConfigureAwait(false);
                var details = new List<ProcessDetailDto>();
                foreach (var p in found)
                {
                    await processes.RefreshProcessInfo(p).ConfigureAwait(false);
                    var sets = await processes.GetCpuAssignmentLogicalProcessorIndexesAsync(p, CpuAssignmentMode.CpuSets).ConfigureAwait(false);
                    details.Add(new ProcessDetailDto(
                        p.ProcessId,
                        p.Name,
                        p.ExecutablePath,
                        RoundCpu(p.CpuUsage),
                        Mb(p.MemoryUsage),
                        PriorityText(p.Priority),
                        Hex(p.ProcessorAffinity),
                        sets is { Count: > 0 } ? sets : null,
                        p.Classification.ToString(),
                        p.MainWindowTitle,
                        p.IsForeground,
                        p.IsRegistryPriorityEnabled,
                        withCpuSets ? await Task.Run(() => cpuSets.Read(p.ProcessId, p.Name), ct).ConfigureAwait(false) : null));
                }

                return details;
            });
        }

        /// <summary>A number is a PID; anything else is an executable name and matches every instance (decision 12).</summary>
        internal static async Task<IReadOnlyList<ProcessModel>> FindAsync(IProcessService processes, string target, string? path)
        {
            IEnumerable<ProcessModel> found;
            if (int.TryParse(target, NumberStyles.None, CultureInfo.InvariantCulture, out var pid))
            {
                var process = await processes.GetProcessByIdAsync(pid).ConfigureAwait(false);
                found = process is null ? Array.Empty<ProcessModel>() : new[] { process };
            }
            else
            {
                var name = target.EndsWith(".exe", StringComparison.OrdinalIgnoreCase) ? target[..^4] : target;
                found = await processes.GetProcessesByNameAsync(name).ConfigureAwait(false);
            }

            var result = found
                .Where(p => string.IsNullOrEmpty(path) || string.Equals(p.ExecutablePath, path, StringComparison.OrdinalIgnoreCase))
                .OrderBy(p => p.ProcessId)
                .ToList();
            return result.Count > 0
                ? result
                : throw new CliCommandException(CliErrorCodes.NotFound, $"No running process matches '{target}'{(string.IsNullOrEmpty(path) ? string.Empty : $" at {path}")}.");
        }

        // 0 is not a priority: Windows did not let ThreadPilot read it.
        internal static string? PriorityText(ProcessPriorityClass priority) => priority == default ? null : priority.ToString();

        internal static string Hex(long mask) => "0x" + mask.ToString("X", CultureInfo.InvariantCulture);

        private static double Mb(long bytes) => Math.Round(bytes / (1024.0 * 1024.0), 1);

        // Null means the sample was unavailable (first read, access denied, exited): it stays null in the JSON, never 0.
        internal static double? RoundCpu(double? cpu) => cpu.HasValue ? Math.Round(cpu.Value, 1) : null;
    }
}
