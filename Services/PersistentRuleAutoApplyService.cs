/*
 * ThreadPilot - persistent rule runtime auto-apply coordinator.
 */
namespace ThreadPilot.Services
{
    using System.Collections.Concurrent;
    using System.Diagnostics;
    using System.IO;
    using System.Text.Json;
    using Microsoft.Extensions.Logging;
    using ThreadPilot.Models;
    using ThreadPilot.Helpers;

    public interface IPersistentRuleAutoApplyService
    {
        Task<IReadOnlyList<PersistentRuleAutoApplyResult>> ApplyForDiscoveredProcessesAsync(
            IEnumerable<ProcessModel> processes,
            Func<ProcessModel, PersistentRuleApplyOptions>? getOptions = null,
            CancellationToken cancellationToken = default);

        Task<IReadOnlyList<PersistentRuleAutoApplyResult>> ApplyForProcessStartAsync(
            ProcessModel process,
            Func<ProcessModel, PersistentRuleApplyOptions>? getOptions = null,
            CancellationToken cancellationToken = default);

        /// <summary>
        /// Applies the enabled rules (or the one with ruleId) to the running processes they match, now and without the
        /// start-up cooldown: tp rule apply-now. With dryRun it only reports the matches.
        /// </summary>
        Task<IReadOnlyList<PersistentRuleAutoApplyResult>> ApplyNowAsync(
            IEnumerable<ProcessModel> processes,
            string? ruleId,
            bool dryRun,
            CancellationToken cancellationToken = default);

        void MarkProcessExited(int processId);

        /// <summary>Raised, on any thread, after GetLastResult changes for some rule.</summary>
        event EventHandler? LastResultChanged;

        /// <summary>The last result of this rule since ThreadPilot started; null if none, or if the rule was edited since.</summary>
        PersistentRuleLastResult? GetLastResult(PersistentProcessRule rule);
    }

    public sealed record PersistentRuleLastResult(PersistentRuleAutoApplyResult Result, DateTime Time, string RuleFingerprint)
    {
        // The application itself, kept while Result changes: a later check must be about this one.
        internal PersistentRuleAutoApplyResult? Application { get; init; }

        internal string? AffinityFailure { get; init; }

        internal string? PriorityFailure { get; init; }
    }

    public sealed record PersistentRuleAutoApplyResult
    {
        public bool Success { get; init; }

        public string RuleId { get; init; } = string.Empty;

        public int ProcessId { get; init; }

        public string ProcessName { get; init; } = string.Empty;

        public string? ErrorCode { get; init; }

        public string UserMessage { get; init; } = string.Empty;

        public string TechnicalMessage { get; init; } = string.Empty;

        public bool IsAccessDenied { get; init; }

        public bool IsAntiCheatLikely { get; init; }

        public bool IsProcessExited { get; init; }

        public System.Diagnostics.ProcessPriorityClass? RequestedPriority { get; init; }

        public System.Diagnostics.ProcessPriorityClass? ObservedPriority { get; init; }

        public bool PriorityVerified { get; init; }

        public bool PriorityVerificationUnavailable { get; init; }

        public string? PriorityVerificationPhase { get; init; }

        public static PersistentRuleAutoApplyResult FromApplyResult(PersistentRuleApplyResult result) =>
            new()
            {
                Success = result.Success,
                RuleId = result.RuleId,
                ProcessId = result.ProcessId,
                ProcessName = result.ProcessName,
                ErrorCode = result.ErrorCode,
                UserMessage = result.IsAntiCheatLikely
                    ? ProcessOperationUserMessages.PersistentRulesProtectedProcessWarning
                    : result.UserMessage,
                TechnicalMessage = result.TechnicalMessage,
                IsAccessDenied = result.IsAccessDenied,
                IsAntiCheatLikely = result.IsAntiCheatLikely,
                IsProcessExited = result.IsProcessExited,
                RequestedPriority = result.RequestedPriority,
                ObservedPriority = result.ObservedPriority,
                PriorityVerified = result.PriorityVerified,
                PriorityVerificationUnavailable = result.PriorityVerificationUnavailable,
                PriorityVerificationPhase = result.PriorityVerificationPhase,
            };
    }

    public sealed class PersistentRuleAutoApplyService : IPersistentRuleAutoApplyService
    {
        private static readonly TimeSpan DefaultCooldown = TimeSpan.FromSeconds(30);

