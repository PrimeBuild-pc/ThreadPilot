/*
 * ThreadPilot - focus and pointing on the Power plans page.
 */
namespace ThreadPilot.Core.Tests
{
    using System.Threading;
    using System.Windows;
    using System.Windows.Controls;
    using System.Windows.Input;
    using System.Windows.Markup;
    using System.Xml.Linq;
    using ThreadPilot.ViewModels;
    using ThreadPilot.Views;

    public sealed class PowerPlanViewBehaviourTests
    {
        [Fact]
        public void TheProgramWithTheFocus_StaysPointed_WhenThePointerLeavesAnother() => Sta(() =>
        {
            var focused = new Button { DataContext = new PlanProgram("game") };

            Assert.Equal("game", PowerPlanView.RuleUnderFocus(focused));
            Assert.Null(PowerPlanView.RuleUnderFocus(new Button()));
            Assert.Null(PowerPlanView.RuleUnderFocus(null));
        });

        // "a" and "c" are plans; "gone" stands for the row of the deleted plans, which has no radio.
        [Theory]
        [InlineData("c", "Trash", "c")]
        [InlineData("1", "Radio", "c")]
        [InlineData("2", "Radio", "c")]
        public void Focus_GoesToTheRowAskedFor_OrTheNearestOneBeforeIt(string target, string name, string expected) => Sta(() =>
        {
            var rows = new ItemsControl
            {
                ItemsSource = new[] { "a", "c", "gone" },
                ItemTemplate = (DataTemplate)XamlReader.Parse(
                    "<DataTemplate xmlns='http://schemas.microsoft.com/winfx/2006/xaml/presentation'"
                    + " xmlns:x='http://schemas.microsoft.com/winfx/2006/xaml'><StackPanel>"
                    + "<Button x:Name='Radio' Content='{Binding}'/><Button x:Name='Trash' Content='{Binding}'/></StackPanel>"
                    + "<DataTemplate.Triggers><DataTrigger Binding='{Binding}' Value='gone'>"
                    + "<Setter TargetName='Radio' Property='Visibility' Value='Collapsed'/></DataTrigger></DataTemplate.Triggers></DataTemplate>"),
            };
            var window = new Window { Content = rows, Width = 200, Height = 200, Left = -3000, ShowInTaskbar = false, ShowActivated = false };
            window.Show();
            try
            {
                window.UpdateLayout();
                if (int.TryParse(target, out var index))
                {
                    PowerPlanView.FocusNear(rows, index, name);
                }
                else
                {
                    PowerPlanView.FocusNear(rows, rows.Items.IndexOf(target), name);
                }

                var focused = Assert.IsType<Button>(FocusManager.GetFocusedElement(window));
                Assert.Equal((name, expected), (focused.Name, (string)focused.Content));
            }
            finally
            {
                window.Close();
            }
        });

        // Keeping the plan gives the focus back to the trash that asked.
        [Fact]
        public void TheConfirmation_IsWiredToGiveTheFocusBack()
        {
            var view = XDocument.Load(Path("Views", "PowerPlanView.xaml"));

            var keep = Assert.Single(view.Descendants(), element => element.Attributes().Any(a => a.Value == "Keep"));
            Assert.Equal("Keep_Click", keep.Attribute("Click")?.Value);
            Assert.Single(view.Descendants(), element => element.Attributes().Any(a => a.Value == "Radio"));
        }

        [Fact]
        public void TheOtherRules_AreBehindAButton()
        {
            var view = XDocument.Load(Path("Views", "PowerPlanView.xaml"));

            var more = Assert.Single(view.Descendants(), element => element.Attribute("Click")?.Value == "More_Click");
            Assert.Equal("Button", more.Name.LocalName);
            Assert.Contains(more.Elements(), element => element.Name.LocalName == "AutomationProperties.Name");
        }

        // The "+" is laid over the end of the cell: the names stop before it, and wrap instead of being cut.
        [Fact]
        public void ProgramNames_AreNeverCovered()
        {
            var view = XDocument.Load(Path("Views", "PowerPlanView.xaml"));

            var list = Assert.Single(view.Descendants(), e => e.Attribute("ItemsSource")?.Value == "{Binding Programs}");
            Assert.Equal("0,0,32,0", list.Attribute("Margin")?.Value);
            var name = Assert.Single(list.Descendants(), e => e.Attribute("Text")?.Value == "{Binding Name}");
            Assert.Equal("Wrap", name.Attribute("TextWrapping")?.Value);
        }

        [Fact]
        public void ThePageTitle_SitsWhereTheSettingsOneDoes()
        {
            static string[] Margin(string file, Func<XElement, bool> pick) =>
                XDocument.Load(file).Descendants().First(pick).Attribute("Margin")!.Value.Split(',');

            var settings = Margin(Path("Views", "SettingsView.xaml"), e => e.Attributes().Any(a => a.Value == "SheetRoot"));
            var plans = Margin(Path("Views", "PowerPlanView.xaml"), e => e.Name.LocalName == "Grid" && e.Attribute("Margin") != null);

            Assert.Equal(settings[..2], plans[..2]);
        }

        private static string Path(params string[] parts) =>
            System.IO.Path.Combine([AppContext.BaseDirectory, "..", "..", "..", "..", "..", .. parts]);

        private static void Sta(Action test)
        {
            Exception? failure = null;
            var thread = new Thread(() =>
            {
                try
                {
                    test();
                }
                catch (Exception ex)
                {
                    failure = ex;
                }
            });
            thread.SetApartmentState(ApartmentState.STA);
            thread.Start();
            thread.Join();
            Assert.True(failure == null, failure?.ToString());
        }
    }
}
