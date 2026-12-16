// Compiled into both ThreadPilot.exe and tp.exe (linked file): framing and peer checks of the control pipe.
namespace ThreadPilot.Cli.Protocol
{
    using System;
    using System.IO;
    using System.IO.Pipes;
    using System.Runtime.InteropServices;
    using System.Security.Principal;
    using System.Text;
    using System.Threading;
    using System.Threading.Tasks;

    /// <summary>Reads one UTF-8 JSON message per line, refusing lines over a byte limit.</summary>
    public sealed class CliLineReader
    {
        private readonly Stream stream;
        private readonly int maxBytes;
        private readonly byte[] buffer = new byte[8192];
        private int start;
        private int end;

        public CliLineReader(Stream stream, int maxBytes)
        {
            this.stream = stream;
            this.maxBytes = maxBytes;
        }

        /// <summary>Returns the next line, or null at a clean end of stream.</summary>
        /// <exception cref="InvalidDataException">The line is longer than the limit or cut off by the end of stream.</exception>
        public async Task<string?> ReadLineAsync(CancellationToken cancellationToken)
        {
            using var line = new MemoryStream();
            while (true)
            {
                if (this.start == this.end)
                {
                    this.start = 0;
                    this.end = await this.stream.ReadAsync(this.buffer, cancellationToken).ConfigureAwait(false);
                    if (this.end == 0)
                    {
                        return line.Length == 0 ? null : throw new InvalidDataException("Message cut off before its end.");
                    }
                }

                var newline = Array.IndexOf(this.buffer, (byte)'\n', this.start, this.end - this.start);
                var stop = newline < 0 ? this.end : newline;
                if (line.Length + (stop - this.start) > this.maxBytes)
                {
                    throw new InvalidDataException($"Message larger than {this.maxBytes} bytes.");
                }

                line.Write(this.buffer, this.start, stop - this.start);
                this.start = newline < 0 ? this.end : newline + 1;
                if (newline >= 0)
                {
                    return Encoding.UTF8.GetString(line.GetBuffer(), 0, (int)line.Length);
                }
            }
        }
    }

    public static class CliPeer
    {
        private const uint ProcessQueryLimitedInformation = 0x1000;
        private const uint TokenQuery = 0x8;
        private const int TokenIntegrityLevel = 25;

        public static int? ClientIntegrity(NamedPipeServerStream pipe) =>
            GetNamedPipeClientProcessId(pipe.SafePipeHandle, out var pid) ? ProcessIntegrity(pid) : null;

        public static int? ServerIntegrity(NamedPipeClientStream pipe) =>
            GetNamedPipeServerProcessId(pipe.SafePipeHandle, out var pid) ? ProcessIntegrity(pid) : null;

        /// <summary>Mandatory integrity level of a process (0x2000 medium, 0x3000 high), or null when it cannot be read.</summary>
        public static int? ProcessIntegrity(uint pid)
        {
            var process = OpenProcess(ProcessQueryLimitedInformation, false, pid);
            if (process == 0)
            {
                return null;
            }

            try
            {
                if (!OpenProcessToken(process, TokenQuery, out var token))
                {
                    return null;
                }

                try
                {
                    GetTokenInformation(token, TokenIntegrityLevel, 0, 0, out var length);
                    var info = Marshal.AllocHGlobal(length);
                    try
                    {
                        if (!GetTokenInformation(token, TokenIntegrityLevel, info, length, out _))
                        {
                            return null;
                        }

                        var sid = Marshal.ReadIntPtr(info);
                        var count = Marshal.ReadByte(GetSidSubAuthorityCount(sid));
                        return Marshal.ReadInt32(GetSidSubAuthority(sid, (uint)(count - 1)));
                    }
                    finally
                    {
                        Marshal.FreeHGlobal(info);
                    }
                }
                finally
                {
                    CloseHandle(token);
                }
            }
            finally
            {
                CloseHandle(process);
            }
        }

        [DllImport("kernel32.dll", SetLastError = true)]
        private static extern bool GetNamedPipeClientProcessId(SafeHandle pipe, out uint processId);

        [DllImport("kernel32.dll", SetLastError = true)]
        private static extern bool GetNamedPipeServerProcessId(SafeHandle pipe, out uint processId);

        [DllImport("kernel32.dll", SetLastError = true)]
        private static extern nint OpenProcess(uint access, bool inherit, uint processId);

        [DllImport("kernel32.dll")]
        private static extern bool CloseHandle(nint handle);

        [DllImport("advapi32.dll", SetLastError = true)]
        private static extern bool OpenProcessToken(nint process, uint access, out nint token);

        [DllImport("advapi32.dll", SetLastError = true)]
        private static extern bool GetTokenInformation(nint token, int infoClass, nint info, int length, out int returnLength);

        [DllImport("advapi32.dll")]
        private static extern nint GetSidSubAuthorityCount(nint sid);

