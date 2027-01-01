namespace ThreadPilot.Core.Tests
{
    using System.Xml.Linq;

    public sealed class PerformanceViewXamlTests
    {
        // A screen reader says only "edit" or "table" for a control without a name.
        [Fact]
        public void FieldsAndTables_HaveANameForScreenReaders()
        {
            var view = XDocument.Load(Path.Combine(AppContext.BaseDirectory, "..", "..", "..", "..", "..", "Views", "PerformanceView.xaml"));
            var controls = view.Descendants().Where(element => element.Name.LocalName is "TextBox" or "ComboBox" or "DataGrid").ToList();

            Assert.NotEmpty(controls);
            Assert.All(controls, element => Assert.NotNull(element.Attribute("AutomationProperties.Name")));
        }
    }
}
