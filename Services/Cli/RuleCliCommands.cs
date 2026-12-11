namespace ThreadPilot.Services.Cli
{
    using System;
    using System.Linq;
    using ThreadPilot.Cli.Protocol;
    using ThreadPilot.Models;

    public sealed record RuleRowDto(string Id, string Name, bool Enabled, string Process, string? Cpu, string? Priority, string? Io, string? Memory, string? Efficiency);

    public sealed record AssocRowDto(string Id, string Executable, string? Path, string PowerPlan, string? Mask, string? Priority, bool Enabled, int Order);

    /// <summary>The "rule" (persistent process rules) and "assoc" (process → power plan) groups, read side.</summary>
    public static class RuleCliCommands
    {
        public static void Register(CliCommandDispatcher dispatcher, IPersistentProcessRuleStore rules, IProcessPowerPlanAssociationService associations)
        {
            dispatcher.Register("rule.list", CliAccess.Read, async (_, _) =>
                (await rules.LoadAsync().ConfigureAwait(false))
                    .Select(r => new RuleRowDto(
                        r.Id,
                        r.Name,
                        r.IsEnabled,
                        r.ExecutablePath ?? r.ProcessName ?? string.Empty,
                        r.CpuSelection != null || r.LegacyAffinityMask != null ? r.CpuAssignmentMode.ToString() : null,
                        r.Priority?.ToString(),
                        r.IoPriority?.ToString(),
                        r.MemoryPriority?.ToString(),
                        r.EfficiencyMode?.ToString()))
                    .ToList());

            // The stored rule as is: the same shape the rules file and settings export use.
            dispatcher.Register("rule.show", CliAccess.Read, async (args, _) =>
            {
                var key = CliArgs.Required(args, "rule");
                var all = await rules.LoadAsync().ConfigureAwait(false);
                return all.FirstOrDefault(r => r.Id == key)
                    ?? all.FirstOrDefault(r => string.Equals(r.Name, key, StringComparison.OrdinalIgnoreCase))
                    ?? throw new CliCommandException(CliErrorCodes.NotFound, $"No rule named '{key}'. See 'tp rule list'.");
            });

            dispatcher.Register("assoc.list", CliAccess.Read, async (_, _) =>
                (await associations.GetAssociationsAsync().ConfigureAwait(false))
                    .OrderBy(a => a.Priority)
                    .Select(a => new AssocRowDto(
                        a.Id,
                        a.ExecutableName,
                        a.MatchByPath ? a.ExecutablePath : null,
                        a.PowerPlanName,
                        a.CoreMaskName,
                        a.ProcessPriority,
                        a.IsEnabled,
                        a.Priority))
                    .ToList());
        }
    }
}
