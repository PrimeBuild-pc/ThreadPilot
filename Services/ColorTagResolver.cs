/*
 * ThreadPilot - which color tag a process gets from the rules and core masks that match it.
 */
namespace ThreadPilot.Services
{
    using System;
    using System.Collections.Generic;
    using System.Linq;
    using ThreadPilot.Helpers;
    using ThreadPilot.Models;

    /// <summary><see cref="Active"/> is false when only a disabled rule matches.</summary>
    public readonly record struct ProcessColorTag(string? Color, bool Active);

    /// <summary>
    /// Built once per list refresh from the colored rules and profiles only, so a setup without colors costs
    /// nothing per process. A rule without its own color takes the one of the mask with the same CPUs.
    /// </summary>
    public sealed class ColorTagResolver
    {
        private readonly IPersistentProcessRuleMatcher matcher;
        private readonly List<PersistentProcessRule> rules = new();
        private readonly Dictionary<string, ProcessColorTag> ruleTags = new(StringComparer.Ordinal);
        private readonly List<(ProcessPowerPlanAssociation Probe, ProcessColorTag Tag)> profiles = new();

        public ColorTagResolver(
            IPersistentProcessRuleMatcher matcher,
            IEnumerable<PersistentProcessRule> allRules,
            IEnumerable<ProcessPowerPlanAssociation> associations,
            IEnumerable<CoreMask> masks)
        {
            this.matcher = matcher;
            var coloredMasks = masks
                .Select(mask => (Mask: mask, Color: ColorTag.Normalize(mask.Color)))
                .Where(entry => entry.Color != null)
                .ToArray();

            foreach (var rule in allRules)
            {
                var color = ColorTag.Normalize(rule.Color)
                    ?? (rule.ApplyAffinityOnStart ? coloredMasks.FirstOrDefault(entry => SameCpus(rule, entry.Mask)).Color : null);
                if (color != null)
                {
                    // The matcher skips disabled rules; they are matched here to show them as inactive.
                    this.rules.Add(rule with { IsEnabled = true });
                    this.ruleTags[rule.Id] = new ProcessColorTag(color, rule.IsEnabled);
                }
            }

            foreach (var association in associations)
            {
                var color = coloredMasks.FirstOrDefault(entry => entry.Mask.Id == association.CoreMaskId).Color;
                if (color != null)
                {
                    var probe = association.CreateSnapshot();
                    probe.IsEnabled = true;
                    this.profiles.Add((probe, new ProcessColorTag(color, association.IsEnabled)));
                }
            }
        }

        public bool IsEmpty => this.rules.Count == 0 && this.profiles.Count == 0;

        /// <summary>Enabled rule, then enabled profile, then disabled rule, then disabled profile.</summary>
        public ProcessColorTag Resolve(ProcessModel process)
        {
            var fromRules = default(ProcessColorTag);
            if (this.rules.Count > 0)
            {
                // Apply order: the most specific, most recently edited rule comes last and wins.
                foreach (var rule in PersistentRuleResolution.MatchInApplyOrder(this.rules, process, this.matcher))
                {
                    var tag = this.ruleTags[rule.Id];
                    if (tag.Active || !fromRules.Active)
                    {
                        fromRules = tag;
                    }
                }
            }

            if (fromRules.Active)
            {
                return fromRules;
            }

            var fromProfiles = default(ProcessColorTag);
            foreach (var (probe, tag) in this.profiles)
            {
                if ((tag.Active || fromProfiles.Color == null) && probe.MatchesProcess(process))
                {
                    fromProfiles = tag;
                    if (tag.Active)
                    {
                        return tag;
                    }
                }
            }

            return fromRules.Color != null ? fromRules : fromProfiles;
        }

        private static bool SameCpus(PersistentProcessRule rule, CoreMask mask)
        {
            var cpus = rule.CpuSelection?.GlobalLogicalProcessorIndexes;
            if (cpus is { Count: > 0 })
            {
                var selected = mask.BoolMask.Select((on, index) => (on, index)).Where(bit => bit.on).Select(bit => bit.index);
                return selected.SequenceEqual(cpus.Order());
            }

            return rule.LegacyAffinityMask is { } legacy && mask.BoolMask.Count <= 64 && legacy == mask.ToProcessorAffinity();
        }
    }
}
