namespace ThreadPilot.Cli
{
    using System.CommandLine;
    using System.Text.Json;
    using Spectre.Console;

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
            var count = new Option<int?>("--count") { Description = "How many entries (default 100, at most 1000)." };
            var level = new Option<string?>("--level") { Description = "Minimum level: debug, information, warning, error." };
            var since = new Option<string?>("--since") { Description = "Only entries newer than this: 30m, 2h, 1d." };
            var show = new Command("show", "Show recent log entries (filters look at the newest 1000 of the window, default the last day).") { count, level, since };
            show.SetAction((parsed, ct) => CliOutput.RunAsync(
                parsed,
                "log.show",
                CliOutput.Args(("count", parsed.GetValue(count)), ("level", parsed.GetValue(level)), ("since", parsed.GetValue(since))),
                ct,
                RenderLog));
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

        /// <summary>One line per entry, local time: a log reads better as lines than as a table.</summary>
        private static void RenderLog(JsonElement entries)
        {
            foreach (var e in entries.EnumerateArray())
            {
                var time = e.GetProperty("time").GetDateTime().ToLocalTime();
                var level = e.GetProperty("level").GetString();
                var color = level switch { "Critical" or "Error" => "red", "Warning" => "yellow", "Debug" or "Trace" => "grey", _ => "default" };
                AnsiConsole.MarkupLine($"[grey]{time:yyyy-MM-dd HH:mm:ss}[/] [{color}]{Markup.Escape(level ?? string.Empty),-11}[/] [grey]{Markup.Escape(e.GetProperty("category").GetString() ?? string.Empty)}[/] {Markup.Escape(e.GetProperty("message").GetString() ?? string.Empty)}");
                if (e.TryGetProperty("exception", out var ex) && ex.ValueKind == JsonValueKind.String)
                {
                    AnsiConsole.MarkupLine($"    [red]{Markup.Escape(ex.GetString()!)}[/]");
                }
            }
        }
    }
}
