namespace ThreadPilot.Core.Tests
{
    using ThreadPilot.Services;

    public sealed class SystemTweaksServiceTests
    {
        [Theory]
        [InlineData(true, null, 100u)]
        [InlineData(true, 0u, 100u)]
        [InlineData(false, 0u, 0u)]
        [InlineData(false, 5u, 5u)]
        [InlineData(false, null, 10u)]
        [InlineData(false, 100u, 10u)]
        public void GetCoreParkingAcValue_WhenDisabled_RestoresRecordedOriginal(bool enabled, uint? original, uint expected)
        {
            Assert.Equal(expected, SystemTweaksService.GetCoreParkingAcValue(enabled, original));
        }

        [Fact]
        public void GetCoreParkingSchemes_WithPowerMode_IncludesTheModeThatOverridesThePlan()
        {
            var plan = new Guid("381b4222-f694-41f0-9685-ff5bb260df2e");
            var bestPerformance = new Guid("ded574b5-45a0-4f42-8737-46345c09c238");

            Assert.Equal([plan], SystemTweaksService.GetCoreParkingSchemes(plan, Guid.Empty));
            Assert.Equal([plan, bestPerformance], SystemTweaksService.GetCoreParkingSchemes(plan, bestPerformance));
        }

        [Fact]
        public void GetHighSchedulingCategoryRegistryValue_WhenEnabled_ReturnsHigh()
        {
            var value = SystemTweaksService.GetHighSchedulingCategoryRegistryValue(enabled: true);

            Assert.Equal("High", value);
        }

        [Fact]
        public void GetHighSchedulingCategoryRegistryValue_WhenDisabled_KeepsDefaultRevertValue()
        {
            var value = SystemTweaksService.GetHighSchedulingCategoryRegistryValue(enabled: false);

            Assert.Equal("Medium", value);
        }

        [Fact]
        public void GetPointerPrecisionValues_WhenDisabled_ClearsAccelerationAndThresholds()
        {
            var values = SystemTweaksService.GetPointerPrecisionValues(enabled: false, [6, 10, 1]);

            Assert.Equal([0, 0, 0], values);
        }

        [Fact]
        public void GetPointerPrecisionValues_WhenEnabled_RestoresWindowsDefaultsAfterDisable()
        {
            var values = SystemTweaksService.GetPointerPrecisionValues(enabled: true, [0, 0, 0]);

            Assert.Equal([6, 10, 1], values);
        }

        [Fact]
        public void GetPointerPrecisionValues_WhenEnabled_PreservesExistingNonZeroValues()
        {
            var values = SystemTweaksService.GetPointerPrecisionValues(enabled: true, [4, 8, 2]);

            Assert.Equal([4, 8, 2], values);
        }

        [Theory]
        [InlineData(2, true, true, null)]
        [InlineData(1, false, false, null)]
        [InlineData(1, true, false, "Restart required")]
        [InlineData(2, false, true, "Restart required")]
        [InlineData(null, true, true, null)]
        [InlineData(0, false, false, null)]
        public void DescribeHags_ShowsThePreferenceAndARestartWhenItDiffersFromWhatRuns(int? preference, bool running, bool expectedEnabled, string? expectedText)
        {
            var status = SystemTweaksService.DescribeHags(preference, running);

            Assert.True(status.IsAvailable);
            Assert.Equal(expectedEnabled, status.IsEnabled);
            Assert.Equal(expectedText, status.StatusText);
        }

        [Fact]
        public void DescribeHags_IsUnavailableWithoutASupportingAdapter() =>
            Assert.False(SystemTweaksService.DescribeHags(2, running: null).IsAvailable);

        [Theory]
        [InlineData("SwapEffectUpgradeEnable=0;VRROptimizeEnable=0;AutoHDREnable=0;", true, "SwapEffectUpgradeEnable=1;VRROptimizeEnable=0;AutoHDREnable=0;")]
        [InlineData("SwapEffectUpgradeEnable=1;VRROptimizeEnable=0;AutoHDREnable=0;", false, "SwapEffectUpgradeEnable=0;VRROptimizeEnable=0;AutoHDREnable=0;")]
        [InlineData("AutoHDREnable=1;", true, "SwapEffectUpgradeEnable=1;AutoHDREnable=1;")]
        [InlineData(null, false, "SwapEffectUpgradeEnable=0;")]
        public void WithSwapEffectUpgrade_ChangesOnlyThatPair_LikeWindowsSettings(string? settings, bool enabled, string expected)
        {
            var written = SystemTweaksService.WithSwapEffectUpgrade(settings, enabled);

            Assert.Equal(expected, written);
            Assert.Equal(enabled, SystemTweaksService.IsSwapEffectUpgradeEnabled(written));
        }

        [Theory]
        [InlineData("SwapEffectUpgradeEnable=1;VRROptimizeEnable=0;AutoHDREnable=0;", "VRROptimizeEnable=0;AutoHDREnable=0;")]
        [InlineData("AutoHDREnable=1;SwapEffectUpgradeEnable=1;", "AutoHDREnable=1;")]
        [InlineData("SwapEffectUpgradeEnable=1;", null)]
        [InlineData(null, null)]
        public void WithSwapEffectUpgrade_Null_RemovesOnlyThatPair(string? settings, string? expected)
        {
            var written = SystemTweaksService.WithSwapEffectUpgrade(settings, null);

            Assert.Equal(expected, written);
            Assert.False(SystemTweaksService.HasSwapEffectUpgrade(written));
        }

        [Theory]
        [InlineData(null, false)]
        [InlineData("AutoHDREnable=1;", false)]
        [InlineData("AutoHDREnable=1;SwapEffectUpgradeEnable=1;", true)]
        [InlineData("SwapEffectUpgradeEnable=10;", false)]
        public void IsSwapEffectUpgradeEnabled_ReadsOnlyAnExplicitOne(string? settings, bool expected) =>
            Assert.Equal(expected, SystemTweaksService.IsSwapEffectUpgradeEnabled(settings));
    }
}
