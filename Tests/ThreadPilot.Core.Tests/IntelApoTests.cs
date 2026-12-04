namespace ThreadPilot.Core.Tests
{
    using ThreadPilot.Services;

    public sealed class IntelApoTests
    {
        [Theory]
        [InlineData("Intel(R) Core(TM) i7-14700K", 8, IntelApoSupportLevel.Full)]
        [InlineData("Intel(R) Core(TM) i9-14900KS", 8, IntelApoSupportLevel.Full)]
        [InlineData("Intel(R) Core(TM) Ultra 7 265K", 8, IntelApoSupportLevel.Full)]
        [InlineData("Intel(R) Core(TM) i5-13400", 6, IntelApoSupportLevel.Limited)]
        [InlineData("Intel(R) Core(TM) i9-12900K", 8, IntelApoSupportLevel.Limited)]
        [InlineData("Intel(R) Core(TM) Ultra 5 225", 6, IntelApoSupportLevel.Limited)]
        [InlineData("Intel(R) Core(TM) i5-12400", 6, IntelApoSupportLevel.Limited)]
        [InlineData("Intel(R) Core(TM) i3-13100", 4, IntelApoSupportLevel.None)]
        [InlineData("Intel(R) Core(TM) i7-14700K", 4, IntelApoSupportLevel.None)]
        [InlineData("Intel(R) Core(TM) i9-11900K", 8, IntelApoSupportLevel.None)]
        [InlineData("AMD Ryzen 7 5800X3D 8-Core Processor", 8, IntelApoSupportLevel.None)]
        [InlineData(null, 8, IntelApoSupportLevel.None)]
        public void Classify_NeedsAListedIntelCpuWithSixPCores(string? cpu, int performanceCores, IntelApoSupportLevel expected) =>
            Assert.Equal(expected, IntelApo.Classify(cpu, performanceCores));

        [Fact]
        public void ToAppUserModelId_KeepsNameAndPublisher()
        {
            Assert.Equal(
                "AppUp.IntelApplicationOptimization_8j3eq9eme6ctt!App",
                IntelApo.ToAppUserModelId("AppUp.IntelApplicationOptimization_1.0.0.0_x64__8j3eq9eme6ctt", null));
            Assert.Equal("Pkg_pub!Main", IntelApo.ToAppUserModelId("Pkg_2.1.0.0_neutral__pub", "Main"));
        }
    }
}
