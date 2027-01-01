/*
 * ThreadPilot - command line actions (phase 3): dispatcher + mocked services, elevated client.
 */
namespace ThreadPilot.Core.Tests
{
    using System.Collections.ObjectModel;
    using System.Diagnostics;
    using System.Text.Json;
    using Microsoft.Extensions.Logging.Abstractions;
    using Moq;
    using ThreadPilot.Cli.Protocol;
    using ThreadPilot.Models;
    using ThreadPilot.Services;
    using ThreadPilot.Services.Cli;

    public sealed class CliActionCommandTests
    {
        // The undo snapshot reads the real process start time, so the "target" is this test process.
        private static readonly int Pid = Environment.ProcessId;

        [Fact]
        public async Task ProcessSet_DryRun_ReportsBeforeAndAfter_AndChangesNothing()
        {
            var fx = new ProcessFixture();
            var data = await OkAsync(fx.Dispatcher, "process.set", $$"""{"target":"{{Pid}}","priority":"high","memory":"low","dryRun":true}""");

            Assert.Equal(
                new[] { ("priority", "Normal", "High", CliChange.WouldChange), ("memory", "Normal", "Low", CliChange.WouldChange) },
                data.EnumerateArray().Select(c => (Str(c, "setting"), Str(c, "before"), Str(c, "after"), Str(c, "status"))));
            fx.Processes.Verify(p => p.SetProcessPriority(It.IsAny<ProcessModel>(), It.IsAny<ProcessPriorityClass>(), It.IsAny<ProcessPriorityWriteSource>()), Times.Never);
            fx.Priorities.Verify(p => p.SetMemoryPriorityAsync(It.IsAny<ProcessModel>(), It.IsAny<ProcessMemoryPriority>()), Times.Never);
        }

        // The dry run promised a change that the command then refused, from a priority "0" that does not exist.
        [Fact]
        public async Task ProcessSet_DryRun_OnAProtectedProcess_SaysItIsRefused()
        {
            var fx = new ProcessFixture();
            fx.Process.Priority = default;
            fx.Security.Setup(s => s.ValidateProcessOperation("testhost", It.IsAny<string>())).Returns(false);

            var data = await OkAsync(fx.Dispatcher, "process.set", $$"""{"target":"{{Pid}}","priority":"high","affinity":"0-1","memory":"low","dryRun":true}""");

            Assert.Equal(
                new[] { ("priority", CliChange.Failed), ("memory", CliChange.WouldChange), ("affinity", CliChange.Failed) },
                data.EnumerateArray().Select(c => (Str(c, "setting"), Str(c, "status"))));
            Assert.Equal(System.Text.Json.JsonValueKind.Null, data[0].GetProperty("before").ValueKind);
            Assert.Contains("testhost is protected", Str(data[0], "message"), StringComparison.Ordinal);
        }

        [Fact]
        public async Task ProcessSet_AppliesEachSetting_ReportsFailuresPerSetting_AndUndoRestores()
        {
            var fx = new ProcessFixture();
            fx.Priorities.Setup(p => p.SetIoPriorityAsync(It.IsAny<ProcessModel>(), ProcessIoPriority.High))
                .ReturnsAsync(ProcessOperationResult.Failed("Denied", "I/O priority is blocked.", "test"));

            var data = await OkAsync(fx.Dispatcher, "process.set", $$"""{"target":"{{Pid}}","priority":"above-normal","memory":"low","io":"high"}""");

            var statuses = data.EnumerateArray().ToDictionary(c => Str(c, "setting")!, c => Str(c, "status"));
            Assert.Equal(CliChange.Applied, statuses["priority"]);
            Assert.Equal(CliChange.Applied, statuses["memory"]);
            Assert.Equal(CliChange.Failed, statuses["io"]);
            fx.Processes.Verify(p => p.SetProcessPriority(It.IsAny<ProcessModel>(), ProcessPriorityClass.AboveNormal, ProcessPriorityWriteSource.ManualUiAction), Times.Once);

            var original = Process.GetCurrentProcess().PriorityClass;
            var undone = await OkAsync(fx.Dispatcher, "process.undo", $$"""{"target":"{{Pid}}"}""");

            Assert.All(undone.EnumerateArray(), c => Assert.Equal(CliChange.Applied, Str(c, "status")));
            fx.Processes.Verify(p => p.SetProcessPriority(It.Is<ProcessModel>(m => m.ProcessId == Pid), original, ProcessPriorityWriteSource.ManualUiAction), Times.Once);
            fx.Priorities.Verify(p => p.SetMemoryPriorityAsync(It.IsAny<ProcessModel>(), ProcessMemoryPriority.Normal), Times.Once);

            var again = await DispatchAsync(fx.Dispatcher, "process.undo", $$"""{"target":"{{Pid}}"}""");
            Assert.Equal(CliErrorCodes.NotFound, again.Error!.Code);
        }

        [Fact]
        public async Task ProcessSet_RefusesRealtimeEmptyRequestsAndUnknownMasks()
        {
            var fx = new ProcessFixture();

            Assert.Equal(CliErrorCodes.InvalidArguments, (await DispatchAsync(fx.Dispatcher, "process.set", $$"""{"target":"{{Pid}}","priority":"realtime"}""")).Error!.Code);
            Assert.Equal(CliErrorCodes.InvalidArguments, (await DispatchAsync(fx.Dispatcher, "process.set", $$"""{"target":"{{Pid}}"}""")).Error!.Code);
            Assert.Equal(CliErrorCodes.InvalidArguments, (await DispatchAsync(fx.Dispatcher, "process.set", $$"""{"target":"{{Pid}}","priority":"3"}""")).Error!.Code);
            Assert.Equal(CliErrorCodes.NotFound, (await DispatchAsync(fx.Dispatcher, "process.set", $$"""{"target":"{{Pid}}","affinity":"no such mask"}""")).Error!.Code);
        }

        [Fact]
        public async Task ProcessSet_AffinityUsesTheDefaultMode_AndSaveRuleSavesWhatWasSet()
        {
            var fx = new ProcessFixture();
            fx.Settings.DefaultCpuAssignmentMode = CpuAssignmentMode.CpuSets;
            fx.Affinity.Setup(a => a.ApplyCoreSelectionAsync(It.IsAny<ProcessModel>(), It.IsAny<IReadOnlyList<bool>>(), It.IsAny<string>(), It.IsAny<CpuAssignmentMode>(), It.IsAny<CancellationToken>()))
                .ReturnsAsync(new AffinityApplyResult { Success = true, EffectiveMode = CpuAssignmentMode.CpuSets });
            fx.Rules.Setup(r => r.SaveRuleAsync(It.IsAny<ProcessModel>(), It.IsAny<ProcessRuleCreationPayload>(), It.IsAny<IReadOnlyList<bool>?>(), It.IsAny<CancellationToken>()))
                .ReturnsAsync(new ProcessRuleCreationResult { Success = true, UserMessage = "Saved rule for test." });

            var data = await OkAsync(fx.Dispatcher, "process.set", $$"""{"target":"{{Pid}}","affinity":"0-1","priority":"high","saveRule":true}""");

            Assert.Contains(data.EnumerateArray(), c => Str(c, "setting") == "rule" && Str(c, "status") == CliChange.Applied);
            fx.Affinity.Verify(a => a.ApplyCoreSelectionAsync(It.IsAny<ProcessModel>(), It.Is<IReadOnlyList<bool>>(b => b[0] && b[1] && !b[2]), It.IsAny<string>(), CpuAssignmentMode.CpuSets, It.IsAny<CancellationToken>()));
            fx.Rules.Verify(r => r.SaveRuleAsync(
                It.IsAny<ProcessModel>(),
                It.Is<ProcessRuleCreationPayload>(p => p.Priority == ProcessPriorityClass.High && p.MemoryPriority == null && p.CpuAssignmentMode == CpuAssignmentMode.CpuSets),
                It.Is<IReadOnlyList<bool>?>(b => b != null && b[0] && b[1]),
                It.IsAny<CancellationToken>()));
        }

