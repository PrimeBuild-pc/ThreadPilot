/*
 * ThreadPilot - rules page: every control has a name, nothing the page can do is left without a way to ask for it, and
 * every text it shows is translated.
 */
namespace ThreadPilot.Core.Tests
{
    using System.Text.RegularExpressions;
    using System.Xml.Linq;
    using ThreadPilot.Views;
    using Key = System.Windows.Input.Key;
    using ModifierKeys = System.Windows.Input.ModifierKeys;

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

        // The plan to go back to and the delay are used by the service even with no rule at all.
        [Fact]
        public void TheRowForNoOpenProgram_IsNeverHidden()
        {
            var footer = View.Descendants().Single(element => (string?)element.Attribute("Text") == "{DynamicResource Rules_NoneOpen}");

            Assert.DoesNotContain(
                footer.AncestorsAndSelf(),
                element => ((string?)element.Attribute("Visibility"))?.Contains("HasRows", StringComparison.Ordinal) == true
                    || ((string?)element.Attribute("Visibility"))?.Contains("PlanGroup", StringComparison.Ordinal) == true);
        }

        [Fact]
        public void TheStatusAndTheMonitoringError_AreShownAndAnnounced()
        {
            foreach (var binding in new[] { "{Binding StatusMessage}", "{Binding ServiceError}" })
            {
                var text = View.Descendants().Single(element => (string?)element.Attribute("Text") == binding);
                Assert.Contains(text.Attributes(), attribute => attribute.Name.LocalName == "LiveRegion.Announce" && attribute.Value == binding);
            }
        }

        [Theory]
        [InlineData(true, ModifierKeys.Alt, Key.Up, 2, -1)]
        [InlineData(true, ModifierKeys.Alt, Key.Down, 2, 1)]
        [InlineData(false, ModifierKeys.Alt, Key.Down, 2, 0)]
        [InlineData(true, ModifierKeys.None, Key.Down, 2, 0)]
        [InlineData(true, ModifierKeys.Alt, Key.Down, 0, 0)]
        public void AltAndAnArrow_MoveARuleOnlyFromItsName(bool onName, ModifierKeys modifiers, Key key, int position, int step)
        {
            Assert.Equal(step, ProcessPowerPlanAssociationView.MoveStep(onName, modifiers, key, position));
        }

        [Fact]
        public void Escape_BelongsToAnOpenPopupBeforeTheRow()
        {
            Exception? failure = null;
            var thread = new Thread(() =>
            {
                try
                {
                    var inside = new System.Windows.Controls.TextBox();
                    _ = new System.Windows.Controls.Primitives.Popup { Child = new System.Windows.Controls.Border { Child = inside } };
                    var outside = new System.Windows.Controls.TextBox();
                    _ = new System.Windows.Controls.Border { Child = outside };

                    Assert.True(ProcessPowerPlanAssociationView.IsInSomethingOpen(inside));
                    Assert.False(ProcessPowerPlanAssociationView.IsInSomethingOpen(outside));
                }
                catch (Exception ex)
                {
                    failure = ex;
                }
            });
            thread.SetApartmentState(ApartmentState.STA);
            thread.Start();
            thread.Join();
            Assert.Null(failure);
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
