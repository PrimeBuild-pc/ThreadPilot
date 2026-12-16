namespace ThreadPilot.Cli
{
    using System.CommandLine;
    using ThreadPilot.Cli.Protocol;

    /// <summary>tp shell: a prompt that runs each line as a tp command. One pipe connection per command, as outside the shell.</summary>
    internal static class ShellCommand
    {
        private static readonly string[] NotInShell = ["shell", "dashboard"];

        public static Command Create(RootCommand root)
        {
            var command = new Command("shell", "Interactive prompt: type tp commands without the 'tp' prefix. 'help' shows them, 'exit' leaves.");
            command.SetAction((parsed, ct) => RunAsync(root, ct));
            return command;
        }

        private static async Task<int> RunAsync(RootCommand root, CancellationToken ct)
        {
            var interactive = !Console.IsInputRedirected;
            while (!ct.IsCancellationRequested)
            {
                if (interactive)
                {
                    Console.Write("tp> ");
                }

                var line = Console.ReadLine(); // null on Ctrl+Z / end of input
                if (line is null || ct.IsCancellationRequested)
                {
                    break;
                }

                line = line.Trim();
                if (line.Length == 0)
                {
                    continue;
                }

                if (line is "exit" or "quit")
                {
                    break;
                }

                List<string> args;
                try
                {
                    args = line == "help" ? ["--help"] : ShellLine.Split(line);
                }
                catch (FormatException ex)
                {
                    Console.Error.WriteLine($"tp: {ex.Message}");
                    continue;
                }

                if (args.Count > 0 && NotInShell.Contains(args[0], StringComparer.OrdinalIgnoreCase))
                {
                    Console.Error.WriteLine($"tp: '{args[0]}' cannot run inside the shell.");
                    continue;
                }

                await root.Parse(args).InvokeAsync(null, ct);
            }

            return CliExitCodes.Ok;
        }
    }
}
