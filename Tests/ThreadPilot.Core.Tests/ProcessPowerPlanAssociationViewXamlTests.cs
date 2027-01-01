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

        // As help text on the field, a screen reader read it even when the rule already had a plan.
        [Fact]
        public void ChooseAPlanFirst_IsOnlyInTheTextThatHidesWhenThereIsAPlan()
        {
            var uses = View.Descendants().Attributes().Where(attribute => attribute.Value == "{DynamicResource Rules_ModeNeedsPlan}");

            Assert.Equal("{StaticResource ModeNeedsPlan}", (string?)Assert.Single(uses).Parent!.Attribute("Style"));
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

        [Fact]
        public void TheTitle_SitsWhereTheOneOfSettingsDoes()
        {
            var settings = XDocument.Load(Path.Combine(Root, "Views", "SettingsView.xaml"));
            static string[] Corner(XDocument page, string name) => ((string)page.Descendants()
                .Single(element => element.Attributes().Any(a => a.Name.LocalName == "Name" && a.Value == name))
                .Attribute("Margin")!).Split(',')[..2];

            Assert.Equal(Corner(settings, "SheetRoot"), Corner(View, "Root"));
        }

        [Fact]
        public void SavedMasks_LooksLikeTheReadyChoices()
        {
            var button = View.Descendants().Single(element => (string?)element.Attribute("Click") == "SavedMasks_Click");

            Assert.Equal("{StaticResource ChoiceStyle}", (string?)button.Attribute("Style"));
        }

        [Fact]
        public void TheItalianPriorityWords_AgreeWithPriority()
        {
            var texts = XDocument.Load(Path.Combine(Root, "Locales", "it-IT.xaml")).Root!.Elements()
                .ToDictionary(element => element.Attributes().First(a => a.Name.LocalName == "Key").Value, element => element.Value);
            var levels = new[] { "VeryLow", "Low", "BelowNormal", "Normal", "Medium", "AboveNormal", "High" };

            Assert.Equal(
                ["Molto bassa", "Bassa", "Sotto la norma", "Normale", "Media", "Sopra la norma", "Alta"],
                levels.Select(level => texts.GetValueOrDefault("Rules_Level_" + level)));
        }

        // Texts of the page's earlier versions must not pile up in the twenty language files.
        [Fact]
        public void EveryTextOfTheRulesPage_IsUsedSomewhere()
        {
            var root = Path.GetFullPath(Root); // unresolved, it holds the "bin" this test skips
            var sources = new[] { "Views", "ViewModels", "Services", "Helpers", "Models", "Converters", "Themes", "Platforms", "Cli", "Shared", "Tests" }
                .Select(folder => Path.Combine(root, folder))
                .SelectMany(folder => Directory.EnumerateFiles(folder, "*", SearchOption.AllDirectories))
                .Concat(Directory.EnumerateFiles(root))
                .Where(file => (file.EndsWith(".cs", StringComparison.Ordinal) || file.EndsWith(".xaml", StringComparison.Ordinal))
                    && !file.Contains(Path.DirectorySeparatorChar + "obj" + Path.DirectorySeparatorChar, StringComparison.Ordinal)
                    && !file.Contains(Path.DirectorySeparatorChar + "bin" + Path.DirectorySeparatorChar, StringComparison.Ordinal));
            var words = sources.SelectMany(file => Regex.Matches(File.ReadAllText(file), @"[A-Za-z0-9_]+").Select(match => match.Value))
                .ToHashSet(StringComparer.Ordinal);
            var unused = XDocument.Load(Path.Combine(Root, "Locales", "en-US.xaml")).Root!.Elements()
                .Select(element => element.Attributes().First(a => a.Name.LocalName == "Key").Value)
                .Where(key => Regex.IsMatch(key, "^(ProcessPowerPlanAssociationView_|Msg_ProcessPowerPlanAssociation_|Rules_|AutomationMonitoring_|PowerMode_)"))
                .Where(key => !key.StartsWith("Rules_Level_", StringComparison.Ordinal)) // composed from the level's name
                .Where(key => !words.Contains(key));

            Assert.Equal(string.Empty, string.Join(", ", unused));
        }

        // The seconds of the core check are typed: nothing but a whole number from 0 (never) to one hour goes in.
        [Fact]
        public void TheSecondsOfTheCoreCheck_TakeOnlyWholeNumbersInRange()
        {
            var field = View.Descendants().Single(element => ((string?)element.Attribute("Value"))?.Contains("RecheckSeconds", StringComparison.Ordinal) == true);
            Assert.Equal(("0", "3600"), ((string)field.Attribute("Minimum")!, (string)field.Attribute("Maximum")!));

            Exception? failure = null;
            var thread = new Thread(() =>
            {
                try
                {
                    var number = new NumberValue { Maximum = 3600, Value = 90 };
                    foreach (var refused in new[] { string.Empty, "abc", "1.5", "-1", "3601" })
                    {
                        Assert.False(number.TryCommit(refused), refused);
                    }

                    Assert.Equal(90, number.Value);
                    Assert.True(number.TryCommit("125"));
                    Assert.Equal(125, number.Value);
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

        // Escape closes the popup only if the keyboard is in it: left on the button outside, it would close the row.
        [Fact]
        public void TheColourPopup_TakesTheKeyboardWhenItOpens()
        {
            var popup = View.Descendants().Single(element => element.Name.LocalName == "Popup"
                && element.Descendants().Any(child => child.Name.LocalName == "ColorTagPicker"));
            Assert.Equal("ColorPopup_Opened", (string?)popup.Attribute("Opened"));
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
            var used = sources.SelectMany(source => Regex.Matches(source, @"(?:DynamicResource |"")((?:Rules|ProcessPowerPlanAssociationView)_[A-Za-z0-9_]+)"))
                .Select(match => match.Groups[1].Value)
                .Where(key => !key.EndsWith('_')) // a prefix the page completes with a value
                .Distinct();

            Assert.Empty(used.Where(key => !keys.Contains(key)));
        }
    }
}