        [DllImport("advapi32.dll")]
        private static extern nint GetSidSubAuthority(nint sid, uint index);
    }

    /// <summary>tp side of the pipe: one connection, request/response by line.</summary>
    public sealed class CliPipeClient : IDisposable
    {
        private readonly NamedPipeClientStream pipe;
        private readonly CliLineReader reader;
        private long nextId;

        private CliPipeClient(NamedPipeClientStream pipe)
        {
            this.pipe = pipe;
            this.reader = new CliLineReader(pipe, CliProtocol.MaxResponseBytes);
        }

        /// <summary>
        /// Connects to the app and checks the pipe belongs to this user (see IsOwnedByCurrentUser); the integrity check
        /// refuses a pipe squatted by a non-elevated program posing as ThreadPilot.
        /// </summary>
        /// <exception cref="TimeoutException">No app listening.</exception>
        /// <exception cref="UnauthorizedAccessException">The pipe is not served by an elevated ThreadPilot.</exception>
        public static async Task<CliPipeClient> ConnectAsync(string pipeName, int timeoutMs, bool requireElevatedServer, CancellationToken cancellationToken)
        {
            var pipe = new NamedPipeClientStream(".", pipeName, PipeDirection.InOut, PipeOptions.Asynchronous);
            try
            {
                await pipe.ConnectAsync(timeoutMs, cancellationToken).ConfigureAwait(false);
                if (!IsOwnedByCurrentUser(pipe))
                {
                    throw new UnauthorizedAccessException("The control pipe does not belong to this user.");
                }

                if (requireElevatedServer && !(CliPeer.ServerIntegrity(pipe) >= CliProtocol.HighIntegrity))
                {
                    throw new UnauthorizedAccessException("The control pipe is not served by an elevated ThreadPilot.");
                }

                return new CliPipeClient(pipe);
            }
            catch
            {
                await pipe.DisposeAsync().ConfigureAwait(false);
                throw;
            }
        }

        /// <summary>
        /// PipeOptions.CurrentUserOnly compares the pipe owner with the client's token owner: that is the user for a
        /// non-elevated client but Administrators for an elevated one, while the elevated app's pipe is always owned by
        /// Administrators. So it fit only elevated clients; this accepts the user's own SIDs and Administrators.
        /// </summary>
        private static bool IsOwnedByCurrentUser(NamedPipeClientStream pipe)
        {
            var owner = pipe.GetAccessControl().GetOwner(typeof(SecurityIdentifier));
            using var identity = WindowsIdentity.GetCurrent();
            return owner != null
                && (owner.Equals(identity.User) || owner.Equals(identity.Owner) || owner.Equals(new SecurityIdentifier(WellKnownSidType.BuiltinAdministratorsSid, null)));
        }

        public async Task<CliResponse> SendAsync(string command, System.Text.Json.JsonElement args, CancellationToken cancellationToken)
        {
            await this.WriteRequestAsync(command, args, cancellationToken).ConfigureAwait(false);
            return await this.ReadResponseAsync(cancellationToken).ConfigureAwait(false)
                ?? throw new IOException("ThreadPilot closed the connection.");
        }

        /// <summary>
        /// Sends a request for a live view and returns its events as they arrive, until the app ends the stream or the token is
        /// cancelled. An error response comes as a last item with Ok false. Disposing the client is the unsubscribe.
        /// </summary>
        public async IAsyncEnumerable<CliResponse> StreamAsync(string command, System.Text.Json.JsonElement args, [System.Runtime.CompilerServices.EnumeratorCancellation] CancellationToken cancellationToken)
        {
            await this.WriteRequestAsync(command, args, cancellationToken).ConfigureAwait(false);
            while (await this.ReadResponseAsync(cancellationToken).ConfigureAwait(false) is { } response)
            {
                yield return response;
                if (!response.Ok)
                {
                    yield break;
                }
            }
        }

        private async Task WriteRequestAsync(string command, System.Text.Json.JsonElement args, CancellationToken cancellationToken)
        {
            var request = new CliRequest(CliProtocol.Version, Interlocked.Increment(ref this.nextId), command, args);
            var bytes = System.Text.Json.JsonSerializer.SerializeToUtf8Bytes(request, CliJson.Info<CliRequest>());
            await this.pipe.WriteAsync(bytes, cancellationToken).ConfigureAwait(false);
            this.pipe.WriteByte((byte)'\n');
            await this.pipe.FlushAsync(cancellationToken).ConfigureAwait(false);
        }

        private async Task<CliResponse?> ReadResponseAsync(CancellationToken cancellationToken)
        {
            var line = await this.reader.ReadLineAsync(cancellationToken).ConfigureAwait(false);
            return line is null
                ? null
                : System.Text.Json.JsonSerializer.Deserialize(line, CliJsonContext.Default.CliResponse) ?? throw new InvalidDataException("Empty response.");
        }

        public void Dispose() => this.pipe.Dispose();
    }
}