        [Fact]
        public void ResolveAffinity_ListsHexMasksPresetsAndClear()
        {
            var masks = new Mock<ICoreMaskService>();
            masks.Setup(m => m.AvailableMasks).Returns(new ObservableCollection<CoreMask> { new() { Name = "Gaming", BoolMask = new(new[] { false, true, true, false }) } });
            var topology = new Mock<ICpuTopologyService>();
            topology.Setup(t => t.CurrentTopology).Returns(new CpuTopologyModel { LogicalCores = Enumerable.Range(0, 4).Select(i => new CpuCoreModel { LogicalCoreId = i }).ToList() });
            topology.Setup(t => t.GetAffinityPresets()).Returns(new[] { new CpuAffinityPreset { Name = "P-cores", AffinityMask = 0b0011 } });

            bool[]? Resolve(string text) => ProcessActionCliCommands.ResolveAffinity(text, masks.Object, topology.Object).Selection;

            Assert.Equal(new[] { true, false, true, true }, Resolve("0,2-3"));
            Assert.Equal(new[] { false, false, false, true }, Resolve("0x8"));
            Assert.Equal(new[] { false, true, true, false }, Resolve("gaming"));
            Assert.Equal(new[] { true, true, false, false }, Resolve("P-CORES"));
            Assert.Null(Resolve("clear"));
            Assert.Throws<ArgumentException>(() => Resolve("0-4"));
            Assert.Throws<ArgumentException>(() => Resolve("0x10"));
            Assert.Throws<ArgumentException>(() => Resolve("3-1"));
        }

        [Fact]
        public async Task PowerPlanSetAndDefault_FindByNameOrGuid_DryRunChangesNothing()
        {
            var plans = new Mock<IPowerPlanService>();
            var balanced = new PowerPlanModel { Guid = "381b4222-f694-41f0-9685-ff5bb260df2e", Name = "Balanced" };
            var ultimate = new PowerPlanModel { Guid = "e9a42b02-d5df-448d-aa00-03f14749eb61", Name = "Ultimate Performance" };
            plans.Setup(p => p.GetPowerPlansAsync()).ReturnsAsync(new ObservableCollection<PowerPlanModel> { balanced, ultimate });
            plans.Setup(p => p.GetActivePowerPlan()).ReturnsAsync(balanced);
            plans.Setup(p => p.SetActivePowerPlan(ultimate)).ReturnsAsync(true);
            var associations = new Mock<IProcessPowerPlanAssociationService>();
            associations.Setup(a => a.Configuration).Returns(new ProcessMonitorConfiguration());
            associations.Setup(a => a.SetDefaultPowerPlanAsync(balanced.Guid, "Balanced")).ReturnsAsync(true);
            var monitor = new Mock<IProcessMonitorManagerService>();
            var dispatcher = NewDispatcher();
            PowerPlanCliCommands.Register(dispatcher, plans.Object, associations.Object, monitor.Object, new Mock<ICpuTopologyProvider>().Object);

            var dry = (await OkAsync(dispatcher, "powerplan.set", """{"plan":"ultimate performance","dryRun":true}"""))[0];
            Assert.Equal((CliChange.WouldChange, "Balanced", "Ultimate Performance"), (Str(dry, "status"), Str(dry, "before"), Str(dry, "after")));
            plans.Verify(p => p.SetActivePowerPlan(It.IsAny<PowerPlanModel>()), Times.Never);

            var set = (await OkAsync(dispatcher, "powerplan.set", $$"""{"plan":"{{{ultimate.Guid}}}"}"""))[0];
            Assert.Equal(CliChange.Applied, Str(set, "status"));

            Assert.Equal(CliChange.Applied, Str((await OkAsync(dispatcher, "powerplan.default", """{"plan":"Balanced"}"""))[0], "status"));
            Assert.Equal(CliErrorCodes.NotFound, (await DispatchAsync(dispatcher, "powerplan.set", """{"plan":"Turbo"}""")).Error!.Code);

            // Copied from Windows, or read by an older version: an invisible mark on either side does not matter.
            Assert.Equal(CliChange.WouldChange, Str((await OkAsync(dispatcher, "powerplan.set", """{"plan":"Ultimate Performance\u200E","dryRun":true}"""))[0], "status"));
            ultimate.Name = "Ultimate Performance\u200E";
            Assert.Equal(CliChange.WouldChange, Str((await OkAsync(dispatcher, "powerplan.set", """{"plan":"Ultimate Performance","dryRun":true}"""))[0], "status"));

            await OkAsync(dispatcher, "monitor.stop", "{}");
            monitor.Verify(m => m.SetAutomationMonitoringEnabledAsync(false), Times.Once);
        }

        [Fact]
        public async Task PowerPlanImport_WritesTheBytesToATempFileTheServiceReads_ThenDeletesIt_AndRefusesBadFiles()
        {
            var plans = new Mock<IPowerPlanService>();
            var installed = new ObservableCollection<PowerPlanModel> { new() { Guid = "11111111-1111-1111-1111-111111111111", Name = "Balanced", IsActive = true } };
            plans.Setup(p => p.GetPowerPlansAsync()).ReturnsAsync(() => installed);
            string? importedFrom = null;
            byte[]? importedBytes = null;
            plans.Setup(p => p.ImportCustomPowerPlan(It.IsAny<string>())).Callback<string>(file =>
            {
                importedFrom = file;
                importedBytes = File.ReadAllBytes(file);
                installed.Add(new PowerPlanModel { Guid = "22222222-2222-2222-2222-222222222222", Name = "Gaming" });
            }).ReturnsAsync(true);
            var root = Path.Combine(Path.GetTempPath(), $"tp-import-{Guid.NewGuid():N}");
            Directory.CreateDirectory(root);
            PowerPlanCliCommands.ImportRoot = root;
            try
            {
                var dispatcher = NewDispatcher();
                PowerPlanCliCommands.Register(dispatcher, plans.Object, new Mock<IProcessPowerPlanAssociationService>().Object, new Mock<IProcessMonitorManagerService>().Object, new Mock<ICpuTopologyProvider>().Object);
                var content = Convert.ToBase64String("regf-plan"u8.ToArray());

                await OkAsync(dispatcher, "powerplan.import", $$"""{"name":"C:\\x\\gaming.pow","content":"{{content}}","dryRun":true}""");
                plans.Verify(p => p.ImportCustomPowerPlan(It.IsAny<string>()), Times.Never);

                var change = (await OkAsync(dispatcher, "powerplan.import", $$"""{"name":"gaming.pow","content":"{{content}}"}"""))[0];
                Assert.Equal((CliChange.Applied, "Gaming"), (Str(change, "status"), Str(change, "after")));
                Assert.Equal("regf-plan"u8.ToArray(), importedBytes);
                Assert.StartsWith(root, importedFrom);
                Assert.Empty(Directory.GetFileSystemEntries(root));

                Assert.Equal(CliErrorCodes.InvalidArguments, (await DispatchAsync(dispatcher, "powerplan.import", """{"name":"a.pow","content":"!!"}""")).Error!.Code);
                Assert.Equal(CliErrorCodes.InvalidArguments, (await DispatchAsync(dispatcher, "powerplan.import", $$"""{"name":"a.pow","content":"{{Convert.ToBase64String("nope"u8.ToArray())}}"}""")).Error!.Code);
                Assert.Equal(CliErrorCodes.InvalidArguments, (await DispatchAsync(dispatcher, "powerplan.import", $$"""{"name":"a.exe","content":"{{content}}"}""")).Error!.Code);
                Assert.Equal(CliErrorCodes.InvalidArguments, (await DispatchAsync(dispatcher, "powerplan.import", """{"name":"a.pow","content":""}""")).Error!.Code);
            }
            finally
            {
                PowerPlanCliCommands.ImportRoot = AdminOnlyDirectory.DefaultRoot;
                Directory.Delete(root, true);
            }
        }

