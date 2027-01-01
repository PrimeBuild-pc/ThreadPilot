namespace ThreadPilot.Models
{
    using System;
    using System.Collections.Generic;
    using System.Linq;
    using ThreadPilot.Helpers;

    public enum CoreTier
    {
        Standard,
        Performance,
        Efficiency,
    }

    public sealed record CoreMapGroup(string Name, CoreTier Tier, IReadOnlyList<IReadOnlyList<int>> PhysicalCores)
    {
        public IReadOnlyList<int> Indexes { get; } = PhysicalCores.SelectMany(core => core).ToArray();
    }

    public sealed record CorePreset(string Name, IReadOnlyList<int> Cores);

    /// <summary>
    /// The processor as the core strip draws it: groups of physical cores, each with its logical processors
    /// (<see cref="ProcessorRef.GlobalIndex"/>).
    /// </summary>
    public sealed class CoreMap
    {
        private CoreMap(IReadOnlyList<CoreMapGroup> groups)
        {
            this.Groups = groups;
            this.LogicalCount = groups.Sum(group => group.Indexes.Count);
        }

        public IReadOnlyList<CoreMapGroup> Groups { get; }

        public int LogicalCount { get; }

        /// <summary>Built on every read, so the names follow a language change.</summary>
        public IReadOnlyList<CorePreset> Presets
        {
            get
            {
                var all = this.Groups.SelectMany(group => group.Indexes).Order().ToArray();
                var presets = new List<CorePreset>();
                if (this.Groups.Count > 1)
                {
                    presets.AddRange(this.Groups.Select(group => new CorePreset(group.Name, group.Indexes)));
                }

                var core0 = this.Groups.SelectMany(group => group.PhysicalCores).FirstOrDefault(core => core.Contains(0));
                if (core0 != null && core0.Count < all.Length)
                {
                    presets.Add(new CorePreset(UiText.Text("CoreMap_WithoutCore0", "Without core 0"), all.Except(core0).ToArray()));
                }

                presets.Add(new CorePreset(UiText.Text("CoreMap_All", "All"), all));
                return presets;
            }
        }

        public static CoreMap From(CpuTopologySnapshot topology)
        {
            ArgumentNullException.ThrowIfNull(topology);
            var processors = topology.LogicalProcessors;

            var classes = processors
                .Select(p => topology.TryGetEfficiencyClass(p, out var value) ? (int?)value : null)
                .ToList();
            if (classes.All(c => c != null) && classes.Distinct().Count() > 1)
            {
                // Every class below the top one counts as an E-core (low power E-cores included), as the saved masks do.
                var top = classes.Max();
                return new CoreMap(processors
                    .GroupBy(p => topology.TryGetEfficiencyClass(p, out var value) && value == top)
                    .OrderBy(group => group.Min(p => p.GlobalIndex))
                    .Select(group => Group(
                        topology,
                        group.Key ? "P-core" : "E-core",
                        group.Key ? CoreTier.Performance : CoreTier.Efficiency,
                        group))
                    .ToArray());
            }

            var caches = processors
                .Select(p => topology.TryGetLastLevelCacheIndex(p, out var value) ? (int?)value : null)
                .ToList();
            if (caches.All(c => c != null) && caches.Distinct().Count() > 1)
            {
                return new CoreMap(processors
                    .GroupBy(p => topology.TryGetLastLevelCacheIndex(p, out var value) ? value : 0)
                    .OrderBy(group => group.Min(p => p.GlobalIndex))
                    .Select((group, ccd) => Group(topology, $"CCD {ccd}", CoreTier.Standard, group))
                    .ToArray());
            }

            return new CoreMap([Group(topology, "Core", CoreTier.Standard, processors)]);
        }

        public static string Ranges(IEnumerable<int> cores)
        {
            var sorted = cores.Distinct().Order().ToArray();
            var ranges = new List<string>();
            for (var i = 0; i < sorted.Length; i++)
            {
                var first = i;
                while (i + 1 < sorted.Length && sorted[i + 1] == sorted[i] + 1)
                {
                    i++;
                }

                ranges.Add(i == first ? $"{sorted[i]}" : $"{sorted[first]}–{sorted[i]}");
            }

            return string.Join(", ", ranges);
        }

        public string Describe(IReadOnlyCollection<int>? cores)
        {
            if (cores == null)
            {
                return UiText.Text("CoreMap_NotTouched", "Not touched");
            }

            if (cores.Count == 0)
            {
                return UiText.Text("CoreMap_NoneChosen", "No core chosen");
            }

            var chosen = cores.ToHashSet();
            return this.Presets.FirstOrDefault(preset => chosen.SetEquals(preset.Cores))?.Name
                ?? UiText.Text("CoreMap_Cores", "Cores {0}", Ranges(chosen));
        }

        private static CoreMapGroup Group(CpuTopologySnapshot topology, string name, CoreTier tier, IEnumerable<ProcessorRef> processors)
        {
            // Without a core index each logical processor stands alone (a negative key never clashes with a real core).
            var cores = processors
                .GroupBy(p => topology.TryGetCoreIndex(p, out var core) ? core : -1 - p.GlobalIndex)
                .Select(core => (IReadOnlyList<int>)core.Select(p => p.GlobalIndex).Order().ToArray())
                .OrderBy(core => core[0])
                .ToArray();
            return new CoreMapGroup(name, tier, cores);
        }
    }
}
