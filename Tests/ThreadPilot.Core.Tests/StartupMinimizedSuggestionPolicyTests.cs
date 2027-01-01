namespace ThreadPilot.Core.Tests
{
    using ThreadPilot.Helpers;
    using ThreadPilot.Models;

    public sealed class StartupMinimizedSuggestionPolicyTests
    {
        [Fact]
        public void ShouldShow_ReturnsTrue_ForFirstVisibleNormalLaunchWithoutStartMinimized()
        {
            var settings = new ApplicationSettingsModel { StartMinimized = false, AutostartWithWindows = true };
            var behavior = StartupWindowBehavior.Resolve(isAutostart: false, startMinimized: false);

            Assert.True(StartupMinimizedSuggestionPolicy.ShouldShow(settings, behavior));
        }

        // The switch it suggests is off limits in Settings until ThreadPilot starts with Windows.
        [Fact]
        public void ShouldShow_ReturnsFalse_WithoutAutostart()
        {
            var settings = new ApplicationSettingsModel { StartMinimized = false, AutostartWithWindows = false };
            var behavior = StartupWindowBehavior.Resolve(isAutostart: false, startMinimized: false);

            Assert.False(StartupMinimizedSuggestionPolicy.ShouldShow(settings, behavior));
        }

        [Fact]
        public void ShouldShow_ReturnsFalse_WhenStartupIsSilent()
        {
            var settings = new ApplicationSettingsModel { StartMinimized = false, AutostartWithWindows = true };
            var behavior = StartupWindowBehavior.Resolve(isAutostart: false, startMinimized: true);

            Assert.False(StartupMinimizedSuggestionPolicy.ShouldShow(settings, behavior));
        }

        [Fact]
        public void ShouldShow_ReturnsFalse_WhenSuggestionWasAlreadySeen()
        {
            var settings = new ApplicationSettingsModel { StartMinimized = false, AutostartWithWindows = true };
            settings.HasSeenStartupMinimizedSuggestion = true;
            var behavior = StartupWindowBehavior.Resolve(isAutostart: false, startMinimized: false);

            Assert.False(StartupMinimizedSuggestionPolicy.ShouldShow(settings, behavior));
        }
    }
}