        private readonly IPersistentProcessRuleStore ruleStore;
        private readonly IPersistentProcessRuleMatcher matcher;
        private readonly IPersistentRulesEngine rulesEngine;
        private readonly IApplicationSettingsService settingsService;
        private readonly ILogger<PersistentRuleAutoApplyService> logger;
        private readonly IActivityAuditService? activityAuditService;
        private readonly IPersistentRulePriorityVerificationService? priorityVerificationService;
        private readonly PersistentRuleAffinityVerificationService? affinityVerificationService;
        private readonly IProcessService? processService;
        private readonly Func<DateTimeOffset> nowProvider;
        private readonly TimeSpan cooldown;
        private readonly IEnhancedLoggingService? enhancedLogger;
        private readonly object attemptLock = new();
        private readonly Dictionary<int, CancellationTokenSource> activeApplications = new();
        private readonly ConcurrentDictionary<RuleAttemptKey, DateTimeOffset> recentAttempts = new();
        private readonly ConcurrentDictionary<string, PersistentRuleLastResult> lastResults = new(StringComparer.Ordinal);

        public event EventHandler? LastResultChanged;

        public PersistentRuleAutoApplyService(
            IPersistentProcessRuleStore ruleStore,
            IPersistentProcessRuleMatcher matcher,
            IPersistentRulesEngine rulesEngine,
            IApplicationSettingsService settingsService,
            ILogger<PersistentRuleAutoApplyService> logger,
            IActivityAuditService? activityAuditService = null,
            IPersistentRulePriorityVerificationService? priorityVerificationService = null,
            IProcessService? processService = null,
            IEnhancedLoggingService? enhancedLogger = null,
            PersistentRuleAffinityVerificationService? affinityVerificationService = null)
            : this(ruleStore, matcher, rulesEngine, settingsService, logger, () => DateTimeOffset.UtcNow, DefaultCooldown, activityAuditService, priorityVerificationService, processService, enhancedLogger, affinityVerificationService)
        {
        }

        public PersistentRuleAutoApplyService(
            IPersistentProcessRuleStore ruleStore,
            IPersistentProcessRuleMatcher matcher,
            IPersistentRulesEngine rulesEngine,
            IApplicationSettingsService settingsService,
            ILogger<PersistentRuleAutoApplyService> logger,
            Func<DateTimeOffset> nowProvider,
            TimeSpan cooldown,
            IActivityAuditService? activityAuditService = null,
            IPersistentRulePriorityVerificationService? priorityVerificationService = null,
            IProcessService? processService = null,
            IEnhancedLoggingService? enhancedLogger = null,
            PersistentRuleAffinityVerificationService? affinityVerificationService = null)
        {
            this.ruleStore = ruleStore ?? throw new ArgumentNullException(nameof(ruleStore));
            this.matcher = matcher ?? throw new ArgumentNullException(nameof(matcher));
            this.rulesEngine = rulesEngine ?? throw new ArgumentNullException(nameof(rulesEngine));
            this.settingsService = settingsService ?? throw new ArgumentNullException(nameof(settingsService));
            this.logger = logger ?? throw new ArgumentNullException(nameof(logger));
            this.nowProvider = nowProvider ?? throw new ArgumentNullException(nameof(nowProvider));
            this.cooldown = cooldown <= TimeSpan.Zero ? DefaultCooldown : cooldown;
            this.activityAuditService = activityAuditService;
            this.priorityVerificationService = priorityVerificationService;
            this.affinityVerificationService = affinityVerificationService;
            if (priorityVerificationService != null)
            {
                priorityVerificationService.PriorityChecked += this.OnPriorityChecked;
            }
            this.processService = processService;
            this.enhancedLogger = enhancedLogger;
        }

        public async Task<IReadOnlyList<PersistentRuleAutoApplyResult>> ApplyForDiscoveredProcessesAsync(
            IEnumerable<ProcessModel> processes,
            Func<ProcessModel, PersistentRuleApplyOptions>? getOptions = null,
            CancellationToken cancellationToken = default)
        {
            ArgumentNullException.ThrowIfNull(processes);

            var snapshot = processes
                .Where(IsProcessEligible)
                .GroupBy(process => process.ProcessId)
                .Select(group => group.First())
                .ToList();
            this.ClearAttemptsForMissingProcesses(snapshot.Select(process => process.ProcessId).ToHashSet());

            if (!this.IsEnabled() || snapshot.Count == 0)
            {
                return Array.Empty<PersistentRuleAutoApplyResult>();
            }

            var rules = await this.ruleStore.LoadAsync().ConfigureAwait(false);
            if (rules.Count == 0)
            {
                return Array.Empty<PersistentRuleAutoApplyResult>();
            }

            var results = new List<PersistentRuleAutoApplyResult>();
            foreach (var process in snapshot)
            {
                cancellationToken.ThrowIfCancellationRequested();
                results.AddRange(await this.ApplyForProcessAsync(process, rules, "DiscoveredSnapshot", getOptions, cancellationToken).ConfigureAwait(false));
            }

            return results;
        }

