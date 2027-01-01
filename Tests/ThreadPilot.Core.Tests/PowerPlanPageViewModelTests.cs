/*
 * ThreadPilot - the Power plans page: who asks for each plan, since when, and what would happen.
 */
namespace ThreadPilot.Core.Tests
{
    using System.Collections.ObjectModel;
    using System.Globalization;
    using Microsoft.Extensions.Logging.Abstractions;
    using Moq;
    using ThreadPilot.Models;
    using ThreadPilot.Services;
    using ThreadPilot.ViewModels;

    public sealed class PowerPlanPageViewModelTests
    {
        private const string Balanced = "381b4222-f694-41f0-9685-ff5bb260df2e";
        private const string High = "8c5e7fda-e8bf-4a96-9a85-a6e23a8c635c";
        private const string Turbo = "c0ffee00-1111-4222-8333-444455556666";
        private const string Night = "c0ffee00-2222-4222-8333-444455556666";

        [Fact]
        public async Task Rows_ShowWhoAsksForEachPlan_AndWhoDecides()
        {
            var page = await Page.OpenAsync();

            var turbo = page.Row(Turbo);
            var program = Assert.Single(turbo.Programs);
            Assert.Equal(("game", true, true), (program.Name, program.IsOpen, program.Decides));
            Assert.Equal("game, decides now. Open the rule", program.AccessibleName);
            Assert.True(turbo.IsActive);
            Assert.Equal("In use", turbo.Note);

            var editor = Assert.Single(page.Row(High).Programs);
            Assert.Equal((true, false), (editor.IsOpen, editor.Decides));
            var backup = Assert.Single(page.Row(Night).Programs);
            Assert.Equal((false, false, "backup, closed. Open the rule"), (backup.IsOpen, backup.Decides, backup.AccessibleName));
            Assert.Equal("Returns when no rule decides", page.Row(Balanced).Note);
        }

        [Fact]
        public async Task Rows_WithMoreThanTwoPrograms_ShowOneAndCountTheOthers()
        {
            var page = await Page.OpenAsync(rules => rules.AddRange(new[] { Rule("b", 0, Turbo), Rule("c", 0, Turbo) }));

            var turbo = page.Row(Turbo);

            Assert.Equal("game", Assert.Single(turbo.Programs).Name);
            Assert.Equal("Others: 2", turbo.MoreText);
        }

        [Fact]
        public async Task Rows_AreKeptAcrossUpdates_SoTheFocusedControlStays()
        {
            var page = await Page.OpenAsync();
            var row = page.Row(Turbo);
            var program = row.Programs[0];

            page.Running.Remove("game");
            page.ViewModel.UpdatePage();

            Assert.Same(row, page.Row(Turbo));
            Assert.Same(program, page.Row(Turbo).Programs[0]);
            Assert.False(program.IsOpen);
        }

        [Fact]
        public async Task Headline_SaysSinceWhenAndForWhom_AndWhatClosingWouldDo()
        {
            var page = await Page.OpenAsync();

            Assert.Equal($"Since {page.Time(30)}, for game", page.ViewModel.Headline);
            Assert.Equal("If you close it: High performance, for editor", page.ViewModel.Detail);
            Assert.Equal(High, page.ViewModel.ForecastPlanGuid);
        }

        [Theory]
        [InlineData(PowerPlanChangeCause.User, "Since {0}, chosen by you")]
        [InlineData(PowerPlanChangeCause.External, "Since {0}, changed outside ThreadPilot")]
        [InlineData(PowerPlanChangeCause.NoRule, "Since {0}, no rule")]
        [InlineData(PowerPlanChangeCause.Opened, "Since {0}, when ThreadPilot opened")]
        public async Task Headline_NamesTheCause(PowerPlanChangeCause cause, string expected)
        {
            var page = await Page.OpenAsync();
            page.Segments[^1] = page.Segments[^1] with { Cause = cause, ProgramName = null, AssociationId = null };

            page.ViewModel.UpdatePage();

            Assert.Equal(string.Format(CultureInfo.CurrentCulture, expected, page.Time(30)), page.ViewModel.Headline);
        }

