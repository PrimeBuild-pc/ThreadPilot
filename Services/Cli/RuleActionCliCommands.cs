namespace ThreadPilot.Services.Cli
{
    using System;
    using System.Collections.Generic;
    using System.Diagnostics;
    using System.Globalization;
    using System.IO;
    using System.Linq;
    using System.Text.Json;
    using System.Threading.Tasks;
    using ThreadPilot.Cli.Protocol;
    using ThreadPilot.Models;

    /// <summary>
    /// The "rule" (saved per-process rules) and "assoc" (process to power plan) groups, write side.
    /// Same services as the Rules and Associations tabs; "none" clears an optional value, as the tab's "None" entry does.
    /// </summary>
    public static class RuleActionCliCommands
    {
        private const string None = "none";

        public static void Register(
            CliCommandDispatcher dispatcher,
            IProcessService processes,
            IPersistentProcessRuleStore rules,
            IProcessRuleCreationService creation,
            IProcessPowerPlanAssociationService associations,
            IPowerPlanService powerPlans,
            ICoreMaskService masks,
            ICpuTopologyService topology,
            IApplicationSettingsService settings,
            IPowerModeService powerModes,
            Func<Func<Task>, Task>? onUi = null)
        {
            dispatcher.RegisterWrite("rule.add", async (args, dryRun, ct) =>
            {
                var priority = CliArgs.Enum<ProcessPriorityClass>(args, "priority");
                var memory = CliArgs.Enum<ProcessMemoryPriority>(args, "memory");
                var io = CliArgs.Enum<ProcessIoPriority>(args, "io");
                var efficiency = CliArgs.Enum<ProcessEfficiencyMode>(args, "efficiency");
                var affinityText = CliArgs.String(args, "affinity");
                var name = CliArgs.String(args, "name")?.Trim();
                var color = CliArgs.Color(args, "color");
                var cpuAbove = CliArgs.Int(args, "cpuAbove", 1, 100);
                var cpuSeconds = CliArgs.Int(args, "cpuSeconds", CpuLoadCondition.MinSeconds, CpuLoadCondition.MaxSeconds);
                var cpuPreview = CliArgs.OptionalBool(args, "cpuPreview");
                if (priority is null && memory is null && io is null && efficiency is null && affinityText is null && cpuAbove is null)
                {
                    throw new ArgumentException("Nothing to save: give --priority, --affinity, --io, --memory or --efficiency.");
                }

                if (cpuAbove is null && (cpuSeconds is not null || cpuPreview is not null))
                {
                    throw new ArgumentException("--cpu-seconds and --cpu-preview need --cpu-above.");
                }

                var cpuLoad = cpuAbove is { } above
                    ? new CpuLoadCondition { AbovePercent = above, Seconds = cpuSeconds ?? CpuLoadCondition.DefaultSeconds, PreviewOnly = cpuPreview ?? true }
                    : null;

                EnsureAllowed(priority);
                var windowsPriority = CliArgs.OptionalBool(args, "windowsPriority");
                var cpus = await ResolveCoresAsync(affinityText, masks, topology, onUi).ConfigureAwait(false);
                if (CliArgs.Bool(args, "allGames"))
                {
                    if (cpuLoad is not null)
                    {
                        throw new ArgumentException("--cpu-above needs a rule for one executable, not --all-games.");
                    }

                    if (windowsPriority == true)
                    {
                        throw new ArgumentException("--windows-priority needs a rule for one executable, not --all-games.");
                    }

                    var saved_ = await rules.LoadAsync().ConfigureAwait(false);
                    var existing = saved_.FirstOrDefault(r => r.AppliesToAllGames);
                    EnsureRuleNameFree(saved_, name, r => r.AppliesToAllGames);
                    var label = name is { Length: > 0 } ? name : existing?.Name ?? "All games";
                    var changes = new[] { ("priority", priority?.ToString()), ("memory", memory?.ToString()), ("io", io?.ToString()), ("efficiency", efficiency?.ToString()), ("affinity", cpus?.Label), ("color", color) }
                        .Where(change => change.Item2 is not null)
                        .ToList();
                    if (dryRun)
                    {
                        return changes.Select(change => CliChange.Planned(label, change.Item1, null, change.Item2!)).ToList();
                    }

                    var id = string.Empty;
                    await rules.EditAsync(
                        list =>
                        {
                            var rule = list.FirstOrDefault(r => r.AppliesToAllGames);
                            if (rule is null)
                            {
                                rule = new PersistentProcessRule { Name = label, AppliesToAllGames = true, IsEnabled = true };
                                list.Add(rule);
                            }

                            id = rule.Id;
                            return Task.FromResult(true);
                        },
                        ct).ConfigureAwait(false);
                    var result = await creation.EditRuleAsync(
                        id,
                        rule => rule with
                        {
                            IsEnabled = true,
                            Color = color is null ? rule.Color : ColorOrNull(color),
                            Priority = priority ?? rule.Priority,
                            MemoryPriority = memory ?? rule.MemoryPriority,
                            IoPriority = io ?? rule.IoPriority,
                            EfficiencyMode = efficiency ?? rule.EfficiencyMode,
                        },
                        cpus?.Selection,
                        ct).ConfigureAwait(false);
                    if (!result.Success)
                    {
                        return new[] { new CliChange(label, "rule", null, null, CliChange.Failed, result.UserMessage) };
                    }

                    if (existing is not null && label != existing.Name)
                    {
                        await RenameAsync(rules, id, label, ct).ConfigureAwait(false);
                    }

                    return changes.Select(change => new CliChange(label, change.Item1, null, change.Item2!, CliChange.Applied)).ToList();
                }

                if (cpuLoad is not null && windowsPriority == true)
                {
                    throw new ArgumentException("--cpu-above cannot be combined with --windows-priority true.");
                }

                var process = await FindProcessAsync(processes, CliArgs.Required(args, "target"), CliArgs.String(args, "path")).ConfigureAwait(false);
                var all = await rules.LoadAsync().ConfigureAwait(false);
                EnsureRuleNameFree(all, name, r => string.Equals(r.ProcessName, process.Name, StringComparison.OrdinalIgnoreCase));

                var values = new List<(string Setting, string Value)>();
                Add(values, "priority", priority);
                Add(values, "memory", memory);
                Add(values, "io", io);
                Add(values, "efficiency", efficiency);
                if (cpus is not null)
                {
                    values.Add(("affinity", cpus.Label));
                }

                if (color is not null)
                {
                    values.Add(("color", color.Length == 0 ? None : color));
                }

                if (windowsPriority is { } asked)
                {
                    values.Add(("windows priority", YesNo(asked)));
                }

                if (cpuLoad is not null)
                {
                    values.Add(("cpu load", RuleCliCommands.Describe(cpuLoad)!));
                }

                if (dryRun)
                {
                    return values.Select(v => CliChange.Planned(process.Name, v.Setting, null, v.Value)).ToList();
                }

                var payload = new ProcessRuleCreationPayload
                {
                    Priority = priority,
                    MemoryPriority = memory,
                    IoPriority = io,
                    EfficiencyMode = efficiency,
                    CpuLoad = cpuLoad,
                    CpuAssignmentMode = settings.Settings.DefaultCpuAssignmentMode,
                };
                var saved = await creation.SaveRuleAsync(process, payload, cpus?.Selection, ct).ConfigureAwait(false);
                if (!saved.Success || saved.Rule is null)
                {
                    return new[] { new CliChange(process.Name, "rule", null, null, CliChange.Failed, saved.UserMessage) };
                }

                var rule = saved.Rule;
                if (name is { Length: > 0 })
                {
                    await RenameAsync(rules, rule.Id, name, ct).ConfigureAwait(false);
                    rule = rule with { Name = name };
                }

                if (color is not null)
                {
                    await creation.EditRuleAsync(rule.Id, r => r with { Color = ColorOrNull(color) }, null, ct).ConfigureAwait(false);
                }

                string? refused = null;
                if (windowsPriority is { } viaWindows)
                {
                    var opted = await creation.EditRuleAsync(rule.Id, r => r with { ApplyPriorityViaWindows = viaWindows }, null, ct).ConfigureAwait(false);
                    refused = opted.Success ? null : opted.UserMessage;
                }

                return values.Select(v => v.Setting == "windows priority" && refused is not null
                    ? new CliChange(rule.Name, v.Setting, null, v.Value, CliChange.Failed, refused)
                    : new CliChange(rule.Name, v.Setting, null, v.Value, CliChange.Applied, saved.Updated ? "merged into the existing rule" : null)).ToList();
            });

            dispatcher.RegisterWrite("rule.edit", async (args, dryRun, ct) =>
            {
                var rule = RuleCliCommands.FindRule(await rules.LoadAsync().ConfigureAwait(false), CliArgs.Required(args, "rule"));
                var priority = Optional<ProcessPriorityClass>(args, "priority");
                var memory = Optional<ProcessMemoryPriority>(args, "memory");
                var io = Optional<ProcessIoPriority>(args, "io");
                var efficiency = Optional<ProcessEfficiencyMode>(args, "efficiency");
                var enabled = CliArgs.OptionalBool(args, "enabled");
                var name = CliArgs.String(args, "name")?.Trim();
                var affinityText = CliArgs.String(args, "affinity");
                var windowsPriority = CliArgs.OptionalBool(args, "windowsPriority");
                var color = CliArgs.Color(args, "color");
                var cpuAbove = CliArgs.Int(args, "cpuAbove", 0, 100);
                var cpuSeconds = CliArgs.Int(args, "cpuSeconds", CpuLoadCondition.MinSeconds, CpuLoadCondition.MaxSeconds);
                var cpuPreview = CliArgs.OptionalBool(args, "cpuPreview");
                var changesLoad = cpuAbove is not null || cpuSeconds is not null || cpuPreview is not null;
                if (priority is null && memory is null && io is null && efficiency is null && enabled is null && name is null && affinityText is null && windowsPriority is null && color is null && !changesLoad)
                {
                    throw new ArgumentException("Nothing to change: give --name, --enabled, --priority, --affinity, --io, --memory, --efficiency, --windows-priority, --color or --cpu-above.");
                }

                var cpuLoad = rule.CpuLoad;
                if (cpuAbove == 0)
                {
                    cpuLoad = null;
                }
                else if (changesLoad)
                {
                    if (cpuLoad is null && cpuAbove is null)
                    {
                        throw new ArgumentException("The rule has no CPU load condition: give --cpu-above too.");
                    }

                    var current = cpuLoad ?? new CpuLoadCondition();
                    cpuLoad = current with
                    {
                        AbovePercent = cpuAbove ?? current.AbovePercent,
                        Seconds = cpuSeconds ?? current.Seconds,
                        PreviewOnly = cpuPreview ?? current.PreviewOnly,
                    };
                }

                EnsureAllowed(priority?.Value);
                var cpus = await ResolveCoresAsync(affinityText, masks, topology, onUi).ConfigureAwait(false);
                EnsureRuleNameFree(await rules.LoadAsync().ConfigureAwait(false), name, r => r.Id == rule.Id);

                var updated = rule with
                {
                    IsEnabled = enabled ?? rule.IsEnabled,
                    Priority = priority is null ? rule.Priority : priority.Value,
                    MemoryPriority = memory is null ? rule.MemoryPriority : memory.Value,
                    IoPriority = io is null ? rule.IoPriority : io.Value,
                    EfficiencyMode = efficiency is null ? rule.EfficiencyMode : efficiency.Value,
                    CpuLoad = cpuLoad,
                };

                var changes = new List<(string Setting, string? Before, string After)>();
                if (name is not null)
                {
                    changes.Add(("name", rule.Name, name));
                }

                if (enabled is not null)
                {
                    changes.Add(("enabled", YesNo(rule.IsEnabled), YesNo(updated.IsEnabled)));
                }

                if (priority is not null)
                {
                    changes.Add(("priority", Text(rule.Priority), Text(updated.Priority)));
                }

                if (memory is not null)
                {
                    changes.Add(("memory", Text(rule.MemoryPriority), Text(updated.MemoryPriority)));
                }

                if (io is not null)
                {
                    changes.Add(("io", Text(rule.IoPriority), Text(updated.IoPriority)));
                }

                if (efficiency is not null)
                {
                    changes.Add(("efficiency", Text(rule.EfficiencyMode), Text(updated.EfficiencyMode)));
                }

                if (cpus is not null)
                {
                    changes.Add(("affinity", null, cpus.Label));
                }

                if (color is not null)
                {
                    changes.Add(("color", rule.Color ?? None, ColorOrNull(color) ?? None));
                }

                if (windowsPriority is { } asked)
                {
                    changes.Add(("windows priority", YesNo(rule.ApplyPriorityViaWindows), YesNo(asked)));
                }

                if (changesLoad)
                {
                    changes.Add(("cpu load", RuleCliCommands.Describe(rule.CpuLoad) ?? None, RuleCliCommands.Describe(cpuLoad) ?? None));
                }

                if (dryRun)
                {
                    return changes.Select(c => CliChange.Planned(rule.Name, c.Setting, c.Before, c.After)).ToList();
                }

                // Only the fields given change, on the rule as saved now: an edit made in the window meanwhile is kept.
                var result = await creation.EditRuleAsync(
                    rule.Id,
                    saved => saved with
                    {
                        IsEnabled = enabled ?? saved.IsEnabled,
                        Priority = priority is null ? saved.Priority : priority.Value,
                        MemoryPriority = memory is null ? saved.MemoryPriority : memory.Value,
                        IoPriority = io is null ? saved.IoPriority : io.Value,
                        EfficiencyMode = efficiency is null ? saved.EfficiencyMode : efficiency.Value,
                        ApplyPriorityViaWindows = windowsPriority ?? saved.ApplyPriorityViaWindows,
                        Color = color is null ? saved.Color : ColorOrNull(color),
                        CpuLoad = changesLoad ? cpuLoad : saved.CpuLoad,
                    },
                    cpus?.Selection,
                    ct).ConfigureAwait(false);
                if (!result.Success)
                {
                    return new[] { new CliChange(rule.Name, "rule", null, null, CliChange.Failed, result.UserMessage) };
                }

                if (name is not null && name != rule.Name)
                {
                    await RenameAsync(rules, rule.Id, name, ct).ConfigureAwait(false);
                }

                return changes.Select(c => new CliChange(rule.Name, c.Setting, c.Before, c.After, c.Before == c.After ? CliChange.Unchanged : CliChange.Applied)).ToList();
            });

            dispatcher.RegisterWrite("rule.remove", async (args, dryRun, ct) =>
            {
                var rule = RuleCliCommands.FindRule(await rules.LoadAsync().ConfigureAwait(false), CliArgs.Required(args, "rule"));
                if (dryRun)
                {
                    return new[] { CliChange.Planned(rule.Name, "rule", "saved", "removed") };
                }

                var result = await creation.DeleteRuleByIdAsync(rule.Id, ct).ConfigureAwait(false);
                return new[] { new CliChange(rule.Name, "rule", "saved", result.Success ? "removed" : null, result.Success ? CliChange.Applied : CliChange.Failed, result.Success ? null : result.UserMessage) };
            });

            dispatcher.RegisterWrite("assoc.add", async (args, dryRun, _) =>
            {
                var exe = CliArgs.String(args, "exe")?.Trim();
                var fromPid = CliArgs.Int(args, "fromPid", 1, int.MaxValue);
                if (string.IsNullOrEmpty(exe) == (fromPid is null))
                {
                    throw new ArgumentException("Give an executable name or --from-pid, not both and not neither.");
                }

                var path = CliArgs.String(args, "path")?.Trim() ?? string.Empty;
                if (fromPid is { } pid)
                {
                    var process = await processes.GetProcessByIdAsync(pid).ConfigureAwait(false)
                        ?? throw new CliCommandException(CliErrorCodes.NotFound, $"No running process with PID {pid}.");
                    exe = process.Name;
                    path = path.Length > 0 ? path : process.ExecutablePath ?? string.Empty;
                }

                var matchPath = CliArgs.Bool(args, "matchPath");
                if (matchPath && path.Length == 0)
                {
                    throw new ArgumentException("--match-path needs --path (or --from-pid).");
                }

                var priority = CliArgs.Enum<ProcessPriorityClass>(args, "priority");
                EnsureAllowed(priority);
                var powerMode = ResolvePowerMode(CliArgs.String(args, "powerMode"), powerModes);
                var plan = await PowerPlanCliCommands.FindAsync(powerPlans, CliArgs.Required(args, "plan")).ConfigureAwait(false);
                var mask = await FindMaskAsync(masks, CliArgs.String(args, "mask"), onUi).ConfigureAwait(false);
                var association = new ProcessPowerPlanAssociation
                {
                    ExecutableName = WithExtension(exe!),
                    ExecutablePath = path,
                    PowerPlanGuid = plan.Guid,
                    PowerPlanName = plan.Name,
                    PowerModeGuid = powerMode,
                    CoreMaskId = mask?.Id,
                    CoreMaskName = mask?.Name,
                    ProcessPriority = priority?.ToString(),
                    MatchByPath = matchPath,
                    Priority = CliArgs.Int(args, "order", 0, 100000) ?? 0,
                    Description = CliArgs.String(args, "description")?.Trim() ?? string.Empty,
                    IsEnabled = true,
                };
                var validation = association.Validate();
                if (!validation.IsValid)
                {
                    throw new ArgumentException(string.Join(" ", validation.Errors));
                }

                if ((await associations.GetAssociationsAsync().ConfigureAwait(false)).Any(a => ProcessPowerPlanAssociationService.AreAssociationsConflicting(a, association)))
                {
                    throw new ArgumentException($"An association for '{association.ExecutableName}' already exists: change it with 'tp assoc edit'.");
                }

                if (dryRun)
                {
                    return new[] { CliChange.Planned(association.ExecutableName, "power plan", null, plan.Name) };
                }

                var ok = await associations.AddAssociationAsync(association).ConfigureAwait(false);
                return new[] { new CliChange(association.ExecutableName, "power plan", null, plan.Name, ok ? CliChange.Applied : CliChange.Failed, ok ? null : "ThreadPilot did not save the association.") };
            });

            dispatcher.RegisterWrite("assoc.edit", async (args, dryRun, _) =>
            {
                var association = FindAssociation(await associations.GetAssociationsAsync().ConfigureAwait(false), CliArgs.Required(args, "assoc"));
                var before = association.CreateSnapshot();
                var changes = new List<(string Setting, string? Before, string? After)>();
                void Set(string setting, string? was, string? now)
                {
                    changes.Add((setting, was, now));
                }

                if (CliArgs.String(args, "exe")?.Trim() is { Length: > 0 } exe)
                {
                    association.ExecutableName = WithExtension(exe);
                    Set("executable", before.ExecutableName, association.ExecutableName);
                }

                if (CliArgs.String(args, "plan") is { } planKey)
                {
                    var plan = await PowerPlanCliCommands.FindAsync(powerPlans, planKey).ConfigureAwait(false);
                    association.PowerPlanGuid = plan.Guid;
                    association.PowerPlanName = plan.Name;
                    Set("power plan", before.PowerPlanName, plan.Name);
                }

                if (CliArgs.String(args, "powerMode") is { } modeName)
                {
                    association.PowerModeGuid = ResolvePowerMode(modeName, powerModes);
                    Set("power mode", RuleCliCommands.PowerModeName(before.PowerModeGuid) ?? None, RuleCliCommands.PowerModeName(association.PowerModeGuid) ?? None);
                }

                if (CliArgs.String(args, "path") is { } path)
                {
                    association.ExecutablePath = path.Trim();
                    Set("path", before.ExecutablePath, association.ExecutablePath);
                }

                if (CliArgs.OptionalBool(args, "matchPath") is { } matchPath)
                {
                    association.MatchByPath = matchPath;
                    Set("match path", YesNo(before.MatchByPath), YesNo(matchPath));
                }

                if (CliArgs.String(args, "mask") is { } maskKey)
                {
                    var mask = await FindMaskAsync(masks, maskKey, onUi).ConfigureAwait(false);
                    association.CoreMaskId = mask?.Id;
                    association.CoreMaskName = mask?.Name;
                    Set("mask", before.CoreMaskName ?? None, mask?.Name ?? None);
                }

                var priority = Optional<ProcessPriorityClass>(args, "priority");
                if (priority is not null)
                {
                    EnsureAllowed(priority.Value);
                    association.ProcessPriority = priority.Value?.ToString();
                    Set("priority", before.ProcessPriority ?? None, Text(priority.Value));
                }

                if (CliArgs.Int(args, "order", 0, 100000) is { } order)
                {
                    association.Priority = order;
                    Set("order", before.Priority.ToString(CultureInfo.InvariantCulture), order.ToString(CultureInfo.InvariantCulture));
                }

                if (CliArgs.String(args, "description") is { } description)
                {
                    association.Description = description.Trim();
                    Set("description", before.Description, association.Description);
                }

                if (CliArgs.OptionalBool(args, "enabled") is { } enabled)
                {
                    association.IsEnabled = enabled;
                    Set("enabled", YesNo(before.IsEnabled), YesNo(enabled));
                }

                if (changes.Count == 0)
                {
                    throw new ArgumentException("Nothing to change: give --exe, --plan, --power-mode, --path, --match-path, --mask, --priority, --order, --description or --enabled.");
                }

                if (association.MatchByPath && string.IsNullOrWhiteSpace(association.ExecutablePath))
                {
                    throw new ArgumentException("Matching by path needs a path: give --path.");
                }

                var label = before.ExecutableName;
                if (dryRun)
                {
                    return changes.Select(c => CliChange.Planned(label, c.Setting, c.Before, c.After)).ToList();
                }

                association.UpdatedAt = DateTime.UtcNow;
                var ok = await associations.UpdateAssociationAsync(association).ConfigureAwait(false);
                return changes
                    .Select(c => new CliChange(label, c.Setting, c.Before, c.After, ok ? (c.Before == c.After ? CliChange.Unchanged : CliChange.Applied) : CliChange.Failed, ok ? null : "ThreadPilot did not save the association."))
                    .ToList();
            });

            dispatcher.RegisterWrite("assoc.remove", async (args, dryRun, _) =>
            {
                var association = FindAssociation(await associations.GetAssociationsAsync().ConfigureAwait(false), CliArgs.Required(args, "assoc"));
                if (dryRun)
                {
                    return new[] { CliChange.Planned(association.ExecutableName, "association", association.PowerPlanName, "removed") };
                }

                var ok = await associations.RemoveAssociationAsync(association.Id).ConfigureAwait(false);
                return new[] { new CliChange(association.ExecutableName, "association", association.PowerPlanName, ok ? "removed" : null, ok ? CliChange.Applied : CliChange.Failed) };
            });
        }

        /// <summary>An association by ID, else by executable name; a name shared by several (different paths) must be given by ID.</summary>
        internal static ProcessPowerPlanAssociation FindAssociation(IEnumerable<ProcessPowerPlanAssociation> all, string key)
        {
            var list = all.ToList();
            if (list.FirstOrDefault(a => a.Id == key) is { } byId)
            {
                return byId;
            }

            var name = Path.GetFileNameWithoutExtension(key);
            var byName = list.Where(a => string.Equals(Path.GetFileNameWithoutExtension(a.ExecutableName), name, StringComparison.OrdinalIgnoreCase)).ToList();
            return byName.Count switch
            {
                1 => byName[0],
                0 => throw new CliCommandException(CliErrorCodes.NotFound, $"No association for '{key}'. See 'tp assoc list'."),
                _ => throw new ArgumentException($"{byName.Count} associations match '{key}': use one of their IDs ({string.Join(", ", byName.Select(a => a.Id))})."),
            };
        }

        /// <summary>A running process by PID or name; a name with no running instance still gets a rule (a rule is for later runs).</summary>
        private static async Task<ProcessModel> FindProcessAsync(IProcessService processes, string target, string? path)
        {
            try
            {
                return (await ProcessCliCommands.FindAsync(processes, target, path).ConfigureAwait(false))[0];
            }
            catch (CliCommandException ex) when (ex.Code == CliErrorCodes.NotFound && !int.TryParse(target, NumberStyles.None, CultureInfo.InvariantCulture, out _))
            {
                var name = target.EndsWith(".exe", StringComparison.OrdinalIgnoreCase) ? target[..^4] : target;
                return new ProcessModel { Name = name, ExecutablePath = path ?? string.Empty };
            }
        }

        private static async Task<ProcessActionCliCommands.AffinityRequest?> ResolveCoresAsync(string? text, ICoreMaskService masks, ICpuTopologyService topology, Func<Func<Task>, Task>? onUi)
        {
            if (text is null)
            {
                return null;
            }

            var request = await TopologyCliCommands.OnUi(onUi, () => Task.FromResult(ProcessActionCliCommands.ResolveAffinity(text, masks, topology))).ConfigureAwait(false);
            return request.Selection is null ? throw new ArgumentException("A rule needs CPUs: 'clear' is not a valid selection here.") : request;
        }

        /// <summary>"none" (any case) means no mask; null means not given.</summary>
        // "none" works on every PC, so a mode imported from another one can be removed.
        private static string? ResolvePowerMode(string? name, IPowerModeService powerModes)
        {
            if (name is null || string.Equals(name, None, StringComparison.OrdinalIgnoreCase))
            {
                return null;
            }

            var match = RuleCliCommands.PowerModes.FirstOrDefault(m => string.Equals(m.Name, name, StringComparison.OrdinalIgnoreCase));
            if (match.Name is null)
            {
                throw new ArgumentException($"Unknown power mode '{name}': use {string.Join(", ", RuleCliCommands.PowerModes.Select(m => m.Name))} or {None}.");
            }

            return powerModes.IsSupported
                ? match.Mode.ToString("D")
                : throw new ArgumentException("This PC has no Windows power mode for rules: it exists only on Modern Standby PCs.");
        }

        private static async Task<CoreMask?> FindMaskAsync(ICoreMaskService masks, string? key, Func<Func<Task>, Task>? onUi) =>
            key is null || string.Equals(key, None, StringComparison.OrdinalIgnoreCase)
                ? null
                : await TopologyCliCommands.OnUi(onUi, () => Task.FromResult(TopologyCliCommands.Find(masks, key))).ConfigureAwait(false);

        private static Task RenameAsync(IPersistentProcessRuleStore rules, string id, string name, System.Threading.CancellationToken ct) =>
            rules.EditAsync(
                list =>
                {
                    var index = list.FindIndex(r => r.Id == id);
                    if (index >= 0)
                    {
                        list[index] = list[index] with { Name = name, UpdatedAt = DateTime.UtcNow };
                    }

                    return Task.FromResult(true);
                },
                ct);

        private static void EnsureRuleNameFree(IReadOnlyList<PersistentProcessRule> all, string? name, Func<PersistentProcessRule, bool> isSelf)
        {
            if (name is null)
            {
                return;
            }

            if (name.Length == 0)
            {
                throw new ArgumentException("'name' cannot be empty.");
            }

            if (all.Any(r => !isSelf(r) && string.Equals(r.Name, name, StringComparison.OrdinalIgnoreCase)))
            {
                throw new ArgumentException($"A rule named '{name}' already exists.");
            }
        }

        private static void EnsureAllowed(ProcessPriorityClass? priority)
        {
            if (priority is { } p && ProcessPriorityGuardrails.IsBlocked(p))
            {
                throw new ArgumentException(ProcessOperationUserMessages.RealtimePriorityBlocked);
            }
        }

        /// <summary>Not given: null. Given as "none": a box holding null. Else a box holding the value.</summary>
        private static Box<T>? Optional<T>(JsonElement args, string name)
            where T : struct, Enum =>
            string.Equals(CliArgs.String(args, name), None, StringComparison.OrdinalIgnoreCase)
                ? new Box<T>(null)
                : CliArgs.Enum<T>(args, name) is { } value ? new Box<T>(value) : null;

        private static void Add<T>(List<(string, string)> values, string setting, T? value)
            where T : struct
        {
            if (value.HasValue)
            {
                values.Add((setting, value.Value.ToString()!));
            }
        }

        private static string Text<T>(T? value)
            where T : struct => value?.ToString() ?? None;

        private static string Text<T>(Box<T>? value)
            where T : struct, Enum => Text(value?.Value);

        private static string YesNo(bool value) => value ? "yes" : "no";

        private static string? ColorOrNull(string color) => color.Length == 0 ? null : color;

        private static string WithExtension(string exe) => Path.HasExtension(exe) ? exe : exe + ".exe";

        private sealed record Box<T>(T? Value)
            where T : struct;
    }
}
