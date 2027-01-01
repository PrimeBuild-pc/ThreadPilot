/*
 * ThreadPilot - rules page: one row for each program. A program can have a rule in the power plan file and one in the
 * process rule file; this joins them for the page and says what saving a row writes in each.
 */
namespace ThreadPilot.ViewModels
{
    using System;
    using System.Collections.Generic;
    using System.Diagnostics;
    using System.Linq;
    using ThreadPilot.Models;
    using ThreadPilot.Services;

    public sealed record RuleRowData(ProcessPowerPlanAssociation? Plan, PersistentProcessRule? Rule)
    {
        // The description the Process page gives its rules is not a note of the user.
        internal const string GeneratedDescription = "Created from Process tab action.";

        /// <summary>Gets the program of a row that is not saved yet.</summary>
        public string NewName { get; init; } = string.Empty;

        public string NewPath { get; init; } = string.Empty;

        public bool IsAllGames => this.Rule?.AppliesToAllGames == true || (this.Rule == null && this.Plan == null && this.NewAllGames);

        public bool NewAllGames { get; init; }

        public bool IsStored => this.Plan != null || this.Rule != null;

        public string Name => this.Rule?.AppliesToAllGames == true ? this.Rule.Name
            : WithoutExe(this.Plan?.ExecutableName ?? this.Rule?.ProcessName ?? this.NewName);

        /// <summary>Gets the cores the process rule asks for when the plan rule's mask takes their place.</summary>
        public IReadOnlyList<int>? OverriddenCores(IReadOnlyList<CoreMask> masks)
        {
            var mask = RuleValues.MaskCores(this.Plan?.CoreMaskId, masks);
            var own = RuleValues.RuleCores(this.Rule);
            return mask != null && own != null && !mask.SequenceEqual(own) ? own : null;
        }

        /// <summary>Gets the priority of the process rule when the plan rule's takes its place.</summary>
        public ProcessPriorityClass? OverriddenPriority =>
            RuleValues.Parse(this.Plan?.ProcessPriority) is { } winner && this.Rule?.Priority is { } own && own != winner ? own : null;

        internal static string WithoutExe(string? name)
        {
            var trimmed = name?.Trim() ?? string.Empty;
            return trimmed.EndsWith(".exe", StringComparison.OrdinalIgnoreCase) ? trimmed[..^4] : trimmed;
        }
    }

    public static class RuleRows
    {
        /// <summary>
        /// Plan rules by precedence, then the all-games rule, then the others by name. Two rules share a row only when they
        /// recognize the program the same way, are both on or both off, and each is the only such rule of its file.
        /// </summary>
        public static IReadOnlyList<RuleRowData> Merge(
            IEnumerable<ProcessPowerPlanAssociation> plans, IEnumerable<PersistentProcessRule> rules)
        {
            var planList = PowerPlanRuleSelection.InPrecedence(plans).ToList();
            var ruleList = rules.ToList();
            var planKeys = planList.ToLookup(plan => (Key(plan.MatchByPath ? plan.ExecutablePath : null, plan.ExecutableName), plan.IsEnabled));
            var ruleKeys = ruleList.Where(rule => !rule.AppliesToAllGames)
                .ToLookup(rule => (Key(rule.ExecutablePath, rule.ProcessName), rule.IsEnabled));

            var paired = new Dictionary<ProcessPowerPlanAssociation, PersistentProcessRule>();
            foreach (var group in planKeys)
            {
                var others = ruleKeys[group.Key].ToList();
                if (group.Count() == 1 && others.Count == 1)
                {
                    paired[group.Single()] = others[0];
                }
            }

            var rows = planList.Select(plan => new RuleRowData(plan, paired.GetValueOrDefault(plan))).ToList();
            rows.AddRange(ruleList.Except(paired.Values)
                .Select(rule => new RuleRowData(null, rule))
                .OrderByDescending(row => row.IsAllGames)
                .ThenBy(row => row.Name, StringComparer.OrdinalIgnoreCase));
            return rows;
        }

        private static string Key(string? path, string? name) => string.IsNullOrWhiteSpace(path)
            ? "n:" + RuleRowData.WithoutExe(name).ToUpperInvariant()
            : "p:" + path.Trim().ToUpperInvariant();
    }

    /// <summary>When the CPU priority of a rule is written.</summary>
    public enum PriorityTiming
    {
        AtStart,
        UnderLoad,
        ByWindows,
    }

    /// <summary>What a row shows and lets the user change. Compare with <see cref="Same"/>: the cores are a list.</summary>
    public sealed record RuleValues
    {
        public string Name { get; init; } = string.Empty;

        public string Path { get; init; } = string.Empty;

        public bool MatchByPath { get; init; }

        public bool IsEnabled { get; init; } = true;

