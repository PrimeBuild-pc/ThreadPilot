/*
 * ThreadPilot - rules page: every control has a name, nothing the page can do is left without a way to ask for it, and
 * every text it shows is translated.
 */
namespace ThreadPilot.Core.Tests
{
    using System.Text.RegularExpressions;
    using System.Xml.Linq;

    public sealed class ProcessPowerPlanAssociationViewXamlTests
    {
        private static readonly string Root = Path.Combine(AppContext.BaseDirectory, "..", "..", "..", "..", "..");

        private static readonly XDocument View = XDocument.Load(Path.Combine(Root, "Views", "ProcessPowerPlanAssociationView.xaml"));

        private static readonly string CodeBehind = File.ReadAllText(Path.Combine(Root, "Views", "ProcessPowerPlanAssociationView.xaml.cs"));

        [Fact]
        public void EveryListFieldSwitchAndNumber_HasAnAccessibleName()
        {
            var fields = View.Descendants()
                .Where(element => element.Name.LocalName is "ComboBox" or "TextBox" or "ListBox" or "ToggleSwitch" or "NumberValue" or "CoreStrip")
                .ToList();

            Assert.NotEmpty(fields);
            Assert.DoesNotContain(fields, field => string.IsNullOrEmpty((string?)field.Attribute("AutomationProperties.Name")));
        }

        [Theory]
        [InlineData("ToggleOpenCommand")]
        [InlineData("ToggleRowCommand")]
        [InlineData("SaveRowCommand")]
        [InlineData("CancelRowCommand")]
        [InlineData("DeleteRowCommand")]
        [InlineData("UndoDeleteCommand")]
        [InlineData("SaveAsNewCommand")]
        [InlineData("ApplyNowCommand")]
        [InlineData("MoveAboveBlockerCommand")]
        [InlineData("MoveUpCommand")]
        [InlineData("MoveDownCommand")]
        [InlineData("MoveToTopCommand")]
        [InlineData("BrowseExecutableCommand")]
        [InlineData("AddAllGamesRuleCommand")]
        [InlineData("UseProcessCommand")]
        [InlineData("StartMonitoringCommand")]
        [InlineData("StopMonitoringCommand")]
        public void Command_CanBeAskedFromThePage(string command)
        {
            var bound = View.Descendants()
                .SelectMany(element => element.Attributes())
                .Any(attribute => attribute.Value.Contains(command, StringComparison.Ordinal));

            Assert.True(bound || CodeBehind.Contains(command, StringComparison.Ordinal), command);
        }

        // Saved as they are chosen: they have no button of their own.
        [Theory]
        [InlineData("{Binding DefaultPlan}")]
        [InlineData("{Binding PowerPlanChangeDelayMs, Mode=TwoWay}")]
        public void TheFooterSettings_AreOnThePage(string binding)
        {
            Assert.Single(View.Descendants().SelectMany(element => element.Attributes()), attribute => attribute.Value == binding);
        }

        [Theory]
        [InlineData("en-US")]
        [InlineData("it-IT")]
        [InlineData("ar-SA")]
        public void EveryTextOfThePage_IsInTheLanguageFile(string language)
        {
            var keys = XDocument.Load(Path.Combine(Root, "Locales", language + ".xaml")).Root!.Elements()
                .Select(element => element.Attributes().First(attribute => attribute.Name.LocalName == "Key").Value)
                .ToHashSet(StringComparer.Ordinal);
            var sources = new[]
            {
                View.ToString(),
                CodeBehind,
                File.ReadAllText(Path.Combine(Root, "ViewModels", "ProcessPowerPlanAssociationViewModel.cs")),
                File.ReadAllText(Path.Combine(Root, "ViewModels", "ProcessPowerPlanAssociationViewModel.Save.cs")),
            };
            var used = sources.SelectMany(source => Regex.Matches(source, @"(?:DynamicResource |"")((?:Rules|ProcessPowerPlanAssociationView)_[A-Za-z0-9]+)"))
                .Select(match => match.Groups[1].Value)
                .Distinct();

            Assert.Empty(used.Where(key => !keys.Contains(key)));
        }
    }
}
