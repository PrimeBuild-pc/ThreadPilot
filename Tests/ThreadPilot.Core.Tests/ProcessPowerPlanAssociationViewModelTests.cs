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

        // Undo puts back the order of before the deletion: after a move that would throw the move away.
        [Fact]
        public async Task AMove_EndsTheUndoOfADeletion()
        {
            var page = new Page([Plan("one", "a.exe", 3), Plan("two", "b.exe", 2), Plan("three", "c.exe", 1)], []);
            await page.ViewModel.InitializeAsync();
            await page.ViewModel.DeleteRowCommand.ExecuteAsync(page.ViewModel.PlanRows.Single(row => row.Name == "a"));

            await page.ViewModel.MoveToTopCommand.ExecuteAsync(page.ViewModel.PlanRows[0]);
            Assert.NotEmpty(page.ViewModel.UndoText);

            await page.ViewModel.MoveToTopCommand.ExecuteAsync(page.ViewModel.PlanRows[1]);
            Assert.Empty(page.ViewModel.UndoText);
        }

        [Fact]
        public async Task Undo_DoesNotMakeASecondAllGamesRule()
        {
            var page = new Page([], []);
            await page.ViewModel.InitializeAsync();
            await page.ViewModel.AddAllGamesRuleCommand.ExecuteAsync(null);
            await page.ViewModel.DeleteRowCommand.ExecuteAsync(page.ViewModel.OtherRows[0]);
            Assert.Empty(page.Store.Rules);

            await page.ViewModel.AddAllGamesRuleCommand.ExecuteAsync(null);
            Assert.Empty(page.ViewModel.UndoText);

            await page.ViewModel.DeleteRowCommand.ExecuteAsync(page.ViewModel.OtherRows[0]);
            page.Store.Rules = [new PersistentProcessRule { Id = "elsewhere", Name = "All games", AppliesToAllGames = true }];
            await page.ViewModel.UndoDeleteCommand.ExecuteAsync(null);

            Assert.Equal("elsewhere", Assert.Single(page.Store.Rules).Id);
        }

        [Fact]
        public async Task TakingAwayTheOnlyThingARuleDoes_IsNotSaved()
        {
            var page = new Page([Plan("one", "a.exe", 2)], []);
            await page.ViewModel.InitializeAsync();
            var row = page.ViewModel.PlanRows[0];

            row.Edit(values => values with { PlanGuid = null });
            await page.ViewModel.SaveRowCommand.ExecuteAsync(row);

            Assert.True(page.ViewModel.HasError);
            Assert.Single(page.Plans.Rules);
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

        // Blue is only for what is in effect: a closed row with a draft shows what is saved, not what was typed.
        [Fact]
        public async Task AClosedRowWithADraft_ShowsWhatIsSaved()
        {
            var page = new Page([Plan("one", "a.exe", 2)], [Rule("r1", "a", cores: [0, 1])]);
            await page.ViewModel.InitializeAsync();
            var row = page.ViewModel.PlanRows[0];
            page.ViewModel.ToggleOpenCommand.Execute(row);
            row.Edit(values => values with { PlanGuid = "plan-2", Cores = [2, 3], Priority = ProcessPriorityClass.Idle });
            Assert.Equal([2, 3], row.Cores!);
            Assert.Equal("Two", row.PlanText);

            page.ViewModel.ToggleOpenCommand.Execute(row);

            Assert.Equal([0, 1], row.Cores!);
            Assert.Equal("One", row.PlanText);
            Assert.Empty(row.PriorityText);
            Assert.True(row.IsDirty);
        }

        [Fact]
        public async Task AnOpenRowWithAnotherPlanTyped_SaysWhichPlanIsDeciding()
        {
            var page = new Page([Plan("one", "a.exe", 2)], []);
            page.Open("a");
            page.Segment(PowerPlanChangeCause.Rule, "one");
            await page.ViewModel.InitializeAsync();
            var row = page.ViewModel.PlanRows[0];
            page.ViewModel.ToggleOpenCommand.Execute(row);

            row.Edit(values => values with { PlanGuid = "plan-2" });

            Assert.Equal("Deciding now: One", row.PlanCaption);
        }

        // A plan rule leaves no record of its cores or priority: "Applied" is said only of what can be seen.
        [Theory]
        [InlineData("High", null, false, false, false)]
        [InlineData(null, "set", false, false, false)]
        [InlineData(null, "set", true, true, true)]
        [InlineData("High", "set", true, false, true)]
        [InlineData(null, null, false, true, false)]
        public async Task APlanRule_SaysAppliedOnlyWhenItShows(string? priority, string? mask, bool maskOn, bool applied, bool coresLive)
        {
            var rule = Plan("one", "a.exe", 2);
            rule.ProcessPriority = priority;
            rule.CoreMaskId = mask;
            var page = new Page([rule], []);
            page.MaskIsOn = maskOn;
            page.Open("a");
            page.Segment(PowerPlanChangeCause.Rule, "one");

            await page.ViewModel.InitializeAsync();

            var row = page.ViewModel.PlanRows[0];
            Assert.Equal(applied, row.IsLive);
            Assert.Equal(coresLive, row.IsCoresLive);
            Assert.Equal(applied, row.StateText.StartsWith("Applied", StringComparison.Ordinal));
        }

        [Fact]
        public async Task ARowWithAProcessRule_IsNotAppliedJustBecauseItsPlanDecides()
        {
            var page = new Page([Plan("one", "a.exe", 2)], [Rule("r1", "a", cores: [0, 1])]);
            page.Open("a");
            page.Segment(PowerPlanChangeCause.Rule, "one");

            await page.ViewModel.InitializeAsync();

            Assert.False(page.ViewModel.PlanRows[0].IsLive);
            Assert.False(page.ViewModel.PlanRows[0].IsCoresLive);
            Assert.Equal("Open", page.ViewModel.PlanRows[0].StateText);
        }

        [Fact]
        public async Task APathWithWildcards_IsMatchedAsTheServiceDoes()
        {
            var rule = Plan("one", "a.exe", 2);
            rule.ExecutablePath = @"C:\Games\*\a?.exe";
            rule.MatchByPath = true;
            var page = new Page([rule], []);
            page.OpenAt(@"C:\Games\x\a1.exe");

            await page.ViewModel.InitializeAsync();

            Assert.True(page.ViewModel.PlanRows[0].IsRunning);
        }

        [Fact]
        public async Task AMonitoringError_IsSaidOnThePage()
        {
            var page = new Page([], []);
            await page.ViewModel.InitializeAsync();

            page.Monitor.Raise(
                monitor => monitor.ServiceStatusChanged += null,
                new ServiceStatusEventArgs(false, "The watcher stopped", error: new InvalidOperationException()));

            Assert.Equal("The watcher stopped", page.ViewModel.ServiceError);
        }

        // The two halves of a pair become one row when both are on: what was typed in either stays, once.
        [Theory]
        [InlineData(true)]
        [InlineData(false)]
        public async Task TurningOnTheOtherHalfOfAPair_MakesNoSecondRow(bool draftInTheRuleRow)
        {
            var page = new Page([Plan("one", "a.exe", 2)], [Rule("r1", "a", priority: ProcessPriorityClass.High) with { IsEnabled = false }]);
            await page.ViewModel.InitializeAsync();
            var plan = page.ViewModel.PlanRows[0];
            var other = page.ViewModel.OtherRows[0];
            var typed = draftInTheRuleRow ? other : plan;
            page.ViewModel.ToggleOpenCommand.Execute(typed);
            typed.Edit(values => values with { Note = "typed" });

            await page.ViewModel.ToggleRowCommand.ExecuteAsync(other);

            var row = Assert.Single(page.ViewModel.Rows);
            Assert.Equal("typed", row.Draft.Note);
            Assert.True(row.IsDirty);
            Assert.True(row.IsOpen);
            Assert.Same(row, page.ViewModel.OpenedRow);
        }

        [Fact]
        public async Task ANewPlanRule_GoesToTheBottom()
        {
            var page = new Page([Plan("one", "b.exe", 0)], []);
            await page.ViewModel.InitializeAsync();

            page.ViewModel.AddProgram("a", string.Empty);
            var row = page.ViewModel.OtherRows[0];
            row.Edit(values => values with { PlanGuid = "plan-1" });
            await page.ViewModel.SaveRowCommand.ExecuteAsync(row);

            Assert.Equal(["b", "a"], page.ViewModel.PlanRows.Select(other => other.Name));
        }

        [Fact]
        public async Task TheReturnPlanAndDelay_ChosenWhileTheRulesAreRead_AreSaved()
        {
            var page = new Page([], []);
            await page.ViewModel.InitializeAsync();
            var gate = new TaskCompletionSource();
            page.PlansGate = gate.Task;
            var reading = page.ViewModel.ReloadAsync();

            page.ViewModel.DefaultPlan = page.ViewModel.DefaultPlanOptions[2];
            page.ViewModel.PowerPlanChangeDelayMs = 900;
            gate.SetResult();
            await reading;

            Assert.Equal("plan-2", page.Plans.DefaultPlan.Guid);
            Assert.Equal("plan-2", page.ViewModel.DefaultPlan?.Guid);
            page.Plans.Mock.Verify(service => service.SaveMonitoringSettingsAsync(900), Times.Once);
        }

        [Fact]
        public async Task TheNamesOfTheReadyChoices_AreReadAgain()
        {
            var page = new Page([Plan("one", "a.exe", 2)], []);
            await page.ViewModel.InitializeAsync();
            var preset = page.ViewModel.PlanRows[0].Presets[^1];
            var name = preset.Name;
            preset.Name = "in another language";

            await page.ViewModel.ReloadAsync();

            Assert.Same(preset, page.ViewModel.PlanRows[0].Presets[^1]);
            Assert.Equal(name, preset.Name);
        }

        [Fact]
        public async Task RenamingARuleWindowsAppliesTo_ChecksTheNewName()
        {
            var page = new Page([], [Rule("r1", "game", priority: ProcessPriorityClass.High) with { ApplyPriorityViaWindows = true }]);
            await page.ViewModel.InitializeAsync();
            var row = page.ViewModel.OtherRows[0];

            row.Edit(values => values with { Name = "svchost" });
            await page.ViewModel.SaveRowCommand.ExecuteAsync(row);

            Assert.True(page.ViewModel.HasError);
            Assert.Equal("game", page.Store.Rules[0].ProcessName);
        }

        [Fact]
        public async Task ARowReadAgainWhileItIsSaved_DoesNotBreakTheSave()
        {
            var page = new Page([Plan("one", "a.exe", 2)], [Rule("r1", "a", cores: [0, 1])]);
            await page.ViewModel.InitializeAsync();
            var row = page.ViewModel.PlanRows[0];
            page.Store.Saving = () => row.Data = new RuleRowData(null, null);

            row.Edit(values => values with { PlanGuid = null, Cores = [2, 3] });
            await page.ViewModel.SaveRowCommand.ExecuteAsync(row);

            Assert.False(page.ViewModel.HasError, page.ViewModel.ErrorMessage);
            Assert.Empty(page.Plans.Rules);
        }

        // "The plan from before" says which one that is; with nothing replaced there is nothing to say.
        [Theory]
        [InlineData(true, "Two")]
        [InlineData(false, "")]
        public async Task ThePlanFromBefore_IsNamed(bool replaced, string caption)
        {
            var page = new Page([Plan("one", "a.exe", 2)], []);
            page.Open("a");
            page.Segment(PowerPlanChangeCause.Rule, "one");
            page.Monitor.SetupGet(monitor => monitor.ReplacedPlan)
                .Returns(replaced ? new ReplacedPowerPlan("plan-2", "plan-1") : null);

            await page.ViewModel.InitializeAsync();

            Assert.Equal(caption, page.ViewModel.ReturnPlanCaption);
        }

        // The page has words of its own: on the Process page they are shared with other things and do not agree.
        [Fact]
        public async Task ThePriorityWords_AreThoseOfThisPage()
        {
            var texts = new Mock<ILocalizationService>();
            texts.Setup(service => service.GetString(It.IsAny<string>()))
                .Returns((string key) => key == "Rules_CaptionLevel" ? "{0} {1}" : "[" + key + "]");
            texts.SetupGet(service => service.CurrentLanguage).Returns("en-US");
            var page = new Page(
                [Plan("one", "a.exe", 2)],
                [Rule("r1", "a", priority: ProcessPriorityClass.Idle) with { MemoryPriority = ProcessMemoryPriority.Low }],
                texts.Object);

            await page.ViewModel.InitializeAsync();

            var row = page.ViewModel.PlanRows[0];
            Assert.Equal("[Rules_Level_Low]", row.PriorityText);
            Assert.Equal("[ProcessView_RowMemory] [rules_level_low]", row.PriorityCaption);
            Assert.Contains(page.ViewModel.PriorityOptions, option => option.Label == "[Rules_Level_AboveNormal]");
            Assert.Contains(page.ViewModel.IoPriorityOptions, option => option.Label == "[Rules_Level_VeryLow]");
        }

        [Theory]
        [InlineData(true, "Last applied:")]
        [InlineData(false, "Last attempt:")]
        public async Task TheLastResult_IsAWholeSentence(bool success, string start)
        {
            var page = new Page([], [Rule("r1", "b", priority: ProcessPriorityClass.High)]);
            page.Open("b");
            await page.ViewModel.InitializeAsync();

            page.Result("r1", success);

            var details = page.ViewModel.OtherRows[0].StateDetails!;
            Assert.Contains(start, details, StringComparison.Ordinal);
            Assert.DoesNotContain("b, ", details, StringComparison.Ordinal);
        }

        [Fact]
        public async Task ADeletionTheRuleServiceRefuses_SaysWhy_AndRemovesNothing()
        {
            var service = new Mock<IProcessRuleCreationService>();
            service.Setup(rules => rules.DeleteRuleByIdAsync("r1", It.IsAny<CancellationToken>()))
                .ReturnsAsync(ProcessRuleCreationResult.Failed("Refused", "Refused."));
            var page = new Page([Plan("one", "a.exe", 2)], [Rule("r1", "a")], rules: service.Object);
            await page.ViewModel.InitializeAsync();

            await page.ViewModel.DeleteRowCommand.ExecuteAsync(page.ViewModel.PlanRows[0]);

            Assert.Equal("Refused.", page.ViewModel.ErrorMessage);
            Assert.Single(page.Plans.Rules);
            Assert.Empty(page.ViewModel.UndoText);
        }

        // A drop-down writes null, or -1, when its entries change: that is not a choice of the user.
        [Fact]
        public async Task ALanguageChange_KeepsTheChoicesOfTheOpenRow()
        {
            var texts = new Mock<ILocalizationService>(MockBehavior.Loose);
            var page = new Page(
                [Plan("one", "a.exe", 2)],
                [Rule("r1", "a", priority: ProcessPriorityClass.High) with { MemoryPriority = ProcessMemoryPriority.Low }],
                texts.Object);
            await page.ViewModel.InitializeAsync();
            var row = page.ViewModel.PlanRows[0];
            page.ViewModel.ToggleOpenCommand.Execute(row);
            page.ViewModel.PropertyChanged += (_, e) =>
            {
                if (e.PropertyName?.EndsWith("Options", StringComparison.Ordinal) == true)
                {
                    row.PriorityChoice = null;
                    row.MemoryChoice = null!;
                    row.PlanChoice = null!;
                    row.TimingIndex = -1;
                    row.ScopeIndex = -1;
                }
            };

            texts.Raise(service => service.LanguageChanged += null, texts.Object, "it-IT");
            await page.ViewModel.ReloadAsync();

            Assert.Equal("High", row.PriorityChoice);
            Assert.Equal("Low", row.MemoryChoice);
            Assert.Equal("plan-1", row.PlanChoice);
            Assert.False(row.IsDirty);
            Assert.True(row.IsOpen);
        }

        [Fact]
        public async Task AFailedStart_IsForgottenWhenTheServiceStarts_ButOtherErrorsStayWhileItRuns()
        {
            var page = new Page([], []);
            page.Monitor.SetupGet(monitor => monitor.IsRunning).Returns(false);
            page.Monitor.Setup(monitor => monitor.SetAutomationMonitoringEnabledAsync(true)).ThrowsAsync(new InvalidOperationException("no"));
            await page.ViewModel.InitializeAsync();
            void Running() => page.Monitor.Raise(monitor => monitor.ServiceStatusChanged += null, new ServiceStatusEventArgs(true, "Running"));
            await page.ViewModel.StartMonitoringCommand.ExecuteAsync(null);
            Assert.True(page.ViewModel.HasError);
            Running();
            Assert.False(page.ViewModel.HasError);

            await page.ViewModel.StartMonitoringCommand.ExecuteAsync(null);
            Running();
            Assert.True(page.ViewModel.HasError);
        }

        [Fact]
        public async Task AnError_LeavesWithTheRowItIsAbout()
        {
            var page = new Page([], [Rule("r1", "a", cores: [0, 1]), Rule("r2", "b")]);
            await page.ViewModel.InitializeAsync();
            var first = page.ViewModel.OtherRows[0];
            page.ViewModel.ToggleOpenCommand.Execute(first);
            first.Edit(values => values with { Cores = [] });
            await page.ViewModel.SaveRowCommand.ExecuteAsync(first);
            await page.ViewModel.ReloadAsync();
            Assert.True(page.ViewModel.HasError);

            page.ViewModel.ToggleOpenCommand.Execute(page.ViewModel.OtherRows[1]);

            Assert.False(page.ViewModel.HasError);
            Assert.Empty(page.ViewModel.StatusMessage);

            await page.ViewModel.SaveRowCommand.ExecuteAsync(first);
            page.ViewModel.AddProgram("new", string.Empty);
            Assert.False(page.ViewModel.HasError);
        }

        [Fact]
        public async Task ThePriorityOfAPlanRule_CanGoBackToNoChange_AndOneTheListLacksSurvives()
        {
            var realtime = Plan("one", "a.exe", 2);
            realtime.ProcessPriority = "RealTime";
            var page = new Page([realtime], []);
            await page.ViewModel.InitializeAsync();
            var row = page.ViewModel.PlanRows[0];
            Assert.Null(row.PriorityChoice);
            Assert.DoesNotContain("RealTime", page.ViewModel.PriorityOptions.Select(option => option.Value));

            row.PriorityChoice = null; // what the drop-down writes with no entry to show
            row.Note = "typed";
            await page.ViewModel.SaveRowCommand.ExecuteAsync(row);
            Assert.Equal("RealTime", page.Plans.Rules[0].ProcessPriority);

            row.PriorityChoice = "High";
            await page.ViewModel.SaveRowCommand.ExecuteAsync(row);
            Assert.Equal("High", page.Plans.Rules[0].ProcessPriority);

            row.PriorityChoice = RuleRowViewModel.NoneChoice;
            await page.ViewModel.SaveRowCommand.ExecuteAsync(row);
            Assert.True(string.IsNullOrEmpty(page.Plans.Rules[0].ProcessPriority));
        }

        [Fact]
        public async Task TheResultOfARule_IsSaidOnce_AndDatedInTheLanguageOfTheApp()
        {
            var texts = new Mock<ILocalizationService>();
            texts.Setup(service => service.GetString(It.IsAny<string>())).Returns((string key) => key);
            texts.SetupGet(service => service.CurrentLanguage).Returns("de-DE");
            var page = new Page([], [Rule("r1", "b", priority: ProcessPriorityClass.High)], texts.Object);
            page.Open("b");
            await page.ViewModel.InitializeAsync();

            page.Result("r1", success: false, "Never changed.", new DateTime(2026, 12, 23, 11, 15, 0));

            var row = page.ViewModel.OtherRows[0];
            Assert.Equal("Failed: access denied", row.StateText);
            Assert.Equal("Never changed." + Environment.NewLine + "Last attempt: 23.12.2026 11:15", row.StateDetails);
            Assert.Equal("Rules: 1 · Open programs: 1 · Applied: 0 · Failed: 1", page.ViewModel.Summary);
        }

        [Fact]
        public async Task WhatIsTypedWhileASavedRuleIsApplied_Stays()
        {
            var page = new Page([], [new PersistentProcessRule { Id = "r1", Name = "All games", AppliesToAllGames = true, IsEnabled = true }]);
            await page.ViewModel.InitializeAsync();
            var row = page.ViewModel.OtherRows[0];
            page.Monitor.Setup(monitor => monitor.EvaluateCurrentProcessesAsync())
                .Callback(() => row.MemoryChoice = "Low")
                .Returns(Task.CompletedTask);

            row.PriorityChoice = "High";
            await page.ViewModel.SaveRowCommand.ExecuteAsync(row);

            Assert.Equal("Low", row.MemoryChoice);
            Assert.True(row.IsDirty);
        }

        [Fact]
        public async Task TheServiceStatus_SaysOnOrOff_AndNeverShowsInternalMessages()
        {
            var page = new Page([], []);
            await page.ViewModel.InitializeAsync();
            void Raise(bool running, string status, Exception? error = null) => page.Monitor.Raise(
                monitor => monitor.ServiceStatusChanged += null, new ServiceStatusEventArgs(running, status, null, error));

            Raise(true, "Monitor: Adaptive polling interval changed to 20000ms");
            Assert.Equal("Running", page.ViewModel.ServiceStatus);
            Assert.Empty(page.ViewModel.ServiceError);

            Raise(true, "Error evaluating processes", new InvalidOperationException());
            Assert.Equal("Error evaluating processes", page.ViewModel.ServiceStatus);
            Assert.True(page.ViewModel.IsServiceRunning);

            Raise(false, "Stopped");
            Assert.Equal("Stopped", page.ViewModel.ServiceStatus);
            Assert.False(page.ViewModel.IsServiceRunning);
            Assert.Empty(page.ViewModel.ServiceError);
        }

        [Fact]
        public async Task TheCheckOfTheCores_KeepsWhatWasTyped_AcrossModesAndOutsideChanges()
        {
            var page = new Page([], [Rule("r1", "cs2", cores: [0, 1]) with { CpuAssignmentMode = CpuAssignmentMode.AffinityMask }]);
            await page.ViewModel.InitializeAsync();
            var row = page.ViewModel.OtherRows[0];
            Assert.True(row.CanRecheck);
            row.AssignmentChoice = nameof(CpuAssignmentMode.CpuSets);
            Assert.False(row.CanRecheck);
            row.AssignmentChoice = nameof(CpuAssignmentMode.AffinityMask);
            row.RecheckSeconds = 125;
            await page.ViewModel.SaveRowCommand.ExecuteAsync(row);
            Assert.Equal(125, Assert.Single(page.Store.Rules).AffinityVerificationDelaySeconds);
            Assert.False(row.IsDirty);

            row.RecheckSeconds = 0; // never
            page.Store.Rules = [page.Store.Rules[0] with { AffinityVerificationDelaySeconds = 30 }];
            await page.ViewModel.ReloadAsync();
            Assert.Equal(0, row.RecheckSeconds);
            await page.ViewModel.SaveRowCommand.ExecuteAsync(row);
            Assert.False(Assert.Single(page.Store.Rules).VerifyAffinityAfterStart);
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

            public Page(ProcessPowerPlanAssociation[] plans, PersistentProcessRule[] stored, ILocalizationService? texts = null, IProcessRuleCreationService? rules = null)
            {
                this.Plans = new FakeAssociations(plans);
                this.Store = new FakeRuleStore(stored);
                var powerPlans = new Mock<IPowerPlanService>();
                powerPlans.Setup(service => service.GetPowerPlansAsync()).Returns(async () =>
                {
                    await this.PlansGate;
                    return [new PowerPlanModel { Guid = "plan-1", Name = "One" }, new PowerPlanModel { Guid = "plan-2", Name = "Two" }];
                });
                var masks = new Mock<ICoreMaskService>();
                masks.SetupGet(service => service.AvailableMasks).Returns([Games]);
                masks.Setup(service => service.IsMaskActivelyAppliedAsync(It.IsAny<string>())).ReturnsAsync(() => this.MaskIsOn);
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
                    ruleCreationService: rules ?? new ProcessRuleCreationService(
                        this.Store, topology.Object, new CpuSelectionMigrationService(), NullLogger<ProcessRuleCreationService>.Instance),
                    ruleAutoApplyService: this.autoApply.Object,
                    powerModes: powerModes.Object,
                    localizationService: texts);
            }

            public bool MaskIsOn { get; set; }

            public Task PlansGate { get; set; } = Task.CompletedTask;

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

            public void OpenAt(string path)
            {
                this.open.Clear();
                this.open.Add(new ProcessModel { Name = System.IO.Path.GetFileNameWithoutExtension(path), ProcessId = 1, ExecutablePath = path });
            }

            public void Segment(PowerPlanChangeCause cause, string? associationId) =>
                this.segments.Add(new PowerPlanSegment("plan-1", "One", DateTimeOffset.Now, null, cause, null, associationId));

            public void Result(string ruleId, bool success, string message = "", DateTime? time = null)
            {
                var result = new PersistentRuleAutoApplyResult { RuleId = ruleId, Success = success, IsAccessDenied = !success, ProcessName = "b", UserMessage = message };
                this.results[ruleId] = new PersistentRuleLastResult(result, time ?? DateTime.Now, string.Empty);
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

            public Action? Saving { get; set; }

            public void RaiseChanged() => this.Changed?.Invoke(this, EventArgs.Empty);

            public Task<IReadOnlyList<PersistentProcessRule>> LoadAsync() => Task.FromResult(this.Rules);

            public Task SaveAsync(IReadOnlyList<PersistentProcessRule> rules)
            {
                if (this.FailingSaves > 0)
                {
                    this.FailingSaves--;
                    throw new IOException("disk full");
                }

                this.Saving?.Invoke();
                this.Rules = rules.ToList();
                return Task.CompletedTask;
            }
        }
    }
}
