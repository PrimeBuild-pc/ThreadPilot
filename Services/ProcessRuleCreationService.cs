/*
 * ThreadPilot - persistent process rule creation from explicit Process tab actions.
 */
namespace ThreadPilot.Services
{
    using System.Diagnostics;
    using Microsoft.Extensions.Logging;
    using ThreadPilot.Models;
    using ThreadPilot.Helpers;

    public interface IProcessRuleCreationService
    {
        Task<ProcessRuleCreationResult> SaveRuleAsync(
            ProcessModel process,
            ProcessRuleCreationPayload payload,
            CancellationToken cancellationToken = default);

        /// <summary>Saves (merges) a rule with these values and, when given, this core selection: tp process set --save-rule.</summary>
        Task<ProcessRuleCreationResult> SaveRuleAsync(
            ProcessModel process,
            ProcessRuleCreationPayload payload,
            IReadOnlyList<bool>? coreSelection,
            CancellationToken cancellationToken = default);

        Task<ProcessRuleCreationResult> SaveCurrentSettingsAsRuleAsync(
            ProcessModel process,
            IReadOnlyList<bool>? currentCoreSelection,
            ProcessMemoryPriority? currentMemoryPriority,
            CpuAssignmentMode cpuAssignmentMode = CpuAssignmentMode.Automatic,
            ProcessIoPriority? currentIoPriority = null,
            bool preventSystemSleepWhileRunning = false,
            ProcessEfficiencyMode? currentEfficiencyMode = null,
            CancellationToken cancellationToken = default);

        Task<ProcessRuleCreationResult> DeleteRuleAsync(
            ProcessModel process,
            CancellationToken cancellationToken = default);

        Task<ProcessRuleCreationResult> DeleteRuleByIdAsync(
            string ruleId,
            CancellationToken cancellationToken = default);

        Task<ProcessRuleCreationResult> UpdateRuleAsync(
            PersistentProcessRule rule,
            CancellationToken cancellationToken = default);

        Task<ProcessRuleCreationResult> UpdateRuleWithCoreSelectionAsync(
            PersistentProcessRule rule,
            IReadOnlyList<bool>? coreSelection,
            CancellationToken cancellationToken = default);

        /// <summary>Like UpdateRuleWithCoreSelectionAsync, but builds the edited rule from the saved one inside the store's transaction.</summary>
        Task<ProcessRuleCreationResult> EditRuleAsync(
            string ruleId,
            Func<PersistentProcessRule, PersistentProcessRule> change,
            IReadOnlyList<bool>? coreSelection,
            CancellationToken cancellationToken = default);

        Task<IReadOnlyList<string>> GetRulesNeedingTopologyReviewAsync(
            CancellationToken cancellationToken = default);
    }

    public sealed record ProcessRuleCreationPayload
    {
        public CpuSelection? CpuSelection { get; init; }

        public long? LegacyAffinityMask { get; init; }

        public ProcessPriorityClass? Priority { get; init; }

        public ProcessMemoryPriority? MemoryPriority { get; init; }

        public ProcessIoPriority? IoPriority { get; init; }

        public ProcessEfficiencyMode? EfficiencyMode { get; init; }

        public bool PreventSystemSleepWhileRunning { get; init; }

        public CpuLoadCondition? CpuLoad { get; init; }

        public CpuAssignmentMode CpuAssignmentMode { get; init; } = CpuAssignmentMode.Automatic;
    }

    public sealed record ProcessRuleCreationResult
    {
        public bool Success { get; init; }

        public bool Created { get; init; }

        public bool Updated { get; init; }

        public PersistentProcessRule? Rule { get; init; }

        public string UserMessage { get; init; } = string.Empty;

        public string ErrorCode { get; init; } = string.Empty;

        public static ProcessRuleCreationResult Failed(string errorCode, string userMessage) =>
            new()
            {
                Success = false,
                ErrorCode = errorCode,
                UserMessage = userMessage,
            };
    }

