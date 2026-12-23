/*
 * ThreadPilot - save a CPU rule for the selected process from a topology preset or a saved mask (#224).
 */
namespace ThreadPilot.ViewModels
{
    using System;
    using System.Collections.Generic;
    using System.Collections.ObjectModel;
    using System.Globalization;
    using System.Linq;
    using System.Threading.Tasks;
    using CommunityToolkit.Mvvm.ComponentModel;
    using CommunityToolkit.Mvvm.Input;
    using ThreadPilot.Models;
    using ThreadPilot.Services;

    public sealed record RuleSource(string Label, bool IsAvailable, CoreMask Mask)
        {
            // What a screen reader says for the entry: a record would read out all its fields.
            public override string ToString() => this.Label;
        }

    public partial class ProcessViewModel
    {
        [ObservableProperty]
        private bool isRuleFlowOpen;

        [ObservableProperty]
        [NotifyCanExecuteChangedFor(nameof(SaveRuleFromSourceCommand))]
        [NotifyCanExecuteChangedFor(nameof(SaveAndApplyRuleFromSourceCommand))]
        private RuleSource? selectedRuleSource;

        [ObservableProperty]
        private string rulePreviewText = string.Empty;

        [ObservableProperty]
        private string ruleFlowResultText = string.Empty;

        public ObservableCollection<RuleSource> RuleSources { get; } = new();

        partial void OnIsRuleFlowOpenChanged(bool value)
        {
            this.SelectedRuleSource = null;
            this.RuleSources.Clear();
            this.RuleFlowResultText = string.Empty;
            if (value)
            {
                this.FillRuleSources();
            }
        }

        partial void OnSelectedRuleSourceChanged(RuleSource? value) => this.UpdateRulePreview();

        private void FillRuleSources()
        {
            // shortcut: presets are 64-bit masks, so above 64 logical CPUs only saved masks are offered.
            var total = this.CpuTopology?.TotalLogicalCores ?? 0;
            foreach (var preset in this.cpuTopologyService.GetAffinityPresets())
            {
                var mask = new CoreMask { Name = preset.Name };
                for (var index = 0; index < Math.Min(total, 64); index++)
                {
                    mask.BoolMask.Add((preset.AffinityMask & (1L << index)) != 0);
                }

                var reason = total > 64
                    ? this.UiText("ProcessView_RulePresetOver64", "not available above 64 logical CPUs, use a saved mask")
                    : preset.IsAvailable ? null : preset.UnavailableReason;
                this.RuleSources.Add(new RuleSource(
                    reason == null ? preset.Name : $"{preset.Name} ({reason})",
                    preset.IsAvailable && total <= 64,
                    mask));
            }

            foreach (var mask in this.coreMaskService.AvailableMasks)
            {
                this.RuleSources.Add(new RuleSource(mask.Name, HasCpuSelection(mask) || mask.BoolMask.Any(selected => selected), mask));
            }
        }

        private static bool HasCpuSelection(CoreMask mask) =>
            mask.CpuSelection is { } selection && (selection.LogicalProcessors.Count > 0 || selection.CpuSetIds.Count > 0);

        private CpuAssignmentMode RuleFlowMode(PersistentProcessRule? existing) =>
            existing?.CpuAssignmentMode ?? this.settingsService?.Settings.DefaultCpuAssignmentMode ?? CpuAssignmentMode.Automatic;

        private PersistentProcessRule? FindRuleFor(ProcessModel process)
        {
            var index = ProcessRuleCreationService.FindExistingRuleIndex(this.summaryRules, process);
            return index < 0 ? null : this.summaryRules[index];
        }

