/*
 * ThreadPilot - rules page: the rows and what they say. Writing them is in the .Save part.
 */
namespace ThreadPilot.ViewModels
{
    using System;
    using System.Collections.Generic;
    using System.Collections.ObjectModel;
    using System.Diagnostics;
    using System.Globalization;
    using System.Linq;
    using System.Threading.Tasks;
    using CommunityToolkit.Mvvm.ComponentModel;
    using CommunityToolkit.Mvvm.Input;
    using Microsoft.Extensions.Logging;
    using ThreadPilot.Helpers;
    using ThreadPilot.Models;
    using ThreadPilot.Services;

    public partial class ProcessPowerPlanAssociationViewModel : BaseViewModel
    {
        private readonly IProcessPowerPlanAssociationService associationService;
        private readonly IPowerPlanService powerPlanService;
        private readonly IProcessMonitorManagerService monitorManagerService;
        private readonly ICoreMaskService coreMaskService;
        private readonly IRunningPrograms runningPrograms;
        private readonly IPowerPlanTimeline timeline;
        private readonly ICpuTopologyProvider topologyProvider;
        private readonly IPersistentProcessRuleMatcher matcher;
        private readonly IApplicationSettingsService? settingsService;
        private readonly ILocalizationService? localizationService;
        private readonly IPersistentProcessRuleStore? persistentRuleStore;
        private readonly IProcessRuleCreationService? ruleCreationService;
        private readonly IPersistentRuleAutoApplyService? ruleAutoApplyService;
        private readonly HashSet<string> activeMaskRules = new(StringComparer.Ordinal);
        private readonly CpuSelectionMigrationService coreReview = new();
        private CpuTopologySnapshot? topology;
        private bool isInitialized;
        private bool isShowingStored; // while true the footer is being filled, not changed by the user
        private int ownWrites;
        private Task reloading = Task.CompletedTask;
        private string? ruleToOpen;
        private string? serviceError;

        public ProcessPowerPlanAssociationViewModel(
            ILogger<ProcessPowerPlanAssociationViewModel> logger,
            IProcessPowerPlanAssociationService associationService,
            IPowerPlanService powerPlanService,
            IProcessMonitorManagerService monitorManagerService,
            ICoreMaskService coreMaskService,
            IRunningPrograms runningPrograms,
            IPowerPlanTimeline timeline,
            ICpuTopologyProvider topologyProvider,
            IPersistentProcessRuleMatcher? matcher = null,
            IApplicationSettingsService? settingsService = null,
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
            this.monitorManagerService = monitorManagerService ?? throw new ArgumentNullException(nameof(monitorManagerService));
            this.coreMaskService = coreMaskService ?? throw new ArgumentNullException(nameof(coreMaskService));
            this.runningPrograms = runningPrograms ?? throw new ArgumentNullException(nameof(runningPrograms));
            this.timeline = timeline ?? throw new ArgumentNullException(nameof(timeline));
            this.topologyProvider = topologyProvider ?? throw new ArgumentNullException(nameof(topologyProvider));
            this.matcher = matcher ?? new PersistentProcessRuleMatcher(settingsService);
            this.settingsService = settingsService;
            this.localizationService = localizationService;
            this.persistentRuleStore = persistentRuleStore;
            this.ruleCreationService = ruleCreationService;
            this.ruleAutoApplyService = ruleAutoApplyService;
            this.IsPowerModeSupported = powerModes?.IsSupported == true;
            this.LoadPowerModeOptions();

            this.associationService.ConfigurationChanged += this.OnConfigurationChanged;
            this.monitorManagerService.ServiceStatusChanged += this.OnServiceStatusChanged;
            this.monitorManagerService.ProcessPowerPlanChanged += this.OnProcessPowerPlanChanged;
            this.runningPrograms.Changed += this.OnStateChanged;
            this.timeline.Changed += this.OnStateChanged;
            if (persistentRuleStore != null)
            {
                persistentRuleStore.Changed += this.OnRulesChanged;
            }

            if (ruleAutoApplyService != null)
            {
                ruleAutoApplyService.LastResultChanged += this.OnStateChanged;
            }

            if (localizationService != null)
            {
                localizationService.LanguageChanged += this.OnLanguageChanged;
            }
        }

        /// <summary>Raised when a row has to be brought into view.</summary>
        public event EventHandler<RuleRowViewModel>? RowRequested;

        /// <summary>Gets the rules that change the plan of the whole PC, the one that wins first.</summary>
        public ObservableCollection<RuleRowViewModel> PlanRows { get; } = new();

        /// <summary>Gets the rules that only concern their own program.</summary>
        public ObservableCollection<RuleRowViewModel> OtherRows { get; } = new();

        public IEnumerable<RuleRowViewModel> Rows => this.PlanRows.Concat(this.OtherRows);

        public bool HasDrafts => this.Rows.Any(row => row.IsDirty);

        [ObservableProperty]
        private RuleRowViewModel? openedRow;

        [ObservableProperty]
        private ObservableCollection<PowerPlanModel> availablePowerPlans = new();

