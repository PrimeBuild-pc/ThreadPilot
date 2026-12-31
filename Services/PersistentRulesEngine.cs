/*
 * ThreadPilot - persistent rules engine foundation.
 */
namespace ThreadPilot.Services
{
    using System.Diagnostics;
    using Microsoft.Extensions.Logging;
    using ThreadPilot.Models;
    using ThreadPilot.Helpers;

    [Flags]
    public enum PersistentRuleApplyOptions
    {
        None = 0,
        PreserveAffinity = 1,
        PreservePriority = 2,
        SkipDelayedPriorityVerification = 4,
    }

    public interface IPersistentRulesEngine
    {
        Task<IReadOnlyList<PersistentRuleApplyResult>> ApplyMatchingRulesAsync(
            ProcessModel process,
            Predicate<PersistentProcessRule>? ruleFilter = null,
            CancellationToken cancellationToken = default);

        /// <summary>Applies matching rules while preserving the process settings owned by another policy.</summary>
        Task<IReadOnlyList<PersistentRuleApplyResult>> ApplyMatchingRulesAsync(
            ProcessModel process,
            Predicate<PersistentProcessRule>? ruleFilter,
            PersistentRuleApplyOptions options,
            CancellationToken cancellationToken);
    }

    public sealed class PersistentRulesEngine : IPersistentRulesEngine
    {
        private const string MissingAffinityErrorCode = "PersistentRuleMissingAffinity";
        private const string MissingMemoryPriorityErrorCode = "PersistentRuleMissingMemoryPriority";
        private const string MissingPriorityErrorCode = "PersistentRuleMissingPriority";
        private const string MemoryPriorityApplyFailedErrorCode = "MemoryPriorityApplyFailed";
        private const string NoActionsErrorCode = "PersistentRuleNoActions";
        private const string PriorityApplyFailedErrorCode = "PriorityApplyFailed";
        private const string PriorityNotObservedErrorCode = "PriorityNotObserved";
        private const string PriorityVerificationUnavailableErrorCode = "PriorityVerificationUnavailable";
        private const string RealtimePriorityBlockedErrorCode = "RealtimePriorityBlocked";
        private const string ProtectedProcessErrorCode = "PersistentRuleProtectedProcess";

        private readonly IPersistentProcessRuleStore ruleStore;
        private readonly IPersistentProcessRuleMatcher matcher;
        private readonly IAffinityApplyService affinityApplyService;
        private readonly IProcessService processService;
        private readonly IProcessMemoryPriorityService memoryPriorityService;
        private readonly ProcessPowerRequestService? powerRequestService;
        private readonly ProcessPolicyApplyGate? applyGate;
        private readonly ISecurityService? securityService;
        private readonly ILogger<PersistentRulesEngine> logger;

        public PersistentRulesEngine(
            IPersistentProcessRuleStore ruleStore,
            IPersistentProcessRuleMatcher matcher,
            IAffinityApplyService affinityApplyService,
            IProcessService processService,
            IProcessMemoryPriorityService memoryPriorityService,
            ILogger<PersistentRulesEngine> logger,
            ProcessPowerRequestService? powerRequestService = null,
            ProcessPolicyApplyGate? applyGate = null,
            ISecurityService? securityService = null)
        {
            this.ruleStore = ruleStore ?? throw new ArgumentNullException(nameof(ruleStore));
            this.matcher = matcher ?? throw new ArgumentNullException(nameof(matcher));
            this.affinityApplyService = affinityApplyService ?? throw new ArgumentNullException(nameof(affinityApplyService));
            this.processService = processService ?? throw new ArgumentNullException(nameof(processService));
            this.memoryPriorityService = memoryPriorityService ?? throw new ArgumentNullException(nameof(memoryPriorityService));
            this.logger = logger ?? throw new ArgumentNullException(nameof(logger));
            this.powerRequestService = powerRequestService;
            this.applyGate = applyGate;
            this.securityService = securityService;
        }