        private void UpdateRulePreview()
        {
            if (this.SelectedProcess is not { } process || this.SelectedRuleSource is not { } source)
            {
                this.RulePreviewText = string.Empty;
                return;
            }

            var cpus = HasCpuSelection(source.Mask)
                ? source.Mask.CpuSelection!.LogicalProcessors.Select(processor => processor.GlobalIndex).ToList()
                : source.Mask.BoolMask.Select((selected, index) => (selected, index)).Where(cpu => cpu.selected).Select(cpu => cpu.index).ToList();
            var existing = this.FindRuleFor(process);
            var mode = this.RuleFlowMode(existing);
            var lines = new List<string>
            {
                this.Format("ProcessView_RulePreviewProgram", "Program: {0}", string.IsNullOrWhiteSpace(process.ExecutablePath) ? process.Name : process.ExecutablePath),
                this.Format("ProcessView_RulePreviewCpus", "Logical CPUs ({0}): {1}", cpus.Count, string.Join(", ", cpus)),
                this.Format("ProcessView_RulePreviewMode", "Assignment mode: {0}", this.UiText($"CpuAssignmentMode_{mode}", mode.ToString())),
                existing == null
                    ? this.UiText("ProcessView_RulePreviewNew", "No rule exists yet: a new one is created.")
                    : this.Format("ProcessView_RulePreviewUpdate", "Updates the rule \"{0}\": only its CPU assignment changes.", existing.Name),
            };
            if (existing is { IsEnabled: false })
            {
                lines.Add(this.UiText("ProcessView_RulePreviewEnables", "The rule is disabled now and will be turned on."));
            }

            this.RulePreviewText = string.Join(Environment.NewLine, lines);
        }

        private string Format(string key, string fallback, params object[] args) =>
            string.Format(CultureInfo.CurrentCulture, this.UiText(key, fallback), args);

        private bool CanSaveRuleFromSource() => this.SelectedRuleSource is { IsAvailable: true };

        [RelayCommand(CanExecute = nameof(CanSaveRuleFromSource))]
        private Task SaveRuleFromSource() => this.SaveFromSourceAsync(applyNow: false);

        [RelayCommand(CanExecute = nameof(CanSaveRuleFromSource))]
        private Task SaveAndApplyRuleFromSource() => this.SaveFromSourceAsync(applyNow: true);

        [RelayCommand]
        private void CancelRuleFlow() => this.IsRuleFlowOpen = false;

        private async Task SaveFromSourceAsync(bool applyNow)
        {
            if (this.SelectedProcess is not { } process || this.SelectedRuleSource is not { IsAvailable: true } source)
            {
                return;
            }

            if (this.processRuleCreationService == null)
            {
                this.RuleFlowResultText = this.UiText("Msg_Process_PersistentRulesAreUnavailable", "Persistent rules are unavailable.");
                return;
            }

            var mode = this.RuleFlowMode(this.FindRuleFor(process));
            var hasSelection = HasCpuSelection(source.Mask);
            var cores = source.Mask.BoolMask.ToList();
            string text;
            try
            {
                var saved = await this.processRuleCreationService.SaveRuleAsync(
                    process,
                    new ProcessRuleCreationPayload { CpuSelection = hasSelection ? source.Mask.CpuSelection : null, CpuAssignmentMode = mode },
                    hasSelection ? null : cores);
                this.ApplyRuleCreationResultStatus(saved);
                text = saved.UserMessage;

                if (saved.Success && applyNow)
                {
                    var result = hasSelection
                        ? await this.processAffinityApplyCoordinator.ApplyCoreMaskAsync(process, source.Mask, mode)
                        : await this.processAffinityApplyCoordinator.ApplyCoreSelectionAsync(process, cores, "Process tab rule from preset or mask", mode);
                    var outcome = result.Success
                        ? this.UiText("ProcessView_RuleAppliedNow", "Applied to the running process.")
                        : this.Format("ProcessView_RuleNotAppliedNow", "Not applied to the running process: {0}", result.Message);
                    text = $"{text}{Environment.NewLine}{outcome}";
                    if (!result.Success)
                    {
                        this.SetContextError(text);
                    }

                    await this.LogUserActionAsync(
                        result.Success ? "ProcessCpuAssignmentApplied" : "ProcessCpuAssignmentFailed",
                        result.Message,
                        $"Process: {process.Name}, PID: {process.ProcessId}");
                    if (ReferenceEquals(this.SelectedProcess, process))
                    {
                        await this.ReloadAffinityFromProcessAsync(process);
                    }
                }
            }
            catch (Exception ex)
            {
                text = MapProcessOperationException(ex);
                this.SetContextError(text);
            }

            if (ReferenceEquals(this.SelectedProcess, process))
            {
                await this.UpdateSelectedProcessSummaryAsync(process);
                this.RuleFlowResultText = text;
            }
        }
    }
}
