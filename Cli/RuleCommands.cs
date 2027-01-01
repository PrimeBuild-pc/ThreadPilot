namespace ThreadPilot.Cli
{
    using System.CommandLine;
    using System.Threading.Tasks;

    /// <summary>tp rule list | show | add | edit | remove | apply-now, tp assoc list | add | edit | remove.</summary>
    internal static class RuleCommands
    {
        public static Command Rule()
        {
            var group = new Command("rule", "Persistent process rules (applied when a process starts).");
            group.Subcommands.Add(CliOutput.ReadCommand("list", "List the process rules.", "rule.list"));
            var rule = new Argument<string>("rule") { Description = "Rule name or ID." };
            var show = new Command("show", "Show a process rule in full.") { rule };
            show.SetAction((parsed, ct) => CliOutput.RunAsync(parsed, "rule.show", CliOutput.Args(("rule", parsed.GetValue(rule))), ct));
            group.Subcommands.Add(show);
            var only = new Option<string?>("--rule") { Description = "Only this rule (name or ID)." };
            var applyNow = new Command("apply-now", "Apply the enabled rules to the running processes they match, now.") { only, CliOutput.DryRunOption };
            applyNow.SetAction((parsed, ct) => CliOutput.RunWriteAsync(parsed, "rule.apply-now", ct, ("rule", parsed.GetValue(only))));
            group.Subcommands.Add(applyNow);
            group.Subcommands.Add(Add());
            group.Subcommands.Add(Edit());
            group.Subcommands.Add(Remove());
            return group;
        }

        public static Command Assoc()
        {
            var group = new Command("assoc", "Process → power plan associations.");
            group.Subcommands.Add(CliOutput.ReadCommand("list", "List the associations in match order.", "assoc.list"));
            group.Subcommands.Add(AssocAdd());
            group.Subcommands.Add(AssocEdit());
            group.Subcommands.Add(AssocRemove());
            return group;
        }

        private static readonly string[] Priorities = ["idle", "below-normal", "normal", "above-normal", "high"];

        private static readonly string[] IoPriorities = ["very-low", "low", "normal", "high"];

        private static readonly string[] MemoryPriorities = ["very-low", "low", "medium", "below-normal", "normal"];

        private static readonly string[] Efficiencies = ["on", "off", "system-managed"];

        private static readonly string[] PowerModes = ["best-efficiency", "balanced", "best-performance"];

        private static string[] WithNone(string[] values) => [.. values, "none"];

        private static Command Add()
        {
            var fromPid = new Option<int?>("--from-pid") { Description = "Take the process (name and path) from this running PID." };
            var process = new Option<string?>("--process") { Description = "Executable name (a rule can be saved for a process that is not running)." };
            var path = new Option<string?>("--path") { Description = "Only the instance started from this executable path." };
            var allGames = new Option<bool>("--all-games") { Description = "The one rule for every recognized game; a rule for one game wins, setting by setting." };
            var name = new Option<string?>("--name") { Description = "Rule name (default '<process> rule')." };
            var priority = ProcessCommands.Choice("--priority", "CPU priority.", Priorities);
            var affinity = new Option<string?>("--affinity") { Description = "CPUs: a list (0-3,8), a hex mask (0xF0), a mask or preset name." };
            var io = ProcessCommands.Choice("--io", "I/O priority.", IoPriorities);
            var memory = ProcessCommands.Choice("--memory", "Memory priority.", MemoryPriorities);
            var efficiency = ProcessCommands.Choice("--efficiency", "Efficiency mode (EcoQoS).", Efficiencies);
            var windowsPriority = WindowsPriority();
            var (cpuAbove, cpuSeconds, cpuPreview) = CpuLoad("Raise --priority only after this share of total CPU (1-100) is sustained.");
            var color = Color();
            var command = new Command("add", "Save a rule applied whenever the process starts (merges into the process's rule if it has one).")
            {
                fromPid, process, allGames, path, name, priority, affinity, io, memory, efficiency, windowsPriority, color, cpuAbove, cpuSeconds, cpuPreview, CliOutput.DryRunOption,
            };
            command.SetAction((parsed, ct) =>
            {
                var pid = parsed.GetValue(fromPid);
                var exe = parsed.GetValue(process);
                var everyGame = parsed.GetValue(allGames);
                if ((pid is null ? 0 : 1) + (exe is null ? 0 : 1) + (everyGame ? 1 : 0) != 1)
                {
                    return Task.FromResult(CliOutput.Fail(parsed, "InvalidArguments", "Give --from-pid, --process or --all-games (one of them).", ThreadPilot.Cli.Protocol.CliExitCodes.Usage));
                }

                return CliOutput.RunWriteAsync(
                    parsed,
                    "rule.add",
                    ct,
                    ("target", pid?.ToString(System.Globalization.CultureInfo.InvariantCulture) ?? exe),
                    ("allGames", everyGame ? true : null),
                    ("path", parsed.GetValue(path)),
                    ("name", parsed.GetValue(name)),
                    ("priority", parsed.GetValue(priority)),
                    ("affinity", parsed.GetValue(affinity)),
                    ("io", parsed.GetValue(io)),
                    ("memory", parsed.GetValue(memory)),
                    ("efficiency", parsed.GetValue(efficiency)),
                    ("windowsPriority", parsed.GetValue(windowsPriority)),
                    ("color", parsed.GetValue(color)),
                    ("cpuAbove", parsed.GetValue(cpuAbove)),
                    ("cpuSeconds", parsed.GetValue(cpuSeconds)),
                    ("cpuPreview", parsed.GetValue(cpuPreview)));
            });
            return command;
        }

        private static Option<string?> Color() => new("--color")
        {
            Description = "Color of its processes in the list: #RRGGBB, or 'none'.",
        };

        private static Option<bool?> WindowsPriority() => new("--windows-priority")
        {
            Description = "true: Windows also applies the CPU/I/O priority when ThreadPilot is closed, to every program with this executable name.",
        };

        private static (Option<int?> Above, Option<int?> Seconds, Option<bool?> Preview) CpuLoad(string aboveDescription) => (
            new Option<int?>("--cpu-above") { Description = aboveDescription },
            new Option<int?>("--cpu-seconds") { Description = "How long the load must hold, above and back below (10-3600, default 60)." },
            new Option<bool?>("--cpu-preview") { Description = "true (default): only record when the rule would act; false: change the priority." });

        private static Command Edit()
        {
            var rule = new Argument<string>("rule") { Description = "Rule name or ID." };
            var name = new Option<string?>("--name") { Description = "New name." };
            var enabled = new Option<bool?>("--enabled") { Description = "true or false." };
            var priority = ProcessCommands.Choice("--priority", "CPU priority ('none' removes it).", WithNone(Priorities));
            var affinity = new Option<string?>("--affinity") { Description = "CPUs: a list (0-3,8), a hex mask (0xF0), a mask or preset name." };
            var io = ProcessCommands.Choice("--io", "I/O priority ('none' removes it).", WithNone(IoPriorities));
            var memory = ProcessCommands.Choice("--memory", "Memory priority ('none' removes it).", WithNone(MemoryPriorities));
            var efficiency = ProcessCommands.Choice("--efficiency", "Efficiency mode ('none' removes it).", WithNone(Efficiencies));
            var windowsPriority = WindowsPriority();
            var (cpuAbove, cpuSeconds, cpuPreview) = CpuLoad("Share of total CPU (1-100) that triggers the rule's priority; 0 removes the condition.");
            var color = Color();
            var command = new Command("edit", "Change a saved rule.") { rule, name, enabled, priority, affinity, io, memory, efficiency, windowsPriority, color, cpuAbove, cpuSeconds, cpuPreview, CliOutput.DryRunOption };
            command.SetAction((parsed, ct) => CliOutput.RunWriteAsync(
                parsed,
                "rule.edit",
                ct,
                ("rule", parsed.GetValue(rule)),
                ("name", parsed.GetValue(name)),
                ("enabled", parsed.GetValue(enabled)),
                ("priority", parsed.GetValue(priority)),
                ("affinity", parsed.GetValue(affinity)),
                ("io", parsed.GetValue(io)),
                ("memory", parsed.GetValue(memory)),
                ("efficiency", parsed.GetValue(efficiency)),
                ("windowsPriority", parsed.GetValue(windowsPriority)),
                ("color", parsed.GetValue(color)),
                ("cpuAbove", parsed.GetValue(cpuAbove)),
                ("cpuSeconds", parsed.GetValue(cpuSeconds)),
                ("cpuPreview", parsed.GetValue(cpuPreview))));
            return command;
        }

        private static Command Remove()
        {
            var rule = new Argument<string>("rule") { Description = "Rule name or ID." };
            var command = new Command("remove", "Delete a saved rule.") { rule, CliOutput.YesOption, CliOutput.DryRunOption };
            command.SetAction((parsed, ct) => CliOutput.RunDestructiveAsync(parsed, "rule.remove", ct, $"Remove rule '{parsed.GetValue(rule)}'?", ("rule", parsed.GetValue(rule))));
            return command;
        }

        private static Command AssocAdd()
        {
            var exe = new Argument<string?>("exe") { Description = "Executable name (e.g. game.exe); omit with --from-pid.", Arity = ArgumentArity.ZeroOrOne };
            var fromPid = new Option<int?>("--from-pid") { Description = "Take name and path from this running PID." };
            var plan = new Option<string>("--plan") { Description = "Power plan name or GUID.", Required = true };
            var path = new Option<string?>("--path") { Description = "Full executable path." };
            var matchPath = new Option<bool>("--match-path") { Description = "Match the full path, not just the name." };
            var mask = new Option<string?>("--mask") { Description = "Core mask name or ID applied with the plan." };
            var priority = ProcessCommands.Choice("--priority", "CPU priority applied with the plan.", Priorities);
            var order = new Option<int?>("--order") { Description = "Match order, lowest first (default 0)." };
            var description = new Option<string?>("--description") { Description = "Free text." };
            var powerMode = ProcessCommands.Choice("--power-mode", "Windows power mode while it runs (Modern Standby PCs only).", PowerModes);
            var command = new Command("add", "Switch to a power plan while a process runs.") { exe, fromPid, plan, powerMode, path, matchPath, mask, priority, order, description, CliOutput.DryRunOption };
            command.SetAction((parsed, ct) => CliOutput.RunWriteAsync(
                parsed,
                "assoc.add",
                ct,
                ("exe", parsed.GetValue(exe)),
                ("fromPid", parsed.GetValue(fromPid)),
                ("plan", parsed.GetValue(plan)),
                ("powerMode", parsed.GetValue(powerMode)),
                ("path", parsed.GetValue(path)),
                ("matchPath", parsed.GetValue(matchPath)),
                ("mask", parsed.GetValue(mask)),
                ("priority", parsed.GetValue(priority)),
                ("order", parsed.GetValue(order)),
                ("description", parsed.GetValue(description))));
            return command;
        }

        private static Command AssocEdit()
        {
            var assoc = new Argument<string>("assoc") { Description = "Association ID or executable name (see 'tp assoc list')." };
            var exe = new Option<string?>("--exe") { Description = "New executable name." };
            var plan = new Option<string?>("--plan") { Description = "Power plan name or GUID." };
            var path = new Option<string?>("--path") { Description = "Full executable path." };
            var matchPath = new Option<bool?>("--match-path") { Description = "true or false." };
            var mask = new Option<string?>("--mask") { Description = "Core mask name or ID ('none' removes it)." };
            var priority = ProcessCommands.Choice("--priority", "CPU priority ('none' removes it).", WithNone(Priorities));
            var order = new Option<int?>("--order") { Description = "Match order, lowest first." };
            var description = new Option<string?>("--description") { Description = "Free text." };
            var enabled = new Option<bool?>("--enabled") { Description = "true or false." };
            var powerMode = ProcessCommands.Choice("--power-mode", "Windows power mode while it runs ('none' removes it).", WithNone(PowerModes));
            var command = new Command("edit", "Change an association.") { assoc, exe, plan, powerMode, path, matchPath, mask, priority, order, description, enabled, CliOutput.DryRunOption };
            command.SetAction((parsed, ct) => CliOutput.RunWriteAsync(
                parsed,
                "assoc.edit",
                ct,
                ("assoc", parsed.GetValue(assoc)),
                ("exe", parsed.GetValue(exe)),
                ("plan", parsed.GetValue(plan)),
                ("powerMode", parsed.GetValue(powerMode)),
                ("path", parsed.GetValue(path)),
                ("matchPath", parsed.GetValue(matchPath)),
                ("mask", parsed.GetValue(mask)),
                ("priority", parsed.GetValue(priority)),
                ("order", parsed.GetValue(order)),
                ("description", parsed.GetValue(description)),
                ("enabled", parsed.GetValue(enabled))));
            return command;
        }

        private static Command AssocRemove()
        {
            var assoc = new Argument<string>("assoc") { Description = "Association ID or executable name." };
            var command = new Command("remove", "Delete an association.") { assoc, CliOutput.YesOption, CliOutput.DryRunOption };
            command.SetAction((parsed, ct) => CliOutput.RunDestructiveAsync(parsed, "assoc.remove", ct, $"Remove the association '{parsed.GetValue(assoc)}'?", ("assoc", parsed.GetValue(assoc))));
            return command;
        }
    }
}