    public sealed class ProcessRuleCreationService : IProcessRuleCreationService
    {
        public static string NoCurrentSettingsMessage =>
            UiText.Text("Msg_ProcessRuleCreation_ThereAreNoCurrentSettings", "There are no current settings to save as a rule.");

        public static string NoSavedRuleMessage =>
            UiText.Text("Msg_ProcessRuleCreation_ThereIsNoSavedRule", "There is no saved rule for this process.");

        public static string UnsafeAffinityMessage =>
            UiText.Text("Msg_ProcessRuleCreation_TheCurrentAffinitySelectionCannot", "The current affinity selection cannot be saved safely on this CPU topology.");

        private const string RuleDescription = "Created from Process tab action.";

        private readonly IPersistentProcessRuleStore ruleStore;
        private readonly ICpuTopologyProvider? topologyProvider;
        private readonly CpuSelectionMigrationService migrationService;
        private readonly ILogger<ProcessRuleCreationService> logger;

        public ProcessRuleCreationService(
            IPersistentProcessRuleStore ruleStore,
            ICpuTopologyProvider? topologyProvider,
            CpuSelectionMigrationService migrationService,
            ILogger<ProcessRuleCreationService> logger)
        {
            this.ruleStore = ruleStore ?? throw new ArgumentNullException(nameof(ruleStore));
            this.topologyProvider = topologyProvider;
            this.migrationService = migrationService ?? throw new ArgumentNullException(nameof(migrationService));
            this.logger = logger ?? throw new ArgumentNullException(nameof(logger));
        }

        public async Task<ProcessRuleCreationResult> SaveRuleAsync(
            ProcessModel process,
            ProcessRuleCreationPayload payload,
            IReadOnlyList<bool>? coreSelection,
            CancellationToken cancellationToken = default)
        {
            ArgumentNullException.ThrowIfNull(payload);
            if (coreSelection != null)
            {
                var affinity = await this.BuildAffinityPayloadFromCoreSelectionAsync(coreSelection, "Saved from the command line", cancellationToken).ConfigureAwait(false);
                if (!affinity.Success)
                {
                    return affinity;
                }

                if (affinity.Payload != null)
                {
                    payload = payload with { CpuSelection = affinity.Payload.CpuSelection, LegacyAffinityMask = affinity.Payload.LegacyAffinityMask };
                }
            }

            return await this.SaveRuleAsync(process, payload, cancellationToken).ConfigureAwait(false);
        }

        public async Task<ProcessRuleCreationResult> SaveCurrentSettingsAsRuleAsync(
            ProcessModel process,
            IReadOnlyList<bool>? currentCoreSelection,
            ProcessMemoryPriority? currentMemoryPriority,
            CpuAssignmentMode cpuAssignmentMode = CpuAssignmentMode.Automatic,
            ProcessIoPriority? currentIoPriority = null,
            bool preventSystemSleepWhileRunning = false,
            ProcessEfficiencyMode? currentEfficiencyMode = null,
            CancellationToken cancellationToken = default)
        {
            ArgumentNullException.ThrowIfNull(process);

            var payload = new ProcessRuleCreationPayload
            {
                Priority = ShouldCaptureCurrentCpuPriority(process.Priority)
                    ? process.Priority
                    : null,
                MemoryPriority = currentMemoryPriority,
                IoPriority = currentIoPriority,
                // Only an explicit choice is worth saving; "Windows decides" is the default anyway.
                EfficiencyMode = currentEfficiencyMode is ProcessEfficiencyMode.SystemManaged ? null : currentEfficiencyMode,
                PreventSystemSleepWhileRunning = preventSystemSleepWhileRunning,
                CpuAssignmentMode = cpuAssignmentMode,
            };

            var affinityPayload = currentCoreSelection == null
                ? await this.BuildAffinityPayloadFromLegacyMaskAsync(
                    process.ProcessorAffinity,
                    "Saved current Process tab affinity",
                    cancellationToken).ConfigureAwait(false)
                : await this.BuildAffinityPayloadFromCoreSelectionAsync(
                    currentCoreSelection,
                    "Saved current Process tab affinity",
                    cancellationToken).ConfigureAwait(false);

            if (!affinityPayload.Success)
            {
                return affinityPayload;
            }

            if (affinityPayload.Payload != null)
            {
                payload = payload with
                {
                    CpuSelection = affinityPayload.Payload.CpuSelection,
                    LegacyAffinityMask = affinityPayload.Payload.LegacyAffinityMask,
                    CpuAssignmentMode = cpuAssignmentMode,
                };
            }

            return await this.SaveRuleAsync(process, payload, cancellationToken).ConfigureAwait(false);
        }

