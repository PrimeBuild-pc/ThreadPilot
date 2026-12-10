namespace ThreadPilot.Cli
{
    using System.CommandLine;

    /// <summary>tp process list | show.</summary>
    internal static class ProcessCommands
    {
        public static Command Create()
        {
            var group = new Command("process", "Running processes: list, inspect.");
            group.Subcommands.Add(List());
            group.Subcommands.Add(Show());
            return group;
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
