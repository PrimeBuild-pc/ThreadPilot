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