        public async Task<IReadOnlyList<PersistentRuleAutoApplyResult>> ApplyForProcessStartAsync(
            ProcessModel process,
            Func<ProcessModel, PersistentRuleApplyOptions>? getOptions = null,
            CancellationToken cancellationToken = default)
        {
            ArgumentNullException.ThrowIfNull(process);

            if (!this.IsEnabled() || !IsProcessEligible(process))
            {
                return Array.Empty<PersistentRuleAutoApplyResult>();
            }

            var rules = await this.ruleStore.LoadAsync().ConfigureAwait(false);
            return await this.ApplyForProcessAsync(process, rules, "ProcessStarted", getOptions, cancellationToken).ConfigureAwait(false);
        }

        public PersistentRuleLastResult? GetLastResult(PersistentProcessRule rule) =>
            this.lastResults.TryGetValue(rule.Id, out var last) && last.RuleFingerprint == Fingerprint(rule) ? last : null;

        // Every edit makes an earlier result stale, except switching the rule on or off.
        private static string Fingerprint(PersistentProcessRule rule) =>
            JsonSerializer.Serialize(rule with { IsEnabled = true, UpdatedAt = default });

        private void Record(PersistentProcessRule? rule, PersistentRuleAutoApplyResult result)
        {
            if (rule == null || result.IsProcessExited)
            {
                return;
            }

            this.lastResults[rule.Id] = new PersistentRuleLastResult(result, this.nowProvider().LocalDateTime, Fingerprint(rule)) { Application = result };
            this.LastResultChanged?.Invoke(this, EventArgs.Empty);
        }

        // A later priority check can contradict "applied". Checks of an application that was since replaced are ignored.
        private void OnPriorityChecked(PersistentRuleAutoApplyResult applied, bool holds) =>
            this.UpdateAfterCheck(applied, last => last with
            {
                PriorityFailure = holds ? null : UiText.Text("Msg_PersistentRulesEngine_ThreadpilotRequestedTheSavedPriority", "ThreadPilot requested the saved priority, but the process reported a different priority."),
            });

        private async Task VerifyAffinityAsync(Task<string?> check, PersistentRuleAutoApplyResult applied)
        {
            if (await check.ConfigureAwait(false) is string reason)
            {
                this.UpdateAfterCheck(applied, last => last with
                {
                    AffinityFailure = UiText.Text("Msg_PersistentRulesEngine_AffinityRestoreFailed", "ThreadPilot could not restore the saved CPU affinity after startup: {0}", reason),
                });
            }
        }

        // Priority and affinity are checked separately: a good result of one never hides a failure of the other.
        private void UpdateAfterCheck(PersistentRuleAutoApplyResult applied, Func<PersistentRuleLastResult, PersistentRuleLastResult> change)
        {
            while (this.lastResults.TryGetValue(applied.RuleId, out var last) && ReferenceEquals(last.Application, applied))
            {
                var next = change(last);
                var failures = string.Join(" ", new[] { next.AffinityFailure, next.PriorityFailure }.OfType<string>());
                next = next with
                {
                    Result = failures.Length == 0 ? applied : applied with { Success = false, UserMessage = failures },
                    Time = this.nowProvider().LocalDateTime,
                };
                if (this.lastResults.TryUpdate(applied.RuleId, next, last))
                {
                    this.LastResultChanged?.Invoke(this, EventArgs.Empty);
                    return;
                }
            }
        }

        public void MarkProcessExited(int processId)
        {
            lock (this.attemptLock)
            {
                if (this.activeApplications.Remove(processId, out var application))
                {
                    application.Cancel();
                }
            }

            foreach (var key in this.recentAttempts.Keys.Where(key => key.ProcessId == processId))
            {
                this.recentAttempts.TryRemove(key, out _);
            }

            this.priorityVerificationService?.MarkProcessExited(processId);
            this.affinityVerificationService?.CancelPending(processId);
        }

