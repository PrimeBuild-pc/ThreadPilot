namespace ThreadPilot.Core.Tests
{
    public sealed class ThemeFollowSystemTests
    {
        [Fact]
        public void WindowsPreferenceChanges_DoNotOverrideTheChosenTheme()
        {
            var source = File.ReadAllText(Path.Combine(FindRepositoryRoot(), "Services", "ThemeService.cs"));
            var handler = source[source.IndexOf("void OnUserPreferenceChanged", StringComparison.Ordinal)..];

            var guard = handler.IndexOf("Settings.HasUserThemePreference", StringComparison.Ordinal);

            Assert.True(guard >= 0 && guard < handler.IndexOf("this.ApplyTheme(", StringComparison.Ordinal));
        }

        private static string FindRepositoryRoot()
        {
            var directory = new DirectoryInfo(AppContext.BaseDirectory);
            while (directory != null && !File.Exists(Path.Combine(directory.FullName, "ThreadPilot.csproj")))
            {
                directory = directory.Parent;
            }

            return directory?.FullName ?? throw new DirectoryNotFoundException("Repository root not found");
        }
    }
}
