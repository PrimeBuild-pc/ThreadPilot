namespace ThreadPilot.Core.Tests;

using Microsoft.Win32;
using ThreadPilot.Services;

public sealed class RegistryTweakHistoryTests
{
    [Fact]
    public void RestoreRequiresTheSameValueAndRegistryTypeThreadPilotWrote()
    {
        var original = new RegistryTweakHistory.RegistryValue("1", RegistryValueKind.DWord);
        var written = new RegistryTweakHistory.RegistryValue("2", RegistryValueKind.DWord);
        Assert.True(RegistryTweakHistory.ShouldRestore(written, original, written));
        Assert.False(RegistryTweakHistory.ShouldRestore(original, original, written));
        Assert.False(RegistryTweakHistory.ShouldRestore(new("2", RegistryValueKind.String), original, written));
        Assert.False(RegistryTweakHistory.ShouldRestore(default, original, written));
        Assert.True(RegistryTweakHistory.ShouldRestore(written, default, written));
    }

    [Fact]
    public void BinaryValuesUseStableLowercaseHexAndRoundTrip()
    {
        var bytes = new byte[] { 0x10, 0, 0, 0, 0, 0, 0, 0xAB };
        var value = RegistryTweakHistory.RegistryValue.From(bytes, RegistryValueKind.Binary);
        Assert.Equal(new RegistryTweakHistory.RegistryValue("10000000000000ab", RegistryValueKind.Binary), value);
        Assert.Equal(bytes, value.ToObject());
        Assert.Equal(value, RegistryTweakHistory.RegistryValue.From((byte[])value.ToObject()!, RegistryValueKind.Binary));
        Assert.Equal(value, System.Text.Json.JsonSerializer.Deserialize<RegistryTweakHistory.RegistryValue>(System.Text.Json.JsonSerializer.Serialize(value)));
        Assert.Null(default(RegistryTweakHistory.RegistryValue).ToObject());
    }

    [Fact]
    public void BinaryRestoreRequiresTheExactBytesThreadPilotWrote()
    {
        var written = RegistryTweakHistory.RegistryValue.From(new byte[] { 0x10, 0, 0, 0, 0, 0, 0, 0 }, RegistryValueKind.Binary);
        var other = RegistryTweakHistory.RegistryValue.From(new byte[] { 0x20, 0, 0, 0, 0, 0, 0, 0 }, RegistryValueKind.Binary);
        var sameNumberAsQword = new RegistryTweakHistory.RegistryValue("16", RegistryValueKind.QWord);
        Assert.True(RegistryTweakHistory.ShouldRestore(written, default, written));
        Assert.False(RegistryTweakHistory.ShouldRestore(other, default, written));
        Assert.False(RegistryTweakHistory.ShouldRestore(sameNumberAsQword, default, written));
        Assert.Throws<InvalidOperationException>(() => RegistryTweakHistory.RegistryValue.From(new byte[1], RegistryValueKind.DWord));
    }
}