        [ObservableProperty]
        private ObservableCollection<CoreMask> availableCoreMasks = new();

        [ObservableProperty]
        private CoreMap? map;

        [ObservableProperty]
        private IReadOnlyList<int> coreCounts = [];

        [ObservableProperty]
        private string summary = string.Empty;

        [ObservableProperty]
        private bool hasRows;

        [ObservableProperty]
        private bool noneOpen;

        [ObservableProperty]
        private string returnPlanCaption = string.Empty;

        [ObservableProperty]
        private bool isReturnPlanInUse;

        [ObservableProperty]
        private string savedRulesReviewMessage = string.Empty;

        [ObservableProperty]
        private bool isServiceRunning;

        // The first entry has no GUID, which the configuration reads as "put back the plan the rule replaced".
        [ObservableProperty]
        private List<PowerPlanModel> defaultPlanOptions = new();

        [ObservableProperty]
        private PowerPlanModel? defaultPlan;

        [ObservableProperty]
        private int powerPlanChangeDelayMs = 250;

        [ObservableProperty]
        private List<RuleOption> planOptions = new();

        [ObservableProperty]
        private List<RuleOption> powerModeOptions = new();

        /// <summary>Gets why monitoring is not working; empty when it is.</summary>
        public string ServiceError => this.serviceError ?? string.Empty;

        public bool IsPowerModeSupported { get; }

        public string ServiceStatus => this.serviceError ?? (this.IsServiceRunning
            ? UiText.Text("Msg_ProcessMonitorManager_Running", "Running")
            : UiText.Text("Msg_ProcessMonitorManager_Stopped", "Stopped"));

        // Realtime is deliberately absent: the service refuses it, so offering it would only produce an error.
        public IReadOnlyList<RuleOption> PriorityOptions => this.Options(
            "Rules_Level_",
            [
                RuleRowViewModel.NoneChoice,
                nameof(ProcessPriorityClass.Idle),
                nameof(ProcessPriorityClass.BelowNormal),
                nameof(ProcessPriorityClass.Normal),
                nameof(ProcessPriorityClass.AboveNormal),
                nameof(ProcessPriorityClass.High),
            ]);

        public IReadOnlyList<RuleOption> MemoryPriorityOptions =>
            this.Options("Rules_Level_", [RuleRowViewModel.NoneChoice, .. Enum.GetNames<ProcessMemoryPriority>()]);

        public IReadOnlyList<RuleOption> IoPriorityOptions =>
            this.Options("Rules_Level_", [RuleRowViewModel.NoneChoice, .. Enum.GetNames<ProcessIoPriority>()]);

        public IReadOnlyList<RuleOption> EfficiencyOptions =>
            this.Options("EfficiencyMode_", [RuleRowViewModel.NoneChoice, .. Enum.GetNames<ProcessEfficiencyMode>()]);

        public IReadOnlyList<RuleOption> AssignmentOptions =>
            [.. this.Options("CpuAssignmentMode_", Enum.GetNames<CpuAssignmentMode>())
                .Select(option => option with { Help = this.Localize($"CpuAssignmentMode_{option.Value}Tooltip", option.Label) })];

        public override async Task InitializeAsync()
        {
            if (this.isInitialized)
            {
                return;
            }

            this.isInitialized = true;
            this.IsServiceRunning = this.monitorManagerService.IsRunning;
            try
            {
                this.SetStatus(UiText.Text("Msg_ProcessPowerPlanAssociation_LoadingData", "Loading data..."));
                this.topology = await this.topologyProvider.GetTopologySnapshotAsync().ConfigureAwait(true);
                this.Map = CoreMap.From(this.topology);
                await this.coreMaskService.InitializeAsync().ConfigureAwait(true);
                this.ClearStatus();
            }
            catch (Exception ex)
            {
                this.ShowError(UiText.Text("Msg_ProcessPowerPlanAssociation_ErrorLoadingData", "Error loading data: {0}", ex.Message));
            }

            await this.RefreshSavedProcessRulesAsync().ConfigureAwait(true);
        }

        /// <summary>Reads the rules and the open programs again: each time the page is shown.</summary>
        public async Task RefreshSavedProcessRulesAsync()
        {
            if (!this.isInitialized)
            {
                return;
            }

            await this.ReloadAsync().ConfigureAwait(true);
            try
            {
                await this.runningPrograms.RefreshAsync().ConfigureAwait(true);
            }
            catch (Exception ex)
            {
                this.Logger.LogWarning(ex, "Could not list the running programs for the Rules page");
            }

            RunOnUiThread(this.Update);
        }

        /// <summary>Reads the rules again. Calls made while one is going on run after it, in turn.</summary>
        public Task ReloadAsync() => this.reloading = this.ReloadAfterAsync(this.reloading);

        /// <summary>Opens the rule with this id, for a link from another page.</summary>
        public void OpenRule(string associationId)
        {
            this.ruleToOpen = associationId;
            this.OpenRequestedRule();
        }

        [RelayCommand]
        private void ToggleOpen(RuleRowViewModel row) => this.Open(ReferenceEquals(row, this.OpenedRow) ? null : row);