        [Fact]
        public async Task APlanChosenByHand_HasNoProgramDeciding()
        {
            var page = await Page.OpenAsync();
            page.Segments[^1] = page.Segments[^1] with { Cause = PowerPlanChangeCause.User, ProgramName = null, AssociationId = null };

            page.ViewModel.UpdatePage();

            Assert.False(page.Row(Turbo).Programs[0].Decides);
            Assert.Equal("It stays until you open or close one of these programs, or change a rule", page.ViewModel.Detail);
            Assert.Null(page.ViewModel.ForecastPlanGuid);
        }

        [Fact]
        public async Task PointingAtAProgram_TellsWhatItWouldDo_AndLeavingItGoesBack()
        {
            var page = await Page.OpenAsync();

            page.ViewModel.PointedRuleId = "backup";
            Assert.Equal("If you open backup the plan does not change, game decides", page.ViewModel.Detail);

            page.ViewModel.PointedRuleId = null;
            Assert.Equal("If you close it: High performance, for editor", page.ViewModel.Detail);
        }

        [Fact]
        public async Task PointingAtAPastSegment_SaysItsPlanTimesAndCause()
        {
            var page = await Page.OpenAsync();

            page.ViewModel.PointedSegment = 0;

            Assert.Equal("Balanced", page.ViewModel.Headline);
            Assert.Equal($"From {page.Time(0)} to {page.Time(30)}, when ThreadPilot opened", page.ViewModel.Detail);
            Assert.True(page.ViewModel.IsShowingPast);
            Assert.Null(page.ViewModel.ForecastPlanGuid);
        }

        [Fact]
        public async Task WithMonitoringOff_ItSaysSo_AndCanTurnItOn()
        {
            var page = await Page.OpenAsync();
            page.Monitor.SetupGet(service => service.IsRunning).Returns(false);

            page.ViewModel.UpdatePage();
            Assert.Equal("Monitoring is off: the plan stays as it is until you change it.", page.ViewModel.Detail);
            Assert.True(page.ViewModel.CanResumeMonitoring);
            Assert.False(page.Row(Turbo).Programs[0].Decides);

            await page.ViewModel.EnableMonitoringCommand.ExecuteAsync(null);
            page.Monitor.Verify(service => service.SetAutomationMonitoringEnabledAsync(true), Times.Once);
        }

        [Fact]
        public async Task Summary_CountsThePlansAndTheChanges()
        {
            var page = await Page.OpenAsync();

            Assert.Equal("Plans: 4 · Changes since ThreadPilot opened: 1", page.ViewModel.PageSummary);
        }

        [Fact]
        public async Task AskingToDelete_SaysWhoWillBeLeftWithoutAPlan_AndDeletesNothing()
        {
            var page = await Page.OpenAsync();

            page.ViewModel.AskDeletePowerPlanCommand.Execute(page.Row(High));

            Assert.True(page.Row(High).IsAsking);
            Assert.Equal(
                "Delete High performance from Windows? These programs ask for it: editor. Their rules will no longer change the plan. This can't be undone.",
                page.Row(High).Question);
            page.Plans.Verify(service => service.DeletePowerPlanAsync(It.IsAny<string>()), Times.Never);

            page.ViewModel.CancelDeletePowerPlanCommand.Execute(page.Row(High));
            Assert.False(page.Row(High).IsAsking);
        }

        [Fact]
        public async Task AskingToDeleteThePlanToReturnTo_SaysWhatStaysInItsPlace()
        {
            var page = await Page.OpenAsync();

            page.ViewModel.AskDeletePowerPlanCommand.Execute(page.Row(Balanced));

            Assert.Contains("It is the plan to return to", page.Row(Balanced).Question, StringComparison.Ordinal);
        }

