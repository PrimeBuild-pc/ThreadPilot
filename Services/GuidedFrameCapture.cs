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
    internal const string ReadyStatus = "CaptureComparison_Ready";

    // The accepted console builds, newest first: 2.6.1 is what winget installs today.
    private static readonly (string Version, string Hash)[] Recorders =
    [
        ("2.6.1", "809C339627136CB618B1C702A330045614D90BED42A9A4C74F0D817D8142845A"),
        ("2.6.0", "B2A706BC6AD475749E3B7E3409263AA1E6906D45BDCF993F6DBC0F660188F1AF"),
    ];

    internal static async Task<int> RunAsync(string executable, TextWriter output, Task startSegment,
        IProgress<string> status, CancellationToken cancel, Action<int>? onTarget = null,
        Action? onSegment = null, Action<FrameStream, CapturedFrame>? onFrame = null)
    {
        // Status and error texts are resource keys; the window translates them.
        using var image = await OpenRecorderAsync(cancel);
        var path = image.Name;
        using var deadline = CancellationTokenSource.CreateLinkedTokenSource(cancel);
        deadline.CancelAfter(TimeSpan.FromMinutes(2));
        var probe = new GameBoostProcessProbe();
        status.Report("CaptureComparison_Armed");
        using var target = await FindGameAsync(executable, deadline.Token);
        var pid = target.Id;
        onTarget?.Invoke(pid);
        var identity = target.StartTime.ToUniversalTime().Ticks;
        using var linked = CancellationTokenSource.CreateLinkedTokenSource(cancel);
        using var handle = probe.TryOpen(pid, identity, () =>
        {
            try { linked.Cancel(); } catch (ObjectDisposedException) { }
            return Task.CompletedTask;
        }) ?? throw new InvalidOperationException("CaptureComparison_GameExited");

        status.Report("CaptureComparison_WaitingFrames");
        try
        {
            // Real games can take minutes of intros and loading before a repeatable scene. Each waiting
            // session stays --timed, so a ThreadPilot crash never leaves ETW running for more than ~125 s.
            using (var waiting = CancellationTokenSource.CreateLinkedTokenSource(linked.Token))
            {
                waiting.CancelAfter(TimeSpan.FromMinutes(10));
                while (!startSegment.IsCompletedSuccessfully)
                    await RecordAsync(path, pid, 125, null, startSegment, status, waiting.Token);
            }

            // A fresh session for the segment, so it never runs into the end of a waiting session.
            linked.CancelAfter(TimeSpan.FromSeconds(60));
            // Before the recorder starts, so whatever watches the segment covers every frame of it.
            onSegment?.Invoke();
            var mark = SuspendMark.Now();
            try
            {
                var frames = await RecordAsync(path, pid, 45, output, startSegment, status, linked.Token, onFrame);
                if (!mark.Slept) return frames;
            }
            catch (Exception) when (!cancel.IsCancellationRequested && mark.Slept)
            {
                // A recorder or timeout error caused by the sleep is reported as the sleep.
            }

            // A sleep inside the segment shows up as one huge frame: the capture cannot be compared.
            throw new InvalidOperationException("CaptureComparison_Suspended");
        }
        catch (OperationCanceledException) when (!cancel.IsCancellationRequested)
        {
            throw new InvalidOperationException(target.HasExited ? "CaptureComparison_GameExited" : "CaptureComparison_Timeout");
        }
    }

    // The handle stays open for the whole capture, so the checked file cannot be replaced while it is used.
    private static async Task<FileStream> OpenRecorderAsync(CancellationToken cancel)
    {
        foreach (var (version, hash) in Recorders)
        {
            var path = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles),
                $@"Intel\PresentMon\PresentMonConsoleApplication\PresentMon-{version}-x64.exe");
            if (!File.Exists(path)) continue;
            var image = File.OpenRead(path);
            if (Convert.ToHexString(await SHA256.HashDataAsync(image, cancel)) == hash) return image;
            image.Dispose();
        }

        throw new InvalidDataException("CaptureComparison_RecorderMissing");
    }

    // Without output: report frames and return once the segment is requested or the session ends.
    // With output: write 30 seconds from the first frame and return the interval count.
    private static async Task<int> RecordAsync(string path, int pid, int seconds, TextWriter? output, Task startSegment,
        IProgress<string> status, CancellationToken token, Action<FrameStream, CapturedFrame>? onFrame = null)
    {
        string session = $"ThreadPilot-{Guid.NewGuid():N}";
        using var recorder = StartRecorder(path, session, "--process_id", pid.ToString(CultureInfo.InvariantCulture),
            "--output_stdout", "--no_console_stats", "--v1_metrics", "--qpc_time", "--terminate_on_proc_exit",
            "--timed", seconds.ToString(CultureInfo.InvariantCulture), "--terminate_after_timed");
        var errors = recorder.StandardError.ReadToEndAsync();
        try
        {
            string? header = await recorder.StandardOutput.ReadLineAsync(token);
            if (header == null) throw new InvalidDataException("Zero frames. " + await errors);
            var names = Split(header);
            var columns = new FrameColumns(names);
            int timeIndex = Array.IndexOf(names, "TimeInSeconds");
            if (timeIndex < 0) throw new InvalidDataException("PresentMon capture timestamp is missing.");
            // The present's start on the kernel trace's clock (--qpc_time).
            int qpcIndex = Array.IndexOf(names, "QPCTime");
            if (qpcIndex < 0) throw new InvalidDataException("PresentMon capture timestamp is missing.");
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
                if (output == null)
                {
                    if (startSegment.IsCompletedSuccessfully) return 0;
                    if (!ready)
                    {
                        ready = true;
                        status.Report(ReadyStatus);
                    }

                    continue;
                }

                if (!first.HasValue)
                {
                    first = time;
                    await output.WriteLineAsync(header);
                    status.Report("CaptureComparison_Measuring");
                }
                if (time - first >= 30) return frames;
                await output.WriteLineAsync(line);
                if (long.TryParse(fields[qpcIndex], NumberStyles.None, CultureInfo.InvariantCulture, out var qpc))
                    onFrame?.Invoke(frame.Stream, new(qpc, frame.Ms));
                frames++;
            }

            if (output == null) return 0;
            throw new InvalidDataException($"{frames} measured intervals; recording ended before the segment completed. {await errors}");
        }
        finally
        {
            if (!recorder.HasExited)
            {
                // Ask upstream to close only our unique ETW session before releasing the consumer.
                var remainingOutput = recorder.StandardOutput.BaseStream.CopyToAsync(Stream.Null);
                using var stop = StartRecorder(path, session, "--terminate_existing_session");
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

    private static Process StartRecorder(string path, string session, params string[] args)
    {
        var info = new ProcessStartInfo(path)
        {
            CreateNoWindow = true, UseShellExecute = false, RedirectStandardOutput = true, RedirectStandardError = true,
            WorkingDirectory = Path.GetDirectoryName(path)!,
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
                    if (match != null) throw new IOException("CaptureComparison_MultipleInstances");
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