        public async Task<IReadOnlyList<PersistentRuleAutoApplyResult>> ApplyNowAsync(
            IEnumerable<ProcessModel> processes,
            string? ruleId,
            bool dryRun,
            CancellationToken cancellationToken = default)
        {
            ArgumentNullException.ThrowIfNull(processes);
            var rules = (await this.ruleStore.LoadAsync().ConfigureAwait(false))
                .Where(rule => rule.IsEnabled && (ruleId == null || rule.Id == ruleId))
                .ToList();
            var results = new List<PersistentRuleAutoApplyResult>();
            foreach (var process in processes.Where(IsProcessEligible).GroupBy(p => p.ProcessId).Select(g => g.First()))
            {
                cancellationToken.ThrowIfCancellationRequested();
                var matching = rules.Where(rule => IsPotentialNameMatch(rule, process.Name) && this.matcher.IsMatch(rule, process)
                    && (rule.CpuLoad == null || PersistentRulesEngine.HasActions(rule))).ToList();
                if (matching.Count == 0)
                {
                    continue;
                }

                results.AddRange(dryRun
                    ? matching.Select(rule => new PersistentRuleAutoApplyResult
                    {
                        Success = true,
                        RuleId = rule.Id,
                        ProcessId = process.ProcessId,
                        ProcessName = process.Name,
                        UserMessage = $"Would apply {rule.Name}.",
                    })
                    : await this.ApplyForProcessAsync(process, matching, "ApplyNow", null, cancellationToken, force: true).ConfigureAwait(false));
            }

            return results;
        }

        private async Task<IReadOnlyList<PersistentRuleAutoApplyResult>> ApplyForProcessAsync(
            ProcessModel process,
            IReadOnlyList<PersistentProcessRule> rules,
            string source,
            Func<ProcessModel, PersistentRuleApplyOptions>? getOptions,
            CancellationToken cancellationToken,
            bool force = false)
        {
            using var lifetime = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
            lock (this.attemptLock)
            {
                if (!this.activeApplications.TryAdd(process.ProcessId, lifetime))
                {
                    return Array.Empty<PersistentRuleAutoApplyResult>();
                }
            }

            try
            {
                if (source == "ProcessStarted" && string.IsNullOrWhiteSpace(process.ExecutablePath) &&
                    !rules.Any(rule => rule.IsEnabled && !string.IsNullOrWhiteSpace(rule.ExecutablePath) && IsPotentialNameMatch(rule, process.Name)))
                {
                    // Only the all-games rule can be waiting for the path, so the other rules are applied first.
                    var immediate = await this.ApplyForProcessCoreAsync(process, rules.Where(rule => !rule.AppliesToAllGames).ToList(), source, getOptions, force, lifetime, cancellationToken).ConfigureAwait(false);
                    var allGames = await this.ApplyForProcessCoreAsync(process, rules.Where(rule => rule.AppliesToAllGames).ToList(), source, getOptions, force, lifetime, cancellationToken).ConfigureAwait(false);
                    return immediate.Concat(allGames).ToList();
                }

                return await this.ApplyForProcessCoreAsync(process, rules, source, getOptions, force, lifetime, cancellationToken).ConfigureAwait(false);
            }
            finally
            {
                lock (this.attemptLock)
                {
                    if (this.activeApplications.TryGetValue(process.ProcessId, out var current) && ReferenceEquals(current, lifetime))
                    {
                        this.activeApplications.Remove(process.ProcessId);
                    }
                }
            }
        }

