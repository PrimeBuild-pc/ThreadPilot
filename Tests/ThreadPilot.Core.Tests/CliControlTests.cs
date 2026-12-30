/*
 * ThreadPilot - command line control: dispatcher, pipe server and wire format.
 */
namespace ThreadPilot.Core.Tests
{
    using System.IO.Pipes;
    using System.Security.AccessControl;
    using System.Security.Principal;
    using System.Text;
    using System.Text.Json;
    using System.Text.RegularExpressions;
    using Microsoft.Extensions.Logging.Abstractions;
    using Moq;
    using ThreadPilot.Cli.Protocol;
    using ThreadPilot.Services;
    using ThreadPilot.Services.Cli;

    public sealed class CliControlTests
    {
        private static readonly JsonElement NoArgs = default;

        [Fact]
        public async Task Dispatch_UnknownCommand_IsUsageError()
        {
            var (dispatcher, _) = CreateDispatcher();

            var response = await dispatcher.DispatchAsync(Request("nope.nothing"), clientElevated: true, CancellationToken.None);

            Assert.False(response.Ok);
            Assert.Equal(CliErrorCodes.UnknownCommand, response.Error!.Code);
            Assert.Equal(CliExitCodes.Usage, CliExitCodes.FromErrorCode(response.Error.Code));
        }

        [Fact]
        public async Task Dispatch_OtherProtocolVersion_IsRefusedBeforeTheCommandRuns()
        {
            var (dispatcher, _) = CreateDispatcher();
            var ran = false;
            dispatcher.Register("x.read", CliAccess.Read, (_, _) =>
            {
                ran = true;
                return Task.FromResult<object?>(null);
            });

            var response = await dispatcher.DispatchAsync(new CliRequest(CliProtocol.Version + 1, 1, "x.read"), true, CancellationToken.None);

            Assert.Equal(CliErrorCodes.VersionMismatch, response.Error!.Code);
            Assert.False(ran);
        }

        [Fact]
        public async Task Dispatch_WriteFromNonElevatedClient_IsDeniedAndNotRun()
        {
            var (dispatcher, audit) = CreateDispatcher();
            var ran = false;
            dispatcher.Register("x.write", CliAccess.Write, (_, _) =>
            {
                ran = true;
                return Task.FromResult<object?>(null);
            });

            var response = await dispatcher.DispatchAsync(Request("x.write"), clientElevated: false, CancellationToken.None);

            Assert.Equal(CliErrorCodes.AccessDenied, response.Error!.Code);
            Assert.Contains("sudo tp", response.Error.Message, StringComparison.Ordinal);
            Assert.False(ran);
            audit.Verify(a => a.LogUserActionAsync(It.IsAny<string>(), It.IsAny<string>(), It.IsAny<string?>()), Times.Never);
        }

        [Fact]
        public async Task Dispatch_WriteFromElevatedClient_RunsAndIsAuditedAsCli()
        {
            var (dispatcher, audit) = CreateDispatcher();
            dispatcher.Register("x.write", CliAccess.Write, (_, _) => Task.FromResult<object?>(new { done = true }));

            var response = await dispatcher.DispatchAsync(Request("x.write"), clientElevated: true, CancellationToken.None);

            Assert.True(response.Ok);
            Assert.True(response.Data.GetProperty("done").GetBoolean());
            audit.Verify(a => a.LogUserActionAsync("CLI", "x.write", null), Times.Once);
        }

        [Fact]
        public async Task Dispatch_DryRun_ReachesTheHandler_IsNotAudited_AndNeedsSupportAndElevation()
        {
            var (dispatcher, audit) = CreateDispatcher();
            bool? seen = null;
            dispatcher.RegisterWrite("x.set", (_, dryRun, _) =>
            {
                seen = dryRun;
                return Task.FromResult<object?>(null);
            });
            dispatcher.Register("x.write", CliAccess.Write, (_, _) => Task.FromResult<object?>(null));

            var dry = await dispatcher.DispatchAsync(Request("x.set", """{"dryRun":true}"""), clientElevated: true, CancellationToken.None);
            Assert.True(dry.Ok);
            Assert.True(seen);
            audit.Verify(a => a.LogUserActionAsync(It.IsAny<string>(), It.IsAny<string>(), It.IsAny<string?>()), Times.Never);

            var real = await dispatcher.DispatchAsync(Request("x.set", "{}"), clientElevated: true, CancellationToken.None);
            Assert.True(real.Ok);
            Assert.False(seen);
            audit.Verify(a => a.LogUserActionAsync("CLI", "x.set", "{}"), Times.Once);

            var unsupported = await dispatcher.DispatchAsync(Request("x.write", """{"dryRun":true}"""), clientElevated: true, CancellationToken.None);
            Assert.Equal(CliErrorCodes.InvalidArguments, unsupported.Error!.Code);

            var notElevated = await dispatcher.DispatchAsync(Request("x.set", """{"dryRun":true}"""), clientElevated: false, CancellationToken.None);
            Assert.Equal(CliErrorCodes.AccessDenied, notElevated.Error!.Code);
        }

