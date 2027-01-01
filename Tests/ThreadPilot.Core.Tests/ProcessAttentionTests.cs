namespace ThreadPilot.Core.Tests
{
    using System.IO;
    using System.Net;
    using ThreadPilot.Models;
    using ThreadPilot.Services;

    public sealed class ProcessAttentionTests
    {
        private static readonly ProcessAttentionFolders Folders = new(
            @"C:\Windows",
            [@"C:\Users\me\AppData\Local\Temp", @"C:\Windows\Temp"],
            @"C:\ProgramData",
            @"C:\Users\Public");

        [Theory]
        [InlineData(@"C:\Users\me\svchost.exe", ProcessSignatureState.Valid, false, ProcessAttentionReasons.SystemNameOutsideItsFolder)]
        [InlineData(@"C:\Windows\Temp\lsass.exe", ProcessSignatureState.Unknown, false, ProcessAttentionReasons.SystemNameOutsideItsFolder)]
        [InlineData(@"C:\Program Files\App\app.exe", ProcessSignatureState.Invalid, false, ProcessAttentionReasons.InvalidSignature)]
        [InlineData(@"C:\$Recycle.Bin\S-1-5-21\$R1.exe", ProcessSignatureState.Valid, false, ProcessAttentionReasons.RunsFromRecycleBin)]
        [InlineData(@"D:\mail\fattura.pdf.exe", ProcessSignatureState.Valid, false, ProcessAttentionReasons.DoubleExtension)]
        [InlineData(@"D:\mail\foto.jpg   .scr", ProcessSignatureState.Unknown, false, ProcessAttentionReasons.DoubleExtension)]
        [InlineData(@"C:\Users\me\AppData\Local\Temp\x.exe", ProcessSignatureState.Unsigned, false, ProcessAttentionReasons.UnsignedInTemp)]
        [InlineData(@"C:\Users\me\Downloads\x.exe", ProcessSignatureState.Unsigned, true, ProcessAttentionReasons.UnsignedWithPublicConnection)]
        [InlineData(@"C:\Users\me\AppData\Roaming\x.exe", ProcessSignatureState.Unsigned, true, ProcessAttentionReasons.UnsignedWithPublicConnection)]
        [InlineData(@"C:\ProgramData\x\x.exe", ProcessSignatureState.Unsigned, true, ProcessAttentionReasons.UnsignedWithPublicConnection)]
        [InlineData(@"C:\Users\Public\x.exe", ProcessSignatureState.Unsigned, true, ProcessAttentionReasons.UnsignedWithPublicConnection)]

        // Never on one weak signal, and unknown is not suspicious.
        [InlineData(@"C:\Users\me\Downloads\x.exe", ProcessSignatureState.Unsigned, false, ProcessAttentionReasons.None)]
        [InlineData(@"C:\Games\x.exe", ProcessSignatureState.Unsigned, true, ProcessAttentionReasons.None)]
        [InlineData(@"C:\Users\me\AppData\Local\Temp\x.exe", ProcessSignatureState.Unknown, true, ProcessAttentionReasons.None)]
        [InlineData(@"C:\Users\me\AppData\Local\Temp\setup.exe", ProcessSignatureState.Valid, true, ProcessAttentionReasons.None)]
        [InlineData(@"C:\Windows\System32\svchost.exe", ProcessSignatureState.Valid, true, ProcessAttentionReasons.None)]
        [InlineData(@"c:\windows\syswow64\DllHost.exe", ProcessSignatureState.Unknown, false, ProcessAttentionReasons.None)]
        [InlineData(@"C:\Windows\explorer.exe", ProcessSignatureState.Valid, false, ProcessAttentionReasons.None)]
        [InlineData(@"C:\Program Files\dotnet\my.app.exe", ProcessSignatureState.Unsigned, true, ProcessAttentionReasons.None)]
        [InlineData("", ProcessSignatureState.Unsigned, true, ProcessAttentionReasons.None)]
        [InlineData("svchost.exe", ProcessSignatureState.Unsigned, true, ProcessAttentionReasons.None)]
        public void Evaluate_FollowsTheRules(string path, ProcessSignatureState signature, bool connected, ProcessAttentionReasons expected)
        {
            Assert.Equal(expected, ProcessAttentionRules.Evaluate(path, signature, connected, Folders));
        }

        [Theory]
        [InlineData(@"\\?\C:\Windows\System32\conhost.exe", @"C:\Windows\System32\conhost.exe")]
        [InlineData(@"\??\C:\Windows\System32\csrss.exe", @"C:\Windows\System32\csrss.exe")]
        [InlineData(@"\\?\UNC\server\share\x.exe", @"\\?\UNC\server\share\x.exe")]
        public void NormalizePath_DropsTheDevicePrefixes(string path, string expected)
        {
            Assert.Equal(expected, ProcessAttentionRules.NormalizePath(path));
        }

        [Theory]
        [InlineData(ProcessAttentionReasons.None, ProcessAttentionLevel.None)]
        [InlineData(ProcessAttentionReasons.UnsignedInTemp, ProcessAttentionLevel.Review)]
        [InlineData(ProcessAttentionReasons.UnsignedWithPublicConnection, ProcessAttentionLevel.Review)]
        [InlineData(ProcessAttentionReasons.DoubleExtension, ProcessAttentionLevel.Warning)]
        [InlineData(ProcessAttentionReasons.UnsignedInTemp | ProcessAttentionReasons.InvalidSignature, ProcessAttentionLevel.Warning)]
        public void LevelOf_TakesTheStrongestReason(ProcessAttentionReasons reasons, ProcessAttentionLevel expected)
        {
            Assert.Equal(expected, ProcessAttentionRules.LevelOf(reasons));
        }

        [Theory]
        [InlineData("8.8.8.8", true)]
        [InlineData("172.32.0.1", true)]
        [InlineData("2001:4860:4860::8888", true)]
        [InlineData("::ffff:1.1.1.1", true)]
        [InlineData("127.0.0.1", false)]
        [InlineData("10.1.2.3", false)]
        [InlineData("100.64.0.1", false)]
        [InlineData("172.16.0.1", false)]
        [InlineData("192.168.1.1", false)]
        [InlineData("169.254.1.1", false)]
        [InlineData("224.0.0.251", false)]
        [InlineData("0.0.0.0", false)]
        [InlineData("::1", false)]
        [InlineData("fe80::1", false)]
        [InlineData("fd00::1", false)]
        [InlineData("::ffff:192.168.1.1", false)]
        public void IsPublicAddress_ExcludesThisPcAndTheLocalNetwork(string address, bool expected)
        {
            Assert.Equal(expected, ProcessAttentionRules.IsPublicAddress(IPAddress.Parse(address)));
        }

        [Fact]
        public void InspectOffline_CountsCatalogSignaturesAndTellsUnsignedApart()
        {
            var system = Path.Combine(Environment.SystemDirectory, "cmd.exe");

            Assert.Equal(ProcessSignatureState.Valid, WindowsAuthenticodeTrustProvider.InspectOffline(system));
            Assert.Equal(
                ProcessSignatureState.Unsigned,
                WindowsAuthenticodeTrustProvider.InspectOffline(typeof(ProcessAttentionTests).Assembly.Location));
            Assert.Equal(ProcessSignatureState.Unknown, WindowsAuthenticodeTrustProvider.InspectOffline(system + ".missing"));
        }

        [Fact]
        public void Evaluate_ReadsAFileAgainOnlyWhenItChanges()
        {
            var path = Path.Combine(Path.GetTempPath(), $"threadpilot-{Guid.NewGuid():N}.exe");
            var inspections = 0;
            var service = new ProcessAttentionService(_ =>
            {
                inspections++;
                return ProcessSignatureState.Unsigned;
            });
            try
            {
                File.WriteAllText(path, "one");
                var first = service.Evaluate(path, false);
                var again = service.Evaluate(path, false);
                File.WriteAllText(path, "two, longer");
                var changed = service.Evaluate(path, false);

                Assert.Equal(ProcessAttentionReasons.UnsignedInTemp, first.Reasons);
                Assert.Equal(first, again);
                Assert.NotEqual(first.Sha256, changed.Sha256);
                Assert.Equal(2, inspections);
            }
            finally
            {
                File.Delete(path);
            }

            Assert.Equal(ProcessAttentionAssessment.Nothing, service.Evaluate(path, false));
        }

        [Fact]
        public void GetProcessIdsWithPublicConnections_ReadsTheTcpTables()
        {
            Assert.NotNull(new ProcessAttentionService().GetProcessIdsWithPublicConnections());
        }
    }
}