        /// <summary>Gets a value indicating whether cores saved on another CPU were chosen again on this one.</summary>
        public bool CoresConfirmed { get; init; }

        /// <summary>Gets the chosen logical processors; null leaves the program's cores alone.</summary>
        public IReadOnlyList<int>? Cores { get; init; }

        public string? PlanGuid { get; init; }

        public string PlanName { get; init; } = string.Empty;

        public string? PowerModeGuid { get; init; }

        public ProcessPriorityClass? Priority { get; init; }

        public PriorityTiming Timing { get; init; }

        public int LoadPercent { get; init; } = 80;

        public int LoadSeconds { get; init; } = CpuLoadCondition.DefaultSeconds;

        public bool LoadPreview { get; init; } = true;

        public ProcessMemoryPriority? MemoryPriority { get; init; }

        public ProcessIoPriority? IoPriority { get; init; }

        public ProcessEfficiencyMode? EfficiencyMode { get; init; }

        public bool KeepAwake { get; init; }

        public CpuAssignmentMode Assignment { get; init; }

        /// <summary>Gets the seconds after which the affinity is checked once; 0 never.</summary>
        public int RecheckSeconds { get; init; } = PersistentProcessRule.DefaultAffinityVerificationDelaySeconds;

        public string? Color { get; init; }

        public string Note { get; init; } = string.Empty;

        public static RuleValues From(RuleRowData row, IReadOnlyList<CoreMask> masks, CpuAssignmentMode defaultAssignment = CpuAssignmentMode.Automatic)
        {
            var plan = row.Plan;
            var rule = row.Rule;
            var planPriority = Parse(plan?.ProcessPriority);
            var description = plan?.Description is { Length: > 0 } own ? own : rule?.Description;
            var path = plan?.ExecutablePath is { Length: > 0 } planPath ? planPath : rule?.ExecutablePath ?? row.NewPath;
            var load = rule?.CpuLoad;
            return new RuleValues
            {
                Name = row.Name,
                Path = path,
                MatchByPath = plan?.MatchByPath ?? !string.IsNullOrWhiteSpace(rule?.ExecutablePath),
                IsEnabled = plan?.IsEnabled ?? rule?.IsEnabled ?? true,
                Cores = MaskCores(plan?.CoreMaskId, masks) ?? RuleCores(rule),
                PlanGuid = string.IsNullOrEmpty(plan?.PowerPlanGuid) ? null : plan.PowerPlanGuid,
                PlanName = plan?.PowerPlanName ?? string.Empty,
                PowerModeGuid = plan?.PowerModeGuid,
                Priority = planPriority ?? rule?.Priority,
                Timing = planPriority != null ? PriorityTiming.AtStart
                    : load != null ? PriorityTiming.UnderLoad
                    : rule?.ApplyPriorityViaWindows == true ? PriorityTiming.ByWindows
                    : PriorityTiming.AtStart,
                LoadPercent = load?.AbovePercent ?? 80,
                LoadSeconds = load?.Seconds ?? CpuLoadCondition.DefaultSeconds,
                LoadPreview = load?.PreviewOnly ?? true,
                MemoryPriority = rule?.MemoryPriority,
                IoPriority = rule?.IoPriority,
                EfficiencyMode = rule?.EfficiencyMode,
                KeepAwake = rule?.PreventSystemSleepWhileRunning == true,
                Assignment = rule?.CpuAssignmentMode ?? defaultAssignment,
                RecheckSeconds = rule == null ? PersistentProcessRule.DefaultAffinityVerificationDelaySeconds
                    : rule.VerifyAffinityAfterStart ? rule.AffinityVerificationDelaySeconds : 0,
                Color = rule?.Color,
                Note = description is null or RuleRowData.GeneratedDescription ? string.Empty : description,
            };
        }

        public bool Same(RuleValues other) => (this with { Cores = null }) == (other with { Cores = null }) && SameCores(this.Cores, other.Cores);

        public static bool SameCores(IReadOnlyCollection<int>? first, IReadOnlyCollection<int>? second) =>
            first == null || second == null ? first == second : first.Order().SequenceEqual(second.Order());

        internal static ProcessPriorityClass? Parse(string? priority) =>
            Enum.TryParse<ProcessPriorityClass>(priority, out var value) && Enum.IsDefined(value) ? value : null;

        internal static IReadOnlyList<int>? MaskCores(string? maskId, IReadOnlyList<CoreMask> masks)
        {
            var mask = string.IsNullOrEmpty(maskId) ? null : masks.FirstOrDefault(candidate => candidate.Id == maskId);
            return mask == null ? null : Indexes(mask.BoolMask);
        }

