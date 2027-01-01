/*
 * ThreadPilot - command line read commands (phase 2): dispatcher + mocked services -> JSON data.
 */
namespace ThreadPilot.Core.Tests
{
    using System.Diagnostics;
    using System.Text.Json;
    using Microsoft.Extensions.Logging.Abstractions;
    using Moq;
    using ThreadPilot.Cli.Protocol;
    using ThreadPilot.Models;
    using ThreadPilot.Services;
    using ThreadPilot.Services.Cli;

    public sealed class CliReadCommandTests
    {
        static CliReadCommandTests()
        {
            ProcessCliCommands.CpuSampleDelay = TimeSpan.Zero;
            DiagnosticsCliCommands.CounterSampleDelay = TimeSpan.Zero;
        }

        [Fact]
        public async Task ProcessList_FiltersSortsAndLimits()
        {
            var processes = ProcessService(
                Process(10, "chrome", cpu: 5, mem: 300),
                Process(20, "game", cpu: 40, mem: 2000),
                Process(30, "chromedriver", cpu: 1, mem: 10));
            var dispatcher = Dispatcher(d => ProcessCliCommands.Register(d, processes.Object));

            var data = await OkAsync(dispatcher, "process.list", """{"filter":"CHROME","sort":"mem","top":1}""");

            var row = Assert.Single(data.EnumerateArray());
            Assert.Equal(10, row.GetProperty("pid").GetInt32());
            Assert.Equal("High", row.GetProperty("priority").GetString());
            Assert.Equal("0xF", row.GetProperty("affinity").GetString());
        }

        [Fact]
        public async Task ProcessList_DefaultsToTopCpuAndRejectsUnknownSort()
        {
            var processes = ProcessService(Process(3, "c", cpu: null, mem: 1), Process(1, "a", cpu: 1, mem: 1), Process(2, "b", cpu: 9, mem: 1));
            var dispatcher = Dispatcher(d => ProcessCliCommands.Register(d, processes.Object));

            var data = await OkAsync(dispatcher, "process.list", "{}");
            Assert.Equal(2, data[0].GetProperty("pid").GetInt32());
            Assert.Equal(3, data[2].GetProperty("pid").GetInt32());
            Assert.Equal(JsonValueKind.Null, data[2].GetProperty("cpu").ValueKind);

            var bad = await DispatchAsync(dispatcher, "process.list", """{"sort":"color"}""");
            Assert.Equal(CliErrorCodes.InvalidArguments, bad.Error!.Code);
        }

        [Fact]
        public async Task ProcessShow_ByNameReturnsEveryInstance_ByPathNarrows_UnknownIsNotFound()
        {
            var processes = ProcessService();
            processes.Setup(p => p.GetProcessesByNameAsync("game")).ReturnsAsync(new[]
            {
                Process(7, "game", 0, 0, @"C:\b\game.exe"),
                Process(3, "game", 0, 0, @"C:\a\game.exe"),
            });
            processes.Setup(p => p.GetProcessesByNameAsync("nothing")).ReturnsAsync(Array.Empty<ProcessModel>());
            var dispatcher = Dispatcher(d => ProcessCliCommands.Register(d, processes.Object));

            var all = await OkAsync(dispatcher, "process.show", """{"target":"game.exe"}""");
            Assert.Equal(new[] { 3, 7 }, all.EnumerateArray().Select(p => p.GetProperty("pid").GetInt32()));

            var one = await OkAsync(dispatcher, "process.show", """{"target":"game","path":"c:\\a\\GAME.exe"}""");
            Assert.Equal(3, Assert.Single(one.EnumerateArray()).GetProperty("pid").GetInt32());

            var missing = await DispatchAsync(dispatcher, "process.show", """{"target":"nothing"}""");
            Assert.Equal(CliErrorCodes.NotFound, missing.Error!.Code);
            Assert.Equal(CliExitCodes.NotFound, CliExitCodes.FromErrorCode(missing.Error.Code));

            var noTarget = await DispatchAsync(dispatcher, "process.show", "{}");
            Assert.Equal(CliErrorCodes.InvalidArguments, noTarget.Error!.Code);
        }