        [Fact]
        public async Task Dispatch_ReadFromNonElevatedClient_IsAllowedAndNotAudited()
        {
            var (dispatcher, audit) = CreateDispatcher();
            dispatcher.Register("x.read", CliAccess.Read, (_, _) => Task.FromResult<object?>(42));

            var response = await dispatcher.DispatchAsync(Request("x.read"), clientElevated: false, CancellationToken.None);

            Assert.True(response.Ok);
            Assert.Equal(42, response.Data.GetInt32());
            audit.Verify(a => a.LogUserActionAsync(It.IsAny<string>(), It.IsAny<string>(), It.IsAny<string?>()), Times.Never);
        }

        [Fact]
        public async Task Dispatch_HandlerFailures_BecomeCodedErrors()
        {
            var (dispatcher, _) = CreateDispatcher();
            dispatcher.Register("x.bad-arg", CliAccess.Read, (_, _) => throw new ArgumentException("pid must be positive"));
            dispatcher.Register("x.missing", CliAccess.Read, (_, _) => throw new CliCommandException(CliErrorCodes.NotFound, "no such process"));
            dispatcher.Register("x.bug", CliAccess.Read, (_, _) => throw new InvalidOperationException("secret detail"));

            var badArg = await dispatcher.DispatchAsync(Request("x.bad-arg"), true, CancellationToken.None);
            var missing = await dispatcher.DispatchAsync(Request("x.missing"), true, CancellationToken.None);
            var bug = await dispatcher.DispatchAsync(Request("x.bug"), true, CancellationToken.None);

            Assert.Equal(CliErrorCodes.InvalidArguments, badArg.Error!.Code);
            Assert.Equal(CliExitCodes.NotFound, CliExitCodes.FromErrorCode(missing.Error!.Code));
            Assert.Equal(CliErrorCodes.Internal, bug.Error!.Code);
            Assert.DoesNotContain("secret detail", bug.Error.Message, StringComparison.Ordinal);
        }

        [Fact]
        public async Task LineReader_SplitsLinesAndRefusesOversizedOrCutOffMessages()
        {
            var reader = new CliLineReader(new MemoryStream(Encoding.UTF8.GetBytes("{\"a\":1}\n{\"b\":2}\n")), 16);
            Assert.Equal("{\"a\":1}", await reader.ReadLineAsync(CancellationToken.None));
            Assert.Equal("{\"b\":2}", await reader.ReadLineAsync(CancellationToken.None));
            Assert.Null(await reader.ReadLineAsync(CancellationToken.None));

            var big = new CliLineReader(new MemoryStream(new byte[100]), 16);
            await Assert.ThrowsAsync<InvalidDataException>(() => big.ReadLineAsync(CancellationToken.None));

            var cut = new CliLineReader(new MemoryStream(Encoding.UTF8.GetBytes("{\"a\":")), 16);
            await Assert.ThrowsAsync<InvalidDataException>(() => cut.ReadLineAsync(CancellationToken.None));
        }

        [Fact]
        public async Task PipeServer_AnswersARealClient_AndKeepsTheConnectionForMoreRequests()
        {
            var pipeName = TestPipeName();
            var (dispatcher, _) = CreateDispatcher();
            dispatcher.Register("x.echo", CliAccess.Read, (args, _) => Task.FromResult<object?>(args.GetProperty("text").GetString()));
            using var server = new ControlPipeServer(dispatcher, NullLogger<ControlPipeServer>.Instance, pipeName, _ => false);
            server.Start();

            using var client = await CliPipeClient.ConnectAsync(pipeName, 2000, requireElevatedServer: false, CancellationToken.None);
            var first = await client.SendAsync("x.echo", JsonSerializer.SerializeToElement(new { text = "hi" }), CancellationToken.None);
            var second = await client.SendAsync("x.echo", JsonSerializer.SerializeToElement(new { text = "again" }), CancellationToken.None);

            Assert.Equal("hi", first.Data.GetString());
            Assert.Equal("again", second.Data.GetString());
            Assert.True(second.Id > first.Id);
        }

