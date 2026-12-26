namespace ThreadPilot.Cli
{
    using System.CommandLine;
    using System.ComponentModel;
    using System.Diagnostics;
    using System.Security.Principal;
    using System.Text.Json;
    using ThreadPilot.Cli.Protocol;

    /// <summary>Result of one request: Data when Ok, otherwise the exit code already reported to the user.</summary>
    internal readonly record struct CallResult(bool Ok, JsonElement Data, int ExitCode);

    /// <summary>Talks to the running app over the control pipe, starting it in the tray when asked.</summary>
    internal static class AppConnection
    {
        private const int ConnectTimeoutMs = 1500;
        private static readonly TimeSpan StartTimeout = TimeSpan.FromSeconds(60);
        private static readonly TimeSpan TaskStartTimeout = TimeSpan.FromSeconds(15);

        public static async Task<bool> IsRunningAsync(CancellationToken cancellationToken)
        {
            try
            {
                using var client = await CliPipeClient.ConnectAsync(CliProtocol.PipeName, 300, true, cancellationToken);
                return true;
            }
            catch (Exception ex) when (ex is TimeoutException or IOException or UnauthorizedAccessException)
            {
                return false;
            }
        }

        public static async Task<CallResult> CallAsync(ParseResult parsed, string command, JsonElement args, bool startIfNeeded, CancellationToken cancellationToken)
        {
            var (client, exitCode) = await OpenAsync(parsed, startIfNeeded, cancellationToken);
            if (client is null)
            {
                return new CallResult(false, default, exitCode);
            }

            using (client)
            {
                CliResponse response;
                try
                {
                    response = await client.SendAsync(command, args, cancellationToken);
                }
                catch (Exception ex) when (ex is IOException or InvalidDataException or JsonException)
                {
                    return Failed(parsed, "ConnectionLost", $"Lost the connection to ThreadPilot: {ex.Message}", CliExitCodes.Unreachable);
                }

                if (!response.Ok)
                {
                    var error = response.Error ?? new CliError(CliErrorCodes.Internal, "ThreadPilot returned an error without details.");
                    return new CallResult(false, default, CliOutput.Fail(parsed, error));
                }

                return new CallResult(true, response.Data, CliExitCodes.Ok);
            }
        }

        /// <summary>
        /// Opens a live view and hands every event to onEvent until the token is cancelled (Ctrl+C or q: a normal end, exit 0),
        /// the app reports an error, or the connection drops.
        /// </summary>
        public static async Task<int> StreamAsync(ParseResult parsed, string command, JsonElement args, Action<JsonElement> onEvent, CancellationToken cancellationToken)
        {
            var (client, exitCode) = await OpenAsync(parsed, true, cancellationToken);
            if (client is null)
            {
                return exitCode;
            }

            using (client)
            {
                try
                {
                    await foreach (var response in client.StreamAsync(command, args, cancellationToken))
                    {
                        if (!response.Ok)
                        {
                            return CliOutput.Fail(parsed, response.Error ?? new CliError(CliErrorCodes.Internal, "ThreadPilot returned an error without details."));
                        }

                        onEvent(response.Data);
                    }
                }
                catch (OperationCanceledException)
                {
                    return CliExitCodes.Ok;
                }
                catch (Exception ex) when (ex is IOException or InvalidDataException or JsonException)
                {
                    return Failed(parsed, "ConnectionLost", $"Lost the connection to ThreadPilot: {ex.Message}", CliExitCodes.Unreachable).ExitCode;
                }
            }

            return cancellationToken.IsCancellationRequested
                ? CliExitCodes.Ok
                : Failed(parsed, "ConnectionLost", "ThreadPilot closed the connection.", CliExitCodes.Unreachable).ExitCode;
        }

        private static async Task<(CliPipeClient? Client, int ExitCode)> OpenAsync(ParseResult parsed, bool startIfNeeded, CancellationToken cancellationToken)
        {
            try
            {
                return (await CliPipeClient.ConnectAsync(CliProtocol.PipeName, ConnectTimeoutMs, true, cancellationToken), CliExitCodes.Ok);
            }
            catch (TimeoutException) when (PipeExists())
            {
                return (null, Failed(parsed, "Busy", "ThreadPilot is busy: all its command line connections are in use (live views, dashboards). Close one and try again.", CliExitCodes.Unreachable).ExitCode);
            }
            catch (TimeoutException) when (IsAppRunning())
            {
                return (null, Failed(parsed, "ControlOff", "ThreadPilot is running but command line control is off: turn it on in ThreadPilot, Settings > Rules & automation > Command line control (tp).", CliExitCodes.Unreachable).ExitCode);
            }
            catch (TimeoutException) when (startIfNeeded)
            {
                var started = await StartAsync(parsed, cancellationToken);
                return started != CliExitCodes.Ok ? (null, started) : await OpenAsync(parsed, false, cancellationToken);
            }
            catch (TimeoutException)
            {
                return (null, Failed(parsed, "NotRunning", "ThreadPilot is not running. Start it with 'tp app start'.", CliExitCodes.Unreachable).ExitCode);
            }
            catch (UnauthorizedAccessException ex)
            {
                return (null, Failed(parsed, CliErrorCodes.AccessDenied, ex.Message, CliExitCodes.AccessDenied).ExitCode);
            }
        }

        // All pipe instances taken: a connect times out just as when no app listens, but the name is still listed.
        private static bool PipeExists()
        {
            try
            {
                var name = @"\\.\pipe\" + CliProtocol.PipeName;
                return Directory.GetFiles(@"\\.\pipe\").Any(p => string.Equals(p, name, StringComparison.OrdinalIgnoreCase));
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                return false;
            }
        }

        // The app runs but its pipe is not there: the Settings switch is off.
        private static bool IsAppRunning() => AppInstance.IsRunning();

        /// <summary>
        /// Starts the app in the tray: through the UAC-free launch task when autostart registered it, otherwise with a
        /// UAC prompt. Then waits until the control pipe answers.
        /// </summary>
        public static async Task<int> StartAsync(ParseResult parsed, CancellationToken cancellationToken)
        {
            // An elevated tp starts the app itself, with no UAC prompt, and never touches the marker: the marker lives
            // in a folder the user controls, which a junction could point at any file an administrator may delete.
            var elevated = Elevation.IsElevated();
            if (elevated || !await TryRunLaunchTaskAsync(cancellationToken))
            {
                if (!elevated)
                {
                    CliStartMarker.Remove(); // the UAC path passes --start-minimized; a leftover marker must not affect a later start
                }

                var exe = Path.Combine(AppContext.BaseDirectory, "ThreadPilot.exe");
                if (!File.Exists(exe))
                {
                    return CliOutput.Fail(parsed, "NotInstalled", $"ThreadPilot.exe not found next to tp ({AppContext.BaseDirectory}).", CliExitCodes.StartFailed);
                }

                try
                {
                    // Asks for UAC here, not in ThreadPilot.exe, so that a No comes back to tp as StartCancelled.
                    using var _ = Process.Start(new ProcessStartInfo(exe, "--start-minimized") { UseShellExecute = true, Verb = elevated ? string.Empty : "runas" });
                }
                catch (Win32Exception ex) when (ex.NativeErrorCode == 1223)
                {
                    return CliOutput.Fail(parsed, "StartCancelled", "Starting ThreadPilot was cancelled at the UAC prompt.", CliExitCodes.StartFailed);
                }
                catch (Win32Exception ex)
                {
                    return CliOutput.Fail(parsed, "StartFailed", $"Could not start ThreadPilot: {ex.Message}", CliExitCodes.StartFailed);
                }
            }

            try
            {
                var deadline = DateTime.UtcNow + StartTimeout;
                while (DateTime.UtcNow < deadline)
                {
                    if (await IsRunningAsync(cancellationToken))
                    {
                        return CliExitCodes.Ok;
                    }

                    await Task.Delay(500, cancellationToken);
                }
            }
            finally
            {
                if (!elevated)
                {
                    CliStartMarker.Remove();
                }
            }

            return CliOutput.Fail(parsed, "StartTimeout", "ThreadPilot did not answer within 60 seconds of starting. Is command line control on in Settings?", CliExitCodes.StartFailed);
        }

        private static async Task<bool> TryRunLaunchTaskAsync(CancellationToken cancellationToken)
        {
            using var identity = WindowsIdentity.GetCurrent();
            var userSid = identity.User!.Value;
            var taskName = LaunchTask.Name(LaunchTask.LaunchMode, userSid);
            try
            {
                // Only the task that runs ThreadPilot.exe next to tp through the SYSTEM broker; never one of an earlier version.
                var definition = await RunSchTasksAsync($"/Query /TN {taskName} /XML", cancellationToken);
                if (definition is null
                    || !LaunchTask.IsExpected(definition, Path.Combine(AppContext.BaseDirectory, "ThreadPilot.exe"), LaunchTask.LaunchMode, userSid))
                {
                    return false;
                }

                CliStartMarker.Write();
                return await RunSchTasksAsync($"/Run /TN {taskName}", cancellationToken) is not null && await WaitForInstanceAsync(cancellationToken);
            }
            catch (Win32Exception)
            {
                return false;
            }
        }

        /// <summary>What schtasks printed, or null when it failed.</summary>
        private static async Task<string?> RunSchTasksAsync(string arguments, CancellationToken cancellationToken)
        {
            using var schtasks = Process.Start(new ProcessStartInfo(Path.Combine(Environment.SystemDirectory, "schtasks.exe"), arguments)
            {
                UseShellExecute = false,
                CreateNoWindow = true,
                RedirectStandardOutput = true,
            })!;
            var output = await schtasks.StandardOutput.ReadToEndAsync(cancellationToken);
            await schtasks.WaitForExitAsync(cancellationToken);
            return schtasks.ExitCode == 0 ? output : null;
        }

        // Exit code 0 only means Task Scheduler accepted the request; without this a blocked task would cost the full StartTimeout.
        private static async Task<bool> WaitForInstanceAsync(CancellationToken cancellationToken)
        {
            var deadline = DateTime.UtcNow + TaskStartTimeout;
            while (!AppInstance.IsRunning())
            {
                if (DateTime.UtcNow >= deadline)
                {
                    return false;
                }

                await Task.Delay(200, cancellationToken);
            }

            return true;
        }

        private static CallResult Failed(ParseResult parsed, string code, string message, int exitCode) =>
            new(false, default, CliOutput.Fail(parsed, code, message, exitCode));
    }
}