        private async Task<IReadOnlyList<PersistentRuleAutoApplyResult>> ApplyForProcessCoreAsync(
            ProcessModel process,
            IReadOnlyList<PersistentProcessRule> rules,
            string source,
            Func<ProcessModel, PersistentRuleApplyOptions>? getOptions,
            bool force,
            CancellationTokenSource applicationLifetime,
            CancellationToken monitorLifetime)
        {
            // The per-application token source is disposed on return. Only the monitor token outlives the initial apply.
            var cancellationToken = applicationLifetime.Token;
            cancellationToken.ThrowIfCancellationRequested();
            var now = this.nowProvider();

            // The all-games rule needs the path too, but only a process that just started is worth waiting for:
            // a snapshot holds many processes whose path is never readable.
            var justStarted = source == "ProcessStarted";
            bool NeedsPath(PersistentProcessRule rule) =>
                !string.IsNullOrWhiteSpace(rule.ExecutablePath) || (justStarted && rule.AppliesToAllGames && GameBoostProcessLists.CouldBeGame(
                    process.Name, this.settingsService.Settings.GameBoostManualGames, this.settingsService.Settings.GameBoostExcludedGames));
            var potentialRules = rules
                .Where(rule => rule.IsEnabled && IsPotentialNameMatch(rule, process.Name))
                .ToList();

            if (potentialRules.Count == 0)
            {
                return Array.Empty<PersistentRuleAutoApplyResult>();
            }

            var logRetry = potentialRules.Any(rule => !string.IsNullOrWhiteSpace(rule.ExecutablePath));
            Task LogRetryAsync(string outcome) => logRetry ? this.LogPathRetryAsync(process, outcome) : Task.CompletedTask;

            if (this.processService != null &&
                string.IsNullOrWhiteSpace(process.ExecutablePath) &&
                potentialRules.Any(NeedsPath))
            {
                // Capture creation time with query-only access so a reused PID cannot receive this retry.
                var identity = TryGetProcessStartTime(process.ProcessId);
                await this.TryRefreshPathAsync(process).ConfigureAwait(false);
                cancellationToken.ThrowIfCancellationRequested();
                if (identity != null && !IsOriginalProcessRunning(process.ProcessId, identity.Value))
                {
                    return Array.Empty<PersistentRuleAutoApplyResult>();
                }

                if (string.IsNullOrWhiteSpace(process.ExecutablePath) && identity != null)
                {
                    source += logRetry ? "/PathRetry" : string.Empty;
                    await LogRetryAsync("scheduled (up to 3 retries over 3 seconds)").ConfigureAwait(false);
                    try
                    {
                        foreach (var delay in new[] { 250, 750, 2000 })
                        {
                            await Task.Delay(delay, cancellationToken).ConfigureAwait(false);
                            if (!this.IsEnabled() || !IsOriginalProcessRunning(process.ProcessId, identity.Value))
                            {
                                await LogRetryAsync("stopped: process exited or automation disabled").ConfigureAwait(false);
                                return Array.Empty<PersistentRuleAutoApplyResult>();
                            }

                            rules = await this.ruleStore.LoadAsync().ConfigureAwait(false);
                            potentialRules = rules.Where(rule => rule.IsEnabled && IsPotentialNameMatch(rule, process.Name)).ToList();
                            if (!potentialRules.Any(NeedsPath))
                            {
                                break;
                            }

                            await this.TryRefreshPathAsync(process).ConfigureAwait(false);
                            cancellationToken.ThrowIfCancellationRequested();
                            if (!IsOriginalProcessRunning(process.ProcessId, identity.Value))
                            {
                                await LogRetryAsync("stopped: original process exited").ConfigureAwait(false);
                                return Array.Empty<PersistentRuleAutoApplyResult>();
                            }

                            if (!string.IsNullOrWhiteSpace(process.ExecutablePath))
                            {
                                break;
                            }
                        }

                        await LogRetryAsync(string.IsNullOrWhiteSpace(process.ExecutablePath)
                            ? "finished: path still unavailable or rule removed"
                            : "recovered: matching current rules against refreshed path").ConfigureAwait(false);
                    }
                    catch (OperationCanceledException)
                    {
                        await LogRetryAsync("cancelled: monitoring stopped or process exited").ConfigureAwait(false);
                        throw;
                    }
                }
                else if (string.IsNullOrWhiteSpace(process.ExecutablePath))
                {
                    await LogRetryAsync("skipped: original process identity unavailable").ConfigureAwait(false);
                }
            }

            cancellationToken.ThrowIfCancellationRequested();

            var candidates = potentialRules
                .Where(rule => this.matcher.IsMatch(rule, process))
                .ToList();

            if (source.EndsWith("/PathRetry", StringComparison.Ordinal))
            {
                await LogRetryAsync($"matched {candidates.Count} current rules").ConfigureAwait(false);
            }

            if (candidates.Count == 0)
            {
                return Array.Empty<PersistentRuleAutoApplyResult>();
            }

            var selectedRules = candidates
                .Where(rule => this.TryRecordAttempt(process.ProcessId, rule, now) || force) // force: an explicit "apply now" skips the cooldown
                .ToList();

            if (selectedRules.Count == 0)
            {
                this.logger.LogDebug(
                    "Persistent rule auto-apply suppressed by cooldown for process {ProcessName} (PID: {ProcessId})",
                    process.Name,
                    process.ProcessId);
                return Array.Empty<PersistentRuleAutoApplyResult>();
            }

            var selectedSignatures = selectedRules
                .Select(PersistentRuleRuntimeKeys.GetRuleSignature)
                .ToHashSet(StringComparer.Ordinal);

            try
            {
                // Runtime auto-apply only runs while ThreadPilot is open; it does not use registry,
                // IFEO, services, or protected-process bypass techniques.
                var options = getOptions?.Invoke(process) ?? PersistentRuleApplyOptions.None;
                if (GameBoostProcessLists.IsApoGame(this.settingsService.Settings, process.Name, process.ExecutablePath))
                {
                    options |= PersistentRuleApplyOptions.PreserveAffinity;
                    var skipped = selectedRules.Where(rule => rule.ApplyAffinityOnStart).Select(rule => rule.Name).ToList();
                    if (skipped.Count > 0 && this.activityAuditService != null)
                    {
                        await this.activityAuditService.LogInfoAsync(
                            "GameBoost",
                            UiText.Text("Msg_PersistentRuleAutoApply_LeftToApo", "{0}: affinity of {1} left to Intel APO", process.Name, string.Join(", ", skipped)),
                            UiText.Text("Msg_PersistentRuleAutoApply_RestStillApplies", "The rest of the rule still applies")).ConfigureAwait(false);
                    }
                }

                var preserved = options & (PersistentRuleApplyOptions.PreserveAffinity | PersistentRuleApplyOptions.PreservePriority);
                bool Filter(PersistentProcessRule rule) => selectedSignatures.Contains(PersistentRuleRuntimeKeys.GetRuleSignature(rule));
                var applyResults = preserved == PersistentRuleApplyOptions.None
                    ? await this.rulesEngine.ApplyMatchingRulesAsync(process, Filter, cancellationToken).ConfigureAwait(false)
                    : await this.rulesEngine.ApplyMatchingRulesAsync(process, Filter, preserved, cancellationToken).ConfigureAwait(false);

                PersistentProcessRule? affinityWinner = null;
                if (!force && this.affinityVerificationService != null && !options.HasFlag(PersistentRuleApplyOptions.PreserveAffinity)
                    && applyResults.Any(result => result.AffinityApplied))
                {
                    // A more specific matching rule can supersede an earlier affinity setting.
                    var winner = PersistentRuleResolution.MatchInApplyOrder(candidates, process, this.matcher).LastOrDefault(rule => rule.ApplyAffinityOnStart);
                    if (winner != null && applyResults.Any(result => result.RuleId == winner.Id && result.AffinityApplied
                        && !result.IsAccessDenied && !result.IsAntiCheatLikely && !result.IsProcessExited))
                    {
                        affinityWinner = winner;
                    }
                }

                var results = applyResults.Select(PersistentRuleAutoApplyResult.FromApplyResult).ToList();
                foreach (var result in results)
                {
                    this.Record(selectedRules.FirstOrDefault(rule => rule.Id == result.RuleId), result);
                    if (affinityWinner != null && affinityWinner.Id == result.RuleId)
                    {
                        TaskSafety.FireAndForget(
                            this.VerifyAffinityAsync(this.affinityVerificationService!.ScheduleAsync(affinityWinner, process, getOptions, monitorLifetime), result),
                            ex => this.logger.LogWarning(ex, "Delayed affinity verification failed for PID {ProcessId}", process.ProcessId));
                    }

                    await this.LogResultAsync(result, process, source).ConfigureAwait(false);
                    if (!options.HasFlag(PersistentRuleApplyOptions.SkipDelayedPriorityVerification))
                    {
                        this.priorityVerificationService?.ScheduleDelayedVerification(result, process, source);
                    }
                }

                if (source.EndsWith("/PathRetry", StringComparison.Ordinal))
                {
                    await LogRetryAsync($"completed: {results.Count(result => result.Success)} succeeded, {results.Count(result => !result.Success)} failed").ConfigureAwait(false);
                }

                return results;
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                this.logger.LogWarning(
                    ex,
                    "Persistent rule auto-apply failed for process {ProcessName} (PID: {ProcessId})",
                    process.Name,
                    process.ProcessId);

                if (source.EndsWith("/PathRetry", StringComparison.Ordinal))
                {
                    await LogRetryAsync($"apply failed: {ex.Message}").ConfigureAwait(false);
                }

                var failures = selectedRules
                    .Select(rule => new PersistentRuleAutoApplyResult
                    {
                        Success = false,
                        RuleId = rule.Id,
                        ProcessId = process.ProcessId,
                        ProcessName = process.Name,
                        UserMessage = UiText.Text("Msg_PersistentRuleAutoApply_ThreadpilotCouldNotApplyThe", "ThreadPilot could not apply the saved rule."),
                        TechnicalMessage = ex.Message,
                    })
                    .ToList();

                // A process that closed first says nothing about the rule.
                if (!AffinityApplyExceptionClassifier.IsProcessExited(ex))
                {
                    for (var i = 0; i < failures.Count; i++)
                    {
                        this.Record(selectedRules[i], failures[i]);
                    }
                }

                return failures;
            }
        }

