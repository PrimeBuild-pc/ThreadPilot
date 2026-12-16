/*
 * ThreadPilot - command line control: live views (streams on the control pipe, process.top, log.tail, perf.live).
 */
namespace ThreadPilot.Core.Tests
{
    using System.Text.Json;
    using Microsoft.Extensions.Logging;
    using Microsoft.Extensions.Logging.Abstractions;
    using Moq;
    using ThreadPilot.Cli.Protocol;
    using ThreadPilot.Services;
    using ThreadPilot.Services.Cli;

    public sealed class CliLiveTests
    {
        private static readonly JsonElement NoArgs = default;

        [Fact]
        public async Task Stream_DeliversEvents_ToANonElevatedClient_AndStopsTheHandlerWhenItDisconnects()
        {
            var pipeName = "ThreadPilot.Test." + Guid.NewGuid().ToString("N");
            var dispatcher = NewDispatcher();
            var cancelled = new TaskCompletionSource();
            dispatcher.RegisterStream("x.live", async (_, emit, ct) =>
            {
                try
                {
                    for (var i = 0; ; i++)
                    {
                        await emit(new { n = i });
                        await Task.Delay(20, ct);
                    }
                }
                catch (OperationCanceledException)
                {
                    cancelled.SetResult();
                }
            });
            using var server = new ControlPipeServer(dispatcher, NullLogger<ControlPipeServer>.Instance, pipeName, _ => false);
            server.Start();

            var client = await CliPipeClient.ConnectAsync(pipeName, 2000, false, CancellationToken.None);
            var seen = new List<CliResponse>();
            await foreach (var response in client.StreamAsync("x.live", NoArgs, CancellationToken.None))
            {
                seen.Add(response);
                if (seen.Count == 3)
                {
                    break;
                }
            }

            client.Dispose();

            Assert.All(seen, r => Assert.True(r.Ok));
            Assert.Equal(new[] { 0, 1, 2 }, seen.Select(r => r.Data.GetProperty("n").GetInt32()));
            Assert.Single(seen.Select(r => r.Id).Distinct());
            Assert.True(await Task.WhenAny(cancelled.Task, Task.Delay(2000)) == cancelled.Task, "the handler must see its token cancelled within 2 s");
        }

        [Fact]
        public async Task Stream_AfterIt_ANewConnectionServesNormalRequests()
        {
            var pipeName = "ThreadPilot.Test." + Guid.NewGuid().ToString("N");
            var dispatcher = NewDispatcher();
            dispatcher.RegisterStream("x.live", async (_, emit, ct) =>
            {
                while (true)
                {
                    await emit(1);
                    await Task.Delay(20, ct);
                }
            });
            dispatcher.Register("x.read", CliAccess.Read, (_, _) => Task.FromResult<object?>("ok"));
            using var server = new ControlPipeServer(dispatcher, NullLogger<ControlPipeServer>.Instance, pipeName, _ => false);
            server.Start();

            using (var streaming = await CliPipeClient.ConnectAsync(pipeName, 2000, false, CancellationToken.None))
            {
                await foreach (var _ in streaming.StreamAsync("x.live", NoArgs, CancellationToken.None))
                {
                    break;
                }
            }

            using var client = await CliPipeClient.ConnectAsync(pipeName, 2000, false, CancellationToken.None);
            Assert.Equal("ok", (await client.SendAsync("x.read", NoArgs, CancellationToken.None)).Data.GetString());
        }

        [Fact]
        public async Task Stream_WithABadArgument_AnswersOneErrorAndEnds()
        {
            var pipeName = "ThreadPilot.Test." + Guid.NewGuid().ToString("N");
            var dispatcher = NewDispatcher();
            LiveCliCommands.Register(dispatcher, new Mock<IPerformanceMonitoringService>().Object, new Mock<IEnhancedLoggingService>().Object);
            using var server = new ControlPipeServer(dispatcher, NullLogger<ControlPipeServer>.Instance, pipeName, _ => false);
            server.Start();

            using var client = await CliPipeClient.ConnectAsync(pipeName, 2000, false, CancellationToken.None);
            var responses = new List<CliResponse>();
            await foreach (var response in client.StreamAsync("process.top", JsonSerializer.SerializeToElement(new { intervalMs = 100 }), CancellationToken.None))
            {
                responses.Add(response);
            }

            var only = Assert.Single(responses);
            Assert.Equal(CliErrorCodes.InvalidArguments, only.Error!.Code);
        }

        [Theory]
        [InlineData(0, 1000, 1000, 4, 25.0)]
        [InlineData(0, 1000, 1000, 1, 100.0)]
        [InlineData(0, 500, 1000, 4, 12.5)]
        [InlineData(0, 8000, 1000, 4, 100.0)] // never above 100 even if the clocks disagree
        public void CpuPercent_IsCpuTimeOverWallTimeSharedByTheCores(int beforeMs, int afterMs, int elapsedMs, int cores, double expected)
        {
            var cpu = ProcessCpuSampler.CpuPercent(TimeSpan.FromMilliseconds(beforeMs), TimeSpan.FromMilliseconds(afterMs), TimeSpan.FromMilliseconds(elapsedMs), cores);

            Assert.Equal(expected, cpu!.Value, 1);
        }

