namespace ThreadPilot.Cli
{
    using System.CommandLine;
    using System.Text.Json;
    using Spectre.Console;
    using ThreadPilot.Cli.Protocol;

    /// <summary>Human output (Spectre) or --json (stable, for scripts and agents), and errors with their exit code.</summary>
    internal static class CliOutput
    {
        public static readonly Option<bool> JsonOption = new("--json")
        {
            Description = "Print machine-readable JSON instead of tables.",
            Recursive = true,
        };

        public static readonly Option<bool> DryRunOption = new("--dry-run")
        {
            Description = "Show what would change without changing anything.",
        };

        public static readonly Option<bool> YesOption = new("--yes")
        {
            Description = "Do not ask for confirmation.",
        };

        public static bool IsJson(ParseResult parsed) => parsed.GetValue(JsonOption);

        public static int Fail(ParseResult parsed, string code, string message, int exitCode)
        {
            if (IsJson(parsed))
            {
                var error = JsonSerializer.Serialize(new CliError(code, message), CliJson.Info<CliError>());
                Console.Out.WriteLine($"{{\"error\":{error}}}");
            }
            else
            {
                Console.Error.WriteLine($"tp: {message}");
            }

            return exitCode;
        }

        public static int Fail(ParseResult parsed, CliError error) =>
            Fail(parsed, error.Code, error.Message, CliExitCodes.FromErrorCode(error.Code));

        public static int Message(ParseResult parsed, string text)
        {
            if (IsJson(parsed))
            {
                Console.Out.WriteLine("{}");
            }
            else
            {
                AnsiConsole.MarkupLine(Markup.Escape(text));
            }

            return CliExitCodes.Ok;
        }

        private const int MaxTableColumns = 8;

        /// <summary>A command without arguments that sends one read request.</summary>
        public static Command ReadCommand(string name, string description, string wireCommand)
        {
            var command = new Command(name, description);
            command.SetAction((parsed, ct) => RunAsync(parsed, wireCommand, default, ct));
            return command;
        }

        /// <summary>A write command without arguments (only --dry-run).</summary>
        public static Command WriteCommand(string name, string description, string wireCommand)
        {
            var command = new Command(name, description) { DryRunOption };
            command.SetAction((parsed, ct) => RunWriteAsync(parsed, wireCommand, ct));
            return command;
        }

        /// <summary>Sends a read command (starting the app in the tray if needed) and prints its data: raw with --json, else as tables.</summary>
        public static async Task<int> RunAsync(ParseResult parsed, string command, JsonElement args, CancellationToken cancellationToken, Action<JsonElement>? render = null)
        {
            var result = await AppConnection.CallAsync(parsed, command, args, true, cancellationToken);
            if (!result.Ok)
            {
                return result.ExitCode;
            }

            if (IsJson(parsed))
            {
                Console.Out.WriteLine(result.Data.ValueKind == JsonValueKind.Undefined ? "null" : result.Data.GetRawText());
            }
            else
            {
                (render ?? (data => Render(data, null)))(result.Data);
            }

            return CliExitCodes.Ok;
        }

        /// <summary>
        /// Sends a write command: refused here, before starting or reaching the app, when tp is not elevated (decision 10).
        /// Adds dryRun from --dry-run; exits 1 when any reported change failed, so scripts can tell.
        /// </summary>
        public static async Task<int> RunWriteAsync(ParseResult parsed, string command, CancellationToken cancellationToken, params (string Name, object? Value)[] args)
        {
            if (!Elevation.IsElevated())
            {
                return Fail(parsed, CliErrorCodes.AccessDenied, Elevation.WriteRefusedMessage(), CliExitCodes.AccessDenied);
            }

            var result = await AppConnection.CallAsync(parsed, command, Args([.. args, ("dryRun", parsed.GetValue(DryRunOption))]), true, cancellationToken);
            if (!result.Ok)
            {
                return result.ExitCode;
            }

            if (IsJson(parsed))
            {
                Console.Out.WriteLine(result.Data.ValueKind == JsonValueKind.Undefined ? "null" : result.Data.GetRawText());
            }
            else
            {
                Render(result.Data, null);
            }

            return HasFailedChange(result.Data) ? CliExitCodes.Error : CliExitCodes.Ok;
        }

        /// <summary>
        /// A write that destroys data: asks "y/N" unless --yes (or --dry-run); with redirected input it refuses (usage error)
        /// instead of guessing, so a script has to say --yes.
        /// </summary>
        public static async Task<int> RunDestructiveAsync(ParseResult parsed, string command, CancellationToken cancellationToken, string question, params (string Name, object? Value)[] args)
        {
            if (!Elevation.IsElevated())
            {
                return Fail(parsed, CliErrorCodes.AccessDenied, Elevation.WriteRefusedMessage(), CliExitCodes.AccessDenied);
            }

            if (!parsed.GetValue(DryRunOption) && !parsed.GetValue(YesOption))
            {
                if (Console.IsInputRedirected)
                {
                    return Fail(parsed, CliErrorCodes.InvalidArguments, "This deletes data and there is no console to ask: add --yes.", CliExitCodes.Usage);
                }

                Console.Error.Write($"{question} [y/N] ");
                var answer = Console.ReadLine()?.Trim();
                if (!string.Equals(answer, "y", StringComparison.OrdinalIgnoreCase) && !string.Equals(answer, "yes", StringComparison.OrdinalIgnoreCase))
                {
                    Message(parsed, "Cancelled: nothing was changed.");
                    return CliExitCodes.Error;
                }
            }

            return await RunWriteAsync(parsed, command, cancellationToken, args);
        }