        [Fact]
        public async Task PowerPlanDelete_RefusesTheActivePlan_DryRunKeepsIt()
        {
            var plans = new Mock<IPowerPlanService>();
            var balanced = new PowerPlanModel { Guid = "11111111-1111-1111-1111-111111111111", Name = "Balanced", IsActive = true };
            var gaming = new PowerPlanModel { Guid = "22222222-2222-2222-2222-222222222222", Name = "Gaming" };
            plans.Setup(p => p.GetPowerPlansAsync()).ReturnsAsync(new ObservableCollection<PowerPlanModel> { balanced, gaming });
            plans.Setup(p => p.GetActivePowerPlan()).ReturnsAsync(balanced);
            plans.Setup(p => p.DeletePowerPlanAsync(gaming.Guid)).ReturnsAsync(true);
            var dispatcher = NewDispatcher();
            PowerPlanCliCommands.Register(dispatcher, plans.Object, new Mock<IProcessPowerPlanAssociationService>().Object, new Mock<IProcessMonitorManagerService>().Object, new Mock<ICpuTopologyProvider>().Object);

            Assert.Equal(CliErrorCodes.InvalidArguments, (await DispatchAsync(dispatcher, "powerplan.delete", """{"plan":"balanced"}""")).Error!.Code);
            await OkAsync(dispatcher, "powerplan.delete", """{"plan":"gaming","dryRun":true}""");
            plans.Verify(p => p.DeletePowerPlanAsync(It.IsAny<string>()), Times.Never);
            Assert.Equal(CliChange.Applied, Str((await OkAsync(dispatcher, "powerplan.delete", """{"plan":"Gaming"}"""))[0], "status"));
            Assert.Equal(CliErrorCodes.NotFound, (await DispatchAsync(dispatcher, "powerplan.delete", """{"plan":"nope"}""")).Error!.Code);
        }

        [Fact]
        public async Task LogClearAndPerfClearHistory_DryRunChangesNothing_OlderThanDeletesFilesOnly()
        {
            var logs = new Mock<IEnhancedLoggingService>();
            logs.Setup(l => l.DeleteLogFilesOlderThanAsync(TimeSpan.FromDays(7))).ReturnsAsync(2);
            var activity = new Mock<IActivityAuditService>();
            var performance = new Mock<IPerformanceMonitoringService>();
            performance.Setup(p => p.GetHistoricalDataAsync(It.IsAny<TimeSpan>())).ReturnsAsync(new List<SystemPerformanceMetrics> { new(), new(), new() });
            var dispatcher = NewDispatcher();
            DiagnosticsCliCommands.Register(dispatcher, performance.Object, logs.Object, new Mock<IApplicationSettingsService>().Object, activity.Object);

            await OkAsync(dispatcher, "log.clear", """{"dryRun":true}""");
            await OkAsync(dispatcher, "log.clear", """{"olderThan":"7d","dryRun":true}""");
            await OkAsync(dispatcher, "perf.clear-history", """{"dryRun":true}""");
            activity.Verify(a => a.ClearDisplayAsync(), Times.Never);
            logs.Verify(l => l.DeleteLogFilesOlderThanAsync(It.IsAny<TimeSpan>()), Times.Never);
            performance.Verify(p => p.ClearHistoricalDataAsync(), Times.Never);

            var deleted = (await OkAsync(dispatcher, "log.clear", """{"olderThan":"7d"}"""))[0];
            Assert.Equal(("2 deleted", CliChange.Applied), (Str(deleted, "after"), Str(deleted, "status")));
            activity.Verify(a => a.ClearDisplayAsync(), Times.Never);

            await OkAsync(dispatcher, "log.clear", "{}");
            activity.Verify(a => a.ClearDisplayAsync(), Times.Once);
            Assert.Equal(CliErrorCodes.InvalidArguments, (await DispatchAsync(dispatcher, "log.clear", """{"olderThan":"soon"}""")).Error!.Code);

            var cleared = (await OkAsync(dispatcher, "perf.clear-history", "{}"))[0];
            Assert.Equal(("3", "0"), (Str(cleared, "before"), Str(cleared, "after")));
            performance.Verify(p => p.ClearHistoricalDataAsync(), Times.Once);
        }

        [Fact]
        public async Task SettingsSet_ConvertsAndValidates_ReportsTheStoredValue_AndRefusesUnknownOrExcludedKeys()
        {
            var settings = new ApplicationSettingsModel();
            var service = new Mock<IApplicationSettingsService>();
            service.Setup(s => s.Settings).Returns(() => settings);
            service.Setup(s => s.EditSettingsAsync(It.IsAny<Action<ApplicationSettingsModel>>()))
                .Callback<Action<ApplicationSettingsModel>>(e =>
                {
                    e(settings);
                    settings.NotificationDisplayDurationMs = Math.Clamp(settings.NotificationDisplayDurationMs, 1000, 30000); // what the service does
                })
                .Returns(Task.CompletedTask);
            var dispatcher = NewDispatcher();
            SettingsCliCommands.Register(dispatcher, service.Object, new ConfigurationBackupService(service.Object, new Mock<IProcessPowerPlanAssociationService>().Object, new Mock<IPersistentProcessRuleStore>().Object), new Mock<IUpdateService>().Object);

            var dry = (await OkAsync(dispatcher, "settings.set", """{"key":"minimizeToTray","value":"off","dryRun":true}"""))[0];
            Assert.Equal((CliChange.WouldChange, "true", "false"), (Str(dry, "status"), Str(dry, "before"), Str(dry, "after")));
            Assert.True(settings.MinimizeToTray);

            await OkAsync(dispatcher, "settings.set", """{"key":"MINIMIZETOTRAY","value":"off"}""");
            Assert.False(settings.MinimizeToTray);

            var clamped = (await OkAsync(dispatcher, "settings.set", """{"key":"notificationDisplayDurationMs","value":"5"}"""))[0];
            Assert.Equal(("1000", "ThreadPilot corrected the value."), (Str(clamped, "after"), Str(clamped, "message")));

            await OkAsync(dispatcher, "settings.set", """{"key":"gameBoostMode","value":"isolation"}""");
            Assert.Equal(GameBoostMode.Isolation, settings.GameBoostMode);

            foreach (var bad in new[] { """{"key":"nope","value":"1"}""", """{"key":"gameBoostManualGames","value":"x"}""", """{"key":"autostartWithWindows","value":"on"}""", """{"key":"minimizeToTray","value":"maybe"}""", """{"key":"gameBoostMode","value":"7"}""", """{"key":"logRetentionDays","value":"1.5"}""" })
            {
                Assert.Equal(CliErrorCodes.InvalidArguments, (await DispatchAsync(dispatcher, "settings.set", bad)).Error!.Code);
            }

            service.Setup(s => s.ResetToDefaultsAsync()).Returns(Task.CompletedTask);
            await OkAsync(dispatcher, "settings.reset", """{"dryRun":true}""");
            service.Verify(s => s.ResetToDefaultsAsync(), Times.Never);
            await OkAsync(dispatcher, "settings.reset", "{}");
            service.Verify(s => s.ResetToDefaultsAsync(), Times.Once);
        }

