namespace ThreadPilot.Core.Tests
{
    using System.Xml.Linq;

    public sealed class PowerPlanViewXamlTests
    {
        private static readonly string PowerPlanViewPath = Path.Combine(
            AppContext.BaseDirectory,
            "..",
            "..",
            "..",
            "..",
            "..",
            "Views",
            "PowerPlanView.xaml");

        private static XDocument Load() => XDocument.Load(PowerPlanViewPath, LoadOptions.PreserveWhitespace);

        [Theory]
        [InlineData("SetActivePlanCommand", "{Binding Plan}")]
        [InlineData("DeletePowerPlanCommand", "{Binding Plan}")]
        [InlineData("AskDeletePowerPlanCommand", "{Binding}")]
        [InlineData("ImportCustomPlanCommand", "{Binding File}")]
        public void PlanRows_ActOnTheirOwnPlanAndNameItToScreenReaders(string command, string parameter)
        {
            var button = Assert.Single(Load().Descendants(), element =>
                (element.Attribute("Command")?.Value ?? string.Empty).Contains("." + command, StringComparison.Ordinal));

            Assert.Equal(parameter, button.Attribute("CommandParameter")?.Value);
            var name = Assert.Single(button.Elements(), element => element.Name.LocalName == "AutomationProperties.Name");
            Assert.Contains(name.Descendants(), element => element.Attribute("Path")?.Value == "Name");
        }

        [Fact]
        public void PlanRows_DoNotShowTheGuidAsText()
        {
            var document = Load();

            Assert.DoesNotContain(document.Descendants(), element => element.Attribute("Text")?.Value == "{Binding Guid}");
            Assert.Contains(document.Descendants(), element => element.Attribute("ToolTip")?.Value == "{Binding Plan.Guid}");
        }

        [Fact]
        public void IconButtons_HaveAnAccessibleName()
        {
            var iconButtons = Load().Descendants()
                .Where(element => element.Name.LocalName == "Button"
                    && (element.Attribute("Icon") != null || element.Elements().Any(child => child.Name.LocalName == "SymbolIcon")))
                .ToList();

            Assert.NotEmpty(iconButtons);
            Assert.All(iconButtons, button => Assert.True(
                button.Attribute("AutomationProperties.Name") != null
                    || button.Elements().Any(element => element.Name.LocalName == "AutomationProperties.Name"),
                button.ToString()));
        }

        // BaseViewModel clears StatusMessage after 3 seconds, errors included: ErrorMessage is what stays until the next message.
        [Fact]
        public void ResultBar_KeepsErrorsOnScreenAndAnnouncesThem()
        {
            var text = Assert.Single(Load().Descendants(), element => element.Attributes().Any(attribute => attribute.Name.LocalName == "LiveRegion.Announce")
                && element.Descendants().Any());

            Assert.Contains(text.Descendants(), element => element.Attribute("Value")?.Value == "{Binding StatusMessage}");
            var error = Assert.Single(text.Descendants(), element => element.Attribute("Value")?.Value == "{Binding ErrorMessage}");
            Assert.Equal("{Binding HasError}", error.Parent?.Attribute("Binding")?.Value);
        }

        // The accent means "in effect now", and never without a word that says it.
        [Fact]
        public void ThePlanInUse_IsMarkedWithAccentAndText()
        {
            var serialized = Load().ToString(SaveOptions.DisableFormatting);

            Assert.Contains("Binding=\"{Binding IsActive}\"", serialized, StringComparison.Ordinal);
            Assert.Contains(
                "TargetName=\"Note\" Property=\"Foreground\" Value=\"{DynamicResource AccentBrush}\"", serialized, StringComparison.Ordinal);
            Assert.Contains("Text=\"{Binding Note}\"", serialized, StringComparison.Ordinal);
        }

        [Fact]
        public void Header_ExposesLocalizedCommunityPlansLink()
        {
            var document = Load();
            var serialized = document.ToString(SaveOptions.DisableFormatting);

            Assert.Contains("OpenMorePlansCommand", serialized, StringComparison.Ordinal);
            Assert.Contains("PowerPlanView_MorePlans", serialized, StringComparison.Ordinal);
        }
    }
}
