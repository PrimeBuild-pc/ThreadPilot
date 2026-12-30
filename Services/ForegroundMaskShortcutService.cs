/*
 * ThreadPilot - apply or release a CPU mask on the foreground game from a global shortcut.
 */
namespace ThreadPilot.Services
{
    using System.Collections.Concurrent;
    using System.Diagnostics;
    using Microsoft.Extensions.Logging;
    using ThreadPilot.Helpers;
    using ThreadPilot.Models;

    public sealed record ForegroundMaskShortcutResult(bool Success, string Message);

    public interface IForegroundMaskShortcutService
    {
        Task<ForegroundMaskShortcutResult> ApplyAsync();

        Task<ForegroundMaskShortcutResult> ClearAsync();
    }

    public sealed class ForegroundMaskShortcutService : IForegroundMaskShortcutService
    {
        private readonly IForegroundProcessService foreground;
        private readonly IProcessService processes;
        private readonly ISecurityService security;
        private readonly ICoreMaskService masks;
        private readonly IProcessAffinityApplyCoordinator affinity;
        private readonly IApplicationSettingsService settings;
        private readonly ILogger<ForegroundMaskShortcutService> logger;

        // What each process had before the shortcut touched it, so clearing puts exactly that back.
        private readonly ConcurrentDictionary<int, ProcessUndoSnapshot> applied = new();

        public ForegroundMaskShortcutService(
            IForegroundProcessService foreground,
            IProcessService processes,
            ISecurityService security,
            ICoreMaskService masks,
            IProcessAffinityApplyCoordinator affinity,
            IApplicationSettingsService settings,
            ILogger<ForegroundMaskShortcutService> logger)
        {
            this.foreground = foreground;
            this.processes = processes;
            this.security = security;
            this.masks = masks;
            this.affinity = affinity;
            this.settings = settings;
            this.logger = logger;
        }

        public async Task<ForegroundMaskShortcutResult> ApplyAsync()
        {
            var (process, refusal) = await this.GetTargetAsync().ConfigureAwait(false);
            if (process == null)
            {
                return refusal!;
            }

            await this.masks.InitializeAsync().ConfigureAwait(false);
            var mask = this.masks.GetMaskById(this.settings.Settings.ShortcutCpuMaskId);
            if (mask is not { IsEnabled: true })
            {
                return Fail(UiText.Text("Msg_MaskShortcut_NoMask", "Choose the CPU mask for the shortcut in Settings."));
            }

            var cpuSets = await this.processes.GetCpuAssignmentLogicalProcessorIndexesAsync(process, CpuAssignmentMode.CpuSets).ConfigureAwait(false);
            var before = process.ProcessorAffinity == 0
                ? null
                : ProcessUndoSnapshot.Capture(process, affinity: process.ProcessorAffinity, cpuSets: cpuSets);

            var result = await this.affinity
                .ApplyCoreMaskAsync(process, mask, this.settings.Settings.DefaultCpuAssignmentMode)
                .ConfigureAwait(false);
            this.logger.LogInformation(
                "Shortcut applied mask {Mask} to {Process} (PID {ProcessId}): {Success}, {Detail}",
                mask.Name, process.Name, process.ProcessId, result.Success, result.TechnicalMessage);

            // A verification mismatch still changed something.
            if (!result.Success && result.FailureReason != AffinityApplyFailureReason.VerificationMismatch)
            {
                return Fail($"{process.Name}: {result.Message}");
            }

            if (before != null)
            {
                // Keep the values from before the first apply to this instance.
                this.applied.AddOrUpdate(process.ProcessId, before, (_, older) => before.MergeOlder(older));
            }

            this.masks.RegisterMaskApplication(process.ProcessId, mask.Id);
            return result.Success
                ? new ForegroundMaskShortcutResult(true, UiText.Text("Msg_MaskShortcut_Applied", "Mask '{0}' applied to {1}.", mask.Name, process.Name))
                : Fail($"{process.Name}: {result.Message}");
        }

        public async Task<ForegroundMaskShortcutResult> ClearAsync()
        {
            var (process, refusal) = await this.GetTargetAsync().ConfigureAwait(false);
            if (process == null)
            {
                return refusal!;
            }

            this.affinity.CancelPendingRuleCheck(process.ProcessId);
            string? error = null;
            if (this.applied.TryGetValue(process.ProcessId, out var before) && before.IsSameInstanceRunning())
            {
                error = await before.RestoreAsync(this.processes, null, this.affinity).ConfigureAwait(false);
            }
            else
            {
                // Nothing remembered (applied elsewhere, or ThreadPilot restarted): release to every core.
                await this.processes.ClearProcessCpuSetAsync(process).ConfigureAwait(false);
                await this.masks.InitializeAsync().ConfigureAwait(false);
                var all = this.masks.GetAllCoresMask();
                if (all != null)
                {
                    var result = await this.affinity
                        .ApplyCoreMaskAsync(process, all, CpuAssignmentMode.AffinityMask)
                        .ConfigureAwait(false);
                    error = result.Success ? null : result.Message;
                }
            }

            if (error != null)
            {
                return Fail($"{process.Name}: {error}");
            }

            this.applied.TryRemove(process.ProcessId, out _);
            this.masks.UnregisterMaskApplication(process.ProcessId);
            return new ForegroundMaskShortcutResult(true, UiText.Text("Msg_MaskShortcut_Cleared", "CPU mask cleared from {0}.", process.Name));
        }

        private static ForegroundMaskShortcutResult Fail(string message) => new(false, message);

        private async Task<(ProcessModel? Process, ForegroundMaskShortcutResult? Refusal)> GetTargetAsync()
        {
            var pid = this.foreground.TryGetForegroundProcessId();
            var process = pid is { } id && id != Environment.ProcessId
                ? await this.processes.GetProcessByIdAsync(id).ConfigureAwait(false)
                : null;
            if (process == null)
            {
                return (null, Fail(UiText.Text("Msg_MaskShortcut_NoGame", "No game or app in the foreground.")));
            }

            // Classic hard affinity has no check of its own, so protected processes are refused here.
            if (IsBlocked(this.security, process, "SetProcessAffinity"))
            {
                return (null, Fail(UiText.Text("Msg_MaskShortcut_Protected", "{0} is protected: ThreadPilot does not change it.", process.Name)));
            }

            return (process, null);
        }

        internal static bool IsBlocked(ISecurityService security, ProcessModel process, string operation)
        {
            if (!security.ValidateProcessOperation(process.Name, operation))
            {
                return true;
            }

            try
            {
                using var live = Process.GetProcessById(process.ProcessId);
                return security.IsProtected(live);
            }
            catch (ArgumentException)
            {
                // Already exited: the apply reports it.
                return false;
            }
        }
    }
}
