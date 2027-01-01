/*
 * ThreadPilot - the Power plans page: who asks for each plan, since when, and what would happen.
 */
namespace ThreadPilot.ViewModels
{
    using System;
    using System.Collections.Generic;
    using System.Collections.ObjectModel;
    using System.Globalization;
    using System.IO;
    using System.Linq;
    using System.Threading.Tasks;
    using CommunityToolkit.Mvvm.ComponentModel;
    using CommunityToolkit.Mvvm.Input;
    using ThreadPilot.Helpers;
    using ThreadPilot.Models;
    using ThreadPilot.Services;
    using ThreadPilot.Views;

    public partial class PowerPlanViewModel
    {
        private const string LostRowKey = "deleted";

        private readonly IPowerPlanTimeline? timeline;
        private readonly IRunningPrograms? runningPrograms;
        private readonly IProcessPowerPlanAssociationService? associations;
        private readonly IProcessMonitorManagerService? monitor;
        private readonly TimeProvider timeProvider;

        /// <summary>Gets the link of a row to the Rules page: the rule to open, or null for the page as it is.</summary>
        public event Action<string?>? OpenRulesRequested;

        public ObservableCollection<PlanRow> Rows { get; } = new();

        public ObservableCollection<PlanAddition> Additions { get; } = new();

        public ObservableCollection<PowerModeChoice> ModeChoices { get; } = new();

        /// <summary>The first line over the traces: since when and for whom, or the plan of the segment pointed at.</summary>
        [ObservableProperty]
        private string headline = string.Empty;

        [ObservableProperty]
        private string detail = string.Empty;

        [ObservableProperty]
        private bool isShowingPast;

        [ObservableProperty]
        private bool canResumeMonitoring;

        /// <summary>The plan drawn as coming next.</summary>
        [ObservableProperty]
        private string? forecastPlanGuid;

        [ObservableProperty]
        private IReadOnlyList<PlanTimelineSegment> segments = [];

        [ObservableProperty]
        private DateTimeOffset now;

        /// <summary>Gets or sets the rule of the program under the pointer or the keyboard focus.</summary>
        [ObservableProperty]
        private string? pointedRuleId;

        /// <summary>Gets or sets the segment under the pointer or the keyboard focus, -1 for none.</summary>
        [ObservableProperty]
        private int pointedSegment = -1;

        [ObservableProperty]
        private bool hasBattery;

        [ObservableProperty]
        private string sourceInUse = string.Empty;

        [ObservableProperty]
        private string otherSource = string.Empty;

        [ObservableProperty]
        private string otherModeName = string.Empty;

        [ObservableProperty]
        private string otherModeHint = string.Empty;

        [ObservableProperty]
        private string modeRequest = string.Empty;

        public string PageSummary
        {
            get
            {
                var plans = this.PowerPlans.Count;
                if (this.timeline == null)
                {
                    return UiText.Text("PowerPlanView_CountPlans", "Plans: {0}", plans);
                }

                var history = this.timeline.Segments;
                var changes = history.Skip(1).Where((segment, i) => !Same(segment.PlanGuid, history[i].PlanGuid)).Count();
                return UiText.Text("PowerPlanView_Counts", "Plans: {0} · Changes since ThreadPilot opened: {1}", plans, changes);
            }
        }

        /// <summary>Reads the open programs once and shows the page with them.</summary>
        internal async Task ActivateAsync()
        {
            if (this.runningPrograms != null)
            {
                await this.runningPrograms.RefreshAsync();
            }

            this.UpdatePage();
        }

        /// <summary>Brings every row and sentence up to date with the services. Call on the UI thread.</summary>
        internal void UpdatePage()
        {
            this.Now = this.timeProvider.GetUtcNow();
            var history = this.timeline?.Segments ?? [];
            var rules = this.associations?.Configuration.Associations ?? [];
            var running = this.runningPrograms?.Running ?? [];
            var current = this.ActivePowerPlan?.Guid;
            var back = PowerPlanRuleSelection.Resolve(
                null, this.associations?.Configuration.DefaultPowerPlanGuid, this.monitor?.ReplacedPlan, current).PlanGuid;

            // A choice made by hand stands until a rule is applied again: until then no program decides.
            var byHand = history.Count > 0 && history[^1].Cause is PowerPlanChangeCause.User or PowerPlanChangeCause.External;
            var winner = this.monitor?.IsRunning == true && !byHand && this.associations != null
                ? PowerPlanRuleSelection.Candidates(this.associations.Configuration, running).FirstOrDefault()?.Association
                : null;

            this.UpdateRows(history, rules, running, current, back, winner);
            this.UpdateAdditions();
            this.Segments = history.Select(this.Describe).ToArray();
            this.ReadPowerMode();
            this.UpdateSentence();
            this.OnPropertyChanged(nameof(this.PageSummary));
        }

