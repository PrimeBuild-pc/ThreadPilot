namespace ThreadPilot.Core.Tests
{
    using System.Text.Json;
    using System.Windows.Media;
    using ThreadPilot.Helpers;
    using ThreadPilot.Models;
    using ThreadPilot.Services;

    public sealed class ColorTagTests
    {
        [Theory]
        [InlineData("30a46c", "#30A46C")]
        [InlineData(" #30A46C ", "#30A46C")]
        [InlineData("#FFF", null)]
        [InlineData("green", null)]
        [InlineData(null, null)]
        public void Normalize_AcceptsSixDigitHex(string? input, string? expected) =>
            Assert.Equal(expected, ColorTag.Normalize(input));

        [Theory]
        [InlineData("#000000")]
        [InlineData("#FFFFFF")]
        [InlineData("#FFC53D")]
        [InlineData("#8E4EC6")]
        public void Readable_ReachesTextContrastOnBothThemes(string hex)
        {
            var dark = ColorTag.Readable(ColorTag.ToColor(hex), darkBackground: true);
            var light = ColorTag.Readable(ColorTag.ToColor(hex), darkBackground: false);

            Assert.True(ColorTag.Contrast(dark, Color.FromRgb(0x2D, 0x2D, 0x2D)) >= 4.5);
            Assert.True(ColorTag.Contrast(light, Color.FromRgb(0xF0, 0xF0, 0xF0)) >= 4.5);
        }

        [Fact]
        public void Resolve_EnabledRuleWinsOverDisabledOne()
        {
            var resolver = Resolver(
                [Rule("a", enabled: true, "#30A46C"), Rule("b", enabled: false, "#E5484D")], []);

            Assert.Equal(new ProcessColorTag("#30A46C", true), resolver.Resolve(Game()));
        }

        [Fact]
        public void Resolve_DisabledRuleIsInactive()
        {
            var resolver = Resolver([Rule("a", enabled: false, "#30A46C")], []);

            Assert.Equal(new ProcessColorTag("#30A46C", false), resolver.Resolve(Game()));
        }

        [Fact]
        public void Resolve_RuleWithoutColorTakesTheOneOfTheMaskWithTheSameCpus()
        {
            var mask = new CoreMask { Name = "First two", Color = "#0090ff" };
            foreach (var on in new[] { true, true, false, false })
            {
                mask.BoolMask.Add(on);
            }

            var rule = Rule("a", enabled: true, color: null) with { ApplyAffinityOnStart = true, LegacyAffinityMask = 3 };

            Assert.Equal(new ProcessColorTag("#0090FF", true), Resolver([rule], [mask]).Resolve(Game()));
        }

        [Fact]
        public void Resolver_WithoutColorsIsEmpty()
        {
            var resolver = Resolver([Rule("a", enabled: true, color: null)], []);

            Assert.True(resolver.IsEmpty);
            Assert.Null(resolver.Resolve(Game()).Color);
        }

        [Fact]
        public void RuleJson_OmitsAnUnsetColorAndKeepsASetOne()
        {
            Assert.DoesNotContain("\"Color\"", JsonSerializer.Serialize(Rule("a", enabled: true, color: null)));

            var json = JsonSerializer.Serialize(Rule("a", enabled: true, "#30A46C"));

            Assert.Equal("#30A46C", JsonSerializer.Deserialize<PersistentProcessRule>(json)!.Color);
        }

        private static ColorTagResolver Resolver(PersistentProcessRule[] rules, CoreMask[] masks) =>
            new(new PersistentProcessRuleMatcher(), rules, [], masks);

        private static PersistentProcessRule Rule(string id, bool enabled, string? color) =>
            new() { Id = id, IsEnabled = enabled, ProcessName = "game", Color = color };

        private static ProcessModel Game() => new() { ProcessId = 1, Name = "game" };
    }
}
