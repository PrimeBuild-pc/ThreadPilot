namespace ThreadPilot.Core.Tests
{
    using System.Xml.Linq;

    public sealed class InterruptLayoutDialogXamlTests
    {
        private static readonly string DialogPath = Path.Combine(
            AppContext.BaseDirectory, "..", "..", "..", "..", "..", "Views", "InterruptLayoutDialog.xaml");

        [Theory]
        [InlineData("DeviceName")] // the PCI location that tells two controllers apart is at the end
        [InlineData("FromText")]
        [InlineData("StatusText")]
        public void RowText_WrapsInsteadOfBeingCut(string property)
        {
            var text = Assert.Single(
                XDocument.Load(DialogPath).Descendants(),
                element => element.Name.LocalName == "TextBlock" && (string?)element.Attribute("Text") == $"{{Binding {property}}}");

            Assert.Equal("Wrap", (string?)text.Attribute("TextWrapping"));
            Assert.Null(text.Attribute("TextTrimming"));
        }

        [Fact]
        public void HeaderAndRows_UseTheSameColumns()
        {
            var columns = XDocument.Load(DialogPath).Descendants()
                .Where(element => element.Name.LocalName == "Grid.ColumnDefinitions")
                .Select(grid => string.Join("|", grid.Elements().Select(column => (string?)column.Attribute("Width"))))
                .ToList();

            Assert.Equal(2, columns.Count);
            Assert.Equal(columns[0], columns[1]);
        }
    }
}