        [Fact]
        public async Task ProcessShow_ByPid()
        {
            var processes = ProcessService();
            processes.Setup(p => p.GetProcessByIdAsync(42)).ReturnsAsync(Process(42, "x", 0, 0));
            var dispatcher = Dispatcher(d => ProcessCliCommands.Register(d, processes.Object));

            var data = await OkAsync(dispatcher, "process.show", """{"target":"42"}""");

            Assert.Equal("x", data[0].GetProperty("name").GetString());
        }

        [Fact]
        public async Task TopologyShow_ListsCoresAndPresets()
        {
            var topology = new Mock<ICpuTopologyService>();
            topology.SetupGet(t => t.CurrentTopology).Returns(new CpuTopologyModel
            {
                CpuBrand = "Test CPU",
                LogicalCores =
                {
                    new CpuCoreModel { LogicalCoreId = 1, PhysicalCoreId = 0, CoreType = CpuCoreType.EfficiencyCore },
                    new CpuCoreModel { LogicalCoreId = 0, PhysicalCoreId = 0, CoreType = CpuCoreType.PerformanceCore },
                },
            });
            topology.Setup(t => t.GetAffinityPresets()).Returns(new[] { new CpuAffinityPreset { Name = "P-cores", AffinityMask = 1 } });
            var dispatcher = Dispatcher(d => TopologyCliCommands.Register(d, topology.Object, new Mock<ICoreMaskService>().Object));

            var data = await OkAsync(dispatcher, "topology.show", "{}");

            Assert.Equal("Test CPU", data.GetProperty("cpu").GetString());
            Assert.True(data.GetProperty("hybrid").GetBoolean());
            Assert.Equal("PerformanceCore", data.GetProperty("cores")[0].GetProperty("type").GetString());
            Assert.Equal("0x1", data.GetProperty("presets")[0].GetProperty("affinity").GetString());
        }

        [Fact]
        public async Task MaskShow_FindsByNameIgnoringCase_AndListsSelectedCores()
        {
            var mask = new CoreMask { Name = "Gaming" };
            foreach (var on in new[] { true, false, true })
            {
                mask.BoolMask.Add(on);
            }

            var masks = new Mock<ICoreMaskService>();
            masks.SetupGet(m => m.AvailableMasks).Returns(new System.Collections.ObjectModel.ObservableCollection<CoreMask> { mask });
            var dispatcher = Dispatcher(d => TopologyCliCommands.Register(d, new Mock<ICpuTopologyService>().Object, masks.Object));

            var list = await OkAsync(dispatcher, "mask.list", "{}");
            Assert.Equal(2, list[0].GetProperty("cores").GetInt32());

            var shown = await OkAsync(dispatcher, "mask.show", """{"mask":"gaming"}""");
            Assert.Equal(new[] { 0, 2 }, shown.GetProperty("cores").EnumerateArray().Select(c => c.GetInt32()));
            Assert.Equal("0x5", shown.GetProperty("affinity").GetString());

            var missing = await DispatchAsync(dispatcher, "mask.show", """{"mask":"nope"}""");
            Assert.Equal(CliErrorCodes.NotFound, missing.Error!.Code);
        }

