namespace ThreadPilot.Services.Cli
{
    using System;
    using System.IO;
    using System.IO.Pipes;
    using System.Security.AccessControl;
    using System.Security.Principal;
    using System.Text.Json;
    using System.Threading;
    using System.Threading.Tasks;
    using Microsoft.Extensions.Logging;
    using ThreadPilot.Cli.Protocol;

    /// <summary>
    /// The control pipe tp talks to. Only this user and Administrators can open it, never from the network;
    /// writes are reserved to elevated clients by the dispatcher.
    /// </summary>
    public sealed class ControlPipeServer : IDisposable
    {
        private const int MaxConnections = 4;
        private static readonly TimeSpan IdleTimeout = TimeSpan.FromSeconds(30);

        private readonly CliCommandDispatcher dispatcher;
        private readonly ILogger<ControlPipeServer> logger;
        private readonly string pipeName;
        private readonly Func<NamedPipeServerStream, bool> isClientElevated;
        private readonly object gate = new();
        private CancellationTokenSource? stopping;
        private Task? acceptLoop;

        /// <summary>Gets the access list of every pipe instance; tests that run without elevation replace it.</summary>
        internal Func<PipeSecurity> Security { get; init; } = CreateSecurity;

        public bool IsRunning
        {
            get
            {
                lock (this.gate)
                {
                    return this.stopping != null;
                }
            }
        }

        public ControlPipeServer(CliCommandDispatcher dispatcher, ILogger<ControlPipeServer> logger)
            : this(dispatcher, logger, CliProtocol.PipeName, pipe => CliPeer.ClientIntegrity(pipe) >= CliProtocol.HighIntegrity)
        {
        }

        internal ControlPipeServer(CliCommandDispatcher dispatcher, ILogger<ControlPipeServer> logger, string pipeName, Func<NamedPipeServerStream, bool> isClientElevated)
        {
            this.dispatcher = dispatcher;
            this.logger = logger;
            this.pipeName = pipeName;
            this.isClientElevated = isClientElevated;
        }

        /// <summary>Creates the first pipe instance synchronously so a squatted name fails here, then accepts in the background.</summary>
        /// <exception cref="IOException">Another process already owns the pipe name.</exception>
        public void Start()
        {
            lock (this.gate)
            {
                if (this.stopping != null)
                {
                    return;
                }

                var first = this.CreateInstance(PipeOptions.FirstPipeInstance);
                var stopping = new CancellationTokenSource();
                this.acceptLoop = Task.Run(() => this.AcceptLoopAsync(first, stopping.Token));
                this.stopping = stopping;
            }
        }

        /// <summary>Closes the pipe and every open connection (Settings switch turned off); Start opens it again.</summary>
        public void Stop()
        {
            CancellationTokenSource? stopping;
            Task? loop;
            lock (this.gate)
            {
                (stopping, loop) = (this.stopping, this.acceptLoop);
                (this.stopping, this.acceptLoop) = (null, null);
            }

            if (stopping == null)
            {
                return;
            }

            stopping.Cancel();
            try
            {
                loop?.Wait(TimeSpan.FromSeconds(2));
            }
            catch (AggregateException)
            {
                // Cancelled accept: nothing left to clean up.
            }

            stopping.Dispose();
        }

        public void Dispose() => this.Stop();

        internal static PipeSecurity CreateSecurity()
        {
            var security = new PipeSecurity();
            // ReadWrite lets this user's programs connect, but does not include CreateNewInstance (0x4): one that is not
            // elevated cannot add its own server instance. The server needs that right for every instance after the first and
            // has it from the Administrators rule, so it only works elevated, as ThreadPilot always is. A program that takes
            // the name first is still possible: Start then fails, and tp refuses any server that is not elevated (CliPipeClient).
            security.AddAccessRule(new PipeAccessRule(WindowsIdentity.GetCurrent().User!, PipeAccessRights.ReadWrite, AccessControlType.Allow));
            security.AddAccessRule(new PipeAccessRule(new SecurityIdentifier(WellKnownSidType.BuiltinAdministratorsSid, null), PipeAccessRights.FullControl, AccessControlType.Allow));
            security.AddAccessRule(new PipeAccessRule(new SecurityIdentifier(WellKnownSidType.NetworkSid, null), PipeAccessRights.FullControl, AccessControlType.Deny));
            return security;
        }

        // CurrentUserOnly cannot be combined with a custom ACL; the ACL above is stricter (no other user, no network).
        private NamedPipeServerStream CreateInstance(PipeOptions extra) =>
            NamedPipeServerStreamAcl.Create(
                this.pipeName,
                PipeDirection.InOut,
                MaxConnections,
                PipeTransmissionMode.Byte,
                PipeOptions.Asynchronous | extra,
                0,
                0,
                this.Security());