        [Fact]
        public async Task AskingAboutAnotherPlan_ClosesThePreviousQuestion()
        {
            var page = await Page.OpenAsync();

            page.ViewModel.AskDeletePowerPlanCommand.Execute(page.Row(High));
            page.ViewModel.AskDeletePowerPlanCommand.Execute(page.Row(Night));

            Assert.False(page.Row(High).IsAsking);
            Assert.True(page.Row(Night).IsAsking);
        }

        [Fact]
        public async Task ADeletedPlanStaysInTheHistory_OnARowOfItsOwn()
        {
            var page = await Page.OpenAsync();
            page.Listed.RemoveAll(plan => plan.Guid == Balanced);

            await page.ViewModel.RefreshPowerPlansCommand.ExecuteAsync(null);

            var lost = page.ViewModel.Rows[^1];
            Assert.True(lost.IsLost);
            Assert.Equal("Balanced", lost.Note);
            Assert.True(lost.Owns(Balanced));
            Assert.Equal("Plans: 3 · Changes since ThreadPilot opened: 1", page.ViewModel.PageSummary);
        }

        [Fact]
        public async Task OpeningARule_AsksTheWindowForThatRule()
        {
            var page = await Page.OpenAsync();
            var asked = new List<string?>();
            page.ViewModel.OpenRulesRequested += asked.Add;

            page.ViewModel.OpenRuleCommand.Execute(page.Row(Night).Programs[0]);
            page.ViewModel.OpenRulesCommand.Execute(null);

            Assert.Equal(new[] { "backup", null }, asked);
        }

        [Fact]
        public async Task LinkingAProgram_MovesItsRuleToThatPlan_WithoutTouchingTheRestOfIt()
        {
            var page = await Page.OpenAsync();
            var link = Assert.Single(page.Row(Night).LinkChoices, choice => choice.RuleId == "editor");
            Assert.Equal("High performance", link.CurrentPlan);

            await page.ViewModel.LinkProgramCommand.ExecuteAsync(link);

            page.Associations.Verify(
                service => service.UpdateAssociationAsync(It.Is<ProcessPowerPlanAssociation>(rule =>
                    rule.Id == "editor" && rule.PowerPlanGuid == Night && rule.PowerPlanName == "Night" && rule.Priority == 2)),
                Times.Once);
            Assert.Equal(High, page.Rules[1].PowerPlanGuid); // the stored rule is only changed by the service
        }

        [Fact]
        public async Task TheAntiStutterPlans_AreOfferedOnlyWhenMissing()
        {
            var page = await Page.OpenAsync();
            Assert.Equal(new[] { AntiStutterPreset.PlanName, AntiStutterPreset.CStatesOffPlanName, "Quiet" }, page.ViewModel.Additions.Select(a => a.Name));

            page.Listed.Add(new PowerPlanModel { Guid = AntiStutterPreset.GuidFor(false), Name = AntiStutterPreset.PlanName });
            await page.ViewModel.RefreshPowerPlansCommand.ExecuteAsync(null);

            Assert.Equal(new[] { AntiStutterPreset.CStatesOffPlanName, "Quiet" }, page.ViewModel.Additions.Select(a => a.Name));
            var row = page.Row(AntiStutterPreset.GuidFor(false));
            Assert.Equal(false, row.PresetCStatesOff);
        }

        [Fact]
        public async Task PowerMode_ShowsBothSources_AndWhoImposesTheModeInUse()
        {
            var page = await Page.OpenAsync(mode: new PowerModeStatus(
                true, false, PowerModeService.BestPerformance, PowerModeService.BestEfficiency, PowerModeService.Balanced));

            var view = page.ViewModel;
            Assert.True(view.HasBattery);
            Assert.Equal(("Plugged in", "On battery", "Best power efficiency"), (view.SourceInUse, view.OtherSource, view.OtherModeName));
            Assert.Equal("game asks for it. Yours: Balanced", view.ModeRequest);
            Assert.Equal(new[] { false, false, true }, view.ModeChoices.Select(choice => choice.IsEffective));
            Assert.Equal(new[] { false, true, false }, view.ModeChoices.Select(choice => choice.IsMine));
        }

