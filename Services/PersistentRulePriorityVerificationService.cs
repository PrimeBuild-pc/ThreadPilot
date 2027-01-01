namespace ThreadPilot.Services
{
    using System.Collections.Concurrent;
    using System.Diagnostics;
    using Microsoft.Extensions.Logging;
    using ThreadPilot.Helpers;
    using ThreadPilot.Models;

    public interface IPersistentRulePriorityVerificationService
    {
        void ScheduleDelayedVerification(PersistentRuleAutoApplyResult result, ProcessModel process, string source);

        void MarkProcessExited(int processId);

        /// <summary>False: the applied priority was changed back. True: the retry put it in place again.</summary>
        event Action<PersistentRuleAutoApplyResult, bool>? PriorityChecked;
    }

    public sealed class PersistentRulePriorityVerificationService : IPersistentRulePriorityVerificationService
    {
        private static readonly TimeSpan[] DefaultDelays = [TimeSpan.FromSeconds(1), TimeSpan.FromSeconds(3)];
        private static readonly TimeSpan DefaultRetryDelay = TimeSpan.FromSeconds(4); // ponytail: one conservative startup-settling retry; no polling.

        // Some games reset their own priority once they finish starting, well after the early checks (Assetto Corsa
        // Competizione went back to Normal within ~66 s once). One more look, sharing the single retry; still no polling.
        private static readonly TimeSpan DefaultLateDelay = TimeSpan.FromSeconds(90);

        private readonly IProcessService processService;
        private readonly ILogger<PersistentRulePriorityVerificationService> logger;
        private readonly IActivityAuditService? activityAuditService;
        private readonly IPersistentProcessRuleStore? ruleStore;
        private readonly IPersistentProcessRuleMatcher? matcher;
        private readonly IReadOnlyList<TimeSpan> delays;
        private readonly TimeSpan retryDelay;
        private readonly TimeSpan? lateDelay;
        private readonly Func<TimeSpan, CancellationToken, Task> delayAsync;
        private readonly ConcurrentDictionary<RetryKey, byte> retryUsed = new();
        private readonly ConcurrentDictionary<RetryKey, CancellationTokenSource> pendingRetries = new();

        public PersistentRulePriorityVerificationService(
            IProcessService processService,
            ILogger<PersistentRulePriorityVerificationService> logger,
            IActivityAuditService? activityAuditService = null,
            IPersistentProcessRuleStore? ruleStore = null,
            IPersistentProcessRuleMatcher? matcher = null)
            : this(processService, logger, activityAuditService, ruleStore, matcher, DefaultDelays, DefaultRetryDelay, Task.Delay, DefaultLateDelay)
        {
        }

        public PersistentRulePriorityVerificationService(
            IProcessService processService,
            ILogger<PersistentRulePriorityVerificationService> logger,
            IActivityAuditService? activityAuditService,
            IReadOnlyList<TimeSpan> delays,
            Func<TimeSpan, CancellationToken, Task> delayAsync)
            : this(processService, logger, activityAuditService, null, null, delays, DefaultRetryDelay, delayAsync)
        {
        }

        public PersistentRulePriorityVerificationService(
            IProcessService processService,
            ILogger<PersistentRulePriorityVerificationService> logger,
            IActivityAuditService? activityAuditService,
            IPersistentProcessRuleStore? ruleStore,
            IPersistentProcessRuleMatcher? matcher,
            IReadOnlyList<TimeSpan> delays,
            TimeSpan retryDelay,
            Func<TimeSpan, CancellationToken, Task> delayAsync,
            TimeSpan? lateDelay = null)
        {
            this.processService = processService ?? throw new ArgumentNullException(nameof(processService));
            this.logger = logger ?? throw new ArgumentNullException(nameof(logger));
            this.activityAuditService = activityAuditService;
            this.ruleStore = ruleStore;
            this.matcher = matcher;
            this.delays = delays?.Take(2).ToArray() ?? DefaultDelays;
            this.retryDelay = retryDelay < TimeSpan.Zero ? DefaultRetryDelay : retryDelay;
            this.delayAsync = delayAsync ?? Task.Delay;
            this.lateDelay = lateDelay > TimeSpan.Zero ? lateDelay : null;
        }

        public event Action<PersistentRuleAutoApplyResult, bool>? PriorityChecked;

        public void ScheduleDelayedVerification(PersistentRuleAutoApplyResult result, ProcessModel process, string source)
        {
            if (!ShouldVerify(result))
            {
                return;
            }

            TaskSafety.FireAndForget(
                this.VerifyDelayedAsync(result, process, source, CancellationToken.None),
                ex => this.logger.LogDebug(ex, "Persistent rule delayed priority verification failed"));
        }

        public void MarkProcessExited(int processId)
        {
            foreach (var key in this.pendingRetries.Keys.Where(key => key.ProcessId == processId))
            {
                if (this.pendingRetries.TryRemove(key, out var cts))
                {
                    cts.Cancel();
                    cts.Dispose();
                }
            }

            foreach (var key in this.retryUsed.Keys.Where(key => key.ProcessId == processId))
            {
                this.retryUsed.TryRemove(key, out _);
            }
        }

        public async Task VerifyDelayedAsync(
            PersistentRuleAutoApplyResult result,
            ProcessModel process,
            string source,
            CancellationToken cancellationToken = default)
        {
            ArgumentNullException.ThrowIfNull(result);
            ArgumentNullException.ThrowIfNull(process);

            if (!ShouldVerify(result))
            {
                return;
            }

            var requested = result.RequestedPriority!.Value;
            for (var i = 0; i < this.delays.Count; i++)
            {
                var phase = i == 0 ? "delayed" : $"delayed-{i + 1}";
                try
                {
                    await this.delayAsync(this.delays[i], cancellationToken).ConfigureAwait(false);
                    await this.processService.RefreshProcessInfo(process).ConfigureAwait(false);
                    var observed = process.Priority;
                    if (observed == requested)
                    {
                        await this.LogVerifiedAsync(result, process, source, phase, requested, observed, attempt: 0).ConfigureAwait(false);
                        continue;
                    }

                    await this.LogRevertedAsync(result, process, source, phase, requested, observed).ConfigureAwait(false);
                    await this.ScheduleRetryAsync(result, process, source, requested, observed).ConfigureAwait(false);
                    return;
                }
                catch (Exception ex) when (ex is not OperationCanceledException)
                {
                    var isExited = AffinityApplyExceptionClassifier.IsProcessExited(ex);
                    this.logger.Log(
                        isExited ? LogLevel.Debug : LogLevel.Warning,
                        ex,
                        "Persistent rule delayed priority verification unavailable for rule {RuleId} on process {ProcessName} (PID: {ProcessId}). Source: {Source}; requested: {RequestedPriority}; phase: {Phase}; path: {ExecutablePath}",
                        result.RuleId,
                        result.ProcessName,
                        result.ProcessId,
                        source,
                        requested,
                        phase,
                        process.ExecutablePath);
                    await this.LogActivityAsync(
                        "PersistentRulePriorityVerificationUnavailable",
                        UiText.Text("Msg_PriorityCheck_Unavailable", "Could not verify saved priority for {0}: {1}", result.ProcessName, ex.Message),
                        result,
                        process,
                        source,
                        phase,
                        requested,
                        observed: null,
                        attempt: 0,
                        reason: ex.Message).ConfigureAwait(false);
                    return;
                }
            }

            await this.VerifyLateAsync(result, process, source, requested, cancellationToken).ConfigureAwait(false);
        }

        // The early checks passed. A process that exits before this is simply gone, not a failed check, so it is skipped quietly.
        private async Task VerifyLateAsync(PersistentRuleAutoApplyResult result, ProcessModel process, string source, ProcessPriorityClass requested, CancellationToken cancellationToken)
        {
            if (this.lateDelay is not TimeSpan delay)
            {
                return;
            }

            const string phase = "late";
            try
            {
                await this.delayAsync(delay, cancellationToken).ConfigureAwait(false);
                if (!await this.processService.IsProcessStillRunning(process).ConfigureAwait(false))
                {
                    return;
                }

                await this.processService.RefreshProcessInfo(process).ConfigureAwait(false);
                var observed = process.Priority;
                if (observed == requested)
                {
                    await this.LogVerifiedAsync(result, process, source, phase, requested, observed, attempt: 0).ConfigureAwait(false);
                    return;
                }

                await this.LogRevertedAsync(result, process, source, phase, requested, observed).ConfigureAwait(false);
                await this.ScheduleRetryAsync(result, process, source, requested, observed).ConfigureAwait(false);
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                this.logger.LogDebug(ex, "Late priority verification skipped for {ProcessName} (PID: {ProcessId})", result.ProcessName, result.ProcessId);
            }
        }

        private async Task ScheduleRetryAsync(PersistentRuleAutoApplyResult result, ProcessModel process, string source, ProcessPriorityClass requested, ProcessPriorityClass observed)
        {
            if (this.ruleStore == null || this.matcher == null)
            {
                return;
            }

            var signature = await this.GetCurrentRuleSignature(result.RuleId).ConfigureAwait(false);
            if (signature == null)
            {
                TaskSafety.FireAndForget(
                    this.LogRetrySkippedAsync(result, process, source, "rule-not-found", requested, observed, "delayed"),
                    _ => { });
                return;
            }

            var key = new RetryKey(result.ProcessId, signature);
            if (!this.retryUsed.TryAdd(key, 0))
            {
                TaskSafety.FireAndForget(
                    this.LogRetrySkippedAsync(result, process, source, "retry-already-used", requested, observed, "delayed"),
                    _ => { });
                return;
            }

            var cts = new CancellationTokenSource();
            if (!this.pendingRetries.TryAdd(key, cts))
            {
                cts.Dispose();
                return;
            }

            TaskSafety.FireAndForget(
                this.LogActivityAsync(
                    "PersistentRulePriorityRetryScheduled",
                    UiText.Text("Msg_PriorityCheck_RetryScheduled", "Scheduled one priority retry for {0}: requested {1}, observed {2}.", result.ProcessName, LocalizedTexts.Priority(requested), LocalizedTexts.Priority(observed)),
                    result,
                    process,
                    source,
                    "delayed",
                    requested,
                    observed,
                    attempt: 1,
                    reason: $"retry-delay={this.retryDelay.TotalSeconds:0.#}s"),
                _ => { });

            TaskSafety.FireAndForget(
                this.RunRetryAsync(key, result, process, source, requested, cts.Token),
                ex => this.logger.LogDebug(ex, "Persistent rule priority retry failed"));
        }

        private async Task RunRetryAsync(RetryKey key, PersistentRuleAutoApplyResult result, ProcessModel process, string source, ProcessPriorityClass requested, CancellationToken cancellationToken)
        {
            try
            {
                await this.delayAsync(this.retryDelay, cancellationToken).ConfigureAwait(false);
                var rule = await this.GetRetryRuleAsync(result.RuleId, key.RuleSignature, process).ConfigureAwait(false);
                if (rule == null)
                {
                    await this.LogRetrySkippedAsync(result, process, source, "rule-disabled-or-not-matching", requested, process.Priority, "retry-immediate").ConfigureAwait(false);
                    return;
                }

                if (process.Classification == ProcessClassification.ProtectedOrAccessDenied)
                {
                    await this.LogRetrySkippedAsync(result, process, source, "protected-or-access-denied", requested, process.Priority, "retry-immediate").ConfigureAwait(false);
                    return;
                }

                if (!await this.processService.IsProcessStillRunning(process).ConfigureAwait(false))
                {
                    await this.LogRetrySkippedAsync(result, process, source, "process-exited", requested, process.Priority, "retry-immediate").ConfigureAwait(false);
                    return;
                }

                await this.processService.RefreshProcessInfo(process).ConfigureAwait(false);
                if (process.Priority == requested)
                {
                    await this.LogRetryVerifiedAsync(result, process, source, "retry-immediate", requested, process.Priority).ConfigureAwait(false);
                    return;
                }

                await this.processService.SetProcessPriority(process, requested, ProcessPriorityWriteSource.PersistentRuleRetry).ConfigureAwait(false);
                await this.processService.RefreshProcessInfo(process).ConfigureAwait(false);
                if (process.Priority == requested)
                {
                    await this.LogRetryVerifiedAsync(result, process, source, "retry-immediate", requested, process.Priority).ConfigureAwait(false);
                }
                else
                {
                    await this.LogActivityAsync(
                        "PersistentRulePriorityRetryNotObserved",
                        UiText.Text("Msg_PriorityCheck_RetryNotObserved", "Priority retry for {0} was not observed: requested {1}, observed {2}.", result.ProcessName, LocalizedTexts.Priority(requested), LocalizedTexts.Priority(process.Priority)),
                        result,
                        process,
                        source,
                        "retry-immediate",
                        requested,
                        process.Priority,
                        attempt: 1).ConfigureAwait(false);
                    return;
                }

                var finalDelay = this.delays.Count > 0 ? this.delays[^1] : TimeSpan.Zero;
                await this.delayAsync(finalDelay, cancellationToken).ConfigureAwait(false);
                await this.processService.RefreshProcessInfo(process).ConfigureAwait(false);
                if (process.Priority == requested)
                {
                    await this.LogRetryVerifiedAsync(result, process, source, "retry-delayed", requested, process.Priority).ConfigureAwait(false);
                    return;
                }

                this.PriorityChecked?.Invoke(result, false);
                await this.LogActivityAsync(
                    "PersistentRulePriorityRetryReverted",
                    UiText.Text("Msg_PriorityCheck_RetryReverted", "Priority retry for {0} reverted again: requested {1}, observed {2}.", result.ProcessName, LocalizedTexts.Priority(requested), LocalizedTexts.Priority(process.Priority)),
                    result,
                    process,
                    source,
                    "retry-delayed",
                    requested,
                    process.Priority,
                    attempt: 1).ConfigureAwait(false);
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                var reason = AffinityApplyExceptionClassifier.IsProcessExited(ex) ? "process-exited" :
                    AffinityApplyExceptionClassifier.IsAccessDenied(ex) || AffinityApplyExceptionClassifier.IsAntiCheatLikely(ex) ? "access-denied-or-protected" : ex.Message;
                var action = reason switch
                {
                    "process-exited" => "PersistentRulePriorityRetrySkipped",
                    "access-denied-or-protected" => "PersistentRulePriorityRetrySkippedDenied",
                    _ => "PersistentRulePriorityRetryFailed",
                };
                await this.LogActivityAsync(action, UiText.Text("Msg_PriorityCheck_RetryDidNotRun", "Priority retry for {0} did not run: {1}.", result.ProcessName, DescribeReason(reason)), result, process, source, "retry-immediate", requested, null, 1, reason).ConfigureAwait(false);
            }
            finally
            {
                if (this.pendingRetries.TryRemove(key, out var cts))
                {
                    cts.Dispose();
                }
            }
        }

        private async Task<string?> GetCurrentRuleSignature(string ruleId)
        {
            var rule = (await this.ruleStore!.LoadAsync().ConfigureAwait(false)).FirstOrDefault(rule => rule.Id == ruleId);
            return rule == null ? null : PersistentRuleRuntimeKeys.GetRuleSignature(rule);
        }

        private async Task<PersistentProcessRule?> GetRetryRuleAsync(string ruleId, string ruleSignature, ProcessModel process)
        {
            var rules = await this.ruleStore!.LoadAsync().ConfigureAwait(false);
            var rule = rules.FirstOrDefault(rule => rule.Id == ruleId);
            return rule != null &&
                rule.IsEnabled &&
                PersistentRuleRuntimeKeys.GetRuleSignature(rule) == ruleSignature &&
                this.matcher!.IsMatch(rule, process) &&
                // A game-specific rule saved since then owns the priority: do not put the all-games one back.
                (!rule.AppliesToAllGames || PersistentRuleResolution.MatchInApplyOrder(rules, process, this.matcher)
                    .Any(effective => effective.Id == ruleId && effective.ApplyPriorityOnStart))
                    ? rule
                    : null;
        }

        private static bool ShouldVerify(PersistentRuleAutoApplyResult result) =>
            result.PriorityVerified && result.RequestedPriority.HasValue;

        private Task LogVerifiedAsync(PersistentRuleAutoApplyResult result, ProcessModel process, string source, string phase, ProcessPriorityClass requested, ProcessPriorityClass observed, int attempt)
        {
            this.logger.LogInformation(
                "Persistent rule priority verified for rule {RuleId} on process {ProcessName} (PID: {ProcessId}). Source: {Source}; requested: {RequestedPriority}; observed: {ObservedPriority}; phase: {Phase}; path: {ExecutablePath}; attempt: {Attempt}",
                result.RuleId, result.ProcessName, result.ProcessId, source, requested, observed, phase, process.ExecutablePath, attempt);
            return this.LogActivityAsync("PersistentRulePriorityVerified", UiText.Text("Msg_PriorityCheck_Verified", "Verified saved priority for {0}: {1}.", result.ProcessName, LocalizedTexts.Priority(observed)), result, process, source, phase, requested, observed, attempt);
        }

        private Task LogRevertedAsync(PersistentRuleAutoApplyResult result, ProcessModel process, string source, string phase, ProcessPriorityClass requested, ProcessPriorityClass observed)
        {
            this.logger.LogWarning(
                "Persistent rule priority reverted after apply for rule {RuleId} on process {ProcessName} (PID: {ProcessId}). Source: {Source}; requested: {RequestedPriority}; observed: {ObservedPriority}; phase: {Phase}; path: {ExecutablePath}",
                result.RuleId, result.ProcessName, result.ProcessId, source, requested, observed, phase, process.ExecutablePath);
            this.PriorityChecked?.Invoke(result, false);
            return this.LogActivityAsync("PersistentRulePriorityRevertedAfterApply", UiText.Text("Msg_PriorityCheck_Reverted", "Saved priority for {0} was reverted: requested {1}, observed {2}.", result.ProcessName, LocalizedTexts.Priority(requested), LocalizedTexts.Priority(observed)), result, process, source, phase, requested, observed, attempt: 0);
        }

        private Task LogRetryVerifiedAsync(PersistentRuleAutoApplyResult result, ProcessModel process, string source, string phase, ProcessPriorityClass requested, ProcessPriorityClass observed)
        {
            this.PriorityChecked?.Invoke(result, true);
            return this.LogActivityAsync("PersistentRulePriorityRetryVerified", UiText.Text("Msg_PriorityCheck_RetryVerified", "Priority retry for {0} verified as {1}.", result.ProcessName, LocalizedTexts.Priority(observed)), result, process, source, phase, requested, observed, attempt: 1);
        }

        private Task LogRetrySkippedAsync(PersistentRuleAutoApplyResult result, ProcessModel process, string source, string reason, ProcessPriorityClass requested, ProcessPriorityClass? observed, string phase) =>
            this.LogActivityAsync(
                // The action carries the severity: the translated message no longer says "protected".
                reason == "protected-or-access-denied" ? "PersistentRulePriorityRetrySkippedDenied" : "PersistentRulePriorityRetrySkipped",
                UiText.Text("Msg_PriorityCheck_RetrySkipped", "Priority retry for {0} skipped: {1}.", result.ProcessName, DescribeReason(reason)),
                result, process, source, phase, requested, observed, attempt: 1, reason: reason);

        // The codes stay in the entry details; the sentence shown to the user is translated.
        private static string DescribeReason(string reason) => reason switch
        {
            "rule-disabled-or-not-matching" => UiText.Text("Msg_PriorityCheck_RuleNoLongerMatches", "the rule is off or no longer matches"),
            "protected-or-access-denied" or "access-denied-or-protected" => UiText.Text("Msg_PriorityCheck_ProtectedProcess", "the process is protected or access is denied"),
            "process-exited" => UiText.Text("Msg_GameSession_ProcessExited", "process exited"),
            _ => reason,
        };

        private async Task LogActivityAsync(
            string action,
            string message,
            PersistentRuleAutoApplyResult result,
            ProcessModel process,
            string source,
            string phase,
            ProcessPriorityClass requested,
            ProcessPriorityClass? observed,
            int attempt,
            string? reason = null)
        {
            if (this.activityAuditService == null)
            {
                return;
            }

            await this.activityAuditService.LogUserActionAsync(
                action,
                message,
                $"Action: {action}, Rule: {result.RuleId}, PID: {result.ProcessId}, Process: {result.ProcessName}, Source: {source}, Requested: {requested}, Observed: {observed?.ToString() ?? "unavailable"}, Attempt: {attempt}, Phase: {phase}, Reason: {reason ?? "none"}, Path: {process.ExecutablePath}").ConfigureAwait(false);
        }

        private readonly record struct RetryKey(int ProcessId, string RuleSignature);
    }
}
