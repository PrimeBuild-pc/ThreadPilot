namespace ThreadPilot.Core.Tests
{
    using System;
    using System.Collections.Generic;
    using System.Diagnostics;
    using System.IO;
    using System.Threading.Tasks;
    using Microsoft.Extensions.Logging.Abstractions;
    using Moq;
    using ThreadPilot.Models;
    using ThreadPilot.Services;
    using ThreadPilot.ViewModels;

    public sealed class CaptureContextTests : IDisposable
    {
        private const string Csv = "Application,ProcessID,SwapChainAddress,msBetweenPresents\r\ngame.exe,1,0x1,10\r\n";
        private readonly string folder = Directory.CreateTempSubdirectory().FullName;

        public void Dispose() => Directory.Delete(this.folder, true);

        [Fact]
        public async Task TwoGuidedCaptures_RestoreTheirOwnContext_AndShowChangedRuleAndPlan()
        {
            var process = new ProcessModel
            {
                ProcessId = 1,
                Name = "game",
                ExecutablePath = @"C:\Users\someone\Games\game.exe",
                Priority = ProcessPriorityClass.High,
                ProcessorAffinity = 0b1111,
            };
            var processes = new Mock<IProcessService>();
            processes.Setup(x => x.GetProcessByIdAsync(1)).ReturnsAsync(process);
            processes.Setup(x => x.GetCpuAssignmentLogicalProcessorIndexesAsync(process, CpuAssignmentMode.CpuSets))
                .ReturnsAsync(new List<int> { 0, 1 });
            var plan = new PowerPlanModel { Guid = "a", Name = "Balanced" };
            var plans = new Mock<IPowerPlanService>();
            plans.Setup(x => x.GetActivePowerPlan()).ReturnsAsync(() => plan);
            var rule = new PersistentProcessRule
            {
                Name = @"Play D:\Mods\x\game.exe",
                IsEnabled = true,
                ProcessName = "game",
                Priority = ProcessPriorityClass.High,
                ApplyPriorityOnStart = true,
            };
            var rules = new Mock<IPersistentProcessRuleStore>();
            rules.Setup(x => x.LoadAsync()).ReturnsAsync(() => new[] { rule });
            var audit = new ActivityAuditService(NullLogger<ActivityAuditService>.Instance);
            var vm = new PerformanceViewModel(
                Mock.Of<IPerformanceMonitoringService>(), processes.Object, Mock.Of<IProcessPowerPlanAssociationService>(),
                plans.Object, Mock.Of<IProcessMonitorManagerService>(), Mock.Of<ISystemTweaksService>(),
                NullLogger<PerformanceViewModel>.Instance, activityAuditService: audit,
                ruleStore: rules.Object, ruleMatcher: new PersistentProcessRuleMatcher());

            var first = await this.CaptureAsync(vm, "a.csv", Csv, () => Task.CompletedTask);
            rule = rule with { Priority = ProcessPriorityClass.AboveNormal };
            var second = await this.CaptureAsync(vm, "b.csv", Csv + "game.exe,1,0x1,20\r\n", async () =>
            {
                await audit.LogUserActionAsync("ProcessPriorityChanged", @"C:\Users\someone\Games\game.exe");
                plan = new PowerPlanModel { Guid = "b", Name = "Ultimate" };
            });

            var a = CaptureContext.Read(first.Path, first.Id);
            var b = CaptureContext.Read(second.Path, second.Id);
            Assert.Null(a.Problem);
            Assert.Null(b.Problem);
            Assert.Equal("High", a.Context!.Priority);
            Assert.Equal("0-3", a.Context.Affinity);
            Assert.Equal("0-1", a.Context.CpuSets);
            Assert.Equal(new[] { "Play game.exe · Priority=High" }, a.Context.Rules);
            Assert.Equal(new[] { "Play game.exe · Priority=AboveNormal" }, b.Context!.Rules);
            Assert.Equal("Balanced", a.Context.PowerPlan);
            Assert.Empty(a.Context.Changes!);
            Assert.Equal(2, b.Context.Changes!.Length);
            Assert.Contains("game.exe", b.Context.Changes[0]);
            Assert.Equal("Balanced → Ultimate", b.Context.Changes[1]);
            Assert.DoesNotContain("someone", File.ReadAllText(CaptureContext.PathFor(second.Path)));
            Assert.DoesNotContain("someone", await vm.GetCaptureContextAsync());
            Assert.Equal(Csv, File.ReadAllText(first.Path));
        }

        [Fact]
        public void CsvWithoutContext_StillHasMetrics()
        {
            var path = this.Write("plain.csv", Csv);

            var capture = Assert.Single(PresentMonCsv.Read(path, default));

            Assert.Equal((null, "CaptureComparison_ContextMissing"), CaptureContext.Read(path, capture.Capture));
        }

        [Theory]
        [InlineData("{ not json", "CaptureComparison_ContextInvalid")]
        [InlineData("null", "CaptureComparison_ContextInvalid")]
        [InlineData("""{"Version":"1"}""", "CaptureComparison_ContextInvalid")]
        [InlineData("""{"Version":1,"Rules":5}""", "CaptureComparison_ContextInvalid")]
        [InlineData("""{"Version":2}""", "CaptureComparison_ContextUnsupported")]
        [InlineData("""{"Version":1,"Capture":"00000000-0000-0000-0000-000000000001"}""", "CaptureComparison_ContextMismatch")]
        public void BadContextFile_IsReportedAndMetricsStillRead(string json, string problem)
        {
            var path = this.Write("bad.csv", Csv);
            File.WriteAllText(CaptureContext.PathFor(path), json);

            var capture = Assert.Single(PresentMonCsv.Read(path, default));

            Assert.Equal((null, problem), CaptureContext.Read(path, capture.Capture));
        }

        [Fact]
        public void MissingFields_ReadAsUnavailable()
        {
            var path = this.Write("partial.csv", Csv);
            var id = PresentMonCsv.Read(path, default)[0].Capture;
            File.WriteAllText(CaptureContext.PathFor(path), $$"""{"Version":1,"Capture":"{{id}}","PowerPlan":"Balanced"}""");

            var (context, problem) = CaptureContext.Read(path, id);

            Assert.Null(problem);
            Assert.Equal("Balanced", context!.PowerPlan);
            Assert.Null(context.Priority);
            Assert.Null(context.Rules);
        }

        [Fact]
        public async Task FailedMetadataWrite_LeavesCsvUsable()
        {
            var path = this.Write("kept.csv", Csv);
            Directory.CreateDirectory(CaptureContext.PathFor(path));

            Assert.False(await CaptureContext.TryWriteAsync(path, new CaptureContext()));

            Assert.Equal(Csv, File.ReadAllText(path));
            Assert.Single(PresentMonCsv.Read(path, default));
        }

        [Theory]
        [InlineData(@"Applied to C:\Program Files\My Game\game.exe", "Applied to game.exe")]
        [InlineData(@"Folder C:\Users\Mario Rossi", "Folder ~")]
        [InlineData("C:/Users/mario/a/b.exe", "b.exe")]
        [InlineData(@"\\server\share\mario\tool.exe", "tool.exe")]
        [InlineData("See https://example.com/a at 10:30", "See https://example.com/a at 10:30")]
        public void WithoutPaths_KeepsOnlyFileNames(string text, string expected) =>
            Assert.Equal(expected, CaptureContext.WithoutPaths(text));

        private async Task<(string Path, Guid Id)> CaptureAsync(PerformanceViewModel vm, string name, string csv, Func<Task> during)
        {
            var context = await vm.StartCaptureContextAsync(1);
            await during();
            var path = this.Write(name, csv);
            var id = PresentMonCsv.Read(path, default)[0].Capture;
            using (var stream = File.OpenRead(path))
            {
                Assert.Equal(id, CaptureContext.CaptureId(stream));
            }

            Assert.True(await CaptureContext.TryWriteAsync(path, await vm.EndCaptureContextAsync(context, id)));
            return (path, id);
        }

        private string Write(string name, string text)
        {
            var path = Path.Combine(this.folder, name);
            File.WriteAllText(path, text);
            return path;
        }
    }
}
