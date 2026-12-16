namespace ThreadPilot.Services.Cli
{
    using System;
    using System.Linq;
    using System.Threading.Tasks;
    using ThreadPilot.Cli.Protocol;
    using ThreadPilot.Models;

    public sealed record PowerPlanRowDto(string Guid, string Name, bool Active, string? Description);

    public sealed record ActivePowerPlanDto(string? Guid, string? Name, string? DefaultGuid, string? DefaultName);

    public sealed record MonitorStatusDto(bool Running, string Status);

    /// <summary>The "powerplan" and "monitor" groups.</summary>
    public static class PowerPlanCliCommands
    {
        public static void Register(
            CliCommandDispatcher dispatcher,
            IPowerPlanService powerPlans,
            IProcessPowerPlanAssociationService associations,
            IProcessMonitorManagerService monitor)
        {
            dispatcher.Register("powerplan.list", CliAccess.Read, async (_, _) =>
                (await powerPlans.GetPowerPlansAsync().ConfigureAwait(false))
                    .Select(p => new PowerPlanRowDto(p.Guid, p.Name, p.IsActive, string.IsNullOrEmpty(p.Description) ? null : p.Description))
                    .ToList());

            // Default = the plan ThreadPilot restores when no associated process runs.
            dispatcher.Register("powerplan.active", CliAccess.Read, async (_, _) =>
            {
                var active = await powerPlans.GetActivePowerPlan().ConfigureAwait(false);
                var configuration = associations.Configuration;
                return new ActivePowerPlanDto(
                    active?.Guid,
                    active?.Name,
                    NullIfEmpty(configuration.DefaultPowerPlanGuid),
                    NullIfEmpty(configuration.DefaultPowerPlanName));
            });

            dispatcher.Register("monitor.status", CliAccess.Read, (_, _) =>
                Task.FromResult<object?>(new MonitorStatusDto(monitor.IsRunning, monitor.Status)));

            dispatcher.RegisterWrite("powerplan.set", async (args, dryRun, _) =>
            {
                var plan = await FindAsync(powerPlans, CliArgs.Required(args, "plan")).ConfigureAwait(false);
                var before = (await powerPlans.GetActivePowerPlan().ConfigureAwait(false))?.Name;
                if (dryRun)
                {
                    return new[] { CliChange.Planned("system", "power plan", before, plan.Name) };
                }

                var ok = await powerPlans.SetActivePowerPlan(plan).ConfigureAwait(false);
                return new[] { new CliChange("system", "power plan", before, plan.Name, ok ? CliChange.Applied : CliChange.Failed, ok ? null : $"Windows did not switch to {plan.Name}.") };
            });

            // The plan ThreadPilot restores when no associated process runs (Associations tab).
            dispatcher.RegisterWrite("powerplan.default", async (args, dryRun, _) =>
            {
                var plan = await FindAsync(powerPlans, CliArgs.Required(args, "plan")).ConfigureAwait(false);
                var before = NullIfEmpty(associations.Configuration.DefaultPowerPlanName);
                if (dryRun)
                {
                    return new[] { CliChange.Planned("ThreadPilot", "default power plan", before, plan.Name) };
                }

                var ok = await associations.SetDefaultPowerPlanAsync(plan.Guid, plan.Name).ConfigureAwait(false);
                return new[] { new CliChange("ThreadPilot", "default power plan", before, plan.Name, ok ? CliChange.Applied : CliChange.Failed) };
            });

            dispatcher.RegisterWrite("monitor.start", (_, dryRun, _) => SetMonitoringAsync(monitor, true, dryRun));
            dispatcher.RegisterWrite("monitor.stop", (_, dryRun, _) => SetMonitoringAsync(monitor, false, dryRun));
        }

        /// <summary>A plan by GUID or by name, any case.</summary>
        internal static async Task<PowerPlanModel> FindAsync(IPowerPlanService powerPlans, string key)
        {
            var plans = await powerPlans.GetPowerPlansAsync().ConfigureAwait(false);
            return plans.FirstOrDefault(p => string.Equals(p.Guid, key.Trim('{', '}'), StringComparison.OrdinalIgnoreCase))
                ?? plans.FirstOrDefault(p => string.Equals(p.Name, key, StringComparison.OrdinalIgnoreCase))
                ?? throw new CliCommandException(CliErrorCodes.NotFound, $"No power plan named '{key}'. See 'tp powerplan list'.");
        }

        // Same call as the Associations tab buttons; the tab's "are you sure" dialog stays a GUI thing.
        private static async Task<object?> SetMonitoringAsync(IProcessMonitorManagerService monitor, bool enabled, bool dryRun)
        {
            var before = monitor.IsRunning ? "running" : "stopped";
            var after = enabled ? "running" : "stopped";
            if (dryRun)
            {
                return new[] { CliChange.Planned("ThreadPilot", "monitoring", before, after) };
            }

            await monitor.SetAutomationMonitoringEnabledAsync(enabled).ConfigureAwait(false);
            return new[] { new CliChange("ThreadPilot", "monitoring", before, after, CliChange.Applied) };
        }

        private static string? NullIfEmpty(string value) => string.IsNullOrEmpty(value) ? null : value;
    }
}
