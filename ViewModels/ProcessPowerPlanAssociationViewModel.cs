namespace ThreadPilot.ViewModels
{
    using System;
    using System.Collections.Generic;
    using System.Collections.ObjectModel;
    using System.ComponentModel;
    using System.Globalization;
    using System.IO;
    using System.Linq;
    using System.Text.Json;
    using System.Threading.Tasks;
    using System.Windows.Input;
    using CommunityToolkit.Mvvm.ComponentModel;
    using CommunityToolkit.Mvvm.Input;
    using Microsoft.Extensions.Logging;
    using Microsoft.Win32;
    using ThreadPilot.Models;
    using ThreadPilot.Services;
    using ThreadPilot.ViewModels;
    using ThreadPilot.Helpers;

    public partial class ProcessPowerPlanAssociationViewModel : BaseViewModel
    {
        private readonly IProcessPowerPlanAssociationService associationService;
        private readonly IPowerPlanService powerPlanService;
        private readonly IProcessService processService;
        private readonly IProcessMonitorManagerService monitorManagerService;
        private readonly ICoreMaskService coreMaskService;
        private readonly IPersistentProcessRuleStore? persistentRuleStore;
        private readonly IProcessRuleCreationService? ruleCreationService;
        private readonly IPersistentRuleAutoApplyService? ruleAutoApplyService;
        private bool isInitialized;
        private readonly ILocalizationService? localizationService;

        [ObservableProperty]
        private ObservableCollection<ProcessPowerPlanAssociation> associations = new();

        [ObservableProperty]
        private ObservableCollection<PowerPlanModel> availablePowerPlans = new();

        [ObservableProperty]
        private ObservableCollection<CoreMask> availableCoreMasks = new();

        [ObservableProperty]
        private ObservableCollection<ProcessModel> runningProcesses = new();

        [ObservableProperty]
        private ProcessPowerPlanAssociation? selectedAssociation;

        [ObservableProperty]
        private PowerPlanModel? selectedPowerPlan;

        [ObservableProperty]
        private CoreMask? selectedCoreMask;

        [ObservableProperty]
        private List<PowerModeOption> powerModeOptions = new();

        [ObservableProperty]
        private PowerModeOption? selectedPowerMode;

        public bool IsPowerModeSupported { get; }

        [ObservableProperty]
        private string? selectedProcessPriority = NoneOption;

        [ObservableProperty]
        private ProcessModel? selectedProcess;

        [ObservableProperty]
        private string newExecutableName = string.Empty;

        [ObservableProperty]
        private string newExecutablePath = string.Empty;

        [ObservableProperty]
        private bool matchByPath = false;

        [ObservableProperty]
        private int priority = 0;

        [ObservableProperty]
        private string description = string.Empty;

        // The first entry has no GUID, which the configuration reads as "put back the plan the rule replaced".
        [ObservableProperty]
        private List<PowerPlanModel> defaultPlanOptions = new();

        [ObservableProperty]
        private PowerPlanModel? defaultPowerPlan;

        [ObservableProperty]
        private int powerPlanChangeDelayMs = 250;

        [ObservableProperty]
        [NotifyPropertyChangedFor(nameof(ServiceStatus))]
        private bool isServiceRunning = false;

        private string? serviceError;

        public string ServiceStatus => this.serviceError ?? (this.IsServiceRunning
            ? UiText.Text("Msg_ProcessMonitorManager_Running", "Running")
            : UiText.Text("Msg_ProcessMonitorManager_Stopped", "Stopped"));

        public ProcessPowerPlanAssociationViewModel(
            ILogger<ProcessPowerPlanAssociationViewModel> logger,
            IProcessPowerPlanAssociationService associationService,
            IPowerPlanService powerPlanService,
            IProcessService processService,
            IProcessMonitorManagerService monitorManagerService,
            ICoreMaskService coreMaskService,
            IEnhancedLoggingService? enhancedLoggingService = null,
            ILocalizationService? localizationService = null,
            IPersistentProcessRuleStore? persistentRuleStore = null,
            IProcessRuleCreationService? ruleCreationService = null,
            IPersistentRuleAutoApplyService? ruleAutoApplyService = null,
            IPowerModeService? powerModes = null)
            : base(logger, enhancedLoggingService)
        {
            this.associationService = associationService ?? throw new ArgumentNullException(nameof(associationService));
            this.powerPlanService = powerPlanService ?? throw new ArgumentNullException(nameof(powerPlanService));
            this.processService = processService ?? throw new ArgumentNullException(nameof(processService));
            this.monitorManagerService = monitorManagerService ?? throw new ArgumentNullException(nameof(monitorManagerService));
            this.coreMaskService = coreMaskService ?? throw new ArgumentNullException(nameof(coreMaskService));
            this.localizationService = localizationService;
            this.persistentRuleStore = persistentRuleStore;
            this.ruleCreationService = ruleCreationService;
            this.ruleAutoApplyService = ruleAutoApplyService;
            this.IsPowerModeSupported = powerModes?.IsSupported == true;
            this.LoadPowerModeOptions();
            if (ruleAutoApplyService != null)
            {
                ruleAutoApplyService.LastResultChanged += this.OnRuleResultChanged;
            }

            if (localizationService != null)
            {
                localizationService.LanguageChanged += (_, _) =>
                {
                    this.LoadPowerModeOptions();
                    this.LoadDefaultPlanOptions(this.DefaultPowerPlan?.Guid);
                    this.OnPropertyChanged(nameof(this.ServiceStatus));

                    // The drop-downs drop their choice when their entries change.
                    var priority = this.SelectedProcessPriority;
                    var rule = (this.SavedRulePriority, this.SavedRuleMemoryPriority, this.SavedRuleIoPriority, this.SavedRuleEfficiencyMode, this.SavedRuleCpuAssignmentMode);
                    this.OnPropertyChanged(nameof(this.SavedRulePriorityOptions));
                    this.SelectedProcessPriority = priority;
                    this.OnPropertyChanged(nameof(this.SavedRuleMemoryPriorityOptions));
                    this.OnPropertyChanged(nameof(this.SavedRuleIoPriorityOptions));
                    this.OnPropertyChanged(nameof(this.SavedRuleEfficiencyModeOptions));
                    this.OnPropertyChanged(nameof(this.SavedRuleCpuAssignmentModeOptions));
                    (this.SavedRulePriority, this.SavedRuleMemoryPriority, this.SavedRuleIoPriority, this.SavedRuleEfficiencyMode, this.SavedRuleCpuAssignmentMode) = rule;
                    TaskSafety.FireAndForget(this.RefreshSavedProcessRulesAsync(), _ => { });
                };
            }

            // Subscribe to events
            this.associationService.ConfigurationChanged += this.OnConfigurationChanged;
            if (persistentRuleStore != null)
            {
                persistentRuleStore.Changed += this.OnRulesChanged;
            }

            this.monitorManagerService.ServiceStatusChanged += this.OnServiceStatusChanged;
            this.monitorManagerService.ProcessPowerPlanChanged += this.OnProcessPowerPlanChanged;
        }

        // The per-process rules saved from the Process tab context menu. They are a different thing
        // from the associations above - those switch the global power plan, these re-apply a
        // process's own settings - and until they were listed here there was no way to see, or
        // remove, a rule you had saved.
        public ObservableCollection<SavedProcessRule> SavedProcessRules { get; } = new();

        [ObservableProperty]
        private bool hasSavedProcessRules;

        private int appliedRules;
        private int failedRules;

        public string PageSummary => this.SavedProcessRules.Count == 0
            ? this.Localize("ProcessPowerPlanAssociationView_RulesDescription", "What ThreadPilot applies automatically when a process starts.")
            : string.Format(
                System.Globalization.CultureInfo.CurrentCulture,
                this.Localize("ProcessPowerPlanAssociationView_SummaryFormat", "Rules: {0} · Applied: {1} · Failed: {2}"),
                this.SavedProcessRules.Count,
                this.appliedRules,
                this.failedRules);

        [ObservableProperty]
        private string savedRulesReviewMessage = string.Empty;

        public async Task RefreshSavedProcessRulesAsync(bool keepEdits = true)
        {
            if (this.persistentRuleStore == null)
            {
                return;
            }

            try
            {
                var rules = await this.persistentRuleStore.LoadAsync().ConfigureAwait(true);

                // The rows are rebuilt, so the open rule and what the user changed in it are put back afterwards.
                var selectedId = this.SelectedSavedProcessRule?.Id;
                var pending = keepEdits && this.HasPendingRuleChanges;
                var edit = (this.SavedRuleIsEnabled, this.SavedRulePreventSleep, this.SavedRulePriority, this.SavedRuleMemoryPriority, this.SavedRuleIoPriority, this.SavedRuleEfficiencyMode, this.SavedRuleCpuAssignmentMode, this.SavedRuleCoreMask);
                var color = this.SavedRuleColor;
                var windowsPriority = this.SavedRuleWindowsPriority;
                var load = (this.SavedRuleCpuLoadEnabled, this.SavedRuleCpuLoadPercentText, this.SavedRuleCpuLoadSecondsText, this.SavedRuleCpuLoadPreview);
                var verification = (this.SavedRuleVerifyAffinityAfterStart, this.SavedRuleAffinityDelayText);

                this.SavedProcessRules.Clear();
                foreach (var rule in rules.OrderByDescending(rule => rule.AppliesToAllGames).ThenBy(rule => rule.ProcessName, StringComparer.OrdinalIgnoreCase))
                {
                    this.SavedProcessRules.Add(SavedProcessRule.From(rule, this.Localize));
                }

                this.ShowRuleStatuses();

                this.SelectedSavedProcessRule = this.SavedProcessRules.FirstOrDefault(row => string.Equals(row.Id, selectedId, StringComparison.Ordinal));
                if (pending && this.SelectedSavedProcessRule != null)
                {
                    (this.SavedRuleIsEnabled, this.SavedRulePreventSleep, this.SavedRulePriority, this.SavedRuleMemoryPriority, this.SavedRuleIoPriority, this.SavedRuleEfficiencyMode, this.SavedRuleCpuAssignmentMode, this.SavedRuleCoreMask) = edit;
                    this.SavedRuleColor = color;
                    this.SavedRuleWindowsPriority = windowsPriority;
                    (this.SavedRuleCpuLoadEnabled, this.SavedRuleCpuLoadPercentText, this.SavedRuleCpuLoadSecondsText, this.SavedRuleCpuLoadPreview) = load;
                    (this.SavedRuleVerifyAffinityAfterStart, this.SavedRuleAffinityDelayText) = verification;
                }

                this.HasSavedProcessRules = this.SavedProcessRules.Count > 0;

                var needingReview = this.ruleCreationService == null
                    ? []
                    : await this.ruleCreationService.GetRulesNeedingTopologyReviewAsync().ConfigureAwait(true);
                this.SavedRulesReviewMessage = needingReview.Count == 0
                    ? string.Empty
                    : string.Format(
                        System.Globalization.CultureInfo.CurrentCulture,
                        this.Localize(
                            "Rules_TopologyReviewWarning",
                            "These rules pin cores from a different CPU than the one running now, so what they select may not mean what it did when they were saved: {0}. Set their cores again from a saved mask below."),
                        string.Join(", ", needingReview));
            }
            catch (Exception ex)
            {
                this.Logger.LogWarning(ex, "Could not load saved process rules for the Rules tab");
            }
        }

        // Results arrive on background threads; only the status cells change, so selection and edits stay as they are.
        private void OnRuleResultChanged(object? sender, EventArgs e) => RunOnUiThread(this.ShowRuleStatuses);

        private static void RunOnUiThread(Action action)
        {
            if (System.Windows.Application.Current?.Dispatcher is { } dispatcher)
            {
                _ = dispatcher.InvokeAsync(action);
            }
            else
            {
                action();
            }
        }

        private void ShowRuleStatuses()
        {
            // The app's language, as the table's own bindings use, not the Windows one.
            var culture = this.localizationService?.CurrentLanguage is { Length: > 0 } language
                ? System.Globalization.CultureInfo.GetCultureInfo(language)
                : System.Globalization.CultureInfo.CurrentCulture;

            this.appliedRules = 0;
            this.failedRules = 0;
            foreach (var row in this.SavedProcessRules)
            {
                var last = this.ruleAutoApplyService?.GetLastResult(row.Source);
                row.Status.Show(last, row.IsEnabled, this.Localize, culture);
                if (last != null)
                {
                    this.appliedRules += last.Result.Success ? 1 : 0;
                    this.failedRules += last.Result.Success ? 0 : 1;
                }
            }

            this.OnPropertyChanged(nameof(this.PageSummary));
        }

        // One all-games rule is enough: pressing again opens the one that is there.
        [RelayCommand]
        private async Task AddAllGamesRuleAsync()
        {
            if (this.persistentRuleStore == null)
            {
                return;
            }

            this.ownRuleWrites++;
            try
            {
                var rule = await this.persistentRuleStore.EditAsync(rules =>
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

                await this.RefreshSavedProcessRulesAsync().ConfigureAwait(true);
                this.SelectedSavedProcessRule = this.SavedProcessRules.FirstOrDefault(row => string.Equals(row.Id, rule.Id, StringComparison.Ordinal));
            }
            catch (Exception ex)
            {
                this.Logger.LogWarning(ex, "Could not add the all-games rule");
                this.ShowConfigurationError(ex.Message);
            }
            finally
            {
                this.ownRuleWrites--;
            }
        }

        [RelayCommand]
        private async Task DeleteSavedProcessRuleAsync(SavedProcessRule? rule)
        {
            if (rule == null || this.ruleCreationService == null)
            {
                return;
            }

            this.ownRuleWrites++;
            try
            {
                var result = await this.ruleCreationService.DeleteRuleByIdAsync(rule.Id).ConfigureAwait(true);
                if (result.Success)
                {
                    this.SetStatus(result.UserMessage, false);
                }
                else
                {
                    this.ShowConfigurationError(result.UserMessage);
                }

                await this.RefreshSavedProcessRulesAsync().ConfigureAwait(true);
            }
            finally
            {
                this.ownRuleWrites--;
            }
        }

        // Rules saved by anyone else (the command line) while this tab is open: reload the list, and an editor with
        // unsaved changes keeps them and says so, since saving then overwrites what the other writer saved.
        private int ownRuleWrites;

        private void OnRulesChanged(object? sender, EventArgs e)
        {
            if (this.ownRuleWrites > 0 || !this.isInitialized)
            {
                return;
            }

            RunOnUiThread(() => TaskSafety.FireAndForget(this.ReloadSavedRulesAfterExternalChangeAsync(), _ => { }));
        }

        internal async Task ReloadSavedRulesAfterExternalChangeAsync()
        {
            await this.RefreshSavedProcessRulesAsync().ConfigureAwait(true);
            if (this.HasPendingRuleChanges)
            {
                this.SetStatus(this.Localize("Rules_ChangedExternally", "Rule changed from the command line: saving will overwrite it."), false);
            }
        }

        // Editing a saved rule in place. Everything except the core selection is editable here;
        // that one needs the picker in the Process tab, so it is shown but not editable, and
        // carried through untouched by the update.
        [ObservableProperty]
        [NotifyPropertyChangedFor(nameof(HasPendingRuleChanges))]
        [NotifyPropertyChangedFor(nameof(CanConfigureAffinityVerification))]
        private SavedProcessRule? selectedSavedProcessRule;

        [ObservableProperty]
        [NotifyPropertyChangedFor(nameof(HasPendingRuleChanges))]
        private bool savedRuleIsEnabled = true;

        [ObservableProperty]
        [NotifyPropertyChangedFor(nameof(HasPendingRuleChanges))]
        private bool savedRulePreventSleep;

        [ObservableProperty]
        [NotifyPropertyChangedFor(nameof(HasPendingRuleChanges))]
        private string? savedRuleColor;

        [ObservableProperty]
        [NotifyPropertyChangedFor(nameof(HasPendingRuleChanges))]
        private bool savedRuleWindowsPriority;

        [ObservableProperty]
        [NotifyPropertyChangedFor(nameof(HasPendingRuleChanges))]
        private bool savedRuleCpuLoadEnabled;

        [ObservableProperty]
        [NotifyPropertyChangedFor(nameof(HasPendingRuleChanges))]
        private string savedRuleCpuLoadPercentText = string.Empty;

        [ObservableProperty]
        [NotifyPropertyChangedFor(nameof(HasPendingRuleChanges))]
        private string savedRuleCpuLoadSecondsText = string.Empty;

        [ObservableProperty]
        [NotifyPropertyChangedFor(nameof(HasPendingRuleChanges))]
        private bool savedRuleCpuLoadPreview = true;

        [ObservableProperty]
        [NotifyPropertyChangedFor(nameof(HasPendingRuleChanges))]
        private string savedRulePriority = NoneOption;

        [ObservableProperty]
        [NotifyPropertyChangedFor(nameof(HasPendingRuleChanges))]
        private string savedRuleMemoryPriority = NoneOption;

        [ObservableProperty]
        [NotifyPropertyChangedFor(nameof(HasPendingRuleChanges))]
        private string savedRuleIoPriority = NoneOption;

        [ObservableProperty]
        [NotifyPropertyChangedFor(nameof(HasPendingRuleChanges))]
        private string savedRuleEfficiencyMode = NoneOption;

        [ObservableProperty]
        [NotifyPropertyChangedFor(nameof(HasPendingRuleChanges))]
        [NotifyPropertyChangedFor(nameof(CanConfigureAffinityVerification))]
        private string savedRuleCpuAssignmentMode = nameof(CpuAssignmentMode.AffinityMask);

        [ObservableProperty]
        [NotifyPropertyChangedFor(nameof(HasPendingRuleChanges))]
        private bool savedRuleVerifyAffinityAfterStart = true;

        [ObservableProperty]
        [NotifyPropertyChangedFor(nameof(HasPendingRuleChanges))]
        private string savedRuleAffinityDelayText = string.Empty;

        public bool CanConfigureAffinityVerification =>
            this.SavedRuleCpuAssignmentMode == nameof(CpuAssignmentMode.AffinityMask) &&
            (this.SavedRuleCoreMask is { } mask
                ? mask.SelectedCoreCount > 0 && !mask.BoolMask.Skip(64).Any(selected => selected)
                : this.SelectedSavedProcessRule?.Source is { ApplyAffinityOnStart: true } rule &&
                    PersistentRuleAffinityVerificationService.ProcessMask(rule) != null);

        public const string NoneOption = "None";

        // Realtime is deliberately absent: the service refuses it, so offering it would only
        // produce an error the user cannot resolve.
        // Values stay the enum names the editor already stores; only the labels are localized.
        public IReadOnlyList<RuleOption> SavedRulePriorityOptions => this.Options(
            "ProcessView_Priority",
            [
                NoneOption,
                nameof(System.Diagnostics.ProcessPriorityClass.Idle),
                nameof(System.Diagnostics.ProcessPriorityClass.BelowNormal),
                nameof(System.Diagnostics.ProcessPriorityClass.Normal),
                nameof(System.Diagnostics.ProcessPriorityClass.AboveNormal),
                nameof(System.Diagnostics.ProcessPriorityClass.High),
            ]);

        public IReadOnlyList<RuleOption> SavedRuleMemoryPriorityOptions =>
            this.Options("ProcessView_Priority", [NoneOption, .. Enum.GetNames<ProcessMemoryPriority>()]);

        public IReadOnlyList<RuleOption> SavedRuleIoPriorityOptions =>
            this.Options("ProcessView_Priority", [NoneOption, .. Enum.GetNames<ProcessIoPriority>()]);

        public IReadOnlyList<RuleOption> SavedRuleEfficiencyModeOptions =>
            this.Options("EfficiencyMode_", [NoneOption, .. Enum.GetNames<ProcessEfficiencyMode>()]);

        public IReadOnlyList<RuleOption> SavedRuleCpuAssignmentModeOptions =>
            [.. this.Options("CpuAssignmentMode_", [.. Enum.GetNames<CpuAssignmentMode>()])
                .Select(option => option with { Help = this.Localize($"CpuAssignmentMode_{option.Value}Tooltip", option.Label) })];

        private RuleOption[] Options(string labelPrefix, IReadOnlyList<string> values) =>
            values.Select(value => new RuleOption(
                value,
                value == NoneOption ? this.Localize("Rules_NotSet", "Not set")
                    // Windows calls the Idle class "Low", as Task Manager does.
                    : value == nameof(System.Diagnostics.ProcessPriorityClass.Idle) ? this.Localize("ProcessView_PriorityLow", "Low")
                    : this.Localize(labelPrefix + value, value)))
                .ToArray();

        public sealed record RuleOption(string Value, string Label, string? Help = null)
        {
            // Screen readers name list items with ToString, not with DisplayMemberPath.
            public override string ToString() => this.Label;
        }

        partial void OnSelectedSavedProcessRuleChanged(SavedProcessRule? value)
        {
            if (value == null)
            {
                return;
            }

            this.ForgetErrorOfAnotherRule(ref this.openSavedRuleId, value.Id);
            this.SavedRuleCoreMask = null;
            var rule = value.Source;
            this.SavedRuleIsEnabled = rule.IsEnabled;
            this.SavedRulePreventSleep = rule.PreventSystemSleepWhileRunning;
            this.SavedRuleColor = rule.Color;
            this.SavedRuleWindowsPriority = rule.ApplyPriorityViaWindows;
            var load = rule.CpuLoad ?? DefaultCpuLoad;
            this.SavedRuleCpuLoadEnabled = rule.CpuLoad != null;
            this.SavedRuleCpuLoadPercentText = load.AbovePercent.ToString(CultureInfo.CurrentCulture);
            this.SavedRuleCpuLoadSecondsText = load.Seconds.ToString(CultureInfo.CurrentCulture);
            this.SavedRuleCpuLoadPreview = load.PreviewOnly;
            this.SavedRulePriority = rule.Priority?.ToString() ?? NoneOption;
            this.SavedRuleMemoryPriority = rule.MemoryPriority?.ToString() ?? NoneOption;
            this.SavedRuleIoPriority = rule.IoPriority?.ToString() ?? NoneOption;
            this.SavedRuleEfficiencyMode = rule.EfficiencyMode?.ToString() ?? NoneOption;
            this.SavedRuleCpuAssignmentMode = rule.CpuAssignmentMode.ToString();
            this.SavedRuleVerifyAffinityAfterStart = rule.VerifyAffinityAfterStart;
            this.SavedRuleAffinityDelayText = rule.AffinityVerificationDelaySeconds.ToString(CultureInfo.CurrentCulture);
        }

        // The cores of a rule can now be set without the process running: the Process tab needs a
        // live process to hang its picker on, and a rule for a game you are not currently playing
        // was the one thing you could not change. The vocabulary here is the saved CPU masks, which
        // is what the Masks tab exists to define, rather than a second per-core picker.
        [ObservableProperty]
        [NotifyPropertyChangedFor(nameof(HasPendingRuleChanges))]
        [NotifyPropertyChangedFor(nameof(CanConfigureAffinityVerification))]
        private CoreMask? savedRuleCoreMask;

        public bool HasPendingRuleChanges => this.SelectedSavedProcessRule is { } selected &&
            (this.SavedRuleCoreMask != null || this.SavedRuleIsEnabled != selected.Source.IsEnabled ||
             this.SavedRulePreventSleep != selected.Source.PreventSystemSleepWhileRunning ||
             this.SavedRuleColor != selected.Source.Color ||
             this.SavedRuleWindowsPriority != selected.Source.ApplyPriorityViaWindows ||
             this.EditedCpuLoad() != selected.Source.CpuLoad ||
             this.SavedRulePriority != (selected.Source.Priority?.ToString() ?? NoneOption) ||
             this.SavedRuleMemoryPriority != (selected.Source.MemoryPriority?.ToString() ?? NoneOption) ||
             this.SavedRuleIoPriority != (selected.Source.IoPriority?.ToString() ?? NoneOption) ||
             this.SavedRuleEfficiencyMode != (selected.Source.EfficiencyMode?.ToString() ?? NoneOption) ||
             this.SavedRuleVerifyAffinityAfterStart != selected.Source.VerifyAffinityAfterStart ||
             this.SavedRuleAffinityDelayText != selected.Source.AffinityVerificationDelaySeconds.ToString(CultureInfo.CurrentCulture) ||
             this.SavedRuleCpuAssignmentMode != selected.Source.CpuAssignmentMode.ToString());

        private static readonly CpuLoadCondition DefaultCpuLoad = new() { AbovePercent = 80 };

        // Unreadable numbers become 0, which the save refuses with the accepted ranges.
        private CpuLoadCondition? EditedCpuLoad() => !this.SavedRuleCpuLoadEnabled ? null : new CpuLoadCondition
        {
            AbovePercent = int.TryParse(this.SavedRuleCpuLoadPercentText, NumberStyles.None, CultureInfo.CurrentCulture, out var percent) ? percent : 0,
            Seconds = int.TryParse(this.SavedRuleCpuLoadSecondsText, NumberStyles.None, CultureInfo.CurrentCulture, out var seconds) ? seconds : 0,
            PreviewOnly = this.SavedRuleCpuLoadPreview,
        };

        [RelayCommand]
        private async Task SaveSavedProcessRuleAsync()
        {
            var selected = this.SelectedSavedProcessRule;
            if (selected == null || this.ruleCreationService == null)
            {
                return;
            }

            if (!int.TryParse(this.SavedRuleAffinityDelayText, NumberStyles.None, CultureInfo.CurrentCulture, out var delay) ||
                delay is < PersistentProcessRule.MinAffinityVerificationDelaySeconds or > PersistentProcessRule.MaxAffinityVerificationDelaySeconds)
            {
                if (this.CanConfigureAffinityVerification && this.SavedRuleVerifyAffinityAfterStart)
                {
                    this.ShowConfigurationError(this.Localize("Rules_InvalidAffinityDelay", "Enter a whole number of seconds from 1 to 3600."));
                    return;
                }

                delay = selected.Source.AffinityVerificationDelaySeconds;
            }

            var updated = selected.Source with
            {
                IsEnabled = this.SavedRuleIsEnabled,
                VerifyAffinityAfterStart = this.SavedRuleVerifyAffinityAfterStart,
                AffinityVerificationDelaySeconds = delay,
                PreventSystemSleepWhileRunning = this.SavedRulePreventSleep,
                Color = this.SavedRuleColor,
                ApplyPriorityViaWindows = this.SavedRuleWindowsPriority,
                CpuLoad = this.EditedCpuLoad(),
                Priority = ParseOption<System.Diagnostics.ProcessPriorityClass>(this.SavedRulePriority),
                MemoryPriority = ParseOption<ProcessMemoryPriority>(this.SavedRuleMemoryPriority),
                IoPriority = ParseOption<ProcessIoPriority>(this.SavedRuleIoPriority),
                EfficiencyMode = ParseOption<ProcessEfficiencyMode>(this.SavedRuleEfficiencyMode),
                CpuAssignmentMode = Enum.TryParse<CpuAssignmentMode>(this.SavedRuleCpuAssignmentMode, out var mode)
                    ? mode
                    : selected.Source.CpuAssignmentMode,
            };

            var applyNow = false;
            this.ownRuleWrites++;
            try
            {
                var result = this.SavedRuleCoreMask == null
                    ? await this.ruleCreationService.UpdateRuleAsync(updated).ConfigureAwait(true)
                    : await this.ruleCreationService.UpdateRuleWithCoreSelectionAsync(updated, this.SavedRuleCoreMask.BoolMask).ConfigureAwait(true);
                if (result.Success)
                {
                    this.SetStatus(result.UserMessage, false);
                    applyNow = updated is { AppliesToAllGames: true, IsEnabled: true };
                }
                else
                {
                    this.ShowConfigurationError(result.UserMessage);
                }

                // After a save the editor shows what was stored; a failed one keeps the edits.
                await this.RefreshSavedProcessRulesAsync(keepEdits: !result.Success).ConfigureAwait(true);
            }
            finally
            {
                this.ownRuleWrites--;
            }

            // Games already running get the rule now, not at their next start. It takes a while: what is edited meanwhile stays.
            if (applyNow)
            {
                await this.monitorManagerService.EvaluateCurrentProcessesAsync().ConfigureAwait(true);
            }
        }

        private static T? ParseOption<T>(string? option)
            where T : struct, Enum =>
            string.IsNullOrWhiteSpace(option) || string.Equals(option, NoneOption, StringComparison.Ordinal)
                ? null
                : Enum.TryParse<T>(option, out var parsed) ? parsed : null;

        public sealed record SavedProcessRule(
            string Id,
            string ProcessName,
            string Applies,
            string Mode,
            bool IsEnabled,
            DateTime UpdatedAt,
            string Cores,
            PersistentProcessRule Source)
        {
            public SavedRuleStatus Status { get; } = new();

            // The row name screen readers announce.
            public override string ToString() => this.ProcessName;

            // text(key, fallback) resolves a localized string; the fallbacks keep the list readable without one.
            public static SavedProcessRule From(PersistentProcessRule rule, Func<string, string, string> text)
            {
                string Level(object value) => value.ToString() == nameof(System.Diagnostics.ProcessPriorityClass.Idle)
                    ? text("ProcessView_PriorityLow", "Low")
                    : text("ProcessView_Priority" + value, value.ToString()!);

                var applies = new List<string>();
                if (rule.ApplyAffinityOnStart)
                {
                    applies.Add(text("ProcessView_CoresSection", "CPU cores"));
                }

                if (rule.ApplyPriorityOnStart && rule.Priority.HasValue)
                {
                    applies.Add($"{text("ProcessView_RowCpu", "CPU")} {Level(rule.Priority.Value)}");
                }

                if (rule.CpuLoad is { } load && rule.Priority.HasValue)
                {
                    var condition = string.Format(
                        CultureInfo.CurrentCulture,
                        text("Rules_AppliesCpuLoad", "CPU {0} above {1}% load for {2} s"),
                        Level(rule.Priority.Value),
                        load.AbovePercent,
                        load.Seconds);
                    applies.Add(load.PreviewOnly
                        ? string.Format(CultureInfo.CurrentCulture, text("Rules_AppliesCpuLoadPreview", "{0} (preview)"), condition)
                        : condition);
                }

                if (rule.ApplyMemoryPriorityOnStart && rule.MemoryPriority.HasValue)
                {
                    applies.Add($"{text("ProcessView_RowMemory", "Memory")} {Level(rule.MemoryPriority.Value)}");
                }

                if (rule.ApplyIoPriorityOnStart && rule.IoPriority.HasValue)
                {
                    applies.Add($"{text("ProcessView_RowIo", "I/O")} {Level(rule.IoPriority.Value)}");
                }

                if (rule.ApplyEfficiencyModeOnStart && rule.EfficiencyMode.HasValue)
                {
                    applies.Add($"{text("ProcessView_RowEfficiency", "Efficiency")} {text("EfficiencyMode_" + rule.EfficiencyMode.Value, rule.EfficiencyMode.Value.ToString())}");
                }

                if (rule.PreventSystemSleepWhileRunning)
                {
                    applies.Add(text("Rules_AppliesKeepAwake", "keeps the PC awake"));
                }

                if (rule.ApplyPriorityViaWindows)
                {
                    applies.Add(text("Rules_AppliesViaWindows", "priority also set by Windows"));
                }

                return new SavedProcessRule(
                    rule.Id,
                    rule.AppliesToAllGames ? text("Rules_AllGames", "All games")
                        : string.IsNullOrWhiteSpace(rule.ProcessName) ? text("Rules_Unnamed", "(unnamed)") : rule.ProcessName,
                    applies.Count == 0 ? text("Rules_AppliesNothing", "nothing") : string.Join(", ", applies),
                    rule.ApplyAffinityOnStart ? text("CpuAssignmentMode_" + rule.CpuAssignmentMode, rule.CpuAssignmentMode.ToString()) : "-",
                    rule.IsEnabled,
                    rule.UpdatedAt.ToLocalTime(),
                    DescribeCores(rule),
                    rule);
            }

            // "0-7, 16" reads better than a 64-bit mask or a list of every index.
            private static string DescribeCores(PersistentProcessRule rule)
            {
                if (!rule.ApplyAffinityOnStart)
                {
                    return "-";
                }

                IReadOnlyList<int>? indexes = rule.CpuSelection?.GlobalLogicalProcessorIndexes;
                if (indexes == null || indexes.Count == 0)
                {
                    if (!rule.LegacyAffinityMask.HasValue)
                    {
                        return "-";
                    }

                    var mask = unchecked((ulong)rule.LegacyAffinityMask.Value);
                    indexes = Enumerable.Range(0, 64).Where(bit => (mask & (1UL << bit)) != 0).ToList();
                }

                var ordered = indexes.Distinct().OrderBy(index => index).ToList();
                if (ordered.Count == 0)
                {
                    return "-";
                }

                var parts = new List<string>();
                var start = ordered[0];
                var previous = start;
                foreach (var index in ordered.Skip(1))
                {
                    if (index != previous + 1)
                    {
                        parts.Add(start == previous ? $"{start}" : $"{start}-{previous}");
                        start = index;
                    }

                    previous = index;
                }

                parts.Add(start == previous ? $"{start}" : $"{start}-{previous}");
                return string.Join(", ", parts);
            }
        }

        // Changes in place: a new result must not rebuild the rows.
        public sealed class SavedRuleStatus : ObservableObject
        {
            public string Text { get; private set; } = string.Empty;

            // The tooltip; null shows none.
            public string? Details { get; private set; }

            // What a screen reader says: each thing once.
            public string FullText { get; private set; } = string.Empty;

            internal void Show(PersistentRuleLastResult? last, bool isEnabled, Func<string, string, string> text, System.Globalization.CultureInfo culture)
            {
                this.Details = null;
                string[] spoken = [];
                if (last == null)
                {
                    this.Text = text("Rules_StatusNotApplied", "Not applied yet");
                }
                else
                {
                    var result = last.Result;
                    var when = string.Create(culture, $"{result.ProcessName}, {last.Time:g}");
                    if (result.Success)
                    {
                        this.Text = text("Rules_StatusApplied", "Applied");
                        this.Details = when;
                        spoken = [when];
                    }
                    else
                    {
                        var reason = result.IsAntiCheatLikely ? text("Rules_StatusProtected", "blocked by process protection")
                            : result.IsAccessDenied ? text("Rules_StatusAccessDenied", "access denied")
                            : result.UserMessage;
                        this.Text = string.Format(System.Globalization.CultureInfo.CurrentCulture, text("Rules_StatusFailedFormat", "Failed: {0}"), reason);
                        this.Details = result.UserMessage + Environment.NewLine + when;
                        spoken = reason == result.UserMessage ? [when] : [result.UserMessage, when];
                    }
                }

                if (!isEnabled)
                {
                    if (last != null)
                    {
                        this.Details = this.Text + Environment.NewLine + this.Details;
                        spoken = [this.Text, .. spoken];
                    }

                    this.Text = text("Rules_StatusDisabled", "Disabled");
                }

                this.FullText = spoken.Aggregate(this.Text, (all, next) => $"{Sentence(all)} {next}");
                this.OnPropertyChanged(string.Empty);
            }

            private static string Sentence(string value) =>
                value.Length > 0 && ".!?。！？؟".Contains(value[^1]) ? value : value + ".";
        }

        protected override void OnDispose()
        {
            if (this.ruleAutoApplyService != null)
            {
                this.ruleAutoApplyService.LastResultChanged -= this.OnRuleResultChanged;
            }

            foreach (var association in this.Associations)
            {
                association.PropertyChanged -= this.OnAssociationPropertyChanged;
            }

            this.associationService.ConfigurationChanged -= this.OnConfigurationChanged;
            if (this.persistentRuleStore != null)
            {
                this.persistentRuleStore.Changed -= this.OnRulesChanged;
            }

            this.monitorManagerService.ServiceStatusChanged -= this.OnServiceStatusChanged;
            this.monitorManagerService.ProcessPowerPlanChanged -= this.OnProcessPowerPlanChanged;
            base.OnDispose();
        }

        public override async Task InitializeAsync()
        {
            if (this.isInitialized)
            {
                return;
            }

            this.isInitialized = true;
            this.IsServiceRunning = this.monitorManagerService.IsRunning;
            await this.LoadDataAsync();
            await this.RefreshSavedProcessRulesAsync();
            await this.RefreshRunningProcessesAsync();
        }

        partial void OnAssociationsChanged(
            ObservableCollection<ProcessPowerPlanAssociation>? oldValue,
            ObservableCollection<ProcessPowerPlanAssociation> newValue)
        {
            if (oldValue != null)
            {
                foreach (var association in oldValue)
                {
                    association.PropertyChanged -= this.OnAssociationPropertyChanged;
                }
            }

            foreach (var association in newValue)
            {
                association.PropertyChanged += this.OnAssociationPropertyChanged;
            }
        }

        partial void OnSelectedAssociationChanged(ProcessPowerPlanAssociation? value)
        {
            if (!this.isReplacingAssociations)
            {
                this.ForgetErrorOfAnotherRule(ref this.openAssociationId, value?.Id);

                // No rule open: the editor is empty, ready for a new one.
                this.PopulateEditorFromAssociation(value ?? new ProcessPowerPlanAssociation());
            }
        }

        [RelayCommand]
        public async Task LoadDataAsync()
        {
            try
            {
                // Every saved change reloads the data: only the first load says so, the others would hide the outcome of the change.
                var firstLoad = this.AvailablePowerPlans.Count == 0;
                if (firstLoad)
                {
                    this.SetStatus(UiText.Text("Msg_ProcessPowerPlanAssociation_LoadingData", "Loading data..."));
                }

                // Load power plans; the one chosen in the editor is found again in the new list
                var powerPlans = await this.powerPlanService.GetPowerPlansAsync();
                var planInEditor = this.SelectedPowerPlan?.Guid ?? this.SelectedAssociation?.PowerPlanGuid;
                this.AvailablePowerPlans = powerPlans;
                this.SelectPowerPlan(planInEditor);

                // Load core masks
                await this.coreMaskService.InitializeAsync();
                this.AvailableCoreMasks = this.coreMaskService.AvailableMasks;

                await this.RefreshAssociationsAsync();

                // Load configuration settings
                var config = this.associationService.Configuration;
                this.PowerPlanChangeDelayMs = config.PowerPlanChangeDelayMs;

                // Load default power plan
                var (defaultGuid, _) = await this.associationService.GetDefaultPowerPlanAsync();
                this.LoadDefaultPlanOptions(defaultGuid ?? string.Empty);

                if (firstLoad)
                {
                    this.ClearStatus();
                }
            }
            catch (Exception ex)
            {
                this.ShowConfigurationError(UiText.Text("Msg_ProcessPowerPlanAssociation_ErrorLoadingData", "Error loading data: {0}", ex.Message));
            }
        }

        // Read every time the list opens: a program started after the page was loaded has to be there.
        public async Task RefreshRunningProcessesAsync()
        {
            static string Program(ProcessModel process) =>
                string.IsNullOrEmpty(process.ExecutablePath) ? process.Name : process.ExecutablePath;

            try
            {
                var processes = await this.processService.GetProcessesAsync().ConfigureAwait(true);
                var programs = processes
                    .DistinctBy(Program, StringComparer.OrdinalIgnoreCase)
                    .OrderBy(process => process.Name, StringComparer.OrdinalIgnoreCase)
                    .ToList();
                if (programs.Select(Program).SequenceEqual(this.RunningProcesses.Select(Program), StringComparer.OrdinalIgnoreCase))
                {
                    // New rows would move the open list under the pointer.
                    return;
                }

                var selected = this.SelectedProcess;
                this.RunningProcesses = new ObservableCollection<ProcessModel>(programs);
                this.SelectedProcess = selected == null
                    ? null
                    : programs.Find(process => string.Equals(Program(process), Program(selected), StringComparison.OrdinalIgnoreCase));
            }
            catch (Exception ex)
            {
                this.Logger.LogWarning(ex, "Could not list the running programs for the Rules tab");
            }
        }

        /// <summary>Opens a saved rule, for a link from another page.</summary>
        public void OpenRule(string associationId)
        {
            if (this.Associations.FirstOrDefault(rule => rule.Id == associationId) is { } association)
            {
                this.SelectedAssociation = association;
            }
        }

        [RelayCommand]
        private void NewAssociation()
        {
            this.SelectedAssociation = null;
            this.PopulateEditorFromAssociation(new ProcessPowerPlanAssociation());
            this.openAssociationId = null;
            this.ForgetError();
        }

        [RelayCommand]
        public async Task AddAssociationAsync()
        {
            try
            {
                if (string.IsNullOrWhiteSpace(this.NewExecutableName) || this.SelectedPowerPlan == null)
                {
                    this.ShowConfigurationError(UiText.Text("Msg_ProcessPowerPlanAssociation_PleaseSelectAnExecutableAnd", "Choose a program and a power plan."));
                    return;
                }

                this.SetStatus(UiText.Text("Msg_ProcessPowerPlanAssociation_AddingAssociation", "Adding rule..."));

                // From an open rule this makes a copy, with the priority the editor cannot show.
                var association = new ProcessPowerPlanAssociation { ProcessPriority = this.SelectedAssociation?.ProcessPriority };
                this.ApplyEditorToAssociation(association);

                var success = await this.associationService.AddAssociationAsync(association);
                if (success)
                {
                    this.NewAssociation();
                    await this.LoadDataAsync();
                    this.SetStatus(UiText.Text("Msg_ProcessPowerPlanAssociation_RuleCreatedAndAppliedSuccessfully", "Rule created and applied successfully."), false);
                }
                else
                {
                    this.ShowConfigurationError(UiText.Text("Msg_ProcessPowerPlanAssociation_FailedToAddRuleIt", "Failed to add rule - it may already exist"));
                }
            }
            catch (Exception ex)
            {
                this.ShowConfigurationError(UiText.Text("Msg_ProcessPowerPlanAssociation_ErrorAddingRule", "Error adding rule: {0}", ex.Message));
            }
        }

        [RelayCommand]
        public async Task UpdateAssociationAsync()
        {
            try
            {
                if (this.SelectedAssociation == null)
                {
                    this.ShowConfigurationError(UiText.Text("Msg_ProcessPowerPlanAssociation_PleaseSelectARuleTo", "Select a rule to edit."));
                    return;
                }

                if (string.IsNullOrWhiteSpace(this.NewExecutableName) || this.SelectedPowerPlan == null)
                {
                    this.ShowConfigurationError(UiText.Text("Msg_ProcessPowerPlanAssociation_ExecutableAndPowerPlanAre", "Choose a program and a power plan."));
                    return;
                }

                this.SetStatus(UiText.Text("Msg_ProcessPowerPlanAssociation_UpdatingRule", "Updating rule..."));

                var updated = this.SelectedAssociation.CreateSnapshot();
                this.ApplyEditorToAssociation(updated);

                var success = await this.associationService.UpdateAssociationAsync(updated);
                if (success)
                {
                    await this.LoadDataAsync();
                    this.SetStatus(UiText.Text("Msg_ProcessPowerPlanAssociation_RuleUpdatedAndAppliedSuccessfully", "Rule updated and applied successfully."), false);
                }
                else
                {
                    this.ShowConfigurationError(UiText.Text("Msg_ProcessPowerPlanAssociation_FailedToUpdateRule", "Failed to update rule"));
                }
            }
            catch (Exception ex)
            {
                this.ShowConfigurationError(UiText.Text("Msg_ProcessPowerPlanAssociation_ErrorUpdatingRule", "Error updating rule: {0}", ex.Message));
            }
        }

        private void OnAssociationPropertyChanged(object? sender, PropertyChangedEventArgs e)
        {
            if (e.PropertyName == nameof(ProcessPowerPlanAssociation.IsEnabled) && sender is ProcessPowerPlanAssociation association)
            {
                TaskSafety.FireAndForget(this.SaveAssociationEnabledAsync(association), ex =>
                    this.Logger.LogError(ex, "Failed to update power plan association {AssociationId}", association.Id));
            }
        }

        private async Task SaveAssociationEnabledAsync(ProcessPowerPlanAssociation association)
        {
            this.SetStatus(UiText.Text("Msg_ProcessPowerPlanAssociation_UpdatingRule", "Updating rule..."));

            // The row gets the new date too, so the reload does not take this for a change to load over what is being edited.
            var savedAt = association.UpdatedAt;
            association.UpdatedAt = DateTime.UtcNow;
            if (!await this.associationService.UpdateAssociationAsync(association.CreateSnapshot()))
            {
                association.UpdatedAt = savedAt;
                await this.RefreshAssociationsAsync();
                this.ShowConfigurationError(UiText.Text("Msg_ProcessPowerPlanAssociation_FailedToUpdateRule", "Failed to update rule"));
                return;
            }

            this.SetStatus(UiText.Text("Msg_ProcessPowerPlanAssociation_RuleUpdatedSuccessfully", "Rule updated successfully."), false);
        }

        private async Task RefreshAssociationsAsync()
        {
            // The whole rule and not just its date: a deleted CPU mask or an imported file changes a rule without a new one.
            static string Version(ProcessPowerPlanAssociation rule)
            {
                var copy = rule.CreateSnapshot();
                copy.IsEnabled = true;
                return JsonSerializer.Serialize(copy);
            }

            var savedAssociations = (await this.associationService.GetAssociationsAsync()).ToList();
            if (savedAssociations.Select(rule => (Version(rule), rule.IsEnabled))
                .SequenceEqual(this.Associations.Select(rule => (Version(rule), rule.IsEnabled))))
            {
                // New rows would take the selection and the keyboard focus out of the table for nothing.
                return;
            }

            // The table drops its selection with the old rows: the open rule is found again among the new ones.
            var open = this.SelectedAssociation;
            this.isReplacingAssociations = true;
            this.Associations = new ObservableCollection<ProcessPowerPlanAssociation>(savedAssociations);
            this.SelectedAssociation = this.Associations.FirstOrDefault(rule => string.Equals(rule.Id, open?.Id, StringComparison.Ordinal));
            this.isReplacingAssociations = false;

            // What is being edited stays, unless that rule was saved since. If it is gone, it can be added as a new one.
            if (open != null && this.SelectedAssociation is { } current && Version(current) != Version(open))
            {
                this.OnSelectedAssociationChanged(current);
            }
        }

        private bool isReplacingAssociations;
        private string? openSavedRuleId;
        private string? openAssociationId;

        // An error stays until it is replaced, but not once another rule is open. Reloading the rows selects the same one again.
        private void ForgetErrorOfAnotherRule(ref string? openId, string? id)
        {
            if (id != null && id != openId)
            {
                openId = id;
                this.ForgetError();
            }
        }

        private void ForgetError()
        {
            if (this.HasError)
            {
                this.SetStatus(string.Empty, false);
            }
        }

        private void ShowConfigurationError(string message)
        {
            this.SetCriticalStatus(message);
            this.SetError(message);
        }

        [RelayCommand]
        public async Task RemoveAssociationAsync()
        {
            try
            {
                if (this.SelectedAssociation == null)
                {
                    this.ShowConfigurationError(UiText.Text("Msg_ProcessPowerPlanAssociation_PleaseSelectARuleTo2", "Please select a rule to remove"));
                    return;
                }

                this.SetStatus(UiText.Text("Msg_ProcessPowerPlanAssociation_RemovingRule", "Removing rule..."));

                var success = await this.associationService.RemoveAssociationAsync(this.SelectedAssociation.Id);
                if (success)
                {
                    this.NewAssociation();
                    await this.LoadDataAsync();
                    this.SetStatus(UiText.Text("Msg_ProcessPowerPlanAssociation_RuleRemovedSuccessfully", "Rule removed successfully"), false);
                }
                else
                {
                    this.ShowConfigurationError(UiText.Text("Msg_ProcessPowerPlanAssociation_FailedToRemoveRule", "Failed to remove rule"));
                }
            }
            catch (Exception ex)
            {
                this.ShowConfigurationError(UiText.Text("Msg_ProcessPowerPlanAssociation_ErrorRemovingRule", "Error removing rule: {0}", ex.Message));
            }
        }

        [RelayCommand]
        public async Task SetDefaultPowerPlanAsync()
        {
            try
            {
                if (this.DefaultPowerPlan == null)
                {
                    this.ShowConfigurationError(UiText.Text("Msg_ProcessPowerPlanAssociation_PleaseSelectADefaultPower", "Please select a default power plan"));
                    return;
                }

                this.SetStatus(UiText.Text("Msg_ProcessPowerPlanAssociation_SettingDefaultPowerPlan", "Setting default power plan..."));

                var success = await this.associationService.SetDefaultPowerPlanAsync(
                    this.DefaultPowerPlan.Guid,
                    this.DefaultPowerPlan.Guid.Length == 0 ? string.Empty : this.DefaultPowerPlan.Name);
                if (success)
                {
                    this.SetStatus(UiText.Text("Msg_ProcessPowerPlanAssociation_DefaultPowerPlanSetSuccessfully", "Default power plan set successfully"), false);
                }
                else
                {
                    this.ShowConfigurationError(UiText.Text("Msg_ProcessPowerPlanAssociation_FailedToSetDefaultPower", "Failed to set default power plan"));
                }
            }
            catch (Exception ex)
            {
                this.ShowConfigurationError(UiText.Text("Msg_ProcessPowerPlanAssociation_ErrorSettingDefaultPowerPlan", "Error setting default power plan: {0}", ex.Message));
            }
        }

        [RelayCommand]
        public async Task StartMonitoringAsync()
        {
            try
            {
                this.SetStatus(this.Localize("AutomationMonitoring_StatusStarting", "Starting automation monitoring..."));
                await this.monitorManagerService.SetAutomationMonitoringEnabledAsync(true);
                this.SetStatus(this.Localize("AutomationMonitoring_StatusEnabled", "Automation monitoring enabled."), false);
            }
            catch (Exception ex)
            {
                this.ShowConfigurationError(UiText.Text("Msg_ProcessPowerPlanAssociation_ErrorStartingAutomationMonitoring", "Error starting automation monitoring: {0}", ex.Message));
            }
        }

        [RelayCommand]
        public async Task StopMonitoringAsync()
        {
            try
            {
                if (new Views.MonitoringDisableDialog { Owner = System.Windows.Application.Current?.MainWindow }.ShowDialog() != true)
                {
                    return;
                }

                this.SetStatus(this.Localize("AutomationMonitoring_StatusStopping", "Stopping automation monitoring..."));
                await this.monitorManagerService.SetAutomationMonitoringEnabledAsync(false);
                this.SetStatus(this.Localize("AutomationMonitoring_StatusDisabled", "Automation monitoring disabled."), false);
            }
            catch (Exception ex)
            {
                this.ShowConfigurationError(UiText.Text("Msg_ProcessPowerPlanAssociation_ErrorStoppingAutomationMonitoring", "Error stopping automation monitoring: {0}", ex.Message));
            }
        }

        [RelayCommand]
        public async Task SaveConfigurationAsync()
        {
            try
            {
                this.SetStatus(UiText.Text("Msg_ProcessPowerPlanAssociation_SavingConfiguration", "Saving configuration..."));

                var success = await this.associationService.SaveMonitoringSettingsAsync(this.PowerPlanChangeDelayMs);
                if (success)
                {
                    this.SetStatus(UiText.Text("Msg_ProcessPowerPlanAssociation_ConfigurationSavedAndActive", "Configuration saved and active."), false);
                }
                else
                {
                    this.ShowConfigurationError(UiText.Text("Msg_ProcessPowerPlanAssociation_FailedToSaveConfiguration", "Failed to save configuration"));
                }
            }
            catch (Exception ex)
            {
                this.ShowConfigurationError(UiText.Text("Msg_ProcessPowerPlanAssociation_ErrorSavingConfiguration", "Error saving configuration: {0}", ex.Message));
            }
        }

        [RelayCommand]
        public void UseSelectedProcessForAssociation()
        {
            if (this.SelectedProcess != null)
            {
                this.NewExecutableName = this.SelectedProcess.Name;
                this.NewExecutablePath = this.SelectedProcess.ExecutablePath;
            }
        }

        [RelayCommand]
        public void BrowseExecutable()
        {
            try
            {
                var openFileDialog = new Microsoft.Win32.OpenFileDialog
                {
                    Title = UiText.Text("Msg_ProcessPowerPlanAssociation_SelectExecutableFile", "Select Executable File"),
                    Filter = "Executable Files (*.exe)|*.exe|All Files (*.*)|*.*",
                    FilterIndex = 1,
                    CheckFileExists = true,
                    CheckPathExists = true,
                    Multiselect = false,
                };

                if (openFileDialog.ShowDialog() == true)
                {
                    var selectedFilePath = openFileDialog.FileName;

                    // Validate that it's an executable file
                    if (!this.IsValidExecutable(selectedFilePath))
                    {
                        this.ShowConfigurationError(UiText.Text("Msg_ProcessPowerPlanAssociation_SelectedFileIsNotA", "Selected file is not a valid executable"));
                        return;
                    }

                    // Extract executable name from the full path
                    var executableName = Path.GetFileName(selectedFilePath);

                    // Auto-populate the fields
                    this.NewExecutableName = executableName;
                    this.NewExecutablePath = selectedFilePath;

                    this.SetStatus(UiText.Text("Msg_ProcessPowerPlanAssociation_SelectedExecutable", "Program chosen: {0}", executableName), false);
                }
            }
            catch (Exception ex)
            {
                this.ShowConfigurationError(UiText.Text("Msg_ProcessPowerPlanAssociation_ErrorSelectingExecutable", "Error selecting executable: {0}", ex.Message));
            }
        }

        [RelayCommand]
        public void ClearSelectedExecutable()
        {
            this.NewExecutableName = string.Empty;
            this.NewExecutablePath = string.Empty;
            this.SetStatus(UiText.Text("Msg_ProcessPowerPlanAssociation_ExecutableSelectionCleared", "Program choice cleared"), false);
        }

        private void OnConfigurationChanged(object? sender, ConfigurationChangedEventArgs e)
        {
            if (this.isInitialized && !e.ChangeType.EndsWith("Error", StringComparison.Ordinal))
            {
                _ = System.Windows.Application.Current.Dispatcher.InvokeAsync(async () => await this.LoadDataAsync());
            }
        }

        private void OnServiceStatusChanged(object? sender, ServiceStatusEventArgs e)
        {
            RunOnUiThread(() =>
            {
                // The other texts are diagnostics in English, already kept in the Activity page.
                this.serviceError = e.Error == null ? null : e.Status;
                if (e.IsRunning && !this.IsServiceRunning)
                {
                    this.ForgetError(); // a failed start, solved since
                }

                this.IsServiceRunning = e.IsRunning;
                this.OnPropertyChanged(nameof(this.ServiceStatus));
            });
        }

        private bool IsValidExecutable(string filePath)
        {
            try
            {
                if (string.IsNullOrWhiteSpace(filePath) || !File.Exists(filePath))
                {
                    return false;
                }

                var extension = Path.GetExtension(filePath);
                return string.Equals(extension, ".exe", StringComparison.OrdinalIgnoreCase);
            }
            catch
            {
                return false;
            }
        }

        private void LoadPowerModeOptions()
        {
            if (!this.IsPowerModeSupported)
            {
                return;
            }

            var selected = this.SelectedPowerMode?.Guid;
            var options = PowerModeService.Options();
            options.Insert(0, new PowerModeOption(null, UiText.Text("PowerMode_Unchanged", "Leave as it is")));
            this.PowerModeOptions = options;
            this.SelectPowerMode(selected);
        }

        private void SelectPowerMode(string? mode) =>
            this.SelectedPowerMode = this.PowerModeOptions.Find(option => string.Equals(option.Guid, mode, StringComparison.OrdinalIgnoreCase));

        private void LoadDefaultPlanOptions(string? selected)
        {
            this.DefaultPlanOptions =
            [
                new PowerPlanModel { Name = UiText.Text("ProcessPowerPlanAssociationView_DefaultPreviousPlan", "Plan active before the rule") },
                .. this.AvailablePowerPlans,
            ];
            this.DefaultPowerPlan = this.DefaultPlanOptions.Find(plan => string.Equals(plan.Guid, selected, StringComparison.OrdinalIgnoreCase));
        }

        private void SelectPowerPlan(string? guid) =>
            this.SelectedPowerPlan = this.AvailablePowerPlans.FirstOrDefault(plan => string.Equals(plan.Guid, guid, StringComparison.OrdinalIgnoreCase));

        private void PopulateEditorFromAssociation(ProcessPowerPlanAssociation association)
        {
            this.NewExecutableName = association.ExecutableName ?? string.Empty;
            this.NewExecutablePath = association.ExecutablePath ?? string.Empty;
            this.MatchByPath = association.MatchByPath;
            this.Priority = association.Priority;
            this.Description = association.Description ?? string.Empty;
            this.SelectedProcess = null;
            this.SelectedProcessPriority = association.ProcessPriority ?? NoneOption;
            this.SelectPowerPlan(association.PowerPlanGuid);

            this.SelectedCoreMask = this.AvailableCoreMasks.FirstOrDefault(m =>
                string.Equals(m.Id, association.CoreMaskId, StringComparison.Ordinal));

            this.SelectPowerMode(association.PowerModeGuid);
        }

        private void ApplyEditorToAssociation(ProcessPowerPlanAssociation association)
        {
            association.ExecutableName = this.NewExecutableName.Trim();
            association.ExecutablePath = this.NewExecutablePath.Trim();
            association.MatchByPath = this.MatchByPath;
            association.Priority = this.Priority;
            association.Description = this.Description.Trim();

            // Null: the editor does not offer the priority the rule has (RealTime), and no other was chosen.
            if (this.SelectedProcessPriority != null)
            {
                association.ProcessPriority = this.SelectedProcessPriority == NoneOption ? null : this.SelectedProcessPriority;
            }

            association.PowerPlanGuid = this.SelectedPowerPlan?.Guid ?? string.Empty;
            association.PowerPlanName = this.SelectedPowerPlan?.Name ?? string.Empty;
            association.CoreMaskId = this.SelectedCoreMask?.Id;
            association.CoreMaskName = this.SelectedCoreMask?.Name;
            if (this.IsPowerModeSupported)
            {
                // A rule file brought to a PC without power modes keeps the mode it had.
                association.PowerModeGuid = this.SelectedPowerMode?.Guid;
            }

            association.UpdatedAt = DateTime.UtcNow;
        }

        private void OnProcessPowerPlanChanged(object? sender, ProcessPowerPlanChangeEventArgs e)
        {
            // Marshal UI updates to the UI thread to prevent cross-thread access exceptions
            System.Windows.Application.Current.Dispatcher.InvokeAsync(() =>
            {
                // Update status when power plan changes occur
                this.SetStatus(UiText.Text("Msg_ProcessPowerPlanAssociation_PowerPlanChangedFor", "Power plan changed: {0} for {1}", e.NewPowerPlan?.Name, e.Process.Name), false);
            });
        }

        // GetString echoes the key when it is missing, so treat that as "no translation".
        private string Localize(string key, string fallback) =>
            this.localizationService?.GetString(key) is { Length: > 0 } text && text != key ? text : fallback;
    }
}

