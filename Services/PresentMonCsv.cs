namespace ThreadPilot.Services;

using System.Globalization;
using System.IO;
using Microsoft.VisualBasic.FileIO;

internal sealed record FrameStream(string Application, int Pid, string Chain)
{
    public override string ToString() => $"{Application} · PID {Pid} · {Chain}";
}

internal sealed record FrameSample(FrameStream Stream, double Ms, bool? Dropped);

internal sealed class FrameColumns
{
    private readonly int app, pid, chain, ms, dropped, width;

    internal FrameColumns(string[] header)
    {
        this.width = header.Length;
        this.app = Array.IndexOf(header, "Application");
        this.pid = Array.IndexOf(header, "ProcessID");
        this.chain = Array.IndexOf(header, "SwapChainAddress");
        this.ms = Array.FindIndex(header, h => string.Equals(h, "msBetweenPresents", StringComparison.OrdinalIgnoreCase));
        this.dropped = Array.IndexOf(header, "Dropped");
        if (new[] { this.app, this.pid, this.chain, this.ms }.Min() < 0 || header.Distinct(StringComparer.OrdinalIgnoreCase).Count() != header.Length)
            throw new InvalidDataException("Expected PresentMon 2.6.0 --v1_metrics (Application, ProcessID, SwapChainAddress, MsBetweenPresents).");
    }

    internal FrameSample Read(string[] row)
    {
        if (row.Length != this.width || !int.TryParse(row[this.pid], out var id) || id <= 0
            || row[this.app].Length == 0 || row[this.chain].Length == 0
            || !double.TryParse(row[this.ms], NumberStyles.Float, CultureInfo.InvariantCulture, out var value)
            || !double.IsFinite(value) || value < 0 || value > TimeSpan.FromDays(1).TotalMilliseconds)
            throw new InvalidDataException("Invalid PresentMon interval or process identity.");

        bool? lost = this.dropped < 0 ? null : row[this.dropped] switch
        {
            "1" => true, "0" => false, _ => throw new InvalidDataException("Invalid Dropped field."),
        };
        return new(new(row[this.app], id, row[this.chain]), value, lost);
    }
}

internal sealed record CaptureResult(FrameStream Stream, int Count, int? Dropped, double Seconds,
    double Median, double P99, double SpikesPerMinute, double[] Peaks)
{
    public string Summary => $"{Count:N0} present intervals · {Seconds:F1} s · median {Median:F2} ms · P99 {P99:F2} ms · {Count / Seconds:F1} FPS · {SpikesPerMinute:F1} spikes/min (>33.3 ms)"
        + (Dropped.HasValue ? $" · displayed {Count - Dropped}, dropped {Dropped}" : " · displayed/dropped unknown")
        + (Seconds < 30 ? " · short sample (<30 s)" : "");

    // Shared by every stream read from one CSV, so streams of one capture never count as independent runs.
    internal Guid Capture { get; init; } = Guid.NewGuid();
}

internal sealed class CapturePairs
{
    private readonly List<(CaptureResult A, CaptureResult B)> pairs = new();
    internal string? Game => this.pairs.FirstOrDefault().A?.Stream.Application;
    internal bool Supported { get; private set; }

    internal string Add(CaptureResult a, CaptureResult b)
    {
        if (!string.Equals(a.Stream.Application, b.Stream.Application, StringComparison.OrdinalIgnoreCase)
            || (this.Game != null && !string.Equals(a.Stream.Application, this.Game, StringComparison.OrdinalIgnoreCase)))
            throw new InvalidOperationException("Use independent runs of the same game, or clear the pairs first.");
        // Allow the boundary interval at the end of a 30-second segment.
        if (a.Seconds < 29.9 || b.Seconds < 29.9)
            throw new InvalidOperationException("Each stream needs at least 30 seconds of frame intervals.");
        if (SameRun(a, b) || this.pairs.Any(p => SameRun(p.A, a) || SameRun(p.B, a) || SameRun(p.A, b) || SameRun(p.B, b)))
            throw new InvalidOperationException("A matching run has already been selected. Use fresh captures for each pair.");
        this.pairs.Add((a, b));
        var aMin = this.pairs.Min(p => p.A.P99);
        var aMax = this.pairs.Max(p => p.A.P99);
        var bMin = this.pairs.Min(p => p.B.P99);
        var bMax = this.pairs.Max(p => p.B.P99);
        this.Supported = this.pairs.Count >= 3 && (aMax < bMin || bMax < aMin);
        string decision = this.Supported ? $"{(aMax < bMin ? "A" : "B")} has consistently lower P99. Review its settings before saving a rule."
            : "Inconclusive. At least three matched pairs and non-overlapping observed P99 ranges are required.";
        return $"{this.pairs.Count} pairs · P99 A {aMin:F2}–{aMax:F2} ms / B {bMin:F2}–{bMax:F2} ms. {decision}";
    }

    private static bool SameRun(CaptureResult x, CaptureResult y) => x.Capture == y.Capture || (x.Stream == y.Stream && x.Count == y.Count
        && x.Seconds == y.Seconds && x.Peaks.SequenceEqual(y.Peaks));

    internal void Clear()
    {
        this.pairs.Clear();
        this.Supported = false;
    }
}

internal static class PresentMonCsv
{
    public static CaptureResult[] Read(string path, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        using var file = File.OpenRead(path);
        if (file.Length > 512L * 1024 * 1024) throw new InvalidDataException("Maximum CSV size is 512 MiB.");
        using var parser = new TextFieldParser(file);
        parser.SetDelimiters(",");
        var schema = new FrameColumns(parser.ReadFields() ?? []);
        var groups = new Dictionary<FrameStream, (List<double> Values, int? Lost)>();
        var count = 0;
        while (!parser.EndOfData)
        {
            token.ThrowIfCancellationRequested();
            var frame = schema.Read(parser.ReadFields() ?? []);
            if (frame.Ms == 0) continue;
            if (++count > 4_000_000) throw new InvalidDataException("Maximum capture length is 4 million intervals.");
            if (!groups.TryGetValue(frame.Stream, out var group))
            {
                if (groups.Count >= 256) throw new InvalidDataException("Maximum number of streams is 256.");
                group = (new(), frame.Dropped.HasValue ? 0 : null);
            }

            group.Values.Add(frame.Ms);
            if (frame.Dropped == true) group.Lost++;
            groups[frame.Stream] = group;
        }

        if (groups.Count == 0) throw new InvalidDataException("No valid frame intervals.");
        var capture = Guid.NewGuid();
        return groups.Select(pair =>
        {
            token.ThrowIfCancellationRequested();
            var values = pair.Value.Values;
            var peaks = values.Chunk((values.Count + 239) / 240).Select(chunk => chunk.Max()).ToArray();
            var seconds = values.Sum() / 1000;
            var spikes = values.Count(ms => ms > 33.3);
            values.Sort();
            return new CaptureResult(pair.Key, values.Count, pair.Value.Lost, seconds,
                (values[(values.Count - 1) / 2] + values[values.Count / 2]) / 2,
                values[(int)Math.Ceiling(values.Count * 0.99) - 1], spikes * 60 / seconds, peaks) { Capture = capture };
        }).ToArray();
    }
}
