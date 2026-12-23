namespace ThreadPilot.Services
{
    using System.Diagnostics;
    using ThreadPilot.Models;

    /// <summary>One delayed hard-affinity check per process, independent of priority verification.</summary>
    public sealed class PersistentRuleAffinityVerificationService(
        IPersistentProcessRuleStore ruleStore,
        IPersistentProcessRuleMatcher matcher,
        IApplicationSettingsService settings,
        IProcessService processes,
        IAffinityApplyService affinity,
        ISecurityService security,
        ProcessPolicyApplyGate gate,
        IActivityAuditService audit)
    {
        private readonly Dictionary<int, CancellationTokenSource> pending = new();

        internal static long? TargetMask(PersistentProcessRule rule)
        {
            if (!rule.IsEnabled || !rule.ApplyAffinityOnStart || !rule.VerifyAffinityAfterStart
                || rule.CpuAssignmentMode != CpuAssignmentMode.AffinityMask
                || rule.AffinityVerificationDelaySeconds is < PersistentProcessRule.MinAffinityVerificationDelaySeconds
                    or > PersistentProcessRule.MaxAffinityVerificationDelaySeconds)
            {
                return null;
            }

            return ProcessMask(rule);
        }

        internal static long? ProcessMask(PersistentProcessRule rule)
        {
            // A single process mask cannot describe per-thread, multi-group assignments.
            if (rule.CpuSelection?.LogicalProcessors.Any(cpu => cpu.Group != 0) == true)
            {
                return null;
            }

            var mask = rule.CpuSelection == null ? rule.LegacyAffinityMask : CpuSelection.ToLegacyAffinityMaskOrNull(rule.CpuSelection);
            return mask == 0 ? null : mask;
        }

        internal void MarkProcessExited(int processId)
        {
            lock (this.pending)
            {
                if (this.pending.Remove(processId, out var check))
                {
                    check.Cancel();
                }
            }
        }

        internal async Task ScheduleAsync(
            PersistentProcessRule rule,
            ProcessModel process,
            Func<ProcessModel, PersistentRuleApplyOptions>? getOptions,
            CancellationToken monitorLifetime)
        {
            if (TargetMask(rule) is not long target || monitorLifetime.IsCancellationRequested)
            {
                return;
            }

            int id = process.ProcessId;
            var started = process.StartTimeUtc ?? ProcessService.TryGetProcessStartTimeUtc(id);
            if (started == null)
            {
                return;
            }

            var remaining = started.Value.AddSeconds(rule.AffinityVerificationDelaySeconds) - DateTime.UtcNow;
            if (remaining <= TimeSpan.Zero || remaining > TimeSpan.FromSeconds(rule.AffinityVerificationDelaySeconds))
            {
                return; // A snapshot of an older process has already received the initial rule application.
            }

            using var check = CancellationTokenSource.CreateLinkedTokenSource(monitorLifetime);
            lock (this.pending)
            {
                if (!this.pending.TryAdd(id, check))
                {
                    return;
                }
            }

            try
            {
                await Task.Delay(remaining, check.Token).ConfigureAwait(false);
                using var lease = await gate.EnterAsync(check.Token).ConfigureAwait(false);
                var live = await processes.GetProcessByIdAsync(id).ConfigureAwait(false);
                if (live == null || live.StartTimeUtc != started || live.ProcessorAffinity == 0
                    || live.Classification is ProcessClassification.ProtectedOrAccessDenied or ProcessClassification.Terminated)
                {
                    return;
                }

                var current = PersistentRuleResolution.MatchInApplyOrder(await ruleStore.LoadAsync().ConfigureAwait(false), live, matcher)
                    .LastOrDefault(candidate => candidate.ApplyAffinityOnStart);
                if (current == null || current.Id != rule.Id || current.UpdatedAt != rule.UpdatedAt
                    || current.AffinityVerificationDelaySeconds != rule.AffinityVerificationDelaySeconds || TargetMask(current) != target
                    || !settings.Settings.ApplyPersistentRulesOnProcessStart || !settings.Settings.EnableAutomationMonitoring
                    || GameBoostProcessLists.IsApoGame(settings.Settings, live.Name, live.ExecutablePath)
                    || getOptions?.Invoke(live).HasFlag(PersistentRuleApplyOptions.PreserveAffinity) == true)
                {
                    return;
                }

                check.Token.ThrowIfCancellationRequested();
                var before = live.ProcessorAffinity;
                var label = $"{live.Name} (PID {id}) +{rule.AffinityVerificationDelaySeconds}s";
                if (before == target)
                {
                    await audit.LogInfoAsync("Rules", $"{label} affinity verified: 0x{target:X}.").ConfigureAwait(false);
                    return;
                }

                using var original = Process.GetProcessById(id);
                if (original.StartTime.ToUniversalTime() != started || security.IsProtected(original))
                {
                    return;
                }

                check.Token.ThrowIfCancellationRequested();
                var result = await affinity.ApplyAsync(live, target, CpuAssignmentMode.AffinityMask).ConfigureAwait(false);
                if (result.Success && result.VerifiedMask == target)
                {
                    await audit.LogSuccessAsync("Rules", $"{label} affinity restored: 0x{before:X} -> 0x{target:X}.").ConfigureAwait(false);
                }
                else
                {
                    await audit.LogWarningAsync("Rules", $"{label} affinity restore failed: 0x{before:X} -> 0x{target:X}.", result.Message).ConfigureAwait(false);
                }
            }
            finally
            {
                lock (this.pending)
                {
                    if (this.pending.GetValueOrDefault(id) == check)
                    {
                        this.pending.Remove(id);
                    }
                }
            }
        }
    }
}
