namespace ThreadPilot.Cli
{
    using System.CommandLine;

    /// <summary>tp process list | show | set | undo.</summary>
    internal static class ProcessCommands
    {
        public static Command Create()
        {
            var group = new Command("process", "Running processes: list, inspect, change, undo.");
            group.Subcommands.Add(List());
            group.Subcommands.Add(Show());
            group.Subcommands.Add(Set());
            group.Subcommands.Add(Undo());
            return group;
        }

        private static Command Set()
        {
            var target = Target();
            var path = PathOption();
            var priority = Choice("--priority", "CPU priority.", "idle", "below-normal", "normal", "above-normal", "high");
            var affinity = new Option<string?>("--affinity")
            {
                Description = "CPUs: a list (0-3,8), a hex mask (0xF0), a mask or preset name, or 'clear' to remove CPU Sets.",
            };
            var io = Choice("--io", "I/O priority.", "very-low", "low", "normal", "high");
            var memory = Choice("--memory", "Memory priority.", "very-low", "low", "medium", "below-normal", "normal");
            var efficiency = Choice("--efficiency", "Efficiency mode (EcoQoS).", "on", "off", "system-managed");
            var saveRule = new Option<bool>("--save-rule") { Description = "Also save these settings as a rule applied when the process starts." };
            var command = new Command("set", "Change a running process (every instance when given a name).")
            {
                target, path, priority, affinity, io, memory, efficiency, saveRule, CliOutput.DryRunOption,
            };
            command.SetAction((parsed, ct) => CliOutput.RunWriteAsync(
                parsed,
                "process.set",
                ct,
                ("target", parsed.GetValue(target)),
                ("path", parsed.GetValue(path)),
                ("priority", parsed.GetValue(priority)),
                ("affinity", parsed.GetValue(affinity)),
                ("io", parsed.GetValue(io)),
                ("memory", parsed.GetValue(memory)),
                ("efficiency", parsed.GetValue(efficiency)),
                ("saveRule", parsed.GetValue(saveRule))));
            return command;
        }

        private static Command Undo()
        {
            var target = Target();
            var path = PathOption();
            var command = new Command("undo", "Put back what 'tp process set' changed on a process.") { target, path, CliOutput.DryRunOption };
            command.SetAction((parsed, ct) => CliOutput.RunWriteAsync(
                parsed,
                "process.undo",
                ct,
                ("target", parsed.GetValue(target)),
                ("path", parsed.GetValue(path))));
            return command;
        }

        private static Argument<string> Target() => new("pid|name") { Description = "A process ID, or an executable name (every instance)." };

        private static Option<string?> PathOption() => new("--path") { Description = "Only instances started from this executable path." };

        internal static Option<string?> Choice(string name, string description, params string[] values)
        {
            var option = new Option<string?>(name) { Description = description };
            option.AcceptOnlyFromAmong(values);
            return option;
        }

        private static Command List()
        {
            var filter = new Option<string?>("--filter") { Description = "Only processes whose name contains this text." };
            var sort = new Option<string>("--sort") { Description = "Sort by cpu, mem, name or pid.", DefaultValueFactory = _ => "cpu" };
            sort.AcceptOnlyFromAmong("cpu", "mem", "name", "pid");
            var top = new Option<int?>("--top") { Description = "How many processes to show (default 50)." };
            var all = new Option<bool>("--all") { Description = "Show every process." };
            var command = new Command("list", "List running processes with CPU, memory, priority and affinity.") { filter, sort, top, all };
            command.SetAction((parsed, ct) => CliOutput.RunAsync(
                parsed,
                "process.list",
                CliOutput.Args(("filter", parsed.GetValue(filter)), ("sort", parsed.GetValue(sort)), ("top", parsed.GetValue(top)), ("all", parsed.GetValue(all))),
                ct));
            return command;
        }

        private static Command Show()
        {
            var target = new Argument<string>("pid|name") { Description = "A process ID, or an executable name (every instance)." };
            var path = new Option<string?>("--path") { Description = "Only instances started from this executable path." };
            var cpuSets = new Option<bool>("--cpu-sets") { Description = "Also read the CPU Sets of the process and its threads." };
            var command = new Command("show", "Show details of a process.") { target, path, cpuSets };
            command.SetAction((parsed, ct) => CliOutput.RunAsync(
                parsed,
                "process.show",
                CliOutput.Args(("target", parsed.GetValue(target)), ("path", parsed.GetValue(path)), ("cpuSets", parsed.GetValue(cpuSets))),
                ct));
            return command;
        }
    }
}
