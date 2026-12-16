namespace ThreadPilot.Cli
{
    using System.CommandLine;

    /// <summary>tp tweak list | get | set, tp gameboost status | inspect | on | off | lists show | add | remove.</summary>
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
            var setName = new Argument<string>("name") { Description = "Tweak name as in 'tp tweak list'." };
            var state = new Argument<string>("state") { Description = "on or off." };
            state.AcceptOnlyFromAmong("on", "off");
            var set = new Command("set", "Turn a tweak on or off (guided tweaks open their Windows Settings page).") { setName, state, CliOutput.DryRunOption };
            set.SetAction((parsed, ct) => CliOutput.RunWriteAsync(parsed, "tweak.set", ct, ("name", parsed.GetValue(setName)), ("state", parsed.GetValue(state))));
            group.Subcommands.Add(set);
            return group;
        }

        public static Command GameBoost()
        {
            var group = new Command("gameboost", "Game Boost: CPU Sets and priority for the running game.");
            group.Subcommands.Add(CliOutput.ReadCommand("status", "Show Game Boost settings, the active game and the CPU split.", "gameboost.status"));
            group.Subcommands.Add(CliOutput.ReadCommand("inspect", "Diagnostic report of the game setup (as 'Inspect game' in the app).", "gameboost.inspect"));
            group.Subcommands.Add(CliOutput.WriteCommand("on", "Turn Game Boost on.", "gameboost.on"));
            group.Subcommands.Add(CliOutput.WriteCommand("off", "Turn Game Boost off.", "gameboost.off"));
            group.Subcommands.Add(Lists());
            return group;
        }

        private static Command Lists()
        {
            var group = new Command("lists", "Game Boost lists: games, excluded, apo, background.");
            group.Subcommands.Add(CliOutput.ReadCommand("show", "Show the four lists.", "gameboost.lists.show"));
            group.Subcommands.Add(ListEdit("add", "Add an entry to a list.", "gameboost.lists.add"));
            group.Subcommands.Add(ListEdit("remove", "Remove an entry from a list.", "gameboost.lists.remove"));
            return group;
        }

        private static Command ListEdit(string name, string description, string wire)
        {
            var list = new Argument<string>("list") { Description = "games (always a game), excluded (never a game), apo (Intel APO games) or background (moved off the game's cores)." };
            list.AcceptOnlyFromAmong("games", "excluded", "apo", "background");
            var entry = new Argument<string>("entry") { Description = "Process name (game.exe), or a full executable path for exactly that file." };
            var command = new Command(name, description) { list, entry, CliOutput.DryRunOption };
            command.SetAction((parsed, ct) => CliOutput.RunWriteAsync(parsed, wire, ct, ("list", parsed.GetValue(list)), ("entry", parsed.GetValue(entry))));
            return command;
        }
    }
}
