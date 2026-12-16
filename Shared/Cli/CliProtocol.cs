// Compiled into both ThreadPilot.exe and tp.exe (linked file): the wire contract of the control pipe.
namespace ThreadPilot.Cli.Protocol
{
    using System;
    using System.Security.Principal;
    using System.Text.Encodings.Web;
    using System.Text.Json;
    using System.Text.Json.Serialization;
    using System.Text.Json.Serialization.Metadata;

    public static class CliProtocol
    {
        /// <summary>Bump on any breaking change to commands or DTOs; app and tp must match.</summary>
        public const int Version = 1;

        /// <summary>
        /// Largest request the app accepts. Requests are small, except 'powerplan import' that carries the .pow file
        /// (at most 1 MB, so 1.4 MB as base64) and 'settings import' (at most 4 MB of JSON); anything bigger is a bug or an attack.
        /// </summary>
        public const int MaxRequestBytes = 8 * 1024 * 1024;

        /// <summary>Largest response tp accepts (process lists, logs).</summary>
        public const int MaxResponseBytes = 16 * 1024 * 1024;

        /// <summary>Integrity level of an elevated (High) token; writes need at least this.</summary>
        public const int HighIntegrity = 0x3000;

        /// <summary>Gets the pipe name. One pipe per user: the elevated app runs under the same SID as the user's terminal.</summary>
        public static string PipeName => "ThreadPilot.Control." + WindowsIdentity.GetCurrent().User!.Value;
    }

    public static class CliErrorCodes
    {
        public const string InvalidRequest = "InvalidRequest";
        public const string UnknownCommand = "UnknownCommand";
        public const string InvalidArguments = "InvalidArguments";
        public const string AccessDenied = "AccessDenied";
        public const string VersionMismatch = "VersionMismatch";
        public const string NotFound = "NotFound";
        public const string Internal = "Internal";
        public const string UpdatesManagedByStore = "UpdatesManagedByStore";
    }

    /// <summary>Process exit codes of tp; stable and documented, scripts depend on them.</summary>
    public static class CliExitCodes
    {
        public const int Ok = 0;
        public const int Error = 1;
        public const int Usage = 2;
        public const int Unreachable = 3;
        public const int AccessDenied = 4;
        public const int NotFound = 5;
        public const int VersionMismatch = 6;
        public const int StartFailed = 7;
        public const int UpdatesManagedByStore = 8;

        public static int FromErrorCode(string? code) => code switch
        {
            CliErrorCodes.UnknownCommand or CliErrorCodes.InvalidArguments => Usage,
            CliErrorCodes.AccessDenied => AccessDenied,
            CliErrorCodes.NotFound => NotFound,
            CliErrorCodes.VersionMismatch => VersionMismatch,
            CliErrorCodes.UpdatesManagedByStore => UpdatesManagedByStore,
            _ => Error,
        };
    }

    public sealed record CliRequest(int V, long Id, string Cmd, JsonElement Args = default);

    public sealed record CliError(string Code, string Message);

    public sealed record CliResponse(int V, long Id, bool Ok, JsonElement Data = default, CliError? Error = null)
    {
        public static CliResponse Success(long id, JsonElement data) => new(CliProtocol.Version, id, true, data);

        public static CliResponse Failure(long id, string code, string message) => new(CliProtocol.Version, id, false, Error: new CliError(code, message));
    }

    public sealed record AppStatusDto(string Version, int ProtocolVersion, int Pid, bool Elevated, DateTimeOffset StartedAt, string Channel);

    public static class CliJson
    {
        /// <summary>
        /// Envelope options for the wire and tp's --json: terminal and script output, never HTML, so ' and + stay
        /// readable. Types come from the source-generated context (AOT-safe in tp).
        /// </summary>
        public static readonly JsonSerializerOptions Readable = new()
        {
            Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping,
            PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
            DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingDefault,
            TypeInfoResolver = CliJsonContext.Default,
        };

        public static JsonTypeInfo<T> Info<T>() => (JsonTypeInfo<T>)Readable.GetTypeInfo(typeof(T));
    }

    [JsonSourceGenerationOptions(
        PropertyNamingPolicy = JsonKnownNamingPolicy.CamelCase,
        DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingDefault)]
    [JsonSerializable(typeof(CliRequest))]
    [JsonSerializable(typeof(CliResponse))]
    [JsonSerializable(typeof(AppStatusDto))]
    public sealed partial class CliJsonContext : JsonSerializerContext
    {
    }
}
