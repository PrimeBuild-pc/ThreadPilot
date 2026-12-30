namespace ThreadPilot.Core.Tests
{
    using System.Text.Json;
    using ThreadPilot.Models;

    public sealed class ProcessMonitorConfigurationTests
    {
        [Fact]
        public void LegacyMonitoringFields_AreIgnoredWhenConfigurationIsDeserialized()
        {
            const string json = """
                {
                  "isEventBasedMonitoringEnabled": false,
                  "isFallbackPollingEnabled": false,
                  "pollingIntervalSeconds": 1,
                  "preventDuplicatePowerPlanChanges": false,
                  "powerPlanChangeDelayMs": 321
                }
                """;

            var configuration = JsonSerializer.Deserialize<ProcessMonitorConfiguration>(json, new JsonSerializerOptions
            {
                PropertyNameCaseInsensitive = true,
            });

            Assert.NotNull(configuration);
            Assert.Equal(321, configuration.PowerPlanChangeDelayMs);
        }

        [Theory]
        [InlineData("IsEventBasedMonitoringEnabled")]
        [InlineData("IsFallbackPollingEnabled")]
        [InlineData("PollingIntervalSeconds")]
        [InlineData("PreventDuplicatePowerPlanChanges")]
        public void DoesNotExposeDuplicateMonitoringProperties(string propertyName)
        {
            Assert.Null(typeof(ProcessMonitorConfiguration).GetProperty(propertyName));
        }
    }
}
