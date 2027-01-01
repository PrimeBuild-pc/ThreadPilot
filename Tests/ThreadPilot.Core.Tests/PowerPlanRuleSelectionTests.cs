/*
 * ThreadPilot - which rule decides the power plan.
 */
namespace ThreadPilot.Core.Tests
{
    using ThreadPilot.Models;
    using ThreadPilot.Services;

    public sealed class PowerPlanRuleSelectionTests
    {
        private static ProcessPowerPlanAssociation Rule(string program, int priority = 0, string? id = null, string? plan = null) =>
            new(program, plan ?? $"plan-{program}", program) { Priority = priority, Id = id ?? program };

        private static ProcessModel Running(int pid, string name, string path = "") =>
            new() { ProcessId = pid, Name = name, ExecutablePath = path };

        private static ProcessMonitorConfiguration Configuration(params ProcessPowerPlanAssociation[] rules) =>
            new() { Associations = rules.ToList() };

        [Fact]
        public void InPrecedence_OrdersByPriorityThenNameThenId()
        {
            var ordered = PowerPlanRuleSelection.InPrecedence(new[]
            {
                Rule("zeta", 0), Rule("Beta", 0, "2"), Rule("beta", 0, "1"), Rule("alpha", 0), Rule("omega", 5),
            });

            Assert.Equal(new[] { "omega", "alpha", "1", "2", "zeta" }, ordered.Select(rule => rule.Id));
        }

        [Fact]
        public void Candidates_TheHighestPriorityRuleWins_WhateverTheProcessOrder()
        {
            var configuration = Configuration(Rule("editor", 1), Rule("game", 2));

            var matches = PowerPlanRuleSelection.Candidates(
                configuration, new[] { Running(1, "editor"), Running(2, "notes"), Running(3, "game") }).ToList();

            Assert.Equal(new[] { 3, 1 }, matches.Select(match => match.Process.ProcessId));
            Assert.Equal("game", matches[0].Association.Id);
        }

        [Fact]
        public void Candidates_WithTheSamePriority_TheSameRuleWinsInAnyProcessOrder()
        {
            var configuration = Configuration(Rule("zeta"), Rule("alpha"));
            var processes = new[] { Running(1, "zeta"), Running(2, "alpha") };

            Assert.Equal("alpha", PowerPlanRuleSelection.Candidates(configuration, processes).First().Association.Id);
            Assert.Equal("alpha", PowerPlanRuleSelection.Candidates(configuration, processes.Reverse()).First().Association.Id);
        }

        [Fact]
        public void Candidates_RuleByPathAndByNameOnTheSameProgram_PrecedenceDecides()
        {
            var byName = Rule("game", 1, "by-name");
            var byPath = Rule("game", 2, "by-path");
            byPath.MatchByPath = true;
            byPath.ExecutablePath = @"C:\Games\game.exe";
            var configuration = Configuration(byName, byPath);

            var matches = PowerPlanRuleSelection.Candidates(
                configuration, new[] { Running(1, "game", @"D:\Other\game.exe"), Running(2, "game", @"C:\Games\game.exe") }).ToList();

            Assert.Equal(("by-path", 2), (matches[0].Association.Id, matches[0].Process.ProcessId));
            Assert.Equal(("by-name", 1), (matches[1].Association.Id, matches[1].Process.ProcessId));
        }

        [Fact]
        public void Candidates_IgnoresDisabledRules()
        {
            var off = Rule("game");
            off.IsEnabled = false;

            Assert.Empty(PowerPlanRuleSelection.Candidates(Configuration(off), new[] { Running(1, "game") }));
        }

        [Theory]
        // winner plan, default, original, written, current => plan, replaced original, replaced written
        [InlineData("game", "def", null, null, "bal", "game", "bal", "game")] // a rule takes over
        [InlineData("video", "def", "bal", "game", "game", "video", "bal", "video")] // one rule after another keeps the first plan
        [InlineData(null, "def", "bal", "game", "game", "def", null, null)] // no rule: the default plan
        [InlineData(null, "", "bal", "game", "game", "bal", null, null)] // no default: the replaced plan comes back
        [InlineData(null, "", "bal", "game", "hand", null, null, null)] // chosen by hand since: it stays
        [InlineData(null, "", null, null, "bal", null, null, null)]
        [InlineData("video", "", "bal", "game", "hand", "video", "hand", "video")] // the hand-chosen plan is the one to come back
        [InlineData("game", "", "bal", "game", "game", "game", "bal", "game")] // already in use: nothing to remember anew
        [InlineData("bal", "", null, null, "bal", "bal", null, null)]
        [InlineData("game", "", null, null, null, "game", null, null)] // the plan in use cannot be told
        public void Resolve_FollowsTheService(
            string? winnerPlan, string? defaultPlan, string? original, string? written, string? current,
            string? plan, string? replacedOriginal, string? replacedWritten)
        {
            var winner = winnerPlan == null ? null : Rule("game", plan: winnerPlan);
            var replaced = original == null ? null : new ReplacedPowerPlan(original, written!);

            var outcome = PowerPlanRuleSelection.Resolve(winner, defaultPlan, replaced, current);

            Assert.Equal(plan, outcome.PlanGuid);
            Assert.Same(winner, outcome.Winner);
            Assert.Equal(replacedOriginal == null ? null : new ReplacedPowerPlan(replacedOriginal, replacedWritten!), outcome.Replaced);
        }
    }
}
