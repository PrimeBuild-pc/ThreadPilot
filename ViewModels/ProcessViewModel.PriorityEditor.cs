namespace ThreadPilot.ViewModels
{
    using System.ComponentModel;
    using System.Diagnostics;
    using CommunityToolkit.Mvvm.ComponentModel;
    using CommunityToolkit.Mvvm.Input;
    using ThreadPilot.Models;
    using ThreadPilot.Services;
    using ThreadPilot.Helpers;

    public partial class ProcessViewModel
    {
        // Null shows an empty picker: the value could not be read for this process.
        [ObservableProperty]
        private ProcessPriorityClass? pendingCpuPriority;

        [ObservableProperty]
        private ProcessMemoryPriority? pendingMemoryPriority;

        [ObservableProperty]
        private ProcessIoPriority? pendingIoPriority;

        [ObservableProperty]
        private ProcessEfficiencyMode? pendingEfficiencyMode;

        private ProcessUndoSnapshot? priorityUndo;

        [RelayCommand]
        private Task ApplySelectedCpuPriority() =>
            this.PendingCpuPriority is { } value ? this.SetContextCpuPriorityAsync(this.SelectedProcess, value) : Task.CompletedTask;

        [RelayCommand]
        private Task ApplySelectedMemoryPriority() =>
            this.PendingMemoryPriority is { } value ? this.SetContextMemoryPriorityAsync(this.SelectedProcess, value) : Task.CompletedTask;

        [RelayCommand]
        private Task ApplySelectedIoPriority() =>
            this.PendingIoPriority is { } value ? this.SetContextIoPriorityAsync(this.SelectedProcess, value) : Task.CompletedTask;

        [RelayCommand]
        private Task ApplySelectedEfficiencyMode() =>
            this.PendingEfficiencyMode is { } value ? this.SetContextEfficiencyModeAsync(this.SelectedProcess, value) : Task.CompletedTask;

        // The summary is re-read on selection and after every change, so the pickers start from what the process has now.
        private void OnSelectedProcessSummaryChanged(object? sender, PropertyChangedEventArgs e)
        {
            var summary = this.SelectedProcessSummary;
            switch (e.PropertyName)
            {
                case nameof(SelectedProcessSummaryViewModel.CpuPriority):
                case nameof(SelectedProcessSummaryViewModel.HasSelection):
                    this.PendingCpuPriority = summary.HasSelection ? summary.CpuPriority : null;
                    break;
                case nameof(SelectedProcessSummaryViewModel.MemoryPriority):
                    this.PendingMemoryPriority = summary.MemoryPriority;
                    break;
                case nameof(SelectedProcessSummaryViewModel.IoPriority):
                    this.PendingIoPriority = summary.IoPriority;
                    break;
                case nameof(SelectedProcessSummaryViewModel.EfficiencyMode):
                    this.PendingEfficiencyMode = summary.EfficiencyMode;
                    break;
            }

            this.UpdatePendingChanges();
        }

        [RelayCommand]
        private Task SetContextEfficiencyOn(ProcessModel? process) => this.SetContextEfficiencyModeAsync(process, ProcessEfficiencyMode.On);

        [RelayCommand]
        private Task SetContextEfficiencyOff(ProcessModel? process) => this.SetContextEfficiencyModeAsync(process, ProcessEfficiencyMode.Off);

        [RelayCommand]
        private Task SetContextEfficiencySystemManaged(ProcessModel? process) => this.SetContextEfficiencyModeAsync(process, ProcessEfficiencyMode.SystemManaged);

        private async Task<bool> SetContextEfficiencyModeAsync(ProcessModel? process, ProcessEfficiencyMode mode)
        {
            if (process == null || this.memoryPriorityService == null)
            {
                return false;
            }

            var previous = await this.memoryPriorityService.GetEfficiencyModeAsync(process);
            var undo = previous.HasValue ? ProcessUndoSnapshot.Capture(process, efficiency: previous) : null;
            var result = await this.memoryPriorityService.SetEfficiencyModeAsync(process, mode);
            if (!result.Success)
            {
                this.SetContextError(result.UserMessage);
                await this.LogUserActionAsync(
                    "ProcessEfficiencyModeFailed",
                    result.UserMessage,
                    $"Process: {process.Name}, PID: {process.ProcessId}, Mode: {mode}");
                await this.UpdateSelectedProcessSummaryAsync(process);
                return false;
            }

            this.RememberPriority(undo);
            this.SetStatus(Helpers.UiText.Text("Msg_Process_EfficiencyModeAppliedTo", "Efficiency mode applied to {0}: {1}.", process.Name, mode), false);
            await this.LogUserActionAsync(
                "ProcessEfficiencyModeChanged",
                Helpers.UiText.Text("Activity_EfficiencyModeChanged", "Efficiency mode changed for {0}: {1}", process.Name, Helpers.UiText.Text("EfficiencyMode_" + mode, mode.ToString())),
                $"PID: {process.ProcessId}");
            await this.UpdateSelectedProcessSummaryAsync(process);
            return true;
        }

        private bool CanUndoPriority() => this.priorityUndo != null;

        private void RememberPriority(ProcessUndoSnapshot? snapshot)
        {
            this.priorityUndo = snapshot;
            this.UndoPriorityCommand.NotifyCanExecuteChanged();
        }

        [RelayCommand(CanExecute = nameof(CanUndoPriority))]
        private async Task UndoPriorityAsync()
        {
            var undo = this.priorityUndo;
            if (undo == null)
            {
                return;
            }

            try
            {
                var error = await undo.RestoreAsync(this.processService, this.memoryPriorityService, this.processAffinityApplyCoordinator);
                if (error != null)
                {
                    if (error == ProcessOperationUserMessages.ProcessExited)
                    {
                        this.RememberPriority(null);
                    }

                    this.SetContextError(error);
                    return;
                }

                this.RememberPriority(null);
                if (undo.Affinity.HasValue && this.SelectedProcess is { } selected && selected.ProcessId == undo.ProcessId)
                {
                    await this.HandleSelectedProcessChangedAsync(selected);
                }

                this.SetStatus(this.UiText("ProcessView_PriorityRestored", Helpers.UiText.Text("Msg_Process_PreviousPriorityRestored", "Previous settings restored.")), false);
                await this.LogUserActionAsync("ProcessPriorityRestored", Helpers.UiText.Text("Activity_PriorityRestored", "Previous priority restored for {0}", undo.Name), $"PID: {undo.ProcessId}");
                if (this.SelectedProcess?.ProcessId == undo.ProcessId)
                {
                    await this.TryRefreshContextProcessSummaryAsync(this.SelectedProcess);
                }
            }
            catch (Exception ex)
            {
                this.SetContextError(MapProcessOperationException(ex));
            }
        }

        private string UiText(string key, string fallback)
        {
            var text = this.uiLocalization?.GetString(key);
            return string.IsNullOrWhiteSpace(text) || text == key ? fallback : text;
        }
    }
}