        private static DateTime? TryGetProcessStartTime(int processId)
        {
            try
            {
                using var process = Process.GetProcessById(processId);
                return process.StartTime;
            }
            catch
            {
                return null;
            }
        }

        private static bool IsOriginalProcessRunning(int processId, DateTime originalStartTime)
        {
            try
            {
                using var current = Process.GetProcessById(processId);
                return !current.HasExited && current.StartTime == originalStartTime;
            }
            catch
            {
                return false;
            }
        }

        private async Task TryRefreshPathAsync(ProcessModel process)
        {
            try
            {
                await this.processService!.RefreshProcessInfo(process).ConfigureAwait(false);
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                this.logger.LogDebug(ex, "Could not enrich process {ProcessId} for path-based rule matching", process.ProcessId);
            }
        }

        private async Task LogPathRetryAsync(ProcessModel process, string outcome)
        {
            try
            {
                if (this.enhancedLogger != null)
                {
                    await this.enhancedLogger.LogProcessMonitoringEventAsync(
                        "PersistentRulePathRetry",
                        process.Name,
                        process.ProcessId,
                        $"Path-based saved rule metadata retry: {outcome}; path: {process.ExecutablePath}").ConfigureAwait(false);
                }
            }
            catch (Exception ex)
            {
                this.logger.LogWarning(ex, "Could not persist path retry diagnostic");
            }
        }

