/*
 * ThreadPilot - rules page: every list and field has a name, and there is one way to do each thing.
 */
namespace ThreadPilot.Core.Tests
{
    using System.Xml.Linq;

    public sealed class ProcessPowerPlanAssociationViewXamlTests
    {
        private static readonly XDocument View = XDocument.Load(Path.Combine(
            AppContext.BaseDirectory, "..", "..", "..", "..", "..", "Views", "ProcessPowerPlanAssociationView.xaml"));

        [Fact]
        public void EveryListAndTextField_HasAnAccessibleName()
        {
            var fields = View.Descendants().Where(element => element.Name.LocalName is "ComboBox" or "TextBox").ToList();

            Assert.NotEmpty(fields);
            Assert.DoesNotContain(fields, field => string.IsNullOrEmpty((string?)field.Attribute("AutomationProperties.Name")));
        }

        // Screen readers name an entry with ToString, and a mask's ToString is not the text shown.
        [Fact]
        public void EveryMaskList_AnnouncesTheNameShown()
        {
            var lists = View.Descendants()
                .Where(element => ((string?)element.Attribute("ItemsSource"))?.Contains("AvailableCoreMasks", StringComparison.Ordinal) == true)
                .ToList();

            Assert.Equal(2, lists.Count);
            Assert.All(lists, list => Assert.Equal("{StaticResource MaskItemStyle}", (string?)list.Attribute("ItemContainerStyle")));
        }

        // Its box looks editable and is not: the state is a text or a real check box.
        [Fact]
        public void Tables_HaveNoReadOnlyCheckBoxes()
        {
            Assert.DoesNotContain(View.Descendants(), element => element.Name.LocalName == "DataGridCheckBoxColumn");
        }

        // Tab enters a table on the last cell used and leaves it at once: every cell must be a stop, and a row must not
        // be a group of its own, or Tab skips the table or walks through its cells.
        [Fact]
        public void Tables_AreOneTabStop_AndNeverScrollSideways()
        {
            var tables = View.Descendants().Where(element => element.Name.LocalName == "DataGrid").ToList();
            var cellStyles = View.Descendants()
                .Where(element => element.Name.LocalName == "Style" && (string?)element.Attribute("TargetType") == "DataGridCell")
                .ToList();

            Assert.Equal(2, tables.Count);
            Assert.All(tables, table =>
            {
                Assert.Equal("Once", (string?)table.Attribute("KeyboardNavigation.TabNavigation"));
                Assert.Equal("{StaticResource RuleRowStyle}", (string?)table.Attribute("RowStyle"));
                Assert.Equal("{StaticResource TabStopCellStyle}", (string?)table.Attribute("CellStyle"));
                Assert.Equal("Disabled", (string?)table.Attribute("ScrollViewer.HorizontalScrollBarVisibility"));
            });
            Assert.NotEmpty(cellStyles);
            Assert.All(cellStyles, style => Assert.Equal("{StaticResource TabStopCellStyle}", (string?)style.Attribute("BasedOn")));
            Assert.Equal(
                "Continue",
                (string?)Assert.Single(View.Descendants(), element => element.Name.LocalName == "DataGridCellsPanel").Attribute("KeyboardNavigation.TabNavigation"));
        }

        // Program, plan and power mode are read whole in a narrow window too.
        [Fact]
        public void PlanRules_WrapTheProgramThePlanAndTheMode()
        {
            var wraps = View.Descendants()
                .Single(element => element.Name.LocalName == "Style" && element.Attributes().Any(attribute => attribute.Value == "CellTextStyle"))
                .Elements()
                .Any(setter => (string?)setter.Attribute("Property") == "TextWrapping" && (string?)setter.Attribute("Value") == "Wrap");
            string? Attribute(string text, string name) =>
                (string?)View.Descendants().Single(element => element.Name.LocalName == "TextBlock" && (string?)element.Attribute("Text") == text).Attribute(name);

            Assert.True(wraps);
            Assert.Equal("{StaticResource CellTextStyle}", Attribute("{Binding ExecutableName}", "Style"));
            Assert.Equal("{StaticResource CellTextStyle}", Attribute("{Binding PowerPlanName}", "Style"));
            Assert.Equal("Wrap", Attribute("{helpers:PowerModeText PowerModeGuid}", "TextWrapping"));
        }

        [Theory]
        [InlineData("AddAllGamesRuleCommand")]
        [InlineData("SaveSavedProcessRuleCommand")]
        [InlineData("NewAssociationCommand")]
        [InlineData("UpdateAssociationCommand")]
        [InlineData("SetDefaultPowerPlanCommand")]
        [InlineData("SaveConfigurationCommand")]
        [InlineData("StartMonitoringCommand")]
        [InlineData("StopMonitoringCommand")]
        [InlineData("BrowseExecutableCommand")]
        [InlineData("UseSelectedProcessForAssociationCommand")]
        [InlineData("ClearSelectedExecutableCommand")]
        public void Command_IsOfferedOnce(string command)
        {
            var uses = View.Descendants()
                .SelectMany(element => element.Attributes())
                .Count(attribute => attribute.Value == $"{{Binding {command}}}");

            Assert.Equal(1, uses);
        }
    }
}
