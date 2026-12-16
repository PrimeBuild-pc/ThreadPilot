namespace ThreadPilot.Cli
{
    using System.CommandLine;
    using System.Globalization;
    using System.Text.Json;
    using Spectre.Console;
    using Spectre.Console.Rendering;
    using ThreadPilot.Cli.Protocol;

    /// <summary>tp dashboard: live process table plus the main switches. Drawing and I/O only; the keys live in DashboardState.</summary>
    internal static class DashboardCommand
    {
        private const int StreamTop = 60;
        private static readonly string[] Priorities = ["idle", "below-normal", "normal", "above-normal", "high"];

        private sealed record Sample(IReadOnlyList<DashRow> Rows, double Cpu);

        private sealed record Info(string PowerPlan, string GameBoost, string Monitor);

        public static Command Create()
        {
            var command = new Command("dashboard", "Full-screen live view: processes, power plan, Game Boost. The keys are listed at the bottom; q quits.");
            command.SetAction(RunAsync);
            return command;
        }

        private static async Task<int> RunAsync(ParseResult parsed, CancellationToken ct)
        {
            if (Console.IsOutputRedirected || Console.IsInputRedirected)
            {
                return CliOutput.Fail(parsed, CliErrorCodes.InvalidArguments, "dashboard needs an interactive terminal.", CliExitCodes.Usage);
            }

            // Also starts the app in the tray when needed and reports the usual errors before the screen is taken over.
            var hello = await AppConnection.CallAsync(parsed, "monitor.status", default, true, ct);
            if (!hello.Ok)
            {
                return hello.ExitCode;
            }

            using var api = new Api();
            using var feed = new Feed();
            var state = DashboardState.Create(Elevation.IsElevated(), Elevation.WriteRefusedMessage(), PageSize());
            var info = await LoadInfoAsync(api, ct);
            var cpu = 0.0;
            feed.Restart(state.Sort, state.Filter);

            while (!ct.IsCancellationRequested)
            {
                var pending = DashCommand.None;
                try
                {
                    await AnsiConsole.Live(Draw(state, info, cpu)).AutoClear(true).StartAsync(async live =>
                    {
                        while (!ct.IsCancellationRequested)
                        {
                            var dirty = false;
                            var page = PageSize();
                            if (page != state.PageSize)
                            {
                                state = state with { PageSize = page };
                                dirty = true;
                            }

                            while (Console.KeyAvailable)
                            {
                                var (next, command) = state.Apply(Console.ReadKey(true));
                                state = next;
                                dirty = true;
                                if (command == DashCommand.Restream)
                                {
                                    feed.Restart(state.Sort, state.Filter);
                                }
                                else if (command != DashCommand.None)
                                {
                                    pending = command;
                                    return;
                                }
                            }

                            if (feed.Take() is { } sample)
                            {
                                state = state.WithRows(sample.Rows);
                                cpu = sample.Cpu;
                                dirty = true;
                            }

                            if (feed.Error is { } error && state.Status != error)
                            {
                                state = state with { Status = error };
                                dirty = true;
                            }

                            if (dirty)
                            {
                                live.UpdateTarget(Draw(state, info, cpu));
                                live.Refresh();
                            }

                            await Task.Delay(40, ct);
                        }
                    });
                }
                catch (OperationCanceledException)
                {
                    break;
                }

                if (pending is DashCommand.Quit or DashCommand.None)
                {
                    break;
                }

                var status = await RunActionAsync(pending, state, api, ct);
                info = await LoadInfoAsync(api, ct);
                state = state with { Status = status };
            }

            return CliExitCodes.Ok;
        }

        private static int PageSize() => Math.Max(3, Console.WindowHeight - 9);

        private static async Task<string> RunActionAsync(DashCommand command, DashboardState state, Api api, CancellationToken ct)
        {
            AnsiConsole.Clear();
            var row = state.SelectedRow;
            switch (command)
            {
                case DashCommand.Reload:
                    return "Reloaded.";
                case DashCommand.Priority when row is not null:
                    var priority = AnsiConsole.Prompt(new SelectionPrompt<string>().Title(Markup.Escape($"Priority for {row.Name} ({row.Pid})")).AddChoices([.. Priorities, "(cancel)"]));
                    return priority == "(cancel)" ? string.Empty : await api.WriteAsync("process.set", CliOutput.Args(("target", row.Pid.ToString(CultureInfo.InvariantCulture)), ("priority", priority)), ct);
                case DashCommand.Affinity when row is not null:
                    var affinity = AnsiConsole.Prompt(new TextPrompt<string>(Markup.Escape($"Affinity for {row.Name} ({row.Pid}): list 0-3,8, hex 0xF0, mask or preset name, 'clear'. Empty cancels:")).AllowEmpty()).Trim();
                    return affinity.Length == 0 ? string.Empty : await api.WriteAsync("process.set", CliOutput.Args(("target", row.Pid.ToString(CultureInfo.InvariantCulture)), ("affinity", affinity)), ct);
                case DashCommand.Undo when row is not null:
                    return await api.WriteAsync("process.undo", CliOutput.Args(("target", row.Pid.ToString(CultureInfo.InvariantCulture))), ct);
                case DashCommand.GameBoost:
                    var current = await api.ReadAsync("gameboost.status", ct);
                    return current is { } status
                        ? await api.WriteAsync(status.GetProperty("enabled").GetBoolean() ? "gameboost.off" : "gameboost.on", default, ct)
                        : "Could not read Game Boost.";
                case DashCommand.PowerPlan:
                    if (await api.ReadAsync("powerplan.list", ct) is not { } plans)
                    {
                        return "Could not read the power plans.";
                    }

                    var names = plans.EnumerateArray().Select(p => (Guid: p.GetProperty("guid").GetString() ?? string.Empty, Name: p.GetProperty("name").GetString() ?? string.Empty)).ToList();
                    var chosen = AnsiConsole.Prompt(new SelectionPrompt<string>().Title("Power plan").AddChoices([.. names.Select(n => n.Name), "(cancel)"]));
                    return chosen == "(cancel)" ? string.Empty : await api.WriteAsync("powerplan.set", CliOutput.Args(("plan", names.First(n => n.Name == chosen).Guid)), ct);
                default:
                    return string.Empty;
            }
        }

        private static async Task<Info> LoadInfoAsync(Api api, CancellationToken ct)
        {
            var plan = await api.ReadAsync("powerplan.active", ct);
            var boost = await api.ReadAsync("gameboost.status", ct);
            var monitor = await api.ReadAsync("monitor.status", ct);
            return new Info(
                plan is { } p && p.TryGetProperty("name", out var name) ? name.GetString() ?? "?" : "?",
                boost is { } b ? (b.GetProperty("enabled").GetBoolean() ? "on" : "off") : "?",
                monitor is { } m ? (m.GetProperty("running").GetBoolean() ? "on" : "off") : "?");
        }

        private static Rows Draw(DashboardState state, Info info, double cpu)
        {
            var header = new Panel(new Markup(Markup.Escape($"Power plan: {info.PowerPlan}   Game Boost: {info.GameBoost}   Monitor: {info.Monitor}   CPU: {cpu.ToString("0.0", CultureInfo.InvariantCulture)}%")))
                .Header("ThreadPilot").Expand();
            var table = new Table().Border(TableBorder.Simple).Expand();
            foreach (var column in new[] { " ", "PID", "Name", "CPU %", "Mem MB", "Priority", "Affinity" })
            {
                table.AddColumn(new TableColumn(column) { NoWrap = true });
            }

            var start = state.VisibleStart;
            for (var i = start; i < Math.Min(state.Rows.Count, start + state.PageSize); i++)
            {
                var r = state.Rows[i];
                var selected = i == state.Selected;

                // The marker shows the selection even where the terminal drops colors.
                var style = selected ? new Style(Color.Black, Color.Aqua, Decoration.Bold) : Style.Plain;
                table.AddRow(
                    new Text(selected ? "›" : " ", selected ? new Style(Color.Aqua, decoration: Decoration.Bold) : Style.Plain),
                    new Text(r.Pid.ToString(CultureInfo.InvariantCulture), style),
                    new Text(r.Name, style),
                    new Text(r.Cpu is { } c ? c.ToString("0.0", CultureInfo.InvariantCulture) : "-", style),
                    new Text(r.MemoryMb.ToString("0.0", CultureInfo.InvariantCulture), style),
                    new Text(r.Priority, style),
                    new Text(r.Affinity, style));
            }

            var line = state.Typing
                ? $"Filter: {state.Draft}_  (Enter applies, Esc cancels)"
                : $"Sort: {state.Sort}   Filter: {(state.Filter.Length == 0 ? "-" : state.Filter)}   {state.Status}";
            var keys = "[grey]Up/Down/PgUp/PgDn select  s sort  / filter  p priority  a affinity  u undo  g Game Boost  w power plan  r reload  q quit[/]";
            return new Rows(header, table, new Text(line), new Markup(keys));
        }

        /// <summary>The request connection: reads and writes, quiet (errors become the status line, not output on the screen).</summary>
        private sealed class Api : IDisposable
        {
            private CliPipeClient? client;

            public async Task<JsonElement?> ReadAsync(string command, CancellationToken ct) =>
                await this.SendAsync(command, default, ct) is { Ok: true } response ? response.Data : null;

            public async Task<string> WriteAsync(string command, JsonElement args, CancellationToken ct)
            {
                if (await this.SendAsync(command, args, ct) is not { } response)
                {
                    return "Lost the connection to ThreadPilot.";
                }

                if (!response.Ok)
                {
                    return $"failed: {response.Error?.Message}";
                }

                return response.Data.ValueKind == JsonValueKind.Array
                    ? string.Join(" | ", response.Data.EnumerateArray().Take(2).Select(Describe))
                    : "applied";
            }

            public void Dispose() => this.client?.Dispose();

            private static string Describe(JsonElement change)
            {
                string Text(string name) => change.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.String ? v.GetString() ?? string.Empty : string.Empty;
                var message = Text("message");
                return $"{Text("status")}: {Text("setting")} {Text("before")} -> {Text("after")}{(message.Length == 0 ? string.Empty : " (" + message + ")")}";
            }

            private async Task<CliResponse?> SendAsync(string command, JsonElement args, CancellationToken ct)
            {
                // The app drops a connection idle for 30 s, so a kept one may be dead: reconnect once.
                for (var attempt = 0; ; attempt++)
                {
                    var reused = this.client is not null;
                    try
                    {
                        this.client ??= await CliPipeClient.ConnectAsync(CliProtocol.PipeName, 1500, true, ct);
                        return await this.client.SendAsync(command, args, ct);
                    }
                    catch (Exception ex) when (ex is IOException or InvalidDataException or JsonException or TimeoutException or UnauthorizedAccessException)
                    {
                        this.client?.Dispose();
                        this.client = null;
                        if (!reused || attempt > 0)
                        {
                            return null;
                        }
                    }
                }
            }
        }

        /// <summary>The process.top stream on its own connection and task; Restart switches to a new sort or filter.</summary>
        private sealed class Feed : IDisposable
        {
            private CancellationTokenSource? running;
            private Sample? latest;

            public string? Error { get; private set; }

            public void Restart(string sort, string filter)
            {
                this.running?.Cancel();
                this.running = new CancellationTokenSource();
                this.Error = null;
                _ = this.RunAsync(CliOutput.Args(("sort", sort), ("filter", filter.Length == 0 ? null : filter), ("top", StreamTop)), this.running.Token);
            }

            public Sample? Take() => Interlocked.Exchange(ref this.latest, null);

            public void Dispose() => this.running?.Cancel();

            private async Task RunAsync(JsonElement args, CancellationToken ct)
            {
                try
                {
                    using var client = await CliPipeClient.ConnectAsync(CliProtocol.PipeName, 1500, true, ct);
                    await foreach (var response in client.StreamAsync("process.top", args, ct))
                    {
                        if (ct.IsCancellationRequested)
                        {
                            return; // restarted: this stream's rows belong to the old sort or filter
                        }

                        if (!response.Ok)
                        {
                            this.Error = response.Error?.Message ?? "The live view failed.";
                            return;
                        }

                        var rows = response.Data.GetProperty("top").EnumerateArray().Select(e => new DashRow(
                            e.GetProperty("pid").GetInt32(),
                            e.GetProperty("name").GetString() ?? string.Empty,
                            e.TryGetProperty("cpu", out var cpu) && cpu.ValueKind == JsonValueKind.Number ? cpu.GetDouble() : null,
                            e.GetProperty("memoryMb").GetDouble(),
                            e.GetProperty("priority").GetString() ?? string.Empty,
                            e.GetProperty("affinity").GetString() ?? string.Empty)).ToList();
                        this.latest = new Sample(rows, response.Data.GetProperty("cpuTotal").GetDouble());
                    }

                    if (!ct.IsCancellationRequested)
                    {
                        this.Error = "ThreadPilot closed the live view.";
                    }
                }
                catch (OperationCanceledException)
                {
                    // Restarted or leaving.
                }
                catch (Exception ex) when (ex is IOException or InvalidDataException or JsonException or TimeoutException or UnauthorizedAccessException)
                {
                    this.Error = $"Lost the connection to ThreadPilot: {ex.Message}";
                }
            }
        }
    }
}
