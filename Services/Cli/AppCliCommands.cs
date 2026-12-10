namespace ThreadPilot.Services.Cli
{
    using System;
    using System.Diagnostics;
    using System.Reflection;
    using System.Threading;
    using System.Threading.Tasks;
    using ThreadPilot.Cli.Protocol;

    /// <summary>The "app" group: status, show the window, stop.</summary>
    public static class AppCliCommands
    {
        public static void Register(CliCommandDispatcher dispatcher, IElevationService elevation, Func<Task> showWindow, Func<Task> stop)
        {
            using var process = Process.GetCurrentProcess();
            var startedAt = new DateTimeOffset(process.StartTime);
            var version = typeof(AppCliCommands).Assembly.GetCustomAttribute<AssemblyInformationalVersionAttribute>()?.InformationalVersion ?? "unknown";
            var status = new AppStatusDto(
                version.Split('+')[0],
                CliProtocol.Version,
                Environment.ProcessId,
                elevation.IsRunningAsAdministrator(),
                startedAt,
                StoreDistribution.IsStoreBuild ? "store" : "exe");

            dispatcher.Register("app.status", CliAccess.Read, (_, _) => Task.FromResult<object?>(status));
            dispatcher.Register("app.show", CliAccess.Read, async (_, _) =>
            {
                await showWindow().ConfigureAwait(false);
                return null;
            });

            // Replies before shutting down: tp gets its answer, the app then stops on its own (it may still ask about unsaved settings).
            dispatcher.Register("app.stop", CliAccess.Write, (_, _) =>
            {
                _ = Task.Run(
                    async () =>
                    {
                        await Task.Delay(250).ConfigureAwait(false); // let the reply reach tp first
                        await stop().ConfigureAwait(false);
                    },
                    CancellationToken.None);
                return Task.FromResult<object?>(null);
            });
        }
    }
}