        [Fact]
        public async Task SettingsImportAndExport_DryRunDescribesTheBundle_BadFilesAreInvalidArguments()
        {
            var service = new Mock<IApplicationSettingsService>();
            service.Setup(s => s.Settings).Returns(new ApplicationSettingsModel());
            var associations = new Mock<IProcessPowerPlanAssociationService>();
            associations.Setup(a => a.Configuration).Returns(new ProcessMonitorConfiguration());
            var store = new Mock<IPersistentProcessRuleStore>();
            store.Setup(s => s.LoadAsync()).ReturnsAsync(new List<PersistentProcessRule>());
            var backup = new ConfigurationBackupService(service.Object, associations.Object, store.Object);
            var dispatcher = NewDispatcher();
            SettingsCliCommands.Register(dispatcher, service.Object, backup, new Mock<IUpdateService>().Object);

            var exported = (await OkAsync(dispatcher, "settings.export", "{}")).GetString()!;
            Assert.NotNull(ConfigurationBackupService.Parse(exported));

            var content = JsonSerializer.Serialize(exported);
            var dry = await OkAsync(dispatcher, "settings.import", $$"""{"name":"c.json","content":{{content}},"dryRun":true}""");
            Assert.Equal(new[] { "settings", "associations", "rules" }, dry.EnumerateArray().Select(c => Str(c, "setting")));
            service.Verify(s => s.UpdateSettingsAsync(It.IsAny<ApplicationSettingsModel>()), Times.Never);

            Assert.Equal(CliErrorCodes.InvalidArguments, (await DispatchAsync(dispatcher, "settings.import", """{"name":"c.json","content":"[1]","dryRun":true}""")).Error!.Code);
            Assert.Equal(CliErrorCodes.InvalidArguments, (await DispatchAsync(dispatcher, "settings.import", """{"name":"c.json","content":"not json","dryRun":true}""")).Error!.Code);
        }

        [Fact]
        public async Task UpdateCheck_ReportsTheRelease_AndStoreErrorMapsToExitCode8()
        {
            var updates = new Mock<IUpdateService>();
            updates.Setup(u => u.CheckForUpdatesAsync(It.IsAny<UpdateCheckRequest>(), It.IsAny<CancellationToken>()))
                .ReturnsAsync(new UpdateCheckResult(UpdateCheckStatus.UpToDate, new SemanticVersion(1, 9, 0), null, "ok"));
            var service = new Mock<IApplicationSettingsService>();
            var dispatcher = NewDispatcher();
            SettingsCliCommands.Register(dispatcher, service.Object, new ConfigurationBackupService(service.Object, new Mock<IProcessPowerPlanAssociationService>().Object, new Mock<IPersistentProcessRuleStore>().Object), updates.Object);

            var data = await OkAsync(dispatcher, "update.check", "{}");
            Assert.Equal(("UpToDate", "1.9.0", false), (Str(data, "status"), Str(data, "current"), data.GetProperty("updateAvailable").GetBoolean()));
            var install = (await OkAsync(dispatcher, "update.install", """{"dryRun":true}"""))[0];
            Assert.Equal(CliChange.Unchanged, Str(install, "status"));

            Assert.Equal(8, CliExitCodes.FromErrorCode(CliErrorCodes.UpdatesManagedByStore));
            Assert.Equal(CliExitCodes.UpdatesManagedByStore, CliExitCodes.FromErrorCode("UpdatesManagedByStore"));
            Assert.Equal(CliExitCodes.Error, CliExitCodes.FromErrorCode(CliErrorCodes.Internal));
        }

        [Fact]
        public async Task Tweak_OnForOnePowerSourceOnly_SaysWhich_AndADryRunStillPlansTheOther()
        {
            var tweaks = new Mock<ISystemTweaksService>();
            tweaks.Setup(t => t.GetCoreParkingStatusAsync()).ReturnsAsync(new TweakStatus { IsAvailable = true, IsEnabled = false, PowerSources = (true, false) });
            var dispatcher = NewDispatcher();
            TweakCliCommands.Register(dispatcher, tweaks.Object, new Mock<IGameSessionService>().Object, new Mock<IApplicationSettingsService>().Object, new Mock<IPowerPlanService>().Object);

            var status = await OkAsync(dispatcher, "tweak.get", """{"name":"core-parking"}""");
            Assert.Equal((false, "on while plugged in, off on battery"), (status.GetProperty("enabled").GetBoolean(), Str(status, "status")));

            foreach (var state in new[] { "on", "off" })
            {
                var planned = (await OkAsync(dispatcher, "tweak.set", $$"""{"name":"core-parking","state":"{{state}}","dryRun":true}"""))[0];
                Assert.Equal((CliChange.WouldChange, state), (Str(planned, "status"), Str(planned, "after")));
            }
        }

        [Fact]
        public async Task TweakSet_WritesAndReReads_GuidedTweaksOnlyOpenSettings_GameBoostEditsSettings()
        {
            var tweaks = new Mock<ISystemTweaksService>();
            var parked = new TweakStatus { IsAvailable = true, IsEnabled = false };
            tweaks.Setup(t => t.GetCoreParkingStatusAsync()).ReturnsAsync(() => parked);
            tweaks.Setup(t => t.SetCoreParkingAsync(true)).Callback(() => parked = new TweakStatus { IsAvailable = true, IsEnabled = true }).ReturnsAsync(true);
            tweaks.Setup(t => t.GetMemoryIntegrityStatusAsync()).ReturnsAsync(new TweakStatus { IsAvailable = true, IsEnabled = true });
            var settings = new ApplicationSettingsModel();
            var settingsService = new Mock<IApplicationSettingsService>();
            settingsService.Setup(s => s.Settings).Returns(settings);
            settingsService.Setup(s => s.EditSettingsAsync(It.IsAny<Action<ApplicationSettingsModel>>())).Callback<Action<ApplicationSettingsModel>>(e => e(settings)).Returns(Task.CompletedTask);
            var dispatcher = NewDispatcher();
            TweakCliCommands.Register(dispatcher, tweaks.Object, new Mock<IGameSessionService>().Object, settingsService.Object, new Mock<IPowerPlanService>().Object);

            var set = (await OkAsync(dispatcher, "tweak.set", """{"name":"core-parking","state":"on"}"""))[0];
            Assert.Equal((CliChange.Applied, "off", "on"), (Str(set, "status"), Str(set, "before"), Str(set, "after")));

            var guided = (await OkAsync(dispatcher, "tweak.set", """{"name":"memory-integrity","state":"off","dryRun":true}"""))[0];
            Assert.Equal(CliChange.Unchanged, Str(guided, "status"));
            tweaks.Verify(t => t.OpenSettingsAsync(It.IsAny<SystemTweak>()), Times.Never);

            Assert.Equal(CliErrorCodes.InvalidArguments, (await DispatchAsync(dispatcher, "tweak.set", """{"name":"hags","state":"maybe"}""")).Error!.Code);

            tweaks.Setup(t => t.GetGpuMsiModeStatusAsync()).ReturnsAsync(new TweakStatus { IsAvailable = false, IsEnabled = true });
            var locked = (await OkAsync(dispatcher, "tweak.set", """{"name":"gpu-msi-mode","state":"on"}"""))[0];
            Assert.Equal(CliChange.Unchanged, Str(locked, "status"));
            Assert.Equal(CliErrorCodes.NotFound, (await DispatchAsync(dispatcher, "tweak.set", """{"name":"gpu-msi-mode","state":"off"}""")).Error!.Code);
            tweaks.Verify(t => t.SetGpuMsiModeAsync(It.IsAny<bool>()), Times.Never);

            await OkAsync(dispatcher, "gameboost.on", "{}");
            Assert.True(settings.GameBoostEnabled);
        }