        [Fact]
        public async Task PipeServer_StopClosesThePipeAndOpenConnections_StartOpensItAgain()
        {
            var pipeName = TestPipeName();
            var (dispatcher, _) = CreateDispatcher();
            dispatcher.Register("x.read", CliAccess.Read, (_, _) => Task.FromResult<object?>(1));
            using var server = new ControlPipeServer(dispatcher, NullLogger<ControlPipeServer>.Instance, pipeName, _ => false);
            server.Start();
            server.Start(); // already running: no second first-instance pipe
            using var open = await CliPipeClient.ConnectAsync(pipeName, 2000, false, CancellationToken.None);

            server.Stop();

            Assert.False(server.IsRunning);
            await Assert.ThrowsAnyAsync<Exception>(() => open.SendAsync("x.read", NoArgs, CancellationToken.None));
            await Assert.ThrowsAsync<TimeoutException>(() => CliPipeClient.ConnectAsync(pipeName, 300, false, CancellationToken.None));

            server.Start();
            using var again = await CliPipeClient.ConnectAsync(pipeName, 2000, false, CancellationToken.None);
            Assert.True((await again.SendAsync("x.read", NoArgs, CancellationToken.None)).Ok);
        }

        [Fact]
        public async Task PipeServer_PassesTheClientElevationToTheDispatcher()
        {
            var pipeName = TestPipeName();
            var (dispatcher, _) = CreateDispatcher();
            dispatcher.Register("x.write", CliAccess.Write, (_, _) => Task.FromResult<object?>(null));
            using var server = new ControlPipeServer(dispatcher, NullLogger<ControlPipeServer>.Instance, pipeName, _ => false);
            server.Start();

            using var client = await CliPipeClient.ConnectAsync(pipeName, 2000, false, CancellationToken.None);
            var response = await client.SendAsync("x.write", NoArgs, CancellationToken.None);

            Assert.Equal(CliErrorCodes.AccessDenied, response.Error!.Code);
        }

        [Theory]
        [InlineData("not json\n")]
        [InlineData("null\n")]
        public async Task PipeServer_MalformedRequest_GetsAnErrorAndTheServerKeepsServing(string payload)
        {
            var pipeName = TestPipeName();
            var (dispatcher, _) = CreateDispatcher();
            dispatcher.Register("x.read", CliAccess.Read, (_, _) => Task.FromResult<object?>(1));
            using var server = new ControlPipeServer(dispatcher, NullLogger<ControlPipeServer>.Instance, pipeName, _ => false) { Security = TestPipeSecurity };
            server.Start();

            Assert.Equal(CliErrorCodes.InvalidRequest, (await SendRawAsync(pipeName, Encoding.UTF8.GetBytes(payload))).Error!.Code);

            using var client = await CliPipeClient.ConnectAsync(pipeName, 2000, false, CancellationToken.None);
            Assert.True((await client.SendAsync("x.read", NoArgs, CancellationToken.None)).Ok);
        }

        [Fact]
        public async Task PipeServer_OversizedRequest_IsRefusedWithoutReadingItAll()
        {
            var pipeName = TestPipeName();
            var (dispatcher, _) = CreateDispatcher();
            using var server = new ControlPipeServer(dispatcher, NullLogger<ControlPipeServer>.Instance, pipeName, _ => false);
            server.Start();

            var huge = new byte[CliProtocol.MaxRequestBytes + 10];
            Array.Fill(huge, (byte)'a');

            var response = await SendRawAsync(pipeName, huge);

            Assert.Equal(CliErrorCodes.InvalidRequest, response.Error!.Code);
        }

        [Fact]
        public async Task PipeServer_WritesReadableJson_WithoutEscapingQuotesOrPlus()
        {
            var pipeName = TestPipeName();
            var (dispatcher, _) = CreateDispatcher();
            dispatcher.Register("x.read", CliAccess.Read, (_, _) => Task.FromResult<object?>("it's 2026-12-11T00:30+01:00"));
            using var server = new ControlPipeServer(dispatcher, NullLogger<ControlPipeServer>.Instance, pipeName, _ => false);
            server.Start();

            var line = await SendRawLineAsync(pipeName, Encoding.UTF8.GetBytes($"{{\"v\":{CliProtocol.Version},\"id\":1,\"cmd\":\"x.read\"}}\n"));

            Assert.Contains("it's 2026-12-11T00:30+01:00", line, StringComparison.Ordinal);
        }

