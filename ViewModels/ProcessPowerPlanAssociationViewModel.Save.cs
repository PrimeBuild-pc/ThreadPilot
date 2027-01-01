/*
 * ThreadPilot - rules page: everything that writes. The switch, the order and the footer are saved at once; the rest of
 * a row is a draft until Save.
 */
namespace ThreadPilot.ViewModels
{
    using System;
    using System.Collections.Generic;
    using System.IO;
    using System.Linq;
    using System.Threading.Tasks;
    using CommunityToolkit.Mvvm.ComponentModel;
    using CommunityToolkit.Mvvm.Input;
    using Microsoft.Extensions.Logging;
    using ThreadPilot.Helpers;
    using ThreadPilot.Models;
    using ThreadPilot.Services;

    public partial class ProcessPowerPlanAssociationViewModel
    {
        private DeletedRow? deleted;

        /// <summary>Gets the sentence that offers to undo the last deletion; empty when there is none.</summary>
        [ObservableProperty]
        private string undoText = string.Empty;

        [RelayCommand]
        private async Task SaveRowAsync(RuleRowViewModel row)
        {
            var wanted = row.Draft;
            var saved = await this.WriteAsync(row, row.Saved, wanted).ConfigureAwait(true);
            if (saved && row.Data.Rule is { AppliesToAllGames: true, IsEnabled: true })
            {
                // Games already running get the rule now, not at their next start.
                await this.monitorManagerService.EvaluateCurrentProcessesAsync().ConfigureAwait(true);
            }
        }

        [RelayCommand]
        private void CancelRow(RuleRowViewModel row)
        {
            this.ForgetSaveError();
            if (row.IsNew)
            {
                this.OtherRows.Remove(row);
                this.OpenedRow = ReferenceEquals(this.OpenedRow, row) ? null : this.OpenedRow;
            }
            else
            {
                row.Draft = row.Saved;
            }

            this.Update();
        }

        [RelayCommand]
        private async Task ToggleRowAsync(RuleRowViewModel row)
        {
            if (row.IsNew)
            {
                row.Edit(values => values with { IsEnabled = !values.IsEnabled });
                return;
            }

            var enabled = !row.Saved.IsEnabled;
            var draft = row.Draft;
            var after = row.Saved with { IsEnabled = enabled };
            row.Draft = row.Saved;
            await this.WriteAsync(row, row.Saved, after, () => row.Draft = draft with { IsEnabled = row.Saved.IsEnabled }).ConfigureAwait(true);
        }

        [RelayCommand]
        private async Task SaveAsNewAsync(RuleRowViewModel row)
        {
            var data = new RuleRowData(null, null) { NewName = row.Draft.Name, NewPath = row.Draft.Path };
            var copy = new RuleRowViewModel(data, this.Values(data), this.OnRowEdited);
            if (await this.WriteAsync(copy, copy.Saved, row.Draft).ConfigureAwait(true))
            {
                row.Draft = row.Saved;
                this.Update();
            }
        }

        [RelayCommand]
        private async Task ApplyNowAsync(RuleRowViewModel row)
        {
            if (this.ruleAutoApplyService == null || row.Data.Rule is not { } rule)
            {
                return;
            }

            try
            {
                await this.ruleAutoApplyService.ApplyNowAsync(this.runningPrograms.Running, rule.Id, dryRun: false).ConfigureAwait(true);
                this.Update();
            }
            catch (Exception ex)
            {
                this.ShowError(UiText.Text("Rules_ErrorApplying", "Could not apply the rule: {0}", ex.Message));
            }
        }

        [RelayCommand]
        private Task MoveUpAsync(RuleRowViewModel row) => this.MoveToAsync(row, this.PlanRows.IndexOf(row) - 1);

        [RelayCommand]
        private Task MoveDownAsync(RuleRowViewModel row) => this.MoveToAsync(row, this.PlanRows.IndexOf(row) + 1);

        [RelayCommand]
        private Task MoveToTopAsync(RuleRowViewModel row) => this.MoveToAsync(row, 0);

        [RelayCommand]
        private Task MoveAboveBlockerAsync(RuleRowViewModel row)
        {
            var blocker = this.PlanRows.FirstOrDefault(other => other != row && other.Name == row.Blocker);
            return blocker == null ? Task.CompletedTask : this.MoveToAsync(row, this.PlanRows.IndexOf(blocker));
        }

