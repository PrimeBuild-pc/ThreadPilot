namespace ThreadPilot.Cli
{
    using System.CommandLine;

    /// <summary>tp rule list | show, tp assoc list.</summary>
    internal static class RuleCommands
    {
        public static Command Rule()
        {
            var group = new Command("rule", "Persistent process rules (applied when a process starts).");
            group.Subcommands.Add(CliOutput.ReadCommand("list", "List the process rules.", "rule.list"));
            var rule = new Argument<string>("rule") { Description = "Rule name or ID." };
            var show = new Command("show", "Show a process rule in full.") { rule };
            show.SetAction((parsed, ct) => CliOutput.RunAsync(parsed, "rule.show", CliOutput.Args(("rule", parsed.GetValue(rule))), ct));
            group.Subcommands.Add(show);
            return group;
        }

        public static Command Assoc()
        {
            var group = new Command("assoc", "Process → power plan associations.");
            group.Subcommands.Add(CliOutput.ReadCommand("list", "List the associations in match order.", "assoc.list"));
            return group;
        }
    }
}