        public Task<IReadOnlyList<PersistentRuleApplyResult>> ApplyMatchingRulesAsync(
            ProcessModel process,
            Predicate<PersistentProcessRule>? ruleFilter = null,
            CancellationToken cancellationToken = default) =>
            this.ApplyMatchingRulesAsync(process, ruleFilter, PersistentRuleApplyOptions.None, cancellationToken);

        public async Task<IReadOnlyList<PersistentRuleApplyResult>> ApplyMatchingRulesAsync(
            ProcessModel process,
            Predicate<PersistentProcessRule>? ruleFilter,
            PersistentRuleApplyOptions options,
            CancellationToken cancellationToken)
        {
            ArgumentNullException.ThrowIfNull(process);

            var rules = await this.ruleStore.LoadAsync().ConfigureAwait(false);
            var results = new List<PersistentRuleApplyResult>();

            using var gate = this.applyGate == null ? null : await this.applyGate.EnterAsync(cancellationToken).ConfigureAwait(false);
            foreach (var rule in PersistentRuleResolution.MatchInApplyOrder(rules, process, this.matcher)
                .Where(rule => ruleFilter == null || ruleFilter(rule)))
            {
                cancellationToken.ThrowIfCancellationRequested();
                var preserveAffinity = options.HasFlag(PersistentRuleApplyOptions.PreserveAffinity) && rule.ApplyAffinityOnStart;
                var preservePriority = options.HasFlag(PersistentRuleApplyOptions.PreservePriority) && rule.ApplyPriorityOnStart;
                var remaining = rule;
                if (preserveAffinity || preservePriority)
                {
                    remaining = rule with
                    {
                        ApplyAffinityOnStart = rule.ApplyAffinityOnStart && !preserveAffinity,
                        ApplyPriorityOnStart = rule.ApplyPriorityOnStart && !preservePriority,
                    };
                }

                // An all-games rule that is fully overridden (or still empty) is not a broken rule.
                // A CPU load rule's priority belongs to CpuLoadRuleService, so it may have nothing to apply here.
                if ((preserveAffinity || preservePriority || rule.AppliesToAllGames || rule.CpuLoad != null) && !HasActions(remaining))
                {
                    continue;
                }

                results.Add(await this.ApplyRuleAsync(remaining, process, cancellationToken).ConfigureAwait(false));
            }

            return results;
        }

        internal static bool HasActions(PersistentProcessRule rule) =>
            rule.ApplyAffinityOnStart || rule.ApplyPriorityOnStart || rule.ApplyMemoryPriorityOnStart
            || rule.ApplyIoPriorityOnStart || rule.ApplyEfficiencyModeOnStart || rule.PreventSystemSleepWhileRunning;

