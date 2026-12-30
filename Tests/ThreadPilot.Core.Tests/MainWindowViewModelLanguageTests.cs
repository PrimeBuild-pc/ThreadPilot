namespace ThreadPilot.Core.Tests
{
    using Microsoft.Extensions.Logging.Abstractions;
    using Moq;
    using ThreadPilot.Services;
    using ThreadPilot.ViewModels;

    public sealed class MainWindowViewModelLanguageTests
    {
        // The status bar kept "Running with Administrator privileges" in the old language until ThreadPilot was restarted.
        [Fact]
        public void LanguageChange_UpdatesTheStatusBar()
        {
            var text = "Running with Administrator privileges";
            var elevation = new Mock<IElevationService>();
            elevation.Setup(service => service.IsRunningAsAdministrator()).Returns(true);
            elevation.Setup(service => service.GetElevationStatus()).Returns(() => text);
            var localization = new Mock<ILocalizationService>();
            var viewModel = new MainWindowViewModel(
                NullLogger<MainWindowViewModel>.Instance, elevationService: elevation.Object, localizationService: localization.Object);

            text = "Con privilegi di amministratore";
            localization.Raise(service => service.LanguageChanged += null, localization.Object, "it-IT");

            Assert.Equal(text, viewModel.ElevationStatusText);
        }
    }
}
