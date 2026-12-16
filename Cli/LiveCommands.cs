namespace ThreadPilot.Cli
{
    using System.CommandLine;
    using System.Globalization;
    using System.Text.Json;
    using Spectre.Console;

    /// <summary>The live views: tp top, tp perf live and tp log tail --follow (one stream on the control pipe each).</summary>
    internal static class LiveCommands
    {
        public static Option<int?> IntervalOption() =>
            new("--interval") { Description = "Milliseconds between updates (500-10000, default 1000)." };

        /// <summary>With --json every event is one JSON line (NDJSON) on stdout; otherwise render draws it.</summary>
        public static Task<int> Follow(ParseResult parsed, string command, JsonElement args, Action<JsonElement> render, CancellationToken cancellationToken) =>
            AppConnection.StreamAsync(
                parsed,
                command,
                args,
                data =>
                {
                    if (CliOutput.IsJson(parsed))
                    {
                        Console.Out.WriteLine(data.GetRawText());
                    }
                    else
                    {
                        render(data);
                    }
                },
                cancellationToken);

        public static Command Top()
        {
            var filter = new Option<string?>("--filter") { Description = "Only processes whose name contains this text." };
            var sort = new Option<string>("--sort") { Description = "Sort by cpu, mem, name or pid.", DefaultValueFactory = _ => "cpu" };
            sort.AcceptOnlyFromAmong("cpu", "mem", "name", "pid");
            var top = new Option<int?>("--top") { Description = "How many processes to show (default 25)." };
            var interval = IntervalOption();
            var command = new Command("top", "Live process list with CPU, memory, priority and affinity. Press q or Ctrl+C to quit.") { filter, sort, top, interval };
            command.SetAction(async (parsed, ct) =>
            {
                var args = CliOutput.Args(("filter", parsed.GetValue(filter)), ("sort", parsed.GetValue(sort)), ("top", parsed.GetValue(top)), ("intervalMs", parsed.GetValue(interval)));
                if (CliOutput.IsJson(parsed))
                {
                    return await Follow(parsed, "process.top", args, _ => { }, ct);
                }

                using var stop = CancellationTokenSource.CreateLinkedTokenSource(ct);
                if (Console.IsOutputRedirected)
                {
                    // Redirected without --json: one table, then done (a script wanting a stream asks for --json).
                    return await Follow(
                        parsed,
                        "process.top",
                        args,
                        data =>
                        {
                            AnsiConsole.Write(TopTable(data));
                            stop.Cancel();
                        },
                        stop.Token);
                }

                WatchForQuit(stop);
                return await AnsiConsole.Live(new Text("Waiting for the first sample...")).StartAsync(live =>
                    Follow(parsed, "process.top", args, data => live.UpdateTarget(TopTable(data)), stop.Token));
            });
            return command;
        }

        public static Command PerfLive()
        {
            var interval = IntervalOption();
            var command = new Command("live", "Print CPU and memory every interval until Ctrl+C.") { interval };
            command.SetAction((parsed, ct) => Follow(parsed, "perf.live", CliOutput.Args(("intervalMs", parsed.GetValue(interval))), PerfLine, ct));
            return command;
        }

        private static void PerfLine(JsonElement e)
        {
            var top = e.TryGetProperty("topCpu", out var t) && t.ValueKind == JsonValueKind.Object
                ? $"  top: {t.GetProperty("name").GetString()} {(t.TryGetProperty("cpu", out var c) && c.ValueKind == JsonValueKind.Number ? c.GetDouble().ToString("0.0", CultureInfo.InvariantCulture) + "%" : "-")}"
                : string.Empty;
            var cpu = e.GetProperty("cpu").GetDouble().ToString("0.0", CultureInfo.InvariantCulture);
            var used = e.GetProperty("memoryUsedMb").GetDouble().ToString("0", CultureInfo.InvariantCulture);
            var total = e.GetProperty("memoryTotalMb").GetDouble().ToString("0", CultureInfo.InvariantCulture);
            var percent = e.GetProperty("memoryPercent").GetDouble().ToString("0.0", CultureInfo.InvariantCulture);
            var time = e.GetProperty("time").GetDateTime().ToLocalTime();
            AnsiConsole.WriteLine(Markup.Escape($"{time:HH:mm:ss}  CPU {cpu,5}%  Mem {used}/{total} MB ({percent}%)  Processes {e.GetProperty("processes").GetInt32()}{top}"));
        }

        private static Table TopTable(JsonElement e)
        {
            var total = e.GetProperty("cpuTotal").GetDouble().ToString("0.0", CultureInfo.InvariantCulture);
            var table = new Table().Border(TableBorder.Simple).Title(Markup.Escape($"CPU {total}%  Processes {e.GetProperty("processes").GetInt32()}  (q to quit)"));
            foreach (var column in new[] { "PID", "Name", "CPU %", "Mem MB", "Priority", "Affinity" })
            {
                table.AddColumn(new TableColumn(column) { NoWrap = true });
            }

            foreach (var row in e.GetProperty("top").EnumerateArray())
            {
                table.AddRow(
                    new Text(row.GetProperty("pid").GetInt32().ToString(CultureInfo.InvariantCulture)),
                    new Text(row.GetProperty("name").GetString() ?? string.Empty),
                    new Text(row.TryGetProperty("cpu", out var cpu) && cpu.ValueKind == JsonValueKind.Number ? cpu.GetDouble().ToString("0.0", CultureInfo.InvariantCulture) : "-"),
                    new Text(row.GetProperty("memoryMb").GetDouble().ToString("0.0", CultureInfo.InvariantCulture)),
                    new Text(row.GetProperty("priority").GetString() ?? string.Empty),
                    new Text(row.GetProperty("affinity").GetString() ?? string.Empty));
            }

            return table;
        }

        // Ctrl+C is handled by System.CommandLine; q is the friendlier exit while the table is on screen.
        private static void WatchForQuit(CancellationTokenSource stop)
        {
            if (Console.IsInputRedirected)
            {
                return;
            }

            _ = Task.Run(async () =>
            {
                try
                {
                    while (!stop.IsCancellationRequested)
                    {
                        if (Console.KeyAvailable && Console.ReadKey(true).Key == ConsoleKey.Q)
                        {
                            stop.Cancel();
                        }

                        await Task.Delay(100, stop.Token);
                    }
                }
                catch (Exception ex) when (ex is OperationCanceledException or ObjectDisposedException or InvalidOperationException)
                {
                    // Stream ended or no console: nothing to watch.
                }
            });
        }
    }
}