        private async Task<PersistentRuleApplyResult> ApplyRuleAsync(
            PersistentProcessRule rule,
            ProcessModel process,
            CancellationToken cancellationToken)
        {
            var result = CreateSuccessResult(rule, process);
            var success = true;

            if (!HasActions(rule))
            {
                return MarkRuleConfigurationFailure(
                    result,
                    rule,
                    NoActionsErrorCode,
                    UiText.Text("Msg_PersistentRulesEngine_ThisSavedRuleHasNo", "This saved rule has no actions to apply."));
            }

            if (this.IsProtectedProcess(process))
            {
                var message = UiText.Text("Msg_PersistentRulesEngine_SavedRulesNeverChangeProtected", "Saved rules never change protected system processes.");
                return result with
                {
                    Success = false,
                    ErrorCode = ProtectedProcessErrorCode,
                    UserMessage = message,
                    TechnicalMessage = $"Persistent rule '{rule.Name}' ({rule.Id}) skipped for protected process {process.Name} ({process.ProcessId}).",
                };
            }

            if (rule.ApplyAffinityOnStart)
            {
                if (rule.CpuSelection == null && !rule.LegacyAffinityMask.HasValue)
                {
                    success = false;
                    result = MarkRuleConfigurationFailure(
                        result,
                        rule,
                        MissingAffinityErrorCode,
                        UiText.Text("Msg_PersistentRulesEngine_ThisSavedRuleHasNo2", "This saved rule has no affinity selection to apply."));
                }
                else
                {
                    var affinityResult = await this.ApplyAffinityAsync(rule, process).ConfigureAwait(false);
                    if (affinityResult.Success)
                    {
                        result = result with { AffinityApplied = true };
                    }
                    else
                    {
                        success = false;
                        result = MergeAffinityFailure(result, affinityResult);
                    }
                }
            }

            if (rule.ApplyPriorityOnStart && !result.IsProcessExited)
            {
                if (!rule.Priority.HasValue)
                {
                    success = false;
                    result = MarkRuleConfigurationFailure(
                        result,
                        rule,
                        MissingPriorityErrorCode,
                        UiText.Text("Msg_PersistentRulesEngine_ThisSavedRuleHasNo3", "This saved rule has no priority value to apply."));
                }
                else
                {
                    cancellationToken.ThrowIfCancellationRequested();
                    try
                    {
                        var requestedPriority = rule.Priority.Value;
                        await this.processService.SetProcessPriority(process, requestedPriority, ProcessPriorityWriteSource.PersistentRuleInitialApply).ConfigureAwait(false);
                        result = await this.VerifyPriorityAsync(result, process, requestedPriority).ConfigureAwait(false);
                        success = success && result.PriorityVerified;
                    }
                    catch (Exception ex)
                    {
                        success = false;
                        result = this.MergePriorityFailure(result, ex);
                    }
                }
            }

            if (rule.ApplyMemoryPriorityOnStart && !result.IsProcessExited)
            {
                if (!rule.MemoryPriority.HasValue)
                {
                    success = false;
                    result = MarkRuleConfigurationFailure(
                        result,
                        rule,
                        MissingMemoryPriorityErrorCode,
                        UiText.Text("Msg_PersistentRulesEngine_ThisSavedRuleHasNo4", "This saved rule has no memory priority value to apply."));
                }
                else
                {
                    cancellationToken.ThrowIfCancellationRequested();
                    var memoryPriorityResult = await this.memoryPriorityService
                        .SetMemoryPriorityAsync(process, rule.MemoryPriority.Value)
                        .ConfigureAwait(false);
                    if (memoryPriorityResult.Success)
                    {
                        result = result with { MemoryPriorityApplied = true };
                    }
                    else
                    {
                        success = false;
                        result = this.MergeMemoryPriorityFailure(result, memoryPriorityResult);
                    }
                }
            }

            if (rule.ApplyIoPriorityOnStart && !result.IsProcessExited)
            {
                if (!rule.IoPriority.HasValue)
                {
                    success = false;
                    result = MarkRuleConfigurationFailure(
                        result,
                        rule,
                        "PersistentRuleMissingIoPriority",
                        UiText.Text("Msg_PersistentRulesEngine_ThisSavedRuleHasNo5", "This saved rule has no I/O priority value to apply."));
                }
                else
                {
                    var ioResult = await this.memoryPriorityService
                        .SetIoPriorityAsync(process, rule.IoPriority.Value)
                        .ConfigureAwait(false);
                    if (ioResult.Success)
                    {
                        result = result with { IoPriorityApplied = true };
                    }
                    else
                    {
                        success = false;
                        result = this.MergeMemoryPriorityFailure(result, ioResult);
                    }
                }
            }

            if (rule.ApplyEfficiencyModeOnStart && !result.IsProcessExited)
            {
                if (!rule.EfficiencyMode.HasValue)
                {
                    success = false;
                    result = MarkRuleConfigurationFailure(
                        result,
                        rule,
                        "PersistentRuleMissingEfficiencyMode",
                        UiText.Text("Msg_PersistentRulesEngine_ThisSavedRuleHasNo6", "This saved rule has no efficiency mode value to apply."));
                }
                else
                {
                    var efficiencyResult = await this.memoryPriorityService
                        .SetEfficiencyModeAsync(process, rule.EfficiencyMode.Value)
                        .ConfigureAwait(false);
                    if (efficiencyResult.Success)
                    {
                        result = result with { EfficiencyModeApplied = true };
                    }
                    else
                    {
                        success = false;
                        result = this.MergeMemoryPriorityFailure(result, efficiencyResult);
                    }
                }
            }

            if (rule.PreventSystemSleepWhileRunning && !result.IsProcessExited)
            {
                var applied = this.powerRequestService != null &&
                    await this.powerRequestService.SetPreventSleepAsync(process, enabled: true).ConfigureAwait(false);
                result = result with { PreventSleepApplied = applied };
                success = success && applied;
                if (!applied)
                {
                    result = result with
                    {
                        ErrorCode = "PowerRequestFailed",
                        UserMessage = UiText.Text("Msg_PersistentRulesEngine_ThreadpilotCouldNotPreventSystem", "ThreadPilot could not prevent system sleep for this process."),
                    };
                }
            }

            return result with
            {
                Success = success,
                UserMessage = success ? UiText.Text("Msg_PersistentRulesEngine_PersistentRuleApplied", "Persistent rule applied.") : result.UserMessage,
                TechnicalMessage = success ? $"Persistent rule '{rule.Name}' applied to process {process.Name}." : result.TechnicalMessage,
            };
        }