        [Fact]
        public async Task RuleListAndShow_AssocListInMatchOrder()
        {
            var rules = new Mock<IPersistentProcessRuleStore>();
            rules.Setup(r => r.LoadAsync()).ReturnsAsync(new[]
            {
                new PersistentProcessRule { Id = "r1", Name = "CP2077", IsEnabled = true, ProcessName = "cyberpunk2077.exe", Priority = ProcessPriorityClass.High },
            });
            var associations = new Mock<IProcessPowerPlanAssociationService>();
            associations.Setup(a => a.GetAssociationsAsync()).ReturnsAsync(new[]
            {
                new ProcessPowerPlanAssociation { ExecutableName = "b.exe", Priority = 2, PowerPlanName = "Balanced" },
                new ProcessPowerPlanAssociation { ExecutableName = "a.exe", Priority = 1, PowerPlanName = "Ultimate", PowerModeGuid = "DED574B5-45A0-4F42-8737-46345C09C238" },
            });
            var dispatcher = Dispatcher(d => RuleCliCommands.Register(d, rules.Object, associations.Object));

            var list = await OkAsync(dispatcher, "rule.list", "{}");
            Assert.Equal("High", list[0].GetProperty("priority").GetString());
            Assert.Equal("cyberpunk2077.exe", list[0].GetProperty("process").GetString());

            var shown = await OkAsync(dispatcher, "rule.show", """{"rule":"cp2077"}""");
            Assert.Equal("r1", shown.GetProperty("id").GetString());
            Assert.Equal(CliErrorCodes.NotFound, (await DispatchAsync(dispatcher, "rule.show", """{"rule":"x"}""")).Error!.Code);

            var assoc = await OkAsync(dispatcher, "assoc.list", "{}");
            Assert.Equal("a.exe", assoc[0].GetProperty("executable").GetString());
            Assert.Equal("best-performance", assoc[0].GetProperty("powerMode").GetString());
        }

        [Fact]
        public async Task PowerPlanListActiveAndMonitorStatus()
        {
            var plans = new Mock<IPowerPlanService>();
            var balanced = new PowerPlanModel { Guid = "g1", Name = "Balanced", IsActive = true };
            plans.Setup(p => p.GetPowerPlansAsync()).ReturnsAsync(new System.Collections.ObjectModel.ObservableCollection<PowerPlanModel> { balanced });
            plans.Setup(p => p.GetActivePowerPlan()).ReturnsAsync(balanced);
            var associations = new Mock<IProcessPowerPlanAssociationService>();
            associations.SetupGet(a => a.Configuration).Returns(new ProcessMonitorConfiguration { DefaultPowerPlanName = "Power saver" });
            var monitor = new Mock<IProcessMonitorManagerService>();
            monitor.SetupGet(m => m.IsRunning).Returns(true);
            monitor.SetupGet(m => m.Status).Returns("Running");
            var dispatcher = Dispatcher(d => PowerPlanCliCommands.Register(d, plans.Object, associations.Object, monitor.Object, new Mock<ICpuTopologyProvider>().Object));

            Assert.True((await OkAsync(dispatcher, "powerplan.list", "{}"))[0].GetProperty("active").GetBoolean());
            var active = await OkAsync(dispatcher, "powerplan.active", "{}");
            Assert.Equal("Balanced", active.GetProperty("name").GetString());
            Assert.Equal("Power saver", active.GetProperty("defaultName").GetString());
            Assert.True((await OkAsync(dispatcher, "monitor.status", "{}")).GetProperty("running").GetBoolean());
        }

        [Fact]
        public async Task TweakList_CoversEveryTweak_AndGetAcceptsKebabOrEnumNames()
        {
            var tweaks = new Mock<ISystemTweaksService> { DefaultValue = DefaultValue.Mock }; // unset readers return an empty status
            tweaks.Setup(t => t.GetHagsStatusAsync()).ReturnsAsync(new TweakStatus { IsEnabled = true, IsAvailable = true });
            tweaks.Setup(t => t.GetCStatesStatusAsync()).ReturnsAsync(new TweakStatus { IsAvailable = true });
            var dispatcher = Dispatcher(d => TweakCliCommands.Register(d, tweaks.Object, new Mock<IGameSessionService>().Object, new Mock<IApplicationSettingsService>().Object, new Mock<IPowerPlanService>().Object));

            var list = await OkAsync(dispatcher, "tweak.list", "{}");
            Assert.Equal(Enum.GetValues<SystemTweak>().Length, list.GetArrayLength());
            Assert.Contains(list.EnumerateArray(), t => t.GetProperty("name").GetString() == "gpu-msi-mode");

            Assert.True((await OkAsync(dispatcher, "tweak.get", """{"name":"HAGS"}""")).GetProperty("enabled").GetBoolean());
            Assert.Equal("c-states", (await OkAsync(dispatcher, "tweak.get", """{"name":"c-states"}""")).GetProperty("name").GetString());
            Assert.Equal(CliErrorCodes.NotFound, (await DispatchAsync(dispatcher, "tweak.get", """{"name":"3"}""")).Error!.Code);
            Assert.Equal(CliErrorCodes.NotFound, (await DispatchAsync(dispatcher, "tweak.get", """{"name":"turbo"}""")).Error!.Code);
        }