        // Deliberately matched with the same FindExistingRuleIndex that saving uses: if delete and
        // save disagreed on which rule belongs to a process, a rule could become impossible to
        // remove from the UI that created it.
        public async Task<ProcessRuleCreationResult> DeleteRuleAsync(
            ProcessModel process,
            CancellationToken cancellationToken = default)
        {
            ArgumentNullException.ThrowIfNull(process);

            return await this.DeleteMatchingRuleAsync(rules => FindExistingRuleIndex(rules, process), cancellationToken)
                .ConfigureAwait(false);
        }

        // The saved-rules list in the Rules tab holds rules, not processes: it can address a rule
        // whose process is not running, which is exactly when a stale rule needs removing.
        public async Task<ProcessRuleCreationResult> DeleteRuleByIdAsync(
            string ruleId,
            CancellationToken cancellationToken = default)
        {
            if (string.IsNullOrWhiteSpace(ruleId))
            {
                return ProcessRuleCreationResult.Failed("NoSavedRuleToDelete", NoSavedRuleMessage);
            }

            return await this.DeleteMatchingRuleAsync(
                rules => rules.FindIndex(rule => string.Equals(rule.Id, ruleId, StringComparison.Ordinal)),
                cancellationToken).ConfigureAwait(false);
        }

        // Editing a rule in place, from the saved-rules list. The affinity payload is not editable
        // there - that needs the core picker in the Process tab - so it is carried over untouched
        // rather than rebuilt, and only the fields the editor owns are replaced.
        public Task<ProcessRuleCreationResult> UpdateRuleAsync(
            PersistentProcessRule rule,
            CancellationToken cancellationToken = default) =>
            this.UpdateRuleWithCoreSelectionAsync(rule, null, cancellationToken);

        public Task<ProcessRuleCreationResult> UpdateRuleWithCoreSelectionAsync(
            PersistentProcessRule rule,
            IReadOnlyList<bool>? coreSelection,
            CancellationToken cancellationToken = default)
        {
            ArgumentNullException.ThrowIfNull(rule);
            return this.EditRuleAsync(rule.Id, _ => rule, coreSelection, cancellationToken);
        }