        private async Task AcceptLoopAsync(NamedPipeServerStream next, CancellationToken cancellationToken)
        {
            while (!cancellationToken.IsCancellationRequested)
            {
                try
                {
                    await next.WaitForConnectionAsync(cancellationToken).ConfigureAwait(false);
                }
                catch (OperationCanceledException)
                {
                    await next.DisposeAsync().ConfigureAwait(false);
                    return;
                }
                catch (IOException ex)
                {
                    this.logger.LogWarning(ex, "Control pipe accept failed");
                    await next.DisposeAsync().ConfigureAwait(false);
                    next = await this.CreateNextInstanceAsync(cancellationToken).ConfigureAwait(false);
                    continue;
                }

                var connected = next;
                _ = Task.Run(() => this.ServeAsync(connected, cancellationToken), CancellationToken.None);
                next = await this.CreateNextInstanceAsync(cancellationToken).ConfigureAwait(false);
            }

            await next.DisposeAsync().ConfigureAwait(false);
        }

        // All MaxConnections instances busy: wait for one to close instead of spinning.
        private async Task<NamedPipeServerStream> CreateNextInstanceAsync(CancellationToken cancellationToken)
        {
            while (true)
            {
                try
                {
                    return this.CreateInstance(PipeOptions.None);
                }
                catch (IOException)
                {
                    await Task.Delay(200, cancellationToken).ConfigureAwait(false);
                }
            }
        }

        private async Task ServeAsync(NamedPipeServerStream pipe, CancellationToken cancellationToken)
        {
            await using var _ = pipe.ConfigureAwait(false);
            try
            {
                var elevated = this.isClientElevated(pipe);
                var reader = new CliLineReader(pipe, CliProtocol.MaxRequestBytes);
                while (pipe.IsConnected)
                {
                    using var idle = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
                    idle.CancelAfter(IdleTimeout);

                    string? line;
                    try
                    {
                        line = await reader.ReadLineAsync(idle.Token).ConfigureAwait(false);
                    }
                    catch (InvalidDataException ex)
                    {
                        await WriteAsync(pipe, CliResponse.Failure(0, CliErrorCodes.InvalidRequest, ex.Message), cancellationToken).ConfigureAwait(false);
                        return;
                    }

                    if (line == null)
                    {
                        return;
                    }

                    CliRequest? request;
                    try
                    {
                        request = JsonSerializer.Deserialize(line, CliJsonContext.Default.CliRequest);
                    }
                    catch (JsonException)
                    {
                        request = null;
                    }

                    if (request == null)
                    {
                        await WriteAsync(pipe, CliResponse.Failure(0, CliErrorCodes.InvalidRequest, "Request is not valid JSON."), cancellationToken).ConfigureAwait(false);
                        return;
                    }

                    if (this.dispatcher.IsStream(request.Cmd))
                    {
                        await StreamAsync(pipe, reader, request, cancellationToken).ConfigureAwait(false);
                        return; // one stream per connection: it ends the connection
                    }

                    var response = await this.dispatcher.DispatchAsync(request, elevated, cancellationToken).ConfigureAwait(false);
                    await WriteAsync(pipe, response, cancellationToken).ConfigureAwait(false);
                }
            }
            catch (Exception ex) when (ex is OperationCanceledException or IOException or ObjectDisposedException)
            {
                // Client gone, idle timeout or app stopping: just close this connection.
            }
            catch (Exception ex)
            {
                this.logger.LogError(ex, "Control pipe connection failed");
            }
        }

        // The client never sends anything during a stream: a finished read (EOF, error or stray data) means it is gone or misbehaving.
        private async Task StreamAsync(NamedPipeServerStream pipe, CliLineReader reader, CliRequest request, CancellationToken cancellationToken)
        {
            using var streaming = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
            var watcher = Task.Run(
                async () =>
                {
                    try
                    {
                        await reader.ReadLineAsync(streaming.Token).ConfigureAwait(false);
                    }
                    catch (Exception ex) when (ex is IOException or InvalidDataException or ObjectDisposedException or OperationCanceledException)
                    {
                        // Same outcome as EOF.
                    }

                    streaming.Cancel();
                },
                CancellationToken.None);

            try
            {
                var failure = await this.dispatcher.StreamAsync(request, response => WriteAsync(pipe, response, streaming.Token), streaming.Token).ConfigureAwait(false);
                if (failure != null)
                {
                    await WriteAsync(pipe, failure, streaming.Token).ConfigureAwait(false);
                }
            }
            finally
            {
                streaming.Cancel();
                await watcher.ConfigureAwait(false);
            }
        }

        private static async Task WriteAsync(Stream pipe, CliResponse response, CancellationToken cancellationToken)
        {
            var bytes = JsonSerializer.SerializeToUtf8Bytes(response, CliJson.Info<CliResponse>());
            await pipe.WriteAsync(bytes, cancellationToken).ConfigureAwait(false);
            pipe.WriteByte((byte)'\n');
            await pipe.FlushAsync(cancellationToken).ConfigureAwait(false);
        }
    }
}
