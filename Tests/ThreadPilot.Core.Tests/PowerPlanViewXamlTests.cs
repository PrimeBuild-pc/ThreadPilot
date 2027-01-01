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
        [InlineData("SetActivePlanCommand")]
        [InlineData("DeletePowerPlanCommand")]
        [InlineData("ImportCustomPlanCommand")]
        public void PlanRows_ActOnTheirOwnPlanAndNameItToScreenReaders(string command)
        {
            var button = Assert.Single(Load().Descendants(), element =>
                (element.Attribute("Command")?.Value ?? string.Empty).Contains(command, StringComparison.Ordinal));

            Assert.Equal("{Binding}", button.Attribute("CommandParameter")?.Value);
            var name = Assert.Single(button.Elements(), element => element.Name.LocalName == "AutomationProperties.Name");
            Assert.Contains(name.Descendants(), element => element.Attribute("Path")?.Value == "Name");
        }

        [Fact]
        public void PlanRows_DoNotShowTheGuidAsText()
        {
            var document = Load();

            Assert.DoesNotContain(document.Descendants(), element => element.Attribute("Text")?.Value == "{Binding Guid}");
            Assert.Contains(document.Descendants(), element => element.Attribute("ToolTip")?.Value == "{Binding Guid}");
        }

        [Fact]
        public void IconButtons_HaveAnAccessibleName()
        {
            var iconButtons = Load().Descendants()
                .Where(element => element.Name.LocalName == "Button" && element.Attribute("Icon") != null && element.Attribute("Content") == null)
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
            var text = Assert.Single(Load().Descendants(), element => element.Attributes().Any(attribute => attribute.Name.LocalName == "LiveRegion.Announce"));

            Assert.Contains(text.Descendants(), element => element.Attribute("Value")?.Value == "{Binding StatusMessage}");
            var error = Assert.Single(text.Descendants(), element => element.Attribute("Value")?.Value == "{Binding ErrorMessage}");
            Assert.Equal("{Binding HasError}", error.Parent?.Attribute("Binding")?.Value);
        }

        [Fact]
        public void HeaderInstructionText_WrapsToAvoidButtonOverlap()
        {
            var document = Load();
            var instructionTextBlocks = document
                .Descendants()
                .Where(element => element.Name.LocalName == "TextBlock")
                .Where(element => element.Attributes().Any(attribute =>
                    attribute.Value.Contains("PowerPlanView_SelectActiveTip", StringComparison.Ordinal) ||
                    attribute.Value.Contains("PowerPlanView_LocalPlansTip", StringComparison.Ordinal)))
                .ToList();

            Assert.Equal(2, instructionTextBlocks.Count);
            Assert.All(instructionTextBlocks, textBlock =>
                Assert.Contains(textBlock.Attributes(), attribute =>
                    attribute.Name.LocalName == "TextWrapping" && attribute.Value == "Wrap"));
        }

        [Fact]
        public void ActivePowerPlanTemplate_MarksTheActivePlanWithBadgeAndAccentBorder()
        {
            var document = Load();
            var serialized = document.ToString(SaveOptions.DisableFormatting);

            Assert.Contains("PowerPlanView_Active", serialized, StringComparison.Ordinal);
            Assert.Contains("IsActive", serialized, StringComparison.Ordinal);
            Assert.Contains("Property=\"BorderBrush\" Value=\"{DynamicResource AccentBrush}\"", serialized, StringComparison.Ordinal);
            Assert.Contains("StatusPillBackgroundBrush", serialized, StringComparison.Ordinal);
            Assert.DoesNotContain("BorderThickness=\"4,1,1,1\"", serialized, StringComparison.Ordinal);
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
