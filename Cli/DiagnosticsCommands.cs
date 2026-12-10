namespace ThreadPilot.Cli
{
    using System.CommandLine;

    /// <summary>tp perf snapshot | history, tp log show | path, tp settings get.</summary>
    internal static class DiagnosticsCommands
    {
        public static Command Perf()
        {
            var group = new Command("perf", "System performance: CPU, memory, per-core usage.");
            group.Subcommands.Add(CliOutput.ReadCommand("snapshot", "Show current CPU, memory and per-core usage.", "perf.snapshot"));
            var minutes = new Option<int?>("--minutes") { Description = "How far back to go (default 10)." };
            var history = new Command("history", "Show the performance samples ThreadPilot recorded.") { minutes };
            history.SetAction((parsed, ct) => CliOutput.RunAsync(parsed, "perf.history", CliOutput.Args(("minutes", parsed.GetValue(minutes))), ct));
            group.Subcommands.Add(history);
            return group;
        }

        public static Command Log()
        {
            var group = new Command("log", "ThreadPilot's log.");
            var count = new Option<int?>("--count") { Description = "How many entries (default 100)." };
            var level = new Option<string?>("--level") { Description = "Minimum level: debug, information, warning, error." };
            var since = new Option<string?>("--since") { Description = "Only entries newer than this: 30m, 2h, 1d." };
            var show = new Command("show", "Show recent log entries.") { count, level, since };
            show.SetAction((parsed, ct) => CliOutput.RunAsync(
                parsed,
                "log.show",
                CliOutput.Args(("count", parsed.GetValue(count)), ("level", parsed.GetValue(level)), ("since", parsed.GetValue(since))),
                ct));
            group.Subcommands.Add(show);
            group.Subcommands.Add(CliOutput.ReadCommand("path", "Show the log folder and the current log file.", "log.path"));
            return group;
        }

        public static Command Settings()
        {
            var group = new Command("settings", "ThreadPilot settings.");
            var key = new Argument<string?>("key") { Description = "One setting (as named in the output); all when omitted.", Arity = ArgumentArity.ZeroOrOne };
            var get = new Command("get", "Show the settings, or one of them.") { key };
            get.SetAction((parsed, ct) => CliOutput.RunAsync(parsed, "settings.get", CliOutput.Args(("key", parsed.GetValue(key))), ct));
            group.Subcommands.Add(get);
            return group;
        }
    }
}