        /// <summary>Gives a plan rule this place in the order, which is its precedence.</summary>
        public async Task MoveToAsync(RuleRowViewModel row, int index)
        {
            var from = this.PlanRows.IndexOf(row);
            index = Math.Clamp(index, 0, Math.Max(this.PlanRows.Count - 1, 0));
            if (from < 0 || from == index)
            {
                return;
            }

            this.ownWrites++;
            try
            {
                this.PlanRows.Move(from, index);
                var order = this.PlanRows.Select(other => other.Data.Plan!.Id).ToList();
                if (!await this.associationService.ReorderAsync(order).ConfigureAwait(true))
                {
                    this.ShowError(UiText.Text("Msg_ProcessPowerPlanAssociation_FailedToUpdateRule", "Failed to update rule"));
                }
            }
            catch (Exception ex)
            {
                this.ShowError(UiText.Text("Msg_ProcessPowerPlanAssociation_ErrorUpdatingRule", "Error updating rule: {0}", ex.Message));
            }
            finally
            {
                this.ownWrites--;
            }

            await this.ReloadAsync().ConfigureAwait(true);
        }

        [RelayCommand]
        private async Task DeleteRowAsync(RuleRowViewModel row)
        {
            if (row.IsNew)
            {
                this.CancelRow(row);
                return;
            }

            var gone = new DeletedRow(row.Name, row.Data, this.PlanRows.Select(other => other.Data.Plan!.Id).ToList());
            this.ownWrites++;
            var failed = false;
            try
            {
                if (row.Data.Rule is { } rule && this.ruleCreationService != null)
                {
                    var result = await this.ruleCreationService.DeleteRuleByIdAsync(rule.Id).ConfigureAwait(true);
                    if (!result.Success)
                    {
                        this.ShowError(result.UserMessage);
                        failed = true;
                    }
                }

                if (!failed && row.Data.Plan is { } plan && !await this.associationService.RemoveAssociationAsync(plan.Id).ConfigureAwait(true))
                {
                    this.ShowError(UiText.Text("Msg_ProcessPowerPlanAssociation_FailedToRemoveRule", "Failed to remove rule"));
                    failed = true;
                }
            }
            catch (Exception ex)
            {
                this.ShowError(UiText.Text("Msg_ProcessPowerPlanAssociation_ErrorRemovingRule", "Error removing rule: {0}", ex.Message));
                failed = true;
            }
            finally
            {
                this.ownWrites--;
            }

            if (!failed)
            {
                // Nothing left to keep of this row: what was typed goes with it.
                row.Draft = row.Saved;
                this.deleted = gone;
                this.UndoText = UiText.Text("Rules_Deleted", "Rule for {0} deleted.", gone.Name);
            }

            await this.ReloadAsync().ConfigureAwait(true);
        }

        [RelayCommand]
        private async Task UndoDeleteAsync()
        {
            if (this.deleted is not { } gone)
            {
                return;
            }

            this.ownWrites++;
            try
            {
                if (gone.Data.Plan is { } plan)
                {
                    if (!await this.associationService.AddAssociationAsync(plan.CreateSnapshot()).ConfigureAwait(true))
                    {
                        this.ShowError(UiText.Text("Msg_ProcessPowerPlanAssociation_FailedToAddRuleIt", "Failed to add rule - it may already exist"));
                        return;
                    }

                    await this.associationService.ReorderAsync(gone.Order).ConfigureAwait(true);
                }

                if (gone.Data.Rule is { } rule && this.persistentRuleStore != null)
                {
                    await this.persistentRuleStore.EditAsync(rules =>
                    {
                        rules.Add(rule);
                        return Task.FromResult(true);
                    }).ConfigureAwait(true);
                }

                this.ForgetDeleted();
            }
            catch (Exception ex)
            {
                this.ShowError(UiText.Text("Msg_ProcessPowerPlanAssociation_ErrorAddingRule", "Error adding rule: {0}", ex.Message));
            }
            finally
            {
                this.ownWrites--;
                await this.ReloadAsync().ConfigureAwait(true);
            }
        }

        /// <summary>Opens the row of this program, or a new one to fill in.</summary>
        public void AddProgram(string name, string path)
        {
            var program = RuleRowData.WithoutExe(Path.GetFileName(name.Trim()));
            if (program.Length == 0)
            {
                return;
            }

            var row = this.Rows.FirstOrDefault(other => !other.IsAllGames
                && (string.Equals(other.Draft.Name, program, StringComparison.OrdinalIgnoreCase)
                    || string.Equals(RuleRowData.WithoutExe(other.Draft.Name), program, StringComparison.OrdinalIgnoreCase)));
            if (row == null)
            {
                var data = new RuleRowData(null, null) { NewName = program, NewPath = path };
                row = new RuleRowViewModel(data, this.Values(data), this.OnRowEdited);
                this.OtherRows.Add(row);
                this.Update();
            }

            this.Open(row);
            this.RowRequested?.Invoke(this, row);
        }

