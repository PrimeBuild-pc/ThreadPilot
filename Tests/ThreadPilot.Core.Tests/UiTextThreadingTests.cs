namespace ThreadPilot.Core.Tests
{
    public sealed class UiTextThreadingTests
    {
        // At session end the UI thread blocks while services stop, and they translate their status from a pool thread.
        // A source check, because a process can create only one WPF Application and AccentContrastTests owns it.
        [Fact]
        public void Text_DoesNotWaitForTheUiThread()
        {
            var source = File.ReadAllText(Path.Combine(FindRepositoryRoot(), "Helpers", "UiText.cs"));

            Assert.DoesNotContain("Invoke", source);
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