        [Fact]
        public void CpuPercent_IsUnknown_WhenNoTimePassedOrTheCounterWentBack()
        {
            Assert.Null(ProcessCpuSampler.CpuPercent(TimeSpan.Zero, TimeSpan.FromSeconds(1), TimeSpan.Zero, 4));
            Assert.Null(ProcessCpuSampler.CpuPercent(TimeSpan.FromSeconds(5), TimeSpan.FromSeconds(1), TimeSpan.FromSeconds(1), 4));
        }

        [Fact]
        public void Sampler_FirstReadingHasNoCpu_ThenDeltasAreUsed_AndAGoneProcessLeaves()
        {
            var sampler = new ProcessCpuSampler(2);
            var a = new ProcessReading(1, "a", TimeSpan.FromSeconds(10), 100);
            var b = new ProcessReading(2, "b", TimeSpan.FromSeconds(10), 100);

            var first = sampler.Sample(new[] { a, b }, TimeSpan.FromSeconds(1));
            Assert.All(first, r => Assert.Null(r.Cpu));

            // b exits, c is new, a used one core for the whole second (50% of two cores).
            var c = new ProcessReading(3, "c", TimeSpan.FromSeconds(3), 100);
            var second = sampler.Sample(new[] { a with { CpuTime = TimeSpan.FromSeconds(11) }, c }, TimeSpan.FromSeconds(2));

            Assert.Equal(2, second.Count);
            Assert.Equal(50.0, second.Single(r => r.Reading.Pid == 1).Cpu!.Value, 1);
            Assert.Null(second.Single(r => r.Reading.Pid == 3).Cpu);

            // c was not carried from nothing: the next tick measures it against its own last reading.
            var third = sampler.Sample(new[] { a with { CpuTime = TimeSpan.FromSeconds(11) }, c with { CpuTime = TimeSpan.FromSeconds(4) } }, TimeSpan.FromSeconds(3));
            Assert.Equal(50.0, third.Single(r => r.Reading.Pid == 3).Cpu!.Value, 1);
            Assert.Equal(0.0, third.Single(r => r.Reading.Pid == 1).Cpu!.Value, 1);
        }

        [Fact]
        public void BuildTop_SortsFiltersAndLimits_AndReadsDetailsOnlyForShownRows()
        {
            var rows = new List<(ProcessReading, double?)>
            {
                (new ProcessReading(1, "Alpha", TimeSpan.Zero, 300L * 1024 * 1024), 5.0),
                (new ProcessReading(2, "beta", TimeSpan.Zero, 100L * 1024 * 1024), 40.0),
                (new ProcessReading(3, "Gamma", TimeSpan.Zero, 200L * 1024 * 1024), null),
                (new ProcessReading(4, "alphabet", TimeSpan.Zero, 50L * 1024 * 1024), 7.0),
            };
            var detailReads = new List<int>();
            (string, string) Details(int pid)
            {
                detailReads.Add(pid);
                return ("Normal", "0xF");
            }

            string Names(string sort, int top, string? filter) =>
                string.Join(",", LiveCliCommands.BuildTop(rows, sort, top, filter, Details, DateTime.UtcNow).Top.Select(r => r.Name));

            Assert.Equal("beta,alphabet,Alpha,Gamma", Names("cpu", 10, null));
            Assert.Equal("Alpha,Gamma,beta,alphabet", Names("mem", 10, null));
            Assert.Equal("Alpha,alphabet,beta,Gamma", Names("name", 10, null));
            Assert.Equal("Alpha,beta,Gamma,alphabet", Names("pid", 10, null));
            Assert.Equal("alphabet,Alpha", Names("cpu", 10, "ALPHA"));

            detailReads.Clear();
            var limited = LiveCliCommands.BuildTop(rows, "cpu", 2, null, Details, DateTime.UtcNow);
            Assert.Equal(2, limited.Top.Count);
            Assert.Equal(new[] { 2, 4 }, detailReads);
            Assert.Equal(4, limited.Processes);
            Assert.Equal(52.0, limited.CpuTotal, 1);
            Assert.Throws<ArgumentException>(() => LiveCliCommands.BuildTop(rows, "bogus", 2, null, Details, DateTime.UtcNow));
        }

        [Fact]
        public void NewEntries_KeepsOnlyNewerEntriesAtOrAboveTheLevel_OldestFirst()
        {
            var t = new DateTime(2026, 12, 16, 10, 0, 0, DateTimeKind.Utc);
            var entries = new List<LogEntry>
            {
                new() { Timestamp = t.AddSeconds(3), Level = LogLevel.Error, Message = "late" },
                new() { Timestamp = t, Level = LogLevel.Error, Message = "already seen" },
                new() { Timestamp = t.AddSeconds(1), Level = LogLevel.Debug, Message = "too quiet" },
                new() { Timestamp = t.AddSeconds(2), Level = LogLevel.Warning, Message = "early" },
            };

            var fresh = LiveCliCommands.NewEntries(entries, t, LogLevel.Warning);

            Assert.Equal(new[] { "early", "late" }, fresh.Select(e => e.Message));
        }

