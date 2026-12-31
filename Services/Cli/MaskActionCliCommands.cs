namespace ThreadPilot.Services.Cli
{
    using System;
    using System.Collections.Generic;
    using System.Linq;
    using System.Threading.Tasks;
    using ThreadPilot.Cli.Protocol;
    using ThreadPilot.Models;

    /// <summary>The "mask" group, write side: create, edit, duplicate, delete (same guardrails as the Masks tab).</summary>
    public static class MaskActionCliCommands
    {
        private const string BaselineName = "All Cores";

        /// <summary>onUi: AvailableMasks is bound to the Masks tab, so these run on the UI thread, and so no ConfigureAwait(false) here.</summary>
        public static void Register(
            CliCommandDispatcher dispatcher,
            ICoreMaskService masks,
            ICpuTopologyService topology,
            Func<Func<Task>, Task>? onUi = null)
        {
            dispatcher.RegisterWrite("mask.create", (args, dryRun, _) => TopologyCliCommands.OnUi(onUi, async Task<object?> () =>
            {
                var name = CliArgs.Required(args, "name").Trim();
                EnsureNameFree(masks, name, null);
                var cores = RequireCores(args, masks, topology)!;
                var description = CliArgs.String(args, "description") ?? $"Created with tp at {DateTime.Now:HH:mm:ss}";
                var after = Describe(cores);
                var color = CliArgs.Color(args, "color");
                if (dryRun)
                {
                    return new[] { CliChange.Planned(name, "mask", null, after) };
                }

                var created = await masks.CreateMaskAsync(name, description, cores);
                if (!string.IsNullOrEmpty(color))
                {
                    created.Color = color;
                    await masks.UpdateMaskAsync(created);
                }

                return new[] { new CliChange(created.Name, "mask", null, after, CliChange.Applied) };
            }));

            dispatcher.RegisterWrite("mask.edit", (args, dryRun, _) => TopologyCliCommands.OnUi(onUi, async Task<object?> () =>
            {
                var mask = TopologyCliCommands.Find(masks, CliArgs.Required(args, "mask"));
                var name = CliArgs.String(args, "name")?.Trim();
                var description = CliArgs.String(args, "description");
                var enabled = CliArgs.OptionalBool(args, "enabled");
                var cores = RequireCores(args, masks, topology, optional: true);
                var color = CliArgs.Color(args, "color");
                if (name is null && description is null && enabled is null && cores is null && color is null)
                {
                    throw new ArgumentException("Nothing to change: give --name, --description, --cores, --affinity, --enabled or --color.");
                }

                if (name is not null)
                {
                    if (name.Length == 0)
                    {
                        throw new ArgumentException("'name' cannot be empty.");
                    }

                    EnsureNameFree(masks, name, mask);
                }

                var changes = new List<CliChange>();
                void Plan(string setting, string? before, string? after)
                {
                    if (after is not null)
                    {
                        changes.Add(dryRun ? CliChange.Planned(mask.Name, setting, before, after) : new CliChange(mask.Name, setting, before, after, before == after ? CliChange.Unchanged : CliChange.Applied));
                    }
                }

                var label = mask.Name;
                Plan("name", mask.Name, name);
                Plan("description", mask.Description, description);
                Plan("enabled", mask.IsEnabled ? "yes" : "no", enabled is null ? null : enabled.Value ? "yes" : "no");
                Plan("cores", Describe(mask.BoolMask), cores is null ? null : Describe(cores));
                Plan("color", mask.Color ?? "none", color is null ? null : color.Length == 0 ? "none" : color);
                changes = changes.Select(c => c with { Target = label }).ToList();
                if (dryRun || changes.All(c => c.Status == CliChange.Unchanged))
                {
                    return changes;
                }

                if (name is not null)
                {
                    mask.Name = name;
                }

                if (description is not null)
                {
                    mask.Description = description;
                }

                if (enabled is { } e)
                {
                    mask.IsEnabled = e;
                }

                if (color is not null)
                {
                    mask.Color = color.Length == 0 ? null : color;
                }

                if (cores is not null)
                {
                    // Only the bits that differ, in place: the Masks tab auto-saves on every collection change, as one click does.
                    if (mask.BoolMask.Count == cores.Length)
                    {
                        for (var i = 0; i < cores.Length; i++)
                        {
                            if (mask.BoolMask[i] != cores[i])
                            {
                                mask.BoolMask[i] = cores[i];
                            }
                        }
                    }
                    else
                    {
                        mask.BoolMask.Clear();
                        foreach (var on in cores)
                        {
                            mask.BoolMask.Add(on);
                        }
                    }

                    // The stored CpuSelection no longer matches: let the save rebuild it from the new bits.
                    mask.CpuSelection = null;
                    mask.CpuSelectionMigration = null;
                }

                await masks.UpdateMaskAsync(mask);
                return changes;
            }));

            dispatcher.RegisterWrite("mask.duplicate", (args, dryRun, _) => TopologyCliCommands.OnUi(onUi, async Task<object?> () =>
            {
                var source = TopologyCliCommands.Find(masks, CliArgs.Required(args, "mask"));
                var clone = source.Clone();
                if (CliArgs.String(args, "name")?.Trim() is { Length: > 0 } name)
                {
                    clone.Name = name;
                }

                EnsureNameFree(masks, clone.Name, null);
                if (dryRun)
                {
                    return new[] { CliChange.Planned(clone.Name, "mask", null, Describe(clone.BoolMask)) };
                }

                masks.AvailableMasks.Add(clone);
                await masks.SaveMasksAsync();
                return new[] { new CliChange(clone.Name, "mask", null, Describe(clone.BoolMask), CliChange.Applied) };
            }));

            dispatcher.RegisterWrite("mask.delete", (args, dryRun, _) => TopologyCliCommands.OnUi(onUi, async Task<object?> () =>
            {
                var mask = TopologyCliCommands.Find(masks, CliArgs.Required(args, "mask"));
                if (mask.Name == BaselineName || mask.IsDefault)
                {
                    throw new ArgumentException($"'{mask.Name}' is the baseline mask and cannot be deleted: every process falls back to it.");
                }

                if (await masks.IsMaskActivelyAppliedAsync(mask.Id))
                {
                    throw new ArgumentException($"Mask '{mask.Name}' is applied to a running process: change the affinity of that process first.");
                }

                var profiles = (await masks.GetProfilesReferencingMaskAsync(mask.Id)).ToList();
                var changes = profiles
                    .Select(p => new CliChange(p, "mask", mask.Name, BaselineName, dryRun ? CliChange.WouldChange : CliChange.Applied))
                    .ToList();
                changes.Add(new CliChange(mask.Name, "mask", Describe(mask.BoolMask), "deleted", dryRun ? CliChange.WouldChange : CliChange.Applied));
                if (dryRun)
                {
                    return changes;
                }

                // The Masks tab asks first, then moves the profiles that use the mask to "All Cores": tp's --yes is that answer.
                if (profiles.Count > 0)
                {
                    await masks.UpdateProfilesToDefaultMaskAsync(mask.Id);
                }

                await masks.DeleteMaskAsync(mask.Id);
                return changes;
            }));
        }

        /// <summary>The CPUs of --cores (a list like 0-7,16) or --affinity (hex, list, mask or preset); required unless optional.</summary>
        private static bool[]? RequireCores(System.Text.Json.JsonElement args, ICoreMaskService masks, ICpuTopologyService topology, bool optional = false)
        {
            var list = CliArgs.String(args, "cores");
            var affinity = CliArgs.String(args, "affinity");
            if (list is not null && affinity is not null)
            {
                throw new ArgumentException("Give --cores or --affinity, not both.");
            }

            if (list is not null && !list.All(c => char.IsAsciiDigit(c) || c is ',' or '-' or ' '))
            {
                throw new ArgumentException($"'{list}' is not a CPU list (e.g. 0-7,16).");
            }

            var text = list ?? affinity;
            if (text is null)
            {
                return optional ? null : throw new ArgumentException("Give the CPUs with --cores (e.g. 0-7,16) or --affinity.");
            }

            return ProcessActionCliCommands.ResolveAffinity(text, masks, topology).Selection
                ?? throw new ArgumentException("A mask needs CPUs: 'clear' is not a valid selection here.");
        }

        private static void EnsureNameFree(ICoreMaskService masks, string name, CoreMask? except)
        {
            if (name.Length == 0)
            {
                throw new ArgumentException("'name' cannot be empty.");
            }

            if (masks.AvailableMasks.Any(m => !ReferenceEquals(m, except) && string.Equals(m.Name, name, StringComparison.OrdinalIgnoreCase)))
            {
                throw new ArgumentException($"A mask named '{name}' already exists.");
            }
        }

        private static string Describe(IEnumerable<bool> bits)
        {
            var on = bits.Select((b, i) => (b, i)).Where(x => x.b).Select(x => x.i).ToList();
            return $"{on.Count} cores ({string.Join(",", on)})";
        }
    }
}