        [Fact]
        public async Task GameBoostLists_ShowAddRemove_DryRunChangesNothing_AndRefusesBadListOrMissingEntry()
        {
            var settings = new ApplicationSettingsModel { GameBoostManualGames = ["old.exe"] };
            var settingsService = new Mock<IApplicationSettingsService>();
            settingsService.Setup(s => s.Settings).Returns(() => settings);
            settingsService.Setup(s => s.EditSettingsAsync(It.IsAny<Action<ApplicationSettingsModel>>())).Callback<Action<ApplicationSettingsModel>>(e => e(settings)).Returns(Task.CompletedTask);
            var dispatcher = NewDispatcher();
            TweakCliCommands.Register(dispatcher, new Mock<ISystemTweaksService>().Object, new Mock<IGameSessionService>().Object, settingsService.Object, new Mock<IPowerPlanService>().Object);

            await OkAsync(dispatcher, "gameboost.lists.add", """{"list":"games","entry":"new.exe","dryRun":true}""");
            Assert.Equal(new[] { "old.exe" }, settings.GameBoostManualGames);

            var added = (await OkAsync(dispatcher, "gameboost.lists.add", """{"list":"games","entry":"new.exe"}"""))[0];
            Assert.Equal(CliChange.Applied, Str(added, "status"));
            Assert.Equal(new[] { "old.exe", "new.exe" }, settings.GameBoostManualGames);

            Assert.Equal(CliChange.Unchanged, Str((await OkAsync(dispatcher, "gameboost.lists.add", """{"list":"games","entry":"NEW"}"""))[0], "status"));
            await OkAsync(dispatcher, "gameboost.lists.remove", """{"list":"games","entry":"Old"}""");
            Assert.Equal(new[] { "new.exe" }, settings.GameBoostManualGames);

            var shown = await OkAsync(dispatcher, "gameboost.lists.show", "{}");
            Assert.Equal(new[] { "games", "excluded", "apo", "background" }, shown.EnumerateArray().Select(l => Str(l, "list")));
            Assert.Equal(CliErrorCodes.NotFound, (await DispatchAsync(dispatcher, "gameboost.lists.remove", """{"list":"apo","entry":"nope"}""")).Error!.Code);
            Assert.Equal(CliErrorCodes.InvalidArguments, (await DispatchAsync(dispatcher, "gameboost.lists.add", """{"list":"bogus","entry":"x"}""")).Error!.Code);
        }

        [Fact]
        public async Task RuleApplyNow_ReportsEachMatch_AndUnknownRuleIsNotFound()
        {
            var rule = new PersistentProcessRule { Id = "r1", Name = "Game rule", ProcessName = "game.exe", IsEnabled = true };
            var store = new Mock<IPersistentProcessRuleStore>();
            store.Setup(s => s.LoadAsync()).ReturnsAsync(new[] { rule });
            var processes = new Mock<IProcessService>();
            var running = new[] { new ProcessModel { ProcessId = 9, Name = "game" } };
            processes.Setup(p => p.GetProcessesWithPathsAsync(It.IsAny<Func<string, bool>>())).ReturnsAsync(running);
            var autoApply = new Mock<IPersistentRuleAutoApplyService>();
            autoApply.Setup(a => a.ApplyNowAsync(running, "r1", false, It.IsAny<CancellationToken>()))
                .ReturnsAsync(new[] { new PersistentRuleAutoApplyResult { Success = false, RuleId = "r1", ProcessId = 9, ProcessName = "game", UserMessage = "Access denied." } });
            var dispatcher = NewDispatcher();
            RuleCliCommands.RegisterActions(dispatcher, store.Object, autoApply.Object, processes.Object);

            var change = Assert.Single((await OkAsync(dispatcher, "rule.apply-now", """{"rule":"game RULE"}""")).EnumerateArray());
            Assert.Equal(("game (9)", "Game rule", CliChange.Failed, "Access denied."), (Str(change, "target"), Str(change, "after"), Str(change, "status"), Str(change, "message")));
            Assert.Equal(CliErrorCodes.NotFound, (await DispatchAsync(dispatcher, "rule.apply-now", """{"rule":"nope"}""")).Error!.Code);
        }

        [Fact]
        public async Task MaskCreateEditDuplicate_DryRunChangesNothing_AndRunsOnTheUiMarshaller()
        {
            var fx = new MaskFixture();

            var dry = (await OkAsync(fx.Dispatcher, "mask.create", """{"name":"Gaming","cores":"0-1","dryRun":true}"""))[0];
            Assert.Equal((CliChange.WouldChange, "2 cores (0,1)"), (Str(dry, "status"), Str(dry, "after")));
            fx.Masks.Verify(m => m.CreateMaskAsync(It.IsAny<string>(), It.IsAny<string>(), It.IsAny<IEnumerable<bool>>()), Times.Never);

            var created = (await OkAsync(fx.Dispatcher, "mask.create", """{"name":"Gaming","cores":"0-1"}"""))[0];
            Assert.Equal(CliChange.Applied, Str(created, "status"));
            Assert.Equal(new[] { true, true }, fx.Masks.Object.GetMaskByName("Gaming")!.BoolMask.Take(2));
            Assert.True(fx.UiCalls > 0);

            Assert.Equal(CliErrorCodes.InvalidArguments, (await DispatchAsync(fx.Dispatcher, "mask.create", """{"name":"gaming","cores":"0"}""")).Error!.Code);
            Assert.Equal(CliErrorCodes.InvalidArguments, (await DispatchAsync(fx.Dispatcher, "mask.create", """{"name":"Other"}""")).Error!.Code);

            var mask = fx.Masks.Object.GetMaskByName("Gaming")!;
            await OkAsync(fx.Dispatcher, "mask.edit", """{"mask":"gaming","name":"Dry","dryRun":true}""");
            Assert.Equal("Gaming", mask.Name);
            var edited = await OkAsync(fx.Dispatcher, "mask.edit", """{"mask":"gaming","name":"Work","cores":"0","enabled":false}""");
            Assert.Equal(3, edited.GetArrayLength());
            Assert.Equal(("Work", false, 1), (mask.Name, mask.IsEnabled, mask.SelectedCoreCount));
            Assert.Equal(CliErrorCodes.InvalidArguments, (await DispatchAsync(fx.Dispatcher, "mask.edit", """{"mask":"work"}""")).Error!.Code);

            await OkAsync(fx.Dispatcher, "mask.duplicate", """{"mask":"work","name":"Work 2"}""");
            Assert.NotNull(fx.Masks.Object.GetMaskByName("Work 2"));
            Assert.Equal(CliErrorCodes.NotFound, (await DispatchAsync(fx.Dispatcher, "mask.duplicate", """{"mask":"nope"}""")).Error!.Code);
        }

