namespace ThreadPilot.Core.Tests
{
    using System.IO;
    using System.Runtime.CompilerServices;
    using ThreadPilot.Services;

    internal static class TestUiStateIsolation
    {
        // Services create their folders in the constructor and view models read and write UI layout state: keep both away
        // from the data of a real ThreadPilot on this PC.
        [ModuleInitializer]
        internal static void Initialize()
        {
            var folder = Path.Combine(Path.GetTempPath(), $"threadpilot-tests-{Environment.ProcessId}");
            StoragePaths.AppDataRoot = folder;
            UiStateStore.FilePath = Path.Combine(folder, "ui-state.json");
            AppDomain.CurrentDomain.ProcessExit += (_, _) =>
            {
                try
                {
                    Directory.Delete(folder, recursive: true);
                }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
                {
                    // Nothing was written, or a file is still open: it is only a temporary folder.
                }
            };
        }
    }

    public sealed class TestUiStateIsolationTests
    {
        [Fact]
        public void TestsNeverUseTheUsersDataFolder()
        {
            var user = Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData);

            Assert.DoesNotContain(user, StoragePaths.AppDataRoot, StringComparison.OrdinalIgnoreCase);
            Assert.StartsWith(StoragePaths.AppDataRoot, StoragePaths.ConfigurationDirectory, StringComparison.Ordinal);
            Assert.StartsWith(StoragePaths.AppDataRoot, UiStateStore.FilePath, StringComparison.Ordinal);
        }
    }
}
