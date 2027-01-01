/*
 * ThreadPilot - what would happen to the power plan if a program were opened or closed.
 */
namespace ThreadPilot.Core.Tests
{
    using ThreadPilot.Models;
    using ThreadPilot.Services;

    public sealed class PowerPlanForecastTests
    {
        private static ProcessPowerPlanAssociation Rule(string program, int priority, string plan, bool enabled = true) =>
            new(program, plan, plan) { Priority = priority, Id = program, IsEnabled = enabled };

        private static ProcessModel[] Running(params string[] names) =>
            names.Select((name, i) => new ProcessModel { ProcessId = i + 1, Name = name }).ToArray();

        private static ProcessMonitorConfiguration Configuration(string defaultPlan, params ProcessPowerPlanAssociation[] rules) =>
            new() { Associations = rules.ToList(), DefaultPowerPlanGuid = defaultPlan };

        // The prototype: the game decides, the editor is open and next, the backup is closed.
        private static ProcessMonitorConfiguration Rules(string defaultPlan = "") =>
            Configuration(defaultPlan, Rule("game", 3, "turbo"), Rule("editor", 2, "high"), Rule("backup", 1, "night"));

        private static PowerPlanForecast Predict(
            ProcessMonitorConfiguration configuration,
            ProcessModel[] running,
            string? ruleId = null,
            string current = "turbo",
            ReplacedPowerPlan? replaced = null,
            bool monitoring = true,
            bool chosenByHand = false,
            string[]? plans = null) =>
            PowerPlanForecast.Predict(
                configuration, running, replaced, current, monitoring, chosenByHand, ruleId,
                plans ?? ["turbo", "high", "night", "balanced", "mine"]);

        private static (PowerPlanForecastKind, string?, string?, string?) Facts(PowerPlanForecast forecast) =>
            (forecast.Kind, forecast.PlanGuid, forecast.Program?.Id, forecast.By?.Id);

        // The plan a rule asks for, or the one to go back to, can have been deleted: Windows refuses it and keeps the one in use.
        [Theory]
        [InlineData("game editor", null, "", null, PowerPlanForecastKind.CloseMissing)]
        [InlineData("game editor", "game", "", null, PowerPlanForecastKind.CloseMissing)]
        [InlineData("game", null, "gone", null, PowerPlanForecastKind.CloseMissing)]
        [InlineData("game", null, "", "gone", PowerPlanForecastKind.CloseMissing)]
        [InlineData("", "game", "", null, PowerPlanForecastKind.OpenMissing)]
        public void APlanThatNoLongerExists_IsNotForecast(
            string open, string? ruleId, string defaultPlan, string? back, PowerPlanForecastKind expected)
        {
            var forecast = Predict(
                Rules(defaultPlan),
                Running(open.Split(' ', StringSplitOptions.RemoveEmptyEntries)),
                ruleId,
                current: open.Length == 0 ? "balanced" : "turbo",
                replaced: back == null ? null : new ReplacedPowerPlan(back, "turbo"),
                plans: open.Length == 0 ? ["balanced"] : ["turbo", "balanced"]);

            Assert.Equal((expected, null), (forecast.Kind, forecast.PlanGuid));
        }

        [Fact]
        public void MonitoringOff_NothingWillChange_WhateverIsPointedAt()
        {
            var forecast = Predict(Rules(), Running("game"), ruleId: "editor", monitoring: false);

            Assert.Equal((PowerPlanForecastKind.MonitoringOff, null, null, null), Facts(forecast));
        }

        [Fact]
        public void ClosingTheProgramInCharge_GivesTheNextOpenRule()
        {
            var forecast = Predict(Rules(), Running("game", "editor"));

            Assert.Equal((PowerPlanForecastKind.CloseWinner, "high", "game", "editor"), Facts(forecast));
        }

        [Fact]
        public void ClosingTheOnlyProgram_GivesTheDefaultPlan()
        {
            var forecast = Predict(Rules(defaultPlan: "balanced"), Running("game"));

            Assert.Equal((PowerPlanForecastKind.CloseWinnerNoRule, "balanced", "game", null), Facts(forecast));
        }

        [Fact]
        public void WithoutADefault_ClosingTheOnlyProgram_GivesBackTheReplacedPlan()
        {
            var forecast = Predict(Rules(), Running("game"), replaced: new ReplacedPowerPlan("balanced", "turbo"));

            Assert.Equal((PowerPlanForecastKind.CloseWinnerNoRule, "balanced", "game", null), Facts(forecast));
        }