        private bool TryRecordAttempt(int processId, PersistentProcessRule rule, DateTimeOffset now)
        {
            var key = new RuleAttemptKey(processId, PersistentRuleRuntimeKeys.GetRuleSignature(rule));
            if (this.recentAttempts.TryGetValue(key, out var lastAttempt) &&
                now - lastAttempt < this.cooldown)
            {
                return false;
            }

            this.recentAttempts[key] = now;
            return true;
        }

        private void ClearAttemptsForMissingProcesses(HashSet<int> currentProcessIds)
        {
            lock (this.attemptLock)
            {
                foreach (var pair in this.activeApplications.Where(pair => !currentProcessIds.Contains(pair.Key)).ToList())
                {
                    pair.Value.Cancel();
                }
            }

            foreach (var key in this.recentAttempts.Keys.Where(key => !currentProcessIds.Contains(key.ProcessId)))
            {
                this.recentAttempts.TryRemove(key, out _);
            }
        }

        private async Task LogResultAsync(PersistentRuleAutoApplyResult result, ProcessModel process, string source)
        {
            if (result.Success)
            {
                this.logger.LogInformation(
                    "Applied saved persistent rule {RuleId} to process {ProcessName} (PID: {ProcessId}). Source: {Source}; path: {ExecutablePath}; requested priority: {RequestedPriority}; observed priority: {ObservedPriority}; priority verified: {PriorityVerified}; phase: {Phase}",
                    result.RuleId,
                    result.ProcessName,
                    result.ProcessId,
                    source,
                    process.ExecutablePath,
                    result.RequestedPriority,
                    result.ObservedPriority,
                    result.PriorityVerified,
                    result.PriorityVerificationPhase);
                await this.LogActivityResultAsync(result, process, source).ConfigureAwait(false);
                return;
            }

            var logLevel = result.IsAccessDenied || result.IsAntiCheatLikely || result.IsProcessExited
                ? LogLevel.Debug
                : LogLevel.Warning;
            this.logger.Log(
                logLevel,
                "Persistent rule {RuleId} was not fully applied to process {ProcessName} (PID: {ProcessId}): {Message}. Source: {Source}; path: {ExecutablePath}; requested priority: {RequestedPriority}; observed priority: {ObservedPriority}; phase: {Phase}",
                result.RuleId,
                result.ProcessName,
                result.ProcessId,
                result.UserMessage,
                source,
                process.ExecutablePath,
                result.RequestedPriority,
                result.ObservedPriority,
                result.PriorityVerificationPhase);
            await this.LogActivityResultAsync(result, process, source).ConfigureAwait(false);
        }

