namespace ThreadPilot.Cli
{
    using System.CommandLine;
    using ThreadPilot.Cli.Protocol;

    /// <summary>tp powerplan list | active | set | default | import | delete | anti-stutter, tp monitor status | start | stop.</summary>
    internal static class PowerPlanCommands
    {
        public static Command PowerPlan()
        {
            var group = new Command("powerplan", "Windows power plans.");
            group.Subcommands.Add(CliOutput.ReadCommand("list", "List the installed power plans.", "powerplan.list"));
            group.Subcommands.Add(CliOutput.ReadCommand("active", "Show the active power plan and ThreadPilot's default plan.", "powerplan.active"));
            group.Subcommands.Add(PlanCommand("set", "Make a power plan the active one.", "powerplan.set"));
            group.Subcommands.Add(PlanCommand("default", "Set the plan ThreadPilot restores when no associated process runs.", "powerplan.default"));
            group.Subcommands.Add(Import());
            group.Subcommands.Add(Delete());
            group.Subcommands.Add(AntiStutter());
            return group;
        }

        // The app is elevated and never opens a path from the client: tp reads the file and sends its bytes.
        private static Command Import()
        {
            var file = new Argument<string>("file") { Description = "A .pow file (made with 'powercfg /export'), at most 1 MB." };
            var command = new Command("import", "Install a power plan from a .pow file.") { file, CliOutput.DryRunOption };
            command.SetAction((parsed, ct) =>
            {
                var path = parsed.GetValue(file)!;
                if (!string.Equals(Path.GetExtension(path), ".pow", StringComparison.OrdinalIgnoreCase) || !File.Exists(path))
                {
                    return Task.FromResult(CliOutput.Fail(parsed, CliErrorCodes.InvalidArguments, $"'{path}' is not an existing .pow file.", CliExitCodes.Usage));
                }

                if (new FileInfo(path).Length is 0 or > 1024 * 1024)
                {
                    return Task.FromResult(CliOutput.Fail(parsed, CliErrorCodes.InvalidArguments, "A power plan file must be between 1 byte and 1024 KB.", CliExitCodes.Usage));
                }

                return CliOutput.RunWriteAsync(parsed, "powerplan.import", ct, ("name", Path.GetFileName(path)), ("content", Convert.ToBase64String(File.ReadAllBytes(path))));
            });
            return command;
        }

        private static Command AntiStutter()
        {
            var cStatesOff = new Option<bool>("--cstates-off") { Description = "Create the C-States off variant: hotter, more power, can lower boost; avoid on laptops on battery." };
            var command = new Command(
                "anti-stutter",
                "Create a power plan from a copy of the active one with the processor at 100%, core parking off and the plan's power saving off (USB, PCIe, disk, Wi-Fi, sleep). Not activated: bind it to one game and compare, average FPS can be slightly lower.")
            { cStatesOff, CliOutput.DryRunOption };
            command.SetAction((parsed, ct) => CliOutput.RunWriteAsync(parsed, "powerplan.antistutter", ct, ("cstatesOff", parsed.GetValue(cStatesOff))));
            return command;
        }

        private static Command Delete()
        {
            var plan = new Argument<string>("plan") { Description = "Plan name or GUID, as in 'tp powerplan list'." };
            var command = new Command("delete", "Delete a power plan (not the active one).") { plan, CliOutput.YesOption, CliOutput.DryRunOption };
            command.SetAction((parsed, ct) => CliOutput.RunDestructiveAsync(parsed, "powerplan.delete", ct, $"Delete power plan '{parsed.GetValue(plan)}'?", ("plan", parsed.GetValue(plan))));
            return command;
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
