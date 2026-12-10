namespace ThreadPilot.Core.Tests
{
    using ThreadPilot.Models;
    using ThreadPilot.Services;

    public sealed class ProcessFilterServiceTests
    {
        [Theory]
        [InlineData("svchost")]
        [InlineData("svchost.exe")]
        [InlineData("csrss")]
        [InlineData("csrss.exe")]
        public void FilterAndSort_HidesSystemProcesses_WithOrWithoutExeSuffix(string processName)
        {
            var service = new ProcessFilterService();
            var processes = new[]
            {
                new ProcessModel { Name = processName, CpuUsage = 10 },
                new ProcessModel { Name = "UserApp", CpuUsage = 1 },
            };

            var result = service.FilterAndSort(processes, new ProcessFilterCriteria
            {
                HideSystemProcesses = true,
                SortMode = "Name",
            });

            var remaining = Assert.Single(result);
            Assert.Equal("UserApp", remaining.Name);
        }

        [Fact]
        public void FilterAndSort_KeepsUnavailableCpuVisibleWhenHidingIdle_AndSortsItLast()
        {
            var service = new ProcessFilterService();
            var unavailable = new ProcessModel { Name = "Unavailable" };
            var idle = new ProcessModel { Name = "Idle", CpuUsage = 0 };
            var active = new ProcessModel { Name = "Active", CpuUsage = 3 };

            var result = service.FilterAndSort(
                new[] { unavailable, idle, active },
                new ProcessFilterCriteria { HideIdleProcesses = true, SortMode = "CpuUsage" });

            Assert.Equal(new[] { "Active", "Unavailable" }, result.Select(process => process.Name));
        }
    }
}
