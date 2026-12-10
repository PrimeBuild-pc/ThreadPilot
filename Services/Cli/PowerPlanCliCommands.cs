namespace ThreadPilot.Services.Cli
{
    using System.Linq;
    using System.Threading.Tasks;

    public sealed record PowerPlanRowDto(string Guid, string Name, bool Active, string? Description);

    public sealed record ActivePowerPlanDto(string? Guid, string? Name, string? DefaultGuid, string? DefaultName);

    public sealed record MonitorStatusDto(bool Running, string Status);

    /// <summary>The "powerplan" and "monitor" groups, read side.</summary>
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
        }

        private static string? NullIfEmpty(string value) => string.IsNullOrEmpty(value) ? null : value;
    }
}
