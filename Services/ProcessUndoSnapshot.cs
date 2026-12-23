/*
 * ThreadPilot - what a process had before a manual change, so the change can be undone
 * (Process tab "Undo", tp process undo).
 */
namespace ThreadPilot.Services
{
    using System.Diagnostics;
    using ThreadPilot.Models;

    /// <summary>
    /// The values a process had before a manual change; null fields were not changed. The start time ties the snapshot to
    /// one process instance, so a reused PID never receives another process's values.
    /// Affinity: when set, CpuSets holds the CPU Sets the process had (null or empty = none).
    /// </summary>
    public sealed record ProcessUndoSnapshot(
        int ProcessId,
        DateTime StartedUtc,
        string Name,
        ProcessPriorityClass? Cpu,
        ProcessMemoryPriority? Memory = null,
        ProcessIoPriority? Io = null,
        ProcessEfficiencyMode? Efficiency = null,
        long? Affinity = null,
        IReadOnlyList<int>? CpuSets = null)
    {
        public bool Matches(int processId, DateTime startedUtc) => this.ProcessId == processId && this.StartedUtc == startedUtc;

        /// <summary>Null when the process is gone or cannot be opened: then there is nothing to undo.</summary>
        public static ProcessUndoSnapshot? Capture(
            ProcessModel process,
            bool cpu = false,
            ProcessMemoryPriority? memory = null,
            ProcessIoPriority? io = null,
            ProcessEfficiencyMode? efficiency = null,
            long? affinity = null,
            IReadOnlyList<int>? cpuSets = null)
        {
            try
            {
                using var native = Process.GetProcessById(process.ProcessId);
                return new(process.ProcessId, native.StartTime.ToUniversalTime(), process.Name,
                    cpu ? native.PriorityClass : null, memory, io, efficiency, affinity, cpuSets);
            }
            catch (Exception ex) when (ex is ArgumentException or InvalidOperationException or System.ComponentModel.Win32Exception)
            {
                return null;
            }
        }

        /// <summary>Two changes to the same process instance undo together, back to the values before the first.</summary>
        public ProcessUndoSnapshot MergeOlder(ProcessUndoSnapshot? older) =>
            older is null || !older.Matches(this.ProcessId, this.StartedUtc)
                ? this
                : this with
                {
                    Cpu = older.Cpu ?? this.Cpu,
                    Memory = older.Memory ?? this.Memory,
                    Io = older.Io ?? this.Io,
                    Efficiency = older.Efficiency ?? this.Efficiency,
                    Affinity = older.Affinity ?? this.Affinity,
                    CpuSets = older.Affinity.HasValue ? older.CpuSets : this.CpuSets,
                };

        public bool IsSameInstanceRunning()
        {
            try
            {
                using var native = Process.GetProcessById(this.ProcessId);
                return !native.HasExited && this.Matches(native.Id, native.StartTime.ToUniversalTime());
            }
            catch (Exception ex) when (ex is ArgumentException or InvalidOperationException or System.ComponentModel.Win32Exception)
            {
                return false;
            }
        }

        /// <summary>Puts every captured value back. Returns null on success, otherwise the message to show.</summary>
        public async Task<string?> RestoreAsync(
            IProcessService processes,
            IProcessMemoryPriorityService? priorities,
            IProcessAffinityApplyCoordinator? affinity = null)
        {
            if (!this.IsSameInstanceRunning())
            {
                return ProcessOperationUserMessages.ProcessExited;
            }

            var process = new ProcessModel { ProcessId = this.ProcessId, Name = this.Name };
            if (this.Cpu.HasValue)
            {
                await processes.SetProcessPriority(process, this.Cpu.Value, ProcessPriorityWriteSource.ManualUiAction).ConfigureAwait(false);
            }

            if (this.Memory.HasValue || this.Io.HasValue || this.Efficiency.HasValue)
            {
                if (priorities == null)
                {
                    return "Memory and I/O priority are unavailable on this system.";
                }

                foreach (var result in new[]
                {
                    this.Memory is { } memory ? await priorities.SetMemoryPriorityAsync(process, memory).ConfigureAwait(false) : null,
                    this.Io is { } io ? await priorities.SetIoPriorityAsync(process, io).ConfigureAwait(false) : null,
                    this.Efficiency is { } mode ? await priorities.SetEfficiencyModeAsync(process, mode).ConfigureAwait(false) : null,
                })
                {
                    if (result is { Success: false })
                    {
                        return result.UserMessage;
                    }
                }
            }

            if (this.Affinity is { } mask)
            {
                affinity?.CancelPendingRuleCheck(this.ProcessId);
                var live = await processes.GetProcessByIdAsync(this.ProcessId).ConfigureAwait(false);
                if (live == null)
                {
                    return ProcessOperationUserMessages.ProcessExited;
                }

                // shortcut: an Ideal Processor assignment is not captured, so it is not undone; capture it if that mode gets used from tp.
                if (this.CpuSets is not { Count: > 0 })
                {
                    await processes.ClearProcessCpuSetAsync(live).ConfigureAwait(false);
                }
                else if (affinity != null)
                {
                    var selection = new bool[Math.Max(Environment.ProcessorCount, this.CpuSets.Max() + 1)];
                    foreach (var index in this.CpuSets)
                    {
                        selection[index] = true;
                    }

                    var result = await affinity.ApplyCoreSelectionAsync(live, selection, "Undo of a tp process set", CpuAssignmentMode.CpuSets).ConfigureAwait(false);
                    if (!result.Success)
                    {
                        return result.Message;
                    }
                }

                if (live.ProcessorAffinity != mask)
                {
                    await processes.SetProcessorAffinity(live, mask).ConfigureAwait(false);
                }
            }

            return null;
        }
    }
}