        public async Task<ProcessRuleCreationResult> EditRuleAsync(
            string ruleId,
            Func<PersistentProcessRule, PersistentProcessRule> change,
            IReadOnlyList<bool>? coreSelection,
            CancellationToken cancellationToken = default)
        {
            ArgumentNullException.ThrowIfNull(change);

            var result = await this.ruleStore.EditAsync(
                async rules =>
                {
                    var existingIndex = rules.FindIndex(candidate => string.Equals(candidate.Id, ruleId, StringComparison.Ordinal));
                    if (existingIndex < 0)
                    {
                        return ProcessRuleCreationResult.Failed("NoSavedRuleToUpdate", NoSavedRuleMessage);
                    }

                    var existing = rules[existingIndex];
                    var rule = change(existing);
                    if (rule.Priority.HasValue && ProcessPriorityGuardrails.IsBlocked(rule.Priority.Value))
                    {
                        return ProcessRuleCreationResult.Failed(
                            "RealtimePriorityBlocked",
                            ProcessOperationUserMessages.RealtimePriorityBlocked);
                    }

                    var updated = existing with
                    {
                        IsEnabled = rule.IsEnabled,
                        Color = rule.Color,
                        Priority = rule.Priority,
                        MemoryPriority = rule.MemoryPriority,
                        IoPriority = rule.IoPriority,
                        EfficiencyMode = rule.EfficiencyMode,
                        CpuAssignmentMode = rule.CpuAssignmentMode,
                        VerifyAffinityAfterStart = rule.VerifyAffinityAfterStart,
                        AffinityVerificationDelaySeconds = rule.AffinityVerificationDelaySeconds,
                        PreventSystemSleepWhileRunning = rule.PreventSystemSleepWhileRunning,
                        ApplyPriorityOnStart = rule.Priority.HasValue && rule.CpuLoad == null,
                        CpuLoad = rule.CpuLoad,
                        ApplyMemoryPriorityOnStart = rule.MemoryPriority.HasValue,
                        ApplyIoPriorityOnStart = rule.IoPriority.HasValue,
                        ApplyEfficiencyModeOnStart = rule.EfficiencyMode.HasValue,
                        ApplyPriorityViaWindows = rule.ApplyPriorityViaWindows,
                        UpdatedAt = DateTime.UtcNow,
                    };

                    if (CpuLoadRulePolicy.Refusal(updated) is { } loadRefusal)
                    {
                        return ProcessRuleCreationResult.Failed("CpuLoadConditionRefused", loadRefusal);
                    }

                    if (updated.ApplyPriorityViaWindows && WindowsPriorityRulePolicy.Refusal(updated, rules) is { } refusal)
                    {
                        return ProcessRuleCreationResult.Failed("WindowsPriorityRefused", refusal);
                    }

                    if (coreSelection != null)
                    {
                        var affinity = await this.BuildAffinityPayloadFromCoreSelectionAsync(coreSelection, "Saved rule editor", cancellationToken).ConfigureAwait(false);
                        if (!affinity.Success)
                        {
                            return affinity;
                        }

                        if (affinity.Payload == null)
                        {
                            return ProcessRuleCreationResult.Failed("NoActionableRulePayload", NoCurrentSettingsMessage);
                        }

                        updated = updated with
                        {
                            CpuSelection = affinity.Payload.CpuSelection,
                            LegacyAffinityMask = HasSelectionPayload(affinity.Payload.CpuSelection) ? null : affinity.Payload.LegacyAffinityMask,
                            ApplyAffinityOnStart = true,
                        };
                    }

                    rules[existingIndex] = updated;

                    var processName = updated.AppliesToAllGames ? updated.Name
                        : string.IsNullOrWhiteSpace(updated.ProcessName) ? "process"
                        : updated.ProcessName.Trim();

                    return new ProcessRuleCreationResult
                    {
                        Success = true,
                        Updated = true,
                        Rule = updated,
                        UserMessage = UiText.Text("Msg_ProcessRuleCreation_UpdatedSavedRuleFor", "Updated saved rule for {0}.", processName),
                    };
                },
                cancellationToken).ConfigureAwait(false);

            if (result.Rule is { } updated)
            {
                this.logger.LogInformation(
                    "Updated saved rule {RuleId} for process {ProcessName}",
                    updated.Id,
                    string.IsNullOrWhiteSpace(updated.ProcessName) ? "process" : updated.ProcessName.Trim());
            }

            return result;
        }

        // Nothing checked saved rules against the machine they are running on. A rule that pins
        // cores which no longer exist does not announce itself: it fails at apply time, inside a
        // path that reports it as the process having exited. Ask the question where the rules are
        // listed instead, once, at load.
        public async Task<IReadOnlyList<string>> GetRulesNeedingTopologyReviewAsync(
            CancellationToken cancellationToken = default)
        {
            if (this.topologyProvider == null)
            {
                return [];
            }

            var rules = await this.ruleStore.LoadAsync().ConfigureAwait(false);
            if (rules.Count == 0)
            {
                return [];
            }

            CpuTopologySnapshot topology;
            try
            {
                topology = await this.topologyProvider.GetTopologySnapshotAsync(cancellationToken).ConfigureAwait(false);
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                // Without a trustworthy topology the honest answer is to say nothing rather than
                // accuse every rule of being stale.
                this.logger.LogDebug(ex, "Could not read the CPU topology to review saved rules");
                return [];
            }

            return rules
                .Where(rule => rule.ApplyAffinityOnStart
                    && HasSelectionPayload(rule.CpuSelection)
                    && this.migrationService.ShouldRequireReview(
                        rule.CpuSelection!,
                        rule.CpuSelection!.Metadata.TopologySignature,
                        topology))
                .Select(rule => rule.AppliesToAllGames ? rule.Name : string.IsNullOrWhiteSpace(rule.ProcessName) ? "(unnamed)" : rule.ProcessName!)
                .Distinct(StringComparer.OrdinalIgnoreCase)
                .ToList();
        }