        internal static IReadOnlyList<int>? RuleCores(PersistentProcessRule? rule)
        {
            if (rule?.ApplyAffinityOnStart != true)
            {
                return null;
            }

            if (rule.CpuSelection?.GlobalLogicalProcessorIndexes is { Count: > 0 } indexes)
            {
                return indexes.Distinct().Order().ToArray();
            }

            return rule.LegacyAffinityMask is { } legacy
                ? Enumerable.Range(0, 64).Where(bit => (unchecked((ulong)legacy) & (1UL << bit)) != 0).ToArray()
                : null;
        }

        internal static IReadOnlyList<int> Indexes(IEnumerable<bool> mask) =>
            mask.Select((on, index) => (on, index)).Where(bit => bit.on).Select(bit => bit.index).ToArray();
    }

    /// <summary>
    /// What saving a row writes. A null <see cref="Association"/> or <see cref="Rule"/> leaves that file as it is;
    /// <see cref="Cores"/> and <see cref="RemoveCores"/> say what happens to the cores of the process rule.
    /// </summary>
    public sealed record RuleChange
    {
        public ProcessPowerPlanAssociation? Association { get; init; }

        public bool IsNewAssociation { get; init; }

        public bool RemoveAssociation { get; init; }

        public PersistentProcessRule? Rule { get; init; }

        public bool IsNewRule { get; init; }

        public IReadOnlyList<int>? Cores { get; init; }

        public bool RemoveCores { get; init; }
    }