        private PersistentRuleApplyResult MergeMemoryPriorityFailure(
            PersistentRuleApplyResult result,
            ProcessOperationResult memoryPriorityResult)
        {
            this.logger.LogWarning(
                "Persistent rule memory priority apply failed for rule {RuleId} on process {ProcessName} (PID: {ProcessId}): {Message}",
                result.RuleId,
                result.ProcessName,
                result.ProcessId,
                memoryPriorityResult.TechnicalMessage);

            return result with
            {
                ErrorCode = string.IsNullOrWhiteSpace(memoryPriorityResult.ErrorCode)
                    ? MemoryPriorityApplyFailedErrorCode
                    : memoryPriorityResult.ErrorCode,
                UserMessage = string.IsNullOrWhiteSpace(memoryPriorityResult.UserMessage)
                    ? UiText.Text("Msg_PersistentRulesEngine_ThreadpilotCouldNotApplyThe", "ThreadPilot could not apply the saved memory priority rule.")
                    : memoryPriorityResult.UserMessage,
                TechnicalMessage = memoryPriorityResult.TechnicalMessage,
                IsAccessDenied = result.IsAccessDenied || memoryPriorityResult.IsAccessDenied,
                IsAntiCheatLikely = result.IsAntiCheatLikely || memoryPriorityResult.IsAntiCheatLikely,
                IsProcessExited = result.IsProcessExited || memoryPriorityResult.IsProcessExited,
            };
        }