        [Fact]
        public async Task GameBoostStatus_ReportsSettingsAndDecision()
        {
            var settings = new Mock<IApplicationSettingsService>();
            settings.SetupGet(s => s.Settings).Returns(new ApplicationSettingsModel { GameBoostEnabled = true });
            var session = new Mock<IGameSessionService>();
            session.Setup(s => s.GetDecisionAsync()).ReturnsAsync(GameBoostDecision.None);
            session.SetupGet(s => s.ActiveGameName).Returns("game.exe");
            var dispatcher = Dispatcher(d => TweakCliCommands.Register(d, new Mock<ISystemTweaksService>().Object, session.Object, settings.Object, new Mock<IPowerPlanService>().Object));

            var data = await OkAsync(dispatcher, "gameboost.status", "{}");

            Assert.True(data.GetProperty("enabled").GetBoolean());
            Assert.Equal("game.exe", data.GetProperty("activeGame").GetString());
            Assert.Equal("Unsupported", data.GetProperty("topology").GetString());
        }

        [Fact]
        public async Task LogShow_FiltersByLevelAndCount_AndRejectsBadArguments()
        {
            var logs = new Mock<IEnhancedLoggingService>();
            var now = DateTime.UtcNow;
            logs.Setup(l => l.GetRecentLogEntriesAsync(It.IsAny<int>())).ReturnsAsync(new List<LogEntry>
            {
                new() { Timestamp = now.AddMinutes(-3), Level = Microsoft.Extensions.Logging.LogLevel.Error, Message = "old error" },
                new() { Timestamp = now.AddMinutes(-2), Level = Microsoft.Extensions.Logging.LogLevel.Information, Message = "info" },
                new() { Timestamp = now.AddMinutes(-1), Level = Microsoft.Extensions.Logging.LogLevel.Warning, Message = "new warning" },
            });
            var dispatcher = Dispatcher(d => DiagnosticsCliCommands.Register(d, new Mock<IPerformanceMonitoringService>().Object, logs.Object, new Mock<IApplicationSettingsService>().Object, new Mock<IActivityAuditService>().Object));

            var data = await OkAsync(dispatcher, "log.show", """{"level":"warning","count":1}""");

            var row = Assert.Single(data.EnumerateArray());
            Assert.Equal("new warning", row.GetProperty("message").GetString());
            Assert.EndsWith("Z", row.GetProperty("time").GetString());
            Assert.Equal(CliErrorCodes.InvalidArguments, (await DispatchAsync(dispatcher, "log.show", """{"level":"loud"}""")).Error!.Code);
            Assert.Equal(CliErrorCodes.InvalidArguments, (await DispatchAsync(dispatcher, "log.show", """{"since":"2w"}""")).Error!.Code);
            Assert.Equal(CliErrorCodes.InvalidArguments, (await DispatchAsync(dispatcher, "log.show", """{"count":1001}""")).Error!.Code);
        }

        [Theory]
        [InlineData("45", 45)]
        [InlineData("30m", 30)]
        [InlineData("2H", 120)]
        [InlineData("1d", 1440)]
        public void ParseMinutes_AcceptsMinutesHoursDays(string text, int minutes) =>
            Assert.Equal(minutes, DiagnosticsCliCommands.ParseMinutes(text));

