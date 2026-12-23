namespace ThreadPilot.Services
{
    using ThreadPilot.Helpers;
    using ThreadPilot.Models;

    public static class PersistentRuleResolution
    {
        /// <summary>
        /// Matching rules, broadest first: more specific and then more recently edited rules win per setting.
        /// The all-games rule comes first and loses the settings another matching rule applies, so they are
        /// never written (or re-verified) twice.
        /// </summary>
        public static IReadOnlyList<PersistentProcessRule> MatchInApplyOrder(
            IEnumerable<PersistentProcessRule> rules, ProcessModel process, IPersistentProcessRuleMatcher matcher)
        {
            var matches = rules.Where(rule => matcher.IsMatch(rule, process))
                .OrderBy(rule => rule.AppliesToAllGames ? -1 : string.IsNullOrWhiteSpace(rule.ExecutablePath) ? 0 : PathPatternMatcher.HasWildcard(rule.ExecutablePath) ? 1 : 2)
                .ThenBy(rule => rule.ExecutablePath?.Count(character => character is not ('*' or '?')) ?? 0)
                .ThenBy(rule => rule.UpdatedAt)
                .ThenBy(rule => rule.Id, StringComparer.Ordinal)
                .ToArray();

            var specific = matches.Where(rule => !rule.AppliesToAllGames).ToArray();
            for (var index = 0; index < matches.Length && matches[index].AppliesToAllGames; index++)
            {
                matches[index] = matches[index] with
                {
                    ApplyAffinityOnStart = matches[index].ApplyAffinityOnStart && !specific.Any(rule => rule.ApplyAffinityOnStart),
                    ApplyPriorityOnStart = matches[index].ApplyPriorityOnStart && !specific.Any(rule => rule.ApplyPriorityOnStart),
                    ApplyMemoryPriorityOnStart = matches[index].ApplyMemoryPriorityOnStart && !specific.Any(rule => rule.ApplyMemoryPriorityOnStart),
                    ApplyIoPriorityOnStart = matches[index].ApplyIoPriorityOnStart && !specific.Any(rule => rule.ApplyIoPriorityOnStart),
                    ApplyEfficiencyModeOnStart = matches[index].ApplyEfficiencyModeOnStart && !specific.Any(rule => rule.ApplyEfficiencyModeOnStart),
                };
            }

            return matches;
        }

        public static bool HasConflicts(IReadOnlyList<PersistentProcessRule> rules) =>
            rules.Where(r => r.ApplyPriorityOnStart).Select(r => r.Priority).Distinct().Skip(1).Any() ||
            rules.Where(r => r.ApplyMemoryPriorityOnStart).Select(r => r.MemoryPriority).Distinct().Skip(1).Any() ||
            rules.Where(r => r.ApplyIoPriorityOnStart).Select(r => r.IoPriority).Distinct().Skip(1).Any() ||
            rules.Where(r => r.ApplyEfficiencyModeOnStart).Select(r => r.EfficiencyMode).Distinct().Skip(1).Any() ||
            rules.Where(r => r.ApplyAffinityOnStart)
                .Select(r => $"{r.CpuAssignmentMode}:{r.LegacyAffinityMask}:{string.Join(",", (r.CpuSelection?.GlobalLogicalProcessorIndexes ?? []).Order())}")
                .Distinct().Skip(1).Any();
    }
}
