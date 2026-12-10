namespace ThreadPilot.Cli
{
    using System.CommandLine;

    /// <summary>tp powerplan list | active, tp monitor status.</summary>
    internal static class PowerPlanCommands
    {
        public static Command PowerPlan()
        {
            var group = new Command("powerplan", "Windows power plans.");
            group.Subcommands.Add(CliOutput.ReadCommand("list", "List the installed power plans.", "powerplan.list"));
            group.Subcommands.Add(CliOutput.ReadCommand("active", "Show the active power plan and ThreadPilot's default plan.", "powerplan.active"));
            return group;
        }

        public static Command Monitor()
        {
            var group = new Command("monitor", "Automatic process monitoring (power plan associations).");
            group.Subcommands.Add(CliOutput.ReadCommand("status", "Show whether process monitoring is running.", "monitor.status"));
            return group;
        }
    }
}