        public string DescribeCore(int core)
        {
            var names = this.Rows.Where(row => row.IsOn && row.IsRunning && row.Saved.Cores?.Contains(core) == true)
                .Select(row => row.Name)
                .ToList();
            return names.Count == 0
                ? UiText.Text("Rules_CoreUnused", "Core {0}: no open program with a rule", core)
                : UiText.Text("Rules_CoreUsedBy", "Core {0}: {1}", core, string.Join(", ", names));
        }

        protected override void OnDispose()
        {
            this.associationService.ConfigurationChanged -= this.OnConfigurationChanged;
            this.monitorManagerService.ServiceStatusChanged -= this.OnServiceStatusChanged;
            this.monitorManagerService.ProcessPowerPlanChanged -= this.OnProcessPowerPlanChanged;
            this.runningPrograms.Changed -= this.OnStateChanged;
            this.timeline.Changed -= this.OnStateChanged;
            if (this.persistentRuleStore != null)
            {
                this.persistentRuleStore.Changed -= this.OnRulesChanged;
            }

            if (this.ruleAutoApplyService != null)
            {
                this.ruleAutoApplyService.LastResultChanged -= this.OnStateChanged;
            }

            if (this.localizationService != null)
            {
                this.localizationService.LanguageChanged -= this.OnLanguageChanged;
            }

            base.OnDispose();
        }

        private static void RunOnUiThread(Action action)
        {
            if (System.Windows.Application.Current?.Dispatcher is { } dispatcher && !dispatcher.CheckAccess())
            {
                _ = dispatcher.InvokeAsync(action);
            }
            else
            {
                action();
            }
        }

        private static void Sync(ObservableCollection<RuleRowViewModel> rows, List<RuleRowViewModel> wanted)
        {
            // Moved and inserted one by one: a reset would build every row again.
            for (var index = rows.Count - 1; index >= 0; index--)
            {
                if (!wanted.Contains(rows[index]))
                {
                    rows.RemoveAt(index);
                }
            }

            for (var index = 0; index < wanted.Count; index++)
            {
                var current = rows.IndexOf(wanted[index]);
                if (current < 0)
                {
                    rows.Insert(index, wanted[index]);
                }
                else if (current != index)
                {
                    rows.Move(current, index);
                }
            }
        }

        private async Task ReloadAfterAsync(Task previous)
        {
            await previous.ConfigureAwait(true);
            try
            {
                var powerPlans = await this.powerPlanService.GetPowerPlansAsync().ConfigureAwait(true);
                if (powerPlans != null && !powerPlans.Select(plan => (plan.Guid, plan.Name))
                    .SequenceEqual(this.AvailablePowerPlans.Select(plan => (plan.Guid, plan.Name))))
                {
                    this.AvailablePowerPlans = powerPlans;
                    this.LoadPlanOptions();
                }

                this.AvailableCoreMasks = this.coreMaskService.AvailableMasks ?? this.AvailableCoreMasks;
                var plans = (await this.associationService.GetAssociationsAsync().ConfigureAwait(true) ?? []).ToList();
                var rules = this.persistentRuleStore == null
                    ? []
                    : await this.persistentRuleStore.LoadAsync().ConfigureAwait(true);

                var (defaultGuid, _) = await this.associationService.GetDefaultPowerPlanAsync().ConfigureAwait(true);
                this.isShowingStored = true;
                this.PowerPlanChangeDelayMs = this.associationService.Configuration?.PowerPlanChangeDelayMs ?? this.PowerPlanChangeDelayMs;
                this.LoadDefaultPlanOptions(defaultGuid ?? string.Empty);
                this.isShowingStored = false;

                // A rule that is only a plan and a mask leaves no result behind: the mask tells whether it is on.
                this.activeMaskRules.Clear();
                foreach (var plan in plans.Where(plan => !string.IsNullOrEmpty(plan.CoreMaskId)))
                {
                    if (await this.coreMaskService.IsMaskActivelyAppliedAsync(plan.CoreMaskId!).ConfigureAwait(true))
                    {
                        this.activeMaskRules.Add(plan.Id);
                    }
                }

                this.Show(RuleRows.Merge(plans, rules));

                var needingReview = this.ruleCreationService == null
                    ? null
                    : await this.ruleCreationService.GetRulesNeedingTopologyReviewAsync().ConfigureAwait(true);
                this.SavedRulesReviewMessage = needingReview is not { Count: > 0 }
                    ? string.Empty
                    : UiText.Text(
                        "Rules_TopologyReviewWarning",
                        "These rules pin cores from a different CPU than the one running now, so what they select may not mean what it did when they were saved: {0}. Set their cores again from a saved mask below.",
                        string.Join(", ", needingReview));
            }
            catch (Exception ex)
            {
                this.Logger.LogWarning(ex, "Could not load the rules");
                this.ShowError(UiText.Text("Msg_ProcessPowerPlanAssociation_ErrorLoadingData", "Error loading data: {0}", ex.Message));
            }
            finally
            {
                this.isShowingStored = false;
            }

            this.OpenRequestedRule();
        }