        private async Task<ProcessRuleCreationResult> DeleteMatchingRuleAsync(
            Func<List<PersistentProcessRule>, int> findRule,
            CancellationToken cancellationToken)
        {
            var removed = await this.ruleStore.EditAsync<PersistentProcessRule?>(
                rules =>
                {
                    var index = findRule(rules);
                    if (index < 0)
                    {
                        return Task.FromResult<PersistentProcessRule?>(null);
                    }

                    var rule = rules[index];
                    rules.RemoveAt(index);
                    return Task.FromResult<PersistentProcessRule?>(rule);
                },
                cancellationToken).ConfigureAwait(false);

            if (removed == null)
            {
                return ProcessRuleCreationResult.Failed("NoSavedRuleToDelete", NoSavedRuleMessage);
            }

            var processName = removed.AppliesToAllGames ? removed.Name
                : string.IsNullOrWhiteSpace(removed.ProcessName) ? "process" : removed.ProcessName.Trim();
            this.logger.LogInformation("Deleted saved rule {RuleId} for process {ProcessName}", removed.Id, processName);
            return new ProcessRuleCreationResult
            {
                Success = true,
                Rule = removed,
                UserMessage = UiText.Text("Msg_ProcessRuleCreation_DeletedSavedRuleFor", "Deleted saved rule for {0}.", processName),
            };
        }

