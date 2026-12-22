namespace ThreadPilot.Cli
{
    using System.CommandLine;
    using System.Globalization;
    using System.Text.Json;
    using Spectre.Console;

    /// <summary>tp latency: per-CPU interrupt + DPC load, hot core, PCI interrupt settings and network RSS (read only).</summary>
    internal static class LatencyCommand
    {
        public static Command Create()
        {
            var seconds = new Option<int?>("--seconds") { Description = "How long to sample the CPU load, 1-10 (default 2)." };
            var command = new Command("latency", "Interrupts and latency: driver load per CPU, PCI device interrupt settings (MSI, affinity) and network RSS.") { seconds };
            command.SetAction((parsed, ct) => CliOutput.RunAsync(parsed, "latency.show", CliOutput.Args(("seconds", parsed.GetValue(seconds))), ct, Render));
            return command;
        }

        internal static void Render(JsonElement data)
        {
            var cpus = new Table().Border(TableBorder.Simple).AddColumns("CPU", "Busy %", "Interrupt+DPC %", "Interrupts/s");
            foreach (var cpu in data.GetProperty("cpus").EnumerateArray())
            {
                cpus.AddRow(
                    Number(cpu, "cpu"),
                    Number(cpu, "busyPercent"),
                    Number(cpu, "interruptDpcPercent"),
                    Number(cpu, "interruptsPerSecond"));
            }

            AnsiConsole.Write(cpus);
            AnsiConsole.MarkupLine(data.GetProperty("hotCore") is { ValueKind: JsonValueKind.Object } hot
                ? $"[yellow]CPU {Number(hot, "cpu")} carries most driver work: {Number(hot, "interruptDpcPercent")}% interrupt+DPC vs {Number(hot, "averageInterruptDpcPercent")}% average.[/]"
                : cpus.Rows.Count == 0
                    ? "[yellow]Could not measure the CPU load.[/]"
                    : "[green]No core stands out for interrupt + DPC load.[/]");
            AnsiConsole.WriteLine();

            var devices = new Table().Border(TableBorder.Simple).AddColumns("Device", "Class", "State", "Interrupts", "Limit", "Policy", "Affinity");
            foreach (var d in data.GetProperty("devices").EnumerateArray())
            {
                var state =
                    !d.GetProperty("working").GetBoolean() ? "[red]not working[/]" :
                    d.GetProperty("connected") is { ValueKind: JsonValueKind.False } ? "no link" :
                    d.GetProperty("hdAudio").GetBoolean() && !d.GetProperty("audioInUse").GetBoolean() ? "audio unused" :
                    "ok";
                var mode = !d.GetProperty("msiCapable").GetBoolean() ? "line" : d.GetProperty("msiEnabled").GetBoolean() ? "MSI" : "line (MSI off)";
                devices.AddRow(
                    Markup.Escape(d.GetProperty("name").GetString() ?? string.Empty),
                    Markup.Escape(d.GetProperty("class").GetString() ?? string.Empty),
                    state,
                    mode,
                    d.GetProperty("messageLimit") is { ValueKind: JsonValueKind.Number } limit ? limit.GetInt32().ToString(CultureInfo.InvariantCulture) : "-",
                    Number(d, "policy"),
                    d.GetProperty("affinity").GetString() ?? "default");
            }

            AnsiConsole.MarkupLine("[bold]PCI devices[/]");
            AnsiConsole.Write(devices);

            var network = new Table().Border(TableBorder.Simple).AddColumns("Adapter", "Link", "RSS", "Base CPU", "Max CPUs", "Base range");
            foreach (var n in data.GetProperty("network").EnumerateArray())
            {
                network.AddRow(
                    Markup.Escape(n.GetProperty("adapterName").GetString() ?? string.Empty),
                    n.GetProperty("connected").GetBoolean() ? "up" : "down",
                    n.GetProperty("enabled") switch { { ValueKind: JsonValueKind.True } => "on", { ValueKind: JsonValueKind.False } => "off", _ => "not exposed" },
                    Number(n, "baseProcessor"),
                    Number(n, "maxProcessors"),
                    n.GetProperty("baseProcessorMin").ValueKind == JsonValueKind.Number ? $"{Number(n, "baseProcessorMin")}-{Number(n, "baseProcessorMax")}" : "-");
            }

            AnsiConsole.MarkupLine("[bold]Network RSS[/]");
            AnsiConsole.Write(network);
        }

        private static string Number(JsonElement e, string name) =>
            e.GetProperty(name) is { ValueKind: JsonValueKind.Number } n ? n.GetDouble().ToString("0.##", CultureInfo.InvariantCulture) : "-";
    }
}
