namespace ThreadPilot.Services.Cli
{
    using System;
    using System.Collections.Generic;
    using System.IO;
    using System.Linq;
    using System.Threading.Tasks;
    using ThreadPilot.Cli.Protocol;
    using ThreadPilot.Models;

    public sealed record RuleRowDto(string Id, string Name, bool Enabled, string Process, string? Cpu, string? Priority, string? Io, string? Memory, string? Efficiency, bool WindowsPriority, string? CpuLoad);

    public sealed record AssocRowDto(string Id, string Executable, string? Path, string PowerPlan, string? PowerMode, string? Mask, string? Priority, bool Enabled, int Order);

    /// <summary>The "rule" (persistent process rules) and "assoc" (process → power plan) groups, read side.</summary>
    public static class RuleCliCommands
    {
        internal static string? Describe(CpuLoadCondition? load) =>
            load is null ? null : $"above {load.AbovePercent}% for {load.Seconds}s{(load.PreviewOnly ? " (preview)" : string.Empty)}";

        /// <summary>The wire names of the Windows power modes (the --power-mode values of assoc add and edit).</summary>
        internal static readonly (string Name, Guid Mode)[] PowerModes =
        {
            ("best-efficiency", PowerModeService.BestEfficiency),
            ("balanced", PowerModeService.Balanced),
            ("best-performance", PowerModeService.BestPerformance),
        };

        // A stored value that is none of the three modes is shown as it is.
        internal static string? PowerModeName(string? stored) =>
            stored is null ? null : PowerModes.FirstOrDefault(m => Guid.TryParse(stored, out var mode) && mode == m.Mode).Name ?? stored;

        public static void Register(CliCommandDispatcher dispatcher, IPersistentProcessRuleStore rules, IProcessPowerPlanAssociationService associations)
        {
            dispatcher.Register("rule.list", CliAccess.Read, async (_, _) =>
                (await rules.LoadAsync().ConfigureAwait(false))
                    .Select(r => new RuleRowDto(
                        r.Id,
                        r.Name,
                        r.IsEnabled,
                        r.AppliesToAllGames ? "(all games)" : r.ExecutablePath ?? r.ProcessName ?? string.Empty,
                        r.CpuSelection != null || r.LegacyAffinityMask != null ? r.CpuAssignmentMode.ToString() : null,
                        r.Priority?.ToString(),
                        r.IoPriority?.ToString(),
                        r.MemoryPriority?.ToString(),
                        r.EfficiencyMode?.ToString(),
                        r.ApplyPriorityViaWindows,
                        Describe(r.CpuLoad)))
                    .ToList());

            // The stored rule as is: the same shape the rules file and settings export use.
            dispatcher.Register("rule.show", CliAccess.Read, async (args, _) =>
                FindRule(await rules.LoadAsync().ConfigureAwait(false), CliArgs.Required(args, "rule")));

            dispatcher.Register("assoc.list", CliAccess.Read, async (_, _) =>
                (await associations.GetAssociationsAsync().ConfigureAwait(false))
                    .OrderBy(a => a.Priority)
                    .Select(a => new AssocRowDto(
                        a.Id,
                        a.ExecutableName,
                        a.MatchByPath ? a.ExecutablePath : null,
                        a.PowerPlanName,
                        PowerModeName(a.PowerModeGuid),
                        a.CoreMaskName,
                        a.ProcessPriority,
                        a.IsEnabled,
                        a.Priority))
                    .ToList());
        }

        /// <summary>rule apply-now: the enabled rules, or one, applied to the running processes they match.</summary>
        public static void RegisterActions(
            CliCommandDispatcher dispatcher,
            IPersistentProcessRuleStore rules,
            IPersistentRuleAutoApplyService autoApply,
            IProcessService processes)
        {
            dispatcher.RegisterWrite("rule.apply-now", async (args, dryRun, ct) =>
            {
                var all = await rules.LoadAsync().ConfigureAwait(false);
                var key = CliArgs.String(args, "rule");
                var only = key is null ? null : FindRule(all, key);

                // Only processes a rule could name: reading every executable path would be slow for nothing.
                // The all-games rule names none, so it needs them all.
                var everyProcess = (only is null ? all : [only]).Any(r => r.IsEnabled && r.AppliesToAllGames);
                var names = all
                    .Select(r => !string.IsNullOrWhiteSpace(r.ProcessName) ? r.ProcessName : Path.GetFileNameWithoutExtension(r.ExecutablePath))
                    .Where(n => !string.IsNullOrWhiteSpace(n))
                    .Select(n => n!.EndsWith(".exe", StringComparison.OrdinalIgnoreCase) ? n[..^4] : n)
                    .ToHashSet(StringComparer.OrdinalIgnoreCase);
                var running = await processes.GetProcessesWithPathsAsync(name => everyProcess || names.Contains(name.EndsWith(".exe", StringComparison.OrdinalIgnoreCase) ? name[..^4] : name)).ConfigureAwait(false);
                var results = await autoApply.ApplyNowAsync(running, only?.Id, dryRun, ct).ConfigureAwait(false);
                var ruleNames = all.ToDictionary(r => r.Id, r => r.Name);
                return results
                    .Select(r => new CliChange(
                        $"{r.ProcessName} ({r.ProcessId})",
                        "rule",
                        null,
                        ruleNames.GetValueOrDefault(r.RuleId, r.RuleId),
                        dryRun ? CliChange.WouldChange : r.Success ? CliChange.Applied : CliChange.Failed,
                        dryRun || r.Success ? null : r.UserMessage))
                    .ToList();
            });
        }

        internal static PersistentProcessRule FindRule(IReadOnlyList<PersistentProcessRule> all, string key) =>
            all.FirstOrDefault(r => r.Id == key)
                ?? all.FirstOrDefault(r => string.Equals(r.Name, key, StringComparison.OrdinalIgnoreCase))
                ?? throw new CliCommandException(CliErrorCodes.NotFound, $"No rule named '{key}'. See 'tp rule list'.");
    }
}
