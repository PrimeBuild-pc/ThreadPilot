namespace ThreadPilot.Cli
{
    using System.CommandLine;

    /// <summary>tp powerplan list | active | set | default, tp monitor status | start | stop.</summary>
    internal static class PowerPlanCommands
    {
        public static Command PowerPlan()
        {
            var group = new Command("powerplan", "Windows power plans.");
            group.Subcommands.Add(CliOutput.ReadCommand("list", "List the installed power plans.", "powerplan.list"));
            group.Subcommands.Add(CliOutput.ReadCommand("active", "Show the active power plan and ThreadPilot's default plan.", "powerplan.active"));
            group.Subcommands.Add(PlanCommand("set", "Make a power plan the active one.", "powerplan.set"));
            group.Subcommands.Add(PlanCommand("default", "Set the plan ThreadPilot restores when no associated process runs.", "powerplan.default"));
            return group;
        }

        public static Command Monitor()
        {
            var group = new Command("monitor", "Automatic process monitoring (power plan associations).");
            group.Subcommands.Add(CliOutput.ReadCommand("status", "Show whether process monitoring is running.", "monitor.status"));
            group.Subcommands.Add(CliOutput.WriteCommand("start", "Turn automatic process monitoring on.", "monitor.start"));
            group.Subcommands.Add(CliOutput.WriteCommand("stop", "Turn automatic process monitoring off.", "monitor.stop"));
            return group;
        }

        private static Command PlanCommand(string name, string description, string wire)
        {
            var plan = new Argument<string>("plan") { Description = "Plan name or GUID, as in 'tp powerplan list'." };
            var command = new Command(name, description) { plan, CliOutput.DryRunOption };
            command.SetAction((parsed, ct) => CliOutput.RunWriteAsync(parsed, wire, ct, ("plan", parsed.GetValue(plan))));
            return command;
        }
    }
}
