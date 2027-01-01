namespace ThreadPilot.Core.Tests
{
    using ThreadPilot.Models;
    using ThreadPilot.Services;

    public sealed class ProcessPowerPlanAssociationServiceTests
    {
        [Fact]
        public async Task ReorderAsync_WritesDistinctPriorities_OnceWithOneNotice()
        {
            var directory = Directory.CreateTempSubdirectory("threadpilot-association-");
            try
            {
                var service = new ProcessPowerPlanAssociationService(directory.FullName);
                foreach (var (name, priority) in new[] { ("a", 0), ("b", 0), ("c", 7), ("d", 3) })
                {
                    await service.AddAssociationAsync(new ProcessPowerPlanAssociation(name, "fast", "Fast") { Id = name, Priority = priority });
                }

                var events = new List<string>();
                service.ConfigurationChanged += (_, args) => events.Add(args.ChangeType);

                Assert.True(await service.ReorderAsync(new[] { "b", "gone", "a" }));

                Assert.Equal(new[] { "Reordered" }, events);
                var reloaded = new ProcessPowerPlanAssociationService(directory.FullName);
                await reloaded.LoadConfigurationAsync();
                Assert.Equal(
                    new[] { ("b", 4), ("a", 3), ("c", 2), ("d", 1) },
                    reloaded.Configuration.Associations.OrderByDescending(rule => rule.Priority).Select(rule => (rule.Id, rule.Priority)));
            }
            finally
            {
                directory.Delete(recursive: true);
            }
        }

        [Fact]
        public async Task FailedWrite_PreservesPublishedConfigurationAndReturnsFailure()
        {
            var directory = Directory.CreateTempSubdirectory("threadpilot-association-");
            var file = Path.Combine(directory.FullName, "ProcessPowerPlanAssociations.json");
            Directory.CreateDirectory(file);
            try
            {
                var service = new ProcessPowerPlanAssociationService(directory.FullName);
                var events = new List<string>();
                service.ConfigurationChanged += (_, args) => events.Add(args.ChangeType);
                var proposed = new ProcessMonitorConfiguration { DefaultPowerPlanGuid = "imported" };
                var association = new ProcessPowerPlanAssociation("game", "fast", "Fast");

                Assert.False(await service.SetDefaultPowerPlanAsync("balanced", "Balanced"));
                Assert.False(await service.AddAssociationAsync(association));
                Assert.False(await service.SaveMonitoringSettingsAsync(321));
                Assert.False(await service.ReplaceConfigurationAsync(proposed));
                Assert.Empty(service.Configuration.Associations);
                Assert.Empty(service.Configuration.DefaultPowerPlanGuid);
                Assert.NotEqual(321, service.Configuration.PowerPlanChangeDelayMs);
                Assert.Equal(new[] { "SaveError", "SaveError", "SaveError", "SaveError" }, events);

                Directory.Delete(file);
                Assert.True(await service.SetDefaultPowerPlanAsync("balanced", "Balanced"));
                Assert.True(await service.AddAssociationAsync(association));
                var reloaded = new ProcessPowerPlanAssociationService(directory.FullName);
                Assert.True(await reloaded.LoadConfigurationAsync());
                Assert.Equal("balanced", reloaded.Configuration.DefaultPowerPlanGuid);
                Assert.Equal("game", Assert.Single(reloaded.Configuration.Associations).ExecutableName);
            }
            finally
            {
                directory.Delete(recursive: true);
            }
        }
    }
}