        private void Show(IReadOnlyList<RuleRowData> merged)
        {
            var free = this.Rows.ToList();
            var planRows = new List<RuleRowViewModel>();
            var otherRows = new List<RuleRowViewModel>();
            var changedElsewhere = false;
            foreach (var data in merged)
            {
                var row = free.Find(candidate => data.Plan != null && candidate.Data.Plan?.Id == data.Plan.Id)
                    ?? free.Find(candidate => data.Rule != null && candidate.Data.Rule?.Id == data.Rule.Id);
                var values = this.Values(data);
                if (row == null)
                {
                    row = new RuleRowViewModel(data, values, this.OnRowEdited);
                }
                else
                {
                    free.Remove(row);
                    changedElsewhere |= this.ownWrites == 0 && row.IsDirty && !row.Saved.Same(values);
                    row.Load(data, values);
                }

                (data.Plan != null ? planRows : otherRows).Add(row);
            }

            // Two halves that became one row: what was typed in the one that goes moves to the one that stays.
            RuleRowViewModel? reopen = null;
            foreach (var row in free.Where(row => row.IsDirty && row.Data.IsStored).ToList())
            {
                var stays = planRows.Concat(otherRows).FirstOrDefault(other => (row.Data.Rule != null && other.Data.Rule?.Id == row.Data.Rule.Id)
                    || (row.Data.Plan != null && other.Data.Plan?.Id == row.Data.Plan.Id));
                if (stays == null)
                {
                    continue;
                }

                stays.Take(row);
                free.Remove(row);
                if (ReferenceEquals(row, this.OpenedRow))
                {
                    reopen = stays;
                }
            }

            // What is still being typed does not go away with its rule: it can be saved as a new one.
            foreach (var row in free.Where(row => row.IsDirty))
            {
                if (row.Data.IsStored)
                {
                    changedElsewhere = true;
                    var empty = new RuleRowData(null, null) { NewName = row.Draft.Name, NewPath = row.Draft.Path, NewAllGames = row.IsAllGames };
                    row.Data = empty;
                    row.Saved = this.Values(empty);
                }

                otherRows.Add(row);
            }

            Sync(this.PlanRows, planRows);
            Sync(this.OtherRows, otherRows);
            if (this.OpenedRow is { } opened && !this.Rows.Contains(opened))
            {
                this.OpenedRow = null;
            }

            if (reopen != null)
            {
                this.OpenedRow = reopen;
                reopen.IsOpen = true;
            }

            this.Update();
            if (changedElsewhere)
            {
                this.Tell(this.Localize("Rules_ChangedExternally", "Rule changed from the command line: saving will overwrite it."));
            }
        }

        private RuleValues Values(RuleRowData data) => RuleValues.From(
            data,
            this.AvailableCoreMasks,
            this.settingsService?.Settings?.DefaultCpuAssignmentMode ?? CpuAssignmentMode.Automatic);

        private void Open(RuleRowViewModel? row)
        {
            if (this.OpenedRow is { } previous)
            {
                previous.IsOpen = false;
            }

            // An error is about the row that was open.
            if (row != null)
            {
                this.ForgetError();
            }

            this.OpenedRow = row;
            if (row != null)
            {
                row.IsOpen = true;
            }

            this.Update();
        }

        private void OpenRequestedRule()
        {
            if (this.ruleToOpen is not { } id)
            {
                return;
            }

            if (this.Rows.FirstOrDefault(row => row.Data.Plan?.Id == id || row.Data.Rule?.Id == id) is { } found)
            {
                this.ruleToOpen = null;
                this.Open(found);
                this.RowRequested?.Invoke(this, found);
            }
        }

        private void OnRowEdited(RuleRowViewModel row)
        {
            // The power mode is set together with the plan: without one there is nothing to hang it on.
            if (row.Draft.PlanGuid == null && row.Draft.PowerModeGuid != null)
            {
                row.Draft = row.Draft with { PowerModeGuid = null };
            }

            if (row.Draft.PlanGuid is { } guid
                && this.AvailablePowerPlans.FirstOrDefault(plan => string.Equals(plan.Guid, guid, StringComparison.OrdinalIgnoreCase)) is { } chosen)
            {
                row.Draft = row.Draft with { PlanName = chosen.Name };
            }

            this.Update();
        }

        private bool IsRunning(RuleRowData data, RuleValues values, IReadOnlyList<ProcessModel> running)
        {
            if (data.IsAllGames)
            {
                var rule = data.Rule == null ? new PersistentProcessRule { AppliesToAllGames = true } : data.Rule with { IsEnabled = true };
                return running.Any(process => this.matcher.IsMatch(rule, process));
            }

            if (values.MatchByPath && values.Path.Length > 0)
            {
                return running.Any(process => PathPatternMatcher.IsPathMatch(values.Path, process.ExecutablePath));
            }

            var name = RuleRowData.WithoutExe(values.Name);
            return running.Any(process => string.Equals(RuleRowData.WithoutExe(process.Name), name, StringComparison.OrdinalIgnoreCase));
        }

