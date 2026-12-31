/*
 * ThreadPilot - CPU load rule tests.
 */
namespace ThreadPilot.Core.Tests
{
    using System.Diagnostics;
    using System.Text.Json;
    using Microsoft.Extensions.Logging.Abstractions;
    using Moq;
    using ThreadPilot.Models;
    using ThreadPilot.Services;

    public sealed class CpuLoadRuleServiceTests
    {
        private const int ProcessId = 4242;

        [Fact]
        public async Task SustainedLoad_SetsThePriorityOnce_AndRestoresItAfterTheSameWindowBelow()
        {
            var fx = new Fixture();

            await fx.RunAsync(90, 3);
            Assert.Empty(fx.Writes); // 20 s of the 30 s window.

            await fx.RunAsync(90, 1);
            Assert.Equal([(ProcessPriorityClass.High, ProcessPriorityWriteSource.CpuLoadRule)], fx.Writes);

            await fx.RunAsync(10, 2);
            Assert.Single(fx.Writes);
            await fx.RunAsync(10, 1);
            Assert.Equal((ProcessPriorityClass.Normal, ProcessPriorityWriteSource.CleanupOrRestore), fx.Writes[^1]);

            await fx.RunAsync(90, 10);
            Assert.Equal(2, fx.Writes.Count); // One change per process lifetime.
        }

        [Fact]
        public async Task ShortSpikes_MissingSamples_AndGaps_DoNotWrite()
        {
            var fx = new Fixture();
            for (var i = 0; i < 4; i++)
            {
                await fx.RunAsync(90, 2);
                await fx.RunAsync(10, 1);
            }

            fx.Readable = false;
            await fx.RunAsync(90, 1);
            fx.Readable = true;
            await fx.RunAsync(90, 3);

            fx.Now += TimeSpan.FromMinutes(5);
            await fx.RunAsync(90, 2);

            Assert.Empty(fx.Writes);
        }

        [Fact]
        public async Task ExitedProcessAndReusedPid_StartOverAndAreNotRestored()
        {
            var fx = new Fixture();
            await fx.RunAsync(90, 3);
            fx.StartTime = fx.StartTime.AddMinutes(1);
            await fx.RunAsync(90, 3);
            Assert.Empty(fx.Writes);

            await fx.RunAsync(90, 1);
            Assert.Single(fx.Writes);
            fx.Running = false;
            fx.Readable = false;
            await fx.RunAsync(0, 5);
            await fx.Service.RestoreAllAsync();
            Assert.Single(fx.Writes);
        }

        [Fact]
        public async Task Preview_RecordsWithoutWriting()
        {
            var fx = new Fixture(preview: true);
            await fx.RunAsync(90, 4);
            await fx.RunAsync(10, 3);

            Assert.Empty(fx.Writes);
            Assert.Equal(2, fx.Records.Count);
            Assert.Contains("would set", fx.Records[0]);
            Assert.Contains("would restore", fx.Records[1]);
        }

        [Fact]
        public async Task AChangeMadeAfterTheRule_IsNotUndone()
        {
            var fx = new Fixture();
            await fx.RunAsync(90, 4);
            fx.Priority = ProcessPriorityClass.BelowNormal;
            await fx.Service.RestoreAllAsync();

            Assert.Single(fx.Writes);
            Assert.Equal(ProcessPriorityClass.BelowNormal, fx.Priority);
        }

        [Fact]
        public async Task StoppingOrDisablingTheRule_Restores()
        {
            var stopped = new Fixture();
            await stopped.RunAsync(90, 4);
            await stopped.Service.RestoreAllAsync();
            Assert.Equal(ProcessPriorityClass.Normal, stopped.Priority);

            var disabled = new Fixture();
            await disabled.RunAsync(90, 4);
            disabled.Rules[0] = disabled.Rules[0] with { IsEnabled = false };
            await disabled.RunAsync(90, 1);
            Assert.Equal(ProcessPriorityClass.Normal, disabled.Priority);
        }

        [Fact]
        public async Task ARefusedWrite_IsNotRetried()
        {
            var fx = new Fixture { Refuse = true };
            await fx.RunAsync(90, 10);

            Assert.Equal(1, fx.Attempts);
            Assert.Single(fx.Records);
        }

        [Fact]
        public void RulesSavedBeforeTheCondition_StayUnconditional()
        {
            var rule = JsonSerializer.Deserialize<PersistentProcessRule>("""{"Id":"a","ProcessName":"game","Priority":128}""")!;

            Assert.Null(rule.CpuLoad);
            Assert.Null(CpuLoadRulePolicy.Refusal(rule));
        }

