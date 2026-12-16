namespace ThreadPilot.Cli
{
    using System.CommandLine;

    /// <summary>tp rule list | show | apply-now, tp assoc list.</summary>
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
            var only = new Option<string?>("--rule") { Description = "Only this rule (name or ID)." };
            var applyNow = new Command("apply-now", "Apply the enabled rules to the running processes they match, now.") { only, CliOutput.DryRunOption };
            applyNow.SetAction((parsed, ct) => CliOutput.RunWriteAsync(parsed, "rule.apply-now", ct, ("rule", parsed.GetValue(only))));
            group.Subcommands.Add(applyNow);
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