        private CultureInfo Culture => this.localizationService?.CurrentLanguage is { Length: > 0 } language
            ? CultureInfo.GetCultureInfo(language)
            : CultureInfo.CurrentCulture;

        // Everything the rows say, worked out again; the rows themselves stay.
        private void Update()
        {
            var monitoring = this.IsServiceRunning;
            var running = this.runningPrograms.Running ?? [];
            var segments = this.timeline.Segments;
            var segment = segments is { Count: > 0 } ? segments[^1] : null;
            var manual = segment?.Cause is PowerPlanChangeCause.User or PowerPlanChangeCause.External;
            var winner = monitoring && segment?.Cause == PowerPlanChangeCause.Rule ? segment.AssociationId : null;
            var next = winner == null || this.associationService.Configuration is not { } configuration
                ? null
                : PowerPlanRuleSelection.Candidates(configuration, running)
                    .Select(match => match.Association.Id)
                    .FirstOrDefault(id => id != winner);
            var culture = this.Culture;
            var applied = 0;
            var failed = 0;

            foreach (var row in this.Rows)
            {
                var draft = row.Draft;
                row.Name = row.IsAllGames ? this.Localize("Rules_AllGames", "All games")
                    : string.IsNullOrWhiteSpace(draft.Name) ? this.Localize("Rules_Unnamed", "(unnamed)") : draft.Name;
                row.IsRunning = this.IsRunning(row.Data, draft, running);
                row.Position = this.PlanRows.IndexOf(row) + 1;
                row.IsDeciding = winner != null && row.Data.Plan?.Id == winner;

                var last = row.Data.Rule is { } stored ? this.ruleAutoApplyService?.GetLastResult(stored) : null;
                this.ShowState(row, last, monitoring, segment, culture);
                applied += row.IsLive ? 1 : 0;
                failed += row.IsError ? 1 : 0;

                this.ShowValues(row, next, culture);
            }

            foreach (var row in this.Rows)
            {
                row.Blocker = row.HasPlan && row.IsOn && row.IsRunning && monitoring
                    ? this.PlanRows.Take(row.Position > 0 ? row.Position - 1 : this.PlanRows.Count)
                        .FirstOrDefault(other => other != row && other.IsOn && other.IsRunning)?.Name
                    : null;
                row.BlockerText = row.Blocker == null
                    ? string.Empty
                    : UiText.Text("Rules_PlanStays", "The plan does not change: {0} is open and higher up.", row.Blocker);
                row.MoveAboveText = row.Blocker == null ? string.Empty : UiText.Text("Rules_MoveAbove", "Move above {0}", row.Blocker);

                // One sentence under the open row, the most pressing one.
                row.SayText = row.Draft.Cores is { Count: 0 }
                    ? UiText.Text("Rules_NoCoreChosen", "Choose at least one core, or \"Leave the cores alone\".")
                    : row.HasWindowsPriorityWarning
                        ? this.Localize("Rules_SayWindows", "Anti-virus or anti-cheat software may react to a priority set by Windows.")
                        : row.Blocker != null ? row.BlockerText
                        : row.IsAllGames ? this.Localize("Rules_SayAllGames", "The rule of a single game wins, item by item. To leave one out: Tweaks, Game Boost.")
                        : string.Empty;
                row.Refresh();
            }

            var open = this.Rows.Count(row => row.IsRunning);
            this.HasRows = this.Rows.Any();
            this.NoneOpen = !this.PlanRows.Any(row => row.IsOn && row.IsRunning);
            this.ShowReturnPlan(this.NoneOpen && monitoring && segment?.Cause == PowerPlanChangeCause.NoRule, segment?.PlanGuid);

            var count = this.Map?.LogicalCount ?? 0;
            var counts = new int[count];
            foreach (var core in this.Rows.Where(row => row.IsOn && row.IsRunning).SelectMany(row => row.Saved.Cores ?? []))
            {
                if (core >= 0 && core < count)
                {
                    counts[core]++;
                }
            }

            if (!counts.SequenceEqual(this.CoreCounts))
            {
                this.CoreCounts = counts;
            }

            this.Summary = !monitoring
                ? this.Localize("Rules_MonitoringOff", "Monitoring is off: no rule is applied.")
                : manual
                    ? UiText.Text(
                        "Rules_ChosenByHand",
                        "Power plan chosen by you: {0}. It stays until you open or close one of these programs, or change a rule.",
                        segment!.PlanName)
                    : UiText.Text("Rules_Summary", "Rules: {0} · Open programs: {1} · Applied: {2} · Failed: {3}", this.Rows.Count(), open, applied, failed);
            this.OnPropertyChanged(nameof(this.HasDrafts));
        }

