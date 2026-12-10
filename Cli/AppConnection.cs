namespace ThreadPilot.Cli
{
    using System.CommandLine;
    using System.ComponentModel;
    using System.Diagnostics;
    using System.Text.Json;
    using ThreadPilot.Cli.Protocol;

    /// <summary>Result of one request: Data when Ok, otherwise the exit code already reported to the user.</summary>
    internal readonly record struct CallResult(bool Ok, JsonElement Data, int ExitCode);

    /// <summary>Talks to the running app over the control pipe, starting it in the tray when asked.</summary>
    internal static class AppConnection
    {
        private const int ConnectTimeoutMs = 1500;
        private const string LaunchTaskName = "ThreadPilot_Launch";
        private static readonly TimeSpan StartTimeout = TimeSpan.FromSeconds(60);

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
            CliPipeClient client;
            try
            {
                client = await CliPipeClient.ConnectAsync(CliProtocol.PipeName, ConnectTimeoutMs, true, cancellationToken);
            }
            catch (TimeoutException) when (startIfNeeded)
            {
                var started = await StartAsync(parsed, cancellationToken);
                if (started != CliExitCodes.Ok)
                {
                    return new CallResult(false, default, started);
                }

                return await CallAsync(parsed, command, args, false, cancellationToken);
            }
            catch (TimeoutException)
            {
                return Failed(parsed, "NotRunning", "ThreadPilot is not running (or command line control is off). Start it with 'tp app start'.", CliExitCodes.Unreachable);
            }
            catch (UnauthorizedAccessException ex)
            {
                return Failed(parsed, CliErrorCodes.AccessDenied, ex.Message, CliExitCodes.AccessDenied);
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
        /// Starts the app in the tray: through the UAC-free launch task when autostart registered it, otherwise with a
        /// UAC prompt. Then waits until the control pipe answers.
        /// </summary>
        public static async Task<int> StartAsync(ParseResult parsed, CancellationToken cancellationToken)
        {
            if (!await TryRunLaunchTaskAsync(cancellationToken))
            {
                CliStartMarker.Remove(); // the UAC path passes --start-minimized; a leftover marker must not affect a later start
                var exe = Path.Combine(AppContext.BaseDirectory, "ThreadPilot.exe");
                if (!File.Exists(exe))
                {
                    return CliOutput.Fail(parsed, "NotInstalled", $"ThreadPilot.exe not found next to tp ({AppContext.BaseDirectory}).", CliExitCodes.StartFailed);
                }

                try
                {
                    using var _ = Process.Start(new ProcessStartInfo(exe, "--start-minimized") { UseShellExecute = true });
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
                CliStartMarker.Remove();
            }

            return CliOutput.Fail(parsed, "StartTimeout", "ThreadPilot did not answer within 60 seconds of starting. Is command line control on in Settings?", CliExitCodes.StartFailed);
        }

        private static async Task<bool> TryRunLaunchTaskAsync(CancellationToken cancellationToken)
        {
            CliStartMarker.Write();
            try
            {
                using var schtasks = Process.Start(new ProcessStartInfo(Path.Combine(Environment.SystemDirectory, "schtasks.exe"), $"/Run /TN {LaunchTaskName}")
                {
                    UseShellExecute = false,
                    CreateNoWindow = true,
                    RedirectStandardOutput = true,
                    RedirectStandardError = true,
                })!;
                await schtasks.WaitForExitAsync(cancellationToken);
                return schtasks.ExitCode == 0;
            }
            catch (Win32Exception)
            {
                return false;
            }
        }

        private static CallResult Failed(ParseResult parsed, string code, string message, int exitCode) =>
            new(false, default, CliOutput.Fail(parsed, code, message, exitCode));
    }
}