        [Fact]
        public async Task MaskDelete_RefusesBaselineAndInUse_MovesReferencingProfiles_DryRunKeepsEverything()
        {
            var fx = new MaskFixture();
            var all = new CoreMask { Name = "All Cores", IsDefault = true };
            var used = new CoreMask { Name = "Used" };
            fx.Collection.Add(all);
            fx.Collection.Add(used);
            fx.Masks.Setup(m => m.GetProfilesReferencingMaskAsync(used.Id)).ReturnsAsync(new[] { "game.exe" });

            Assert.Equal(CliErrorCodes.InvalidArguments, (await DispatchAsync(fx.Dispatcher, "mask.delete", """{"mask":"all cores"}""")).Error!.Code);

            var dry = await OkAsync(fx.Dispatcher, "mask.delete", """{"mask":"used","dryRun":true}""");
            Assert.Equal(new[] { "game.exe", "Used" }, dry.EnumerateArray().Select(c => Str(c, "target")));
            fx.Masks.Verify(m => m.DeleteMaskAsync(It.IsAny<string>()), Times.Never);

            fx.Masks.Setup(m => m.IsMaskActivelyAppliedAsync(used.Id)).ReturnsAsync(true);
            Assert.Equal(CliErrorCodes.InvalidArguments, (await DispatchAsync(fx.Dispatcher, "mask.delete", """{"mask":"used"}""")).Error!.Code);

            fx.Masks.Setup(m => m.IsMaskActivelyAppliedAsync(used.Id)).ReturnsAsync(false);
            await OkAsync(fx.Dispatcher, "mask.delete", """{"mask":"used"}""");
            fx.Masks.Verify(m => m.UpdateProfilesToDefaultMaskAsync(used.Id), Times.Once);
            fx.Masks.Verify(m => m.DeleteMaskAsync(used.Id), Times.Once);
            Assert.Equal(CliErrorCodes.NotFound, (await DispatchAsync(fx.Dispatcher, "mask.delete", """{"mask":"nope"}""")).Error!.Code);
        }

        [Fact]
        public async Task RuleAddEditRemove_DryRunChangesNothing_GuardrailsAndNotFound()
        {
            var fx = new RuleFixture();
            fx.Rules.Add(new PersistentProcessRule { Id = "r1", Name = "Game rule", ProcessName = "game", IsEnabled = true, Priority = ProcessPriorityClass.High });
            fx.Creation.Setup(c => c.SaveRuleAsync(It.IsAny<ProcessModel>(), It.IsAny<ProcessRuleCreationPayload>(), null, It.IsAny<CancellationToken>()))
                .Callback(() => fx.Rules.Add(new PersistentProcessRule { Id = "r2", Name = "tool rule", ProcessName = "tool" }))
                .ReturnsAsync(new ProcessRuleCreationResult { Success = true, Created = true, Rule = new PersistentProcessRule { Id = "r2", Name = "tool rule", ProcessName = "tool" } });

            var dry = await OkAsync(fx.Dispatcher, "rule.add", """{"target":"tool","priority":"high","dryRun":true}""");
            Assert.Equal(CliChange.WouldChange, Str(dry[0], "status"));
            fx.Creation.Verify(c => c.SaveRuleAsync(It.IsAny<ProcessModel>(), It.IsAny<ProcessRuleCreationPayload>(), It.IsAny<IReadOnlyList<bool>?>(), It.IsAny<CancellationToken>()), Times.Never);

            // "tool" is not running: the rule is still saved, for its later runs.
            var added = await OkAsync(fx.Dispatcher, "rule.add", """{"target":"tool.exe","priority":"high","memory":"low","name":"My tool"}""");
            Assert.Equal(new[] { "priority", "memory" }, added.EnumerateArray().Select(c => Str(c, "setting")));
            fx.Creation.Verify(c => c.SaveRuleAsync(It.Is<ProcessModel>(p => p.Name == "tool"), It.Is<ProcessRuleCreationPayload>(p => p.Priority == ProcessPriorityClass.High && p.MemoryPriority == ProcessMemoryPriority.Low), null, It.IsAny<CancellationToken>()), Times.Once);
            Assert.Equal("My tool", fx.Rules.First(r => r.Id == "r2").Name);

            Assert.Equal(CliErrorCodes.InvalidArguments, (await DispatchAsync(fx.Dispatcher, "rule.add", """{"target":"tool"}""")).Error!.Code);
            Assert.Equal(CliErrorCodes.InvalidArguments, (await DispatchAsync(fx.Dispatcher, "rule.add", """{"target":"tool","priority":"realtime"}""")).Error!.Code);
            Assert.Equal(CliErrorCodes.InvalidArguments, (await DispatchAsync(fx.Dispatcher, "rule.add", """{"target":"tool","priority":"high","name":"game RULE"}""")).Error!.Code);

            await OkAsync(fx.Dispatcher, "rule.add", """{"target":"tool","priority":"high","cpuAbove":50}""");
            fx.Creation.Verify(c => c.SaveRuleAsync(It.IsAny<ProcessModel>(), It.Is<ProcessRuleCreationPayload>(p => p.CpuLoad != null && p.CpuLoad.AbovePercent == 50 && p.CpuLoad.Seconds == 60 && p.CpuLoad.PreviewOnly), null, It.IsAny<CancellationToken>()), Times.Once);
            Assert.Equal(CliErrorCodes.InvalidArguments, (await DispatchAsync(fx.Dispatcher, "rule.add", """{"target":"tool","priority":"high","cpuSeconds":30}""")).Error!.Code);
            Assert.Equal(CliErrorCodes.InvalidArguments, (await DispatchAsync(fx.Dispatcher, "rule.add", """{"allGames":true,"priority":"high","cpuAbove":50}""")).Error!.Code);

            Func<PersistentProcessRule, PersistentProcessRule>? everyGame = null;
            fx.Creation.Setup(c => c.EditRuleAsync(It.IsAny<string>(), It.IsAny<Func<PersistentProcessRule, PersistentProcessRule>>(), null, It.IsAny<CancellationToken>()))
                .Callback((string _, Func<PersistentProcessRule, PersistentProcessRule> f, IReadOnlyList<bool>? _, CancellationToken _) => everyGame = f)
                .ReturnsAsync(new ProcessRuleCreationResult { Success = true });
            await OkAsync(fx.Dispatcher, "rule.add", """{"allGames":true,"priority":"high"}""");
            await OkAsync(fx.Dispatcher, "rule.add", """{"allGames":true,"priority":"high"}""");
            var allGames = Assert.Single(fx.Rules, r => r.AppliesToAllGames);
            Assert.Equal(ProcessPriorityClass.High, everyGame!(allGames).Priority);

            Func<PersistentProcessRule, PersistentProcessRule>? change = null;
            fx.Creation.Setup(c => c.EditRuleAsync("r1", It.IsAny<Func<PersistentProcessRule, PersistentProcessRule>>(), null, It.IsAny<CancellationToken>()))
                .Callback((string _, Func<PersistentProcessRule, PersistentProcessRule> f, IReadOnlyList<bool>? _, CancellationToken _) => change = f)
                .ReturnsAsync(new ProcessRuleCreationResult { Success = true });
            await OkAsync(fx.Dispatcher, "rule.edit", """{"rule":"game rule","enabled":false,"priority":"none","dryRun":true}""");
            Assert.Null(change);
            var edit = await OkAsync(fx.Dispatcher, "rule.edit", """{"rule":"r1","enabled":false,"priority":"none"}""");
            Assert.Equal(new[] { ("enabled", "yes", "no"), ("priority", "High", "none") }, edit.EnumerateArray().Select(c => (Str(c, "setting")!, Str(c, "before")!, Str(c, "after")!)));
            // Applied to the rule as saved now: a memory priority set in the window meanwhile survives.
            var saved = change!(new PersistentProcessRule { Id = "r1", Name = "Game rule", ProcessName = "game", IsEnabled = true, Priority = ProcessPriorityClass.High, MemoryPriority = ProcessMemoryPriority.Low });
            Assert.False(saved.IsEnabled);
            Assert.Null(saved.Priority);
            Assert.Equal(ProcessMemoryPriority.Low, saved.MemoryPriority);
            Assert.Equal(CliErrorCodes.InvalidArguments, (await DispatchAsync(fx.Dispatcher, "rule.edit", """{"rule":"r1"}""")).Error!.Code);
            Assert.Equal(CliErrorCodes.NotFound, (await DispatchAsync(fx.Dispatcher, "rule.edit", """{"rule":"nope","enabled":true}""")).Error!.Code);

            fx.Creation.Setup(c => c.DeleteRuleByIdAsync("r1", It.IsAny<CancellationToken>())).ReturnsAsync(new ProcessRuleCreationResult { Success = true });
            await OkAsync(fx.Dispatcher, "rule.remove", """{"rule":"Game rule","dryRun":true}""");
            fx.Creation.Verify(c => c.DeleteRuleByIdAsync(It.IsAny<string>(), It.IsAny<CancellationToken>()), Times.Never);
            Assert.Equal(CliChange.Applied, Str((await OkAsync(fx.Dispatcher, "rule.remove", """{"rule":"Game rule"}"""))[0], "status"));
            Assert.Equal(CliErrorCodes.NotFound, (await DispatchAsync(fx.Dispatcher, "rule.remove", """{"rule":"nope"}""")).Error!.Code);
        }

