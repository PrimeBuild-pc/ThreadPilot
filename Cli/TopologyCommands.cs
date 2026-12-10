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
            return group;
        }
    }
}
