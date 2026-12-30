namespace ThreadPilot.Core.Tests
{
    using Microsoft.Extensions.Logging;
    using Moq;
    using ThreadPilot.Models;
    using ThreadPilot.Services;

    public sealed class FileLoggerProviderTests
    {
        private readonly Mock<IEnhancedLoggingService> file = new();
        private readonly List<(string Source, string Message, LogLevel Level)> written = new();
        private readonly Clock clock = new();
        private readonly FileLoggerProvider provider;

        public FileLoggerProviderTests()
        {
            this.file.Setup(f => f.LogSystemEventAsync(It.IsAny<string>(), It.IsAny<string>(), It.IsAny<LogLevel>()))
                .Callback<string, string, LogLevel>((source, message, level) => this.written.Add((source, message, level)))
                .Returns(Task.CompletedTask);
            this.provider = new FileLoggerProvider(this.clock);
            this.provider.Attach(this.file.Object);
        }

        [Fact]
        public void ForwardsWarningsAndErrorsOnly_WithTheException()
        {
            var logger = this.provider.CreateLogger("ThreadPilot.Services.PowerPlanService");

            logger.LogInformation("quiet");
            logger.LogWarning("Plan {Plan} is missing", "A");
            logger.LogError(new InvalidOperationException("boom"), "Failed");

            Assert.Equal(2, this.written.Count);
            Assert.Equal(("PowerPlanService", "Plan A is missing", LogLevel.Warning), this.written[0]);
            Assert.Equal(LogLevel.Error, this.written[1].Level);
            Assert.Contains("boom", this.written[1].Message, StringComparison.Ordinal);
        }

        [Fact]
        public void CapsARepeatedMessage_AndReportsWhatItLeftOut()
        {
            var logger = this.provider.CreateLogger("Loop");
            for (var processId = 0; processId < 100; processId++)
            {
                logger.LogWarning("Could not read process {ProcessId}", processId);
            }

            Assert.Equal(FileLoggerProvider.MaxPerWindow, this.written.Count);

            this.clock.Now += TimeSpan.FromMinutes(10);
            logger.LogWarning("Could not read process {ProcessId}", 100);

            Assert.EndsWith("(95 similar entries were not written)", this.written[^1].Message, StringComparison.Ordinal);
        }

        [Fact]
        public void IgnoresTheLoggingServiceItselfAndRecursiveWrites()
        {
            this.provider.CreateLogger(typeof(EnhancedLoggingService).FullName!).LogError("Failed to flush logs to file");
            Assert.Empty(this.written);

            var logger = this.provider.CreateLogger("Subscriber");
            this.file.Setup(f => f.LogSystemEventAsync(It.IsAny<string>(), It.IsAny<string>(), It.IsAny<LogLevel>()))
                .Callback(() => logger.LogWarning("from inside the write"))
                .Returns(Task.CompletedTask);

            logger.LogWarning("outer");

            this.file.Verify(f => f.LogSystemEventAsync(It.IsAny<string>(), It.IsAny<string>(), It.IsAny<LogLevel>()), Times.Once);
        }

        [Fact]
        public async Task AWarningLoggedThroughILogger_ReachesTheLogFile()
        {
            var directory = Directory.CreateTempSubdirectory("threadpilot-provider-");
            try
            {
                var settings = new Mock<IApplicationSettingsService>();
                settings.SetupGet(s => s.Settings).Returns(new ApplicationSettingsModel());
                using var fileProvider = new FileLoggerProvider();
                using var factory = LoggerFactory.Create(builder => builder.AddProvider(fileProvider));
                using var service = new EnhancedLoggingService(
                    factory.CreateLogger<EnhancedLoggingService>(), settings.Object, directory.FullName);
                await service.InitializeAsync();
                fileProvider.Attach(service);

                factory.CreateLogger("ThreadPilot.Services.Sample").LogWarning("visible warning");
                service.Dispose();

                Assert.Contains("visible warning", await File.ReadAllTextAsync(service.CurrentLogFilePath), StringComparison.Ordinal);
            }
            finally
            {
                directory.Delete(recursive: true);
            }
        }

        private sealed class Clock : TimeProvider
        {
            public DateTimeOffset Now { get; set; } = DateTimeOffset.UnixEpoch;

            public override DateTimeOffset GetUtcNow() => this.Now;
        }
    }
}