        [Fact]
        public async Task AssocPowerMode_NeedsModernStandbyToSet_AndNoneAlwaysRemovesIt()
        {
            var fx = new RuleFixture();
            ProcessPowerPlanAssociation? saved = null;
            fx.Associations.Setup(a => a.GetAssociationsAsync()).ReturnsAsync(() => new[]
            {
                new ProcessPowerPlanAssociation { Id = "a1", ExecutableName = "game.exe", PowerPlanGuid = "g", PowerPlanName = "Balanced", PowerModeGuid = PowerModeService.BestEfficiency.ToString("D") },
            });
            fx.Associations.Setup(a => a.UpdateAssociationAsync(It.IsAny<ProcessPowerPlanAssociation>()))
                .Callback<ProcessPowerPlanAssociation>(a => saved = a)
                .ReturnsAsync(true);

            var refused = await DispatchAsync(fx.Dispatcher, "assoc.edit", """{"assoc":"a1","powerMode":"best-performance"}""");
            Assert.Equal(CliErrorCodes.InvalidArguments, refused.Error!.Code);

            await OkAsync(fx.Dispatcher, "assoc.edit", """{"assoc":"a1","powerMode":"none"}""");
            Assert.Null(saved!.PowerModeGuid);

            fx.PowerModes.SetupGet(p => p.IsSupported).Returns(true);
            var change = await OkAsync(fx.Dispatcher, "assoc.edit", """{"assoc":"a1","powerMode":"best-performance"}""");
            Assert.Equal(("best-efficiency", "best-performance"), (Str(change[0], "before"), Str(change[0], "after")));
            Assert.Equal(PowerModeService.BestPerformance.ToString("D"), saved.PowerModeGuid);
        }

        [Fact]
        public async Task AssocAddEditRemove_DryRunChangesNothing_ConflictsAndAmbiguityAreRefused()
        {
            var fx = new RuleFixture();
            // The service hands out snapshots; a handler that edits one must not touch the stored one.
            ProcessPowerPlanAssociation Existing() => new() { Id = "a1", ExecutableName = "game.exe", PowerPlanGuid = "g", PowerPlanName = "Balanced" };
            fx.Associations.Setup(a => a.GetAssociationsAsync()).ReturnsAsync(() => new[] { Existing() });
            fx.Associations.Setup(a => a.AddAssociationAsync(It.IsAny<ProcessPowerPlanAssociation>())).ReturnsAsync(true);
            fx.Associations.Setup(a => a.UpdateAssociationAsync(It.IsAny<ProcessPowerPlanAssociation>())).ReturnsAsync(true);
            fx.Associations.Setup(a => a.RemoveAssociationAsync("a1")).ReturnsAsync(true);

            var dry = await OkAsync(fx.Dispatcher, "assoc.add", """{"exe":"tool","plan":"ultimate performance","dryRun":true}""");
            Assert.Equal(("tool.exe", "Ultimate Performance", CliChange.WouldChange), (Str(dry[0], "target"), Str(dry[0], "after"), Str(dry[0], "status")));
            fx.Associations.Verify(a => a.AddAssociationAsync(It.IsAny<ProcessPowerPlanAssociation>()), Times.Never);

            await OkAsync(fx.Dispatcher, "assoc.add", """{"exe":"tool","plan":"ultimate performance","priority":"high","order":3}""");
            fx.Associations.Verify(a => a.AddAssociationAsync(It.Is<ProcessPowerPlanAssociation>(a => a.ExecutableName == "tool.exe" && a.PowerPlanName == "Ultimate Performance" && a.ProcessPriority == "High" && a.Priority == 3)), Times.Once);
            Assert.Equal(CliErrorCodes.InvalidArguments, (await DispatchAsync(fx.Dispatcher, "assoc.add", """{"exe":"Game.exe","plan":"ultimate performance"}""")).Error!.Code);
            Assert.Equal(CliErrorCodes.InvalidArguments, (await DispatchAsync(fx.Dispatcher, "assoc.add", """{"plan":"ultimate performance"}""")).Error!.Code);
            Assert.Equal(CliErrorCodes.NotFound, (await DispatchAsync(fx.Dispatcher, "assoc.add", """{"exe":"tool","plan":"Turbo"}""")).Error!.Code);
            Assert.Equal(CliErrorCodes.NotFound, (await DispatchAsync(fx.Dispatcher, "assoc.add", """{"fromPid":4242,"plan":"ultimate performance"}""")).Error!.Code);

            await OkAsync(fx.Dispatcher, "assoc.edit", """{"assoc":"game","plan":"ultimate performance","dryRun":true}""");
            fx.Associations.Verify(a => a.UpdateAssociationAsync(It.IsAny<ProcessPowerPlanAssociation>()), Times.Never);
            var edit = await OkAsync(fx.Dispatcher, "assoc.edit", """{"assoc":"game.exe","plan":"ultimate performance","enabled":false}""");
            Assert.Equal(new[] { ("power plan", "Balanced", "Ultimate Performance"), ("enabled", "yes", "no") }, edit.EnumerateArray().Select(c => (Str(c, "setting")!, Str(c, "before")!, Str(c, "after")!)));
            fx.Associations.Verify(a => a.UpdateAssociationAsync(It.Is<ProcessPowerPlanAssociation>(a => a.Id == "a1" && !a.IsEnabled && a.PowerPlanName == "Ultimate Performance")), Times.Once);
            Assert.Equal(CliErrorCodes.InvalidArguments, (await DispatchAsync(fx.Dispatcher, "assoc.edit", """{"assoc":"a1"}""")).Error!.Code);

            fx.Associations.Setup(a => a.GetAssociationsAsync()).ReturnsAsync(() => new[] { Existing(), new ProcessPowerPlanAssociation { Id = "a2", ExecutableName = "game.exe", MatchByPath = true, ExecutablePath = "c:\\x\\game.exe" } });
            Assert.Equal(CliErrorCodes.InvalidArguments, (await DispatchAsync(fx.Dispatcher, "assoc.remove", """{"assoc":"game"}""")).Error!.Code);
            await OkAsync(fx.Dispatcher, "assoc.remove", """{"assoc":"a1","dryRun":true}""");
            fx.Associations.Verify(a => a.RemoveAssociationAsync(It.IsAny<string>()), Times.Never);
            await OkAsync(fx.Dispatcher, "assoc.remove", """{"assoc":"a1"}""");
            fx.Associations.Verify(a => a.RemoveAssociationAsync("a1"), Times.Once);
            Assert.Equal(CliErrorCodes.NotFound, (await DispatchAsync(fx.Dispatcher, "assoc.remove", """{"assoc":"nope"}""")).Error!.Code);
        }

        internal static Task<CliResponse> DispatchAsync(CliCommandDispatcher dispatcher, string command, string args) =>
            dispatcher.DispatchAsync(new CliRequest(CliProtocol.Version, 1, command, JsonDocument.Parse(args).RootElement.Clone()), clientElevated: true, CancellationToken.None);