        [Fact]
        public async Task PowerMode_ChoosingTheModeARuleImposes_MakesItTheUsersOwn()
        {
            var page = await Page.OpenAsync(mode: new PowerModeStatus(
                false, false, PowerModeService.BestPerformance, PowerModeService.Balanced, PowerModeService.Balanced));

            page.ViewModel.SelectPowerModeCommand.Execute(page.ViewModel.ModeChoices[2]);

            page.Modes.Verify(service => service.Select(PowerModeService.BestPerformance), Times.Once);
        }

        private static ProcessPowerPlanAssociation Rule(string program, int priority, string plan) =>
            new(program + ".exe", plan, plan) { Priority = priority, Id = program };

        [Fact]
        public async Task TheSentence_WithTheNextPlanDeleted_SaysThePlanStays_AndDrawsNoNextStretch()
        {
            var page = await Page.OpenAsync(rules => rules[1] = Rule("editor", 2, "00000000-0000-0000-0000-00000000dead"));

            Assert.Equal("If you close game, the plan does not change: the one it would use no longer exists", page.ViewModel.Detail);
            Assert.Null(page.ViewModel.ForecastPlanGuid);
        }

        [Fact]
        public async Task ARowWithThreeRules_ShowsTheOneDecidingNow_AndKeepsTheOthersByPrecedence()
        {
            var page = await Page.OpenAsync(rules => rules.AddRange([Rule("tool", 9, Turbo), Rule("zz", 0, Turbo)]));
            var row = page.Row(Turbo);

            Assert.Equal("game", Assert.Single(row.Programs).Name);
            Assert.Equal("Others: 2", row.MoreText);
            Assert.Equal(["tool", "zz"], row.Others.Select(program => program.Name));
            Assert.Equal("tool, closed. Open the rule", row.Others[0].AccessibleName);
        }

        [Theory]
        [InlineData(false, "What the Anti-stutter plan does.", AntiStutterPreset.PlanName)]
        [InlineData(true, "What the plan without C-States does.", AntiStutterPreset.CStatesOffPlanName)]
        public void EachPreset_ExplainsItself(bool cStatesOff, string message, string title)
        {
            (string, string)? shown = null;
            var viewModel = new PowerPlanViewModel(NullLogger<PowerPlanViewModel>.Instance, new Mock<IPowerPlanService>().Object)
            {
                ShowInfo = (text, name) => shown = (text, name),
            };

            viewModel.ShowAntiStutterInfoCommand.Execute(cStatesOff);

            Assert.Equal((message, title), shown);
        }

        private sealed class Page
        {
            private readonly DateTimeOffset start = new(2027, 1, 1, 12, 0, 0, TimeSpan.Zero);

            public Mock<IPowerPlanService> Plans { get; } = new();

            public Mock<IProcessMonitorManagerService> Monitor { get; } = new();

            public Mock<IProcessPowerPlanAssociationService> Associations { get; } = new();

            public Mock<IPowerModeService> Modes { get; } = new();

            public List<PowerPlanModel> Listed { get; } =
            [
                new() { Guid = Balanced, Name = "Balanced" },
                new() { Guid = High, Name = "High performance" },
                new() { Guid = Turbo, Name = "Turbo", IsActive = true },
                new() { Guid = Night, Name = "Night" },
            ];

            public List<ProcessPowerPlanAssociation> Rules { get; } =
            [
                Rule("game", 3, Turbo),
                Rule("editor", 2, High),
                Rule("backup", 1, Night),
            ];

            public FakeRunning Running { get; } = new("game", "editor");