        private void ShowState(RuleRowViewModel row, PersistentRuleLastResult? last, bool monitoring, PowerPlanSegment? segment, CultureInfo culture)
        {
            var failed = row.IsOn && last is { Result.Success: false };

            // "Applied" only of what can be seen: a result of the process rule, a mask that is on, or a plan that decides.
            var plan = row.Data.Plan;
            var rule = row.Data.Rule;
            var ran = last is { Result.Success: true };
            var mask = !string.IsNullOrEmpty(plan?.CoreMaskId);
            var maskOn = mask && this.activeMaskRules.Contains(plan!.Id);
            var ruleActs = rule != null && (rule.ApplyAffinityOnStart || rule.Priority != null || rule.MemoryPriority != null
                || rule.IoPriority != null || rule.EfficiencyMode != null);
            var unseen = !string.IsNullOrEmpty(plan?.ProcessPriority) || ruleActs;
            var applied = ran || (!unseen && (mask ? maskOn : row.IsDeciding));
            var inPlace = !row.IsNew && row.IsOn && monitoring && row.IsRunning && !failed;

            row.IsError = failed;
            row.IsLive = inPlace && applied;
            row.IsCoresLive = inPlace && (ran || maskOn);
            row.StateNote = row.IsDirty && !row.IsNew
                ? row.IsOpen ? this.Localize("Rules_DraftOpen", "Draft: applies when you save") : this.Localize("Rules_DraftClosed", "Draft to save")
                : monitoring && row.IsOn && row.IsRunning && rule?.CpuLoad is { PreviewOnly: false }
                    ? this.Localize("Rules_PriorityWaiting", "Priority waiting")
                    : string.Empty;
            row.StateDetails = last == null ? null : string.Join(
                Environment.NewLine,
                new[]
                {
                    last.Result.UserMessage,
                    last.Result.Success
                        ? UiText.Text("Rules_LastApplied", "Last applied: {0}", last.Time.ToString("g", culture))
                        : UiText.Text("Rules_LastAttempt", "Last attempt: {0}", last.Time.ToString("g", culture)),
                }.Where(line => !string.IsNullOrEmpty(line)));

            var time = last is { Result.Success: true } ? last.Time
                : row.IsDeciding ? segment?.Start.LocalDateTime : null;
            if (row.IsNew)
            {
                row.StateText = this.Localize("Rules_DraftOpen", "Draft: applies when you save");
            }
            else if (!row.IsOn)
            {
                row.StateText = this.Localize("Rules_Off", "Off");
            }
            else if (!monitoring)
            {
                row.StateText = this.Localize("Rules_WaitingForMonitoring", "Waiting for monitoring");
            }
            else if (failed)
            {
                var result = last!.Result;
                var reason = result.IsAntiCheatLikely ? this.Localize("Rules_StatusProtected", "blocked by process protection")
                    : result.IsAccessDenied ? this.Localize("Rules_StatusAccessDenied", "access denied")
                    : result.UserMessage;
                row.StateText = UiText.Text("Rules_StatusFailedFormat", "Failed: {0}", reason);
            }
            else if (row.IsLive)
            {
                row.StateText = time is { } at
                    ? UiText.Text("Rules_AppliedAt", "Applied at {0}", at.ToString("t", culture))
                    : this.Localize("Rules_StatusApplied", "Applied");
            }
            else if (row.IsAllGames)
            {
                row.StateText = this.Localize("Rules_GamesWithoutRule", "Only games without a rule");
            }
            else
            {
                row.StateText = row.IsRunning ? this.Localize("Rules_Open", "Open") : this.Localize("Rules_NotOpen", "Not open");
            }

            row.AccessibleName = $"{row.Name}. {row.StateText}";
        }

