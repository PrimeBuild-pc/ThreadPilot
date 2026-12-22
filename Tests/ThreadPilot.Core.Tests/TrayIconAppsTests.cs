namespace ThreadPilot.Core.Tests
{
    using ThreadPilot.Models;
    using ThreadPilot.Platforms.Windows;

    public sealed class TrayIconAppsTests
    {
        [Fact]
        public void Mark_TakesTheOldestProcessOfATrayAppWithoutAWindow()
        {
            var started = new DateTime(2026, 1, 1, 0, 0, 0, DateTimeKind.Utc);
            var main = new ProcessModel { ExecutablePath = @"C:\Discord\Discord.exe", StartTimeUtc = started };
            var helper = new ProcessModel { ExecutablePath = @"c:\discord\discord.exe", StartTimeUtc = started.AddSeconds(1) };
            var windowed = new ProcessModel { ExecutablePath = @"C:\Steam\steam.exe", StartTimeUtc = started.AddSeconds(1), HasVisibleWindow = true };
            var windowedHelper = new ProcessModel { ExecutablePath = @"C:\Steam\steam.exe", StartTimeUtc = started };
            var background = new ProcessModel { ExecutablePath = @"C:\svc\svc.exe", StartTimeUtc = started };

            TrayIconApps.Mark(
                new[] { helper, main, windowed, windowedHelper, background },
                new HashSet<string>(StringComparer.OrdinalIgnoreCase) { @"C:\Discord\Discord.exe", @"C:\Steam\steam.exe" });

            Assert.True(main.IsActiveApplication);
            Assert.False(helper.IsActiveApplication);
            Assert.True(windowed.IsActiveApplication);
            Assert.False(windowedHelper.IsActiveApplication);
            Assert.False(background.IsActiveApplication);
        }

        [Fact]
        public void ReadSafely_KeepsWhatWasReadWhenTheRegistryFails()
        {
            var paths = TrayIconApps.ReadSafely(found =>
            {
                found.Add("a.exe");
                throw new IOException("key marked for deletion");
            });

            Assert.Equal("a.exe", Assert.Single(paths));
        }

        [Fact]
        public void ExpandKnownFolder_ResolvesTheFolderId()
        {
            var windows = Environment.GetFolderPath(Environment.SpecialFolder.Windows);

            Assert.Equal(windows + @"\app.exe", TrayIconApps.ExpandKnownFolder(@"{F38BF404-1D43-42F2-9305-67DE0B28FC23}\app.exe"));
            Assert.Equal(@"D:\app.exe", TrayIconApps.ExpandKnownFolder(@"D:\app.exe"));
        }
    }
}