        private async Task<PersistentRuleApplyResult> VerifyPriorityAsync(
            PersistentRuleApplyResult result,
            ProcessModel process,
            ProcessPriorityClass requestedPriority)
        {
            try
            {
                await this.processService.RefreshProcessInfo(process).ConfigureAwait(false);
                var observedPriority = process.Priority;
                if (observedPriority == requestedPriority)
                {
                    return result with
                    {
                        PriorityApplied = true,
                        RequestedPriority = requestedPriority,
                        ObservedPriority = observedPriority,
                        PriorityVerified = true,
                        PriorityVerificationPhase = "immediate",
                    };
                }

                this.logger.LogWarning(
                    "Persistent rule priority requested but not observed for rule {RuleId} on process {ProcessName} (PID: {ProcessId}). Requested: {RequestedPriority}; observed: {ObservedPriority}; phase: immediate",
                    result.RuleId,
                    result.ProcessName,
                    result.ProcessId,
                    requestedPriority,
                    observedPriority);

                return result with
                {
                    Success = false,
                    PriorityApplied = true,
                    RequestedPriority = requestedPriority,
                    ObservedPriority = observedPriority,
                    PriorityVerificationPhase = "immediate",
                    ErrorCode = PriorityNotObservedErrorCode,
                    UserMessage = UiText.Text("Msg_PersistentRulesEngine_ThreadpilotRequestedTheSavedPriority", "ThreadPilot requested the saved priority, but the process reported a different priority."),
                    TechnicalMessage = $"Requested priority {requestedPriority}; observed {observedPriority} during immediate verification.",
                };
            }
            catch (Exception ex)
            {
                this.logger.LogWarning(
                    ex,
                    "Persistent rule priority verification unavailable for rule {RuleId} on process {ProcessName} (PID: {ProcessId}). Requested: {RequestedPriority}; phase: immediate",
                    result.RuleId,
                    result.ProcessName,
                    result.ProcessId,
                    requestedPriority);

                var isProcessExited = AffinityApplyExceptionClassifier.IsProcessExited(ex);
                var isAccessDenied = AffinityApplyExceptionClassifier.IsAccessDenied(ex);
                var isAntiCheatLikely = AffinityApplyExceptionClassifier.IsAntiCheatLikely(ex);
                return result with
                {
                    Success = false,
                    PriorityApplied = true,
                    RequestedPriority = requestedPriority,
                    PriorityVerificationUnavailable = true,
                    PriorityVerificationPhase = "immediate",
                    ErrorCode = isProcessExited
                        ? AffinityApplyErrorCodes.ProcessExited
                        : isAntiCheatLikely
                            ? AffinityApplyErrorCodes.AntiCheatOrProtectedProcessLikely
                            : isAccessDenied
                                ? AffinityApplyErrorCodes.AccessDenied
                                : PriorityVerificationUnavailableErrorCode,
                    UserMessage = isProcessExited
                        ? ProcessOperationUserMessages.ProcessExited
                        : isAntiCheatLikely
                            ? ProcessOperationUserMessages.PersistentRulesProtectedProcessWarning
                            : isAccessDenied
                                ? ProcessOperationUserMessages.AccessDenied
                                : UiText.Text("Msg_PersistentRulesEngine_ThreadpilotRequestedTheSavedPriority2", "ThreadPilot requested the saved priority, but could not verify the process priority."),
                    TechnicalMessage = ex.Message,
                    IsAccessDenied = result.IsAccessDenied || isAccessDenied,
                    IsAntiCheatLikely = result.IsAntiCheatLikely || isAntiCheatLikely,
                    IsProcessExited = result.IsProcessExited || isProcessExited,
                };
            }
        }

        private Task<AffinityApplyResult> ApplyAffinityAsync(PersistentProcessRule rule, ProcessModel process)
        {
            if (rule.CpuSelection != null)
            {
                return rule.CpuAssignmentMode == CpuAssignmentMode.Automatic
                    ? this.affinityApplyService.ApplyAsync(process, rule.CpuSelection)
                    : this.affinityApplyService.ApplyAsync(process, rule.CpuSelection, rule.CpuAssignmentMode);
            }

            if (rule.LegacyAffinityMask.HasValue)
            {
                return rule.CpuAssignmentMode == CpuAssignmentMode.Automatic
                    ? this.affinityApplyService.ApplyAsync(process, rule.LegacyAffinityMask.Value)
                    : this.affinityApplyService.ApplyAsync(process, rule.LegacyAffinityMask.Value, rule.CpuAssignmentMode);
            }

            return Task.FromResult(AffinityApplyResult.Succeeded(0, process.ProcessorAffinity));
        }

        // Rules come from a file any program of the user can edit, so the elevated engine checks the live
        // process (critical-process list + PPL) itself instead of relying on each setter to do it.
        private bool IsProtectedProcess(ProcessModel process)
        {
            if (this.securityService == null)
            {
                return false;
            }

            try
            {
                using var liveProcess = Process.GetProcessById(process.ProcessId);
                return this.securityService.IsProtected(liveProcess);
            }
            catch (Exception ex) when (ex is ArgumentException or InvalidOperationException)
            {
                return false; // Exited: the apply calls below report it.
            }
        }