        private void ShowValues(RuleRowViewModel row, string? next, CultureInfo culture)
        {
            // A closed row says what is saved: a draft is only typed, it is not in force.
            var draft = row.Shown;
            row.NeedsCoreReview = this.topology != null
                && row.Data.Rule is { ApplyAffinityOnStart: true, CpuSelection: { GlobalLogicalProcessorIndexes.Count: > 0 } selection }
                && this.coreReview.ShouldRequireReview(selection, selection.Metadata.TopologySignature, this.topology);
            row.CoresText = this.Map?.Describe(draft.Cores?.ToList()) ?? string.Empty;
            if (row.Presets.Count == 0 && this.Map != null)
            {
                foreach (var preset in this.Map.Presets)
                {
                    row.Presets.Add(new PresetChoice(preset.Name, preset.Cores));
                }
            }

            var current = this.Map?.Presets;
            for (var index = 0; current != null && index < Math.Min(current.Count, row.Presets.Count); index++)
            {
                row.Presets[index].Name = current[index].Name; // the language may have changed
            }

            foreach (var preset in row.Presets)
            {
                preset.IsCurrent = draft.Cores != null && RuleValues.SameCores(draft.Cores, preset.Cores);
            }

            row.PlanText = draft.PlanGuid == null ? string.Empty : draft.PlanName;
            row.PlanCaption = row.IsDeciding && draft.PlanGuid != row.Saved.PlanGuid
                ? UiText.Text("Rules_DecidingNowWith", "Deciding now: {0}", row.Saved.PlanName)
                : draft.PlanGuid == null ? string.Empty
                : row.IsDeciding ? this.Localize("Rules_DecidingNow", "Deciding now")
                : row.Data.Plan?.Id == next && next != null ? this.Localize("Rules_NextInLine", "Open, next in line")
                : row.IsOn && row.IsRunning ? this.Localize("Rules_Open", "Open")
                : string.Empty;
            row.ModeCaption = this.PowerModeOptions.Find(option => option.Value.Length > 0 && string.Equals(option.Value, draft.PowerModeGuid, StringComparison.OrdinalIgnoreCase))?.Label
                ?? string.Empty;

            row.PriorityText = draft.Priority is { } priority ? this.Level("Rules_Level_", priority.ToString()) : string.Empty;
            var captions = new List<string>();
            if (draft.Priority != null && draft.Timing == PriorityTiming.UnderLoad)
            {
                var condition = UiText.Text("Rules_AboveLoad", "Above {0}% CPU", draft.LoadPercent);
                captions.Add(draft.LoadPreview ? UiText.Text("Rules_AppliesCpuLoadPreview", "{0} (preview)", condition) : condition);
            }
            else if (draft.Priority != null && draft.Timing == PriorityTiming.ByWindows)
            {
                captions.Add(this.Localize("Rules_AppliesViaWindows", "priority also set by Windows"));
            }

            if (draft.MemoryPriority is { } memory)
            {
                captions.Add(this.CaptionLevel(this.Localize("ProcessView_RowMemory", "Memory"), memory.ToString(), culture));
            }

            if (draft.IoPriority is { } io)
            {
                captions.Add(this.CaptionLevel(this.Localize("ProcessView_RowIo", "I/O"), io.ToString(), culture));
            }

            if (draft.EfficiencyMode is { } efficiency)
            {
                // On is the usual choice: its name says enough.
                var label = this.Localize("ProcessView_RowEfficiency", "Efficiency");
                captions.Add(efficiency == ProcessEfficiencyMode.On ? label : $"{label} {this.Level("EfficiencyMode_", efficiency.ToString())}");
            }

            if (draft.KeepAwake)
            {
                captions.Add(this.Localize("Rules_AppliesKeepAwake", "keeps the PC awake"));
            }

            row.PriorityCaption = string.Join(", ", captions);

            var overridden = new List<string>();
            if (row.Data.OverriddenCores(this.AvailableCoreMasks) is { } cores)
            {
                overridden.Add(UiText.Text(
                    "Rules_OverriddenCores",
                    "The process rule asks for {0}: it has no effect while the mask of the plan rule is there.",
                    this.Map?.Describe(cores.ToList()) ?? CoreMap.Ranges(cores)));
            }

            if (row.Data.OverriddenPriority is { } lost)
            {
                overridden.Add(UiText.Text(
                    "Rules_OverriddenPriority",
                    "The process rule asks for priority {0}: it has no effect while the plan rule sets another one.",
                    this.Level("Rules_Level_", lost.ToString())));
            }

            // What the process rule asks for on top of its level: kept, and said here because the row cannot show it.
            if (RuleValues.Parse(row.Data.Plan?.ProcessPriority) != null && row.Data.Rule is { } hidden)
            {
                if (hidden.CpuLoad is { } load)
                {
                    overridden.Add(UiText.Text(
                        "Rules_OverriddenLoad",
                        "The process rule also has a CPU load condition (above {0}% CPU). It stays as it is; the priority above is the plan rule's.",
                        load.AbovePercent));
                }
                else if (hidden.ApplyPriorityViaWindows)
                {
                    overridden.Add(this.Localize(
                        "Rules_OverriddenWindows",
                        "The process rule also asks Windows to set the priority. It stays as it is; the priority above is the plan rule's."));
                }
            }

            row.OverriddenText = string.Join(" ", overridden);

            var updated = new[] { row.Data.Plan?.UpdatedAt, row.Data.Rule?.UpdatedAt }.Max();
            row.UpdatedText = updated is { } date
                ? UiText.Text("Rules_Updated", "Updated: {0}", date.ToLocalTime().ToString("g", culture))
                : string.Empty;
        }

        private void ShowReturnPlan(bool inUse, string? currentPlanGuid)
        {
            this.IsReturnPlanInUse = inUse;
            if (inUse)
            {
                this.ReturnPlanCaption = this.Localize("Rules_InUseNow", "In use now");
                return;
            }

            if (!string.IsNullOrEmpty(this.DefaultPlan?.Guid))
            {
                this.ReturnPlanCaption = this.DefaultPlan.Name;
                return;
            }

            // "The plan from before": the one the service would go back to now, when a rule has replaced one.
            var back = PowerPlanRuleSelection.Resolve(null, string.Empty, this.monitorManagerService.ReplacedPlan, currentPlanGuid).PlanGuid;
            this.ReturnPlanCaption = this.AvailablePowerPlans
                .FirstOrDefault(plan => string.Equals(plan.Guid, back, StringComparison.OrdinalIgnoreCase))?.Name ?? string.Empty;
        }

        // Windows calls the Idle class "Low", as Task Manager does.
        private string Level(string prefix, string value) => value == nameof(ProcessPriorityClass.Idle)
            ? this.Localize("Rules_Level_Low", "Low")
            : this.Localize(prefix + value, value);