        /// <summary>The open programs without a rule, one for each name, for the add row.</summary>
        public IReadOnlyList<ProcessModel> Suggestions(string typed)
        {
            var taken = this.Rows.Select(row => RuleRowData.WithoutExe(row.Draft.Name)).ToHashSet(StringComparer.OrdinalIgnoreCase);
            return (this.runningPrograms.Running ?? [])
                .Where(process => !taken.Contains(RuleRowData.WithoutExe(process.Name))
                    && process.Name.Contains(typed.Trim(), StringComparison.OrdinalIgnoreCase))
                .DistinctBy(process => process.Name, StringComparer.OrdinalIgnoreCase)
                .OrderBy(process => process.Name, StringComparer.OrdinalIgnoreCase)
                .ToList();
        }

        /// <summary>The open programs, one for each executable, to pick the program of a row.</summary>
        public IReadOnlyList<ProcessModel> OpenPrograms() => (this.runningPrograms.Running ?? [])
            .DistinctBy(process => string.IsNullOrEmpty(process.ExecutablePath) ? process.Name : process.ExecutablePath, StringComparer.OrdinalIgnoreCase)
            .OrderBy(process => process.Name, StringComparer.OrdinalIgnoreCase)
            .ToList();

        [RelayCommand]
        private void UseProcess(ProcessModel process) => this.AddProgram(process.Name, process.ExecutablePath ?? string.Empty);

        // One all-games rule is enough: asking again opens the one that is there.
        [RelayCommand]
        private async Task AddAllGamesRuleAsync()
        {
            if (this.persistentRuleStore == null)
            {
                return;
            }

            this.ownWrites++;
            PersistentProcessRule rule;
            try
            {
                rule = await this.persistentRuleStore.EditAsync(rules =>
                {
                    var existing = rules.FirstOrDefault(candidate => candidate.AppliesToAllGames);
                    if (existing == null)
                    {
                        existing = new PersistentProcessRule
                        {
                            Name = this.Localize("Rules_AllGames", "All games"),
                            AppliesToAllGames = true,
                            IsEnabled = true,
                        };
                        rules.Add(existing);
                    }

                    return Task.FromResult(existing);
                }).ConfigureAwait(true);
            }
            catch (Exception ex)
            {
                this.Logger.LogWarning(ex, "Could not add the all-games rule");
                this.ShowError(ex.Message);
                return;
            }
            finally
            {
                this.ownWrites--;
            }

            await this.ReloadAsync().ConfigureAwait(true);
            this.OpenRule(rule.Id);
        }

        /// <summary>Puts the chosen program file in the open row, or starts a row for it.</summary>
        [RelayCommand]
        private void BrowseExecutable(RuleRowViewModel? row)
        {
            try
            {
                var dialog = new Microsoft.Win32.OpenFileDialog
                {
                    Title = UiText.Text("Msg_ProcessPowerPlanAssociation_SelectExecutableFile", "Select Executable File"),
                    Filter = "Executable Files (*.exe)|*.exe|All Files (*.*)|*.*",
                    CheckFileExists = true,
                };
                if (dialog.ShowDialog() != true)
                {
                    return;
                }

                if (!string.Equals(Path.GetExtension(dialog.FileName), ".exe", StringComparison.OrdinalIgnoreCase))
                {
                    this.ShowError(UiText.Text("Msg_ProcessPowerPlanAssociation_SelectedFileIsNotA", "Selected file is not a valid executable"));
                }
                else if (row == null)
                {
                    this.AddProgram(Path.GetFileName(dialog.FileName), dialog.FileName);
                }
                else
                {
                    row.Edit(values => values with { Name = Path.GetFileNameWithoutExtension(dialog.FileName), Path = dialog.FileName });
                }
            }
            catch (Exception ex)
            {
                this.ShowError(UiText.Text("Msg_ProcessPowerPlanAssociation_ErrorSelectingExecutable", "Error selecting executable: {0}", ex.Message));
            }
        }

        partial void OnDefaultPlanChanged(PowerPlanModel? value)
        {
            if (!this.isLoading && value != null)
            {
                this.SetDefaultPowerPlanCommand.Execute(null);
            }
        }

        partial void OnPowerPlanChangeDelayMsChanged(int value)
        {
            if (!this.isLoading)
            {
                this.SaveConfigurationCommand.Execute(null);
            }
        }