        public async Task<ProcessRuleCreationResult> SaveRuleAsync(
            ProcessModel process,
            ProcessRuleCreationPayload payload,
            CancellationToken cancellationToken = default)
        {
            ArgumentNullException.ThrowIfNull(process);
            ArgumentNullException.ThrowIfNull(payload);

            var sanitizedPayload = SanitizePayload(payload);
            if (!sanitizedPayload.Success)
            {
                return sanitizedPayload;
            }

            payload = sanitizedPayload.Payload!;
            if (!HasActionablePayload(payload))
            {
                return ProcessRuleCreationResult.Failed("NoActionableRulePayload", NoCurrentSettingsMessage);
            }

            return await this.ruleStore.EditAsync(
                rules =>
                {
                    var existingIndex = FindExistingRuleIndex(rules, process);
                    var created = existingIndex < 0;
                    var now = DateTime.UtcNow;
                    var processName = string.IsNullOrWhiteSpace(process.Name)
                        ? "process"
                        : process.Name.Trim();
                    var executablePath = string.IsNullOrWhiteSpace(process.ExecutablePath)
                        ? null
                        : process.ExecutablePath.Trim();
                    var existing = created ? null : rules[existingIndex];

                    // Saving is a merge, not a replacement. A caller that does not carry a field - or a
                    // field that could not be read from the process this time - must not silently erase
                    // what the rule already had: that turned "Apply CPU assignment and save as rule" into
                    // a quiet way to lose the memory and I/O priority saved a moment earlier. Removing a
                    // field is done by deleting the rule, which is an explicit action.
                    var hasAffinityPayload = HasSelectionPayload(payload.CpuSelection) || payload.LegacyAffinityMask.HasValue;
                    var cpuSelection = hasAffinityPayload ? payload.CpuSelection : existing?.CpuSelection;
                    var legacyAffinityMask = hasAffinityPayload
                        ? (HasSelectionPayload(payload.CpuSelection) ? null : payload.LegacyAffinityMask)
                        : existing?.LegacyAffinityMask;
                    var cpuAssignmentMode = hasAffinityPayload
                        ? payload.CpuAssignmentMode
                        : existing?.CpuAssignmentMode ?? payload.CpuAssignmentMode;
                    var priority = payload.Priority ?? existing?.Priority;
                    var memoryPriority = payload.MemoryPriority ?? existing?.MemoryPriority;
                    var ioPriority = payload.IoPriority ?? existing?.IoPriority;
                    var efficiencyMode = payload.EfficiencyMode ?? existing?.EfficiencyMode;

                    // "with" keeps what this action does not set (name, description, all games) on an existing rule.
                    var rule = (existing ?? new PersistentProcessRule { Name = $"{processName} rule", Description = RuleDescription }) with
                    {
                        Id = existing?.Id ?? Guid.NewGuid().ToString("N"),
                        IsEnabled = true,
                        ProcessName = processName,
                        ExecutablePath = executablePath,
                        CpuSelection = cpuSelection,
                        LegacyAffinityMask = HasSelectionPayload(cpuSelection) ? null : legacyAffinityMask,
                        CpuAssignmentMode = cpuAssignmentMode,
                        Priority = priority,
                        MemoryPriority = memoryPriority,
                        IoPriority = ioPriority,
                        EfficiencyMode = efficiencyMode,
                        ApplyAffinityOnStart = HasSelectionPayload(cpuSelection) || legacyAffinityMask.HasValue,
                        ApplyPriorityOnStart = priority.HasValue && (payload.CpuLoad ?? existing?.CpuLoad) == null,
                        CpuLoad = payload.CpuLoad ?? existing?.CpuLoad,
                        ApplyMemoryPriorityOnStart = memoryPriority.HasValue,
                        ApplyIoPriorityOnStart = ioPriority.HasValue,
                        ApplyEfficiencyModeOnStart = efficiencyMode.HasValue,
                        PreventSystemSleepWhileRunning = payload.PreventSystemSleepWhileRunning || (existing?.PreventSystemSleepWhileRunning ?? false),
                        CreatedAt = existing?.CreatedAt ?? now,
                        UpdatedAt = now,
                    };

                    if (CpuLoadRulePolicy.Refusal(rule) is { } loadRefusal)
                    {
                        return Task.FromResult(ProcessRuleCreationResult.Failed("CpuLoadConditionRefused", loadRefusal));
                    }

                    if (created)
                    {
                        rules.Add(rule);
                    }
                    else
                    {
                        rules[existingIndex] = rule;
                    }

                    return Task.FromResult(new ProcessRuleCreationResult
                    {
                        Success = true,
                        Created = created,
                        Updated = !created,
                        Rule = rule,
                        UserMessage = created
                            ? UiText.Text("Msg_ProcessRuleCreation_SavedRuleFor", "Saved rule for {0}.", processName)
                            : UiText.Text("Msg_ProcessRuleCreation_UpdatedSavedRuleFor", "Updated saved rule for {0}.", processName),
                    });
                },
                cancellationToken).ConfigureAwait(false);
        }

        private static PayloadBuildResult BuildLegacyAffinityPayload(IReadOnlyList<bool> currentCoreSelection)
        {
            if (currentCoreSelection.Count == 0 || !currentCoreSelection.Any(selected => selected))
            {
                return PayloadBuildResult.Empty();
            }

            if (currentCoreSelection.Count > 64)
            {
                return PayloadBuildResult.Failed("UnsafeLegacyAffinity", UnsafeAffinityMessage);
            }

            long legacyMask = 0;
            for (var bit = 0; bit < currentCoreSelection.Count; bit++)
            {
                if (currentCoreSelection[bit])
                {
                    legacyMask |= 1L << bit;
                }
            }

            return legacyMask == 0
                ? PayloadBuildResult.Empty()
                : PayloadBuildResult.Succeeded(new ProcessRuleCreationPayload { LegacyAffinityMask = legacyMask });
        }

