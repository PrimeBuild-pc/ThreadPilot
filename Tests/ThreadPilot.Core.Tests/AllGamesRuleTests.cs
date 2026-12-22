/*
 * ThreadPilot - the one persistent rule that applies to every recognized game.
 */
namespace ThreadPilot.Core.Tests
{
    using System.Diagnostics;
    using System.Text.Json;
    using Microsoft.Extensions.Logging.Abstractions;
    using Moq;
    using ThreadPilot.Models;
    using ThreadPilot.Services;

    public sealed class AllGamesRuleTests
    {
        private const string LibraryPath = @"C:\Steam\steamapps\common\Foo\foo.exe";

        private static readonly PersistentProcessRule AllGames = new()
        {
            Id = "all",
            Name = "All games",
            IsEnabled = true,
            AppliesToAllGames = true,
            Priority = ProcessPriorityClass.High,
            ApplyPriorityOnStart = true,
            MemoryPriority = ProcessMemoryPriority.BelowNormal,
            ApplyMemoryPriorityOnStart = true,
        };

        [Theory]
        [InlineData("foo", LibraryPath, true)]
        [InlineData("mine", @"D:\Other\mine.exe", true)] // added by hand
        [InlineData("skipped", LibraryPath, false)] // never a game
        [InlineData("notepad", @"C:\Windows\notepad.exe", false)]
        [InlineData("foo", "", false)] // path not known yet
        public void Matches_WhatGameBoostRecognizes(string name, string path, bool expected)
        {
            var settings = new ApplicationSettingsModel();
            settings.GameBoostManualGames.Add("mine");
            settings.GameBoostExcludedGames.Add("skipped");

            var matched = Matcher(settings).IsMatch(AllGames, new ProcessModel { Name = name, ExecutablePath = path });

            Assert.Equal(expected, matched);
        }

        [Fact]
        public void SpecificRule_WinsSettingBySetting()
        {
            var own = new PersistentProcessRule
            {
                Id = "own",
                IsEnabled = true,
                ProcessName = "foo",
                Priority = ProcessPriorityClass.AboveNormal,
                ApplyPriorityOnStart = true,
            };
            var process = new ProcessModel { Name = "foo", ExecutablePath = LibraryPath };

            var matches = PersistentRuleResolution.MatchInApplyOrder([own, AllGames], process, Matcher(new ApplicationSettingsModel()));

            Assert.Equal(["all", "own"], matches.Select(rule => rule.Id));
            Assert.False(matches[0].ApplyPriorityOnStart);
            Assert.True(matches[0].ApplyMemoryPriorityOnStart);
            Assert.False(PersistentRuleResolution.HasConflicts(matches));
        }

        [Fact]
        public async Task StartedGame_WithAPathThatArrivesLate_GetsTheRule()
        {
            var process = new ProcessModel { ProcessId = Environment.ProcessId, Name = "foo" };
            var processes = new Mock<IProcessService>();
            processes.Setup(x => x.RefreshProcessInfo(process)).Returns(() =>
            {
                process.ExecutablePath = LibraryPath;
                return Task.CompletedTask;
            });

            var (service, _) = AutoApply(new ApplicationSettingsModel(), processes.Object);

            Assert.Single(await service.ApplyForProcessStartAsync(process));
        }

        [Fact]
        public async Task RunningProcesses_GetTheRule_WithoutWaitingForUnreadablePaths()
        {
            var processes = new Mock<IProcessService>(MockBehavior.Strict);
            var (service, _) = AutoApply(new ApplicationSettingsModel(), processes.Object);

            var results = await service.ApplyForDiscoveredProcessesAsync(
            [
                new ProcessModel { ProcessId = 1, Name = "protected" },
                new ProcessModel { ProcessId = 2, Name = "foo", ExecutablePath = LibraryPath },
            ]);

            Assert.Equal(2, Assert.Single(results).ProcessId);
        }

        [Fact]
        public async Task ApoGame_KeepsItsCores()
        {
            var settings = new ApplicationSettingsModel { GameBoostEnabled = true, GameBoostMode = GameBoostMode.IntelApo };
            settings.GameBoostApoGames.Add("foo");
            var (service, engine) = AutoApply(settings, new Mock<IProcessService>().Object);

            await service.ApplyForDiscoveredProcessesAsync([new ProcessModel { ProcessId = 3, Name = "foo" }]);

            engine.Verify(x => x.ApplyMatchingRulesAsync(
                It.IsAny<ProcessModel>(),
                It.IsAny<Predicate<PersistentProcessRule>?>(),
                It.Is<PersistentRuleApplyOptions>(options => options.HasFlag(PersistentRuleApplyOptions.PreserveAffinity)),
                It.IsAny<CancellationToken>()));
        }

        [Fact]
        public void RulesSavedBefore_LoadAsSingleGameRules()
        {
            var rule = JsonSerializer.Deserialize<PersistentProcessRule>("""{"Id":"old","ProcessName":"foo","IsEnabled":true}""")!;

            Assert.False(rule.AppliesToAllGames);
        }

        private static PersistentProcessRuleMatcher Matcher(ApplicationSettingsModel settings) =>
            new(Settings(settings));

        private static IApplicationSettingsService Settings(ApplicationSettingsModel settings)
        {
            var service = new Mock<IApplicationSettingsService>();
            service.SetupGet(x => x.Settings).Returns(settings);
            return service.Object;
        }

        private static (PersistentRuleAutoApplyService Service, Mock<IPersistentRulesEngine> Engine) AutoApply(
            ApplicationSettingsModel settings,
            IProcessService processService)
        {
            settings.ApplyPersistentRulesOnProcessStart = true;
            var store = new Mock<IPersistentProcessRuleStore>();
            store.Setup(x => x.LoadAsync()).ReturnsAsync([AllGames]);
            var engine = new Mock<IPersistentRulesEngine>();
            Task<IReadOnlyList<PersistentRuleApplyResult>> Applied(ProcessModel process) =>
                Task.FromResult<IReadOnlyList<PersistentRuleApplyResult>>(
                    [new PersistentRuleApplyResult { Success = true, RuleId = AllGames.Id, ProcessId = process.ProcessId }]);
            engine
                .Setup(x => x.ApplyMatchingRulesAsync(It.IsAny<ProcessModel>(), It.IsAny<Predicate<PersistentProcessRule>?>(), It.IsAny<CancellationToken>()))
                .Returns((ProcessModel process, Predicate<PersistentProcessRule>? _, CancellationToken _) => Applied(process));
            engine
                .Setup(x => x.ApplyMatchingRulesAsync(It.IsAny<ProcessModel>(), It.IsAny<Predicate<PersistentProcessRule>?>(), It.IsAny<PersistentRuleApplyOptions>(), It.IsAny<CancellationToken>()))
                .Returns((ProcessModel process, Predicate<PersistentProcessRule>? _, PersistentRuleApplyOptions _, CancellationToken _) => Applied(process));

            var service = new PersistentRuleAutoApplyService(
                store.Object,
                Matcher(settings),
                engine.Object,
                Settings(settings),
                NullLogger<PersistentRuleAutoApplyService>.Instance,
                processService: processService);
            return (service, engine);
        }
    }
}
