/*
 * ThreadPilot - what would happen to the power plan if a program were opened or closed.
 */
namespace ThreadPilot.Services
{
    using System;
    using System.Collections.Generic;
    using System.Linq;
    using ThreadPilot.Models;

    /// <summary>One sentence of the Power plans page each; "NoRule" means no rule would be in charge afterwards.</summary>
    public enum PowerPlanForecastKind
    {
        MonitoringOff,
        ManualStays,
        Idle,
        NoRules,
        RuleOff,
        CloseWinner,
        CloseWinnerNoRule,
        CloseWinnerStays,
        Close,
        CloseNoRule,
        Open,
        OpenFor,
        SameClose,
        SameCloseNoRule,
        SameOpen,
        SameOpenNoRule,
        CloseMissing,
        OpenMissing,
    }

    /// <summary>
    /// <see cref="PlanGuid"/> is the plan to draw as coming next, null when there is none to draw; <see cref="Program"/>
    /// is the rule opened or closed, <see cref="By"/> the one in charge afterwards.
    /// </summary>
    public sealed record PowerPlanForecast(
        PowerPlanForecastKind Kind,
        string? PlanGuid = null,
        ProcessPowerPlanAssociation? Program = null,
        ProcessPowerPlanAssociation? By = null)
    {
        public static PowerPlanForecast Predict(
            ProcessMonitorConfiguration configuration,
            IEnumerable<ProcessModel> running,
            ReplacedPowerPlan? replaced,
            string? currentPlanGuid,
            bool monitoring,
            bool chosenByHand,
            string? ruleId,
            IReadOnlyCollection<string> plans)
        {
            if (!monitoring)
            {
                return new(PowerPlanForecastKind.MonitoringOff);
            }

            var open = running.ToList();
            var winner = InCharge(configuration, open);
            var pointed = configuration.Associations.FirstOrDefault(rule => rule.Id == ruleId);
            if (pointed == null)
            {
                if (chosenByHand)
                {
                    return new(PowerPlanForecastKind.ManualStays);
                }

                if (winner == null)
                {
                    return new(configuration.GetEnabledAssociations().Any()
                        ? PowerPlanForecastKind.Idle
                        : PowerPlanForecastKind.NoRules);
                }
            }
            else if (!pointed.IsEnabled)
            {
                return new(PowerPlanForecastKind.RuleOff, Program: pointed);
            }

            var program = pointed ?? winner!;
            var isOpen = open.Any(program.MatchesProcess);
            var after = isOpen
                ? InCharge(configuration, open.Where(process => !program.MatchesProcess(process)))
                : PowerPlanRuleSelection.InPrecedence(winner == null ? new[] { program } : new[] { program, winner }).First();
            var plan = PowerPlanRuleSelection.Resolve(after, configuration.DefaultPowerPlanGuid, replaced, currentPlanGuid).PlanGuid
                ?? currentPlanGuid;
            var same = string.Equals(plan, currentPlanGuid, StringComparison.OrdinalIgnoreCase);

            // Windows refuses a plan that was deleted: the one in use stays. An empty list means the plans could not be read.
            if (!same && plan != null && plans.Count > 0 && !plans.Contains(plan, StringComparer.OrdinalIgnoreCase))
            {
                return new(isOpen ? PowerPlanForecastKind.CloseMissing : PowerPlanForecastKind.OpenMissing, Program: program);
            }

            if (pointed == null)
            {
                var kind = after != null ? PowerPlanForecastKind.CloseWinner
                    : same ? PowerPlanForecastKind.CloseWinnerStays
                    : PowerPlanForecastKind.CloseWinnerNoRule;
                return new(kind, plan, program, after);
            }

            // The rule in charge afterwards, unless it is the one being opened.
            var other = after != null && after.Id != program.Id ? after : null;
            if (same)
            {
                return other != null
                    ? new(isOpen ? PowerPlanForecastKind.SameClose : PowerPlanForecastKind.SameOpen, Program: program, By: other)
                    : new(isOpen ? PowerPlanForecastKind.SameCloseNoRule : PowerPlanForecastKind.SameOpenNoRule, Program: program);
            }

            if (isOpen)
            {
                return new(after != null ? PowerPlanForecastKind.Close : PowerPlanForecastKind.CloseNoRule, plan, program, after);
            }

            return new(other == null ? PowerPlanForecastKind.Open : PowerPlanForecastKind.OpenFor, plan, program, after);
        }

        private static ProcessPowerPlanAssociation? InCharge(ProcessMonitorConfiguration configuration, IEnumerable<ProcessModel> running) =>
            PowerPlanRuleSelection.Candidates(configuration, running).FirstOrDefault()?.Association;
    }

}