        // "Memory low": the level follows the word it is said of.
        private string CaptionLevel(string what, string level, CultureInfo culture) => string.Format(
            culture, this.Localize("Rules_CaptionLevel", "{0} {1}"), what, this.Level("Rules_Level_", level).ToLower(culture));

        private RuleOption[] Options(string labelPrefix, IReadOnlyList<string> values) =>
            values.Select(value => new RuleOption(
                value,
                value == RuleRowViewModel.NoneChoice ? this.Localize("Rules_Unchanged", "No change") : this.Level(labelPrefix, value)))
                .ToArray();

        private void LoadPlanOptions() => this.PlanOptions =
        [
            new RuleOption(string.Empty, UiText.Text("Rules_Unchanged", "No change")),
            .. this.AvailablePowerPlans.Select(plan => new RuleOption(plan.Guid, plan.Name)),
        ];

        private void LoadPowerModeOptions()
        {
            if (!this.IsPowerModeSupported)
            {
                return;
            }

            this.PowerModeOptions =
            [
                new RuleOption(string.Empty, UiText.Text("Rules_Unchanged", "No change")),
                .. PowerModeService.Options().Where(option => option.Guid != null).Select(option => new RuleOption(option.Guid!, option.Name)),
            ];
        }

        private void LoadDefaultPlanOptions(string? selected)
        {
            this.DefaultPlanOptions =
            [
                new PowerPlanModel { Name = UiText.Text("Rules_PlanBefore", "The plan from before") },
                .. this.AvailablePowerPlans,
            ];
            this.DefaultPlan = this.DefaultPlanOptions.Find(plan => string.Equals(plan.Guid, selected, StringComparison.OrdinalIgnoreCase));
        }

        private void OnLanguageChanged(object? sender, string e) => RunOnUiThread(() =>
        {
            this.LoadPowerModeOptions();
            this.LoadPlanOptions();
            this.OnPropertyChanged(nameof(this.PriorityOptions));
            this.OnPropertyChanged(nameof(this.MemoryPriorityOptions));
            this.OnPropertyChanged(nameof(this.IoPriorityOptions));
            this.OnPropertyChanged(nameof(this.EfficiencyOptions));
            this.OnPropertyChanged(nameof(this.AssignmentOptions));
            this.OnPropertyChanged(nameof(this.ServiceStatus));
            TaskSafety.FireAndForget(this.ReloadAsync(), _ => { });
        });

        // Results, open programs and plan changes only change what the rows say.
        private void OnStateChanged(object? sender, EventArgs e) => RunOnUiThread(this.Update);

        private void OnConfigurationChanged(object? sender, ConfigurationChangedEventArgs e)
        {
            if (this.isInitialized && this.ownWrites == 0 && !e.ChangeType.EndsWith("Error", StringComparison.Ordinal))
            {
                RunOnUiThread(() => TaskSafety.FireAndForget(this.ReloadAsync(), _ => { }));
            }
        }

        private void OnRulesChanged(object? sender, EventArgs e)
        {
            if (this.isInitialized && this.ownWrites == 0)
            {
                RunOnUiThread(() => TaskSafety.FireAndForget(this.ReloadAsync(), _ => { }));
            }
        }

        private void OnServiceStatusChanged(object? sender, ServiceStatusEventArgs e) => RunOnUiThread(() =>
        {
            // The other texts are diagnostics in English, already kept in the Activity page.
            this.serviceError = e.Error == null ? null : e.Status;
            if (e.IsRunning && !this.IsServiceRunning)
            {
                this.ForgetError(); // a failed start, solved since
            }

            this.IsServiceRunning = e.IsRunning;
            this.OnPropertyChanged(nameof(this.ServiceStatus));
            this.OnPropertyChanged(nameof(this.ServiceError));
            this.Update();
        });

        private void OnProcessPowerPlanChanged(object? sender, ProcessPowerPlanChangeEventArgs e) => RunOnUiThread(() =>
            this.Tell(UiText.Text("Msg_ProcessPowerPlanAssociation_PowerPlanChangedFor", "Power plan changed: {0} for {1}", e.NewPowerPlan?.Name, e.Process.Name)));

        // A notice; it never takes the place of an error still on screen.
        private void Tell(string message)
        {
            if (!this.HasError)
            {
                this.SetStatus(message, false);
            }
        }

        // The text of an error also stands in the status line, which is only emptied by saying nothing.
        private void ForgetError()
        {
            if (this.HasError)
            {
                this.SetStatus(string.Empty, false);
            }
        }

        private void ShowError(string message)
        {
            this.SetCriticalStatus(message);
            this.SetError(message);
        }

        // GetString echoes the key when it is missing, so treat that as "no translation".
        private string Localize(string key, string fallback) =>
            this.localizationService?.GetString(key) is { Length: > 0 } text && text != key ? text : fallback;

        public sealed record RuleOption(string Value, string Label, string? Help = null)
        {
            // Screen readers name list items with ToString, not with DisplayMemberPath.
            public override string ToString() => this.Label;
        }
    }
}
