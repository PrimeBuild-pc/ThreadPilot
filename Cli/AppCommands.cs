namespace ThreadPilot.Cli
{
    using System.CommandLine;
    using System.Globalization;
    using System.Text.Json;
    using ThreadPilot.Cli.Protocol;

    /// <summary>tp app status | start | stop | show (status is also top level: tp status).</summary>
    internal static class AppCommands
    {
        public static Command Status()
        {
            var command = new Command("status", "Show whether ThreadPilot is running, its version and channel.");
            command.SetAction(async (parsed, ct) =>
            {
                // Never starts the app: a status query that launches ThreadPilot would be a surprise.
                var result = await AppConnection.CallAsync(parsed, "app.status", default, false, ct);
                if (!result.Ok)
                {
                    return result.ExitCode;
                }

                if (CliOutput.IsJson(parsed))
                {
                    Console.Out.WriteLine(result.Data.GetRawText());
                    return CliExitCodes.Ok;
                }

                var status = result.Data.Deserialize(CliJsonContext.Default.AppStatusDto)!;
                CliOutput.KeyValues(new[]
                {
                    ("Status", "running"),
                    ("Version", status.Version),
                    ("Channel", status.Channel),
                    ("PID", status.Pid.ToString(CultureInfo.InvariantCulture)),
                    ("Elevated", status.Elevated ? "yes" : "no"),
                    ("Started", status.StartedAt.ToLocalTime().ToString("g", CultureInfo.CurrentCulture)),
                    ("Protocol", status.ProtocolVersion.ToString(CultureInfo.InvariantCulture)),
                });
                return CliExitCodes.Ok;
            });
            return command;
        }

        public static Command Start()
        {
            var command = new Command("start", "Start ThreadPilot in the tray if it is not running.");
            command.SetAction(async (parsed, ct) =>
            {
                if (await AppConnection.IsRunningAsync(ct))
                {
                    return CliOutput.Message(parsed, "ThreadPilot is already running.");
                }

                var exit = await AppConnection.StartAsync(parsed, ct);
                return exit == CliExitCodes.Ok ? CliOutput.Message(parsed, "ThreadPilot started in the tray.") : exit;
            });
            return command;
        }

        public static Command Stop()
        {
            var command = new Command("stop", "Close ThreadPilot (restores what it changed, like Exit in the tray).");
            command.SetAction(async (parsed, ct) =>
            {
                if (!await AppConnection.IsRunningAsync(ct))
                {
                    return CliOutput.Message(parsed, "ThreadPilot is not running.");
                }

                if (!Elevation.IsElevated())
                {
                    return CliOutput.Fail(parsed, CliErrorCodes.AccessDenied, Elevation.WriteRefusedMessage(), CliExitCodes.AccessDenied);
                }

                var result = await AppConnection.CallAsync(parsed, "app.stop", default, false, ct);
                return result.Ok ? CliOutput.Message(parsed, "ThreadPilot is closing.") : result.ExitCode;
            });
            return command;
        }

        public static Command Show()
        {
            var command = new Command("show", "Open the ThreadPilot window (starts the app if needed).");
            command.SetAction(async (parsed, ct) =>
            {
                var result = await AppConnection.CallAsync(parsed, "app.show", default, true, ct);
                return result.Ok ? CliExitCodes.Ok : result.ExitCode;
            });
            return command;
        }
    }
}