        private static PayloadSanitizationResult SanitizePayload(ProcessRuleCreationPayload payload)
        {
            if (payload.Priority.HasValue && ProcessPriorityGuardrails.IsBlocked(payload.Priority.Value))
            {
                return PayloadSanitizationResult.Failed(
                    "RealtimePriorityBlocked",
                    ProcessOperationUserMessages.RealtimePriorityBlocked);
            }

            var hasCpuSelection = HasSelectionPayload(payload.CpuSelection);
            var legacyMask = hasCpuSelection ? null : payload.LegacyAffinityMask;
            if (legacyMask.HasValue && legacyMask.Value == 0)
            {
                legacyMask = null;
            }

            return PayloadSanitizationResult.Succeeded(payload with
            {
                CpuSelection = hasCpuSelection ? payload.CpuSelection : null,
                LegacyAffinityMask = legacyMask,
                CpuAssignmentMode = Enum.IsDefined(payload.CpuAssignmentMode)
                    ? payload.CpuAssignmentMode
                    : CpuAssignmentMode.Automatic,
            });
        }

        private static bool ShouldCaptureCurrentCpuPriority(ProcessPriorityClass priority) =>
            priority is ProcessPriorityClass.Idle
                or ProcessPriorityClass.BelowNormal
                or ProcessPriorityClass.AboveNormal
                or ProcessPriorityClass.High;

        private static bool HasActionablePayload(ProcessRuleCreationPayload payload) =>
            HasSelectionPayload(payload.CpuSelection) ||
            payload.LegacyAffinityMask.HasValue ||
            payload.Priority.HasValue ||
            payload.MemoryPriority.HasValue ||
            payload.IoPriority.HasValue ||
            payload.EfficiencyMode.HasValue ||
            payload.PreventSystemSleepWhileRunning ||
            payload.CpuLoad != null;

        private static bool HasSelectionPayload(CpuSelection? selection) =>
            selection != null &&
            (selection.CpuSetIds.Count > 0 || selection.LogicalProcessors.Count > 0);

        internal static int FindExistingRuleIndex(IReadOnlyList<PersistentProcessRule> rules, ProcessModel process)
        {
            var executablePath = string.IsNullOrWhiteSpace(process.ExecutablePath)
                ? null
                : process.ExecutablePath.Trim();
            if (!string.IsNullOrWhiteSpace(executablePath))
            {
                for (var index = 0; index < rules.Count; index++)
                {
                    if (string.Equals(
                        rules[index].ExecutablePath,
                        executablePath,
                        StringComparison.OrdinalIgnoreCase))
                    {
                        return index;
                    }
                }

                var pathlessNameMatch = FindProcessNameMatchIndex(rules, process, requirePathUnavailable: true);
                return pathlessNameMatch;
            }

            return FindProcessNameMatchIndex(rules, process, requirePathUnavailable: false);
        }

        private static int FindProcessNameMatchIndex(
            IReadOnlyList<PersistentProcessRule> rules,
            ProcessModel process,
            bool requirePathUnavailable)
        {
            var processName = string.IsNullOrWhiteSpace(process.Name)
                ? null
                : process.Name.Trim();
            if (string.IsNullOrWhiteSpace(processName))
            {
                return -1;
            }

            for (var index = 0; index < rules.Count; index++)
            {
                if (requirePathUnavailable && !string.IsNullOrWhiteSpace(rules[index].ExecutablePath))
                {
                    continue;
                }

                if (string.Equals(rules[index].ProcessName, processName, StringComparison.OrdinalIgnoreCase))
                {
                    return index;
                }
            }

            return -1;
        }

        private async Task<PayloadBuildResult> BuildAffinityPayloadFromCoreSelectionAsync(
            IReadOnlyList<bool> currentCoreSelection,
            string selectionReason,
            CancellationToken cancellationToken)
        {
            if (currentCoreSelection.Count == 0 || !currentCoreSelection.Any(selected => selected))
            {
                return PayloadBuildResult.Empty();
            }

            var selection = await this.TryMigrateCoreSelectionAsync(
                currentCoreSelection,
                selectionReason,
                cancellationToken).ConfigureAwait(false);
            if (selection != null)
            {
                return PayloadBuildResult.Succeeded(new ProcessRuleCreationPayload { CpuSelection = selection });
            }

            return BuildLegacyAffinityPayload(currentCoreSelection);
        }

