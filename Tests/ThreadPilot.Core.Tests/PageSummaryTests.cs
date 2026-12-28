namespace ThreadPilot.Core.Tests
{
    using Microsoft.Extensions.Logging.Abstractions;
    using Moq;
    using ThreadPilot.Models;
    using ThreadPilot.Services;
    using ThreadPilot.ViewModels;

    public sealed class PageSummaryTests
    {
        [Theory]
        [InlineData(16, 8, 1, "Cores: 8 · Threads: 16 · SMT on")]
        [InlineData(8, 8, 1, "Cores: 8 · Threads: 8 · SMT off")]
        [InlineData(32, 24, 1, "Cores: 24 · Threads: 32 · SMT on")] // hybrid: 8 SMT P-cores and 16 E-cores
        [InlineData(16, 16, 0, "")] // Windows gave no core layout
        public void CpuSummary_ShowsOnlyWhatWindowsReported(int threads, int cores, int packages, string expected)
        {
            var topology = CpuTopologySnapshot.Create(
                [],
                signature: new CpuTopologySignature
                {
                    LogicalProcessorCount = threads,
                    PhysicalCoreCount = cores,
                    PackageCount = packages,
                });

            Assert.Equal(expected, MainWindowViewModel.CpuSummaryText(topology));
        }

        [Fact]
        public void PowerPlanSummary_NamesTheActivePlan()
        {
            var viewModel = new PowerPlanViewModel(NullLogger<PowerPlanViewModel>.Instance, new Mock<IPowerPlanService>().Object);
            Assert.Equal("Switch the active Windows plan or import .pow files.", viewModel.PageSummary);

            var balanced = new PowerPlanModel { Name = "Balanced", IsActive = true };
            viewModel.PowerPlans = [balanced, new PowerPlanModel { Name = "High performance" }];
            viewModel.ActivePowerPlan = balanced;

            Assert.Equal("Active: Balanced · Plans: 2", viewModel.PageSummary);
        }

        [Fact]
        public void TweakSummary_CountsOnlySettingsWithASuggestionThatWereRead()
        {
            var viewModel = new SystemTweaksViewModel(
                new Mock<ISystemTweaksService>().Object,
                new Mock<INotificationService>().Object,
                new Mock<ILocalizationService>().Object,
                NullLogger<SystemTweaksViewModel>.Instance);
            Assert.Equal("Windows settings that affect performance.", viewModel.PageSummary);
            var changes = new List<string?>();
            viewModel.PropertyChanged += (_, e) => changes.Add(e.PropertyName);

            var suggested = viewModel.TweakItems.Where(item => SystemTweakActions.Suggested(item.TweakType) != null).Take(2).ToList();
            foreach (var (item, matches) in suggested.Zip([true, false]))
            {
                item.IsEnabled = SystemTweakActions.Suggested(item.TweakType)!.Value == matches;
                item.IsAvailable = true;
                item.StatusText = "read";
            }

            Assert.Equal("As suggested: 1 of 2", viewModel.PageSummary);
            Assert.Contains(nameof(SystemTweaksViewModel.PageSummary), changes);
        }
    }
}
