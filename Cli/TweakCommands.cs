namespace ThreadPilot.Cli
{
    using System.CommandLine;

    /// <summary>tp tweak list | get, tp gameboost status | inspect.</summary>
    internal static class TweakCommands
    {
        public static Command Tweak()
        {
            var group = new Command("tweak", "System tweaks (HAGS, core parking, C-states, MSI mode...).");
            group.Subcommands.Add(CliOutput.ReadCommand("list", "Read the current state of every tweak.", "tweak.list"));
            var name = new Argument<string>("name") { Description = "Tweak name as in 'tp tweak list' (e.g. hags, core-parking)." };
            var get = new Command("get", "Read the current state of one tweak.") { name };
            get.SetAction((parsed, ct) => CliOutput.RunAsync(parsed, "tweak.get", CliOutput.Args(("name", parsed.GetValue(name))), ct));
            group.Subcommands.Add(get);
            return group;
        }

        public static Command GameBoost()
        {
            var group = new Command("gameboost", "Game Boost: CPU Sets and priority for the running game.");
            group.Subcommands.Add(CliOutput.ReadCommand("status", "Show Game Boost settings, the active game and the CPU split.", "gameboost.status"));
            group.Subcommands.Add(CliOutput.ReadCommand("inspect", "Diagnostic report of the game setup (as 'Inspect game' in the app).", "gameboost.inspect"));
            return group;
        }
    }
}
