namespace ThreadPilot.Services
{
    using System.Diagnostics;
    using ThreadPilot.Helpers;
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

        // The process exited, or the user changed its cores: the saved mask must not be put back.
        internal void CancelPending(int processId)
        {
            lock (this.pending)
            {
                if (this.pending.Remove(processId, out var check))
                {
                    check.Cancel();
                }
            }
        }

        /// <summary>Returns why the saved mask could not be restored, or null.</summary>
        internal async Task<string?> ScheduleAsync(
            PersistentProcessRule rule,
            ProcessModel process,
            Func<ProcessModel, PersistentRuleApplyOptions>? getOptions,
            CancellationToken monitorLifetime)
        {
            if (TargetMask(rule) is not long target || monitorLifetime.IsCancellationRequested)
            {
                return null;
            }

            int id = process.ProcessId;
            var started = process.StartTimeUtc ?? ProcessService.TryGetProcessStartTimeUtc(id);
            if (started == null)
            {
                return null;
            }

            var remaining = started.Value.AddSeconds(rule.AffinityVerificationDelaySeconds) - DateTime.UtcNow;
            if (remaining <= TimeSpan.Zero || remaining > TimeSpan.FromSeconds(rule.AffinityVerificationDelaySeconds))
            {
                return null; // A snapshot of an older process has already received the initial rule application.
            }

            using var check = CancellationTokenSource.CreateLinkedTokenSource(monitorLifetime);
            lock (this.pending)
            {
                if (!this.pending.TryAdd(id, check))
                {
                    return null;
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
                    return null;
                }

                var current = PersistentRuleResolution.MatchInApplyOrder(await ruleStore.LoadAsync().ConfigureAwait(false), live, matcher)
                    .LastOrDefault(candidate => candidate.ApplyAffinityOnStart);
                if (current == null || current.Id != rule.Id || current.UpdatedAt != rule.UpdatedAt
                    || current.AffinityVerificationDelaySeconds != rule.AffinityVerificationDelaySeconds || TargetMask(current) != target
                    || !settings.Settings.ApplyPersistentRulesOnProcessStart || !settings.Settings.EnableAutomationMonitoring
                    || GameBoostProcessLists.IsApoGame(settings.Settings, live.Name, live.ExecutablePath)
                    || getOptions?.Invoke(live).HasFlag(PersistentRuleApplyOptions.PreserveAffinity) == true)
                {
                    return null;
                }

                check.Token.ThrowIfCancellationRequested();
                var before = live.ProcessorAffinity;
                var label = $"{live.Name} (PID {id}) +{rule.AffinityVerificationDelaySeconds}s";
                if (before == target)
                {
                    await audit.LogInfoAsync("Rules", UiText.Text("Msg_Affinity_Verified", "{0} affinity verified: {1}.", label, $"0x{target:X}")).ConfigureAwait(false);
                    return null;
                }

                using var original = Process.GetProcessById(id);
                if (original.StartTime.ToUniversalTime() != started || security.IsProtected(original))
                {
                    return null;
                }

                check.Token.ThrowIfCancellationRequested();
                var result = await affinity.ApplyAsync(live, target, CpuAssignmentMode.AffinityMask).ConfigureAwait(false);
                if (result.Success && result.VerifiedMask == target)
                {
                    await audit.LogSuccessAsync("Rules", UiText.Text("Msg_Affinity_Restored", "{0} affinity restored: {1} -> {2}.", label, $"0x{before:X}", $"0x{target:X}")).ConfigureAwait(false);
                    return null;
                }

                await audit.LogWarningAsync("Rules", UiText.Text("Msg_Affinity_RestoreFailed", "{0} affinity restore failed: {1} -> {2}.", label, $"0x{before:X}", $"0x{target:X}"), result.Message).ConfigureAwait(false);
                return result.Message;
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
