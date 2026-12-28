/*
 * ThreadPilot - one Apply / Discard for every change staged in the Process tab details panel.
 */
namespace ThreadPilot.ViewModels
{
    using System;
    using System.Collections.Generic;
    using System.Globalization;
    using System.Linq;
    using System.Threading.Tasks;
    using CommunityToolkit.Mvvm.ComponentModel;
    using CommunityToolkit.Mvvm.Input;
    using ThreadPilot.Models;
    using ThreadPilot.Services;

    public partial class ProcessViewModel
    {
        private string? lastContextError;

        [ObservableProperty]
        private int pendingChangeCount;

        [ObservableProperty]
        private string applyButtonText = string.Empty;

        [ObservableProperty]
        private string applyResultText = string.Empty;

        private bool HasPendingCpuPriority => this.PendingCpuPriority is { } value && value != this.SelectedProcessSummary.CpuPriority;

        private bool HasPendingMemoryPriority => this.PendingMemoryPriority is { } value && value != this.SelectedProcessSummary.MemoryPriority;

        private bool HasPendingIoPriority => this.PendingIoPriority is { } value && value != this.SelectedProcessSummary.IoPriority;

        private bool HasPendingEfficiencyMode => this.PendingEfficiencyMode is { } value && value != this.SelectedProcessSummary.EfficiencyMode;

        partial void OnPendingCpuPriorityChanged(System.Diagnostics.ProcessPriorityClass? value) => this.UpdatePendingChanges();

        partial void OnPendingMemoryPriorityChanged(ProcessMemoryPriority? value) => this.UpdatePendingChanges();

        partial void OnPendingIoPriorityChanged(ProcessIoPriority? value) => this.UpdatePendingChanges();

        partial void OnPendingEfficiencyModeChanged(ProcessEfficiencyMode? value) => this.UpdatePendingChanges();

        partial void OnHasPendingAffinityEditsChanged(bool value) => this.UpdatePendingChanges();

        private void UpdatePendingChanges()
        {
            this.PendingChangeCount = this.SelectedProcess == null ? 0 : new[]
            {
                this.HasPendingCpuPriority,
                this.HasPendingMemoryPriority,
                this.HasPendingIoPriority,
                this.HasPendingEfficiencyMode,
                this.HasPendingAffinityEdits,
            }.Count(pending => pending);
            this.ApplyButtonText = string.Format(CultureInfo.CurrentCulture, this.UiText("ProcessView_ApplyCount", "Apply ({0})"), this.PendingChangeCount);
            this.ApplyPendingChangesCommand.NotifyCanExecuteChanged();
            this.DiscardPendingChangesCommand.NotifyCanExecuteChanged();
        }

        private bool HasPendingChanges() => this.PendingChangeCount > 0;

        [RelayCommand(CanExecute = nameof(HasPendingChanges))]
        private async Task ApplyPendingChanges()
        {
            var process = this.SelectedProcess;
            if (process == null)
            {
                return;
            }

            // Read everything first: each apply re-reads the process, which resets the pickers to its values.
            var cpu = this.HasPendingCpuPriority ? this.PendingCpuPriority : null;
            var memory = this.HasPendingMemoryPriority ? this.PendingMemoryPriority : null;
            var io = this.HasPendingIoPriority ? this.PendingIoPriority : null;
            var efficiency = this.HasPendingEfficiencyMode ? this.PendingEfficiencyMode : null;
            var affinity = this.HasPendingAffinityEdits;
            var applied = new List<string>();
            var failed = new List<string>();
            var previousUndo = this.priorityUndo;
            ProcessUndoSnapshot? undo = null;
            this.priorityUndo = null;
            this.ApplyResultText = string.Empty;

            async Task Run(string key, string fallback, Func<Task<bool>> apply)
            {
                this.lastContextError = null;
                var success = false;
                try
                {
                    success = await apply();
                }
                catch (Exception ex)
                {
                    this.lastContextError = MapProcessOperationException(ex);
                }

                var name = this.UiText(key, fallback);
                if (success)
                {
                    applied.Add(name);
                }
                else
                {
                    failed.Add(this.lastContextError == null ? name : $"{name} ({this.lastContextError})");
                }

                // One Undo takes back everything this Apply changed.
                if (this.priorityUndo is { } step)
                {
                    undo = step.MergeOlder(undo);
                    this.priorityUndo = null;
                }
            }

            if (cpu is { } cpuValue)
            {
                await Run("ProcessView_RowCpu", "CPU priority", () => this.SetContextCpuPriorityAsync(process, cpuValue));
            }

            if (memory is { } memoryValue)
            {
                await Run("ProcessView_RowMemory", "Memory priority", () => this.SetContextMemoryPriorityAsync(process, memoryValue));
            }

            if (io is { } ioValue)
            {
                await Run("ProcessView_RowIo", "I/O priority", () => this.SetContextIoPriorityAsync(process, ioValue));
            }

            if (efficiency is { } efficiencyValue)
            {
                await Run("ProcessView_RowEfficiency", "Efficiency mode", () => this.SetContextEfficiencyModeAsync(process, efficiencyValue));
            }

            if (affinity)
            {
                // The staged cores belong to the process that was selected when Apply was pressed.
                await Run("ProcessView_CoresSection", "CPU cores", () => ReferenceEquals(this.SelectedProcess, process)
                    ? this.ApplyAffinityToProcessAsync(process, "Manual Process tab CPU selection")
                    : Task.FromResult(false));
            }

            this.RememberPriority(undo ?? previousUndo);

            var lines = new List<string>();
            if (applied.Count > 0)
            {
                lines.Add(string.Format(CultureInfo.CurrentCulture, this.UiText("ProcessView_ApplyDone", "Applied: {0}"), string.Join(", ", applied)));
            }

            if (failed.Count > 0)
            {
                lines.Add(string.Format(CultureInfo.CurrentCulture, this.UiText("ProcessView_ApplyFailed", "Not applied: {0}"), string.Join(", ", failed)));
            }

            var summary = string.Join(Environment.NewLine, lines);
            if (failed.Count > 0)
            {
                this.SetContextError(summary);
            }

            if (ReferenceEquals(this.SelectedProcess, process))
            {
                this.ApplyResultText = summary;
                this.UpdatePendingChanges();
            }
        }

        [RelayCommand(CanExecute = nameof(HasPendingChanges))]
        private async Task DiscardPendingChanges()
        {
            var summary = this.SelectedProcessSummary;
            this.PendingCpuPriority = summary.CpuPriority;
            this.PendingMemoryPriority = summary.MemoryPriority;
            this.PendingIoPriority = summary.IoPriority;
            this.PendingEfficiencyMode = summary.EfficiencyMode;
            this.ApplyResultText = string.Empty;

            if (this.HasPendingAffinityEdits && this.SelectedProcess is { } process)
            {
                await this.ReloadAffinityFromProcessAsync(process);
            }
        }

        private async Task ReloadAffinityFromProcessAsync(ProcessModel process)
        {
            this.SetCpuAssignmentMode(
                this.settingsService?.Settings.DefaultCpuAssignmentMode ?? CpuAssignmentMode.Automatic,
                overriddenByRule: false);
            this.HasPendingAffinityEdits = false;
            this.UpdateAffinityDisplayState();
            await this.HandleSelectedProcessChangedAsync(process);
        }
    }
}
