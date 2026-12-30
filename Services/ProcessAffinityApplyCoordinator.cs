/*
 * ThreadPilot - process tab affinity apply coordination.
 */
namespace ThreadPilot.Services
{
    using Microsoft.Extensions.Logging;
    using ThreadPilot.Models;
    using ThreadPilot.Helpers;

    public interface IProcessAffinityApplyCoordinator
    {
        /// <summary>The user is changing this process's cores: drop the delayed recheck of a saved rule.
        /// Applies made through this interface do it themselves.</summary>
        void CancelPendingRuleCheck(int processId);

        Task<AffinityApplyResult> ApplyCoreMaskAsync(
            ProcessModel process,
            CoreMask coreMask,
            CancellationToken cancellationToken = default);

        Task<AffinityApplyResult> ApplyCoreMaskAsync(
            ProcessModel process,
            CoreMask coreMask,
            CpuAssignmentMode mode,
            CancellationToken cancellationToken = default) =>
            this.ApplyCoreMaskAsync(process, coreMask, cancellationToken);

        Task<AffinityApplyResult> ApplyCoreSelectionAsync(
            ProcessModel process,
            IReadOnlyList<bool> boolMask,
            string selectionReason,
            CancellationToken cancellationToken = default);

        Task<AffinityApplyResult> ApplyCoreSelectionAsync(
            ProcessModel process,
            IReadOnlyList<bool> boolMask,
            string selectionReason,
            CpuAssignmentMode mode,
            CancellationToken cancellationToken = default) =>
            this.ApplyCoreSelectionAsync(process, boolMask, selectionReason, cancellationToken);
    }

    public sealed class ProcessAffinityApplyCoordinator : IProcessAffinityApplyCoordinator
    {
        private readonly IAffinityApplyService affinityApplyService;
        private readonly ICpuTopologyProvider? cpuTopologyProvider;
        private readonly CpuSelectionMigrationService cpuSelectionMigrationService;
        private readonly ILogger<ProcessAffinityApplyCoordinator> logger;
        private readonly PersistentRuleAffinityVerificationService? affinityVerification;

        public ProcessAffinityApplyCoordinator(
            IAffinityApplyService affinityApplyService,
            ICpuTopologyProvider? cpuTopologyProvider,
            CpuSelectionMigrationService cpuSelectionMigrationService,
            ILogger<ProcessAffinityApplyCoordinator> logger,
            PersistentRuleAffinityVerificationService? affinityVerification = null)
        {
            this.affinityVerification = affinityVerification;
            this.affinityApplyService = affinityApplyService ?? throw new ArgumentNullException(nameof(affinityApplyService));
            this.cpuTopologyProvider = cpuTopologyProvider;
            this.cpuSelectionMigrationService = cpuSelectionMigrationService ?? throw new ArgumentNullException(nameof(cpuSelectionMigrationService));
            this.logger = logger ?? throw new ArgumentNullException(nameof(logger));
        }

        public void CancelPendingRuleCheck(int processId) => this.affinityVerification?.CancelPending(processId);

        public Task<AffinityApplyResult> ApplyCoreMaskAsync(
            ProcessModel process,
            CoreMask coreMask,
            CancellationToken cancellationToken = default) =>
            this.ApplyCoreMaskAsync(process, coreMask, CpuAssignmentMode.Automatic, cancellationToken);

        public Task<AffinityApplyResult> ApplyCoreMaskAsync(
            ProcessModel process,
            CoreMask coreMask,
            CpuAssignmentMode mode,
            CancellationToken cancellationToken = default)
        {
            ArgumentNullException.ThrowIfNull(coreMask);

            if (HasSelectionPayload(coreMask.CpuSelection))
            {
                this.CancelPendingRuleCheck(process.ProcessId);
                return mode == CpuAssignmentMode.Automatic
                    ? this.affinityApplyService.ApplyAsync(process, coreMask.CpuSelection!)
                    : this.affinityApplyService.ApplyAsync(process, coreMask.CpuSelection!, mode);
            }

            return this.ApplyCoreSelectionAsync(
                process,
                coreMask.BoolMask.ToList(),
                $"Manual Process tab mask '{coreMask.Name}'",
                mode,
                cancellationToken);
        }

        public async Task<AffinityApplyResult> ApplyCoreSelectionAsync(
            ProcessModel process,
            IReadOnlyList<bool> boolMask,
            string selectionReason,
            CancellationToken cancellationToken = default)
        {
            return await this.ApplyCoreSelectionAsync(
                process,
                boolMask,
                selectionReason,
                CpuAssignmentMode.Automatic,
                cancellationToken).ConfigureAwait(false);
        }

