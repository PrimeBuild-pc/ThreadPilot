namespace ThreadPilot.Cli
{
    using System.CommandLine;
    using System.Text.Json;
    using ThreadPilot.Cli.Protocol;
    using Spectre.Console;

    /// <summary>tp perf snapshot | history | clear-history, tp log show | path | clear | export, tp settings get.</summary>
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
            group.Subcommands.Add(LiveCommands.PerfLive());
            var clear = new Command("clear-history", "Delete the performance samples ThreadPilot recorded.") { CliOutput.YesOption, CliOutput.DryRunOption };
            clear.SetAction((parsed, ct) => CliOutput.RunDestructiveAsync(parsed, "perf.clear-history", ct, "Delete the recorded performance history?"));
            group.Subcommands.Add(clear);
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
            group.Subcommands.Add(Tail());
            group.Subcommands.Add(CliOutput.ReadCommand("path", "Show the log folder and the current log file.", "log.path"));
            group.Subcommands.Add(Clear());
            group.Subcommands.Add(Export());
            return group;
        }

        private static Command Tail()
        {
            var follow = new Option<bool>("--follow", "-f") { Description = "Keep running and print new entries as they are logged (Ctrl+C to stop)." };
            var count = new Option<int?>("--count") { Description = "Without --follow: how many entries (default 20)." };
            var level = new Option<string?>("--level") { Description = "Minimum level: debug, information, warning, error." };
            var interval = LiveCommands.IntervalOption();
            var command = new Command("tail", "Show the last log entries; with --follow, new ones as they arrive.") { follow, count, level, interval };
            command.SetAction((parsed, ct) => parsed.GetValue(follow)
                ? LiveCommands.Follow(parsed, "log.tail", CliOutput.Args(("level", parsed.GetValue(level)), ("intervalMs", parsed.GetValue(interval))), RenderLogEntry, ct)
                : CliOutput.RunAsync(parsed, "log.show", CliOutput.Args(("count", parsed.GetValue(count) ?? 20), ("level", parsed.GetValue(level))), ct, RenderLog));
            return command;
        }

        private static Command Clear()
        {
            var olderThan = new Option<string?>("--older-than") { Description = "Delete log files older than this (30m, 2h, 7d) instead; the current log file stays." };
            var command = new Command("clear", "Clear the activity list the Logs tab shows (log files stay), or with --older-than delete old log files.") { olderThan, CliOutput.YesOption, CliOutput.DryRunOption };
            command.SetAction((parsed, ct) => CliOutput.RunDestructiveAsync(
                parsed,
                "log.clear",
                ct,
                parsed.GetValue(olderThan) is { } age ? $"Delete the log files older than {age}?" : "Clear the activity list?",
                ("olderThan", parsed.GetValue(olderThan))));
            return command;
        }

        // The app sends the entries and tp writes the file: the elevated app never opens a path the client names.
        private static Command Export()
        {
            var file = new Argument<string>("file") { Description = "Text file to write." };
            var count = new Option<int?>("--count") { Description = "How many entries (default and maximum 1000)." };
            var level = new Option<string?>("--level") { Description = "Minimum level: debug, information, warning, error." };
            var since = new Option<string?>("--since") { Description = "Only entries newer than this: 30m, 2h, 1d (default 1d)." };
            var force = new Option<bool>("--force") { Description = "Overwrite the file if it exists." };
            var command = new Command("export", "Write the recent log entries to a text file.") { file, count, level, since, force };
            command.SetAction(async (parsed, ct) =>
            {
                var path = Path.GetFullPath(parsed.GetValue(file)!);
                if (File.Exists(path) && !parsed.GetValue(force))
                {
                    return CliOutput.Fail(parsed, CliErrorCodes.InvalidArguments, $"'{path}' exists: add --force to overwrite it.", CliExitCodes.Usage);
                }

                var result = await AppConnection.CallAsync(
                    parsed,
                    "log.show",
                    CliOutput.Args(("count", parsed.GetValue(count) ?? 1000), ("level", parsed.GetValue(level)), ("since", parsed.GetValue(since) ?? "1d")),
                    true,
                    ct);
                if (!result.Ok)
                {
                    return result.ExitCode;
                }

                var lines = result.Data.EnumerateArray().SelectMany(ExportLines).ToList();
                try
                {
                    await File.WriteAllLinesAsync(path, lines, ct);
                }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
                {
                    return CliOutput.Fail(parsed, CliErrorCodes.Internal, $"Could not write '{path}': {ex.Message}", CliExitCodes.Error);
                }

                var entries = result.Data.GetArrayLength();
                if (CliOutput.IsJson(parsed))
                {
                    Console.Out.WriteLine(CliOutput.Args(("file", path), ("entries", entries)).GetRawText());
                    return CliExitCodes.Ok;
                }

                return CliOutput.Message(parsed, $"{entries} log entries written to {path}");
            });
            return command;
        }

        private static IEnumerable<string> ExportLines(JsonElement e)
        {
            var time = e.GetProperty("time").GetDateTime().ToLocalTime();
            yield return $"{time:yyyy-MM-dd HH:mm:ss.fff} [{e.GetProperty("level").GetString()}] {e.GetProperty("category").GetString()}: {e.GetProperty("message").GetString()}";
            if (e.TryGetProperty("exception", out var ex) && ex.ValueKind == JsonValueKind.String)
            {
                yield return "    " + ex.GetString();
            }
        }

        public static Command Settings()
        {
            var group = new Command("settings", "ThreadPilot settings.");
            var key = new Argument<string?>("key") { Description = "One setting (as named in the output); all when omitted.", Arity = ArgumentArity.ZeroOrOne };
            var get = new Command("get", "Show the settings, or one of them.") { key };
            get.SetAction((parsed, ct) => CliOutput.RunAsync(parsed, "settings.get", CliOutput.Args(("key", parsed.GetValue(key))), ct));
            group.Subcommands.Add(get);
            group.Subcommands.Add(Set());
            group.Subcommands.Add(ExportSettings());
            group.Subcommands.Add(ImportSettings());
            var reset = new Command("reset", "Reset every setting to its default.") { CliOutput.YesOption, CliOutput.DryRunOption };
            reset.SetAction((parsed, ct) => CliOutput.RunDestructiveAsync(parsed, "settings.reset", ct, "Reset all settings to their defaults?"));
            group.Subcommands.Add(reset);
            return group;
        }

        public static Command Update()
        {
            var group = new Command("update", "ThreadPilot updates (not for the Microsoft Store version).");
            group.Subcommands.Add(CliOutput.ReadCommand("check", "Check whether a newer version is available.", "update.check"));
            var install = new Command("install", "Download, verify and install the newer version; ThreadPilot restarts.") { CliOutput.YesOption, CliOutput.DryRunOption };
            install.SetAction((parsed, ct) => CliOutput.RunDestructiveAsync(parsed, "update.install", ct, "Install the update now? ThreadPilot will close and restart."));
            group.Subcommands.Add(install);
            return group;
        }

        private static Command Set()
        {
            var key = new Argument<string>("key") { Description = "Setting name as shown by 'tp settings get' (e.g. minimizeToTray)." };
            var value = new Argument<string>("value") { Description = "true/false (or on/off), a number, a name or text, as the setting needs." };
            var command = new Command("set", "Change one setting.") { key, value, CliOutput.DryRunOption };
            command.SetAction((parsed, ct) => CliOutput.RunWriteAsync(parsed, "settings.set", ct, ("key", parsed.GetValue(key)), ("value", parsed.GetValue(value))));
            return command;
        }

        // The app (elevated) never opens a path from the client: it returns the bundle and tp writes the file.
        private static Command ExportSettings()
        {
            var file = new Argument<string>("file") { Description = "JSON file to write (same format as Settings > Advanced > Export configuration)." };
            var force = new Option<bool>("--force") { Description = "Overwrite the file if it exists." };
            var command = new Command("export", "Export settings, associations and rules to a file.") { file, force };
            command.SetAction(async (parsed, ct) =>
            {
                var path = Path.GetFullPath(parsed.GetValue(file)!);
                if (File.Exists(path) && !parsed.GetValue(force))
                {
                    return CliOutput.Fail(parsed, CliErrorCodes.InvalidArguments, $"'{path}' exists: add --force to overwrite it.", CliExitCodes.Usage);
                }

                var result = await AppConnection.CallAsync(parsed, "settings.export", default, true, ct);
                if (!result.Ok)
                {
                    return result.ExitCode;
                }

                try
                {
                    await File.WriteAllTextAsync(path, result.Data.GetString() ?? string.Empty, new System.Text.UTF8Encoding(false), ct);
                }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
                {
                    return CliOutput.Fail(parsed, CliErrorCodes.Internal, $"Could not write '{path}': {ex.Message}", CliExitCodes.Error);
                }

                return CliOutput.IsJson(parsed)
                    ? Print(CliOutput.Args(("file", path)).GetRawText())
                    : CliOutput.Message(parsed, $"Configuration written to {path}");
            });
            return command;
        }

        private static int Print(string text)
        {
            Console.Out.WriteLine(text);
            return CliExitCodes.Ok;
        }

        private static Command ImportSettings()
        {
            var file = new Argument<string>("file") { Description = "A configuration file exported by ThreadPilot, at most 4 MB." };
            var command = new Command("import", "Replace settings, associations and rules with the ones in a file.") { file, CliOutput.YesOption, CliOutput.DryRunOption };
            command.SetAction((parsed, ct) =>
            {
                var path = parsed.GetValue(file)!;
                if (!File.Exists(path))
                {
                    return Task.FromResult(CliOutput.Fail(parsed, CliErrorCodes.NotFound, $"'{path}' does not exist.", CliExitCodes.NotFound));
                }

                if (new FileInfo(path).Length is 0 or > 4 * 1024 * 1024)
                {
                    return Task.FromResult(CliOutput.Fail(parsed, CliErrorCodes.InvalidArguments, "A configuration file must be between 1 byte and 4 MB.", CliExitCodes.Usage));
                }

                return CliOutput.RunDestructiveAsync(
                    parsed,
                    "settings.import",
                    ct,
                    $"Replace the current settings, associations and rules with those in '{Path.GetFileName(path)}'?",
                    ("name", Path.GetFileName(path)),
                    ("content", File.ReadAllText(path)));
            });
            return command;
        }

        /// <summary>One line per entry, local time: a log reads better as lines than as a table.</summary>
        private static void RenderLog(JsonElement entries)
        {
            foreach (var e in entries.EnumerateArray())
            {
                RenderLogEntry(e);
            }
        }

        private static void RenderLogEntry(JsonElement e)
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
