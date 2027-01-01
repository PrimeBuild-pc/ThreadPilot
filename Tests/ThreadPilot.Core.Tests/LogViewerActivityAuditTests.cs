namespace ThreadPilot.Core.Tests
{
    using System.Globalization;
    using System.IO;
    using CommunityToolkit.Mvvm.Input;
    using Microsoft.Extensions.Logging;
    using Microsoft.Extensions.Logging.Abstractions;
    using Moq;
    using ThreadPilot.Models;
    using ThreadPilot.Services;
    using ThreadPilot.ViewModels;
    using ThreadPilot.Views;

    public sealed class LogViewerActivityAuditTests
    {
        [Fact]
        public async Task InitializeAsync_LoadsVisibleThreadPilotActivityEntries()
        {
            var audit = new ActivityAuditService(NullLogger<ActivityAuditService>.Instance);
            await audit.LogSuccessAsync("Power Plans", "Applied power plan Gaming", "Guid: game");
            var viewModel = CreateViewModel(audit);

            await viewModel.InitializeAsync();

            var entry = Assert.Single(viewModel.LogEntries);
            Assert.Equal("Power Plans", entry.Category);
            Assert.Equal("Applied power plan Gaming", entry.Message);
            Assert.Equal(LogLevel.Information, entry.Level);
            Assert.Equal("Guid: game", entry.Details);
        }

        [Fact]
        public async Task ActivityEntryAdded_UpdatesOnlyWhileViewerIsActive()
        {
            var audit = new ActivityAuditService(NullLogger<ActivityAuditService>.Instance);
            var viewModel = CreateViewModel(audit);

            await audit.LogInfoAsync("Process", "Hidden entry");
            Assert.Empty(viewModel.LogEntries);

            await viewModel.SetActiveAsync(true);
            await audit.LogInfoAsync("Process", "Visible entry");

            Assert.Equal(2, viewModel.LogEntries.Count);
            Assert.Equal("Visible entry", viewModel.LogEntries[0].Message);

            await viewModel.SetActiveAsync(false);
            await audit.LogInfoAsync("Process", "Another hidden entry");
            Assert.Equal(2, viewModel.LogEntries.Count);
        }

        [Fact]
        public async Task ClearLogsCommand_ClearsOnlyVisibleActivityDisplayWithoutAddingNoise()
        {
            var audit = new ActivityAuditService(NullLogger<ActivityAuditService>.Instance);
            await audit.LogSuccessAsync("Power Plans", "Applied power plan Gaming");
            var viewModel = CreateViewModel(audit);
            await viewModel.InitializeAsync();

            await ((IAsyncRelayCommand)viewModel.ClearLogsCommand).ExecuteAsync(null);

            Assert.Empty(viewModel.LogEntries);
            Assert.Single(await audit.GetEntriesAsync());
        }

        [Theory]
        [InlineData(1, 1)] // still on the day the app started: it moves on with the calendar
        [InlineData(3, 0)] // an earlier day the user picked: it stays
        public async Task EndDate_FollowsTheCalendarUnlessTheUserPickedAnotherDay(int toDateDaysAgo, int visibleEntries)
        {
            var audit = new ActivityAuditService(NullLogger<ActivityAuditService>.Instance);
            await audit.LogInfoAsync("Process", "Entry of today");
            var viewModel = CreateViewModel(audit);
            viewModel.ToDate = DateTime.Today.AddDays(-toDateDaysAgo);
            typeof(LogViewerViewModel).GetField("today", System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Instance)!
                .SetValue(viewModel, DateTime.Today.AddDays(-1));

            await viewModel.SetActiveAsync(true);

            Assert.Equal(visibleEntries, viewModel.LogEntries.Count);
        }

        [Fact]
        public async Task ActivityEntryAdded_OutsideTheChosenDates_IsNotShown()
        {
            var audit = new ActivityAuditService(NullLogger<ActivityAuditService>.Instance);
            var viewModel = CreateViewModel(audit);
            await viewModel.SetActiveAsync(true);
            viewModel.ToDate = DateTime.Today.AddDays(-1);

            await audit.LogInfoAsync("Process", "Entry of today");

            Assert.Empty(viewModel.LogEntries);
        }

        [Fact]
        public async Task ChangingADate_FiltersAtOnceLikeTheOtherFilters()
        {
            var audit = new ActivityAuditService(NullLogger<ActivityAuditService>.Instance);
            await audit.LogInfoAsync("Process", "Entry");
            var viewModel = CreateViewModel(audit);
            await viewModel.SetActiveAsync(true);

            viewModel.ToDate = DateTime.Today.AddDays(-1);
            Assert.Empty(viewModel.LogEntries);

            viewModel.ToDate = DateTime.Today;
            Assert.Single(viewModel.LogEntries);

            viewModel.FromDate = DateTime.Today.AddDays(1);
            Assert.Empty(viewModel.LogEntries);
        }

        [Fact]
        public async Task TheLastDayIsIncluded()
        {
            var audit = new ActivityAuditService(NullLogger<ActivityAuditService>.Instance);
            await audit.LogInfoAsync("Process", "Entry");
            var viewModel = CreateViewModel(audit);

            await viewModel.InitializeAsync();

            Assert.Equal(DateTime.Today, viewModel.ToDate);
            Assert.Single(viewModel.LogEntries);
        }

        [Fact]
        public void EveryCategoryStatusAndLevel_HasATranslatedName()
        {
            var viewModel = CreateViewModel(new ActivityAuditService(NullLogger<ActivityAuditService>.Instance));
            var categories = typeof(ActivityAuditCategories).GetFields().Select(field => (string)field.GetValue(null)!);
            var levels = viewModel.AvailableLogLevels.Except([LogLevel.Trace, LogLevel.Debug]).Select(level => level.ToString());
            var values = categories
                .Concat(viewModel.AvailableCategories)
                .Concat(Enum.GetNames<ActivityAuditSeverity>())
                .Concat(levels);
            var english = File.ReadAllText(Path.Combine(FindRepositoryRoot(), "Locales", "en-US.xaml"));

            Assert.All(values, value => Assert.Contains($"x:Key=\"{ActivityTexts.KeyOf(value)}\"", english, StringComparison.Ordinal));
        }

        [Theory]
        [InlineData("Debug", "Debug")]
        [InlineData("A category of a later version", "A category of a later version")]
        [InlineData(null, "")]
        public void AnUnknownValue_IsShownAsItIs(string? value, string expected) =>
            Assert.Equal(expected, ActivityTexts.Of(value));

        // The date filters always use the Gregorian calendar; the table must not answer with another year.
        [Theory]
        [InlineData("it-IT")]
        [InlineData("ar-SA")]
        [InlineData("fa-IR")]
        public void Times_AreOnTheCalendarOfTheDateFilters(string language)
        {
            var text = (string)ActivityTimeConverter.Instance.Convert(
                new DateTime(2026, 12, 31, 18, 41, 44), typeof(string), null, CultureInfo.GetCultureInfo(language));

            Assert.Contains("2026", text, StringComparison.Ordinal);
            Assert.Contains("41:44", text, StringComparison.Ordinal);
        }

        private static string FindRepositoryRoot()
        {
            var directory = new DirectoryInfo(AppContext.BaseDirectory);
            while (directory != null && !File.Exists(Path.Combine(directory.FullName, "ThreadPilot_1.sln")))
            {
                directory = directory.Parent;
            }

            return directory?.FullName ?? throw new InvalidOperationException("Repository root was not found.");
        }

        private static LogViewerViewModel CreateViewModel(IActivityAuditService audit)
        {
            var logging = new Mock<IEnhancedLoggingService>(MockBehavior.Loose);
            logging
                .Setup(service => service.GetLogStatisticsAsync())
                .ReturnsAsync(new LogFileStatistics());
            var settings = new Mock<IApplicationSettingsService>(MockBehavior.Loose);
            settings
                .SetupGet(service => service.Settings)
                .Returns(new ApplicationSettingsModel());

            return new LogViewerViewModel(
                audit,
                logging.Object,
                settings.Object,
                NullLogger<LogViewerViewModel>.Instance);
        }
    }
}