        public async Task<AffinityApplyResult> ApplyCoreSelectionAsync(
            ProcessModel process,
            IReadOnlyList<bool> boolMask,
            string selectionReason,
            CpuAssignmentMode mode,
            CancellationToken cancellationToken = default)
        {
            ArgumentNullException.ThrowIfNull(process);
            ArgumentNullException.ThrowIfNull(boolMask);

            if (boolMask.Count == 0 || !boolMask.Any(selected => selected))
            {
                return AffinityApplyResult.Failed(
                    AffinityApplyErrorCodes.InvalidSelection,
                    ProcessOperationUserMessages.InvalidTopology,
                    UiText.Text("Msg_ProcessAffinityApplyCoordinator_ManualCpuSelectionIsEmpty", "Manual CPU selection is empty."),
                    isInvalidTopology: true,
                    failureReason: AffinityApplyFailureReason.InvalidMask);
            }

            this.CancelPendingRuleCheck(process.ProcessId);

            var migratedSelection = await this.TryMigrateToCpuSelectionAsync(
                boolMask,
                selectionReason,
                cancellationToken).ConfigureAwait(false);
            if (migratedSelection != null)
            {
                return await this.affinityApplyService.ApplyAsync(process, migratedSelection, mode).ConfigureAwait(false);
            }

            if (!TryBuildSafeLegacyMask(boolMask, out var legacyMask, out var legacyFailure))
            {
                return legacyFailure;
            }

            if (mode == CpuAssignmentMode.Automatic)
            {
                return await this.affinityApplyService.ApplyAsync(process, legacyMask).ConfigureAwait(false);
            }

            var processors = boolMask
                .Select((selected, index) => (selected, index))
                .Where(item => item.selected)
                .Select(item => new ProcessorRef(0, (byte)item.index, item.index))
                .ToList();
            return await this.affinityApplyService.ApplyAsync(
                process,
                new CpuSelection { LogicalProcessors = processors },
                mode).ConfigureAwait(false);
        }

        private async Task<CpuSelection?> TryMigrateToCpuSelectionAsync(
            IReadOnlyList<bool> boolMask,
            string selectionReason,
            CancellationToken cancellationToken)
        {
            if (this.cpuTopologyProvider == null)
            {
                return null;
            }

            try
            {
                var topology = await this.cpuTopologyProvider.GetTopologySnapshotAsync(cancellationToken).ConfigureAwait(false);
                var migrated = this.cpuSelectionMigrationService.MigrateFromLegacyCoreMask(boolMask, topology);
                if (!HasSelectionPayload(migrated.Selection))
                {
                    return null;
                }

                return migrated.Selection with
                {
                    Metadata = migrated.Selection.Metadata with
                    {
                        SelectionReason = string.IsNullOrWhiteSpace(selectionReason)
                            ? migrated.Selection.Metadata.SelectionReason
                            : selectionReason,
                    },
                };
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                this.logger.LogDebug(ex, "Could not migrate manual Process tab CPU selection to CpuSelection");
                return null;
            }
        }

        private static bool HasSelectionPayload(CpuSelection? selection) =>
            selection != null &&
            (selection.CpuSetIds.Count > 0 || selection.LogicalProcessors.Count > 0);

        private static bool TryBuildSafeLegacyMask(
            IReadOnlyList<bool> boolMask,
            out long legacyMask,
            out AffinityApplyResult failure)
        {
            legacyMask = 0;
            failure = default!;

            if (boolMask.Count > 64)
            {
                failure = AffinityApplyResult.Failed(
                    AffinityApplyErrorCodes.LegacyFallbackUnsafe,
                    ProcessOperationUserMessages.LegacyFallbackBlocked,
                    UiText.Text("Msg_ProcessAffinityApplyCoordinator_ManualCpuSelectionExceedsThe", "Manual CPU selection exceeds the legacy single-group 64-bit affinity mask."),
                    isLegacyFallbackBlocked: true,
                    failureReason: AffinityApplyFailureReason.InvalidMask);
                return false;
            }

            for (var bit = 0; bit < boolMask.Count; bit++)
            {
                if (boolMask[bit])
                {
                    legacyMask |= 1L << bit;
                }
            }

            if (legacyMask == 0)
            {
                failure = AffinityApplyResult.Failed(
                    AffinityApplyErrorCodes.InvalidSelection,
                    ProcessOperationUserMessages.InvalidTopology,
                    UiText.Text("Msg_ProcessAffinityApplyCoordinator_ManualCpuSelectionDoesNot", "Manual CPU selection does not contain any enabled CPUs."),
                    isInvalidTopology: true,
                    failureReason: AffinityApplyFailureReason.InvalidMask);
                return false;
            }

            return true;
        }
    }
}