        private async Task<PayloadBuildResult> BuildAffinityPayloadFromLegacyMaskAsync(
            long legacyMask,
            string selectionReason,
            CancellationToken cancellationToken)
        {
            if (legacyMask == 0)
            {
                return PayloadBuildResult.Empty();
            }

            var selection = await this.TryMigrateLegacyMaskAsync(
                legacyMask,
                selectionReason,
                cancellationToken).ConfigureAwait(false);
            if (selection != null)
            {
                return PayloadBuildResult.Succeeded(new ProcessRuleCreationPayload { CpuSelection = selection });
            }

            return PayloadBuildResult.Succeeded(new ProcessRuleCreationPayload { LegacyAffinityMask = legacyMask });
        }

        private async Task<CpuSelection?> TryMigrateCoreSelectionAsync(
            IReadOnlyList<bool> currentCoreSelection,
            string selectionReason,
            CancellationToken cancellationToken)
        {
            if (this.topologyProvider == null)
            {
                return null;
            }

            try
            {
                var topology = await this.topologyProvider.GetTopologySnapshotAsync(cancellationToken).ConfigureAwait(false);
                var migrated = this.migrationService.MigrateFromLegacyCoreMask(currentCoreSelection, topology);
                return WithSelectionReason(migrated.Selection, selectionReason);
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                this.logger.LogDebug(ex, "Could not migrate current core selection to CpuSelection for saved rule");
                return null;
            }
        }

        private async Task<CpuSelection?> TryMigrateLegacyMaskAsync(
            long legacyMask,
            string selectionReason,
            CancellationToken cancellationToken)
        {
            if (this.topologyProvider == null)
            {
                return null;
            }

            try
            {
                var topology = await this.topologyProvider.GetTopologySnapshotAsync(cancellationToken).ConfigureAwait(false);
                var migrated = this.migrationService.MigrateFromLegacyAffinityMask(legacyMask, topology);
                return WithSelectionReason(migrated.Selection, selectionReason);
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                this.logger.LogDebug(ex, "Could not migrate current legacy affinity mask to CpuSelection for saved rule");
                return null;
            }
        }

        private static CpuSelection? WithSelectionReason(CpuSelection? selection, string selectionReason)
        {
            if (!HasSelectionPayload(selection))
            {
                return null;
            }

            return selection! with
            {
                Metadata = selection.Metadata with
                {
                    SelectionReason = selectionReason,
                },
            };
        }

        private sealed record PayloadBuildResult(
            bool Success,
            ProcessRuleCreationPayload? Payload,
            string ErrorCode,
            string UserMessage)
        {
            public static PayloadBuildResult Empty() => new(true, null, string.Empty, string.Empty);

            public static PayloadBuildResult Succeeded(ProcessRuleCreationPayload payload) =>
                new(true, payload, string.Empty, string.Empty);

            public static PayloadBuildResult Failed(string errorCode, string userMessage) =>
                new(false, null, errorCode, userMessage);

            public static implicit operator ProcessRuleCreationResult(PayloadBuildResult result) =>
                ProcessRuleCreationResult.Failed(result.ErrorCode, result.UserMessage);
        }

        private sealed record PayloadSanitizationResult(
            bool Success,
            ProcessRuleCreationPayload? Payload,
            string ErrorCode,
            string UserMessage)
        {
            public static PayloadSanitizationResult Succeeded(ProcessRuleCreationPayload payload) =>
                new(true, payload, string.Empty, string.Empty);

            public static PayloadSanitizationResult Failed(string errorCode, string userMessage) =>
                new(false, null, errorCode, userMessage);

            public static implicit operator ProcessRuleCreationResult(PayloadSanitizationResult result) =>
                ProcessRuleCreationResult.Failed(result.ErrorCode, result.UserMessage);
        }
    }
}