    public static class RuleSave
    {
        /// <summary>Writes only what differs between the two values, so that what the row does not show stays as it was.</summary>
        public static RuleChange Plan(RuleRowData row, RuleValues before, RuleValues after, IReadOnlyList<CoreMask> masks)
        {
            var removePlan = row.Plan != null && after.PlanGuid == null;
            var isNewPlan = row.Plan == null && after.PlanGuid != null;
            var association = after.PlanGuid == null ? null : row.Plan?.CreateSnapshot() ?? new ProcessPowerPlanAssociation
            {
                ExecutableName = after.Name,
                ExecutablePath = after.Path,
                MatchByPath = after.MatchByPath,
                IsEnabled = after.IsEnabled,
            };

            var renamed = after.Name != before.Name || after.Path != before.Path || after.MatchByPath != before.MatchByPath;
            var toggled = after.IsEnabled != before.IsEnabled;
            var assignmentChanged = after.Assignment != before.Assignment || after.RecheckSeconds != before.RecheckSeconds;
            var priorityChanged = after.Priority != before.Priority || after.Timing != before.Timing
                || after.LoadPercent != before.LoadPercent || after.LoadSeconds != before.LoadSeconds || after.LoadPreview != before.LoadPreview
                || (removePlan && !string.IsNullOrEmpty(row.Plan!.ProcessPriority));
            var noteChanged = after.Note != before.Note || (removePlan && after.Note.Length > 0);
            var otherRuleFields = assignmentChanged || after.MemoryPriority != before.MemoryPriority || after.IoPriority != before.IoPriority
                || after.EfficiencyMode != before.EfficiencyMode || after.KeepAwake != before.KeepAwake || after.Color != before.Color;

            // The priority at start stays where it is; a program with neither rule gets it in the plan rule.
            var priorityInPlan = association != null && after.Timing == PriorityTiming.AtStart
                && (!string.IsNullOrEmpty(row.Plan?.ProcessPriority) || row.Rule == null);
            var priorityInRule = priorityChanged && !priorityInPlan && after.Priority != null;

            var rule = row.Rule;
            IReadOnlyList<int>? cores = null;
            var removeCores = false;

            // The assignment and the check belong to the process rule: the cores have to be there for them to act.
            var coresChanged = !RuleValues.SameCores(before.Cores, after.Cores)
                || (after.CoresConfirmed && !before.CoresConfirmed)
                || (!string.IsNullOrEmpty(row.Plan?.CoreMaskId) && (removePlan || assignmentChanged));
            if (coresChanged)
            {
                var mask = after.Cores == null ? null
                    : masks.FirstOrDefault(candidate => RuleValues.SameCores(RuleValues.Indexes(candidate.BoolMask), after.Cores));
                var planOnly = association != null && row.Rule == null && !otherRuleFields && !priorityInRule;
                if (association != null)
                {
                    association.CoreMaskId = planOnly ? mask?.Id : null;
                    association.CoreMaskName = planOnly ? mask?.Name : null;
                }

                if (after.Cores == null)
                {
                    removeCores = row.Rule?.ApplyAffinityOnStart == true;
                }
                else if (!planOnly || mask == null)
                {
                    cores = after.Cores;
                }
            }

            var needsRule = cores != null || otherRuleFields || priorityInRule || (noteChanged && association == null && after.Note.Length > 0);
            var isNewRule = rule == null && needsRule;
            if (isNewRule)
            {
                rule = new PersistentProcessRule
                {
                    Name = after.Name,
                    AppliesToAllGames = row.IsAllGames,
                    ProcessName = row.IsAllGames ? null : RuleRowData.WithoutExe(after.Name),
                    ExecutablePath = after.MatchByPath && after.Path.Length > 0 ? after.Path : null,
                    IsEnabled = after.IsEnabled,
                    CpuAssignmentMode = after.Assignment,
                    VerifyAffinityAfterStart = after.RecheckSeconds > 0,
                    AffinityVerificationDelaySeconds = after.RecheckSeconds > 0
                        ? after.RecheckSeconds : PersistentProcessRule.DefaultAffinityVerificationDelaySeconds,
                };
            }

            if (association != null)
            {
                if (renamed)
                {
                    association.ExecutableName = after.Name == before.Name ? association.ExecutableName : after.Name;
                    association.ExecutablePath = after.Path;
                    association.MatchByPath = after.MatchByPath;
                }

                association.IsEnabled = after.IsEnabled;
                association.PowerPlanGuid = after.PlanGuid!;
                association.PowerPlanName = after.PlanName;
                association.PowerModeGuid = after.PowerModeGuid;
                if (noteChanged || isNewPlan)
                {
                    association.Description = after.Note;
                }

                if (priorityChanged)
                {
                    association.ProcessPriority = priorityInPlan ? after.Priority?.ToString() : null;
                }
            }

            if (rule != null)
            {
                if (renamed && !rule.AppliesToAllGames)
                {
                    rule = rule with
                    {
                        ProcessName = after.Name == before.Name ? rule.ProcessName : RuleRowData.WithoutExe(after.Name),
                        ExecutablePath = after.MatchByPath && after.Path.Length > 0 ? after.Path : null,
                    };
                }

                if (toggled)
                {
                    rule = rule with { IsEnabled = after.IsEnabled };
                }

                // A level written in the plan rule leaves the process rule alone, and so does taking the plan away from
                // a rule that has a condition of its own. "No change" empties the priority wherever it is.
                var keepsItsOwn = after.Priority != null && (priorityInPlan
                    || (removePlan && after.Priority == before.Priority && after.Timing == before.Timing
                        && (rule.CpuLoad != null || rule.ApplyPriorityViaWindows)));
                if (priorityChanged && !keepsItsOwn)
                {
                    var timing = after.Priority == null ? PriorityTiming.AtStart : after.Timing;
                    rule = rule with
                    {
                        Priority = after.Priority,
                        ApplyPriorityOnStart = after.Priority != null && timing != PriorityTiming.UnderLoad,
                        ApplyPriorityViaWindows = timing == PriorityTiming.ByWindows,
                        CpuLoad = timing != PriorityTiming.UnderLoad ? null : new CpuLoadCondition
                        {
                            AbovePercent = after.LoadPercent,
                            Seconds = after.LoadSeconds,
                            PreviewOnly = after.LoadPreview,
                        },
                    };
                }

                if (after.MemoryPriority != before.MemoryPriority)
                {
                    rule = rule with { MemoryPriority = after.MemoryPriority, ApplyMemoryPriorityOnStart = after.MemoryPriority != null };
                }

                if (after.IoPriority != before.IoPriority)
                {
                    rule = rule with { IoPriority = after.IoPriority, ApplyIoPriorityOnStart = after.IoPriority != null };
                }

                if (after.EfficiencyMode != before.EfficiencyMode)
                {
                    rule = rule with { EfficiencyMode = after.EfficiencyMode, ApplyEfficiencyModeOnStart = after.EfficiencyMode != null };
                }

                if (assignmentChanged)
                {
                    rule = rule with
                    {
                        CpuAssignmentMode = after.Assignment,
                        VerifyAffinityAfterStart = after.RecheckSeconds > 0,
                        AffinityVerificationDelaySeconds = after.RecheckSeconds > 0 ? after.RecheckSeconds : rule.AffinityVerificationDelaySeconds,
                    };
                }

                rule = rule with
                {
                    PreventSystemSleepWhileRunning = after.KeepAwake,
                    Color = after.Color,
                    Description = noteChanged && (association == null) ? after.Note : rule.Description,
                };
            }

            return new RuleChange
            {
                Association = association != null && (isNewPlan || Differs(association, row.Plan!)) ? association : null,
                IsNewAssociation = isNewPlan,
                RemoveAssociation = removePlan,
                Rule = rule != null && (isNewRule || cores != null || removeCores || rule != row.Rule) ? rule : null,
                IsNewRule = isNewRule,
                Cores = cores,
                RemoveCores = removeCores,
            };
        }

        private static bool Differs(ProcessPowerPlanAssociation first, ProcessPowerPlanAssociation second) =>
            System.Text.Json.JsonSerializer.Serialize(first) != System.Text.Json.JsonSerializer.Serialize(second);
    }
}