        /// <summary>
        /// Only an elevated program may add a server instance. That includes the server's own next instance, so tests that
        /// connect twice use <see cref="TestPipeSecurity"/>: they must also pass in a normal terminal.
        /// </summary>
        [Fact]
        public void PipeSecurity_LetsTheUserConnect_ButOnlyAdministratorsAddAnInstance_AndNoNetwork()
        {
            var rules = ControlPipeServer.CreateSecurity().GetAccessRules(true, false, typeof(SecurityIdentifier)).Cast<PipeAccessRule>()
                .ToDictionary(rule => (SecurityIdentifier)rule.IdentityReference);

            var user = rules[WindowsIdentity.GetCurrent().User!];
            var administrators = rules[new SecurityIdentifier(WellKnownSidType.BuiltinAdministratorsSid, null)];
            var network = rules[new SecurityIdentifier(WellKnownSidType.NetworkSid, null)];
            Assert.Equal(3, rules.Count);
            Assert.Equal((AccessControlType.Allow, PipeAccessRights.ReadWrite | PipeAccessRights.Synchronize), (user.AccessControlType, user.PipeAccessRights));
            Assert.False(user.PipeAccessRights.HasFlag(PipeAccessRights.CreateNewInstance));
            Assert.Equal((AccessControlType.Allow, PipeAccessRights.FullControl), (administrators.AccessControlType, administrators.PipeAccessRights));
            Assert.Equal((AccessControlType.Deny, PipeAccessRights.FullControl), (network.AccessControlType, network.PipeAccessRights));
        }

        [Fact]
        public void PipeServer_RefusesToStartWhenAnotherProcessAlreadyOwnsTheName()
        {
            var pipeName = TestPipeName();
            using var squatter = new NamedPipeServerStream(pipeName, PipeDirection.InOut, 4);
            var (dispatcher, _) = CreateDispatcher();
            using var server = new ControlPipeServer(dispatcher, NullLogger<ControlPipeServer>.Instance, pipeName, _ => false);

            Assert.ThrowsAny<Exception>(server.Start);
        }

        [Fact]
        public void TpVersion_MatchesTheAppVersion()
        {
            var root = new DirectoryInfo(AppContext.BaseDirectory);
            while (root != null && !File.Exists(Path.Combine(root.FullName, "ThreadPilot.csproj")))
            {
                root = root.Parent;
            }

            Assert.NotNull(root);
            static string Version(string path) => Regex.Match(File.ReadAllText(path), "<Version>(.*?)</Version>").Groups[1].Value;
            Assert.Equal(
                Version(Path.Combine(root!.FullName, "ThreadPilot.csproj")),
                Version(Path.Combine(root.FullName, "Cli", "ThreadPilot.Cli.csproj")));
        }

        /// <summary>The access list of the app, plus the right to add an instance that the app has from being elevated.</summary>
        internal static PipeSecurity TestPipeSecurity()
        {
            var security = ControlPipeServer.CreateSecurity();
            security.AddAccessRule(new PipeAccessRule(WindowsIdentity.GetCurrent().User!, PipeAccessRights.CreateNewInstance, AccessControlType.Allow));
            return security;
        }

        private static CliRequest Request(string command) => new(CliProtocol.Version, 1, command);

        private static CliRequest Request(string command, string args) =>
            new(CliProtocol.Version, 1, command, JsonDocument.Parse(args).RootElement.Clone());

        private static string TestPipeName() => "ThreadPilot.Test." + Guid.NewGuid().ToString("N");

        private static (CliCommandDispatcher Dispatcher, Mock<IActivityAuditService> Audit) CreateDispatcher()
        {
            var audit = new Mock<IActivityAuditService>();
            audit.Setup(a => a.LogUserActionAsync(It.IsAny<string>(), It.IsAny<string>(), It.IsAny<string?>())).Returns(Task.CompletedTask);
            return (new CliCommandDispatcher(audit.Object, NullLogger<CliCommandDispatcher>.Instance), audit);
        }

        private static async Task<CliResponse> SendRawAsync(string pipeName, byte[] payload) =>
            JsonSerializer.Deserialize(await SendRawLineAsync(pipeName, payload), CliJsonContext.Default.CliResponse)!;

        private static async Task<string> SendRawLineAsync(string pipeName, byte[] payload)
        {
            using var pipe = new NamedPipeClientStream(".", pipeName, PipeDirection.InOut, PipeOptions.Asynchronous);
            await pipe.ConnectAsync(2000);
            try
            {
                await pipe.WriteAsync(payload);
            }
            catch (IOException)
            {
                // The server may close the pipe while an oversized request is still being written.
            }

            return (await new CliLineReader(pipe, CliProtocol.MaxResponseBytes).ReadLineAsync(CancellationToken.None))!;
        }

        [Fact]
        public void AuditDetails_KeepsShortArgs_TruncatesFileContents()
        {
            Assert.Null(CliCommandDispatcher.AuditDetails(default));
            Assert.Equal("""{"target":"game"}""", CliCommandDispatcher.AuditDetails(JsonDocument.Parse("""{"target":"game"}""").RootElement));

            var big = CliCommandDispatcher.AuditDetails(JsonSerializer.SerializeToElement(new { name = "plan.pow", content = new string('A', 100_000) }))!;
            Assert.True(big.Length < 600);
            Assert.StartsWith("""{"name":"plan.pow","content":"AAA""", big);
            Assert.EndsWith("characters)", big);
        }
    }
}
