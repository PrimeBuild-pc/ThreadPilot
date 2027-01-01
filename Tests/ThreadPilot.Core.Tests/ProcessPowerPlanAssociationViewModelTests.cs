namespace ThreadPilot.Core.Tests
{
    using System.Collections.ObjectModel;
    using System.Diagnostics;
    using Microsoft.Extensions.Logging.Abstractions;
    using Moq;
    using ThreadPilot.Models;
    using ThreadPilot.Services;
    using ThreadPilot.ViewModels;

    public sealed class ProcessPowerPlanAssociationViewModelTests
    {
        private static readonly CoreMask Games = new() { Id = "set", Name = "Games", BoolMask = new ObservableCollection<bool>([true, true, false, false]) };

        [Fact]
        public async Task Rows_AreSplitIntoPlanRulesByPrecedence_AndRulesForOneProgram()
        {
            var page = new Page(
                [Plan("low", "b.exe", 1), Plan("high", "a.exe", 9)],
                [Rule("r1", "a", priority: ProcessPriorityClass.High), Rule("r2", "zeta"), Rule("r3", "alpha")]);

            await page.ViewModel.InitializeAsync();

            Assert.Equal(["a", "b"], page.ViewModel.PlanRows.Select(row => row.Name));
            Assert.Equal([1, 2], page.ViewModel.PlanRows.Select(row => row.Position));
            Assert.Equal(["alpha", "zeta"], page.ViewModel.OtherRows.Select(row => row.Name));
            page.Running.Verify(running => running.RefreshAsync(), Times.Once);
        }

        [Fact]
        public async Task TheRowsSayWhichPlanIsDeciding_AndWhichIsNext()
        {
            var page = new Page([Plan("one", "a.exe", 2), Plan("two", "b.exe", 1), Plan("three", "c.exe", 0)], []);
            page.Open("a", "b");
            page.Segment(PowerPlanChangeCause.Rule, "one");

            await page.ViewModel.InitializeAsync();

            var rows = page.ViewModel.PlanRows;
            Assert.Equal(["Deciding now", "Open, next in line", string.Empty], rows.Select(row => row.PlanCaption));
            Assert.True(rows[0].IsDeciding);
            Assert.True(rows[0].IsLive);
            Assert.False(rows[2].IsLive);
            Assert.Equal("Not open", rows[2].StateText);
        }

        // The state of the rule does not push its power mode off the row: both are read.
        [Fact]
        public async Task TheDecidingRow_AlsoSaysItsPowerMode()
        {
            var rule = Plan("one", "a.exe", 2);
            rule.PowerModeGuid = PowerModeService.BestPerformance.ToString("D");
            var page = new Page([rule], []);
            page.Open("a");
            page.Segment(PowerPlanChangeCause.Rule, "one");

            await page.ViewModel.InitializeAsync();

            var row = page.ViewModel.PlanRows[0];
            Assert.Equal("Deciding now", row.PlanCaption);
            Assert.NotEmpty(row.ModeCaption);
        }

        // A plain property leaves "More options" closed on screen: the page must hear of it.
        [Fact]
        public async Task OpeningTheMoreOptions_TellsThePage()
        {
            var page = new Page([Plan("one", "a.exe", 2)], []);
            await page.ViewModel.InitializeAsync();
            var row = page.ViewModel.PlanRows[0];
            var changed = new List<string?>();
            row.PropertyChanged += (_, e) => changed.Add(e.PropertyName);

            row.IsMoreOpen = true;

            Assert.Contains(nameof(row.IsMoreOpen), changed);
        }

        // The page could forget the chosen file before it was rebuilt: the program is then matched by its name.
        [Fact]
        public async Task RemovingThePath_LeavesARuleThatMatchesByName()
        {
            var rule = Plan("one", "a.exe", 2);
            rule.ExecutablePath = @"C:\Games\a.exe";
            rule.MatchByPath = true;
            var page = new Page([rule], []);
            await page.ViewModel.InitializeAsync();
            var row = page.ViewModel.PlanRows[0];

            row.ClearPath();
            await page.ViewModel.SaveRowCommand.ExecuteAsync(row);

            Assert.False(row.HasPath);
            Assert.Empty(page.Plans.Rules[0].ExecutablePath);
            Assert.False(page.Plans.Rules[0].MatchByPath);
        }

        [Theory]
        [InlineData(PowerPlanChangeCause.User)]
        [InlineData(PowerPlanChangeCause.External)]
        public async Task APlanChosenByHand_MeansNoRuleIsDeciding(PowerPlanChangeCause cause)
        {
            var page = new Page([Plan("one", "a.exe", 2)], []);
            page.Open("a");
            page.Segment(PowerPlanChangeCause.Rule, "one");
            page.Segment(cause, null);

            await page.ViewModel.InitializeAsync();

            Assert.False(page.ViewModel.PlanRows[0].IsDeciding);
            Assert.Equal("Open", page.ViewModel.PlanRows[0].PlanCaption);
            Assert.Contains("chose", page.ViewModel.Summary, StringComparison.Ordinal);
        }

        [Fact]
        public async Task TheRowsFollowTheOpenPrograms_WithoutBeingBuiltAgain()
        {
            var page = new Page([Plan("one", "a.exe", 2)], [Rule("r1", "b")]);
            await page.ViewModel.InitializeAsync();
            var plan = page.ViewModel.PlanRows[0];
            var other = page.ViewModel.OtherRows[0];
            page.ViewModel.ToggleOpenCommand.Execute(plan);

            page.Open("a", "b");
            page.Running.Raise(running => running.Changed += null, EventArgs.Empty);
            await page.ViewModel.ReloadAsync();

            Assert.Same(plan, page.ViewModel.PlanRows[0]);
            Assert.Same(other, page.ViewModel.OtherRows[0]);
            Assert.True(plan.IsOpen);
            Assert.True(plan.IsRunning);
            Assert.True(other.IsRunning);
        }

        [Fact]
        public async Task OnlyOneRowIsOpen_AndItsDraftStaysWhenItCloses()
        {
            var page = new Page([Plan("one", "a.exe", 2)], [Rule("r1", "b")]);
            await page.ViewModel.InitializeAsync();
            var plan = page.ViewModel.PlanRows[0];
            var other = page.ViewModel.OtherRows[0];

            page.ViewModel.ToggleOpenCommand.Execute(plan);
            plan.Edit(values => values with { Note = "typed" });
            page.ViewModel.ToggleOpenCommand.Execute(other);
            await page.ViewModel.ReloadAsync();

            Assert.False(plan.IsOpen);
            Assert.True(other.IsOpen);
            Assert.True(plan.IsDirty);
            Assert.Equal("typed", plan.Draft.Note);
            Assert.True(page.ViewModel.HasDrafts);
        }

        [Fact]
        public async Task AChangeFromElsewhere_KeepsWhatWasTyped_AndTakesTheRest()
        {
            var page = new Page([Plan("one", "a.exe", 2)], []);
            await page.ViewModel.InitializeAsync();
            var row = page.ViewModel.PlanRows[0];
            row.Edit(values => values with { Note = "typed" });

            page.Plans.Rules[0].PowerPlanGuid = "plan-2";
            await page.ViewModel.ReloadAsync();

            Assert.Same(row, page.ViewModel.PlanRows[0]);
            Assert.Equal("typed", row.Draft.Note);
            Assert.Equal("plan-2", row.Draft.PlanGuid);
        }

        // The command line writes the rules while the page is open.
        [Fact]
        public async Task ARuleFileChangedFromOutside_IsReadAgain_AndADraftIsWarned()
        {
            var page = new Page([], [Rule("r1", "b", priority: ProcessPriorityClass.High)]);
            await page.ViewModel.InitializeAsync();
            var row = page.ViewModel.OtherRows[0];
            row.Edit(values => values with { Note = "typed" });

            page.Store.Rules = [page.Store.Rules[0] with { IsEnabled = false }, Rule("r2", "c")];
            page.Store.RaiseChanged();
            await page.ViewModel.ReloadAsync();

            Assert.Equal(2, page.ViewModel.OtherRows.Count);
            Assert.Same(row, page.ViewModel.OtherRows[0]);
            Assert.False(row.IsOn);
            Assert.Equal("typed", row.Draft.Note);
            Assert.Contains("command line", page.ViewModel.StatusMessage, StringComparison.Ordinal);
        }

        [Fact]
        public async Task Cancel_PutsTheSavedValuesBack()
        {
            var page = new Page([], [Rule("r1", "b", priority: ProcessPriorityClass.High)]);
            await page.ViewModel.InitializeAsync();
            var row = page.ViewModel.OtherRows[0];

            row.Edit(values => values with { Priority = ProcessPriorityClass.Idle });
            page.ViewModel.CancelRowCommand.Execute(row);

            Assert.False(row.IsDirty);
            Assert.Equal(ProcessPriorityClass.High, row.Draft.Priority);
        }

        [Fact]
        public async Task Save_WritesBothFiles()
        {
            var page = new Page([Plan("one", "a.exe", 2)], [Rule("r1", "a", priority: ProcessPriorityClass.High)]);
            await page.ViewModel.InitializeAsync();
            var row = page.ViewModel.PlanRows[0];

            row.Edit(values => values with { PlanGuid = "plan-2", Cores = [2, 3], Note = "typed" });
            await page.ViewModel.SaveRowCommand.ExecuteAsync(row);

            Assert.False(page.ViewModel.HasError, page.ViewModel.ErrorMessage);
            Assert.Equal("plan-2", page.Plans.Rules[0].PowerPlanGuid);
            Assert.Equal("typed", page.Plans.Rules[0].Description);
            var rule = Assert.Single(page.Store.Rules);
            Assert.True(rule.ApplyAffinityOnStart);
            Assert.Equal([2, 3], RuleValues.From(new RuleRowData(null, rule), []).Cores!);
            Assert.False(row.IsDirty);
            Assert.Same(row, page.ViewModel.PlanRows[0]);
        }

        [Fact]
        public async Task Save_CanRemoveTheCoresOfARule()
        {
            var page = new Page([], [Rule("r1", "b", cores: [0, 1], priority: ProcessPriorityClass.High)]);
            await page.ViewModel.InitializeAsync();
            var row = page.ViewModel.OtherRows[0];

            row.Edit(values => values with { Cores = null });
            await page.ViewModel.SaveRowCommand.ExecuteAsync(row);

            var rule = Assert.Single(page.Store.Rules);
            Assert.False(rule.ApplyAffinityOnStart);
            Assert.Null(rule.CpuSelection);
            Assert.Null(rule.LegacyAffinityMask);
        }

        [Fact]
        public async Task ARefusedSave_KeepsTheDraft_AndShowsAnError()
        {
            var page = new Page([Plan("one", "a.exe", 2)], [Rule("r1", "a")]);
            await page.ViewModel.InitializeAsync();
            var row = page.ViewModel.PlanRows[0];

            row.Edit(values => values with { PlanGuid = "plan-2", Priority = ProcessPriorityClass.RealTime, Timing = PriorityTiming.ByWindows });
            await page.ViewModel.SaveRowCommand.ExecuteAsync(row);

            Assert.True(page.ViewModel.HasError);
            Assert.True(row.IsDirty);
            Assert.Equal("plan-1", page.Plans.Rules[0].PowerPlanGuid);
        }

        [Fact]
        public async Task TheSwitch_SavesAtOnce_InBothFiles_AndLeavesTheDraft()
        {
            var page = new Page([Plan("one", "a.exe", 2)], [Rule("r1", "a", priority: ProcessPriorityClass.High)]);
            await page.ViewModel.InitializeAsync();
            var row = page.ViewModel.PlanRows[0];
            row.Edit(values => values with { Note = "typed" });

            await page.ViewModel.ToggleRowCommand.ExecuteAsync(row);

            Assert.False(page.Plans.Rules[0].IsEnabled);
            Assert.False(page.Store.Rules[0].IsEnabled);
            Assert.NotEqual("typed", page.Plans.Rules[0].Description);
            Assert.Equal("typed", row.Draft.Note);
            Assert.False(row.IsOn);
            Assert.Equal("Off", row.StateText);
        }

        [Fact]
        public async Task ARefusedSwitch_StaysAsItWas()
        {
            var page = new Page([Plan("one", "a.exe", 2)], []);
            page.Plans.Mock.Setup(service => service.UpdateAssociationAsync(It.IsAny<ProcessPowerPlanAssociation>())).ReturnsAsync(false);
            await page.ViewModel.InitializeAsync();
            var row = page.ViewModel.PlanRows[0];

            await page.ViewModel.ToggleRowCommand.ExecuteAsync(row);

            Assert.True(row.IsOn);
            Assert.True(page.ViewModel.HasError);
        }

        [Fact]
        public async Task Moving_GivesTheServiceTheNewOrder_AtOnce()
        {
            var page = new Page([Plan("one", "a.exe", 3), Plan("two", "b.exe", 2), Plan("three", "c.exe", 1)], []);
            IReadOnlyList<string>? order = null;
            page.Plans.Mock.Setup(service => service.ReorderAsync(It.IsAny<IReadOnlyList<string>>()))
                .Callback((IReadOnlyList<string> ids) => order = ids).ReturnsAsync(true);
            await page.ViewModel.InitializeAsync();

            await page.ViewModel.MoveUpCommand.ExecuteAsync(page.ViewModel.PlanRows[2]);
            Assert.Equal(["one", "three", "two"], order!);

            await page.ViewModel.MoveToTopCommand.ExecuteAsync(page.ViewModel.PlanRows.Single(row => row.Name == "c"));
            Assert.Equal("three", order![0]);
        }

        [Fact]
        public async Task TheOpenRowSaysWhyThePlanStays_AndCanGoAbove()
        {
            var page = new Page([Plan("one", "a.exe", 3), Plan("two", "b.exe", 2)], []);
            IReadOnlyList<string>? order = null;
            page.Plans.Mock.Setup(service => service.ReorderAsync(It.IsAny<IReadOnlyList<string>>()))
                .Callback((IReadOnlyList<string> ids) => order = ids).ReturnsAsync(true);
            page.Open("a", "b");
            await page.ViewModel.InitializeAsync();
            var row = page.ViewModel.PlanRows[1];
            page.ViewModel.ToggleOpenCommand.Execute(row);

            Assert.Equal("a", row.Blocker);
            await page.ViewModel.MoveAboveBlockerCommand.ExecuteAsync(row);

            Assert.Equal(["two", "one"], order!);
        }

        [Fact]
        public async Task Delete_RemovesBothRules_AndUndoPutsThemBack()
        {
            var page = new Page([Plan("one", "a.exe", 2)], [Rule("r1", "a", priority: ProcessPriorityClass.High)]);
            await page.ViewModel.InitializeAsync();

            await page.ViewModel.DeleteRowCommand.ExecuteAsync(page.ViewModel.PlanRows[0]);

            Assert.Empty(page.Plans.Rules);
            Assert.Empty(page.Store.Rules);
            Assert.Empty(page.ViewModel.PlanRows);
            Assert.Contains("a", page.ViewModel.UndoText, StringComparison.Ordinal);

            await page.ViewModel.UndoDeleteCommand.ExecuteAsync(null);

            Assert.Equal("one", Assert.Single(page.Plans.Rules).Id);
            Assert.Equal("r1", Assert.Single(page.Store.Rules).Id);
            Assert.Single(page.ViewModel.PlanRows);
            Assert.Empty(page.ViewModel.UndoText);
        }

        [Fact]
        public async Task ANewProgram_IsADraftUntilSaved()
        {
            var page = new Page([], []);
            await page.ViewModel.InitializeAsync();

            page.ViewModel.AddProgram("game.exe", string.Empty);
            var row = Assert.Single(page.ViewModel.OtherRows);
            Assert.True(row.IsOpen);
            Assert.True(row.IsNew);
            Assert.Equal("game", row.Name);
            Assert.Empty(page.Plans.Rules);
            await page.ViewModel.ReloadAsync();
            Assert.Same(row, Assert.Single(page.ViewModel.OtherRows));

            row.Edit(values => values with { PlanGuid = "plan-1" });
            await page.ViewModel.SaveRowCommand.ExecuteAsync(row);

            Assert.Equal("game", Assert.Single(page.Plans.Rules).ExecutableName);
            Assert.Empty(page.ViewModel.OtherRows);
            Assert.Same(row, Assert.Single(page.ViewModel.PlanRows));
            Assert.False(row.IsNew);
        }

        [Fact]
        public async Task ANewProgramWithoutAnythingChosen_IsNotSaved_AndCancelTakesItAway()
        {
            var page = new Page([], []);
            await page.ViewModel.InitializeAsync();
            page.ViewModel.AddProgram("game", string.Empty);
            var row = page.ViewModel.OtherRows[0];

            await page.ViewModel.SaveRowCommand.ExecuteAsync(row);
            Assert.True(page.ViewModel.HasError);

            page.ViewModel.CancelRowCommand.Execute(row);
            Assert.Empty(page.ViewModel.OtherRows);
        }

        [Fact]
        public async Task AProgramThatHasARule_IsOpenedInsteadOfAddedAgain()
        {
            var page = new Page([], [Rule("r1", "b")]);
            await page.ViewModel.InitializeAsync();

            page.ViewModel.AddProgram("B.exe", string.Empty);

            Assert.True(Assert.Single(page.ViewModel.OtherRows).IsOpen);
        }

        [Fact]
        public async Task AddAllGamesRule_AddsOneRule_AndOpensIt()
        {
            var page = new Page([], []);
            await page.ViewModel.InitializeAsync();

            await page.ViewModel.AddAllGamesRuleCommand.ExecuteAsync(null);
            await page.ViewModel.AddAllGamesRuleCommand.ExecuteAsync(null);

            Assert.True(Assert.Single(page.Store.Rules).AppliesToAllGames);
            Assert.True(Assert.Single(page.ViewModel.OtherRows).IsOpen);
        }

        [Fact]
        public async Task OpenRule_OpensThatRow_EvenBeforeTheRulesAreRead()
        {
            var page = new Page([Plan("one", "a.exe", 2), Plan("two", "b.exe", 1)], []);
            page.ViewModel.OpenRule("two");

            await page.ViewModel.InitializeAsync();
            Assert.Equal("b", page.ViewModel.OpenedRow?.Name);

            page.ViewModel.OpenRule("one");
            Assert.Equal("a", page.ViewModel.OpenedRow?.Name);
        }

        [Fact]
        public async Task TheStateOfARow_IsTheResultOfItsRule_AndAFailureSaysWhy()
        {
            var page = new Page([], [Rule("r1", "b", priority: ProcessPriorityClass.High)]);
            page.Open("b");
            await page.ViewModel.InitializeAsync();
            var row = page.ViewModel.OtherRows[0];
            Assert.Equal("Open", row.StateText);
            Assert.False(row.IsLive);

            page.Result("r1", success: false);
            Assert.True(row.IsError);
            Assert.False(row.IsLive);
            Assert.Contains("access denied", row.StateText, StringComparison.Ordinal);

            page.Result("r1", success: true);
            Assert.False(row.IsError);
            Assert.True(row.IsLive);
            Assert.StartsWith("Applied", row.StateText, StringComparison.Ordinal);
        }

        [Fact]
        public async Task WithMonitoringOff_NothingIsInEffect()
        {
            var page = new Page([Plan("one", "a.exe", 2)], []);
            page.Open("a");
            page.Segment(PowerPlanChangeCause.Rule, "one");
            page.Monitor.SetupGet(monitor => monitor.IsRunning).Returns(false);

            await page.ViewModel.InitializeAsync();

            Assert.False(page.ViewModel.PlanRows[0].IsLive);
            Assert.False(page.ViewModel.PlanRows[0].IsDeciding);
            Assert.Equal("Waiting for monitoring", page.ViewModel.PlanRows[0].StateText);
            Assert.Contains("Monitoring is off", page.ViewModel.Summary, StringComparison.Ordinal);
        }

        [Fact]
        public async Task TheCoreCounts_AreTheOpenProgramsOnEachCore()
        {
            var page = new Page([], [Rule("r1", "a", cores: [0, 1]), Rule("r2", "b", cores: [1, 2]), Rule("r3", "c", cores: [3])]);
            page.Open("a", "b");

            await page.ViewModel.InitializeAsync();

            Assert.Equal([1, 2, 1, 0], page.ViewModel.CoreCounts);
            Assert.Equal("Core 1: a, b", page.ViewModel.DescribeCore(1));
            Assert.Contains("no open program", page.ViewModel.DescribeCore(3), StringComparison.Ordinal);
        }

        [Fact]
        public async Task TheDefaultPlan_CanBeThePlanActiveBefore_AndIsSavedAtOnce()
        {
            var page = new Page([], []);
            page.Plans.DefaultPlan = ("plan-2", "Two");
            await page.ViewModel.InitializeAsync();
            Assert.Equal("plan-2", page.ViewModel.DefaultPlan?.Guid);

            page.ViewModel.DefaultPlan = page.ViewModel.DefaultPlanOptions[0];

            Assert.Equal((string.Empty, string.Empty), page.Plans.DefaultPlan);
        }

        // The plan file refuses a second rule for the same program: nothing may be left behind in the other file.
        [Fact]
        public async Task SaveAsNew_ForAProgramThatHasAPlanRule_WritesNothing()
        {
            var page = new Page([Plan("one", "a.exe", 2)], [Rule("r1", "a")]);
            await page.ViewModel.InitializeAsync();
            var row = page.ViewModel.PlanRows[0];
            row.Edit(values => values with { MemoryPriority = ProcessMemoryPriority.Low });

            await page.ViewModel.SaveAsNewCommand.ExecuteAsync(row);
            await page.ViewModel.SaveAsNewCommand.ExecuteAsync(row);

            Assert.Equal("r1", Assert.Single(page.Store.Rules).Id);
            Assert.Single(page.Plans.Rules);
            Assert.True(page.ViewModel.HasError);
        }

        [Fact]
        public async Task RenamingToATakenProgram_WritesNothing()
        {
            var page = new Page([Plan("one", "a.exe", 2), Plan("two", "b.exe", 1)], [Rule("r1", "a")]);
            await page.ViewModel.InitializeAsync();
            var row = page.ViewModel.PlanRows[0];

            row.Edit(values => values with { Name = "b" });
            await page.ViewModel.SaveRowCommand.ExecuteAsync(row);

            Assert.Equal(["a.exe", "b.exe"], page.Plans.Rules.Select(rule => rule.ExecutableName));
            Assert.Equal("a", Assert.Single(page.Store.Rules).ProcessName);
            Assert.True(page.ViewModel.HasError);
        }

        [Theory]
        [InlineData(false)]
        [InlineData(true)]
        public async Task WhenThePlanFileFails_TheProcessRuleIsAsItWas(bool throws)
        {
            var page = new Page([Plan("one", "a.exe", 2)], [Rule("r1", "a", priority: ProcessPriorityClass.High)]);
            var update = page.Plans.Mock.Setup(service => service.UpdateAssociationAsync(It.IsAny<ProcessPowerPlanAssociation>()));
            if (throws)
            {
                update.ThrowsAsync(new IOException("disk full"));
            }
            else
            {
                update.ReturnsAsync(false);
            }

            await page.ViewModel.InitializeAsync();
            var row = page.ViewModel.PlanRows[0];

            row.Edit(values => values with { PlanGuid = "plan-2", MemoryPriority = ProcessMemoryPriority.Low });
            await page.ViewModel.SaveRowCommand.ExecuteAsync(row);

            Assert.Null(Assert.Single(page.Store.Rules).MemoryPriority);
            Assert.True(page.ViewModel.HasError);
            Assert.True(row.IsDirty);
        }

        [Fact]
        public async Task WhenThePlanFileFails_TheRuleJustAddedIsTakenAway()
        {
            var page = new Page([Plan("one", "a.exe", 2)], []);
            page.Plans.Mock.Setup(service => service.UpdateAssociationAsync(It.IsAny<ProcessPowerPlanAssociation>())).ReturnsAsync(false);
            await page.ViewModel.InitializeAsync();
            var row = page.ViewModel.PlanRows[0];

            row.Edit(values => values with { PlanGuid = "plan-2", MemoryPriority = ProcessMemoryPriority.Low });
            await page.ViewModel.SaveRowCommand.ExecuteAsync(row);

            Assert.Empty(page.Store.Rules);
        }

        [Fact]
        public async Task ADeletionThePlanFileRefuses_LeavesBothRules()
        {
            var page = new Page([Plan("one", "a.exe", 2)], [Rule("r1", "a", priority: ProcessPriorityClass.High)]);
            page.Plans.Mock.Setup(service => service.RemoveAssociationAsync(It.IsAny<string>())).ReturnsAsync(false);
            await page.ViewModel.InitializeAsync();

            await page.ViewModel.DeleteRowCommand.ExecuteAsync(page.ViewModel.PlanRows[0]);

            Assert.Equal("r1", Assert.Single(page.Store.Rules).Id);
            Assert.Single(page.Plans.Rules);
            Assert.True(page.ViewModel.HasError);
        }

        [Fact]
        public async Task AnUndoThatStopsHalfway_CanBeAskedAgain()
        {
            var page = new Page([Plan("one", "a.exe", 2)], [Rule("r1", "a", priority: ProcessPriorityClass.High)]);
            await page.ViewModel.InitializeAsync();
            await page.ViewModel.DeleteRowCommand.ExecuteAsync(page.ViewModel.PlanRows[0]);

            page.Store.FailingSaves = 1;
            await page.ViewModel.UndoDeleteCommand.ExecuteAsync(null);
            Assert.True(page.ViewModel.HasError);
            Assert.NotEmpty(page.ViewModel.UndoText);

            await page.ViewModel.UndoDeleteCommand.ExecuteAsync(null);

            Assert.Equal("one", Assert.Single(page.Plans.Rules).Id);
            Assert.Equal("r1", Assert.Single(page.Store.Rules).Id);
            Assert.Empty(page.ViewModel.UndoText);
        }

        // Reading the files again after a failed save must not blame the command line and drop the error.
        [Fact]
        public async Task ASaveThatFailsHalfway_KeepsItsError()
        {
            var page = new Page([Plan("one", "a.exe", 2)], []);
            page.Plans.Mock.Setup(service => service.UpdateAssociationAsync(It.IsAny<ProcessPowerPlanAssociation>()))
                .Callback(() => page.Plans.Rules[0].Description = "half written")
                .ReturnsAsync(false);
            await page.ViewModel.InitializeAsync();
            var row = page.ViewModel.PlanRows[0];

            row.Edit(values => values with { Note = "typed" });
            await page.ViewModel.SaveRowCommand.ExecuteAsync(row);

            Assert.True(page.ViewModel.HasError);
            Assert.DoesNotContain("command line", page.ViewModel.StatusMessage, StringComparison.Ordinal);
        }

        [Fact]
        public async Task TheAllGamesRule_CannotHaveAPlan()
        {
            var page = new Page([], []);
            await page.ViewModel.InitializeAsync();
            await page.ViewModel.AddAllGamesRuleCommand.ExecuteAsync(null);
            var row = page.ViewModel.OtherRows[0];

            row.Edit(values => values with { PlanGuid = "plan-1" });
            await page.ViewModel.SaveRowCommand.ExecuteAsync(row);

            Assert.Empty(page.Plans.Rules);
            Assert.True(page.ViewModel.HasError);
        }

        [Fact]
        public async Task NoChangeForThePriority_EmptiesItInBothRules()
        {
            var plan = Plan("one", "a.exe", 2);
            plan.ProcessPriority = "High";
            var page = new Page([plan], [Rule("r1", "a", priority: ProcessPriorityClass.BelowNormal)]);
            await page.ViewModel.InitializeAsync();
            var row = page.ViewModel.PlanRows[0];

            row.Edit(values => values with { Priority = null });
            await page.ViewModel.SaveRowCommand.ExecuteAsync(row);

            Assert.True(string.IsNullOrEmpty(page.Plans.Rules[0].ProcessPriority));
            Assert.Null(Assert.Single(page.Store.Rules).Priority);
            Assert.Null(row.Draft.Priority);
        }

        [Theory]
        [InlineData(true)]
        [InlineData(false)]
        public async Task ChangingThePriorityOfAPlanRule_KeepsWhatTheProcessRuleAsksFor(bool underLoad)
        {
            var plan = Plan("one", "a.exe", 2);
            plan.ProcessPriority = "High";
            var rule = Rule("r1", "a", priority: ProcessPriorityClass.High);
            rule = underLoad
                ? rule with { ApplyPriorityOnStart = false, CpuLoad = new CpuLoadCondition { AbovePercent = 66, Seconds = 30 } }
                : rule with { ApplyPriorityViaWindows = true };
            var page = new Page([plan], [rule]);
            await page.ViewModel.InitializeAsync();
            var row = page.ViewModel.PlanRows[0];
            Assert.Contains(underLoad ? "66" : "Windows", row.OverriddenText, StringComparison.Ordinal);

            row.Edit(values => values with { Priority = ProcessPriorityClass.AboveNormal });
            await page.ViewModel.SaveRowCommand.ExecuteAsync(row);

            var stored = Assert.Single(page.Store.Rules);
            Assert.Equal("AboveNormal", page.Plans.Rules[0].ProcessPriority);
            Assert.Equal(underLoad, stored.CpuLoad != null);
            Assert.Equal(!underLoad, stored.ApplyPriorityViaWindows);
        }

        [Fact]
        public async Task APowerMode_NeedsAPlan()
        {
            var mode = PowerModeService.BestPerformance.ToString("D");
            var rule = Plan("one", "a.exe", 2);
            rule.PowerModeGuid = mode;
            var page = new Page([rule], [Rule("r2", "b")]);
            await page.ViewModel.InitializeAsync();
            var other = page.ViewModel.OtherRows[0];
            var row = page.ViewModel.PlanRows[0];
            Assert.False(other.CanChooseMode);
            Assert.True(row.CanChooseMode);

            other.Edit(values => values with { PowerModeGuid = mode });
            row.PlanChoice = string.Empty;

            Assert.Null(other.Draft.PowerModeGuid);
            Assert.False(other.IsDirty);
            Assert.Null(row.Draft.PowerModeGuid);
            Assert.False(row.CanChooseMode);
        }

        [Fact]
        public async Task CoresSavedOnAnotherCpu_ChosenAgain_AreSavedForThisOne()
        {
            var selection = new CpuSelection
            {
                GlobalLogicalProcessorIndexes = [0, 1],
                Metadata = new CpuSelectionMetadata { TopologySignature = new CpuTopologySignature { LogicalProcessorCount = 64, PhysicalCoreCount = 32 } },
            };
            var page = new Page([], [Rule("r1", "b", cores: [0, 1]) with { CpuSelection = selection }]);
            await page.ViewModel.InitializeAsync();
            var row = page.ViewModel.OtherRows[0];

            row.ChooseCores([0, 1]);
            Assert.True(row.CanSave);
            await page.ViewModel.SaveRowCommand.ExecuteAsync(row);

            Assert.False(page.ViewModel.HasError, page.ViewModel.ErrorMessage);
            Assert.NotEqual(64, Assert.Single(page.Store.Rules).CpuSelection!.Metadata.TopologySignature!.LogicalProcessorCount);
            Assert.False(row.IsDirty);
            row.ChooseCores([0, 1]);
            Assert.False(row.IsDirty);
        }

        private static ProcessPowerPlanAssociation Plan(string id, string name, int priority) => new()
        {
            Id = id,
            ExecutableName = name,
            PowerPlanGuid = "plan-1",
            PowerPlanName = "One",
            Priority = priority,
        };

        private static PersistentProcessRule Rule(string id, string name, int[]? cores = null, ProcessPriorityClass? priority = null) => new()
        {
            Id = id,
            Name = name,
            ProcessName = name,
            IsEnabled = true,
            Priority = priority,
            ApplyPriorityOnStart = priority != null,
            CpuSelection = cores == null ? null : new CpuSelection { GlobalLogicalProcessorIndexes = [.. cores] },
            ApplyAffinityOnStart = cores != null,
        };

        private sealed class Page
        {
            private readonly List<ProcessModel> open = [];
            private readonly List<PowerPlanSegment> segments = [];
            private readonly Dictionary<string, PersistentRuleLastResult> results = [];
            private readonly Mock<IPersistentRuleAutoApplyService> autoApply = new();

            public Page(ProcessPowerPlanAssociation[] plans, PersistentProcessRule[] rules)
            {
                this.Plans = new FakeAssociations(plans);
                this.Store = new FakeRuleStore(rules);
                var powerPlans = new Mock<IPowerPlanService>();
                powerPlans.Setup(service => service.GetPowerPlansAsync()).ReturnsAsync(
                    () => [new PowerPlanModel { Guid = "plan-1", Name = "One" }, new PowerPlanModel { Guid = "plan-2", Name = "Two" }]);
                var masks = new Mock<ICoreMaskService>();
                masks.SetupGet(service => service.AvailableMasks).Returns([Games]);
                var topology = new Mock<ICpuTopologyProvider>();
                topology.Setup(provider => provider.GetTopologySnapshotAsync(It.IsAny<CancellationToken>()))
                    .ReturnsAsync(TopologyFixtures.Amd([2], null));
                this.Monitor.SetupGet(monitor => monitor.IsRunning).Returns(true);
                this.Running.SetupGet(running => running.Running).Returns(() => this.open.ToArray());
                var timeline = new Mock<IPowerPlanTimeline>();
                timeline.SetupGet(service => service.Segments).Returns(() => this.segments.ToArray());
                this.autoApply.Setup(service => service.GetLastResult(It.IsAny<PersistentProcessRule>()))
                    .Returns((PersistentProcessRule rule) => this.results.GetValueOrDefault(rule.Id));

                var powerModes = new Mock<IPowerModeService>();
                powerModes.SetupGet(service => service.IsSupported).Returns(true);

                this.ViewModel = new ProcessPowerPlanAssociationViewModel(
                    NullLogger<ProcessPowerPlanAssociationViewModel>.Instance,
                    this.Plans.Mock.Object,
                    powerPlans.Object,
                    this.Monitor.Object,
                    masks.Object,
                    this.Running.Object,
                    timeline.Object,
                    topology.Object,
                    persistentRuleStore: this.Store,
                    ruleCreationService: new ProcessRuleCreationService(
                        this.Store, topology.Object, new CpuSelectionMigrationService(), NullLogger<ProcessRuleCreationService>.Instance),
                    ruleAutoApplyService: this.autoApply.Object,
                    powerModes: powerModes.Object);
            }

            public FakeAssociations Plans { get; }

            public FakeRuleStore Store { get; }

            public Mock<IRunningPrograms> Running { get; } = new();

            public Mock<IProcessMonitorManagerService> Monitor { get; } = new();

            public ProcessPowerPlanAssociationViewModel ViewModel { get; }

            public void Open(params string[] names)
            {
                this.open.Clear();
                this.open.AddRange(names.Select((name, index) => new ProcessModel { Name = name, ProcessId = index + 1 }));
            }

            public void Segment(PowerPlanChangeCause cause, string? associationId) =>
                this.segments.Add(new PowerPlanSegment("plan-1", "One", DateTimeOffset.Now, null, cause, null, associationId));

            public void Result(string ruleId, bool success)
            {
                var result = new PersistentRuleAutoApplyResult { RuleId = ruleId, Success = success, IsAccessDenied = !success, ProcessName = "b" };
                this.results[ruleId] = new PersistentRuleLastResult(result, DateTime.Now, string.Empty);
                this.autoApply.Raise(service => service.LastResultChanged += null, EventArgs.Empty);
            }
        }

        // Like the real service, it hands out copies: the page never gets the same rule object twice.
        private sealed class FakeAssociations
        {
            public FakeAssociations(params ProcessPowerPlanAssociation[] rules)
            {
                this.Rules = [.. rules];
                this.Mock.SetupGet(service => service.Configuration)
                    .Returns(() => new ProcessMonitorConfiguration { Associations = [.. this.Rules.Select(rule => rule.CreateSnapshot())] });
                this.Mock.Setup(service => service.GetAssociationsAsync()).ReturnsAsync(() => this.Rules.Select(rule => rule.CreateSnapshot()).ToList());
                this.Mock.Setup(service => service.AddAssociationAsync(It.IsAny<ProcessPowerPlanAssociation>()))
                    .ReturnsAsync((ProcessPowerPlanAssociation rule) =>
                    {
                        if (this.Rules.Any(existing => ProcessPowerPlanAssociationService.AreAssociationsConflicting(existing, rule)))
                        {
                            return false;
                        }

                        this.Rules.Add(rule.CreateSnapshot());
                        return true;
                    });
                this.Mock.Setup(service => service.UpdateAssociationAsync(It.IsAny<ProcessPowerPlanAssociation>()))
                    .ReturnsAsync((ProcessPowerPlanAssociation rule) =>
                    {
                        this.Rules[this.Rules.FindIndex(existing => existing.Id == rule.Id)] = rule.CreateSnapshot();
                        return true;
                    });
                this.Mock.Setup(service => service.RemoveAssociationAsync(It.IsAny<string>()))
                    .ReturnsAsync((string id) => this.Rules.RemoveAll(rule => rule.Id == id) == 1);
                this.Mock.Setup(service => service.ReorderAsync(It.IsAny<IReadOnlyList<string>>())).ReturnsAsync(true);
                this.Mock.Setup(service => service.GetDefaultPowerPlanAsync()).ReturnsAsync(() => this.DefaultPlan);
                this.Mock.Setup(service => service.SetDefaultPowerPlanAsync(It.IsAny<string>(), It.IsAny<string>()))
                    .ReturnsAsync((string guid, string name) =>
                    {
                        this.DefaultPlan = (guid, name);
                        return true;
                    });
            }

            public (string Guid, string Name) DefaultPlan { get; set; } = (string.Empty, string.Empty);

            public List<ProcessPowerPlanAssociation> Rules { get; }

            public Mock<IProcessPowerPlanAssociationService> Mock { get; } = new(MockBehavior.Loose);
        }

        private sealed class FakeRuleStore(IReadOnlyList<PersistentProcessRule> rules) : IPersistentProcessRuleStore
        {
            public IReadOnlyList<PersistentProcessRule> Rules { get; set; } = rules;

            public event EventHandler? Changed;

            public int FailingSaves { get; set; }

            public void RaiseChanged() => this.Changed?.Invoke(this, EventArgs.Empty);

            public Task<IReadOnlyList<PersistentProcessRule>> LoadAsync() => Task.FromResult(this.Rules);

            public Task SaveAsync(IReadOnlyList<PersistentProcessRule> rules)
            {
                if (this.FailingSaves > 0)
                {
                    this.FailingSaves--;
                    throw new IOException("disk full");
                }

                this.Rules = rules.ToList();
                return Task.CompletedTask;
            }
        }
    }
}
