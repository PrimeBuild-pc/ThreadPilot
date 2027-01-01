namespace ThreadPilot.Services
{
    using System;
    using System.Collections.Generic;
    using System.Linq;
    using ThreadPilot.Models;

    /// <summary>The plan that was active before the rules took over, and the one they set: only used without a default plan.</summary>
    public sealed record ReplacedPowerPlan(string Original, string Written);

    public sealed record PowerPlanRuleMatch(ProcessModel Process, ProcessPowerPlanAssociation Association);

    /// <summary>A null <see cref="PlanGuid"/> means the plan in use stays.</summary>
    public sealed record PowerPlanOutcome(string? PlanGuid, ProcessPowerPlanAssociation? Winner, ReplacedPowerPlan? Replaced);

    /// <summary>Which rule decides the power plan: the monitor applies it, and the pages use it to tell what would happen.</summary>
    public static class PowerPlanRuleSelection
    {
        public static IOrderedEnumerable<ProcessPowerPlanAssociation> InPrecedence(IEnumerable<ProcessPowerPlanAssociation> rules) =>
            rules.OrderByDescending(rule => rule.Priority)
                .ThenBy(rule => rule.ExecutableName, StringComparer.OrdinalIgnoreCase)
                .ThenBy(rule => rule.Id, StringComparer.Ordinal);

        /// <summary>The running programs that have a rule, the one in charge first.</summary>
        public static IEnumerable<PowerPlanRuleMatch> Candidates(ProcessMonitorConfiguration configuration, IEnumerable<ProcessModel> running)
        {
            var rules = configuration.GetEnabledAssociations().ToList();
            return running
                .Select(process => (Process: process, Rank: rules.FindIndex(rule => rule.MatchesProcess(process))))
                .Where(match => match.Rank >= 0)
                .OrderBy(match => match.Rank)
                .Select(match => new PowerPlanRuleMatch(match.Process, rules[match.Rank]));
        }

        /// <summary>The plan to use, and what will have been replaced once it is in use.</summary>
        public static PowerPlanOutcome Resolve(
            ProcessPowerPlanAssociation? winner, string? defaultPlanGuid, ReplacedPowerPlan? replaced, string? currentPlanGuid)
        {
            replaced = StillReplaced(replaced, currentPlanGuid);
            var planGuid = winner?.PowerPlanGuid ?? defaultPlanGuid;
            if (winner == null && string.IsNullOrEmpty(planGuid))
            {
                planGuid = replaced?.Original;
            }

            if (string.IsNullOrEmpty(planGuid))
            {
                return new PowerPlanOutcome(null, winner, replaced);
            }

            if (!string.Equals(planGuid, currentPlanGuid, StringComparison.OrdinalIgnoreCase))
            {
                replaced = winner == null || string.IsNullOrEmpty(currentPlanGuid)
                    ? null
                    : new ReplacedPowerPlan(replaced?.Original ?? currentPlanGuid, planGuid);
            }

            return new PowerPlanOutcome(planGuid, winner, replaced);
        }

        /// <summary>Null when someone chose another plan since the rules wrote theirs: that one stays.</summary>
        internal static ReplacedPowerPlan? StillReplaced(ReplacedPowerPlan? replaced, string? currentPlanGuid) =>
            replaced != null && !string.IsNullOrEmpty(currentPlanGuid)
                && !string.Equals(replaced.Written, currentPlanGuid, StringComparison.OrdinalIgnoreCase)
                ? null
                : replaced;
    }
}