        private void UpdateRows(
            IReadOnlyList<PowerPlanSegment> history,
            IReadOnlyList<ProcessPowerPlanAssociation> rules,
            IReadOnlyList<ProcessModel> running,
            string? current,
            string? back,
            ProcessPowerPlanAssociation? winner)
        {
            var plans = this.PowerPlans.ToDictionary(plan => plan.Guid, StringComparer.OrdinalIgnoreCase);
            var lost = history.Where(segment => plans.Count > 0 && !plans.ContainsKey(segment.PlanGuid)).ToList();
            var keys = plans.Keys.ToList();
            if (lost.Count > 0)
            {
                keys.Add(LostRowKey);
            }

            Sync(this.Rows, keys, row => row.Guid, key => key, key => new PlanRow(key) { IsLost = key == LostRowKey }, (row, key) =>
            {
                if (row.IsLost)
                {
                    row.Name = UiText.Text("PowerPlanView_LostPlans", "Deleted plans");
                    row.Note = string.Join(", ", lost.Select(segment => segment.PlanName).Distinct());
                    row.LostGuids = lost.Select(segment => segment.PlanGuid).ToHashSet(StringComparer.OrdinalIgnoreCase);
                    return;
                }

                var plan = plans[key];
                // The rule deciding now comes first, the others by precedence.
                var asking = PowerPlanRuleSelection.InPrecedence(rules.Where(rule => Same(rule.PowerPlanGuid, key)))
                    .OrderByDescending(rule => rule.Id == winner?.Id)
                    .ToList();
                var shown = asking.Count > 2 ? asking.Take(1).ToList() : asking;
                row.Plan = plan;
                row.Name = plan.Name;
                row.IsActive = Same(key, current);
                row.PresetCStatesOff = PresetOf(plan);
                row.Note = row.IsActive ? UiText.Text("PowerPlanView_InUse", "In use")
                    : Same(key, back) ? UiText.Text("PowerPlanView_ReturnsTo", "Returns when no rule decides")
                    : row.PresetCStatesOff is { } off ? PresetDescription(off)
                    : string.Empty;
                row.MoreText = asking.Count > shown.Count
                    ? UiText.Text("PowerPlanView_MorePrograms", "Others: {0}", asking.Count - shown.Count)
                    : string.Empty;
                void Fill(PlanProgram program, ProcessPowerPlanAssociation rule)
                {
                    program.Name = ProgramName(rule);
                    program.IsEnabled = rule.IsEnabled;
                    program.IsOpen = running.Any(rule.MatchesProcess);
                    program.Decides = row.IsActive && rule.Id == winner?.Id;
                    program.AccessibleName = program.Decides ? UiText.Text("PowerPlanView_ProgramDecides", "{0}, decides now. Open the rule", program.Name)
                        : !rule.IsEnabled ? UiText.Text("PowerPlanView_ProgramOff", "{0}, rule off. Open the rule", program.Name)
                        : program.IsOpen ? UiText.Text("PowerPlanView_ProgramOpen", "{0}, open. Open the rule", program.Name)
                        : UiText.Text("PowerPlanView_ProgramClosed", "{0}, closed. Open the rule", program.Name);
                }

                Sync(row.Programs, shown, program => program.RuleId, rule => rule.Id, rule => new PlanProgram(rule.Id), Fill);
                row.Others = asking.Skip(shown.Count).Select(rule =>
                {
                    var program = new PlanProgram(rule.Id);
                    Fill(program, rule);
                    return program;
                }).ToList();
                row.LinkChoices = rules
                    .Where(rule => !Same(rule.PowerPlanGuid, key))
                    .Select(rule => new PlanLink(
                        key,
                        plan.Name,
                        rule.Id,
                        ProgramName(rule),
                        plans.TryGetValue(rule.PowerPlanGuid, out var asked) ? asked.Name : rule.PowerPlanName))
                    .ToList();
                if (row.IsAsking)
                {
                    row.Question = this.DeleteQuestion(row, back);
                }
            });
        }

