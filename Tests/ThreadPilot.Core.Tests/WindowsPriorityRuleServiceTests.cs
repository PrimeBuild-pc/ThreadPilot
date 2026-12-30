namespace ThreadPilot.Core.Tests
{
    using System.Collections.Generic;
    using System.Diagnostics;
    using ThreadPilot.Models;
    using ThreadPilot.Services;

    public sealed class WindowsPriorityRuleServiceTests
    {
        private const string Exe = "tp-test-game.exe";
        private const string Cpu = "CpuPriorityClass";
        private const string Io = "IoPriority";

        [Theory]
        [InlineData(ProcessPriorityClass.Idle, 1)]
        [InlineData(ProcessPriorityClass.Normal, 2)]
        [InlineData(ProcessPriorityClass.High, 3)]
        [InlineData(ProcessPriorityClass.BelowNormal, 5)]
        [InlineData(ProcessPriorityClass.AboveNormal, 6)]
        public void Reconcile_WritesThePerfOptionsNumber(ProcessPriorityClass priority, int expected)
        {
            var registry = new FakeRegistry();

            WindowsPriorityRuleService.Reconcile([Rule(priority: priority)], registry);

            Assert.Equal(expected.ToString(), registry.Values[(Exe, Cpu)]);
            Assert.False(registry.Values.ContainsKey((Exe, Io)));
        }

        [Theory]
        [InlineData(ProcessPriorityClass.RealTime, ProcessIoPriority.High)]
        [InlineData(null, null)]
        public void Refusal_RejectsWhatWindowsCannotApply(ProcessPriorityClass? priority, ProcessIoPriority? io)
        {
            var rule = Rule(priority: priority, io: io);

            Assert.NotNull(WindowsPriorityRulePolicy.Refusal(rule, [rule]));
        }

        [Theory]
        [InlineData("lsass")]
        [InlineData("svchost.exe")]
        [InlineData("notepad")]
        [InlineData("..\\game")]
        public void Refusal_RejectsProtectedSystemAndInvalidNames(string name)
        {
            var rule = Rule() with { ProcessName = name };

            Assert.NotNull(WindowsPriorityRulePolicy.Refusal(rule, [rule]));
        }

        [Fact]
        public void Refusal_RejectsAllGamesAndConflictingRules()
        {
            var first = Rule();
            var second = Rule(priority: ProcessPriorityClass.Idle) with { Id = "second" };

            Assert.Null(WindowsPriorityRulePolicy.Refusal(first, [first]));
            Assert.NotNull(WindowsPriorityRulePolicy.Refusal(first, [first, second]));
            Assert.NotNull(WindowsPriorityRulePolicy.Refusal(first with { AppliesToAllGames = true }, []));
        }

        [Theory]
        [InlineData(false, true)]
        [InlineData(true, false)]
        public void Reconcile_RemovesValuesAndCreatedKeysWhenRuleOrOptionIsOff(bool enabled, bool optedIn)
        {
            var registry = new FakeRegistry();
            WindowsPriorityRuleService.Reconcile([Rule(io: ProcessIoPriority.Low)], registry);

            WindowsPriorityRuleService.Reconcile([Rule(io: ProcessIoPriority.Low) with { IsEnabled = enabled, ApplyPriorityViaWindows = optedIn }], registry);

            Assert.Empty(registry.Values);
            Assert.Empty(registry.Marks);
            Assert.Equal((true, true), registry.DeletedKeys[Exe]);
        }

        [Fact]
        public void Reconcile_NeverOverwritesOrRemovesAForeignValue()
        {
            var registry = new FakeRegistry();
            registry.Values[(Exe, Cpu)] = "1";
            registry.ExistingKeys.Add(Exe);

            var outcomes = WindowsPriorityRuleService.Reconcile([Rule(io: ProcessIoPriority.Low)], registry);
            WindowsPriorityRuleService.Reconcile([], registry);

            Assert.Contains(outcomes, outcome => outcome.Problem);
            Assert.Equal("1", registry.Values[(Exe, Cpu)]);
            Assert.False(registry.Values.ContainsKey((Exe, Io)));
            Assert.Equal((false, false), registry.DeletedKeys[Exe]);
        }

        [Fact]
        public void RemoveAll_UndoesEveryOwnedValue()
        {
            var registry = new FakeRegistry();
            WindowsPriorityRuleService.Reconcile([Rule(io: ProcessIoPriority.VeryLow)], registry);
            var residuals = new List<string>();
            var failures = new List<string>();

            WindowsPriorityRuleService.RemoveAll(residuals, failures, registry);

            Assert.Empty(registry.Values);
            Assert.Empty(registry.Marks);
            Assert.Empty(failures);
        }

        [Fact]
        public async Task Toggle_SetsAndRemovesItsOwnValue()
        {
            var registry = new FakeRegistry();
            var service = new ProcessService { PriorityRegistry = registry };

            Assert.True(await service.SetRegistryPriorityAsync(Game(), enable: true, ProcessPriorityClass.High));
            Assert.Equal("3", registry.Values[(Exe, Cpu)]);

            Assert.True(await service.SetRegistryPriorityAsync(Game(), enable: false, ProcessPriorityClass.High));
            Assert.Empty(registry.Values);
            Assert.Empty(registry.Marks);
        }

        [Theory]
        [InlineData(true, "1")]
        [InlineData(true, "3")]
        [InlineData(false, "1")]
        public async Task Toggle_NeverOverwritesOrRemovesAForeignValue(bool enable, string foreign)
        {
            var registry = new FakeRegistry();
            registry.Values[(Exe, Cpu)] = foreign;
            var service = new ProcessService { PriorityRegistry = registry };

            await Assert.ThrowsAsync<InvalidOperationException>(
                () => service.SetRegistryPriorityAsync(Game(), enable, ProcessPriorityClass.High));

            Assert.Equal(foreign, registry.Values[(Exe, Cpu)]);
        }

        [Theory]
        [InlineData(true)]
        [InlineData(false)]
        public void Toggle_LeavesAValueASavedRuleManages(bool enable)
        {
            var registry = new FakeRegistry();
            WindowsPriorityRuleService.Reconcile([Rule()], registry);

            Assert.NotNull(WindowsPriorityRuleService.SetToggle(registry, Game().ExecutablePath, enable, 1));

            Assert.Equal("3", registry.Values[(Exe, Cpu)]);
        }

        [Theory]
        [InlineData(@"C:\Games\svchost.exe")]
        [InlineData(@"C:\Games\notepad.exe")]
        [InlineData(@"C:\Games\game.com")]
        public void Toggle_RefusesProtectedSystemAndNonExecutables(string path)
        {
            var registry = new FakeRegistry();

            Assert.NotNull(WindowsPriorityRuleService.SetToggle(registry, path, enable: true, 3));

            Assert.Empty(registry.Values);
        }

        private static ProcessModel Game() => new() { ProcessId = 1234, Name = Exe, ExecutablePath = @"C:\Games\" + Exe };

        private static PersistentProcessRule Rule(ProcessPriorityClass? priority = ProcessPriorityClass.High, ProcessIoPriority? io = null) => new()
        {
            Id = "rule",
            ProcessName = "tp-test-game",
            IsEnabled = true,
            ApplyPriorityViaWindows = true,
            Priority = priority,
            ApplyPriorityOnStart = priority != null,
            IoPriority = io,
            ApplyIoPriorityOnStart = io != null,
        };

        private sealed class FakeRegistry : IWindowsPriorityRegistry
        {
            private readonly HashSet<(string, string)> written = [];

            public Dictionary<(string, string), string> Values { get; } = [];

            public Dictionary<string, WindowsPriorityMark> Marks { get; } = [];

            public HashSet<string> ExistingKeys { get; } = [];

            public Dictionary<string, (bool Image, bool Options)> DeletedKeys { get; } = [];

            public string? Read(string exe, string valueName) => this.Values.GetValueOrDefault((exe, valueName));

            public bool IsOwned(string exe, string valueName) => this.written.Contains((exe, valueName));

            public bool ImageKeyExists(string exe) => this.ExistingKeys.Contains(exe);

            public bool OptionsKeyExists(string exe) => this.ExistingKeys.Contains(exe);

            public void Write(string exe, string valueName, int value)
            {
                this.Values[(exe, valueName)] = value.ToString();
                this.written.Add((exe, valueName));
            }

            public void Restore(string exe, string valueName, List<string> residuals, List<string> failures)
            {
                if (this.written.Remove((exe, valueName)))
                {
                    this.Values.Remove((exe, valueName));
                }
            }

            public void DeleteEmptyKeys(string exe, bool image, bool options) => this.DeletedKeys[exe] = (image, options);

            public IReadOnlyDictionary<string, WindowsPriorityMark> LoadMarks() => new Dictionary<string, WindowsPriorityMark>(this.Marks);

            public void SaveMark(string exe, WindowsPriorityMark? mark)
            {
                if (mark == null)
                {
                    this.Marks.Remove(exe);
                }
                else
                {
                    this.Marks[exe] = mark;
                }
            }
        }
    }
}
