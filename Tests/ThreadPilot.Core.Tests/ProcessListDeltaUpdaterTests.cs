namespace ThreadPilot.Core.Tests
{
    using System.Collections.ObjectModel;
    using System.Diagnostics;
    using ThreadPilot.Models;
    using ThreadPilot.Services;

    public sealed class ProcessListDeltaUpdaterTests
    {
        [Theory]
        [InlineData("ABCDE", "ABCDE")]
        [InlineData("ABCDE", "EDCBA")]
        [InlineData("ABCDE", "BXDAY")]
        [InlineData("", "ABC")]
        [InlineData("ABC", "")]
        [InlineData("ABCD", "CAB")]
        public void SyncInPlace_ReachesTheDesiredOrder_KeepingTheSameInstances(string before, string after)
        {
            var pool = "ABCDEXY".ToDictionary(letter => letter, letter => new ProcessModel { ProcessId = letter, Name = letter.ToString() });
            var target = new ObservableCollection<ProcessModel>(before.Select(letter => pool[letter]));
            var resets = 0;
            target.CollectionChanged += (_, e) => resets += e.Action == System.Collections.Specialized.NotifyCollectionChangedAction.Reset ? 1 : 0;

            ProcessListDeltaUpdater.SyncInPlace(target, after.Select(letter => pool[letter]).ToList());

            Assert.Equal(after.Select(letter => pool[letter]), target);
            Assert.Equal(0, resets);
        }

        [Fact]
        public void SyncInPlace_UnchangedOrder_RaisesNoChange()
        {
            var items = Enumerable.Range(1, 5).Select(pid => new ProcessModel { ProcessId = pid }).ToList();
            var target = new ObservableCollection<ProcessModel>(items);
            var changes = 0;
            target.CollectionChanged += (_, _) => changes++;

            ProcessListDeltaUpdater.SyncInPlace(target, items);

            Assert.Equal(0, changes);
        }

        [Fact]
        public void ApplyDelta_PreservesExistingInstancesAndUpdatesProperties()
        {
            var existing = new ProcessModel
            {
                ProcessId = 42,
                Name = "ThreadPilot",
                CpuUsage = 1,
                MemoryUsage = 100,
                Priority = ProcessPriorityClass.Normal,
                ProcessorAffinity = 1,
            };
            var processes = new ObservableCollection<ProcessModel> { existing };
            var snapshot = new[]
            {
                new ProcessModel
                {
                    ProcessId = 42,
                    Name = "ThreadPilot",
                    CpuUsage = 7,
                    MemoryUsage = 500,
                    Priority = ProcessPriorityClass.High,
                    ProcessorAffinity = 3,
                    HasVisibleWindow = true,
                    IsForeground = true,
                    Classification = ProcessClassification.ForegroundApp,
                    MainWindowTitle = "ThreadPilot - Processes",
                },
            };

            var result = ProcessListDeltaUpdater.ApplyDelta(processes, snapshot, 42);

            Assert.Same(existing, processes[0]);
            Assert.Same(existing, result.SelectedProcess);
            Assert.False(result.SelectedProcessTerminated);
            Assert.Equal(7, existing.CpuUsage);
            Assert.Equal(500, existing.MemoryUsage);
            Assert.Equal(ProcessPriorityClass.High, existing.Priority);
            Assert.Equal(3, existing.ProcessorAffinity);
            Assert.True(existing.HasVisibleWindow);
            Assert.True(existing.IsForeground);
            Assert.Equal(ProcessClassification.ForegroundApp, existing.Classification);
            Assert.Equal("ThreadPilot - Processes", existing.MainWindowTitle);
        }

        [Fact]
        public void ApplyDelta_AddsNewProcessesAndRemovesDeadProcesses()
        {
            var removed = new ProcessModel { ProcessId = 10, Name = "Dead" };
            var kept = new ProcessModel { ProcessId = 20, Name = "Kept" };
            var processes = new ObservableCollection<ProcessModel> { removed, kept };
            var snapshot = new[]
            {
                new ProcessModel { ProcessId = 20, Name = "Kept" },
                new ProcessModel { ProcessId = 30, Name = "New" },
            };

            var result = ProcessListDeltaUpdater.ApplyDelta(processes, snapshot, 20);

            Assert.Equal(2, processes.Count);
            Assert.DoesNotContain(processes, p => p.ProcessId == 10);
            Assert.Contains(processes, p => p.ProcessId == 30);
            Assert.Same(kept, result.SelectedProcess);
            Assert.False(result.SelectedProcessTerminated);
        }

        [Fact]
        public void ApplyDelta_ReportsTerminatedSelection()
        {
            var selected = new ProcessModel { ProcessId = 10, Name = "Dead" };
            var processes = new ObservableCollection<ProcessModel> { selected };

            var result = ProcessListDeltaUpdater.ApplyDelta(processes, Array.Empty<ProcessModel>(), 10);

            Assert.Empty(processes);
            Assert.Null(result.SelectedProcess);
            Assert.True(result.SelectedProcessTerminated);
        }

        [Fact]
        public void ApplyDelta_WhenSnapshotContainsDuplicatePid_UsesLatestSnapshot()
        {
            var existing = new ProcessModel { ProcessId = 42, Name = "Game" };
            var processes = new ObservableCollection<ProcessModel> { existing };
            var snapshot = new[]
            {
                new ProcessModel { ProcessId = 42, Name = "Game", CpuUsage = 1, MemoryUsage = 1 },
                new ProcessModel { ProcessId = 42, Name = "Game", CpuUsage = 9, MemoryUsage = 9 },
            };

            var result = ProcessListDeltaUpdater.ApplyDelta(processes, snapshot, 42);

            Assert.Single(processes);
            Assert.Same(existing, processes[0]);
            Assert.Same(existing, result.SelectedProcess);
            Assert.Equal(9, existing.MemoryUsage);
            Assert.Equal(9, existing.CpuUsage);
        }

        [Fact]
        public void ApplyDelta_WhenPidIsReused_ReplacesThePreviousProcessInstance()
        {
            var previousStart = new DateTime(2026, 12, 1, 0, 0, 0, DateTimeKind.Utc);
            var existing = new ProcessModel { ProcessId = 42, Name = "Game", StartTimeUtc = previousStart, CpuUsage = 25 };
            var processes = new ObservableCollection<ProcessModel> { existing };
            var replacement = new ProcessModel
            {
                ProcessId = 42,
                Name = "ReusedPidProcess",
                StartTimeUtc = previousStart.AddMinutes(1),
            };

            var result = ProcessListDeltaUpdater.ApplyDelta(processes, new[] { replacement }, 42);

            Assert.Same(replacement, processes[0]);
            Assert.Null(result.SelectedProcess);
            Assert.True(result.SelectedProcessTerminated);
            Assert.Null(processes[0].CpuUsage);
        }

        [Fact]
        public void ApplyDelta_WhenStartTimesMatch_PreservesInstanceWhenNameChanges()
        {
            var startTime = new DateTime(2026, 12, 1, 0, 0, 0, DateTimeKind.Utc);
            var existing = new ProcessModel { ProcessId = 42, Name = "OldName", StartTimeUtc = startTime };
            var processes = new ObservableCollection<ProcessModel> { existing };
            var incoming = new ProcessModel { ProcessId = 42, Name = "NewName", StartTimeUtc = startTime };

            var result = ProcessListDeltaUpdater.ApplyDelta(processes, new[] { incoming }, 42);

            Assert.Same(existing, processes[0]);
            Assert.Same(existing, result.SelectedProcess);
            Assert.Equal("NewName", existing.Name);
        }

        [Theory]
        [InlineData(true, false, "Game", true)]
        [InlineData(false, true, "Game", true)]
        [InlineData(true, false, "Unrelated", false)]
        [InlineData(false, true, "Unrelated", false)]
        public void ApplyDelta_WhenEitherStartTimeIsMissing_FallsBackToName(
            bool existingHasStartTime,
            bool incomingHasStartTime,
            string incomingName,
            bool expectSameInstance)
        {
            var startTime = new DateTime(2026, 12, 1, 0, 0, 0, DateTimeKind.Utc);
            var existing = new ProcessModel
            {
                ProcessId = 42,
                Name = "Game",
                StartTimeUtc = existingHasStartTime ? startTime : null,
            };
            var processes = new ObservableCollection<ProcessModel> { existing };
            var incoming = new ProcessModel
            {
                ProcessId = 42,
                Name = incomingName,
                StartTimeUtc = incomingHasStartTime ? startTime.AddMinutes(1) : null,
            };

            var result = ProcessListDeltaUpdater.ApplyDelta(processes, new[] { incoming }, 42);

            Assert.Same(expectSameInstance ? existing : incoming, processes[0]);
            Assert.Same(expectSameInstance ? existing : null, result.SelectedProcess);
            Assert.Equal(!expectSameInstance, result.SelectedProcessTerminated);
        }

        [Fact]
        public void ApplyDelta_WhenCpuMeasurementIsUnavailable_ClearsPreviousUsage()
        {
            var existing = new ProcessModel { ProcessId = 42, Name = "Game", CpuUsage = 15 };
            var processes = new ObservableCollection<ProcessModel> { existing };
            var incoming = new ProcessModel { ProcessId = 42, Name = "Game" };

            ProcessListDeltaUpdater.ApplyDelta(processes, new[] { incoming }, 42);

            Assert.Same(existing, processes[0]);
            Assert.Null(existing.CpuUsage);
        }

        [Fact]
        public void ApplyDelta_PreservesSelectionDuringAddRemoveChurn()
        {
            var selected = new ProcessModel { ProcessId = 20, Name = "Selected" };
            var processes = new ObservableCollection<ProcessModel>
            {
                new() { ProcessId = 10, Name = "Removed" },
                selected,
            };

            var snapshot = new[]
            {
                new ProcessModel { ProcessId = 20, Name = "Selected", CpuUsage = 5 },
                new ProcessModel { ProcessId = 30, Name = "Added" },
            };

            var result = ProcessListDeltaUpdater.ApplyDelta(processes, snapshot, 20);

            Assert.Equal(2, processes.Count);
            Assert.Same(selected, result.SelectedProcess);
            Assert.False(result.SelectedProcessTerminated);
            Assert.DoesNotContain(processes, process => process.ProcessId == 10);
            Assert.Contains(processes, process => process.ProcessId == 30);
        }
    }
}
