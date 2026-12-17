namespace ThreadPilot.Cli
{
    using System.CommandLine;
    using System.Text;
    using ThreadPilot.Cli.Protocol;

    internal static class Program
    {
        private static int Main(string[] args)
        {
            Console.OutputEncoding = Encoding.UTF8;
            var root = new RootCommand("ThreadPilot command line: control the running ThreadPilot app.");
            root.Options.Add(CliOutput.JsonOption);

            var app = new Command("app", "Status and lifetime of the ThreadPilot app.");
            app.Subcommands.Add(AppCommands.Status());
            app.Subcommands.Add(AppCommands.Start());
            app.Subcommands.Add(AppCommands.Stop());
            app.Subcommands.Add(AppCommands.Show());
            root.Subcommands.Add(app);
            root.Subcommands.Add(AppCommands.Status());
            root.Subcommands.Add(ProcessCommands.Create());
            root.Subcommands.Add(TopologyCommands.Topology());
            root.Subcommands.Add(TopologyCommands.Mask());
            root.Subcommands.Add(RuleCommands.Rule());
            root.Subcommands.Add(RuleCommands.Assoc());
            root.Subcommands.Add(PowerPlanCommands.PowerPlan());
            root.Subcommands.Add(PowerPlanCommands.Monitor());
            root.Subcommands.Add(TweakCommands.Tweak());
            root.Subcommands.Add(TweakCommands.GameBoost());
            root.Subcommands.Add(LiveCommands.Top());
            root.Subcommands.Add(DiagnosticsCommands.Perf());
            root.Subcommands.Add(LatencyCommand.Create());
            root.Subcommands.Add(DiagnosticsCommands.Log());
            root.Subcommands.Add(DiagnosticsCommands.Settings());
            root.Subcommands.Add(DiagnosticsCommands.Update());
            root.Subcommands.Add(DashboardCommand.Create());
            root.Subcommands.Add(ShellCommand.Create(root));
            root.Subcommands.Add(CompletionCommand.Create());

            var parsed = root.Parse(args);
            return parsed.Errors.Count > 0 ? ReportUsage(parsed) : parsed.Invoke();
        }

        private static int ReportUsage(ParseResult parsed)
        {
            parsed.Invoke();
            return CliExitCodes.Usage;
        }
    }
}