        private static bool HasFailedChange(JsonElement data) =>
            data.ValueKind == JsonValueKind.Array
            && data.EnumerateArray().Any(e => e.ValueKind == JsonValueKind.Object && e.TryGetProperty("status", out var s) && s.GetString() == "failed");

        /// <summary>
        /// Generic human rendering of a command's JSON data: arrays of objects become tables, objects become key/value
        /// grids, nested lists of objects follow as their own titled tables. The JSON is the contract; this is a view of it.
        /// </summary>
        public static void Render(JsonElement data, string? title)
        {
            if (title != null)
            {
                AnsiConsole.MarkupLine($"[bold]{Markup.Escape(title)}[/]");
            }

            switch (data.ValueKind)
            {
                case JsonValueKind.Array when data.GetArrayLength() == 0:
                    AnsiConsole.MarkupLine("[grey](none)[/]");
                    break;
                case JsonValueKind.Array when data[0].ValueKind == JsonValueKind.Object:
                    var columns = data.EnumerateArray().SelectMany(row => row.EnumerateObject().Select(p => p.Name)).Distinct().ToList();
                    if (columns.Count > MaxTableColumns && title == null)
                    {
                        // Top-level detail records (process show) read better one block each; nested lists stay tables.
                        foreach (var item in data.EnumerateArray())
                        {
                            Render(item, null);
                            AnsiConsole.WriteLine();
                        }

                        break;
                    }

                    var table = new Table().Border(TableBorder.Simple);
                    foreach (var column in columns)
                    {
                        var values = data.EnumerateArray().Select(row => row.TryGetProperty(column, out var value) ? Cell(value) : string.Empty);
                        table.AddColumn(new TableColumn(Markup.Escape(column)) { NoWrap = TableColumns.KeepOnOneLine(column, values) });
                    }

                    foreach (var row in data.EnumerateArray())
                    {
                        table.AddRow(columns.Select(c => (Spectre.Console.Rendering.IRenderable)new Text(row.TryGetProperty(c, out var v) ? Cell(v) : string.Empty)).ToArray());
                    }

                    AnsiConsole.Write(table);
                    break;
                case JsonValueKind.Array when data.EnumerateArray().All(e => e.ValueKind == JsonValueKind.Array && e.GetArrayLength() > 0 && e[0].ValueKind == JsonValueKind.Object):
                    foreach (var item in data.EnumerateArray())
                    {
                        Render(item, null);
                    }

                    break;
                case JsonValueKind.Object:
                    var nested = new List<JsonProperty>();
                    var rows = new List<(string, string)>();
                    foreach (var property in data.EnumerateObject())
                    {
                        if (property.Value.ValueKind == JsonValueKind.Object
                            || (property.Value.ValueKind == JsonValueKind.Array && property.Value.EnumerateArray().Any(e => e.ValueKind == JsonValueKind.Object)))
                        {
                            nested.Add(property);
                        }
                        else
                        {
                            rows.Add((property.Name, Cell(property.Value)));
                        }
                    }

                    KeyValues(rows);
                    foreach (var property in nested)
                    {
                        AnsiConsole.WriteLine();
                        Render(property.Value, property.Name);
                    }

                    break;
                case JsonValueKind.Undefined or JsonValueKind.Null:
                    break;
                default:
                    AnsiConsole.WriteLine(Cell(data));
                    break;
            }
        }

        internal static string Cell(JsonElement value) => value.ValueKind switch
        {
            JsonValueKind.String => value.GetString() ?? string.Empty,
            JsonValueKind.True => "yes",
            JsonValueKind.False => "no",
            JsonValueKind.Null or JsonValueKind.Undefined => string.Empty,
            JsonValueKind.Array when value.EnumerateArray().All(e => e.ValueKind is not (JsonValueKind.Object or JsonValueKind.Array)) =>
                string.Join(", ", value.EnumerateArray().Select(Cell)),
            _ => value.GetRawText(),
        };

        /// <summary>Builds the args object of a request; null values are left out.</summary>
        public static JsonElement Args(params (string Name, object? Value)[] values)
        {
            using var buffer = new MemoryStream();
            using (var writer = new Utf8JsonWriter(buffer))
            {
                writer.WriteStartObject();
                foreach (var (name, value) in values)
                {
                    switch (value)
                    {
                        case string text:
                            writer.WriteString(name, text);
                            break;
                        case int number:
                            writer.WriteNumber(name, number);
                            break;
                        case bool flag:
                            writer.WriteBoolean(name, flag);
                            break;
                    }
                }

                writer.WriteEndObject();
            }

            using var document = JsonDocument.Parse(buffer.ToArray());
            return document.RootElement.Clone();
        }

        public static void KeyValues(IEnumerable<(string Key, string Value)> rows)
        {
            var grid = new Grid().AddColumn().AddColumn();
            foreach (var (key, value) in rows)
            {
                grid.AddRow(new Markup($"[grey]{Markup.Escape(key)}[/]"), new Text(value));
            }

            AnsiConsole.Write(grid);
        }
    }
}