        private void UpdateAdditions()
        {
            var additions = new List<PlanAddition>();
            foreach (var off in new[] { false, true })
            {
                if (!this.PowerPlans.Any(plan => PresetOf(plan) == off))
                {
                    additions.Add(new PlanAddition(AntiStutterPreset.NameFor(off), PresetDescription(off), off, null));
                }
            }

            additions.AddRange(this.CustomPowerPlans.Select(file => new PlanAddition(file.Name, file.FilePath, null, file)));

            // Records compare by value: the rows stay as long as the plans and files do.
            if (!additions.SequenceEqual(this.Additions))
            {
                this.Additions.Clear();
                additions.ForEach(this.Additions.Add);
            }
        }

        partial void OnPointedRuleIdChanged(string? value) => this.UpdateSentence();

        partial void OnPointedSegmentChanged(int value) => this.UpdateSentence();

        private void UpdateSentence()
        {
            var history = this.timeline?.Segments ?? [];
            if (history.Count == 0)
            {
                (this.Headline, this.Detail, this.ForecastPlanGuid, this.CanResumeMonitoring, this.IsShowingPast) =
                    (string.Empty, string.Empty, null, false, false);
                return;
            }

            if (this.PointedSegment >= 0 && this.PointedSegment < history.Count - 1)
            {
                var past = history[this.PointedSegment];
                (this.Headline, this.Detail, this.ForecastPlanGuid, this.CanResumeMonitoring, this.IsShowingPast) =
                    (past.PlanName, Past(past, past.End ?? this.Now), null, false, true);
                return;
            }

            var last = history[^1];
            var forecast = this.associations == null
                ? null
                : PowerPlanForecast.Predict(
                    this.associations.Configuration,
                    this.runningPrograms?.Running ?? [],
                    this.monitor?.ReplacedPlan,
                    this.ActivePowerPlan?.Guid ?? last.PlanGuid,
                    this.monitor?.IsRunning == true,
                    last.Cause is PowerPlanChangeCause.User or PowerPlanChangeCause.External,
                    this.PointedRuleId,
                    this.PowerPlans.Select(plan => plan.Guid).ToList());
            this.IsShowingPast = false;
            this.Headline = Since(last);
            this.Detail = forecast == null ? string.Empty : this.Sentence(forecast);
            this.ForecastPlanGuid = forecast?.PlanGuid;
            this.CanResumeMonitoring = forecast?.Kind == PowerPlanForecastKind.MonitoringOff;
        }

