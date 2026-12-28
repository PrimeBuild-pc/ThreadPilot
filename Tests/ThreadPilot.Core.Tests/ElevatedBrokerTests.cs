namespace ThreadPilot.Core.Tests
{
    using System.ComponentModel;
    using System.Diagnostics;
    using System.Runtime.InteropServices;
    using System.Security.Principal;
    using ThreadPilot.Cli.Protocol;
    using ThreadPilot.Services;

    public sealed class ElevatedBrokerTests
    {
        private const string User = "S-1-5-21-1-2-3-1001";

        [Theory]
        [InlineData("launch", "--launched-via-task")]
        [InlineData("sign-in", "--launched-via-task --autostart")]
        [InlineData("sign-in-tray", "--launched-via-task --autostart --start-minimized")]
        public void AppArguments_AreFixedPerMode(string mode, string expected) =>
            Assert.Equal(expected, ElevatedBroker.AppArguments([mode, User]));

        [Theory]
        [InlineData]
        [InlineData("launch")]
        [InlineData("launch", "someone")]
        [InlineData("launch", "BA")] // an SDDL alias, not what the task contains
        [InlineData("launch", User, "--smoke-test")]
        [InlineData("--smoke-test", User)]
        [InlineData(User, "launch")]
        public void AnythingElse_IsRefused(params string[] arguments)
        {
            Assert.Null(ElevatedBroker.AppArguments(arguments));
            Assert.Equal(ElevatedBroker.BadArguments, ElevatedBroker.Run(arguments));
        }

        [Fact]
        public void StartedByAnyoneButSystem_IsRefused()
        {
            using var identity = WindowsIdentity.GetCurrent();
            Assert.Equal(ElevatedBroker.AccessDenied, ElevatedBroker.Run([LaunchTask.LaunchMode, identity.User!.Value]));
        }

        [Fact]
        public void Program_RunsTheBrokerBeforeTheAppIsLoaded()
        {
            Assert.Equal(ElevatedBroker.BadArguments, Program.Main([LaunchTask.BrokerArgument]));
            Assert.Equal(typeof(Program), typeof(App).Assembly.EntryPoint!.DeclaringType);
        }

        [Fact]
        public void Retry_WaitsForTheSessionAtSignIn_ButNotForever()
        {
            var attempts = 0;
            Assert.Equal(0, ElevatedBroker.Retry(() => ++attempts < 4 ? throw new Win32Exception(2) : 0, ElevatedBroker.SignInWait, _ => { }));
            Assert.Equal(4, attempts);

            attempts = 0;
            var waited = TimeSpan.Zero;
            Assert.Equal(ElevatedBroker.NotFound, ElevatedBroker.Retry(
                () =>
                {
                    attempts++;
                    return ElevatedBroker.NotFound;
                },
                ElevatedBroker.SignInWait,
                time => waited += time));
            Assert.Equal(ElevatedBroker.SignInWait, waited);
            Assert.Equal(61, attempts);

            // A click has a UAC prompt waiting behind it: one attempt.
            Assert.Equal(5, ElevatedBroker.Retry(() => throw new Win32Exception(5), TimeSpan.Zero, _ => Assert.Fail("must not wait")));
        }

        [Fact]
        public void BuildEnvironment_KeepsMachineVariables_AndDropsThoseOfTheRuntime()
        {
            var machine = new Dictionary<string, string>
            {
                ["SystemRoot"] = @"C:\Windows",
                ["Path"] = @"C:\Windows\System32",
                ["USERPROFILE"] = @"C:\Windows\System32\config\systemprofile",
                ["TEMP"] = @"C:\Windows\TEMP",
                ["DOTNET_STARTUP_HOOKS"] = @"C:\x.dll",
                ["dotnet_bundle_extract_base_dir"] = @"C:\x",
                ["CORECLR_ENABLE_PROFILING"] = "1",
                ["COR_PROFILER_PATH"] = @"C:\x.dll",
                ["COMPlus_Version"] = "1",
                ["COREHOST_TRACE"] = "1",
            };

            var environment = ElevatedBroker.BuildEnvironment(machine, "PC", "Ann", @"C:\Users\Ann", @"C:\Users\Ann\AppData\Roaming", @"C:\Users\Ann\AppData\Local");

            Assert.Equal(
                ["APPDATA", "HOMEDRIVE", "HOMEPATH", "LOCALAPPDATA", "Path", "SystemRoot", "TEMP", "TMP", "USERDOMAIN", "USERNAME", "USERPROFILE"],
                environment.Keys);
            Assert.Equal(@"C:\Users\Ann", environment["USERPROFILE"]);
            Assert.Equal(@"C:\Users\Ann\AppData\Local\Temp", environment["TEMP"]);
            Assert.Equal("C:", environment["HOMEDRIVE"]);
            Assert.Equal(@"\Users\Ann", environment["HOMEPATH"]);
            Assert.Equal("A=1\0B=2\0\0", ElevatedBroker.EnvironmentBlock(new Dictionary<string, string> { ["A"] = "1", ["B"] = "2" }));
        }

        [Fact]
        public void StartWithToken_StartsTheProgramWithTheCleanEnvironmentOnly()
        {
            const string inherited = "THREADPILOT_TEST_INHERITED";
            var output = Path.Combine(Path.GetTempPath(), $"threadpilot-broker-{Guid.NewGuid():N}.txt");
            var machine = ElevatedBroker.OwnEnvironment()
                .Where(variable => variable.Key.Equals("SystemRoot", StringComparison.OrdinalIgnoreCase))
                .Append(KeyValuePair.Create("DOTNET_STARTUP_HOOKS", @"C:\x.dll"))
                .Append(KeyValuePair.Create("THREADPILOT_TEST_MACHINE", "yes"))
                .ToArray();
            using var identity = WindowsIdentity.GetCurrent();
            var token = ElevatedBroker.ToPrimary(identity.Token);
            Environment.SetEnvironmentVariable(inherited, "no");
            try
            {
                // The code the broker uses, with this process's own rights.
                Assert.NotEqual(0, ElevatedBroker.StartWithToken(token, Path.Combine(Environment.SystemDirectory, "cmd.exe"), $"/d /c set > \"{output}\"", machine));

                var text = string.Empty;
                var watch = Stopwatch.StartNew();
                while (!text.Contains("USERPROFILE=", StringComparison.OrdinalIgnoreCase) && watch.Elapsed < TimeSpan.FromSeconds(20))
                {
                    Thread.Sleep(50);
                    try
                    {
                        text = File.ReadAllText(output);
                    }
                    catch (IOException)
                    {
                        // Not written yet.
                    }
                }

                Assert.Contains("THREADPILOT_TEST_MACHINE=yes", text);
                Assert.Contains("APPDATA=" + Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), text, StringComparison.OrdinalIgnoreCase);
                Assert.DoesNotContain(inherited, text);
                Assert.DoesNotContain("DOTNET_", text, StringComparison.OrdinalIgnoreCase);
            }
            finally
            {
                Environment.SetEnvironmentVariable(inherited, null);
                CloseHandle(token);
                File.Delete(output);
            }
        }

        [Theory]
        [InlineData(@"{PF}\ThreadPilot\ThreadPilot.exe", true)]
        [InlineData(@"{PF}\..\Users\Public\ThreadPilot.exe", false)]
        [InlineData(@"{PF} Evil\ThreadPilot.exe", false)]
        [InlineData(@"C:\Users\Someone\Downloads\ThreadPilot\ThreadPilot.exe", false)]
        [InlineData(@"ThreadPilot.exe", false)]
        [InlineData(@"\ThreadPilot.exe", false)]
        [InlineData("", false)]
        public void InstallPath_OnlyAcceptsProgramFiles(string path, bool expected)
        {
            path = path.Replace("{PF}", Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles));
            Assert.Equal(expected, InstallPath.IsProtected(path));
            Assert.False(InstallPath.IsProtectedWithoutLinks(path + ".missing"));
        }

        [Fact]
        public void InstallPath_RefusesAJunctionOnTheWay()
        {
            var root = Directory.CreateTempSubdirectory("threadpilot-junction-").FullName;
            try
            {
                var real = Directory.CreateDirectory(Path.Combine(root, "real")).FullName;
                File.WriteAllText(Path.Combine(real, "app.exe"), string.Empty);
                using (var mklink = Process.Start(new ProcessStartInfo("cmd.exe", $"/d /c mklink /J \"{root}\\link\" \"{real}\"") { CreateNoWindow = true, UseShellExecute = false })!)
                {
                    mklink.WaitForExit();
                }

                Assert.True(File.Exists(Path.Combine(root, "link", "app.exe")));
                Assert.True(InstallPath.ExistsWithoutLinks(Path.Combine(real, "app.exe"), root));
                Assert.False(InstallPath.ExistsWithoutLinks(Path.Combine(root, "link", "app.exe"), root));
                Assert.False(InstallPath.ExistsWithoutLinks(Path.Combine(real, "missing.exe"), root));
            }
            finally
            {
                Directory.Delete(Path.Combine(root, "link"));
                Directory.Delete(root, recursive: true);
            }
        }

        [DllImport("kernel32.dll")]
        private static extern bool CloseHandle(IntPtr handle);
    }
}
