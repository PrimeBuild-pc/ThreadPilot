/*
 * ThreadPilot - default process runner.
 */
namespace ThreadPilot.Services
{
    using System;
    using System.Collections.Generic;
    using System.Diagnostics;
    using System.IO;
    using System.Threading.Tasks;
    using ThreadPilot.Services.Abstractions;

    public sealed class SystemProcessRunner : IProcessRunner
    {
        public async Task<ProcessRunResult> RunAsync(string fileName, IReadOnlyList<string> arguments, TimeSpan timeout)
        {
            if (!File.Exists(fileName))
            {
                return new ProcessRunResult(-1, string.Empty, $"Executable not found: {fileName}");
            }

            var processInfo = new ProcessStartInfo
            {
                FileName = fileName,
                UseShellExecute = false,
                CreateNoWindow = true,
                RedirectStandardOutput = true,
                RedirectStandardError = true,
            };

            foreach (var argument in arguments)
            {
                processInfo.ArgumentList.Add(argument);
            }

            using var process = Process.Start(processInfo);
            if (process == null)
            {
                return new ProcessRunResult(-1, string.Empty, $"Could not start process: {fileName}");
            }

            var outputTask = process.StandardOutput.ReadToEndAsync();
            var errorTask = process.StandardError.ReadToEndAsync();
            var finished = Task.WhenAll(process.WaitForExitAsync(), outputTask, errorTask);

            // The timeout also covers the output: a child can keep the pipes open after the process ends,
            // and a process stuck in a driver survives Kill.
            if (await Task.WhenAny(finished, Task.Delay(timeout)).ConfigureAwait(false) != finished)
            {
                if (process.HasExited)
                {
                    return new ProcessRunResult(process.ExitCode, Completed(outputTask), Completed(errorTask));
                }

                try
                {
                    process.Kill(entireProcessTree: true);
                }
                catch
                {
                    // Best-effort kill for timed-out processes.
                }

                await Task.WhenAny(outputTask, Task.Delay(TimeSpan.FromSeconds(1))).ConfigureAwait(false);
                return new ProcessRunResult(-1, Completed(outputTask), $"Process timeout after {timeout.TotalSeconds} seconds");
            }

            await finished.ConfigureAwait(false);
            return new ProcessRunResult(process.ExitCode, await outputTask.ConfigureAwait(false), await errorTask.ConfigureAwait(false));
        }

        private static string Completed(Task<string> output) => output.IsCompletedSuccessfully ? output.Result : string.Empty;
    }
}