            public List<PowerPlanSegment> Segments { get; } = [];

            public PowerPlanViewModel ViewModel { get; private set; } = null!;

            public static async Task<Page> OpenAsync(Action<List<ProcessPowerPlanAssociation>>? change = null, PowerModeStatus? mode = null)
            {
                var page = new Page();
                change?.Invoke(page.Rules);
                page.Segments.Add(new PowerPlanSegment(
                    Balanced, "Balanced", page.start, page.start.AddMinutes(30), PowerPlanChangeCause.Opened, null, null));
                page.Segments.Add(new PowerPlanSegment(
                    Turbo, "Turbo", page.start.AddMinutes(30), null, PowerPlanChangeCause.Rule, "game", "game"));

                page.Plans.Setup(service => service.GetPowerPlansAsync()).ReturnsAsync(() => new ObservableCollection<PowerPlanModel>(
                    page.Listed.Select(plan => new PowerPlanModel { Guid = plan.Guid, Name = plan.Name, IsActive = plan.IsActive })));
                page.Plans.Setup(service => service.GetCustomPowerPlansAsync()).ReturnsAsync(() => new ObservableCollection<PowerPlanModel>
                {
                    new() { Name = "Quiet", FilePath = @"C:\Plans\Quiet.pow" },
                });
                page.Monitor.SetupGet(service => service.IsRunning).Returns(true);
                page.Associations.SetupGet(service => service.Configuration).Returns(() =>
                    new ProcessMonitorConfiguration { Associations = page.Rules, DefaultPowerPlanGuid = Balanced });
                page.Associations.Setup(service => service.UpdateAssociationAsync(It.IsAny<ProcessPowerPlanAssociation>())).ReturnsAsync(true);

                var timeline = new Mock<IPowerPlanTimeline>();
                timeline.SetupGet(service => service.Segments).Returns(() => page.Segments.ToArray());

                if (mode != null)
                {
                    page.Modes.SetupGet(service => service.IsSupported).Returns(true);
                    page.Modes.Setup(service => service.GetStatus()).Returns(mode);
                    page.Modes.Setup(service => service.GetCurrent()).Returns(mode.PluggedIn);
                    page.Modes.Setup(service => service.Select(It.IsAny<Guid>())).Returns(true);
                    page.Monitor.SetupGet(service => service.LastDecision).Returns(new PowerPlanDecision("game", "game"));
                }

                // The clock starts at 12:00 like the history: "now" is a quarter of an hour into the second stretch.
                var clock = new ManualTimeProvider();
                clock.Advance(TimeSpan.FromMinutes(45));
                page.ViewModel = new PowerPlanViewModel(
                    NullLogger<PowerPlanViewModel>.Instance,
                    page.Plans.Object,
                    powerModes: page.Modes.Object,
                    timeline: timeline.Object,
                    runningPrograms: page.Running,
                    associations: page.Associations.Object,
                    monitor: page.Monitor.Object,
                    timeProvider: clock);
                await page.ViewModel.RefreshPowerPlansCommand.ExecuteAsync(null);
                return page;
            }

            public PlanRow Row(string guid) => this.ViewModel.Rows.Single(row => row.Guid == guid);

            public string Time(int minutes) => this.start.AddMinutes(minutes).ToLocalTime().ToString("t", CultureInfo.CurrentCulture);
        }

        private sealed class FakeRunning : IRunningPrograms
        {
            private readonly List<string> names;

            public FakeRunning(params string[] names) => this.names = names.ToList();

            public IReadOnlyList<ProcessModel> Running =>
                this.names.Select((name, i) => new ProcessModel { ProcessId = i + 1, Name = name }).ToList();

            public event EventHandler? Changed
            {
                add { }
                remove { }
            }

            public Task RefreshAsync() => Task.CompletedTask;

            public void Remove(string name) => this.names.Remove(name);
        }
    }
}
