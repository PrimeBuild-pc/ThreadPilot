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
        static CliReadCommandTests() => ProcessCliCommands.CpuSampleDelay = TimeSpan.Zero;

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
            var processes = ProcessService(Process(1, "a", cpu: 1, mem: 1), Process(2, "b", cpu: 9, mem: 1));
            var dispatcher = Dispatcher(d => ProcessCliCommands.Register(d, processes.Object));

            var data = await OkAsync(dispatcher, "process.list", "{}");
            Assert.Equal(2, data[0].GetProperty("pid").GetInt32());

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

        private static ProcessModel Process(int pid, string name, double cpu, long mem, string path = "") => new()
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
