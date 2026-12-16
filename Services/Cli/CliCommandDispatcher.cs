namespace ThreadPilot.Services.Cli
{
    using System;
    using System.Collections.Concurrent;
    using System.Text.Encodings.Web;
    using System.Text.Json;
    using System.Text.Json.Serialization;
    using System.Threading;
    using System.Threading.Tasks;
    using Microsoft.Extensions.Logging;
    using ThreadPilot.Cli.Protocol;

    public enum CliAccess
    {
        /// <summary>Open to any process of the user, elevated or not.</summary>
        Read,

        /// <summary>Changes the system or the app: only an elevated client (3.3 of the CLI plan).</summary>
        Write,
    }

    /// <summary>A failure a command reports to tp with a stable code.</summary>
    public sealed class CliCommandException : Exception
    {
        public CliCommandException(string code, string message)
            : base(message)
        {
            this.Code = code;
        }

        public string Code { get; }
    }

    /// <summary>
    /// Trust boundary between the control pipe and the app's services: checks protocol version, access and arguments,
    /// runs the command and turns every failure into a coded error instead of an exception that reaches the pipe.
    /// </summary>
    public sealed class CliCommandDispatcher
    {
        private const int MaxAuditDetails = 512;

        // Output goes to a terminal or a script, not to HTML: no need to escape ' or +.
        internal static readonly JsonSerializerOptions JsonOptions = new(JsonSerializerDefaults.Web)
        {
            Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping,
            Converters = { new JsonStringEnumConverter() }, // enum names, not numbers: stable and readable for scripts
        };

        private readonly ConcurrentDictionary<string, Registration> commands = new(StringComparer.Ordinal);
        private readonly IActivityAuditService audit;
        private readonly ILogger<CliCommandDispatcher> logger;

        public CliCommandDispatcher(IActivityAuditService audit, ILogger<CliCommandDispatcher> logger)
        {
            this.audit = audit;
            this.logger = logger;
        }

        public void Register(string name, CliAccess access, Func<JsonElement, CancellationToken, Task<object?>> handler) =>
            this.commands[name] = new Registration(access, (args, _, ct) => handler(args, ct), SupportsDryRun: false);

        /// <summary>A write that can preview itself: with dryRun the handler validates and reports, and must change nothing.</summary>
        public void RegisterWrite(string name, Func<JsonElement, bool, CancellationToken, Task<object?>> handler) =>
            this.commands[name] = new Registration(CliAccess.Write, handler, SupportsDryRun: true);

        /// <summary>A live view: the handler calls emit once per event until the token is cancelled (client gone). Always a read.</summary>
        public void RegisterStream(string name, Func<JsonElement, Func<object?, Task>, CancellationToken, Task> handler) =>
            this.commands[name] = new Registration(CliAccess.Read, (_, _, _) => Task.FromResult<object?>(null), SupportsDryRun: false, handler);

        public bool IsStream(string? command) =>
            command != null && this.commands.TryGetValue(command, out var registration) && registration.Stream != null;

        /// <summary>
        /// Runs a stream registered with RegisterStream: each event goes to write as a success response with the request id.
        /// Returns a failure to send (bad version or arguments), or null when the stream ended normally or was cancelled.
        /// </summary>
        public async Task<CliResponse?> StreamAsync(CliRequest request, Func<CliResponse, Task> write, CancellationToken cancellationToken)
        {
            if (request.V != CliProtocol.Version)
            {
                return CliResponse.Failure(request.Id, CliErrorCodes.VersionMismatch, $"tp speaks protocol {request.V}, ThreadPilot speaks {CliProtocol.Version}. Use the tp installed with ThreadPilot.");
            }

            if (!this.commands.TryGetValue(request.Cmd, out var registration) || registration.Stream is not { } stream)
            {
                return CliResponse.Failure(request.Id, CliErrorCodes.UnknownCommand, $"Unknown command '{request.Cmd}'.");
            }

            try
            {
                await stream(request.Args, data => write(CliResponse.Success(request.Id, JsonSerializer.SerializeToElement(data, JsonOptions))), cancellationToken).ConfigureAwait(false);
                return null;
            }
            catch (OperationCanceledException)
            {
                return null;
            }
            catch (CliCommandException ex)
            {
                return CliResponse.Failure(request.Id, ex.Code, ex.Message);
            }
            catch (Exception ex) when (ex is ArgumentException or JsonException or FormatException)
            {
                return CliResponse.Failure(request.Id, CliErrorCodes.InvalidArguments, ex.Message);
            }
            catch (Exception ex) when (ex is not System.IO.IOException and not ObjectDisposedException)
            {
                this.logger.LogError(ex, "CLI stream {Command} failed", request.Cmd);
                return CliResponse.Failure(request.Id, CliErrorCodes.Internal, $"'{request.Cmd}' failed inside ThreadPilot; see the app log.");
            }
        }

        public async Task<CliResponse> DispatchAsync(CliRequest request, bool clientElevated, CancellationToken cancellationToken)
        {
            if (request.V != CliProtocol.Version)
            {
                return CliResponse.Failure(
                    request.Id,
                    CliErrorCodes.VersionMismatch,
                    $"tp speaks protocol {request.V}, ThreadPilot speaks {CliProtocol.Version}. Use the tp installed with ThreadPilot.");
            }

            if (string.IsNullOrEmpty(request.Cmd) || !this.commands.TryGetValue(request.Cmd, out var registration))
            {
                return CliResponse.Failure(request.Id, CliErrorCodes.UnknownCommand, $"Unknown command '{request.Cmd}'.");
            }

            if (registration.Access == CliAccess.Write && !clientElevated)
            {
                return CliResponse.Failure(
                    request.Id,
                    CliErrorCodes.AccessDenied,
                    "This command changes the system: run it from an administrator terminal, or with 'sudo tp ...'.");
            }

            try
            {
                // Dry runs still need an elevated client: a handler that ignored the flag must not become a UAC bypass.
                var dryRun = CliArgs.Bool(request.Args, "dryRun");
                if (dryRun && !registration.SupportsDryRun)
                {
                    throw new ArgumentException($"'{request.Cmd}' has no --dry-run.");
                }

                var result = await registration.Handler(request.Args, dryRun, cancellationToken).ConfigureAwait(false);
                if (registration.Access == CliAccess.Write && !dryRun)
                {
                    await this.audit.LogUserActionAsync("CLI", request.Cmd, AuditDetails(request.Args)).ConfigureAwait(false);
                }

                return CliResponse.Success(request.Id, JsonSerializer.SerializeToElement(result, JsonOptions));
            }
            catch (CliCommandException ex)
            {
                return CliResponse.Failure(request.Id, ex.Code, ex.Message);
            }
            catch (Exception ex) when (ex is ArgumentException or JsonException or FormatException)
            {
                return CliResponse.Failure(request.Id, CliErrorCodes.InvalidArguments, ex.Message);
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                this.logger.LogError(ex, "CLI command {Command} failed", request.Cmd);
                return CliResponse.Failure(request.Id, CliErrorCodes.Internal, $"'{request.Cmd}' failed inside ThreadPilot; see the app log.");
            }
        }

        // Imports carry whole files (up to MBs of base64): the audit keeps the start, enough to see what was asked.
        internal static string? AuditDetails(JsonElement args)
        {
            if (args.ValueKind == JsonValueKind.Undefined)
            {
                return null;
            }

            var text = args.GetRawText();
            return text.Length <= MaxAuditDetails ? text : string.Concat(text.AsSpan(0, MaxAuditDetails), $"... ({text.Length} characters)");
        }

        private sealed record Registration(CliAccess Access, Func<JsonElement, bool, CancellationToken, Task<object?>> Handler, bool SupportsDryRun, Func<JsonElement, Func<object?, Task>, CancellationToken, Task>? Stream = null);
    }
}
