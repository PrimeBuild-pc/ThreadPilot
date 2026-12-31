namespace ThreadPilot.Cli
{
    using System.CommandLine;

    /// <summary>tp topology show, tp mask list | show.</summary>
    internal static class TopologyCommands
    {
        public static Command Topology()
        {
            var group = new Command("topology", "CPU topology: P/E cores, CCDs, SMT.");
            group.Subcommands.Add(CliOutput.ReadCommand("show", "Show the CPU topology and the affinity presets it allows.", "topology.show"));
            return group;
        }

        public static Command Mask()
        {
            var group = new Command("mask", "Core masks (saved CPU selections).");
            group.Subcommands.Add(CliOutput.ReadCommand("list", "List the core masks.", "mask.list"));
            var mask = new Argument<string>("mask") { Description = "Mask name or ID." };
            var show = new Command("show", "Show a core mask and its cores.") { mask };
            show.SetAction((parsed, ct) => CliOutput.RunAsync(parsed, "mask.show", CliOutput.Args(("mask", parsed.GetValue(mask))), ct));
            group.Subcommands.Add(show);
            group.Subcommands.Add(Create());
            group.Subcommands.Add(Edit());
            group.Subcommands.Add(Duplicate());
            group.Subcommands.Add(Delete());
            return group;
        }

        private static readonly Option<string?> Cores = new("--cores") { Description = "CPU numbers, e.g. 0-7,16." };

        private static readonly Option<string?> Affinity = new("--affinity") { Description = "Instead of --cores: hex mask (0xF0), mask name or preset name." };

        private static Command Create()
        {
            var name = new Argument<string>("name") { Description = "Name of the new mask." };
            var description = new Option<string?>("--description") { Description = "Free text." };
            var color = Color();
            var command = new Command("create", "Create a core mask.") { name, Cores, Affinity, description, color, CliOutput.DryRunOption };
            command.SetAction((parsed, ct) => CliOutput.RunWriteAsync(
                parsed,
                "mask.create",
                ct,
                ("name", parsed.GetValue(name)),
                ("cores", parsed.GetValue(Cores)),
                ("affinity", parsed.GetValue(Affinity)),
                ("description", parsed.GetValue(description)),
                ("color", parsed.GetValue(color))));
            return command;
        }

        private static Command Edit()
        {
            var mask = new Argument<string>("mask") { Description = "Mask name or ID." };
            var name = new Option<string?>("--name") { Description = "New name." };
            var description = new Option<string?>("--description") { Description = "New description." };
            var enabled = new Option<bool?>("--enabled") { Description = "true or false." };
            var color = Color();
            var command = new Command("edit", "Change a core mask.") { mask, name, description, Cores, Affinity, enabled, color, CliOutput.DryRunOption };
            command.SetAction((parsed, ct) => CliOutput.RunWriteAsync(
                parsed,
                "mask.edit",
                ct,
                ("mask", parsed.GetValue(mask)),
                ("name", parsed.GetValue(name)),
                ("description", parsed.GetValue(description)),
                ("cores", parsed.GetValue(Cores)),
                ("affinity", parsed.GetValue(Affinity)),
                ("enabled", parsed.GetValue(enabled)),
                ("color", parsed.GetValue(color))));
            return command;
        }

        private static Option<string?> Color() => new("--color")
        {
            Description = "Color of its processes in the list: #RRGGBB, or 'none'.",
        };

        private static Command Duplicate()
        {
            var mask = new Argument<string>("mask") { Description = "Mask name or ID." };
            var name = new Option<string?>("--name") { Description = "Name of the copy (default: '<name> (Copy)')." };
            var command = new Command("duplicate", "Copy a core mask.") { mask, name, CliOutput.DryRunOption };
            command.SetAction((parsed, ct) => CliOutput.RunWriteAsync(parsed, "mask.duplicate", ct, ("mask", parsed.GetValue(mask)), ("name", parsed.GetValue(name))));
            return command;
        }

        private static Command Delete()
        {
            var mask = new Argument<string>("mask") { Description = "Mask name or ID." };
            var command = new Command("delete", "Delete a core mask (profiles that use it move to 'All Cores').") { mask, CliOutput.YesOption, CliOutput.DryRunOption };
            command.SetAction((parsed, ct) => CliOutput.RunDestructiveAsync(parsed, "mask.delete", ct, $"Delete mask '{parsed.GetValue(mask)}'?", ("mask", parsed.GetValue(mask))));
            return command;
        }
    }
}
