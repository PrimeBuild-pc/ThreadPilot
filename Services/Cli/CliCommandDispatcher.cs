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
            this.commands[name] = new Registration(access, handler);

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
                var result = await registration.Handler(request.Args, cancellationToken).ConfigureAwait(false);
                if (registration.Access == CliAccess.Write)
                {
                    await this.audit.LogUserActionAsync("CLI", request.Cmd, request.Args.ValueKind == JsonValueKind.Undefined ? null : request.Args.GetRawText()).ConfigureAwait(false);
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

        private sealed record Registration(CliAccess Access, Func<JsonElement, CancellationToken, Task<object?>> Handler);
    }
}