        private async Task LogActivityResultAsync(PersistentRuleAutoApplyResult result, ProcessModel process, string source)
        {
            if (this.activityAuditService == null)
            {
                return;
            }

            var action = ResolveActivityAction(result);
            var message = ResolveActivityMessage(result);

            try
            {
                await this.activityAuditService
                    .LogUserActionAsync(
                        action,
                        message,
                        $"Rule: {result.RuleId}, PID: {result.ProcessId}, Source: {source}, Path: {process.ExecutablePath}, RequestedPriority: {result.RequestedPriority?.ToString() ?? "none"}, ObservedPriority: {result.ObservedPriority?.ToString() ?? "unavailable"}, Phase: {result.PriorityVerificationPhase ?? "none"}")
                    .ConfigureAwait(false);
            }
            catch (Exception ex)
            {
                this.logger.LogWarning(ex, "Failed to write persistent rule activity audit entry");
            }
        }

        private static string ResolveActivityAction(PersistentRuleAutoApplyResult result)
        {
            if (result.PriorityVerified)
            {
                return "PersistentRulePriorityVerified";
            }

            if (result.RequestedPriority.HasValue && result.ObservedPriority.HasValue)
            {
                return "PersistentRulePriorityNotObserved";
            }

            if (result.RequestedPriority.HasValue && result.PriorityVerificationUnavailable)
            {
                return "PersistentRulePriorityVerificationUnavailable";
            }

            if (result.RequestedPriority.HasValue && !result.Success)
            {
                return "PersistentRulePriorityApplyFailed";
            }

            return result.Success
                ? "PersistentRuleAutoApplied"
                : "PersistentRuleAutoApplyFailed";
        }

        private static string ResolveActivityMessage(PersistentRuleAutoApplyResult result)
        {
            if (result.PriorityVerified)
            {
                return UiText.Text("Msg_PersistentRuleAutoApply_SavedRulePriorityVerifiedImmediately", "Saved rule priority verified immediately for {0} as {1}.", result.ProcessName, result.ObservedPriority);
            }

            if (result.RequestedPriority.HasValue && result.ObservedPriority.HasValue)
            {
                return UiText.Text("Msg_PersistentRuleAutoApply_SavedRulePriorityRequestedFor", "Saved rule priority requested for {0}, but observed {1} instead of {2}.", result.ProcessName, result.ObservedPriority, result.RequestedPriority);
            }

            if (result.RequestedPriority.HasValue && result.PriorityVerificationUnavailable)
            {
                return UiText.Text("Msg_PersistentRuleAutoApply_SavedRulePriorityRequestedFor2", "Saved rule priority requested for {0}, but verification was unavailable: {1}", result.ProcessName, result.UserMessage);
            }

            return result.Success
                ? UiText.Text("Msg_PersistentRuleAutoApply_AutoAppliedSavedRuleFor", "Auto-applied saved rule for {0}.", result.ProcessName)
                : UiText.Text("Msg_PersistentRuleAutoApply_FailedToAutoApplySaved", "Failed to auto-apply saved rule for {0}: {1}", result.ProcessName, result.UserMessage);
        }

        private bool IsEnabled() =>
            this.settingsService.Settings.ApplyPersistentRulesOnProcessStart;

        private static bool IsPotentialNameMatch(PersistentProcessRule rule, string processName)
        {
            if (rule.AppliesToAllGames)
            {
                return true;
            }

            var candidateName = !string.IsNullOrWhiteSpace(rule.ProcessName)
                ? rule.ProcessName
                : Path.GetFileNameWithoutExtension(rule.ExecutablePath);
            return !string.IsNullOrWhiteSpace(candidateName) &&
                string.Equals(
                    Path.GetFileNameWithoutExtension(candidateName.Trim()),
                    Path.GetFileNameWithoutExtension(processName.Trim()),
                    StringComparison.OrdinalIgnoreCase);
        }

        private static bool IsProcessEligible(ProcessModel process) =>
            process.ProcessId > 0 && !string.IsNullOrWhiteSpace(process.Name);

        private readonly record struct RuleAttemptKey(int ProcessId, string RuleSignature);
    }
}
