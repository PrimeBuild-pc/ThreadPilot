/*
 * ThreadPilot - rules page: one row for each program, and what saving a row writes in each of the two rule files.
 */
namespace ThreadPilot.Core.Tests
{
    using System.Diagnostics;
    using ThreadPilot.Models;
    using ThreadPilot.ViewModels;

    public sealed class RuleRowsTests
    {
        private static readonly CoreMask HalfMask = Mask("m1", "Half", 0, 1, 2, 3);

        [Fact]
        public void Merge_PutsTheTwoRulesOfOneProgramInOneRow()
        {
            var rows = RuleRows.Merge([Plan("Game.exe", 1)], [Rule("game")]);

            var row = Assert.Single(rows);
            Assert.NotNull(row.Plan);
            Assert.NotNull(row.Rule);
            Assert.Equal("Game", row.Name);
        }

        [Theory]
        [InlineData(false, null)] // one is on, the other off
        [InlineData(true, @"C:\Games\game.exe")] // one is recognized by path, the other by name
        public void Merge_KeepsApart_RulesThatDoNotAgreeOnWhatTheyAreAbout(bool planEnabled, string? rulePath)
        {
            var plan = Plan("game.exe", 1);
            plan.IsEnabled = planEnabled;

            Assert.Equal(2, RuleRows.Merge([plan], [Rule("game") with { ExecutablePath = rulePath }]).Count);
        }

        [Fact]
        public void Merge_KeepsApart_WhenAFileHasTwoRulesForTheSameProgram()
        {
            var rows = RuleRows.Merge([Plan("game.exe", 1)], [Rule("game", "a"), Rule("game", "b")]);

            Assert.Equal(3, rows.Count);
            Assert.DoesNotContain(rows, row => row.Plan != null && row.Rule != null);
        }

        [Fact]
        public void Merge_MatchesByPath_IgnoringCase()
        {
            var plan = Plan("game.exe", 1);
            plan.MatchByPath = true;
            plan.ExecutablePath = @"C:\Games\Game.exe";

            Assert.Single(RuleRows.Merge([plan], [Rule("game") with { ExecutablePath = @"c:\games\game.exe" }]));
        }

        [Fact]
        public void Merge_ListsPlanRulesByPrecedence_ThenAllGames_ThenTheOthersByName()
        {
            var all = Rule(string.Empty, "all") with { AppliesToAllGames = true, Name = "All games", ProcessName = null };

            var rows = RuleRows.Merge([Plan("low.exe", 1), Plan("high.exe", 5)], [Rule("zeta"), Rule("alpha"), all]);

            Assert.Equal(["high", "low", "All games", "alpha", "zeta"], rows.Select(row => row.Name));
        }

        [Fact]
        public void Values_ShowTheMaskAndThePriorityThatWin_AndKeepTheOtherOnes()
        {
            var plan = Plan("game.exe", 1);
            plan.CoreMaskId = HalfMask.Id;
            plan.ProcessPriority = "High";
            var rule = WithCores(Rule("game"), 4, 5) with { Priority = ProcessPriorityClass.Idle, ApplyPriorityOnStart = true };
            var row = new RuleRowData(plan, rule);

            var values = RuleValues.From(row, [HalfMask]);

            Assert.Equal([0, 1, 2, 3], values.Cores!);
            Assert.Equal(ProcessPriorityClass.High, values.Priority);
            Assert.Equal([4, 5], row.OverriddenCores([HalfMask])!);
            Assert.Equal(ProcessPriorityClass.Idle, row.OverriddenPriority);
        }

        [Fact]
        public void Save_WithNothingChanged_WritesNothing()
        {
            var row = new RuleRowData(Plan("game.exe", 1), Rule("game"));
            var values = RuleValues.From(row, [HalfMask]);

            var change = RuleSave.Plan(row, values, values with { Cores = values.Cores }, [HalfMask]);

            Assert.Null(change.Association);
            Assert.Null(change.Rule);
            Assert.False(change.RemoveAssociation);
        }

        [Fact]
        public void Cores_EqualToASavedMask_StayAMask_WhenTheProgramHasOnlyThePlan()
        {
            var change = Change(new RuleRowData(Plan("game.exe", 1), null), values => values with { Cores = [0, 1, 2, 3] });

            Assert.Equal(HalfMask.Id, change.Association!.CoreMaskId);
            Assert.Equal(HalfMask.Name, change.Association.CoreMaskName);
            Assert.Null(change.Rule);
        }

        [Fact]
        public void Cores_OfNoMask_GoToANewProcessRule_AndTheMaskIsEmptied()
        {
            var plan = Plan("game.exe", 1);
            plan.CoreMaskId = HalfMask.Id;

            var change = Change(new RuleRowData(plan, null), values => values with { Cores = [2, 3] });

            Assert.Null(change.Association!.CoreMaskId);
            Assert.True(change.IsNewRule);
            Assert.Equal("game", change.Rule!.ProcessName);
            Assert.Null(change.Rule.ExecutablePath);
            Assert.Equal([2, 3], change.Cores!);
        }

        [Fact]
        public void Cores_GoToTheProcessRule_WhenThereIsOne_EvenIfTheyAreAMask()
        {
            var plan = Plan("game.exe", 1);
            plan.CoreMaskId = "other";

            var change = Change(new RuleRowData(plan, Rule("game")), values => values with { Cores = [0, 1, 2, 3] });

            Assert.Null(change.Association!.CoreMaskId);
            Assert.False(change.IsNewRule);
            Assert.Equal([0, 1, 2, 3], change.Cores!);
        }

