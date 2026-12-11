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

        private sealed class ProcessFixture
        {
            public ProcessFixture()
            {
                var process = new ProcessModel { ProcessId = Pid, Name = "testhost", Priority = ProcessPriorityClass.Normal, ProcessorAffinity = 0xF };
                this.Processes.Setup(p => p.GetProcessByIdAsync(Pid)).ReturnsAsync(process);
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
                    this.SettingsService.Object);
            }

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