        [RelayCommand]
        private async Task SetDefaultPowerPlanAsync()
        {
            if (this.DefaultPlan is not { } plan)
            {
                return;
            }

            try
            {
                if (!await this.associationService.SetDefaultPowerPlanAsync(plan.Guid, plan.Guid.Length == 0 ? string.Empty : plan.Name).ConfigureAwait(true))
                {
                    this.ShowError(UiText.Text("Msg_ProcessPowerPlanAssociation_FailedToSetDefaultPower", "Failed to set default power plan"));
                }

                this.Update();
            }
            catch (Exception ex)
            {
                this.ShowError(UiText.Text("Msg_ProcessPowerPlanAssociation_ErrorSettingDefaultPowerPlan", "Error setting default power plan: {0}", ex.Message));
            }
        }

        [RelayCommand]
        private async Task SaveConfigurationAsync()
        {
            try
            {
                if (!await this.associationService.SaveMonitoringSettingsAsync(this.PowerPlanChangeDelayMs).ConfigureAwait(true))
                {
                    this.ShowError(UiText.Text("Msg_ProcessPowerPlanAssociation_FailedToSaveConfiguration", "Failed to save configuration"));
                }
            }
            catch (Exception ex)
            {
                this.ShowError(UiText.Text("Msg_ProcessPowerPlanAssociation_ErrorSavingConfiguration", "Error saving configuration: {0}", ex.Message));
            }
        }

        [RelayCommand]
        private async Task StartMonitoringAsync()
        {
            try
            {
                await this.monitorManagerService.SetAutomationMonitoringEnabledAsync(true).ConfigureAwait(true);
                this.SetStatus(this.Localize("AutomationMonitoring_StatusEnabled", "Automation monitoring enabled."), false);
            }
            catch (Exception ex)
            {
                this.ShowError(UiText.Text("Msg_ProcessPowerPlanAssociation_ErrorStartingAutomationMonitoring", "Error starting automation monitoring: {0}", ex.Message));
            }
        }

        [RelayCommand]
        private async Task StopMonitoringAsync()
        {
            try
            {
                if (new Views.MonitoringDisableDialog { Owner = System.Windows.Application.Current?.MainWindow }.ShowDialog() != true)
                {
                    this.OnPropertyChanged(nameof(this.IsServiceRunning)); // the switch goes back on
                    return;
                }

                await this.monitorManagerService.SetAutomationMonitoringEnabledAsync(false).ConfigureAwait(true);
                this.SetStatus(this.Localize("AutomationMonitoring_StatusDisabled", "Automation monitoring disabled."), false);
            }
            catch (Exception ex)
            {
                this.ShowError(UiText.Text("Msg_ProcessPowerPlanAssociation_ErrorStoppingAutomationMonitoring", "Error stopping automation monitoring: {0}", ex.Message));
            }
        }

        private void ForgetDeleted()
        {
            this.deleted = null;
            this.UndoText = string.Empty;
        }

        private void ForgetSaveError()
        {
            if (this.HasError)
            {
                this.ClearError();
                this.ClearStatus();
            }
        }

        // The process rule goes first: it is the one that can be refused, and then nothing is written.
        private async Task<bool> WriteAsync(RuleRowViewModel row, RuleValues before, RuleValues after, Action? restore = null)
        {
            this.ForgetSaveError();
            this.ForgetDeleted();
            var change = RuleSave.Plan(row.Data, before, after, this.AvailableCoreMasks);
            var saved = false;
            this.ownWrites++;
            try
            {
                var problem = this.Problem(row, after, change) ?? await this.WriteRuleAsync(row, change).ConfigureAwait(true)
                    ?? await this.WritePlanAsync(row, change).ConfigureAwait(true);
                if (problem != null)
                {
                    this.ShowError(problem);
                }
                else
                {
                    saved = true;
                    row.Data = new RuleRowData(
                        change.RemoveAssociation ? null : change.Association ?? row.Data.Plan,
                        change.Rule ?? row.Data.Rule)
                    {
                        NewName = after.Name,
                        NewPath = after.Path,
                    };
                    row.Saved = after;
                    row.Draft = after;
                }
            }
            catch (Exception ex)
            {
                this.Logger.LogWarning(ex, "Could not save a rule");
                this.ShowError(UiText.Text("Msg_ProcessPowerPlanAssociation_ErrorUpdatingRule", "Error updating rule: {0}", ex.Message));
            }
            finally
            {
                this.ownWrites--;
            }

            restore?.Invoke();
            await this.ReloadAsync().ConfigureAwait(true);
            if (saved)
            {
                this.SetStatus(UiText.Text("Msg_ProcessPowerPlanAssociation_RuleUpdatedSuccessfully", "Rule updated successfully."), false);
            }

            return saved;
        }