        private string Sentence(PowerPlanForecast forecast)
        {
            // The list can be a step behind a plan just added: the log knows its name.
            var plan = this.PowerPlans.FirstOrDefault(p => Same(p.Guid, forecast.PlanGuid))?.Name
                ?? this.timeline?.Segments.LastOrDefault(segment => Same(segment.PlanGuid, forecast.PlanGuid))?.PlanName
                ?? string.Empty;
            var program = forecast.Program == null ? string.Empty : ProgramName(forecast.Program);
            var by = forecast.By == null ? string.Empty : ProgramName(forecast.By);
            return forecast.Kind switch
            {
                PowerPlanForecastKind.MonitoringOff => UiText.Text("PowerPlanView_MonitoringOff", "Monitoring is off: the plan stays as it is until you change it."),
                PowerPlanForecastKind.ManualStays => UiText.Text("PowerPlanView_ManualStays", "It stays until you open or close one of these programs, or change a rule"),
                PowerPlanForecastKind.Idle => UiText.Text("PowerPlanView_Idle", "It changes when you open one of these programs"),
                PowerPlanForecastKind.NoRules => UiText.Text("PowerPlanView_NoRules", "No program asks for a plan: it stays until you change it"),
                PowerPlanForecastKind.RuleOff => UiText.Text("PowerPlanView_RuleOff", "The rule of {0} is off", program),
                PowerPlanForecastKind.CloseWinner => UiText.Text("PowerPlanView_IfItCloses", "If you close it: {0}, for {1}", plan, by),
                PowerPlanForecastKind.CloseWinnerNoRule => UiText.Text("PowerPlanView_IfItClosesNoRule", "If you close it: {0}", plan),
                PowerPlanForecastKind.CloseWinnerStays => UiText.Text("PowerPlanView_IfItClosesStays", "If you close it, {0} stays", plan),
                PowerPlanForecastKind.Close => UiText.Text("PowerPlanView_IfClose", "If you close {0}: {1}, for {2}", program, plan, by),
                PowerPlanForecastKind.CloseNoRule => UiText.Text("PowerPlanView_IfCloseNoRule", "If you close {0}: {1}", program, plan),
                PowerPlanForecastKind.Open => UiText.Text("PowerPlanView_IfOpen", "If you open {0}: {1}", program, plan),
                PowerPlanForecastKind.OpenFor => UiText.Text("PowerPlanView_IfOpenFor", "If you open {0}: {1}, for {2}", program, plan, by),
                PowerPlanForecastKind.SameClose => UiText.Text("PowerPlanView_SameClose", "If you close {0} the plan does not change, {1} decides", program, by),
                PowerPlanForecastKind.SameCloseNoRule => UiText.Text("PowerPlanView_SameCloseNoRule", "If you close {0} the plan does not change", program),
                PowerPlanForecastKind.SameOpen => UiText.Text("PowerPlanView_SameOpen", "If you open {0} the plan does not change, {1} decides", program, by),
                PowerPlanForecastKind.CloseMissing => UiText.Text("PowerPlanView_IfCloseMissing", "If you close {0}, the plan does not change: the one it would use no longer exists", program),
                PowerPlanForecastKind.OpenMissing => UiText.Text("PowerPlanView_IfOpenMissing", "If you open {0}, the plan does not change: the one it would use no longer exists", program),
                _ => UiText.Text("PowerPlanView_SameOpenNoRule", "If you open {0} the plan does not change", program),
            };
        }

        private static string Since(PowerPlanSegment segment)
        {
            var from = Time(segment.Start);
            return segment.Cause switch
            {
                PowerPlanChangeCause.Rule => UiText.Text("PowerPlanView_SinceRule", "Since {0}, for {1}", from, segment.ProgramName),
                PowerPlanChangeCause.User => UiText.Text("PowerPlanView_SinceUser", "Since {0}, chosen by you", from),
                PowerPlanChangeCause.External => UiText.Text("PowerPlanView_SinceExternal", "Since {0}, changed outside ThreadPilot", from),
                PowerPlanChangeCause.NoRule => UiText.Text("PowerPlanView_SinceNoRule", "Since {0}, no rule", from),
                _ => UiText.Text("PowerPlanView_SinceOpened", "Since {0}, when ThreadPilot opened", from),
            };
        }

        private static string Past(PowerPlanSegment segment, DateTimeOffset end)
        {
            var from = Time(segment.Start);
            var to = Time(end);
            return segment.Cause switch
            {
                PowerPlanChangeCause.Rule => UiText.Text("PowerPlanView_PastRule", "From {0} to {1}, for {2}", from, to, segment.ProgramName),
                PowerPlanChangeCause.User => UiText.Text("PowerPlanView_PastUser", "From {0} to {1}, chosen by you", from, to),
                PowerPlanChangeCause.External => UiText.Text("PowerPlanView_PastExternal", "From {0} to {1}, changed outside ThreadPilot", from, to),
                PowerPlanChangeCause.NoRule => UiText.Text("PowerPlanView_PastNoRule", "From {0} to {1}, no rule", from, to),
                _ => UiText.Text("PowerPlanView_PastOpened", "From {0} to {1}, when ThreadPilot opened", from, to),
            };
        }

        private PlanTimelineSegment Describe(PowerPlanSegment segment) => new(
            segment.PlanGuid,
            segment.Start,
            segment.End,
            segment.PlanName + ". " + (segment.End is { } end ? Past(segment, end) : Since(segment)));

        private static string Time(DateTimeOffset at) => at.ToLocalTime().ToString("t", CultureInfo.CurrentCulture);

        private static string ProgramName(ProcessPowerPlanAssociation rule) => Path.GetFileNameWithoutExtension(rule.ExecutableName);

        private static bool Same(string? left, string? right) => string.Equals(left, right, StringComparison.OrdinalIgnoreCase);

