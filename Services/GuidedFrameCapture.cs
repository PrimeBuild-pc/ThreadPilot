namespace ThreadPilot.Services;

using System.ComponentModel;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Security.Cryptography;
using Microsoft.VisualBasic.FileIO;

internal static class GuidedFrameCapture
{
    // The containing app is elevated. Execute only the tested upstream console from Program Files.
    internal static readonly string RecorderPath = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles),
        @"Intel\PresentMon\PresentMonConsoleApplication\PresentMon-2.6.0-x64.exe");
    private const string RecorderHash = "B2A706BC6AD475749E3B7E3409263AA1E6906D45BDCF993F6DBC0F660188F1AF";

    internal static async Task<int> RunAsync(string executable, TextWriter output, Task startSegment,
        IProgress<string> status, CancellationToken cancel)
    {
        using var image = File.OpenRead(RecorderPath);
        if (Convert.ToHexString(await SHA256.HashDataAsync(image, cancel)) != RecorderHash)
            throw new InvalidDataException("This capture requires the tested Intel PresentMon 2.6.0 x64 console.");
        using var deadline = CancellationTokenSource.CreateLinkedTokenSource(cancel);
        deadline.CancelAfter(TimeSpan.FromMinutes(2));
        var probe = new GameBoostProcessProbe();
        status.Report("Armed · waiting for the selected game executable (2 minutes).");
        using var target = await FindGameAsync(executable, deadline.Token);
        var pid = target.Id;
        var identity = target.StartTime.ToUniversalTime().Ticks;
        using var linked = CancellationTokenSource.CreateLinkedTokenSource(cancel);
        linked.CancelAfter(TimeSpan.FromMinutes(2));
        using var handle = probe.TryOpen(pid, identity, () =>
        {
            try { linked.Cancel(); } catch (ObjectDisposedException) { }
            return Task.CompletedTask;
        }) ?? throw new InvalidOperationException("Game exited or its identity could not be verified.");

        string session = $"ThreadPilot-{Guid.NewGuid():N}";
        status.Report($"PID {pid} · waiting for frames. Frames before attachment are outside this capture.");
        using var recorder = StartRecorder(session, "--process_id", pid.ToString(CultureInfo.InvariantCulture),
            "--output_stdout", "--no_console_stats", "--v1_metrics", "--terminate_on_proc_exit", "--timed", "125", "--terminate_after_timed");
        var errors = recorder.StandardError.ReadToEndAsync();
        try
        {
            var token = linked.Token;
            string? header = await recorder.StandardOutput.ReadLineAsync(token);
            if (header == null) throw new InvalidDataException("Zero frames. " + await errors);
            var names = Split(header);
            var columns = new FrameColumns(names);
            int timeIndex = Array.IndexOf(names, "TimeInSeconds");
            if (timeIndex < 0) throw new InvalidDataException("PresentMon capture timestamp is missing.");
            double? first = null;
            bool ready = false;
            int frames = 0;
            string? line;
            while ((line = await recorder.StandardOutput.ReadLineAsync(token)) != null)
            {
                var fields = Split(line);
                var frame = columns.Read(fields);
                if (frame.Stream.Pid != pid || frame.Ms == 0) continue;
                if (!double.TryParse(fields[timeIndex], NumberStyles.Float, CultureInfo.InvariantCulture, out var time) || !double.IsFinite(time))
                    throw new InvalidDataException("Invalid frame timestamp.");
                if (!ready)
                {
                    ready = true;
                    status.Report("Frames detected · start the 30 s segment when the scene is ready.");
                }

                if (!startSegment.IsCompletedSuccessfully) continue;
                if (!first.HasValue)
                {
                    first = time;
                    await output.WriteLineAsync(header);
                    status.Report("Measuring 30 seconds from the first selected frame.");
                }
                if (time - first >= 30) return frames;
                await output.WriteLineAsync(line);
                frames++;
            }

            throw new InvalidDataException($"{frames} measured intervals; recording ended before the segment completed. {await errors}");
        }
        catch (OperationCanceledException) when (!cancel.IsCancellationRequested)
        {
            throw new InvalidOperationException(target.HasExited ? "Game exited before the segment completed." : "Timed out waiting for frames or segment completion.");
        }
        finally
        {
            if (!recorder.HasExited)
            {
                // Ask upstream to close only our unique ETW session before releasing the consumer.
                var remainingOutput = recorder.StandardOutput.BaseStream.CopyToAsync(Stream.Null);
                using var stop = StartRecorder(session, "--terminate_existing_session");
                var stopOutput = stop.StandardOutput.ReadToEndAsync();
                var stopErrors = stop.StandardError.ReadToEndAsync();
                await WaitOrKillAsync(stop);
                await Task.WhenAll(stopOutput, stopErrors);
                await WaitOrKillAsync(recorder);
                await remainingOutput;
            }
            await errors;
        }
    }

    private static Process StartRecorder(string session, params string[] args)
    {
        var info = new ProcessStartInfo(RecorderPath)
        {
            CreateNoWindow = true, UseShellExecute = false, RedirectStandardOutput = true, RedirectStandardError = true,
            WorkingDirectory = Path.GetDirectoryName(RecorderPath)!,
        };
        info.ArgumentList.Add("--session_name");
        info.ArgumentList.Add(session);
        foreach (var arg in args) info.ArgumentList.Add(arg);
        return Process.Start(info) ?? throw new IOException("PresentMon did not start.");
    }

    private static async Task WaitOrKillAsync(Process process)
    {
        try { await process.WaitForExitAsync().WaitAsync(TimeSpan.FromSeconds(4)); }
        catch (TimeoutException)
        {
            if (!process.HasExited) process.Kill();
            await process.WaitForExitAsync();
        }
    }

    private static string[] Split(string row)
    {
        if (!row.Contains('"')) return row.Split(',');
        using var parser = new TextFieldParser(new StringReader(row));
        parser.SetDelimiters(",");
        return parser.ReadFields() ?? [];
    }

    internal static async Task<Process> FindGameAsync(string path, CancellationToken token)
    {
        using var self = Process.GetCurrentProcess();
        int session = self.SessionId;
        while (true)
        {
            token.ThrowIfCancellationRequested();
            var candidates = Process.GetProcessesByName(Path.GetFileNameWithoutExtension(path));
            Process? match = null;
            try
            {
                foreach (var candidate in candidates)
                {
                    try
                    {
                        if (candidate.SessionId != session || !string.Equals(candidate.MainModule?.FileName, path, StringComparison.OrdinalIgnoreCase))
                            continue;
                    }
                    catch (Exception ex) when (ex is InvalidOperationException or Win32Exception) { continue; }
                    if (match != null) throw new IOException("Multiple matching game instances. Close extra instances and arm again.");
                    match = candidate;
                }

                if (match != null)
                {
                    // Keep the very same process object whose path we checked.
                    candidates = candidates.Where(p => p != match).ToArray();
                    return match;
                }
            }
            finally { foreach (var candidate in candidates) candidate.Dispose(); }
            await Task.Delay(500, token);
        }
    }
}