        [Fact]
        public async Task SettingsGet_AllOrOneKeyIgnoringCase()
        {
            var settings = new Mock<IApplicationSettingsService>();
            settings.SetupGet(s => s.Settings).Returns(new ApplicationSettingsModel { GameBoostEnabled = true });
            var dispatcher = Dispatcher(d => DiagnosticsCliCommands.Register(d, new Mock<IPerformanceMonitoringService>().Object, new Mock<IEnhancedLoggingService>().Object, settings.Object, new Mock<IActivityAuditService>().Object));

            var all = await OkAsync(dispatcher, "settings.get", "{}");
            Assert.True(all.GetProperty("gameBoostEnabled").GetBoolean());

            var one = await OkAsync(dispatcher, "settings.get", """{"key":"GAMEBOOSTENABLED"}""");
            Assert.True(Assert.Single(one.EnumerateObject()).Value.GetBoolean());

            Assert.Equal(CliErrorCodes.NotFound, (await DispatchAsync(dispatcher, "settings.get", """{"key":"nope"}""")).Error!.Code);
        }

        [Fact]
        public async Task PerfSnapshot_RoundsAndConvertsToMb()
        {
            var performance = new Mock<IPerformanceMonitoringService>();
            performance.Setup(p => p.GetSystemMetricsAsync(false)).ReturnsAsync(new SystemPerformanceMetrics
            {
                TotalCpuUsage = 12.345,
                TotalMemory = 16L * 1024 * 1024 * 1024,
                TopCpuProcess = new ProcessPerformanceInfo { ProcessId = 9, ProcessName = "game", CpuUsage = 30 },
            });
            var dispatcher = Dispatcher(d => DiagnosticsCliCommands.Register(d, performance.Object, new Mock<IEnhancedLoggingService>().Object, new Mock<IApplicationSettingsService>().Object, new Mock<IActivityAuditService>().Object));

            var data = await OkAsync(dispatcher, "perf.snapshot", "{}");

            Assert.Equal(12.3, data.GetProperty("cpu").GetDouble());
            Assert.Equal(16384, data.GetProperty("memoryTotalMb").GetDouble());
            Assert.Equal(9, data.GetProperty("topCpu").GetProperty("pid").GetInt32());
        }

        internal static CliCommandDispatcher Dispatcher(Action<CliCommandDispatcher> register)
        {
            var audit = new Mock<IActivityAuditService>();
            var dispatcher = new CliCommandDispatcher(audit.Object, NullLogger<CliCommandDispatcher>.Instance);
            register(dispatcher);
            return dispatcher;
        }

        internal static Task<CliResponse> DispatchAsync(CliCommandDispatcher dispatcher, string command, string args) =>
            dispatcher.DispatchAsync(new CliRequest(CliProtocol.Version, 1, command, JsonDocument.Parse(args).RootElement.Clone()), clientElevated: false, CancellationToken.None);

        internal static async Task<JsonElement> OkAsync(CliCommandDispatcher dispatcher, string command, string args)
        {
            var response = await DispatchAsync(dispatcher, command, args);
            Assert.True(response.Ok, response.Error?.Message);
            return response.Data;
        }

        private static Mock<IProcessService> ProcessService(params ProcessModel[] list)
        {
            var mock = new Mock<IProcessService>();
            mock.Setup(p => p.GetProcessesAsync()).ReturnsAsync(new System.Collections.ObjectModel.ObservableCollection<ProcessModel>(list));
            mock.Setup(p => p.RefreshProcessInfo(It.IsAny<ProcessModel>())).Returns(Task.CompletedTask);
            return mock;
        }

        private static ProcessModel Process(int pid, string name, double? cpu, long mem, string path = "") => new()
        {
            ProcessId = pid,
            Name = name,
            CpuUsage = cpu,
            MemoryUsage = mem,
            ExecutablePath = path,
            Priority = ProcessPriorityClass.High,
            ProcessorAffinity = 0xF,
        };
    }
}