        private static bool? PresetOf(PowerPlanModel plan)
        {
            foreach (var off in new[] { false, true })
            {
                if (Same(plan.Guid, AntiStutterPreset.GuidFor(off)) || Same(plan.Name, AntiStutterPreset.NameFor(off)))
                {
                    return off;
                }
            }

            return null;
        }

        private static string PresetDescription(bool cStatesOff) => cStatesOff
            ? UiText.Text("PowerPlanView_CreateCStatesOffTooltip", "CPU always at 100% (C-States off): more heat and power use.")
            : UiText.Text("PowerPlanView_AntiStutterShort", "CPU at 100%, no core at rest");

        [RelayCommand]
        private void AskDeletePowerPlan(PlanRow? row)
        {
            if (row == null)
            {
                return;
            }

            foreach (var other in this.Rows)
            {
                other.IsAsking = false;
            }

            var back = PowerPlanRuleSelection.Resolve(
                null,
                this.associations?.Configuration.DefaultPowerPlanGuid,
                this.monitor?.ReplacedPlan,
                this.ActivePowerPlan?.Guid).PlanGuid;
            row.Question = this.DeleteQuestion(row, back);
            row.IsAsking = true;
        }

        [RelayCommand]
        private void CancelDeletePowerPlan(PlanRow? row)
        {
            if (row != null)
            {
                row.IsAsking = false;
            }
        }

        // The rules are not changed by a deletion: the sentence says what that means.
        private string DeleteQuestion(PlanRow row, string? back)
        {
            var programs = string.Join(", ", (this.associations?.Configuration.Associations ?? [])
                .Where(rule => Same(rule.PowerPlanGuid, row.Guid))
                .Select(ProgramName));
            var isBack = Same(row.Guid, back);
            if (programs.Length > 0)
            {
                return isBack
                    ? UiText.Text(
                        "PowerPlanView_DeleteUsedAndReturn",
                        "Delete {0} from Windows? These programs ask for it: {1}. It is also the plan to return to: without it, their rules will no longer change the plan and the one in use stays. This can't be undone.",
                        row.Name,
                        programs)
                    : UiText.Text(
                        "PowerPlanView_DeleteUsed",
                        "Delete {0} from Windows? These programs ask for it: {1}. Their rules will no longer change the plan. This can't be undone.",
                        row.Name,
                        programs);
            }

            return isBack
                ? UiText.Text(
                    "PowerPlanView_DeleteReturn",
                    "Delete {0} from Windows? It is the plan to return to: without it, the one in use stays after the rules. This can't be undone.",
                    row.Name)
                : UiText.Text("Msg_PowerPlan_DeleteConfirm", "Delete the plan “{0}” from Windows? This can't be undone.", row.Name);
        }

        [RelayCommand]
        private void OpenRule(PlanProgram? program) => this.OpenRulesRequested?.Invoke(program?.RuleId);

        [RelayCommand]
        private void OpenRules() => this.OpenRulesRequested?.Invoke(null);

        [RelayCommand]
        private async Task LinkProgram(PlanLink? link)
        {
            var rule = this.associations?.Configuration.Associations.FirstOrDefault(r => r.Id == link?.RuleId);
            if (link == null || rule == null)
            {
                return;
            }

            var changed = rule.CreateSnapshot();
            changed.PowerPlanGuid = link.PlanGuid;
            changed.PowerPlanName = link.PlanName;
            changed.UpdatedAt = DateTime.UtcNow;
            if (await this.associations!.UpdateAssociationAsync(changed))
            {
                this.SetStatus(UiText.Text("PowerPlanView_Linked", "{0} now asks for {1}.", link.Program, link.PlanName), false);
                await this.LogUserActionAsync("PowerPlanLinked", UiText.Text("PowerPlanView_Linked", "{0} now asks for {1}.", link.Program, link.PlanName));
                this.UpdatePage();
            }
            else
            {
                await this.SetOperationFailedAsync(
                    UiText.Text("PowerPlanView_LinkFailed", "The rule of {0} could not be saved.", link.Program), "PowerPlanLinkFailed");
            }
        }