        [Fact]
        public void WithNothingToGoBackTo_ClosingTheOnlyProgram_LeavesThePlan()
        {
            var forecast = Predict(Rules(), Running("game"));

            Assert.Equal((PowerPlanForecastKind.CloseWinnerStays, "turbo", "game", null), Facts(forecast));
        }

        [Fact]
        public void AReplacedPlanOvertakenByAnotherChoice_IsNotGivenBack()
        {
            var forecast = Predict(Rules(), Running("game"), current: "mine", replaced: new ReplacedPowerPlan("balanced", "turbo"));

            Assert.Equal((PowerPlanForecastKind.CloseWinnerStays, "mine", "game", null), Facts(forecast));
        }

        [Fact]
        public void APlanChosenByHand_StaysUntilSomethingOpensOrCloses()
        {
            var forecast = Predict(Rules(), Running("game"), current: "balanced", chosenByHand: true);

            Assert.Equal((PowerPlanForecastKind.ManualStays, null, null, null), Facts(forecast));
        }

        [Fact]
        public void AfterAChoiceByHand_OpeningALowerProgram_StillBringsBackTheOneInCharge()
        {
            var forecast = Predict(Rules(), Running("game"), ruleId: "backup", current: "balanced", chosenByHand: true);

            Assert.Equal((PowerPlanForecastKind.OpenFor, "turbo", "backup", "game"), Facts(forecast));
        }

        [Fact]
        public void WithNoRuleOpen_ThePlanChangesWhenOneOpens()
        {
            Assert.Equal((PowerPlanForecastKind.Idle, null, null, null), Facts(Predict(Rules(), Running("notes"))));
        }

        [Fact]
        public void WithoutRules_ThePlanStays()
        {
            var configuration = Configuration(string.Empty, Rule("game", 1, "turbo", enabled: false));

            Assert.Equal((PowerPlanForecastKind.NoRules, null, null, null), Facts(Predict(configuration, Running("game"))));
        }

        [Fact]
        public void ARuleThatIsOff_SaysSo()
        {
            var configuration = Configuration(string.Empty, Rule("game", 2, "turbo"), Rule("editor", 1, "high", enabled: false));

            var forecast = Predict(configuration, Running("game"), ruleId: "editor");

            Assert.Equal((PowerPlanForecastKind.RuleOff, null, "editor", null), Facts(forecast));
        }

        [Fact]
        public void OpeningAProgramHigherUp_ChangesToItsPlan()
        {
            var forecast = Predict(Rules(), Running("editor"), ruleId: "game", current: "high");

            Assert.Equal((PowerPlanForecastKind.Open, "turbo", "game", "game"), Facts(forecast));
        }

        [Fact]
        public void OpeningAProgramLowerDown_ChangesNothing()
        {
            var forecast = Predict(Rules(), Running("game"), ruleId: "backup");

            Assert.Equal((PowerPlanForecastKind.SameOpen, null, "backup", "game"), Facts(forecast));
        }

        [Fact]
        public void ClosingAProgramThatDoesNotDecide_ChangesNothing()
        {
            var forecast = Predict(Rules(), Running("game", "editor"), ruleId: "editor");

            Assert.Equal((PowerPlanForecastKind.SameClose, null, "editor", "game"), Facts(forecast));
        }

        [Fact]
        public void PointingAtTheProgramInCharge_TellsWhatClosingItWouldDo()
        {
            var forecast = Predict(Rules(), Running("game", "editor"), ruleId: "game");

            Assert.Equal((PowerPlanForecastKind.Close, "high", "game", "editor"), Facts(forecast));
        }

        [Fact]
        public void PointingAtTheOnlyProgram_WithADefault_TellsThePlanThatReturns()
        {
            var forecast = Predict(Rules(defaultPlan: "balanced"), Running("game"), ruleId: "game");

            Assert.Equal((PowerPlanForecastKind.CloseNoRule, "balanced", "game", null), Facts(forecast));
        }

        [Fact]
        public void PointingAtTheOnlyProgram_WithNothingToGoBackTo_ChangesNothing()
        {
            var forecast = Predict(Rules(), Running("game"), ruleId: "game");

            Assert.Equal((PowerPlanForecastKind.SameCloseNoRule, null, "game", null), Facts(forecast));
        }

        [Fact]
        public void OpeningTheOnlyProgramWhosePlanIsAlreadyInUse_ChangesNothing()
        {
            var forecast = Predict(Rules(), Running(), ruleId: "game");

            Assert.Equal((PowerPlanForecastKind.SameOpenNoRule, null, "game", null), Facts(forecast));
        }
    }
}