        private static PersistentRuleApplyResult MarkRuleConfigurationFailure(
            PersistentRuleApplyResult result,
            PersistentProcessRule rule,
            string errorCode,
            string userMessage) =>
            result with
            {
                Success = false,
                ErrorCode = errorCode,
                UserMessage = userMessage,
                TechnicalMessage = $"Persistent rule '{rule.Name}' ({rule.Id}) is incomplete: {userMessage}",
            };

        private PersistentRuleApplyResult MergePriorityFailure(PersistentRuleApplyResult result, Exception ex)
        {
            this.logger.LogWarning(
                ex,
                "Persistent rule priority apply failed for rule {RuleId} on process {ProcessName} (PID: {ProcessId})",
                result.RuleId,
                result.ProcessName,
                result.ProcessId);

            var isProcessExited = AffinityApplyExceptionClassifier.IsProcessExited(ex);
            var isAccessDenied = AffinityApplyExceptionClassifier.IsAccessDenied(ex);
            var isAntiCheatLikely = AffinityApplyExceptionClassifier.IsAntiCheatLikely(ex);
            var isRealtimeBlocked = string.Equals(
                ex.Message,
                ProcessOperationUserMessages.RealtimePriorityBlocked,
                StringComparison.Ordinal);

            return result with
            {
                ErrorCode = isRealtimeBlocked
                    ? RealtimePriorityBlockedErrorCode
                    : isProcessExited
                        ? AffinityApplyErrorCodes.ProcessExited
                        : isAntiCheatLikely
                            ? AffinityApplyErrorCodes.AntiCheatOrProtectedProcessLikely
                            : isAccessDenied
                                ? AffinityApplyErrorCodes.AccessDenied
                                : PriorityApplyFailedErrorCode,
                UserMessage = isRealtimeBlocked
                    ? ProcessOperationUserMessages.RealtimePriorityBlocked
                    : isProcessExited
                        ? ProcessOperationUserMessages.ProcessExited
                        : isAntiCheatLikely
                            ? ProcessOperationUserMessages.PersistentRulesProtectedProcessWarning
                            : isAccessDenied
                                ? ProcessOperationUserMessages.AccessDenied
                                : UiText.Text("Msg_PersistentRulesEngine_ThreadpilotCouldNotApplyThe2", "ThreadPilot could not apply the saved priority rule."),
                TechnicalMessage = ex.Message,
                IsAccessDenied = result.IsAccessDenied || isAccessDenied,
                IsAntiCheatLikely = result.IsAntiCheatLikely || isAntiCheatLikely,
                IsProcessExited = result.IsProcessExited || isProcessExited,
            };
        }

        private static PersistentRuleApplyResult CreateSuccessResult(PersistentProcessRule rule, ProcessModel process) =>
            new()
            {
                Success = true,
                RuleId = rule.Id,
                ProcessId = process.ProcessId,
                ProcessName = process.Name,
                UserMessage = UiText.Text("Msg_PersistentRulesEngine_PersistentRuleApplied", "Persistent rule applied."),
                TechnicalMessage = $"Persistent rule '{rule.Name}' matched process {process.Name}.",
            };

        private static PersistentRuleApplyResult MergeAffinityFailure(
            PersistentRuleApplyResult result,
            AffinityApplyResult affinityResult) =>
            result with
            {
                ErrorCode = affinityResult.ErrorCode,
                UserMessage = affinityResult.IsAntiCheatLikely
                    ? ProcessOperationUserMessages.PersistentRulesProtectedProcessWarning
                    : affinityResult.UserMessage,
                TechnicalMessage = affinityResult.TechnicalMessage,
                IsAccessDenied = result.IsAccessDenied || affinityResult.IsAccessDenied,
                IsAntiCheatLikely = result.IsAntiCheatLikely || affinityResult.IsAntiCheatLikely,
                IsProcessExited = result.IsProcessExited ||
                    affinityResult.ErrorCode == AffinityApplyErrorCodes.ProcessExited ||
                    affinityResult.FailureReason == AffinityApplyFailureReason.ProcessTerminated,
            };
    }
}