        internal static async Task<JsonElement> OkAsync(CliCommandDispatcher dispatcher, string command, string args)
        {
            var response = await DispatchAsync(dispatcher, command, args);
            Assert.True(response.Ok, response.Error?.Message);
            return response.Data;
        }

        internal static string? Str(JsonElement change, string name) =>
            change.TryGetProperty(name, out var value) && value.ValueKind == JsonValueKind.String ? value.GetString() : null;

        internal static CliCommandDispatcher NewDispatcher() =>
            new(new Mock<IActivityAuditService>().Object, NullLogger<CliCommandDispatcher>.Instance);

        private sealed class MaskFixture
        {
            public MaskFixture()
            {
                this.Masks.SetupGet(m => m.AvailableMasks).Returns(this.Collection);
                this.Masks.Setup(m => m.GetMaskById(It.IsAny<string>())).Returns<string>(id => this.Collection.FirstOrDefault(m => m.Id == id));
                this.Masks.Setup(m => m.GetMaskByName(It.IsAny<string>())).Returns<string>(n => this.Collection.FirstOrDefault(m => string.Equals(m.Name, n, StringComparison.OrdinalIgnoreCase)));
                this.Masks.Setup(m => m.CreateMaskAsync(It.IsAny<string>(), It.IsAny<string>(), It.IsAny<IEnumerable<bool>>()))
                    .Returns<string, string, IEnumerable<bool>>((name, description, bits) =>
                    {
                        var mask = new CoreMask { Name = name, Description = description };
                        bits.ToList().ForEach(mask.BoolMask.Add);
                        this.Collection.Add(mask);
                        return Task.FromResult(mask);
                    });
                this.Masks.Setup(m => m.GetProfilesReferencingMaskAsync(It.IsAny<string>())).ReturnsAsync(Array.Empty<string>());
                this.Masks.Setup(m => m.DeleteMaskAsync(It.IsAny<string>())).Callback<string>(id => this.Collection.Remove(this.Collection.First(m => m.Id == id))).Returns(Task.CompletedTask);
                this.Dispatcher = NewDispatcher();
                MaskActionCliCommands.Register(this.Dispatcher, this.Masks.Object, new Mock<ICpuTopologyService>().Object, work =>
                {
                    this.UiCalls++;
                    return work();
                });
            }

            public int UiCalls { get; private set; }

            public ObservableCollection<CoreMask> Collection { get; } = new();

            public Mock<ICoreMaskService> Masks { get; } = new();

            public CliCommandDispatcher Dispatcher { get; }
        }

        private sealed class RuleFixture
        {
            public RuleFixture()
            {
                var plans = new Mock<IPowerPlanService>();
                plans.Setup(p => p.GetPowerPlansAsync()).ReturnsAsync(new ObservableCollection<PowerPlanModel> { new() { Guid = "11111111-1111-1111-1111-111111111111", Name = "Ultimate Performance" } });
                var store = new Mock<IPersistentProcessRuleStore>();
                store.Setup(s => s.LoadAsync()).ReturnsAsync(() => this.Rules.ToList());
                store.Setup(s => s.EditAsync(It.IsAny<Func<List<PersistentProcessRule>, Task<bool>>>(), It.IsAny<CancellationToken>()))
                    .Returns<Func<List<PersistentProcessRule>, Task<bool>>, CancellationToken>((edit, _) => edit(this.Rules));
                var settings = new Mock<IApplicationSettingsService>();
                settings.Setup(s => s.Settings).Returns(new ApplicationSettingsModel());
                var processes = new Mock<IProcessService>();
                processes.Setup(p => p.GetProcessesByNameAsync(It.IsAny<string>())).ReturnsAsync(Array.Empty<ProcessModel>());
                this.Masks.SetupGet(m => m.AvailableMasks).Returns(new ObservableCollection<CoreMask>());
                this.Dispatcher = NewDispatcher();
                RuleActionCliCommands.Register(
                    this.Dispatcher,
                    processes.Object,
                    store.Object,
                    this.Creation.Object,
                    this.Associations.Object,
                    plans.Object,
                    this.Masks.Object,
                    new Mock<ICpuTopologyService>().Object,
                    settings.Object,
                    this.PowerModes.Object);
            }

            public Mock<IPowerModeService> PowerModes { get; } = new();

            public List<PersistentProcessRule> Rules { get; } = new();

            public Mock<IProcessRuleCreationService> Creation { get; } = new();

            public Mock<IProcessPowerPlanAssociationService> Associations { get; } = new();

            public Mock<ICoreMaskService> Masks { get; } = new();

            public CliCommandDispatcher Dispatcher { get; }
        }

        private sealed class ProcessFixture
        {
            public ProcessFixture()
            {
                this.Processes.Setup(p => p.GetProcessByIdAsync(Pid)).ReturnsAsync(this.Process);
                this.Security.Setup(s => s.ValidateProcessOperation(It.IsAny<string>(), It.IsAny<string>())).Returns(true);
                this.Processes.Setup(p => p.RefreshProcessInfo(It.IsAny<ProcessModel>())).Returns(Task.CompletedTask);
                this.Processes.Setup(p => p.SetProcessPriority(It.IsAny<ProcessModel>(), It.IsAny<ProcessPriorityClass>(), It.IsAny<ProcessPriorityWriteSource>()))
                    .Callback<ProcessModel, ProcessPriorityClass, ProcessPriorityWriteSource>((m, p, _) => m.Priority = p)
                    .Returns(Task.CompletedTask);
                this.Priorities.Setup(p => p.GetMemoryPriorityAsync(It.IsAny<ProcessModel>())).ReturnsAsync(ProcessMemoryPriority.Normal);
                this.Priorities.Setup(p => p.GetIoPriorityAsync(It.IsAny<ProcessModel>())).ReturnsAsync(ProcessIoPriority.Normal);
                this.Priorities.Setup(p => p.SetMemoryPriorityAsync(It.IsAny<ProcessModel>(), It.IsAny<ProcessMemoryPriority>())).ReturnsAsync(ProcessOperationResult.Succeeded(string.Empty, string.Empty));
                this.Masks.Setup(m => m.AvailableMasks).Returns(new ObservableCollection<CoreMask>());
                this.Topology.Setup(t => t.GetAffinityPresets()).Returns(Array.Empty<CpuAffinityPreset>());
                this.SettingsService.Setup(s => s.Settings).Returns(this.Settings);
                this.Dispatcher = NewDispatcher();
                ProcessActionCliCommands.Register(
                    this.Dispatcher,
                    this.Processes.Object,
                    this.Priorities.Object,
                    this.Affinity.Object,
                    this.Rules.Object,
                    this.Masks.Object,
                    this.Topology.Object,
                    this.SettingsService.Object,
                    this.Security.Object);
            }

            public ProcessModel Process { get; } = new() { ProcessId = Pid, Name = "testhost", Priority = ProcessPriorityClass.Normal, ProcessorAffinity = 0xF };

            public Mock<ISecurityService> Security { get; } = new();

            public Mock<IProcessService> Processes { get; } = new();

            public Mock<IProcessMemoryPriorityService> Priorities { get; } = new();

            public Mock<IProcessAffinityApplyCoordinator> Affinity { get; } = new();

            public Mock<IProcessRuleCreationService> Rules { get; } = new();

            public Mock<ICoreMaskService> Masks { get; } = new();

            public Mock<ICpuTopologyService> Topology { get; } = new();

            public Mock<IApplicationSettingsService> SettingsService { get; } = new();

            public ApplicationSettingsModel Settings { get; } = new();

            public CliCommandDispatcher Dispatcher { get; }
        }
    }
}