        [Fact]
        public void Policy_RefusesWhatTheConditionCannotDo()
        {
            var rule = new PersistentProcessRule { ProcessName = "game", Priority = ProcessPriorityClass.High, CpuLoad = new() { AbovePercent = 50 } };

            Assert.Null(CpuLoadRulePolicy.Refusal(rule));
            Assert.True(rule.CpuLoad!.PreviewOnly);
            Assert.NotNull(CpuLoadRulePolicy.Refusal(rule with { Priority = null }));
            Assert.NotNull(CpuLoadRulePolicy.Refusal(rule with { AppliesToAllGames = true }));
            Assert.NotNull(CpuLoadRulePolicy.Refusal(rule with { ApplyPriorityViaWindows = true }));
            Assert.NotNull(CpuLoadRulePolicy.Refusal(rule with { CpuLoad = rule.CpuLoad with { AbovePercent = 101 } }));
            Assert.NotNull(CpuLoadRulePolicy.Refusal(rule with { CpuLoad = rule.CpuLoad with { Seconds = 1 } }));
        }

        /// <summary>One process, one rule (above 50% for 30 s), ticked every 10 s with a chosen load.</summary>
        private sealed class Fixture : IPersistentProcessRuleStore
        {
            private TimeSpan cpuTime;

            public Fixture(bool preview = false)
            {
                this.Rules =
                [
                    new PersistentProcessRule
                    {
                        Id = "r",
                        Name = "game rule",
                        ProcessName = "game",
                        IsEnabled = true,
                        Priority = ProcessPriorityClass.High,
                        CpuLoad = new() { AbovePercent = 50, Seconds = 30, PreviewOnly = preview },
                    },
                ];

                var monitor = new Mock<IProcessMonitorService>();
                monitor.Setup(m => m.GetRunningProcessesAsync()).ReturnsAsync(() => this.Running
                    ? [new ProcessModel { ProcessId = ProcessId, Name = "game", Priority = this.Priority }]
                    : []);

                var processes = new Mock<IProcessService>();
                processes.Setup(p => p.RefreshProcessInfo(It.IsAny<ProcessModel>()))
                    .Callback((ProcessModel p) => p.Priority = this.Priority)
                    .Returns(Task.CompletedTask);
                processes.Setup(p => p.SetProcessPriority(It.IsAny<ProcessModel>(), It.IsAny<ProcessPriorityClass>(), It.IsAny<ProcessPriorityWriteSource>()))
                    .Returns((ProcessModel p, ProcessPriorityClass priority, ProcessPriorityWriteSource source) =>
                    {
                        this.Attempts++;
                        if (this.Refuse)
                        {
                            throw new UnauthorizedAccessException("protected");
                        }

                        this.Writes.Add((priority, source));
                        p.Priority = this.Priority = priority;
                        return Task.CompletedTask;
                    });

                var settings = new Mock<IApplicationSettingsService>();
                settings.SetupGet(s => s.Settings).Returns(new ApplicationSettingsModel { ApplyPersistentRulesOnProcessStart = true });

                var audit = new Mock<IActivityAuditService>();
                audit.Setup(a => a.LogInfoAsync(It.IsAny<string>(), It.IsAny<string>(), It.IsAny<string?>()))
                    .Callback((string _, string message, string? _) => this.Records.Add(message))
                    .Returns(Task.CompletedTask);

                this.Service = new CpuLoadRuleService(
                    monitor.Object,
                    this,
                    new PersistentProcessRuleMatcher(),
                    processes.Object,
                    settings.Object,
                    NullLogger<CpuLoadRuleService>.Instance,
                    _ => this.Readable ? (this.StartTime, this.cpuTime) : null,
                    audit.Object);
            }

            public CpuLoadRuleService Service { get; }

            public List<PersistentProcessRule> Rules { get; }

            public List<(ProcessPriorityClass, ProcessPriorityWriteSource)> Writes { get; } = [];

            public List<string> Records { get; } = [];

            public ProcessPriorityClass Priority { get; set; } = ProcessPriorityClass.Normal;

            public DateTime StartTime { get; set; } = new(2026, 1, 1, 0, 0, 0, DateTimeKind.Utc);

            public DateTime Now { get; set; } = new(2026, 1, 1, 1, 0, 0, DateTimeKind.Utc);

            public bool Readable { get; set; } = true;

            public bool Running { get; set; } = true;

            public bool Refuse { get; set; }

            public int Attempts { get; private set; }

            public async Task RunAsync(int load, int ticks)
            {
                for (var i = 0; i < ticks; i++)
                {
                    this.Now += TimeSpan.FromSeconds(10);
                    this.cpuTime += TimeSpan.FromSeconds(10.0 * Environment.ProcessorCount * load / 100);
                    await this.Service.TickAsync(this.Now);
                }
            }

            public Task<IReadOnlyList<PersistentProcessRule>> LoadAsync() => Task.FromResult<IReadOnlyList<PersistentProcessRule>>(this.Rules.ToList());

            public Task SaveAsync(IReadOnlyList<PersistentProcessRule> rules) => Task.CompletedTask;
        }
    }
}