        [Fact]
        public void Cores_NotTouched_AreRemovedFromBoth()
        {
            var plan = Plan("game.exe", 1);
            plan.CoreMaskId = HalfMask.Id;

            var change = Change(new RuleRowData(plan, WithCores(Rule("game"), 1)), values => values with { Cores = null });

            Assert.Null(change.Association!.CoreMaskId);
            Assert.True(change.RemoveCores);
            Assert.Null(change.Cores);
        }

        [Fact]
        public void Priority_AtStart_StaysWhereItIs()
        {
            var plan = Plan("game.exe", 1);
            plan.ProcessPriority = "High";

            var change = Change(new RuleRowData(plan, Rule("game")), values => values with { Priority = ProcessPriorityClass.AboveNormal });

            Assert.Equal("AboveNormal", change.Association!.ProcessPriority);
            Assert.Null(change.Rule);
        }

        [Theory]
        [InlineData(PriorityTiming.UnderLoad)]
        [InlineData(PriorityTiming.ByWindows)]
        public void Priority_UnderLoadOrByWindows_MovesToTheProcessRule(PriorityTiming timing)
        {
            var plan = Plan("game.exe", 1);
            plan.ProcessPriority = "High";

            var change = Change(new RuleRowData(plan, null), values => values with { Timing = timing });

            Assert.Null(change.Association!.ProcessPriority);
            Assert.Equal(ProcessPriorityClass.High, change.Rule!.Priority);
            Assert.Equal(timing == PriorityTiming.UnderLoad, change.Rule.CpuLoad != null);
            Assert.Equal(timing == PriorityTiming.ByWindows, change.Rule.ApplyPriorityViaWindows);
        }

        [Fact]
        public void RemovingThePlan_KeepsItsCoresAndPriority_InTheProcessRule()
        {
            var plan = Plan("game.exe", 1);
            plan.CoreMaskId = HalfMask.Id;
            plan.ProcessPriority = "High";
            plan.Description = "mine";

            var change = Change(new RuleRowData(plan, null), values => values with { PlanGuid = null });

            Assert.True(change.RemoveAssociation);
            Assert.Null(change.Association);
            Assert.Equal([0, 1, 2, 3], change.Cores!);
            Assert.Equal(ProcessPriorityClass.High, change.Rule!.Priority);
            Assert.Equal("mine", change.Rule.Description);
        }

        // The row shows the note of either rule: cleared in one only, the other one would come back.
        [Fact]
        public void ClearingTheNote_ClearsItInBothRules()
        {
            var plan = Plan("game.exe", 1);
            plan.Description = "plan note";
            var change = Change(new RuleRowData(plan, Rule("game") with { Description = "rule note" }), values => values with { Note = string.Empty });

            var saved = new RuleRowData(change.Association, change.Rule);
            Assert.NotNull(saved.Plan);
            Assert.NotNull(saved.Rule);
            Assert.Empty(RuleValues.From(saved, []).Note);
        }

        [Fact]
        public void ChoosingAPlan_ForAProcessRule_AddsAnAssociationWithTheSameRecognition()
        {
            var rule = Rule("game") with { ExecutablePath = @"C:\Games\game.exe" };

            var change = Change(new RuleRowData(null, rule), values => values with { PlanGuid = "plan-2", PlanName = "Plan 2" });

            Assert.True(change.IsNewAssociation);
            Assert.True(change.Association!.MatchByPath);
            Assert.Equal(@"C:\Games\game.exe", change.Association.ExecutablePath);
            Assert.Equal("plan-2", change.Association.PowerPlanGuid);
            Assert.Null(change.Rule);
        }

        [Fact]
        public void RuleOnlyFields_CreateTheProcessRule_WithoutTouchingThePlanRule()
        {
            var change = Change(
                new RuleRowData(Plan("game.exe", 1), null),
                values => values with { MemoryPriority = ProcessMemoryPriority.Low, KeepAwake = true, Color = "#FF0000" });

            Assert.Null(change.Association);
            Assert.Equal(ProcessMemoryPriority.Low, change.Rule!.MemoryPriority);
            Assert.True(change.Rule.PreventSystemSleepWhileRunning);
            Assert.Equal("#FF0000", change.Rule.Color);
        }

        [Fact]
        public void ANewRow_WithNothingChosen_WritesNothing()
        {
            var row = new RuleRowData(null, null) { NewName = "game" };
            var values = RuleValues.From(row, []);

            var change = RuleSave.Plan(row, values, values, []);

            Assert.Null(change.Association);
            Assert.Null(change.Rule);
        }

        private static RuleChange Change(RuleRowData row, Func<RuleValues, RuleValues> edit)
        {
            var before = RuleValues.From(row, [HalfMask]);
            return RuleSave.Plan(row, before, edit(before), [HalfMask]);
        }

        private static ProcessPowerPlanAssociation Plan(string exe, int priority) =>
            new(exe, "plan-1", "Plan 1") { Id = exe, Priority = priority };

        private static PersistentProcessRule Rule(string name, string? id = null) =>
            new() { Id = id ?? "r-" + name, Name = name, ProcessName = name, IsEnabled = true };

        private static PersistentProcessRule WithCores(PersistentProcessRule rule, params int[] cores) => rule with
        {
            ApplyAffinityOnStart = true,
            LegacyAffinityMask = cores.Aggregate(0L, (mask, core) => mask | (1L << core)),
        };

        private static CoreMask Mask(string id, string name, params int[] cores)
        {
            var mask = new CoreMask { Id = id, Name = name };
            foreach (var index in Enumerable.Range(0, 8))
            {
                mask.BoolMask.Add(cores.Contains(index));
            }

            return mask;
        }
    }
}