        private string? Problem(RuleRowViewModel row, RuleValues after, RuleChange change)
        {
            if (!row.IsAllGames && string.IsNullOrWhiteSpace(after.Name))
            {
                return UiText.Text("Msg_ProcessPowerPlanAssociation_PleaseSelectAnExecutableAnd", "Choose a program and a power plan.");
            }

            if (after.Cores is { Count: 0 })
            {
                return UiText.Text("Rules_NoCoreChosen", "Choose at least one core, or \"Leave the cores alone\".");
            }

            return row.IsNew && change.Association == null && change.Rule == null
                ? UiText.Text("Rules_NothingChosen", "Choose cores, a priority or a plan before saving.")
                : null;
        }

        private async Task<string?> WriteRuleAsync(RuleRowViewModel row, RuleChange change)
        {
            if (change.Rule is not { } wanted)
            {
                return null;
            }

            if (this.persistentRuleStore == null || this.ruleCreationService == null)
            {
                return UiText.Text("Msg_ProcessPowerPlanAssociation_FailedToUpdateRule", "Failed to update rule");
            }

            if (change.IsNewRule)
            {
                // Added switched off and empty, so that nothing is applied if the edit is refused.
                var blank = new PersistentProcessRule
                {
                    Id = wanted.Id,
                    Name = wanted.Name,
                    ProcessName = wanted.ProcessName,
                    ExecutablePath = wanted.ExecutablePath,
                    AppliesToAllGames = wanted.AppliesToAllGames,
                    Description = wanted.Description,
                    IsEnabled = false,
                };
                await this.persistentRuleStore.EditAsync(rules =>
                {
                    rules.Add(blank);
                    return Task.FromResult(true);
                }).ConfigureAwait(true);
            }

            bool[]? selection = null;
            if (change.Cores is { } cores)
            {
                selection = new bool[Math.Max(this.Map?.LogicalCount ?? 0, cores.Max() + 1)];
                foreach (var core in cores)
                {
                    selection[core] = true;
                }
            }

            var result = await this.ruleCreationService.EditRuleAsync(wanted.Id, _ => wanted, selection).ConfigureAwait(true);
            if (!result.Success)
            {
                if (change.IsNewRule)
                {
                    await this.ruleCreationService.DeleteRuleByIdAsync(wanted.Id).ConfigureAwait(true);
                }

                return result.UserMessage;
            }

            // The edit keeps what names the program and cannot take cores away: those are written here.
            await this.persistentRuleStore.EditAsync(rules =>
            {
                var index = rules.FindIndex(rule => rule.Id == wanted.Id);
                if (index >= 0)
                {
                    rules[index] = rules[index] with
                    {
                        ProcessName = wanted.ProcessName,
                        ExecutablePath = wanted.ExecutablePath,
                        Description = wanted.Description,
                        PreventSystemSleepWhileRunning = wanted.PreventSystemSleepWhileRunning,
                    };
                    if (change.RemoveCores)
                    {
                        rules[index] = rules[index] with { ApplyAffinityOnStart = false, CpuSelection = null, LegacyAffinityMask = null };
                    }
                }

                return Task.FromResult(true);
            }).ConfigureAwait(true);
            return null;
        }

        private async Task<string?> WritePlanAsync(RuleRowViewModel row, RuleChange change)
        {
            if (change.RemoveAssociation)
            {
                return await this.associationService.RemoveAssociationAsync(row.Data.Plan!.Id).ConfigureAwait(true)
                    ? null
                    : UiText.Text("Msg_ProcessPowerPlanAssociation_FailedToRemoveRule", "Failed to remove rule");
            }

            if (change.Association is not { } association)
            {
                return null;
            }

            association.UpdatedAt = DateTime.UtcNow;
            if (change.IsNewAssociation)
            {
                return await this.associationService.AddAssociationAsync(association).ConfigureAwait(true)
                    ? null
                    : UiText.Text("Msg_ProcessPowerPlanAssociation_FailedToAddRuleIt", "Failed to add rule - it may already exist");
            }

            return await this.associationService.UpdateAssociationAsync(association).ConfigureAwait(true)
                ? null
                : UiText.Text("Msg_ProcessPowerPlanAssociation_FailedToUpdateRule", "Failed to update rule");
        }

        private sealed record DeletedRow(string Name, RuleRowData Data, IReadOnlyList<string> Order);
    }
}