        [Fact]
        public async Task LogTail_SendsEntriesLoggedAfterItStarted()
        {
            var logs = new Mock<IEnhancedLoggingService>();
            logs.Setup(l => l.GetLogEntriesAsync(It.IsAny<DateTime>(), It.IsAny<DateTime>()))
                .ReturnsAsync(() => new List<LogEntry> { new() { Timestamp = DateTime.UtcNow, Level = LogLevel.Error, Category = "c", Message = "boom" } });
            var dispatcher = NewDispatcher();
            LiveCliCommands.Register(dispatcher, new Mock<IPerformanceMonitoringService>().Object, logs.Object);
            using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(5));
            var events = new List<JsonElement>();

            var failure = await dispatcher.StreamAsync(
                new CliRequest(CliProtocol.Version, 7, "log.tail", JsonSerializer.SerializeToElement(new { intervalMs = 500, level = "warning" })),
                response =>
                {
                    events.Add(response.Data);
                    if (events.Count == 1)
                    {
                        cts.Cancel();
                    }

                    return Task.CompletedTask;
                },
                cts.Token);

            Assert.Null(failure);
            Assert.Equal("boom", events[0].GetProperty("message").GetString());
            Assert.Equal("Error", events[0].GetProperty("level").GetString());
        }

        [Fact]
        public async Task LogTail_RefusesAnUnknownLevel()
        {
            var dispatcher = NewDispatcher();
            LiveCliCommands.Register(dispatcher, new Mock<IPerformanceMonitoringService>().Object, new Mock<IEnhancedLoggingService>().Object);

            var failure = await dispatcher.StreamAsync(
                new CliRequest(CliProtocol.Version, 1, "log.tail", JsonSerializer.SerializeToElement(new { level = "loud" })),
                _ => Task.CompletedTask,
                CancellationToken.None);

            Assert.Equal(CliErrorCodes.InvalidArguments, failure!.Error!.Code);
        }

        [Fact]
        public async Task PerfLive_SendsTheSnapshotShapeEveryTick()
        {
            var performance = new Mock<IPerformanceMonitoringService>();
            performance.Setup(p => p.GetSystemMetricsAsync(It.IsAny<bool>())).ReturnsAsync(new SystemPerformanceMetrics { TotalCpuUsage = 12.34 });
            var dispatcher = NewDispatcher();
            LiveCliCommands.Register(dispatcher, performance.Object, new Mock<IEnhancedLoggingService>().Object);
            using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(5));
            var events = new List<JsonElement>();

            await dispatcher.StreamAsync(
                new CliRequest(CliProtocol.Version, 1, "perf.live", JsonSerializer.SerializeToElement(new { intervalMs = 500 })),
                response =>
                {
                    events.Add(response.Data);
                    if (events.Count == 2)
                    {
                        cts.Cancel();
                    }

                    return Task.CompletedTask;
                },
                cts.Token);

            Assert.Equal(2, events.Count);
            Assert.Equal(12.3, events[1].GetProperty("cpu").GetDouble(), 1);
            performance.Verify(p => p.GetSystemMetricsAsync(true), Times.Once);
        }

        [Fact]
        public async Task ProcessTop_EmitsRowsFromTheSamplerEveryTick()
        {
            var dispatcher = NewDispatcher();
            var reads = 0;
            LiveCliCommands.Register(
                dispatcher,
                new Mock<IPerformanceMonitoringService>().Object,
                new Mock<IEnhancedLoggingService>().Object,
                () =>
                {
                    reads++;
                    return new[] { new ProcessReading(1, "busy", TimeSpan.FromSeconds(reads), 1024 * 1024) };
                },
                _ => ("High", "0x3"));
            using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(5));
            var events = new List<JsonElement>();

            await dispatcher.StreamAsync(
                new CliRequest(CliProtocol.Version, 1, "process.top", JsonSerializer.SerializeToElement(new { intervalMs = 500 })),
                response =>
                {
                    events.Add(response.Data);
                    if (events.Count == 2)
                    {
                        cts.Cancel();
                    }

                    return Task.CompletedTask;
                },
                cts.Token);

            var row = events[1].GetProperty("top")[0];
            Assert.Equal("busy", row.GetProperty("name").GetString());
            Assert.Equal("High", row.GetProperty("priority").GetString());
            Assert.True(row.GetProperty("cpu").GetDouble() > 0);
        }

        private static CliCommandDispatcher NewDispatcher()
        {
            var audit = new Mock<IActivityAuditService>();
            return new CliCommandDispatcher(audit.Object, NullLogger<CliCommandDispatcher>.Instance);
        }
    }
}
