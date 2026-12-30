namespace ThreadPilot.Services.Cli
{
    using System;
    using System.Collections.Concurrent;
    using System.Collections.Generic;
    using System.Diagnostics;
    using System.Globalization;
    using System.Linq;
    using System.Threading.Tasks;
    using ThreadPilot.Cli.Protocol;
    using ThreadPilot.Helpers;
    using ThreadPilot.Models;

    /// <summary>
    /// The "process" group, write side: set (live process only; --save-rule also saves a rule, decision 13) and undo.
    /// Same services and guardrails as the Process tab; the CPU assignment mode is the app's default, as in the tab.
    /// </summary>
    public static class ProcessActionCliCommands
    {
        public static void Register(
            CliCommandDispatcher dispatcher,
            IProcessService processes,
            IProcessMemoryPriorityService priorities,
            IProcessAffinityApplyCoordinator affinity,
            IProcessRuleCreationService rules,
            ICoreMaskService masks,
            ICpuTopologyService topology,
            IApplicationSettingsService settings,
            ISecurityService security)
        {
            // What tp changed on each process since the app started; "process undo" puts it back.
            var undo = new ConcurrentDictionary<int, ProcessUndoSnapshot>();

            dispatcher.RegisterWrite("process.set", async (args, dryRun, ct) =>
            {
                var priority = CliArgs.Enum<ProcessPriorityClass>(args, "priority");
                var memory = CliArgs.Enum<ProcessMemoryPriority>(args, "memory");
                var io = CliArgs.Enum<ProcessIoPriority>(args, "io");
                var efficiency = CliArgs.Enum<ProcessEfficiencyMode>(args, "efficiency");
                var affinityText = CliArgs.String(args, "affinity");
                var saveRule = CliArgs.Bool(args, "saveRule");
                if (priority is null && memory is null && io is null && efficiency is null && affinityText is null)
                {
                    throw new ArgumentException("Nothing to set: give --priority, --affinity, --io, --memory or --efficiency.");
                }

                if (priority is { } blocked && ProcessPriorityGuardrails.IsBlocked(blocked))
                {
                    throw new ArgumentException(ProcessOperationUserMessages.RealtimePriorityBlocked);
                }

                var cpus = affinityText is null ? null : ResolveAffinity(affinityText, masks, topology);
                var mode = settings.Settings.DefaultCpuAssignmentMode;
                var targets = await ProcessCliCommands.FindAsync(processes, CliArgs.Required(args, "target"), CliArgs.String(args, "path")).ConfigureAwait(false);
                var changes = new List<CliChange>();
                foreach (var process in targets)
                {
                    ct.ThrowIfCancellationRequested();
                    var label = Label(process);
                    var memoryBefore = memory is null ? null : await priorities.GetMemoryPriorityAsync(process).ConfigureAwait(false);
                    var ioBefore = io is null ? null : await priorities.GetIoPriorityAsync(process).ConfigureAwait(false);
                    var efficiencyBefore = efficiency is null ? null : await priorities.GetEfficiencyModeAsync(process).ConfigureAwait(false);
                    var cpuSetsBefore = cpus is null ? null : await processes.GetCpuAssignmentLogicalProcessorIndexesAsync(process, CpuAssignmentMode.CpuSets).ConfigureAwait(false);
                    var affinityBefore = cpus is null ? null : AffinityText(process.ProcessorAffinity, cpuSetsBefore);

                    if (dryRun)
                    {
                        if (priority.HasValue && ForegroundMaskShortcutService.IsBlocked(security, process, "SetProcessPriority"))
                        {
                            changes.Add(Refused(process, label, "priority", ProcessCliCommands.PriorityText(process.Priority)));
                        }
                        else
                        {
                            Add(changes, label, "priority", ProcessCliCommands.PriorityText(process.Priority), priority);
                        }

                        Add(changes, label, "memory", memoryBefore?.ToString(), memory);
                        Add(changes, label, "io", ioBefore?.ToString(), io);
                        Add(changes, label, "efficiency", efficiencyBefore?.ToString(), efficiency);
                        if (cpus != null)
                        {
                            changes.Add(ForegroundMaskShortcutService.IsBlocked(security, process, "SetProcessAffinity")
                                ? Refused(process, label, "affinity", affinityBefore)
                                : CliChange.Planned(label, "affinity", affinityBefore, cpus.Label));
                        }

                        continue;
                    }

                    var snapshot = ProcessUndoSnapshot.Capture(
                        process,
                        cpu: priority.HasValue,
                        memory: memoryBefore,
                        io: ioBefore,
                        efficiency: efficiencyBefore,
                        affinity: cpus is null ? null : process.ProcessorAffinity,
                        cpuSets: cpuSetsBefore);

                    if (priority is { } p)
                    {
                        changes.Add(await RunAsync(label, "priority", ProcessCliCommands.PriorityText(process.Priority), async () =>
                        {
                            await processes.SetProcessPriority(process, p, ProcessPriorityWriteSource.ManualUiAction).ConfigureAwait(false);
                            await processes.RefreshProcessInfo(process).ConfigureAwait(false);
                            var warning = ProcessPriorityGuardrails.GetWarning(p);
                            return (process.Priority.ToString(), string.IsNullOrWhiteSpace(warning) ? null : warning);
                        }).ConfigureAwait(false));
                    }

                    if (memory is { } m)
                    {
                        changes.Add(await RunAsync(label, "memory", memoryBefore?.ToString(), () => Result(priorities.SetMemoryPriorityAsync(process, m), m)).ConfigureAwait(false));
                    }

                    if (io is { } i)
                    {
                        changes.Add(await RunAsync(label, "io", ioBefore?.ToString(), () => Result(priorities.SetIoPriorityAsync(process, i), i)).ConfigureAwait(false));
                    }

                    if (efficiency is { } e)
                    {
                        changes.Add(await RunAsync(label, "efficiency", efficiencyBefore?.ToString(), () => Result(priorities.SetEfficiencyModeAsync(process, e), e)).ConfigureAwait(false));
                    }

                    if (cpus != null)
                    {
                        changes.Add(await RunAsync(label, "affinity", affinityBefore, async () =>
                        {
                            if (cpus.Selection is null)
                            {
                                affinity.CancelPendingRuleCheck(process.ProcessId);
                                return await processes.ClearProcessCpuSetAsync(process).ConfigureAwait(false)
                                    ? (cpus.Label, null)
                                    : throw new InvalidOperationException(ProcessOperationUserMessages.AccessDenied);
                            }

                            var result = await affinity.ApplyCoreSelectionAsync(process, cpus.Selection, "tp process set", mode).ConfigureAwait(false);
                            return result.Success || result.FailureReason == AffinityApplyFailureReason.VerificationMismatch
                                ? ($"{cpus.Label} ({result.EffectiveMode})", result.Success ? null : result.Message)
                                : throw new InvalidOperationException(result.Message);
                        }).ConfigureAwait(false));
                    }

                    if (snapshot != null && changes.Any(c => c.Target == label && c.Status == CliChange.Applied))
                    {
                        undo.AddOrUpdate(process.ProcessId, snapshot, (_, older) => snapshot.MergeOlder(older));
                    }
                }

                if (saveRule)
                {
                    var first = targets[0];
                    if (dryRun)
                    {
                        changes.Add(CliChange.Planned(first.Name, "rule", null, "save"));
                    }
                    else
                    {
                        var payload = new ProcessRuleCreationPayload
                        {
                            Priority = priority,
                            MemoryPriority = memory,
                            IoPriority = io,
                            EfficiencyMode = efficiency,
                            PreventSystemSleepWhileRunning = first.IsIdleServerDisabled,
                            CpuAssignmentMode = mode,
                        };
                        var saved = await rules.SaveRuleAsync(first, payload, cpus?.Selection, ct).ConfigureAwait(false);
                        changes.Add(new CliChange(first.Name, "rule", null, saved.Rule?.Name, saved.Success ? CliChange.Applied : CliChange.Failed, saved.UserMessage));
                    }
                }

                return changes;
            });

            dispatcher.RegisterWrite("process.undo", async (args, dryRun, ct) =>
            {
                var targets = await ProcessCliCommands.FindAsync(processes, CliArgs.Required(args, "target"), CliArgs.String(args, "path")).ConfigureAwait(false);
                var snapshots = targets
                    .Select(p => undo.TryGetValue(p.ProcessId, out var s) && s.IsSameInstanceRunning() ? s : null)
                    .OfType<ProcessUndoSnapshot>()
                    .ToList();
                if (snapshots.Count == 0)
                {
                    throw new CliCommandException(CliErrorCodes.NotFound, "Nothing to undo: only changes made with 'tp process set' since ThreadPilot started can be undone.");
                }

                var changes = new List<CliChange>();
                foreach (var snapshot in snapshots)
                {
                    var label = $"{snapshot.Name} ({snapshot.ProcessId})";
                    var restored = new List<(string Setting, string Value)>();
                    Restored(restored, "priority", snapshot.Cpu);
                    Restored(restored, "memory", snapshot.Memory);
                    Restored(restored, "io", snapshot.Io);
                    Restored(restored, "efficiency", snapshot.Efficiency);
                    if (snapshot.Affinity is { } mask)
                    {
                        restored.Add(("affinity", AffinityText(mask, snapshot.CpuSets)));
                    }

                    if (dryRun)
                    {
                        changes.AddRange(restored.Select(r => CliChange.Planned(label, r.Setting, null, r.Value)));
                        continue;
                    }

                    string? error;
                    try
                    {
                        error = await snapshot.RestoreAsync(processes, priorities, affinity).ConfigureAwait(false);
                    }
                    catch (Exception ex) when (ex is not OperationCanceledException)
                    {
                        error = ex.Message;
                    }

                    if (error is null || error == ProcessOperationUserMessages.ProcessExited)
                    {
                        undo.TryRemove(snapshot.ProcessId, out _);
                    }

                    changes.AddRange(restored.Select(r => new CliChange(label, r.Setting, null, r.Value, error is null ? CliChange.Applied : CliChange.Failed, error)));
                }

                return changes;
            });
        }

        /// <summary>
        /// --affinity: "clear" (remove CPU Sets, like the Process tab menu), a hex mask (0xF0), a CPU list (0-3,8),
        /// or the name of a mask ('tp mask list') or of a topology preset ('tp topology show').
        /// </summary>
        internal static AffinityRequest ResolveAffinity(string text, ICoreMaskService masks, ICpuTopologyService topology)
        {
            text = text.Trim();
            var count = topology.CurrentTopology?.TotalLogicalCores is > 0 and var cores ? cores : Environment.ProcessorCount;
            if (string.Equals(text, "clear", StringComparison.OrdinalIgnoreCase))
            {
                return new AffinityRequest("CPU Sets cleared", null);
            }

            bool[] selection;
            if (text.StartsWith("0x", StringComparison.OrdinalIgnoreCase))
            {
                if (!ulong.TryParse(text.AsSpan(2), NumberStyles.HexNumber, CultureInfo.InvariantCulture, out var bits) || bits == 0)
                {
                    throw new ArgumentException($"'{text}' is not a valid hex CPU mask.");
                }

                selection = FromBits(bits, count, text);
            }
            else if (text.All(c => char.IsAsciiDigit(c) || c is ',' or '-' or ' '))
            {
                selection = FromList(text, count);
            }
            else if (masks.AvailableMasks.FirstOrDefault(m => string.Equals(m.Name, text, StringComparison.OrdinalIgnoreCase)) is { } mask)
            {
                selection = mask.BoolMask.ToArray();
                text = $"mask {mask.Name}";
            }
            else if (topology.GetAffinityPresets().FirstOrDefault(p => string.Equals(p.Name, text, StringComparison.OrdinalIgnoreCase)) is { } preset)
            {
                if (!preset.IsAvailable)
                {
                    throw new ArgumentException($"Preset '{preset.Name}' is not available here: {preset.UnavailableReason}");
                }

                selection = FromBits(unchecked((ulong)preset.AffinityMask), count, preset.Name);
                text = $"preset {preset.Name}";
            }
            else
            {
                throw new CliCommandException(CliErrorCodes.NotFound, $"'{text}' is not a CPU list, a hex mask, a mask or a preset. See 'tp mask list' and 'tp topology show'.");
            }

            return selection.Any(s => s)
                ? new AffinityRequest(text, selection)
                : throw new ArgumentException($"'{text}' selects no CPU.");
        }

        private static bool[] FromBits(ulong bits, int count, string text)
        {
            if (count < 64 && bits >> count != 0)
            {
                throw new ArgumentException($"'{text}' selects CPUs beyond the {count} this system has.");
            }

            return Enumerable.Range(0, Math.Min(count, 64)).Select(i => (bits & (1UL << i)) != 0).ToArray();
        }

        private static bool[] FromList(string text, int count)
        {
            var selection = new bool[count];
            foreach (var part in text.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
            {
                var range = part.Split('-', StringSplitOptions.TrimEntries);
                if (range.Length is < 1 or > 2
                    || !int.TryParse(range[0], NumberStyles.None, CultureInfo.InvariantCulture, out var from)
                    || !int.TryParse(range[^1], NumberStyles.None, CultureInfo.InvariantCulture, out var to)
                    || from > to)
                {
                    throw new ArgumentException($"'{part}' is not a CPU number or range (e.g. 0-3,8).");
                }

                if (to >= count)
                {
                    throw new ArgumentException($"CPU {to} does not exist: this system has CPUs 0-{count - 1}.");
                }

                for (var cpu = from; cpu <= to; cpu++)
                {
                    selection[cpu] = true;
                }
            }

            return selection;
        }

        private static string Label(ProcessModel process) => $"{process.Name} ({process.ProcessId})";

        private static string AffinityText(long mask, IReadOnlyList<int>? cpuSets) =>
            cpuSets is { Count: > 0 } ? $"{ProcessCliCommands.Hex(mask)}, CPU Sets {string.Join(",", cpuSets)}" : ProcessCliCommands.Hex(mask);

        private static void Add<T>(List<CliChange> changes, string label, string setting, string? before, T? after)
            where T : struct
        {
            if (after.HasValue)
            {
                changes.Add(CliChange.Planned(label, setting, before, after.Value.ToString()));
            }
        }

        private static void Restored<T>(List<(string, string)> restored, string setting, T? value)
            where T : struct
        {
            if (value.HasValue)
            {
                restored.Add((setting, value.Value.ToString()!));
            }
        }

        private static async Task<(string After, string? Message)> Result<T>(Task<ProcessOperationResult> operation, T value)
        {
            var result = await operation.ConfigureAwait(false);
            return result.Success ? (value!.ToString()!, null) : throw new InvalidOperationException(result.UserMessage);
        }

        /// <summary>One setting on one process: a failure is reported in the change, so the other settings still run.</summary>
        // A dry run gives the answer the real change would get.
        private static CliChange Refused(ProcessModel process, string label, string setting, string? before) =>
            new(label, setting, before, null, CliChange.Failed, UiText.Text("Msg_MaskShortcut_Protected", "{0} is protected: ThreadPilot does not change it.", process.Name));

        private static async Task<CliChange> RunAsync(string label, string setting, string? before, Func<Task<(string After, string? Message)>> apply)
        {
            try
            {
                var (after, message) = await apply().ConfigureAwait(false);
                return new CliChange(label, setting, before, after, CliChange.Applied, message);
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                return new CliChange(label, setting, before, null, CliChange.Failed, ex.Message);
            }
        }

        internal sealed record AffinityRequest(string Label, bool[]? Selection);
    }
}