        [RelayCommand]
        private async Task EnableMonitoring()
        {
            if (this.monitor == null)
            {
                return;
            }

            try
            {
                await this.monitor.SetAutomationMonitoringEnabledAsync(true);
                this.UpdatePage();
            }
            catch (Exception ex)
            {
                await this.SetOperationFailedAsync(
                    UiText.Text("Msg_ProcessPowerPlanAssociation_ErrorStartingAutomationMonitoring", "Error starting automation monitoring: {0}", ex.Message),
                    "AutomationMonitoringFailed");
            }
        }

        [RelayCommand]
        private void SelectPowerMode(PowerModeChoice? choice)
        {
            if (choice == null || this.powerModes == null)
            {
                return;
            }

            var option = this.PowerModeOptions.Find(o => o.Guid == choice.Mode.ToString("D"));
            if (option != this.SelectedPowerMode)
            {
                this.SelectedPowerMode = option;
            }
            else
            {
                // The mode a rule imposes, now chosen by the user too: it is no longer given back when the rule ends.
                this.OnSelectedPowerModeChanged(option);
            }

            this.ReadPowerMode();
        }

        private void UpdateModeRows()
        {
            var status = this.powerModes!.GetStatus();
            var effective = this.powerModes.GetCurrent();
            var mine = status?.OwnReplacedByRule ?? effective;
            var options = this.PowerModeOptions;
            Sync(this.ModeChoices, options, choice => choice.Mode.ToString("D"), option => option.Guid!, option => new PowerModeChoice(Guid.Parse(option.Guid!)), (choice, option) =>
            {
                choice.Name = option.Name;
                choice.IsMine = choice.Mode == mine;
                choice.IsEffective = choice.Mode == effective;
                choice.Status = choice.IsEffective ? UiText.Text("PowerPlanView_InUse", "In use")
                    : choice.IsMine ? UiText.Text("PowerPlanView_ModeYours", "Your choice")
                    : string.Empty;
            });

            if (status == null)
            {
                return;
            }

            var plugged = UiText.Text("PowerPlanView_PluggedIn", "Plugged in");
            var battery = UiText.Text("PowerPlanView_OnBattery", "On battery");
            var other = status.OnBattery ? status.PluggedIn : status.Battery;
            this.HasBattery = status.HasBattery;
            this.SourceInUse = status.OnBattery ? battery : plugged;
            this.OtherSource = status.OnBattery ? plugged : battery;
            this.OtherModeName = options.Find(o => o.Guid == other.ToString("D"))?.Name ?? string.Empty;
            this.OtherModeHint = status.OnBattery
                ? UiText.Text("PowerPlanView_ChangeWhenPlugged", "You can change it when plugged in")
                : UiText.Text("PowerPlanView_ChangeOnBattery", "You can change it on battery");
            var own = options.Find(o => o.Guid == status.OwnReplacedByRule?.ToString("D"))?.Name;
            var program = this.monitor?.LastDecision?.ProgramName;
            this.ModeRequest = own == null ? string.Empty
                : program == null ? UiText.Text("PowerPlanView_ModeAskedByRule", "A rule asks for it. Yours: {0}", own)
                : UiText.Text("PowerPlanView_ModeAskedBy", "{0} asks for it. Yours: {1}", program, own);
        }

        /// <summary>The rows of <paramref name="items"/>, in their order, keeping the ones already on screen.</summary>
        private static void Sync<TRow, TItem>(
            ObservableCollection<TRow> rows,
            IReadOnlyList<TItem> items,
            Func<TRow, string> rowKey,
            Func<TItem, string> itemKey,
            Func<TItem, TRow> create,
            Action<TRow, TItem> update)
        {
            var wanted = items.Select(itemKey).ToHashSet(StringComparer.OrdinalIgnoreCase);
            for (var i = rows.Count - 1; i >= 0; i--)
            {
                if (!wanted.Contains(rowKey(rows[i])))
                {
                    rows.RemoveAt(i);
                }
            }

            for (var i = 0; i < items.Count; i++)
            {
                var key = itemKey(items[i]);
                var at = i;
                while (at < rows.Count && !Same(rowKey(rows[at]), key))
                {
                    at++;
                }

                if (at == rows.Count)
                {
                    rows.Insert(i, create(items[i]));
                }
                else if (at != i)
                {
                    rows.Move(at, i);
                }

                update(rows[i], items[i]);
            }
        }
    }
}
