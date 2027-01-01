namespace ThreadPilot.Core.Tests
{
    using System.Diagnostics;
    using System.IO;
    using System.Text.RegularExpressions;
    using System.Windows.Controls;
    using System.Windows.Data;
    using System.Windows.Markup;
    using Microsoft.Extensions.Logging.Abstractions;
    using ThreadPilot.Helpers;
    using ThreadPilot.Services;

    /// <summary>Texts that stayed in the old language after a change, until ThreadPilot was restarted.</summary>
    public sealed class LocalizedTextsTests
    {
        [Fact]
        public void ColumnHeader_FollowsTheLanguage()
        {
            var text = "Priority";
            var texts = new LocalizedTexts(_ => text);
            var headers = new List<object>();

            RunOnStaThread(() =>
            {
                var column = new DataGridTextColumn();
                BindingOperations.SetBinding(column, DataGridColumn.HeaderProperty, new Binding("[Key]") { Source = texts });
                headers.Add(column.Header);
                text = "Priorit\u00E0";
                texts.Refresh();
                headers.Add(column.Header);
            });

            Assert.Equal(["Priority", "Priorit\u00E0"], headers);
        }

        [Fact]
        public void ApplyLanguage_RefreshesTheTexts()
        {
            var before = LocalizedTexts.Instance.Revision;

            new LocalizationService(NullLogger<LocalizationService>.Instance).ApplyLanguage("it-IT");

            Assert.True(LocalizedTexts.Instance.Revision > before);
        }

        // A DynamicResource on a DataGrid column is read once: the column is not in the element tree.
        [Fact]
        public void EveryDataGridColumn_UsesTheHeaderThatFollowsTheLanguage()
        {
            var views = Path.Combine(AppContext.BaseDirectory, "..", "..", "..", "..", "..", "Views");
            var columns = Directory.GetFiles(views, "*.xaml")
                .SelectMany(file => Regex.Matches(File.ReadAllText(file), @"<DataGrid\w+Column\b[^>]*").Select(match => match.Value))
                .Where(column => column.Contains("Header=", StringComparison.Ordinal))
                .ToList();

            Assert.NotEmpty(columns);
            Assert.All(columns, column => Assert.Contains("Header=\"{helpers:ColumnText ", column, StringComparison.Ordinal));
        }

        [Theory]
        [InlineData(ProcessPriorityClass.Idle, "Low")] // the name Task Manager and the menu of the page use
        [InlineData(ProcessPriorityClass.AboveNormal, "Above Normal")]
        [InlineData("High", "High")] // associations store the name
        [InlineData(ProcessPriorityClass.RealTime, "RealTime")]
        [InlineData((ProcessPriorityClass)0, "")] // could not be read
        [InlineData(null, "")]
        public void Priority_IsShownWithTheTextOfTheMenu(object? value, string expected) =>
            Assert.Equal(expected, LocalizedTexts.Priority(value));

        [Theory]
        [InlineData("DED574B5-45A0-4F42-8737-46345C09C238", "Best performance")]
        [InlineData("00000000-0000-0000-0000-000000000000", "Balanced")]
        [InlineData(null, "")] // the rule leaves the mode as it is
        [InlineData("not a mode", "")]
        public void PowerMode_IsShownWithTheNameOfTheSelector(string? value, string expected) =>
            Assert.Equal(expected, LocalizedTexts.PowerMode(value));

        // A cell template sets the text on a TextBlock; a text column sets it on its Binding.
        [Fact]
        public void PowerModeText_WorksOnATextBlockAndOnAColumn()
        {
            string? shown = null;
            object? columnBinding = null;

            RunOnStaThread(() =>
            {
                var text = new TextBlock { DataContext = new { Mode = "ded574b5-45a0-4f42-8737-46345c09c238" } };
                var column = new DataGridTextColumn();
                var extension = new PowerModeTextExtension("Mode");

                text.SetValue(TextBlock.TextProperty, extension.ProvideValue(new Target(text, TextBlock.TextProperty)));
                columnBinding = extension.ProvideValue(new Target(column, typeof(DataGridBoundColumn).GetProperty(nameof(column.Binding))!));
                shown = text.Text;
            });

            Assert.Equal("Best performance", shown);
            Assert.IsType<MultiBinding>(columnBinding);
        }

        private sealed class Target(object target, object property) : IServiceProvider, IProvideValueTarget
        {
            public object TargetObject => target;

            public object TargetProperty => property;

            public object? GetService(Type serviceType) => serviceType == typeof(IProvideValueTarget) ? this : null;
        }

        private static void RunOnStaThread(Action action)
        {
            Exception? failure = null;
            var thread = new Thread(() =>
            {
                try
                {
                    action();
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
